using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Email.Internals;

/// <summary>The parameters of a header, whose names are case-insensitive and can be written: they have no space, no comment, and no delimiter of the parameters.</summary>
internal sealed class MimeParameterCollection : IDictionary<string, string>, IReadOnlyDictionary<string, string>
{
    private readonly Dictionary<string, string> _items = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _items.Count;

    public bool IsReadOnly => false;

    public ICollection<string> Keys => _items.Keys;

    public ICollection<string> Values => _items.Values;

    IEnumerable<string> IReadOnlyDictionary<string, string>.Keys => _items.Keys;

    IEnumerable<string> IReadOnlyDictionary<string, string>.Values => _items.Values;

    public string this[string key]
    {
        get => _items[key];
        set
        {
            ValidateName(key);
            _items[key] = value;
        }
    }

    public void Add(string key, string value)
    {
        ValidateName(key);
        _items.Add(key, value);
    }

    public void Add(KeyValuePair<string, string> item) => Add(item.Key, item.Value);

    public void Clear() => _items.Clear();

    public bool Contains(KeyValuePair<string, string> item) => ((ICollection<KeyValuePair<string, string>>)_items).Contains(item);

    public bool ContainsKey(string key) => _items.ContainsKey(key);

    public void CopyTo(KeyValuePair<string, string>[] array, int arrayIndex) => ((ICollection<KeyValuePair<string, string>>)_items).CopyTo(array, arrayIndex);

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Remove(string key) => _items.Remove(key);

    public bool Remove(KeyValuePair<string, string> item) => ((ICollection<KeyValuePair<string, string>>)_items).Remove(item);

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out string value) => _items.TryGetValue(key, out value);

    private static void ValidateName(string name) => MimeParameters.ValidateToken(name, "=*", nameof(name));
}
