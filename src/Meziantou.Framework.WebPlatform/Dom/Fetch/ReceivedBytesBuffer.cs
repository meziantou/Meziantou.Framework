using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The bytes of a body received so far. They are received in the array of the complete body when its length is known, and in
/// segments otherwise: a buffer that grows by copying its content allocates several times the size of a large body.
/// </summary>
internal sealed class ReceivedBytesBuffer
{
    private const int MinimumSegmentLength = 4 * 1024;

    /// <summary>The largest segment: a server that announces a length that it does not send does not reserve more.</summary>
    private const int MaximumSegmentLength = 16 * 1024 * 1024;

    /// <summary>The largest array reserved for a body whose length is known, as a multiple of the bytes already received.</summary>
    private const int MaximumReservationFactor = 16;

    // All the segments are full, except the last one
    private readonly List<byte[]> _segments = [];
    private readonly long _expectedLength;
    private int _lastSegmentLength;

    // The copy of an incomplete array that GetBytes returned, until other bytes are written
    private byte[]? _snapshot;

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
        if (!bytes.IsEmpty)
        {
            _snapshot = null;
        }

        while (!bytes.IsEmpty)
        {
            if (_segments.Count == 0 || _lastSegmentLength == _segments[^1].Length)
            {
                if (_expectedLength > Length)
                {
                    // The complete body, in the only segment. The first bytes of a very large body are received in a smaller array
                    var segment = new byte[Math.Min(Math.Min(_expectedLength, Array.MaxLength), Math.Max(MaximumSegmentLength, (long)Length * MaximumReservationFactor))];
                    if (_segments.Count > 0)
                    {
                        _segments[0].CopyTo(segment, 0);
                        _segments.Clear();
                    }

                    _segments.Add(segment);
                    _lastSegmentLength = Length;
                }
                else
                {
                    // A segment as large as the bytes already received
                    _segments.Add(new byte[Math.Min(Math.Max(MinimumSegmentLength, Math.Max(Length, bytes.Length)), MaximumSegmentLength)]);
                    _lastSegmentLength = 0;
                }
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

        // The array of a body whose length is known is kept for the rest of the body
        if (_expectedLength > Length)
            return _snapshot ??= _segments[0].AsSpan(0, Length).ToArray();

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
