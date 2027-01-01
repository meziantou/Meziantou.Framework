using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css;

/// <summary>
/// A hash table by node (compared by reference) and name of pseudo-element. A document has as many entries as it has nodes, and the
/// arrays of a <see cref="Dictionary{TKey, TValue}"/> of this size are large objects, which only the collections of all the
/// generations release: the ones of this table are in blocks that never are, and the entries do not move when it grows. The
/// entries are enumerated in the same order as the ones of a dictionary.
/// </summary>
/// <typeparam name="TNode">The type of the nodes.</typeparam>
/// <typeparam name="TValue">The type of the values.</typeparam>
internal sealed class NodeTable<TNode, TValue>
    where TNode : Node
    where TValue : class
{
    private const int EntryBlockShift = 10;
    private const int EntryBlockSize = 1 << EntryBlockShift;
    private const int BucketBlockShift = 12;
    private const int BucketBlockSize = 1 << BucketBlockShift;
    private const int InitialSize = 16;

    /// <summary>The value of <see cref="Entry.Next"/> of a removed entry without next one: the next ones are stored from this value downwards.</summary>
    private const int StartOfFreeList = -3;

    /// <summary>The entries: the blocks have <see cref="EntryBlockSize"/> entries, but the first one, which grows up to this size.</summary>
    private Entry[]?[] _entries = [];

    /// <summary>The index of the first entry of each bucket plus 1, or 0: the blocks are full, but when there is only one.</summary>
    private int[][] _buckets = [];

    /// <summary>The number of buckets minus 1 (the number of buckets is a power of 2), or -1 when nothing was added.</summary>
    private int _mask = -1;

    /// <summary>The number of entries used, with the removed ones.</summary>
    private int _used;
    private int _freeList = -1;
    private int _freeCount;

    public int Count => _used - _freeCount;

    /// <summary>The keys. Entries may be removed while they are enumerated.</summary>
    public KeyCollection Keys => new(this);

    public TValue this[(TNode Node, string? PseudoElement) key]
    {
        set => Set(key, value, replace: true);
    }

    public bool TryGetValue((TNode Node, string? PseudoElement) key, [MaybeNullWhen(false)] out TValue value)
    {
        value = GetValueOrDefault(key);
        return value is not null;
    }

    public TValue? GetValueOrDefault((TNode Node, string? PseudoElement) key)
    {
        if (_mask < 0)
            return null;

        var hashCode = GetHashCode(key);
        for (var index = GetBucket(hashCode) - 1; index >= 0;)
        {
            ref var entry = ref GetEntry(index);
            if (entry.Matches(key, hashCode))
                return entry.Value;

            index = entry.Next;
        }

        return null;
    }

    public bool ContainsKey((TNode Node, string? PseudoElement) key) => GetValueOrDefault(key) is not null;

    /// <summary>Adds an entry when the table has none with its key.</summary>
    public bool TryAdd((TNode Node, string? PseudoElement) key, TValue value) => Set(key, value, replace: false);

    public bool Remove((TNode Node, string? PseudoElement) key) => Remove(key, out _);

    public bool Remove((TNode Node, string? PseudoElement) key, [MaybeNullWhen(false)] out TValue value)
    {
        if (_mask >= 0)
        {
            var hashCode = GetHashCode(key);
            ref var bucket = ref GetBucket(hashCode);
            var previous = -1;
            for (var index = bucket - 1; index >= 0;)
            {
                ref var entry = ref GetEntry(index);
                if (entry.Matches(key, hashCode))
                {
                    if (previous < 0)
                    {
                        bucket = entry.Next + 1;
                    }
                    else
                    {
                        GetEntry(previous).Next = entry.Next;
                    }

                    value = entry.Value!;
                    entry = new Entry { Next = StartOfFreeList - _freeList };
                    _freeList = index;
                    _freeCount++;
                    return true;
                }

                previous = index;
                index = entry.Next;
            }
        }

        value = null;
        return false;
    }

    /// <summary>Removes the entries. The table keeps its blocks.</summary>
    public void Clear()
    {
        if (_used == 0)
            return;

        foreach (var block in _buckets)
        {
            Array.Clear(block);
        }

        for (var start = 0; start < _used; start += EntryBlockSize)
        {
            Array.Clear(_entries[start >> EntryBlockShift]!, 0, Math.Min(EntryBlockSize, _used - start));
        }

        _used = 0;
        _freeList = -1;
        _freeCount = 0;
    }

    /// <summary>Returns a copy of the entries.</summary>
    public KeyValuePair<(TNode Node, string? PseudoElement), TValue>[] ToArray()
    {
        var result = new KeyValuePair<(TNode Node, string? PseudoElement), TValue>[Count];
        var index = 0;
        foreach (var entry in this)
        {
            result[index++] = entry;
        }

        return result;
    }

    public Enumerator GetEnumerator() => new(this);

    private static int GetHashCode((TNode Node, string? PseudoElement) key)
    {
        var hashCode = RuntimeHelpers.GetHashCode(key.Node);
        return key.PseudoElement is null ? hashCode : hashCode ^ key.PseudoElement.GetHashCode(StringComparison.Ordinal);
    }

    private ref Entry GetEntry(int index) => ref _entries[index >> EntryBlockShift]![index & (EntryBlockSize - 1)];

    private ref int GetBucket(int hashCode)
    {
        var index = hashCode & _mask;
        return ref _buckets[index >> BucketBlockShift][index & (BucketBlockSize - 1)];
    }

    /// <summary>Adds an entry, or replaces the value of the one that has its key. Returns whether the entry is added.</summary>
    private bool Set((TNode Node, string? PseudoElement) key, TValue value, bool replace)
    {
        var hashCode = GetHashCode(key);
        if (_mask >= 0)
        {
            for (var index = GetBucket(hashCode) - 1; index >= 0;)
            {
                ref var entry = ref GetEntry(index);
                if (entry.Matches(key, hashCode))
                {
                    if (replace)
                    {
                        entry.Value = value;
                    }

                    return false;
                }

                index = entry.Next;
            }
        }

        int added;
        if (_freeCount > 0)
        {
            added = _freeList;
            _freeList = StartOfFreeList - GetEntry(added).Next;
            _freeCount--;
        }
        else
        {
            if (_used > _mask)
            {
                GrowBuckets();
            }

            added = _used;
            if (added >> EntryBlockShift >= _entries.Length || _entries[added >> EntryBlockShift] is not { } block || (added & (EntryBlockSize - 1)) >= block.Length)
            {
                GrowEntries(added >> EntryBlockShift);
            }

            _used++;
        }

        ref var bucket = ref GetBucket(hashCode);
        GetEntry(added) = new Entry { Node = key.Node, PseudoElement = key.PseudoElement, Value = value, HashCode = hashCode, Next = bucket - 1 };
        bucket = added + 1;
        return true;
    }

    private void GrowEntries(int blockIndex)
    {
        if (blockIndex >= _entries.Length)
        {
            Array.Resize(ref _entries, Math.Max(1, _entries.Length * 2));
        }

        Array.Resize(ref _entries[blockIndex], blockIndex > 0 ? EntryBlockSize : Math.Min(EntryBlockSize, Math.Max(InitialSize, _used * 4)));
    }

    /// <summary>Adds buckets. All the entries are used: none is removed.</summary>
    private void GrowBuckets()
    {
        var size = _mask < 0 ? InitialSize : (_mask + 1) * (_mask < BucketBlockSize - 1 ? 4 : 2);
        var buckets = new int[Math.Max(1, size >> BucketBlockShift)][];
        for (var i = 0; i < buckets.Length; i++)
        {
            buckets[i] = new int[Math.Min(size, BucketBlockSize)];
        }

        _buckets = buckets;
        _mask = size - 1;
        for (var i = 0; i < _used; i++)
        {
            ref var entry = ref GetEntry(i);
            ref var bucket = ref GetBucket(entry.HashCode);
            entry.Next = bucket - 1;
            bucket = i + 1;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Entry
    {
        public TNode? Node;
        public string? PseudoElement;
        public TValue? Value;
        public int HashCode;

        /// <summary>The index of the next entry of the bucket, or -1. Less than -1 when the entry is removed (see <see cref="StartOfFreeList"/>).</summary>
        public int Next;

        public readonly bool Matches((TNode Node, string? PseudoElement) key, int hashCode)
            => HashCode == hashCode && ReferenceEquals(Node, key.Node) && string.Equals(PseudoElement, key.PseudoElement, StringComparison.Ordinal);
    }

    /// <summary>Enumerates the entries.</summary>
    [StructLayout(LayoutKind.Auto)]
    [SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "The class is internal")]
    public struct Enumerator(NodeTable<TNode, TValue> table)
    {
        private int _index = -1;

        public readonly KeyValuePair<(TNode Node, string? PseudoElement), TValue> Current
        {
            get
            {
                ref var entry = ref table.GetEntry(_index);
                return new((entry.Node!, entry.PseudoElement), entry.Value!);
            }
        }

        public bool MoveNext()
        {
            while (++_index < table._used)
            {
                if (table.GetEntry(_index).Next >= -1)
                    return true;
            }

            return false;
        }
    }

    /// <summary>The keys of a table.</summary>
    [SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "The class is internal")]
    public readonly struct KeyCollection(NodeTable<TNode, TValue> table)
    {
        public KeyEnumerator GetEnumerator() => new(table);
    }

    /// <summary>Enumerates the keys of a table.</summary>
    [SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "The class is internal")]
    public struct KeyEnumerator(NodeTable<TNode, TValue> table)
    {
        private Enumerator _entries = new(table);

        public readonly (TNode Node, string? PseudoElement) Current => _entries.Current.Key;

        public bool MoveNext() => _entries.MoveNext();
    }
}
