using System.Runtime.InteropServices;

namespace Meziantou.Framework.Toml.Nodes;

// The elements of an array, whose parent is the array. It is a mutable struct stored in a field of the array, which saves an object
// per array: do not copy it.
// The elements of a parsed document are in an array of the exact length, as most of them are only read. The list, which the
// enumerator of the public API needs, is created when they are enumerated or changed.
[StructLayout(LayoutKind.Auto)]
internal struct TomlNodeCollection<T>
    where T : TomlNode
{
    // The elements are in the list when the array is null. Several threads can read the elements at the same time, so the list is
    // published before the array is removed.
    private T[]? _array;
    private List<T>? _list;

    public TomlNodeCollection(int capacity)
    {
        if (capacity == 0)
        {
            _array = [];
        }
        else
        {
            _list = new List<T>(capacity);
        }
    }

    // The parent of the items is the owner of the collection
    public TomlNodeCollection(T[] items)
    {
        _array = items;
    }

    // The items are new: they have no parent yet
    public TomlNodeCollection(TomlNode owner, T[] items)
    {
        foreach (var item in items)
        {
            item.SetParentUnchecked(owner);
        }

        _array = items;
    }

    private ReadOnlySpan<T> Items => Volatile.Read(ref _array) is { } array ? array : CollectionsMarshal.AsSpan(_list);

    public int Count => Volatile.Read(ref _array) is { } array ? array.Length : _list!.Count;

    private List<T> GetList()
    {
        var array = Volatile.Read(ref _array);
        if (array is null)
        {
            return _list!;
        }

        var list = new List<T>(array.Length);
        list.AddRange(array);
        list = Interlocked.CompareExchange(ref _list, list, null) ?? list;
        Volatile.Write(ref _array, null);
        return list;
    }

    public T Get(int index)
    {
        // The list throws the exception of an invalid index
        var items = Items;
        return (uint)index < (uint)items.Length ? items[index] : GetList()[index];
    }

    public void Set(TomlNode owner, int index, T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var existing = Get(index);
        if (ReferenceEquals(existing, value))
        {
            return;
        }

        value.AttachTo(owner);
        existing.Detach();
        GetList()[index] = value;
    }

    // For an array of the pool of the serializer: the items are reset by the pool too. A large list is not kept by the pool.
    public void ClearForReuse()
    {
        var list = GetList();
        list.Clear();
        if (list.Capacity > 64)
        {
            list.Capacity = 0;
        }
    }

    public void Add(TomlNode owner, T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.AttachTo(owner);
        GetList().Add(item);
    }

    public void Insert(TomlNode owner, int index, T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)Count, nameof(index));
        item.AttachTo(owner);
        GetList().Insert(index, item);
    }

    public void Clear()
    {
        foreach (var item in Items)
        {
            item.Detach();
        }

        GetList().Clear();
    }

    public int IndexOf(T item)
    {
        var items = Items;
        for (var i = 0; i < items.Length; i++)
        {
            if (ReferenceEquals(items[i], item))
            {
                return i;
            }
        }

        return -1;
    }

    public void CopyTo(T[] array, int arrayIndex) => GetList().CopyTo(array, arrayIndex);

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
        Get(index).Detach();
        GetList().RemoveAt(index);
    }

    public List<T>.Enumerator GetEnumerator() => GetList().GetEnumerator();
}
