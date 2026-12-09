namespace Meziantou.Framework;

/// <summary>Copies an <see cref="InputSource"/> to the standard input of a process.</summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The cancellation token source has no timer and no linked token, so there is nothing to release.")]
internal sealed class ProcessInputPump
{
    private readonly CancellationTokenSource _cancellationTokenSource = new();

    public ProcessInputPump(InputSource inputSource, Stream inputStream)
    {
        // The wrapper, its clones and the commands of a pipeline share the source, and can be executed
        // several times, even concurrently. Read the source through a reader owned by this execution.
        inputSource = inputSource.OpenForExecution();

        // Reading some sources blocks or completes synchronously, such as a FileStream opened for synchronous
        // access or Console.In, so never read on the thread of the caller. Do not pass a cancellation token to
        // Task.Run: it would not run the delegate when the token is canceled before the delegate starts, and
        // the source would never be notified.
        var cancellationToken = _cancellationTokenSource.Token;
        Completion = Task.Run(() => PumpAsync(inputSource, inputStream, cancellationToken), CancellationToken.None);
    }

    /// <summary>Gets the task that completes once the source is notified and the standard input is closed.</summary>
    public Task Completion { get; }

    /// <summary>
    /// Stops the copy without waiting for it, so the source is released even if it has no data to give.
    /// This closes the standard input, which the process cannot tell apart from the end of the source, so
    /// it must be called only once the process has exited.
    /// </summary>
    public void Cancel()
    {
        if (Completion.IsCompleted)
            return;

        // Cancel runs the continuation of the pending operation inline, and closing the standard input can block
        _ = _cancellationTokenSource.CancelAsync();
    }

    private static async Task PumpAsync(InputSource inputSource, Stream inputStream, CancellationToken cancellationToken)
    {
        try
        {
            var buffer = new byte[4096];
            while (true)
            {
                var bytesRead = await inputSource.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (bytesRead <= 0)
                    break;

                if (!await TryWriteAsync(inputStream, buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false))
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            try
            {
                inputSource.NotifyProcessCompleted();
            }
            finally
            {
                await TryCloseAsync(inputStream).ConfigureAwait(false);
            }
        }
    }

    // A process that stops reading its standard input closes the pipe, so the remaining writes fail.
    // That is normal for commands such as head or grep -q, so treat it as the end of the input rather
    // than an error, matching how the output side treats the same failure.
    private static async ValueTask<bool> TryWriteAsync(Stream stream, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            await stream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);

            // The standard input of a process is a buffered stream on Windows. The next chunk of a live source may
            // come much later, or only after the process has answered this one.
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private static async ValueTask TryCloseAsync(Stream stream)
    {
        try
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
