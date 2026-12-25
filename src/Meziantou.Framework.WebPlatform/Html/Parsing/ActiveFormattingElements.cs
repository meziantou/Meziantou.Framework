using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Html.Parsing;

/// <summary>
/// The list of active formatting elements (https://html.spec.whatwg.org/multipage/parsing.html#the-list-of-active-formatting-elements).
/// The number of its elements is not limited (the elements with different attributes), and most of the tags of the formatting
/// elements search the list from its end to its last marker: when there are many elements after a marker, they are counted by
/// name and by attributes, so that the searches that find nothing do not visit them.
/// </summary>
internal sealed class ActiveFormattingElements
{
    // The entries after a marker are only counted when there are more: visiting a few entries is faster
    private const int MaxUncountedEntries = 16;

    // The debug builds check the counts of the short lists
    private const int MaxCheckedEntries = 256;

    private readonly List<Entry> _entries = [];

    // The parts of the list: before the first marker, then after each marker. The ones after _scopeCount are reused.
    private readonly List<Scope> _scopes = [new Scope()];
    private int _scopeCount = 1;

    /// <summary>An element with the token that created it, or a marker (no element).</summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly record struct Entry(Element? Element, HtmlTagToken? Token, Scope? Scope)
    {
        public bool IsMarker => Element is null;
    }

    /// <summary>The elements between two markers.</summary>
    public sealed class Scope
    {
        public int Count { get; set; }

        /// <summary>The number of elements by name, and by name and attributes (their hash code), or null when they are not counted.</summary>
        public Dictionary<string, int>? CountByName { get; set; }

        public Dictionary<int, int>? CountByAttributes { get; set; }

        public void Clear()
        {
            Count = 0;
            CountByName = null;
            CountByAttributes = null;
        }
    }

    public int Count => _entries.Count;

    public Entry this[int index] => _entries[index];

    private Scope CurrentScope => _scopes[_scopeCount - 1];

    public List<Entry>.Enumerator GetEnumerator() => _entries.GetEnumerator();

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#concept-parser-marker</summary>
    public void AddMarker()
    {
        _entries.Add(default);
        if (_scopeCount == _scopes.Count)
        {
            _scopes.Add(new Scope());
        }

        _scopeCount++;
    }

    /// <summary>Adds an element at the end of the list, without the Noah's Ark clause.</summary>
    public void Add(Element element, HtmlTagToken token) => Insert(_entries.Count, element, token, CurrentScope);

    /// <summary>Inserts an element that replaces a removed entry.</summary>
    public void Insert(int index, Element element, Entry replaced) => Insert(index, element, replaced.Token!, replaced.Scope!);

    private void Insert(int index, Element element, HtmlTagToken token, Scope scope)
    {
        _entries.Insert(index, new Entry(element, token, scope));
        element.IsInActiveFormattingElements = true;
        scope.Count++;
        if (scope.CountByName is not null)
        {
            AddCount(scope, element, token, 1);
        }
        else if (scope.Count > MaxUncountedEntries)
        {
            scope.CountByName = new(StringComparer.Ordinal);
            scope.CountByAttributes = [];
            foreach (var entry in _entries)
            {
                if (ReferenceEquals(entry.Scope, scope))
                {
                    AddCount(scope, entry.Element!, entry.Token!, 1);
                }
            }
        }
    }

    /// <summary>Replaces the element of an entry with a new element created for the same token.</summary>
    public void Replace(int index, Element element)
    {
        var entry = _entries[index];
        entry.Element!.IsInActiveFormattingElements = false;
        element.IsInActiveFormattingElements = true;
        _entries[index] = entry with { Element = element };
    }

    public void RemoveAt(int index)
    {
        var (element, token, scope) = _entries[index];
        _entries.RemoveAt(index);
        element!.IsInActiveFormattingElements = false;
        scope!.Count--;
        if (scope.CountByName is not null)
        {
            AddCount(scope, element, token!, -1);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/parsing.html#clear-the-list-of-active-formatting-elements-up-to-the-last-marker</summary>
    public void ClearUpToLastMarker()
    {
        CurrentScope.Clear();
        while (_entries.Count > 0)
        {
            var element = _entries[^1].Element;
            _entries.RemoveAt(_entries.Count - 1);
            if (element is null)
            {
                _scopeCount--;
                return;
            }

            element.IsInActiveFormattingElements = false;
        }
    }

    /// <summary>The position of an element, or -1.</summary>
    public int IndexOf(Element element)
    {
        if (!element.IsInActiveFormattingElements)
            return -1;

        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_entries[i].Element, element))
                return i;
        }

        return -1;
    }

    /// <summary>The position of the last element with a name after the last marker, or -1.</summary>
    public int GetLastAfterMarker(string localName)
    {
        if (CurrentScope is { CountByName: { } countByName } && !countByName.ContainsKey(localName))
        {
            Debug.Assert(_entries.Count > MaxCheckedEntries || SearchLastAfterMarker(localName) < 0);
            return -1;
        }

        return SearchLastAfterMarker(localName);
    }

    private int SearchLastAfterMarker(string localName)
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var element = _entries[i].Element;
            if (element is null)
                break;

            if (element.LocalName == localName)
                return i;
        }

        return -1;
    }

    /// <summary>Whether fewer than <paramref name="count"/> elements after the last marker can have the name and the attributes of a token.</summary>
    public bool HasFewerThan(int count, Element element, HtmlTagToken token)
    {
        var scope = CurrentScope;
        if (scope.Count < count)
            return true;

        if (scope.CountByAttributes is not { } countByAttributes)
            return false;

        var result = countByAttributes.GetValueOrDefault(GetAttributesKey(element, token)) < count;
        Debug.Assert(!result || _entries.Count > MaxCheckedEntries || _entries.Count(entry => ReferenceEquals(entry.Scope, scope) && entry.Element!.LocalName == element.LocalName && HtmlTreeBuilder.HaveSameAttributes(entry.Token!, token)) < count);
        return result;
    }

    // (the entries are elements of the HTML namespace)
    private static int GetAttributesKey(Element element, HtmlTagToken token) => HashCode.Combine(element.LocalName, token.GetAttributeSetHashCode());

    private static void AddCount(Scope scope, Element element, HtmlTagToken token, int value)
    {
        Add(scope.CountByName!, element.LocalName, value);
        Add(scope.CountByAttributes!, GetAttributesKey(element, token), value);

        static void Add<TKey>(Dictionary<TKey, int> counts, TKey key, int value)
            where TKey : notnull
        {
            ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(counts, key, out _);
            count += value;
            if (count == 0)
            {
                counts.Remove(key);
            }
        }
    }
}
