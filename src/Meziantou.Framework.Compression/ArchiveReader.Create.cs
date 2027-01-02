using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Tar;

namespace Meziantou.Framework.Compression;

public abstract partial class ArchiveReader
{
    /// <summary>
    /// Creates a forward-only reader of an archive, whose format (zip, RAR, tar, and tar compressed with gzip, bzip2, XZ, LZMA,
    /// lzip, Zstandard or Unix compress) is detected from its first bytes. The stream does not need to be seekable.
    /// </summary>
    /// <param name="stream">The stream of the archive, positioned at its start.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave the stream open when the reader is disposed.</param>
    /// <returns>The reader, before the first entry: call <see cref="MoveToNextEntry"/>.</returns>
    /// <exception cref="InvalidDataException">The data are not an archive of a supported format.</exception>
    /// <exception cref="NotSupportedException">The archive is a 7z archive, which cannot be read forward only: use <see cref="ArchiveFile.Open(Stream, ArchiveReaderOptions?, bool)"/>.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The archive or the reader owns the stream, and the method disposes it when it throws")]
    public static ArchiveReader Create(Stream stream, ArchiveReaderOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var source = stream;
        var disposeSource = !leaveOpen;
        try
        {
            var header = new byte[FormatDetector.PeekLength];
            var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            (source, var readerLeaveOpen) = GetSource(stream, header, read, leaveOpen);
            var (format, compression) = FormatDetector.DetectOuter(header.AsSpan(0, read));
            options ??= new ArchiveReaderOptions();
            ArchiveReader reader;
            if (compression is CompressionFormat.None)
            {
                reader = CreateReader(source, format, options, readerLeaveOpen);
            }
            else
            {
                source = FormatDetector.CreateDecompressionStream(compression, source, readerLeaveOpen, options.MaxMemoryUsage);
                disposeSource = true;
                var block = new byte[TarHeaderReader.RecordLength];
                read = source.ReadAtLeast(block, block.Length, throwOnEndOfStream: false);
                reader = CreateCompressedTarReader(source, compression, block, read, options);
            }

            disposeSource = false;
            return reader;
        }
        finally
        {
            if (disposeSource)
            {
                source.Dispose();
            }
        }
    }

    /// <summary>
    /// Creates a forward-only reader of an archive, as <see cref="Create(Stream, ArchiveReaderOptions?, bool)"/>, with asynchronous
    /// reads of the stream only. Read the entries with <see cref="MoveToNextEntryAsync"/> to read the stream asynchronously too.
    /// </summary>
    /// <param name="stream">The stream of the archive, positioned at its start.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave the stream open when the reader is disposed.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The reader, before the first entry: call <see cref="MoveToNextEntryAsync"/>.</returns>
    /// <exception cref="InvalidDataException">The data are not an archive of a supported format.</exception>
    /// <exception cref="NotSupportedException">The archive is a 7z archive, which cannot be read forward only: use <see cref="ArchiveFile.Open(Stream, ArchiveReaderOptions?, bool)"/>.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The archive or the reader owns the stream, and the method disposes it when it throws")]
    public static async Task<ArchiveReader> CreateAsync(Stream stream, ArchiveReaderOptions? options = null, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var source = stream;
        var disposeSource = !leaveOpen;
        try
        {
            var header = new byte[FormatDetector.PeekLength];
            var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            (source, var readerLeaveOpen) = GetSource(stream, header, read, leaveOpen);
            var (format, compression) = FormatDetector.DetectOuter(header.AsSpan(0, read));
            options ??= new ArchiveReaderOptions();
            ArchiveReader reader;
            if (compression is CompressionFormat.None)
            {
                reader = CreateReader(source, format, options, readerLeaveOpen);
            }
            else
            {
                source = FormatDetector.CreateDecompressionStream(compression, source, readerLeaveOpen, options.MaxMemoryUsage);
                disposeSource = true;
                var block = new byte[TarHeaderReader.RecordLength];
                read = await source.ReadAtLeastAsync(block, block.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                reader = CreateCompressedTarReader(source, compression, block, read, options);
            }

            disposeSource = false;
            return reader;
        }
        finally
        {
            if (disposeSource)
            {
                await source.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Creates a forward-only reader of an archive file, whose format is detected from its first bytes.</summary>
    /// <param name="path">The path of the archive.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <returns>The reader, before the first entry: call <see cref="MoveToNextEntry"/>.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The archive or the reader owns the stream, and the method disposes it when it throws")]
    public static ArchiveReader Create(string path, ArchiveReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Create(File.OpenRead(path), options, leaveOpen: false);
    }

    /// <summary>Creates a forward-only reader of an archive file, whose format is detected from its first bytes, with asynchronous reads of the file.</summary>
    /// <param name="path">The path of the archive.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The reader, before the first entry: call <see cref="MoveToNextEntryAsync"/>.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The archive or the reader owns the stream, and the method disposes it when it throws")]
    public static Task<ArchiveReader> CreateAsync(string path, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return CreateAsync(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: true), options, leaveOpen: false, cancellationToken);
    }

    /// <summary>Gets a stream that starts with the header that was read. A seekable stream is rewound; a forward-only stream is replayed from the bytes already read.</summary>
    private static (Stream Source, bool LeaveOpen) GetSource(Stream stream, byte[] header, int headerLength, bool leaveOpen)
    {
        if (stream.CanSeek)
        {
            stream.Position -= headerLength;
            return (stream, leaveOpen);
        }

        return (new PrefixedStream(header, headerLength, stream, leaveOpen), false);
    }

    private static ArchiveReader CreateReader(Stream source, ArchiveFormat format, ArchiveReaderOptions options, bool leaveOpen)
    {
        return format switch
        {
            ArchiveFormat.Zip => ZipArchive.CreateForwardReader(source, options, leaveOpen),
            ArchiveFormat.Rar => RarArchive.CreateForwardReader(source, options, leaveOpen),
            ArchiveFormat.SevenZip => throw new NotSupportedException("A 7z archive cannot be read forward only: open it from a seekable stream with ArchiveFile.Open or SevenZipArchive."),
            ArchiveFormat.Zpaq => throw new NotSupportedException("A ZPAQ archive cannot be read forward only: open it from a seekable stream with ArchiveFile.Open or ZpaqArchive."),
            ArchiveFormat.Tar => new TarForwardReader(source, leaveOpen, CompressionFormat.None, options),
            _ => throw new InvalidDataException("The data are not an archive of a supported format."),
        };
    }

    private static TarForwardReader CreateCompressedTarReader(Stream decompressed, CompressionFormat compression, byte[] block, int read, ArchiveReaderOptions options)
    {
        if (!FormatDetector.IsTarHeader(block.AsSpan(0, read)) && !FormatDetector.IsEmptyTarHeader(block.AsSpan(0, read)))
            throw FormatDetector.CreateNotATarException(compression);

        return new TarForwardReader(new PrefixedStream(block, read, decompressed, leaveOpen: false), leaveOpen: false, compression, options);
    }
}
