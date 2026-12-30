using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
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
/// <para>
/// The bucket of a configured block size keeps a few arrays for each thread, in slots. A thread that returns an array and rents
/// it again only touches its own slots, not the state that all the threads share.
/// </para>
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
        return buckets.TryGetValue(exactSize, out var bucket) ? bucket.Rent() : new byte[exactSize];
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
            ? _oversizedBuckets.GetOrAdd(array.Length, static (length, retainedBytes) => new Bucket(length, retainedBytes, hasSlots: false), _oversizedRetainedBytes)
            : GetOrAddBucket(array.Length);
        bucket.Return(array, maxRetainedBytes);
    }

    /// <summary>
    /// Gets the bucket of a configured block size. The pool never removes a bucket, so the caller can keep it instead of
    /// looking it up for each array.
    /// </summary>
    internal Bucket GetOrAddBucket(int size)
        => _buckets.GetOrAdd(size, static size => new Bucket(size, new RetainedBytes(), hasSlots: true));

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

    internal sealed class RetainedBytes
    {
        private long _value;

        public long Value => Volatile.Read(ref _value);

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

    internal sealed class Bucket
    {
        // The value of a slot whose array is rented, and whose bytes are still counted as retained. Returning an array to
        // this slot does not have to update the count. The count is never lower than the retained bytes, so the pool stays
        // under its limit, and Return releases these bytes before it rejects an array.
        private static readonly object Reserved = new();

        private readonly int _arrayLength;
        private readonly RetainedBytes _retainedBytes;
        private readonly ConcurrentQueue<byte[]> _arrays = new();
        private readonly ThreadSlots[] _slots;
        private long _lastUsed = Environment.TickCount64;

        public Bucket(int arrayLength, RetainedBytes retainedBytes, bool hasSlots)
        {
            _arrayLength = arrayLength;
            _retainedBytes = retainedBytes;
            _slots = hasSlots ? new ThreadSlots[BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(Environment.ProcessorCount, 1, 64))] : [];
        }

        public byte[] Rent()
        {
            var allSlots = _slots;
            var threadIndex = Environment.CurrentManagedThreadId & (allSlots.Length - 1);
            if ((uint)threadIndex >= (uint)allSlots.Length)
            {
                Volatile.Write(ref _lastUsed, Environment.TickCount64);
                return TryDequeue(out var dequeued) ? dequeued : new byte[_arrayLength];
            }

            ref var slots = ref allSlots[threadIndex];
            Volatile.Write(ref slots.LastUsed, Environment.TickCount64);
            var index = Volatile.Read(ref slots.Count) - 1;
            if ((uint)index < SlotValues.Length)
            {
                ref var value = ref slots.Values[index];
                if (value is byte[] array && Interlocked.CompareExchange(ref value, Reserved, array) == array)
                {
                    slots.Count = index;
                    return array;
                }
            }

            return RentSlow(ref slots);
        }

        private byte[] RentSlow(ref ThreadSlots slots)
        {
            // Another thread took the array of the last slot
            if (slots.Count != 0)
            {
                slots.UpdateCount();
                if (TryTake(ref slots, out var ownArray))
                    return ownArray;
            }

            if (TryDequeue(out var array))
                return array;

            // The arrays returned on the other threads
            if (_retainedBytes.Value > 0)
            {
                foreach (ref var otherSlots in _slots.AsSpan())
                {
                    if (TryTake(ref otherSlots, out array))
                        return array;
                }
            }

            return new byte[_arrayLength];
        }

        private static bool TryTake(ref ThreadSlots slots, [NotNullWhen(true)] out byte[]? array)
        {
            for (var i = Math.Min(Volatile.Read(ref slots.Count), SlotValues.Length) - 1; i >= 0; i--)
            {
                ref var value = ref slots.Values[i];
                if (Volatile.Read(ref value) is byte[] candidate && Interlocked.CompareExchange(ref value, Reserved, candidate) == candidate)
                {
                    slots.Count = i;
                    array = candidate;
                    return true;
                }
            }

            array = null;
            return false;
        }

        public void Return(byte[] array, long maxRetainedBytes)
        {
            Debug.Assert(array.Length == _arrayLength);

            var allSlots = _slots;
            var threadIndex = Environment.CurrentManagedThreadId & (allSlots.Length - 1);
            if ((uint)threadIndex >= (uint)allSlots.Length)
            {
                Volatile.Write(ref _lastUsed, Environment.TickCount64);
                if (_retainedBytes.TryAdd(array.Length, maxRetainedBytes))
                    _arrays.Enqueue(array);

                return;
            }

            ref var slots = ref allSlots[threadIndex];
            Volatile.Write(ref slots.LastUsed, Environment.TickCount64);
            var index = Volatile.Read(ref slots.Count);
            if ((uint)index < SlotValues.Length)
            {
                // The streams that share the bucket can have different limits
                ref var value = ref slots.Values[index];
                if (value == Reserved && _retainedBytes.Value <= maxRetainedBytes && Interlocked.CompareExchange(ref value, array, Reserved) == Reserved)
                {
                    slots.Count = index + 1;
                    return;
                }
            }

            ReturnSlow(array, maxRetainedBytes, ref slots);
        }

        private void ReturnSlow(byte[] array, long maxRetainedBytes, ref ThreadSlots slots)
        {
            if (!_retainedBytes.TryAdd(array.Length, maxRetainedBytes) && !(ReleaseReservedBytes() && _retainedBytes.TryAdd(array.Length, maxRetainedBytes)))
                return;

            // The bytes of the array are counted, so it must not replace Reserved: they would be counted twice
            if (Volatile.Read(ref slots.Count) < SlotValues.Length)
            {
                // Do not read Count again: another thread that has the same slots can change it at any time
                var index = slots.UpdateCount();
                if (index < SlotValues.Length)
                {
                    ref var value = ref slots.Values[index];
                    if (value is null && Interlocked.CompareExchange(ref value, array, null) is null)
                    {
                        slots.Count = index + 1;
                        return;
                    }
                }
            }

            _arrays.Enqueue(array);
        }

        public void Trim(TimeSpan idleTime)
        {
            // Check before each array, to stop as soon as a stream uses the bucket again
            while (IsIdle(idleTime) && TryDequeue(out _))
            {
            }

            foreach (ref var slots in _slots.AsSpan())
            {
                foreach (ref var value in slots.Values)
                {
                    if (Volatile.Read(ref value) is null)
                        continue;

                    if (!IsIdle(idleTime))
                        return;

                    if (Interlocked.Exchange(ref value, null) is not null)
                        _retainedBytes.Remove(_arrayLength);
                }
            }
        }

        private bool IsIdle(TimeSpan idleTime)
        {
            // Each thread has its own time, for the threads to not write to the same location
            var lastUsed = Volatile.Read(ref _lastUsed);
            foreach (ref var slots in _slots.AsSpan())
                lastUsed = Math.Max(lastUsed, Volatile.Read(ref slots.LastUsed));

            return Environment.TickCount64 - lastUsed >= idleTime.TotalMilliseconds;
        }

        // Returns whether some bytes were released
        private bool ReleaseReservedBytes()
        {
            var result = false;
            foreach (ref var slots in _slots.AsSpan())
            {
                foreach (ref var value in slots.Values)
                {
                    if (Volatile.Read(ref value) == Reserved && Interlocked.CompareExchange(ref value, null, Reserved) == Reserved)
                    {
                        _retainedBytes.Remove(_arrayLength);
                        result = true;
                    }
                }
            }

            return result;
        }

        private bool TryDequeue([NotNullWhen(true)] out byte[]? array)
        {
            if (!_arrays.TryDequeue(out array))
                return false;

            _retainedBytes.Remove(array.Length);
            return true;
        }

        /// <summary>
        /// The slots of a thread, used as a stack. Several threads can have the same ones, and any thread can take an array
        /// from them, so the values only change with atomic operations. The size is the one of a cache line (128 bytes on
        /// some processors), for two threads to rarely write to the same line.
        /// </summary>
        private struct ThreadSlots
        {
            public long LastUsed;

            /// <summary>
            /// The number of arrays at the start of the slots. Another thread can change it at any time and make it wrong: it is
            /// only a hint, to read once and to check before using it as an index.
            /// </summary>
            public int Count;

            public SlotValues Values;

            public int UpdateCount()
            {
                var count = SlotValues.Length;
                while (count > 0 && Values[count - 1] is not byte[])
                    count--;

                Count = count;
                return count;
            }
        }

        /// <summary>Each value is an array of the pool, <see cref="Reserved"/>, or <see langword="null"/>.</summary>
        [InlineArray(Length)]
        private struct SlotValues
        {
            public const int Length = 14;

            private object? _element;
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
