using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>The content of a sparse file: the segments that the archive stores one after the other, and zeros between them.</summary>
internal sealed class TarSparseStream : ReadOnlyStreamBase
{
    private readonly Stream _stored;
    private readonly TarSparseSegment[] _segments;
    private readonly long _length;
    private long _position;
    private int _segment;

    /// <param name="stored">The stored segments. The stream owns it.</param>
    /// <param name="segments">The segments, in the order of their offsets, without overlap.</param>
    /// <param name="length">The length of the file.</param>
    public TarSparseStream(Stream stored, TarSparseSegment[] segments, long length)
    {
        _stored = stored;
        _segments = segments;
        _length = length;
    }

    public override long Length => _length;

    protected override int ReadCore(Span<byte> buffer)
    {
        var count = GetReadLength(buffer.Length, out var isStored);
        if (count is 0)
            return 0;

        if (!isStored)
        {
            buffer[..count].Clear();
            _position += count;
            return count;
        }

        return OnStoredRead(_stored.Read(buffer[..count]));
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var count = GetReadLength(buffer.Length, out var isStored);
        if (count is 0)
            return 0;

        if (!isStored)
        {
            buffer.Span[..count].Clear();
            _position += count;
            return count;
        }

        return OnStoredRead(await _stored.ReadAsync(buffer[..count], cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Gets the number of bytes that can be read at once from the current position, all stored or all in a hole.</summary>
    private int GetReadLength(int bufferLength, out bool isStored)
    {
        while (_segment < _segments.Length && _position >= _segments[_segment].End)
        {
            _segment++;
        }

        isStored = _segment < _segments.Length && _position >= _segments[_segment].Offset;
        var end = isStored ? _segments[_segment].End
            : _segment < _segments.Length ? _segments[_segment].Offset
            : _length;
        return (int)Math.Min(bufferLength, end - _position);
    }

    private int OnStoredRead(int read)
    {
        if (read is 0)
            throw new InvalidDataException("The content of a sparse file of the tar archive is truncated.");

        _position += read;
        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _stored.Dispose();
        }

        base.Dispose(disposing);
    }
}
