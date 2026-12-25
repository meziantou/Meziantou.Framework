using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers;

/// <summary>A temporary network created from a <see cref="NetworkDefinition"/>. Dispose the instance to remove the network.</summary>
/// <remarks>Disposing only removes the network when this instance created it and <see cref="NetworkDefinition.ReuseId"/> is not set. A network that already existed when <see cref="EnsureCreatedAsync(CancellationToken)"/> ran is adopted and left behind, so pointing a definition at an existing network never destroys it. Disposing while the network is being created cancels the creation, and removes what it created.</remarks>
public sealed class TemporaryNetwork : IAsyncDisposable
{
    private readonly NetworkDefinition _definition;
    private readonly Resource _resource;
    private ContainerRuntime? _runtime;

    internal TemporaryNetwork(NetworkDefinition definition)
    {
        definition.MakeReadOnly();
        _definition = definition;

        // The containers that join the network refer to it by name, so it is resolved here rather than assigned by the runtime.
        var name = definition.Name
            ?? (definition.ReuseId is { } reuseId ? ResourceNaming.GetReuseName(reuseId) : ResourceNaming.GetRandomName());
        _resource = new Resource(this, name, isReused: definition.ReuseId is not null);
    }

    /// <summary>Gets the network name.</summary>
    public string Name => _resource.Name;

    /// <summary>Gets the definition owned by this network. It is read-only.</summary>
    public NetworkDefinition Definition => _definition;

    /// <summary>Gets the container runtime in use.</summary>
    public ContainerRuntime Runtime => _runtime ??= _definition.Runtime;

    /// <summary>Creates the network if it does not exist yet. An existing network is adopted instead, and is not removed on dispose.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes once the network exists.</returns>
    public Task EnsureCreatedAsync(CancellationToken cancellationToken = default) => _resource.EnsureCreatedAsync(EnsureSupportedAsync, cancellationToken);

    private async Task EnsureSupportedAsync(CancellationToken cancellationToken)
    {
        _runtime ??= _definition.Runtime;
        await _runtime.EnsureSupportedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates the network with the runtime of the container that joins it, so both always talk to the same engine.</summary>
    internal async Task EnsureCreatedAsync(ContainerRuntime containerRuntime, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_resource.IsDisposed, this);

        // A network created in one engine is invisible to another, and the container would fail with a "network not
        // found" error that does not say why. A network that was not pinned to a runtime follows the container instead
        // of resolving one of its own.
        if (_runtime is null && _definition.Runtime == ContainerRuntime.Auto)
            _runtime = containerRuntime;

        var networkRuntime = await Runtime.GetEffectiveRuntimeAsync(cancellationToken).ConfigureAwait(false);
        if (networkRuntime != containerRuntime)
            throw new InvalidOperationException($"The network '{Name}' uses the '{networkRuntime}' runtime, but the container uses '{containerRuntime}'. Both must use the same runtime.");

        await EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Determines whether the network exists.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> if the network exists; otherwise, <see langword="false"/>.</returns>
    public async Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_resource.IsDisposed, this);
        await EnsureSupportedAsync(cancellationToken).ConfigureAwait(false);
        return await Runtime.NetworkExistsAsync(Name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes the network.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes once the network is removed.</returns>
    /// <exception cref="InvalidOperationException">The network could not be removed, for instance because a container still uses it.</exception>
    public Task DeleteAsync(CancellationToken cancellationToken = default) => _resource.DeleteAsync(EnsureSupportedAsync, cancellationToken);

    /// <summary>Removes the network when this instance created it and <see cref="NetworkDefinition.ReuseId"/> is not set. Cleanup is best-effort, bounded in time, and never throws.</summary>
    /// <returns>A task that completes once cleanup finishes.</returns>
    public ValueTask DisposeAsync() => _resource.DisposeAsync();

    private sealed class Resource(TemporaryNetwork owner, string name, bool isReused) : NamedResource(name, isReused)
    {
        protected override string Kind => "network";

        protected override Task<IReadOnlyDictionary<string, string>?> GetLabelsAsync(CancellationToken cancellationToken) => owner.Runtime.GetNetworkLabelsAsync(Name, cancellationToken);

        protected override Task CreateAsync(string instanceId, CancellationToken cancellationToken) => owner.Runtime.CreateNetworkAsync(owner._definition, Name, instanceId, cancellationToken);

        protected override Task DeleteCoreAsync(CancellationToken cancellationToken) => owner.Runtime.DeleteNetworkAsync(Name, cancellationToken);
    }
}
