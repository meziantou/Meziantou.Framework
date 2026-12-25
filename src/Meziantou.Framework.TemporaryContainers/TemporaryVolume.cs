using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers;

/// <summary>A temporary volume created from a <see cref="VolumeDefinition"/>. Dispose the instance to remove the volume.</summary>
/// <remarks>Disposing only removes the volume when this instance created it and <see cref="VolumeDefinition.ReuseId"/> is not set. A volume that already existed when <see cref="EnsureCreatedAsync(CancellationToken)"/> ran is adopted and left behind, so pointing a definition at an existing volume never destroys it. Disposing while the volume is being created cancels the creation, and removes what it created.</remarks>
public sealed class TemporaryVolume : IAsyncDisposable
{
    private readonly VolumeDefinition _definition;
    private readonly Resource _resource;
    private ContainerRuntime? _runtime;

    internal TemporaryVolume(VolumeDefinition definition)
    {
        definition.MakeReadOnly();
        _definition = definition;

        // Apple's runtime requires the name up front, so it is resolved here rather than assigned by the runtime.
        var name = definition.Name
            ?? (definition.ReuseId is { } reuseId ? ResourceNaming.GetReuseName(reuseId) : ResourceNaming.GetRandomName());
        _resource = new Resource(this, name, isReused: definition.ReuseId is not null);
    }

    /// <summary>Gets the volume name.</summary>
    public string Name => _resource.Name;

    /// <summary>Gets the definition owned by this volume. It is read-only.</summary>
    public VolumeDefinition Definition => _definition;

    /// <summary>Gets the container runtime in use.</summary>
    public ContainerRuntime Runtime => _runtime ??= _definition.Runtime;

    /// <summary>Creates the volume if it does not exist yet. An existing volume is adopted instead, and is not removed on dispose.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes once the volume exists.</returns>
    public Task EnsureCreatedAsync(CancellationToken cancellationToken = default) => _resource.EnsureCreatedAsync(EnsureSupportedAsync, cancellationToken);

    private async Task EnsureSupportedAsync(CancellationToken cancellationToken)
    {
        _runtime ??= _definition.Runtime;
        await _runtime.EnsureSupportedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates the volume with the runtime of the container that mounts it, so both always talk to the same engine.</summary>
    internal async Task EnsureCreatedAsync(ContainerRuntime containerRuntime, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_resource.IsDisposed, this);

        // A volume created in one engine is invisible to another, which surfaces as an unexplained empty directory
        // rather than as an error. A volume that was not pinned to a runtime follows the container instead of resolving
        // one of its own.
        if (_runtime is null && _definition.Runtime == ContainerRuntime.Auto)
            _runtime = containerRuntime;

        var volumeRuntime = await Runtime.GetEffectiveRuntimeAsync(cancellationToken).ConfigureAwait(false);
        if (volumeRuntime != containerRuntime)
            throw new InvalidOperationException($"The volume '{Name}' uses the '{volumeRuntime}' runtime, but the container uses '{containerRuntime}'. Both must use the same runtime.");

        await EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Determines whether the volume exists.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> if the volume exists; otherwise, <see langword="false"/>.</returns>
    public async Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_resource.IsDisposed, this);
        await EnsureSupportedAsync(cancellationToken).ConfigureAwait(false);
        return await Runtime.VolumeExistsAsync(Name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes the volume.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes once the volume is removed.</returns>
    /// <exception cref="InvalidOperationException">The volume could not be removed, for instance because a container still uses it.</exception>
    public Task DeleteAsync(CancellationToken cancellationToken = default) => _resource.DeleteAsync(EnsureSupportedAsync, cancellationToken);

    /// <summary>Removes the volume when this instance created it and <see cref="VolumeDefinition.ReuseId"/> is not set. Cleanup is best-effort, bounded in time, and never throws.</summary>
    /// <returns>A task that completes once cleanup finishes.</returns>
    public ValueTask DisposeAsync() => _resource.DisposeAsync();

    private sealed class Resource(TemporaryVolume owner, string name, bool isReused) : NamedResource(name, isReused)
    {
        protected override string Kind => "volume";

        protected override Task<IReadOnlyDictionary<string, string>?> GetLabelsAsync(CancellationToken cancellationToken) => owner.Runtime.GetVolumeLabelsAsync(Name, cancellationToken);

        protected override Task CreateAsync(string instanceId, CancellationToken cancellationToken) => owner.Runtime.CreateVolumeAsync(owner._definition, Name, instanceId, cancellationToken);

        protected override Task DeleteCoreAsync(CancellationToken cancellationToken) => owner.Runtime.DeleteVolumeAsync(Name, cancellationToken);
    }
}
