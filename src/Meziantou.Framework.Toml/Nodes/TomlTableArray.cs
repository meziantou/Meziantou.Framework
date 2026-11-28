using System.Collections;

namespace Meziantou.Framework.Toml.Nodes;

/// <summary>
/// A mutable TOML array of tables, written with <c>[[header]]</c> headers.
/// </summary>
public sealed class TomlTableArray : TomlNode, IList<TomlTable>
{
    private readonly TomlNodeCollection<TomlTable> _items;

    /// <summary>Initializes a new empty array of tables.</summary>
    public TomlTableArray()
    {
        _items = new TomlNodeCollection<TomlTable>(this, 0);
    }

    internal TomlTableArray(int capacity)
    {
        _items = new TomlNodeCollection<TomlTable>(this, capacity);
    }

    private protected override bool HasChildren => Count > 0;

    /// <inheritdoc />
    public override TomlValueKind GetValueKind() => TomlValueKind.Array;

    /// <summary>Gets the number of tables.</summary>
    public int Count => _items.Count;

    bool ICollection<TomlTable>.IsReadOnly => false;

    /// <summary>Gets or sets the table at an index.</summary>
    public new TomlTable this[int index]
    {
        get => _items[index];
        set => _items[index] = value;
    }

    /// <summary>Adds a table.</summary>
    public void Add(TomlTable item) => _items.Add(item);

    internal void AddUnchecked(TomlTable item) => _items.AddUnchecked(item);

    // Clears the array for the pool of the serializer
    internal void ResetForReuse()
    {
        _items.ClearForReuse();
        ClearParent();
    }

    /// <summary>Inserts a table.</summary>
    public void Insert(int index, TomlTable item) => _items.Insert(index, item);

    /// <summary>Removes all the tables.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Gets a value indicating whether the array contains a table.</summary>
    public bool Contains(TomlTable item) => _items.Contains(item);

    /// <summary>Gets the index of a table in the array, or -1.</summary>
    public int IndexOf(TomlTable item) => _items.IndexOf(item);

    /// <inheritdoc />
    public void CopyTo(TomlTable[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <summary>Removes a table.</summary>
    public bool Remove(TomlTable item) => _items.Remove(item);

    /// <summary>Removes the table at an index.</summary>
    public void RemoveAt(int index) => _items.RemoveAt(index);

    /// <summary>Gets an enumerator of the tables.</summary>
    public List<TomlTable>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<TomlTable> IEnumerable<TomlTable>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public override TomlNode DeepClone()
    {
        var clone = new TomlTableArray();
        foreach (var item in _items)
        {
            clone.Add((TomlTable)item.DeepClone());
        }

        return clone;
    }

    private protected override bool DeepEqualsCore(TomlNode other)
    {
        if (other is not TomlTableArray array || array.Count != Count)
        {
            return false;
        }

        for (var i = 0; i < Count; i++)
        {
            if (!DeepEquals(_items[i], array[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public override void WriteTo(Utf8TomlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        TomlNodeWriter.Write(writer, this);
    }
}
