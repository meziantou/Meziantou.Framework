using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.CompilerServices;
#if NET11_0_OR_GREATER
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
#endif
using Microsoft.Win32.SafeHandles;

namespace Meziantou.Framework;

/// <summary>
/// Represents a running process.
/// Resources are released automatically when the process exits.
/// Await to wait for exit and get a <see cref="ProcessResult"/>.
/// </summary>
public class ProcessInstance
{
    private static readonly TimeSpan InputPumpCancellationTimeout = TimeSpan.FromSeconds(1);

    private IProcessHandle? _process;
    private readonly ProcessInputPump? _inputPump;
    private readonly ProcessOutputPump _outputPump;
    private readonly CancellationTokenRegistration _cancellationRegistration;
    private readonly IDisposable? _processLimiter;
    private readonly ProcessValidationMode _validationMode;
    private readonly CancellationToken _cancellationToken;
    private readonly Activity? _activity;
    private readonly Task<ProcessCompletion> _processCompletionTask;
    private readonly string _processFileName;
    private readonly IReadOnlyList<string> _arguments;
    private readonly ProcessLogVerbosity _logVerbosity;
    private protected string ProcessFileName => _processFileName;
    private protected IReadOnlyList<string> Arguments => _arguments;
    private protected ProcessLogVerbosity LogVerbosity => _logVerbosity;
    private protected readonly Lock WaitTaskLock = new();
    private Task<ProcessResult>? _waitTask;

    internal ProcessInstance(ProcessExecution execution)
    {
        var process = execution.Process;
        _process = process;
        _inputPump = execution.InputPump;
        _outputPump = execution.OutputPump;
        _cancellationRegistration = execution.CancellationRegistration;
        _processLimiter = execution.ProcessLimiter;
        _validationMode = execution.ValidationMode;
        _cancellationToken = execution.CancellationToken;
        _activity = execution.Activity;
        _processFileName = execution.ProcessFileName;
        _arguments = execution.Arguments;
        _logVerbosity = execution.LogVerbosity;

        ProcessId = process.Id;
        StartDate = DateTimeOffset.UtcNow;
        _processCompletionTask = WaitForProcessExitAsync(process);
    }

    /// <summary>Gets the process ID.</summary>
    public int ProcessId { get; }

    /// <summary>Gets the time the process was started.</summary>
    public DateTimeOffset StartDate { get; }

    /// <summary>Gets the handle to the process. Returns <see langword="null"/> once the process has exited and resources were released.</summary>
    public SafeProcessHandle? UnsafeGetProcessHandle()
    {
        var process = _process;
        if (process is null)
            return null;

        return process.SafeProcessHandle;
    }

    /// <summary>Gets an awaiter that waits for the process to exit and returns the process result.</summary>
    public TaskAwaiter<ProcessResult> GetAwaiter() => GetAwaiterTask().GetAwaiter();

    /// <summary>Configures whether to marshal continuations back to the captured context.</summary>
    public ConfiguredTaskAwaitable<ProcessResult> ConfigureAwait(bool continueOnCapturedContext) => GetAwaiterTask().ConfigureAwait(continueOnCapturedContext);

    /// <summary>Configures how awaits on this instance are performed.</summary>
    public ConfiguredTaskAwaitable<ProcessResult> ConfigureAwait(ConfigureAwaitOptions options) => GetAwaiterTask().ConfigureAwait(options);

    /// <summary>Kills the process.</summary>
    public void Kill(bool entireProcessTree = true)
    {
        var process = _process;
        if (process is null)
            return;

        KillProcess(process, entireProcessTree);
    }

#if NET11_0_OR_GREATER
    /// <summary>Sends a signal to the process.</summary>
    [UnsupportedOSPlatform("ios")]
    [UnsupportedOSPlatform("tvos")]
    [SupportedOSPlatform("maccatalyst")]
    public bool Signal(PosixSignal signal)
    {
        var processHandle = UnsafeGetProcessHandle();
        if (processHandle is null)
            throw new InvalidOperationException("Cannot signal the process because the process safe handle is not available.");

        return processHandle.Signal(signal);
    }
#endif

    internal static void KillProcess(IProcessHandle process, bool entireProcessTree)
    {
        ArgumentNullException.ThrowIfNull(process);

        try
        {
            process.Kill(entireProcessTree);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private protected Task<ProcessResult> GetAwaiterTask()
    {
        if (_waitTask is not null)
            return _waitTask;

        lock (WaitTaskLock)
        {
            _waitTask ??= WaitForExitImplAsync();
        }

        return _waitTask;

        async Task<ProcessResult> WaitForExitImplAsync()
        {
            var processCompletion = await _processCompletionTask.ConfigureAwait(false);

            // The cancellation is decided once, when the process completes: a token canceled after that does not change
            // the result of a process that ran to completion. A canceled execution throws an OperationCanceledException,
            // even when a source or a target failed: the process was killed, which can make them fail.
            if (processCompletion.IsCanceled)
            {
                throw new OperationCanceledException(_cancellationToken);
            }

            if (processCompletion.InputStreamException is not null)
            {
                ExceptionDispatchInfo.Capture(processCompletion.InputStreamException).Throw();
            }

            if (processCompletion.OutputStreamException is not null)
            {
                ExceptionDispatchInfo.Capture(processCompletion.OutputStreamException).Throw();
            }

            var validationException = GetValidationException(processCompletion.ExitCode);
            if (validationException is not null)
            {
                throw validationException;
            }

            return CreateProcessResult(processCompletion.ExitCode, processCompletion.ExitDate);
        }
    }

    private ProcessExecutionException? GetValidationException(ProcessExitCode exitCode)
    {
        var messageContext = GetValidationMessageContext();

        if ((_validationMode & ProcessValidationMode.FailIfNonZeroExitCode) == ProcessValidationMode.FailIfNonZeroExitCode && !exitCode.IsSuccess)
        {
            return new ProcessExecutionException(exitCode, $"Process exited with code {exitCode}.{messageContext}");
        }

        if ((_validationMode & ProcessValidationMode.FailIfStdError) == ProcessValidationMode.FailIfStdError && _outputPump.HasStandardErrorOutput)
        {
            return new ProcessExecutionException($"Process wrote to standard error.{messageContext}");
        }

        return null;
    }

    private string GetValidationMessageContext()
    {
        var commandLine = ProcessCommandLineFormatter.Format(_processFileName, _arguments, _logVerbosity);
        if (string.IsNullOrEmpty(commandLine))
        {
            return string.Empty;
        }

        return $" Command: {commandLine}";
    }

    // Wait for process exit and dispose all resources (do not wait for user to await the instance)
    private async Task<ProcessCompletion> WaitForProcessExitAsync(IProcessHandle process)
    {
        Exception? inputStreamException = null;
        Exception? outputStreamException = null;
        var exitCode = default(ProcessExitCode);
        var exitDate = default(DateTimeOffset);
        var processExited = false;
        var isCanceled = false;

        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);

            // The id of the process can be reused once it has exited, so Signal and UnsafeGetProcessHandle must not use it
            // anymore, even while a background child keeps the redirected streams open. The handle is disposed below.
            _ = Interlocked.CompareExchange(ref _process, null, process);

            if (_inputPump is not null)
            {
                inputStreamException = await WaitForInputAsync(_inputPump, process).ConfigureAwait(false);
            }

            // A process can start a child that inherits its standard streams and outlives it. Killing the
            // process tree does not reach such a child once it is reparented, so the streams may only reach
            // their end when the child exits. Stop waiting for them once the execution is canceled.
            outputStreamException = await WaitForOutputAsync().ConfigureAwait(false);

            exitCode = new ProcessExitCode(process.ExitCode);
            exitDate = DateTimeOffset.UtcNow;
            isCanceled = _cancellationToken.IsCancellationRequested;
            processExited = true;
        }
        finally
        {
            _ = Interlocked.CompareExchange(ref _process, null, process);
            _cancellationRegistration.Dispose();

            // The input is still being copied only when the copy was abandoned. Nobody waits for the copy
            // anymore, so stop it: a source that has no data to give, such as the pipe of a process that is
            // still running, must not stay open, as its writer would wait for a reader forever.
            _inputPump?.Cancel();

            // Disposing the process closes the redirected streams, which ends the reads of an abandoned output
            process.Dispose();
            _processLimiter?.Dispose();

            var activity = _activity;
            if (activity is not null)
            {
                if (processExited)
                {
                    activity.SetTag("process.exit.code", (int)exitCode);

                    if (!isCanceled)
                    {
                        var validationException = GetValidationException(exitCode);
                        if (validationException is not null)
                        {
                            activity.SetStatus(ActivityStatusCode.Error, validationException.Message);
                        }
                    }
                }

                activity.Stop();
                activity.Dispose();
            }
        }

        return new ProcessCompletion(exitCode, exitDate, isCanceled, inputStreamException, outputStreamException);
    }

    private async Task<Exception?> WaitForInputAsync(ProcessInputPump inputPump, IProcessHandle process)
    {
        // A process that has exited reads no more input, and the source can wait for data forever, such as Console.In or
        // a ProcessPipe nobody writes to, so stop the copy. Wait for the pump to release the source, so the next execution
        // can use it, but not forever: a read of a source that ignores the cancellation, such as Console.In, never ends,
        // and the source then stays in use. The standard input is closed only now when the execution is canceled, so the
        // process could not take a canceled input for a complete one.
        // A fake process keeps its standard input after it exits, so the test can read it: wait for the whole source.
        if (_cancellationToken.IsCancellationRequested || process is SystemProcessFactory.SystemProcessHandle)
        {
            inputPump.Cancel();
            try
            {
                await inputPump.Completion.WaitAsync(InputPumpCancellationTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            inputPump.CloseInput();
            return inputPump.Exception;
        }

        try
        {
            await inputPump.Completion.WaitAsync(_cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            inputPump.Cancel();
            inputPump.CloseInput();
        }

        return inputPump.Exception;
    }

    private async Task<Exception?> WaitForOutputAsync()
    {
        var task = _outputPump.Completion;
        try
        {
            await task.WaitAsync(_cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            // The execution is canceled: the output written from now on is not delivered. The task ends once the process
            // is disposed, which closes the streams, or once a background child closes them. Nobody awaits it anymore, so
            // observe its exception to not raise TaskScheduler.UnobservedTaskException. A task that faulted before the
            // cancellation is not here: WaitAsync throws its exception rather than an OperationCanceledException.
            _outputPump.Abandon();
            _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private protected virtual ProcessResult CreateProcessResult(ProcessExitCode exitCode, DateTimeOffset exitDate)
    {
        return new ProcessResult(processId: ProcessId, exitCode: exitCode, startDate: StartDate, exitDate: exitDate, processFileName: _processFileName, arguments: _arguments, logVerbosity: _logVerbosity);
    }

    private sealed class ProcessCompletion
    {
        public ProcessCompletion(ProcessExitCode exitCode, DateTimeOffset exitDate, bool isCanceled, Exception? inputStreamException, Exception? outputStreamException)
        {
            ExitCode = exitCode;
            ExitDate = exitDate;
            IsCanceled = isCanceled;
            InputStreamException = inputStreamException;
            OutputStreamException = outputStreamException;
        }

        public bool IsCanceled { get; }

        public ProcessExitCode ExitCode { get; }

        public DateTimeOffset ExitDate { get; }

        public Exception? InputStreamException { get; }

        public Exception? OutputStreamException { get; }
    }
}
