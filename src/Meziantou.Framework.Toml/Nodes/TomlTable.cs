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
    private const int MapCreationThreshold = 8;

    // The serializer searches up to this number of keys without creating the dictionary
    private const int WriterLinearSearchThreshold = 16;

    // The entries in order, without a List: a table is one object less. _version changes when keys are added or removed, like
    // the version of a List, so that an enumerator detects it.
    private Entry[] _entries;
    private int _count;
    private int _version;

    // The index of each key. Removing a key would change the index of all the keys after it, so once a key is removed, the map
    // contains the identifiers of the entries instead: _ids[i] is the identifier of _entries[i], in increasing order.
    private Dictionary<string, int>? _map;
    private int[]? _ids;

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
        _entries = [];
    }

    internal TomlTable(bool inline, int capacity)
    {
        IsInline = inline;
        _entries = capacity == 0 ? [] : new Entry[capacity];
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
    /// <exception cref="TomlException">The document is not valid TOML, or is longer than <see cref="TomlDocumentOptions.MaxInputLength"/>.</exception>
    public static TomlTable Parse(string toml, TomlDocumentOptions options = default)
    {
        using var document = TomlDocument.Parse(toml, options);
        return (TomlTable)Create(document.RootElement);
    }

    /// <summary>Parses a UTF-8 TOML document.</summary>
    /// <exception cref="TomlException">The document is not valid TOML, or is longer than <see cref="TomlDocumentOptions.MaxInputLength"/>.</exception>
    public static TomlTable Parse(ReadOnlyMemory<byte> utf8Toml, TomlDocumentOptions options = default)
    {
        using var document = TomlDocument.Parse(utf8Toml, options);
        return (TomlTable)Create(document.RootElement);
    }

    /// <summary>Parses a UTF-8 TOML document read from a stream.</summary>
    /// <exception cref="TomlException">The document is not valid TOML, or is longer than <see cref="TomlDocumentOptions.MaxInputLength"/>.</exception>
    public static TomlTable Parse(Stream utf8Toml, TomlDocumentOptions options = default)
    {
        using var document = TomlDocument.Parse(utf8Toml, options);
        return (TomlTable)Create(document.RootElement);
    }

    private protected override bool HasChildren => Count > 0;

    /// <inheritdoc />
    public override TomlValueKind GetValueKind() => TomlValueKind.Table;

    /// <summary>Gets the number of keys.</summary>
    public int Count => _count;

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
                ref var entry = ref _entries[index];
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
            var keys = new List<string>(_count);
            foreach (var entry in _entries.AsSpan(0, _count))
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
            var values = new List<TomlNode>(_count);
            foreach (var entry in _entries.AsSpan(0, _count))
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
        if (_count == 1)
        {
            return;
        }

        var entry = _entries[_count - 1];
        Array.Copy(_entries, 0, _entries, 1, _count - 1);
        _entries[0] = entry;
        _version++;
        RebuildMap();
    }

    void ICollection<KeyValuePair<string, TomlNode>>.Add(KeyValuePair<string, TomlNode> item) => Add(item.Key, item.Value);

    /// <summary>Removes all the keys.</summary>
    public void Clear()
    {
        foreach (var entry in _entries.AsSpan(0, _count))
        {
            entry.Value.Detach();
        }

        Array.Clear(_entries, 0, _count);
        _count = 0;
        _version++;
        ClearMap();
    }

    /// <summary>Gets a value indicating whether the table has a key.</summary>
    public bool ContainsKey(string key) => IndexOfKey(key) >= 0;

    bool ICollection<KeyValuePair<string, TomlNode>>.Contains(KeyValuePair<string, TomlNode> item)
    {
        var index = IndexOfKey(item.Key);
        return index >= 0 && Equals(_entries[index].Value, item.Value);
    }

    void ICollection<KeyValuePair<string, TomlNode>>.CopyTo(KeyValuePair<string, TomlNode>[] array, int arrayIndex)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
        if (array.Length - arrayIndex < _count)
        {
            throw new ArgumentException("The destination array is not long enough to copy all the items in the table.", nameof(array));
        }

        for (var i = 0; i < _count; i++)
        {
            array[arrayIndex + i] = new KeyValuePair<string, TomlNode>(_entries[i].Key, _entries[i].Value);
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

        RemoveFromMap(index);
        _entries[index].Value.Detach();
        _count--;
        Array.Copy(_entries, index + 1, _entries, index, _count - index);
        _entries[_count] = default;
        _version++;
        return true;
    }

    bool ICollection<KeyValuePair<string, TomlNode>>.Remove(KeyValuePair<string, TomlNode> item)
    {
        var index = IndexOfKey(item.Key);
        return index >= 0 && Equals(_entries[index].Value, item.Value) && Remove(item.Key);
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

        value = _entries[index].Value;
        return true;
    }

    /// <summary>Gets an enumerator of the keys and values, in order.</summary>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<string, TomlNode>> IEnumerable<KeyValuePair<string, TomlNode>>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal string GetKeyOf(TomlNode node)
    {
        foreach (var entry in _entries.AsSpan(0, _count))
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
        var clone = new TomlTable(IsInline, _count) { PropertiesMetadata = PropertiesMetadata?.Clone() };
        foreach (var entry in _entries.AsSpan(0, _count))
        {
            clone.AddUnchecked(entry.Key, entry.Value.DeepClone());
        }

        return clone;
    }

    private protected override bool DeepEqualsCore(TomlNode other)
    {
        if (other is not TomlTable table || table.Count != Count)
        {
            return false;
        }

        foreach (var entry in _entries.AsSpan(0, _count))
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

    internal TomlNode GetValueAt(int index) => _entries[index].Value;

    // Clears the table for the pool of the serializer, which uses it for another table
    internal void ResetForReuse()
    {
        // A large array is not kept by the pool
        if (_entries.Length > 64)
        {
            _entries = [];
        }
        else
        {
            Array.Clear(_entries, 0, _count);
        }

        _count = 0;
        _version++;
        ClearMap();
        IsInline = false;
        PropertiesMetadata = null;
        ClearParent();
    }

    // Prepares a table of the pool for its new keys
    internal void PrepareForReuse(bool inline, int capacity)
    {
        IsInline = inline;
        if (_entries.Length < capacity)
        {
            _entries = new Entry[capacity];
        }
    }

    // Adds a key that the table does not have, with a value without a parent that does not contain the table, such as a value
    // read from a document. The dictionary of the keys is created when a key is looked up.
    internal void AddUnchecked(string key, TomlNode value)
    {
        value.SetParentUnchecked(this);
        AddEntry(key, value);
    }

    // The dictionary of the keys is created by the next lookup
    private void AddEntry(string key, TomlNode value)
    {
        AppendEntry(new Entry(key, value));
        if (_map is not null)
        {
            AddLastEntryToMap(key);
        }
    }

    // For the serializer, which looks up each key it writes once to detect duplicates: a table of a few keys is searched
    // without creating the dictionary of its keys, which a lookup creates above MapCreationThreshold keys
    internal bool TryGetValueWithoutMap(string key, [MaybeNullWhen(false)] out TomlNode value)
    {
        if (_map is null && _count <= WriterLinearSearchThreshold)
        {
            foreach (var entry in _entries.AsSpan(0, _count))
            {
                if (string.Equals(entry.Key, key, StringComparison.Ordinal))
                {
                    value = entry.Value;
                    return true;
                }
            }

            value = null;
            return false;
        }

        return TryGetValue(key, out value);
    }

    // Adds a key that TryGetValueWithoutMap did not find
    internal void AddNew(string key, TomlNode value)
    {
        value.AttachTo(this);
        AddEntry(key, value);
    }

    private void AppendEntry(Entry entry)
    {
        if (_count == _entries.Length)
        {
            // The growth of a List
            Array.Resize(ref _entries, _entries.Length == 0 ? 4 : (int)Math.Min(Array.MaxLength, 2L * _entries.Length));
        }

        _entries[_count++] = entry;
        _version++;
    }

    private void ClearMap()
    {
        _map = null;
        _ids = null;
    }

    private void AddLastEntryToMap(string key)
    {
        var index = _count - 1;
        if (_ids is null)
        {
            _map!.Add(key, index);
            return;
        }

        var id = index == 0 ? 0 : _ids[index - 1] + 1;
        if (id == int.MaxValue)
        {
            // Keys were added and removed so many times that there are no identifiers left
            RebuildMap();
            return;
        }

        if (index == _ids.Length)
        {
            Array.Resize(ref _ids, _entries.Length);
        }

        _ids[index] = id;
        _map!.Add(key, id);
    }

    // To call before the entry is removed
    private void RemoveFromMap(int index)
    {
        if (_map is null)
        {
            return;
        }

        var lastIndex = _count - 1;
        if (lastIndex <= MapCreationThreshold)
        {
            ClearMap();
            return;
        }

        _map.Remove(_entries[index].Key);
        if (index == lastIndex)
        {
            return;
        }

        if (_ids is null)
        {
            _ids = new int[_entries.Length];
            for (var i = 0; i < _count; i++)
            {
                _ids[i] = i;
            }
        }

        Array.Copy(_ids, index + 1, _ids, index, lastIndex - index);
    }

    private void RebuildMap()
    {
        ClearMap();
        if (_count <= MapCreationThreshold)
        {
            return;
        }

        var map = new Dictionary<string, int>(_count, StringComparer.Ordinal);
        for (var i = 0; i < _count; i++)
        {
            map.Add(_entries[i].Key, i);
        }

        _map = map;
    }

    // A null key is rejected up front, like Dictionary does
    private int IndexOfKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_map is null && _count > MapCreationThreshold)
        {
            RebuildMap();
        }

        if (_map is not null)
        {
            if (!_map.TryGetValue(key, out var index))
            {
                return -1;
            }

            return _ids is null ? index : _ids.AsSpan(0, _count).BinarySearch(index);
        }

        for (var i = 0; i < _count; i++)
        {
            if (string.Equals(_entries[i].Key, key, StringComparison.Ordinal))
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
        private readonly TomlTable _table;
        private readonly int _version;
        private int _index;
        private Entry _current;

        internal Enumerator(TomlTable table)
        {
            _table = table;
            _version = table._version;
            _index = 0;
            _current = default;
        }

        /// <inheritdoc />
        public readonly KeyValuePair<string, TomlNode> Current => new(_current.Key, _current.Value);

        readonly object IEnumerator.Current => Current;

        /// <inheritdoc />
        /// <exception cref="InvalidOperationException">A key was added or removed after the enumerator was created.</exception>
        public bool MoveNext()
        {
            var table = _table;
            if (_version != table._version)
            {
                // The message of List<T>
                throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
            }

            if ((uint)_index < (uint)table._count)
            {
                _current = table._entries[_index];
                _index++;
                return true;
            }

            _index = table._count + 1;
            _current = default;
            return false;
        }

        /// <inheritdoc />
        public readonly void Reset() => throw new NotSupportedException();

        /// <inheritdoc />
        public readonly void Dispose()
        {
        }
    }
}
