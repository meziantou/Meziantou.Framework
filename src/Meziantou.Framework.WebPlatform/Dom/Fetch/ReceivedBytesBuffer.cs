using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The bytes of a body received so far, in segments: a buffer that grows by copying its content allocates several times the
/// size of a large body.
/// </summary>
internal sealed class ReceivedBytesBuffer
{
    private const int MinimumSegmentLength = 4 * 1024;

    /// <summary>The largest segment: a server that announces a length that it does not send does not reserve more.</summary>
    private const int MaximumSegmentLength = 16 * 1024 * 1024;

    // All the segments are full, except the last one
    private readonly List<byte[]> _segments = [];
    private readonly long _expectedLength;
    private int _lastSegmentLength;

    /// <param name="expectedLength">The length of the body (the <c>Content-Length</c> header), which may be wrong, or 0 when it is unknown.</param>
    public ReceivedBytesBuffer(long expectedLength = 0)
    {
        _expectedLength = expectedLength;
    }

    /// <summary>The number of bytes received.</summary>
    public int Length { get; private set; }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        _ = checked(Length + bytes.Length);
        while (!bytes.IsEmpty)
        {
            if (_segments.Count == 0 || _lastSegmentLength == _segments[^1].Length)
            {
                // The rest of the body when its length is known, otherwise a segment as large as the bytes already received
                var length = _expectedLength > Length ? _expectedLength - Length : Math.Max(MinimumSegmentLength, Math.Max(Length, bytes.Length));
                _segments.Add(new byte[Math.Min(length, MaximumSegmentLength)]);
                _lastSegmentLength = 0;
            }

            var destination = _segments[^1].AsSpan(_lastSegmentLength);
            var count = Math.Min(destination.Length, bytes.Length);
            bytes[..count].CopyTo(destination);
            bytes = bytes[count..];
            _lastSegmentLength += count;
            Length += count;
        }
    }

    /// <summary>
    /// Returns the bytes received so far. The array belongs to the buffer, which returns it again until other bytes are written:
    /// it must not be changed while the buffer is used.
    /// </summary>
    public byte[] GetBytes()
    {
        if (Length == 0)
            return [];

        if (_segments.Count == 1 && _segments[0].Length == Length)
            return _segments[0];

        var bytes = new byte[Length];
        var offset = 0;
        foreach (var segment in CollectionsMarshal.AsSpan(_segments))
        {
            var count = Math.Min(segment.Length, Length - offset);
            segment.AsSpan(0, count).CopyTo(bytes.AsSpan(offset));
            offset += count;
        }

        _segments.Clear();
        _segments.Add(bytes);
        _lastSegmentLength = bytes.Length;
        return bytes;
    }
}
