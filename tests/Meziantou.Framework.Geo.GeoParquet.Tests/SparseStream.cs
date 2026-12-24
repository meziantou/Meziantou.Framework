namespace Meziantou.Framework.Geo.Tests;

/// <summary>A stream over data with a hole of zeros at a position, longer than what a test can allocate.</summary>
internal sealed class SparseStream(byte[] data, int holePosition, long holeLength) : Stream
{
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => data.Length + holeLength;

    public override long Position
    {
        get => _position;
        set => _position = value;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = 0;
        while (read < buffer.Length && _position < Length)
        {
            var isInHole = _position >= holePosition && _position < holePosition + holeLength;
            buffer[read++] = isInHole ? (byte)0 : data[_position < holePosition ? _position : _position - holeLength];
            _position++;
        }

        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => _position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => Length + offset,
    };

    public override void Flush() => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
