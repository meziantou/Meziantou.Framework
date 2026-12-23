using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The weak references of the engine (https://tc39.es/ecma262/#sec-weakref-processing-model).</summary>
internal static class WeakReferences
{
    /// <summary>CanBeHeldWeakly(v): an object, or a symbol that is not in the global symbol registry.</summary>
    public static bool CanBeHeldWeakly(JsValue value) => value.Cell is JsObject or JsSymbol { IsRegistered: false };
}

/// <summary>A WeakMap instance: the entries of [[WeakMapData]] are stored on their keys (<see cref="WeakEntries"/>).</summary>
internal sealed class JsWeakMap(JsObject prototype) : JsObject(prototype, ObjectClass.WeakMap)
{
    // Created by the first entry
    private WeakEntries? _entries;

    public bool TryGetValue(JsCell key, out JsValue value)
    {
        if (_entries?.Find(key) is Entry entry)
        {
            value = entry.Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Sets the value of the key, or adds an entry.</summary>
    public void SetValue(JsCell key, JsValue value)
    {
        _entries ??= new WeakEntries();
        if (_entries.Find(key) is Entry entry)
        {
            entry.Value = value;
        }
        else
        {
            _entries.Add(key, new Entry { Value = value });
        }
    }

    public bool Remove(JsCell key) => _entries?.Remove(key) is not null;

    private sealed class Entry : WeakEntry
    {
        public JsValue Value { get; set; }

        public override void Clear() => Value = default;
    }
}

/// <summary>A WeakSet instance: the entries of [[WeakSetData]] are stored on their keys (<see cref="WeakEntries"/>).</summary>
internal sealed class JsWeakSet(JsObject prototype) : JsObject(prototype, ObjectClass.WeakSet)
{
    // Created by the first entry
    private WeakEntries? _entries;

    public bool Contains(JsCell key) => _entries?.Find(key) is not null;

    /// <summary>Adds the key if it is not in the set.</summary>
    public void Add(JsCell key)
    {
        _entries ??= new WeakEntries();
        if (_entries.Find(key) is null)
        {
            _entries.Add(key, new Entry());
        }
    }

    public bool Remove(JsCell key) => _entries?.Remove(key) is not null;

    private sealed class Entry : WeakEntry
    {
        public override void Clear()
        {
        }
    }
}

/// <summary>A WeakRef instance: [[WeakRefTarget]] is a .NET weak reference.</summary>
internal sealed class JsWeakRef(JsObject prototype, JsCell target) : JsObject(prototype, ObjectClass.WeakRef)
{
    private readonly WeakReference<JsCell> _target = new(target);

    // The version of the kept objects of the engine that have the target: a loop that calls deref adds it once
    private int _keptObjectsVersion = -1;

    /// <summary>WeakRefDeref(weakRef): the target (added to the kept objects), or undefined once it was collected.</summary>
    public JsValue Deref(JsEngine engine)
    {
        if (!_target.TryGetTarget(out var target))
            return JsValue.Undefined;

        if (_keptObjectsVersion != engine.KeptObjectsVersion)
        {
            _keptObjectsVersion = engine.KeptObjectsVersion;
            engine.AddToKeptObjects(target);
        }

        return new JsValue(target);
    }
}

/// <summary>
/// A FinalizationRegistry instance. Each target has a finalizable entry (<see cref="WeakEntries"/>): when the GC collects
/// the target, the finalizer of the entry (on the finalizer thread) queues its cells and enqueues a cleanup job with
/// HostEnqueueGenericJob. The cleanup callbacks run in that job, on the engine thread.
/// </summary>
internal sealed class JsFinalizationRegistry : JsObject
{
    private static readonly JsJobAction CleanupJobAction = static (state, _) => ((JsFinalizationRegistry)state!).Cleanup();

    // [[Cells]]: the registry holds the cells (and their held values) strongly
    private readonly HashSet<FinalizationRegistryCell> _cells = [];
    private readonly WeakEntries _targets = new();
    private WeakEntries? _tokens;

    // The cells of the collected targets: the finalizer thread adds the list of each target, and the cleanup moves their
    // cells to the second queue. Only the thread of the engine changes the lists
    private readonly ConcurrentQueue<FinalizationRegistryCellList> _collectedTargets = new();
    private readonly Queue<FinalizationRegistryCell> _cellsToCleanUp = new();
    private readonly WeakReference<JsFinalizationRegistry> _weakReference;
    private int _cleanupScheduled;

    public JsFinalizationRegistry(JsObject prototype, JsRealm realm, JsJobCallback cleanupCallback)
        : base(prototype, ObjectClass.FinalizationRegistry)
    {
        Realm = realm;
        CleanupCallback = cleanupCallback;
        _weakReference = new WeakReference<JsFinalizationRegistry>(this);
    }

    /// <summary>[[Realm]]</summary>
    public JsRealm Realm { get; }

    /// <summary>[[CleanupCallback]]</summary>
    public JsJobCallback CleanupCallback { get; }

    /// <summary>Gets the number of cells (the targets not yet cleaned up nor unregistered).</summary>
    public int CellCount => _cells.Count;

    /// <summary>Gets the number of collected targets whose cells wait for a cleanup job (for the tests).</summary>
    internal int CollectedTargetCount => _collectedTargets.Count;

    /// <summary>Appends a cell to [[Cells]].</summary>
    public void Register(JsCell target, JsValue heldValue, JsCell? unregisterToken)
    {
        if (_targets.Find(target) is not TargetEntry targetEntry)
        {
            targetEntry = new TargetEntry(_weakReference);
            _targets.Add(target, targetEntry);
        }

        FinalizationRegistryCellList? tokenCells = null;
        if (unregisterToken is not null)
        {
            _tokens ??= new WeakEntries();
            if (_tokens.Find(unregisterToken) is not TokenEntry tokenEntry)
            {
                tokenEntry = new TokenEntry();
                _tokens.Add(unregisterToken, tokenEntry);
            }

            tokenCells = tokenEntry.Cells;
        }

        var cell = new FinalizationRegistryCell(heldValue, targetEntry.Cells, tokenCells);
        _cells.Add(cell);
        targetEntry.Cells.Add(cell);
        tokenCells?.Add(cell);

        // The target must be alive until its entry has the cell
        GC.KeepAlive(target);
    }

    /// <summary>Removes the cells whose [[UnregisterToken]] is the token; returns whether a cell was removed.</summary>
    public bool Unregister(JsCell unregisterToken)
    {
        if (_tokens?.Remove(unregisterToken) is not TokenEntry entry)
            return false;

        var removed = false;
        foreach (var cell in entry.Cells.Cells)
        {
            if (_cells.Remove(cell))
            {
                cell.Remove();
                cell.TargetCells.OnCellRemoved();
                removed = true;
            }
        }

        return removed;
    }

    /// <summary>Called on the finalizer thread when a target was collected.</summary>
    private void OnTargetCollected(FinalizationRegistryCellList cells)
    {
        _collectedTargets.Enqueue(cells);
        ScheduleCleanup();
    }

    /// <summary>HostEnqueueFinalizationRegistryCleanupJob(finalizationRegistry): one job at a time.</summary>
    private void ScheduleCleanup()
    {
        if (Interlocked.Exchange(ref _cleanupScheduled, 1) == 0)
        {
            Realm.Engine.EnqueueGenericJob(CleanupJobAction, this, default, Realm);
        }
    }

    /// <summary>CleanupFinalizationRegistry(finalizationRegistry), in a job on the engine thread.</summary>
    private void Cleanup()
    {
        Volatile.Write(ref _cleanupScheduled, 0);
        var engine = Realm.Engine;
        while (TryDequeueCollectedCell(out var heldValue))
        {
            Exception? exception = null;
            try
            {
                engine.CallJobCallback(CleanupCallback, JsValue.Undefined, [heldValue]);
            }
            catch (Exception ex)
            {
                exception = ex;
            }

            if (exception is not null)
            {
                // The error of the callback is reported by the job, and a termination (or an error of the host) comes out of
                // it: the other cells are cleaned up by another job. The exception is rethrown after the catch block: a throw
                // in a catch block nests the exception dispatch.
                if (_cellsToCleanUp.Count > 0 || !_collectedTargets.IsEmpty)
                {
                    ScheduleCleanup();
                }

                ExceptionDispatchInfo.Throw(exception);
            }
        }
    }

    /// <summary>Removes the next cell whose target was collected from [[Cells]].</summary>
    private bool TryDequeueCollectedCell(out JsValue heldValue)
    {
        while (true)
        {
            while (_cellsToCleanUp.TryDequeue(out var cell))
            {
                // An unregistered cell is not in [[Cells]] anymore
                if (_cells.Remove(cell))
                {
                    heldValue = cell.HeldValue;
                    cell.Remove();
                    cell.TokenCells?.OnCellRemoved();
                    return true;
                }
            }

            if (!_collectedTargets.TryDequeue(out var cells))
            {
                heldValue = default;
                return false;
            }

            foreach (var cell in cells.Cells)
            {
                _cellsToCleanUp.Enqueue(cell);
            }
        }
    }

    /// <summary>
    /// The entry of a target: its finalizer runs when the target is collected. It references the registry with a weak
    /// reference, which the GC clears before running the finalizers: when the registry is not reachable anymore, the
    /// objects of its realm and of the host may be finalized before the entry, and no callback can be observed, so no
    /// cleanup is scheduled.
    /// </summary>
    private sealed class TargetEntry(WeakReference<JsFinalizationRegistry> registry) : WeakEntry
    {
        public FinalizationRegistryCellList Cells { get; private set; } = new();

        public override void Clear() => Cells = new();

#pragma warning disable MA0055 // The finalizer is how the collection of the target is detected
        ~TargetEntry()
        {
            if (!Cells.IsEmpty && registry.TryGetTarget(out var target))
            {
                target.OnTargetCollected(Cells);
            }
        }
#pragma warning restore MA0055
    }

    /// <summary>The entry of an unregister token.</summary>
    private sealed class TokenEntry : WeakEntry
    {
        public FinalizationRegistryCellList Cells { get; private set; } = new();

        public override void Clear() => Cells = new();
    }
}

/// <summary>A FinalizationRegistry cell: [[HeldValue]] (the target and the unregister token are held weakly by the registry).</summary>
internal sealed class FinalizationRegistryCell(JsValue heldValue, FinalizationRegistryCellList targetCells, FinalizationRegistryCellList? tokenCells)
{
    public JsValue HeldValue { get; private set; } = heldValue;

    /// <summary>Gets the list of the cells that have the same target.</summary>
    public FinalizationRegistryCellList TargetCells { get; } = targetCells;

    /// <summary>Gets the list of the cells that have the same unregister token.</summary>
    public FinalizationRegistryCellList? TokenCells { get; } = tokenCells;

    /// <summary>Gets whether the cell was unregistered or cleaned up.</summary>
    public bool IsRemoved { get; private set; }

    /// <summary>Marks the cell as removed and releases its held value: a list can keep the cell until its next cleanup.</summary>
    public void Remove()
    {
        IsRemoved = true;
        HeldValue = default;
    }
}

/// <summary>The cells of a target or of an unregister token, in the order of their registration.</summary>
internal sealed class FinalizationRegistryCellList
{
    private readonly List<FinalizationRegistryCell> _cells = [];
    private int _removedCount;

    /// <summary>Gets the cells, including some of the removed ones.</summary>
    public IReadOnlyList<FinalizationRegistryCell> Cells => _cells;

    /// <summary>Gets whether the list has no cell. It can be called on the finalizer thread.</summary>
    public bool IsEmpty => _cells.Count == 0;

    public void Add(FinalizationRegistryCell cell) => _cells.Add(cell);

    /// <summary>Called when a cell of the list was removed (<see cref="FinalizationRegistryCell.Remove"/>): drops the removed cells once they are half of the list, so the cost of a removal is constant on average.</summary>
    public void OnCellRemoved()
    {
        _removedCount++;
        if (_removedCount * 2 >= _cells.Count)
        {
            _cells.RemoveAll(static cell => cell.IsRemoved);
            if (_cells.Capacity > 16 && _cells.Capacity > _cells.Count * 4)
            {
                _cells.Capacity = Math.Max(_cells.Count * 2, 4);
            }

            _removedCount = 0;
        }
    }
}
