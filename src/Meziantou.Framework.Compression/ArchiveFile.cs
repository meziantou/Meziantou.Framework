using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Tar;

namespace Meziantou.Framework.Compression;

/// <summary>
/// Opens an archive whatever its format (zip, 7z, RAR, tar, and tar compressed with gzip, bzip2, XZ, LZMA, lzip, Zstandard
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
        ArgumentNullException.ThrowIfNull(stream);
        ThrowIfNotSeekable(stream);
        var (format, compression) = FormatDetector.DetectOuter(stream);
        if (compression is not CompressionFormat.None && FormatDetector.IsCompressedTar(compression, stream, (options ?? new ArchiveReaderOptions()).MaxMemoryUsage))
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

    /// <summary>
    /// Opens an archive file for random access. The other volumes of a multi-volume archive are found next to it (see
    /// <see cref="ArchiveReaderOptions.VolumeResolver"/>). A compressed tar archive is decompressed to a temporary file,
    /// deleted when the archive is disposed.
    /// </summary>
    /// <param name="path">The path of the archive, or of its first volume, or of the <c>.zip</c> file of a split zip archive.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <returns>The archive.</returns>
    /// <exception cref="InvalidDataException">The file is not an archive of a supported format, or it is corrupted.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The archive owns the stream, and the method disposes it when it throws")]
    public static Archive Open(string path, ArchiveReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var stream = File.OpenRead(path);
        var disposeStream = true;
        try
        {
            var (format, compression) = FormatDetector.DetectOuter(stream);
            switch (format)
            {
                // The volumes are next to the file
                case ArchiveFormat.Zip:
                    return ZipFile.OpenRead(path, options);
                case ArchiveFormat.SevenZip:
                    return SevenZipFile.OpenRead(path, options);
                case ArchiveFormat.Rar:
                    return RarFile.OpenRead(path, options);
                default:
                    var archive = Open(stream, format, compression, options, leaveOpen: false);
                    disposeStream = false;
                    return archive;
            }
        }
        finally
        {
            if (disposeStream)
            {
                stream.Dispose();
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
        ArgumentNullException.ThrowIfNull(stream);
        var disposeStream = !leaveOpen;
        try
        {
            ThrowIfNotSeekable(stream);
            var (format, compression) = FormatDetector.DetectOuter(stream);
            var archive = Open(stream, format, compression, options, leaveOpen);
            disposeStream = false;
            return archive;
        }
        finally
        {
            if (disposeStream)
            {
                stream.Dispose();
            }
        }
    }

    private static Archive Open(Stream stream, ArchiveFormat format, CompressionFormat compression, ArchiveReaderOptions? options, bool leaveOpen)
    {
        return format switch
        {
            ArchiveFormat.Zip => new ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read, leaveOpen, options, compressionOptions: null),
            ArchiveFormat.SevenZip => new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen, options, compressionOptions: null),
            ArchiveFormat.Rar => new RarArchive(stream, options, leaveOpen),
            ArchiveFormat.Tar => new TarRandomAccessArchive(stream, leaveOpen, CompressionFormat.None, options ?? new ArchiveReaderOptions()),
            _ when compression is not CompressionFormat.None => OpenCompressedTar(stream, compression, options ?? new ArchiveReaderOptions(), leaveOpen),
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
        var archive = Open(sourceArchiveFileName, options);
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
        var archive = Open(sourceArchiveFileName, options);
        await using (archive.ConfigureAwait(false))
        {
            await archive.ExtractToDirectoryAsync(destinationDirectoryName, extractionOptions, cancellationToken).ConfigureAwait(false);
        }
    }

    private static TarRandomAccessArchive OpenCompressedTar(Stream stream, CompressionFormat compression, ArchiveReaderOptions options, bool leaveOpen)
    {
        var temporary = TemporaryFileStream.Create();
        try
        {
            using (var decompressed = FormatDetector.CreateDecompressionStream(compression, stream, leaveOpen, options.MaxMemoryUsage))
            {
                FormatDetector.DecompressTar(decompressed, compression, temporary, options.MaxTemporaryFileSize);
            }

            return new TarRandomAccessArchive(temporary, leaveOpen: false, compression, options);
        }
        catch
        {
            temporary.Dispose();
            throw;
        }
    }
}
