namespace Meziantou.Framework.Csv.Internals;

/// <summary>Reads a stream so that the first read returns the bytes of the longest byte order mark, unless the stream ends before.</summary>
/// <remarks>
/// <see cref="StreamReader"/> detects the encoding from the bytes of its first read. When the stream returns fewer bytes than a byte order mark, it looks
/// for one at the start of the next read: it removes a U+FEFF from the middle of the data, or changes the encoding.
/// </remarks>
/// <param name="stream">The stream to read. It is not disposed.</param>
internal sealed class ByteOrderMarkDetectionStream(Stream stream) : Stream
{
    // UTF-32 has the longest byte order mark
    private const int MaxByteOrderMarkLength = 4;

    private bool _started;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_started || buffer.IsEmpty)
            return stream.Read(buffer);

        _started = true;
        var minimum = Math.Min(buffer.Length, MaxByteOrderMarkLength);
        var length = 0;
        while (length < minimum)
        {
            var read = stream.Read(buffer[length..]);
            if (read is 0)
                break;

            length += read;
        }

        return length;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_started || buffer.IsEmpty)
            return stream.ReadAsync(buffer, cancellationToken);

        _started = true;
        return ReadStartAsync(buffer, cancellationToken);
    }

    private async ValueTask<int> ReadStartAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var minimum = Math.Min(buffer.Length, MaxByteOrderMarkLength);
        var length = 0;
        while (length < minimum)
        {
            var read = await stream.ReadAsync(buffer[length..], cancellationToken).ConfigureAwait(false);
            if (read is 0)
                break;

            length += read;
        }

        return length;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
