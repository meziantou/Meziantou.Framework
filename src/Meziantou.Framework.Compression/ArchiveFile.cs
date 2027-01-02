using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Tar;

namespace Meziantou.Framework.Compression;

/// <summary>
/// Opens an archive whatever its format (zip, 7z, RAR, ZPAQ, tar, and tar compressed with gzip, bzip2, XZ, LZMA, lzip, Zstandard
/// or Unix compress), detected from its content.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/ArchiveFileTests.cs" ref:region="ArchiveFile_Open" ref:dedent="true">
/// // The format is detected from the content: zip, 7z, RAR, or tar compressed with gzip, bzip2, XZ, ...
/// using (var archive = ArchiveFile.Open(path))
/// {
///     foreach (var entry in archive.Entries)
///     {
///         if (entry.IsDirectory)
///             continue;
///
///         using var stream = entry.Open();
///         using var reader = new StreamReader(stream);
///         var text = reader.ReadToEnd();
///         Assert.NotNull(text);
///     }
///
///     var hello = archive.GetEntry("hello.txt");
///     Assert.Equal(16, hello?.Length);
/// }
///
/// ArchiveFile.ExtractToDirectory(path, destination);
/// </code>
/// </example>
public static class ArchiveFile
{
    /// <summary>Detects the format of the data of a seekable stream, from its current position, and restores the position.</summary>
    /// <param name="stream">A seekable stream.</param>
    /// <returns>The format of the archive and its compression.</returns>
    public static ArchiveFormatInfo DetectFormat(Stream stream) => DetectFormat(stream, options: null);

    /// <summary>
    /// Detects the format of the data of a seekable stream, from its current position, and restores the position. The start
    /// of compressed data is decompressed, within the limit of <see cref="ArchiveReaderOptions.MaxMemoryUsage"/>, to find
    /// out whether they contain a tar archive: the format of the archive is unknown when they need more memory.
    /// </summary>
    /// <param name="stream">A seekable stream.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <returns>The format of the archive and its compression.</returns>
    public static ArchiveFormatInfo DetectFormat(Stream stream, ArchiveReaderOptions? options)
    {
        return DetectFormatAsync(async: false, stream, options, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Detects the format of the data of a seekable stream, as <see cref="DetectFormat(Stream, ArchiveReaderOptions?)"/> does, with asynchronous reads.</summary>
    /// <param name="stream">A seekable stream.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The format of the archive and its compression.</returns>
    public static Task<ArchiveFormatInfo> DetectFormatAsync(Stream stream, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        return DetectFormatAsync(async: true, stream, options, cancellationToken).AsTask();
    }

    private static async ValueTask<ArchiveFormatInfo> DetectFormatAsync(bool async, Stream stream, ArchiveReaderOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ThrowIfNotSeekable(stream);
        var (format, compression) = await FormatDetector.DetectOuterAsync(stream, async, cancellationToken).ConfigureAwait(false);
        if (compression is not CompressionFormat.None && await FormatDetector.IsCompressedTarAsync(compression, stream, (options ?? new ArchiveReaderOptions()).MaxMemoryUsage, async, cancellationToken).ConfigureAwait(false))
        {
            format = ArchiveFormat.Tar;
        }

        return new(format, compression);
    }

    /// <summary>Detects the format of a file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The format of the archive and its compression.</returns>
    public static ArchiveFormatInfo DetectFormat(string path) => DetectFormat(path, options: null);

    /// <summary>
    /// Detects the format of a file. The start of compressed data is decompressed, within the limit of
    /// <see cref="ArchiveReaderOptions.MaxMemoryUsage"/>, to find out whether they contain a tar archive: the format of the
    /// archive is unknown when they need more memory.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <returns>The format of the archive and its compression.</returns>
    public static ArchiveFormatInfo DetectFormat(string path, ArchiveReaderOptions? options)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var stream = File.OpenRead(path);
        return DetectFormat(stream, options);
    }

    /// <summary>Detects the format of a file, as <see cref="DetectFormat(string, ArchiveReaderOptions?)"/> does, with asynchronous reads.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The format of the archive and its compression.</returns>
    public static async Task<ArchiveFormatInfo> DetectFormatAsync(string path, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        var stream = OpenFile(path, async: true);
        await using (stream.ConfigureAwait(false))
        {
            return await DetectFormatAsync(async: true, stream, options, cancellationToken).ConfigureAwait(false);
        }
    }

    private static FileStream OpenFile(string path, bool async) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: async);

    /// <summary>
    /// Opens an archive file for random access. The other volumes of a multi-volume archive are found next to it (see
    /// <see cref="ArchiveReaderOptions.VolumeResolver"/>). A compressed tar archive is decompressed to a temporary file,
    /// deleted when the archive is disposed.
    /// </summary>
    /// <param name="path">The path of the archive, or of its first volume, or of the <c>.zip</c> file of a split zip archive.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <returns>The archive.</returns>
    /// <exception cref="InvalidDataException">The file is not an archive of a supported format, or it is corrupted.</exception>
    public static Archive Open(string path, ArchiveReaderOptions? options = null)
    {
        return OpenAsync(async: false, path, options, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Opens an archive file for random access, as <see cref="Open(string, ArchiveReaderOptions?)"/> does, and reads its index asynchronously.</summary>
    /// <param name="path">The path of the archive, or of its first volume, or of the <c>.zip</c> file of a split zip archive.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive.</returns>
    /// <exception cref="InvalidDataException">The file is not an archive of a supported format, or it is corrupted.</exception>
    public static Task<Archive> OpenAsync(string path, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        return OpenAsync(async: true, path, options, cancellationToken).AsTask();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The archive owns the stream, and the method disposes it when it throws")]
    private static async ValueTask<Archive> OpenAsync(bool async, string path, ArchiveReaderOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();
        var stream = OpenFile(path, async);
        var disposeStream = true;
        try
        {
            var (format, compression) = await FormatDetector.DetectOuterAsync(stream, async, cancellationToken).ConfigureAwait(false);
            switch (format)
            {
                // The volumes are next to the file
                case ArchiveFormat.Zip:
                    return async ? await ZipFile.OpenReadAsync(path, options, cancellationToken).ConfigureAwait(false) : ZipFile.OpenRead(path, options);
                case ArchiveFormat.SevenZip:
                    return async ? await SevenZipFile.OpenReadAsync(path, options, cancellationToken).ConfigureAwait(false) : SevenZipFile.OpenRead(path, options);
                case ArchiveFormat.Rar:
                    return async ? await RarFile.OpenReadAsync(path, options, cancellationToken).ConfigureAwait(false) : RarFile.OpenRead(path, options);
                case ArchiveFormat.Zpaq:
                    return async ? await ZpaqFile.OpenReadAsync(path, options, cancellationToken: cancellationToken).ConfigureAwait(false) : ZpaqFile.OpenRead(path, options);
                default:
                    var archive = await OpenAsync(async, stream, format, compression, options, leaveOpen: false, cancellationToken).ConfigureAwait(false);
                    disposeStream = false;
                    return archive;
            }
        }
        finally
        {
            if (disposeStream)
            {
                await stream.DisposeAsync(async).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Opens an archive for random access from a seekable stream. A compressed tar archive is decompressed to a temporary
    /// file, deleted when the archive is disposed.
    /// </summary>
    /// <param name="stream">A seekable stream, positioned at the start of the archive.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave the stream open when the archive is disposed.</param>
    /// <returns>The archive.</returns>
    /// <exception cref="InvalidDataException">The data are not an archive of a supported format, or they are corrupted.</exception>
    public static Archive Open(Stream stream, ArchiveReaderOptions? options = null, bool leaveOpen = false)
    {
        return OpenAsync(async: false, stream, options, leaveOpen, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>
    /// Opens an archive for random access from a seekable stream, as <see cref="Open(Stream, ArchiveReaderOptions?, bool)"/>
    /// does, and reads its index asynchronously: the synchronous methods of the stream that read it are not used.
    /// </summary>
    /// <param name="stream">A seekable stream, positioned at the start of the archive.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave the stream open when the archive is disposed.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive.</returns>
    /// <exception cref="InvalidDataException">The data are not an archive of a supported format, or they are corrupted.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/ArchiveFileTests.cs" ref:region="ArchiveFile_OpenAsync" ref:dedent="true">
    /// // The stream is seekable, but it may refuse synchronous reads
    /// await using var archive = await ArchiveFile.OpenAsync(stream, cancellationToken: cancellationToken);
    /// foreach (var entry in archive.Entries.Where(entry =&gt; !entry.IsDirectory))
    /// {
    ///     await using var content = await entry.OpenAsync(cancellationToken);
    ///     using var copy = new MemoryStream();
    ///     await content.CopyToAsync(copy, cancellationToken);
    ///     names.Add(entry.FullName);
    /// }
    /// </code>
    /// </example>
    public static Task<Archive> OpenAsync(Stream stream, ArchiveReaderOptions? options = null, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        return OpenAsync(async: true, stream, options, leaveOpen, cancellationToken).AsTask();
    }

    private static async ValueTask<Archive> OpenAsync(bool async, Stream stream, ArchiveReaderOptions? options, bool leaveOpen, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var disposeStream = !leaveOpen;
        try
        {
            ThrowIfNotSeekable(stream);
            var (format, compression) = await FormatDetector.DetectOuterAsync(stream, async, cancellationToken).ConfigureAwait(false);
            var archive = await OpenAsync(async, stream, format, compression, options, leaveOpen, cancellationToken).ConfigureAwait(false);
            disposeStream = false;
            return archive;
        }
        finally
        {
            if (disposeStream)
            {
                await stream.DisposeAsync(async).ConfigureAwait(false);
            }
        }
    }

    private static async ValueTask<Archive> OpenAsync(bool async, Stream stream, ArchiveFormat format, CompressionFormat compression, ArchiveReaderOptions? options, bool leaveOpen, CancellationToken cancellationToken)
    {
        return format switch
        {
            ArchiveFormat.Zip => await ZipArchive.CreateAsync(async, stream, System.IO.Compression.ZipArchiveMode.Read, leaveOpen, options, compressionOptions: null, options?.VolumeResolver, fileTarget: null, cancellationToken).ConfigureAwait(false),
            ArchiveFormat.SevenZip => await SevenZipArchive.CreateAsync(async, stream, SevenZipArchiveMode.Read, leaveOpen, options, compressionOptions: null, fileTarget: null, cancellationToken).ConfigureAwait(false),
            ArchiveFormat.Rar => await RarArchive.CreateAsync(async, stream, options, leaveOpen, volumeResolver: null, cancellationToken).ConfigureAwait(false),
            ArchiveFormat.Zpaq => await ZpaqArchive.CreateAsync(async, stream, options, zpaqOptions: null, leaveOpen, defaultEntryName: null, cancellationToken).ConfigureAwait(false),
            ArchiveFormat.Tar => await TarRandomAccessArchive.CreateAsync(stream, leaveOpen, CompressionFormat.None, options ?? new ArchiveReaderOptions(), async, cancellationToken).ConfigureAwait(false),
            _ when compression is not CompressionFormat.None => await OpenCompressedTarAsync(async, stream, compression, options ?? new ArchiveReaderOptions(), leaveOpen, cancellationToken).ConfigureAwait(false),
            _ => throw new InvalidDataException("The data are not an archive of a supported format."),
        };
    }

    private static void ThrowIfNotSeekable(Stream stream)
    {
        if (!stream.CanSeek)
            throw new ArgumentException("The stream must be seekable. Use ArchiveReader.Create to read a stream that is not.", nameof(stream));
    }

    /// <summary>Extracts an archive file of any supported format to a directory.</summary>
    /// <param name="sourceArchiveFileName">The path of the archive, or of its first volume.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    /// <param name="options">The options to read the archive.</param>
    public static void ExtractToDirectory(string sourceArchiveFileName, string destinationDirectoryName, bool overwriteFiles = false, ArchiveReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        using var archive = Open(sourceArchiveFileName, options);
        archive.ExtractToDirectory(destinationDirectoryName, overwriteFiles);
    }

    /// <summary>Extracts an archive file of any supported format to a directory.</summary>
    /// <param name="sourceArchiveFileName">The path of the archive, or of its first volume.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="extractionOptions">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <exception cref="InvalidDataException">The archive is corrupted, or it exceeds a limit of the options.</exception>
    public static void ExtractToDirectory(string sourceArchiveFileName, string destinationDirectoryName, ArchiveExtractionOptions extractionOptions, ArchiveReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        ArgumentNullException.ThrowIfNull(extractionOptions);
        using var archive = Open(sourceArchiveFileName, options);
        archive.ExtractToDirectory(destinationDirectoryName, extractionOptions);
    }

    /// <summary>Extracts an archive file of any supported format to a directory.</summary>
    /// <param name="sourceArchiveFileName">The path of the archive, or of its first volume.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when every entry is extracted.</returns>
    public static async Task ExtractToDirectoryAsync(string sourceArchiveFileName, string destinationDirectoryName, bool overwriteFiles = false, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        var archive = await OpenAsync(sourceArchiveFileName, options, cancellationToken).ConfigureAwait(false);
        await using (archive.ConfigureAwait(false))
        {
            await archive.ExtractToDirectoryAsync(destinationDirectoryName, overwriteFiles, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Extracts an archive file of any supported format to a directory.</summary>
    /// <param name="sourceArchiveFileName">The path of the archive, or of its first volume.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="extractionOptions">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when every entry is extracted.</returns>
    /// <exception cref="InvalidDataException">The archive is corrupted, or it exceeds a limit of the options.</exception>
    public static async Task ExtractToDirectoryAsync(string sourceArchiveFileName, string destinationDirectoryName, ArchiveExtractionOptions extractionOptions, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        ArgumentNullException.ThrowIfNull(extractionOptions);
        var archive = await OpenAsync(sourceArchiveFileName, options, cancellationToken).ConfigureAwait(false);
        await using (archive.ConfigureAwait(false))
        {
            await archive.ExtractToDirectoryAsync(destinationDirectoryName, extractionOptions, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async ValueTask<TarRandomAccessArchive> OpenCompressedTarAsync(bool async, Stream stream, CompressionFormat compression, ArchiveReaderOptions options, bool leaveOpen, CancellationToken cancellationToken)
    {
        var temporary = TemporaryFileStream.Create();
        try
        {
            var decompressed = FormatDetector.CreateDecompressionStream(compression, stream, leaveOpen, options.MaxMemoryUsage);
            try
            {
                await FormatDetector.DecompressTarAsync(decompressed, compression, temporary, options.MaxTemporaryFileSize, async, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await decompressed.DisposeAsync(async).ConfigureAwait(false);
            }

            return await TarRandomAccessArchive.CreateAsync(temporary, leaveOpen: false, compression, options, async, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await temporary.DisposeAsync(async).ConfigureAwait(false);
            throw;
        }
    }
}
