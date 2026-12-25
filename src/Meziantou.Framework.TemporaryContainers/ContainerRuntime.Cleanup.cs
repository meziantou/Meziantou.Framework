using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers;

public partial class ContainerRuntime
{
    /// <summary>Removes the containers, images, volumes and networks this library left behind, for instance by a run that was interrupted before it could dispose them.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The removed resources.</returns>
    /// <exception cref="InvalidOperationException">The runtime is not available.</exception>
    public Task<ContainerCleanupResult> CleanupAsync(CancellationToken cancellationToken = default)
        => CleanupAsync(new ContainerCleanupOptions(), cancellationToken);

    /// <summary>Removes the containers, images, volumes and networks this library left behind, for instance by a run that was interrupted before it could dispose them.</summary>
    /// <param name="options">What to remove. By default, only the resources whose creating process is gone.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The removed resources.</returns>
    /// <exception cref="InvalidOperationException">The runtime is not available.</exception>
    /// <remarks>The resources of the current process are never removed, whatever the scope: a cleanup at the beginning of a test run cannot break the containers that run is about to use, nor its reaper.</remarks>
    public async Task<ContainerCleanupResult> CleanupAsync(ContainerCleanupOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        await EnsureSupportedAsync(cancellationToken).ConfigureAwait(false);
        var runtime = await GetEffectiveRuntimeAsync(cancellationToken).ConfigureAwait(false);

        var removedContainers = new List<string>();
        var removedImages = new List<string>();
        var removedVolumes = new List<string>();
        var removedNetworks = new List<string>();
        var errors = new List<Exception>();
        var now = DateTimeOffset.UtcNow;
        var isRemoteDaemon = await IsRemoteDaemonAsync(runtime, cancellationToken).ConfigureAwait(false);

        if (options.IncludeContainers)
        {
            foreach (var container in await ListSafeAsync(runtime.ListManagedContainersAsync, errors, cancellationToken).ConfigureAwait(false))
            {
                if (!ShouldRemove(container, options, now, isRemoteDaemon))
                    continue;

                try
                {
                    await runtime.DeleteAsync(container.Id, cancellationToken).ConfigureAwait(false);
                    removedContainers.Add(container.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Add(ex);
                }
            }
        }

        // Images, volumes and networks come after the containers: a runtime refuses to remove an image, a volume or a
        // network a container still uses, and the containers that used these ones have just been removed.
        if (options.IncludeImages && runtime.SupportsImageCleanup)
        {
            foreach (var image in await ListSafeAsync(runtime.ListManagedImagesAsync, errors, cancellationToken).ConfigureAwait(false))
            {
                if (!ShouldRemove(image, options, now, isRemoteDaemon))
                    continue;

                try
                {
                    await runtime.DeleteImageAsync(image.Id, cancellationToken).ConfigureAwait(false);
                    removedImages.Add(image.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Add(ex);
                }
            }
        }

        if (options.IncludeVolumes && runtime.SupportsVolumes)
        {
            foreach (var volume in await ListSafeAsync(runtime.ListManagedVolumesAsync, errors, cancellationToken).ConfigureAwait(false))
            {
                if (!ShouldRemove(volume, options, now, isRemoteDaemon))
                    continue;

                try
                {
                    await runtime.DeleteVolumeAsync(volume.Id, cancellationToken).ConfigureAwait(false);

                    // The runtimes report "still in use" the same way they report "already gone", so the outcome is
                    // confirmed rather than inferred from an exit code.
                    if (await runtime.VolumeExistsAsync(volume.Id, cancellationToken).ConfigureAwait(false))
                        errors.Add(new InvalidOperationException($"The volume '{volume.Id}' could not be removed. It is probably still used by a container."));
                    else
                        removedVolumes.Add(volume.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Add(ex);
                }
            }
        }

        if (options.IncludeNetworks && runtime.SupportsNetworks)
        {
            foreach (var network in await ListSafeAsync(runtime.ListManagedNetworksAsync, errors, cancellationToken).ConfigureAwait(false))
            {
                if (!ShouldRemove(network, options, now, isRemoteDaemon))
                    continue;

                try
                {
                    await runtime.DeleteNetworkAsync(network.Id, cancellationToken).ConfigureAwait(false);

                    // Same as the volumes: a network still in use is reported like one that is already gone.
                    if (await runtime.NetworkExistsAsync(network.Id, cancellationToken).ConfigureAwait(false))
                        errors.Add(new InvalidOperationException($"The network '{network.Id}' could not be removed. It is probably still used by a container."));
                    else
                        removedNetworks.Add(network.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Add(ex);
                }
            }
        }

        return new ContainerCleanupResult(removedContainers, removedImages, removedVolumes, removedNetworks, errors);
    }

    /// <summary>Determines whether several machines can use the daemon. The answer is <see langword="true"/> when it is not known, so that nothing is removed by mistake.</summary>
    private static async Task<bool> IsRemoteDaemonAsync(ContainerRuntime runtime, CancellationToken cancellationToken)
    {
        try
        {
            return await runtime.GetRemoteDaemonHostAsync(cancellationToken).ConfigureAwait(false) is not null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return true;
        }
    }

    /// <summary>Lists the containers created by this library, whichever process created them.</summary>
    internal virtual Task<IReadOnlyList<ManagedResource>> ListManagedContainersAsync(CancellationToken cancellationToken)
        => throw CreateNotSupportedException();

    /// <summary>Lists the volumes created by this library, whichever process created them.</summary>
    internal virtual Task<IReadOnlyList<ManagedResource>> ListManagedVolumesAsync(CancellationToken cancellationToken)
        => throw CreateNotSupportedException();

    /// <summary>Lists the images built by this library, whichever process built them.</summary>
    internal virtual Task<IReadOnlyList<ManagedResource>> ListManagedImagesAsync(CancellationToken cancellationToken)
        => throw CreateNotSupportedException();

    /// <summary>Lists the networks created by this library, whichever process created them.</summary>
    internal virtual Task<IReadOnlyList<ManagedResource>> ListManagedNetworksAsync(CancellationToken cancellationToken)
        => throw CreateNotSupportedException();

    internal virtual bool SupportsVolumes => true;

    /// <summary>Whether the images the runtime builds carry the labels of the library, so the cleanup can find them.</summary>
    internal virtual bool SupportsImageCleanup => false;

    /// <summary>Runs a listing without letting a failure on one kind of resource abort the whole cleanup.</summary>
    private static async Task<IReadOnlyList<ManagedResource>> ListSafeAsync(Func<CancellationToken, Task<IReadOnlyList<ManagedResource>>> list, List<Exception> errors, CancellationToken cancellationToken)
    {
        try
        {
            return await list(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Add(ex);
            return [];
        }
    }

    internal static bool ShouldRemove(ManagedResource resource, ContainerCleanupOptions options, DateTimeOffset now, bool isRemoteDaemon)
    {
        var labels = resource.Labels;
        if (!labels.ContainsKey(ResourceLabels.Managed))
            return false;

        // The containers of the current run are what the caller is about to use. The session is not enough to recognize
        // them: the reaper of the current run and its reused containers belong to no session.
        if (labels.TryGetValue(ResourceLabels.SessionId, out var sessionId) && string.Equals(sessionId, SessionIdentity.Current.SessionId, StringComparison.Ordinal))
            return false;

        if (ResourceOwnership.IsCreatedByCurrentProcess(labels))
            return false;

        if (!options.IncludeReusedResources && labels.ContainsKey(ResourceLabels.ReuseId))
            return false;

        if (options.MinimumAge > TimeSpan.Zero)
        {
            if (!labels.TryGetValue(ResourceLabels.CreatedAt, out var createdAtText) ||
                !long.TryParse(createdAtText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var createdAtMilliseconds))
            {
                // An age that cannot be read is not an age above the threshold.
                return false;
            }

            if (now - DateTimeOffset.FromUnixTimeMilliseconds(createdAtMilliseconds) < options.MinimumAge)
                return false;
        }

        return options.Scope is ContainerCleanupScope.All || ResourceOwnership.IsOwnerGone(labels, isRemoteDaemon);
    }
}
