using System.Collections;

namespace Meziantou.Framework.Toml.Nodes;

// The list of the elements of an array, which sets their parent. It is a struct stored in the array, which saves an object
// per array: its two references never change, so a copy uses the same list.
internal readonly struct TomlNodeCollection<T> : IList<T>
    where T : TomlNode
{
    private readonly TomlNode _owner;
    private readonly List<T> _items;

    public TomlNodeCollection(TomlNode owner, int capacity)
    {
        _owner = owner;
        _items = new List<T>(capacity);
    }

    public int Count => _items.Count;

    public bool IsReadOnly => false;

    public T this[int index]
    {
        get => _items[index];
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var existing = _items[index];
            if (ReferenceEquals(existing, value))
            {
                return;
            }

            value.AttachTo(_owner);
            existing.Detach();
            _items[index] = value;
        }
    }

    // For an array of the pool of the serializer: the items are reset by the pool too. A large list is not kept by the pool.
    public void ClearForReuse()
    {
        _items.Clear();
        if (_items.Capacity > 64)
        {
            _items.Capacity = 0;
        }
    }

    public void AddUnchecked(T item)
    {
        item.SetParentUnchecked(_owner);
        _items.Add(item);
    }

    public void Add(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.AttachTo(_owner);
        _items.Add(item);
    }

    public void Insert(int index, T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)_items.Count, nameof(index));
        item.AttachTo(_owner);
        _items.Insert(index, item);
    }

    public void Clear()
    {
        foreach (var item in _items)
        {
            item.Detach();
        }

        _items.Clear();
    }

    public bool Contains(T item) => IndexOf(item) >= 0;

    public int IndexOf(T item)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (ReferenceEquals(_items[i], item))
            {
                return i;
            }
        }

        return -1;
    }

    public void CopyTo(T[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    public bool Remove(T item)
    {
        var index = IndexOf(item);
        if (index < 0)
        {
            return false;
        }

        RemoveAt(index);
        return true;
    }

    public void RemoveAt(int index)
    {
        _items[index].Detach();
        _items.RemoveAt(index);
    }

    public List<T>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
