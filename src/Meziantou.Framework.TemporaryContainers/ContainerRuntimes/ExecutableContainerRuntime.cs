using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Base runtime backed by an executable CLI.</summary>
internal abstract class ExecutableContainerRuntime : ContainerRuntime
{
    // A daemon that is reachable but busy can take a while to answer. The timeout only matters when it never answers.
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    private readonly string? _executablePath;
    private readonly Lock _syncObject = new();
    private ContainerCli? _cli;
    private volatile string? _probeOutput;
    private volatile string? _unavailableReason;
    private Task<string?>? _probe;

    /// <param name="executablePath">When set, the CLI to run instead of looking <see cref="ExecutableName"/> up in the PATH.</param>
    protected ExecutableContainerRuntime(string name, string? executablePath = null)
        : base(name)
    {
        _executablePath = executablePath;
    }

    private protected ContainerCli Cli
    {
        get
        {
            return EnsureCliInitialized() ?? throw CreateUnavailableRuntimeException(this);
        }
    }

    internal abstract string ExecutableName { get; }

    internal virtual bool SupportsPause => false;

    internal virtual bool SupportsRestart => false;

    /// <summary>Whether the logs command selects the entries by time and keeps the last ones itself. A CLI that cannot is given neither option, and the entries it returns are selected here instead.</summary>
    internal virtual bool SupportsLogsSelection => true;

    /// <summary>Whether the command that follows the logs ends when the container exits. Otherwise, the state of the container is watched while its logs are followed.</summary>
    internal virtual bool FollowedLogsEndWithTheContainer => true;

    /// <summary>Whether the parts a long log line is recorded in have any length, rather than the fixed one of docker.</summary>
    internal virtual bool LogPartsVaryInLength => false;

    /// <summary>Whether the CLI reads environment variables from a file, which keeps their values off the command line.</summary>
    internal virtual bool SupportsEnvironmentFile => true;

    public override async Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default)
    {
        if (EnsureCliInitialized() is not { } cli)
        {
            _unavailableReason = $"'{ExecutableName}' was not found in the PATH.";
            return false;
        }

        return await GetProbeOutputAsync(cli, cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>Arguments of a cheap command that succeeds only when the daemon behind the CLI answers.</summary>
    internal abstract IReadOnlyList<string> BuildProbeArguments();

    internal override string? UnavailableReason => _unavailableReason;

    /// <summary>The standard output of the probe that succeeded, which some runtimes use to learn about their daemon. <see langword="null"/> until the runtime is known to be operational.</summary>
    private protected string? ProbeOutput => _probeOutput;

    internal string? FindExecutable()
    {
        if (_executablePath is not null)
            return _executablePath;

        // On Windows, Docker Desktop ships both an extensionless shim and the real '.exe'. ExecutableFinder only
        // considers PATHEXT extensions there, so the shim, which Process.Start cannot launch, is never returned.
        return ExecutableFinder.GetFullExecutablePath(ExecutableName);
    }

    private ContainerCli? EnsureCliInitialized()
    {
        if (_cli is { } cli)
            return cli;

        lock (_syncObject)
        {
            if (_cli is { } existingCli)
                return existingCli;

            if (FindExecutable() is not { } executable)
                return null;

            _cli = new ContainerCli(this, executable);
            return _cli;
        }
    }

    /// <summary>Checks that the daemon behind the CLI answers. Finding the executable is not enough: Docker Desktop leaves 'docker' on the PATH when the engine is stopped, and every command then fails with a connection error.</summary>
    private async Task<string?> GetProbeOutputAsync(ContainerCli cli, CancellationToken cancellationToken)
    {
        if (_probeOutput is { } output)
            return output;

        Task<string?> probe;
        lock (_syncObject)
        {
            if (_probeOutput is { } publishedOutput)
                return publishedOutput;

            // Concurrent callers share the probe in flight, so a burst of tests starting at once runs one process
            // instead of one each. Only a success is kept: a probe that completed without publishing its output failed,
            // and a daemon started after it is still detected by the next caller.
            if (_probe is null || _probe.IsCompleted)
                _probe = RunProbeAsync(cli);

            probe = _probe;
        }

        return await probe.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> RunProbeAsync(ContainerCli cli)
    {
        using var cancellationTokenSource = new CancellationTokenSource(ProbeTimeout);
        try
        {
            var result = await cli.RunBufferedAsync(BuildProbeArguments(), cancellationTokenSource.Token, allowNonZero: true).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                _unavailableReason = DescribeProbeFailure($"exited with code {result.ExitCode.ToString(CultureInfo.InvariantCulture)}", result.StandardError, result.StandardOutput);
                return null;
            }

            _unavailableReason = null;
            _probeOutput = result.StandardOutput;
            return result.StandardOutput;
        }
        catch (OperationCanceledException)
        {
            // A runtime that boots on demand (wslc starts a virtual machine) can hang instead of failing, which is worth telling apart.
            _unavailableReason = DescribeProbeFailure($"did not complete within {ProbeTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds", standardError: null, standardOutput: null);
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            // The probe is a diagnostic: whatever prevents it from completing means the runtime cannot be used.
            _unavailableReason = DescribeProbeFailure("could not be started: " + ex.Message, standardError: null, standardOutput: null);
            return null;
        }
    }

    private string DescribeProbeFailure(string outcome, string? standardError, string? standardOutput)
    {
        // The runtimes do not consistently use the standard error, so the standard output is the clue left when it is empty.
        var details = !string.IsNullOrWhiteSpace(standardError) ? standardError : standardOutput;
        var message = $"The command '{ExecutableName} {string.Join(' ', BuildProbeArguments())}' {outcome}.";
        if (string.IsNullOrWhiteSpace(details))
            return message;

        const int MaxDetailsLength = 1000;
        details = details.Trim();
        if (details.Length > MaxDetailsLength)
            details = string.Concat(details.AsSpan(0, MaxDetailsLength), "...");

        return message + " Output: " + details;
    }

    /// <summary>Tells a command that failed because its target is missing from one that failed because the daemon did not answer: the probe only succeeds in the first case.</summary>
    private async Task EnsureDaemonAnswersAsync(CliResult failure, IReadOnlyList<string> failedArguments, CancellationToken cancellationToken)
    {
        var probe = await Cli.RunBufferedAsync(BuildProbeArguments(), cancellationToken, allowNonZero: true).ConfigureAwait(false);
        if (probe.ExitCode != 0)
            throw Cli.CreateFailure(failedArguments, failure);
    }

    internal abstract Task<string> PrepareImageAsync(ContainerDefinition definition, CancellationToken cancellationToken);

    /// <summary>Runs the pull command of the runtime, running it again when the registry fails for a reason that a second attempt can resolve.</summary>
    /// <remarks>A pull is idempotent, and the layers that were already fetched are cached by the runtime, so an attempt that follows a failure resumes instead of downloading everything again.</remarks>
    private protected async Task PullImageAsync(IReadOnlyList<string> args, string imageName, ILogger? logger, CancellationToken cancellationToken)
    {
        await RetryStrategy.ExecuteAsync(
            async ct => await Cli.RunBufferedAsync(args, ct).ConfigureAwait(false),
            TransientError.IsTransient,
            Log.CreateImagePullRetryCallback(logger, imageName),
            RetryStrategy.DefaultBaseDelay,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Makes sure a registry image is present before the container is created, so a pull goes through the retries instead of failing inside the create command.</summary>
    private protected async Task EnsureRegistryImageAsync(IReadOnlyList<string> inspectArguments, IReadOnlyList<string> pullArguments, string imageName, PullPolicy pullPolicy, ILogger? logger, CancellationToken cancellationToken)
    {
        if (pullPolicy is PullPolicy.Always)
        {
            await PullImageAsync(pullArguments, imageName, logger, cancellationToken).ConfigureAwait(false);
            return;
        }

        var inspect = await Cli.RunBufferedAsync(inspectArguments, cancellationToken, allowNonZero: true).ConfigureAwait(false);
        if (inspect.ExitCode == 0)
            return;

        if (pullPolicy is PullPolicy.Never)
            throw new InvalidOperationException($"The image '{imageName}' is not present and the pull policy is '{nameof(PullPolicy.Never)}'.");

        await PullImageAsync(pullArguments, imageName, logger, cancellationToken).ConfigureAwait(false);
    }

    internal abstract Task<string?> FindReusableContainerAsync(string reuseId, CancellationToken cancellationToken);

    internal abstract IReadOnlyList<string> BuildCreateArguments(ContainerDefinition definition, string imageRef, EnvironmentFile? environmentFile = null);

    internal abstract IReadOnlyList<string> BuildStartArguments(string id);

    internal abstract IReadOnlyList<string> BuildStopArguments(string id);

    internal virtual IReadOnlyList<string> BuildRestartArguments(string id) => throw new NotSupportedException($"The '{this}' runtime does not support restart.");

    internal virtual IReadOnlyList<string> BuildPauseArguments(string id) => throw new NotSupportedException($"The '{this}' runtime does not support pausing containers.");

    internal virtual IReadOnlyList<string> BuildUnpauseArguments(string id) => throw new NotSupportedException($"The '{this}' runtime does not support pausing containers.");

    internal abstract IReadOnlyList<string> BuildKillArguments(string id);

    internal abstract IReadOnlyList<string> BuildRemoveArguments(string id);

    internal abstract IReadOnlyList<string> BuildExistsArguments(string id);

    internal abstract IReadOnlyList<string> BuildInspectArguments(string id);

    /// <summary>Builds the arguments of the command that streams the logs. The CLIs cannot select a stream, so <see cref="ContainerLogsOptions.IncludeStandardOutput"/> and <see cref="ContainerLogsOptions.IncludeStandardError"/> are applied to their output instead.</summary>
    internal abstract IReadOnlyList<string> BuildLogsArguments(string id, ContainerLogsOptions options);

    internal abstract IReadOnlyList<string> BuildExecArguments(string id, ExecOptions options, EnvironmentFile? environmentFile = null);

    internal abstract IReadOnlyList<string> BuildCopyToContainerArguments(string id, string source, string destination);

    internal abstract IReadOnlyList<string> BuildCopyFromContainerArguments(string id, string source, string destination);

    internal abstract IReadOnlyList<string> BuildDeleteImageArguments(string image);

    internal abstract ContainerInfo ParseInspect(string output);

    internal virtual IReadOnlyList<string> BuildCreateVolumeArguments(VolumeDefinition definition, string name, string? instanceId = null)
        => throw CreateVolumesNotSupportedException();

    internal virtual IReadOnlyList<string> BuildDeleteVolumeArguments(string name)
        => throw CreateVolumesNotSupportedException();

    internal virtual IReadOnlyList<string> BuildVolumeExistsArguments(string name)
        => throw CreateVolumesNotSupportedException();

    internal virtual IReadOnlyDictionary<string, string>? ParseVolumeLabels(string output)
        => throw CreateVolumesNotSupportedException();

    internal virtual IReadOnlyList<string> BuildCreateNetworkArguments(NetworkDefinition definition, string name, string? instanceId = null)
        => throw CreateNetworksNotSupportedException();

    internal virtual IReadOnlyList<string> BuildDeleteNetworkArguments(string name)
        => throw CreateNetworksNotSupportedException();

    internal virtual IReadOnlyList<string> BuildNetworkInspectArguments(string name)
        => throw CreateNetworksNotSupportedException();

    internal virtual IReadOnlyDictionary<string, string>? ParseNetworkLabels(string output)
        => throw CreateNetworksNotSupportedException();

    /// <summary>The networks a new container is connected to once it exists, because the create command only took the first one.</summary>
    internal virtual IReadOnlyList<ContainerNetworkAttachment> GetNetworksToConnectAfterCreate(ContainerDefinition definition)
        => definition.Network.GetNetworkPlan().Additional;

    internal virtual IReadOnlyList<string> BuildConnectNetworkArguments(string id, ContainerNetworkAttachment attachment)
        => throw CreateNetworksNotSupportedException();

    private NotSupportedException CreateVolumesNotSupportedException()
        => new($"The '{this}' runtime does not support volumes.");

    /// <summary>Last chance to adjust what the container is created with, right before it is. Not called when an existing container is adopted through <see cref="ContainerDefinition.ReuseId"/>.</summary>
    internal virtual void PrepareDefinitionForCreate(ContainerDefinition definition)
    {
    }

    internal override Task<string> EnsureCreatedAsync(ContainerDefinition definition, CancellationToken cancellationToken)
    {
        return EnsureCreatedCoreAsync(definition, cancellationToken);
    }

    private async Task<string> EnsureCreatedCoreAsync(ContainerDefinition definition, CancellationToken cancellationToken)
    {
        if (definition.ReuseId is { } reuseId &&
            await FindReusableContainerAsync(reuseId, cancellationToken).ConfigureAwait(false) is { } existingId)
        {
            return existingId;
        }

        var imageRef = await PrepareImageAsync(definition, cancellationToken).ConfigureAwait(false);

        // After the image is ready, which can take minutes: a runtime that picks host ports itself must pick them as
        // late as possible, so no other process takes them in the meantime.
        PrepareDefinitionForCreate(definition);

        using var environmentFile = SupportsEnvironmentFile ? EnvironmentFile.Create(definition.Environment) : null;
        var args = BuildCreateArguments(definition, imageRef, environmentFile);
        string id;
        try
        {
            definition.Creation?.IsRequested = true;
            var createResult = await PendingCreation.RunAsync(ct => Cli.RunBufferedAsync(args, ct, environmentVariables: environmentFile?.ProcessVariables), cancellationToken).ConfigureAwait(false);
            id = createResult.StandardOutput.Trim();
        }
        catch (ContainerRuntimeException) when (definition.ReuseId is not null)
        {
            // Another process created the container between the lookup and the creation, and the runtime refused the
            // name it already uses. Adopting it is the whole point of a reuse identifier.
            if (await ReuseAdoption.FindAsync(ct => FindReusableContainerAsync(definition.ReuseId, ct), cancellationToken).ConfigureAwait(false) is { } concurrentId)
                return concurrentId;

            throw;
        }

        await ConnectAdditionalNetworksAsync(id, definition, cancellationToken).ConfigureAwait(false);
        return id;
    }

    private async Task ConnectAdditionalNetworksAsync(string id, ContainerDefinition definition, CancellationToken cancellationToken)
    {
        var networks = GetNetworksToConnectAfterCreate(definition);
        if (networks.Count == 0)
            return;

        try
        {
            foreach (var attachment in networks)
                await Cli.RunBufferedAsync(BuildConnectNetworkArguments(id, attachment), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The caller never learns the id of a container whose creation failed, so nobody else would remove it.
            try
            {
                using var cts = new CancellationTokenSource(PendingCreation.GetCleanupTimeout(cancellationToken));
                await Cli.RunBufferedAsync(BuildRemoveArguments(id), cts.Token, allowNonZero: true).ConfigureAwait(false);
            }
            catch
            {
                // The connection failure is what the caller needs to see.
            }

            throw;
        }
    }

    internal override async Task StartAsync(string id, CancellationToken cancellationToken)
    {
        await Cli.RunBufferedAsync(BuildStartArguments(id), cancellationToken).ConfigureAwait(false);
    }

    internal override async Task StopAsync(string id, CancellationToken cancellationToken)
    {
        await Cli.RunBufferedAsync(BuildStopArguments(id), cancellationToken).ConfigureAwait(false);
    }

    internal override async Task RestartAsync(string id, CancellationToken cancellationToken)
    {
        if (SupportsRestart)
        {
            await Cli.RunBufferedAsync(BuildRestartArguments(id), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await Cli.RunBufferedAsync(BuildStopArguments(id), cancellationToken).ConfigureAwait(false);
            await Cli.RunBufferedAsync(BuildStartArguments(id), cancellationToken).ConfigureAwait(false);
        }
    }

    internal override async Task PauseAsync(string id, CancellationToken cancellationToken)
    {
        if (!SupportsPause)
            throw new NotSupportedException($"The '{this}' runtime does not support pausing containers.");

        await Cli.RunBufferedAsync(BuildPauseArguments(id), cancellationToken).ConfigureAwait(false);
    }

    internal override async Task UnpauseAsync(string id, CancellationToken cancellationToken)
    {
        if (!SupportsPause)
            throw new NotSupportedException($"The '{this}' runtime does not support pausing containers.");

        await Cli.RunBufferedAsync(BuildUnpauseArguments(id), cancellationToken).ConfigureAwait(false);
    }

    internal override async Task KillAsync(string id, CancellationToken cancellationToken)
    {
        await Cli.RunBufferedAsync(BuildKillArguments(id), cancellationToken).ConfigureAwait(false);
    }

    internal override async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        var args = BuildRemoveArguments(id);
        var result = await Cli.RunBufferedAsync(args, cancellationToken, allowNonZero: true).ConfigureAwait(false);
        if (result.ExitCode == 0)
            return;

        // The runtimes fail the same way for a container that is already gone, which is not an error, and for one they
        // could not remove, which is. Whether the container is still there tells them apart.
        if (await ExistsAsync(id, cancellationToken).ConfigureAwait(false))
            throw Cli.CreateFailure(args, result);
    }

    internal override async Task<bool> ExistsAsync(string id, CancellationToken cancellationToken)
    {
        var args = BuildExistsArguments(id);
        var result = await Cli.RunBufferedAsync(args, cancellationToken, allowNonZero: true).ConfigureAwait(false);
        if (result.ExitCode == 0)
            return true;

        await EnsureDaemonAnswersAsync(result, args, cancellationToken).ConfigureAwait(false);
        return false;
    }

    internal override async Task CreateVolumeAsync(VolumeDefinition definition, string name, string instanceId, CancellationToken cancellationToken)
    {
        await Cli.RunBufferedAsync(BuildCreateVolumeArguments(definition, name, instanceId), cancellationToken).ConfigureAwait(false);
    }

    internal override async Task DeleteVolumeAsync(string name, CancellationToken cancellationToken)
    {
        // A volume still in use is not removed, which the callers detect by probing the volume again.
        await Cli.RunBufferedAsync(BuildDeleteVolumeArguments(name), cancellationToken, allowNonZero: true).ConfigureAwait(false);
    }

    internal override async Task<bool> VolumeExistsAsync(string name, CancellationToken cancellationToken)
        => await GetVolumeLabelsAsync(name, cancellationToken).ConfigureAwait(false) is not null;

    internal override async Task<IReadOnlyDictionary<string, string>?> GetVolumeLabelsAsync(string name, CancellationToken cancellationToken)
    {
        var args = BuildVolumeExistsArguments(name);
        var result = await Cli.RunBufferedAsync(args, cancellationToken, allowNonZero: true).ConfigureAwait(false);
        if (result.ExitCode == 0)
            return ParseVolumeLabels(result.StandardOutput) ?? new Dictionary<string, string>(StringComparer.Ordinal);

        await EnsureDaemonAnswersAsync(result, args, cancellationToken).ConfigureAwait(false);
        return null;
    }

    internal override async Task CreateNetworkAsync(NetworkDefinition definition, string name, string instanceId, CancellationToken cancellationToken)
    {
        await Cli.RunBufferedAsync(BuildCreateNetworkArguments(definition, name, instanceId), cancellationToken).ConfigureAwait(false);
    }

    internal override async Task DeleteNetworkAsync(string name, CancellationToken cancellationToken)
    {
        // A network still in use is not removed, which the callers detect by probing the network again.
        await Cli.RunBufferedAsync(BuildDeleteNetworkArguments(name), cancellationToken, allowNonZero: true).ConfigureAwait(false);
    }

    internal override async Task<IReadOnlyDictionary<string, string>?> GetNetworkLabelsAsync(string name, CancellationToken cancellationToken)
    {
        var args = BuildNetworkInspectArguments(name);
        var result = await Cli.RunBufferedAsync(args, cancellationToken, allowNonZero: true).ConfigureAwait(false);
        if (result.ExitCode == 0)
            return ParseNetworkLabels(result.StandardOutput) ?? new Dictionary<string, string>(StringComparer.Ordinal);

        await EnsureDaemonAnswersAsync(result, args, cancellationToken).ConfigureAwait(false);
        return null;
    }

    internal override async Task DeleteImageAsync(string image, CancellationToken cancellationToken)
    {
        var args = BuildDeleteImageArguments(image);
        var result = await Cli.RunBufferedAsync(args, cancellationToken, allowNonZero: true).ConfigureAwait(false);
        if (result.ExitCode != 0)
            await EnsureDaemonAnswersAsync(result, args, cancellationToken).ConfigureAwait(false);
    }

    internal override async Task<ContainerInfo> InspectAsync(string id, CancellationToken cancellationToken)
    {
        var result = await Cli.RunBufferedAsync(BuildInspectArguments(id), cancellationToken).ConfigureAwait(false);
        return ParseInspect(result.StandardOutput);
    }

    internal override async IAsyncEnumerable<LogEntry> GetLogsAsync(string id, ContainerLogsOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!LogsIncludeTimestamps && (options.Since is not null || options.Until is not null))
            throw new NotSupportedException($"The '{this}' runtime does not record the time of the log entries, so it cannot select them by time.");

        if (!LogsSeparateStreams && !(options.IncludeStandardOutput && options.IncludeStandardError))
            throw new NotSupportedException($"The '{this}' runtime does not record the stream the log entries are written to, so it cannot select the standard output or the standard error.");

        // Keeping the last entries of a log that is still being written needs to know where the existing entries end,
        // which only the runtime does.
        var selectHere = !SupportsLogsSelection;
        if (selectHere && options.Follow && options.Tail is not null)
            throw new NotSupportedException($"The '{this}' runtime cannot follow the last entries of the logs. Set Follow to false, or use Since instead of Tail.");

        var channel = Channel.CreateUnbounded<LogEntry>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

        var follower = options.Follow && !FollowedLogsEndWithTheContainer ? new LogFollower() : null;
        var instance = Cli.ExecuteStreaming(
            BuildLogsArguments(id, options),
            line =>
            {
                follower?.OnEntry();
                if (options.IncludeStandardOutput)
                    channel.Writer.TryWrite(ParseLog(line, LogStream.Stdout));
            },
            line =>
            {
                if (options.IncludeStandardError)
                    channel.Writer.TryWrite(ParseLog(line, LogStream.Stderr));
            },
            cancellationToken);

        using var followCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var completion = follower is null
            ? CompleteChannelWhenDoneAsync(instance, channel.Writer)
            : CompleteChannelWhenContainerExitsAsync(id, options, instance, follower, channel.Writer, followCancellationTokenSource.Token);
        try
        {
            var tail = selectHere && options.Tail is not null ? new List<LogEntry>() : null;
            await foreach (var entry in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (selectHere && (entry.Timestamp < options.Since || entry.Timestamp > options.Until))
                    continue;

                if (tail is null)
                {
                    yield return entry;
                    continue;
                }

                tail.Add(entry);
            }

            if (tail is not null)
            {
                // The two streams come from two pipes, so the order of arrival is not the order of the log: an entry of
                // the standard error can arrive after newer entries of the standard output. The last entries are the
                // newest ones, as the runtimes select them. The sort is stable, so entries of the same time keep their order.
                foreach (var entry in tail.OrderBy(entry => entry.Timestamp).TakeLast(options.Tail!.Value))
                    yield return entry;
            }
        }
        finally
        {
            await followCancellationTokenSource.CancelAsync().ConfigureAwait(false);
            TryKill(instance);
            await completion.ConfigureAwait(false);
        }
    }

    internal override async Task<ExecResult> ExecAsync(string id, ExecOptions options, CancellationToken cancellationToken)
    {
        using var environmentFile = SupportsEnvironmentFile ? EnvironmentFile.Create(options.Environment) : null;
        var args = BuildExecArguments(id, options, environmentFile);
        var result = await Cli.RunToStreamsAsync(args, options.StandardOutput, options.StandardError, options.StandardInput, cancellationToken, environmentFile?.ProcessVariables).ConfigureAwait(false);

        return options.Detach ? new ExecResult(result.ExitCode, "", "") : new ExecResult(result.ExitCode, result.StandardOutput, result.StandardError);
    }

    internal override async Task<Stream> OpenReadAsync(string id, string path, CancellationToken cancellationToken)
    {
        ContainerRuntimeException catFailure;
        try
        {
            return await OpenReadUsingExecAsync(id, ["cat", path], cancellationToken).ConfigureAwait(false);
        }
        catch (ContainerRuntimeException ex) when (IsReportedByCat(ex))
        {
            // 'cat' ran and could not read the file: there is nothing another way of reading it can fix.
            throw;
        }
        catch (ContainerRuntimeException ex)
        {
            // 'cat' could not run at all, as in a Windows container.
            catFailure = ex;
        }

        try
        {
            return await OpenReadUsingExecAsync(id,
            [
                "powershell",
                "-NoProfile",
                "-Command",
                "$bytes=[System.IO.File]::ReadAllBytes('" + EscapePowerShellSingleQuotedString(path) + "'); [Console]::OpenStandardOutput().Write($bytes, 0, $bytes.Length)",
            ], cancellationToken).ConfigureAwait(false);
        }
        catch (ContainerRuntimeException)
        {
        }

        try
        {
            return await OpenReadUsingCopyAsync(id, path, cancellationToken).ConfigureAwait(false);
        }
        catch (ContainerRuntimeException copyFailure)
        {
            throw new ContainerRuntimeException($"Unable to read '{path}' from the container. " + catFailure.Message, copyFailure);
        }
    }

    /// <summary>Both GNU and BusyBox <c>cat</c> prefix their errors with their name, while a runtime that cannot start the command reports it in words of its own.</summary>
    private static bool IsReportedByCat(ContainerRuntimeException exception)
        => exception.StandardError is { } standardError && standardError.TrimStart().StartsWith("cat:", StringComparison.Ordinal);

    private async Task<Stream> OpenReadUsingExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancellationToken)
    {
        var options = new ExecOptions();
        foreach (var item in command)
            options.Command.Add(item);

        var args = BuildExecArguments(id, options);

        // The content goes to a file only the current user can read, rather than to memory: the file can be large. The
        // caller gets a seekable stream, and the file is deleted when it is disposed.
        var tempFile = PrivateTemporaryFile.CreatePath();
        try
        {
            await using (var file = PrivateTemporaryFile.Create(tempFile))
                await Cli.RunToStreamAsync(args, file, cancellationToken).ConfigureAwait(false);

            return new TemporaryFileStream(tempFile);
        }
        catch
        {
            File.Delete(tempFile);
            throw;
        }
    }

    private async Task<Stream> OpenReadUsingCopyAsync(string id, string path, CancellationToken cancellationToken)
    {
        // The runtime creates the copy itself, with the permissions the file has in the container, so it is created in a
        // directory only the current user can enter.
        var directory = PrivateTemporaryFile.CreateDirectory();
        try
        {
            var tempFile = Path.Combine(directory, "content");
            await Cli.RunBufferedAsync(BuildCopyFromContainerArguments(id, path, tempFile), cancellationToken).ConfigureAwait(false);
            return new TemporaryFileStream(tempFile, directory);
        }
        catch
        {
            PrivateTemporaryFile.DeleteDirectory(directory);
            throw;
        }
    }

    internal override async Task WriteFileAsync(string id, string path, Stream content, CancellationToken cancellationToken)
    {
        // The runtimes keep the permissions of the file, and any user of the container must be able to read it. The other
        // users of the host cannot: the file is in a directory only the current user can enter.
        var directory = PrivateTemporaryFile.CreateDirectory();
        try
        {
            var tempFile = Path.Combine(directory, "content");
            await using (var fileStream = PrivateTemporaryFile.Create(tempFile))
                await content.CopyToAsync(fileStream, cancellationToken).ConfigureAwait(false);

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tempFile, DockerApiTarArchive.RegularFileMode);

            await CopyToContainerAsync(id, tempFile, path, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            PrivateTemporaryFile.DeleteDirectory(directory);
        }
    }

    internal override async Task CopyToContainerAsync(string id, string source, string destination, CancellationToken cancellationToken)
    {
        await Cli.RunBufferedAsync(BuildCopyToContainerArguments(id, GetAbsoluteHostPath(source), destination), cancellationToken).ConfigureAwait(false);
    }

    internal override async Task CopyFromContainerAsync(string id, string source, string destination, CancellationToken cancellationToken)
    {
        await Cli.RunBufferedAsync(BuildCopyFromContainerArguments(id, source, GetAbsoluteHostPath(destination)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Makes a path of the host absolute. The runtimes read a relative path that contains a colon as the path of a container.</summary>
    internal static string GetAbsoluteHostPath(string path)
    {
        var fullPath = Path.GetFullPath(path);

        // A path that is '.' or ends with '/.' is the content of the directory rather than the directory itself, which is lost when
        // the path is normalized
        if (path is "." or [.., '/', '.'] || path is [.., '\\', '.'] && OperatingSystem.IsWindows())
            return Path.TrimEndingDirectorySeparator(fullPath) + Path.DirectorySeparatorChar + ".";

        return fullPath;
    }

    private static async Task CompleteChannelWhenDoneAsync(ProcessInstance instance, ChannelWriter<LogEntry> writer)
    {
        writer.TryComplete(await WaitForExitAsync(instance).ConfigureAwait(false));
    }

    /// <summary>Waits for a command to end, and returns the error that prevented it from running.</summary>
    private static async Task<Exception?> WaitForExitAsync(ProcessInstance instance)
    {
        try
        {
            await instance.ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>Completes the channel once the container exited and its last entries are read, for a CLI that keeps following the logs of a container that exited.</summary>
    private async Task CompleteChannelWhenContainerExitsAsync(string id, ContainerLogsOptions options, ProcessInstance instance, LogFollower follower, ChannelWriter<LogEntry> writer, CancellationToken cancellationToken)
    {
        var instanceCompletion = WaitForExitAsync(instance);
        Exception? error = null;
        try
        {
            using var exitCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var exit = WaitForLogsEndAsync(id, follower, exitCancellationTokenSource.Token);
            if (await Task.WhenAny(instanceCompletion, exit).ConfigureAwait(false) == instanceCompletion)
            {
                // The CLI ended on its own, or it could not run
                await exitCancellationTokenSource.CancelAsync().ConfigureAwait(false);
                await exit.ConfigureAwait(false);
                error = await instanceCompletion.ConfigureAwait(false);
                return;
            }

            // The CLI only ends because it is killed, so how it ended does not matter
            TryKill(instance);
            await instanceCompletion.ConfigureAwait(false);

            // The wait also ends when it is cancelled, which must not look like the end of the logs
            cancellationToken.ThrowIfCancellationRequested();

            // The CLI may have been too slow to print anything before the container exited
            if (!follower.HasEntries)
            {
                var result = await Cli.RunBufferedAsync(BuildLogsArguments(id, new ContainerLogsOptions(options) { Follow = false }), cancellationToken, allowNonZero: true).ConfigureAwait(false);
                if (result.ExitCode == 0 && result.StandardOutput.Length > 0)
                {
                    foreach (var line in result.StandardOutput.Split('\n'))
                        writer.TryWrite(ParseLog(line, LogStream.Stdout));
                }
            }
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            writer.TryComplete(error);
        }
    }

    /// <summary>Waits until the container no longer runs and the CLI stopped printing its entries. Returns early, without throwing, when it is cancelled.</summary>
    private async Task WaitForLogsEndAsync(string id, LogFollower follower, CancellationToken cancellationToken)
    {
        // A runtime that does not answer says nothing about the container, but a container that was removed never answers
        const int MaxFailedInspections = 3;
        var failedInspections = 0;
        try
        {
            while (true)
            {
                try
                {
                    var info = await InspectAsync(id, cancellationToken).ConfigureAwait(false);
                    failedInspections = 0;
                    if (info.State is ContainerState.Created or ContainerState.Exited)
                        break;
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    failedInspections++;
                    if (failedInspections >= MaxFailedInspections)
                        break;
                }

                await Task.Delay(LogFollower.InspectInterval, cancellationToken).ConfigureAwait(false);
            }

            // The CLI reads the last entries shortly after the container wrote them
            follower.OnContainerExited();
            while (follower.GetRemainingQuietPeriod() is { Ticks: > 0 } remaining)
                await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static void TryKill(ProcessInstance instance)
    {
        try
        {
            instance.Kill();
        }
        catch
        {
        }
    }

    private LogEntry ParseLog(string line, LogStream stream)
    {
        if (LogsIncludeTimestamps)
        {
            var spaceIndex = line.IndexOf(' ', StringComparison.Ordinal);
            if (spaceIndex > 0 &&
                DateTimeOffset.TryParse(line[..spaceIndex], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp))
            {
                var text = line.AsSpan(spaceIndex + 1);
                return new LogEntry(stream, LogPartsVaryInLength ? LogParts.RemoveTimestamps(text, timestamp) : LogParts.RemoveTimestamps(text), timestamp);
            }
        }

        return new LogEntry(stream, line, Timestamp: null);
    }

    /// <summary>
    /// Doubles every character that ends a PowerShell single-quoted string. Besides the ASCII apostrophe, PowerShell
    /// treats the typographic single quotes U+2018 to U+201B as quotes, so a path holding one of them could otherwise
    /// close the string and run the rest of the path as a command.
    /// </summary>
    internal static string EscapePowerShellSingleQuotedString(string value)
    {
        var result = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            result.Append(character);
            if (character is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                result.Append(character);
            }
        }

        return result.ToString();
    }
}
