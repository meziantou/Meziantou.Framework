using System.Buffers;
using System.IO.Pipelines;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>
/// A pipe of bytes between two threads, whose ends can be completed at any time: <see cref="Pipe"/> does not allow to
/// complete the reader while another thread reads.
/// </summary>
internal sealed class WasiBytePipe
{
    private readonly Pipe _pipe = new(new PipeOptions(useSynchronizationContext: false));
    private readonly Lock _readerLock = new();
    private bool _isReading;
    private bool _isReadStarted;
    private bool _isReaderCompleted;

    /// <summary>Writes bytes, once the reader read most of the previous ones: returns false when the reader is completed.</summary>
    /// <exception cref="InvalidOperationException">The writer is completed.</exception>
    public async ValueTask<bool> WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        var result = await _pipe.Writer.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        return !result.IsCompleted;
    }

    /// <summary>Reads bytes: returns 0 at the end of the data. One read can run at a time.</summary>
    /// <exception cref="OperationCanceledException">The reader is completed during the read.</exception>
    /// <exception cref="InvalidOperationException">The reader is completed, or another read is running.</exception>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        lock (_readerLock)
        {
            if (_isReaderCompleted || _isReading)
                throw new InvalidOperationException("The reader is completed, or is reading");

            _isReading = true;
            _isReadStarted = true;
        }

        try
        {
            while (true)
            {
                var result = await _pipe.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                var data = result.Buffer;
                var count = (int)Math.Min(data.Length, buffer.Length);
                data.Slice(0, count).CopyTo(buffer.Span);
                _pipe.Reader.AdvanceTo(data.GetPosition(count));
                if (result.IsCanceled)
                    throw new OperationCanceledException("The reader is completed");

                if (count > 0 || result.IsCompleted || buffer.IsEmpty)
                    return count;
            }
        }
        finally
        {
            lock (_readerLock)
            {
                _isReading = false;
                if (_isReaderCompleted)
                {
                    _pipe.Reader.Complete();
                }
            }
        }
    }

    /// <summary>Ends the data: the reader reads the end once it read the bytes, or fails with the exception.</summary>
    public void CompleteWriter(Exception? exception = null) => _pipe.Writer.Complete(exception);

    /// <summary>
    /// Stops the reads. The memory of the pipe goes back to its pool, so a read that is running on another thread completes
    /// the pipe itself, once it does not use the memory anymore.
    /// </summary>
    public void CompleteReader()
    {
        lock (_readerLock)
        {
            CompleteReaderCore();
        }
    }

    /// <summary>Completes the reader when nothing read the pipe yet: the writer does not wait for a reader that will not come.</summary>
    public void CompleteReaderIfNotStarted()
    {
        lock (_readerLock)
        {
            if (!_isReadStarted)
            {
                CompleteReaderCore();
            }
        }
    }

    private void CompleteReaderCore()
    {
        if (_isReaderCompleted)
            return;

        _isReaderCompleted = true;
        if (_isReading)
        {
            _pipe.Reader.CancelPendingRead();
        }
        else
        {
            _pipe.Reader.Complete();
        }
    }
}

/// <summary>The reader of a <see cref="WasiBytePipe"/>, as a stream: disposing it completes the reader.</summary>
internal sealed class WasiBytePipeStream(WasiBytePipe pipe) : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => pipe.ReadAsync(buffer, cancellationToken);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            pipe.CompleteReader();
        }

        base.Dispose(disposing);
    }
}
