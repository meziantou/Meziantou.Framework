namespace Meziantou.Framework.WasmEngine;

/// <summary>The resources that the objects of a store use, and their limits (see <see cref="WasmStoreOptions"/>).</summary>
internal sealed class StoreResources(WasmStoreOptions options)
{
    /// <summary>The bytes of the memories.</summary>
    public ResourceBudget Memories { get; } = new(options.MaxTotalMemorySize);

    /// <summary>The elements of the tables.</summary>
    public ResourceBudget TableElements { get; } = new(options.MaxTotalTableElements);

    /// <summary>The instances of the modules.</summary>
    public ResourceBudget Instances { get; } = new(options.MaxInstances);
}

/// <summary>
/// A resource that the objects of a store share. An object gives back its part when it is collected: the store does not know when
/// the host and the code stop using it. The methods can be called from any thread (the finalizers, and the threads that share a memory).
/// </summary>
internal sealed class ResourceBudget(long limit)
{
    private long _used;

    // Whether objects were created since the last collection that TryAdd requested
    private int _hasNewObjects;

    /// <summary>
    /// Adds the part of a new object, or returns false when the limit is exceeded. The objects that are not used anymore can
    /// still have their part: they are collected before the method returns false.
    /// </summary>
    public bool TryAddObject(long amount)
    {
        Volatile.Write(ref _hasNewObjects, 1);
        return TryGrow(amount);
    }

    /// <summary>
    /// Adds to the part of an object, or returns false when the limit is exceeded. The unused objects are collected once after an
    /// object is created: the code that calls <c>memory.grow</c> in a loop does not collect at each call.
    /// </summary>
    public bool TryGrow(long amount)
    {
        if (TryAddCore(amount))
            return true;

        if (amount > limit || Interlocked.Exchange(ref _hasNewObjects, 0) == 0)
            return false;

        CollectUnusedObjects();
        return TryAddCore(amount);
    }

    private bool TryAddCore(long amount)
    {
        var used = Volatile.Read(ref _used);
        while (amount <= limit - used)
        {
            var previous = Interlocked.CompareExchange(ref _used, used + amount, used);
            if (previous == used)
                return true;

            used = previous;
        }

        return false;
    }

    public void Remove(long amount) => Interlocked.Add(ref _used, -amount);

#pragma warning disable MA0197, S1215 // Do not call GC.Collect: the part of the unused objects is given back by their finalizers
    private static void CollectUnusedObjects()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }
#pragma warning restore MA0197, S1215
}

/// <summary>
/// The part of the resources of a store that an instance and its tables use. The tables and the instance do not have a finalizer,
/// which would keep all the objects that they reference for one more collection.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0055:Do not use finalizer", Justification = "The resources are given back when the instance and its tables are collected")]
internal sealed class ResourceAllotment(StoreResources resources)
{
    private long _tableElements;
    private long _instances;

    ~ResourceAllotment()
    {
        resources.TableElements.Remove(_tableElements);
        resources.Instances.Remove(_instances);
    }

    public bool TryAddInstance()
    {
        if (!resources.Instances.TryAddObject(1))
            return false;

        _instances++;
        return true;
    }

    public bool TryAddTable(long elements)
    {
        if (!resources.TableElements.TryAddObject(elements))
            return false;

        _tableElements += elements;
        return true;
    }

    public bool TryGrowTable(long elements)
    {
        if (!resources.TableElements.TryGrow(elements))
            return false;

        _tableElements += elements;
        return true;
    }

    /// <summary>Gives back the elements of a table that could not be allocated.</summary>
    public void RemoveTableElements(long elements)
    {
        resources.TableElements.Remove(elements);
        _tableElements -= elements;
    }
}

/// <summary>
/// The bytes of a memory in the budget of its store and in the memory usage metric, given back when the memory is collected. It does
/// not reference the memory, whose bytes the GC can then free without waiting for a finalizer.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0055:Do not use finalizer", Justification = "The bytes are given back when the memory is collected")]
internal sealed class MemoryAllotment(ResourceBudget budget, long size, WasmEngineTelemetry telemetry, bool shared)
{
    private long _size = size;
    private long _usage;

    ~MemoryAllotment()
    {
        SetUsage(0);
        budget.Remove(Interlocked.Exchange(ref _size, 0));
    }

    /// <summary>Adds bytes to the budget, or returns false when the limit is exceeded.</summary>
    public bool TryGrow(long bytes)
    {
        if (!budget.TryGrow(bytes))
            return false;

        Interlocked.Add(ref _size, bytes);
        return true;
    }

    /// <summary>Gives back bytes that could not be allocated.</summary>
    public void Remove(long bytes)
    {
        Interlocked.Add(ref _size, -bytes);
        budget.Remove(bytes);
    }

    /// <summary>Sets the bytes that the memory usage metric counts.</summary>
    public void SetUsage(long bytes)
    {
        var delta = bytes - _usage;
        _usage = bytes;
        telemetry.RecordMemoryUsage(delta, shared);
    }

    /// <summary>Gives back all the bytes: the memory is released.</summary>
    public void Release()
    {
        SetUsage(0);
        budget.Remove(Interlocked.Exchange(ref _size, 0));
        GC.SuppressFinalize(this);
    }
}
