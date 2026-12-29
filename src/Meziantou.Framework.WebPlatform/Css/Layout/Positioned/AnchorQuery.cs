using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The anchor box of an anchor element, as seen by an absolutely positioned box (https://drafts.csswg.org/css-anchor-position-1/#determining):
/// the bounding rectangle of the border boxes of its fragments (transforms included) in the coordinates of the fragment of the host
/// of the positioned box, at the scroll positions 0, and the scroll containers between the anchor and the containing block.
/// </summary>
internal sealed class AnchorBox
{
    public AnchorBox(ContainerBox box, PhysicalRect unscrolledRect, ContainerBox[] scrollContainers, bool includesViewportScroll, Fragment containingBlock)
    {
        ContainingBlock = containingBlock;
        Box = box;
        UnscrolledRect = unscrolledRect;
        ScrollContainers = scrollContainers;
        IncludesViewportScroll = includesViewportScroll;
    }

    /// <summary>The fragment of the containing block of the positioned box.</summary>
    public Fragment ContainingBlock { get; }

    /// <summary>The fragment the anchor box was measured in (its fragment, or the fragment of the block container of an inline box), or null.</summary>
    public BoxFragment? Fragment { get; init; }

    /// <summary>The rectangle of the anchor box in the coordinates of <see cref="Fragment"/> (in its scrolled contents when <see cref="InScrolledContents"/>).</summary>
    public PhysicalRect RectInFragment { get; init; }

    /// <summary>Whether <see cref="RectInFragment"/> is in the scrolled contents of <see cref="Fragment"/> (a scroll container).</summary>
    public bool InScrolledContents { get; init; }

    /// <summary>The principal box of the anchor element.</summary>
    public ContainerBox Box { get; }

    /// <summary>The rectangle of the anchor box when all the scroll containers are at their initial scroll position.</summary>
    public PhysicalRect UnscrolledRect { get; }

    /// <summary>The scroll containers that are ancestors of the anchor up to (and excluding) the containing block of the positioned box, from the nearest one.</summary>
    public ContainerBox[] ScrollContainers { get; }

    /// <summary>Whether the scroll position of the viewport moves the anchor relative to the containing block (a fixed positioned box whose containing block is the viewport).</summary>
    public bool IncludesViewportScroll { get; }

    /// <summary>The key of the anchor element (its element and pseudo-element).</summary>
    public (Element Element, string? PseudoElement) Key => (Box.Element!, Box.PseudoElement);

    /// <summary>Returns the sum of the current scroll offsets of <see cref="ScrollContainers"/> (https://drafts.csswg.org/css-anchor-position-1/#remembered-scroll-offset).</summary>
    public PhysicalOffset GetScrollOffset(LayoutEngine engine)
    {
        var offset = IncludesViewportScroll ? engine.ViewportScrollState.Offset : PhysicalOffset.Zero;
        foreach (var container in ScrollContainers)
        {
            if (container.Element is { } element && engine.TryGetScrollState(element) is { } state)
            {
                offset += state.Offset;
            }
        }

        // The sticky offsets and the default scroll shifts of the anchor and of its ancestors are scroll-dependent positioning changes
        // ("The remembered scroll offset also accounts for other scroll-dependent positioning changes, such as position: sticky")
        for (Fragment? fragment = Box.LastLayoutFragment; fragment is not null && !ReferenceEquals(fragment, ContainingBlock); fragment = fragment.Parent)
        {
            if (fragment is BoxFragment boxFragment)
            {
                offset -= boxFragment.AnchorScrollShift + boxFragment.StickyOffset;
            }
        }

        return offset;
    }

    /// <summary>Returns the nearest scroll container ancestor of the anchor whose axis is scrollable (https://drafts.csswg.org/css-anchor-position-1/#compensate-for-scroll), or null.</summary>
    public ContainerBox? GetNearestScrollContainer(bool horizontal)
    {
        foreach (var container in ScrollContainers)
        {
            var (overflowX, overflowY) = Layout.ScrollContainers.GetUsedOverflow(container);
            if (Layout.ScrollContainers.IsScrollable(horizontal ? overflowX : overflowY))
                return container;
        }

        return null;
    }
}

/// <summary>The anchor elements of a document (see <see cref="AnchorQuery"/>).</summary>
internal sealed class AnchorNameIndex
{
    /// <summary>The names of the anchor elements in tree order, with their index in the candidates of each name.</summary>
    private readonly List<(AnchorCandidates Candidates, int Index)[]> _anchors = [];

    /// <summary>The containers whose contents were built again since the index was updated.</summary>
    private readonly List<ContainerBox> _rebuiltContainers = [];

    /// <summary>The anchor elements by anchor name.</summary>
    public Dictionary<string, AnchorCandidates> Names { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The positions, among all the anchor elements in tree order, of the first anchor element in the subtree of a box and of the
    /// one after the last (the box included): the boxes without anchor element are not in the dictionary.
    /// </summary>
    public Dictionary<ContainerBox, (int Start, int End)> Descendants { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Creates the index of the boxes of a tree.</summary>
    public static AnchorNameIndex Create(ContainerBox viewport)
    {
        var index = new AnchorNameIndex();
        foreach (var box in index.ReadAnchors(viewport, start: 0))
        {
            var names = box.Style.Layout.Anchor.AnchorNames!;
            var anchor = new List<(AnchorCandidates Candidates, int Index)>(names.Length);
            foreach (var name in names)
            {
                if (!index.Names.TryGetValue(name.Name, out var candidates))
                {
                    candidates = new AnchorCandidates(name.Name);
                    index.Names.Add(name.Name, candidates);
                }

                if (candidates.Boxes.Count == 0 || !ReferenceEquals(candidates.Boxes[^1], box))
                {
                    candidates.Boxes.Add(box);
                    candidates.Positions.Add(index._anchors.Count);
                }

                anchor.Add((candidates, candidates.Boxes.Count - 1));
            }

            index._anchors.Add([.. anchor]);
        }

        return index;
    }

    /// <summary>Called when the layout built the contents of a container again (see <see cref="BoxTree.RebuildContents"/>).</summary>
    public void OnContentsRebuilt(ContainerBox container) => _rebuiltContainers.Add(container);

    /// <summary>
    /// Replaces the anchor elements of the containers whose contents were built again. Returns false when their names are not the ones
    /// of the previous contents: the index must be created again. (Many containers may be built again by a layout, usually with the
    /// same anchor elements: only their contents are read.)
    /// </summary>
    public bool TryUpdate(Func<ContainerBox, string, Element?> getScope)
    {
        if (_rebuiltContainers.Count == 0)
            return true;

        foreach (var candidates in Names.Values)
        {
            candidates.Acceptable = null;
        }

        foreach (var container in _rebuiltContainers)
        {
            var isIndexed = Descendants.TryGetValue(container, out var range);
            var boxes = ReadAnchors(container, range.Start);
            if (boxes.Count != range.End - range.Start || (!isIndexed && boxes.Count != 0))
                return false;

            for (var i = 0; i < boxes.Count; i++)
            {
                var anchor = _anchors[range.Start + i];
                var names = boxes[i].Style.Layout.Anchor.AnchorNames!;
                if (names.Length != anchor.Length)
                    return false;

                for (var j = 0; j < names.Length; j++)
                {
                    if (!string.Equals(names[j].Name, anchor[j].Candidates.Name, StringComparison.Ordinal))
                        return false;
                }

                foreach (var (candidates, index) in anchor)
                {
                    if (candidates.Scopes is not null && !ReferenceEquals(candidates.Scopes[index], getScope(boxes[i], candidates.Name)))
                    {
                        candidates.ResetScopes();
                    }

                    candidates.Boxes[index] = boxes[i];
                }
            }
        }

        _rebuiltContainers.Clear();
        return true;
    }

    /// <summary>Returns the anchor elements of the subtree of a box in tree order, and sets the ranges of its boxes in <see cref="Descendants"/>.</summary>
    private List<ContainerBox> ReadAnchors(ContainerBox root, int start)
    {
        // The boxes are read in tree order: starts has the number of anchor elements before each box that contains the current one
        var result = new List<ContainerBox>();
        var starts = new Stack<int>();
        var box = root;
        while (true)
        {
            starts.Push(start + result.Count);
            if (box.Element is not null && box.Kind != ContainerBoxKind.TableGrid && box.PreviousContinuation is null && box.Style.Layout.MayHaveAnchorName
                && box.Style.Layout.Anchor.AnchorNames is not null)
            {
                result.Add(box);
            }

            var next = GetContainerBox(box.FirstChild);
            while (next is null)
            {
                if (starts.Pop() is var first && first != start + result.Count)
                {
                    Descendants[box] = (first, start + result.Count);
                }

                if (ReferenceEquals(box, root) || box.Parent is not { } parent)
                    return result;

                next = GetContainerBox(box.NextSibling);
                box = parent;
            }

            box = next;
        }

        static ContainerBox? GetContainerBox(LayoutBox? box)
        {
            while (box is not null and not ContainerBox)
            {
                box = box.NextSibling;
            }

            return (ContainerBox?)box;
        }
    }
}

/// <summary>The anchor elements with an anchor name, in tree order (see <see cref="AnchorQuery"/>).</summary>
internal sealed class AnchorCandidates(string name)
{
    /// <summary>The anchor name.</summary>
    public string Name { get; } = name;

    /// <summary>The principal boxes of the anchor elements, in tree order.</summary>
    public List<ContainerBox> Boxes { get; } = [];

    /// <summary>The position of each box of <see cref="Boxes"/> among all the anchor elements (see <see cref="AnchorNameIndex.Descendants"/>).</summary>
    public List<int> Positions { get; } = [];

    /// <summary>The indices in <see cref="Boxes"/> of the anchor elements whose name is scoped by <c>anchor-scope</c>, by the element that scopes it; null until the first search.</summary>
    public Dictionary<Element, List<int>>? ByScope { get; set; }

    /// <summary>The indices in <see cref="Boxes"/> of the anchor elements whose name is not scoped, or null when there is none.</summary>
    public List<int>? Unscoped { get; set; }

    /// <summary>The element that scopes the name of each box of <see cref="Boxes"/>, or null for the ones whose name is not scoped; null until the first search.</summary>
    public Element?[]? Scopes { get; set; }

    /// <summary>The acceptable anchor elements of the containing blocks that have many candidates (see <see cref="AcceptableAnchors"/>).</summary>
    public Dictionary<AcceptableAnchorsKey, AcceptableAnchors>? Acceptable { get; set; }

    public void ResetScopes()
    {
        ByScope = null;
        Unscoped = null;
        Scopes = null;
        Acceptable = null;
    }
}

/// <summary>What the acceptable anchor elements of a name depend on (see <see cref="AcceptableAnchors"/>); the members are compared by reference.</summary>
/// <param name="ContainingBlock">The containing block of the absolutely positioned boxes.</param>
/// <param name="LaidOut">The absolutely positioned boxes laid out by the containing block.</param>
/// <param name="Indices">The candidates: a list of <see cref="AnchorCandidates.ByScope"/> or <see cref="AnchorCandidates.Unscoped"/>.</param>
internal readonly record struct AcceptableAnchorsKey(ContainerBox ContainingBlock, List<BoxFragment>? LaidOut, List<int> Indices);

/// <summary>
/// The acceptable anchor elements of a name for the absolutely positioned boxes of a containing block. The boxes of a containing
/// block are laid out one after the other, and most of the candidates can be in the ones that are not laid out yet, or have a name
/// of another tree: reading the candidates for each box takes a time quadratic in their number, so each one is read once, and
/// becomes acceptable with the box that contains it.
/// </summary>
internal sealed class AcceptableAnchors
{
    /// <summary>The number of fragments of <see cref="AcceptableAnchorsKey.LaidOut"/> whose anchor elements are in <see cref="_indices"/>.</summary>
    private int _laidOutCount;

    /// <summary>The indices in <see cref="AnchorCandidates.Boxes"/> of the acceptable anchor elements, in tree order, by the tree of their name.</summary>
    private readonly Dictionary<Node, List<int>> _indices = new(ReferenceEqualityComparer.Instance);

    /// <summary>The anchor elements that become acceptable once an absolutely positioned box is laid out.</summary>
    private readonly Dictionary<ContainerBox, List<(Node Tree, int Index)>> _pending = new(ReferenceEqualityComparer.Instance);

    /// <summary>Returns the indices in <see cref="AnchorCandidates.Boxes"/> of the acceptable anchor elements with a name of a tree, in tree order.</summary>
    public List<int> GetIndices(Node tree) => _indices.GetValueOrDefault(tree) ?? [];

    /// <summary>Adds an anchor element.</summary>
    /// <param name="tree">The tree of the name.</param>
    /// <param name="index">The index of the element.</param>
    /// <param name="laidOutBox">The box that must be laid out for the element to be acceptable, or null.</param>
    public void Add(Node tree, int index, ContainerBox? laidOutBox)
    {
        if (laidOutBox is not null)
        {
            ref var pending = ref CollectionsMarshal.GetValueRefOrAddDefault(_pending, laidOutBox, out _);
            (pending ??= []).Add((tree, index));
            return;
        }

        ref var indices = ref CollectionsMarshal.GetValueRefOrAddDefault(_indices, tree, out _);
        indices ??= [];

        // (the boxes are usually laid out in tree order; an element can have the same name twice)
        if (indices.Count == 0 || indices[^1] < index)
        {
            indices.Add(index);
        }
        else if (indices.BinarySearch(index) is var position and < 0)
        {
            indices.Insert(~position, index);
        }
    }

    /// <summary>
    /// Adds the anchor elements of the boxes laid out since the last call. Returns false when fragments were removed from the list:
    /// the candidates must be read again.
    /// </summary>
    public bool TryUpdate(List<BoxFragment>? laidOut)
    {
        if (laidOut is null)
            return true;

        if (laidOut.Count < _laidOutCount)
            return false;

        for (; _laidOutCount < laidOut.Count; _laidOutCount++)
        {
            if (!_pending.Remove(laidOut[_laidOutCount].Box, out var pending))
                continue;

            foreach (var (tree, index) in pending)
            {
                Add(tree, index, laidOutBox: null);
            }
        }

        return true;
    }
}

/// <summary>
/// Finds the anchor elements of an absolutely positioned box while its containing block lays it out (https://drafts.csswg.org/css-anchor-position-1/#target):
/// the target anchor element of an anchor specifier (the acceptable anchor elements with the name, the nearest ancestor first, else
/// the last one in tree order), the default anchor element, and their anchor boxes.
/// </summary>
internal sealed class AnchorQuery
{
    private readonly LayoutContext _context;
    private readonly OutOfFlowCandidate _candidate;
    private readonly BoxFragment _hostFragment;
    private readonly List<BoxFragment>? _laidOut;
    private readonly bool _includesViewportScroll;
    private Dictionary<ContainerBox, AnchorBox?>? _anchorBoxes;
    private Dictionary<TreeScopedName, ContainerBox?>? _namedAnchors;

    /// <summary>Whether the anchor box being computed is in a fixed positioned box of the viewport.</summary>
    private bool _inFixedBox;

    public AnchorQuery(LayoutContext context, OutOfFlowCandidate candidate, BoxFragment hostFragment, List<BoxFragment>? laidOut)
    {
        _context = context;
        _candidate = candidate;
        _hostFragment = hostFragment;
        _laidOut = laidOut;

        // The fixed positioned boxes of the viewport do not scroll with the document: the scroll position of the viewport moves
        // their anchors relative to them
        _includesViewportScroll = candidate.ContainingBlock.Kind == ContainerBoxKind.Viewport && candidate.Box.Style.Layout.Position == PositionKind.Fixed;
    }

    public LayoutContext Context => _context;

    /// <summary>The candidate of the absolutely positioned box (its containing block).</summary>
    public OutOfFlowCandidate Candidate => _candidate;

    /// <summary>The absolutely positioned box.</summary>
    public ContainerBox Box => _candidate.Box;

    // ----------------------------------------------------------------------------------------------------------------
    // Target anchor element
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Returns the default anchor element of the box (https://drafts.csswg.org/css-anchor-position-1/#default-anchor-element) for a
    /// style of the box (its computed style, or the style of a position option), or null.
    /// </summary>
    public ContainerBox? GetDefaultAnchor(ComputedStyle style)
    {
        var anchor = style.Layout.Anchor;
        var kind = anchor.PositionAnchor;

        // "normal: If position-area is none, behaves as none. Otherwise, behaves as auto."
        if (kind == PositionAnchorKind.Normal)
        {
            kind = anchor.PositionArea is null ? PositionAnchorKind.None : PositionAnchorKind.Auto;
        }

        switch (kind)
        {
            case PositionAnchorKind.Auto:
                return GetImplicitAnchor();
            case PositionAnchorKind.Name:
                return FindNamedAnchor(anchor.PositionAnchorName!.Value);
            case PositionAnchorKind.MatchParent:
            {
                // "Uses the same default anchor element as the parent (or originating element, if this is a pseudo-element), if any,
                // and if that would be an acceptable anchor element"
                if (GetParentElement() is not { } parent || _context.Engine.BoxTree?.GetPrincipalBox(parent) is not { } parentBox)
                    return null;

                var parentAnchor = parentBox.Style.Layout.Anchor;
                var parentKind = parentAnchor.PositionAnchor == PositionAnchorKind.Normal ? (parentAnchor.PositionArea is null ? PositionAnchorKind.None : PositionAnchorKind.Auto) : parentAnchor.PositionAnchor;
                return parentKind switch
                {
                    PositionAnchorKind.Name => FindNamedAnchor(parentAnchor.PositionAnchorName!.Value),
                    PositionAnchorKind.Auto => GetImplicitAnchor(parent, pseudoElement: null),
                    _ => null,
                };
            }

            default:
                return null;
        }
    }

    /// <summary>
    /// Returns the implicit anchor element of the box (https://drafts.csswg.org/css-anchor-position-1/#implicit): the popover trigger
    /// of a showing popover (https://html.spec.whatwg.org/multipage/popover.html#show-popover), the originating element of a
    /// pseudo-element; null when it is not an acceptable anchor element.
    /// </summary>
    private ContainerBox? GetImplicitAnchor() => Box.Element is { } element ? GetImplicitAnchor(element, Box.PseudoElement) : null;

    private ContainerBox? GetImplicitAnchor(Element element, string? pseudoElement)
    {
        var implicitAnchor = pseudoElement is not null ? element : (element as HtmlElement)?.ImplicitAnchorElement;
        if (implicitAnchor is null || _context.Engine.BoxTree?.GetPrincipalBox(implicitAnchor) is not { } box)
            return null;

        return IsAcceptableAnchor(box) && GetAnchorBox(box) is not null ? box : null;
    }

    /// <summary>
    /// Returns the target anchor element of an &lt;anchor-name&gt; (https://drafts.csswg.org/css-anchor-position-1/#target): the last
    /// element in tree order that is an anchor element with the name and an acceptable anchor element. As in the browsers, the
    /// nearest ancestor that satisfies the conditions has no priority.
    /// </summary>
    public ContainerBox? FindNamedAnchor(TreeScopedName name)
    {
        // (the anchor() functions of the properties of the position options reference the same names: each one is searched once)
        _namedAnchors ??= [];
        if (_namedAnchors.TryGetValue(name, out var result))
            return result;

        // (the index must not be updated during the search)
        var index = GetAnchorNameIndex();
        if (index.Names.GetValueOrDefault(name.Name) is { } candidates)
        {
            result = FindTarget(candidates, name);
        }

        _namedAnchors[name] = result;
        return result;
    }

    /// <summary>
    /// Returns the last anchor element in tree order that has a name, that is acceptable for the box and that <c>anchor-scope</c>
    /// lets the box reference, or null (https://drafts.csswg.org/css-anchor-position-1/#anchor-scope).
    /// </summary>
    /// <remarks>
    /// An anchor element is in scope for the box when the nearest inclusive ancestor of the anchor whose <c>anchor-scope</c> scopes
    /// the name (its scope, see <see cref="GetScope"/>) is an ancestor of the box in the flat tree, or when it has no scope. And
    /// <c>anchor-scope</c> "limits descendants to only match these anchor names to anchor elements within this subtree": the nearest
    /// ancestor of the box whose <c>anchor-scope</c> scopes the name must contain the anchor element. The scoped names are strictly
    /// matched tree-scoped names: the lookups are only limited for the names referenced from the same tree (e.g. an
    /// <c>anchor-scope</c> declared in a <c>::part()</c> rule scopes the names that the styles of the outer tree reference, also
    /// from the slotted elements). So the scope of the target is one of the ancestors of the box up to the one that limits the
    /// lookup, and only the anchor elements of these scopes are read: a name is often declared by many elements, each one in its own scope.
    /// </remarks>
    private ContainerBox? FindTarget(AnchorCandidates candidates, TreeScopedName name)
    {
        candidates.ByScope ??= GroupByScope(candidates.Boxes, name.Name);
        List<int>? single = null;
        List<List<int>>? others = null;
        var isLimited = false;
        for (var current = GetParentElement(); current is not null; current = HtmlElement.GetFlatTreeParent(current) as Element)
        {
            if (!ScopesName(_context.Document.GetStyleEngine().GetStyle(current), name.Name, out var tree))
                continue;

            if (candidates.ByScope.TryGetValue(current, out var scoped))
            {
                Add(scoped);
            }

            if (ReferenceEquals(tree, name.Scope))
            {
                isLimited = true;
                break;
            }
        }

        if (!isLimited && candidates.Unscoped is { } unscoped)
        {
            Add(unscoped);
        }

        if (single is null)
            return null;

        if (others is not null)
        {
            // (the boxes are read in the reverse tree order, whatever their scope)
            single = [.. single];
            foreach (var other in others)
            {
                single.AddRange(other);
            }

            single.Sort();
        }

        var (first, end) = GetAcceptableRange(candidates, single);

        // (the merged candidates of several scopes are in a new list)
        var last = others is null ? (int)Math.Max(first, (long)end - _context.Engine.MaxAnchorCandidatesReadForEachBox) : first;
        if (Find(single, last, end) is { } target)
            return target;

        return last > first ? Find(GetAcceptableAnchors(candidates, single, first, end).GetIndices(name.Scope), 0, int.MaxValue) : null;

        ContainerBox? Find(List<int> indices, int start, int end)
        {
            for (var i = Math.Min(end, indices.Count) - 1; i >= start; i--)
            {
                _context.Engine.AnchorCandidateReadCount++;
                var candidate = candidates.Boxes[indices[i]];
                if (HasName(candidate, name) && IsAcceptableAnchor(candidate) && GetAnchorBox(candidate) is not null)
                    return candidate;
            }

            return null;
        }

        void Add(List<int> indices)
        {
            if (single is null)
            {
                single = indices;
            }
            else
            {
                (others ??= []).Add(indices);
            }
        }

        Dictionary<Element, List<int>> GroupByScope(List<ContainerBox> boxes, string anchorName)
        {
            var result = new Dictionary<Element, List<int>>(ReferenceEqualityComparer.Instance);
            candidates.Scopes = new Element?[boxes.Count];
            for (var i = 0; i < boxes.Count; i++)
            {
                List<int>? indices;
                if (GetScope(boxes[i], anchorName) is { } scope)
                {
                    candidates.Scopes[i] = scope;
                    ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(result, scope, out _);
                    indices = entry ??= [];
                }
                else
                {
                    indices = candidates.Unscoped ??= [];
                }

                indices.Add(i);
            }

            return result;
        }
    }

    /// <summary>Returns the acceptable anchor elements of a range of candidates for the boxes of the containing block (they may contain the box, whose anchor elements are not acceptable).</summary>
    private AcceptableAnchors GetAcceptableAnchors(AnchorCandidates candidates, List<int> indices, int first, int end)
    {
        var key = new AcceptableAnchorsKey(_candidate.ContainingBlock, _laidOut, indices);
        candidates.Acceptable ??= [];
        if (candidates.Acceptable.TryGetValue(key, out var result) && result.TryUpdate(_laidOut))
            return result;

        result = new AcceptableAnchors();
        for (var i = first; i < end; i++)
        {
            _context.Engine.AnchorCandidateReadCount++;
            var candidate = candidates.Boxes[indices[i]];
            if (candidate.Style.Layout.Anchor.AnchorNames is not { } names || IsInSkippedContents(candidate) || !MayBeAcceptableAnchor(candidate, positioned: null, out var laidOutBox))
                continue;

            foreach (var name in names)
            {
                if (string.Equals(name.Name, candidates.Name, StringComparison.Ordinal))
                {
                    result.Add(name.Scope, indices[i], laidOutBox);
                }
            }
        }

        result.TryUpdate(_laidOut);
        candidates.Acceptable[key] = result;
        return result;
    }

    /// <summary>Returns the parent element of the box in the flat tree, or the originating element of a pseudo-element.</summary>
    private Element? GetParentElement() => Box.Element is { } element ? Box.PseudoElement is not null ? element : HtmlElement.GetFlatTreeParent(element) as Element : null;

    /// <summary>Returns whether a box has an anchor name that matches a reference: as in the browsers, both are of the same tree (https://drafts.csswg.org/css-scoping-1/#css-tree-scoped-name).</summary>
    private static bool HasName(ContainerBox box, TreeScopedName reference)
    {
        if (box.Style.Layout.Anchor.AnchorNames is not { } names)
            return false;

        foreach (var name in names)
        {
            if (string.Equals(name.Name, reference.Name, StringComparison.Ordinal) && ReferenceEquals(name.Scope, reference.Scope))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the range of the indices of candidates that contains the acceptable anchor elements of the box: they are descendants of
    /// its containing block (see <see cref="IsAcceptableAnchor"/>). The parts of a containing block that is an inline box may be in
    /// different subtrees: all the candidates are then read.
    /// </summary>
    private (int Start, int End) GetAcceptableRange(AnchorCandidates candidates, List<int> indices)
    {
        var containingBlock = _candidate.ContainingBlock;
        if (containingBlock.Kind == ContainerBoxKind.Viewport || containingBlock.IsInlineBox)
            return (0, indices.Count);

        if (!GetAnchorNameIndex().Descendants.TryGetValue(containingBlock, out var range))
            return (0, 0);

        return (Find(range.Start), Find(range.End));

        // The first candidate at a position or after it
        int Find(int position)
        {
            var low = 0;
            var high = indices.Count;
            while (low < high)
            {
                var middle = (low + high) >>> 1;
                if (candidates.Positions[indices[middle]] < position)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }

    /// <summary>
    /// Returns the nearest inclusive ancestor of an anchor element whose <c>anchor-scope</c> scopes a name
    /// (https://drafts.csswg.org/css-anchor-position-1/#anchor-scope), or null: the name is in scope for the descendants of this
    /// element (and of its pseudo-elements) in the flat tree.
    /// </summary>
    private Element? GetScope(ContainerBox anchor, string name)
    {
        var styleEngine = _context.Document.GetStyleEngine();
        for (var current = anchor.Element; current is not null; current = HtmlElement.GetFlatTreeParent(current) as Element)
        {
            if (ScopesName(ReferenceEquals(current, anchor.Element) ? anchor.Style : styleEngine.GetStyle(current), name, out _))
                return current;
        }

        return null;
    }

    /// <summary>Returns whether the <c>anchor-scope</c> of a style scopes a name.</summary>
    /// <param name="style">The style.</param>
    /// <param name="name">The name.</param>
    /// <param name="tree">The tree of the names of the declaration.</param>
    private static bool ScopesName(ComputedStyle style, string name, out Node? tree)
    {
        tree = null;
        if (!style.MayHaveCascadedValue("anchor-scope"))
            return false;

        var anchor = style.Layout.Anchor;
        tree = anchor.AnchorScopeTree;
        return anchor.AnchorScopeAll || (anchor.AnchorScope is { } scoped && Array.IndexOf(scoped, name) >= 0);
    }

    /// <summary>
    /// Returns whether an element is an acceptable anchor element for the box (https://drafts.csswg.org/css-anchor-position-1/#acceptable-anchor-element):
    /// it is laid out strictly before the box. Either it and the box have the same original containing block and it is in a lower top
    /// layer, or in the same top layer and not absolutely positioned or earlier in the tree order (as the boxes of a containing block are
    /// laid out in that order, these are the boxes already laid out by the containing block); or the element generating its containing
    /// block is an acceptable anchor element.
    /// </summary>
    public bool IsAcceptableAnchor(ContainerBox anchor) => MayBeAcceptableAnchor(anchor, Box, out var laidOutBox) && (laidOutBox is null || IsLaidOut(laidOutBox));

    /// <summary>Returns whether an element is an acceptable anchor element for a box of the containing block (see <see cref="IsAcceptableAnchor"/>).</summary>
    /// <param name="anchor">The anchor element.</param>
    /// <param name="positioned">The absolutely positioned box, whose descendants are not acceptable.</param>
    /// <param name="laidOutBox">The absolutely positioned box of the same containing block that must be laid out before, or null.</param>
    private bool MayBeAcceptableAnchor(ContainerBox anchor, ContainerBox? positioned, out ContainerBox? laidOutBox)
    {
        laidOutBox = null;
        var containingBlock = _candidate.ContainingBlock;
        var current = anchor;
        while (true)
        {
            // (a column spanner is laid out by its multi-column container, https://drafts.csswg.org/css-multicol-1/#column-span)
            ContainerBox next;
            for (var box = current; ; box = MultiColumnFlow.GetColumnSpannerContainer(box) ?? PositionedLayout.GetPositioningParent(box))
            {
                if (box is null || ReferenceEquals(box, positioned))
                    return false;

                // An in-flow descendant of the containing block is laid out before its absolutely positioned boxes
                if (!ReferenceEquals(box, current) && ReferenceEquals(box, containingBlock))
                    return true;

                if (box.Kind == ContainerBoxKind.Viewport)
                    return containingBlock.Kind == ContainerBoxKind.Viewport;

                if (box.Kind != ContainerBoxKind.TableGrid && PositionedLayout.IsAbsolutelyPositioned(box))
                {
                    var boxContainingBlock = PositionedLayout.FindContainingBlock(box);
                    if (ReferenceEquals(boxContainingBlock, containingBlock))
                    {
                        laidOutBox = box;
                        return true;
                    }

                    next = boxContainingBlock;
                    break;
                }
            }

            if (next.Kind == ContainerBoxKind.Viewport)
                return false;

            current = next;
        }
    }

    /// <summary>
    /// Returns whether an absolutely positioned box with the same containing block as the box was laid out before it (the boxes of
    /// the fragments laid out are in a set of the pass, extended with the fragments appended since the last query).
    /// </summary>
    private bool IsLaidOut(ContainerBox box)
    {
        if (_laidOut is null)
            return false;

        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_context.LaidOutBoxes, _laidOut, out _);
        if (entry.Boxes is null || entry.Count > _laidOut.Count)
        {
            entry = (0, entry.Boxes ?? new HashSet<ContainerBox>(ReferenceEqualityComparer.Instance));
            entry.Boxes.Clear();
        }

        for (var i = entry.Count; i < _laidOut.Count; i++)
        {
            entry.Boxes.Add(_laidOut[i].Box);
        }

        entry.Count = _laidOut.Count;
        return entry.Boxes.Contains(box);
    }

    /// <summary>
    /// Returns the anchor elements by anchor name, in tree order (the principal boxes whose element has <c>anchor-name</c>), built once
    /// per layout pass, and updated when the pass builds the contents of a container again.
    /// </summary>
    private AnchorNameIndex GetAnchorNameIndex()
    {
        if (_context.AnchorNameIndex is { } index && index.TryUpdate(GetScope))
            return index;

        index = _context.Engine.BoxTree?.Viewport is { } viewport ? AnchorNameIndex.Create(viewport) : new AnchorNameIndex();
        _context.AnchorNameIndex = index;
        return index;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Anchor boxes
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Returns the anchor box of an anchor element (https://drafts.csswg.org/css-anchor-position-1/#determining), or null when the
    /// element has no fragment in the containing block of the box (it is not laid out, e.g. in skipped contents).
    /// </summary>
    public AnchorBox? GetAnchorBox(ContainerBox anchor)
    {
        _anchorBoxes ??= new(ReferenceEqualityComparer.Instance);
        if (_anchorBoxes.TryGetValue(anchor, out var result))
            return result;

        result = ComputeAnchorBox(anchor);
        _anchorBoxes.Add(anchor, result);
        return result;
    }

    /// <summary>Returns whether a box is in contents that are not laid out (https://drafts.csswg.org/css-contain-2/#skips-its-contents): it has no fragment.</summary>
    private bool IsInSkippedContents(ContainerBox box)
    {
        for (var ancestor = box.Parent; ancestor is not null && !ReferenceEquals(ancestor, _hostFragment.Box); ancestor = ancestor.Parent)
        {
            if (ancestor.HasUnlaidSkippedContents)
                return true;
        }

        return false;
    }

    private AnchorBox? ComputeAnchorBox(ContainerBox anchor)
    {
        // (without this check, the whole fragment tree of the containing block is read)
        if (IsInSkippedContents(anchor))
            return null;

        _inFixedBox = false;
        PhysicalRect? rect = null;
        List<ContainerBox>? scrollContainers = null;

        // The fragments of an inline box are in the fragment of its block container (the parent of the anonymous block boxes of
        // its parts when it is split around block-level boxes)
        var laidOutBox = anchor;
        var isSplitInline = anchor is { IsInlineBox: true, Continuation: not null };
        if (isSplitInline)
        {
            laidOutBox = PositionedLayout.GetHost(anchor);
        }
        else
        {
            while (laidOutBox.IsInlineBox && laidOutBox.Parent is { } parent)
            {
                laidOutBox = parent;
            }
        }

        var scrolled = PhysicalOffset.Zero;
        BoxFragment? measuredFragment = null;
        var rectInFragment = default(PhysicalRect);
        var measuredInScrolledContents = false;
        if (FindLayoutFragment(laidOutBox) is { } fragment && TryMapToHost(fragment, fragment.LocalRect, inScrolledContents: false, ref scrollContainers, out scrolled) is { } mapped)
        {
            if (ReferenceEquals(laidOutBox, anchor) || !anchor.IsInlineBox)
            {
                rect = mapped;
                measuredFragment = fragment;
                rectInFragment = fragment.LocalRect;
            }
            else if ((isSplitInline ? FindSplitInlineFragments(fragment, anchor) : FindFragments(fragment, anchor)) is { } inlineRect)
            {
                // The rectangle of the fragments of the inline box in the coordinates of the block container (a scroll container
                // scrolls them)
                scrollContainers = null;
                var inScrolledContents = fragment.IsScrollContainer && !ReferenceEquals(fragment, _hostFragment);
                if (inScrolledContents)
                {
                    scrollContainers = [laidOutBox];
                }

                rect = TryMapToHost(fragment, inlineRect, inScrolledContents, ref scrollContainers, out scrolled);
                measuredFragment = fragment;
                rectInFragment = inlineRect;
                measuredInScrolledContents = inScrolledContents;
            }
        }

        if (rect is null)
        {
            // The fragments of the box are not the ones it was laid out in (e.g. the slices of a fragmented box): search the
            // fragment tree of the containing block
            scrollContainers = null;
            scrolled = PhysicalOffset.Zero;
            measuredFragment = null;
            rect = isSplitInline && ReferenceEquals(_hostFragment.Box, laidOutBox)
                ? FindSplitInlineFragments(_hostFragment, anchor)
                : FindFragments(_hostFragment, anchor, includeSelf: false, offset: PhysicalOffset.Zero, ref scrollContainers);
            if (_laidOut is not null)
            {
                foreach (var laidOut in _laidOut)
                {
                    if (FindFragments(laidOut, anchor, includeSelf: true, offset: laidOut.Offset, ref scrollContainers) is { } laidOutRect)
                    {
                        rect = rect is { } existing ? existing.Union(laidOutRect) : laidOutRect;
                    }
                }
            }
        }

        if (rect is not { } anchorRect)
            return null;

        // An anchor in a multi-column container nested in the strip of a fragmentation context: its anchor box is the one of its
        // fragments in the columns placed by the fragmentation context (see StripRelayout.GetNestedAnchorRect)
        if (!anchor.IsInlineBox && _context.StripRelayout is { } relayout && FindNestedMultiColumnContainer(anchor) is { } container)
        {
            relayout.RecordNestedAnchor(anchor, container);
            List<ContainerBox>? nestedScrollContainers = null;
            if (relayout.GetNestedAnchorRect(anchor) is { } nestedRect && container.LastLayoutFragment is { } containerFragment && containerFragment.LayoutPass == _context.Pass
                && TryMapToHost(containerFragment, nestedRect, inScrolledContents: false, ref nestedScrollContainers, out var nestedScrolled) is { } nestedMapped)
            {
                anchorRect = nestedMapped;
                scrolled = nestedScrolled;
                scrollContainers = nestedScrollContainers;
                measuredFragment = containerFragment;
                rectInFragment = nestedRect;
                measuredInScrolledContents = false;
            }
        }

        var inFixedBox = _inFixedBox;
        _inFixedBox = false;

        // The rectangle at the scroll positions 0 (the scroll offsets were subtracted inside the transforms of the scroll containers)
        return new AnchorBox(anchor, anchorRect.Translate(scrolled), scrollContainers is null ? [] : [.. scrollContainers], _includesViewportScroll && !inFixedBox, _hostFragment)
        {
            Fragment = measuredFragment,
            RectInFragment = rectInFragment,
            InScrolledContents = measuredInScrolledContents,
        };
    }

    /// <summary>
    /// Returns the fragment a box was laid out in by the pass, or null: the one of its last layout, or, when the pass did not lay it
    /// out because it used the result of a box that contains it (see <see cref="LayoutResultCache"/>), its only fragment in the
    /// fragment tree of the host and in the boxes laid out before by the same containing block.
    /// </summary>
    private BoxFragment? FindLayoutFragment(ContainerBox box)
    {
        var last = box.LastLayoutFragment;
        if (last is null || last.LayoutPass == _context.Pass && _context.LayoutCacheHitCount == 0)
            return last;

        if (_context.LayoutCacheHitCount == 0)
            return null;

        if (IsInHost(last))
            return last;

        // The fragments that contain the fragment of a box are the ones of the boxes that contain it, and their line boxes
        var ancestors = new HashSet<LayoutBox>(ReferenceEqualityComparer.Instance);
        for (LayoutBox? ancestor = box.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            ancestors.Add(ancestor);
        }

        BoxFragment? result = null;
        var stack = new Stack<Fragment>();
        PushChildren(_hostFragment);
        if (_laidOut is not null)
        {
            foreach (var laidOut in _laidOut)
            {
                Push(laidOut);
            }
        }

        while (stack.TryPop(out var fragment))
        {
            if (!ReferenceEquals(fragment.Box, box))
            {
                PushChildren(fragment);
                continue;
            }

            // (the slices of a fragmented box are not the fragment it was laid out in)
            if (result is not null || fragment is not BoxFragment { LayoutPass: not 0 } found)
                return null;

            result = found;
        }

        if (result is not null)
        {
            box.LastLayoutFragment = result;
        }

        return result;

        void PushChildren(Fragment fragment)
        {
            foreach (var child in fragment.ChildrenSpan)
            {
                Push(child);
            }
        }

        void Push(Fragment fragment)
        {
            if (fragment.Box is not { } fragmentBox || ReferenceEquals(fragmentBox, box) || ancestors.Contains(fragmentBox))
            {
                stack.Push(fragment);
            }
        }
    }

    /// <summary>Returns whether a fragment is in the fragment tree of the host, or in a box laid out before by the same containing block.</summary>
    private bool IsInHost(Fragment fragment)
    {
        var root = fragment;
        while (root.Parent is { } parent && !ReferenceEquals(root, _hostFragment))
        {
            root = parent;
        }

        return ReferenceEquals(root, _hostFragment) || (root is BoxFragment laidOut && _laidOut is not null && _laidOut.Contains(laidOut));
    }

    /// <summary>Returns the outermost multi-column container that contains an anchor in the containing block of the positioned box, or null.</summary>
    private ContainerBox? FindNestedMultiColumnContainer(ContainerBox anchor)
    {
        var host = _hostFragment.Box;
        ContainerBox? result = null;
        for (var ancestor = anchor.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ReferenceEquals(ancestor, host))
                return result;

            if (ancestor.Style.Layout.IsMultiColumnContainer)
            {
                result = ancestor;
            }
        }

        return null;
    }

    /// <summary>
    /// Maps a rectangle in the coordinates of a fragment to the coordinates of the fragment of the host (transforms and scroll offsets
    /// included), and collects the scroll containers on the way; returns null when the fragment is not in the fragment tree of the host.
    /// </summary>
    /// <param name="fragment">The fragment.</param>
    /// <param name="rect">The rectangle, in the coordinates of the fragment.</param>
    /// <param name="inScrolledContents">Whether the rectangle is in the scrolled contents of the fragment (a scroll container).</param>
    /// <param name="scrollContainers">The scroll containers, from the nearest one.</param>
    /// <param name="scrolled">The sum of the scroll offsets subtracted from the rectangle.</param>
    private PhysicalRect? TryMapToHost(BoxFragment fragment, PhysicalRect rect, bool inScrolledContents, ref List<ContainerBox>? scrollContainers, out PhysicalOffset scrolled)
    {
        Fragment current = fragment;
        List<ContainerBox>? containers = null;
        scrolled = PhysicalOffset.Zero;
        if (inScrolledContents)
        {
            var offset = GetScrollOffset(fragment.Box);
            rect = rect.Translate(-offset);
            scrolled += offset;
        }

        // The transforms of the boxes of a 3D rendering context are accumulated (https://drafts.csswg.org/css-transforms-2/#accumulated-3d-transformation-matrix-computation),
        // the rectangle is flattened when it leaves the context
        double[]? accumulated = null;
        while (!ReferenceEquals(current, _hostFragment))
        {
            if (current is BoxFragment boxFragment && (accumulated is not null || boxFragment.Box.Style.Layout.HasTransform) && LayoutTransforms.GetMatrix(boxFragment) is var matrix && (matrix is not null || accumulated is not null))
            {
                if (LayoutTransforms.ParticipatesIn3DRenderingContext(boxFragment) && current.Parent is { } contextParent && !ReferenceEquals(contextParent, _hostFragment))
                {
                    // (the offset is part of the accumulated matrix)
                    var local = matrix is null ? accumulated : accumulated is null ? matrix : CssTransforms.Multiply(matrix, accumulated);
                    accumulated = CssTransforms.Multiply([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, current.Offset.X, current.Offset.Y, 0, 1], local);
                    current = current.Parent;
                    continue;
                }

                rect = LayoutTransforms.TransformRect(rect, matrix is null ? accumulated : accumulated is null ? matrix : CssTransforms.Multiply(matrix, accumulated));
                accumulated = null;
            }

            rect = rect.Translate(current.Offset);
            if (current.Parent is not { } parent)
            {
                // A box laid out before by the same containing block (not yet a child of its fragment)
                if (current is not BoxFragment laidOut || _laidOut is null || !_laidOut.Contains(laidOut))
                    return null;

                if (laidOut.Box.Style.Layout.Position == PositionKind.Fixed && _hostFragment.Box.Kind == ContainerBoxKind.Viewport)
                {
                    _inFixedBox = true;
                }

                break;
            }

            if (!ReferenceEquals(parent, _hostFragment) && parent is BoxFragment { IsScrollContainer: true } scrollContainer)
            {
                (containers ??= []).Add(scrollContainer.Box);
                var offset = GetScrollOffset(scrollContainer.Box);
                rect = rect.Translate(-offset);
                scrolled += offset;
            }

            // A fixed positioned box of the viewport does not scroll with the document: neither does its contents
            if (ReferenceEquals(parent, _hostFragment) && current is BoxFragment { Box.Style.Layout.Position: PositionKind.Fixed } && _hostFragment.Box.Kind == ContainerBoxKind.Viewport)
            {
                _inFixedBox = true;
            }

            current = parent;
        }

        if (containers is not null)
        {
            (scrollContainers ??= []).AddRange(containers);
        }

        return rect;
    }

    /// <summary>Returns the current scroll offset of a scroll container.</summary>
    private PhysicalOffset GetScrollOffset(ContainerBox scrollContainer)
        => scrollContainer.Element is { } element && _context.Engine.TryGetScrollState(element) is { } state ? state.Offset : PhysicalOffset.Zero;

    /// <summary>
    /// Returns the bounding rectangle of an inline box split around block-level boxes (https://drafts.csswg.org/css2/#anonymous-block-level)
    /// in the descendants of the fragment of its block container, in its coordinates: its parts, and the block-level boxes split out of
    /// it, each one in the anonymous block box that holds it in the inline box, as wide as the content box of the block container (as in
    /// the browsers, the inline box spans these lines).
    /// </summary>
    private static PhysicalRect? FindSplitInlineFragments(BoxFragment container, ContainerBox inline)
    {
        var parts = new HashSet<ContainerBox>(ReferenceEqualityComparer.Instance);
        for (var part = inline; part is not null; part = part.Continuation)
        {
            parts.Add(part);
        }

        var content = container.ContentBoxRect;
        var isHorizontal = container.WritingDirection.IsHorizontal;
        PhysicalRect? result = null;
        Collect(container, PhysicalOffset.Zero);
        return result;

        void Collect(Fragment fragment, PhysicalOffset offset)
        {
            // The fragments of deeply nested inline boxes: the search continues on a new stack instead of overflowing the stack
            if (!StackGuard.HasSufficientStack)
            {
                StackGuard.RunOnNewStack(() =>
                {
                    Collect(fragment, offset);
                    return true;
                });
                return;
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                var childOffset = offset + child.Offset;
                if (child is BoxFragment childBox)
                {
                    if (parts.Contains(childBox.Box))
                    {
                        Add(new PhysicalRect(childOffset, child.Size));
                        continue;
                    }

                    if (IsSplitOutOf(childBox.Box))
                    {
                        var margin = childBox.MarginBoxRect.Translate(childOffset);
                        Add(isHorizontal ? new PhysicalRect(content.X, margin.Y, content.Width, margin.Height) : new PhysicalRect(margin.X, content.Y, margin.Width, content.Height));
                        continue;
                    }

                    if (childBox.IsScrollContainer || childBox.Box.IsOutOfFlow)
                        continue;
                }

                if (child.ChildrenSpan.Length > 0)
                {
                    Collect(child, childOffset);
                }
            }
        }

        void Add(PhysicalRect rect) => result = result is { } existing ? existing.Union(rect) : rect;

        // An in-flow block-level box split out of the inline box
        bool IsSplitOutOf(ContainerBox box)
        {
            if (!box.IsBlockLevel || box.IsOutOfFlow)
                return false;

            for (var parent = box.SplitInlineParent; parent is not null; parent = parent.Parent is { IsInlineBox: true } inlineParent ? inlineParent : null)
            {
                if (parts.Contains(parent))
                    return true;
            }

            return false;
        }
    }

    /// <summary>Returns the bounding rectangle of the fragments of a box (and of its continuations) in the descendants of a fragment, in its coordinates.</summary>
    private static PhysicalRect? FindFragments(Fragment root, ContainerBox box)
    {
        List<ContainerBox>? ignored = null;
        return FindFragments(root, box, includeSelf: false, PhysicalOffset.Zero, ref ignored);
    }

    private static PhysicalRect? FindFragments(Fragment fragment, ContainerBox box, bool includeSelf, PhysicalOffset offset, ref List<ContainerBox>? scrollContainers)
    {
        // The fragments of deeply nested boxes (e.g. the inline boxes of a line): the search continues on a new stack instead of
        // overflowing the stack
        if (!StackGuard.HasSufficientStack)
        {
            var containers = scrollContainers;
            (var rect, scrollContainers) = StackGuard.RunOnNewStack(() =>
            {
                var nested = FindFragments(fragment, box, includeSelf, offset, ref containers);
                return (nested, containers);
            });
            return rect;
        }

        PhysicalRect? result = null;
        if (includeSelf && fragment is BoxFragment self && IsFragmentOf(self, box))
            return GetTransformedRect(self).Translate(offset);

        foreach (var child in fragment.ChildrenSpan)
        {
            var childOffset = offset + child.Offset;
            if (child is BoxFragment childBox && IsFragmentOf(childBox, box))
            {
                // (each fragment of a box fragmented by a multi-column container is transformed with its own reference box)
                var childRect = GetTransformedRect(childBox).Translate(childOffset);
                result = result is { } existing ? existing.Union(childRect) : childRect;
                continue;
            }

            if (child.ChildrenSpan.Length > 0 && FindFragments(child, box, includeSelf: false, childOffset, ref scrollContainers) is { } nested)
            {
                result = result is { } existing ? existing.Union(nested) : nested;
                if (child is BoxFragment { IsScrollContainer: true } scrollContainer)
                {
                    (scrollContainers ??= []).Add(scrollContainer.Box);
                }
            }
        }

        return result;

        static bool IsFragmentOf(BoxFragment fragment, ContainerBox box)
        {
            for (var part = box; part is not null; part = part.Continuation)
            {
                if (ReferenceEquals(fragment.Box, part))
                    return true;
            }

            return false;
        }

        static PhysicalRect GetTransformedRect(BoxFragment fragment)
            => fragment.Box.Style.Layout.HasTransform && LayoutTransforms.GetMatrix(fragment) is { } matrix ? LayoutTransforms.TransformRect(fragment.LocalRect, matrix) : fragment.LocalRect;
    }
}
