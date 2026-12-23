using System.Collections;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Collections;

/// <summary>Represents a growable double-ended queue.</summary>
public sealed class DoubleEndedQueue<T> : ICollection<T>, IReadOnlyList<T>
{
    private readonly int _initialCapacity;
    private T[]? _items;
    private int _startIndex;
    private int _version;

    /// <summary>Initializes a new instance of <see cref="DoubleEndedQueue{T}"/> with the specified initial capacity.</summary>
    public DoubleEndedQueue(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentException("Capacity must be greater than 0.", nameof(capacity));

        _initialCapacity = capacity;
    }

    /// <summary>Gets the number of elements contained in the collection.</summary>
    public int Count { get; private set; }

    bool ICollection<T>.IsReadOnly => false;

    /// <summary>Adds an item at the beginning of the collection.</summary>
    public void AddFirst(T value)
    {
        EnsureCapacityForOneMore();

        if (Count is 0)
        {
            _startIndex = 0;
            _items[0] = value;
        }
        else
        {
            _startIndex = _startIndex is 0 ? _items.Length - 1 : _startIndex - 1;
            _items[_startIndex] = value;
        }

        Count++;
        _version++;
    }

    /// <summary>Adds an item at the end of the collection.</summary>
    public void AddLast(T value)
    {
        EnsureCapacityForOneMore();

        _items[GetIndex(Count)] = value;
        Count++;
        _version++;
    }

    /// <summary>Removes and returns the first item.</summary>
    public T RemoveFirst()
    {
        if (Count is 0)
            throw new InvalidOperationException("The collection is empty");

        Debug.Assert(_items is not null);
        ref var item = ref _items[_startIndex];
        var result = item;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            item = default;
        }

        Count--;
        _startIndex = Count is 0 ? 0 : GetIndex(1);
        _version++;
        return result;
    }

    /// <summary>Removes and returns the last item.</summary>
    public T RemoveLast()
    {
        if (Count is 0)
            throw new InvalidOperationException("The collection is empty");

        Debug.Assert(_items is not null);
        ref var item = ref _items[GetIndex(Count - 1)];
        var result = item;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            item = default;
        }

        Count--;
        if (Count is 0)
        {
            _startIndex = 0;
        }

        _version++;
        return result;
    }

    /// <summary>Gets the item at the specified index.</summary>
    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
                ThrowHelper.ThrowArgumentOutOfRange_IndexException();

            Debug.Assert(_items is not null);
            return _items[GetIndex(index)];
        }
    }

    // The position of an item in the array. The sum of the indexes can be greater than int.MaxValue.
    private int GetIndex(int offset)
    {
        Debug.Assert(_items is not null);
        var index = (uint)_startIndex + (uint)offset;
        return (int)(index >= (uint)_items.Length ? index - (uint)_items.Length : index);
    }

    public void Clear()
    {
        if (_items is not null && RuntimeHelpers.IsReferenceOrContainsReferences<T>() && Count > 0)
        {
            var length = Math.Min(Count, _items.Length - _startIndex);
            Array.Clear(_items, _startIndex, length);
            Array.Clear(_items, 0, Count - length);
        }

        Count = 0;
        _startIndex = 0;
        _version++;
    }

    public bool Contains(T item)
    {
        return IndexOf(item) >= 0;
    }

    public int IndexOf(T item)
    {
        if (Count is 0)
            return -1;

        Debug.Assert(_items is not null);
        var length = Math.Min(Count, _items.Length - _startIndex);
        var index = Array.IndexOf(_items, item, _startIndex, length);
        if (index >= 0)
            return index - _startIndex;

        // The end of the queue is at the beginning of the array
        index = Array.IndexOf(_items, item, 0, Count - length);
        return index >= 0 ? length + index : -1;
    }

    public void CopyTo(T[] array, int arrayIndex)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(arrayIndex, array.Length);

        if (array.Rank is not 1)
            throw new ArgumentException("Array must be single-dimensional", nameof(array));

        if (array.Length - arrayIndex < Count)
            throw new ArgumentException("The number of elements in the source collection is greater than the available space from arrayIndex to the end of the destination array.", nameof(array));

        if (Count is 0)
            return;

        Debug.Assert(_items is not null);
        var length = Math.Min(Count, _items.Length - _startIndex);
        Array.Copy(_items, _startIndex, array, arrayIndex, length);
        Array.Copy(_items, 0, array, arrayIndex + length, Count - length);
    }

    void ICollection<T>.Add(T item)
    {
        AddLast(item);
    }

    bool ICollection<T>.Remove(T item)
    {
        throw new NotSupportedException();
    }

    public Enumerator GetEnumerator() => new(this);
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => new Enumerator(this);
    IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

    [MemberNotNull(nameof(_items))]
    private void EnsureCapacityForOneMore()
    {
        if (_items is null)
        {
            _items = new T[_initialCapacity];
            _startIndex = 0;
            return;
        }

        if (Count < _items.Length)
            return;

        // When the array already has the maximum length, the allocation throws
        var newCapacity = (int)Math.Min((uint)Count * 2, (uint)Array.MaxLength);
        var newItems = new T[Math.Max(newCapacity, Count + 1)];
        CopyTo(newItems, 0);
        _items = newItems;
        _startIndex = 0;
    }

    public struct Enumerator : IEnumerator<T>, IEnumerator
    {
        private readonly DoubleEndedQueue<T> _queue;
        private int _index;
        private readonly int _version;

        internal Enumerator(DoubleEndedQueue<T> queue)
        {
            _queue = queue;
            _index = 0;
            _version = queue._version;
            Current = default!;
        }

        public readonly void Dispose()
        {
        }

        public bool MoveNext()
        {
            var localQueue = _queue;
            if (_version == localQueue._version && ((uint)_index < (uint)localQueue.Count))
            {
                Debug.Assert(localQueue._items is not null);
                Current = localQueue._items[localQueue.GetIndex(_index)];
                _index++;
                return true;
            }

            return MoveNextRare();
        }

        private bool MoveNextRare()
        {
            if (_version != _queue._version)
                ThrowHelper.ThrowInvalidOperationException_InvalidOperation_EnumFailedVersion();

            _index = _queue.Count + 1;
            Current = default!;
            return false;
        }

        public T Current { readonly get => field; private set; }

        readonly object? IEnumerator.Current
        {
            get
            {
                if (_index is 0 || _index == _queue.Count + 1)
                    ThrowHelper.ThrowInvalidOperationException_InvalidOperation_EnumOpCantHappen();

                return Current;
            }
        }

        void IEnumerator.Reset()
        {
            if (_version != _queue._version)
            {
                ThrowHelper.ThrowInvalidOperationException_InvalidOperation_EnumFailedVersion();
            }

            _index = 0;
            Current = default!;
        }
    }
}
