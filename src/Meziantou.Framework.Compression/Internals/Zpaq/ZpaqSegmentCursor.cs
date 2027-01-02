namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Decodes the segments of a block of a streaming archive in order: a segment continues the model of the previous one.</summary>
internal sealed class ZpaqSegmentCursor : IDisposable
{
    private readonly ZpaqBlockReader _reader;
    private readonly ZpaqBlockDecoder _decoder;
    private bool _isStarted;

    private ZpaqSegmentCursor(ZpaqBlockReader reader, ZpaqBlockDecoder decoder, long blockPosition)
    {
        _reader = reader;
        _decoder = decoder;
        BlockPosition = blockPosition;
    }

    public long BlockPosition { get; }

    /// <summary>Gets the index of the segment that is read.</summary>
    public int NextSegment { get; private set; }

    public static async ValueTask<ZpaqSegmentCursor> OpenAsync(ZpaqSource source, long position, long maxMemoryUsage, bool async, CancellationToken cancellationToken)
    {
        var reader = new ZpaqBlockReader(source.OpenView(position), position);
        try
        {
            if (!await reader.ReadBlockAsync(async, cancellationToken).ConfigureAwait(false))
                throw new InvalidDataException("A block of the ZPAQ archive is not found.");

            return new ZpaqSegmentCursor(reader, new ZpaqBlockDecoder(reader.Header, maxMemoryUsage), position);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public async ValueTask MoveToAsync(int segment, bool async, CancellationToken cancellationToken)
    {
        if (NextSegment == segment)
            return;

        var buffer = new byte[81920];
        while (NextSegment < segment)
        {
            while (await ReadAsync(buffer, async, cancellationToken).ConfigureAwait(false) > 0)
            {
            }
        }
    }

    /// <summary>Reads the current segment. The next call reads the next segment once this method returns 0.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, bool async, CancellationToken cancellationToken)
    {
        if (!_isStarted)
        {
            if (await _reader.ReadSegmentHeaderAsync(async, cancellationToken).ConfigureAwait(false) is null)
                throw new InvalidDataException("A segment of the ZPAQ archive is not found.");

            _decoder.StartSegment();
            _isStarted = true;
        }

        var read = await _reader.ReadSegmentAsync(_decoder, buffer, async, cancellationToken).ConfigureAwait(false);
        if (read is 0)
        {
            await _reader.ReadSegmentEndAsync(async, cancellationToken).ConfigureAwait(false);
            _isStarted = false;
            NextSegment++;
        }

        return read;
    }

    public void Dispose() => _reader.Dispose();
}
