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
    private IProcessHandle? _process;
    private readonly ProcessInputPump? _inputPump;
    private readonly Task _outputStreamTask;
    private readonly CancellationTokenRegistration _cancellationRegistration;
    private readonly IDisposable? _processLimiter;
    private readonly ProcessValidationMode _validationMode;
    private readonly CancellationToken _cancellationToken;
    private readonly Func<bool> _hasStandardErrorOutput;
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

    internal ProcessInstance(IProcessHandle process, ProcessInputPump? inputPump, Task outputStreamTask, CancellationTokenRegistration cancellationRegistration, IDisposable? processLimiter, ProcessValidationMode validationMode, Func<bool> hasStandardErrorOutput, Activity? activity, string processFileName, IReadOnlyList<string> arguments, ProcessLogVerbosity logVerbosity, CancellationToken cancellationToken)
    {
        _process = process;
        _inputPump = inputPump;
        _outputStreamTask = outputStreamTask;
        _cancellationRegistration = cancellationRegistration;
        _processLimiter = processLimiter;
        _validationMode = validationMode;
        _cancellationToken = cancellationToken;
        _hasStandardErrorOutput = hasStandardErrorOutput;
        _activity = activity;
        _processFileName = processFileName ?? throw new ArgumentNullException(nameof(processFileName));
        _arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));
        _logVerbosity = logVerbosity;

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
            if (processCompletion.InputStreamException is not null)
            {
                ExceptionDispatchInfo.Capture(processCompletion.InputStreamException).Throw();
            }

            if (processCompletion.OutputStreamException is not null)
            {
                ExceptionDispatchInfo.Capture(processCompletion.OutputStreamException).Throw();
            }

            _cancellationToken.ThrowIfCancellationRequested();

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

        if ((_validationMode & ProcessValidationMode.FailIfStdError) == ProcessValidationMode.FailIfStdError && _hasStandardErrorOutput())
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

        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);

            // A process can start a child that inherits its standard streams and outlives it. Killing the
            // process tree does not reach such a child once it is reparented, so the streams may only reach
            // their end when the child exits. Stop waiting for them once the execution is canceled.
            if (_inputPump is not null)
            {
                inputStreamException = await WaitForStreamTaskAsync(_inputPump.Completion, _cancellationToken).ConfigureAwait(false);
            }

            outputStreamException = await WaitForStreamTaskAsync(_outputStreamTask, _cancellationToken).ConfigureAwait(false);

            exitCode = new ProcessExitCode(process.ExitCode);
            exitDate = DateTimeOffset.UtcNow;
            processExited = true;
        }
        finally
        {
            _cancellationRegistration.Dispose();

            // The input is still being copied only when the execution is canceled. Nobody waits for the copy
            // anymore, so stop it: a source that has no data to give, such as the pipe of a process that is
            // still running, must not stay open, as its writer would wait for a reader forever.
            _inputPump?.Cancel();
            process.Dispose();
            _processLimiter?.Dispose();

            if (ReferenceEquals(_process, process))
            {
                _process = null;
            }

            var activity = _activity;
            if (activity is not null)
            {
                if (processExited)
                {
                    activity.SetTag("process.exit.code", (int)exitCode);

                    if (!_cancellationToken.IsCancellationRequested)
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

        return new ProcessCompletion(exitCode, exitDate, inputStreamException, outputStreamException);
    }

    private static async Task<Exception?> WaitForStreamTaskAsync(Task task, CancellationToken cancellationToken)
    {
        try
        {
            await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !task.IsCompleted)
        {
            // The task ends when the process is disposed, which closes the streams. Nobody awaits it
            // anymore, so observe its exception to not raise TaskScheduler.UnobservedTaskException.
            _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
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
        public ProcessCompletion(ProcessExitCode exitCode, DateTimeOffset exitDate, Exception? inputStreamException, Exception? outputStreamException)
        {
            ExitCode = exitCode;
            ExitDate = exitDate;
            InputStreamException = inputStreamException;
            OutputStreamException = outputStreamException;
        }

        public ProcessExitCode ExitCode { get; }

        public DateTimeOffset ExitDate { get; }

        public Exception? InputStreamException { get; }

        public Exception? OutputStreamException { get; }
    }
}
