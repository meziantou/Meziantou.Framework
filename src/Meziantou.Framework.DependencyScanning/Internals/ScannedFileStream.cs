using System.Buffers;
using Microsoft.Win32.SafeHandles;

namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>A read-only stream over a file of the physical disk, whose asynchronous operations complete synchronously.</summary>
/// <remarks>
/// A <see cref="FileStream"/> queues every asynchronous read of a regular file to the thread pool. Scanned files are small
/// and mostly in the file cache, so that costs several times more than the read itself. The files are scanned in parallel,
/// so a blocking read only holds the task that scans the file.
/// </remarks>
internal sealed class ScannedFileStream : Stream
{
    private const int BufferSize = 4096;

    private readonly SafeFileHandle _handle;
    private byte[]? _buffer;
    private long _bufferStart;
    private int _bufferLength;
    private long _position;
    private bool _disposed;

    private ScannedFileStream(SafeFileHandle handle)
    {
        _handle = handle;
    }

    public override bool CanRead => !_disposed;

    public override bool CanSeek => !_disposed;

    public override bool CanWrite => false;

    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return RandomAccess.GetLength(_handle);
        }
    }

    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _position;
        }
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    /// <summary>Opens a file for scanning. The stream of a file that cannot seek is a <see cref="FileStream"/>.</summary>
    public static Stream Open(string path)
    {
        if (IsEmptyOrSpecialFile(path))
            return new MemoryStream([], writable: false);

        SafeFileHandle? handle = null;
        try
        {
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Stream stream = CanSeekFile(handle) ? new ScannedFileStream(handle) : new FileStream(handle, FileAccess.Read);
            handle = null;
            return stream;
        }
        finally
        {
            handle?.Dispose();
        }

        static bool CanSeekFile(SafeFileHandle handle)
        {
            try
            {
                _ = RandomAccess.GetLength(handle);
                return true;
            }
            catch (NotSupportedException)
            {
                return false;
            }
        }
    }

    /// <summary>Determines, without opening it, whether a file is empty or is a special file of Unix, such as a named pipe, a socket or a device.</summary>
    /// <remarks>
    /// Opening a named pipe waits until another process writes to it, and .NET does not expose the type of the file. The
    /// length of a special file is 0, so there is nothing to read in the files this method finds, whatever they are.
    /// </remarks>
    public static bool IsEmptyOrSpecialFile(string path)
    {
        if (OperatingSystem.IsWindows())
            return false;

        try
        {
            // The length of a symbolic link is the one of its own content, not of its target
            var file = new FileInfo(path);
            if (file.LinkTarget is not null)
            {
                if (file.ResolveLinkTarget(returnFinalTarget: true) is not FileInfo target)
                    return false;

                file = target;
            }

            return file.Exists && file.Length is 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Opening the file reports the error
            return false;
        }
    }

    /// <summary>Gets whether the reads of a stream never wait for an asynchronous operation, so reading it synchronously costs nothing.</summary>
    public static bool ReadsSynchronously(Stream stream) => stream is ScannedFileStream || stream.GetType() == typeof(MemoryStream);

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        var offsetInBuffer = _position - _bufferStart;
        if (offsetInBuffer < 0 || offsetInBuffer >= _bufferLength)
        {
            if (buffer.Length >= BufferSize)
            {
                var read = RandomAccess.Read(_handle, buffer, _position);
                _position += read;
                return read;
            }

            _buffer ??= ArrayPool<byte>.Shared.Rent(BufferSize);
            _bufferLength = 0;
            _bufferLength = RandomAccess.Read(_handle, _buffer.AsSpan(0, BufferSize), _position);
            _bufferStart = _position;
            offsetInBuffer = 0;
        }

        var count = Math.Min(buffer.Length, _bufferLength - (int)offsetInBuffer);
        _buffer.AsSpan((int)offsetInBuffer, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<int>(cancellationToken);

        try
        {
            return new ValueTask<int>(Read(buffer.Span));
        }
        catch (Exception ex)
        {
            return ValueTask.FromException<int>(ex);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };

        if (position < 0)
            throw new IOException("Cannot seek before the beginning of the file.");

        Position = position;
        return position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _handle.Dispose();
            if (_buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = null;
            }
        }

        base.Dispose(disposing);
    }
}
