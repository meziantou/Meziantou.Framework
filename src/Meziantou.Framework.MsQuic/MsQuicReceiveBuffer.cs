namespace Meziantou.Framework.MsQuic;

// The data a stream received and the application did not read yet. The data is copied into segments of 4 to 64 KiB, and
// small receives are appended to the last segment: the memory it allocates stays close to the number of bytes it holds,
// whatever the size of the STREAM frames of the peer. Every segment but the last is full, so it allocates less than
// Count + 2 * MaxSegmentSize bytes (the read part of the first segment, and the free part of the last one).
internal sealed class MsQuicReceiveBuffer
{
    internal const int MinSegmentSize = 4 * 1024;

    // Below the threshold of the large object heap
    internal const int MaxSegmentSize = 64 * 1024;

    private readonly Queue<byte[]> _segments = new();
    private byte[]? _tail;
    private int _tailLength;
    private int _headOffset;

    /// <summary>Gets the number of bytes received and not read yet.</summary>
    public int Count { get; private set; }

    /// <summary>Gets the total size of the segments.</summary>
    public long AllocatedBytes { get; private set; }

    public void Append(ReadOnlySpan<byte> data)
    {
        Count = checked(Count + data.Length);
        while (!data.IsEmpty)
        {
            if (_tail is null || _tailLength == _tail.Length)
            {
                _tail = new byte[Math.Clamp(data.Length, MinSegmentSize, MaxSegmentSize)];
                _tailLength = 0;
                _segments.Enqueue(_tail);
                AllocatedBytes += _tail.Length;
            }

            var count = Math.Min(data.Length, _tail.Length - _tailLength);
            data[..count].CopyTo(_tail.AsSpan(_tailLength));
            _tailLength += count;
            data = data[count..];
        }
    }

    public int Read(Span<byte> destination)
    {
        var total = 0;
        while (!destination.IsEmpty && _segments.TryPeek(out var segment))
        {
            var isTail = ReferenceEquals(segment, _tail);
            var end = isTail ? _tailLength : segment.Length;
            var available = segment.AsSpan(_headOffset, end - _headOffset);
            var count = Math.Min(available.Length, destination.Length);
            available[..count].CopyTo(destination);
            destination = destination[count..];
            total += count;
            _headOffset += count;

            // A segment is released once it is read: the last one too, so an idle stream keeps no memory
            if (_headOffset == end)
            {
                _segments.Dequeue();
                AllocatedBytes -= segment.Length;
                _headOffset = 0;
                if (isTail)
                {
                    _tail = null;
                    _tailLength = 0;
                }
            }
        }

        Count -= total;
        return total;
    }

    public void Clear()
    {
        _segments.Clear();
        _tail = null;
        _tailLength = 0;
        _headOffset = 0;
        Count = 0;
        AllocatedBytes = 0;
    }
}
