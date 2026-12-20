namespace Meziantou.Framework;

/// <summary>Copies an <see cref="InputSource"/> to the standard input of a process.</summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The cancellation token source has no timer and no linked token, so there is nothing to release.")]
internal sealed class ProcessInputPump
{
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly Stream _inputStream;
    private readonly CancellationToken _executionCancellationToken;
    private Exception? _exception;

    /// <param name="inputSource">The source returned by <see cref="InputSource.OpenForExecution"/>. The pump calls its <see cref="InputSource.NotifyProcessCompleted"/> method once it stops reading it.</param>
    /// <param name="inputStream">The standard input of the process.</param>
    /// <param name="executionCancellationToken">The token that cancels the execution, and kills the process.</param>
    public ProcessInputPump(InputSource inputSource, Stream inputStream, CancellationToken executionCancellationToken)
    {
        _inputStream = inputStream;
        _executionCancellationToken = executionCancellationToken;

        // Reading some sources blocks or completes synchronously, such as a FileStream opened for synchronous
        // access or Console.In, so never read on the thread of the caller. Do not pass a cancellation token to
        // Task.Run: it would not run the delegate when the token is canceled before the delegate starts, and
        // the source would never be notified.
        var cancellationToken = _cancellationTokenSource.Token;
        Completion = Task.Run(() => PumpAsync(inputSource, cancellationToken), CancellationToken.None);
    }

    /// <summary>Gets the task that completes once the source is notified and the standard input is closed. It never faults: see <see cref="Exception"/>.</summary>
    public Task Completion { get; }

    /// <summary>
    /// Gets the exception thrown while reading the source, or <see langword="null"/>. It is set before the
    /// standard input is closed, so it is visible once the process has exited because its input ended.
    /// </summary>
    public Exception? Exception => Volatile.Read(ref _exception);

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

    /// <summary>Closes the standard input. Call it only once the process has exited.</summary>
    public void CloseInput()
    {
        TryClose(_inputStream);
    }

    private async Task PumpAsync(InputSource inputSource, CancellationToken cancellationToken)
    {
        try
        {
            var buffer = new byte[4096];
            while (true)
            {
                // A source that ignores the cancellation still ends the copy at the next read
                cancellationToken.ThrowIfCancellationRequested();
                var bytesRead = await inputSource.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (bytesRead <= 0)
                    break;

                if (!await TryWriteAsync(_inputStream, buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false))
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // The process sees the end of its input, as the consumer of a failed command in a shell pipeline does,
            // and the exception is thrown when the instance is awaited.
            SetException(ex);
        }
        finally
        {
            try
            {
                inputSource.NotifyProcessCompleted();
            }
            catch (Exception ex)
            {
                SetException(ex);
            }

            // When the execution is canceled, the source may have ended only because the cancellation stopped the
            // process that writes to it, and the process may not be killed yet: the processes of a pipeline are
            // killed one after the other. Closing the standard input would let it take a truncated input for a
            // complete one, so the instance closes it once the process has exited.
            if (!_executionCancellationToken.IsCancellationRequested)
            {
                TryClose(_inputStream);
            }
        }
    }

    private void SetException(Exception exception)
    {
        _ = Interlocked.CompareExchange(ref _exception, exception, comparand: null);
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

    private static void TryClose(Stream stream)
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
}
