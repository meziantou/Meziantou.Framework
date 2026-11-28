using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Nodes;

/// <summary>
/// A mutable TOML table: the root table of a document, a table defined by a header, or an inline table. The keys keep the
/// order they are added in.
/// </summary>
public sealed class TomlTable : TomlNode, IDictionary<string, TomlNode>, IReadOnlyDictionary<string, TomlNode>
{
    private const int MapCreationThreshold = 16;

    private readonly List<Entry> _order;
    private Dictionary<string, int>? _map;

    /// <summary>Initializes a new empty table.</summary>
    public TomlTable()
        : this(inline: false)
    {
    }

    /// <summary>Initializes a new empty table.</summary>
    /// <param name="inline"><see langword="true"/> to write the table as an inline table, such as <c>{ a = 1 }</c>.</param>
    public TomlTable(bool inline)
    {
        IsInline = inline;
        _order = [];
    }

    internal TomlTable(bool inline, int capacity)
    {
        IsInline = inline;
        _order = new List<Entry>(capacity);
    }

    /// <summary>Initializes a new table with keys and values.</summary>
    /// <param name="properties">The keys and values.</param>
    public TomlTable(IEnumerable<KeyValuePair<string, TomlNode>> properties)
        : this(inline: false)
    {
        ArgumentNullException.ThrowIfNull(properties);
        foreach (var property in properties)
        {
            Add(property.Key, property.Value);
        }
    }

    /// <summary>Gets or sets a value indicating whether the table is written as an inline table, such as <c>{ a = 1 }</c>.</summary>
    public bool IsInline { get; set; }

    internal TomlPropertiesMetadata? PropertiesMetadata { get; set; }

    /// <summary>Parses a TOML document.</summary>
    /// <exception cref="TomlException">The document is not valid TOML.</exception>
    public static TomlTable Parse(string toml, TomlDocumentOptions options = default)
    {
        using var document = TomlDocument.Parse(toml, options);
        return (TomlTable)Create(document.RootElement);
    }

    /// <summary>Parses a UTF-8 TOML document.</summary>
    /// <exception cref="TomlException">The document is not valid TOML.</exception>
    public static TomlTable Parse(ReadOnlyMemory<byte> utf8Toml, TomlDocumentOptions options = default)
    {
        using var document = TomlDocument.Parse(utf8Toml, options);
        return (TomlTable)Create(document.RootElement);
    }

    /// <summary>Parses a UTF-8 TOML document read from a stream.</summary>
    /// <exception cref="TomlException">The document is not valid TOML.</exception>
    public static TomlTable Parse(Stream utf8Toml, TomlDocumentOptions options = default)
    {
        using var document = TomlDocument.Parse(utf8Toml, options);
        return (TomlTable)Create(document.RootElement);
    }

    private protected override bool HasChildren => Count > 0;

    /// <inheritdoc />
    public override TomlValueKind GetValueKind() => TomlValueKind.Table;

    /// <summary>Gets the number of keys.</summary>
    public int Count => _order.Count;

    bool ICollection<KeyValuePair<string, TomlNode>>.IsReadOnly => false;

    /// <summary>Gets or sets the value of a key. The getter returns <see langword="null"/> when the table has no such key.</summary>
    /// <exception cref="ArgumentNullException">The key or the value is <see langword="null"/>.</exception>
    public new TomlNode? this[string key]
    {
        get => TryGetValue(key, out var value) ? value : null;
        set
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            var index = IndexOfKey(key);
            if (index >= 0)
            {
                ref var entry = ref CollectionsMarshal.AsSpan(_order)[index];
                if (ReferenceEquals(entry.Value, value))
                {
                    return;
                }

                value.AttachTo(this);
                entry.Value.Detach();
                entry.Value = value;
                return;
            }

            value.AttachTo(this);
            AddEntry(key, value);
        }
    }

    TomlNode IDictionary<string, TomlNode>.this[string key]
    {
        get => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"The key '{key}' was not found.");
        set => this[key] = value;
    }

    TomlNode IReadOnlyDictionary<string, TomlNode>.this[string key] => ((IDictionary<string, TomlNode>)this)[key];

    /// <summary>Gets the keys, in order.</summary>
    public ICollection<string> Keys
    {
        get
        {
            var keys = new List<string>(_order.Count);
            foreach (var entry in _order)
            {
                keys.Add(entry.Key);
            }

            return keys.AsReadOnly();
        }
    }

    /// <summary>Gets the values, in the order of their keys.</summary>
    public ICollection<TomlNode> Values
    {
        get
        {
            var values = new List<TomlNode>(_order.Count);
            foreach (var entry in _order)
            {
                values.Add(entry.Value);
            }

            return values.AsReadOnly();
        }
    }

    IEnumerable<string> IReadOnlyDictionary<string, TomlNode>.Keys => Keys;

    IEnumerable<TomlNode> IReadOnlyDictionary<string, TomlNode>.Values => Values;

    /// <summary>Adds a key and its value.</summary>
    /// <exception cref="ArgumentException">The table already has the key.</exception>
    public void Add(string key, TomlNode value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        if (IndexOfKey(key) >= 0)
        {
            throw new ArgumentException($"The key '{key}' is already defined.", nameof(key));
        }

        value.AttachTo(this);
        AddEntry(key, value);
    }

    // Adds a key before the other keys, such as the discriminator of a polymorphic value
    internal void AddFirst(string key, TomlNode value)
    {
        Add(key, value);
        if (_order.Count == 1)
        {
            return;
        }

        var entry = _order[^1];
        _order.RemoveAt(_order.Count - 1);
        _order.Insert(0, entry);
        RebuildMap();
    }

    void ICollection<KeyValuePair<string, TomlNode>>.Add(KeyValuePair<string, TomlNode> item) => Add(item.Key, item.Value);

    /// <summary>Removes all the keys.</summary>
    public void Clear()
    {
        foreach (var entry in _order)
        {
            entry.Value.Detach();
        }

        _order.Clear();
        _map = null;
    }

    /// <summary>Gets a value indicating whether the table has a key.</summary>
    public bool ContainsKey(string key) => IndexOfKey(key) >= 0;

    bool ICollection<KeyValuePair<string, TomlNode>>.Contains(KeyValuePair<string, TomlNode> item)
    {
        var index = IndexOfKey(item.Key);
        return index >= 0 && Equals(_order[index].Value, item.Value);
    }

    void ICollection<KeyValuePair<string, TomlNode>>.CopyTo(KeyValuePair<string, TomlNode>[] array, int arrayIndex)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
        if (array.Length - arrayIndex < _order.Count)
        {
            throw new ArgumentException("The destination array is not long enough to copy all the items in the table.", nameof(array));
        }

        for (var i = 0; i < _order.Count; i++)
        {
            array[arrayIndex + i] = new KeyValuePair<string, TomlNode>(_order[i].Key, _order[i].Value);
        }
    }

    /// <summary>Removes a key.</summary>
    /// <returns><see langword="true"/> when the key was removed.</returns>
    public bool Remove(string key)
    {
        var index = IndexOfKey(key);
        if (index < 0)
        {
            return false;
        }

        _order[index].Value.Detach();
        _order.RemoveAt(index);
        if (_map is not null)
        {
            RebuildMap();
        }

        return true;
    }

    bool ICollection<KeyValuePair<string, TomlNode>>.Remove(KeyValuePair<string, TomlNode> item)
    {
        var index = IndexOfKey(item.Key);
        return index >= 0 && Equals(_order[index].Value, item.Value) && Remove(item.Key);
    }

    /// <summary>Gets the value of a key.</summary>
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out TomlNode value)
    {
        var index = IndexOfKey(key);
        if (index < 0)
        {
            value = null;
            return false;
        }

        value = _order[index].Value;
        return true;
    }

    /// <summary>Gets an enumerator of the keys and values, in order.</summary>
    public Enumerator GetEnumerator() => new(_order);

    IEnumerator<KeyValuePair<string, TomlNode>> IEnumerable<KeyValuePair<string, TomlNode>>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal string GetKeyOf(TomlNode node)
    {
        foreach (var entry in _order)
        {
            if (ReferenceEquals(entry.Value, node))
            {
                return entry.Key;
            }
        }

        throw new InvalidOperationException("The node is not a value of the table.");
    }

    /// <inheritdoc />
    public override TomlNode DeepClone()
    {
        var clone = new TomlTable(IsInline) { PropertiesMetadata = PropertiesMetadata?.Clone() };
        foreach (var entry in _order)
        {
            clone.Add(entry.Key, entry.Value.DeepClone());
        }

        return clone;
    }

    private protected override bool DeepEqualsCore(TomlNode other)
    {
        if (other is not TomlTable table || table.Count != Count)
        {
            return false;
        }

        foreach (var entry in _order)
        {
            if (!table.TryGetValue(entry.Key, out var otherValue) || !DeepEquals(entry.Value, otherValue))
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

    // Adds a key that the table does not have, with a value without a parent that does not contain the table, such as a value
    // read from a document. The dictionary of the keys is created when a key is looked up.
    internal void AddUnchecked(string key, TomlNode value)
    {
        value.SetParentUnchecked(this);
        _order.Add(new Entry(key, value));
        _map?.Add(key, _order.Count - 1);
    }

    private void AddEntry(string key, TomlNode value)
    {
        _order.Add(new Entry(key, value));
        if (_map is not null)
        {
            _map.Add(key, _order.Count - 1);
        }
        else if (_order.Count > MapCreationThreshold)
        {
            RebuildMap();
        }
    }

    private void RebuildMap()
    {
        if (_order.Count <= MapCreationThreshold)
        {
            _map = null;
            return;
        }

        var map = new Dictionary<string, int>(_order.Count, StringComparer.Ordinal);
        for (var i = 0; i < _order.Count; i++)
        {
            map.Add(_order[i].Key, i);
        }

        _map = map;
    }

    // A null key is rejected up front, like Dictionary does
    private int IndexOfKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_map is null && _order.Count > MapCreationThreshold)
        {
            RebuildMap();
        }

        if (_map is not null)
        {
            return _map.TryGetValue(key, out var index) ? index : -1;
        }

        for (var i = 0; i < _order.Count; i++)
        {
            if (string.Equals(_order[i].Key, key, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    [StructLayout(LayoutKind.Auto)]
    internal struct Entry(string key, TomlNode value)
    {
        public string Key { get; } = key;

        public TomlNode Value { get; set; } = value;
    }

    /// <summary>Enumerates the keys and values of a table.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct Enumerator : IEnumerator<KeyValuePair<string, TomlNode>>
    {
        private List<Entry>.Enumerator _enumerator;

        internal Enumerator(List<Entry> order)
        {
            _enumerator = order.GetEnumerator();
        }

        /// <inheritdoc />
        public KeyValuePair<string, TomlNode> Current
        {
            get
            {
                var current = _enumerator.Current;
                return new KeyValuePair<string, TomlNode>(current.Key, current.Value);
            }
        }

        object IEnumerator.Current => Current;

        /// <inheritdoc />
        public bool MoveNext() => _enumerator.MoveNext();

        /// <inheritdoc />
        public readonly void Reset() => throw new NotSupportedException();

        /// <inheritdoc />
        public void Dispose() => _enumerator.Dispose();
    }
}
