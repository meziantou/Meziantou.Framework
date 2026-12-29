using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css.Selectors;

/// <summary>
/// The results that the elements matched by a query (querySelector(), querySelectorAll()) or styled by a <see cref="Cascade.StyleEngine"/>
/// share, so that they are not computed again for each element: the selectors that depend on the siblings of an element
/// (<c>:nth-child(An+B of S)</c>, <c>:has()</c> with a subsequent-sibling combinator, the subsequent-sibling combinator), the
/// descendants searched by <c>:has()</c>, the selector lists nested in <c>:is()</c>, <c>:where()</c> and <c>:not()</c>, and what
/// the elements inherit from their ancestors (the directionality of <c>:dir()</c>, the language of <c>:lang()</c>, the editable
/// content of <c>:read-only</c> and <c>:read-write</c>). Without them, matching the children of a large parent (or the descendants
/// of an anchor of <c>:has()</c> or of a <c>dir=auto</c> element, or deeply nested elements) is quadratic. They are valid while the tree and the states of the elements do not change: a query does
/// not change them, and the style engine starts with an empty cache after a change (see <see cref="Use"/>).
/// </summary>
/// <remarks>
/// The results of a selector for the children of a parent are the ones of the last context they were matched in: the contexts
/// that differ by an element (e.g. the scoping roots of a <c>@scope</c> rule) do not keep the results of all the children for each
/// of these elements.
/// </remarks>
internal sealed class SelectorMatchingCache
{
    [ThreadStatic]
    private static bool s_isActive;

    [ThreadStatic]
    private static SelectorMatchingCache? s_current;

    private readonly Dictionary<(Node Parent, SelectorList Filter), (SelectorContext Context, int[] Counts)> _nthOfCounts = [];
    private readonly Dictionary<(Node Parent, ComplexSelector Selector), (SelectorContext Context, int LastAnchor)> _lastHasSiblingAnchors = [];
    private readonly Dictionary<(Node Parent, ComplexSelector Selector, int Index), (SelectorContext Context, SubsequentSiblingResults? Results)> _subsequentSiblings = [];
    private readonly Dictionary<ComplexSelector, (SelectorContext Context, HasDescendantResults Results)> _hasDescendants = [];
    private readonly Dictionary<Element, bool?> _autoDirectionalities = [];
    private NestedListResults? _nestedListResults;
    private CombinatorResults? _combinatorResults;

    /// <summary>The cache of the last query of this thread, without results, reused by the next one (see <see cref="TryReset"/>).</summary>
    [ThreadStatic]
    private static SelectorMatchingCache? s_spare;

    private readonly Dictionary<Element, bool> _directionalities = [];
    private readonly Dictionary<Element, string?> _languages = [];
    private readonly Dictionary<(string Language, PseudoClassSelector Selector), bool> _languageMatches = new(LanguageMatchComparer.Instance);
    private readonly Dictionary<Element, bool> _editableElements = [];

    /// <summary>The cache of the query or of the style engine that matches elements on this thread (allocated when it is first used), or null.</summary>
    public static SelectorMatchingCache? Current => s_isActive ? s_current ?? Create() : null;

    private static SelectorMatchingCache Create()
    {
        var result = s_spare ?? new SelectorMatchingCache();
        s_spare = null;
        s_current = result;
        return result;
    }

    /// <summary>
    /// Returns the cache for the selectors matched in a context, or null when their results are not shared: the ones that depend on
    /// the visited link of the subject (see <see cref="SelectorContext.VisitedLink"/>) are different for each link.
    /// </summary>
    public static SelectorMatchingCache? GetCurrent(in SelectorContext context) => context.VisitedLink is null ? Current : null;

    /// <summary>Whether the cache has no result.</summary>
    public bool IsEmpty => _nthOfCounts.Count == 0 && _lastHasSiblingAnchors.Count == 0 && _subsequentSiblings.Count == 0 && _hasDescendants.Count == 0 && _autoDirectionalities.Count == 0 && _directionalities.Count == 0
        && _languages.Count == 0 && _languageMatches.Count == 0 && _editableElements.Count == 0 && _nestedListResults is null && _combinatorResults is null or { IsEmpty: true };

    /// <summary>Returns the number of element children matching the selector list of <c>:nth-child(An+B of S)</c> before each element child (and all of them, at the end), or null when it is not known.</summary>
    public int[]? GetNthOfCounts(Node parent, SelectorList filter, in SelectorContext context) =>
        _nthOfCounts.TryGetValue((parent, filter), out var entry) && entry.Context == context ? entry.Counts : null;

    public void SetNthOfCounts(Node parent, SelectorList filter, in SelectorContext context, int[] counts) => _nthOfCounts[(parent, filter)] = (context, counts);

    /// <summary>Returns the index of the last element child that matches a <c>:has()</c> relative selector starting with a subsequent-sibling combinator (-1 when none does; the previous ones match too), or null when it is not known.</summary>
    public int? GetLastHasSiblingAnchor(Node parent, ComplexSelector selector, in SelectorContext context) =>
        _lastHasSiblingAnchors.TryGetValue((parent, selector), out var entry) && entry.Context == context ? entry.LastAnchor : null;

    public void SetLastHasSiblingAnchor(Node parent, ComplexSelector selector, in SelectorContext context, int lastAnchor) => _lastHasSiblingAnchors[(parent, selector)] = (context, lastAnchor);

    /// <summary>
    /// Returns the results of the compound selectors on the left of a subsequent-sibling combinator for the element children; false
    /// when they were not used yet. The results are null when they were used once (see <see cref="SetSubsequentSiblings"/>).
    /// </summary>
    public bool TryGetSubsequentSiblings(Node parent, ComplexSelector selector, int index, in SelectorContext context, out SubsequentSiblingResults? results)
    {
        if (_subsequentSiblings.TryGetValue((parent, selector, index), out var entry) && entry.Context == context)
        {
            results = entry.Results;
            return true;
        }

        results = null;
        return false;
    }

    public void SetSubsequentSiblings(Node parent, ComplexSelector selector, int index, in SelectorContext context, SubsequentSiblingResults? results) => _subsequentSiblings[(parent, selector, index)] = (context, results);

    /// <summary>Returns the results of a <c>:has()</c> relative selector for the anchors and the elements of their subtrees.</summary>
    public HasDescendantResults GetHasDescendantResults(ComplexSelector selector, in SelectorContext context)
    {
        if (_hasDescendants.TryGetValue(selector, out var entry) && entry.Context == context)
            return entry.Results;

        var results = new HasDescendantResults();
        _hasDescendants[selector] = (context, results);
        return results;
    }

    /// <summary>The auto directionality of the elements (https://html.spec.whatwg.org/multipage/dom.html#auto-directionality).</summary>
    public Dictionary<Element, bool?> AutoDirectionalities => _autoDirectionalities;

    /// <summary>Whether the directionality of the elements is 'ltr' (see <see cref="HtmlElementStates.IsLeftToRight"/>).</summary>
    public Dictionary<Element, bool> Directionalities => _directionalities;

    /// <summary>The language of the elements (see <see cref="HtmlElementStates.GetLanguage"/>).</summary>
    public Dictionary<Element, string?> Languages => _languages;

    /// <summary>
    /// Whether a language matches a <c>:lang()</c> selector. The languages are compared by reference: the elements that inherit a
    /// language have the same string, and computing the hash code of a long string costs as much as matching it.
    /// </summary>
    public Dictionary<(string Language, PseudoClassSelector Selector), bool> LanguageMatches => _languageMatches;

    /// <summary>Whether the elements are editing hosts or editable (see <see cref="Html.Editing.IsEditingHostOrEditable"/>).</summary>
    public Dictionary<Element, bool> EditableElements => _editableElements;

    /// <summary>The results of the combinators that the cache of this thread already has, or null when there is none (the cache is not allocated).</summary>
    public static CombinatorResults? CurrentCombinatorResults => s_isActive ? s_current?._combinatorResults : null;

    public CombinatorResults GetOrCreateCombinatorResults() => _combinatorResults ??= new CombinatorResults();

    /// <summary>The results of the nested selector lists that the cache of this thread already has, or null when there is none (the cache is not allocated).</summary>
    public static NestedListResults? CurrentNestedListResults => s_isActive ? s_current?._nestedListResults : null;

    /// <summary>Returns the results of the nested selector lists, whatever their context: they are kept from the first match that needs them (see <see cref="SelectorMatcher"/>).</summary>
    public NestedListResults GetOrCreateNestedListResults() => _nestedListResults ??= new NestedListResults();

    /// <summary>
    /// Releases the results of the nested selector lists of the cache of this thread when there are too many of them: a style
    /// engine keeps its cache until the next change of the document. It is called between two matches: a match never loses the
    /// results that keep it from doing the same work again.
    /// </summary>
    public static void ReleaseLargeNestedListResults(NestedListResults results)
    {
        if (results.IsLarge && s_current is { } cache && ReferenceEquals(cache._nestedListResults, results))
        {
            cache._nestedListResults = null;
        }
    }

    /// <summary>Starts caching the results for the query run on this thread, in a new cache; returns false when a query is already running (its cache is used).</summary>
    public static bool Enter()
    {
        if (s_isActive)
            return false;

        s_isActive = true;
        return true;
    }

    /// <summary>Stops caching the results, when <see cref="Enter"/> started it.</summary>
    public static void Exit(bool entered)
    {
        if (entered)
        {
            s_isActive = false;
            if (s_current is { } cache)
            {
                s_current = null;
                if (cache.TryReset())
                {
                    s_spare = cache;
                }
            }
        }
    }

    /// <summary>
    /// Removes the results of the combinators, for the next query, and returns true when the cache has no other result: most queries
    /// need no other one. The size of these results is fixed, so what the thread keeps is small, and it has no reference to the document.
    /// </summary>
    private bool TryReset()
    {
        _combinatorResults?.Clear();
        return IsEmpty;
    }

    /// <summary>Uses a cache on this thread until the returned scope is disposed: the owner of the cache checks that its results are still valid.</summary>
    public static UseScope Use(SelectorMatchingCache cache)
    {
        var scope = new UseScope(s_isActive, s_current);
        s_isActive = true;
        s_current = cache;
        return scope;
    }

    /// <summary>Compares the languages and the selectors by reference.</summary>
    private sealed class LanguageMatchComparer : IEqualityComparer<(string Language, PseudoClassSelector Selector)>
    {
        public static LanguageMatchComparer Instance { get; } = new();

        public bool Equals((string Language, PseudoClassSelector Selector) x, (string Language, PseudoClassSelector Selector) y) => ReferenceEquals(x.Language, y.Language) && ReferenceEquals(x.Selector, y.Selector);

        public int GetHashCode((string Language, PseudoClassSelector Selector) obj) => HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Language), RuntimeHelpers.GetHashCode(obj.Selector));
    }

    /// <summary>The scope returned by <see cref="Use"/>.</summary>
    internal readonly struct UseScope(bool wasActive, SelectorMatchingCache? previous) : IDisposable
    {
        public void Dispose()
        {
            s_isActive = wasActive;
            s_current = previous;
        }
    }
}

/// <summary>
/// The results of the selector lists nested in pseudo-classes, by list, element and context. A match uses a few contexts (e.g.
/// the one of the argument of <c>:has()</c>), shared by most of the matches: each one is stored once, and the results refer to its index.
/// </summary>
internal sealed class NestedListResults
{
    /// <summary>About 5 MB. Only many levels nested in each other matched against a deep tree have so many results: computing them again for each element is quadratic, so the limit is high.</summary>
    private const int MaxResultCount = 128 * 1024;

    private const int MaxContextCount = 16;

    private readonly Dictionary<Key, bool> _results = [];
    private readonly List<SelectorContext> _contexts = [];

    /// <summary>The index of the last context used.</summary>
    private int _contextIndex;

    public int Count => _results.Count;

    /// <summary>Whether there are too many results to keep them after the outermost match: too much memory, or too many contexts to find one quickly (e.g. the scoping roots of a <c>@scope</c> rule).</summary>
    public bool IsLarge => _results.Count > MaxResultCount || _contexts.Count > MaxContextCount;

    public bool TryGet(SelectorList selectors, Element element, in SelectorContext context, out bool result) => _results.TryGetValue(new Key(selectors, element, GetContextIndex(context)), out result);

    public void Set(SelectorList selectors, Element element, in SelectorContext context, bool result) => _results[new Key(selectors, element, GetContextIndex(context))] = result;

    public void Clear()
    {
        _results.Clear();
        _contexts.Clear();
        _contextIndex = 0;
    }

    private int GetContextIndex(in SelectorContext context)
    {
        var contexts = CollectionsMarshal.AsSpan(_contexts);
        if (_contextIndex < contexts.Length && contexts[_contextIndex].IsSame(context))
            return _contextIndex;

        for (var i = 0; i < contexts.Length; i++)
        {
            if (contexts[i].IsSame(context))
            {
                _contextIndex = i;
                return i;
            }
        }

        _contexts.Add(context);
        _contextIndex = contexts.Length;
        return _contextIndex;
    }

    /// <summary>The list and the element are compared by reference.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Key(SelectorList selectors, Element element, int contextIndex) : IEquatable<Key>
    {
        private readonly SelectorList _selectors = selectors;
        private readonly Element _element = element;
        private readonly int _contextIndex = contextIndex;

        public bool Equals(Key other) => ReferenceEquals(_element, other._element) && ReferenceEquals(_selectors, other._selectors) && _contextIndex == other._contextIndex;

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is Key other && Equals(other);

        public override int GetHashCode() => unchecked((((RuntimeHelpers.GetHashCode(_selectors) * 31) + _contextIndex) * 397) ^ RuntimeHelpers.GetHashCode(_element));
    }
}

/// <summary>
/// The last result of the descendant and subsequent-sibling combinators, which try the ancestors or the previous siblings of an
/// element: the result for an element, itself included, is the result for all the elements whose nearest candidate it is, and it
/// ends the walk of the ones that reach it. The elements of a query are matched in tree order, so that each one usually tries its
/// parent, then finds the result of its grandparent. The number of results is fixed: a combinator replaces the result of
/// another one when they share an entry, which only makes the next walk longer (see also <see cref="NestedListResults"/>).
/// </summary>
internal sealed class CombinatorResults
{
    /// <summary>The number of combinators that have a result (a power of 2, at most the number of bits of <see cref="_used"/>).</summary>
    private const int Size = 32;

    private const int MaxContextCount = 4;

    private readonly Entry[] _entries = new Entry[Size];
    private readonly SelectorContext[] _contexts = new SelectorContext[MaxContextCount];
    private int _contextCount;

    /// <summary>The entries that have a result: the other ones are not cleared.</summary>
    private uint _used;

    public bool IsEmpty => _used == 0;

    /// <summary>Returns the first candidate of the last walk of a combinator and its result, or null when it is not known.</summary>
    public Element? Get(ComplexSelector selector, int index, in SelectorContext context, out SelectorMatcher.MatchResult result)
    {
        var id = selector.GetCombinatorId(index);
        ref readonly var entry = ref _entries[id & (Size - 1)];
        if (entry.Id == id && ReferenceEquals(entry.Selector, selector) && _contexts[entry.ContextIndex].IsSame(context))
        {
            result = entry.Result;
            return entry.Start;
        }

        result = default;
        return null;
    }

    public void Set(ComplexSelector selector, int index, in SelectorContext context, Element start, SelectorMatcher.MatchResult result)
    {
        var contextIndex = GetContextIndex(context);
        var id = selector.GetCombinatorId(index);
        ref var entry = ref _entries[id & (Size - 1)];
        if (!ReferenceEquals(entry.Selector, selector))
        {
            entry.Selector = selector;
        }

        entry.Start = start;
        entry.Id = id;
        entry.ContextIndex = (byte)contextIndex;
        entry.Result = result;
        _used |= 1u << (id & (Size - 1));
    }

    public void Clear()
    {
        for (var used = _used; used != 0; used &= used - 1)
        {
            _entries[BitOperations.TrailingZeroCount(used)] = default;
        }

        _used = 0;
        _contexts.AsSpan(0, _contextCount).Clear();
        _contextCount = 0;
    }

    private int GetContextIndex(in SelectorContext context)
    {
        for (var i = 0; i < _contextCount; i++)
        {
            if (_contexts[i].IsSame(context))
                return i;
        }

        // (e.g. the scoping roots of a @scope rule)
        if (_contextCount == MaxContextCount)
        {
            Clear();
        }

        _contexts[_contextCount] = context;
        return _contextCount++;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Entry
    {
        public ComplexSelector? Selector;
        public Element? Start;
        public int Id;
        public byte ContextIndex;
        public SelectorMatcher.MatchResult Result;
    }
}

/// <summary>
/// The results of the compound selectors on the left of a subsequent-sibling combinator for the element children of a parent,
/// computed in order: <see cref="Results"/>[i] is the result for the nearest element child up to i that does not fail locally.
/// </summary>
internal sealed class SubsequentSiblingResults(Element[] elements)
{
    public Element[] Elements { get; } = elements;

    public SelectorMatcher.MatchResult[] Results { get; } = new SelectorMatcher.MatchResult[elements.Length];

    /// <summary>The number of results computed.</summary>
    public int Count { get; set; }
}

/// <summary>What is known about an element for a relative selector of <c>:has()</c> (see <see cref="HasDescendantResults"/>).</summary>
[Flags]
internal enum HasDescendantStates : byte
{
    None = 0,

    /// <summary>The element is an anchor that matches.</summary>
    AnchorMatches = 1,

    /// <summary>The element is an anchor that does not match.</summary>
    AnchorFails = 2,

    /// <summary>The element or one of its descendants matches the relative selector when its anchor is ignored.</summary>
    HasCandidate = 4,

    /// <summary>Neither the element nor any of its descendants matches the relative selector, whatever the anchor.</summary>
    HasNoCandidate = 8,
}

/// <summary>The results of a relative selector of <c>:has()</c> for the anchors and for the elements of their subtrees.</summary>
internal sealed class HasDescendantResults
{
    private readonly Dictionary<Node, HasDescendantStates> _states = [];

    /// <summary>The number of elements tried.</summary>
    public int ElementCount { get; set; }

    public HasDescendantStates GetState(Node node) => _states.GetValueOrDefault(node);

    public void AddState(Node node, HasDescendantStates states) => CollectionsMarshal.GetValueRefOrAddDefault(_states, node, out _) |= states;
}
