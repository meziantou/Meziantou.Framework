using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// A list of large values stored in blocks. The array of a <see cref="List{T}"/> of a few hundred of them is a large object,
/// which only the collections of all the generations release, and a list that grows allocates several ones: the blocks never are,
/// and the items do not move when the list grows. The items are read by reference: they are not copied.
/// </summary>
/// <typeparam name="T">The type of the items.</typeparam>
internal sealed class BlockList<T>
{
    private const int MaxBlockByteLength = 32 * 1024;

    private static readonly int BlockShift = BitOperations.Log2((uint)Math.Max(1, MaxBlockByteLength / Unsafe.SizeOf<T>()));

    /// <summary>The blocks: they have <see cref="BlockSize"/> items, but the first one, which grows up to this size.</summary>
    private T[]?[] _blocks = [];
    private int _count;

    /// <summary>The order of two items, without copying them.</summary>
    public delegate int ItemComparison(ref readonly T left, ref readonly T right);

    /// <summary>The number of items of a block.</summary>
    internal static int BlockSize => 1 << BlockShift;

    public int Count => _count;

    public ref T this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count, nameof(index));
            return ref GetItem(index);
        }
    }

    public void Add(T item)
    {
        var index = _count & (BlockSize - 1);
        var blockIndex = _count >> BlockShift;
        if (blockIndex >= _blocks.Length || _blocks[blockIndex] is not { } block || index >= block.Length)
        {
            block = Grow(blockIndex);
        }

        block[index] = item;
        _count++;
    }

    /// <summary>Removes an item: the next ones move.</summary>
    public void RemoveAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count, nameof(index));
        for (var i = index + 1; i < _count; i++)
        {
            GetItem(i - 1) = GetItem(i);
        }

        _count--;
        GetItem(_count) = default!;
    }

    /// <summary>
    /// Sorts the items, as <see cref="List{T}.Sort(Comparison{T})"/>: the order of the equal items is not the one they were added in,
    /// but it is the same as in a list.
    /// </summary>
    public void Sort(ItemComparison comparison)
    {
        // (the items are often sorted already; the ones that are equal may be moved by the sort)
        var i = 1;
        while (i < _count && comparison(in GetItem(i - 1), in GetItem(i)) < 0)
        {
            i++;
        }

        if (i < _count)
        {
            SortIndices((left, right) => comparison(in GetItem(left), in GetItem(right)));
        }
    }

    /// <summary>Sorts the items: the equal ones stay in the order they were added in.</summary>
    public void SortStable(ItemComparison comparison)
        => SortIndices((left, right) => comparison(in GetItem(left), in GetItem(right)) is var order and not 0 ? order : left.CompareTo(right));

    public Enumerator GetEnumerator() => new(this);

    private ref T GetItem(int index) => ref _blocks[index >> BlockShift]![index & (BlockSize - 1)];

    /// <summary>Sorts the indices of the items (the sort makes the same moves as on the items), then moves each item once.</summary>
    private void SortIndices(Comparison<int> comparison)
    {
        var indices = ArrayPool<int>.Shared.Rent(_count);
        try
        {
            var order = indices.AsSpan(0, _count);
            for (var i = 0; i < order.Length; i++)
            {
                order[i] = i;
            }

            order.Sort(comparison);
            for (var i = 0; i < order.Length; i++)
            {
                if (order[i] == i)
                    continue;

                // The cycle of the permutation that starts at this item
                var first = GetItem(i);
                var target = i;
                while (order[target] != i)
                {
                    var source = order[target];
                    GetItem(target) = GetItem(source);
                    order[target] = target;
                    target = source;
                }

                GetItem(target) = first;
                order[target] = target;
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(indices);
        }
    }

    private T[] Grow(int blockIndex)
    {
        if (blockIndex >= _blocks.Length)
        {
            Array.Resize(ref _blocks, Math.Max(1, _blocks.Length * 2));
        }

        // (most of the lists are short)
        ref var block = ref _blocks[blockIndex];
        Array.Resize(ref block, blockIndex > 0 ? BlockSize : Math.Min(BlockSize, Math.Max(4, _count * 2)));
        return block;
    }

    /// <summary>Enumerates the items by reference.</summary>
    [SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "The class is internal")]
    public struct Enumerator(BlockList<T> list)
    {
        private int _index = -1;

        public readonly ref T Current => ref list[_index];

        public bool MoveNext() => ++_index < list._count;
    }
}
