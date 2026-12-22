using System.Collections;

namespace Meziantou.Framework.Compression.Internals;

/// <summary>
/// The entries of an archive, in order. The removed entries are taken out of the list together, when the list is read
/// after the removals, so that removing many entries does not move the others each time.
/// </summary>
internal sealed class ArchiveEntryList<T> : IReadOnlyList<T>
    where T : ArchiveEntry
{
    private readonly List<T> _items = [];
    private HashSet<T>? _removed;

    public int Count => Items.Count;

    public int Capacity
    {
        get => _items.Capacity;
        set => _items.Capacity = value;
    }

    public T this[int index] => Items[index];

    private List<T> Items
    {
        get
        {
            if (_removed is { Count: > 0 } removed)
            {
                _items.RemoveAll(removed.Contains);
                removed.Clear();
            }

            return _items;
        }
    }

    public void Add(T item) => _items.Add(item);

    /// <summary>Removes an item of the list, which cannot be added again.</summary>
    public void Remove(T item)
    {
        _removed ??= new HashSet<T>(ReferenceEqualityComparer.Instance);
        _removed.Add(item);
    }

    public List<TOutput> ConvertAll<TOutput>(Converter<T, TOutput> converter) => Items.ConvertAll(converter);

    public List<T>.Enumerator GetEnumerator() => Items.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
