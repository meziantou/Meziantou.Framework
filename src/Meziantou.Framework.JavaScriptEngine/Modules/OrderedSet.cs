using System.Collections;

namespace Meziantou.Framework.JavaScriptEngine.Modules;

/// <summary>
/// A set that keeps the order of the insertions: the unique lists of the specification (<c>ListAppendUnique</c>). It is
/// searched linearly while it is small, and indexed when it has many items.
/// </summary>
internal class OrderedSet<T> : IReadOnlyList<T>
    where T : class
{
    private const int IndexThreshold = 8;

    private readonly List<T> _items = [];
    private HashSet<T>? _index;

    public int Count => _items.Count;

    public T this[int index] => _items[index];

    public bool Contains(T item) => _index is null ? _items.Contains(item) : _index.Contains(item);

    /// <summary>Adds an item at the end; false when it is already in the set.</summary>
    public bool Add(T item)
    {
        if (_index is null)
        {
            if (_items.Contains(item))
                return false;
        }
        else if (!_index.Add(item))
        {
            return false;
        }

        _items.Add(item);
        if (_index is null && _items.Count > IndexThreshold)
        {
            _index = [.. _items];
        }

        return true;
    }

    public List<T>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}
