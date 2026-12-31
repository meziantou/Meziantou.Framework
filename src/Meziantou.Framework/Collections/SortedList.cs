using System.Buffers;
using System.Collections;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Collections;

public sealed class SortedList<T> : ICollection<T>, ICollection, IReadOnlyList<T>
{
    private readonly IComparer<T> _comparer;
    private T[] _items;
    private int _version;

    public SortedList()
    {
        _items = [];
        Count = 0;
        _comparer = Comparer<T>.Default;
    }

    public SortedList(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);

        _items = capacity is 0 ? [] : new T[capacity];
        _comparer = Comparer<T>.Default;
    }

    public SortedList(IComparer<T>? comparer)
    {
        _items = [];
        Count = 0;
        _comparer = comparer ?? Comparer<T>.Default;
    }

    public SortedList(int capacity, IComparer<T>? comparer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);

        _items = capacity is 0 ? [] : new T[capacity];
        Count = 0;
        _comparer = comparer ?? Comparer<T>.Default;
    }

    bool ICollection<T>.IsReadOnly => false;

    bool ICollection.IsSynchronized => false;

    object ICollection.SyncRoot => this;

    public int Count { get; private set; }

    public T this[int index]
    {
        get
        {
            // Bounds are checked against Count: _items is the backing array and its tail is uninitialized
            if ((uint)index >= (uint)Count)
            {
                ThrowHelper.ThrowArgumentOutOfRange_IndexException();
            }

            return _items[index];
        }
    }

    public int Capacity
    {
        get => _items.Length;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, Count);

            if (value != _items.Length)
            {
                if (value > 0)
                {
                    var newItems = new T[value];
                    if (Count > 0)
                    {
                        Array.Copy(_items, newItems, Count);
                    }

                    _items = newItems;
                }
                else
                {
                    _items = [];
                }
            }
        }
    }

    public void Add(T item)
    {
        var index = BinarySearch(item);
        if (index < 0)
        {
            index = ~index;
        }

        if (Count == _items.Length)
        {
            EnsureCapacity(Count + 1);
        }

        if (index < Count)
        {
            Array.Copy(_items, index, _items, index + 1, Count - index);
        }

        _items[index] = item;
        Count++;
        _version++;
    }

    /// <summary>
    /// Adds the items of a collection to the list.
    /// </summary>
    /// <param name="items">The items to add.</param>
    /// <remarks>
    /// The new items are sorted, then merged with the existing items. This is faster than calling <see cref="Add(T)"/> for each item when adding many items.
    /// </remarks>
    public void AddRange(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        T[] buffer;
        int count;
        bool isPooled;
        if (items is ICollection<T> collection)
        {
            count = collection.Count;
            if (count is 0)
                return;

            // CopyTo is caller code: it must not receive a pooled array (it could keep it or write fewer items than Count,
            // which would merge stale pooled values). Unwritten slots of a fresh array are default values.
            buffer = new T[count];
            collection.CopyTo(buffer, 0);
            isPooled = false;
        }
        else
        {
            count = 0;
            buffer = ArrayPool<T>.Shared.Rent(16);
            isPooled = true;
        }

        int[]? insertionIndexes = null;
        try
        {
            if (isPooled)
            {
                foreach (var item in items)
                {
                    if (count == buffer.Length)
                    {
                        // Rent can throw: the variable must not refer to an array that is already returned
                        var previousBuffer = buffer;
                        buffer = ArrayPool<T>.Shared.Rent(count * 2);
                        Array.Copy(previousBuffer, buffer, count);
                        ReturnBuffer(previousBuffer);
                    }

                    buffer[count] = item;
                    count++;
                }

                if (count is 0)
                    return;
            }

            Array.Sort(buffer, 0, count, _comparer);

            // The comparer is caller code and can throw: do all the comparisons before changing the list
            insertionIndexes = ArrayPool<int>.Shared.Rent(count);
            var existingCount = Count;
            for (var newIndex = count - 1; newIndex >= 0; newIndex--)
            {
                // A new item goes after the existing items that are equal to it
                while (existingCount > 0 && _comparer.Compare(_items[existingCount - 1], buffer[newIndex]) > 0)
                {
                    existingCount--;
                }

                insertionIndexes[newIndex] = existingCount;
            }

            var totalCount = Count + count;
            if (totalCount > _items.Length)
            {
                EnsureCapacity(totalCount);
            }

            // Merge from the end, so items are moved only once
            var end = Count;
            for (var newIndex = count - 1; newIndex >= 0; newIndex--)
            {
                var index = insertionIndexes[newIndex];
                if (index < end)
                {
                    Array.Copy(_items, index, _items, index + newIndex + 1, end - index);
                    end = index;
                }

                _items[index + newIndex] = buffer[newIndex];
            }

            Count = totalCount;
            _version++;
        }
        finally
        {
            if (insertionIndexes is not null)
            {
                ArrayPool<int>.Shared.Return(insertionIndexes);
            }

            if (isPooled)
            {
                ReturnBuffer(buffer);
            }
        }

        static void ReturnBuffer(T[] buffer) => ArrayPool<T>.Shared.Return(buffer, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<T>());
    }

    public bool Remove(T item)
    {
        var index = IndexOf(item);
        if (index >= 0)
        {
            RemoveAt(index);
            return true;
        }

        return false;
    }

    public void RemoveAt(int index)
    {
        if ((uint)index >= (uint)Count)
        {
            ThrowHelper.ThrowArgumentOutOfRange_IndexException();
        }

        Count--;
        if (index < Count)
        {
            Array.Copy(_items, index + 1, _items, index, Count - index);
        }

        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _items[Count] = default!;
        }

        _version++;
    }

    public void Clear()
    {
        _version++;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            var size = Count;
            Count = 0;
            if (size > 0)
            {
                Array.Clear(_items, 0, size); // Clear the elements so that the gc can reclaim the references.
            }
        }
        else
        {
            Count = 0;
        }
    }

    public void CopyTo(T[] array) => CopyTo(array, 0);
    public void CopyTo(Span<T> array) => _items.AsSpan(0, Count).CopyTo(array);
    public void CopyTo(Memory<T> array) => _items.AsMemory(0, Count).CopyTo(array);

    void ICollection.CopyTo(Array array, int arrayIndex)
    {
        if (array is not null && array.Rank != 1)
            throw new ArgumentException("Only single dimensional arrays are supported for the requested action.", nameof(array));

        try
        {
            // Array.Copy will check for NULL.
            Array.Copy(_items, 0, array!, arrayIndex, Count);
        }
        catch (ArrayTypeMismatchException ex)
        {
            throw new ArgumentException("Target array type is not compatible with the type of items in the collection.", nameof(array), ex);
        }
    }

    [SuppressMessage("Usage", "MA0015:Specify the parameter name in ArgumentException", Justification = "Multiple parameters are not supported by the exception")]
    public void CopyTo(int index, T[] array, int arrayIndex, int count)
    {
        if (Count - index < count)
            throw new ArgumentException("Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.");

        // Delegate rest of error checking to Array.Copy.
        Array.Copy(_items, index, array, arrayIndex, count);
    }

    public void CopyTo(int index, Span<T> array, int count)
    {
        ValidateRange(index, count);
        _items.AsSpan(index, count).CopyTo(array);
    }

    public void CopyTo(int index, Memory<T> array, int count)
    {
        ValidateRange(index, count);
        _items.AsMemory(index, count).CopyTo(array);
    }

    private void ValidateRange(int index, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Count - index);
    }

    public void CopyTo(T[] array, int arrayIndex)
    {
        // Delegate rest of error checking to Array.Copy.
        Array.Copy(_items, 0, array, arrayIndex, Count);
    }

    public bool Contains(T item)
    {
        return BinarySearch(item) >= 0;
    }

    public int IndexOf(T item)
    {
        var index = BinarySearch(item);
        if (index < 0)
            return -1;

        return index;
    }

    public int FirstIndexOf(T item)
    {
        // The first index whose item is not lower than the searched one
        var low = 0;
        var high = Count;
        while (low < high)
        {
            var middle = low + ((high - low) >> 1);
            if (_comparer.Compare(_items[middle], item) < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low < Count && _comparer.Compare(_items[low], item) is 0 ? low : -1;
    }

    public int LastIndexOf(T item)
    {
        // The first index whose item is greater than the searched one
        var low = 0;
        var high = Count;
        while (low < high)
        {
            var middle = low + ((high - low) >> 1);
            if (_comparer.Compare(_items[middle], item) <= 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low > 0 && _comparer.Compare(_items[low - 1], item) is 0 ? low - 1 : -1;
    }

    public int BinarySearch(T item)
    {
        return Array.BinarySearch(_items, index: 0, length: Count, item, _comparer);
    }

    private void EnsureCapacity(int min)
    {
        var newCapacity = _items.Length is 0 ? 4 : _items.Length * 2;

        // Allow the list to grow to maximum possible capacity (~2G elements) before encountering overflow.
        // Note that this check works even when _items.Length overflowed thanks to the (uint) cast
        if ((uint)newCapacity > Array.MaxLength)
        {
            newCapacity = Array.MaxLength;
        }

        if (newCapacity < min)
        {
            newCapacity = min;
        }

        Capacity = newCapacity;
    }

    public ReadOnlySpan<T> UnsafeAsReadOnlySpan()
    {
        return _items.AsSpan(0, Count);
    }

    public Enumerator GetEnumerator() => new(this);
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => new Enumerator(this);
    IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

    public struct Enumerator : IEnumerator<T>, IEnumerator
    {
        private readonly SortedList<T> _list;
        private int _index;
        private readonly int _version;

        internal Enumerator(SortedList<T> list)
        {
            _list = list;
            _index = 0;
            _version = list._version;
            Current = default!;
        }

        public readonly void Dispose()
        {
        }

        public bool MoveNext()
        {
            var localList = _list;
            if (_version == localList._version && ((uint)_index < (uint)localList.Count))
            {
                Current = localList._items[_index];
                _index++;
                return true;
            }

            return MoveNextRare();
        }

        private bool MoveNextRare()
        {
            if (_version != _list._version)
                ThrowHelper.ThrowInvalidOperationException_InvalidOperation_EnumFailedVersion();

            _index = _list.Count + 1;
            Current = default!;
            return false;
        }

        public T Current { readonly get => field; private set; }

        readonly object? IEnumerator.Current
        {
            get
            {
                if (_index is 0 || _index == _list.Count + 1)
                    ThrowHelper.ThrowInvalidOperationException_InvalidOperation_EnumOpCantHappen();

                return Current;
            }
        }

        void IEnumerator.Reset()
        {
            if (_version != _list._version)
            {
                ThrowHelper.ThrowInvalidOperationException_InvalidOperation_EnumFailedVersion();
            }

            _index = 0;
            Current = default!;
        }
    }
}
