using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css.Selectors;

/// <summary>
/// The results that the elements matched by a query (querySelector(), querySelectorAll()) share, so that they are not computed
/// again for each element: the selectors that depend on the siblings of an element (<c>:nth-child(An+B of S)</c>, <c>:has()</c>
/// with a subsequent-sibling combinator, the subsequent-sibling combinator) and the auto directionality of <c>:dir()</c>.
/// Without them, querying the children of a large parent (or the descendants of a <c>dir=auto</c> element) is quadratic. They are
/// valid while the tree does not change, which it does not while a query matches the elements.
/// </summary>
internal sealed class SelectorMatchingCache
{
    [ThreadStatic]
    private static bool s_isQuerying;

    [ThreadStatic]
    private static SelectorMatchingCache? s_current;

    /// <summary>The cache of the query being run on this thread (allocated when it is first used), or null outside of a query.</summary>
    public static SelectorMatchingCache? Current => s_isQuerying ? s_current ??= new SelectorMatchingCache() : null;

    /// <summary>The number of element children matching the selector list of <c>:nth-child(An+B of S)</c> before each element child (and all of them, at the end).</summary>
    public Dictionary<(Node Parent, SelectorList Filter, SelectorContext Context), int[]> NthOfCounts { get; } = [];

    /// <summary>The index of the last element child that matches a <c>:has()</c> relative selector starting with a subsequent-sibling combinator (-1 when none does): the previous ones match too.</summary>
    public Dictionary<(Node Parent, ComplexSelector Selector, SelectorContext Context), int> LastHasSiblingAnchors { get; } = [];

    /// <summary>The results of the compound selectors on the left of a subsequent-sibling combinator for the element children.</summary>
    public Dictionary<(Node Parent, ComplexSelector Selector, int Index, SelectorContext Context), SubsequentSiblingResults> SubsequentSiblings { get; } = [];

    /// <summary>The auto directionality of the elements (https://html.spec.whatwg.org/multipage/dom.html#auto-directionality).</summary>
    public Dictionary<Element, bool?> AutoDirectionalities { get; } = [];

    /// <summary>Starts caching the results for the query run on this thread; returns false when a query is already running (its cache is used).</summary>
    public static bool Enter()
    {
        if (s_isQuerying)
            return false;

        s_isQuerying = true;
        return true;
    }

    /// <summary>Stops caching the results, when <see cref="Enter"/> started it.</summary>
    public static void Exit(bool entered)
    {
        if (entered)
        {
            s_isQuerying = false;
            s_current = null;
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
