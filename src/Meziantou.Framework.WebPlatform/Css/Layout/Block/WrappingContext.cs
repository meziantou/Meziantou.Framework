using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// An exclusion area (https://drafts.csswg.org/css-exclusions/#exclusion-area): the margin box of an exclusion box
/// <paramref name="Box"/> (an absolutely positioned box whose <c>wrap-flow</c> is not <c>auto</c>) in the wrapping context of its
/// containing block <paramref name="Owner"/>, and the sides of the area the inline content flows on.
/// </summary>
/// <param name="MarginBox">
/// The margin box, in line-relative coordinates: the ones of the content box of the box that stores the area (see
/// <see cref="ContainerBox.WrapExclusions"/>), or the ones of a block formatting context (see
/// <see cref="BlockFormattingContextState.WrapExclusions"/>).
/// </param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct WrapExclusion(ContainerBox Box, ContainerBox Owner, WrapFlow Flow, LogicalRect MarginBox);

/// <summary>
/// The wrapping contexts of CSS Exclusions (https://drafts.csswg.org/css-exclusions/#wrapping-context): the inline content of the
/// descendants of the containing block of an exclusion box flows around its exclusion area, as it flows around the floats.
/// </summary>
/// <remarks>
/// <para>
/// "Exclusion boxes are laid out first" (https://drafts.csswg.org/css-exclusions/#exclusions-processing-model): an exclusion box
/// is absolutely positioned, so its position depends on the size of its containing block, which depends on the content that
/// wraps around it. The containing block is laid out once, then its absolutely positioned boxes (see
/// <see cref="PositionedLayout.LayoutOutOfFlowDescendants"/>), whose exclusion areas are stored in the containing block (see
/// <see cref="Update"/>); when they changed, the containing block is laid out again with them (see
/// <see cref="LayoutContext.LayoutBox"/>). The next layouts of the box start with the areas of its previous layout.
/// </para>
/// <para>
/// The areas are given to the block formatting context of the content of the containing block when it is laid out (see
/// <see cref="AddToContext"/>), in its coordinates; the line boxes of the block containers of that context that are in the
/// wrapping context (see <see cref="GetApplicable"/>) are shortened by them as by the floats, and may be split into several
/// segments around an area that the content flows on both sides of (see <see cref="GetSegment"/>). The content of the
/// descendants that establish an independent formatting context does not wrap around the areas of their ancestors.
/// </para>
/// </remarks>
internal static class WrappingContext
{
    /// <summary>The largest number of times a containing block is laid out again because its exclusion areas changed.</summary>
    public const int MaxRelayouts = 2;

    /// <summary>
    /// The number of layouts of the containing blocks laid out again because their exclusion areas changed, during the layout of
    /// a containing block laid out again for the same reason, in a layout pass (see <see cref="LayoutContext.TakeAllowedWrapRelayout"/>).
    /// </summary>
    public const int MaxNestedRelayouts = 10_000;

    /// <summary>
    /// Stores the exclusion areas of the absolutely positioned boxes laid out in their containing block <paramref name="host"/>
    /// (<paramref name="candidates"/> and their <paramref name="fragments"/>), and requests a new layout of the containing block
    /// when they changed (see <see cref="LayoutContext.RequestWrapRelayout"/>). The areas of the initial containing block
    /// (the viewport) are stored in the coordinates of the content box of the root element.
    /// </summary>
    public static void Update(LayoutContext context, ContainerBox host, BoxFragment hostFragment, List<PendingOutOfFlowItem>? candidates, List<BoxFragment?>? fragments)
    {
        List<WrapExclusion>? exclusions = null;
        if (candidates is not null && fragments is not null)
        {
            (PhysicalRect Rect, WritingDirection WritingDirection)? contentBox = null;
            for (var i = 0; i < candidates.Count; i++)
            {
                if (fragments[i] is not { } fragment || candidates[i].Candidate is not { } candidate || !ReferenceEquals(candidate.ContainingBlock, host))
                    continue;

                var flow = candidate.Box.Style.Layout.WrapFlow;
                if (flow == WrapFlow.Auto)
                    continue;

                contentBox ??= GetContentBox(host, hostFragment);
                if (contentBox is not var (contentRect, writingDirection))
                    break;

                // The margin box relative to the content box, in its line-relative coordinates (the line-left edge is the
                // inline-start edge of the left-to-right direction)
                var marginBox = fragment.MarginBoxRect.Translate(fragment.Offset - contentRect.Offset);
                var logical = new WritingDirection(writingDirection.WritingMode, Direction.Ltr).ToLogical(marginBox, contentRect.Size);
                (exclusions ??= []).Add(new WrapExclusion(candidate.Box, host, flow, logical));
            }
        }

        var previous = host.WrapExclusions;
        if (exclusions is null ? previous is null : previous is not null && exclusions.SequenceEqual(previous))
            return;

        host.WrapExclusions = exclusions?.ToArray();
        context.RequestWrapRelayout(host);
    }

    /// <summary>
    /// Returns the content box the exclusion areas of a containing block are relative to, in the coordinates of its border box:
    /// its own content box, or the one of the root element for the initial containing block. Null when the root element has no
    /// fragment.
    /// </summary>
    private static (PhysicalRect Rect, WritingDirection WritingDirection)? GetContentBox(ContainerBox host, BoxFragment hostFragment)
    {
        if (host.Kind != ContainerBoxKind.Viewport)
            return (hostFragment.ContentBoxRect, hostFragment.WritingDirection);

        foreach (var child in hostFragment.ChildrenSpan)
        {
            if (child is BoxFragment rootFragment && ReferenceEquals(rootFragment.Box.Parent, host) && !PositionedLayout.IsAbsolutelyPositioned(rootFragment.Box))
                return (rootFragment.ContentBoxRect.Translate(rootFragment.Offset), rootFragment.WritingDirection);
        }

        return null;
    }

    /// <summary>
    /// Adds the exclusion areas of a box to the block formatting context its content is laid out in, whose coordinates of its
    /// content box are <paramref name="contentOffset"/> (zero for the root of the context): the areas of its own wrapping
    /// context, and the ones of the initial containing block for the root element.
    /// </summary>
    public static void AddToContext(BlockFormattingContextState blockFormattingContext, ContainerBox box, LogicalOffset contentOffset)
    {
        if (box.WrapExclusions is { } exclusions)
        {
            blockFormattingContext.AddWrapExclusions(exclusions, contentOffset);
        }

        if (box.Parent is { Kind: ContainerBoxKind.Viewport, WrapExclusions: { } viewportExclusions })
        {
            blockFormattingContext.AddWrapExclusions(viewportExclusions, contentOffset);
        }
    }

    /// <summary>
    /// Returns the exclusion areas of a block formatting context that are in the wrapping context of a block container: the
    /// areas of its ancestors (or of itself) whose wrapping context it inherits, through the boxes whose <c>wrap-through</c> is
    /// not <c>none</c> ("The element does not inherit its parent node's wrapping context", https://drafts.csswg.org/css-exclusions/#wrap-through-property).
    /// Null when there is none.
    /// </summary>
    public static List<WrapExclusion>? GetApplicable(List<WrapExclusion>? exclusions, ContainerBox block)
    {
        if (exclusions is null)
            return null;

        List<WrapExclusion>? result = null;
        foreach (var exclusion in exclusions)
        {
            if (IsInWrappingContext(block, exclusion.Owner))
            {
                (result ??= []).Add(exclusion);
            }
        }

        return result;
    }

    private static bool IsInWrappingContext(ContainerBox block, ContainerBox owner)
    {
        for (var box = block; box is not null; box = box.Parent)
        {
            if (ReferenceEquals(box, owner))
                return true;

            if (box.Style.Layout.IsWrapThroughNone)
                return false;
        }

        return false;
    }

    /// <summary>
    /// Returns the segment of a line box whose band goes from <paramref name="blockStart"/> to <paramref name="blockStart"/> +
    /// <paramref name="blockSize"/> in the space next to the floats (<paramref name="opportunity"/>) that the exclusion areas
    /// leave: the first one whose inline-start edge is at least <paramref name="segmentStart"/> from the inline-start edge of the
    /// content box (from <paramref name="contentLineLeft"/> to <paramref name="contentLineRight"/>), in the inline direction. The
    /// result tells whether another segment follows it (<see cref="LayoutOpportunity.HasNextSegment"/>), and its
    /// <see cref="LayoutOpportunity.NextBlockOffset"/> includes the block-end edges of the areas. Without segment, the result
    /// has no inline size.
    /// </summary>
    /// <remarks>
    /// The areas that intrude into the band and overlap the content box remove the space of the sides the content does not
    /// flow on (https://drafts.csswg.org/css-exclusions/#wrap-flow-property): with <c>both</c>, the area only; with <c>start</c>
    /// (<c>end</c>), the area and the space after (before) it in the inline direction; with <c>minimum</c> and <c>maximum</c>,
    /// the area and the side with the least (most) space next to the floats, the inline-end side when the spaces are equal;
    /// with <c>clear</c>, the whole line.
    /// </remarks>
    public static LayoutOpportunity GetSegment(List<WrapExclusion> exclusions, LayoutOpportunity opportunity, double blockStart, double blockSize, double contentLineLeft, double contentLineRight, bool isRightToLeft, double segmentStart)
    {
        var blockEnd = blockStart + Math.Max(0, blockSize);
        var left = opportunity.LineLeft;
        var right = opportunity.LineRight;
        var next = opportunity.NextBlockOffset;
        List<(double Start, double End)>? excluded = null;
        foreach (var exclusion in exclusions)
        {
            var rect = exclusion.MarginBox;
            if (rect.InlineEnd <= rect.InlineStart || rect.BlockEnd <= rect.BlockStart || !ExclusionSpace.Intrudes(rect, blockStart, blockEnd)
                || rect.InlineEnd <= contentLineLeft || rect.InlineStart >= contentLineRight)
            {
                continue;
            }

            next = Math.Min(next, rect.BlockEnd);
            var (keepsLineLeft, keepsLineRight) = exclusion.Flow switch
            {
                WrapFlow.Both => (true, true),
                WrapFlow.Start => (!isRightToLeft, isRightToLeft),
                WrapFlow.End => (isRightToLeft, !isRightToLeft),
                WrapFlow.Minimum or WrapFlow.Maximum => GetSideWithSpace(rect.InlineStart - left, right - rect.InlineEnd, exclusion.Flow == WrapFlow.Maximum, isRightToLeft),
                _ => (false, false),
            };

            (excluded ??= []).Add((keepsLineLeft ? rect.InlineStart : double.NegativeInfinity, keepsLineRight ? rect.InlineEnd : double.PositiveInfinity));
        }

        if (excluded is null)
            return opportunity;

        // The space next to the floats minus the excluded intervals, from line-left to line-right
        excluded.Sort((a, b) => a.Start.CompareTo(b.Start));
        var segments = new List<(double Start, double End)>();
        var cursor = left;
        foreach (var (start, end) in excluded)
        {
            if (start > cursor)
            {
                AddSegment(segments, cursor, Math.Min(start, right));
            }

            cursor = Math.Max(cursor, end);
        }

        AddSegment(segments, cursor, right);

        // The first segment after segmentStart in the inline direction
        const double Epsilon = 1.0 / 64;
        var count = segments.Count;
        for (var i = 0; i < count; i++)
        {
            var (start, end) = segments[isRightToLeft ? count - 1 - i : i];
            var distance = isRightToLeft ? contentLineRight - end : start - contentLineLeft;
            if (distance + Epsilon < segmentStart)
                continue;

            return new LayoutOpportunity(start, end, IsShortened: true, next) { StepsAlongShape = opportunity.StepsAlongShape, HasFloatArea = opportunity.HasFloatArea, HasNextSegment = i < count - 1 };
        }

        var position = isRightToLeft ? Math.Min(right, contentLineRight - segmentStart) : Math.Max(left, contentLineLeft + segmentStart);
        return new LayoutOpportunity(position, position, IsShortened: true, next) { StepsAlongShape = opportunity.StepsAlongShape, HasFloatArea = opportunity.HasFloatArea };

        static void AddSegment(List<(double Start, double End)> segments, double start, double end)
        {
            if (end > start)
            {
                segments.Add((start, end));
            }
        }
    }

    /// <summary>
    /// Returns the side of an exclusion area the content flows on with <c>minimum</c> or <c>maximum</c>: the side with the least
    /// (most) space, the inline-start side when the spaces are equal.
    /// </summary>
    private static (bool LineLeft, bool LineRight) GetSideWithSpace(double lineLeftSpace, double lineRightSpace, bool maximum, bool isRightToLeft)
    {
        lineLeftSpace = Math.Max(0, lineLeftSpace);
        lineRightSpace = Math.Max(0, lineRightSpace);
        if (lineLeftSpace == lineRightSpace)
            return (!isRightToLeft, isRightToLeft);

        var lineLeft = lineLeftSpace > lineRightSpace == maximum;
        return (lineLeft, !lineLeft);
    }
}
