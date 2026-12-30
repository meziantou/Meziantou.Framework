using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The own properties of an object, in insertion order, stored in one array of entries. Small tables are searched
/// linearly; larger ones have a hash index (open addressing over the positions of the entries). A deleted entry leaves a
/// tombstone in the entries (not in the index), removed when the table is compacted, or at once when it is the last
/// entry (so that adding and deleting a property again and again does not fill the table). An entry is 32 bytes: the fields of its key are stored without the
/// padding of <see cref="PropertyKey"/>. The hash codes are stored next to the index (the small tables search without them).
/// </summary>
internal sealed class PropertyTable : PropertyMap
{
    private const int IndexThreshold = 8;

    // The number of entries that an empty table keeps for its next properties
    private const int MaxEmptyTableLength = 1024;

    private Entry[] _entries;

    // The index: the position of an entry + 1 (0: an empty slot), at the slot of its hash code (linear probing). Its length
    // is a power of 2, and it is rebuilt when it is two-thirds full. A removal shifts the next slots of its probe sequence
    // back, so the index has no tombstone.
    private int[]? _index;

    // The hash codes of the keys of the entries, by position (allocated with the index): a probe compares them before the
    // keys, and a removal or a rebuild of the index does not hash the keys again (a string key is hashed in full)
    private int[]? _hashes;
    private int _count;
    private int _deletedCount;

    // The keys that are array indices, sorted: built when they are first read in order, then kept up to date (null: not built)
    private SortedIndexSet? _sortedIndices;

    public PropertyTable(int capacity = 4, JsEngine? owner = null)
        : base(owner)
    {
        _entries = new Entry[capacity];
    }

    // The properties are not created yet: the intrinsics create them when the table is first read
    private Intrinsics? _lazyIntrinsics;

    // Whether the index and the hash codes belong to a template: they are copied before the first change
    private bool _isIndexShared;

    /// <summary>Creates a table whose properties are created by the intrinsics when the table is first read (<see cref="Intrinsics.CreateLazyProperties"/>).</summary>
    public PropertyTable(Intrinsics intrinsics)
        : base(intrinsics.Realm.Engine)
    {
        _entries = [];
        _lazyIntrinsics = intrinsics;
    }

    /// <summary>Creates a copy of a template (which has no deleted entry, and is never changed). The lazy properties get <paramref name="lazyCell"/>, with their position as the index.</summary>
    public PropertyTable(PropertyTable template, LazyCell lazyCell, JsEngine owner)
        : base(owner)
    {
        Debug.Assert(template is { _deletedCount: 0, _sortedIndices: null, _lazyIntrinsics: null });
        var count = template._count;

        // The scripts usually declare a few globals
        var entries = new Entry[count + 8];
        Array.Copy(template._entries, entries, count);
        for (var i = 0; i < count; i++)
        {
            ref var entry = ref entries[i];
            if ((entry.Flags & PropertyFlags.Lazy) != 0)
            {
                entry.Value = new JsValue(lazyCell, i);
            }
        }

        _entries = entries;
        _count = count;
        _index = template._index;
        _hashes = template._hashes;
        _isIndexShared = true;
    }

    /// <summary>Starts the creation of the lazy properties: returns false when they were already created (or when their creation is in progress).</summary>
    public bool BeginLazyProperties()
    {
        if (_lazyIntrinsics is null)
            return false;

        _lazyIntrinsics = null;
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CreateLazyProperties()
    {
        _lazyIntrinsics!.CreateLazyProperties(this);
        Debug.Assert(_lazyIntrinsics is null);
    }

    private void UnshareIndex()
    {
        _isIndexShared = false;
        _index = (int[]?)_index?.Clone();
        if (_hashes is { } hashes)
        {
            // The hash codes have the length of the entries
            _hashes = new int[_entries.Length];
            Array.Copy(hashes, _hashes, _count);
        }
    }

    /// <summary>Gets or sets the table of built-in methods that learns the number of properties of the object (<see cref="BuiltinMethodTable.PropertyCount"/>).</summary>
    public BuiltinMethodTable? CapacityHint { get; set; }

    /// <summary>Gets the number of times the table was compacted (the positions of the properties changed).</summary>
    public int Compactions { get; private set; }

    /// <summary>Gets the number of properties.</summary>
    public int Count
    {
        get
        {
            if (_lazyIntrinsics is not null)
            {
                CreateLazyProperties();
            }

            return _count - _deletedCount;
        }
    }

    /// <summary>Finds the position of a key, or -1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Find(in PropertyKey key)
    {
        var entries = _entries;
        if (_index is { } index)
            return FindIndexed(index, _hashes!, entries, key);

        if (_lazyIntrinsics is not null)
            return CreateLazyPropertiesAndFind(key);

        for (var i = 0; i < _count; i++)
        {
            ref var entry = ref entries[i];
            if (key.EqualsRaw(entry.KeyValue, entry.KeyIndex) && !entry.IsDeleted)
                return i;
        }

        return -1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int CreateLazyPropertiesAndFind(in PropertyKey key)
    {
        CreateLazyProperties();
        return Find(key);
    }

    /// <summary><see cref="Find(in PropertyKey)"/> for a key whose hash code is known.</summary>
    public int Find(in PropertyKey key, int hash) => _index is { } index ? FindIndexed(index, _hashes!, _entries, key, hash) : Find(key);

    private static int FindIndexed(int[] index, int[] hashes, Entry[] entries, in PropertyKey key) => FindIndexed(index, hashes, entries, key, GetHash(key));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FindIndexed(int[] index, int[] hashes, Entry[] entries, in PropertyKey key, int hash)
    {
        var mask = index.Length - 1;
        for (var i = hash & mask; ; i = (i + 1) & mask)
        {
            var slot = index[i];
            if (slot == 0)
                return -1;

            if (hashes[slot - 1] != hash)
                continue;

            ref var entry = ref entries[slot - 1];
            if (key.EqualsRaw(entry.KeyValue, entry.KeyIndex) && !entry.IsDeleted)
                return slot - 1;
        }
    }

    public PropertyKey GetKey(int position)
    {
        ref var entry = ref _entries[position];
        return PropertyKey.FromRaw(entry.KeyValue, entry.KeyIndex);
    }

    public ref JsValue GetValue(int position) => ref _entries[position].Value;

    public ref PropertyFlags GetFlags(int position) => ref _entries[position].Flags;

    public bool IsDeleted(int position) => _entries[position].IsDeleted;

    /// <summary>Gets the number of positions to enumerate (including the deleted ones: check <see cref="IsDeleted"/>).</summary>
    public int Capacity
    {
        get
        {
            if (_lazyIntrinsics is not null)
            {
                CreateLazyProperties();
            }

            return _count;
        }
    }

    /// <summary>Makes room for <paramref name="capacity"/> properties (the entries and the index are allocated once).</summary>
    public void EnsureCapacity(int capacity)
    {
        if (_lazyIntrinsics is not null)
        {
            CreateLazyProperties();
        }

        if (_isIndexShared)
        {
            UnshareIndex();
        }

        if (capacity > _entries.Length)
        {
            EnsureCanAllocateEntries(capacity);
            Array.Resize(ref _entries, capacity);
            if (_hashes is not null)
            {
                Array.Resize(ref _hashes, capacity);
            }
        }

        if (capacity > IndexThreshold && (_index is null || _index.Length < capacity * 2))
        {
            BuildIndex(capacity);
        }
    }

    /// <summary>Checks the memory limit of the script before the entries and their hash codes grow: the table does not change when it is exceeded.</summary>
    private static void EnsureCanAllocateEntries(int length) => JsEngine.EnsureCurrentCanAllocate((long)length * (Unsafe.SizeOf<Entry>() + sizeof(int)));

    /// <summary>Adds a property. The key must not be in the table; <paramref name="hash"/> is its hash code, or 0 to compute it.</summary>
    public int Add(in PropertyKey key, JsValue value, PropertyFlags flags, int hash = 0)
    {
        if (_lazyIntrinsics is not null)
        {
            CreateLazyProperties();
        }

        if (_isIndexShared)
        {
            UnshareIndex();
        }

        if (_count == _entries.Length)
        {
            if (_deletedCount > _count / 2)
            {
                Compact();
                Compactions++;
            }

            if (_count == _entries.Length)
            {
                var length = Math.Max(4, _entries.Length * 2);
                EnsureCanAllocateEntries(length);
                Array.Resize(ref _entries, length);
                if (_hashes is not null)
                {
                    Array.Resize(ref _hashes, _entries.Length);
                }
            }
        }

        var position = _count++;
        ref var entry = ref _entries[position];
        entry.KeyValue = key.RawValue;
        entry.KeyIndex = key.RawIndex;
        entry.Value = value;
        entry.Flags = flags;
        entry.IsDeleted = false;
        if (key.IsArrayIndex)
        {
            _sortedIndices?.Add(key.ArrayIndex);
        }

        if (_index is not null)
        {
            if (hash == 0)
            {
                hash = GetHash(key);
            }

            _hashes![position] = hash;
            if (Count * 3 > _index.Length * 2)
            {
                BuildIndex();
            }
            else
            {
                Insert(_index, hash, position);
            }
        }
        else if (_count > IndexThreshold)
        {
            BuildIndex();
        }

        CapacityHint?.LearnPropertyCount(Count);
        return position;
    }

    public void Remove(int position)
    {
        if (_isIndexShared)
        {
            UnshareIndex();
        }

        ref var entry = ref _entries[position];
        var key = PropertyKey.FromRaw(entry.KeyValue, entry.KeyIndex);
        if (_index is not null)
        {
            RemoveFromIndex(_index, _hashes![position], position);
        }

        if (key.IsArrayIndex)
        {
            _sortedIndices?.Remove(key.ArrayIndex);
        }

        entry.IsDeleted = true;
        entry.Value = default;
        _deletedCount++;
        if (_deletedCount == _count)
        {
            // The table is empty: start again (keeps the enumeration cheap after many deletions). The storage of a large
            // table is released.
            if (_entries.Length > MaxEmptyTableLength)
            {
                _entries = new Entry[4];
            }
            else
            {
                Array.Clear(_entries, 0, _count);
            }

            _count = 0;
            _deletedCount = 0;
            _index = null;
            _hashes = null;
            _sortedIndices = null;
            return;
        }

        // The deleted entries at the end are not in the index: they are removed (the positions of the others do not change)
        while (_entries[_count - 1].IsDeleted)
        {
            _count--;
            _deletedCount--;
            _entries[_count] = default;
        }
    }

    /// <summary>Gets the keys that are array indices, in ascending order.</summary>
    public uint[] GetSortedIndices() => GetIndexSet().ToArray();

    /// <summary>Gets the greatest key that is an array index, or -1.</summary>
    public long GetLastIndex() => GetIndexSet().GetLast();

    /// <summary>Gets the first key that is an array index greater than or equal to <paramref name="index"/>, or -1.</summary>
    public long GetNextIndex(uint index) => GetIndexSet().GetNext(index);

    /// <summary>Gets the last key that is an array index less than or equal to <paramref name="index"/>, or -1.</summary>
    public long GetPreviousIndex(uint index) => GetIndexSet().GetPrevious(index);

    private SortedIndexSet GetIndexSet()
    {
        if (_lazyIntrinsics is not null)
        {
            CreateLazyProperties();
        }

        return _sortedIndices ??= CreateIndexSet();
    }

    private SortedIndexSet CreateIndexSet()
    {
        var indices = new List<uint>();
        for (var i = 0; i < _count; i++)
        {
            ref var entry = ref _entries[i];
            if (!entry.IsDeleted && entry.KeyIndex != uint.MaxValue)
            {
                indices.Add(entry.KeyIndex);
            }
        }

        indices.Sort();
        return new SortedIndexSet(CollectionsMarshal.AsSpan(indices));
    }

    private void Compact()
    {
        var hashes = _hashes;
        var target = 0;
        for (var i = 0; i < _count; i++)
        {
            if (_entries[i].IsDeleted)
                continue;

            _entries[target] = _entries[i];
            if (hashes is not null)
            {
                hashes[target] = hashes[i];
            }

            target++;
        }

        Array.Clear(_entries, target, _count - target);
        _count = target;
        _deletedCount = 0;
        _index = null;
        if (_count > IndexThreshold)
        {
            BuildIndex();
        }
        else
        {
            _hashes = null;
        }
    }

    private void BuildIndex(int capacity = 0)
    {
        // At most half full after a rebuild (or when the table has the expected number of entries)
        var length = 16;
        while (length < Math.Max(_count, capacity) * 2)
        {
            length *= 2;
        }

        var index = new int[length];

        // The hashes are valid when the table already has them (a growth of the index, a compaction)
        var hashes = _hashes;
        if (hashes is null)
        {
            hashes = new int[_entries.Length];
            for (var i = 0; i < _count; i++)
            {
                ref var entry = ref _entries[i];
                if (!entry.IsDeleted)
                {
                    hashes[i] = GetHash(PropertyKey.FromRaw(entry.KeyValue, entry.KeyIndex));
                }
            }

            _hashes = hashes;
        }

        for (var i = 0; i < _count; i++)
        {
            if (!_entries[i].IsDeleted)
            {
                Insert(index, hashes[i], i);
            }
        }

        _index = index;
    }

    /// <summary>Removes the slot of an entry from the index, and moves back the next slots of the probe sequence that may take its place.</summary>
    private void RemoveFromIndex(int[] index, int hash, int position)
    {
        var mask = index.Length - 1;
        var empty = hash & mask;
        while (index[empty] != position + 1)
        {
            empty = (empty + 1) & mask;
        }

        var hashes = _hashes!;
        for (var i = (empty + 1) & mask; index[i] != 0; i = (i + 1) & mask)
        {
            var home = hashes[index[i] - 1] & mask;

            // The slot can move to the empty slot when its home slot is not in (empty, i] (cyclically)
            var stays = empty <= i ? home > empty && home <= i : home > empty || home <= i;
            if (!stays)
            {
                index[empty] = index[i];
                empty = i;
            }
        }

        index[empty] = 0;
    }

    /// <summary>
    /// Gets the hash code of a key in the index. The hash code of an array index depends on a random seed of the process
    /// (<see cref="KeyHash"/>): close indices go to distant slots (consecutive slots would make the probe of a missing index
    /// visit a whole run), and a script cannot choose indices that go to the same slots.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetHash(in PropertyKey key) => key.GetHashCode();

    private static void Insert(int[] index, int hash, int position)
    {
        var mask = index.Length - 1;
        var i = hash & mask;
        while (index[i] != 0)
        {
            i = (i + 1) & mask;
        }

        index[i] = position + 1;
    }

    private struct Entry
    {
        public object? KeyValue;
        public uint KeyIndex;
        public PropertyFlags Flags;
        public bool IsDeleted;
        public JsValue Value;
    }
}
