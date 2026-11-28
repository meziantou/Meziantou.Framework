using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The items of an array of a layout, added one by one: the array is allocated with the expected number of items, and
/// <see cref="ToArray"/> gives it as it is when the number is right (a list would copy it).
/// </summary>
internal sealed class LayoutArrayBuilder<T>
{
    private T[] _items;
    private int _count;

    public LayoutArrayBuilder(int capacity)
    {
        _items = capacity == 0 ? [] : new T[capacity];
    }

    public int Count => _count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T item)
    {
        var items = _items;
        var count = _count;
        if ((uint)count < (uint)items.Length)
        {
            items[count] = item;
            _count = count + 1;
        }
        else
        {
            AddWithResize(item);
        }
    }

    /// <summary>Gets the items: the array itself when it is full, which the builder must not change afterward.</summary>
    public T[] ToArray() => _count == _items.Length ? _items : _items.AsSpan(0, _count).ToArray();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddWithResize(T item)
    {
        Array.Resize(ref _items, Math.Max(4, _items.Length * 2));
        _items[_count++] = item;
    }
}
