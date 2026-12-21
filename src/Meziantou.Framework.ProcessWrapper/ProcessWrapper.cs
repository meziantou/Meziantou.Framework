using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Meziantou.Framework.Unix.ControlGroups;
using Meziantou.Framework.Win32;

namespace Meziantou.Framework;

/// <summary>
/// Fluent builder for configuring and running processes.
/// Every <c>With*</c> method mutates the current instance with the replaced value.
/// Every <c>Add*</c> method mutates the current instance with the appended value.
/// </summary>
public sealed class ProcessWrapper
{
    private static IProcessFactory s_defaultProcessFactory = SystemProcessFactory.Instance;
    private static int s_defaultLogVerbosity = (int)ProcessLogVerbosity.IncludeProcessPath;
    private static readonly Lock DefaultInterceptorsLock = new();
    private static ImmutableArray<IProcessWrapperInterceptor> s_defaultProcessWrapperInterceptors = [];
    private static ImmutableArray<IProcessStartInfoInterceptor> s_defaultProcessStartInfoInterceptors = [];
    private IProcessFactory? _processFactory;
    private ImmutableArray<IProcessWrapperInterceptor> _processWrapperInterceptors;
    private ImmutableArray<IProcessStartInfoInterceptor> _processStartInfoInterceptors;
    private readonly ProcessStartInfo _startInfo;
    private ProcessValidationMode _validationMode;
    private ProcessLogVerbosity _logVerbosity;
    private ImmutableArray<OutputTarget> _outputTargets;
    private ImmutableArray<OutputTarget> _errorTargets;
    private InputSource? _inputSource;
    private ProcessLimits? _limits;
    private bool _searchExecutableInWorkingDirectory;
    private Action<JobObject>? _windowsJobObjectConfiguration;
    private Action<CGroup2>? _linuxControlGroupConfiguration;
    private bool _validationModeConfigured;
    private int? _maxLineLength;

    private ProcessWrapper(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        _startInfo = CreateStartInfo(fileName);
        _validationMode = ProcessValidationMode.FailIfNonZeroExitCode;
        _logVerbosity = DefaultLogVerbosity;
        _outputTargets = [];
        _errorTargets = [];
        _processWrapperInterceptors = [];
        _processStartInfoInterceptors = [];
    }

    private ProcessWrapper(ProcessWrapper other)
    {
        ArgumentNullException.ThrowIfNull(other);

        _startInfo = CloneStartInfo(other._startInfo);
        _validationMode = other._validationMode;
        _logVerbosity = other._logVerbosity;
        _outputTargets = other._outputTargets;
        _errorTargets = other._errorTargets;
        _inputSource = other._inputSource;
        _limits = other._limits;
        _searchExecutableInWorkingDirectory = other._searchExecutableInWorkingDirectory;
        _windowsJobObjectConfiguration = other._windowsJobObjectConfiguration;
        _linuxControlGroupConfiguration = other._linuxControlGroupConfiguration;
        _validationModeConfigured = other._validationModeConfigured;
        _maxLineLength = other._maxLineLength;
        _processFactory = other._processFactory;
        _processWrapperInterceptors = other._processWrapperInterceptors;
        _processStartInfoInterceptors = other._processStartInfoInterceptors;
    }

    /// <summary>Gets or sets the default process factory used to create process handles.</summary>
    public static IProcessFactory DefaultProcessFactory
    {
        get => Volatile.Read(ref s_defaultProcessFactory);
        set => s_defaultProcessFactory = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets or sets the default verbosity used in process validation messages and process result string formatting.</summary>
    public static ProcessLogVerbosity DefaultLogVerbosity
    {
        get => (ProcessLogVerbosity)Volatile.Read(ref s_defaultLogVerbosity);
        set => Volatile.Write(ref s_defaultLogVerbosity, (int)value);
    }

    /// <summary>Adds a global process-wrapper interceptor.</summary>
    /// <remarks>Dispose the returned registration to remove the interceptor.</remarks>
    public static IDisposable AddInterceptor(IProcessWrapperInterceptor interceptor)
    {
        ArgumentNullException.ThrowIfNull(interceptor);

        lock (DefaultInterceptorsLock)
        {
            s_defaultProcessWrapperInterceptors = s_defaultProcessWrapperInterceptors.Add(interceptor);
        }

        return new DefaultProcessWrapperInterceptorRegistration(interceptor);
    }

    /// <summary>Adds a global process-start-info interceptor.</summary>
    /// <remarks>Dispose the returned registration to remove the interceptor.</remarks>
    public static IDisposable AddInterceptor(IProcessStartInfoInterceptor interceptor)
    {
        ArgumentNullException.ThrowIfNull(interceptor);

        lock (DefaultInterceptorsLock)
        {
            s_defaultProcessStartInfoInterceptors = s_defaultProcessStartInfoInterceptors.Add(interceptor);
        }

        return new DefaultProcessStartInfoInterceptorRegistration(interceptor);
    }

    private static ProcessStartInfo CreateStartInfo(string fileName)
    {
        return new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            ErrorDialog = false,
        };
    }

    private static ProcessStartInfo CloneStartInfo(ProcessStartInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var startInfo = CreateStartInfo(source.FileName);
        startInfo.WorkingDirectory = source.WorkingDirectory;
        startInfo.StandardOutputEncoding = source.StandardOutputEncoding;
        startInfo.StandardErrorEncoding = source.StandardErrorEncoding;

        foreach (var argument in source.ArgumentList)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in source.Environment)
        {
            startInfo.Environment[name] = value;
        }

        CopyWindowsStartInfoCredentials(source, startInfo);
#if NET11_0_OR_GREATER
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
        {
            startInfo.KillOnParentExit = source.KillOnParentExit;
        }

        startInfo.StartDetached = source.StartDetached;

        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            startInfo.StartSuspended = source.StartSuspended;
        }
#endif

        return startInfo;
    }

    private static void CopyWindowsStartInfoCredentials(ProcessStartInfo source, ProcessStartInfo destination)
    {
        if (!OperatingSystem.IsWindows())
            return;

        destination.UserName = source.UserName;
        destination.Domain = source.Domain;
        destination.PasswordInClearText = source.PasswordInClearText;
        destination.Password = source.Password?.Copy();
        destination.LoadUserProfile = source.LoadUserProfile;
        destination.UseCredentialsForNetworkingOnly = source.UseCredentialsForNetworkingOnly;
    }

    /// <summary>Creates a new <see cref="ProcessWrapper"/> for the specified executable.</summary>
    /// <remarks>
    /// On Windows, a batch file (<c>.bat</c>, <c>.cmd</c>), including one that a bare name such as <c>npm</c> finds through
    /// <c>PATHEXT</c>, runs through cmd.exe with its arguments escaped, so that cmd.exe does not interpret <c>&amp;</c>, <c>|</c>,
    /// <c>%variable%</c>, ... An argument that contains a line break or a null character cannot be passed to a batch file:
    /// starting it throws an <see cref="ArgumentException"/>. Starting a batch file that has arguments with
    /// <see cref="ProcessStartInfo.UseShellExecute"/>, which a start-info interceptor can set, throws an <see cref="InvalidOperationException"/>:
    /// the shell receives a command line, so the arguments cannot be escaped.
    /// </remarks>
    public static ProcessWrapper Create(string fileName) => new(fileName);

    /// <summary>Creates a pipeline between 2 commands.</summary>
    public static ProcessPipeline operator |(ProcessWrapper left, ProcessWrapper right) => ProcessPipeline.Create(left, right);

    /// <summary>Returns the command line representation of this process configuration.</summary>
    /// <remarks>
    /// The executable path and the arguments are always included, regardless of the verbosity set by
    /// <see cref="WithLogVerbosity(ProcessLogVerbosity)"/>. Use <see cref="ProcessResult.ToString()"/> or the
    /// message of <see cref="ProcessExecutionException"/> when the rendering has to honor that verbosity, for
    /// example to keep a secret passed as an argument out of the logs.
    /// </remarks>
    public override string ToString()
    {
        return ProcessCommandLineFormatter.Format(_startInfo.FileName, _startInfo.ArgumentList);
    }

    /// <summary>Sets the arguments for the process, replacing any previously set arguments.</summary>
    public ProcessWrapper WithArguments(params string[] arguments)
    {
        _startInfo.ArgumentList.Clear();
        foreach (var argument in arguments)
        {
            _startInfo.ArgumentList.Add(argument);
        }

        return this;
    }

    /// <summary>Sets the arguments for the process, replacing any previously set arguments.</summary>
    [OverloadResolutionPriority(-1)]
    public ProcessWrapper WithArguments(params ReadOnlySpan<string> arguments)
    {
        _startInfo.ArgumentList.Clear();
        foreach (var argument in arguments)
        {
            _startInfo.ArgumentList.Add(argument);
        }

        return this;
    }

    /// <summary>Sets the arguments for the process, replacing any previously set arguments.</summary>
    public ProcessWrapper WithArguments(IEnumerable<string> arguments)
    {
        _startInfo.ArgumentList.Clear();
        foreach (var argument in arguments)
        {
            _startInfo.ArgumentList.Add(argument);
        }

        return this;
    }

    /// <summary>Sets the working directory for the process.</summary>
    public ProcessWrapper WithWorkingDirectory(string workingDirectory)
    {
        _startInfo.WorkingDirectory = workingDirectory;
        return this;
    }

    /// <summary>Also looks for the executable in the working directory, before the directories listed in <c>PATH</c>.</summary>
    /// <remarks>
    /// <para>
    /// Windows resolves a bare executable name against the current directory before <c>PATH</c>, so this is the
    /// native behavior there. POSIX shells deliberately do not.
    /// </para>
    /// <para>
    /// It is nevertheless disabled by default on every platform, Windows included, for security reasons: a file
    /// sitting in the working directory would otherwise take precedence over the command <c>PATH</c> resolves for
    /// the same name, letting an untrusted working directory substitute its own executable for the intended one.
    /// Only enable it when the working directory is trusted.
    /// </para>
    /// </remarks>
    public ProcessWrapper WithSearchWorkingDirectory(bool searchWorkingDirectory = true)
    {
        _searchExecutableInWorkingDirectory = searchWorkingDirectory;
        return this;
    }

    /// <summary>Sets alternate Windows credentials used to start the process.</summary>
    /// <remarks><paramref name="userName"/> can be in the <c>user@domain</c> format when <paramref name="domain"/> is not set.</remarks>
    [SupportedOSPlatform("windows")]
    public ProcessWrapper WithCredentials(string userName, string passwordInClearText, string? domain = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentNullException.ThrowIfNull(passwordInClearText);

        _startInfo.UserName = userName;
        _startInfo.Domain = domain;
        _startInfo.PasswordInClearText = passwordInClearText;
        _startInfo.Password = null;
        return this;
    }

    /// <summary>Sets alternate Windows credentials used to start the process.</summary>
    /// <remarks><paramref name="userName"/> can be in the <c>user@domain</c> format when <paramref name="domain"/> is not set.</remarks>
    [SupportedOSPlatform("windows")]
    public ProcessWrapper WithCredentials(string userName, SecureString password, string? domain = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentNullException.ThrowIfNull(password);

        _startInfo.UserName = userName;
        _startInfo.Domain = domain;
        _startInfo.Password = password.Copy();
        _startInfo.PasswordInClearText = null;
        return this;
    }

    /// <summary>Sets whether to use <c>LOGON_NETCREDENTIALS_ONLY</c> when starting the process on Windows.</summary>
    /// <remarks>When enabled, this behaves similarly to <c>runas /netonly</c>.</remarks>
    [SupportedOSPlatform("windows")]
    public ProcessWrapper WithUseCredentialsForNetworkingOnly(bool useCredentialsForNetworkingOnly = true)
    {
        _startInfo.UseCredentialsForNetworkingOnly = useCredentialsForNetworkingOnly;
        return this;
    }

#if NET11_0_OR_GREATER
    /// <summary>Sets whether the child process should be killed when the parent process exits.</summary>
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("android")]
    public ProcessWrapper WithKillOnParentExit(bool killOnParentExit = true)
    {
        _startInfo.KillOnParentExit = killOnParentExit;
        return this;
    }

    /// <summary>Sets whether the child process should be detached from the parent process.</summary>
    public ProcessWrapper WithStartDetached(bool startDetached = true)
    {
        _startInfo.StartDetached = startDetached;
        return this;
    }

    /// <summary>Sets whether the child process should start in a suspended state.</summary>
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    public ProcessWrapper WithStartSuspended(bool startSuspended = true)
    {
        _startInfo.StartSuspended = startSuspended;
        return this;
    }
#endif

    /// <summary>Configures environment variables using a callback. Accumulates with previous calls.</summary>
    public ProcessWrapper WithEnvironmentVariables(Action<ProcessWrapperEnvironmentVariables> configure)
    {
        var builder = new ProcessWrapperEnvironmentVariables(_startInfo.Environment);
        configure(builder);

        return this;
    }

    /// <summary>Configures environment variables from a dictionary. A null value removes the variable. Accumulates with previous calls.</summary>
    public ProcessWrapper WithEnvironmentVariables(IReadOnlyDictionary<string, string?> variables)
    {
        foreach (var (name, value) in variables)
        {
            if (value is null)
            {
                _startInfo.Environment.Remove(name);
            }
            else
            {
                _startInfo.Environment[name] = value;
            }
        }

        return this;
    }

    /// <summary>Sets process validation rules.</summary>
    public ProcessWrapper WithValidation(ProcessValidationMode mode)
    {
        _validationMode = mode;
        _validationModeConfigured = true;
        return this;
    }

    /// <summary>Sets the verbosity used in process validation messages and process result string formatting.</summary>
    public ProcessWrapper WithLogVerbosity(ProcessLogVerbosity verbosity)
    {
        _logVerbosity = verbosity;
        return this;
    }

    /// <summary>Sets the process factory for this process wrapper instance.</summary>
    public ProcessWrapper WithProcessFactory(IProcessFactory processFactory)
    {
        _processFactory = processFactory ?? throw new ArgumentNullException(nameof(processFactory));
        return this;
    }

    /// <summary>Sets the process-wrapper interceptor for this process wrapper instance.</summary>
    public ProcessWrapper WithInterceptor(IProcessWrapperInterceptor interceptor)
    {
        ArgumentNullException.ThrowIfNull(interceptor);
        _processWrapperInterceptors = [interceptor];
        return this;
    }

    /// <summary>Sets the process-start-info interceptor for this process wrapper instance.</summary>
    public ProcessWrapper WithInterceptor(IProcessStartInfoInterceptor interceptor)
    {
        ArgumentNullException.ThrowIfNull(interceptor);
        _processStartInfoInterceptors = [interceptor];
        return this;
    }

    /// <summary>Sets the encoding used to decode standard output.</summary>
    public ProcessWrapper WithOutputEncoding(Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        _startInfo.StandardOutputEncoding = encoding;
        return this;
    }

    /// <summary>Sets the encoding used to decode standard error.</summary>
    public ProcessWrapper WithErrorEncoding(Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        _startInfo.StandardErrorEncoding = encoding;
        return this;
    }

    /// <summary>Sets the maximum number of characters of a line that the line targets receive, for standard output and standard error.</summary>
    /// <param name="maxLineLength">The maximum number of characters of a line, or <see langword="null"/> for no limit (the default).</param>
    /// <remarks>
    /// <para>
    /// The line targets (<see cref="OutputTarget.ToTextDelegate(Action{string})"/>, <see cref="OutputTarget.ToTextWriter(TextWriter)"/>,
    /// <see cref="OutputTarget.ToProcessOutputCollection(ProcessOutputCollection)"/>, and the output of <see cref="ExecuteBufferedAsync(CancellationToken)"/>)
    /// buffer a line until its line break. Without a limit, a process that writes text without a line break makes the current
    /// process buffer all of it. With a limit, a longer line is received as several lines of at most <paramref name="maxLineLength"/>
    /// characters, as soon as it exceeds the limit. The two halves of a surrogate pair stay on the same line when the limit is greater than 1.
    /// </para>
    /// <para>
    /// The limit does not apply to the other targets: <see cref="OutputTarget.ToStringBuilder(StringBuilder)"/> receives the whole text,
    /// and the byte targets receive the bytes.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxLineLength"/> is zero or negative.</exception>
    public ProcessWrapper WithMaxLineLength(int? maxLineLength)
    {
        if (maxLineLength is not null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLineLength.Value, nameof(maxLineLength));
        }

        _maxLineLength = maxLineLength;
        return this;
    }

    /// <summary>Sets the process limits, replacing previously configured limits.</summary>
    public ProcessWrapper WithLimits(ProcessLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        _limits = limits;
        return this;
    }

    /// <summary>Configures process limits. Accumulates with previous calls.</summary>
    public ProcessWrapper WithLimits(Action<ProcessLimits> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        _limits ??= new ProcessLimits();
        configure(_limits);
        return this;
    }

    /// <summary>Configures the Windows Job Object used to apply process limits.</summary>
    /// <remarks>
    /// The limits configured with <see cref="WithLimits(ProcessLimits)"/> are added to the ones that <paramref name="configure"/> sets,
    /// even when it calls <see cref="JobObject.SetLimits(JobObjectLimits)"/>. When <paramref name="configure"/> sets a limit that
    /// <see cref="ProcessLimits"/> also sets (<see cref="JobObjectLimits.JobMemoryLimit"/>, <see cref="JobObjectLimits.ActiveProcessLimit"/>,
    /// or the CPU rate), the value of <paramref name="configure"/> is kept.
    /// </remarks>
    public ProcessWrapper WithWindowsJobObject(Action<JobObject> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _windowsJobObjectConfiguration = configure;
        return this;
    }

    /// <summary>Configures the Linux cgroup used to apply process limits.</summary>
    public ProcessWrapper WithLinuxControlGroup(Action<CGroup2> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _linuxControlGroupConfiguration = configure;
        return this;
    }

    /// <summary>Replaces all output stream handlers with the specified targets.</summary>
    public ProcessWrapper WithOutputStream(params ReadOnlySpan<OutputTarget> targets)
    {
        _outputTargets = CreateOutputTargets(targets, ProcessOutputType.StandardOutput, nameof(targets));
        return this;
    }

    /// <summary>Adds additional output stream handlers.</summary>
    public ProcessWrapper AddOutputStream(params ReadOnlySpan<OutputTarget> targets)
    {
        var outputTargets = CreateOutputTargets(targets, ProcessOutputType.StandardOutput, nameof(targets));
        _outputTargets = AddToImmutableArray(_outputTargets, outputTargets);
        return this;
    }

    /// <summary>Replaces all error stream handlers with the specified targets.</summary>
    public ProcessWrapper WithErrorStream(params ReadOnlySpan<OutputTarget> targets)
    {
        _errorTargets = CreateOutputTargets(targets, ProcessOutputType.StandardError, nameof(targets));
        return this;
    }

    /// <summary>Adds additional error stream handlers.</summary>
    public ProcessWrapper AddErrorStream(params ReadOnlySpan<OutputTarget> targets)
    {
        var errorTargets = CreateOutputTargets(targets, ProcessOutputType.StandardError, nameof(targets));
        _errorTargets = AddToImmutableArray(_errorTargets, errorTargets);
        return this;
    }

    /// <summary>Sets the input stream to the specified input source.</summary>
    public ProcessWrapper WithInputStream(InputSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _inputSource = source;
        return this;
    }

    internal bool HasInputSource => _inputSource is not null;

    internal ProcessWrapper Clone()
    {
        return new ProcessWrapper(this);
    }

    /// <summary>
    /// Starts the process and returns a <see cref="ProcessInstance"/> immediately.
    /// Await the returned instance to wait for the process to exit and get a <see cref="ProcessResult"/>.
    /// Use <see cref="ProcessInstance.Kill(bool)"/> to stop the process explicitly.
    /// </summary>
    public ProcessInstance ExecuteAsync(CancellationToken cancellationToken = default)
    {
        ApplyProcessWrapperInterceptors();
        return StartProcess(_outputTargets, _errorTargets, static execution => new ProcessInstance(execution), cancellationToken);
    }

    /// <summary>
    /// Starts the process with output buffering and returns a <see cref="BufferedProcessInstance"/> immediately.
    /// Await the returned instance to wait for the process to exit and get a <see cref="BufferedProcessResult"/>.
    /// Use <see cref="ProcessInstance.Kill(bool)"/> to stop the process explicitly.
    /// </summary>
    public BufferedProcessInstance ExecuteBufferedAsync(CancellationToken cancellationToken = default)
    {
        ApplyProcessWrapperInterceptors();
        var output = new ProcessOutputCollection();

        var outputTargets = _outputTargets.Add(OutputTarget.ToProcessOutputCollection(output).ForOutputType(ProcessOutputType.StandardOutput));
        var errorTargets = _errorTargets.Add(OutputTarget.ToProcessOutputCollection(output).ForOutputType(ProcessOutputType.StandardError));

        return StartProcess(outputTargets, errorTargets, execution => new BufferedProcessInstance(execution, output), cancellationToken);
    }

#if NET11_0_OR_GREATER
    /// <summary>Starts the process without tracking it and returns its process ID.</summary>
    [UnsupportedOSPlatform("ios")]
    [UnsupportedOSPlatform("tvos")]
    [SupportedOSPlatform("maccatalyst")]
    public int StartAndForget()
    {
        ApplyProcessWrapperInterceptors();

        if (!_outputTargets.IsEmpty)
            throw new InvalidOperationException("Output streams cannot be configured when starting a process without tracking it.");

        if (!_errorTargets.IsEmpty)
            throw new InvalidOperationException("Error streams cannot be configured when starting a process without tracking it.");

        if (_inputSource is not null)
            throw new InvalidOperationException("Input streams cannot be configured when starting a process without tracking it.");

        if (_limits is not null || _windowsJobObjectConfiguration is not null || _linuxControlGroupConfiguration is not null)
            throw new InvalidOperationException("Process limits cannot be configured when starting a process without tracking it.");

        if (_validationModeConfigured && _validationMode != ProcessValidationMode.None)
            throw new InvalidOperationException("Process validation cannot be configured when starting a process without tracking it.");

        var startInfo = CloneStartInfo(_startInfo);
        startInfo.FileName = ResolveFileName(startInfo.FileName, GetExecutableSearchDirectory(startInfo));
        ApplyProcessStartInfoInterceptors(startInfo);

        // Windows runs a batch file through cmd.exe, which would interpret the metacharacters of the arguments
        WindowsBatchFile.ApplyTo(startInfo);
        return Process.StartAndForget(startInfo);
    }
#endif

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "ProcessInstance will dispose it")]
    private T StartProcess<T>(ImmutableArray<OutputTarget> outputTargets, ImmutableArray<OutputTarget> errorTargets, Func<ProcessExecution, T> factory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Read the settings once: the interceptors and the caller can change the wrapper while the process starts,
        // and an execution must use the settings it started with, such as the validation mode that decides whether
        // the standard error is redirected.
        var validationMode = _validationMode;
        var inputSource = _inputSource;
        var maxLineLength = _maxLineLength;
        var logVerbosity = _logVerbosity;

        var hasOutputHandlers = !outputTargets.IsEmpty;
        var shouldValidateErrorOutput = (validationMode & ProcessValidationMode.FailIfStdError) == ProcessValidationMode.FailIfStdError;
        var hasErrorHandlers = !errorTargets.IsEmpty || shouldValidateErrorOutput;
        var hasInputStream = inputSource is not null;

        var previousActivity = Activity.Current;
        var processLimiter = default(IProcessLimiter);
        var executionInputSource = default(InputSource);
        var outputStreamTargets = Array.Empty<OutputTarget>();
        var errorStreamTargets = Array.Empty<OutputTarget>();
        var processHandle = default(IProcessHandle);
        var processStarted = false;
        var outputPump = default(ProcessOutputPump);
        var inputPump = default(ProcessInputPump);
        var registration = default(CancellationTokenRegistration);
        var activity = default(Activity);
        try
        {
            // Open the targets and the source first: a target written by several streams, such as a ProcessPipe on both
            // standard output and standard error, must count every stream before the first one ends, and any failure
            // from now on notifies them, so a ProcessPipe does not stay open when the process cannot start. A source
            // that is already read by another execution throws.
            outputStreamTargets = OpenTargets(outputTargets, maxLineLength);
            errorStreamTargets = OpenTargets(errorTargets, maxLineLength);
            executionInputSource = inputSource?.OpenForExecution();

            var startInfo = CloneStartInfo(_startInfo);
            var resolvedFileName = ResolveFileName(startInfo.FileName, GetExecutableSearchDirectory(startInfo));
            startInfo.RedirectStandardOutput = hasOutputHandlers;
            startInfo.RedirectStandardError = hasErrorHandlers;
            startInfo.RedirectStandardInput = hasInputStream;
            startInfo.FileName = resolvedFileName;
            ApplyProcessStartInfoInterceptors(startInfo);
            ValidateRedirections(startInfo, hasInputStream, hasOutputHandlers, hasErrorHandlers);
            var processFileName = startInfo.FileName;
            var arguments = (IReadOnlyList<string>)[.. startInfo.ArgumentList];

            processLimiter = CreateProcessLimiter();
#if NET11_0_OR_GREATER
            var shouldResumeProcess = false;
            if (processLimiter is not null && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) && !startInfo.StartSuspended)
            {
                startInfo.StartSuspended = true;
                shouldResumeProcess = true;
            }
#endif

            var processFactory = _processFactory ?? DefaultProcessFactory;
            processHandle = processFactory.Create(startInfo);
            if (!processHandle.Start())
            {
                throw new Win32Exception("Cannot start the process");
            }

            processStarted = true;
            processLimiter?.Apply(processHandle);
#if NET11_0_OR_GREATER
            if (shouldResumeProcess && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
            {
                var safeProcessHandle = processHandle.SafeProcessHandle
                    ?? throw new InvalidOperationException("Cannot resume the process because the process safe handle is not available.");
                safeProcessHandle.Resume();
            }
#endif

            var outputStream = hasOutputHandlers ? processHandle.OutputStream : null;
            var outputEncoding = hasOutputHandlers ? GetStreamEncoding(processHandle, startInfo.StandardOutputEncoding, ProcessOutputType.StandardOutput) : Encoding.UTF8;
            var errorStream = hasErrorHandlers ? processHandle.ErrorStream : null;
            var errorEncoding = hasErrorHandlers ? GetStreamEncoding(processHandle, startInfo.StandardErrorEncoding, ProcessOutputType.StandardError) : Encoding.UTF8;
            var inputStream = executionInputSource is null ? null : processHandle.InputStream;
            outputPump = ProcessOutputPump.Start(outputStream, outputEncoding, outputStreamTargets, errorStream, errorEncoding, errorStreamTargets);

            if (executionInputSource is not null)
            {
                inputPump = new ProcessInputPump(executionInputSource, inputStream!, cancellationToken);
            }

            if (cancellationToken.CanBeCanceled && !processHandle.HasExited)
            {
                registration = cancellationToken.Register(static state => ProcessInstance.KillProcess((IProcessHandle)state!, entireProcessTree: true), processHandle);
            }

            // StartActivity makes the new activity ambient on this thread, but it is stopped later from the
            // completion task. Activity.Stop only restores Activity.Current where it runs, so the caller
            // would keep a stopped activity as its ambient one and parent everything it does next to it.
            activity = ProcessWrapperTelemetry.ActivitySource.StartActivity("process.execute");
            if (activity is not null)
            {
                activity.SetTag("process.executable.path", resolvedFileName);
                Activity.Current = previousActivity;
            }

            return factory(new ProcessExecution
            {
                Process = processHandle,
                InputPump = inputPump,
                OutputPump = outputPump,
                CancellationRegistration = registration,
                ProcessLimiter = processLimiter,
                ValidationMode = validationMode,
                Activity = activity,
                ProcessFileName = processFileName,
                Arguments = arguments,
                LogVerbosity = logVerbosity,
                CancellationToken = cancellationToken,
            });
        }
        catch
        {
            // Nobody can reach the process once this method throws, so do not leave it running
            Activity.Current = previousActivity;
            registration.Dispose();
            if (processStarted)
            {
                ProcessInstance.KillProcess(processHandle!, entireProcessTree: true);
            }

            // The pumps notify the source and the targets once they end. When they were not started, notify them here, as a
            // shell closes the end of the pipes of a command that cannot start: the process that reads a ProcessPipe target
            // gets the end of its input, and the process that writes to a ProcessPipe source gets a broken pipe.
            if (outputPump is null)
            {
                _ = ProcessOutputPump.NotifyProcessCompleted(outputStreamTargets);
                _ = ProcessOutputPump.NotifyProcessCompleted(errorStreamTargets);
            }

            if (inputPump is null)
            {
                try
                {
                    executionInputSource?.NotifyProcessCompleted();
                }
                catch (Exception)
                {
                    // The exception of the start is more relevant
                }
            }
            else
            {
                // Disposing the process does not end a read of the source, such as an idle ProcessPipe: stop the copy, so
                // the source is notified
                inputPump.Cancel();
            }

            // Disposing the process closes its streams, which ends the pumps
            processHandle?.Dispose();
            processLimiter?.Dispose();
            activity?.Stop();
            activity?.Dispose();
            throw;
        }
    }

    // An interceptor can change the redirections, but the input source and the targets need the streams. Without them,
    // the pumps would fail once the process is running.
    private static void ValidateRedirections(ProcessStartInfo startInfo, bool hasInputStream, bool hasOutputHandlers, bool hasErrorHandlers)
    {
        if (hasInputStream && !startInfo.RedirectStandardInput)
            throw new InvalidOperationException("An input source is configured, but an interceptor disabled the redirection of the standard input (ProcessStartInfo.RedirectStandardInput).");

        if (hasOutputHandlers && !startInfo.RedirectStandardOutput)
            throw new InvalidOperationException("Output targets are configured, but an interceptor disabled the redirection of the standard output (ProcessStartInfo.RedirectStandardOutput).");

        if (hasErrorHandlers && !startInfo.RedirectStandardError)
            throw new InvalidOperationException("Error targets or the validation of the standard error are configured, but an interceptor disabled the redirection of the standard error (ProcessStartInfo.RedirectStandardError).");
    }

    private static OutputTarget[] OpenTargets(ImmutableArray<OutputTarget> targets, int? maxLineLength)
    {
        if (targets.IsEmpty)
            return [];

        var result = new OutputTarget[targets.Length];
        var count = 0;
        try
        {
            foreach (var target in targets)
            {
                result[count] = target.OpenForStream(maxLineLength);
                count++;
            }
        }
        catch
        {
            _ = ProcessOutputPump.NotifyProcessCompleted(result[..count]);
            throw;
        }

        return result;
    }

    private void ApplyProcessWrapperInterceptors()
    {
        ImmutableArray<IProcessWrapperInterceptor> defaultInterceptors;
        lock (DefaultInterceptorsLock)
        {
            defaultInterceptors = s_defaultProcessWrapperInterceptors;
        }

        foreach (var interceptor in defaultInterceptors)
        {
            interceptor.Intercept(this);
        }

        foreach (var interceptor in _processWrapperInterceptors)
        {
            interceptor.Intercept(this);
        }
    }

    private void ApplyProcessStartInfoInterceptors(ProcessStartInfo processStartInfo)
    {
        ArgumentNullException.ThrowIfNull(processStartInfo);

        ImmutableArray<IProcessStartInfoInterceptor> defaultInterceptors;
        lock (DefaultInterceptorsLock)
        {
            defaultInterceptors = s_defaultProcessStartInfoInterceptors;
        }

        foreach (var interceptor in defaultInterceptors)
        {
            interceptor.Intercept(this, processStartInfo);
        }

        foreach (var interceptor in _processStartInfoInterceptors)
        {
            interceptor.Intercept(this, processStartInfo);
        }
    }

    private static ImmutableArray<OutputTarget> CreateOutputTargets(ReadOnlySpan<OutputTarget> targets, ProcessOutputType outputType, string parameterName)
    {
        if (targets.IsEmpty)
            return [];

        var outputTargets = ImmutableArray.CreateBuilder<OutputTarget>(targets.Length);
        foreach (var target in targets)
        {
            ArgumentNullException.ThrowIfNull(target, parameterName);
            outputTargets.Add(target.ForOutputType(outputType));
        }

        return outputTargets.ToImmutable();
    }

    private static ImmutableArray<T> AddToImmutableArray<T>(ImmutableArray<T> existingValues, ImmutableArray<T> values)
    {
        if (values.IsEmpty)
            return existingValues;

        return existingValues.AddRange(values);
    }

    private IProcessLimiter? CreateProcessLimiter()
    {
        var hasWindowsConfiguration = _windowsJobObjectConfiguration is not null;
        var hasLinuxConfiguration = _linuxControlGroupConfiguration is not null;
        var hasCommonLimits = _limits?.HasAnyLimitConfigured == true;

        if (!hasWindowsConfiguration && !hasLinuxConfiguration && !hasCommonLimits)
            return null;

        if (hasCommonLimits)
        {
            ValidateLimits(_limits!);
        }

        if (OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600))
        {
            if (hasLinuxConfiguration)
                throw new PlatformNotSupportedException("Linux control group configuration can be used only on Linux.");

            return new WindowsProcessLimiter(_limits, _windowsJobObjectConfiguration);
        }

        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows process limits are supported only on Windows 5.1.2600 and later.");
        }

        if (OperatingSystem.IsLinux())
        {
            if (hasWindowsConfiguration)
                throw new PlatformNotSupportedException("Windows job object configuration can be used only on Windows.");

            return new LinuxProcessLimiter(_limits, _linuxControlGroupConfiguration);
        }

        throw new PlatformNotSupportedException("Process limits are supported only on Windows and Linux.");
    }

    private static void ValidateLimits(ProcessLimits limits)
    {
        if (limits.CpuPercentage is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(limits), limits.CpuPercentage, $"{nameof(ProcessLimits.CpuPercentage)} must be between 1 and 100.");

        if (limits.MemoryLimitInBytes is <= 0)
            throw new ArgumentOutOfRangeException(nameof(limits), limits.MemoryLimitInBytes, $"{nameof(ProcessLimits.MemoryLimitInBytes)} must be greater than 0.");

        if (limits.ProcessCountLimit is <= 0)
            throw new ArgumentOutOfRangeException(nameof(limits), limits.ProcessCountLimit, $"{nameof(ProcessLimits.ProcessCountLimit)} must be greater than 0.");
    }

    private static Encoding GetStreamEncoding(IProcessHandle processHandle, Encoding? configuredEncoding, ProcessOutputType outputType)
    {
        if (processHandle is IProcessHandleWithEncoding processHandleWithEncoding)
        {
            return outputType == ProcessOutputType.StandardOutput ? processHandleWithEncoding.OutputEncoding : processHandleWithEncoding.ErrorEncoding;
        }

        return configuredEncoding ?? Encoding.UTF8;
    }

    private static Process GetSystemProcessHandle(IProcessHandle processHandle)
    {
        if (processHandle is not SystemProcessFactory.SystemProcessHandle systemProcessHandle)
            throw new InvalidOperationException($"Process limits require {nameof(DefaultProcessFactory)} to be set to {nameof(SystemProcessFactory)}.");

        return systemProcessHandle.Process;
    }

    private sealed class DefaultProcessWrapperInterceptorRegistration(IProcessWrapperInterceptor interceptor) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            lock (DefaultInterceptorsLock)
            {
                var index = s_defaultProcessWrapperInterceptors.IndexOf(interceptor);
                if (index >= 0)
                {
                    s_defaultProcessWrapperInterceptors = s_defaultProcessWrapperInterceptors.RemoveAt(index);
                }
            }

            _disposed = true;
        }
    }

    private sealed class DefaultProcessStartInfoInterceptorRegistration(IProcessStartInfoInterceptor interceptor) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            lock (DefaultInterceptorsLock)
            {
                var index = s_defaultProcessStartInfoInterceptors.IndexOf(interceptor);
                if (index >= 0)
                {
                    s_defaultProcessStartInfoInterceptors = s_defaultProcessStartInfoInterceptors.RemoveAt(index);
                }
            }

            _disposed = true;
        }
    }

    private interface IProcessLimiter : IDisposable
    {
        void Apply(IProcessHandle processHandle);
    }

    [SupportedOSPlatform("windows5.1.2600")]
    private sealed class WindowsProcessLimiter : IProcessLimiter
    {
        private readonly JobObject _jobObject;

        public WindowsProcessLimiter(ProcessLimits? limits, Action<JobObject>? configure)
        {
            _jobObject = new JobObject();

            // The callback can change the CPU rate set here: SetLimits does not change it
            if (limits?.CpuPercentage is not null)
            {
                _jobObject.SetCpuRateHardCap(limits.CpuPercentage.Value * 100);
            }

            configure?.Invoke(_jobObject);

            // SetLimits replaces every limit of the job, so a SetLimits call in the callback would remove the limits set before it.
            // Add the limits to the ones of the callback instead. A limit that the callback sets keeps its value.
            if (limits?.MemoryLimitInBytes is not null || limits?.ProcessCountLimit is not null)
            {
                var jobLimits = _jobObject.GetLimits();

                if (limits.MemoryLimitInBytes is not null)
                {
                    jobLimits.JobMemoryLimit ??= checked((nuint)limits.MemoryLimitInBytes.Value);
                }

                if (limits.ProcessCountLimit is not null)
                {
                    jobLimits.ActiveProcessLimit ??= checked((uint)limits.ProcessCountLimit.Value);
                }

                _jobObject.SetLimits(jobLimits);
            }
        }

        public void Apply(IProcessHandle processHandle)
        {
            ArgumentNullException.ThrowIfNull(processHandle);
            _jobObject.AssignProcess(GetSystemProcessHandle(processHandle));
        }

        public void Dispose()
        {
            _jobObject.Dispose();
        }
    }

    [SupportedOSPlatform("linux")]
    private sealed class LinuxProcessLimiter : IProcessLimiter
    {
        private readonly ProcessLimits? _limits;
        private readonly Action<CGroup2>? _configure;
        private CGroup2? _parentControlGroup;
        private CGroup2? _controlGroup;

        public LinuxProcessLimiter(ProcessLimits? limits, Action<CGroup2>? configure)
        {
            _limits = limits;
            _configure = configure;
        }

        public void Apply(IProcessHandle processHandle)
        {
            ArgumentNullException.ThrowIfNull(processHandle);
            var process = GetSystemProcessHandle(processHandle);

            _parentControlGroup = CGroup2.Root.CreateOrGetChild($"process-wrapper-{Environment.ProcessId}-{Guid.NewGuid():N}");
            var availableControllers = _parentControlGroup.GetAvailableControllers().ToHashSet(StringComparer.Ordinal);
            var controllersToEnable = new HashSet<string>(StringComparer.Ordinal);

            if (_limits?.CpuPercentage is not null)
            {
                EnsureControllerIsAvailable(availableControllers, "cpu");
                controllersToEnable.Add("cpu");
            }

            if (_limits?.MemoryLimitInBytes is not null)
            {
                EnsureControllerIsAvailable(availableControllers, "memory");
                controllersToEnable.Add("memory");
            }

            if (_limits?.ProcessCountLimit is not null)
            {
                EnsureControllerIsAvailable(availableControllers, "pids");
                controllersToEnable.Add("pids");
            }

            if (_configure is not null)
            {
                foreach (var controller in availableControllers)
                {
                    controllersToEnable.Add(controller);
                }
            }

            if (controllersToEnable.Count > 0)
            {
                _parentControlGroup.SetControllers(controllersToEnable.ToArray());
            }

            _controlGroup = _parentControlGroup.CreateOrGetChild($"process-{Guid.NewGuid():N}");

            if (_limits?.CpuPercentage is not null)
            {
                const long PeriodMicroseconds = 100000;
                var maxMicroseconds = (long)Math.Ceiling(_limits.CpuPercentage.Value * PeriodMicroseconds / 100d);
                _controlGroup.SetCpuMax(maxMicroseconds, PeriodMicroseconds);
            }

            if (_limits?.MemoryLimitInBytes is not null)
            {
                _controlGroup.SetMemoryMax(_limits.MemoryLimitInBytes.Value);
            }

            if (_limits?.ProcessCountLimit is not null)
            {
                _controlGroup.SetPidsMax(_limits.ProcessCountLimit.Value);
            }

            _configure?.Invoke(_controlGroup);
            _controlGroup.AssociateProcess(process);
        }

        public void Dispose()
        {
            var controlGroup = Interlocked.Exchange(ref _controlGroup, null);
            TryDeleteControlGroup(controlGroup);

            var parentControlGroup = Interlocked.Exchange(ref _parentControlGroup, null);
            TryDeleteControlGroup(parentControlGroup);
        }

        private static void EnsureControllerIsAvailable(HashSet<string> availableControllers, string controllerName)
        {
            if (!availableControllers.Contains(controllerName))
                throw new NotSupportedException($"The '{controllerName}' cgroup controller is not available.");
        }

        private static void TryDeleteControlGroup(CGroup2? controlGroup)
        {
            if (controlGroup is null)
                return;

            try
            {
                if (controlGroup.Exists())
                {
                    controlGroup.Delete();
                }
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // A file dropped in the working directory must not shadow a command resolved from PATH, so the working
    // directory is searched only when the caller opts in with WithSearchWorkingDirectory.
    private string? GetExecutableSearchDirectory(ProcessStartInfo startInfo)
        => _searchExecutableInWorkingDirectory ? startInfo.WorkingDirectory : null;

    private static string ResolveFileName(string fileName, string? workingDirectory)
    {
        var normalizedWorkingDirectory = string.IsNullOrEmpty(workingDirectory) ? null : workingDirectory;
        return ExecutableFinder.GetFullExecutablePath(fileName, normalizedWorkingDirectory) ?? fileName;
    }
}
