using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// Estimates the size of the structs, arrays and exceptions of a store that are alive, to limit it (see
/// <see cref="WasmStoreOptions.MaxGcObjectsSize"/>). The GC of .NET frees the objects without notice, and only knows the
/// size of the whole heap of the process. So the estimator samples the allocations: each allocated byte has the same probability of being
/// sampled, the objects of the sampled bytes are referenced weakly, and each sample that is alive stands for
/// <see cref="_period"/> bytes. The code cannot choose the objects that are sampled. The large arrays are all counted, with their size.
/// </summary>
internal sealed class GcObjectsEstimator
{
    /// <summary>The number of samples of small objects that stand for the limit: the standard error of an estimate near the limit is about 3%.</summary>
    private const int SampleCount = 1024;

    private readonly Lock _lock = new();
    private readonly long _limit;
    private readonly long _period;
    private readonly List<(WeakReference<object> Object, long Size)> _samples = [];

    // The size that the samples stand for: the samples of the freed objects are removed when it is larger than the threshold
    private long _size;

    // The limit, or more after a collection: the collections are at least 1/8 of the limit apart
    private long _threshold;

    public GcObjectsEstimator(long limit)
    {
        _limit = limit;
        _threshold = limit;
        _period = Math.Max(1, limit / SampleCount);
    }

    /// <summary>Whether an object is counted with its size, before it is allocated (see <see cref="AddLargeObject"/>).</summary>
    public bool IsLarge(long size) => size >= _period;

    /// <summary>Returns the number of bytes to allocate until the next sample: an exponential distribution, so that the position of the next sample does not depend on the previous ones.</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The code cannot observe the samples")]
    public long GetNextSampleDistance() => (long)(-Math.Log(1 - Random.Shared.NextDouble()) * _period);

    /// <summary>Counts an object that has sampled bytes. <paramref name="distance"/> is negative or zero: the position of the first sampled byte from the end of the object. Returns the distance of the next sample.</summary>
    /// <exception cref="WasmTrapException">The objects are larger than the limit.</exception>
    public long AddSamples(object value, long distance)
    {
        var size = 0L;
        while (distance <= 0)
        {
            size += _period;
            distance += Math.Max(1, GetNextSampleDistance());
        }

        lock (_lock)
        {
            EnsureAvailable(size);
            Add(value, size);
        }

        return distance;
    }

    /// <summary>Checks that a large object (see <see cref="IsLarge"/>) can be allocated: the unused objects are collected when it is needed.</summary>
    /// <exception cref="WasmTrapException">The objects are larger than the limit.</exception>
    public void ReserveLargeObject(long size)
    {
        if (size > _limit)
            throw Traps.GcObjectsTooLarge();

        lock (_lock)
        {
            EnsureAvailable(size);
        }
    }

    /// <summary>Counts a large object, once it is allocated.</summary>
    public void AddLargeObject(object value, long size)
    {
        lock (_lock)
        {
            Add(value, size);
        }
    }

    private void Add(object value, long size)
    {
        _samples.Add((new WeakReference<object>(value), size));
        _size += size;
    }

    private void EnsureAvailable(long size)
    {
        if (size <= _threshold - _size)
            return;

        RemoveFreedObjects();
        if (size <= _threshold - _size)
            return;

        // The GC did not run for the unused objects, or did not free the ones of its old generations
        Collect();
        RemoveFreedObjects();
        if (size > _limit - _size)
            throw Traps.GcObjectsTooLarge();

        _threshold = Math.Max(_limit, _size + size + (_limit / 8));
    }

    private void RemoveFreedObjects()
    {
        _samples.RemoveAll(sample =>
        {
            if (sample.Object.TryGetTarget(out _))
                return false;

            _size -= sample.Size;
            return true;
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
#pragma warning disable MA0197, S1215 // Do not call GC.Collect: the limit applies to the objects that are used
    private static void Collect() => GC.Collect();
#pragma warning restore MA0197, S1215
}
