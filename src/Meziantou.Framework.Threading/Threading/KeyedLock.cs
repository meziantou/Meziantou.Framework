namespace Meziantou.Framework.Threading;

/// <summary>Provides a synchronous lock mechanism that locks based on a key, allowing concurrent operations on different keys.</summary>
/// <typeparam name="TKey">The type of the key.</typeparam>
/// <remarks>
/// The lock is thread-affine: it is built on <see cref="System.Threading.Lock"/>, which requires the lease to be
/// released on the thread that acquired it. The critical section must therefore stay on one thread and must not
/// <see langword="await"/>. Use <see cref="KeyedAsyncLock{TKey}"/> for asynchronous code.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Threading.Tests/KeyedLockTests.cs" ref:region="KeyedLock_Usage" ref:dedent="true">
/// var keyedLock = new KeyedLock&lt;string&gt;(StringComparer.Ordinal);
/// var updateCounts = new ConcurrentDictionary&lt;string, int&gt;(StringComparer.Ordinal);
///
/// void ProcessUser(string userId)
/// {
///     using (keyedLock.Lock(userId))
///     {
///         // Only one operation per userId at a time
///         // Multiple different userIds can be processed concurrently
///         var count = updateCounts.GetValueOrDefault(userId);
///         updateCounts[userId] = count + 1;
///     }
/// }
///
/// Parallel.Invoke(() =&gt; ProcessUser("alice"), () =&gt; ProcessUser("alice"), () =&gt; ProcessUser("bob"));
/// Assert.Equal(2, updateCounts["alice"]);
/// Assert.Equal(1, updateCounts["bob"]);
/// </code>
/// </example>
public sealed class KeyedLock<TKey> where TKey : notnull
{
    // The table reference-counts and evicts entries so it doesn't grow without bound when used with
    // high-cardinality keys; the per-key Lock provides the actual mutual exclusion.
    private readonly KeyedEntryTable<TKey, Entry> _locks;

    /// <summary>Initializes a new instance of the <see cref="KeyedLock{TKey}"/> class.</summary>
    public KeyedLock()
        : this(comparer: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="KeyedLock{TKey}"/> class with the specified equality comparer.</summary>
    /// <param name="comparer">The equality comparer to use when comparing keys.</param>
    public KeyedLock(IEqualityComparer<TKey>? comparer)
    {
        _locks = new KeyedEntryTable<TKey, Entry>(comparer, () => new Entry());
    }

    /// <summary>Gets the number of keys currently tracked. Used by tests to assert that released keys are evicted.</summary>
    internal int EntryCount => _locks.Count;

    /// <summary>Acquires the lock for the specified key.</summary>
    /// <param name="key">The key to lock on.</param>
    /// <returns>A disposable object. Disposing the object releases the lock.</returns>
    /// <remarks>
    /// The returned object must be disposed on the thread that called this method. Disposing it on another thread
    /// throws <see cref="SynchronizationLockException"/> and leaves the underlying lock held; the object is not
    /// consumed by such a failed disposal, so the owning thread can still dispose it to release the lock.
    /// </remarks>
    public IDisposable Lock(TKey key)
    {
        var entry = _locks.Reserve(key);
        try
        {
            entry.Lock.Enter();
        }
        catch
        {
            // The lock was not acquired (e.g. the waiting thread was interrupted), so undo the reservation.
            // Otherwise the entry is never evicted.
            _locks.Release(key, entry);
            throw;
        }

        return new LockLease(this, key, entry);
    }


    private sealed class Entry : KeyedEntry
    {
        public Lock Lock { get; } = new();
    }

    private sealed class LockLease : IDisposable
    {
        private readonly KeyedLock<TKey> _owner;
        private readonly TKey _key;
        private readonly Entry _entry;
        private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
        private bool _disposed;

        public LockLease(KeyedLock<TKey> owner, TKey key, Entry entry)
        {
            _owner = owner;
            _key = key;
            _entry = entry;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                // A disposal on a thread that did not acquire the lease must not touch the lock. Lock.Exit only
                // checks that the current thread owns the lock: once the owning thread has exited it, another thread
                // can acquire the same key and would then release its own acquisition through this lease. The lock
                // is still held by the owning thread, so the reservation must stay too: releasing it could evict the
                // entry and let another thread acquire a brand new lock for the same key while the critical section
                // is still running. The lease stays undisposed so the owning thread can release the lock afterwards.
                if (Environment.CurrentManagedThreadId != _ownerThreadId)
                    throw new SynchronizationLockException("The lock must be released on the thread that acquired it.");

                _entry.Lock.Exit();

                // Marked as disposed as soon as the lock is released: the table release below can still throw when
                // the thread is interrupted, and retrying the disposal must not exit the lock a second time, which
                // would release an outer acquisition of the same key by this thread.
                _disposed = true;
                _owner._locks.Release(_key, _entry);
            }
        }
    }
}
