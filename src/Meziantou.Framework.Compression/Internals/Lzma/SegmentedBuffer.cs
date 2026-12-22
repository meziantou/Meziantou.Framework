using System.Buffers;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Bytes kept in memory in segments, so that the buffer grows with its data without copying it, whatever its length. Several
/// threads can read it at the same time.
/// </summary>
internal sealed class SegmentedBuffer : WriteOnlyStreamBase
{
    private const int MinSegmentSize = 1 << 12;
    private const int MaxSegmentSize = 1 << 20;

    private readonly List<(byte[] Data, int Length)> _segments = [];
    private long _length;

    /// <summary>Gets the number of bytes of the buffer.</summary>
    public override long Length => _length;

    public int SegmentCount => _segments.Count;

    public ReadOnlySpan<byte> GetSegment(int index)
    {
        var (data, length) = _segments[index];
        return data.AsSpan(0, length);
    }

    public ReadOnlyMemory<byte> GetSegmentMemory(int index)
    {
        var (data, length) = _segments[index];
        return data.AsMemory(0, length);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            if (_segments.Count is 0 || _segments[^1].Data.Length == _segments[^1].Length)
            {
                // The first segments are small, so that small data does not use a large array
                var size = (int)Math.Clamp(_length, MinSegmentSize, MaxSegmentSize);
                _segments.Add((ArrayPool<byte>.Shared.Rent(size), 0));
            }

            var (data, length) = _segments[^1];
            var count = Math.Min(buffer.Length, data.Length - length);
            buffer[..count].CopyTo(data.AsSpan(length));
            _segments[^1] = (data, length + count);
            _length += count;
            buffer = buffer[count..];
        }
    }

    /// <summary>Writes the bytes of the buffer to a stream.</summary>
    public void WriteTo(Stream stream)
    {
        foreach (var (data, length) in _segments)
        {
            stream.Write(data, 0, length);
        }
    }

    /// <summary>Removes the bytes, and releases their memory.</summary>
    public void Clear()
    {
        foreach (var (data, _) in _segments)
        {
            ArrayPool<byte>.Shared.Return(data);
        }

        _segments.Clear();
        _length = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Clear();
        }

        base.Dispose(disposing);
    }
}
