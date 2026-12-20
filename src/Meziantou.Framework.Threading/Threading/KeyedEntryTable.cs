using System.Numerics;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Threading;

/// <summary>Reference-counted per-key state shared by <see cref="KeyedLock{TKey}"/> and <see cref="KeyedAsyncLock{TKey}"/>.</summary>
/// <typeparam name="TKey">The type of the key.</typeparam>
/// <typeparam name="TEntry">The type of the per-key state.</typeparam>
/// <remarks>
/// Entries are reference-counted and evicted once nobody holds or waits for a key, so the table doesn't grow
/// without bound when used with high-cardinality keys.
/// <para>
/// The bookkeeping sits on the critical path of every acquisition, so it is sharded across several dictionaries:
/// a single dictionary means a single monitor, which serializes acquisitions of unrelated keys and so defeats the
/// point of a keyed lock. Sharding keeps unrelated keys on different monitors most of the time.
/// </para>
/// </remarks>
internal sealed class KeyedEntryTable<TKey, TEntry>
    where TKey : notnull
    where TEntry : KeyedEntry
{
    // Enough shards to spread the load over the machine's cores without allocating an unreasonable number of
    // dictionaries per instance. Each shard is a dictionary that stays empty until one of its keys is used.
    private const int MaxShardCount = 32;

    private readonly Dictionary<TKey, TEntry>[] _shards;
    private readonly IEqualityComparer<TKey>? _comparer;
    private readonly Func<TEntry> _entryFactory;

    // 32 - log2(shard count): shifting the mixed hash by this amount keeps its top bits as the shard index. It is 32
    // for a single shard, which is why the shift is applied to a 64-bit value: a 32-bit shift by 32 is a no-op.
    private readonly int _shardShift;

    public KeyedEntryTable(IEqualityComparer<TKey>? comparer, Func<TEntry> entryFactory)
    {
        _comparer = comparer;
        _entryFactory = entryFactory;

        var shardCount = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Min(Environment.ProcessorCount, MaxShardCount));
        _shardShift = 32 - BitOperations.Log2((uint)shardCount);
        _shards = new Dictionary<TKey, TEntry>[shardCount];
        for (var i = 0; i < _shards.Length; i++)
        {
            _shards[i] = new Dictionary<TKey, TEntry>(comparer);
        }
    }

    /// <summary>Gets the number of shards the keys are spread across.</summary>
    internal int ShardCount => _shards.Length;

    /// <summary>Gets the number of keys currently tracked.</summary>
    /// <remarks>The count is a snapshot: shards are sampled one after another, not atomically.</remarks>
    public int Count
    {
        get
        {
            var count = 0;
            foreach (var shard in _shards)
            {
                lock (shard)
                {
                    count += shard.Count;
                }
            }

            return count;
        }
    }

    /// <summary>Gets the entry for <paramref name="key"/>, creating it when needed, and adds a reference to it.</summary>
    /// <param name="key">The key to reserve.</param>
    /// <returns>The reserved entry.</returns>
    /// <remarks>
    /// The reference is taken before the bookkeeping lock is released so a concurrent release cannot evict the
    /// entry from under the caller while it waits to acquire the per-key lock.
    /// </remarks>
    public TEntry Reserve(TKey key)
    {
        var shard = GetShard(key);
        lock (shard)
        {
            if (!shard.TryGetValue(key, out var entry))
            {
                entry = _entryFactory();
                shard.Add(key, entry);
            }

            entry.ReferenceCount++;
            return entry;
        }
    }

    /// <summary>Removes a reference added by <see cref="Reserve"/>, evicting the entry along with the last reference.</summary>
    /// <param name="key">The key the entry was reserved for.</param>
    /// <param name="entry">The entry returned by <see cref="Reserve"/>.</param>
    /// <remarks>
    /// The reference is always removed, even when the thread is interrupted while it waits for the bookkeeping lock:
    /// the caller has already given up the per-key lock, so nothing could remove the reference afterwards and the
    /// entry would never be evicted. The <see cref="ThreadInterruptedException"/> is thrown once the reference is
    /// removed, so the interrupt is still reported.
    /// </remarks>
    public void Release(TKey key, TEntry entry)
    {
        var shard = GetShard(key);
        ThreadInterruptedException? interrupted = null;
        var lockTaken = false;
        try
        {
            // Only the acquisition of the monitor is retried. Once the monitor is held, the reference is removed
            // exactly once: an exception thrown after the decrement (e.g. by a comparer interrupted while the
            // entry is removed) must not lead to a second decrement, which would let a release evict an entry
            // that is still in use.
            while (true)
            {
                try
                {
                    Monitor.Enter(shard, ref lockTaken);
                    break;
                }
                catch (ThreadInterruptedException ex)
                {
                    interrupted ??= ex;
                }
            }

            if (--entry.ReferenceCount == 0)
            {
                shard.Remove(key);
            }
        }
        finally
        {
            if (lockTaken)
            {
                Monitor.Exit(shard);
            }
        }

        if (interrupted is not null)
        {
            ExceptionDispatchInfo.Throw(interrupted);
        }
    }

    private Dictionary<TKey, TEntry> GetShard(TKey key)
    {
        return _shards[GetShardIndex(key)];
    }

    /// <summary>Gets the index of the shard that tracks <paramref name="key"/>.</summary>
    internal int GetShardIndex(TKey key)
    {
        // A null comparer means the shards use EqualityComparer<TKey>.Default, whose hash code is the key's own;
        // calling it directly lets the JIT devirtualize it instead of going through an interface call.
        var hash = (uint)(_comparer is null ? key.GetHashCode() : _comparer.GetHashCode(key));

        // Fibonacci hashing. The low bits of a product only depend on the low bits of its operands, so the index
        // must come from the top bits, which every bit of the hash code contributes to. Keys whose hash codes only
        // differ in their high bits would otherwise all share a shard.
        return (int)((ulong)(hash * 2654435769u) >> _shardShift);
    }
}
