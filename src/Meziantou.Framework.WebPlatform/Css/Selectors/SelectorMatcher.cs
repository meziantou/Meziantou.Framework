using System.Collections.Frozen;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Css.Selectors;

/// <summary>The context of the matching of a selector.</summary>
/// <param name="ScopingRoot">The scoping root (https://drafts.csswg.org/selectors-4/#scoping-root): the element :scope and &amp; represent, or a document, fragment or shadow root.</param>
/// <param name="ShadowHost">
/// The shadow host of the shadow tree of the style sheet, when the selector comes from the style sheet of a shadow tree
/// (https://drafts.csswg.org/css-scoping/#host-element-in-tree): the host is then the parent of the shadow root for the
/// combinators, and it is featureless: it only matches :host, :host() and :host-context().
/// </param>
internal readonly record struct SelectorContext(Node? ScopingRoot, Element? ShadowHost = null)
{
    public static implicit operator SelectorContext(Node? scopingRoot) => new(scopingRoot);

    /// <summary>
    /// The element referenced by a use element when the instance of one of its inclusive descendants in the use-element shadow
    /// tree is matched (https://svgwg.org/svg2-draft/struct.html#UseShadowTree), or null: it is the root of the shadow tree, without
    /// parent nor sibling.
    /// </summary>
    public Element? UseInstanceRoot { get; init; }

    /// <summary>Whether an element is the root of the use-element shadow tree being matched.</summary>
    public bool IsUseInstanceRoot(Node node) => UseInstanceRoot is { } root && ReferenceEquals(node, root);

    /// <summary>
    /// Whether the argument of a :has() is being matched: a :has() nested in it (through the nesting selector, the parser
    /// rejects the others) never matches (https://drafts.csswg.org/selectors-4/#relational).
    /// </summary>
    public bool InRelationalPseudoClass { get; init; }

    /// <summary>
    /// Whether the scoping root is the root node of a tree (a document) that the rules of an implicit @scope rule are relative to
    /// (https://drafts.csswg.org/css-cascade-6/#scope-limits): :scope and &amp; then represent that node, which no element matches,
    /// but the child and descendant combinators relate the elements to it (e.g. "&amp; &gt; html" matches the root element).
    /// </summary>
    public bool ScopesTreeRoot { get; init; }

    /// <summary>Whether :scope and &amp; (outside of a style rule) match an element: the scoping element, or the root element when the scoping root is not an element.</summary>
    public bool IsScopingElement(Element element) => ScopingRoot is Element scopingElement ? ReferenceEquals(element, scopingElement) : !ScopesTreeRoot && element.ParentNode is Document;

    /// <summary>
    /// The scroll navigation pseudo-element (see <see cref="Layout.ScrollControls"/>) whose style is being computed, or null: the
    /// pseudo-classes written after the pseudo-element in a selector are matched against its state, not against the state of
    /// its originating element.
    /// </summary>
    public string? PseudoElement { get; init; }

    /// <summary>Whether the simple selectors being matched follow a scroll navigation pseudo-element: they match the state of <see cref="PseudoElement"/>.</summary>
    public bool MatchesPseudoElementState { get; init; }

    /// <summary>
    /// The link that matches <c>:visited</c> instead of <c>:link</c> (https://drafts.csswg.org/selectors-4/#link), or null: every
    /// link matches <c>:link</c>, which is what the scripts observe (<c>matches()</c>, <c>querySelector()</c>,
    /// <c>getComputedStyle()</c>...). It is only set by the cascade of the colors of the elements in a visited link (see
    /// <see cref="Cascade.ComputedStyle.VisitedLink"/>): the nearest link among the inclusive ancestors of the subject. As in the
    /// browsers, the links that are not an inclusive ancestor of the subject (the ones matched after a sibling combinator or in
    /// <c>:has()</c>) are unvisited, so that the style of an element does not depend on the history of another link.
    /// </summary>
    public Element? VisitedLink { get; init; }

    /// <summary>Whether the context is the same as another one: the nodes are compared by reference, which costs less than the generated equality.</summary>
    public bool IsSame(in SelectorContext other)
        => ReferenceEquals(ScopingRoot, other.ScopingRoot)
            && ReferenceEquals(ShadowHost, other.ShadowHost)
            && ReferenceEquals(UseInstanceRoot, other.UseInstanceRoot)
            && ReferenceEquals(VisitedLink, other.VisitedLink)
            && InRelationalPseudoClass == other.InRelationalPseudoClass
            && ScopesTreeRoot == other.ScopesTreeRoot
            && MatchesPseudoElementState == other.MatchesPseudoElementState
            && PseudoElement == other.PseudoElement;

    /// <summary>
    /// Returns the context of the DOM APIs (matches(), querySelector()...): in a shadow tree, the shadow host is in the tree
    /// (https://drafts.csswg.org/css-shadow-1/#host-element-in-tree), so that :host matches it.
    /// </summary>
    public static SelectorContext ForDomApi(Node scopingRoot) => new(scopingRoot, (scopingRoot.GetRoot() as ShadowRoot)?.Host);
}

/// <summary>Matches selectors against elements (https://drafts.csswg.org/selectors-4/#match-against-element).</summary>
internal static class SelectorMatcher
{
    /// <summary>The attributes whose values are matched ASCII case-insensitively on HTML elements in HTML documents (https://html.spec.whatwg.org/multipage/semantics-other.html#case-sensitivity-of-selectors).</summary>
    internal static readonly FrozenSet<string> CaseInsensitiveAttributes = new[]
    {
        "accept", "accept-charset", "align", "alink", "axis", "bgcolor", "charset", "checked", "clear", "codetype", "color", "compact",
        "declare", "defer", "dir", "direction", "disabled", "enctype", "face", "frame", "hreflang", "http-equiv", "lang", "language",
        "link", "media", "method", "multiple", "nohref", "noresize", "noshade", "nowrap", "readonly", "rel", "rev", "rules", "scope",
        "scrolling", "selected", "shape", "target", "text", "type", "valign", "valuetype", "vlink",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The number of matches running on this thread, nested in each other: the outermost one releases the state of <see cref="s_nestedLists"/>.</summary>
    [ThreadStatic]
    private static int s_matchDepth;

    /// <summary>The state of the matching of the nested selector lists during the outermost match running on this thread (see <see cref="MatchesListOnce"/>).</summary>
    [ThreadStatic]
    private static NestedListState? s_nestedLists;

    /// <summary>https://drafts.csswg.org/selectors-4/#match-a-selector-against-an-element</summary>
    public static bool Matches(SelectorList selectors, Element element, in SelectorContext context)
    {
        s_matchDepth++;
        try
        {
            return MatchesList(selectors, element, context);
        }
        finally
        {
            ExitMatch();
        }
    }

    public static bool MatchesComplex(ComplexSelector selector, Element element, in SelectorContext context)
    {
        s_matchDepth++;
        try
        {
            return MatchesComplexCore(selector, element, context);
        }
        finally
        {
            ExitMatch();
        }
    }

    /// <summary>
    /// Matches a selector ending with a pseudo-element against its originating element
    /// (https://drafts.csswg.org/selectors-4/#originating-element): the pseudo-elements of the last compound selector are ignored.
    /// </summary>
    public static bool MatchesOriginatingElement(ComplexSelector selector, Element element, in SelectorContext context)
    {
        s_matchDepth++;
        try
        {
            var last = selector.Compounds.Length - 1;
            if (!MatchesCompound(selector.Compounds[last], element, context, ignorePseudoElements: true))
                return false;

            return last == 0 || MatchCombinator(selector, last, element, context, anchor: null) == MatchResult.Matches;
        }
        finally
        {
            ExitMatch();
        }
    }

    private static void ExitMatch()
    {
        if (--s_matchDepth == 0 && s_nestedLists is { MatchCount: > 0 } state)
        {
            state.OnOutermostMatchCompleted();
        }
    }

    private static bool MatchesList(SelectorList selectors, Element element, in SelectorContext context)
    {
        // The selector lists nested in pseudo-classes are matched by recursion
        if (!StackGuard.HasSufficientStack)
            return MatchesListOnNewStack(selectors, element, context);

        foreach (var selector in selectors.Selectors)
        {
            if (MatchesComplexCore(selector, element, context))
                return true;
        }

        return false;
    }

    private static bool MatchesListOnNewStack(SelectorList selectors, Element element, SelectorContext context) => RunOnNewStack(() => MatchesList(selectors, element, context));

    /// <summary>
    /// Continues the running match on a new stack, with the thread-static state of the current thread, which waits: the results
    /// already known are used, and the new ones are kept.
    /// </summary>
    private static T RunOnNewStack<T>(Func<T> function)
    {
        var depth = s_matchDepth;
        var nestedLists = s_nestedLists ??= new NestedListState();
        var cache = SelectorMatchingCache.Current;
        return StackGuard.RunOnNewStack(() =>
        {
            // (the outermost match completes on the first thread: the depth never goes back to 0 on this one)
            s_matchDepth = depth;
            s_nestedLists = nestedLists;
            if (cache is null)
                return function();

            using var scope = SelectorMatchingCache.Use(cache);
            return function();
        });
    }

    private static bool MatchesComplexCore(ComplexSelector selector, Element element, in SelectorContext context)
    {
        if (selector.HasPseudoElement)
            return false;

        return MatchesFrom(selector, selector.Compounds.Length - 1, element, context, anchor: null);
    }

    /// <summary>
    /// Matches the selector list argument of a pseudo-class. When matching the list matches the argument of another pseudo-class
    /// against several elements (e.g. <c>:is(:is(i div) div)</c>, see <see cref="SelectorList.MatchesNestedListsRepeatedly"/>),
    /// its results may be remembered: the work is otherwise multiplied at each level. The ones of the innermost list (<c>i div</c>)
    /// too, but not when it is not nested in another one (<c>:is(i div)</c>).
    /// </summary>
    private static bool MatchesArgument(SelectorList argument, Element element, in SelectorContext context)
        => argument.MatchesNestedListsRepeatedly || (argument.TriesSeveralElements && s_nestedLists is { MatchCount: > 0 })
            ? MatchesListOnce(argument, element, context)
            : argument.SingleCompound is { } compound && StackGuard.HasSufficientStack ? MatchesCompound(compound, element, context) : MatchesList(argument, element, context);

    /// <summary>
    /// Matches the parent selector of a nesting selector, the selector of the parent style rule (https://drafts.csswg.org/css-nesting/#nest-selector).
    /// When it contains nesting selectors too (e.g. "&amp; &amp;" in a rule nested in "&amp; &amp;"), each level matches the
    /// selector of the level above against the element and each of its ancestors, as the nested pseudo-classes do (see <see cref="MatchesArgument"/>).
    /// </summary>
    private static bool MatchesNestingParent(NestingSelector nesting, SelectorList parent, Element element, in SelectorContext context)
        => nesting.ParentContainsNestingSelector ? MatchesListOnce(parent, element, context) : MatchesArgument(parent, element, context);

    /// <summary>
    /// Matches a selector list, and remembers the result when the outermost match already matched many nested lists (see
    /// <see cref="NestedListState"/>): the results are the ones of the query or of the style engine that matches the elements, or
    /// else they are released when the outermost match returns. Neither the tree nor the state of the elements changes meanwhile.
    /// </summary>
    private static bool MatchesListOnce(SelectorList selectors, Element element, in SelectorContext context)
    {
        var state = s_nestedLists ??= new NestedListState();
        var results = state.OnMatchingList();
        if (results is null)
        {
            var result = MatchesList(selectors, element, context);

            // The results may be remembered since a list nested in this one was matched
            state.Results?.Set(selectors, element, context, result);
            return result;
        }

        // Most elements are rejected without a lookup, nor a result to keep
        var document = element.NodeDocument;
        if (selectors.SubjectHints.Rejects(element, document.IsHtmlDocument, SelectorHints.CanCheckIdAndClass(document)))
            return false;

        if (results.TryGet(selectors, element, context, out var knownResult))
            return knownResult;

        knownResult = MatchesList(selectors, element, context);
        results.Set(selectors, element, context, knownResult);
        return knownResult;
    }

    /// <summary>
    /// The state of the matching of the nested selector lists during the outermost match of a thread. Remembering a result
    /// costs as much as matching a short selector, and most matches only match a few nested lists: the results are remembered
    /// from the <see cref="MaxForgottenMatchCount"/>-th list matched, which bounds the work done again. The other matches of the
    /// same query (or style engine) then use and complete these results from the start.
    /// </summary>
    private sealed class NestedListState
    {
        /// <summary>The number of nested lists that a match matches before it remembers their results.</summary>
        private const int MaxForgottenMatchCount = 16;

        /// <summary>The number of results above which they are released at the end of the outermost match, instead of being kept for the next one of the thread.</summary>
        private const int MaxRetainedResultCount = 1024;

        /// <summary>The results of the matches that are not in a query, reused by the next ones once cleared.</summary>
        private NestedListResults? _ownResults;

        /// <summary>The number of nested lists matched, until their results are remembered.</summary>
        public int MatchCount { get; private set; }

        /// <summary>The results remembered, or null when none is.</summary>
        public NestedListResults? Results { get; private set; }

        /// <summary>Counts a nested list about to be matched, and returns the results when they are remembered.</summary>
        public NestedListResults? OnMatchingList()
        {
            if (Results is { } results)
                return results;

            MatchCount++;
            if (MatchCount == 1)
            {
                Results = SelectorMatchingCache.CurrentNestedListResults;
            }
            else if (MatchCount > MaxForgottenMatchCount)
            {
                Results = SelectorMatchingCache.Current is { } cache ? cache.GetOrCreateNestedListResults() : _ownResults ??= new NestedListResults();
            }

            return Results;
        }

        public void OnOutermostMatchCompleted()
        {
            MatchCount = 0;
            if (Results is not { } results)
                return;

            Results = null;
            if (!ReferenceEquals(results, _ownResults))
            {
                // (the results of a query are released with its cache)
                SelectorMatchingCache.ReleaseLargeNestedListResults(results);
            }
            else if (results.Count > MaxRetainedResultCount)
            {
                _ownResults = null;
            }
            else
            {
                results.Clear();
            }
        }
    }

    /// <summary>
    /// Matches the pseudo-classes that follow the ::part() pseudo-element of a selector (e.g. :hover in "::part(label):hover")
    /// against the part, an element of a shadow tree (https://drafts.csswg.org/css-shadow-1/#part). The originating element
    /// (the shadow host) is matched by <see cref="MatchesOriginatingElement"/>.
    /// </summary>
    public static bool MatchesPart(ComplexSelector selector, Element part)
    {
        var context = new SelectorContext(part.GetRoot());
        var afterPart = false;
        s_matchDepth++;
        try
        {
            foreach (var simple in selector.Compounds[^1].Selectors)
            {
                // The pseudo-classes that follow a pseudo-element of the part (e.g. :hover in ::part(label)::before:hover) are
                // matched against the part, like the ones that follow a pseudo-element are matched against its originating element
                if (simple is PseudoElementSelector pseudoElement)
                {
                    afterPart |= pseudoElement.Name == "part";
                    continue;
                }

                if (afterPart && !MatchesSimple(simple, part, context))
                    return false;
            }

            return true;
        }
        finally
        {
            ExitMatch();
        }
    }

    /// <summary>
    /// Matches the compound selector at <paramref name="index"/> and the ones on its left against <paramref name="node"/>.
    /// For relative selectors (:has()), <paramref name="anchor"/> is the element the leading combinator is relative to.
    /// </summary>
    private static bool MatchesFrom(ComplexSelector selector, int index, Node node, in SelectorContext context, Element? anchor)
        => MatchFrom(selector, index, node, context, anchor) == MatchResult.Matches;

    /// <summary>
    /// The result of matching the compound selectors on the left of a combinator. A failure tells which other candidates
    /// cannot match either, so that the descendant and subsequent-sibling combinators do not try them (as in Blink): without
    /// it, a selector with several descendant combinators (e.g. "div div div span") backtracks exponentially.
    /// </summary>
    internal enum MatchResult : byte
    {
        Matches,

        /// <summary>The selector does not match the element, but may match another candidate.</summary>
        FailsLocally,

        /// <summary>The selector does not match the element nor its previous siblings (the next candidates of a subsequent-sibling combinator).</summary>
        FailsAllSiblings,

        /// <summary>The selector does not match the element nor its ancestors (the next candidates of a descendant combinator), nor their siblings.</summary>
        FailsCompletely,
    }

    private static MatchResult MatchFrom(ComplexSelector selector, int index, Node node, in SelectorContext context, Element? anchor)
    {
        // The child and next-sibling combinators have a single candidate: a chain of them (e.g. "a > a > ... > a") is matched by this loop
        while (true)
        {
            // The compound selectors on the left of the other combinators are matched by a nested call: a long selector goes on a new stack
            if (index >= StackCheckInterval && index % StackCheckInterval == 0 && !StackGuard.HasSufficientStack)
                return MatchFromOnNewStack(selector, index, node, context, anchor);

            if (!MatchesCompound(selector.Compounds[index], node, context))
                return MatchResult.FailsLocally;

            if (index == 0)
            {
                if (anchor is null)
                    return MatchResult.Matches;

                // The leading combinator of a relative selector is relative to the anchor element
                return IsRelated(selector.RelativeCombinator ?? Combinator.Descendant, node, anchor, context) ? MatchResult.Matches : MatchResult.FailsLocally;
            }

            // (MatchCombinator handles the nodes without candidate, and the contexts that depend on the combinator)
            Element? candidate = null;
            switch (selector.Combinators[index - 1])
            {
                case Combinator.Child:
                    candidate = GetParentElement(node, context);
                    break;

                case Combinator.NextSibling when context.ShadowHost is null && context.UseInstanceRoot is null && context.VisitedLink is null:
                    candidate = PreviousElementSibling(node);
                    break;
            }

            if (candidate is null)
                return MatchCombinator(selector, index, node, context, anchor);

            node = candidate;
            index--;
        }
    }

    private const int StackCheckInterval = 32;

    private static MatchResult MatchFromOnNewStack(ComplexSelector selector, int index, Node node, SelectorContext context, Element? anchor)
        => RunOnNewStack(() => MatchFrom(selector, index, node, context, anchor));

    /// <summary>Returns the parent of a node for the combinators: the shadow host is the parent of its shadow root in the context of the shadow tree.</summary>
    private static Element? GetParentElement(Node node, in SelectorContext context)
    {
        // The shadow host is the root of the shadow tree: its ancestors are not in the tree
        if (context.ShadowHost is { } shadowHost && ReferenceEquals(node, shadowHost))
            return null;

        if (context.IsUseInstanceRoot(node))
            return null;

        var parent = node.ParentNode;
        if (parent?.AsElement is { } element)
            return element;

        return parent is ShadowRoot shadowRoot && context.ShadowHost is { } host && ReferenceEquals(shadowRoot.Host, host) ? host : null;
    }

    /// <summary>Matches the combinator on the left of the compound selector at <paramref name="index"/> and the compound selectors on its left.</summary>
    private static MatchResult MatchCombinator(ComplexSelector selector, int index, Node node, in SelectorContext context, Element? anchor)
    {
        var combinator = selector.Combinators[index - 1];
        switch (combinator)
        {
            case Combinator.Child:
            {
                var parent = GetParentElement(node, context);
                if (parent is null)
                    return MatchesTreeRoot(selector, index, context, anchor) && ReferenceEquals(node.ParentNode, context.ScopingRoot) ? MatchResult.Matches : MatchResult.FailsCompletely;

                return MatchFrom(selector, index - 1, parent, context, anchor);
            }

            case Combinator.Descendant:
            {
                var parent = GetParentElement(node, context);
                if (parent is not null)
                {
                    var result = MatchCandidates(selector, index, parent, context, anchor, ancestors: true);
                    if (result != MatchResult.FailsLocally)
                        return result;
                }

                return MatchesTreeRoot(selector, index, context, anchor) && ReferenceEquals(node.GetRoot(), context.ScopingRoot) ? MatchResult.Matches : MatchResult.FailsCompletely;
            }

            // The shadow host has no siblings in its shadow tree
            case Combinator.NextSibling or Combinator.SubsequentSibling when context.ShadowHost is { } shadowHost && ReferenceEquals(node, shadowHost):
                return MatchResult.FailsAllSiblings;

            // The root of a use-element shadow tree is the only child of its shadow root
            case Combinator.NextSibling or Combinator.SubsequentSibling when context.IsUseInstanceRoot(node):
                return MatchResult.FailsAllSiblings;

            case Combinator.NextSibling:
            {
                // (the links on the left of a sibling combinator are unvisited: see SelectorContext.VisitedLink)
                var sibling = PreviousElementSibling(node);
                if (sibling is null)
                    return MatchResult.FailsAllSiblings;

                if (context.VisitedLink is null)
                    return MatchFrom(selector, index - 1, sibling, context, anchor);

                var unvisitedContext = context with { VisitedLink = null };
                return MatchFrom(selector, index - 1, sibling, unvisitedContext, anchor);
            }

            case Combinator.SubsequentSibling:
            {
                if (context.VisitedLink is null)
                    return MatchSubsequentSiblings(selector, index, node, context, anchor);

                var unvisitedContext = context with { VisitedLink = null };
                return MatchSubsequentSiblings(selector, index, node, unvisitedContext, anchor);
            }
        }

        return MatchResult.FailsLocally;
    }

    /// <summary>
    /// Matches the compound selectors on the left of a descendant or subsequent-sibling combinator against its candidates: an
    /// element, then its ancestors or its previous siblings. Returns <see cref="MatchResult.FailsLocally"/> when it fails locally for all of them.
    /// </summary>
    private static MatchResult MatchCandidates(ComplexSelector selector, int index, Element start, in SelectorContext context, Element? anchor, bool ancestors)
    {
        // The first candidates often match, and most walks are short: when the candidates are cheap to match, the last result of the
        // combinator is only used once a walk of the query was long
        var candidate = start;
        if (!selector.HasNestedListBeforeCombinator)
        {
            var count = 0;
            do
            {
                var result = MatchFrom(selector, index - 1, candidate, context, anchor);
                if (EndsWalk(result, ancestors))
                    return result;

                if (GetNextCandidate(candidate, context, ancestors) is not { } next)
                    return MatchResult.FailsLocally;

                candidate = next;
                count++;
            }
            while (count < MaxDirectCandidateCount && SelectorMatchingCache.CurrentCombinatorResults is null);
        }

        return MatchCandidatesOnce(selector, index, start, candidate, context, anchor, ancestors);
    }

    /// <summary>The number of candidates that are matched before the results of the combinators are remembered, when they are cheap to match.</summary>
    private const int MaxDirectCandidateCount = 4;

    /// <summary>
    /// Matches the candidates of a combinator from <paramref name="next"/>: the ones from <paramref name="start"/> to it, if any,
    /// failed locally. In a query, the last result of the combinator (see <see cref="CombinatorResults"/>) ends the walk at the
    /// candidate it is known for, and the result of this walk replaces it.
    /// </summary>
    private static MatchResult MatchCandidatesOnce(ComplexSelector selector, int index, Element start, Element next, in SelectorContext context, Element? anchor, bool ancestors)
    {
        // (the results depend on the anchor of :has(), and on the link of a visited style)
        var useResults = anchor is null && context.VisitedLink is null;
        Element? knownStart = null;
        var knownResult = MatchResult.FailsLocally;
        if (useResults)
        {
            knownStart = SelectorMatchingCache.CurrentCombinatorResults?.Get(selector, index, context, out knownResult);
            if (ReferenceEquals(knownStart, start))
                return knownResult;

            // A candidate that matches is also one of the candidates of the elements after it: the nearer ones are not tried. A match
            // on a deep tree would otherwise go through all the levels of the nested lists for each element.
            if (knownStart is not null && knownResult == MatchResult.Matches && IsNearCandidate(next, knownStart, context, ancestors))
            {
                SelectorMatchingCache.CurrentCombinatorResults!.Set(selector, index, context, start, MatchResult.Matches);
                return MatchResult.Matches;
            }
        }

        var result = MatchResult.FailsLocally;
        for (var candidate = next; candidate is not null; candidate = GetNextCandidate(candidate, context, ancestors))
        {
            if (ReferenceEquals(candidate, knownStart))
            {
                result = knownResult;
                break;
            }

            var candidateResult = MatchFrom(selector, index - 1, candidate, context, anchor);
            if (EndsWalk(candidateResult, ancestors))
            {
                result = candidateResult;
                break;
            }
        }

        if (useResults)
        {
            SelectorMatchingCache.Current?.GetOrCreateCombinatorResults().Set(selector, index, context, start, result);
        }

        return result;
    }

    /// <summary>Whether <paramref name="target"/> is one of the first candidates from <paramref name="candidate"/>.</summary>
    private static bool IsNearCandidate(Element candidate, Element target, in SelectorContext context, bool ancestors)
    {
        Element? current = candidate;
        for (var i = 0; i < MaxDirectCandidateCount && current is not null; i++)
        {
            if (ReferenceEquals(current, target))
                return true;

            current = GetNextCandidate(current, context, ancestors);
        }

        return false;
    }

    private static Element? GetNextCandidate(Element candidate, in SelectorContext context, bool ancestors) => ancestors ? GetParentElement(candidate, context) : PreviousElementSibling(candidate);

    /// <summary>Whether the result of a candidate is the one of the combinator: when the selector fails completely for a candidate, it fails for the next ones too, because their own candidates were tried.</summary>
    private static bool EndsWalk(MatchResult result, bool ancestors) => result is MatchResult.Matches or MatchResult.FailsCompletely || (!ancestors && result == MatchResult.FailsAllSiblings);

    /// <summary>
    /// Whether the compound selectors on the left of the combinator at <paramref name="index"/> are only the scoping root of an
    /// implicit @scope rule whose root is a tree root (see <see cref="SelectorContext.ScopesTreeRoot"/>): the root node, which is
    /// not an element, is the parent of the elements at the top of the tree.
    /// </summary>
    private static bool MatchesTreeRoot(ComplexSelector selector, int index, in SelectorContext context, Element? anchor)
    {
        if (!context.ScopesTreeRoot || index != 1 || anchor is not null || context.ScopingRoot is null or Element)
            return false;

        foreach (var simple in selector.Compounds[0].Selectors)
        {
            if (simple is not (NestingSelector { Parent: null } or PseudoClassSelector { Kind: PseudoClass.Scope }))
                return false;
        }

        return true;
    }

    private static MatchResult MatchSubsequentSiblings(ComplexSelector selector, int index, Node node, in SelectorContext context, Element? anchor)
    {
        // Trying the previous siblings of each child of a large parent is quadratic: their results are shared by the elements of a
        // query or of a style update, once a second element needs more than the results of its nearest siblings
        SelectorMatchingCache? cache = null;
        if (anchor is null && node.AsElement is { } element && node.ParentNode is { } parent && parent.ChildCount >= MinCachedElementIndexChildCount)
        {
            cache = SelectorMatchingCache.GetCurrent(context);
            if (cache is not null && cache.TryGetSubsequentSiblings(parent, selector, index, context, out var results))
                return MatchSubsequentSiblingsCached(selector, index, element, parent, context, cache, results);
        }

        if (cache is null)
        {
            var previous = PreviousElementSibling(node);
            var siblingResult = previous is null ? MatchResult.FailsLocally : MatchCandidates(selector, index, previous, context, anchor, ancestors: false);
            return siblingResult == MatchResult.FailsLocally ? MatchResult.FailsAllSiblings : siblingResult;
        }

        // When the selector fails for all the siblings of a sibling, it fails for the next ones too: their previous siblings were tried
        var count = 0;
        for (var sibling = PreviousElementSibling(node); sibling is not null; sibling = PreviousElementSibling(sibling))
        {
            var result = MatchFrom(selector, index - 1, sibling, context, anchor);
            if (result != MatchResult.FailsLocally)
                return result;

            if (++count == MinCachedElementIndexChildCount)
            {
                cache.SetSubsequentSiblings(node.ParentNode!, selector, index, context, results: null);
            }
        }

        return MatchResult.FailsAllSiblings;
    }

    /// <summary>
    /// Matches the compound selectors on the left of a subsequent-sibling combinator against the previous siblings of an
    /// element, as <see cref="MatchSubsequentSiblings"/> does: the result is the one of the nearest previous sibling that does not
    /// fail locally, and the results of the siblings are computed once for all the children, in order.
    /// </summary>
    private static MatchResult MatchSubsequentSiblingsCached(ComplexSelector selector, int index, Element element, Node parent, in SelectorContext context, SelectorMatchingCache cache, SubsequentSiblingResults? results)
    {
        if (results is null)
        {
            results = new SubsequentSiblingResults(GetElementChildren(parent));
            cache.SetSubsequentSiblings(parent, selector, index, context, results);
        }

        var position = GetElementIndex(element, parent);
        while (results.Count < position)
        {
            var i = results.Count;
            var result = MatchFrom(selector, index - 1, results.Elements[i], context, anchor: null);
            if (result == MatchResult.FailsLocally && i > 0)
            {
                result = results.Results[i - 1];
            }

            results.Results[i] = result;
            results.Count = i + 1;
        }

        if (position == 0 || results.Results[position - 1] == MatchResult.FailsLocally)
            return MatchResult.FailsAllSiblings;

        return results.Results[position - 1];
    }

    private static Element[] GetElementChildren(Node parent)
    {
        var count = 0;
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child.IsElement)
            {
                count++;
            }
        }

        var elements = new Element[count];
        var i = 0;
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child.AsElement is { } element)
            {
                elements[i++] = element;
            }
        }

        return elements;
    }

    private static Element? PreviousElementSibling(Node node)
    {
        for (var sibling = node.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
        {
            if (sibling.AsElement is { } element)
                return element;
        }

        return null;
    }

    private static bool IsRelated(Combinator combinator, Node node, Element anchor, in SelectorContext context) => combinator switch
    {
        Combinator.Child => ReferenceEquals(GetParentElement(node, context), anchor),
        Combinator.Descendant => IsDescendant(node, anchor, context),
        Combinator.NextSibling => ReferenceEquals(PreviousElementSibling(node), anchor),
        _ => IsFollowingSibling(node, anchor),
    };

    private static bool IsDescendant(Node node, Element anchor, in SelectorContext context)
    {
        for (var ancestor = GetParentElement(node, context); ancestor is not null; ancestor = GetParentElement(ancestor, context))
        {
            if (ReferenceEquals(ancestor, anchor))
                return true;
        }

        return false;
    }

    private static bool IsFollowingSibling(Node node, Element anchor)
    {
        for (var sibling = node.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
        {
            if (ReferenceEquals(sibling, anchor))
                return true;
        }

        return false;
    }

    private static bool MatchesCompound(CompoundSelector compound, Node node, in SelectorContext context, bool ignorePseudoElements = false)
    {
        if (node.AsElement is not { } element)
            return false;

        // (the rare cases are in another method: this one is called for each element that a selector tries)
        if (ignorePseudoElements || (context.ShadowHost is { } shadowHost && ReferenceEquals(element, shadowHost)))
            return MatchesHostOrOriginatingElement(compound, element, context, ignorePseudoElements);

        if (compound.SingleClass is { } classSelector)
            return MatchesClass(classSelector, element);

        foreach (var selector in compound.Selectors)
        {
            if (!MatchesSimple(selector, element, context))
                return false;
        }

        return true;
    }

    /// <summary>Matches a compound selector against the shadow host of the context, or against the originating element of its pseudo-elements.</summary>
    private static bool MatchesHostOrOriginatingElement(CompoundSelector compound, Element element, in SelectorContext context, bool ignorePseudoElements)
    {
        // The shadow host is featureless in the context of its shadow tree (https://drafts.csswg.org/css-scoping/#host-element-in-tree)
        var featureless = context.ShadowHost is not null && ReferenceEquals(element, context.ShadowHost);
        var stateContext = default(SelectorContext);
        scoped ref readonly var currentContext = ref context;
        foreach (var selector in compound.Selectors)
        {
            if (ignorePseudoElements && selector is PseudoElementSelector pseudoElement)
            {
                // The pseudo-classes that follow ::part() apply to the part (see MatchesPart); the :only-child that follows a view
                // transition pseudo-element applies to the pseudo-element in its tree (see StyleEngine.MatchesPseudoElement)
                if (pseudoElement.Name == "part" || pseudoElement.Name.StartsWith("view-transition", StringComparison.Ordinal))
                    break;

                // The pseudo-classes that follow a scroll navigation pseudo-element match its own state
                if (pseudoElement.Name is Layout.ScrollControls.Marker or Layout.ScrollControls.MarkerGroup or Layout.ScrollControls.ButtonRuleName)
                {
                    stateContext = currentContext with { MatchesPseudoElementState = true };
                    currentContext = ref stateContext;
                }

                continue;
            }

            if (featureless ? !MatchesFeaturelessHost(selector, element, currentContext) : !MatchesSimple(selector, element, currentContext))
                return false;
        }

        // :has() alone does not make a compound selector match the featureless host (:host:has(.a) does)
        if (featureless && !HasFeaturelessHostFeature(compound))
            return false;

        // The universal selector implied by a default namespace never matches the featureless host, except in a compound
        // selector that only contains :host (https://drafts.csswg.org/selectors-4/#featureless): :is(:host) does not match
        if (featureless && compound.Selectors[0] is TypeSelector { Implicit: true } && !IsHostOnlyCompound(compound))
            return false;

        return true;
    }

    private static bool IsHostOnlyCompound(CompoundSelector compound)
    {
        foreach (var selector in compound.Selectors.AsSpan()[1..])
        {
            switch (selector)
            {
                case PseudoElementSelector:
                    return true;

                case PseudoClassSelector { Kind: PseudoClass.Host or PseudoClass.HostFunction or PseudoClass.HostContext }:
                    break;

                default:
                    return false;
            }
        }

        return true;
    }

    private static bool HasFeaturelessHostFeature(CompoundSelector compound)
    {
        foreach (var selector in compound.Selectors)
        {
            if (selector is not (PseudoClassSelector { Kind: PseudoClass.Has } or PseudoElementSelector or TypeSelector { Implicit: true }))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Matches a simple selector against the featureless shadow host: only :host, :host() and :host-context() (and the
    /// logical pseudo-classes containing them), and :scope and &amp; when the host is the scoping root, match it.
    /// </summary>
    private static bool MatchesFeaturelessHost(SimpleSelector selector, Element host, in SelectorContext context)
    {
        // The host also matches :scope and & when it is the scoping root (https://drafts.csswg.org/css-cascade-6/#scoped-rules)
        if (selector is NestingSelector nesting)
            return nesting.Parent is { } parent ? MatchesNestingParent(nesting, parent, host, context) : ReferenceEquals(context.ScopingRoot, host);

        // The universal selector implied by the default namespace does not apply to the featureless host
        if (selector is TypeSelector { Implicit: true })
            return true;

        if (selector is not PseudoClassSelector pseudoClass)
            return false;

        switch (pseudoClass.Kind)
        {
            case PseudoClass.Host:
                return true;

            case PseudoClass.Scope:
                return ReferenceEquals(context.ScopingRoot, host);

            case PseudoClass.HostFunction:
                // The argument is matched against the host in the context of its own tree
                return MatchesArgument(pseudoClass.Argument!, host, new SelectorContext(context.ScopingRoot) { VisitedLink = context.VisitedLink });

            case PseudoClass.HostContext:
                for (Node? node = host; node is not null; node = node is ShadowRoot shadowRoot ? shadowRoot.Host : node.ParentNode)
                {
                    if (node is Element ancestor && MatchesArgument(pseudoClass.Argument!, ancestor, new SelectorContext(context.ScopingRoot)))
                        return true;
                }

                return false;

            case PseudoClass.Is or PseudoClass.Where:
                foreach (var complex in pseudoClass.Argument!.Selectors)
                {
                    if (complex.Compounds.Length == 1 && MatchesCompound(complex.Compounds[0], host, context))
                        return true;
                }

                return false;

            case PseudoClass.Not:
            {
                // A negation only matches the featureless host when one of its arguments is able to match it (:not(:not(:host))
                // matches; :not(div) and :host:not(:hover) do not: https://drafts.csswg.org/selectors-4/#featureless)
                var canMatch = false;
                foreach (var complex in pseudoClass.Argument!.Selectors)
                {
                    if (complex.Compounds.Length != 1 || !CanMatchFeaturelessHost(complex.Compounds[0]))
                        continue;

                    if (MatchesCompound(complex.Compounds[0], host, context))
                        return false;

                    canMatch = true;
                }

                return canMatch;
            }

            case PseudoClass.Has:
                // The descendants of the host are the elements of its shadow tree
                return MatchesHas(pseudoClass.Argument!, host, context);

            default:
                return false;
        }
    }

    /// <summary>Returns whether every simple selector of a compound selector is able to match a featureless shadow host.</summary>
    private static bool CanMatchFeaturelessHost(CompoundSelector compound)
    {
        foreach (var selector in compound.Selectors)
        {
            switch (selector)
            {
                case NestingSelector or PseudoElementSelector or TypeSelector { Implicit: true }:
                case PseudoClassSelector { Kind: PseudoClass.Host or PseudoClass.HostFunction or PseudoClass.HostContext or PseudoClass.Scope or PseudoClass.Has }:
                    break;

                case PseudoClassSelector { Kind: PseudoClass.Is or PseudoClass.Where or PseudoClass.Not, Argument: { } argument }:
                    if (!argument.Selectors.Any(static complex => complex.Compounds.Length == 1 && CanMatchFeaturelessHost(complex.Compounds[0])))
                        return false;

                    break;

                default:
                    return false;
            }
        }

        return true;
    }

    private static bool IsHtmlElementInHtmlDocument(Element element) => element.IsHtmlNamespace && element.NodeDocument.IsHtmlDocument;

    private static bool MatchesSimple(SimpleSelector selector, Element element, in SelectorContext context)
    {
        switch (selector)
        {
            case TypeSelector type:
                if (!type.Namespace.Matches(element.NamespaceUri))
                    return false;

                if (type.LocalName is null)
                    return true;

                return IsHtmlElementInHtmlDocument(element) ? MatchesHtmlLocalName(type, element) : type.LocalName == element.LocalName;

            case NestingSelector nesting:
                // Outside of a style rule, & represents the scoping root (https://drafts.csswg.org/css-nesting/#nest-selector)
                if (nesting.Parent is { } parent)
                    return MatchesNestingParent(nesting, parent, element, context);

                return context.IsScopingElement(element);

            case IdSelector id:
                if (element.IdValue is not { } elementId)
                    return false;

                return element.NodeDocument.Mode == DocumentMode.Quirks ? InfraAscii.EqualsIgnoreAsciiCase(elementId, id.Id) : elementId == id.Id;

            case ClassSelector classSelector:
                return MatchesClass(classSelector, element);

            case ClassPrefixSelector classPrefix:
                return MatchesClassPrefix(classPrefix, element);

            case AttributeSelector attribute:
                return MatchesAttribute(attribute, element);

            // (as in MatchesPseudoClass, without the cost of calling this large method at each level of the nested lists)
            case PseudoClassSelector { Kind: PseudoClass.Is or PseudoClass.Where or PseudoClass.Not } logical:
                return MatchesArgument(logical.Argument!, element, context) == (logical.Kind != PseudoClass.Not);

            case PseudoClassSelector pseudoClass:
                return MatchesPseudoClass(pseudoClass, element, context);

            default:
                // Pseudo-elements never match elements
                return false;
        }
    }

    private static bool MatchesClass(ClassSelector selector, Element element)
    {
        if (SelectorHints.CanCheckIdAndClass(element.NodeDocument))
            return selector.IsClassToken && element.HasClass(selector.ClassName);

        return MatchesQuirksOrAnimatedClass(selector, element);
    }

    /// <summary>Matches a class selector in a document in quirks mode, or whose classes may be animated.</summary>
    private static bool MatchesQuirksOrAnimatedClass(ClassSelector selector, Element element)
    {
        var quirks = element.NodeDocument.Mode == DocumentMode.Quirks;
        foreach (var className in element.GetStyleClassNames())
        {
            if (quirks ? InfraAscii.EqualsIgnoreAsciiCase(className, selector.ClassName) : className == selector.ClassName)
                return true;
        }

        return false;
    }

    private static bool MatchesClassPrefix(ClassPrefixSelector selector, Element element)
    {
        // Like a class selector, the prefix is matched ASCII case-insensitively in quirks mode (https://github.com/w3c/csswg-drafts/issues/14787)
        var quirks = element.NodeDocument.Mode == DocumentMode.Quirks;
        var prefix = selector.Prefix;
        foreach (var className in element.GetStyleClassNames())
        {
            if (className.Length > prefix.Length && className[prefix.Length] != '-' && (quirks ? InfraAscii.EqualsIgnoreAsciiCase(className.AsSpan(0, prefix.Length), prefix) : className.StartsWith(prefix, StringComparison.Ordinal)))
                return true;
        }

        return false;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Attribute selectors (https://drafts.csswg.org/selectors-4/#attribute-selectors)
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Matches a compound selector made only of type, ID, class and attribute selectors (see <see cref="SelectorHints.IsSimpleCompound"/>)
    /// against an element of a document that is not in quirks mode and whose classes are not animated: the IDs and the classes
    /// are compared case-sensitively.
    /// </summary>
    internal static bool MatchesSimpleCompound(CompoundSelector compound, Element element, bool isHtmlDocument)
    {
        var isHtml = isHtmlDocument && element.IsHtmlNamespace;
        foreach (var simple in compound.Selectors)
        {
            var matches = simple switch
            {
                TypeSelector type => type.Namespace.Matches(element.NamespaceUri) && (type.LocalName is null || (isHtml ? MatchesHtmlLocalName(type, element) : type.LocalName == element.LocalName)),
                IdSelector id => element.IdValue == id.Id,
                ClassSelector classSelector => classSelector.IsClassToken && element.HasClass(classSelector.ClassName),
                AttributeSelector attribute => MatchesAttribute(attribute, element, isHtml),
                _ => false,
            };

            if (!matches)
                return false;
        }

        return true;
    }

    /// <summary>Matches the local name of a type selector against an HTML element of an HTML document: comparing the tag ids costs less than comparing the names.</summary>
    private static bool MatchesHtmlLocalName(TypeSelector type, Element element) => type.LowercaseTagId != Html.TagId.Unknown ? element.TagId == type.LowercaseTagId : type.LowercaseLocalName == element.LocalName;

    private static bool MatchesAttribute(AttributeSelector selector, Element element) => MatchesAttribute(selector, element, IsHtmlElementInHtmlDocument(element));

    private static bool MatchesAttribute(AttributeSelector selector, Element element, bool isHtml)
    {
        var name = isHtml ? selector.LowercaseName : selector.Name;
        for (var i = 0; i < element.AttributeCount; i++)
        {
            // The name is matched ASCII case-insensitively on the HTML elements of an HTML document, whatever the namespace
            // of the attribute (https://html.spec.whatwg.org/multipage/semantics-other.html#case-sensitivity-of-selectors)
            if (name != element.GetAttributeLocalName(i))
                continue;

            var ns = element.GetAttributeNamespace(i);
            if (!selector.Namespace.Matches(ns))
                continue;

            if (selector.Operator == AttributeOperator.Exists)
                return true;

            var ignoreCase = selector.CaseSensitivity switch
            {
                AttributeCaseSensitivity.Insensitive => true,
                AttributeCaseSensitivity.Sensitive => false,
                _ => isHtml && ns is null && selector.IsDefaultCaseInsensitiveHtml,
            };

            if (MatchesAttributeValue(selector, element.GetAttributeValue(i), ignoreCase))
                return true;
        }

        return false;
    }

    private static bool MatchesAttributeValue(AttributeSelector selector, string actual, bool ignoreCase)
    {
        var expected = selector.Value;
        switch (selector.Operator)
        {
            case AttributeOperator.Equals:
                return Equals(actual, expected, ignoreCase);

            case AttributeOperator.Includes:
                if (expected.Length == 0 || selector.ValueHasWhitespace)
                    return false;

                foreach (var range in actual.AsSpan().SplitAny(" \t\n\r\f"))
                {
                    if (Equals(actual.AsSpan(range), expected, ignoreCase))
                        return true;
                }

                return false;

            case AttributeOperator.DashMatch:
                return Equals(actual, expected, ignoreCase) || (actual.Length > expected.Length && actual[expected.Length] == '-' && Equals(actual.AsSpan(0, expected.Length), expected, ignoreCase));

            case AttributeOperator.Prefix:
                return expected.Length > 0 && actual.Length >= expected.Length && Equals(actual.AsSpan(0, expected.Length), expected, ignoreCase);

            case AttributeOperator.Suffix:
                return expected.Length > 0 && actual.Length >= expected.Length && Equals(actual.AsSpan(actual.Length - expected.Length), expected, ignoreCase);

            case AttributeOperator.Substring:
                return expected.Length > 0 && SubstringSearch.Contains(actual, expected, ignoreCase);
        }

        return false;
    }

    /// <summary>The number of characters of a language and of the ranges of a <c>:lang()</c> selector whose comparison costs less than remembering its result.</summary>
    private const int MaxDirectLanguageMatchLength = 128;

    /// <summary>
    /// Whether a language matches a range of a <c>:lang()</c> selector. The result for a long language or for a long list of ranges is
    /// remembered: the elements that inherit the language share its string.
    /// </summary>
    private static bool MatchesLanguage(PseudoClassSelector selector, string language, SelectorMatchingCache? cache)
    {
        if (cache is null || IsShortMatch(selector, language))
            return MatchesLanguageRanges(selector, language);

        if (!cache.LanguageMatches.TryGetValue((language, selector), out var result))
        {
            result = MatchesLanguageRanges(selector, language);
            cache.LanguageMatches[(language, selector)] = result;
        }

        return result;

        static bool IsShortMatch(PseudoClassSelector selector, string language)
        {
            var length = 0;
            foreach (var range in selector.Strings)
            {
                length += language.Length + range.Length;
                if (length > MaxDirectLanguageMatchLength)
                    return false;
            }

            return true;
        }
    }

    private static bool MatchesLanguageRanges(PseudoClassSelector selector, string language)
    {
        foreach (var range in selector.Strings)
        {
            if (HtmlElementStates.MatchesLanguageRange(language, range))
                return true;
        }

        return false;
    }

    /// <summary>Ordinal or ASCII case-insensitive comparison (non-ASCII characters are compared exactly).</summary>
    private static bool Equals(ReadOnlySpan<char> actual, string expected, bool ignoreCase) => ignoreCase ? InfraAscii.EqualsIgnoreAsciiCase(actual, expected) : actual.SequenceEqual(expected);

    // ----------------------------------------------------------------------------------------------------------------
    // Pseudo-classes
    // ----------------------------------------------------------------------------------------------------------------

    private static bool MatchesPseudoClass(PseudoClassSelector selector, Element element, in SelectorContext context)
    {
        // https://drafts.csswg.org/css-overflow-5/#scroll-focus-pseudos: the pseudo-classes of a scroll navigation pseudo-element
        // (also the ones in the arguments of the logical pseudo-classes that follow it)
        if (context.MatchesPseudoElementState && selector.Kind is not (PseudoClass.Is or PseudoClass.Where or PseudoClass.Not))
            return context.PseudoElement is { } pseudoElement && Layout.ScrollControls.MatchesState(selector.Kind, element, pseudoElement);

        switch (selector.Kind)
        {
            case PseudoClass.Is or PseudoClass.Where:
                return MatchesArgument(selector.Argument!, element, context);

            case PseudoClass.Not:
                return !MatchesArgument(selector.Argument!, element, context);

            case PseudoClass.Has:
                return MatchesHas(selector.Argument!, element, context);

            case PseudoClass.Root:
                // https://w3c.github.io/webvtt/#the-cue-pseudo-element: the root of the tree of ::cue() is the list of WebVTT
                // node objects of the cue
                if (element is WebVtt.WebVttElement vttElement)
                    return vttElement.Kind == WebVtt.WebVttElementKind.CueRoot;

                return element.ParentNode is Document && !context.IsUseInstanceRoot(element);

            case PseudoClass.Empty:
                for (var child = element.FirstChild; child is not null; child = child.NextSibling)
                {
                    if (child.IsElement || (child is Text text && text.Length > 0))
                        return false;
                }

                return true;

            case PseudoClass.FirstChild:
                return context.IsUseInstanceRoot(element) || PreviousElementSibling(element) is null;

            case PseudoClass.LastChild:
                return context.IsUseInstanceRoot(element) || NextElementSibling(element) is null;

            case PseudoClass.OnlyChild:
                return context.IsUseInstanceRoot(element) || (PreviousElementSibling(element) is null && NextElementSibling(element) is null);

            case PseudoClass.FirstOfType:
                return CountSiblings(element, forward: false, sameType: true, filter: null, context) == 0;

            case PseudoClass.LastOfType:
                return CountSiblings(element, forward: true, sameType: true, filter: null, context) == 0;

            case PseudoClass.OnlyOfType:
                return CountSameTypeSiblings(element, context) == 0;

            case PseudoClass.NthChild or PseudoClass.NthLastChild:
                // With "of S", only the elements matching S are counted, and the element must match S
                if (selector.Argument is not null && !MatchesArgument(selector.Argument, element, context))
                    return false;

                return selector.Nth.Matches(1 + CountSiblings(element, forward: selector.Kind == PseudoClass.NthLastChild, sameType: false, selector.Argument, context));

            case PseudoClass.NthOfType or PseudoClass.NthLastOfType:
                return selector.Nth.Matches(1 + CountSiblings(element, forward: selector.Kind == PseudoClass.NthLastOfType, sameType: true, filter: null, context));

            case PseudoClass.Scope:
                // When the scoping root is not an element (a document, a fragment or a shadow root), there is no scoping
                // element: :scope then represents the root of the tree, like :root (web-compatible behavior checked by WPT), except
                // in the rules of an implicit @scope rule (see SelectorContext.ScopesTreeRoot)
                return context.IsScopingElement(element);

            case PseudoClass.Host or PseudoClass.HostFunction or PseudoClass.HostContext:
                // Only the featureless shadow host matches them, in the context of its shadow tree (querying never matches it)
                return false;

            case PseudoClass.HasSlotted:
                return element is HtmlSlotElement slot && HasFlattenedAssignedNodes(slot);

            case PseudoClass.AnyLink:
                return HtmlElementStates.IsLink(element);

            case PseudoClass.Link:
                return HtmlElementStates.IsLink(element) && !ReferenceEquals(element, context.VisitedLink);

            case PseudoClass.Visited:
                return context.VisitedLink is { } visitedLink && ReferenceEquals(element, visitedLink);

            case PseudoClass.Target:
                // The target element of a text directive can be in a shadow tree
                return element.IsConnected && ReferenceEquals(HtmlElementStates.GetTargetElement(element.NodeDocument), element);

            case PseudoClass.TargetWithin:
                return element.IsConnected && HtmlElementStates.GetTargetElement(element.NodeDocument) is { } target && element.IsShadowIncludingInclusiveAncestorOf(target);

            case PseudoClass.TargetCurrent or PseudoClass.TargetBefore or PseudoClass.TargetAfter:
                // https://drafts.csswg.org/css-overflow-5/#active-scroll-marker: the scroll marker elements (the links of a
                // scroll marker group container); the state is the one of the last snapshot of the layout
                return element.IsConnected && element.NodeDocument.LayoutEngineOrNull is { } layoutEngine && layoutEngine.MatchesScrollMarkerState(selector.Kind, element, pseudoElement: null);

            case PseudoClass.Focus:
                return FocusModel.HasFocusForSelector(element);

            case PseudoClass.FocusVisible:
                return FocusModel.HasFocusVisible(element);

            case PseudoClass.FocusWithin:
                return FocusModel.HasFocusWithin(element);

            case PseudoClass.Hover:
                return UserActionStates.IsHovered(element);

            case PseudoClass.Active:
                return UserActionStates.IsActive(element);

            case PseudoClass.Lang:
            {
                var cache = SelectorMatchingCache.Current;
                var language = HtmlElementStates.GetSharedLanguage(element, cache?.Languages);
                return language is not null && MatchesLanguage(selector, language, cache);
            }

            case PseudoClass.Dir:
                return selector.Strings[0] switch
                {
                    "ltr" => HtmlElementStates.IsLeftToRight(element),
                    "rtl" => !HtmlElementStates.IsLeftToRight(element),
                    _ => false,
                };

            case PseudoClass.Defined:
                return element.CustomElementState is CustomElementState.Uncustomized or CustomElementState.Custom;

            case PseudoClass.ActiveViewTransition:
                // https://drafts.csswg.org/css-view-transitions-2/#the-active-view-transition-pseudo: the root element of a
                // document that has an active view transition, and the root element of a scoped view transition (as in
                // Chromium: the pseudo-elements of a scoped view transition are selected from it)
                return element.NodeDocument.GetActiveViewTransition(element) is not null;

            case PseudoClass.ActiveViewTransitionType:
            {
                // https://drafts.csswg.org/css-view-transitions-2/#the-active-view-transition-type-pseudo: one of the types is
                // an active type of the transition
                if (element.NodeDocument.GetActiveViewTransition(element) is not { } transition)
                    return false;

                foreach (var type in selector.Strings!)
                {
                    if (transition.Types.Contains(type))
                        return true;
                }

                return false;
            }

            case PseudoClass.State:
                // https://html.spec.whatwg.org/multipage/custom-elements.html#selector-custom
                return element is HtmlElement htmlElement && htmlElement.HasCustomState(selector.Strings![0]);

            case PseudoClass.Enabled:
                return HtmlElementStates.IsEnabledCandidate(element) && !HtmlElementStates.IsActuallyDisabled(element);

            case PseudoClass.Disabled:
                return HtmlElementStates.IsActuallyDisabled(element);

            case PseudoClass.ReadWrite:
                return element.IsHtmlNamespace && HtmlElementStates.IsReadWrite(element);

            case PseudoClass.ReadOnly:
                return element.IsHtmlNamespace && !HtmlElementStates.IsReadWrite(element);

            case PseudoClass.PlaceholderShown:
                return HtmlElementStates.IsPlaceholderShown(element);

            case PseudoClass.Default:
                return HtmlElementStates.IsDefault(element);

            case PseudoClass.Checked:
                return HtmlElementStates.IsChecked(element);

            case PseudoClass.Indeterminate:
                return HtmlElementStates.IsIndeterminate(element);

            case PseudoClass.Required:
                return HtmlElementStates.IsRequired(element);

            case PseudoClass.Optional:
                return HtmlElementStates.IsOptional(element);

            case PseudoClass.Open:
                return HtmlElementStates.IsOpen(element);

            case PseudoClass.Valid:
                return HtmlElementStates.IsValid(element) == true;

            case PseudoClass.Invalid:
                return HtmlElementStates.IsValid(element) == false;

            case PseudoClass.UserValid:
                return HtmlElementStates.IsUserValid(element) == true;

            case PseudoClass.UserInvalid:
                return HtmlElementStates.IsUserValid(element) == false;

            case PseudoClass.InRange:
                return HtmlElementStates.IsInRange(element) == true;

            case PseudoClass.OutOfRange:
                return HtmlElementStates.IsInRange(element) == false;

            case PseudoClass.Heading:
                return HtmlElementStates.GetHeadingLevel(element) > 0;

            case PseudoClass.HeadingFunction:
                return selector.Levels.Contains(HtmlElementStates.GetHeadingLevel(element)) && HtmlElementStates.GetHeadingLevel(element) > 0;

            // The media pseudo-classes (https://html.spec.whatwg.org/multipage/semantics-other.html#selector-playing)
            case PseudoClass.Playing:
                return element is HtmlMediaElement { Paused: false };

            case PseudoClass.Paused:
                return element is HtmlMediaElement { Paused: true };

            case PseudoClass.Seeking:
                return element is HtmlMediaElement { Seeking: true };

            case PseudoClass.Buffering:
                return element is HtmlMediaElement { IsBuffering: true };

            case PseudoClass.Stalled:
                return element is HtmlMediaElement { IsBuffering: true, IsCurrentlyStalled: true };

            case PseudoClass.Muted:
                return element is HtmlMediaElement { IsMuted: true };

            // https://drafts.csswg.org/css-image-animation-1/#selectordef-animated-image: "elements representing a declarative image
            // where a animated image has been loaded"
            case PseudoClass.AnimatedImage:
                return element switch
                {
                    HtmlImageElement image => image.GetPaintImage() is { IsAnimated: true },
                    HtmlInputElement input => input.GetImageButtonPaintImage() is { IsAnimated: true },
                    HtmlVideoElement video => video.RepresentsPosterFrame && video.PosterImage is { IsAnimated: true },
                    _ => false,
                };

            // https://w3c.github.io/webvtt/#the-past-and-future-pseudo-classes: the WebVTT node objects of the cues that are
            // rendered, relative to the current playback position of their media element
            case PseudoClass.Past:
                return element is WebVtt.WebVttElement { IsPast: true };

            case PseudoClass.Future:
                return element is WebVtt.WebVttElement { IsFuture: true };

            case PseudoClass.PopoverOpen:
                return element is HtmlElement { IsPopoverShowing: true } popover && popover.PopoverAttributeState != PopoverState.None;

            // https://html.spec.whatwg.org/multipage/semantics-other.html#selector-modal: a modal dialog, or an element whose
            // fullscreen flag is set
            case PseudoClass.Modal:
                return element is HtmlDialogElement { IsModal: true } || element.HasFullscreenFlag;

            // https://fullscreen.spec.whatwg.org/#fullscreen-pseudo-class
            case PseudoClass.Fullscreen:
                return FullscreenModel.MatchesFullscreen(element);

            // https://w3c.github.io/picture-in-picture/#css-pseudo-class: the Picture-in-Picture element (not its shadow hosts)
            case PseudoClass.PictureInPicture:
                return element is HtmlVideoElement { IsPictureInPictureElement: true };

            // Autofill, the locked volume and view transitions are not modeled: these
            // pseudo-classes never match
            default:
                return false;
        }
    }

    /// <summary>
    /// Returns whether nodes are assigned to the slot, through the slots assigned to it (https://drafts.csswg.org/css-shadow-1/#has-slotted-pseudo):
    /// an assigned slot counts for its flattened slottables, but the fallback content of the slot itself is not slotted.
    /// </summary>
    private static bool HasFlattenedAssignedNodes(HtmlSlotElement slot)
    {
        foreach (var node in slot.AssignedNodesList)
        {
            if (node is not HtmlSlotElement nestedSlot || nestedSlot.GetRoot() is not ShadowRoot || Slots.FindFlattenedSlottables(nestedSlot).Count > 0)
                return true;
        }

        return false;
    }

    private static Element? NextElementSibling(Node node)
    {
        for (var sibling = node.NextSibling; sibling is not null; sibling = sibling.NextSibling)
        {
            if (sibling.AsElement is { } element)
                return element;
        }

        return null;
    }

    /// <summary>Counts the preceding (or following) element siblings, optionally of the same type or matching a selector list.</summary>
    private static int CountSiblings(Element element, bool forward, bool sameType, SelectorList? filter, in SelectorContext context)
    {
        if (context.IsUseInstanceRoot(element))
            return 0;

        // Counting the siblings of each child is quadratic: the indexes of the children are cached, and the counts of the
        // children matching the selector list of :nth-child(An+B of S) are shared by the elements of a query or of a style update
        if (element.ParentNode is { } parent)
        {
            if (filter is not null)
            {
                if (parent.ChildCount >= MinCachedElementIndexChildCount && SelectorMatchingCache.GetCurrent(context) is { } cache)
                {
                    var counts = GetNthOfCounts(parent, filter, context, cache);
                    var index = GetElementIndex(element, parent);
                    return forward ? counts[^1] - counts[index + 1] : counts[index];
                }
            }
            else if (!sameType)
            {
                var index = GetElementIndex(element, parent);
                return forward ? GetElementChildCount(parent) - 1 - index : index;
            }
            else if (GetCachedTypeIndexes(element, parent) is { } typeIndexes)
            {
                return forward ? typeIndexes.Count - 1 - typeIndexes.Index : typeIndexes.Index;
            }
        }

        var count = 0;
        for (var sibling = forward ? NextElementSibling(element) : PreviousElementSibling(element); sibling is not null; sibling = forward ? NextElementSibling(sibling) : PreviousElementSibling(sibling))
        {
            if (sameType && !(sibling.LocalName == element.LocalName && string.Equals(sibling.NamespaceUri, element.NamespaceUri, StringComparison.Ordinal)))
                continue;

            if (filter is not null && !MatchesArgument(filter, sibling, context))
                continue;

            count++;
        }

        return count;
    }

    /// <summary>Returns the number of element children matching the selector list before each element child, followed by the number of all of them.</summary>
    private static int[] GetNthOfCounts(Node parent, SelectorList filter, in SelectorContext context, SelectorMatchingCache cache)
    {
        if (cache.GetNthOfCounts(parent, filter, context) is { } cachedCounts)
            return cachedCounts;

        var elements = GetElementChildren(parent);
        var counts = new int[elements.Length + 1];
        for (var i = 0; i < elements.Length; i++)
        {
            counts[i + 1] = counts[i] + (MatchesArgument(filter, elements[i], context) ? 1 : 0);
        }

        cache.SetNthOfCounts(parent, filter, context, counts);
        return counts;
    }

    /// <summary>The number of children (of any type) from which the indexes of the element children are cached (see <see cref="GetElementIndex"/>).</summary>
    private const int MinCachedElementIndexChildCount = 32;

    /// <summary>
    /// Returns the index of the element among the element children of its parent (from 0) and their number, for the tree
    /// counting functions (https://drafts.csswg.org/css-values-5/#tree-counting): the indexes are cached (see <see cref="GetElementIndex"/>).
    /// </summary>
    internal static (int Index, int Count) GetElementIndexAndCount(Element element)
    {
        if (element.ParentNode is not { } parent)
            return (0, 1);

        return (GetElementIndex(element, parent), GetElementChildCount(parent));
    }

    /// <summary>
    /// Returns the number of element children of the parent, which has at least one: it is cached with their indexes (see
    /// <see cref="GetElementIndex"/>), so the nodes after the last element child are not walked again for each child.
    /// </summary>
    private static int GetElementChildCount(Node parent)
    {
        if (parent.ChildCount < MinCachedElementIndexChildCount)
            return CountPreviousElementSiblings(LastElementChild(parent)) + 1;

        var stamp = unchecked(parent.ChildrenVersion + 1);
        if (stamp == 0)
            return CountPreviousElementSiblings(LastElementChild(parent)) + 1;

        var rareData = parent.RareData;
        if (rareData.ElementChildCountStamp != stamp)
            return ComputeElementIndexes(parent, stamp);

        return rareData.ElementChildCount;
    }

    /// <summary>
    /// Returns the index of the element among the element children of its parent: the indexes of all the children are
    /// computed together, and cached in the elements until the children of the parent change.
    /// </summary>
    private static int GetElementIndex(Element element, Node parent)
    {
        // Counting the siblings in a small parent is cheap, and reading the version of its children allocates its rare data
        if (parent.ChildCount < MinCachedElementIndexChildCount)
            return CountPreviousElementSiblings(element);

        var stamp = unchecked(parent.ChildrenVersion + 1);
        if (stamp == 0)
            return CountPreviousElementSiblings(element);

        if (element.ElementIndexStamp != stamp)
        {
            ComputeElementIndexes(parent, stamp);
        }

        return element.ElementIndex;
    }

    /// <summary>Caches the indexes of the element children in the elements and their number in the parent, and returns their number.</summary>
    private static int ComputeElementIndexes(Node parent, int stamp)
    {
        var count = 0;
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child.AsElement is { } childElement)
            {
                childElement.ElementIndex = count++;
                childElement.ElementIndexStamp = stamp;
            }
        }

        var rareData = parent.RareData;
        rareData.ElementChildCount = count;
        rareData.ElementChildCountStamp = stamp;
        return count;
    }

    /// <summary>Counts the element siblings of the same type as the element (for :only-of-type).</summary>
    private static int CountSameTypeSiblings(Element element, in SelectorContext context)
    {
        if (context.IsUseInstanceRoot(element))
            return 0;

        if (element.ParentNode is { } parent && GetCachedTypeIndexes(element, parent) is { } typeIndexes)
            return typeIndexes.Count - 1;

        return CountSiblings(element, forward: false, sameType: true, filter: null, context) + CountSiblings(element, forward: true, sameType: true, filter: null, context);
    }

    [ThreadStatic]
    private static Dictionary<(string LocalName, string? Namespace), int>? s_typeCounts;

    /// <summary>
    /// Returns the number of previous siblings of the same type as the element, and the number of element children of its type,
    /// or null when the parent is small or its children cannot be stamped (see <see cref="GetElementIndex"/>): the indexes of all
    /// the children are computed together, and cached in the parent until its children change.
    /// </summary>
    private static (int Index, int Count)? GetCachedTypeIndexes(Element element, Node parent)
    {
        if (parent.ChildCount < MinCachedElementIndexChildCount)
            return null;

        var stamp = unchecked(parent.ChildrenVersion + 1);
        if (stamp == 0)
            return null;

        var positions = parent.RareData.ChildPositions ??= new ChildPositions();
        var typeIndexes = positions.TypeIndexes ??= ComputeTypeIndexes(parent, stamp);
        var index = GetElementIndex(element, parent) * 2;
        return (typeIndexes[index], typeIndexes[index + 1]);
    }

    private static int[] ComputeTypeIndexes(Node parent, int stamp)
    {
        var counts = s_typeCounts ??= [];

        // (the element indexes are cached at the same time)
        var elementCount = ComputeElementIndexes(parent, stamp);
        var result = new int[elementCount * 2];
        var i = 0;
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child.AsElement is { } childElement)
            {
                ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(counts, (childElement.LocalName, childElement.NamespaceUri), out _);
                result[i] = count++;
                i += 2;
            }
        }

        i = 1;
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child.AsElement is { } childElement)
            {
                result[i] = counts[(childElement.LocalName, childElement.NamespaceUri)];
                i += 2;
            }
        }

        counts.Clear();
        return result;
    }

    /// <summary>Counts the preceding element siblings (when the version of the children of the parent cannot stamp the cached indexes).</summary>
    private static int CountPreviousElementSiblings(Element element)
    {
        var count = 0;
        for (var sibling = PreviousElementSibling(element); sibling is not null; sibling = PreviousElementSibling(sibling))
        {
            count++;
        }

        return count;
    }

    private static Element LastElementChild(Node parent)
    {
        for (var child = parent.LastChild; child is not null; child = child.PreviousSibling)
        {
            if (child.AsElement is { } element)
                return element;
        }

        throw new InvalidOperationException("The parent has no element child");
    }

    /// <summary>https://drafts.csswg.org/selectors-4/#relational</summary>
    private static bool MatchesHas(SelectorList relativeSelectors, Element anchor, in SelectorContext outerContext)
    {
        if (outerContext.InRelationalPseudoClass)
            return false;

        // (the links matched by the argument are unvisited: see SelectorContext.VisitedLink)
        var context = outerContext with { InRelationalPseudoClass = true, VisitedLink = null };

        // The descendants of the featureless shadow host are the elements of its shadow tree, and it has no siblings
        var isHost = context.ShadowHost is not null && ReferenceEquals(anchor, context.ShadowHost);
        Node descendantsRoot = isHost && anchor.AttachedShadowRoot is { } shadowRoot ? shadowRoot : anchor;
        foreach (var selector in relativeSelectors.Selectors)
        {
            var combinator = selector.RelativeCombinator ?? Combinator.Descendant;
            var last = selector.Compounds.Length - 1;
            if (combinator is Combinator.Descendant or Combinator.Child)
            {
                if (descendantsRoot.FirstChild is not null && MatchesHasInDescendants(selector, combinator, descendantsRoot, context, anchor))
                    return true;
            }
            else if (!isHost)
            {
                // The candidates are the following siblings of the anchor, and their descendants. Without child nor descendant
                // combinator (e.g. :has(~ p)), the subject is a sibling; with only next-sibling combinators (e.g. :has(+ p)), it
                // is the n-th next element sibling.
                var siblingsOnly = true;
                var nextSiblingsOnly = combinator == Combinator.NextSibling;
                foreach (var selectorCombinator in selector.Combinators)
                {
                    siblingsOnly &= selectorCombinator is Combinator.NextSibling or Combinator.SubsequentSibling;
                    nextSiblingsOnly &= selectorCombinator == Combinator.NextSibling;
                }

                if (nextSiblingsOnly)
                {
                    Element? subject = anchor;
                    for (var i = 0; i < selector.Compounds.Length && subject is not null; i++)
                    {
                        subject = NextElementSibling(subject);
                    }

                    if (subject is not null && MatchesFrom(selector, last, subject, context, anchor))
                        return true;

                    continue;
                }

                // With a subsequent-sibling combinator (e.g. :has(~ p)), the candidates of an anchor are candidates of the previous
                // siblings: the anchors that match are the first element children of the parent, up to the last one, which a query
                // or a style update finds once for all of them. Trying the siblings of a few children costs less than the search, unless their
                // descendants are tried too.
                if (combinator == Combinator.SubsequentSibling && anchor.ParentNode is { } parent && (!siblingsOnly || parent.ChildCount >= MinCachedElementIndexChildCount) && SelectorMatchingCache.GetCurrent(context) is { } cache)
                {
                    if (GetElementIndex(anchor, parent) <= GetLastHasSiblingAnchor(selector, parent, siblingsOnly, context, cache))
                        return true;

                    continue;
                }

                if (MatchesHasSiblings(selector, anchor, siblingsOnly, context))
                    return true;
            }
        }

        return false;
    }

    /// <summary>Returns whether a following sibling of the anchor (or one of their descendants, unless <paramref name="siblingsOnly"/>) matches a relative selector starting with a sibling combinator.</summary>
    private static bool MatchesHasSiblings(ComplexSelector selector, Element anchor, bool siblingsOnly, in SelectorContext context)
    {
        // (the shadow host and the root of a use-element shadow tree have no siblings for the combinators: see MatchCombinator)
        if (siblingsOnly && context.ShadowHost is null && context.UseInstanceRoot is null)
            return MatchesHasFollowingSiblings(selector, anchor, context);

        var last = selector.Compounds.Length - 1;
        var siblingCount = GetMaxHasSiblingCount(selector);
        for (var sibling = anchor.NextSibling; sibling is not null; sibling = sibling.NextSibling)
        {
            if (sibling.AsElement is not { } siblingElement)
                continue;

            if (MatchesFrom(selector, last, siblingElement, context, anchor))
                return true;

            if (siblingsOnly)
            {
                if (--siblingCount == 0)
                    break;

                continue;
            }

            if (siblingElement.FirstChild is not null && MatchesHasAnyDescendant(selector, siblingElement, context, anchor, GetHasDescendantResults(selector, context), isMonotonic: false))
                return true;

            // The subject of a selector such as :has(+ p i) is a descendant of the next sibling
            if (--siblingCount == 0)
                break;
        }

        return false;
    }

    /// <summary>
    /// Returns the number of next siblings of the anchor that can contain the subject of a relative selector starting with a sibling
    /// combinator, or <see cref="int.MaxValue"/> with a subsequent-sibling combinator before the first child or descendant combinator.
    /// </summary>
    private static int GetMaxHasSiblingCount(ComplexSelector selector)
    {
        if (selector.RelativeCombinator != Combinator.NextSibling)
            return int.MaxValue;

        var count = 1;
        foreach (var combinator in selector.Combinators)
        {
            switch (combinator)
            {
                case Combinator.NextSibling:
                    count++;
                    break;
                case Combinator.SubsequentSibling:
                    return int.MaxValue;
                default:
                    return count;
            }
        }

        return count;
    }

    /// <summary>The number of elements tried by the queries of a relative selector above which its results are kept: keeping them costs more than trying the elements of a small tree again.</summary>
    private const int MinHasElementCountForResults = 512;

    /// <summary>The results of a relative selector shared by the anchors, or null when they are not shared. The ancestors in a use-element shadow tree stop at its root: its results are not shared.</summary>
    private static HasDescendantResults? GetHasDescendantResults(ComplexSelector selector, in SelectorContext context) =>
        context.UseInstanceRoot is null ? SelectorMatchingCache.GetCurrent(context)?.GetHasDescendantResults(selector, context) : null;

    /// <summary>
    /// Returns whether a descendant of the anchor matches a relative selector starting with a child or descendant combinator. The result
    /// for each anchor is kept: the selector on the right of :has() (e.g. <c>:has(i) b</c>) tries the same anchors for each element.
    /// </summary>
    private static bool MatchesHasInDescendants(ComplexSelector selector, Combinator combinator, Node root, in SelectorContext context, Element anchor)
    {
        var results = GetHasDescendantResults(selector, context);
        if (results is not null && results.GetState(root) is var state and not HasDescendantStates.None)
        {
            if (state.HasFlag(HasDescendantStates.AnchorMatches))
                return true;

            if ((state & (HasDescendantStates.AnchorFails | HasDescendantStates.HasNoCandidate)) is not HasDescendantStates.None)
                return false;
        }

        // Without descendant combinator (e.g. :has(> img)), the subject is at most maxDepth levels below the anchor
        var result = GetMaxRelativeDepth(selector) is { } maxDepth
            ? MatchesHasDescendants(selector, selector.Compounds.Length - 1, root, maxDepth, context, anchor, results)
            : MatchesHasAnyDescendant(selector, root, context, anchor, results, isMonotonic: combinator == Combinator.Descendant);
        if (results is { ElementCount: >= MinHasElementCountForResults })
        {
            results.AddState(root, result ? HasDescendantStates.AnchorMatches : HasDescendantStates.AnchorFails);
        }

        return result;
    }

    /// <summary>
    /// Returns whether a descendant of <paramref name="root"/> matches a relative selector. An element that does not match the selector
    /// when its anchor is ignored does not match it for any anchor: the subtrees without other elements are only walked once.
    /// </summary>
    /// <param name="isMonotonic">
    /// Whether the elements that match the selector for an anchor match it for the ancestors of the anchor too: the root is the anchor,
    /// and the selector starts with a descendant combinator.
    /// </param>
    private static bool MatchesHasAnyDescendant(ComplexSelector selector, Node root, in SelectorContext context, Element anchor, HasDescendantResults? results, bool isMonotonic)
    {
        var last = selector.Compounds.Length - 1;
        if (results is not { ElementCount: >= MinHasElementCountForResults })
        {
            for (var descendant = root.FirstChild; descendant is not null; descendant = descendant.GetNextInTreeOrder(root))
            {
                if (descendant.AsElement is not { } candidate)
                    continue;

                if (results is not null)
                {
                    results.ElementCount++;
                }

                if (MatchesFrom(selector, last, candidate, context, anchor))
                    return true;
            }

            return false;
        }

        var node = root.FirstChild;
        while (node is not null)
        {
            if (node.AsElement is { } candidate)
            {
                var state = results.GetState(candidate);
                if (isMonotonic && state.HasFlag(HasDescendantStates.AnchorMatches))
                    return true;

                if (!state.HasFlag(HasDescendantStates.HasNoCandidate))
                {
                    results.ElementCount++;
                    if (MatchesFrom(selector, last, candidate, context, anchor: null))
                    {
                        var matches = MatchesFrom(selector, last, candidate, context, anchor);

                        // The ancestors of an element that matches the only compound selector are anchors that match too
                        AddStateToAncestors(candidate, results, matches && isMonotonic && last == 0 ? HasDescendantStates.HasCandidate | HasDescendantStates.AnchorMatches : HasDescendantStates.HasCandidate);
                        if (matches)
                            return true;
                    }

                    if (candidate.FirstChild is { } child)
                    {
                        node = child;
                        continue;
                    }

                    OnSubtreeWalked(candidate, results);
                }
            }

            while (node.NextSibling is null)
            {
                node = node.ParentNode;
                if (node is null || ReferenceEquals(node, root))
                {
                    if (isMonotonic && last > 0)
                    {
                        AddFailureToDescendants(root, results);
                    }

                    return false;
                }

                OnSubtreeWalked(node, results);
            }

            node = node.NextSibling;
        }

        return false;

        static void OnSubtreeWalked(Node element, HasDescendantResults results)
        {
            if (!results.GetState(element).HasFlag(HasDescendantStates.HasCandidate))
            {
                results.AddState(element, HasDescendantStates.HasNoCandidate);
            }
        }

        // All the ancestors are flagged, also above the root: the ancestors of a flagged element are flagged
        static void AddStateToAncestors(Element candidate, HasDescendantResults results, HasDescendantStates states)
        {
            results.AddState(candidate, HasDescendantStates.HasCandidate);
            for (var ancestor = candidate.ParentNode; ancestor is not null; ancestor = ancestor.ParentNode)
            {
                if ((results.GetState(ancestor) & states) == states)
                    break;

                results.AddState(ancestor, states);
            }
        }

        // No descendant of the root matches for the root: none matches for an anchor in the root either
        static void AddFailureToDescendants(Node root, HasDescendantResults results)
        {
            var descendant = root.FirstChild;
            while (descendant is not null)
            {
                var hasCandidate = descendant.IsElement && results.GetState(descendant).HasFlag(HasDescendantStates.HasCandidate);
                if (hasCandidate)
                {
                    results.AddState(descendant, HasDescendantStates.AnchorFails);
                }

                descendant = hasCandidate ? descendant.GetNextInTreeOrder(root) : GetNextSkippingChildren(descendant, root);
            }
        }

        static Node? GetNextSkippingChildren(Node? node, Node root)
        {
            for (; node is not null && !ReferenceEquals(node, root); node = node.ParentNode)
            {
                if (node.NextSibling is { } nextSibling)
                    return nextSibling;
            }

            return null;
        }
    }

    /// <summary>
    /// Returns whether a following sibling of the anchor matches a relative selector whose combinators are all sibling combinators
    /// (e.g. <c>:has(~ b ~ i)</c>). The following siblings are matched once, in order, against each compound selector: matching
    /// each of them from right to left would try the previous siblings of each candidate, which is quadratic for each anchor.
    /// </summary>
    private static bool MatchesHasFollowingSiblings(ComplexSelector selector, Element anchor, in SelectorContext context)
    {
        var compounds = selector.Compounds;
        var combinators = selector.Combinators;
        var last = compounds.Length - 1;

        // matched[k]: whether the compound selectors 0..k match the previous element sibling (when the combinator on the right of
        // the compound selector k is a next-sibling combinator) or any of the previous element siblings after the anchor
        Span<bool> matched = compounds.Length <= 64 ? stackalloc bool[compounds.Length] : new bool[compounds.Length];
        matched.Clear();
        var isFirst = true;
        for (var sibling = NextElementSibling(anchor); sibling is not null; sibling = NextElementSibling(sibling))
        {
            // The compound selectors are matched from right to left, so that matched[k - 1] is still the state of the previous siblings
            for (var k = last; k >= 0; k--)
            {
                var related = k == 0 ? selector.RelativeCombinator == Combinator.SubsequentSibling || isFirst : matched[k - 1];
                var matches = related && MatchesCompound(compounds[k], sibling, context);
                if (k == last)
                {
                    if (matches)
                        return true;
                }
                else if (combinators[k] == Combinator.SubsequentSibling)
                {
                    matched[k] |= matches;
                }
                else
                {
                    matched[k] = matches;
                }
            }

            isFirst = false;
        }

        return false;
    }

    /// <summary>
    /// Returns the index of the last element child of the parent that matches a relative selector starting with a
    /// subsequent-sibling combinator, or -1: as the previous children match too, it is found by a binary search.
    /// </summary>
    private static int GetLastHasSiblingAnchor(ComplexSelector selector, Node parent, bool siblingsOnly, in SelectorContext context, SelectorMatchingCache cache)
    {
        if (cache.GetLastHasSiblingAnchor(parent, selector, context) is { } cachedAnchor)
            return cachedAnchor;

        var elements = GetElementChildren(parent);
        var lastAnchor = -1;
        var low = 0;
        var high = elements.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            if (MatchesHasSiblings(selector, elements[middle], siblingsOnly, context))
            {
                lastAnchor = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        cache.SetLastHasSiblingAnchor(parent, selector, context, lastAnchor);
        return lastAnchor;
    }

    /// <summary>
    /// Returns the maximum number of levels between the anchor of a relative selector and its subject: the number of child
    /// combinators (the sibling combinators stay at the same level), or null when it contains a descendant combinator.
    /// </summary>
    private static int? GetMaxRelativeDepth(ComplexSelector selector)
    {
        if (selector.RelativeCombinator is not Combinator.Child)
            return null;

        var depth = 1;
        foreach (var combinator in selector.Combinators)
        {
            switch (combinator)
            {
                case Combinator.Child:
                    depth++;
                    break;
                case Combinator.NextSibling or Combinator.SubsequentSibling:
                    break;
                default:
                    return null;
            }
        }

        return depth;
    }

    /// <summary>Returns whether a descendant of the node, at most <paramref name="maxDepth"/> levels below it, matches the relative selector.</summary>
    private static bool MatchesHasDescendants(ComplexSelector selector, int last, Node root, int maxDepth, in SelectorContext context, Element anchor, HasDescendantResults? results)
    {
        // The descendants are walked in tree order without recursion: maxDepth is the number of compound selectors of the selector
        var depth = 1;
        var node = root.FirstChild;
        while (node is not null)
        {
            if (node.AsElement is { } candidate)
            {
                if (results is not null)
                {
                    results.ElementCount++;
                }

                if (MatchesFrom(selector, last, candidate, context, anchor))
                    return true;

                if (depth < maxDepth && candidate.FirstChild is { } child)
                {
                    node = child;
                    depth++;
                    continue;
                }
            }

            while (node.NextSibling is null)
            {
                node = node.ParentNode;
                depth--;
                if (node is null || ReferenceEquals(node, root))
                    return false;
            }

            node = node.NextSibling;
        }

        return false;
    }
}
