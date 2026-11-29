using System.Collections;

namespace Meziantou.Framework.Toml.Nodes;

/// <summary>
/// A mutable TOML array, written as <c>[1, 2]</c>. An array of tables written with <c>[[header]]</c> is a <see cref="TomlTableArray"/>.
/// </summary>
public sealed class TomlArray : TomlNode, IList<TomlNode>
{
    private readonly TomlNodeCollection<TomlNode> _items;

    /// <summary>Initializes a new empty array.</summary>
    public TomlArray()
        : this(capacity: 0)
    {
    }

    internal TomlArray(int capacity)
    {
        _items = new TomlNodeCollection<TomlNode>(this, capacity);
    }

    /// <summary>Initializes a new array with elements.</summary>
    /// <param name="items">The elements.</param>
    public TomlArray(params ReadOnlySpan<TomlNode> items)
        : this(items.Length)
    {
        foreach (var item in items)
        {
            Add(item);
        }
    }

    private protected override bool HasChildren => Count > 0;

    /// <inheritdoc />
    public override TomlValueKind GetValueKind() => TomlValueKind.Array;

    /// <summary>Gets the number of elements.</summary>
    public int Count => _items.Count;

    bool ICollection<TomlNode>.IsReadOnly => false;

    /// <summary>Gets or sets the element at an index.</summary>
    public new TomlNode this[int index]
    {
        get => _items[index];
        set => _items[index] = value;
    }

    /// <summary>Adds an element.</summary>
    public void Add(TomlNode item) => _items.Add(item);

    internal void AddUnchecked(TomlNode item) => _items.AddUnchecked(item);

    // Clears the array for the pool of the serializer
    internal void ResetForReuse()
    {
        _items.ClearForReuse();
        ClearParent();
    }

    /// <summary>Inserts an element.</summary>
    public void Insert(int index, TomlNode item) => _items.Insert(index, item);

    /// <summary>Removes all the elements.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Gets a value indicating whether the array contains a node.</summary>
    public bool Contains(TomlNode item) => _items.Contains(item);

    /// <summary>Gets the index of a node in the array, or -1.</summary>
    public int IndexOf(TomlNode item) => _items.IndexOf(item);

    /// <inheritdoc />
    public void CopyTo(TomlNode[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <summary>Removes a node.</summary>
    public bool Remove(TomlNode item) => _items.Remove(item);

    /// <summary>Removes the element at an index.</summary>
    public void RemoveAt(int index) => _items.RemoveAt(index);

    /// <summary>Gets an enumerator of the elements.</summary>
    public List<TomlNode>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<TomlNode> IEnumerable<TomlNode>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public override TomlNode DeepClone()
    {
        var clone = new TomlArray(Count);
        foreach (var item in _items)
        {
            clone.Add(item.DeepClone());
        }

        return clone;
    }

    private protected override bool DeepEqualsCore(TomlNode other)
    {
        if (other is not TomlArray array || array.Count != Count)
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
