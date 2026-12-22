using System.Buffers;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Compression.Internals.IO;

/// <summary>
/// The compressed input of a decoder that can stop anywhere when it needs more data: the decoder reads the bytes of
/// <see cref="Buffer"/> from <see cref="Position"/> to <see cref="End"/>, and its stream then adds bytes, with a synchronous
/// or an asynchronous read.
/// </summary>
internal sealed class DecoderInputBuffer : IDisposable
{
    /// <summary>
    /// The number of bytes before <see cref="Position"/> that are kept when bytes are added: a decoder can move the position back
    /// to return the whole bytes of its bit buffer.
    /// </summary>
    public const int RetainedLength = 8;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The decoder owns it")]
    private readonly Stream _stream;
    private bool _isReading;
    private bool _disposed;

    public DecoderInputBuffer(Stream stream, int bufferSize)
    {
        _stream = stream;
        Buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
    }

    public byte[] Buffer { get; private set; }

    public int Position { get; set; }

    public int End { get; private set; }

    /// <summary>Gets a value indicating whether the stream has no more data: only the buffered data remain.</summary>
    public bool IsEndOfStream { get; private set; }

    /// <summary>Reads the stream once, and keeps the bytes that are not consumed.</summary>
    public void Fill()
    {
        BeginRead();
        int read;
        try
        {
            read = _stream.Read(Buffer, End, Buffer.Length - End);
        }
        finally
        {
            _isReading = false;
        }

        EndRead(read);
    }

    /// <summary>Reads the stream once, and keeps the bytes that are not consumed.</summary>
    public async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        BeginRead();
        int read;
        try
        {
            read = await _stream.ReadAsync(Buffer.AsMemory(End), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _isReading = false;
        }

        EndRead(read);
    }

    /// <summary>Drops the buffered bytes, to read other data from the stream.</summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Position = 0;
        End = 0;
        IsEndOfStream = false;
    }

    private void BeginRead()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_isReading)
            throw new InvalidOperationException("Another read of the stream is pending.");

        var start = Math.Max(0, Position - RetainedLength);
        var length = End - start;
        if (length == Buffer.Length)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(Buffer.Length * 2);
            Buffer.AsSpan(start, length).CopyTo(buffer);
            ArrayPool<byte>.Shared.Return(Buffer);
            Buffer = buffer;
        }
        else if (start > 0)
        {
            Buffer.AsSpan(start, length).CopyTo(Buffer);
        }

        Position -= start;
        End = length;
        _isReading = true;
    }

    private void EndRead(int read)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (read <= 0)
        {
            IsEndOfStream = true;
        }
        else
        {
            End += read;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Position = 0;
        End = 0;

        // A pending read still writes to the buffer when it completes: another user of the pool must not get it
        if (!_isReading)
        {
            ArrayPool<byte>.Shared.Return(Buffer);
        }

        Buffer = [];
    }
}
