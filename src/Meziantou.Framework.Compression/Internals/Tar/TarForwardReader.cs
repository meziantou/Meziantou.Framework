using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>Reads a tar archive forward only, from a stream that may be compressed and not seekable.</summary>
internal sealed class TarForwardReader : ArchiveReader
{
    private const int DrainBufferLength = 64 * 1024;

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly TarHeaderReader _reader;
    private readonly List<NonClosingStream> _openStreams = [];
    private int _generation;

    /// <param name="stream">The archive, decompressed.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the reader is disposed.</param>
    /// <param name="compressionFormat">The compression of the archive.</param>
    /// <param name="options">The options to read the archive.</param>
    public TarForwardReader(Stream stream, bool leaveOpen, CompressionFormat compressionFormat, ArchiveReaderOptions options)
        : base(options)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        CompressionFormat = compressionFormat;
        _reader = new TarHeaderReader(stream, options.MaxMemoryUsage);
    }

    public override ArchiveFormat Format => ArchiveFormat.Tar;

    public override CompressionFormat CompressionFormat { get; }

    private protected override ArchiveEntry? ReadNextEntry()
    {
        InvalidateOpenStreams();
        var header = _reader.ReadNext();
        if (header is not null)
            return CreateEntry(header);

        // The checksum of the compressed data is after the end of the archive: tar has no checksum of the contents, so
        // the data are read to their end to check it
        if (CompressionFormat is not CompressionFormat.None)
        {
            var buffer = new byte[DrainBufferLength];
            while (_stream.Read(buffer, 0, buffer.Length) > 0)
            {
            }
        }

        return null;
    }

    private protected override async ValueTask<ArchiveEntry?> ReadNextEntryAsync(CancellationToken cancellationToken)
    {
        InvalidateOpenStreams();
        var header = await _reader.ReadNextAsync(cancellationToken).ConfigureAwait(false);
        if (header is not null)
            return CreateEntry(header);

        if (CompressionFormat is not CompressionFormat.None)
        {
            var buffer = new byte[DrainBufferLength];
            while (await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) > 0)
            {
            }
        }

        return null;
    }

    private TarEntryAdapter CreateEntry(TarEntryHeader header)
    {
        var generation = _generation;
        return new TarEntryAdapter(header, header => Open(header, generation));
    }

    private ChecksumVerifyingStream Open(TarEntryHeader header, int generation)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (generation != _generation)
            throw new InvalidOperationException("The reader moved past this entry: its content can no longer be read.");

        // The archive may be truncated: the length of the content is checked
        var content = new NonClosingStream(_reader.OpenCurrentContent());
        _openStreams.Add(content);
        return new ChecksumVerifyingStream(content, header.Length, expectedCrc: null, encrypted: false);
    }

    /// <summary>The streams of the current entry read the stream of the archive, which moves to the next entry.</summary>
    private void InvalidateOpenStreams()
    {
        _generation++;
        foreach (var stream in _openStreams)
        {
            stream.Dispose();
        }

        _openStreams.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            InvalidateOpenStreams();
            if (!_leaveOpen)
            {
                _stream.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        InvalidateOpenStreams();
        if (!_leaveOpen)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }

        await base.DisposeAsyncCore().ConfigureAwait(false);
    }
}
