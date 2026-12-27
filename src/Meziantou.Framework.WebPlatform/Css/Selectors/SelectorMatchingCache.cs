using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css.Selectors;

/// <summary>
/// The results that the elements matched by a query (querySelector(), querySelectorAll()) or styled by a <see cref="Cascade.StyleEngine"/>
/// share, so that they are not computed again for each element: the selectors that depend on the siblings of an element
/// (<c>:nth-child(An+B of S)</c>, <c>:has()</c> with a subsequent-sibling combinator, the subsequent-sibling combinator), the
/// descendants searched by <c>:has()</c>, and the auto directionality of <c>:dir()</c>. Without them, matching the children of a
/// large parent (or the descendants of an anchor of <c>:has()</c> or of a <c>dir=auto</c> element) is quadratic. They are valid while the tree and the states of the elements do not change: a query does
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

    /// <summary>The cache of the query or of the style engine that matches elements on this thread (allocated when it is first used), or null.</summary>
    public static SelectorMatchingCache? Current => s_isActive ? s_current ??= new SelectorMatchingCache() : null;

    /// <summary>
    /// Returns the cache for the selectors matched in a context, or null when their results are not shared: the ones that depend on
    /// the visited link of the subject (see <see cref="SelectorContext.VisitedLink"/>) are different for each link.
    /// </summary>
    public static SelectorMatchingCache? GetCurrent(in SelectorContext context) => context.VisitedLink is null ? Current : null;

    /// <summary>Whether the cache has no result.</summary>
    public bool IsEmpty => _nthOfCounts.Count == 0 && _lastHasSiblingAnchors.Count == 0 && _subsequentSiblings.Count == 0 && _hasDescendants.Count == 0 && _autoDirectionalities.Count == 0;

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
            s_current = null;
        }
    }

    /// <summary>Uses a cache on this thread until the returned scope is disposed: the owner of the cache checks that its results are still valid.</summary>
    public static UseScope Use(SelectorMatchingCache cache)
    {
        var scope = new UseScope(s_isActive, s_current);
        s_isActive = true;
        s_current = cache;
        return scope;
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
