using System.Runtime.InteropServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The entries of a weak collection (a WeakMap, a WeakSet, the targets or the tokens of a FinalizationRegistry). An entry is
/// stored on its key (<see cref="PrivateElementTable.WeakEntries"/>, <see cref="JsSymbol.WeakEntries"/>), found by the
/// identity of the collection, and the collection only has weak handles to its entries.
/// </summary>
/// <remarks>
/// <para>
/// The key keeps its value alive with ordinary references: the garbage collector marks a chain of entries, where each value
/// is the next key, in linear time. The dependent handles of a <see cref="System.Runtime.CompilerServices.ConditionalWeakTable{TKey, TValue}"/>
/// are scanned again for each entry of the chain, in quadratic time, and no limit of the engine can stop a collection.
/// </para>
/// <para>
/// The other direction of the ephemeron: when the collection dies, its values must not stay alive as long as their keys. An
/// entry only references the <see cref="WeakCollectionId"/> of its collection, so it does not keep the collection alive,
/// and the finalizer of this object clears the entries still alive. The keys drop the entries of the dead collections when
/// they get others. A value that references its own collection keeps it alive as long as the key, as in a
/// ConditionalWeakTable.
/// </para>
/// <para>
/// The well-known symbols live as long as the process: the collection has the entries of these keys, otherwise a value
/// that references the collection (through its realm) would never be collected. The other symbols can be used by several
/// engines at the same time: their entries are protected by a lock.
/// </para>
/// <para>
/// The finalizer thread only reads the handles of a collection that no engine can use anymore, and clears the values of its
/// entries: it does not change the entries of a key.
/// </para>
/// </remarks>
internal sealed class WeakEntries
{
    private const int MinHandleCount = 4;

    // The entries of the symbols: few symbols are weak keys, so one lock is enough
    private static readonly Lock SymbolsLock = new();

    private readonly WeakCollectionId _id = new();

    // Weak handles to the entries. The first _count ones are in use (some of their entries can be dead or removed), and the
    // next ones, up to _allocatedCount, can be used again
    private WeakGCHandle<WeakEntry>[] _handles = [];
    private int _count;
    private int _allocatedCount;

    private Dictionary<JsSymbol, WeakEntry>? _wellKnownSymbols;
    private bool _isFinalizerRegisteredAgain;

    /// <summary>Gets the number of weak handles, including the ones whose entry is dead (for the tests).</summary>
    internal int HandleCount => _allocatedCount;

    /// <summary>Finds the entry of a key.</summary>
    public WeakEntry? Find(JsCell key)
    {
        if (key is JsObject obj)
            return obj.PrivateElements is { WeakEntries: { } entries } ? WeakEntry.Find(entries, _id) : null;

        var symbol = (JsSymbol)key;
        if (symbol.IsWellKnown)
            return _wellKnownSymbols?.GetValueOrDefault(symbol);

        lock (SymbolsLock)
        {
            return WeakEntry.Find(symbol.WeakEntries, _id);
        }
    }

    /// <summary>Adds the entry of a key that has none.</summary>
    public void Add(JsCell key, WeakEntry entry)
    {
        entry.CollectionId = _id;
        if (key is JsObject obj)
        {
            var elements = obj.PrivateElements ??= new PrivateElementTable();
            WeakEntry.Add(ref elements.WeakEntries, entry);
        }
        else
        {
            var symbol = (JsSymbol)key;
            if (symbol.IsWellKnown)
            {
                (_wellKnownSymbols ??= []).Add(symbol, entry);
                return;
            }

            lock (SymbolsLock)
            {
                WeakEntry.Add(ref symbol.WeakEntries, entry);
            }
        }

        AddHandle(entry);

        // The finalizer must not run while the handles change
        GC.KeepAlive(this);
    }

    /// <summary>Removes the entry of a key, and returns it (null when the key has none).</summary>
    public WeakEntry? Remove(JsCell key)
    {
        WeakEntry? entry;
        if (key is JsObject obj)
        {
            if (obj.PrivateElements is not { WeakEntries: not null } elements)
                return null;

            entry = WeakEntry.Remove(ref elements.WeakEntries, _id);
        }
        else
        {
            var symbol = (JsSymbol)key;
            if (symbol.IsWellKnown)
                return _wellKnownSymbols is not null && _wellKnownSymbols.Remove(symbol, out var removed) ? removed : null;

            lock (SymbolsLock)
            {
                entry = WeakEntry.Remove(ref symbol.WeakEntries, _id);
            }
        }

        // The handle is used again from now on, even if the entry is not collected yet
        entry?.CollectionId = null;
        return entry;
    }

    private void AddHandle(WeakEntry entry)
    {
        if (_count == _handles.Length)
        {
            CompactHandles();
        }

        unsafe
        {
            if (_count < _allocatedCount)
            {
                _handles[_count].SetTarget(entry);
            }
            else
            {
                _handles[_count] = new WeakGCHandle<WeakEntry>(entry);
                _allocatedCount++;
            }
        }

        _count++;
    }

    /// <summary>Moves the handles of the dead entries after the others, then changes the length of the array so that it is at most half full: the cost is amortized over the additions.</summary>
    private void CompactHandles()
    {
        var handles = _handles;
        var live = 0;
        for (var i = 0; i < _count; i++)
        {
            if (handles[i].TryGetTarget(out var entry) && entry.CollectionId is not null)
            {
                (handles[live], handles[i]) = (handles[i], handles[live]);
                live++;
            }
        }

        _count = live;
        var length = Math.Max(MinHandleCount, live * 2);
        if (length > handles.Length || length <= handles.Length / 4)
        {
            unsafe
            {
                while (_allocatedCount > length)
                {
                    handles[--_allocatedCount].Dispose();
                }
            }

            Array.Resize(ref _handles, length);
        }
    }

#pragma warning disable MA0055 // The finalizer is how the end of the collection is detected
    ~WeakEntries()
    {
        // Another finalizer that runs after the same garbage collection can make the collection reachable again: the
        // entries are cleared when it is still not reachable at the next one (as ConditionalWeakTable does)
        if (!_isFinalizerRegisteredAgain && !Environment.HasShutdownStarted)
        {
            _isFinalizerRegisteredAgain = true;
            GC.ReRegisterForFinalize(this);
            return;
        }

        _id.IsDead = true;
        for (var i = 0; i < _allocatedCount; i++)
        {
            if (i < _count && _handles[i].TryGetTarget(out var entry))
            {
                entry.Clear();
            }

            unsafe
            {
                _handles[i].Dispose();
            }
        }

        _allocatedCount = 0;
        _count = 0;
    }
#pragma warning restore MA0055
}

/// <summary>The identity of a weak collection. The entries reference it, and it does not reference the collection.</summary>
internal sealed class WeakCollectionId
{
    private volatile bool _isDead;

    /// <summary>Gets or sets whether the collection was finalized: the keys can drop its entries.</summary>
    public bool IsDead
    {
        get => _isDead;
        set => _isDead = value;
    }
}

/// <summary>An entry of a weak collection, in the entries of its key: a linked list, or a <see cref="WeakEntryIndex"/> when the key is in many collections.</summary>
internal abstract class WeakEntry
{
    // The entries are searched linearly up to this count
    private const int MaxListCount = 8;

    private WeakEntry? _next;

    /// <summary>Gets or sets the identity of the collection of the entry; null once the entry is removed.</summary>
    public WeakCollectionId? CollectionId { get; set; }

    /// <summary>Releases the value of the entry: its collection is dead. It is called on the finalizer thread.</summary>
    public abstract void Clear();

    /// <summary>Finds the entry of a collection in the entries of a key.</summary>
    public static WeakEntry? Find(WeakEntry? entries, WeakCollectionId id)
    {
        if (entries is WeakEntryIndex index)
            return index.Entries.GetValueOrDefault(id);

        for (var entry = entries; entry is not null; entry = entry._next)
        {
            if (ReferenceEquals(entry.CollectionId, id))
                return entry;
        }

        return null;
    }

    /// <summary>Adds an entry to the entries of a key. The entries of the dead collections are dropped from time to time.</summary>
    public static void Add(ref WeakEntry? entries, WeakEntry entry)
    {
        if (entries is WeakEntryIndex index)
        {
            index.Add(entry);
            return;
        }

        var count = 0;
        ref var link = ref entries;
        while (link is { } existing)
        {
            if (existing.CollectionId!.IsDead)
            {
                link = existing._next;
                existing._next = null;
            }
            else
            {
                count++;
                link = ref existing._next;
            }
        }

        if (count < MaxListCount)
        {
            entry._next = entries;
            entries = entry;
            return;
        }

        index = new WeakEntryIndex();
        while (entries is { } moved)
        {
            entries = moved._next;
            moved._next = null;
            index.Add(moved);
        }

        index.Add(entry);
        entries = index;
    }

    /// <summary>Removes the entry of a collection from the entries of a key, and returns it.</summary>
    public static WeakEntry? Remove(ref WeakEntry? entries, WeakCollectionId id)
    {
        if (entries is WeakEntryIndex index)
            return index.Entries.Remove(id, out var removed) ? removed : null;

        ref var link = ref entries;
        while (link is { } entry)
        {
            if (ReferenceEquals(entry.CollectionId, id))
            {
                link = entry._next;
                entry._next = null;
                return entry;
            }

            link = ref entry._next;
        }

        return null;
    }
}

/// <summary>The entries of a key that is in many collections, by collection.</summary>
internal sealed class WeakEntryIndex : WeakEntry
{
    // The number of entries from which the ones of the dead collections are dropped
    private int _cleanupCount = 32;

    public Dictionary<WeakCollectionId, WeakEntry> Entries { get; } = [];

    public void Add(WeakEntry entry)
    {
        if (Entries.Count >= _cleanupCount)
        {
            foreach (var id in Entries.Keys)
            {
                if (id.IsDead)
                {
                    Entries.Remove(id);
                }
            }

            _cleanupCount = Math.Max(32, Entries.Count * 2);
        }

        Entries.Add(entry.CollectionId!, entry);
    }

    public override void Clear() => throw new NotSupportedException();
}
