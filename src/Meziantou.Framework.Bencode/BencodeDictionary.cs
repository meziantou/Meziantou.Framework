using System.Collections;

namespace Meziantou.Framework.Bencode;

public sealed class BencodeDictionary : BencodeValue, IReadOnlyDictionary<BencodeString, BencodeValue>
{
    private readonly List<KeyValuePair<BencodeString, BencodeValue>> _entries = [];
    private readonly Dictionary<BencodeString, BencodeValue> _lookup = [];

    public BencodeDictionary()
    {
    }

    public BencodeDictionary(IEnumerable<KeyValuePair<BencodeString, BencodeValue>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        foreach (var entry in entries)
        {
            Add(entry.Key, entry.Value);
        }
    }

    public override BencodeValueKind Kind => BencodeValueKind.Dictionary;

    /// <summary>Offset of the bytes this dictionary was decoded from, when it came from <see cref="BencodeDocument.Parse(ReadOnlySpan{byte})"/>.</summary>
    internal int SourceOffset { get; set; }

    /// <summary>Length of the bytes this dictionary was decoded from, or <c>0</c> when it was not decoded from a buffer.</summary>
    internal int SourceLength { get; set; }

    public int Count => _entries.Count;

    public IEnumerable<BencodeString> Keys => _entries.Select(entry => entry.Key);

    public IEnumerable<BencodeValue> Values => _entries.Select(entry => entry.Value);

    public BencodeValue this[BencodeString key]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(key);
            return _lookup[key];
        }
    }

    public void Add(BencodeString key, BencodeValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        // The caller may own the bytes of the key, or the key may be a slice of a larger buffer, so the dictionary keeps its own copy
        AddOwned(new BencodeString(key.Value.ToArray()), value);
    }

    /// <summary>Adds an entry whose key wraps bytes that nothing else references, such as a key a decoder copied from its input, so it is not copied again.</summary>
    internal void AddOwned(BencodeString key, BencodeValue value)
    {
        if (!_lookup.TryAdd(key, value))
            throw new ArgumentException("An entry with the same key already exists.", nameof(key));

        _entries.Add(new KeyValuePair<BencodeString, BencodeValue>(key, value));
    }

    public bool ContainsKey(BencodeString key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _lookup.ContainsKey(key);
    }

    public bool TryGetValue(BencodeString key, [MaybeNullWhen(false)] out BencodeValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _lookup.TryGetValue(key, out value);
    }

    public override void WriteTo(BencodeWriter writer, bool canonical)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStartDictionary();
        foreach (var entry in GetEntries(canonical))
        {
            writer.WriteKey(entry.Key.Value.Span);
            entry.Value.WriteTo(writer, canonical);
        }

        writer.WriteEndDictionary();
    }

    public IEnumerator<KeyValuePair<BencodeString, BencodeValue>> GetEnumerator() => _entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal IEnumerable<KeyValuePair<BencodeString, BencodeValue>> GetEntries(bool canonical)
    {
        if (!canonical)
            return _entries;

        var entries = _entries.ToArray();
        Array.Sort(entries, CompareByKeyBytes);
        return entries;
    }

    private static int CompareByKeyBytes(KeyValuePair<BencodeString, BencodeValue> left, KeyValuePair<BencodeString, BencodeValue> right)
    {
        return left.Key.Value.Span.SequenceCompareTo(right.Key.Value.Span);
    }
}
