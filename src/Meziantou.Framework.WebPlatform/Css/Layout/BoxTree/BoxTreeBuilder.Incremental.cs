using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

// The incremental update of the box tree: the boxes of the elements that changed (see BoxTreeChanges) are built again and replace
// their previous boxes, the other boxes are kept.
internal sealed partial class BoxTreeBuilder
{
    /// <summary>The maximum number of subtrees built by a patch (a root that cannot be built alone is replaced by its parent): beyond it, the tree is built again.</summary>
    private const int MaxPatchAttempts = 256;

    /// <summary>The state of a patch of the tree (see <see cref="TryPatch"/>) when the builder builds the boxes of a subtree, or null.</summary>
    private PatchState? _patch;

    /// <summary>The elements whose pseudo-elements use quotes (see <see cref="BoxTree.QuoteElements"/>), or null.</summary>
    private HashSet<Element>? _quoteElements;

    /// <summary>Whether a box is a run-in box (it is moved into the next block box by the fixup of its parent).</summary>
    private bool _usesRunIns;

    /// <summary>Whether a pseudo-element that does not generate a box (display: contents) sets, resets or increments a counter.</summary>
    private bool _hasUntrackedCounterOperations;

    private sealed class PatchState(BoxTree tree, StyleEngine engine, HashSet<Element> changed)
    {
        /// <summary>Whether the subtree read the counters of an element that the counters of the previous build do not have.</summary>
        public bool Failed { get; set; }

        /// <summary>Whether the tree uses quotes (see <see cref="BoxTree.QuoteElements"/>).</summary>
        public bool UsesQuotes { get; } = tree.QuoteElements is not null;

        /// <summary>Whether the subtree needs the depth of nesting of the quotes of the boxes before it: the tree is built again.</summary>
        public bool NeedsQuoteDepth { get; set; }

        /// <summary>The temporary parent of the new boxes, and the parent of the box they replace, which is their parent once patched.</summary>
        public (ContainerBox Temporary, ContainerBox Actual)? Parent { get; set; }

        /// <summary>
        /// The boxes of the elements of the subtree that did not change, kept (with their descendants and the state the layout
        /// attached to them), and the boxes that stand for them in the new boxes until they replace them (same kind, style and
        /// display: the fixups of their parent give the same boxes).
        /// </summary>
        public List<(ContainerBox Placeholder, ContainerBox Box)> Kept { get; } = [];

        /// <summary>
        /// Appends a placeholder of the boxes of an element when they can be kept: the element and its descendants did not change
        /// (it is not one of the changed elements nor an ancestor of one), its principal box could be built alone (see
        /// <see cref="CanBePatchRoot"/>) and has the style of the element.
        /// </summary>
        public bool TryKeep(Element element, ContainerBox parent)
        {
            if (changed.Contains(element) || !CanBePatchRoot(tree, engine, element) || tree.GetPrincipalBox(element) is not { } box || !ReferenceEquals(box.Style, engine.GetStyle(element)))
                return false;

            for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
            {
                if (BuildsContentsWithAncestor(ancestor))
                    return false;
            }

            var placeholder = new ContainerBox(box.Kind, box.Style, box.Display, element);
            parent.AppendChild(placeholder);
            Kept.Add((placeholder, box));
            return true;
        }
    }

    /// <summary>The boxes of an element built by a patch, which replace its previous principal box.</summary>
    private sealed record PatchedSubtree(Element Root, ContainerBox Previous, ContainerBox Box, ContainerBox TemporaryParent, BoxTreeBuilder Builder, HashSet<LayoutBox> Kept);

    /// <summary>Marks the tree as not patchable when the boxes built by this builder depend on boxes that a patch may not build again (see <see cref="BoxTree.IsPatchable"/>).</summary>
    private void RecordUnpatchableFeatures(BoxTree tree)
    {
        if (!IsPatchable())
        {
            tree.IsPatchable = false;
        }
    }

    // (what a text cut because of the total length of the texts shows depends on the texts before it)
    private bool IsPatchable()
        => !_generatedText.IsExceeded && !_usesRunIns && !_hasUntrackedCounterOperations && _firstLetterContainers.Count == 0 && _scrollControls is null
            && _reachedPickers is null && !_hasScopedViewTransitions && _counters is not { HasPseudoElementOperations: true };

    /// <summary>
    /// Patches the box tree of a document after the changes recorded by its style engine (see <see cref="BoxTreeChanges"/>): the
    /// boxes of each element that changed (its styles or the styles of its pseudo-elements were discarded, its attributes or its
    /// children changed) and of its descendants are built again, and replace its previous principal box in its parent box; the
    /// other boxes are kept (with the state the layout attached to them, see <see cref="LayoutResultCache"/>), and so are the boxes
    /// of the elements of a rebuilt subtree that did not change (see <see cref="PatchState.TryKeep"/>). Returns false when the
    /// tree must be built again: the tree is then unchanged.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The boxes of an element can be built alone when the boxes of its parent do not depend on them beyond their display: its
    /// principal box is a box of the element (not an inline box, which its block container splits around its block-level
    /// descendants, nor a run-in box) whose parent box keeps it as it is (not a ruby container or a MathML box, whose fixups
    /// change the display of their children). The new boxes must be one box of the same kind, display and positioning (the
    /// fixups of the parent box, e.g. the anonymous block boxes around the inline-level boxes, are the same). Otherwise, the
    /// boxes of the parent element are built again. The elements whose generation of boxes depends on their ancestors (the
    /// legends, the summaries, the contents of the select elements) are built with them; the root element, and the body element
    /// when its styles changed (they are propagated to the viewport), are built with the whole tree.
    /// </para>
    /// <para>
    /// The counters of the previous build are kept: the patch fails when the counter operations of the boxes it builds again
    /// (counter-reset, counter-increment, counter-set, the list items, the style containment) are not the ones of the previous
    /// boxes, or when a new element or pseudo-element reads the counters. The depth of nesting of the quotes is kept too: the patch
    /// fails when the subtrees contain quotes, or contained some (see <see cref="MayChangeQuotes"/>). The trees that use run-in boxes,
    /// <c>::first-letter</c> boxes, scroll navigation controls or view transitions are built again, and so are the trees whose top
    /// layer changed or has an element in the subtrees (e.g. its style changed).
    /// </para>
    /// <para>
    /// The SVG elements do not generate boxes, except the outermost svg elements and the <c>foreignObject</c> elements: no box is
    /// built for the changes of the other ones (see <see cref="IsSvgContentWithoutBox"/>).
    /// </para>
    /// </remarks>
    public static bool TryPatch(BoxTree tree, Document document, BoxTreeChanges changes)
    {
        if (changes.IsFull || !tree.IsPatchable || tree.Viewport is null || document.DocumentElement is not { } documentElement)
            return false;

        if (!tree.TopLayer.AsSpan().SequenceEqual([.. document.TopLayerElementsForRendering ?? []]) || document.HasScopedViewTransitions || document.ViewTransitionPseudoTree is not null || document.HasShadowRoots)
            return false;

        var engine = document.GetStyleEngine();
        var roots = new HashSet<Element>(ReferenceEqualityComparer.Instance);

        // The outermost svg elements whose SVG content changed, and whether their boxes are kept
        Dictionary<Element, bool>? svgRoots = null;

        // The changed elements and their ancestors: the boxes of the other elements can be kept
        var changed = new HashSet<Element>(ReferenceEqualityComparer.Instance);
        foreach (var svg in changes.SvgContents)
        {
            if (document.ContainsForeignObject(svg) || tree.GetPrincipalBox(svg) is not { Kind: ContainerBoxKind.Replaced, FirstChild: null })
            {
                changes.Elements.Add(svg);
            }
        }

        IEnumerable<Element> elements = changes.Elements;
        if (changes.RestyledElements.Count > 0)
        {
            elements = [.. changes.Elements, .. changes.RestyledElements.Where(element => !changes.Elements.Contains(element) && !TryRestyle(tree, document, changes, element))];
        }

        foreach (var element in elements)
        {
            // (the boxes of a removed element are removed with the boxes of its parent, whose children changed)
            if (!element.IsConnected || !ReferenceEquals(element.NodeDocument, document) || IsInUnrenderedSubtree(engine, element))
                continue;

            if (IsSvgContentWithoutBox(tree, element, ref svgRoots))
                continue;

            if (FindPatchRoot(tree, engine, element, documentElement) is not { } root)
                return false;

            roots.Add(root);
            for (var ancestor = element; ancestor is not null && changed.Add(ancestor); ancestor = ancestor.ParentElement)
            {
            }
        }

        // The subtrees are built (a root that cannot be built alone is replaced by the root of its parent), then the tree is changed
        var subtrees = new Dictionary<Element, PatchedSubtree>(ReferenceEqualityComparer.Instance);
        var attempts = 0;
        while (true)
        {
            foreach (var root in roots.ToArray())
            {
                if (HasAncestorIn(roots, root))
                {
                    roots.Remove(root);
                    subtrees.Remove(root);
                }
            }

            if (MayChangeQuotes(tree, engine, roots) || Array.Exists(tree.TopLayer, element => roots.Contains(element) || HasAncestorIn(roots, element)))
                return false;

            Element? failed = null;
            foreach (var root in roots)
            {
                if (subtrees.ContainsKey(root))
                    continue;

                if (++attempts > MaxPatchAttempts)
                    return false;

                if (BuildPatchedSubtree(tree, engine, changed, root, documentElement, out var needsFullBuild) is not { } subtree)
                {
                    // (the quotes or the length of the generated texts: the boxes of the ancestors contain the ones that need it)
                    if (needsFullBuild)
                        return false;

                    failed = root;
                    break;
                }

                subtrees.Add(root, subtree);
            }

            if (failed is null)
                break;

            roots.Remove(failed);
            if (failed.ParentElement is not { } parent || FindPatchRoot(tree, engine, parent, documentElement) is not { } parentRoot)
                return false;

            roots.Add(parentRoot);
            for (var ancestor = failed; ancestor is not null && changed.Add(ancestor); ancestor = ancestor.ParentElement)
            {
            }
        }

        var contentVisibilityChanged = false;
        var generatedTextLength = 0L;
        foreach (var subtree in subtrees.Values)
        {
            ReplaceSubtree(tree, subtree);
            var builder = subtree.Builder;
            contentVisibilityChanged |= builder._contentVisibilityAutoBoxes.Count > 0 || builder._containIntrinsicSizeAutoBoxes.Count > 0;
            tree.Counters ??= builder._counters;

            // (the subtrees are built before the tree is changed: each one started from the length of the tree)
            generatedTextLength += builder._generatedText.Used - tree.GeneratedTextLength;
        }

        tree.GeneratedTextLength = (int)Math.Min(int.MaxValue, tree.GeneratedTextLength + generatedTextLength);

        // The sizes of the kept orthogonal flows depend on the nearest scroll container, which can be one of the new boxes
        if (tree.Viewport is { } viewportBox)
        {
            tree.ScrollportFallbackSizes.Invalidate(viewportBox);
        }

        // The places of the foreignObject elements depend on the bounding boxes of the other SVG elements (transform-box: fill-box)
        foreach (var svg in svgRoots?.Keys ?? Enumerable.Empty<Element>())
        {
            if (tree.GetPrincipalBox(svg) is { FirstChild: not null } svgBox)
            {
                LayoutResultCache.Invalidate(svgBox);
            }
        }

        // The boxes of the collapsible white space removed by the fixups stay in the boxes by node (as in a build): the ones of the
        // removed text nodes are pruned when they may be many
        if (tree.Boxes.Count > (2 * tree.PrunedBoxCount) + 256)
        {
            PruneDisconnectedNodes(tree);
        }

        // The lists of boxes are in tree order: they are collected again
        if (contentVisibilityChanged || tree.ContentVisibilityAutoBoxes.Count > 0 || tree.ContainIntrinsicSizeAutoBoxes.Count > 0)
        {
            CollectContentVisibilityBoxes(tree, engine.MayHaveContentVisibility());
        }

        return true;
    }

    /// <summary>
    /// Gives its new style to the box of an element whose own style only was computed again, when the new style only places the box
    /// (see <see cref="CssPropertyDependencies.OnlyPlacesElement"/>, e.g. an animation of <c>left</c> or <c>transform</c>): the box, its
    /// descendants and their layouts are kept. Returns false when the boxes of the element must be built again.
    /// </summary>
    private static bool TryRestyle(BoxTree tree, Document document, BoxTreeChanges changes, Element element)
    {
        if (tree.GetPrincipalBox(element) is not { Kind: ContainerBoxKind.Normal or ContainerBoxKind.TableWrapper } box || !element.IsConnected || !ReferenceEquals(element.NodeDocument, document) || HasAncestorIn(changes.Elements, element))
            return false;

        // (the layout replaces the style of an anchor-positioned box, see AnchorPositioning)
        var engine = document.GetStyleEngine();
        if (!(box.IsInlineBox ? CanRestyleInlineBox(box, element) : CanBePatchRoot(tree, engine, element)) || AnchorPositioning.IsAnchorPositioned(box))
            return false;

        // (the principal box of a fieldset has a style derived from the one of the element, see GetFieldsetStyles)
        var fieldsetContent = element.TagId == TagId.Fieldset ? BlockFormattingContext.FindFieldsetContent(box) : null;
        var previous = fieldsetContent is null ? box.Style : fieldsetContent.Style.Parent!;
        var style = engine.GetStyle(element);
        if (ReferenceEquals(previous, style))
            return true;

        if (style.Layout.Anchor.UsesAnchorFunctions || !StyleEngine.OnlyPlacesElement(previous, style))
            return false;

        var boxStyle = style;
        if (fieldsetContent is not null)
        {
            if (MoveFieldsetStyles(previous, style, box.Style, fieldsetContent.Style) is not { } frameStyle)
                return false;

            boxStyle = frameStyle;
        }
        else if (!previous.TryMoveDerivedStyles(style, AnonymousStyleKey))
        {
            return false;
        }

        // The text runs of the element have its style, also the ones in the anonymous boxes, and the grid box of a table
        for (ContainerBox? container = box; container is not null; container = ContainerBox.GetNextContainerInTreeOrder(container, box, skipDescendants: !ReferenceEquals(container, box) && !ReferenceEquals(container.Style, style) && !container.IsAnonymous))
        {
            foreach (var child in container.Children)
            {
                if (child is TextRun or ContainerBox { Kind: ContainerBoxKind.TableGrid } && ReferenceEquals(child.Style, previous))
                {
                    child.Style = style;
                }
            }
        }

        if (box.IsInlineBox)
        {
            LayoutResultCache.SetPlacedInlineBoxStyle(box, boxStyle);
        }
        else
        {
            LayoutResultCache.SetPlacedBoxStyle(box, boxStyle);
        }

        return true;
    }

    /// <summary>
    /// Returns whether the inline box of an element can keep its descendants with a new style that only places it: it is the only box
    /// of the element (it is not split around block-level boxes, which move with it but are in other boxes).
    /// </summary>
    private static bool CanRestyleInlineBox(ContainerBox box, Element element)
        => element.IsHtmlNamespace && element.TagId is not (TagId.Html or TagId.Head or TagId.Body)
            && box is { PseudoElement: null, Continuation: null, PreviousContinuation: null, IsInTopLayer: false, LayoutApi: null, Parent.LayoutApi: null }
            && ReferenceEquals(box.Element, element) && box.Display.Outside != DisplayOutside.RunIn;

    /// <summary>
    /// Gives the style of the content box of a fieldset (see <see cref="GetFieldsetStyles"/>) to a new style of the fieldset that only
    /// places it, and returns the new style of its principal box. Returns null, without moving it, when the content box has another style.
    /// </summary>
    private static ComputedStyle? MoveFieldsetStyles(ComputedStyle previous, ComputedStyle style, ComputedStyle frame, ComputedStyle content)
    {
        // (the content box is the containing block of the positioned descendants when the fieldset is one)
        if (previous.Layout.EstablishesFixedPositionContainingBlock != style.Layout.EstablishesFixedPositionContainingBlock)
            return null;

        // (the content style inherits from the style of the fieldset, the frame style has its declarations)
        var key = (FieldsetFrameStyleKey, GetFieldsetContentDisplay(style));
        if (style.HasDerivedStyles || !previous.HasOnlyDerivedStyle(key, frame) || !frame.HasOnlyDerivedStyle(FieldsetContentStyleKey, content))
            return null;

        content.ReplaceParent(style);
        return style.GetDerivedStyle(key, content, static (style, content) => CreateFieldsetFrameStyle(style, content));
    }

    /// <summary>
    /// Returns whether an element is in the SVG content of an outermost svg element whose boxes do not depend on it: neither the
    /// element nor its descendants have a <c>foreignObject</c> element, and the <c>foreignObject</c> elements that have a box are
    /// still in the svg element.
    /// </summary>
    private static bool IsSvgContentWithoutBox(BoxTree tree, Element element, ref Dictionary<Element, bool>? svgRoots)
    {
        if (element is not SvgElement || element.NodeDocument.ContainsForeignObject(element))
            return false;

        var svg = GetTopmostSvgElement(element);
        if (ReferenceEquals(svg, element))
            return false;

        svgRoots ??= new(ReferenceEqualityComparer.Instance);
        if (!svgRoots.TryGetValue(svg, out var isKept))
        {
            isKept = BoxGeneration.IsSvgRoot(svg) && tree.GetPrincipalBox(svg) is { Kind: ContainerBoxKind.Replaced } box && ReferenceEquals(box.Element, svg) && ContainsForeignObjects(box, svg);
            svgRoots.Add(svg, isKept);
        }

        return isKept;

        static bool ContainsForeignObjects(ContainerBox box, Element svg)
        {
            for (var child = box.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child.Element is not SvgForeignObjectElement { IsConnected: true } foreignObject || !ReferenceEquals(GetTopmostSvgElement(foreignObject), svg))
                    return false;
            }

            return true;
        }

        static Element GetTopmostSvgElement(Element element)
        {
            while (element.ParentNode is SvgElement parent and not SvgForeignObjectElement)
            {
                element = parent;
            }

            return element;
        }
    }

    /// <summary>Returns whether an ancestor of an element is not rendered (display: none): the element has no box, and the changes of its ancestors are recorded with them.</summary>
    private static bool IsInUnrenderedSubtree(StyleEngine engine, Element element)
    {
        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (engine.GetStyle(ancestor).Layout.Display.IsNone)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns whether the subtrees to build again may change the depth of nesting of the quotes, which continues from the
    /// previous boxes in tree order: an element whose pseudo-elements used quotes is in one of them (even when its boxes would be
    /// kept: it may have moved in its parent), was removed from the document, or was moved in a subtree that is not rendered (the
    /// changes of these subtrees are ignored). The marks of the quotes may change with the
    /// language of the document, which is not a style.
    /// </summary>
    private static bool MayChangeQuotes(BoxTree tree, StyleEngine engine, HashSet<Element> roots)
    {
        if (tree.QuoteElements is not { } quoteElements)
            return false;

        if (roots.FirstOrDefault() is { } first && first.NodeDocument.PragmaSetDefaultLanguage != tree.QuoteDocumentLanguage)
            return true;

        foreach (var element in quoteElements)
        {
            if (!element.IsConnected || roots.Contains(element) || HasAncestorIn(roots, element) || IsInUnrenderedSubtree(engine, element))
                return true;
        }

        return false;
    }

    private static bool HasAncestorIn(HashSet<Element> roots, Element element)
    {
        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (roots.Contains(ancestor))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the element whose boxes are built again for a change of an element: the element or its nearest ancestor whose
    /// boxes can be built alone (see <see cref="CanBePatchRoot"/>) and that is not in an element whose contents are built with it
    /// (see <see cref="BuildsContentsWithAncestor"/>), or null when the whole tree must be built again (the root element, or the
    /// body element whose styles changed).
    /// </summary>
    private static Element? FindPatchRoot(BoxTree tree, StyleEngine engine, Element element, Element documentElement)
    {
        Element? candidate = null;
        for (var current = element; current is not null; current = current.ParentElement)
        {
            if (ReferenceEquals(current, documentElement))
                return candidate;

            if (BuildsContentsWithAncestor(current))
            {
                candidate = null;
            }
            else if (candidate is null && CanBePatchRoot(tree, engine, current))
            {
                candidate = current;
            }
        }

        return null;
    }

    /// <summary>Whether the boxes of the contents of an element depend on the element or its ancestors: the contents of the select, datalist, option and optgroup elements (built in the picker of a select element).</summary>
    private static bool BuildsContentsWithAncestor(Element element)
        => element.IsHtmlNamespace && element.TagId is TagId.Select or TagId.Datalist or TagId.Option or TagId.Optgroup;

    /// <summary>Whether the boxes of an element can be built alone and replace its principal box (see <see cref="TryPatch"/>).</summary>
    private static bool CanBePatchRoot(BoxTree tree, StyleEngine engine, Element element)
    {
        // The legends (the rendered legend of a fieldset) and the summaries (the summary of a details element) depend on their
        // parent; the root element is built with the whole tree
        if (!element.IsHtmlNamespace || element.TagId is TagId.Legend or TagId.Summary or TagId.Html or TagId.Head)
            return false;

        if (tree.GetPrincipalBox(element) is not { } box || box.PseudoElement is not null || !ReferenceEquals(box.Element, element))
            return false;

        // The styles of the body element are propagated to the viewport (its writing mode, its overflow): the tree is built again
        // when they change
        if (element.TagId == TagId.Body && !ReferenceEquals(box.Style, engine.GetStyle(element)))
            return false;

        if (box.Kind is not (ContainerBoxKind.Normal or ContainerBoxKind.Replaced or ContainerBoxKind.TableWrapper))
            return false;

        if (box.Parent is not { } parent || box.Continuation is not null || box.PreviousContinuation is not null || box.IsInTopLayer || box.IsInlineBox || box.Display.Outside == DisplayOutside.RunIn)
            return false;

        // The fixups of the ruby containers, of the MathML boxes and of the run-in boxes change the display of their children;
        // the boxes laid out by a layout API class are wrapped by the fixup of their container
        var parentDisplay = parent.Display;
        if (parent.Kind != ContainerBoxKind.TableGrid && (parentDisplay.Inside is DisplayInside.Ruby or DisplayInside.Math || parentDisplay.IsInternalRubyBox || parentDisplay.Outside == DisplayOutside.RunIn))
            return false;

        return parent.LayoutApi is null && box.LayoutApi is null;
    }

    /// <summary>Builds the boxes of an element in a temporary parent, or returns null when they cannot replace its principal box (see <see cref="TryPatch"/>).</summary>
    private static PatchedSubtree? BuildPatchedSubtree(BoxTree tree, StyleEngine engine, HashSet<Element> changed, Element root, Element documentElement, out bool needsFullBuild)
    {
        var previous = tree.GetPrincipalBox(root)!;
        var patch = new PatchState(tree, engine, changed);
        var builder = new BoxTreeBuilder(documentElement) { _counters = tree.Counters, _patch = patch };
        builder._generatedText.Used = tree.GeneratedTextLength;
        var parent = new ContainerBox(ContainerBoxKind.Anonymous, previous.Parent!.Style, Display.Block, element: null);
        patch.Parent = (parent, previous.Parent);
        builder.BuildElement(root, parent);
        needsFullBuild = patch.NeedsQuoteDepth || builder._quoteElements is not null || builder._generatedText.IsExceeded;
        if (needsFullBuild || patch.Failed || !builder.IsPatchable())
            return null;

        if (parent.FirstChild is not ContainerBox box || !ReferenceEquals(box, parent.LastChild) || !ReferenceEquals(builder._boxes.GetValueOrDefault((root, null)), box))
            return null;

        if (box.Kind != previous.Kind || box.Display != previous.Display || box.IsOutOfFlow != previous.IsOutOfFlow || box.Continuation is not null)
            return null;

        // The counters of the previous build are valid while the counter operations are the same (the kept boxes do not change)
        var kept = new HashSet<LayoutBox>(ReferenceEqualityComparer.Instance);
        foreach (var (_, keptBox) in patch.Kept)
        {
            kept.Add(keptBox);
        }

        if (!CounterOperationsEqual(previous, box, kept))
            return null;

        return new PatchedSubtree(root, previous, box, parent, builder, kept);
    }

    /// <summary>Replaces the principal box of the root of a patched subtree by its new boxes.</summary>
    private static void ReplaceSubtree(BoxTree tree, PatchedSubtree subtree)
    {
        var (root, previous, box, temporaryParent, builder, kept) = subtree;
        var boxes = tree.Boxes;

        // The ::first-line styles of the ancestors apply to the first formatted line of the kept boxes: their layout results depend on
        // them, on their display and on the boxes before the kept boxes
        var keptBoxes = builder._patch!.Kept;
        var firstLineStyles = new List<ComputedStyle>?[keptBoxes.Count];
        for (var i = 0; i < firstLineStyles.Length; i++)
        {
            firstLineStyles[i] = InlineLayoutAlgorithm.GetFirstLineStyles(keptBoxes[i].Box);
        }

        // The first and the last formatted lines of the kept boxes are trimmed by the text-box-trim of the ancestors whose first or
        // last formatted line they are: it depends on the ancestors, and on the boxes before and after the kept boxes
        var trimmedLines = new (bool Start, bool End)[keptBoxes.Count];
        for (var i = 0; i < trimmedLines.Length; i++)
        {
            trimmedLines[i] = GetTrimmedLines(keptBoxes[i].Box);
        }

        List<Element>? firstLetterAncestors = null;
        RemoveBoxes(boxes, previous, root, ref firstLetterAncestors, kept);
        boxes.Remove((root, null));

        // The kept boxes replace their placeholders (they are moved from the previous boxes)
        foreach (var (placeholder, keptBox) in keptBoxes)
        {
            // The inline box that contains a kept block-level box may be a new one, or not contain it anymore: it moves the box (see
            // PositionedLayout.SetRelativeOffset) and changes its alignment, which are in the layout result of the box
            if (placeholder.SplitInlineParent is not null || keptBox.SplitInlineParent is not null)
            {
                keptBox.SplitInlineParent = placeholder.SplitInlineParent;
                LayoutResultCache.Invalidate(keptBox);
            }

            var placeholderParent = placeholder.Parent!;
            placeholderParent.InsertBefore(keptBox, placeholder);
            placeholderParent.RemoveChild(placeholder);
        }

        // The new box is in the same inline box as the box it replaces, when it is a block-level box in an inline box
        if (previous.SplitInlineParent is { } splitInlineParent)
        {
            box.SplitInlineParent = splitInlineParent;
        }

        var parent = previous.Parent!;
        temporaryParent.RemoveChild(box);
        parent.InsertBefore(box, previous);
        parent.RemoveChild(previous);

        // The boxes that contain the new boxes are laid out again
        LayoutResultCache.Invalidate(parent);
        for (var i = 0; i < firstLineStyles.Length; i++)
        {
            var keptBox = keptBoxes[i].Box;
            if (!HaveSameStyles(firstLineStyles[i], InlineLayoutAlgorithm.GetFirstLineStyles(keptBox)))
            {
                LayoutResultCache.Invalidate(InlineLayoutAlgorithm.GetFirstLineContainer(keptBox));
            }

            var (trimsStart, trimsEnd) = GetTrimmedLines(keptBox);
            if (trimsStart != trimmedLines[i].Start)
            {
                LayoutResultCache.Invalidate(InlineLayoutAlgorithm.GetTextBoxTrimContainer(keptBox, start: true));
            }

            if (trimsEnd != trimmedLines[i].End)
            {
                LayoutResultCache.Invalidate(InlineLayoutAlgorithm.GetTextBoxTrimContainer(keptBox, start: false));
            }
        }

        foreach (var (key, value) in builder._boxes)
        {
            boxes[key] = value;
        }

        static (bool Start, bool End) GetTrimmedLines(ContainerBox box) => (InlineLayoutAlgorithm.IsTextBoxTrimmed(box, start: true), InlineLayoutAlgorithm.IsTextBoxTrimmed(box, start: false));

        static bool HaveSameStyles(List<ComputedStyle>? previous, List<ComputedStyle>? current)
        {
            if (previous is null || current is null)
                return previous is null && current is null;

            return previous.Count == current.Count && previous.Zip(current).All(pair => ReferenceEquals(pair.First, pair.Second));
        }
    }

    private static void PruneDisconnectedNodes(BoxTree tree)
    {
        List<(Node, string?)>? disconnected = null;
        foreach (var key in tree.Boxes.Keys)
        {
            if (!key.Node.IsConnected)
            {
                (disconnected ??= []).Add(key);
            }
        }

        if (disconnected is not null)
        {
            foreach (var key in disconnected)
            {
                tree.Boxes.Remove(key);
            }
        }

        tree.PrunedBoxCount = tree.Boxes.Count;
    }

    /// <summary>Collects the boxes of the lists of the tree that depend on content-visibility and contain-intrinsic-size, in tree order.</summary>
    private static void CollectContentVisibilityBoxes(BoxTree tree, bool mayUseContainIntrinsicSizeAuto)
    {
        tree.ContentVisibilityAutoBoxes.Clear();
        tree.ContainIntrinsicSizeAutoBoxes.Clear();

        // (a walk without recursion: the tree may be deeper than the stack allows)
        var viewport = tree.Viewport!;
        for (var box = ContainerBox.GetNextContainerInTreeOrder(viewport, viewport); box is not null; box = ContainerBox.GetNextContainerInTreeOrder(box, viewport))
        {
            if (box.Element is { } element && box.PseudoElement is null && ReferenceEquals(tree.GetPrincipalBox(element), box))
            {
                if (box.IsContentVisibilityAuto)
                {
                    tree.ContentVisibilityAutoBoxes.Add(box);
                }

                if (mayUseContainIntrinsicSizeAuto && LastRememberedSizes.MayHaveAutoKeyword(box.Style))
                {
                    tree.ContainIntrinsicSizeAutoBoxes.Add(box);
                }
            }
        }
    }

    /// <summary>Returns whether a style sets, resets or increments a counter, or is the style of a list item, or has style containment (see <see cref="CssCounters"/>).</summary>
    private static bool HasCounterOperations(ComputedStyle style)
        => CssCounters.GetCounterProperty(style, "counter-reset") != "none" || CssCounters.GetCounterProperty(style, "counter-increment") != "none" || CssCounters.GetCounterProperty(style, "counter-set") != "none"
            || IsListItem(style) || style.Layout.HasStyleContainment;

    private static bool IsListItem(ComputedStyle style) => style.GetComputedValue("display").Contains("list-item", StringComparison.Ordinal);

    /// <summary>
    /// Returns whether the counter operations of the boxes of two subtrees are the same (see <see cref="CssCounters"/>): the
    /// operations of the elements and pseudo-elements of their boxes, in tree order. The elements and pseudo-elements without box
    /// have no counter operation (display: none and contents; the pseudo-elements with display: contents make the tree not
    /// patchable).
    /// </summary>
    private static bool CounterOperationsEqual(ContainerBox previous, ContainerBox box, HashSet<LayoutBox> kept)
    {
        var previousOperations = new List<CounterOperations>();
        var operations = new List<CounterOperations>();
        CollectCounterOperations(previous, previousOperations, kept);
        CollectCounterOperations(box, operations, kept);
        return previousOperations.SequenceEqual(operations);
    }

    private static void CollectCounterOperations(ContainerBox root, List<CounterOperations> operations, HashSet<LayoutBox> kept)
    {
        // (a walk of the boxes in tree order without recursion: the subtree may be deeper than the stack allows)
        LayoutBox? box = root;
        while (box is not null)
        {
            if (box.Element is { } element && (box is ContainerBox { IsAnonymous: false } || box.PseudoElement is not null) && HasCounterOperations(box.Style))
            {
                var style = box.Style;
                operations.Add(new CounterOperations(element, box.PseudoElement, style.GetComputedValue("counter-reset"), style.GetComputedValue("counter-increment"), style.GetComputedValue("counter-set"),
                    IsListItem(style), style.Layout.HasStyleContainment));
            }

            // (the boxes of a kept box are kept: its placeholder in the new boxes has no children)
            if (box is ContainerBox { FirstChild: { } firstChild } && !kept.Contains(box))
            {
                box = firstChild;
                continue;
            }

            while (box is not null && !ReferenceEquals(box, root) && box.NextSibling is null)
            {
                box = box.Parent;
            }

            box = box is null || ReferenceEquals(box, root) ? null : box.NextSibling;
        }
    }

    /// <summary>
    /// Returns a description of the first difference between a patched box tree and the tree built for the same document and
    /// styles, or null when they are the same: the boxes (their kinds, displays, elements, flags and texts, the styles of the
    /// boxes of the elements and the parents of the derived styles), the boxes by node and the lists of the trees. For the check
    /// of the incremental layout (see <see cref="LayoutEngine.VerifyIncrementalLayout"/>).
    /// </summary>
    internal static string? DescribeDifference(BoxTree patched, BoxTree built)
    {
        if (patched.Viewport is null || built.Viewport is null)
            return patched.Viewport == built.Viewport ? null : "the viewport box";

        var map = new Dictionary<LayoutBox, LayoutBox>(ReferenceEqualityComparer.Instance);
        if (DescribeDifference(patched.Viewport, built.Viewport, map) is { } difference)
            return difference;

        // (the boxes of the collapsible white space removed by the fixups stay in the boxes by node, as the boxes of the removed
        // text nodes until the tree is pruned: such a box is not in the tree)
        var builtBoxes = new HashSet<LayoutBox>(map.Values, ReferenceEqualityComparer.Instance);
        foreach (var ((node, pseudoElement), builtBox) in built.Boxes)
        {
            var inTree = builtBoxes.Contains(builtBox);
            if (!patched.Boxes.TryGetValue((node, pseudoElement), out var patchedBox) || (map.TryGetValue(patchedBox, out var mapped) ? !ReferenceEquals(mapped, builtBox) : inTree))
                return $"the box of {Describe(node)}{(pseudoElement is null ? "" : "::" + pseudoElement)} by node";
        }

        foreach (var ((node, pseudoElement), patchedBox) in patched.Boxes)
        {
            if (map.ContainsKey(patchedBox) && !built.Boxes.ContainsKey((node, pseudoElement)))
                return $"the box of {Describe(node)}{(pseudoElement is null ? "" : "::" + pseudoElement)} by node is not built";
        }

        if (!ListsEqual(patched.ContentVisibilityAutoBoxes, built.ContentVisibilityAutoBoxes, map) || !ListsEqual(patched.ContainIntrinsicSizeAutoBoxes, built.ContainIntrinsicSizeAutoBoxes, map))
            return "the boxes with content-visibility: auto or contain-intrinsic-size: auto";

        return null;

        static bool ListsEqual(List<ContainerBox> patched, List<ContainerBox> built, Dictionary<LayoutBox, LayoutBox> map)
        {
            if (patched.Count != built.Count)
                return false;

            for (var i = 0; i < patched.Count; i++)
            {
                if (!map.TryGetValue(patched[i], out var mapped) || !ReferenceEquals(mapped, built[i]))
                    return false;
            }

            return true;
        }
    }

    private static string? DescribeDifference(LayoutBox patchedRoot, LayoutBox builtRoot, Dictionary<LayoutBox, LayoutBox> map)
    {
        // (in tree order, without recursion: the box tree can be deep)
        var patched = patchedRoot;
        var built = builtRoot;
        while (true)
        {
            map[patched] = built;
            if (DescribeBoxDifference(patched, built) is { } difference)
                return difference;

            if (DescribeSplitInlineDifference(patched, built, map) is { } splitInlineDifference)
                return splitInlineDifference;

            var patchedNext = (patched as ContainerBox)?.FirstChild;
            var builtNext = (built as ContainerBox)?.FirstChild;
            while (patchedNext is null && builtNext is null)
            {
                if (ReferenceEquals(patched, patchedRoot))
                    return null;

                patchedNext = patched.NextSibling;
                builtNext = built.NextSibling;
                patched = patched.Parent!;
                built = built.Parent!;
            }

            // (the parents are the current boxes)
            if (patchedNext is null)
                return $"{BoxTree.Describe(builtNext!.Parent!)}: the children (missing {BoxTree.Describe(builtNext)})";

            if (builtNext is null)
                return $"{BoxTree.Describe(built)}: the children (extra {BoxTree.Describe(patchedNext)})";

            patched = patchedNext;
            built = builtNext;
        }
    }

    /// <summary>
    /// Returns a description of the difference between the inline boxes that two boxes were split out of (see
    /// <see cref="ContainerBox.SplitInlineParent"/>), or null. The inline box is the part before the box: it was already mapped.
    /// </summary>
    private static string? DescribeSplitInlineDifference(LayoutBox patched, LayoutBox built, Dictionary<LayoutBox, LayoutBox> map)
    {
        var patchedInline = (patched as ContainerBox)?.SplitInlineParent;
        var builtInline = (built as ContainerBox)?.SplitInlineParent;
        if (patchedInline is null && builtInline is null)
            return null;

        return patchedInline is not null && builtInline is not null && map.TryGetValue(patchedInline, out var mapped) && ReferenceEquals(mapped, builtInline)
            ? null
            : $"{BoxTree.Describe(built)}: the inline box that contains it is {(patchedInline is null ? "null" : BoxTree.Describe(patchedInline))}";
    }

    /// <summary>Returns a description of the first difference between two boxes, without their descendants (see <see cref="DescribeDifference(BoxTree, BoxTree)"/>).</summary>
    private static string? DescribeBoxDifference(LayoutBox patched, LayoutBox built)
    {
        if (!ReferenceEquals(patched.Element, built.Element) || patched.PseudoElement != built.PseudoElement || patched.Display != built.Display || patched.GetType() != built.GetType())
            return $"{BoxTree.Describe(built)}: the box is {BoxTree.Describe(patched)}";

        if (!StylesEquivalent(patched.Style, built.Style))
            return $"{BoxTree.Describe(built)}: the style";

        if (patched is TextRun patchedRun)
        {
            var builtRun = (TextRun)built;
            return patchedRun.Kind == builtRun.Kind && ReferenceEquals(patchedRun.Node, builtRun.Node) && patchedRun.Start == builtRun.Start && patchedRun.Length == builtRun.Length && patchedRun.Text.SequenceEqual(builtRun.Text)
                ? null
                : $"{BoxTree.Describe(built)}: the text run is {BoxTree.Describe(patched)}";
        }

        var patchedBox = (ContainerBox)patched;
        var builtBox = (ContainerBox)built;
        if (patchedBox.Kind != builtBox.Kind || patchedBox.ChildrenAreInline != builtBox.ChildrenAreInline || patchedBox.IsOutsideMarker != builtBox.IsOutsideMarker
            || patchedBox.IsRubyWhiteSpace != builtBox.IsRubyWhiteSpace || patchedBox.SkipsContents != builtBox.SkipsContents || patchedBox.IsContentVisibilityAuto != builtBox.IsContentVisibilityAuto || patchedBox.GeneratedImage != builtBox.GeneratedImage || patchedBox.MarkerSymbol != builtBox.MarkerSymbol
            || patchedBox.IsInTopLayer != builtBox.IsInTopLayer || patchedBox.IsFieldsetContent != builtBox.IsFieldsetContent || patchedBox.IsTextControlInnerEditor != builtBox.IsTextControlInnerEditor
            || patchedBox.IsFormControlContents != builtBox.IsFormControlContents || (patchedBox.Continuation is null) != (builtBox.Continuation is null)
            || (patchedBox.PreviousContinuation is null) != (builtBox.PreviousContinuation is null) || (patchedBox.FirstLineStyle is null) != (builtBox.FirstLineStyle is null)
            || (patchedBox.FirstLineStyle is not null && !StylesEquivalent(patchedBox.FirstLineStyle, builtBox.FirstLineStyle!)))
        {
            return $"{BoxTree.Describe(built)}: the flags of the box";
        }

        return null;

        // The styles of the elements are the styles of the style engine; the styles derived from them are kept with them (see
        // ComputedStyle.GetDerivedStyle), except the ones derived from the style of the root element, created by each build
        // (the layout replaces the style of an anchor-positioned box by the style of its position option, see AnchorPositioning)
        static bool StylesEquivalent(ComputedStyle patched, ComputedStyle built)
        {
            patched = patched.PositionBaseStyle ?? patched;
            built = built.PositionBaseStyle ?? built;
            return ReferenceEquals(patched, built) || (ReferenceEquals(patched.Element, built.Element) && patched.PseudoElement == built.PseudoElement && ReferenceEquals(patched.Parent, built.Parent) && patched.Parent is { IsRoot: true });
        }
    }

    private static string Describe(Node node) => node is Element element ? "<" + element.LocalName + (element.Id is { Length: > 0 } id ? "#" + id : "") + ">" : node.NodeName;

    /// <summary>The counter operations of an element or a pseudo-element (see <see cref="CounterOperationsEqual"/>).</summary>
    private readonly record struct CounterOperations(Element Element, string? PseudoElement, string Reset, string Increment, string Set, bool IsListItem, bool HasStyleContainment);
}
