using System.Reflection.Metadata;
using NuGet.Packaging;

namespace Meziantou.Framework.NuGetPackageValidation;

/// <summary>Represents the base class for NuGet package validation rules.</summary>
public abstract class NuGetPackageValidationRule
{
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

    /// <summary>Reads a file that the package lists into a seekable stream.</summary>
    /// <param name="maxLength">The maximum number of bytes to read. The end of a longer file is not read.</param>
    /// <exception cref="InvalidDataException">The file cannot be read.</exception>
    private protected static async Task<MemoryStream> ReadPackageFileAsync(PackageReaderBase package, string path, CancellationToken cancellationToken, int? maxLength = null)
    {
        // NuGet cannot open all the files it lists, for instance when the name of an entry has a backslash on Windows
        return await TryReadPackageFileAsync(package, path, cancellationToken, maxLength).ConfigureAwait(false)
            ?? throw new InvalidDataException($"The file '{path}' cannot be opened");
    }

    /// <summary>Reads a file of a package into a seekable stream, or returns <see langword="null"/> when the package does not contain the file.</summary>
    /// <param name="maxLength">The maximum number of bytes to read. The end of a longer file is not read.</param>
    /// <exception cref="InvalidDataException">The content of the file cannot be read.</exception>
    private protected static async Task<MemoryStream?> TryReadPackageFileAsync(PackageReaderBase package, string path, CancellationToken cancellationToken, int? maxLength = null)
    {
        var result = new MemoryStream();
        try
        {
            var stream = await package.GetStreamAsync(path, cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                if (maxLength is { } length)
                {
                    result.SetLength(length);
                    var read = await stream.ReadAtLeastAsync(result.GetBuffer().AsMemory(0, length), length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                    result.SetLength(read);
                }
                else
                {
                    await stream.CopyToAsync(result, cancellationToken).ConfigureAwait(false);
                }
            }

            result.Seek(0, SeekOrigin.Begin);
            return result;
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
