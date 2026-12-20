using System.Runtime.ExceptionServices;

namespace Meziantou.Framework;

/// <summary>Copies the standard output and the standard error of a process to their targets.</summary>
internal sealed class ProcessOutputPump
{
    private volatile bool _isAbandoned;
    private int _hasStandardErrorOutput;

    private ProcessOutputPump()
    {
    }

    /// <summary>Gets the task that completes once both streams reached their end and every target was notified.</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Gets a value indicating whether the process wrote to its standard error.</summary>
    public bool HasStandardErrorOutput => Volatile.Read(ref _hasStandardErrorOutput) != 0;

    /// <summary>
    /// Starts copying the streams. The targets are the ones returned by <see cref="OutputTarget.OpenForStream"/>: the pump
    /// sets their encoding, and notifies each of them once its stream ends.
    /// </summary>
    public static ProcessOutputPump Start(Stream? outputStream, Encoding outputEncoding, OutputTarget[] outputTargets, Stream? errorStream, Encoding errorEncoding, OutputTarget[] errorTargets)
    {
        var pump = new ProcessOutputPump();
        var outputTask = outputStream is null ? Task.CompletedTask : pump.PumpStreamAsync(outputStream, outputEncoding, outputTargets, isStandardError: false);
        var errorTask = errorStream is null ? Task.CompletedTask : pump.PumpStreamAsync(errorStream, errorEncoding, errorTargets, isStandardError: true);
        pump.Completion = Task.WhenAll(outputTask, errorTask);
        return pump;
    }

    /// <summary>
    /// Stops writing to the targets. The execution was canceled, and nobody waits for the output anymore: a
    /// background child of the process can keep the streams open long after the process has exited.
    /// </summary>
    public void Abandon()
    {
        _isAbandoned = true;
    }

    /// <summary>Notifies each target, even when one of them throws, and returns the first exception.</summary>
    public static Exception? NotifyProcessCompleted(OutputTarget[] targets)
    {
        Exception? exception = null;
        foreach (var target in targets)
        {
            try
            {
                target.NotifyProcessCompleted();
            }
            catch (Exception ex)
            {
                exception ??= ex;
            }
        }

        return exception;
    }

    private async Task PumpStreamAsync(Stream stream, Encoding encoding, OutputTarget[] targets, bool isStandardError)
    {
        foreach (var target in targets)
        {
            target.SetEncoding(encoding);
        }

        Exception? exception = null;
        try
        {
            var buffer = new byte[4096];
            while (true)
            {
                var bytesRead = await ReadBufferAsync(stream, buffer.AsMemory()).ConfigureAwait(false);
                if (bytesRead == 0)
                    break;

                if (_isAbandoned)
                {
                    // Nobody reads the output anymore. Close the stream, so the process that still writes to it gets a
                    // broken pipe instead of blocking once the buffer of the pipe is full.
                    TryCloseProcessOutput(stream);
                    break;
                }

                if (isStandardError)
                {
                    Volatile.Write(ref _hasStandardErrorOutput, 1);
                }

                if (!TryWriteToTargets(targets, buffer.AsSpan(0, bytesRead)) || _isAbandoned)
                {
                    // The process reading this output stopped reading it. Close the stream, so the
                    // process gets a broken pipe (EPIPE or SIGPIPE) on its next write, as in a shell.
                    TryCloseProcessOutput(stream);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            // A target failed, so the output is no longer read. Close the stream: a process that writes more than the
            // buffer of the pipe would otherwise block forever, and the exception would never be thrown.
            exception = ex;
            TryCloseProcessOutput(stream);
        }

        // Notify every target, even when one of them fails: the next process of a pipeline reads a ProcessPipe target,
        // and waits for the end of its input until the pipe is notified. Once the output is abandoned, the targets get
        // nothing more, not even the end of a line: they only release what they hold, such as the writer of a pipe.
        Exception? notificationException;
        if (_isAbandoned)
        {
            foreach (var target in targets)
            {
                target.Release();
            }

            notificationException = null;
        }
        else
        {
            notificationException = NotifyProcessCompleted(targets);
        }

        exception ??= notificationException;
        if (exception is not null)
        {
            ExceptionDispatchInfo.Throw(exception);
        }
    }

    private bool TryWriteToTargets(OutputTarget[] targets, ReadOnlySpan<byte> data)
    {
        try
        {
            foreach (var target in targets)
            {
                // A target can block for a long time, and the output can be abandoned meanwhile
                if (_isAbandoned)
                    break;

                target.Write(data);
            }

            return true;
        }
        catch (ProcessPipeBrokenException)
        {
            return false;
        }
    }

    private static void TryCloseProcessOutput(Stream stream)
    {
        try
        {
            stream.Dispose();
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static async ValueTask<int> ReadBufferAsync(Stream stream, Memory<byte> buffer)
    {
        try
        {
            return await stream.ReadAsync(buffer).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Match Process.AsyncStreamReader behavior and treat cancellation-related read failures as EOF.
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (ObjectDisposedException)
        {
            // The process handle was disposed, which closes the streams that are still read
            return 0;
        }
    }
}
