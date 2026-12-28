using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Http.Caching;

/// <summary>
/// Prevents a request from storing a response when the key it is stored under was invalidated after the request started:
/// the response may be older than the change that invalidated the key.
/// </summary>
/// <remarks>
/// A tracker belongs to a store, so that all the handlers of the process that share the store cooperate. It only remembers
/// the invalidations that a request still in progress can conflict with, up to a maximum. Above it, the tracker forgets them,
/// and the requests in progress do not store their response: they may conflict with a forgotten invalidation.
/// </remarks>
internal sealed class CacheInvalidationTracker(int maximumInvalidationCount = CacheInvalidationTracker.DefaultMaximumInvalidationCount)
{
    /// <summary>An unsafe request usually invalidates 4 keys.</summary>
    internal const int DefaultMaximumInvalidationCount = 10_000;

    private static readonly ConditionalWeakTable<IHttpCacheStore, CacheInvalidationTracker> Trackers = [];

    private readonly Lock _lock = new();

    /// <summary>The value of <see cref="_sequence"/> when each operation in progress started, the oldest first.</summary>
    private readonly LinkedList<long> _operations = [];

    /// <summary>The last invalidation of each key, among the ones more recent than the oldest operation.</summary>
    private readonly Dictionary<string, long> _invalidatedKeys = new(StringComparer.Ordinal);

    /// <summary>The invalidations more recent than the oldest operation, the oldest first.</summary>
    private readonly Queue<(string Key, long Sequence)> _invalidations = [];

    private readonly Dictionary<string, List<TaskCompletionSource>> _writes = new(StringComparer.Ordinal);

    private long _sequence;

    /// <summary>The value of <see cref="_sequence"/> when the invalidations were last forgotten. The operations that started before cannot write.</summary>
    private long _forgottenSequence;

    /// <summary>Gets the number of invalidations the tracker remembers.</summary>
    internal int InvalidationCount
    {
        get
        {
            lock (_lock)
            {
                return _invalidations.Count;
            }
        }
    }

    public static CacheInvalidationTracker GetOrCreate(IHttpCacheStore store)
    {
        return Trackers.GetValue(store, _ => new CacheInvalidationTracker());
    }

    /// <summary>Starts an operation that can store responses. It must start before the store is read and before the request is sent.</summary>
    public Operation BeginOperation()
    {
        lock (_lock)
        {
            return new Operation(this, _operations.AddLast(_sequence));
        }
    }

    /// <summary>
    /// Prevents the operations that already started from writing the keys, and waits for the writes they already began. When
    /// the method returns, the entries of the keys can be removed from the store: the older responses do not come back.
    /// </summary>
    public async ValueTask InvalidateAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        List<Task>? pendingWrites = null;
        lock (_lock)
        {
            // Without any operation in progress, there is no older response to reject
            if (_operations.Count is 0)
                return;

            _sequence++;
            foreach (var key in keys)
            {
                _invalidatedKeys[key] = _sequence;
                _invalidations.Enqueue((key, _sequence));

                if (_writes.TryGetValue(key, out var writes))
                {
                    pendingWrites ??= [];
                    foreach (var write in writes)
                    {
                        pendingWrites.Add(write.Task);
                    }
                }
            }

            if (_invalidations.Count > maximumInvalidationCount)
            {
                _invalidations.Clear();
                _invalidatedKeys.Clear();
                _forgottenSequence = _sequence;
            }
        }

        if (pendingWrites is not null)
        {
            await Task.WhenAll(pendingWrites).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private TaskCompletionSource? TryBeginWrite(LinkedListNode<long> operation, string key)
    {
        lock (_lock)
        {
            if (operation.Value < _forgottenSequence)
                return null;

            if (_invalidatedKeys.TryGetValue(key, out var invalidation) && invalidation > operation.Value)
                return null;

            if (!_writes.TryGetValue(key, out var writes))
            {
                writes = [];
                _writes.Add(key, writes);
            }

            var write = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            writes.Add(write);
            return write;
        }
    }

    private void EndWrite(string key, TaskCompletionSource write)
    {
        lock (_lock)
        {
            if (_writes.TryGetValue(key, out var writes) && writes.Remove(write) && writes.Count is 0)
            {
                _writes.Remove(key);
            }
        }

        write.SetResult();
    }

    private void EndOperation(LinkedListNode<long> operation)
    {
        lock (_lock)
        {
            _operations.Remove(operation);

            // The operations still in progress, and the ones that will start, do not conflict with the older invalidations
            var oldestOperation = _operations.First?.Value ?? _sequence;
            while (_invalidations.TryPeek(out var invalidation) && invalidation.Sequence <= oldestOperation)
            {
                _invalidations.Dequeue();
                if (_invalidatedKeys.TryGetValue(invalidation.Key, out var lastInvalidation) && lastInvalidation == invalidation.Sequence)
                {
                    _invalidatedKeys.Remove(invalidation.Key);
                }
            }
        }
    }

    /// <summary>A request in progress, which can store a response.</summary>
    internal sealed class Operation(CacheInvalidationTracker tracker, LinkedListNode<long> node) : IDisposable
    {
        /// <summary>Calls <paramref name="write"/>, unless the key was invalidated since the operation started.</summary>
        public async ValueTask WriteAsync(string key, Func<ValueTask> write)
        {
            var pendingWrite = tracker.TryBeginWrite(node, key);
            if (pendingWrite is null)
                return;

            try
            {
                await write().ConfigureAwait(false);
            }
            finally
            {
                tracker.EndWrite(key, pendingWrite);
            }
        }

        public void Dispose() => tracker.EndOperation(node);
    }
}
