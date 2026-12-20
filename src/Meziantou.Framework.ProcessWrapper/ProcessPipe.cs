using System.IO.Pipelines;

namespace Meziantou.Framework;

public sealed class ProcessPipe
{
    private const long DefaultPauseWriterThreshold = 64 * 1024;

    private readonly Stream _inputStream;
    private readonly Stream _outputStream;
    private readonly Lock _stateLock = new();
    private readonly Lock _writerLock = new();
    private bool _isWriterDisposed;
    private bool _isReaderDisposed;
    private int _writerCount;

    public ProcessPipe(long? maxBufferSize = null)
    {
        if (maxBufferSize is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBufferSize), maxBufferSize, "Max buffer size must be greater than 0.");

        var pauseWriterThreshold = maxBufferSize ?? DefaultPauseWriterThreshold;
        var resumeWriterThreshold = Math.Max(1, pauseWriterThreshold / 2);

        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: pauseWriterThreshold, resumeWriterThreshold: resumeWriterThreshold, useSynchronizationContext: false));
        _inputStream = pipe.Reader.AsStream();
        _outputStream = pipe.Writer.AsStream();
    }

    public static implicit operator InputSource(ProcessPipe pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return InputSource.FromProcessPipe(pipe);
    }

    public static implicit operator OutputTarget(ProcessPipe pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return OutputTarget.ToProcessPipe(pipe);
    }

    internal int Read(byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ThrowIfReaderDisposed();

        var bytesRead = _inputStream.Read(buffer, 0, buffer.Length);
        if (bytesRead == 0)
        {
            DisposeReader();
        }

        return bytesRead;
    }

    internal async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ThrowIfReaderDisposed();

        var bytesRead = await _inputStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (bytesRead == 0)
        {
            DisposeReader();
        }

        return bytesRead;
    }

    internal void DisposeReader()
    {
        var shouldDispose = false;
        lock (_stateLock)
        {
            if (!_isReaderDisposed)
            {
                Volatile.Write(ref _isReaderDisposed, value: true);
                shouldDispose = true;
            }
        }

        if (shouldDispose)
        {
            _inputStream.Dispose();
        }
    }

    internal void Write(ReadOnlySpan<byte> buffer)
    {
        // Only serialize concurrent writers. This write blocks until the buffered data drops below
        // the pause threshold, so it must not hold the lock guarding the disposed flags: completing
        // the reader is what releases a paused writer, and DisposeReader needs that lock to run.
        lock (_writerLock)
        {
            ThrowIfWriterDisposed();

            // Once the reader is gone, the pipe silently discards what is written. Report it as a broken
            // pipe instead, so the process writing to this pipe can be stopped as a shell would do.
            ThrowIfBrokenPipe();
            _outputStream.Write(buffer);
            ThrowIfBrokenPipe();
        }
    }

    internal void DisposeWriter()
    {
        DisposeWriterCore();
    }

    /// <summary>Registers a stream that writes to the pipe. The pipe ends once every registered stream is released.</summary>
    internal void AcquireWriter()
    {
        lock (_stateLock)
        {
            if (!_isWriterDisposed)
            {
                _writerCount++;
            }
        }
    }

    internal void ReleaseWriter()
    {
        lock (_stateLock)
        {
            if (_writerCount == 0)
                return;

            _writerCount--;
            if (_writerCount > 0)
                return;
        }

        DisposeWriterCore();
    }

    private void ThrowIfWriterDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isWriterDisposed), this);
    }

    private void ThrowIfReaderDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isReaderDisposed), this);
    }

    private void ThrowIfBrokenPipe()
    {
        if (Volatile.Read(ref _isReaderDisposed))
            throw new ProcessPipeBrokenException();
    }

    private void DisposeWriterCore()
    {
        var shouldDispose = false;
        lock (_stateLock)
        {
            if (!_isWriterDisposed)
            {
                Volatile.Write(ref _isWriterDisposed, value: true);
                shouldDispose = true;
            }
        }

        if (shouldDispose)
        {
            // Wait for a write in progress, which would fail on a completed writer
            lock (_writerLock)
            {
                _outputStream.Dispose();
            }
        }
    }
}
