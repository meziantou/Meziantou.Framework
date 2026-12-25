namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>The life of a resource the runtime knows by its name (a volume or a network): it is created once, and removed only when this instance created it.</summary>
internal abstract class NamedResource : IAsyncDisposable
{
    // A wedged daemon must not hang the teardown of a test run.
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromMinutes(1);

    // Several containers can use the resource and be started at the same time, so the creation is serialized: two callers
    // probing at once would otherwise both create it.
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly CancellationTokenSource _disposeCancellation = new();

    // Recorded in the labels of the resource. A runtime that answers the creation of an existing resource with a success
    // does not say who created it, and the label does.
    private readonly string _instanceId = Guid.NewGuid().ToString("N");
    private readonly bool _isReused;
    private volatile bool _created;
    private bool _owned;
    private bool _isCreationPending;
    private int _disposed;

    /// <param name="name">The name of the resource.</param>
    /// <param name="isReused">Whether the resource outlives the instance.</param>
    protected NamedResource(string name, bool isReused)
    {
        Name = name;
        _isReused = isReused;
    }

    public string Name { get; }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>What the resource is, to describe a failure.</summary>
    protected abstract string Kind { get; }

    /// <summary>Reads the labels of the resource. Returns <see langword="null"/> when it does not exist.</summary>
    protected abstract Task<IReadOnlyDictionary<string, string>?> GetLabelsAsync(CancellationToken cancellationToken);

    protected abstract Task CreateAsync(string instanceId, CancellationToken cancellationToken);

    protected abstract Task DeleteCoreAsync(CancellationToken cancellationToken);

    public async Task EnsureCreatedAsync(Func<CancellationToken, Task> ensureSupported, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_created)
            return;

        await RunExclusiveAsync(async ct =>
        {
            if (_created)
                return;

            await ensureSupported(ct).ConfigureAwait(false);
            await CreateIfMissingAsync(ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task CreateIfMissingAsync(CancellationToken cancellationToken)
    {
        // Probing first keeps the creation idempotent on the runtimes that reject an existing name, and a resource that
        // already exists belongs to somebody else, so dispose must not delete it. The exception is the one an earlier
        // attempt of this instance created before it was canceled.
        if (await GetLabelsAsync(cancellationToken).ConfigureAwait(false) is { } existingLabels)
        {
            SetCreated(existingLabels);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var isEarlierCreationPending = _isCreationPending;
        _isCreationPending = true;
        try
        {
            await PendingCreation.RunAsync(async ct =>
            {
                await CreateAsync(_instanceId, ct).ConfigureAwait(false);
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // A creation that the runtime refused leaves nothing to look for when the instance is disposed
            _isCreationPending = isEarlierCreationPending || PendingCreation.IsWithoutAnswer(ex);
            if (ex is not ContainerRuntimeException)
                throw;

            // Another process created the resource between the probe and the creation, and the runtime refused the name.
            // The resource is the one to use, and it is not ours to remove.
            if (await GetLabelsAsync(cancellationToken).ConfigureAwait(false) is not { } concurrentLabels)
                throw;

            SetCreated(concurrentLabels);
            return;
        }

        // The runtimes that answer the creation of an existing resource with a success leave its labels untouched, so a
        // resource another process created in the meantime does not have the instance of this one.
        SetCreated(await GetLabelsAsync(cancellationToken).ConfigureAwait(false));
    }

    private void SetCreated(IReadOnlyDictionary<string, string>? labels)
    {
        _owned = IsOwned(labels);
        _isCreationPending = false;
        _created = true;
    }

    private bool IsOwned(IReadOnlyDictionary<string, string>? labels)
        => labels is not null && labels.TryGetValue(ResourceLabels.Instance, out var instanceId) && string.Equals(instanceId, _instanceId, StringComparison.Ordinal);

    public async Task DeleteAsync(Func<CancellationToken, Task> ensureSupported, CancellationToken cancellationToken)
    {
        await RunExclusiveAsync(async ct =>
        {
            await ensureSupported(ct).ConfigureAwait(false);
            await DeleteCoreAsync(ct).ConfigureAwait(false);

            // The runtimes report "still in use" the same way they report "already gone", so the outcome is confirmed
            // rather than inferred from an exit code.
            if (await GetLabelsAsync(ct).ConfigureAwait(false) is not null)
                throw new InvalidOperationException($"The {Kind} '{Name}' could not be removed. It is probably still used by a container.");

            _created = false;
            _owned = false;
            _isCreationPending = false;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task RunExclusiveAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCancellation.Token);
        try
        {
            await _lock.WaitAsync(cts.Token).ConfigureAwait(false);
            try
            {
                await operation(cts.Token).ConfigureAwait(false);
            }
            finally
            {
                _lock.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (OperationCanceledException ex) when (IsDisposed)
        {
            throw new ObjectDisposedException($"The {Kind} '{Name}' was disposed while it was used.", ex);
        }
    }

    /// <summary>Removes the resource when this instance created it, including when its creation is still running. Cleanup is best-effort, bounded in time, and never throws.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        using var cts = new CancellationTokenSource(CleanupTimeout);
        try
        {
            await _disposeCancellation.CancelAsync().ConfigureAwait(false);

            // The lock is not released: nothing can use the resource any more
            await _lock.WaitAsync(cts.Token).ConfigureAwait(false);
            _lock.Dispose();
            _disposeCancellation.Dispose();

            if (_isReused)
                return;

            if (_owned || (_isCreationPending && await PendingCreation.WaitUntilCreatedAsync(async ct => await GetLabelsAsync(ct).ConfigureAwait(false) is { } labels ? IsOwned(labels) : null, cts.Token).ConfigureAwait(false)))
                await DeleteCoreAsync(cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort cleanup: ignore failures during disposal.
        }
    }
}
