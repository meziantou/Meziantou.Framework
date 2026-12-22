using System.Collections;
using System.Collections.ObjectModel;
using Meziantou.Framework.Yaml.Events;

namespace Meziantou.Framework.Yaml.Nodes;

/// <summary>Represents the Yaml Mapping.</summary>
public class YamlMapping : YamlContainer, IDictionary<YamlNode, YamlNode?>, IList<KeyValuePair<YamlNode, YamlNode?>>
{
    // Most mappings have a few entries, whose keys are found by a search; a larger mapping keeps the positions of its
    // keys, built when a key is looked up
    private const int SearchedKeyCount = 8;

    private MappingStart _mappingStart;

    // The entries in their order: the keys and their values
    private readonly List<YamlNode> _keys;
    private readonly List<YamlNode?> _values;
    private Dictionary<YamlNode, int>? _positions;

    // The positions of the scalar keys by their text, the first one for a text, built like _positions
    private Dictionary<string, int>? _stringPositions;

    // The read-only views of the keys and of the values, created on first use
    private ReadOnlyCollection<YamlNode>? _keysView;
    private ReadOnlyCollection<YamlNode?>? _valuesView;

    // The number of keys that the searches can still compare before the positions are built. Building them for the lookup
    // that follows each change would allocate a dictionary of all the keys for each change: once dropped, they are
    // built again when the searches have compared the keys a few times, which pays for them.
    private int _remainingSearchedKeyCount;

    /// <summary>Initializes a new instance of this type.</summary>
    public YamlMapping()
    {
        _mappingStart = new MappingStart();
        MappingEnd = new MappingEnd();
        _keys = new List<YamlNode>();
        _values = new List<YamlNode?>();
    }

    internal YamlMapping(MappingStart mappingStart, MappingEnd mappingEnd, List<YamlNode> keys, List<YamlNode?> values)
    {
        // A new node is not a change of a model: the setter, which records the changes, is not used
        _keys = keys;
        _values = values;
        _mappingStart = mappingStart;
        MappingEnd = mappingEnd;
    }

    /// <summary>Gets mapping Start.</summary>
    public MappingStart MappingStart
    {
        get => _mappingStart;
        [MemberNotNull(nameof(_mappingStart))]
        set
        {
            OnChanging();
            _mappingStart = value;
        }
    }

    internal MappingEnd MappingEnd { get; }

    /// <summary>Gets the key of the entry at <paramref name="index"/>, without creating the pair of the indexer.</summary>
    internal YamlNode GetKey(int index) => _keys[index];

    /// <summary>Gets the value of the entry at <paramref name="index"/>, without creating the pair of the indexer.</summary>
    internal YamlNode? GetValue(int index) => _values[index];

    /// <summary>Gets anchor.</summary>
    public override string? Anchor
    {
        get { return _mappingStart.Anchor; }
        set
        {
            MappingStart = new MappingStart(value,
                _mappingStart.Tag,
                _mappingStart.IsImplicit,
                _mappingStart.Style,
                _mappingStart.Start,
                _mappingStart.End) { IsTagResolved = _mappingStart.IsTagResolved };
        }
    }

    /// <summary>Gets tag.</summary>
    public override string? Tag
    {
        get { return _mappingStart.Tag; }
        set
        {
            MappingStart = new MappingStart(_mappingStart.Anchor,
                value,
                string.IsNullOrEmpty(value),
                _mappingStart.Style,
                _mappingStart.Start,
                _mappingStart.End);
        }
    }

    /// <summary>Gets style.</summary>
    public override YamlStyle Style
    {
        get { return _mappingStart.Style; }
        set
        {
            MappingStart = new MappingStart(_mappingStart.Anchor,
                _mappingStart.Tag,
                _mappingStart.IsImplicit,
                value,
                _mappingStart.Start,
                _mappingStart.End) { IsTagResolved = _mappingStart.IsTagResolved };
        }
    }

    /// <summary>Gets a value indicating whether is Canonical.</summary>
    public override bool IsCanonical { get { return _mappingStart.IsCanonical; } }

    /// <summary>Gets is Implicit.</summary>
    public override bool IsImplicit
    {
        get { return _mappingStart.IsImplicit; }
        set
        {
            MappingStart = new MappingStart(_mappingStart.Anchor,
                _mappingStart.Tag,
                value,
                _mappingStart.Style,
                _mappingStart.Start,
                _mappingStart.End) { IsTagResolved = _mappingStart.IsTagResolved };
        }
    }

    /// <summary>Loads data.</summary>
    public static YamlMapping Load(EventReader eventReader)
    {
        return Load(eventReader, context: null);
    }

    internal static YamlMapping Load(EventReader eventReader, YamlModelLoadContext? context)
    {
        var mappingStart = eventReader.Expect<MappingStart>();

        // The keys and the values alternate in the list of the children
        var children = RentLoadedChildren();
        var first = children.Count;
        try
        {
            while (!eventReader.Accept<MappingEnd>())
            {
                var key = ReadElement(eventReader, context);
                var value = ReadElement(eventReader, context);

                if (key is null || value is null)
                {
                    throw new YamlException("Unexpected end of mapping while loading YAML model.");
                }

                children.Add(key);
                children.Add(value);
            }

            var mappingEnd = eventReader.Expect<MappingEnd>();

            // Every node read is a new instance, so no key is already in the mapping
            var count = (children.Count - first) / 2;
            var keys = new List<YamlNode>(count);
            var values = new List<YamlNode?>(count);
            for (var i = first; i < children.Count; i += 2)
            {
                keys.Add(children[i]!);
                values.Add(children[i + 1]);
            }

            return new YamlMapping(mappingStart, mappingEnd, keys, values);
        }
        finally
        {
            ReturnLoadedChildren(children, first);
        }
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    /// <summary>Gets enumerator.</summary>
    public IEnumerator<KeyValuePair<YamlNode, YamlNode?>> GetEnumerator()
    {
        return new Enumerator(this);
    }

    // The entries in the order of the keys. Like the enumerator of the keys, it throws when the mapping changes.
    private sealed class Enumerator(YamlMapping mapping) : IEnumerator<KeyValuePair<YamlNode, YamlNode?>>
    {
        private List<YamlNode>.Enumerator _keys = mapping._keys.GetEnumerator();
        private int _index = -1;

        public KeyValuePair<YamlNode, YamlNode?> Current { get; private set; }

        object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            if (!_keys.MoveNext())
                return false;

            _index++;
            Current = new KeyValuePair<YamlNode, YamlNode?>(_keys.Current, mapping._values[_index]);
            return true;
        }

        public void Reset() => throw new NotSupportedException();

        public void Dispose() => _keys.Dispose();
    }

    void ICollection<KeyValuePair<YamlNode, YamlNode?>>.Add(KeyValuePair<YamlNode, YamlNode?> item)
    {
        Add(item.Key, item.Value);
    }

    /// <summary>Removes all elements from the collection.</summary>
    public void Clear()
    {
        OnChanging();
        _keys.Clear();
        _values.Clear();
        ClearPositions();
    }

    bool ICollection<KeyValuePair<YamlNode, YamlNode?>>.Contains(KeyValuePair<YamlNode, YamlNode?> item)
    {
        return IndexOf(item) >= 0;
    }

    void ICollection<KeyValuePair<YamlNode, YamlNode?>>.CopyTo(KeyValuePair<YamlNode, YamlNode?>[] array, int arrayIndex)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
        if (array.Length - arrayIndex < _keys.Count)
        {
            throw new ArgumentException("The destination array is not long enough.", nameof(array));
        }

        // Copy in key order, which is the order the mapping is enumerated and written in.
        for (var i = 0; i < _keys.Count; i++)
        {
            array[arrayIndex + i] = new KeyValuePair<YamlNode, YamlNode?>(_keys[i], _values[i]);
        }
    }

    bool ICollection<KeyValuePair<YamlNode, YamlNode?>>.Remove(KeyValuePair<YamlNode, YamlNode?> item)
    {
        OnChanging();
        var index = IndexOf(item);
        if (index < 0)
            return false;

        RemoveAt(index);
        return true;
    }

    /// <summary>Gets count.</summary>
    public int Count { get { return _keys.Count; } }
    /// <summary>Gets a value indicating whether is Read Only.</summary>
    public bool IsReadOnly { get { return false; } }

    /// <summary>Adds an item.</summary>
    public void Add(YamlNode key, YamlNode? value)
    {
        OnChanging();
        if (IndexOfKey(key) >= 0)
            throw new ArgumentException("An item with the same key has already been added.", nameof(key));

        AddEntry(key, value);
    }

    /// <summary>Determines whether key.</summary>
    public bool ContainsKey(YamlNode key)
    {
        return IndexOfKey(key) >= 0;
    }

    /// <summary>Determines whether key.</summary>
    public bool ContainsKey(string key)
    {
        return IndexOfStringKey(key) >= 0;
    }

    // The position of a key, found like the keys of a dictionary that uses the default comparer of the nodes
    private int IndexOfKey(YamlNode key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_positions is null)
        {
            if (_keys.Count <= SearchedKeyCount || _remainingSearchedKeyCount > 0)
            {
                var comparer = EqualityComparer<YamlNode>.Default;
                for (var i = 0; i < _keys.Count; i++)
                {
                    if (comparer.Equals(_keys[i], key))
                    {
                        OnSearched(i + 1);
                        return i;
                    }
                }

                OnSearched(_keys.Count);
                return -1;
            }

            var positions = new Dictionary<YamlNode, int>(_keys.Count);
            for (var i = 0; i < _keys.Count; i++)
            {
                positions[_keys[i]] = i;
            }

            _positions = positions;
        }

        return _positions.TryGetValue(key, out var index) ? index : -1;
    }

    // The position of the first scalar key whose text is key
    private int IndexOfStringKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_stringPositions is null)
        {
            if (_keys.Count <= SearchedKeyCount || _remainingSearchedKeyCount > 0)
            {
                var position = SearchStringKey(key);
                OnSearched(position < 0 ? _keys.Count : position + 1);
                return position;
            }

            _stringPositions = CreateStringPositions();
            if (_stringPositions is null)
                return SearchStringKey(key);
        }

        return _stringPositions.TryGetValue(key, out var index) ? index : -1;
    }

    private int SearchStringKey(string key)
    {
        for (var i = 0; i < _keys.Count; i++)
        {
            if (_keys[i] is YamlValue value && string.Equals(value.Value, key, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }

    internal bool HasStringIndex => Volatile.Read(ref _stringPositions) is not null;

    // The positions of the texts of the keys are built again after a few lookups
    internal void OnKeyTextChanged()
    {
        if (_stringPositions is not null)
        {
            _stringPositions = null;
            AllowSearches();
        }
    }

    // Building the positions costs as much as a few dozen searches
    private void AllowSearches() => _remainingSearchedKeyCount = (int)Math.Min(32L * _keys.Count, int.MaxValue);

    private void OnSearched(int keyCount)
    {
        if (_remainingSearchedKeyCount > 0)
        {
            _remainingSearchedKeyCount -= keyCount;
        }
    }

    // The keys notify the mapping when their text changes. A key that another mapping already indexes cannot, which only
    // happens when the same instance is a key of two mappings: the keys are then searched, without positions.
    private Dictionary<string, int>? CreateStringPositions()
    {
        var positions = new Dictionary<string, int>(_keys.Count, StringComparer.Ordinal);
        for (var i = 0; i < _keys.Count; i++)
        {
            if (_keys[i] is YamlValue value)
            {
                if (!value.TrySetIndexOwner(this))
                    return null;

                positions.TryAdd(value.Value, i);
            }
        }

        return positions;
    }

    // The positions are built again after a few lookups
    private void ClearPositions()
    {
        if (_positions is not null || _stringPositions is not null)
        {
            _positions = null;
            _stringPositions = null;
            AllowSearches();
        }
    }

    // Appends an entry whose key is not in the mapping
    private void AddEntry(YamlNode key, YamlNode? value)
    {
        _positions?.Add(key, _keys.Count);
        if (_stringPositions is not null && key is YamlValue stringKey)
        {
            if (stringKey.TrySetIndexOwner(this))
            {
                _stringPositions.TryAdd(stringKey.Value, _keys.Count);
            }
            else
            {
                _stringPositions = null;
            }
        }

        _keys.Add(key);
        _values.Add(value);
    }

    /// <summary>Removes an item.</summary>
    public bool Remove(YamlNode key)
    {
        OnChanging();
        var index = IndexOfKey(key);
        if (index >= 0)
        {
            RemoveAt(index);
            return true;
        }

        return false;
    }


    /// <summary>Removes an item.</summary>
    public bool Remove(string key)
    {
        OnChanging();
        var index = IndexOfStringKey(key);
        if (index < 0)
            return false;

        RemoveAt(index);
        return true;
    }

    /// <summary>Tries to get Value.</summary>
    public bool TryGetValue(YamlNode key, [MaybeNullWhen(false)] out YamlNode value)
    {
        var index = IndexOfKey(key);
        if (index < 0)
        {
            value = null;
            return false;
        }

        value = _values[index]!;
        return true;
    }

    /// <summary>Tries to get Value.</summary>
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out YamlNode value)
    {
        var index = IndexOfStringKey(key);
        if (index < 0)
        {
            value = null;
            return false;
        }

        value = _values[index]!;
        return true;
    }

    /// <summary>Gets or sets an element at the specified index.</summary>
    public YamlNode? this[YamlNode key]
    {
        get
        {
            var index = IndexOfKey(key);
            return index >= 0 ? _values[index] : null;
        }
        set
        {
            OnChanging();
            var index = IndexOfKey(key);
            if (index >= 0)
            {
                _values[index] = value;
                return;
            }

            AddEntry(key, value);
        }
    }

    /// <summary>Gets or sets an element at the specified index.</summary>
    public YamlNode? this[string key]
    {
        get
        {
            var index = IndexOfStringKey(key);
            return index >= 0 ? _values[index] : null;
        }
        set
        {
            OnChanging();
            var index = IndexOfStringKey(key);
            if (index >= 0)
            {
                _values[index] = value;
                return;
            }

            AddEntry(new YamlValue(key), value);
        }
    }

    /// <summary>Gets keys.</summary>
    /// <remarks>The collection is read-only; use the mapping members to add or remove entries.</remarks>
    public ICollection<YamlNode> Keys => _keysView ??= _keys.AsReadOnly();

    /// <summary>Gets values.</summary>
    /// <remarks>
    /// The values are listed in the same order as <see cref="Keys"/>. Like <see cref="Keys"/>, the collection is a read-only
    /// view of the mapping: it shows its changes, and its enumerator throws when the mapping changes.
    /// </remarks>
    public ICollection<YamlNode?> Values => _valuesView ??= _values.AsReadOnly();

    /// <summary>Gets the zero-based index of the entry that has the key and the value of the specified item, or -1 when there is none.</summary>
    public int IndexOf(KeyValuePair<YamlNode, YamlNode?> item)
    {
        var index = IndexOfKey(item.Key);
        return index >= 0 && EqualityComparer<YamlNode?>.Default.Equals(_values[index], item.Value) ? index : -1;
    }

    /// <summary>Inserts an item at the specified index.</summary>
    public void Insert(int index, KeyValuePair<YamlNode, YamlNode?> item)
    {
        OnChanging();
        if (IndexOfKey(item.Key) >= 0)
            throw new ArgumentException("Key already present", nameof(item));

        _keys.Insert(index, item.Key);
        _values.Insert(index, item.Value);
        ClearPositions();
    }

    /// <summary>Removes at.</summary>
    public void RemoveAt(int index)
    {
        OnChanging();
        _keys.RemoveAt(index);
        _values.RemoveAt(index);
        ClearPositions();
    }

    /// <summary>Gets or sets an element at the specified index.</summary>
    public KeyValuePair<YamlNode, YamlNode?> this[int index]
    {
        get { return new KeyValuePair<YamlNode, YamlNode?>(_keys[index], _values[index]); }
        set
        {
            OnChanging();
            if (_keys[index] != value.Key && IndexOfKey(value.Key) >= 0)
                throw new ArgumentException("Key already present at a different index.", nameof(value));

            var isSameKey = ReferenceEquals(_keys[index], value.Key);
            _keys[index] = value.Key;
            _values[index] = value.Value;
            if (!isSameKey)
            {
                ClearPositions();
            }
        }
    }

    /// <summary>Creates a deep clone of the current value.</summary>
    public override YamlNode DeepClone()
    {
        YamlModelText.EnsureCanCopyChildren(this);
        var keysClone = new List<YamlNode>(_keys.Count);
        for (var i = 0; i < _keys.Count; i++)
            keysClone.Add((YamlNode)_keys[i].DeepClone());

        var valuesClone = new List<YamlNode?>(_values.Count);
        for (var i = 0; i < _values.Count; i++)
        {
            valuesClone.Add(_values[i]?.DeepClone());
        }

        return new YamlMapping(_mappingStart,
            MappingEnd,
            keysClone,
            valuesClone);
    }
}
