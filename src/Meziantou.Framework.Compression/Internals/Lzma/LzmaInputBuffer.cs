using System.Buffers;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// A buffer over the compressed input that the range decoder reads without a bounds check per byte. The array always has
/// <see cref="Padding"/> readable bytes after <see cref="End"/>: a symbol reads at most one byte per bit it decodes, so a
/// symbol that starts at or before the end of the data never reads outside the array, and the decoder detects afterward
/// that it read past the end of the data. The containers (XZ, lzip) read their headers from the same buffer, so nothing the
/// codec does not consume is lost.
/// </summary>
/// <remarks>
/// The decoders never read the stream: they ask for the bytes of their next unit with <see cref="IsBuffered"/> before they
/// consume any of them. When the bytes are missing, they return to their caller, which calls <see cref="Fill"/> or
/// <see cref="FillAsync"/>, then the decoder again. The input is read only when the decoder cannot produce data without it.
/// </remarks>
internal sealed class LzmaInputBuffer : IDisposable
{
    /// <summary>The number of bytes after <see cref="End"/> that are always in the array (a symbol decodes at most 51 bits).</summary>
    public const int Padding = 64;

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly bool _isPooled;
    private byte[] _buffer;
    private long _discarded;
    private int _requested;
    private bool _isReading;
    private volatile bool _aborted;
    private bool _disposed;

    public LzmaInputBuffer(Stream stream, bool leaveOpen, int capacity = 1 << 16)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _buffer = ArrayPool<byte>.Shared.Rent(capacity + Padding);
        _isPooled = true;
        Array.Clear(_buffer);
    }

    /// <summary>Initializes a buffer that contains the whole input: the first <paramref name="length"/> bytes of an array that has <see cref="Padding"/> more bytes.</summary>
    public LzmaInputBuffer(byte[] buffer, int length)
    {
        _stream = Stream.Null;
        _leaveOpen = true;
        _buffer = buffer;
        _buffer.AsSpan(length, Padding).Clear();
        End = length;
        IsEndOfStream = true;
    }

    /// <summary>Gets the array that holds the data.</summary>
    public byte[] Buffer => _buffer;

    /// <summary>Gets or sets the position of the next byte to read.</summary>
    public int Position { get; set; }

    /// <summary>Gets the end of the data of the array.</summary>
    public int End { get; private set; }

    /// <summary>Gets a value indicating whether the stream has ended (the data of the array is the end of the input).</summary>
    public bool IsEndOfStream { get; private set; }

    /// <summary>Gets the position of the next byte to read, from the start of the input.</summary>
    public long TotalConsumed => _discarded + Position;

    /// <summary>Gets the number of buffered bytes.</summary>
    public int Available => End - Position;

    /// <summary>Gets the buffered bytes.</summary>
    public ReadOnlySpan<byte> AvailableSpan => _buffer.AsSpan(Position, Available);

    /// <summary>
    /// Gets a value indicating whether a decoder can read its next <paramref name="count"/> bytes: they are buffered, or the
    /// stream ended before them, and reading them throws. Otherwise, the next call to <see cref="Fill"/> or
    /// <see cref="FillAsync"/> reads them.
    /// </summary>
    public bool IsBuffered(int count)
    {
        if (End - Position >= count || IsEndOfStream)
            return true;

        _requested = count;
        return false;
    }

    /// <summary>Reads from the stream until the bytes that the last call to <see cref="IsBuffered"/> asked for are buffered, or the stream ends.</summary>
    public void Fill()
    {
        PrepareFill();
        while (Available < _requested && !IsEndOfStream)
        {
            EndRead(_stream.Read(_buffer, End, _buffer.Length - Padding - End));
        }
    }

    /// <summary>Reads asynchronously from the stream until the bytes that the last call to <see cref="IsBuffered"/> asked for are buffered, or the stream ends.</summary>
    public async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        PrepareFill();
        while (Available < _requested && !IsEndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read;
            _isReading = true;
            try
            {
                read = await _stream.ReadAsync(_buffer.AsMemory(End, _buffer.Length - Padding - End), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _isReading = false;
            }

            ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
            EndRead(read);
        }
    }

    /// <summary>Makes room in the array for the requested bytes.</summary>
    private void PrepareFill()
    {
        ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
        if (_isReading)
            throw new InvalidOperationException("Another read of the stream is pending.");

        var remaining = Available;
        if (_requested > _buffer.Length - Padding)
        {
            var newBuffer = ArrayPool<byte>.Shared.Rent(_requested + Padding);
            _buffer.AsSpan(Position, remaining).CopyTo(newBuffer);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = newBuffer;
        }
        else if (Position > 0)
        {
            _buffer.AsSpan(Position, remaining).CopyTo(_buffer);
        }

        _discarded += Position;
        Position = 0;
        End = remaining;
    }

    private void EndRead(int read)
    {
        if (read <= 0)
        {
            IsEndOfStream = true;
        }
        else
        {
            End += read;
        }

        // The bytes after the data are zeros: a decoder that reads them reads past the end of the data
        _buffer.AsSpan(End, Padding).Clear();
    }

    /// <summary>Moves to a position from the start of the input. The stream must be seekable, and the input starts at its position <paramref name="startOfInput"/>.</summary>
    public void Seek(long position, long startOfInput)
    {
        var offset = position - TotalConsumed;
        if (offset >= 0 && offset <= Available)
        {
            Position += (int)offset;
            return;
        }

        _stream.Position = startOfInput + position;
        _discarded = position;
        Position = 0;
        End = 0;
        IsEndOfStream = false;
    }

    /// <summary>Reads a buffered byte, or throws an <see cref="InvalidDataException"/> at the end of the data.</summary>
    public byte ReadByteOrThrow()
    {
        if (Position >= End)
            throw UnexpectedEnd();

        return _buffer[Position++];
    }

    /// <summary>
    /// Reads <paramref name="count"/> buffered bytes, or throws an <see cref="InvalidDataException"/> when the data end first.
    /// The bytes are valid until the next call to <see cref="Fill"/> or <see cref="FillAsync"/>.
    /// </summary>
    public ReadOnlySpan<byte> ReadExactly(int count)
    {
        if (Available < count)
            throw UnexpectedEnd();

        var result = _buffer.AsSpan(Position, count);
        Position += count;
        return result;
    }

    /// <summary>Makes the pending read and the next ones fail, without releasing the array: a decoder may be using it on another thread.</summary>
    public void Abort() => _aborted = true;

    private static InvalidDataException UnexpectedEnd() => new("Unexpected end of data.");

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;

            // A pending read still writes to the array when it completes: another user of the pool must not get it
            if (_isPooled && !_isReading)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
            }

            _buffer = [];
            Position = 0;
            End = 0;
        }

        if (!_leaveOpen)
        {
            _stream.Dispose();
        }
    }
}
