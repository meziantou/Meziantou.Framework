using System.Security.Cryptography;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The content of a file of a streaming archive: its segments, whose hashes are checked at their end.</summary>
internal sealed class ZpaqSegmentStream(ZpaqContentReader reader, List<ZpaqSegment> segments) : ReadOnlyStreamBase
{
    private readonly byte[] _buffer = new byte[81920];
    private readonly IncrementalHash _hash = ZpaqHash.CreateIncremental();
    private int _position;
    private int _length;
    private int _index;
    private ZpaqSegmentCursor? _cursor;
    private bool _disposed;

    protected override int ReadCore(Span<byte> buffer)
    {
        MoveToContentAsync(buffer.IsEmpty, async: false, CancellationToken.None).GetCompletedResult();
        return Copy(buffer);
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        await MoveToContentAsync(buffer.IsEmpty, async: true, cancellationToken).ConfigureAwait(false);
        return Copy(buffer.Span);
    }

    private async ValueTask MoveToContentAsync(bool isBufferEmpty, bool async, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (!isBufferEmpty && _position == _length && _index < segments.Count)
        {
            _cursor ??= await reader.GetCursorAsync(segments[_index], async, cancellationToken).ConfigureAwait(false);
            _position = 0;
            _length = 0;
            _length = await _cursor.ReadAsync(_buffer, async, cancellationToken).ConfigureAwait(false);
            if (_length > 0)
            {
                _hash.AppendData(_buffer, 0, _length);
                continue;
            }

            var hash = _hash.GetHashAndReset();
            if (segments[_index].Hash is { } expected && !hash.AsSpan().SequenceEqual(expected))
                throw new InvalidDataException("The hash of a segment of the ZPAQ archive does not match.");

            reader.ReturnCursor(_cursor);
            _cursor = null;
            _index++;
        }
    }

    private int Copy(Span<byte> buffer)
    {
        var length = Math.Min(buffer.Length, _length - _position);
        _buffer.AsSpan(_position, length).CopyTo(buffer);
        _position += length;
        return length;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _hash.Dispose();
            _cursor?.Dispose();
            _cursor = null;
        }

        base.Dispose(disposing);
    }
}
