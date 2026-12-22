namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>
/// The bytes of a dictionary that are too old to be in the window of a <see cref="RarUnpacker"/>: they are copied here
/// before the window overwrites them. They are in segments, so that the dictionary may be larger than an array, and the
/// segments are allocated when they are needed.
/// </summary>
internal sealed class RarHistory
{
    private readonly int _segmentSize;
    private byte[]?[] _segments = [];
    private long _end;

    /// <param name="segmentSize">The size of a segment.</param>
    /// <param name="start">The absolute position of the first byte of the history.</param>
    public RarHistory(int segmentSize, long start)
    {
        _segmentSize = segmentSize;
        Start = start;
        _end = start;
    }

    /// <summary>Gets the absolute position of the first byte of the history. The older bytes than the capacity are lost.</summary>
    public long Start { get; }

    /// <summary>Gets the size of the segments that are allocated.</summary>
    public long MemoryUsage => _segments.Count(segment => segment is not null) * (long)_segmentSize;

    /// <summary>Sets the number of bytes that are kept, or keeps the current one when it is larger.</summary>
    public void SetCapacity(long capacity)
    {
        // The last segment may be nearly empty
        var count = checked((int)((capacity + _segmentSize - 1) / _segmentSize) + 1);
        if (count <= _segments.Length)
            return;

        var segments = new byte[]?[count];
        var last = _end / _segmentSize;
        for (var i = Math.Max(0, last - _segments.Length + 1); i <= last && _segments.Length > 0; i++)
        {
            segments[i % count] = _segments[i % _segments.Length];
        }

        _segments = segments;
    }

    /// <summary>Copies the bytes of the window from the end of the history to the absolute position <paramref name="end"/>.</summary>
    /// <param name="window">The window, which contains the bytes at their absolute position modulo its size.</param>
    /// <param name="windowSize">The size of the window, a power of two.</param>
    /// <param name="end">The new end of the history.</param>
    public void Append(byte[] window, int windowSize, long end)
    {
        while (_end < end)
        {
            var windowIndex = (int)(_end & (windowSize - 1));
            var offset = (int)(_end % _segmentSize);
            var count = (int)Math.Min(Math.Min(end - _end, windowSize - windowIndex), _segmentSize - offset);
            ref var segment = ref _segments[_end / _segmentSize % _segments.Length];
            segment ??= new byte[_segmentSize];
            window.AsSpan(windowIndex, count).CopyTo(segment.AsSpan(offset));
            _end += count;
        }
    }

    /// <summary>Copies the bytes at an absolute position, which are all in the history.</summary>
    public void CopyTo(long position, Span<byte> destination)
    {
        while (!destination.IsEmpty)
        {
            var offset = (int)(position % _segmentSize);
            var count = Math.Min(destination.Length, _segmentSize - offset);
            _segments[position / _segmentSize % _segments.Length].AsSpan(offset, count).CopyTo(destination);
            destination = destination[count..];
            position += count;
        }
    }
}
