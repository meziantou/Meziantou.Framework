using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Compression.Internals.IO;

/// <summary>
/// A forward-only, read-only stream: the derived classes implement <see cref="ReadCore"/>, and <see cref="ReadAsyncCore"/>
/// when they can read their source asynchronously. A read that finds invalid data fails the stream: the next reads throw
/// the same exception, instead of returning the data of a decoder whose state is undefined, or a normal end.
/// </summary>
internal abstract class ReadOnlyStreamBase : Stream
{
    private ExceptionDispatchInfo? _failure;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public sealed override int Read(Span<byte> buffer)
    {
        _failure?.Throw();
        try
        {
            return ReadCore(buffer);
        }
        catch (Exception ex) when (IsPermanentFailure(ex))
        {
            _failure = ExceptionDispatchInfo.Capture(ex);
            throw;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int ReadByte()
    {
        Span<byte> value = stackalloc byte[1];
        return Read(value) is 1 ? value[0] : -1;
    }

    public sealed override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _failure?.Throw();
        try
        {
            return await ReadAsyncCore(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsPermanentFailure(ex))
        {
            _failure = ExceptionDispatchInfo.Capture(ex);
            throw;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Reads the next bytes. The return value is 0 only at the end of the stream, or when <paramref name="buffer"/> is empty.</summary>
    protected abstract int ReadCore(Span<byte> buffer);

    /// <summary>Reads the next bytes. The default implementation reads the source synchronously.</summary>
    protected virtual ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken) => new(ReadCore(buffer.Span));

    /// <summary>Gets a value indicating whether an exception makes all the next reads fail: the data are invalid, or cannot be decoded.</summary>
    protected virtual bool IsPermanentFailure(Exception exception) => exception is InvalidDataException or EndOfStreamException or ArchivePasswordException or NotSupportedException;
}
