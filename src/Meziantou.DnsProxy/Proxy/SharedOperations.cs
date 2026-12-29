namespace Meziantou.DnsProxy.Proxy;

/// <summary>
/// Runs one operation for the callers that ask for the same key at the same time. The result is not kept: once an operation
/// completes, successfully or not, the next caller starts a new one.
/// </summary>
internal sealed class SharedOperations<TKey, TResult>
    where TKey : notnull
{
    private readonly Dictionary<TKey, Operation> _operations = [];
    private readonly Lock _lock = new();

    /// <summary>Gets whether an operation is in progress for a key: <see cref="RunAsync"/> then waits for it.</summary>
    public bool IsRunning(TKey key)
    {
        lock (_lock)
        {
            return _operations.ContainsKey(key);
        }
    }

    /// <summary>Runs <paramref name="operation"/>, or waits for the one that is already in progress for the same key.</summary>
    /// <param name="key">The key of the operation.</param>
    /// <param name="operation">The operation. Its token is canceled when every caller that waits for the result has given up.</param>
    /// <param name="cancellationToken">Cancels the wait of this caller only.</param>
    public async Task<TResult> RunAsync(TKey key, Func<CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        bool isNew;
        Operation? current;
        lock (_lock)
        {
            isNew = !_operations.TryGetValue(key, out current);
            if (current is null)
            {
                current = new Operation();
                _operations.Add(key, current);
            }

            current.CallerCount++;
        }

        if (isNew)
        {
            _ = ExecuteAsync(key, current, operation);
        }

        try
        {
            return await current.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Leave(key, current);
        }
    }

    private async Task ExecuteAsync(TKey key, Operation current, Func<CancellationToken, Task<TResult>> operation)
    {
        try
        {
            var result = await operation(current.Cancellation.Token).ConfigureAwait(false);
            Remove(key, current);
            current.Completion.TrySetResult(result);
        }
        catch (Exception ex)
        {
            Remove(key, current);
            current.Completion.TrySetException(ex);

            // Every caller may have given up, so nobody observes the exception
            _ = current.Completion.Task.Exception;
        }
    }

    private void Leave(TKey key, Operation current)
    {
        lock (_lock)
        {
            current.CallerCount--;
            if (current.CallerCount > 0 || current.Completion.Task.IsCompleted)
                return;

            // The callers that arrive from now on must not wait for an operation that is being canceled
            RemoveCore(key, current);
        }

        current.Cancellation.Cancel();
    }

    private void Remove(TKey key, Operation current)
    {
        lock (_lock)
        {
            RemoveCore(key, current);
        }
    }

    private void RemoveCore(TKey key, Operation current)
    {
        if (_operations.TryGetValue(key, out var registered) && ReferenceEquals(registered, current))
        {
            _operations.Remove(key);
        }
    }

    private sealed class Operation
    {
        // Not disposed: it has no timer and no linked token, and a caller can cancel it while the operation completes
        public CancellationTokenSource Cancellation { get; } = new();

        public TaskCompletionSource<TResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallerCount { get; set; }
    }
}
