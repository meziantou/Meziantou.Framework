using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>
/// A process-wide pool of byte arrays shared by all <see cref="PooledMemoryStream"/> instances. Arrays are bucketed by
/// their exact length, so only the discrete sizes produced by <see cref="PooledMemoryStreamOptions"/> are ever pooled.
/// </summary>
/// <remarks>
/// Each configured block size has its own limit. The oversized arrays (the multiples of the largest block size) can have
/// many different lengths, so they share a single limit: otherwise the memory the pool keeps would grow with the number of
/// lengths. The buckets that are not used for some time are emptied after a generation 2 garbage collection.
/// </remarks>
internal sealed class PooledBufferPool
{
    private readonly ConcurrentDictionary<int, Bucket> _buckets = new();
    private readonly ConcurrentDictionary<int, Bucket> _oversizedBuckets = new();
    private readonly RetainedBytes _oversizedRetainedBytes = new();
    private readonly TimeSpan _idleTime;
    private readonly TimeSpan _idleTimeUnderMemoryPressure;

    /// <summary>The pool shared by all <see cref="PooledMemoryStream"/> instances.</summary>
    public static PooledBufferPool Shared { get; } = new(idleTime: TimeSpan.FromSeconds(60), idleTimeUnderMemoryPressure: TimeSpan.FromSeconds(10));

    /// <summary>Initializes a new pool.</summary>
    /// <param name="idleTime">The time after which a generation 2 garbage collection empties an unused bucket.</param>
    /// <param name="idleTimeUnderMemoryPressure">The same time, when the memory load of the machine is high.</param>
    public PooledBufferPool(TimeSpan idleTime, TimeSpan idleTimeUnderMemoryPressure)
    {
        _idleTime = idleTime;
        _idleTimeUnderMemoryPressure = idleTimeUnderMemoryPressure;
        GarbageCollectionCallback.Register(this);
    }

    public byte[] Rent(int exactSize, bool isOversized)
    {
        var buckets = isOversized ? _oversizedBuckets : _buckets;
        if (buckets.TryGetValue(exactSize, out var bucket) && bucket.TryRent(out var array))
            return array;

        return new byte[exactSize];
    }

    public void Return(byte[] array, bool isOversized, long maxRetainedBytes, bool clear)
    {
        if (array.Length == 0 || maxRetainedBytes <= 0)
            return;

        if (clear)
            Array.Clear(array, 0, array.Length);

        // An array over the limit is never kept, so do not create a bucket for its length
        if (array.Length > maxRetainedBytes)
            return;

        var bucket = isOversized
            ? _oversizedBuckets.GetOrAdd(array.Length, static (_, retainedBytes) => new Bucket(retainedBytes), _oversizedRetainedBytes)
            : _buckets.GetOrAdd(array.Length, static _ => new Bucket(new RetainedBytes()));
        bucket.Return(array, maxRetainedBytes);
    }

    /// <summary>Leaves to the garbage collector the arrays of the buckets that were not used for <paramref name="idleTime"/>.</summary>
    internal void Trim(TimeSpan idleTime)
    {
        foreach (var (_, bucket) in _buckets)
            bucket.Trim(idleTime);

        foreach (var (_, bucket) in _oversizedBuckets)
            bucket.Trim(idleTime);
    }

    private void OnGarbageCollection()
    {
        // The same definition of a high memory load as ArrayPool<T>.Shared
        var memoryInfo = GC.GetGCMemoryInfo();
        var isUnderMemoryPressure = memoryInfo.MemoryLoadBytes >= memoryInfo.HighMemoryLoadThresholdBytes * 0.9;
        Trim(isUnderMemoryPressure ? _idleTimeUnderMemoryPressure : _idleTime);
    }

    private sealed class RetainedBytes
    {
        private long _value;

        public bool TryAdd(int length, long maxValue)
        {
            // Add first: comparing first would let concurrent calls exceed the limit
            if (Interlocked.Add(ref _value, length) <= maxValue)
                return true;

            Remove(length);
            return false;
        }

        public void Remove(int length) => Interlocked.Add(ref _value, -length);
    }

    private sealed class Bucket(RetainedBytes retainedBytes)
    {
        private readonly ConcurrentQueue<byte[]> _arrays = new();
        private long _lastUsed = Environment.TickCount64;

        public bool TryRent(out byte[] array)
        {
            Volatile.Write(ref _lastUsed, Environment.TickCount64);
            return TryTake(out array);
        }

        public void Return(byte[] array, long maxRetainedBytes)
        {
            Volatile.Write(ref _lastUsed, Environment.TickCount64);
            if (retainedBytes.TryAdd(array.Length, maxRetainedBytes))
                _arrays.Enqueue(array);
        }

        public void Trim(TimeSpan idleTime)
        {
            // Check before each array, to stop as soon as a stream uses the bucket again
            while (Environment.TickCount64 - Volatile.Read(ref _lastUsed) >= idleTime.TotalMilliseconds && TryTake(out _))
            {
            }
        }

        private bool TryTake(out byte[] array)
        {
            if (!_arrays.TryDequeue(out array!))
                return false;

            retainedBytes.Remove(array.Length);
            return true;
        }
    }

    /// <summary>
    /// Calls the pool after the garbage collections. Nothing references the instance, so each collection of its generation
    /// runs its finalizer, which registers it again. It is quickly promoted to generation 2.
    /// </summary>
    private sealed class GarbageCollectionCallback
    {
        // Weak, for the callback to not keep the pool alive
        private WeakGCHandle<PooledBufferPool> _pool;

        private GarbageCollectionCallback(PooledBufferPool pool)
        {
            // The finalizer frees the handle once the pool is collected
            _pool = unsafe(new WeakGCHandle<PooledBufferPool>(pool));
        }

#pragma warning disable MA0055 // Do not use finalizer: the finalizer is the notification of the garbage collection
        ~GarbageCollectionCallback()
#pragma warning restore MA0055
        {
            if (_pool.TryGetTarget(out var pool))
            {
                pool.OnGarbageCollection();
                GC.ReRegisterForFinalize(this);
            }
            else
            {
                _pool.Dispose();
            }
        }

        public static void Register(PooledBufferPool pool) => _ = new GarbageCollectionCallback(pool);
    }
}
