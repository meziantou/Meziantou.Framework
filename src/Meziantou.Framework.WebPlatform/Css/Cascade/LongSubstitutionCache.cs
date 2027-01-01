using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

/// <summary>
/// The work on the long texts of the substitutions (e.g. a var() that references a long custom property), done once for the
/// elements that substitute the same texts: each element otherwise tokenizes, copies and parses the whole value again. The
/// functions themselves are evaluated for each element: the cache only has results that depend on nothing but texts.
/// </summary>
/// <remarks>
/// The short texts, which are the ones of most pages, do not use the cache: the work on them is small, or is cached by
/// <see cref="ParsedValueCache"/>. The elements that inherit a value share its string, so that a text is usually found by reference.
/// </remarks>
internal sealed class LongSubstitutionCache
{
    /// <summary>The most results of each kind: the oldest ones are removed.</summary>
    private const int MaxCount = 16;

    /// <summary>The most characters of the texts of each kind (the longest value after a substitution).</summary>
    private const int MaxTotalLength = 1024 * 1024;

    /// <summary>The most parts of a result that is kept: its parts are compared one by one.</summary>
    private const int MaxPartCount = 64;

    private readonly Entries<string, CssSubstitution.ParsedText> _parsedTexts = new();
    private readonly Entries<string, CssSubstitution.SubstitutionPart> _values = new();
    private readonly Entries<List<CssSubstitution.SubstitutionPart>, string> _results = new();
    private readonly Entries<(string Property, string Text), List<CssLonghandValue>?> _longhands = new();

    /// <summary>The length from which a text is long: the shorter ones are in the other caches. The tests change it to compare the results.</summary>
    internal int MinTextLength { get; set; } = 257;

    /// <summary>Returns whether the results of a text are kept.</summary>
    public bool CanCache(int length) => length >= MinTextLength && length <= MaxTotalLength;

    /// <summary>Returns the parsed component values of a text to substitute.</summary>
    public CssSubstitution.ParsedText GetParsedText(string text, Func<string, CssSubstitution.ParsedText> parse)
    {
        if (_parsedTexts.TryGetValue(text, static (x, y) => x == y, out var result))
            return result;

        return _parsedTexts.Add(text, parse(text), text.Length);
    }

    /// <summary>Returns the tokens of a substitution value.</summary>
    public CssSubstitution.SubstitutionPart GetValue(string value, Func<string, CssSubstitution.SubstitutionPart> tokenize)
    {
        if (_values.TryGetValue(value, static (x, y) => x == y, out var result))
            return result;

        return _values.Add(value, tokenize(value), value.Length);
    }

    /// <summary>Returns the text made of parts.</summary>
    public string GetResult(List<CssSubstitution.SubstitutionPart> parts, Func<List<CssSubstitution.SubstitutionPart>, string> concat)
    {
        if (parts.Count > MaxPartCount)
            return concat(parts);

        if (_results.TryGetValue(parts, static (x, y) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(x).SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(y)), out var result))
            return result;

        result = concat(parts);
        return _results.Add([.. parts], result, result.Length);
    }

    /// <summary>Returns the longhands of the value of a property, or null when it is invalid.</summary>
    public List<CssLonghandValue>? GetLonghands(string property, string text, Func<string, string, List<CssLonghandValue>?> parse)
    {
        if (_longhands.TryGetValue((property, text), static (x, y) => x.Property == y.Property && x.Text == y.Text, out var result))
            return result;

        return _longhands.Add((property, text), parse(property, text), text.Length);
    }

    /// <summary>The last results of a kind. They are compared one by one: the hash of a long text reads all of it.</summary>
    private sealed class Entries<TKey, TValue>
    {
        // The newest one is the last one
        private readonly List<(TKey Key, TValue Value, int Length)> _items = [];
        private int _totalLength;

        public bool TryGetValue(TKey key, Func<TKey, TKey, bool> equals, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TValue value)
        {
            for (var i = _items.Count - 1; i >= 0; i--)
            {
                if (equals(_items[i].Key, key))
                {
                    value = _items[i].Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        public TValue Add(TKey key, TValue value, int length)
        {
            _items.Add((key, value, length));
            _totalLength += length;
            while (_items.Count > MaxCount || _totalLength > MaxTotalLength)
            {
                _totalLength -= _items[0].Length;
                _items.RemoveAt(0);
            }

            return value;
        }
    }
}
