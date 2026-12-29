using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Email.Internals;

/// <summary>
/// The parameters of a header, whose names are case-insensitive and can be written: they have no space, no comment, and no delimiter of the parameters.
/// The dictionary is created, or copied from the one of a parsed header, only when it is modified or enumerated.
/// </summary>
internal sealed class MimeParameterCollection : IDictionary<string, string>, IReadOnlyDictionary<string, string>
{
    // The parameters of a header that was read, shared with other collections: never modified
    private readonly Dictionary<string, string>? _parsedItems;
    private Dictionary<string, string>? _ownItems;

    public MimeParameterCollection()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MimeParameterCollection"/> class with parameters that were read, whose names are valid.</summary>
    /// <param name="parsedItems">The parameters, which must not be modified anymore, or <see langword="null"/> when there are none.</param>
    public MimeParameterCollection(Dictionary<string, string>? parsedItems)
    {
        _parsedItems = parsedItems;
    }

    /// <summary>Gets the dictionary of this collection. The views and the enumerators must come from it, as they see the next changes.</summary>
    private Dictionary<string, string> OwnItems
    {
        get
        {
            if (_ownItems is { } items)
            {
                return items;
            }

            items = _parsedItems is null ? new(StringComparer.OrdinalIgnoreCase) : new(_parsedItems, StringComparer.OrdinalIgnoreCase);
            return Interlocked.CompareExchange(ref _ownItems, items, comparand: null) ?? items;
        }
    }

    /// <summary>Returns a copy that shares the parameters that were read. This collection must not have been modified.</summary>
    public MimeParameterCollection Clone() => new(_parsedItems);

    private Dictionary<string, string>? CurrentItems => _ownItems ?? _parsedItems;

    public int Count => CurrentItems?.Count ?? 0;

    public bool IsReadOnly => false;

    public ICollection<string> Keys => OwnItems.Keys;

    public ICollection<string> Values => OwnItems.Values;

    IEnumerable<string> IReadOnlyDictionary<string, string>.Keys => OwnItems.Keys;

    IEnumerable<string> IReadOnlyDictionary<string, string>.Values => OwnItems.Values;

    public string this[string key]
    {
        get => (CurrentItems ?? OwnItems)[key];
        set
        {
            ValidateName(key);
            OwnItems[key] = value;
        }
    }

    public void Add(string key, string value)
    {
        ValidateName(key);
        OwnItems.Add(key, value);
    }

    public void Add(KeyValuePair<string, string> item) => Add(item.Key, item.Value);

    public void Clear() => OwnItems.Clear();

    public bool Contains(KeyValuePair<string, string> item) => ((ICollection<KeyValuePair<string, string>>)OwnItems).Contains(item);

    public bool ContainsKey(string key) => TryGetValue(key, out _);

    public void CopyTo(KeyValuePair<string, string>[] array, int arrayIndex) => ((ICollection<KeyValuePair<string, string>>)OwnItems).CopyTo(array, arrayIndex);

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => OwnItems.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Remove(string key) => OwnItems.Remove(key);

    public bool Remove(KeyValuePair<string, string> item) => ((ICollection<KeyValuePair<string, string>>)OwnItems).Remove(item);

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out string value)
    {
        if (CurrentItems is { } items)
        {
            return items.TryGetValue(key, out value);
        }

        ArgumentNullException.ThrowIfNull(key);
        value = null;
        return false;
    }

    private static void ValidateName(string name) => MimeParameters.ValidateToken(name, "=*", nameof(name));
}
