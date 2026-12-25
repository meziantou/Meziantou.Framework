using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The layout result cache (as in Blink's LayoutNG): the fragment of the last layout of a box is kept with the box (see
/// <see cref="ContainerBox.LayoutResult"/>, and <see cref="ContainerBox.MeasureLayoutResult"/> for the layouts that measure its
/// intrinsic block size) with the constraint space it was laid out in, and returned again by the next layout
/// pass that lays the box out in the same constraint space, without laying out the box and its contents again. A change of the
/// box tree drops the results of the boxes that contain the changed boxes (see <see cref="Invalidate"/>): the boxes that did not
/// change are not laid out again, unless their constraint space changed (e.g. a percentage of the size of the containing block).
/// </summary>
/// <remarks>
/// <para>
/// The key of a result is its constraint space, and the size of the initial containing block (the orthogonal flows and the
/// fixed positioned boxes depend on it; the orthogonal flows also depend on the nearest scroll container, see <see cref="ScrollportFallbackSizes"/>). The results are valid while the generation of the layout engine does not change
/// (<see cref="LayoutEngine.LayoutCacheGeneration"/>): it changes when something that the cache does not track changes (an
/// image is loaded, the box tree is built again...). A box that participates in the block formatting context of its parent
/// (<see cref="ConstraintSpace.BlockFormattingContext"/>, a new state for each layout of the root of the context) is laid out
/// relative to the current position of the context: its result is valid when the context has the same
/// adjoining margins, no line clamping, text group alignment, column spanners nor margins separated by clearance, and either
/// the same floats at the same positions and the same position (the state is set to the one after the layout of the box, with
/// the floats it placed, see <see cref="BlockFormattingContextState.AbsoluteState"/>), or only floats that end above the first
/// position where the layout of the box reads the floats, as when it was laid out (its layout does not depend on its position
/// then: the changes of the state of the context made by its layout, with the floats it placed, see
/// <see cref="BlockFormattingContextState.Operation"/>, are made again when the result is used, see <see cref="ExclusionSpace.RecordRead"/>).
/// </para>
/// <para>
/// A result is not kept when the layout of the box had effects outside of its fragments that the next passes need (see
/// <see cref="LayoutContext.PreventLayoutCaching"/>: the sizes of the size containers, the subgrids and the grid lanes containers, the boxes of the
/// cues of a video, the boxes laid out by a layout API class, the anchor-positioned boxes (their position depends on the boxes laid out
/// before them), the multi-column and paged layouts), when its fragment has
/// absolutely positioned descendants whose containing block is an ancestor (they are laid out by it), and when the box is laid
/// out in a fragmentation context. These results, and the ones of the documents that do not use the results of the previous passes (a
/// printed document, a document with scroll markers...), are still used again in their own pass and in the layout of their own strip
/// (see <see cref="LayoutContext.ReusesLayoutsOfPass"/>). A fragment is returned again in the same pass only when the layouts that used it were discarded
/// (e.g. a grid item measured, then laid out in its grid area, see <see cref="CanReuseInPass"/>): a parent keeps the offsets
/// of its child fragments in them, and a fragment has one parent. The parents set the offsets of
/// the fragments they place, and some change the offsets of the children of the fragments (e.g. the alignment of the contents
/// of a table cell): the offsets of the children of a fragment are restored when it is used again. A fragment is not returned
/// again in a pass once a fragment of its subtree below its children was placed in another parent in that pass (e.g. the list
/// items of a flex item, returned again under a new list by the measure of the item), nor in the next passes when it may be placed
/// in the tree.
/// </para>
/// </remarks>
internal static class LayoutResultCache
{
    /// <summary>
    /// Returns the fragment of the last layout of a box when it was laid out in the same constraint space and nothing it depends
    /// on changed since then (the changes of the state of the block formatting context made by its layout are made again).
    /// </summary>
    public static bool TryGet(LayoutContext context, ContainerBox box, in ConstraintSpace space, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out BoxFragment? fragment)
    {
        fragment = null;
        var result = box.LayoutResult;
        var measureResult = box.MeasureLayoutResult;
        if ((result is null && measureResult is null) || !CanCache(context, box, space))
            return false;

        var (entry, otherEntry) = space.MeasuresIntrinsicBlockSize ? (measureResult, result) : (result, measureResult);
        return (entry is not null && TryUse(context, box, space, entry, isOtherKind: false, out fragment))
            || (otherEntry is not null && TryUse(context, box, space, otherEntry, isOtherKind: true, out fragment));
    }

    /// <summary>Returns the fragment of a result (see <see cref="TryGet"/>).</summary>
    /// <param name="context">The layout pass.</param>
    /// <param name="box">The box to lay out.</param>
    /// <param name="space">Its constraint space.</param>
    /// <param name="entry">The result.</param>
    /// <param name="isOtherKind">Whether the result is the one of a layout that measured the intrinsic block size of the box and <paramref name="space"/> does not measure it, or the contrary.</param>
    /// <param name="fragment">The fragment of the result.</param>
    private static bool TryUse(LayoutContext context, ContainerBox box, in ConstraintSpace space, LayoutResultCacheEntry entry, bool isOtherKind, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out BoxFragment? fragment)
    {
        fragment = null;
        if (entry.Strip != context.Strip || entry.InitialContainingBlockSize != context.InitialContainingBlockSize || entry.ViewportSize != context.ViewportSize)
            return false;

        // (a result that is not kept for the next passes is only valid in its own one)
        if (entry.Generation != (context.KeepsLayoutsForNextPasses ? context.Engine.LayoutCacheGeneration : -1) || (entry.Generation < 0 && entry.Pass != context.Pass))
            return false;

        var blockFormattingContext = space.BlockFormattingContext;
        if (entry.ParticipatesInBlockFormattingContext != blockFormattingContext is not null || !IsSameLayout(context, box, entry, space with { BlockFormattingContext = null }, isOtherKind))
            return false;

        // (the layout of the box does not depend on its position when it does not depend on the floats placed before it)
        var isInSameState = false;
        if (blockFormattingContext is not null)
        {
            isInSameState = blockFormattingContext.IsInState(entry.StartState);
            if (!isInSameState && !CanMove(entry, blockFormattingContext))
                return false;
        }

        if (entry.Pass == context.Pass && !CanReuseInPass(context, entry))
            return false;

        // A fragment whose subtree lost a fragment below its children in this pass is not returned: it would bring back a
        // fragment placed in another parent (its parent restores the parent and the offset of its children only). The same is true for
        // the previous passes when the fragment may be placed in the tree, and not only measured: the fragments of the measures are
        // discarded, except the ones of the table cells
        if (entry.Fragment.LostDescendantInPass(context.Pass) || ((!space.MeasuresIntrinsicBlockSize || box.Display.Internal == DisplayInternal.TableCell) && entry.Fragment.LostDescendant()))
            return false;

        // The fragment leaves its previous parent, which can take it back when it is used again; the ancestors of that parent
        // lose a fragment of their subtree (once a fragment is marked, its ancestors are too)
        if (entry.Fragment.Parent is BoxFragment previousParent)
        {
            previousParent.ChildTakenPass = context.Pass;
        }

        for (var ancestor = entry.Fragment.Parent?.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor is BoxFragment ancestorBox)
            {
                if (ancestorBox.DescendantTakenPass == context.Pass)
                    break;

                ancestorBox.DescendantTakenPass = context.Pass;
            }
        }

        entry.Pass = context.Pass;
        entry.Fragment.PrepareForReuse(entry.FragmentState);
        if (entry.IsRestyled)
        {
            // (the relative offset is a part of the layout of the box)
            entry.Fragment.UpdateTransformed();
            PositionedLayout.SetRelativeOffset(box, entry.Fragment, space);
            entry.FragmentState = entry.FragmentState with { RelativeOffset = entry.Fragment.RelativeOffset };
            entry.IsRestyled = false;
        }

        if (blockFormattingContext is not null)
        {
            // (the entry does not retain the floats of the previous passes)
            var start = blockFormattingContext.GetAbsoluteState();
            blockFormattingContext.Exclusions.RecordRead(start.BlockOffset + entry.FirstReadOffset);
            if (isInSameState)
            {
                blockFormattingContext.SetStateAfterBox(entry.StartState, entry.EndState, entry.Operations);
            }
            else
            {
                blockFormattingContext.Replay(entry.Operations!);
            }

            entry.StartState = start;
            entry.EndState = blockFormattingContext.GetAbsoluteState();
        }

        if (entry.StripRecords is { } stripRecords)
        {
            context.StripRecords!.Replay(context, stripRecords);
        }

        context.LayoutCacheHitCount++;
        fragment = entry.Fragment;
        return true;
    }

    /// <summary>
    /// Returns whether the result of a box that participates in the block formatting context of its parent can be used at the current
    /// position of the context, which is not the one of its layout: its layout did not read the floats that were placed before it,
    /// and it would not read the ones placed now. A few properties behave differently as soon as the context has a float, wherever it is
    /// (<c>text-fit</c>, <c>text-wrap: balance</c>, the lines after ruby annotations).
    /// </summary>
    private static bool CanMove(LayoutResultCacheEntry entry, BlockFormattingContextState blockFormattingContext)
    {
        var exclusions = blockFormattingContext.Exclusions;
        return entry.Operations is not null && entry.IsPositionIndependent && entry.StartState.CurrentMargin == blockFormattingContext.CurrentMargin
            && entry.StartState.LastExclusion is null == exclusions.IsEmpty
            && ExclusionSpace.IsBelowFloats(blockFormattingContext.BlockOffset + entry.FirstReadOffset, exclusions.FloatsEnd);
    }

    /// <summary>Returns whether a result is the one of the layout of a box in a constraint space (see <see cref="IsSameSpace"/> and <see cref="IsSameTextLayout"/>).</summary>
    private static bool IsSameLayout(LayoutContext context, ContainerBox box, LayoutResultCacheEntry entry, in ConstraintSpace space, bool isOtherKind)
    {
        if (!isOtherKind)
        {
            if (IsSameSpace(context, box, entry.Space, space))
                return true;

            if (entry.Space.AvailableInlineSize != space.AvailableInlineSize && HasSameInlineSize(box, entry, space)
                && IsSameSpace(context, box, entry.Space with { AvailableInlineSize = space.AvailableInlineSize }, space))
            {
                return true;
            }
        }

        return IsSameTextLayout(context, box, entry, space);
    }

    /// <summary>
    /// Returns whether an absolutely positioned box has the inline size of a result in the available inline size of another
    /// constraint space: its insets reduce the space that is available (https://drafts.csswg.org/css-position-3/#resolving-insets),
    /// which it only uses for its automatic size, the fit-content size.
    /// </summary>
    private static bool HasSameInlineSize(ContainerBox box, LayoutResultCacheEntry entry, in ConstraintSpace space)
    {
        var layout = box.Style.Layout;
        if (box.Kind != ContainerBoxKind.Normal || !layout.IsAbsolutelyPositioned || box.LayoutApi is not null || box.Display.Internal != DisplayInternal.None
            || box.Display.Inside is not (DisplayInside.Flow or DisplayInside.FlowRoot or DisplayInside.Flex or DisplayInside.Grid) || layout.Box.AspectRatio.HasRatio)
        {
            return false;
        }

        var writingDirection = WritingDirection.FromStyle(layout);
        if (writingDirection.IsOrthogonalTo(space.WritingDirection))
            return false;

        // (the other sizes may use the stretch-fit size, which is the available size)
        var boxModel = layout.Box;
        var isHorizontal = writingDirection.IsHorizontal;
        if (!IsLimit(boxModel.GetMinSize(isHorizontal)) || !IsLimit(boxModel.GetMaxSize(isHorizontal)))
            return false;

        var size = boxModel.GetSize(isHorizontal);
        if (!size.IsAuto)
            return size.IsLengthPercentage;

        // (the scrollbars that the box displays depend on the sizes that were tried)
        if (space.StretchInlineSize is not null || ScrollContainers.GetUsedOverflow(box) is not (OverflowKind.Visible or OverflowKind.Clip, OverflowKind.Visible or OverflowKind.Clip))
            return false;

        // The fit-content size, limited by the minimum and maximum sizes, is a non-decreasing function of the available size that is
        // either constant or the available size itself: when it is smaller (or larger) than the available size, it is the same in
        // every available size that is not smaller (or larger) than it
        const double Tolerance = 0.01;
        var margins = space.WritingDirection.ToLogical(entry.FragmentState.Margin).InlineSum();
        var inlineSize = writingDirection.ToLogical(entry.Fragment.Size).Inline;
        var previousAvailable = entry.Space.AvailableInlineSize - margins;
        var available = space.AvailableInlineSize - margins;
        return (inlineSize < previousAvailable - Tolerance && inlineSize <= available) || (inlineSize > previousAvailable + Tolerance && inlineSize >= available);

        static bool IsLimit(Size size) => size.IsAuto || size.IsNone || size.IsLengthPercentage;
    }

    /// <summary>
    /// Returns whether a result is the one of the layout in a constraint space of a box that establishes a formatting context and
    /// only contains text, when the spaces differ by the block size they give to the box and the box has the same block size in
    /// both (e.g. a flex item laid out to measure its block size, laid out in it, then stretched in a line of the same size): the
    /// line boxes do not depend on the block size of the box.
    /// </summary>
    private static bool IsSameTextLayout(LayoutContext context, ContainerBox box, LayoutResultCacheEntry entry, in ConstraintSpace space)
    {
        ref readonly var previous = ref entry.Space;
        if (entry.ParticipatesInBlockFormattingContext || !box.ChildrenAreInline || space.StretchBlockSize is not null || space.WritingDirection != previous.WritingDirection)
            return false;

        // (the block size imposed by the parent is the one of the box, else it has the block size of its contents when its block
        // sizes are auto)
        var layout = box.Style.Layout;
        var writingDirection = entry.Fragment.WritingDirection;
        var blockSize = writingDirection.ToLogical(entry.Fragment.Size).Block;
        if (blockSize != (space.FixedBlockSize ?? entry.Fragment.IntrinsicBlockSize) || writingDirection.IsOrthogonalTo(space.WritingDirection))
            return false;

        if (previous with
            {
                AvailableBlockSize = space.AvailableBlockSize,
                PercentageBlockSize = space.PercentageBlockSize,
                OrthogonalFallbackInlineSize = space.OrthogonalFallbackInlineSize,
                FixedBlockSize = space.FixedBlockSize,
                IsFixedBlockSizeIndefinite = space.IsFixedBlockSizeIndefinite,
                MeasuresIntrinsicBlockSize = space.MeasuresIntrinsicBlockSize,
                MeasuresContentsWithoutAspectRatio = space.MeasuresContentsWithoutAspectRatio,
                MeasuresContribution = space.MeasuresContribution,
            } != space)
        {
            return false;
        }

        if (space.FixedBlockSize is null)
        {
            var blockIsHorizontal = !writingDirection.IsHorizontal;
            if (!layout.Box.GetSize(blockIsHorizontal).IsAuto || !layout.Box.GetMinSize(blockIsHorizontal).IsAuto || !layout.Box.GetMaxSize(blockIsHorizontal).IsNone)
                return false;
        }

        // (the block size of a scroll container gives its scrollbars, the one of a line-clamp container its clamp point)
        return !DependsOnContainingBlockBlockSize(context, box, space)
            && FormattingContext.GetKind(box) == FormattingContextKind.Inline
            && !layout.Box.AspectRatio.HasRatio
            && ScrollContainers.GetUsedOverflow(box) is (OverflowKind.Visible or OverflowKind.Clip, OverflowKind.Visible or OverflowKind.Clip)
            && layout.ContainerType == ContainerType.Normal
            && layout.TextGroupAlign == TextGroupAlign.None
            && !layout.IsMultiColumnContainer
            && !LineClamp.IsLineClampContainer(box)
            && !IntrinsicSizing.HasSizeContainment(box, inlineAxis: false)
            && HasOnlyText(box);
    }

    /// <summary>
    /// Returns whether a block container only contains text runs and inline boxes in normal flow that are not positioned: no atomic
    /// inline, no float, no positioned box, whose layouts may depend on the block size of the container.
    /// </summary>
    private static bool HasOnlyText(ContainerBox box)
    {
        return box.HasOnlyText ??= ContainsOnlyText(box);

        static bool ContainsOnlyText(ContainerBox root)
        {
            var container = root;
            while (container is not null)
            {
                foreach (var child in container.Children)
                {
                    if (child is TextRun)
                        continue;

                    if (child is not ContainerBox { IsInlineBox: true, IsOutsideMarker: false, InitialLetter: null, LayoutApi: null } inline || inline.Display.Internal != DisplayInternal.None || inline.Display.Inside != DisplayInside.Flow
                        || inline.IsOutOfFlow || inline.Style.Layout.Position != PositionKind.Static)
                    {
                        return false;
                    }
                }

                container = ContainerBox.GetNextContainerInTreeOrder(container, root);
            }

            return true;
        }
    }

    /// <summary>
    /// Returns whether the layouts of a box in two constraint spaces are the same: the spaces are equal, or they only differ by the
    /// block size of the containing block, which the layout of the box does not use (e.g. the contents of a grid item laid out to
    /// measure it, then stretched in its grid area, which makes its block size definite).
    /// </summary>
    internal static bool IsSameSpace(LayoutContext context, ContainerBox box, in ConstraintSpace previous, in ConstraintSpace space)
    {
        if (previous == space)
            return true;

        // (in quirks mode, the basis of the percentage heights is only used by a percentage height, or passed to the children of a box
        // whose height is auto)
        var usesQuirksBasis = box.Style.Layout.Box.Height is not { IsLengthPercentage: true, Value.HasPercentage: false };
        return (previous.AvailableBlockSize != space.AvailableBlockSize || previous.PercentageBlockSize != space.PercentageBlockSize || previous.OrthogonalFallbackInlineSize != space.OrthogonalFallbackInlineSize
                || (!usesQuirksBasis && previous.QuirksPercentageBlockSize != space.QuirksPercentageBlockSize))
            && !DependsOnContainingBlockBlockSize(context, box, space)
            && previous with
            {
                AvailableBlockSize = space.AvailableBlockSize,
                PercentageBlockSize = space.PercentageBlockSize,
                OrthogonalFallbackInlineSize = space.OrthogonalFallbackInlineSize,
                QuirksPercentageBlockSize = usesQuirksBasis ? previous.QuirksPercentageBlockSize : space.QuirksPercentageBlockSize,
            } == space;
    }

    /// <summary>
    /// Returns whether the layout of a box may depend on the block size of its containing block (<see cref="ConstraintSpace.AvailableBlockSize"/>,
    /// <see cref="ConstraintSpace.PercentageBlockSize"/>, <see cref="ConstraintSpace.OrthogonalFallbackInlineSize"/>): the box
    /// uses it when it is an orthogonal flow, when one of its block sizes is not <c>auto</c>, <c>none</c> or a length (a
    /// percentage, <c>stretch</c>, an intrinsic size limited by them...), or when it is relatively positioned with percentages. It
    /// passes it to its contents when it is an anonymous box, unless it only contains text; the contents of the other boxes only depend on the block size of
    /// the box. The boxes whose layout is not the shared sizing of <see cref="FormattingContext.Layout"/>, except the tables (the replaced
    /// boxes, MathML...) are supposed to depend on it, and the body element fills its containing block in quirks mode (the basis of the
    /// percentage heights of the other boxes is in <see cref="ConstraintSpace.QuirksPercentageBlockSize"/>).
    /// </summary>
    private static bool DependsOnContainingBlockBlockSize(LayoutContext context, ContainerBox box, in ConstraintSpace space)
    {
        // (a table only uses it for its own sizes: the block size of its cells is the one of its rows)
        var isTable = box.Kind == ContainerBoxKind.TableWrapper;
        if ((context.IsQuirksMode && (box.Style.IsRoot || box.Element?.IsHtml(TagId.Body) == true)) || !(isTable || box.Kind == ContainerBoxKind.Normal || (box.Kind == ContainerBoxKind.Anonymous && box.ChildrenAreInline && HasOnlyText(box))) || box.LayoutApi is not null || box.SplitInlineParent is not null || box.Display.Internal != DisplayInternal.None
            || (!isTable && box.Display.Inside is not (DisplayInside.Flow or DisplayInside.FlowRoot or DisplayInside.Flex or DisplayInside.Grid or DisplayInside.WebkitBox)))
        {
            return true;
        }

        var layout = box.Style.Layout;
        var writingDirection = WritingDirection.FromStyle(layout);
        if (writingDirection.IsOrthogonalTo(space.WritingDirection))
            return true;

        var blockIsHorizontal = !writingDirection.IsHorizontal;
        var boxModel = layout.Box;
        if (!IsIndependent(boxModel.GetSize(blockIsHorizontal)) || !IsIndependent(boxModel.GetMinSize(blockIsHorizontal)) || !IsIndependent(boxModel.GetMaxSize(blockIsHorizontal)))
            return true;

        if (layout.Position != PositionKind.Relative)
            return false;

        var inset = layout.Insets.Inset;
        return HasPercentage(inset.Top) || HasPercentage(inset.Right) || HasPercentage(inset.Bottom) || HasPercentage(inset.Left);

        static bool IsIndependent(Size size) => size.IsAuto || size.IsNone || size is { IsLengthPercentage: true, Value.HasPercentage: false };
    }

    /// <summary>Returns the state of the block formatting context before the layout of a box, to keep its result (see <see cref="Store"/>).</summary>
    public static StoreState BeginLayout(LayoutContext context, ContainerBox box, in ConstraintSpace space)
    {
        if (!CanCache(context, box, space))
            return default;

        var blockFormattingContext = space.BlockFormattingContext;
        return new StoreState(
            IsCacheable: true,
            PreventionCount: context.LayoutCachingPreventionCount,
            OperationStart: blockFormattingContext?.StartRecording() ?? 0,
            InvalidRecordings: blockFormattingContext?.InvalidRecordingCount ?? 0,
            StartState: blockFormattingContext?.GetAbsoluteState() ?? default,
            FloatsEnd: blockFormattingContext?.Exclusions.FloatsEnd ?? double.NegativeInfinity,
            OuterFirstReadOffset: blockFormattingContext?.Exclusions.BeginReads() ?? double.PositiveInfinity,
            StripRecordStart: context.StripRecords?.Count ?? 0);
    }

    /// <summary>Keeps the result of the layout of a box (see <see cref="BeginLayout"/>) when it can be used again.</summary>
    public static void Store(LayoutContext context, ContainerBox box, in ConstraintSpace space, BoxFragment fragment, in StoreState state)
    {
        // (a layout that uses no result, e.g. the verification of the incremental layout, keeps the ones of the previous passes)
        if (!context.UsesLayoutCache && !context.ReusesLayoutsOfPass)
            return;

        var blockFormattingContext = space.BlockFormattingContext;
        var firstReadOffset = state.IsCacheable && blockFormattingContext is not null ? blockFormattingContext.Exclusions.EndReads(state.OuterFirstReadOffset) : double.PositiveInfinity;
        if (!state.IsCacheable || state.PreventionCount != context.LayoutCachingPreventionCount || fragment.PendingOutOfFlow is not null || fragment.HasPendingOutOfFlowDescendants
            || (blockFormattingContext is not null && (blockFormattingContext.SeparationCount != 0 || blockFormattingContext.WrapExclusions is not null || blockFormattingContext.Exclusions.Last is { IsComparable: false })))
        {
            if (space.MeasuresIntrinsicBlockSize)
            {
                box.MeasureLayoutResult = null;
            }
            else
            {
                box.LayoutResult = null;
            }

            return;
        }

        var entry = space.MeasuresIntrinsicBlockSize ? box.MeasureLayoutResult ??= new LayoutResultCacheEntry() : box.LayoutResult ??= new LayoutResultCacheEntry();
        entry.Space = space with { BlockFormattingContext = null };
        entry.ParticipatesInBlockFormattingContext = blockFormattingContext is not null;
        entry.StartState = state.StartState;
        entry.EndState = default;
        entry.Operations = null;
        entry.FirstReadOffset = double.PositiveInfinity;
        entry.IsPositionIndependent = false;
        if (blockFormattingContext is not null)
        {
            entry.EndState = blockFormattingContext.GetAbsoluteState();
            entry.FirstReadOffset = firstReadOffset - state.StartState.BlockOffset;
            entry.IsPositionIndependent = ExclusionSpace.IsBelowFloats(firstReadOffset, state.FloatsEnd);
            if (blockFormattingContext.InvalidRecordingCount == state.InvalidRecordings)
            {
                entry.Operations = blockFormattingContext.EndRecording(state.OperationStart);
            }
        }

        entry.IsRestyled = false;
        entry.Fragment = fragment;
        entry.FragmentState = fragment.SaveStateForReuse();
        entry.Generation = context.KeepsLayoutsForNextPasses ? context.Engine.LayoutCacheGeneration : -1;
        entry.Strip = context.Strip;
        entry.StripRecords = context.StripRecords?.Group(state.StripRecordStart);
        entry.Pass = context.Pass;
        entry.InitialContainingBlockSize = context.InitialContainingBlockSize;
        entry.ViewportSize = context.ViewportSize;
    }

    /// <summary>
    /// Drops the results of a box and of its ancestors, and their intrinsic sizes: the box changed (e.g. its children were
    /// built again), the boxes that contain it must be laid out again.
    /// </summary>
    /// <param name="box">The box.</param>
    /// <param name="root">The last ancestor whose results are dropped, or null for all of them.</param>
    public static void Invalidate(LayoutBox? box, ContainerBox? root = null)
    {
        for (var current = box; current is not null; current = current.Parent)
        {
            if (current is ContainerBox container)
            {
                Drop(container);
            }

            if (ReferenceEquals(current, root))
                break;
        }
    }

    /// <summary>
    /// Replaces the style of an anchor-positioned box by the one of a position option, or by its computed style, and drops its own
    /// results and its intrinsic sizes: they are the ones of its previous style. The ones of its ancestors do not depend on it (the
    /// box is out of flow), and its contents only depend on the constraint space it gives them, except the orthogonal flows that use its
    /// size when it is a scroll container (see <see cref="ScrollportFallbackSizes"/>).
    /// </summary>
    public static void SetPositionedBoxStyle(LayoutContext context, ContainerBox box, Cascade.ComputedStyle style)
    {
        if (ReferenceEquals(box.Style, style))
            return;

        SetPositionedBoxStyle(box, style);
        context.Engine.BoxTree?.ScrollportFallbackSizes.Invalidate(box);
    }

    /// <summary>
    /// Replaces the style of an anchor-positioned box before it is known whether its position is computed again: the layout sets the style that
    /// it uses with <see cref="SetPositionedBoxStyle(LayoutContext, ContainerBox, Cascade.ComputedStyle)"/>.
    /// </summary>
    public static void SetPositionedBoxStyle(ContainerBox box, Cascade.ComputedStyle style)
    {
        if (ReferenceEquals(box.Style, style))
            return;

        box.Style = style;
        Drop(box);
    }

    /// <summary>
    /// Replaces the style of a box by a new one that only differs by the properties that place the box (see
    /// <see cref="Cascade.CssPropertyDependencies.OnlyPlacesElement"/>). Its results are kept, unless it is not the containing block of
    /// its positioned descendants anymore; the ones of the boxes that contain it are dropped: they place it again.
    /// </summary>
    public static void SetPlacedBoxStyle(ContainerBox box, Cascade.ComputedStyle style)
    {
        var wasContainingBlock = UsedContainment.EstablishesFixedPositionContainingBlock(box);
        box.Style = style;

        // (a result is not kept when positioned descendants are laid out by an ancestor: the box can become their containing block)
        var losesDescendants = wasContainingBlock && !UsedContainment.EstablishesFixedPositionContainingBlock(box);
        if (!KeepsLayout(box.LayoutResult) || !KeepsLayout(box.MeasureLayoutResult))
        {
            Drop(box);
        }

        Invalidate(box.Parent);

        bool KeepsLayout(LayoutResultCacheEntry? entry)
        {
            if (entry is null)
                return true;

            entry.IsRestyled = true;
            return !losesDescendants || entry.Fragment.ChildrenSpan.Length == entry.Fragment.InFlowChildCount;
        }
    }

    /// <summary>
    /// Replaces the style of an inline box by a new one that only differs by the properties that place the box (see
    /// <see cref="SetPlacedBoxStyle"/>). The relative offset of an inline box does not change the line boxes: the results of its block
    /// container are kept, and the fragments of the inline box are moved in their lines. They are dropped when they depend on the
    /// position of the inline box in another way (see <see cref="TryMoveInlineBox"/>).
    /// </summary>
    public static void SetPlacedInlineBoxStyle(ContainerBox box, Cascade.ComputedStyle style)
    {
        box.Style = style;
        var block = box.Parent!;
        while (block is { IsInlineBox: true, Parent: { } parent })
        {
            block = parent;
        }

        if ((block.LayoutResult is not null || block.MeasureLayoutResult is not null)
            && !(CanMoveInlineBox(block, box) && TryMoveInlineBox(block.LayoutResult, box) && TryMoveInlineBox(block.MeasureLayoutResult, box)))
        {
            Drop(block);
        }

        Invalidate(block.Parent);
    }

    /// <summary>
    /// Returns whether the layout of a block container does not depend on the insets of an inline box in it, beyond the position of the
    /// fragments of the inline box: a scroll container may display scrollbars for its overflow, the styles of the first formatted line are
    /// derived from the ones of the inline boxes, and the basis of the percentages is not kept with the results.
    /// </summary>
    private static bool CanMoveInlineBox(ContainerBox block, ContainerBox box)
    {
        var inset = box.Style.Layout.Insets.Inset;
        return block.ChildrenAreInline
            && FormattingContext.GetKind(block) == FormattingContextKind.Inline
            && box.Style.Layout.Position is PositionKind.Static or PositionKind.Relative
            && !HasPercentage(inset.Top) && !HasPercentage(inset.Right) && !HasPercentage(inset.Bottom) && !HasPercentage(inset.Left)
            && ScrollContainers.GetUsedOverflow(block) is (OverflowKind.Visible or OverflowKind.Clip or OverflowKind.Hidden, OverflowKind.Visible or OverflowKind.Clip or OverflowKind.Hidden)
            && InlineLayoutAlgorithm.GetFirstLineStyles(block) is null;
    }

    /// <summary>
    /// Moves the fragments of an inline box in the lines of a result of its block container. Returns false when the result must be
    /// dropped: it has floats, initial letters or absolutely positioned boxes of the inline box, whose fragments are children of the
    /// fragment of the block container and whose positions depend on the inline box, or a line with a block ellipsis.
    /// </summary>
    private static bool TryMoveInlineBox(LayoutResultCacheEntry? entry, ContainerBox box)
    {
        if (entry is null)
            return true;

        foreach (var child in entry.Fragment.ChildrenSpan)
        {
            if (child is LineBoxFragment line ? line.BlockEllipsis is not null : child.Box is not { } childBox || IsInclusiveAncestor(box, childBox))
                return false;
        }

        // The inline boxes that contain the inline box: their fragments contain its fragments
        HashSet<ContainerBox>? ancestors = null;
        for (var ancestor = box.Parent; ancestor is { IsInlineBox: true }; ancestor = ancestor.Parent)
        {
            (ancestors ??= new(ReferenceEqualityComparer.Instance)).Add(ancestor);
        }

        // (an inline box is positioned in the content box of the block container; the sizes are only used by the percentages)
        var space = entry.Space with { WritingDirection = entry.Fragment.WritingDirection };
        var pending = ancestors is null ? null : new Stack<Fragment>();
        foreach (var line in entry.Fragment.ChildrenSpan)
        {
            if (line is not LineBoxFragment)
                continue;

            var parent = line;
            do
            {
                foreach (var child in parent.ChildrenSpan)
                {
                    if (child is not BoxFragment inline)
                        continue;

                    if (ReferenceEquals(inline.Box, box))
                    {
                        inline.MoveInlineBox(space);
                    }
                    else if (ancestors is not null && ancestors.Contains(inline.Box))
                    {
                        inline.InvalidateOverflow();
                        pending!.Push(inline);
                    }
                }
            }
            while (pending is not null && pending.TryPop(out parent));
        }

        entry.Fragment.InvalidateOverflow();
        return true;
    }

    private static bool IsInclusiveAncestor(ContainerBox ancestor, LayoutBox box)
    {
        for (var current = box; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    private static bool HasPercentage(LengthPercentageAuto value) => !value.IsAuto && value.Value.HasPercentage;

    private static void Drop(ContainerBox box)
    {
        box.LayoutResult = null;
        box.MeasureLayoutResult = null;
        box.IntrinsicSizesCache = null;
        box.IntrinsicBlockSizeCache = null;
        box.ContributionCache = null;
        box.HasOnlyText = null;
    }

    /// <summary>
    /// Returns a description of the first difference between the fragment tree of an incremental layout and the one of a layout
    /// without the results of the previous passes, or null when they are the same: the kinds, the boxes, the offsets and the
    /// sizes of the fragments, the edges, the baselines, the scrollbars and the grid tracks of the box fragments, the texts of the text fragments
    /// (see <see cref="LayoutEngine.VerifyIncrementalLayout"/>).
    /// </summary>
    /// <param name="incremental">The fragment of the incremental layout.</param>
    /// <param name="full">The fragment of the layout without the results of the previous passes.</param>
    /// <param name="rebuiltBoxes">Whether the layout of <paramref name="full"/> built boxes again: the boxes of the fragments are compared by what they are generated for, not by reference.</param>
    internal static string? DescribeDifference(Fragment incremental, Fragment full, bool rebuiltBoxes = false)
    {
        // (in tree order, without recursion: the fragment tree can be deep)
        var stack = new Stack<(Fragment? Parent, Fragment Incremental, Fragment Full)>();
        stack.Push((null, incremental, full));
        while (stack.TryPop(out var item))
        {
            if (item.Parent is not null && !ReferenceEquals(item.Incremental.Parent, item.Parent))
                return $"{Describe(item.Full)}: the parent of the fragment is not its parent in the tree";

            if (DescribeFragmentDifference(item.Incremental, item.Full, rebuiltBoxes) is { } difference)
                return difference;

            var children = item.Incremental.ChildrenSpan;
            var fullChildren = item.Full.ChildrenSpan;
            if (children.Length != fullChildren.Length)
                return $"{Describe(item.Full)}: {children.Length} children instead of {fullChildren.Length}";

            for (var i = children.Length - 1; i >= 0; i--)
            {
                stack.Push((item.Incremental, children[i], fullChildren[i]));
            }
        }

        return null;
    }

    /// <summary>Returns a description of the first difference between two fragments, without their descendants (see <see cref="DescribeDifference"/>).</summary>
    private static string? DescribeFragmentDifference(Fragment incremental, Fragment full, bool rebuiltBoxes)
    {
        const double Tolerance = 1e-6;
        if (incremental.GetType() != full.GetType() || !(ReferenceEquals(incremental.Box, full.Box) || (rebuiltBoxes && IsSameBox(incremental.Box, full.Box))))
            return $"{Describe(full)}: the fragment is {Describe(incremental)}";

        // (the sticky offsets of the previous pass stay in the offsets of the fragments that were not placed again by the pass:
        // they are applied after the pass, see StickyPosition)
        var offset = incremental is BoxFragment { StickyOffset: var stickyOffset } ? incremental.Offset - stickyOffset : incremental.Offset;
        if (!Equal(offset.X, full.Offset.X) || !Equal(offset.Y, full.Offset.Y) || !Equal(incremental.Size.Width, full.Size.Width) || !Equal(incremental.Size.Height, full.Size.Height))
            return $"{Describe(full)}: the rectangle is {incremental.Rect} instead of {full.Rect}";

        if (incremental.IsHiddenForPaint != full.IsHiddenForPaint)
            return $"{Describe(full)}: the fragment is hidden: {incremental.IsHiddenForPaint}";

        switch (incremental)
        {
            case BoxFragment box when full is BoxFragment fullBox:
                if (box.Margin != fullBox.Margin || box.Border != fullBox.Border || box.Padding != fullBox.Padding)
                    return $"{Describe(full)}: the margins, borders or paddings are {box.Margin}, {box.Border}, {box.Padding} instead of {fullBox.Margin}, {fullBox.Border}, {fullBox.Padding}";

                if (box.FirstBaseline != fullBox.FirstBaseline || box.LastBaseline != fullBox.LastBaseline)
                    return $"{Describe(full)}: the baselines are {box.FirstBaseline}, {box.LastBaseline} instead of {fullBox.FirstBaseline}, {fullBox.LastBaseline}";

                if (box.ScrollbarsDisplayed != fullBox.ScrollbarsDisplayed || box.RelativeOffset != fullBox.RelativeOffset)
                    return $"{Describe(full)}: the scrollbars or the relative offset";

                // (the insets of the sticky boxes are resolved after the pass too)
                if (box.ResolvedInsets != fullBox.ResolvedInsets && box.Box.Style.Layout.Position != PositionKind.Sticky)
                    return $"{Describe(full)}: the insets are {box.ResolvedInsets} instead of {fullBox.ResolvedInsets}";

                if (!HaveSameClearance(box.ClearanceExtents, fullBox.ClearanceExtents))
                    return $"{Describe(full)}: the areas skipped by the clearance of the children are [{DescribeClearance(box)}] instead of [{DescribeClearance(fullBox)}]";

                if (GridContainerState.GetTrackSizes(box) is { } tracks && GridContainerState.GetTrackSizes(fullBox) is { } fullTracks
                    && (tracks.Columns.Serialize(1) != fullTracks.Columns.Serialize(1) || tracks.Rows.Serialize(1) != fullTracks.Rows.Serialize(1)))
                {
                    return $"{Describe(full)}: the tracks of the grid are {tracks.Columns.Serialize(1)} / {tracks.Rows.Serialize(1)} instead of {fullTracks.Columns.Serialize(1)} / {fullTracks.Rows.Serialize(1)}";
                }

                break;
            case TextFragment text when full is TextFragment fullText:
                if (text.Start != fullText.Start || text.End != fullText.End || text.GlyphCount != fullText.GlyphCount || !Equal(text.Baseline, fullText.Baseline))
                    return $"{Describe(full)}: the text is [{text.Start}, {text.End}) instead of [{fullText.Start}, {fullText.End})";

                break;
        }

        return null;

        static bool IsSameBox(LayoutBox? box, LayoutBox? other)
            => (box, other) switch
            {
                (ContainerBox container, ContainerBox otherContainer) => container.Kind == otherContainer.Kind && ReferenceEquals(container.Element, otherContainer.Element) && container.PseudoElement == otherContainer.PseudoElement,
                (TextRun run, TextRun otherRun) => run.Kind == otherRun.Kind && ReferenceEquals(run.Node, otherRun.Node) && run.PseudoElement == otherRun.PseudoElement && run.Start == otherRun.Start && run.Data == otherRun.Data,
                _ => false,
            };

        // (the children are added in tree order)
        static bool HaveSameClearance(Dictionary<ContainerBox, double>? extents, Dictionary<ContainerBox, double>? others)
            => (extents?.Count ?? 0) == (others?.Count ?? 0) && (extents is null || others is null || extents.Values.Zip(others.Values).All(static pair => Equal(pair.First, pair.Second)));

        static string DescribeClearance(BoxFragment box) => box.ClearanceExtents is { } extents ? string.Join(", ", extents.Values) : "";

        static bool Equal(double x, double y) => Math.Abs(x - y) <= Tolerance || (double.IsNaN(x) && double.IsNaN(y)) || x == y;
    }

    private static string Describe(Fragment fragment)
    {
        var box = fragment.Box is { } layoutBox ? BoxTree.Describe(layoutBox) : "line box";
        var path = new System.Text.StringBuilder(box);
        for (var parent = fragment.Parent; parent is not null && path.Length < 400; parent = parent.Parent)
        {
            if (parent.Box is ContainerBox { Element: { } element })
            {
                path.Append(" in <").Append(element.LocalName).Append(element.Id is { Length: > 0 } id ? "#" + id : "").Append('>');
            }
        }

        return path.ToString();
    }

    /// <summary>
    /// Returns whether the fragment of a result that was already returned in this pass can be returned again (e.g. the contents of
    /// a grid item measured with an indefinite block size, then laid out in its grid area). A fragment has one parent and one
    /// offset, and the layout that uses it sets them (and its used margins...): it is returned again only when the layouts that
    /// use it are discarded.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The layout result cache keeps a single fragment per box: the fragment returned again is the one the previous user placed.
    /// When that user is discarded (a measure whose fragment is dropped once its size is read, or a layout of a grid or flex
    /// item replaced by a new layout of the item, see <see cref="LayoutContext.DiscardLayoutUse"/>), nothing reads or places the
    /// fragment again: the new user makes it its child, and restores the state of its layout (see <see cref="BoxFragment.PrepareForReuse"/>),
    /// as for the result of a previous pass. When the previous user is kept, or is still laying out (it may read the fragment
    /// again), the box is laid out again: a discarded user laid out after it would change the parent and the offset of a fragment
    /// of the fragment tree of the pass. The fragments of the ancestors of the fragment returned in this pass since then are
    /// checked too (see <see cref="LayoutContext.IsOnlyUsedByDiscardedLayouts"/>): an ancestor returned again by the cache made
    /// the fragment its child again.
    /// </para>
    /// <para>
    /// The layout can build boxes again during the pass (see <see cref="BoxTree.ContentsVersion"/>): the contents of a size
    /// container styled with its size, and the boxes it changes outside of it (the top layer, the <c>::first-letter</c> boxes
    /// of its ancestors). A container laid out in several sizes in the pass (e.g. measured, then laid out in its grid area)
    /// builds its contents again for each size its queries distinguish, which detaches the boxes the previous layouts laid out.
    /// No fragment is returned again in such a pass (as before the cache returned fragments again in a pass): a fragment would
    /// be valid only while the boxes it was laid out from are in the tree, and the layout of the document without the cache
    /// (the verification of the incremental layout, see <see cref="DescribeDifference"/>) builds the contents again too, so its
    /// fragments are of other boxes. These passes are rare (the styles of the contents depend on the size of the container
    /// only when it changes), and the next passes use the results as usual.
    /// </para>
    /// </remarks>
    private static bool CanReuseInPass(LayoutContext context, LayoutResultCacheEntry entry)
        => context.Engine.BoxTree?.ContentsVersion == context.BoxTreeContentsVersion && context.IsOnlyUsedByDiscardedLayouts(entry.Fragment);

    /// <summary>Whether the result of the layout of a box in a constraint space can be kept or used.</summary>
    private static bool CanCache(LayoutContext context, ContainerBox box, in ConstraintSpace space)
    {
        if (context.MeasuresTextGroup || context.ColumnSpannerSizes is not null || box.LayoutApi is not null || space.OutsideMarker is not null || space.TrimsBlockStartMargin || space.TrimsBlockEndMargin)
            return false;

        // (a result that is only valid in its own pass is used again once the layout that contains it is discarded; the floats of the
        // block formatting context of the parent of the box may be in a fragmentation context, with other inputs)
        if (!context.KeepsLayoutsForNextPasses)
            return context.ReusesLayoutsOfPass && context.CurrentLayoutUse > 0 && space.BlockFormattingContext is null;

        return space.BlockFormattingContext is not { } blockFormattingContext
            || (blockFormattingContext.Exclusions.Last is null or { IsComparable: true } && blockFormattingContext.WrapExclusions is null && blockFormattingContext.SeparationCount == 0 && blockFormattingContext.LineClamp is null
                && blockFormattingContext.MultiColumnFlow is null && blockFormattingContext.TextGroupAlignment is null);
    }

    /// <summary>The state of the layout cache when the layout of a box starts (see <see cref="BeginLayout"/>).</summary>
    internal readonly record struct StoreState(bool IsCacheable, int PreventionCount, int OperationStart, int InvalidRecordings, BlockFormattingContextState.AbsoluteState StartState, double FloatsEnd, double OuterFirstReadOffset, int StripRecordStart);
}

/// <summary>The result of the last layout of a box (see <see cref="LayoutResultCache"/>).</summary>
internal sealed class LayoutResultCacheEntry
{
    /// <summary>The constraint space of the layout, without its block formatting context.</summary>
    public ConstraintSpace Space;

    /// <summary>Whether the box was laid out in the block formatting context of its parent.</summary>
    public bool ParticipatesInBlockFormattingContext;

    /// <summary>The state of the block formatting context before the last layout that returned the fragment.</summary>
    public BlockFormattingContextState.AbsoluteState StartState;

    /// <summary>The state of the block formatting context after the last layout that returned the fragment.</summary>
    public BlockFormattingContextState.AbsoluteState EndState;

    /// <summary>
    /// The changes of the state of the block formatting context made by the layout of the box, relative to its position, or null when
    /// they are not known: the result is only valid at the same position after the same floats.
    /// </summary>
    public BlockFormattingContextState.Operation[]? Operations;

    /// <summary>
    /// The highest position where the layout of the box read the floats (see <see cref="ExclusionSpace.RecordRead"/>), from the position of
    /// the context before the layout, or +∞.
    /// </summary>
    public double FirstReadOffset;

    /// <summary>Whether the layout of the box did not depend on the floats placed before it: it only read the floats below them.</summary>
    public bool IsPositionIndependent;

    public BoxFragment Fragment = null!;

    /// <summary>Whether the style of the box was replaced since the fragment was returned last (see <see cref="LayoutResultCache.SetPlacedBoxStyle"/>).</summary>
    public bool IsRestyled;

    /// <summary>The state of the fragment when it was laid out, restored when it is used again (its parents change it when they place it).</summary>
    public BoxFragment.ReuseState FragmentState;

    /// <summary>
    /// The generation of the layout engine when the box was laid out (see <see cref="LayoutEngine.LayoutCacheGeneration"/>), or -1 when
    /// the result is only valid in its own pass (see <see cref="LayoutContext.KeepsLayoutsForNextPasses"/>).
    /// </summary>
    public int Generation;

    /// <summary>The layout of a strip the result belongs to (see <see cref="LayoutContext.Strip"/>).</summary>
    public int Strip;

    /// <summary>What the layout recorded for the fragmentation of the strip, recorded again when the fragment is used again.</summary>
    public StripRecords.Record[]? StripRecords;

    /// <summary>The last layout pass that returned the fragment.</summary>
    public int Pass;

    public PhysicalSize InitialContainingBlockSize;

    public PhysicalSize ViewportSize;
}
