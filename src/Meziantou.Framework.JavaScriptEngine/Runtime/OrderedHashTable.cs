using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The [[MapData]] / [[SetData]] list of a Map or a Set: an insertion-ordered hash table keyed by SameValueZero.
/// </summary>
/// <remarks>
/// <para>
/// The specification deletes an entry by leaving an empty slot in the list, so that an iterator keeps its index. The
/// table does the same, and compacts the slots when it grows or shrinks: the compaction creates a new storage. Each entry
/// has a sequence number, which increases in the order of the list and never changes: a cursor on an old storage finds its
/// position in the current one by the sequence number of the slot it was on. Cursors are not registered, and an old
/// storage does not reference the next one: an abandoned iterator costs nothing, and an iterator that does not move only
/// keeps the sequence numbers of its own storage, whatever the number of compactions since then.
/// </para>
/// <para>
/// The sequence numbers are implicit (they are consecutive) for the entries appended to a storage: only the entries that a
/// compaction moved next to each other, up to the last gap, have theirs in an array.
/// </para>
/// </remarks>
internal sealed class OrderedHashTable
{
    private const int MinCapacity = 4;

    private readonly bool _hasValues;
    private Storage _storage;

    public OrderedHashTable(bool hasValues)
    {
        _hasValues = hasValues;
        _storage = Storage.Empty(hasValues, firstSequence: 0);
    }

    /// <summary>Gets the number of entries (SetDataSize).</summary>
    public int Count => _storage.Live;

    /// <summary>Gets the current storage (for the tests).</summary>
    internal Storage CurrentStorage => _storage;

    /// <summary>CanonicalizeKeyedCollectionKey(key): -0 becomes +0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue CanonicalizeKey(JsValue key) => key.IsNumber && key.NumberValue == 0 ? new JsValue(0d) : key;

    /// <summary>Gets a cursor at the start of the list.</summary>
    public Cursor GetCursor() => new(this);

    public bool ContainsKey(JsValue key) => _storage.Find(CanonicalizeKey(key)) >= 0;

    public bool TryGetValue(JsValue key, out JsValue value)
    {
        var storage = _storage;
        var index = storage.Find(CanonicalizeKey(key));
        if (index < 0)
        {
            value = default;
            return false;
        }

        value = storage.Values![index];
        return true;
    }

    /// <summary>Sets the value of the key, or appends a new entry.</summary>
    public void Set(JsValue key, JsValue value)
    {
        key = CanonicalizeKey(key);
        var storage = _storage;
        var hash = Storage.GetHash(key);
        var index = storage.Find(key, hash);
        if (index >= 0)
        {
            storage.Values![index] = value;
            return;
        }

        Append(key, value, hash);
    }

    /// <summary>Appends the key if it is not in the table; returns false when it is already present.</summary>
    public bool Add(JsValue key)
    {
        key = CanonicalizeKey(key);
        var hash = Storage.GetHash(key);
        if (_storage.Find(key, hash) >= 0)
            return false;

        Append(key, default, hash);
        return true;
    }

    /// <summary>Removes the entry of the key; returns false when it is not in the table.</summary>
    public bool Remove(JsValue key)
    {
        var storage = _storage;
        var index = storage.Find(CanonicalizeKey(key));
        if (index < 0)
            return false;

        storage.Remove(index);

        // Shrink a table that is mostly empty
        if (storage.Keys.Length > 16 && storage.Live < storage.Keys.Length / 4)
        {
            Compact(Math.Max(MinCapacity, storage.Live * 2));
        }

        return true;
    }

    /// <summary>Removes all the entries; the cursors continue with the entries appended later.</summary>
    public void Clear()
    {
        var storage = _storage;
        if (storage.Used == 0)
            return;

        // The entries appended later follow the removed ones: a cursor on a removed entry continues with them
        _storage = Storage.Empty(_hasValues, storage.NextSequence);
        storage.Release();
    }

    /// <summary>Creates a copy of the table (the entries, without the empty slots).</summary>
    public OrderedHashTable Clone()
    {
        var result = new OrderedHashTable(_hasValues);
        var storage = _storage;
        if (storage.Live > 0)
        {
            var newStorage = new Storage(storage.Live, _hasValues, sequences: null, firstImplicitSequence: 0);
            for (var i = 0; i < storage.Used; i++)
            {
                if (!storage.Keys[i].IsHole)
                {
                    newStorage.AppendUnchecked(storage.Keys[i], storage.Values is null ? default : storage.Values[i], storage.Hashes[i]);
                }
            }

            result._storage = newStorage;
        }

        return result;
    }

    private void Append(JsValue key, JsValue value, int hash)
    {
        var storage = _storage;
        if (storage.Used == storage.Keys.Length)
        {
            if (storage.Live <= storage.Used / 2 && storage.Used >= MinCapacity)
            {
                // Many empty slots: compact them instead of growing
                Compact(Math.Max(MinCapacity, storage.Keys.Length));
            }
            else
            {
                storage.Grow(Math.Max(MinCapacity, storage.Keys.Length * 2));
            }

            storage = _storage;
        }

        storage.AppendUnchecked(key, value, hash);
    }

    private void Compact(int capacity)
    {
        var storage = _storage;
        var newStorage = new Storage(capacity, _hasValues, storage.GetLiveSequences(out var firstImplicitSequence), firstImplicitSequence);
        for (var i = 0; i < storage.Used; i++)
        {
            if (!storage.Keys[i].IsHole)
            {
                newStorage.AppendUnchecked(storage.Keys[i], storage.Values is null ? default : storage.Values[i], storage.Hashes[i]);
            }
        }

        _storage = newStorage;
        storage.Release();
    }

    /// <summary>A position in the list of entries; it follows the compactions of the table.</summary>
    internal struct Cursor
    {
        private readonly OrderedHashTable _table;

        // Null once the cursor is closed
        private Storage? _storage;
        private int _index;

        internal Cursor(OrderedHashTable table)
        {
            _table = table;
            _storage = table._storage;
        }

        /// <summary>Moves to the next entry; returns false at the end of the list (the cursor can move again later, when entries are appended).</summary>
        public bool MoveNext(out JsValue key, out JsValue value)
        {
            var storage = _storage;
            if (storage is null)
            {
                key = default;
                value = default;
                return false;
            }

            var index = _index;
            var current = _table._storage;
            if (!ReferenceEquals(storage, current))
            {
                index = current.FindSequence(storage.GetSequence(index));
                _storage = storage = current;
            }

            var keys = storage.Keys;
            if (index < storage.Used && keys[index].IsHole)
            {
                index = storage.SkipRemoved(index);
            }

            if (index < storage.Used)
            {
                key = keys[index];
                value = storage.Values is { } values ? values[index] : key;
                _index = index + 1;
                return true;
            }

            _index = index;
            key = default;
            value = default;
            return false;
        }

        /// <summary>Releases the table: the cursor stays at the end.</summary>
        public void Close() => this = default;
    }

    /// <summary>The arrays of the table. An obsolete storage (replaced by a compaction or a clear) only keeps the sequence numbers of its slots.</summary>
    internal sealed class Storage
    {
        private static readonly int[] EmptyBuckets = new int[1];

        // The sequence numbers of the first slots, when they are not consecutive; the ones of the next slots are
        // consecutive, from _firstImplicitSequence
        private readonly long[] _sequences;
        private readonly long _firstImplicitSequence;

        // The buckets and the chains store index + 1 (0 is the end of a chain). A removed slot is not in a chain: its value
        // in _chains is the index of a later slot, and all the slots between them are removed (SkipRemoved)
        private int[] _buckets;
        private int[] _chains;

        public Storage(int capacity, bool hasValues, long[]? sequences, long firstImplicitSequence)
        {
            _sequences = sequences ?? [];
            _firstImplicitSequence = firstImplicitSequence;
            Keys = new JsValue[capacity];
            Values = hasValues ? new JsValue[capacity] : null;
            Hashes = new int[capacity];
            _chains = new int[capacity];
            _buckets = new int[GetBucketCount(capacity)];
        }

        private Storage(bool hasValues, long firstSequence)
        {
            _sequences = [];
            _firstImplicitSequence = firstSequence;
            Keys = [];
            Values = hasValues ? [] : null;
            Hashes = [];
            _chains = [];
            _buckets = EmptyBuckets;
        }

        /// <summary>The keys; a deleted entry is <see cref="JsValue.Hole"/>.</summary>
        public JsValue[] Keys { get; private set; }

        /// <summary>The values (null for a Set).</summary>
        public JsValue[]? Values { get; private set; }

        public int[] Hashes { get; private set; }

        /// <summary>The number of slots used: the length of the list, including the empty slots.</summary>
        public int Used { get; private set; }

        /// <summary>The number of entries.</summary>
        public int Live { get; private set; }

        /// <summary>The sequence number of the next entry.</summary>
        public long NextSequence => GetSequence(Used);

        public static Storage Empty(bool hasValues, long firstSequence) => new(hasValues, firstSequence);

        /// <summary>Gets the hash of a canonicalized key.</summary>
        /// <remarks>
        /// The hash of a double is the xor of its two halves: the low half of an integer up to 2^21 is zero, and its high
        /// half ends with zeros, so the low bits that select the bucket are the same for many small integers. The finalizer
        /// of MurmurHash3 (fmix32) mixes all the bits into the low ones; it is a bijection, so it adds no collision. The
        /// hashes of the other keys (strings, objects, symbols) are already well distributed.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int GetHash(JsValue key)
        {
            if (!key.IsNumber)
            {
                var keyHash = key.GetHashCode();
                return keyHash ^ (keyHash >>> 16);
            }

            // double.GetHashCode gives the same hash to all the NaN values, and CanonicalizeKey changes -0 to +0
            var hash = (uint)key.NumberValue.GetHashCode();
            hash ^= hash >> 16;
            hash = unchecked(hash * 0x85EBCA6B);
            hash ^= hash >> 13;
            hash = unchecked(hash * 0xC2B2AE35);
            hash ^= hash >> 16;
            return (int)hash;
        }

        // Twice as many buckets as slots: with well-distributed hashes, a lookup of a missing key then examines about half
        // an entry instead of one (4 bytes more per slot)
        private static int GetBucketCount(int capacity)
        {
            var count = 1;
            while (count < capacity)
            {
                count <<= 1;
            }

            return count * 2;
        }

        public int Find(JsValue key) => Find(key, GetHash(key));

        /// <summary>Finds the index of a canonicalized key, or -1.</summary>
        public int Find(JsValue key, int hash)
        {
            var keys = Keys;
            var hashes = Hashes;
            var chains = _chains;
            for (var i = _buckets[hash & (_buckets.Length - 1)] - 1; i >= 0; i = chains[i] - 1)
            {
                if (hashes[i] == hash && JsOperations.SameValueZero(keys[i], key))
                    return i;
            }

            return -1;
        }

        public void AppendUnchecked(JsValue key, JsValue value, int hash)
        {
            var index = Used++;
            Keys[index] = key;
            if (Values is { } values)
            {
                values[index] = value;
            }

            Hashes[index] = hash;
            ref var bucket = ref _buckets[hash & (_buckets.Length - 1)];
            _chains[index] = bucket;
            bucket = index + 1;
            Live++;
        }

        /// <summary>Grows the arrays in place: the indices do not change.</summary>
        public void Grow(int capacity)
        {
            var keys = Keys;
            Array.Resize(ref keys, capacity);
            Keys = keys;
            if (Values is { } values)
            {
                Array.Resize(ref values, capacity);
                Values = values;
            }

            var hashes = Hashes;
            Array.Resize(ref hashes, capacity);
            Hashes = hashes;
            Array.Resize(ref _chains, capacity);
            _buckets = new int[GetBucketCount(capacity)];
            for (var i = 0; i < Used; i++)
            {
                if (keys[i].IsHole)
                    continue;

                ref var bucket = ref _buckets[hashes[i] & (_buckets.Length - 1)];
                _chains[i] = bucket;
                bucket = i + 1;
            }
        }

        /// <summary>Removes an entry: its slot stays in the list, but not in the chain of its bucket (a key removed and added again and again would make the chain longer each time).</summary>
        public void Remove(int index)
        {
            var chains = _chains;
            ref var link = ref _buckets[Hashes[index] & (_buckets.Length - 1)];
            while (link != index + 1)
            {
                link = ref chains[link - 1];
            }

            link = chains[index];
            Keys[index] = JsValue.Hole;
            if (Values is { } values)
            {
                values[index] = default;
            }

            var next = index + 1;
            chains[index] = next < Used && Keys[next].IsHole ? chains[next] : next;
            Live--;
        }

        /// <summary>Gets the index of the first slot from <paramref name="index"/> that is not removed, or <see cref="Used"/>.</summary>
        /// <remarks>
        /// The removed slots it goes through then point to the result, so the next cursors do not visit them again: a loop
        /// that removes the first entry with a new iterator each time (a queue, a LRU cache) is not quadratic.
        /// </remarks>
        public int SkipRemoved(int index)
        {
            var keys = Keys;
            var chains = _chains;
            var result = index;
            while (result < Used && keys[result].IsHole)
            {
                result = chains[result];
            }

            while (index < result)
            {
                var next = chains[index];
                chains[index] = result;
                index = next;
            }

            return result;
        }

        /// <summary>Gets the sequence number of a slot, or of the next entry when the index is the length of the list. It is valid on an obsolete storage.</summary>
        public long GetSequence(int index) => index < _sequences.Length ? _sequences[index] : _firstImplicitSequence + (index - _sequences.Length);

        /// <summary>Gets the index of the first slot whose sequence number is not less than <paramref name="sequence"/>.</summary>
        public int FindSequence(long sequence)
        {
            if (sequence >= _firstImplicitSequence)
                return _sequences.Length + (int)(sequence - _firstImplicitSequence);

            var index = Array.BinarySearch(_sequences, sequence);
            return index >= 0 ? index : ~index;
        }

        /// <summary>
        /// Gets the sequence numbers of the entries, without the removed slots, for the storage that replaces this one: the
        /// ones up to the last gap (null when there is none), and the first of the consecutive ones that follow, up to
        /// <see cref="NextSequence"/>.
        /// </summary>
        public long[]? GetLiveSequences(out long firstImplicitSequence)
        {
            // Backwards from the end of the list, while the sequence numbers are consecutive
            firstImplicitSequence = NextSequence;
            var explicitCount = Live;
            var index = Used - 1;
            for (; index >= 0 && !Keys[index].IsHole && GetSequence(index) == firstImplicitSequence - 1; index--)
            {
                firstImplicitSequence--;
                explicitCount--;
            }

            if (explicitCount == 0)
                return null;

            var result = new long[explicitCount];
            for (; index >= 0; index--)
            {
                if (!Keys[index].IsHole)
                {
                    result[--explicitCount] = GetSequence(index);
                }
            }

            return result;
        }

        /// <summary>Releases the entries of a storage that is not used anymore.</summary>
        public void Release()
        {
            Keys = [];
            Values = null;
            Hashes = [];
            _chains = [];
            _buckets = EmptyBuckets;
            Used = 0;
            Live = 0;
        }
    }
}
