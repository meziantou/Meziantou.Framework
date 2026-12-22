using System.Buffers;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Compression.Internals.IO;

/// <summary>
/// The compressed input of a decompression stream. The decoders read it synchronously; <see cref="FillAsync"/> reads the
/// base stream asynchronously before a decoder needs the data, so that an asynchronous read of the decompression stream
/// never reads the base stream synchronously. A decoder must ask for data only when it cannot produce output without them:
/// on a connection that stays open, waiting for more would block the data that are already decoded.
/// </summary>
[SuppressMessage("Design", "MA0182:Avoid unused internal types", Justification = "Shared by the decoders that read a Stream, whichever they are")]
internal sealed class PrefetchingReadStream : ReadOnlyStreamBase
{
    private const int DefaultBufferSize = 1 << 16;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The stream does not own it")]
    private readonly Stream _stream;
    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
    private int _position;
    private int _end;
    private bool _endOfStream;
    private bool _isReading;
    private bool _disposed;

    public PrefetchingReadStream(Stream stream)
    {
        _stream = stream;
    }

    /// <summary>Gets the number of bytes that can be read without reading the base stream.</summary>
    public int Available => _end - _position;

    /// <summary>Gets a value indicating whether the base stream has no more data: only the buffered data remain.</summary>
    public bool IsEndOfStream => _endOfStream;

    /// <summary>Reads the base stream asynchronously until at least <paramref name="minimum"/> bytes are buffered, or until its end.</summary>
    /// <returns><see langword="true"/> when at least <paramref name="minimum"/> bytes are buffered; <see langword="false"/> when the base stream ends first.</returns>
    public async ValueTask<bool> FillAsync(int minimum, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_isReading)
            throw new InvalidOperationException("Another read of the stream is pending.");

        while (Available < minimum && !_endOfStream)
        {
            Compact(minimum);
            int read;
            _isReading = true;
            try
            {
                read = await _stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _isReading = false;
            }

            ObjectDisposedException.ThrowIf(_disposed, this);
            if (read <= 0)
            {
                _endOfStream = true;
            }
            else
            {
                _end += read;
            }
        }

        return Available >= minimum;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        if (_position < _end)
        {
            var count = Math.Min(buffer.Length, _end - _position);
            _buffer.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        if (_endOfStream)
            return 0;

        var read = _stream.Read(buffer);
        if (read <= 0)
        {
            _endOfStream = true;
            return 0;
        }

        return read;
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.IsEmpty)
            return 0;

        await FillAsync(1, cancellationToken).ConfigureAwait(false);
        var count = Math.Min(buffer.Length, Available);
        _buffer.AsSpan(_position, count).CopyTo(buffer.Span);
        _position += count;
        return count;
    }

    /// <summary>Moves the buffered data to the start of a buffer that can hold <paramref name="minimum"/> bytes.</summary>
    private void Compact(int minimum)
    {
        var available = Available;
        if (minimum > _buffer.Length)
        {
            var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Max(minimum, Math.Min(Array.MaxLength, _buffer.Length * 2L)));
            _buffer.AsSpan(_position, available).CopyTo(buffer);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = buffer;
        }
        else if (_position > 0)
        {
            _buffer.AsSpan(_position, available).CopyTo(_buffer);
        }

        _position = 0;
        _end = available;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _position = 0;
            _end = 0;

            // A pending read still writes to the buffer when it completes: another user of the pool must not get it
            if (!_isReading)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
            }

            _buffer = [];
        }

        base.Dispose(disposing);
    }
}
