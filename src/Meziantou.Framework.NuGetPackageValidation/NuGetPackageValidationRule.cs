using System.Buffers;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using NuGet.Packaging;

namespace Meziantou.Framework.NuGetPackageValidation;

/// <summary>Represents the base class for NuGet package validation rules.</summary>
public abstract class NuGetPackageValidationRule
{
    // The headers of an executable file take a few hundred bytes. The one of the .NET metadata is after them, usually in the first section.
    private const int ExecutableHeadersLength = 64 * 1024;

    /// <summary>Executes the validation rule against the specified package context.</summary>
    /// <param name="context">The validation context containing the package to validate and methods to report errors.</param>
    /// <returns>A task that represents the asynchronous validation operation.</returns>
    public abstract Task ExecuteAsync(NuGetPackageValidationContext context);

    private protected static bool PackageFileExists(PackageReaderBase package, string path)
    {
        return PackageFileExists(package, path, out _);
    }

    private protected static bool PackageFileExists(PackageReaderBase package, string path, [NotNullWhen(true)] out string? realPath)
    {
        path = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var files = package.GetFiles();
        foreach (var file in files)
        {
            var normalizedPath = file.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            if (string.Equals(normalizedPath, path, StringComparison.Ordinal))
            {
                realPath = file;
                return true;
            }
        }

        realPath = null;
        return false;
    }

    /// <summary>Reads the start of a file that the package lists into a seekable stream.</summary>
    /// <param name="maxLength">The maximum number of bytes to read. The end of a longer file is not read.</param>
    /// <exception cref="InvalidDataException">The file cannot be read.</exception>
    private protected static async Task<MemoryStream> ReadStartOfPackageFileAsync(PackageReaderBase package, string path, int maxLength, CancellationToken cancellationToken)
    {
        return await TryReadPackageFileAsync(package, path, ReadAsync, maxLength, cancellationToken).ConfigureAwait(false) ?? throw CreateCannotOpenException(path);

        async Task<bool> ReadAsync(Stream stream, MemoryStream result)
        {
            result.SetLength(maxLength);
            var read = await stream.ReadAtLeastAsync(result.GetBuffer().AsMemory(0, maxLength), maxLength, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            result.SetLength(read);
            return true;
        }
    }

    /// <summary>Reads an assembly that the package lists into a seekable stream. The stream is empty when the headers of the file tell that it is not a .NET assembly:
    /// a package can contain large native libraries, which do not have to be read.</summary>
    /// <exception cref="InvalidDataException">The file cannot be read, or the assembly is larger than <see cref="NuGetPackageValidationOptions.MaxFileSize"/>.</exception>
    private protected static async Task<MemoryStream> ReadAssemblyAsync(NuGetPackageValidationContext context, string path)
    {
        return await TryReadPackageFileAsync(context.Package, path, ReadAsync, context.MaxFileSize, context.CancellationToken).ConfigureAwait(false) ?? throw CreateCannotOpenException(path);

        async Task<bool> ReadAsync(Stream stream, MemoryStream result)
        {
            result.SetLength(ExecutableHeadersLength);
            var read = await stream.ReadAtLeastAsync(result.GetBuffer().AsMemory(0, ExecutableHeadersLength), ExecutableHeadersLength, throwOnEndOfStream: false, context.CancellationToken).ConfigureAwait(false);
            result.SetLength(read);
            if (read < ExecutableHeadersLength)
                return read <= context.MaxFileSize;

            if (!CanBeDotNetAssembly(result))
            {
                result.SetLength(0);
                return true;
            }

            return await TryCopyToAsync(stream, result, context.MaxFileSize, context.CancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads a file of a package into a seekable stream, or returns <see langword="null"/> when the package does not contain the file.</summary>
    /// <exception cref="InvalidDataException">The content of the file cannot be read, or is larger than <see cref="NuGetPackageValidationOptions.MaxFileSize"/>.</exception>
    private protected static Task<MemoryStream?> TryReadPackageFileAsync(NuGetPackageValidationContext context, PackageReaderBase package, string path)
    {
        return TryReadPackageFileAsync(package, path, (stream, result) => TryCopyToAsync(stream, result, context.MaxFileSize, context.CancellationToken), context.MaxFileSize, context.CancellationToken);
    }

    /// <param name="tryRead">Reads the file, or returns <see langword="false"/> when it is larger than <paramref name="maxSize"/>.</param>
    private static async Task<MemoryStream?> TryReadPackageFileAsync(PackageReaderBase package, string path, Func<Stream, MemoryStream, Task<bool>> tryRead, int maxSize, CancellationToken cancellationToken)
    {
        var result = new MemoryStream();
        bool isRead;
        try
        {
            var stream = await package.GetStreamAsync(path, cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                isRead = await tryRead(stream, result).ConfigureAwait(false);
            }
        }
        catch (FileNotFoundException)
        {
            await result.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch (InvalidDataException ex)
        {
            await result.DisposeAsync().ConfigureAwait(false);
            throw new InvalidDataException($"The file '{path}' is corrupted: {ex.Message}", ex);
        }
        catch
        {
            await result.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        if (!isRead)
        {
            await result.DisposeAsync().ConfigureAwait(false);
            throw CreateTooLargeException($"The file '{path}'", maxSize);
        }

        result.Seek(0, SeekOrigin.Begin);
        return result;
    }

    // NuGet cannot open all the files it lists, for instance when the name of an entry has a backslash on Windows
    private static InvalidDataException CreateCannotOpenException(string path) => new($"The file '{path}' cannot be opened");

    /// <summary>Appends a stream to another one, or returns <see langword="false"/> when the result is larger than <paramref name="maxSize"/>.</summary>
    private protected static async Task<bool> TryCopyToAsync(Stream stream, MemoryStream destination, int maxSize, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(80 * 1024);
        try
        {
            destination.Seek(0, SeekOrigin.End);
            while (await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) is > 0 and var read)
            {
                if (read > maxSize - destination.Length)
                    return false;

                destination.Write(buffer, 0, read);
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static InvalidDataException CreateTooLargeException(string name, int maxSize)
    {
        return new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"{name} is larger than the maximum size of {maxSize} bytes"));
    }

    /// <summary>Indicates whether an executable file can be a .NET assembly, from its first bytes. A file that is not valid can be one, so that it is reported.</summary>
    private static bool CanBeDotNetAssembly(MemoryStream start)
    {
        if (!start.GetBuffer().AsSpan(0, (int)start.Length).StartsWith("MZ"u8))
            return false;

        try
        {
            start.Seek(0, SeekOrigin.Begin);
            return new PEHeaders(start).PEHeader is not { CorHeaderTableDirectory.Size: 0 };
        }
        catch (Exception ex) when (IsInvalidImageException(ex))
        {
            // The headers continue after the first bytes
            return true;
        }
    }

    /// <summary>Indicates whether an exception of <c>System.Reflection.Metadata</c> means that the assembly or the symbol file is not valid.
    /// It does not check all the values it reads, so it does not only throw <see cref="BadImageFormatException"/>.</summary>
    private protected static bool IsInvalidImageException(Exception exception)
    {
        return exception is BadImageFormatException or OverflowException or ArgumentException;
    }

    private protected static bool TryCreateAbsoluteUri(string? value, [NotNullWhen(true)] out Uri? uri)
    {
        try
        {
            return Uri.TryCreate(value, UriKind.Absolute, out uri);
        }
        catch (IndexOutOfRangeException)
        {
            // Uri.TryCreate throws on some invalid URLs, such as "//\u202E"
            uri = null;
            return false;
        }
    }

    /// <summary>Indicates whether an assembly only contains the localized resources of another one. The culture comes from
    /// the assembly: the name of a folder such as "cs" can be a culture or a language of the analyzers.</summary>
    private protected static bool IsSatelliteAssembly(string path, MetadataReader reader)
    {
        return path.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(reader.GetString(reader.GetAssemblyDefinition().Culture));
    }
}
