using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>
/// A hash table whose keys are compared by reference and whose values are its entries: they have their key and the links
/// of the table. A document has as many of them as it has nodes, and the arrays of a dictionary of this size are large
/// objects, which only the collections of all the generations release: the buckets are in blocks that never are.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TEntry">The type of the entries.</typeparam>
internal sealed class ReferenceTable<TKey, TEntry>
    where TKey : class
    where TEntry : ReferenceTable<TKey, TEntry>.Entry
{
    private const int BlockShift = 12;
    private const int BlockSize = 1 << BlockShift;

    private TEntry?[][] _blocks = [new TEntry?[16]];

    /// <summary>The number of buckets minus 1: a power of 2, all in the first block when it is less than the size of a block.</summary>
    private int _mask = 15;
    private TEntry? _last;

    /// <summary>The number of entries.</summary>
    public int Count { get; private set; }

    /// <summary>The first entry added: the other ones follow it in the order they were added (see <see cref="Entry.NextAdded"/>).</summary>
    public TEntry? First { get; private set; }

    /// <summary>Returns the entry of a key, or null.</summary>
    public TEntry? Find(TKey key)
    {
        for (var entry = GetBucket(RuntimeHelpers.GetHashCode(key)); entry is not null; entry = entry.NextInBucket)
        {
            if (ReferenceEquals(entry.Key, key))
                return entry;
        }

        return null;
    }

    /// <summary>Adds an entry, whose key is not in the table.</summary>
    public void Add(TEntry entry)
    {
        if (Count > _mask)
        {
            Grow();
        }

        AddToBucket(entry);
        if (_last is null)
        {
            First = entry;
        }
        else
        {
            _last.NextAdded = entry;
        }

        _last = entry;
        Count++;
    }

    private ref TEntry? GetBucket(int hashCode)
    {
        var index = hashCode & _mask;
        return ref _blocks[index >> BlockShift][index & (BlockSize - 1)];
    }

    private void AddToBucket(TEntry entry)
    {
        ref var bucket = ref GetBucket(RuntimeHelpers.GetHashCode(entry.Key));
        entry.NextInBucket = bucket;
        bucket = entry;
    }

    private void Grow()
    {
        var size = (_mask + 1) * 4;
        var blocks = new TEntry?[Math.Max(1, size >> BlockShift)][];
        for (var i = 0; i < blocks.Length; i++)
        {
            blocks[i] = new TEntry?[Math.Min(size, BlockSize)];
        }

        _blocks = blocks;
        _mask = size - 1;
        for (var entry = First; entry is not null; entry = entry.NextAdded)
        {
            AddToBucket(entry);
        }
    }

    /// <summary>An entry of the table, which is in one table only.</summary>
    [SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "The class is internal")]
    internal abstract class Entry(TKey key)
    {
        public TKey Key { get; } = key;

        /// <summary>The entry added after this one, or null.</summary>
        public TEntry? NextAdded { get; internal set; }

        internal TEntry? NextInBucket { get; set; }
    }
}
