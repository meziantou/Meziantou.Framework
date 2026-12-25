using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// A sorted list stored in blocks: adding or removing an item at any position moves the items of one block only, whatever
/// the number of items. The items must be distinct for their comparison.
/// </summary>
internal sealed class SortedBlockList<T>
    where T : struct, IComparable<T>
{
    private const int BlockSize = 256;

    // No block is empty
    private readonly List<List<T>> _blocks = [];

    public int Count { get; private set; }

    public T Last => _blocks[^1][^1];

    /// <summary>The position after the last item.</summary>
    public Position End => new(_blocks.Count, 0);

    public T this[Position position]
    {
        get => _blocks[position.Block][position.Index];

        // The new item must have the same place in the order as the item it replaces
        set => _blocks[position.Block][position.Index] = value;
    }

    public void Add(T item)
    {
        Count++;
        if (_blocks.Count == 0)
        {
            _blocks.Add([item]);
            return;
        }

        // The items usually are added in order: the full blocks are not split
        if (item.CompareTo(Last) > 0)
        {
            if (_blocks[^1].Count == BlockSize)
            {
                _blocks.Add(new List<T>(BlockSize));
            }

            _blocks[^1].Add(item);
            return;
        }

        var (blockIndex, index) = LowerBound(item);
        var block = _blocks[blockIndex];
        if (block.Count == BlockSize)
        {
            const int Half = BlockSize / 2;
            var next = new List<T>(BlockSize);
            next.AddRange(CollectionsMarshal.AsSpan(block)[Half..]);
            block.RemoveRange(Half, BlockSize - Half);
            _blocks.Insert(blockIndex + 1, next);
            if (index > Half)
            {
                block = next;
                index -= Half;
            }
        }

        block.Insert(index, item);
    }

    /// <summary>Returns the position of the first item that is not before the given one.</summary>
    public Position LowerBound(T item)
    {
        var low = 0;
        var high = _blocks.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_blocks[middle][^1].CompareTo(item) < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        if (low == _blocks.Count)
            return End;

        var index = _blocks[low].BinarySearch(item);
        return new Position(low, index < 0 ? ~index : index);
    }

    /// <summary>Finds the position of an item.</summary>
    public bool TryFind(T item, out Position position)
    {
        position = LowerBound(item);
        return position != End && this[position].CompareTo(item) == 0;
    }

    /// <summary>Returns the position of the item after a position.</summary>
    public Position Next(Position position)
        => position.Index + 1 < _blocks[position.Block].Count ? new Position(position.Block, position.Index + 1) : new Position(position.Block + 1, 0);

    /// <summary>Moves a position (possibly <see cref="End"/>) to the previous item; returns false when there is none.</summary>
    public bool TryMovePrevious(ref Position position)
    {
        if (position.Index > 0)
        {
            position = new Position(position.Block, position.Index - 1);
            return true;
        }

        if (position.Block == 0)
            return false;

        position = new Position(position.Block - 1, _blocks[position.Block - 1].Count - 1);
        return true;
    }

    /// <summary>Removes the item at a position, and returns the position of the item that followed it.</summary>
    public Position RemoveAt(Position position)
    {
        var (blockIndex, index) = position;
        var block = _blocks[blockIndex];
        block.RemoveAt(index);
        Count--;
        if (block.Count == 0)
        {
            _blocks.RemoveAt(blockIndex);
            return new Position(blockIndex, 0);
        }

        // The blocks that become small are merged, so that the number of blocks follows the number of items
        if (blockIndex + 1 < _blocks.Count && block.Count + _blocks[blockIndex + 1].Count <= BlockSize / 2)
        {
            block.AddRange(_blocks[blockIndex + 1]);
            _blocks.RemoveAt(blockIndex + 1);
        }

        return index < block.Count ? position : new Position(blockIndex + 1, 0);
    }

    public Enumerator GetEnumerator() => new(this);

    [StructLayout(LayoutKind.Auto)]
    public readonly record struct Position(int Block, int Index);

    [StructLayout(LayoutKind.Auto)]
    public struct Enumerator(SortedBlockList<T> list)
    {
        private int _block;
        private int _index = -1;

        public readonly T Current => list._blocks[_block][_index];

        public bool MoveNext()
        {
            if (_block >= list._blocks.Count)
                return false;

            _index++;
            if (_index == list._blocks[_block].Count)
            {
                _block++;
                _index = 0;
            }

            return _block < list._blocks.Count;
        }
    }
}
