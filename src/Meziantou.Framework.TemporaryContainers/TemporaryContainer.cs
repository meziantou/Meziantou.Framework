using System.Text;
using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers;

/// <summary>A temporary container created from a <see cref="ContainerDefinition"/>. Dispose the instance to remove the container (unless <see cref="ContainerDefinition.ReuseId"/> is set).</summary>
/// <remarks>
/// <para><see cref="EnsureCreatedAsync"/>, <see cref="StartAsync"/>, <see cref="RestartAsync"/> and <see cref="DeleteAsync"/> can be called concurrently: a call waits for the previous one. The members that read the container or run something in it can be called at any time once it is created.</para>
/// <para><see cref="DisposeAsync"/> can be called while the container is created or started: the pending call throws an <see cref="ObjectDisposedException"/>, and the container is removed.</para>
/// </remarks>
public partial class TemporaryContainer : IAsyncDisposable
{
    // A wedged daemon must not hang the teardown of a test run: the cleanup done by a dispose has a deadline of its own,
    // which nothing the caller does can cancel.
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromMinutes(1);

    // Describing a startup failure must not take as long as the startup it describes.
    private static readonly TimeSpan DiagnosticsTimeout = TimeSpan.FromSeconds(10);

    // The state is read next to a wait that is usually short, and asking for it runs a command with some runtimes.
    private static readonly TimeSpan ExitPollInterval = TimeSpan.FromSeconds(1);

    private const int MaxHostPortConflictAttempts = 3;

    private readonly ContainerDefinition _definition;
    private readonly ContainerCreation _creation = new();
    private readonly bool _hasGeneratedName;

    // Two concurrent calls would otherwise create two containers with the same name, and the one that is refused would
    // remove the container of the other one.
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCancellation = new();
    private ContainerRuntime? _runtime;
    private string? _id;
    private string? _name;
    private string? _builtImage;
    private Dictionary<int, int>? _portMap;
    private Dictionary<int, string>? _portHostAddresses;
    private DateTimeOffset? _startedAt;
    private LogCursor? _currentRunLogStart;
    private CancellationTokenSource? _forwardLogsCancellationTokenSource;
    private Task? _forwardLogsTask;
    private volatile bool _created;
    private volatile bool _disposed;

    /// <summary>Whether a creation failed without the runtime saying whether the container exists.</summary>
    private bool _isCreationPending;
    private int _disposeStarted;

    internal TemporaryContainer(ContainerDefinition definition)
    {
        // A container the runtime created while the request failed (a cancellation that arrives while the daemon creates
        // it) has no id anyone knows, so it is named up front: the name is what finds it and removes it.
        if (definition.Name is null && definition.ReuseId is null)
        {
            definition.AssignGeneratedName(ResourceNaming.GetRandomName());
            _hasGeneratedName = true;
        }

        definition.Creation = _creation;
        definition.MakeReadOnly();
        _definition = definition;
    }

    /// <summary>Gets the container id.</summary>
    /// <exception cref="InvalidOperationException">The container has not been created yet.</exception>
    public string Id => _id ?? throw new InvalidOperationException("The container has not been created yet. Call StartAsync or EnsureCreatedAsync first.");

    /// <summary>Whether the runtime created the container, or found the one to reuse.</summary>
    internal bool HasId => _id is not null;

    /// <summary>Gets the container name.</summary>
    /// <exception cref="InvalidOperationException">The container has not been created yet.</exception>
    public string Name => _name ?? throw new InvalidOperationException("The container has not been created yet. Call StartAsync or EnsureCreatedAsync first.");

    /// <summary>Gets the definition owned by this container. It is read-only: the container reads it at every step of its life.</summary>
    public ContainerDefinition Definition => _definition;

    /// <summary>Gets the container runtime in use.</summary>
    public ContainerRuntime Runtime => _runtime ??= _definition.Runtime;

    /// <summary>Resolves the runtime and checks that it can actually be used, which may run a command or open a connection.</summary>
    private async Task EnsureRuntimeSupportedAsync(CancellationToken cancellationToken)
    {
        _runtime ??= _definition.Runtime;
        await _runtime.EnsureSupportedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates the container if it does not exist yet, without starting it. When <see cref="ContainerDefinition.ReuseId"/> is set, an existing matching container is adopted instead.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes once the container exists.</returns>
    /// <remarks>When the creation is canceled, the runtime can still be creating the container. The method waits for its answer to remove the container, for about 10 seconds at most.</remarks>
    /// <exception cref="InvalidOperationException">The container found through <see cref="ContainerDefinition.ReuseId"/> was created from a different definition.</exception>
    public async Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_created)
            return;

        await RunExclusiveAsync(EnsureCreatedCoreAsync, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs an operation that changes the container, one at a time. Disposing the container cancels it.</summary>
    private async Task RunExclusiveAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        await RunUntilDisposedAsync(async ct =>
        {
            await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await operation(ct).ConfigureAwait(false);
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task RunUntilDisposedAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCancellation.Token);
        try
        {
            await operation(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The exception holds the token of the caller rather than the one of this method
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (OperationCanceledException ex) when (_disposed)
        {
            throw new ObjectDisposedException("The container was disposed while it was used.", ex);
        }
    }

    private async Task EnsureCreatedCoreAsync(CancellationToken cancellationToken)
    {
        if (_created)
            return;

        EnsureReusedResourcesHaveAName();
        await EnsureRuntimeSupportedAsync(cancellationToken).ConfigureAwait(false);
        await EnsureOwnedVolumesCreatedAsync(cancellationToken).ConfigureAwait(false);
        await EnsureTemporaryNetworksCreatedAsync(cancellationToken).ConfigureAwait(false);

        // A previous attempt may have created the container and failed afterwards: that container is the one to use,
        // rather than a second one whose id would replace the first and leave it behind.
        _id ??= await CreateContainerAsync(cancellationToken).ConfigureAwait(false);

        var info = await InspectAsync(cancellationToken).ConfigureAwait(false);
        if (_definition.ReuseId is not null)
            AdoptReusedContainer(info);

        _name = info.Name;
        if (_definition.Image is DockerfileImage && info.Image is { } image && image.Contains(ResourceNaming.BuiltImagePrefix, StringComparison.Ordinal))
            _builtImage = image;

        // Another process can have created the container while this one was building the image, which nobody uses then
        if (_definition.ReuseId is not null && _creation.BuiltImages.Exists(builtImage => info.Image?.Contains(builtImage, StringComparison.Ordinal) is not true))
        {
            try
            {
                await DeleteUnusedImagesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ContainerRuntimeException)
            {
                // The container can be used without this. A later cleanup finds the image by its labels.
            }
        }

        _created = true;

        if (_definition.ReuseId is not null && info.State is ContainerState.Running)
        {
            _startedAt = info.StartedAt;
            _currentRunLogStart = GetRunLogStart(info);
            StartForwardingLogs();
        }
    }

    /// <summary>Refuses a container that outlives the run and uses resources that do not: their name changes with each run, so the container could never be reused.</summary>
    private void EnsureReusedResourcesHaveAName()
    {
        if (_definition.ReuseId is null)
            return;

        foreach (var mount in _definition.Mounts)
        {
            if (mount is OwnedVolumeMount { Volume.Definition: { Name: null, ReuseId: null } })
                throw new InvalidOperationException($"The container is reused through '{_definition.ReuseId}', but the temporary volume mounted at '{mount.ContainerPath}' has neither a {nameof(VolumeDefinition.Name)} nor a {nameof(VolumeDefinition.ReuseId)}, so each run would use another volume. Set {nameof(VolumeDefinition)}.{nameof(VolumeDefinition.ReuseId)}.");
        }

        foreach (var attachment in _definition.Network.Attachments)
        {
            if (attachment.TemporaryNetwork is { Definition: { Name: null, ReuseId: null } })
                throw new InvalidOperationException($"The container is reused through '{_definition.ReuseId}', but the temporary network '{attachment.Network}' has neither a {nameof(NetworkDefinition.Name)} nor a {nameof(NetworkDefinition.ReuseId)}, so each run would use another network. Set {nameof(NetworkDefinition)}.{nameof(NetworkDefinition.ReuseId)}.");
        }
    }

    private async Task<string> CreateContainerAsync(CancellationToken cancellationToken)
    {
        _creation.IsRequested = false;
        try
        {
            var id = await Runtime.EnsureCreatedAsync(_definition, cancellationToken).ConfigureAwait(false);

            // The runtime ends a creation that is canceled, so that the container is known
            cancellationToken.ThrowIfCancellationRequested();
            return id;
        }
        catch (Exception ex)
        {
            await RemoveFailedCreationAsync(ex, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Removes what a creation that failed left behind, without ever throwing. What cannot be removed in time is removed when the container is disposed.</summary>
    private async Task RemoveFailedCreationAsync(Exception exception, CancellationToken cancellationToken)
    {
        // Without an answer, the runtime can create the container later
        _isCreationPending = _creation.IsRequested && PendingCreation.IsWithoutAnswer(exception);

        using var cts = new CancellationTokenSource(PendingCreation.GetCleanupTimeout(cancellationToken));
        try
        {
            await DeleteFailedCreationAsync(cts.Token).ConfigureAwait(false);
        }
        catch
        {
            _isCreationPending |= _creation.IsRequested;
        }
    }

    private async Task DeleteFailedCreationAsync(CancellationToken cancellationToken)
    {
        // A container that is reused is meant to stay, and another process may already use it
        if (_definition.ReuseId is not null)
        {
            await DeleteUnusedImagesAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_definition.Name is { } name)
        {
            var isCreated = _isCreationPending
                ? await PendingCreation.WaitUntilCreatedAsync(ct => FindCreatedContainerAsync(name, ct), cancellationToken).ConfigureAwait(false)
                : await FindCreatedContainerAsync(name, cancellationToken).ConfigureAwait(false) is true;

            if (isCreated)
                await Runtime.DeleteAsync(name, cancellationToken).ConfigureAwait(false);
        }

        _isCreationPending = false;
        await DeleteBuiltImagesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Looks for the container by its name. Returns <see langword="null"/> when it does not exist, and otherwise whether this instance created it.</summary>
    private async Task<bool?> FindCreatedContainerAsync(string name, CancellationToken cancellationToken)
    {
        if (!await Runtime.ExistsAsync(name, cancellationToken).ConfigureAwait(false))
            return null;

        // Nobody else knows a name that was generated
        if (_hasGeneratedName)
            return true;

        var info = await Runtime.InspectAsync(name, cancellationToken).ConfigureAwait(false);
        return info.Labels.TryGetValue(ResourceLabels.Instance, out var instanceId) && string.Equals(instanceId, _creation.InstanceId, StringComparison.Ordinal);
    }

    /// <summary>Removes the images built for a reused container that this instance did not create.</summary>
    private async Task DeleteUnusedImagesAsync(CancellationToken cancellationToken)
    {
        if (_creation.BuiltImages.Count is 0 || !Runtime.SupportsImageCleanup)
            return;

        var name = _definition.Name ?? ResourceNaming.GetReuseName(_definition.ReuseId!);
        var usedImage = await Runtime.ExistsAsync(name, cancellationToken).ConfigureAwait(false) ? (await Runtime.InspectAsync(name, cancellationToken).ConfigureAwait(false)).Image : null;
        foreach (var image in _creation.BuiltImages.ToArray())
        {
            if (usedImage?.Contains(image, StringComparison.Ordinal) is not true)
                await Runtime.DeleteImageAsync(image, cancellationToken).ConfigureAwait(false);

            _creation.BuiltImages.Remove(image);
        }
    }

    /// <summary>Checks that the container found through the reuse identifier was created from this definition, and reads back the credentials it was created with.</summary>
    private void AdoptReusedContainer(ContainerInfo info)
    {
        // A container created by an earlier version of the library has no hash, and is adopted as it always was.
        if (IsDifferent(ResourceLabels.ConfigurationHash, _definition.ConfigurationHash) || IsDifferent(ResourceLabels.DockerfileHash, _definition.DockerfileHash))
        {
            _id = null;
            throw new InvalidOperationException($"The container '{info.Name}' reused through '{_definition.ReuseId}' was created from a different definition, so it cannot serve this one. Remove it (ContainerRuntime.CleanupAsync with IncludeReusedResources) or use another ReuseId.");
        }

        // The credentials the database helpers generate differ from one process to the next, and the container only
        // knows the ones of the process that created it.
        _definition.AdoptGeneratedEnvironmentValues(info.Environment);

        bool IsDifferent(string label, string? expected) => info.Labels.TryGetValue(label, out var value) && expected is not null && !string.Equals(value, expected, StringComparison.Ordinal);
    }

    /// <summary>Creates the container if needed, starts it, refreshes the published-port mapping, and runs the registered wait strategies.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes once the container is started and ready.</returns>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await RunExclusiveAsync(StartCoreAsync, cancellationToken).ConfigureAwait(false);
        await WaitUntilReadyAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await EnsureCreatedCoreAsync(cancellationToken).ConfigureAwait(false);
            var state = await PrepareLogsForStartAsync(restarting: false, cancellationToken).ConfigureAwait(false);
            try
            {
                // The runtimes refuse to start a container that is paused
                if (state is ContainerState.Paused)
                    await Runtime.UnpauseAsync(Id, cancellationToken).ConfigureAwait(false);
                else
                    await Runtime.StartAsync(Id, cancellationToken).ConfigureAwait(false);

                break;
            }
            catch (Exception ex) when (attempt < MaxHostPortConflictAttempts && _definition.ReuseId is null && _definition.Ports.Any(static port => port.HostPort is null) && Runtime.IsHostPortConflict(ex))
            {
                // The runtime picked the random host ports when it created the container, and another process took one
                // of them before the container started. A new container gets new ones.
                await DeleteCoreAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        var previousStart = _startedAt;
        await RefreshStateAsync(cancellationToken).ConfigureAwait(false);

        // A container that actually started again (rather than one that was already running) begins a new run: the pump
        // of the earlier run, which may not have noticed yet that the container exited, is replaced.
        if (_startedAt != previousStart)
            await StopForwardingLogsAsync().ConfigureAwait(false);

        StartForwardingLogs();
    }

    /// <summary>Runs the registered wait strategies, bounded by <see cref="ContainerDefinition.StartupTimeout"/>.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes once every wait strategy has completed.</returns>
    /// <exception cref="TimeoutException">The container was not ready within <see cref="ContainerDefinition.StartupTimeout"/>.</exception>
    public async Task WaitUntilReadyAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_definition.WaitStrategies.Count == 0)
            return;

        await RunUntilDisposedAsync(WaitUntilReadyCoreAsync, cancellationToken).ConfigureAwait(false);
    }

    private async Task WaitUntilReadyCoreAsync(CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_definition.StartupTimeout);
        foreach (var strategy in _definition.WaitStrategies)
        {
            try
            {
                await strategy.WaitAsync(this, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // Only the startup timeout is reported as one: a strategy that gives up on its own (an HTTP client with a
                // timeout of its own, for instance) reports its own failure.
                throw new TimeoutException(await BuildStartupTimeoutMessageAsync(strategy).ConfigureAwait(false), ex);
            }
        }
    }

    /// <summary>Describes a startup that timed out with what explains it: the strategy that did not complete, the state of the container, and what it printed.</summary>
    private async Task<string> BuildStartupTimeoutMessageAsync(IWaitStrategy strategy)
    {
        var message = new StringBuilder();
        message.Append(CultureInfo.InvariantCulture, $"The container was not ready within {_definition.StartupTimeout}: the wait strategy '{strategy}' did not complete.");

        using var cts = new CancellationTokenSource(DiagnosticsTimeout);
        try
        {
            var info = await InspectAsync(cts.Token).ConfigureAwait(false);
            FailureMessage.AppendState(message, info);
            FailureMessage.AppendLogs(message, await ReadLastLogLinesAsync(cts.Token).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            // The runtime did not answer: the timeout is still the failure to report.
            message.Append(" The state of the container could not be read: ").Append(ex.Message);
        }

        return message.ToString();
    }

    /// <summary>Reads the last lines the container wrote during its current run.</summary>
    private async Task<IReadOnlyCollection<string>> ReadLastLogLinesAsync(CancellationToken cancellationToken)
    {
        var tail = new Queue<string>(FailureMessage.MaxLogLines);
        await foreach (var entry in GetLogsAfterAsync(CreateCurrentRunLogCursor(), follow: false, FailureMessage.MaxLogLines, cancellationToken).ConfigureAwait(false))
            FailureMessage.AddLogLine(tail, entry);

        return tail;
    }

    /// <summary>Runs a wait that only looks at what the container does from the outside, and ends it when the container is no longer running: what it waits for cannot happen any more.</summary>
    /// <param name="wait">The wait. It starts once the container is known to be running, so the ports are published.</param>
    /// <param name="description">What is waited for, to describe a failure.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    internal async Task WaitWhileRunningAsync(Func<CancellationToken, Task> wait, string description, CancellationToken cancellationToken)
    {
        if (await GetExitedStateAsync(cancellationToken).ConfigureAwait(false) is { } exited)
            throw await CreateExitedExceptionAsync(exited, description, innerException: null).ConfigureAwait(false);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var waitTask = wait(cts.Token);
        var exitTask = WaitUntilExitedAsync(cts.Token);
        var completedTask = await Task.WhenAny(waitTask, exitTask).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        if (completedTask == waitTask)
        {
            await ((Task)exitTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                await waitTask.ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is ContainerRuntimeException or InvalidOperationException && !cancellationToken.IsCancellationRequested)
            {
                // The failure can be a consequence of the exit, which explains it better
                if (await GetExitedStateAsync(cancellationToken).ConfigureAwait(false) is not { } state)
                    throw;

                throw await CreateExitedExceptionAsync(state, description, ex).ConfigureAwait(false);
            }
        }

        await waitTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        throw await CreateExitedExceptionAsync(await exitTask.ConfigureAwait(false), description, innerException: null).ConfigureAwait(false);
    }

    private async Task<ContainerInfo> WaitUntilExitedAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            await Task.Delay(ExitPollInterval, cancellationToken).ConfigureAwait(false);
            if (await GetExitedStateAsync(cancellationToken).ConfigureAwait(false) is { } exited)
                return exited;
        }
    }

    /// <summary>Gets the state of the container when it is no longer running. Returns <see langword="null"/> when it runs, or when the runtime does not answer.</summary>
    private async Task<ContainerInfo?> GetExitedStateAsync(CancellationToken cancellationToken)
    {
        var id = RequireId();
        try
        {
            var info = await Runtime.InspectAsync(id, cancellationToken).ConfigureAwait(false);
            return info.State is ContainerState.Exited or ContainerState.Removed ? info : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
        }

        try
        {
            return await Runtime.ExistsAsync(id, cancellationToken).ConfigureAwait(false) ? null : new ContainerInfo { Id = id, Name = _name ?? "", State = ContainerState.Removed };
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<InvalidOperationException> CreateExitedExceptionAsync(ContainerInfo info, string description, Exception? innerException)
    {
        var message = new StringBuilder();
        message.Append(CultureInfo.InvariantCulture, $"The container stopped before the wait for '{description}' completed.");
        FailureMessage.AppendState(message, info);

        using var cts = new CancellationTokenSource(DiagnosticsTimeout);
        try
        {
            FailureMessage.AppendLogs(message, await ReadLastLogLinesAsync(cts.Token).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            message.Append(" The logs of the container could not be read: ").Append(ex.Message);
        }

        return new InvalidOperationException(message.ToString(), innerException);
    }

    /// <summary>Gets the host port mapped to the specified container port.</summary>
    /// <param name="containerPort">The container port.</param>
    /// <returns>The host port.</returns>
    /// <exception cref="InvalidOperationException">The port mapping is not available (the container has not been started) or the port is not published.</exception>
    public int GetMappedPort(int containerPort)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_portMap is null)
            throw new InvalidOperationException("The port mapping is not available. Call StartAsync first.");

        if (_portMap.TryGetValue(containerPort, out var hostPort))
            return hostPort;

        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Container port {containerPort} is not published."));
    }

    /// <summary>Gets the host address at which the specified published container port is reached from this machine.</summary>
    /// <param name="containerPort">The container port.</param>
    /// <returns>
    /// The host name or IP address to connect to, together with <see cref="GetMappedPort"/>. An IPv6 address is returned without brackets.
    /// <list type="bullet">
    /// <item><description>A port bound to a specific address (<see cref="ContainerPort.HostIp"/>) is reached on that address.</description></item>
    /// <item><description>A port bound to every interface is reached on the host of a daemon that runs on another machine (a <c>tcp://</c> or <c>ssh://</c> endpoint), and on the loopback address otherwise.</description></item>
    /// </list>
    /// </returns>
    /// <exception cref="InvalidOperationException">The port mapping is not available (the container has not been started) or the port is not published.</exception>
    public string GetHostAddress(int containerPort)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_portHostAddresses is null)
            throw new InvalidOperationException("The port mapping is not available. Call StartAsync first.");

        if (_portHostAddresses.TryGetValue(containerPort, out var hostAddress))
            return hostAddress;

        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Container port {containerPort} is not published."));
    }

    /// <summary>Removes the container, and the image built for it, unless <see cref="ContainerDefinition.ReuseId"/> is set. Cleanup is best-effort, bounded in time, and never throws.</summary>
    /// <returns>A task that completes once cleanup finishes.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
            return;

        _disposed = true;

        using var cts = new CancellationTokenSource(CleanupTimeout);
        try
        {
            // A start that is still running is canceled, and removes what it created. The lock is not released: nothing can
            // change the container any more.
            await _disposeCancellation.CancelAsync().ConfigureAwait(false);
            await _lifecycleLock.WaitAsync(cts.Token).ConfigureAwait(false);
            _lifecycleLock.Dispose();
            _disposeCancellation.Dispose();

            await StopForwardingLogsBeforeRemovalAsync(_id).ConfigureAwait(false);

            if (_definition.ReuseId is not null)
                return;

            if (_id is not null)
            {
                await Runtime.DeleteAsync(_id, cts.Token).ConfigureAwait(false);
                await DeleteBuiltImagesAsync(cts.Token).ConfigureAwait(false);
            }
            else if (_isCreationPending || _creation.BuiltImages.Count > 0)
            {
                await DeleteFailedCreationAsync(cts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort cleanup: ignore failures during disposal.
        }
    }

    /// <summary>Removes the images built from a Dockerfile for this container. The container is removed first, since a runtime refuses to remove an image a container still uses.</summary>
    private async Task DeleteBuiltImagesAsync(CancellationToken cancellationToken)
    {
        if (!Runtime.SupportsImageCleanup)
            return;

        if (_builtImage is { } builtImage && !_creation.BuiltImages.Exists(image => builtImage.Contains(image, StringComparison.Ordinal)))
            await Runtime.DeleteImageAsync(builtImage, cancellationToken).ConfigureAwait(false);

        _builtImage = null;
        foreach (var image in _creation.BuiltImages.ToArray())
        {
            await Runtime.DeleteImageAsync(image, cancellationToken).ConfigureAwait(false);
            _creation.BuiltImages.Remove(image);
        }
    }

    /// <summary>Creates the volumes added through <see cref="ContainerMountCollection.AddVolume(TemporaryVolume, string, bool)"/>, so a mount never silently resolves to an empty volume the runtime auto-created.</summary>
    private async Task EnsureOwnedVolumesCreatedAsync(CancellationToken cancellationToken)
    {
        ContainerRuntime? effectiveRuntime = null;
        foreach (var mount in _definition.Mounts)
        {
            if (mount is not OwnedVolumeMount owned)
                continue;

            effectiveRuntime ??= await Runtime.GetEffectiveRuntimeAsync(cancellationToken).ConfigureAwait(false);
            await owned.Volume.EnsureCreatedAsync(effectiveRuntime, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Creates the networks added through <see cref="ContainerNetworkOptions.Add(TemporaryNetwork, string[])"/>, which the container cannot be connected to before they exist.</summary>
    private async Task EnsureTemporaryNetworksCreatedAsync(CancellationToken cancellationToken)
    {
        ContainerRuntime? effectiveRuntime = null;
        foreach (var attachment in _definition.Network.Attachments)
        {
            if (attachment.TemporaryNetwork is not { } network)
                continue;

            effectiveRuntime ??= await Runtime.GetEffectiveRuntimeAsync(cancellationToken).ConfigureAwait(false);
            await network.EnsureCreatedAsync(effectiveRuntime, cancellationToken).ConfigureAwait(false);
        }
    }

    private string RequireId()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _id ?? throw new InvalidOperationException("The container has not been created yet. Call StartAsync or EnsureCreatedAsync first.");
    }
}
