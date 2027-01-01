using System.Globalization;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

// The paginated layout of a document being printed (https://drafts.csswg.org/css-page-3/, see PrintSession): the document is
// laid out in a strip of the inline size of the page area of the first page (the initial containing block), then fragmented
// into pages by the fragmentation of the multi-column layout (FragmentationFlow, ColumnBreaker, FragmentSlicer): the page areas
// are the fragmentainers. The fixed positioned boxes are repeated on every page.
internal sealed partial class LayoutEngine
{
    private readonly PrintSession? _printSession;
    private List<LayoutPage>? _pages;

    /// <summary>Creates the layout engine of the printing of a document (see <see cref="PrintSession"/>).</summary>
    internal LayoutEngine(Dom.Document document, PrintSession printSession)
        : this(document)
    {
        _printSession = printSession;
    }

    /// <summary>Whether the engine paginates the document for its printing (see <see cref="PrintSession"/>).</summary>
    internal bool IsPrintLayout => _printSession is not null;

    /// <summary>Whether the document is printed without its backgrounds (<see cref="Dom.PrintOptions.PrintBackground"/> is false).</summary>
    internal bool PrintsWithoutBackgrounds => _printSession is { Options.PrintBackground: false };

    /// <summary>Returns the pages of the document being printed, after computing the layout when it is out of date (empty when the document is not rendered).</summary>
    internal IReadOnlyList<LayoutPage> GetPages()
    {
        EnsureLayout();
        return _pages ?? [];
    }

    /// <summary>A content page found by the breaker, before the blank pages are inserted.</summary>
    private readonly record struct ContentPage(double Start, string Name, BreakBetween Side);

    /// <summary>
    /// The start of a segment of the pages laid out in a strip of another inline size (see <see cref="LayoutPages"/>): the
    /// content that starts the first page of the segment (see <see cref="BreakAnchor"/>), the size of the page area of that page,
    /// and the last page before it.
    /// </summary>
    private sealed record PageSegmentStart(BreakAnchor Anchor, PhysicalSize PageAreaSize, PageSelection Previous)
    {
        /// <summary>
        /// Whether the header and the footer of the tables are not repeated, by table grid box (see
        /// <see cref="RepeatedSections.IsHeaderDisabled"/>): the breaker decides it in the page where a table starts, which is in
        /// a previous segment for the tables broken by the start of the segment.
        /// </summary>
        public Dictionary<ContainerBox, (bool IsHeaderDisabled, bool IsFooterDisabled)>? RepeatedSectionsDisabled { get; init; }

        /// <summary>The fragments of the boxes fixed to the viewport, laid out in the initial containing block of the first segment (the page area of the first page).</summary>
        public required List<(BoxFragment Fragment, LogicalOffset Offset)>? FixedBoxes { get; init; }

        /// <summary>The position of the break in the strip of the previous segment (see <see cref="LayoutPages"/>: a break whose content after it cannot be laid out in the page area of the segment).</summary>
        public double BreakPosition { get; init; }

        /// <summary>
        /// The content that starts the first page of the segment, before <see cref="Anchor"/>, when the content after the break
        /// of that page cannot be laid out again in its page area (see <see cref="FindCarriedEnd"/>), or null.
        /// </summary>
        public CarriedContent? Carried { get; init; }

        /// <summary>The floats and the absolutely positioned boxes printed in the pages before the segment (see <see cref="GetFinishedBoxes"/>), and the boxes of <see cref="BreakAnchor.FinishedAfter"/>, or null.</summary>
        public HashSet<ContainerBox>? FinishedBoxes { get; init; }

        /// <summary>
        /// The absolutely positioned boxes that start in the pages before the segment and continue in it, with the part of their
        /// content printed in these pages, or null. The boxes that are neither there nor in <see cref="FinishedBoxes"/> are not
        /// printed yet: they are in the pages of the segment, wherever its content starts in the strip.
        /// </summary>
        public Dictionary<ContainerBox, ContinuedBox>? ContinuedBoxes { get; init; }

        /// <summary>The offsets from the start of the segment of the absolutely positioned boxes that its content does not move (see <see cref="ResumedOutOfFlow.StartOffsets"/>), or null.</summary>
        public Dictionary<ContainerBox, double>? OutOfFlowOffsets { get; init; }

        /// <summary>
        /// The block size of the pages before the segment (without the blank ones): the boxes placed by their insets in the initial
        /// containing block, which starts at the first page, are at this distance from the start of the segment.
        /// </summary>
        public double PrecedingBlockSize { get; init; }
    }

    /// <summary>
    /// The part of the content of an absolutely positioned box that is printed in the pages before a segment (see
    /// <see cref="PageSegmentStart.ContinuedBoxes"/>): the position of the break in its content (+∞ when all its content is in
    /// these pages, NaN when its content has no position where it can be broken), and the inline size of the box and the block
    /// size of its content in the strip of these pages. The default value for a box that is not in the flows of the strip (a box
    /// in the columns of a nested multi-column container).
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ContinuedBox(double Consumed, double InlineSize, double ContentSize);

    /// <summary>
    /// The content at the start of a page of another inline size that cannot be laid out again in its page area (a line box or a
    /// monolithic box sliced by the break, a multi-column container, a grid or a row that cannot continue): its fragments laid out
    /// in the strip of the previous segment, in the page area (from the break of the page to the break after that content, see
    /// <see cref="FindCarriedEnd"/>), the block size they take at the start of the page, and the page. The content after it is
    /// laid out in the page area.
    /// </summary>
    private sealed record CarriedContent(BoxFragment Content, double BlockSize, PageSelection Selection);

    /// <summary>
    /// A page of another inline size split after the content that it continues from the previous page (see
    /// <see cref="CarriedContent"/>): the index of the page in the content pages of the segment, and the position of its break and
    /// of the break after that content in the strip (a forced break there ends the page).
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PageSplit(int ContentIndex, double Start, double Position);

    /// <summary>The number of breaks tried to split the pages of a segment (see <see cref="PageSplit"/>).</summary>
    private const int MaxPageSplitAttempts = 4;

    /// <summary>
    /// The number of segments laid out by a pagination (see <see cref="LayoutPageSegment"/>), including the ones that are laid out
    /// again: each one lays out the whole document.
    /// </summary>
    internal const int MaxPageSegmentLayouts = 256;

    /// <summary>
    /// Lays out the document into pages: the root element is laid out in the initial containing block (the page area of the
    /// first page) as a strip, which is fragmented into the page areas. The pages whose page area has another inline size than
    /// the strip are laid out again: from the box that starts the first of them, the pages are a segment of a strip laid out
    /// in its page area (see <see cref="LayoutPageSegment"/>), as many times as the inline size changes. Returns the fragment
    /// of the page area of the first page (the root of the fragment tree, see <see cref="EnsureLayout"/>); the pages are in
    /// <see cref="_pages"/>.
    /// </summary>
    private BoxFragment LayoutPages(LayoutContext context, ContainerBox viewport)
    {
        var styleEngine = _document.GetStyleEngine();
        var writingDirection = WritingDirection.FromStyle(viewport.Style.Layout);
        var geometries = new Dictionary<PageSelection, PageGeometry>();
        var pages = new List<LayoutPage>();
        var selections = new List<PageSelection>();
        var viewportSize = context.ViewportSize;
        PageSegmentStart? segment = null;

        // The segments laid out (their start and the index of their first page), and the breaks of a segment whose content after
        // them cannot be laid out in the page area of the next segment (see MeasureRowBreak), by index of its first page
        var segments = new List<(PageSegmentStart? Start, int FirstPage)>();
        Dictionary<int, HashSet<double>>? rejectedBreaks = null;
        PhysicalSize? icbSize = null;
        var segmentLayouts = 0;
        try
        {
            while (true)
            {
                context.ViewportSize = segment?.PageAreaSize ?? viewportSize;
                var count = pages.Count;

                // (each segment lays out the whole document again: past a number of segments, laid out or rejected, the next pages
                // are laid out in the inline size of the strip of the last segment)
                segmentLayouts++;
                var allowsNewSegments = segmentLayouts < MaxPageSegmentLayouts;
                var next = LayoutPageSegment(context, viewport, writingDirection, segment, pages, selections, geometries, rejectedBreaks?.GetValueOrDefault(count), allowsNewSegments, out var segmentIcbSize, out var isRejected);
                if (isRejected && segment is not null && segments.Count > 0)
                {
                    // The content after the break that starts the segment cannot be laid out in its page area: the previous segment
                    // is laid out again, without ending at that break (the breaks rejected in the segments after it no longer apply)
                    var (previous, firstPage) = segments[^1];
                    segments.RemoveAt(segments.Count - 1);
                    pages.RemoveRange(firstPage, pages.Count - firstPage);
                    selections.RemoveRange(firstPage, selections.Count - firstPage);
                    rejectedBreaks ??= [];
                    foreach (var key in rejectedBreaks.Keys.Where(key => key > firstPage).ToList())
                    {
                        rejectedBreaks.Remove(key);
                    }

                    if (!rejectedBreaks.TryGetValue(firstPage, out var rejected))
                    {
                        rejected = [];
                        rejectedBreaks[firstPage] = rejected;
                    }

                    rejected.Add(segment.BreakPosition);
                    segment = previous;
                    continue;
                }

                icbSize ??= segmentIcbSize;

                // (a segment always has a page: the next one starts after it)
                if (pages.Count == count || next is null || pages.Count >= ColumnBreaker.MaxFragmentainers)
                    break;

                segments.Add((segment, count));
                segment = next;
            }
        }
        finally
        {
            context.ViewportSize = viewportSize;
        }

        // https://drafts.csswg.org/css-page-3/#margin-boxes: the page-margin boxes, once the number of pages is known
        var interruptCheck = Scripting.RunningScript.InterruptCheck;
        var counters = new PageCounters(_document.DocumentElement is { } root ? styleEngine.GetStyle(root) : null);
        for (var i = 0; i < pages.Count; i++)
        {
            interruptCheck?.Invoke();
            pages[i].MarginBoxes = PageMarginBoxes.Layout(context, pages[i], selections[i], pages.Count, counters.Next(pages[i].Geometry.Style), _printSession!.Options.SafePrintableInset);
        }

        _pages = pages;
        context.InitialContainingBlockSize = icbSize ?? context.InitialContainingBlockSize;
        return pages[0].Content;
    }

    /// <summary>Returns the geometry of a page.</summary>
    private PageGeometry GetPageGeometry(Dictionary<PageSelection, PageGeometry> geometries, PageSelection selection)
    {
        if (!geometries.TryGetValue(selection, out var geometry))
        {
            var session = _printSession!;
            var styleEngine = _document.GetStyleEngine();
            var style = styleEngine.GetPageStyle(selection, session.DefaultMargins, out var size, out var orientation, out var marginSafety);
            geometry = PageGeometry.Resolve(style, size, orientation, marginSafety, session.Options, styleEngine);
            geometries[selection] = geometry;
        }

        return geometry;
    }

    /// <summary>
    /// Lays out the root element in a strip of the inline size of the initial containing block (the page area of the first page
    /// of the segment) and fragments it into pages, from the start of the segment (the start of the content for the first
    /// one). The pages are added to <paramref name="pages"/> until the first page whose page area has another inline size than
    /// the strip and that starts at a break before a box of the block flow of the root element: the next segment starts there
    /// (it is returned), else null.
    /// </summary>
    private PageSegmentStart? LayoutPageSegment(LayoutContext context, ContainerBox viewport, WritingDirection writingDirection, PageSegmentStart? segment, List<LayoutPage> pages, List<PageSelection> selections, Dictionary<PageSelection, PageGeometry> geometries, HashSet<double>? rejectedBreaks, bool allowsNewSegments, out PhysicalSize icbSize, out bool isRejected)
    {
        isRejected = false;
        // https://drafts.csswg.org/css-page-3/#progression: the first page is a right page when the pages progress from left to right
        var rightToLeft = writingDirection.IsVertical ? writingDirection.BlockStart == PhysicalSide.Right : writingDirection.IsRightToLeft;
        Dictionary<ContainerBox, FloatPush>? floatPushes = null;
        Dictionary<ContainerBox, GridLanesBreaks>? lanesBreaks = null;

        // The absolutely positioned boxes of the initial containing block that do not fit in the rest of their page: they are
        // fragmented apart (also the ones that continue from the pages before the segment)
        var fragmentedBoxes = GetContinuedBoxes();
        var stripRelayout = new StripRelayout();
        var separatedFloats = new SeparatedFloats();

        // The content of a row broken by the break of the segment (see BreakAnchor.Items): its items, laid out again in the strip,
        // start their content after the break at the same position (see LayoutContext.AnchorPushes)
        // (also in the columns of a multi-column container, see BreakAnchor.ColumnContent)
        var rowAnchor = (segment?.Anchor.ColumnContent ?? segment?.Anchor) is { Items: not null } brokenRow ? brokenRow : null;
        Dictionary<ContainerBox, double>? anchorPushes = rowAnchor is null ? null : [];
        var alignmentPasses = 0;

        // The page of another inline size split after the content that it continues from the previous page (see PageSplit), the
        // breaks that could not split it, and the breaks between rows whose content is not the content of the page after them
        // (see ResolveAnchorOfPage)
        PageSplit? split = null;
        HashSet<double>? failedSplits = null;
        HashSet<double>? unresolvedBreaks = null;
        var splitAttempts = 0;
        for (var pass = 0; ; pass++)
        {
            // The strip: the root element laid out in the initial containing block, as the content of a fragmentation context
            context.MultiColumnDepth++;
            var outerFloatPushes = context.FloatPushes;
            var outerLanesBreaks = context.GridLanesBreaks;
            var outerRelayout = context.StripRelayout;
            var outerResumes = context.InlineResumes;
            var outerRowResumes = context.RowResumes;
            var outerAnchorPushes = context.AnchorPushes;
            var outerResumedItems = context.ResumedRowItems;
            var outerFinishedBoxes = context.FinishedBoxes;
            var outerSeparatedFloats = context.SeparatedFloats;
            context.FloatPushes = floatPushes;
            context.GridLanesBreaks = lanesBreaks;
            context.StripRelayout = stripRelayout;
            context.InlineResumes = segment is null ? null : GetInlineResumes(segment.Anchor);
            context.RowResumes = segment is null ? null : GetRowResumes(segment.Anchor);
            context.AnchorPushes = anchorPushes;
            context.ResumedRowItems = rowAnchor is null ? null : GetResumedRowItems(rowAnchor);
            context.FinishedBoxes = segment?.FinishedBoxes;
            context.SeparatedFloats = separatedFloats;
            var outerStrip = context.BeginStrip(hasInputs: true);
            stripRelayout.BeginLayout();
            BoxFragment initialContainingBlock;
            try
            {
                initialContainingBlock = LayoutViewport(context, viewport, default, Scrollbars.None);
            }
            finally
            {
                context.MultiColumnDepth--;
                context.EndStrip(outerStrip);
                context.FloatPushes = outerFloatPushes;
                context.GridLanesBreaks = outerLanesBreaks;
                context.StripRelayout = outerRelayout;
                context.InlineResumes = outerResumes;
                context.RowResumes = outerRowResumes;
                context.AnchorPushes = outerAnchorPushes;
                context.ResumedRowItems = outerResumedItems;
                context.FinishedBoxes = outerFinishedBoxes;
                context.SeparatedFloats = outerSeparatedFloats;
            }

            icbSize = initialContainingBlock.Size;
            var stripIcbSize = icbSize;
            BoxFragment? rootFragment = null;
            List<BoxFragment>? fixedBoxes = null;
            List<BoxFragment>? absoluteBoxes = null;
            foreach (var child in initialContainingBlock.ChildrenSpan)
            {
                if (child is not BoxFragment box)
                    continue;

                if (!box.Box.IsOutOfFlow)
                {
                    rootFragment ??= box;
                }
                else if (box.Box.IsFixedToViewport)
                {
                    (fixedBoxes ??= []).Add(box);
                }
                else
                {
                    (absoluteBoxes ??= []).Add(box);
                }
            }

            // (the strip is as tall as the margin box of the root element: the pages end with it)
            var icbLogical = writingDirection.ToLogical(icbSize);
            var stripBlockSize = 0d;
            var stripBuilder = new FragmentBuilder(writingDirection);
            if (rootFragment is not null)
            {
                var (_, bottom, _) = FragmentationFlow.GetBlockRange(rootFragment, icbSize, writingDirection, parentTop: 0);
                stripBlockSize = Math.Max(stripBlockSize, bottom + Math.Max(0, writingDirection.ToLogical(rootFragment.Margin).BlockEnd));
                stripBuilder.AddChild(rootFragment, writingDirection.ToLogical(rootFragment.Offset - rootFragment.RelativeOffset, icbSize, rootFragment.Size));
            }

            // The absolutely positioned boxes whose containing block is the initial containing block are on the page of their
            // position in the content, unbroken, when they fit in the rest of the page (with their descendants); the other ones
            // are fragmented apart, from their position in the initial containing block (the pages they reach are added)
            List<BoxFragment>? placedBoxes = null;
            if (absoluteBoxes is not null)
            {
                foreach (var box in absoluteBoxes)
                {
                    if (fragmentedBoxes?.Contains(box.Box) != true)
                    {
                        (placedBoxes ??= []).Add(box);
                        continue;
                    }

                    stripBuilder.AddChild(box, writingDirection.ToLogical(box.Offset - box.RelativeOffset, icbSize, box.Size));
                }
            }

            var stripSize = writingDirection.ToPhysical(new LogicalSize(icbLogical.Inline, stripBlockSize));
            var children = stripBuilder.Build(stripSize) ?? [];

            // The content printed in the previous pages that overflows into the segment is not in its pages (the box that starts the
            // segment must be in this strip, else the previous segment is laid out again without ending at the break, see LayoutPages:
            // from the start of the strip, the segment would print the previous pages again)
            double? anchorStart = null;
            double? printedContentEnd = null;
            var firstRemainingTop = double.PositiveInfinity;
            if (segment is not null && rootFragment is not null)
            {
                anchorStart = FindSegmentStart(children, stripSize, writingDirection, segment.Anchor);
                var (rootTop, _, _) = FragmentationFlow.GetBlockRange(rootFragment, icbSize, writingDirection, parentTop: 0);

                // (the start of a broken row and of the content of columns is found below, from the content of the items and of the columns)
                var printedEnd = rowAnchor is not null || segment.Anchor.ColumnContent is not null ? 0 : anchorStart ?? 0;
                if (!RemovePrintedContent(rootFragment, rootTop, writingDirection, segment.Anchor, printedEnd, segment.FinishedBoxes, out printedContentEnd, out firstRemainingTop)
                    || firstRemainingTop < printedEnd - BreakAnchorEpsilon)
                {
                    isRejected = true;
                    context.ClearNestedColumnStates();
                    return null;
                }
            }

            var initialContainingBlockFragment = new BoxFragment(viewport, writingDirection.ToPhysical(icbLogical), default, default, default, children: null);
            var rules = new PageBreakRules { InitialContainingBlock = initialContainingBlockFragment };
            var flow = FragmentationFlow.Collect(children, stripSize, writingDirection, spannerBoxes: null, viewport, separatesOutOfFlow: true, floatPushes, rules, stripRelayout, separatedFloats);
            flow.SlicesMonolithicContent = true;

            // (the first page starts with the content kept from the strip of the previous segment, see CarriedContent)
            var carried = segment?.Carried;
            flow.ResumeLeadingBlockSize = carried?.BlockSize ?? 0;

            // (the tables that start in a previous segment repeat their header and footer as decided there; the breaker decides it
            // again for the tables that start in this segment)
            if (segment?.RepeatedSectionsDisabled is { } disabledSections && flow.AllRepeatedSections is { } repeatedSections)
            {
                foreach (var (tableGrid, sections) in repeatedSections)
                {
                    if (disabledSections.TryGetValue(tableGrid.Box, out var disabled))
                    {
                        sections.IsHeaderDisabled = disabled.IsHeaderDisabled;
                        sections.IsFooterDisabled = disabled.IsFooterDisabled;
                    }
                }
            }

            // The start of the segment in this strip: the content before it is in a virtual first fragmentainer (the pages of
            // the previous segments), whose fragments are dropped
            var segmentStart = 0d;
            if (rowAnchor is not null)
            {
                // (the items of the broken row whose content after the break starts before the others are moved down to them, by
                // new layouts of the strip; when they are not in one row or do not reach the same position, the previous segment
                // is laid out again without ending at the break, see LayoutPages)
                // (a row in the columns of a multi-column container is measured in the strip of its columns)
                var rowColumns = segment!.Anchor.ColumnContent is null ? null : FindResumableColumns(flow, children, stripSize, writingDirection, segment.Anchor);
                if ((segment.Anchor.ColumnContent is not null && rowColumns is null)
                    || (rowColumns is var (columnsOfRow, _)
                        ? MeasureRowBreak(columnsOfRow.Children, columnsOfRow.StripSize, columnsOfRow.WritingDirection, rowAnchor, anchorPushes)
                        : MeasureRowBreak(children, stripSize, writingDirection, rowAnchor, anchorPushes)) is not var (rowItems, rowStart))
                {
                    isRejected = true;
                    context.ClearNestedColumnStates();
                    return null;
                }

                {
                    var aligned = true;
                    foreach (var (box, itemPosition) in rowItems)
                    {
                        if (rowStart - itemPosition > BreakAnchorEpsilon)
                        {
                            aligned = false;
                            if (alignmentPasses < MaxRowAlignmentPasses)
                            {
                                var pushes = anchorPushes!;
                                var push = pushes.GetValueOrDefault(box) + rowStart - itemPosition;
                                pushes[box] = push;
                                foreach (var item in rowAnchor.Items!)
                                {
                                    if (ReferenceEquals(item.Box, box) && item.PushedWith is { } pushedWith)
                                    {
                                        foreach (var mate in pushedWith)
                                        {
                                            pushes[mate] = push;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    if (!aligned && alignmentPasses < MaxRowAlignmentPasses)
                    {
                        alignmentPasses++;
                        context.ClearNestedColumnStates();
                        continue;
                    }

                    if (!aligned || (rowColumns is null && firstRemainingTop < rowStart - BreakAnchorEpsilon))
                    {
                        isRejected = true;
                        context.ClearNestedColumnStates();
                        return null;
                    }

                    if (rowColumns is var (rowNested, rowColumnsStart))
                    {
                        if (!ResumeColumns(rowNested, Math.Max(0, rowStart), rowAnchor, segment.Anchor.ColumnsConsumedBlockSize, segment.FinishedBoxes))
                        {
                            isRejected = true;
                            context.ClearNestedColumnStates();
                            return null;
                        }

                        segmentStart = rowColumnsStart;
                    }
                    else
                    {
                        segmentStart = Math.Max(0, rowStart);
                    }
                }
            }
            else if (segment?.Anchor.Slice is { } slice)
            {
                // (the content that the break slices continues in the page: it must be laid out the same way in this strip, else the
                // previous segment is laid out again without ending at the break, see LayoutPages)
                if (MeasureSlicedContent(children, stripSize, writingDirection, segment.Anchor) is not { } sliced || !sliced.IsSameAs(slice))
                {
                    isRejected = true;
                    context.ClearNestedColumnStates();
                    return null;
                }

                segmentStart = sliced.Top + segment.Anchor.SliceOffset.GetValueOrDefault();
            }
            else if (segment?.Anchor.ColumnContent is { } columnContent)
            {
                // (the columns of the multi-column container continue from the content that starts the first column of the page: it
                // must be found in this strip, else the previous segment is laid out again without ending at the break, see LayoutPages)
                if (FindColumnsStart(flow, children, stripSize, writingDirection, segment.Anchor, columnContent, segment.FinishedBoxes) is not { } columnsStart)
                {
                    isRejected = true;
                    context.ClearNestedColumnStates();
                    return null;
                }

                segmentStart = columnsStart;
            }
            else if (segment is not null)
            {
                if (anchorStart is null)
                {
                    isRejected = true;
                    context.ClearNestedColumnStates();
                    return null;
                }

                segmentStart = Math.Max(0, anchorStart.Value);
            }

            // (a float after the content of the previous pages may be before the start in this strip, e.g. when it follows a box of a
            // definite block size whose content before the break is longer in this inline size: the segment would lose it; the floats of
            // the columns of a multi-column container are checked in their strip, see ResumeColumns)
            if (segmentStart > 0 && segment!.Anchor.ColumnContent is null && HasFloatBefore(children, stripSize, writingDirection, segmentStart, segment.FinishedBoxes))
            {
                isRejected = true;
                context.ClearNestedColumnStates();
                return null;
            }

            var baseIndex = segmentStart > 0 ? 1 : 0;

            // The breaks: the block size of a page depends on its page name and on its side, which depend on the breaks (the
            // content that starts the page, the blank pages inserted before the left and right pages)
            var firstName = rootFragment is null ? "" : segment is null ? rules.GetStartPageValue(rootFragment) : FindPageStart(rules, children, stripSize, writingDirection, segmentStart).Name;
            var firstGeometry = GetPageGeometry(geometries, carried?.Selection ?? new PageSelection(firstName, IsFirst: segment is null, IsLeft: segment is null ? rightToLeft : !segment.Previous.IsLeft, IsBlank: false));
            var sizes = new List<double> { writingDirection.ToLogical(firstGeometry.LayoutAreaSize).Block };

            // (a split page ends at a forced break after the content that it continues, see PageSplit)
            if (split is { Position: var splitPosition })
            {
                foreach (ref var candidate in flow.Candidates)
                {
                    if (Math.Abs(candidate.Position - splitPosition) <= BreakAnchorEpsilon && double.IsNaN(candidate.RangeEnd))
                    {
                        candidate = candidate with { Appeal = BreakAppeal.Forced };
                        break;
                    }
                }
            }

            var breaks = new List<FragmentainerBreak>();
            FlowMap map;
            List<(ContentPage Content, PageSelection Selection, bool HasContent)> sequence;
            for (var iteration = 0; ; iteration++)
            {
                (map, sequence) = FindPageBreaks(sizes);
                var computed = new List<double>();
                foreach (var (_, selection, hasContent) in sequence)
                {
                    if (hasContent)
                    {
                        computed.Add(writingDirection.ToLogical(GetPageGeometry(geometries, selection).LayoutAreaSize).Block);
                    }
                }

                var stable = true;
                for (var i = 0; i < computed.Count; i++)
                {
                    stable &= Math.Abs(computed[i] - sizes[Math.Min(i, sizes.Count - 1)]) < 0.001;
                }

                if (stable || iteration >= 4)
                    break;

                sizes = computed;
            }

            // (the page split after the content that it continues from the previous page, see PageSplit: the breaker ends it at the
            // break after that content, the page after it, the rest of the same page, starts the next segment)
            if (split is { ContentIndex: var splitIndex } pageSplit
                && (breaks.Count <= splitIndex || Math.Abs(breaks[splitIndex - 1].Position - pageSplit.Start) > BreakAnchorEpsilon || Math.Abs(breaks[splitIndex].Position - pageSplit.Position) > BreakAnchorEpsilon
                    || !IsCarriedEnd(flow, children, stripSize, writingDirection, breaks[splitIndex].Position) || ContinuesBeforeBreak(flow, breaks[splitIndex].Position, baseIndex + splitIndex + 1)))
            {
                RejectSplit();
                continue;
            }

            // Finds the breaks of the pages from the start of the segment, with the block sizes of the pages (the last one for the
            // pages after them), and the sequence of the pages
            (FlowMap Map, List<(ContentPage Content, PageSelection Selection, bool HasContent)> Sequence) FindPageBreaks(List<double> pageSizes)
            {
                var pageMap = new FlowMap();
                if (baseIndex != 0)
                {
                    pageMap.Add(double.NegativeInfinity, 0, 0, isBreak: true);
                }

                // (the rest of the containers of the boxes printed in the previous pages may fill the first page of the segment, but
                // adds no page. The containers may also end before the segment, which starts with content that overflows them: a break
                // before the start would print the content of the previous pages again)
                var contentEnd = printedContentEnd is { } printed
                    ? Math.Min(flow.ContentEnd, Math.Max(segmentStart + Math.Max(0, pageSizes[0] - flow.ResumeLeadingBlockSize), printed))
                    : flow.ContentEnd;
                contentEnd = Math.Max(segmentStart, contentEnd);
                ColumnBreaker.FindBreaks(flow, segmentStart, contentEnd, new FragmentainerSizes([.. pageSizes], 1), breaks, out _, out _, pageMap, baseIndex);
                var pageSequence = GetPageSequence(rules, children, stripSize, writingDirection, breaks, rootFragment, rightToLeft, segmentStart, segment?.Previous);
                if (carried is not null)
                {
                    // (the first page is the page of the content kept from the previous segment)
                    var first = pageSequence.FindIndex(page => page.HasContent);
                    pageSequence[first] = (pageSequence[first].Content, carried.Selection, true);
                    pageSequence.RemoveRange(0, first);
                }

                return (pageMap, pageSequence);
            }

            // The page cannot be split at the break: it is laid out again without the split (the floats pushed and the boxes
            // fragmented by the layouts of the split page are found again)
            void RejectSplit()
            {
                (failedSplits ??= []).Add(split!.Value.Position);
                split = null;
                floatPushes = null;
                lanesBreaks = null;
                fragmentedBoxes = GetContinuedBoxes();
                stripRelayout = new StripRelayout();
                separatedFloats = new SeparatedFloats();
                pass = -1;
                context.ClearNestedColumnStates();
            }

            // The page and the offset of an absolutely positioned box of the initial containing block: a box placed by its insets
            // in the block axis is in the initial containing block, the page area of the first page (the pages follow it by
            // their block sizes, whatever the breaks of the content), a box at its static position or anchored follows the
            // content at its position
            (int Index, double Offset) MapPlacedBox(BoxFragment box, double position)
            {
                // (a box at its static position in the columns of a nested multi-column container is in the column of its static
                // position, see ColumnBreaker.TryGetNestedStaticPosition)
                if (PageBreakRules.IsAtStaticBlockPosition(box) && flow.HasNestedColumns && ColumnBreaker.TryGetNestedStaticPosition(flow, box.Box, out var staticIndex, out var staticOffset, out _))
                    return StartInSegment(staticIndex, staticOffset);

                if (FollowsContent(box))
                {
                    var placement = map.Map(position);
                    var breakIndex = placement.Index - baseIndex - 1;
                    if (PageBreakRules.IsAtStaticBlockPosition(box) && breakIndex >= 0 && breakIndex < breaks.Count && position >= breaks[breakIndex].Position - 0.01
                        && FindBreakAnchor(children, stripSize, writingDirection, breaks[breakIndex].Position, parentTop: 0) is { } breakAnchor
                        && IsBeforeInTreeOrder(box.Box, breakAnchor.Box) && map.GetOffsetIn(placement.Index - 1, position) is var previousOffset
                        && previousOffset <= sizes[Math.Clamp(breakIndex, 0, sizes.Count - 1)] + 0.01)
                    {
                        // (a box whose static position is before the box after a break, in its block-start margin preserved after a
                        // forced break: as in Blink, it is in the page before the break)
                        return (placement.Index - 1, previousOffset);
                    }

                    return StartInSegment(placement.Index, placement.Offset);
                }

                position -= segment?.PrecedingBlockSize ?? 0;
                if (position < 0 && segment is not null)
                    return (baseIndex, 0);

                var pageIndex = 0;
                while (pageIndex < sizes.Count - 1 && position >= sizes[pageIndex] - 0.01)
                {
                    position -= sizes[pageIndex];
                    pageIndex++;
                }

                return (baseIndex + pageIndex, position);

                // (the previous segments printed the boxes of their pages, see PageSegmentStart.FinishedBoxes: the other ones are in
                // the pages of the segment, also when their position in the strip is before its content, e.g. a box at its static
                // position before the block-start margin of the box that starts the segment)
                (int Index, double Offset) StartInSegment(int index, double offset) => index < baseIndex ? (baseIndex, map.GetOffsetIn(baseIndex, segmentStart)) : (index, offset);
            }

            // (a box placed on its page that does not fit in the rest of the page is fragmented apart by a new layout)
            var hasNewFragmentedBox = false;
            if (placedBoxes is not null && pass < FloatPusher.MaxPasses)
            {
                foreach (var box in placedBoxes)
                {
                    var (top, bottom, _) = FragmentationFlow.GetBlockRange(box, icbSize, writingDirection, parentTop: 0);
                    var (index, offset) = MapPlacedBox(box, top);
                    if (index < baseIndex)
                        continue;

                    // (also a box whose content has a forced page break: it is broken there)
                    var extent = GetSubtreeBlockEnd(box, writingDirection, top, bottom) - top;
                    if ((offset + extent > sizes[Math.Clamp(index - baseIndex, 0, sizes.Count - 1)] + 0.01 || (index - baseIndex >= breaks.Count && top > flow.ContentEnd + 0.01 && offset > sizes[^1] - 0.01) || ContainsForcedPageBreak(rules, box, PageBreakRules.IsAtStaticBlockPosition(box)))
                        && (fragmentedBoxes ??= []).Add(box.Box))
                    {
                        hasNewFragmentedBox = true;
                    }
                }
            }

            if (hasNewFragmentedBox)
            {
                context.ClearNestedColumnStates();
                continue;
            }

            // The fragmentainers: the page areas of the pages that have content (after the virtual one of the previous segments)
            var fragmentainers = new List<Fragmentainer>();
            var blockSizes = new List<double>();
            if (baseIndex != 0)
            {
                // (it holds the block size of the multi-column container that the segment starts inside used in the previous pages,
                // see FragmentationFlow.ResumeShift: the absolutely positioned boxes placed from their offset in the container follow it)
                fragmentainers.Add(new Fragmentainer(double.NegativeInfinity, segmentStart, segmentStart + flow.ResumeShift, 0, LogicalOffset.Zero));
                blockSizes.Add(segmentStart + flow.ResumeShift);
            }

            for (var i = 0; i <= breaks.Count; i++)
            {
                var start = i == 0 ? segmentStart : breaks[i - 1].Position;
                var displayOffset = i > 0 ? breaks[i - 1].DisplayOffset : segment is null ? 0 : ColumnBreaker.GetDisplayOffsetAt(flow, segmentStart) + flow.ResumeLeadingBlockSize;
                var blockSize = sizes[Math.Min(i, sizes.Count - 1)];
                blockSizes.Add(blockSize);

                // (a box broken at the end of a page extends to the end of the page area, also when its content overflows it)
                var end = i < breaks.Count ? breaks[i].Position : double.PositiveInfinity;
                var fragmentainerBlockSize = i < breaks.Count ? Math.Max(blockSize, breaks[i].ContentEnd - start + displayOffset) : blockSize;

                // (the boxes broken at the end of the part of a split page laid out in the strip end there, see PageSplit)
                if (split?.ContentIndex == i && i < breaks.Count)
                {
                    fragmentainerBlockSize = breaks[i].Position - start + displayOffset;
                }

                fragmentainers.Add(new Fragmentainer(start, end, fragmentainerBlockSize, displayOffset, LogicalOffset.Zero));
            }

            // The absolutely positioned boxes whose containing block is in the strip, in the sequence of the pages: the ones that
            // end after the in-flow content add pages
            // (the pages they add alternate between left and right pages, with the block sizes of their page areas)
            if (flow.OutOfFlowItems is not null || flow.HasNestedColumns)
            {
                var resumed = segment is null ? null : new ResumedOutOfFlow(baseIndex, map.GetOffsetIn(baseIndex, segmentStart), GetOutOfFlowOffsets(segment, flow));
                var placed = ColumnBreaker.PlaceOutOfFlow(flow, map, blockSizes, blockSizes[^1], [0], addFragmentainer: AddPage, resumed: resumed);
                for (var count = Math.Max(placed.Count, placed.NestedCount); fragmentainers.Count < count;)
                {
                    AddPage();
                }
            }

            void AddPage()
            {
                var last = sequence[^1];
                var selection = last.Selection with { IsFirst = false, IsLeft = !last.Selection.IsLeft, IsBlank = false };
                var blockSize = writingDirection.ToLogical(GetPageGeometry(geometries, selection).LayoutAreaSize).Block;
                fragmentainers.Add(new Fragmentainer(double.PositiveInfinity, double.PositiveInfinity, blockSize, 0, LogicalOffset.Zero));
                blockSizes.Add(blockSize);
                sequence.Add((last.Content, selection, true));
            }

            // The floats that do not fit are pushed to the next page, and the items of the grid lanes containers fragmented in their
            // stacking axis are placed again in the pages (see GridLanesFragmentation), by new layouts of the strip
            if (stripRelayout.UpdateBrokenBoxes(flow, map, children, stripSize, writingDirection, blockSizes) || stripRelayout.UpdateNestedAnchors(flow, map)
                || separatedFloats.UpdateBoxes(flow, map))
            {
                // The broken boxes (and the anchor-positioned boxes of the anchors in the nested multi-column containers) are laid
                // out again (see StripRelayout): the floats are pushed again from the start
                floatPushes = null;
                lanesBreaks = null;
                pass = -1;
                context.ClearNestedColumnStates();
                continue;
            }

            // (the content after the break of a split page is in the same page: it is beside the floats of the content before it)
            if (split is null && separatedFloats.UpdateEnds(context, flow, map))
            {
                pass--;
                context.ClearNestedColumnStates();
                continue;
            }

            if (pass < FloatPusher.MaxPasses)
            {
                var pushesFloats = FloatPusher.Update(context, flow, map, blockSizes, fragmentainers, ref floatPushes);
                if (GridLanesFragmentation.Update(flow, children, stripSize, writingDirection, map, blockSizes, ref lanesBreaks) || pushesFloats
                    || stripRelayout.UpdateFloatAvoiders(flow, map, children, stripSize, writingDirection) || stripRelayout.UpdateFloatExclusionEnds(context, flow))
                {
                    context.ClearNestedColumnStates();
                    continue;
                }
            }

            // The boxes fixed to the viewport are laid out in the initial containing block of the first segment (the page area of
            // the first page), as in Blink
            var fixedPlacements = segment?.FixedBoxes;
            if (segment is null && fixedBoxes is not null)
            {
                fixedPlacements = new List<(BoxFragment Fragment, LogicalOffset Offset)>(fixedBoxes.Count);
                foreach (var box in fixedBoxes)
                {
                    fixedPlacements.Add((box, writingDirection.ToLogical(box.Offset - box.RelativeOffset, icbSize, box.Size)));
                }
            }

            // (the absolutely positioned boxes that continue from the previous pages must continue from the same position of their
            // content, else the previous segment is laid out again without ending at the break, see LayoutPages)
            if (segment?.ContinuedBoxes is { } continuedBoxes && !ContinueFromSamePosition(flow, continuedBoxes, baseIndex, writingDirection))
            {
                isRejected = true;
                context.ClearNestedColumnStates();
                return null;
            }

            // A page of another inline size whose content after its break cannot be laid out again in its page area (a line box or
            // a monolithic box sliced by the break that is laid out another way, a multi-column container whose columns cannot
            // continue, a grid or a row whose items cannot continue...) is split after that content, when it ends in the page: the
            // content before that break keeps the layout of the strip, the content after it is laid out in the page area (the
            // strip is laid out again to break the page there, see PageSplit)
            if (split is null && splitAttempts < MaxPageSplitAttempts && FindPageSplit() is { } newSplit)
            {
                split = newSplit;
                splitAttempts++;
                pass--;
                context.ClearNestedColumnStates();
                continue;
            }

            // The pages that may end the segment: the pages whose page area has another inline size than the strip and that start at
            // a break where the content after it can be found in a strip of their inline size (see FindBreakAnchor: their content is
            // laid out again in a strip of their inline size; the content of the other pages is laid out in the inline size of the
            // strip), and the rest of a split page (after its content laid out in the strip, see PageSplit). (They are found before
            // the slicer moves the fragments of the strip to the pages.)
            List<(int SequenceIndex, int Index, BreakAnchor Anchor, PhysicalSize AreaSize, double Position, int SplitSequenceIndex)>? segmentEnds = null;
            var contentIndex = 0;
            var lastContentSequenceIndex = -1;
            for (var i = 0; i < sequence.Count; i++)
            {
                var (_, selection, hasContent) = sequence[i];
                if (!hasContent)
                    continue;

                if (split is { } currentSplit && contentIndex == currentSplit.ContentIndex + 1)
                {
                    // (the rest of the split page: the page area is the one of the split page)
                    if (FindSegmentAnchor(children, stripSize, writingDirection, breaks[contentIndex - 1].Position) is { } splitAnchor)
                    {
                        (segmentEnds ??= []).Add((i, baseIndex + contentIndex, splitAnchor, GetPageGeometry(geometries, sequence[lastContentSequenceIndex].Selection).LayoutAreaSize, breaks[contentIndex - 1].Position, lastContentSequenceIndex));
                    }

                    break;
                }

                var areaSize = GetPageGeometry(geometries, selection).LayoutAreaSize;
                if (split?.ContentIndex != contentIndex && IsPageOfAnotherInlineSize(contentIndex, areaSize) && FindPageAnchor(contentIndex) is { } anchor)
                {
                    (segmentEnds ??= []).Add((i, baseIndex + contentIndex, anchor, areaSize, breaks[contentIndex - 1].Position, -1));
                    if (!anchor.IsInRows && anchor.ColumnContent?.IsInRows != true)
                        break;
                }

                lastContentSequenceIndex = i;
                contentIndex++;
            }

            // Whether a content page (by its index in the content pages of the segment) starts at a break and has another inline size
            // than the strip
            bool IsPageOfAnotherInlineSize(int pageIndex, PhysicalSize areaSize)
                => allowsNewSegments && pageIndex > 0 && pageIndex <= breaks.Count && Math.Abs(writingDirection.ToLogical(areaSize).Inline - icbLogical.Inline) > 0.01;

            // The content after the break of a content page that can be found in a strip of its inline size, or null
            BreakAnchor? FindPageAnchor(int pageIndex)
            {
                var breakPosition = breaks[pageIndex - 1].Position;
                var position = GetInnerBreakPosition(flow, breakPosition, baseIndex + pageIndex);
                return rejectedBreaks?.Contains(breakPosition) != true && unresolvedBreaks?.Contains(breakPosition) != true
                    && !ContinuesBeforeBreak(flow, position, baseIndex + pageIndex)
                    && FindSegmentAnchor(children, stripSize, writingDirection, position) is { } found
                    && (found.StartAfterEmptyRest is not { } startAfterEmptyRest || pageIndex >= breaks.Count || startAfterEmptyRest < GetInnerBreakPosition(flow, breaks[pageIndex].Position, baseIndex + pageIndex + 1) - BreakAnchorEpsilon)
                    && (found.IsInColumns ? ResolveColumnAnchor(found, flow, children, stripSize, writingDirection, baseIndex + pageIndex) : found) is { } anchor
                    ? anchor
                    : null;
            }

            // The first page of another inline size whose content after its break cannot be found in a strip of its inline size and
            // that has a break after that content (see FindCarriedEnd), before a page that may end the segment, or null
            PageSplit? FindPageSplit()
            {
                var pageIndex = 0;
                foreach (var (_, selection, hasContent) in sequence)
                {
                    if (!hasContent)
                        continue;

                    if (IsPageOfAnotherInlineSize(pageIndex, GetPageGeometry(geometries, selection).LayoutAreaSize))
                    {
                        if (FindPageAnchor(pageIndex) is { } anchor)
                        {
                            if (!anchor.IsInRows && anchor.ColumnContent?.IsInRows != true)
                                return null;
                        }
                        else
                        {
                            var start = breaks[pageIndex - 1].Position;
                            var end = pageIndex < breaks.Count ? breaks[pageIndex].Position : flow.ContentEnd;
                            if (FindCarriedEnd(flow, children, stripSize, writingDirection, start, end, failedSplits, rejectedBreaks) is { } position)
                                return new PageSplit(pageIndex, start, position);
                        }
                    }

                    pageIndex++;
                }

                return null;
            }

            // The pages of the absolutely positioned boxes placed at their position (before the slicer places the fragments of the
            // strip in the pages)
            List<(BoxFragment Box, int Index, double Offset)>? placedBoxPages = null;
            if (placedBoxes is not null)
            {
                placedBoxPages = new(placedBoxes.Count);
                foreach (var box in placedBoxes)
                {
                    var (boxIndex, boxOffset) = MapPlacedBox(box, writingDirection.ToLogical(box.Offset - box.RelativeOffset, icbSize, box.Size).Block);
                    placedBoxPages.Add((box, boxIndex, boxOffset));
                }
            }

            // The fragments of the strip in the page areas
            var slicer = new FragmentSlicer(flow, map, fragmentainers, writingDirection);
            var placedFragments = slicer.Slice(children, stripSize, spannerBoxes: null);
            context.ClearNestedColumnStates();

            // The page that ends the segment: the first of these pages whose content starts with the anchor (see ResolveAnchorOfPage)
            var segmentEnd = sequence.Count;
            PageSegmentStart? next = null;
            var nextIndex = int.MaxValue;
            var unresolvedIndex = int.MaxValue;
            var isSplitRejected = false;
            if (segmentEnds is not null)
            {
                foreach (var (sequenceIndex, index, candidate, areaSize, breakPosition, splitSequenceIndex) in segmentEnds)
                {
                    var anchor = candidate;
                    if (splitSequenceIndex >= 0)
                    {
                        // (the rest of a split page starts with the anchor: no content before it continues there, it would not be laid
                        // out again in the strip of the next segment)
                        if (HasContentBeforeAnchor(placedFragments[index], placedBoxPages, index, fragmentainers.Count, anchor.Box, writingDirection) || HasFloatBeforeAnchor(placedFragments, baseIndex, index, anchor) || ContinuesInPages(anchor, placedFragments, index))
                        {
                            RejectSplit();
                            isSplitRejected = true;
                            break;
                        }

                        // (the content of the split page before the break is kept, with the blank page before it: it ends where the breaker
                        // placed the end of its content, which is after its block size in the strip when a broken row grows in the page)
                        segmentEnd = splitSequenceIndex;
                        var carriedBlockSize = fragmentainers[index].Start - fragmentainers[index - 1].Start + fragmentainers[index - 1].DisplayOffset;
                        var carriedEnd = map.MapEnd(breakPosition, breaks[index - baseIndex - 2].Position);
                        if (carriedEnd.Index == index - 1)
                        {
                            carriedBlockSize = Math.Max(carriedBlockSize, carriedEnd.Offset);
                        }

                        var carriedContent = new CarriedContent(
                            (BoxFragment)BuildPageContent(index - 1, sequence[splitSequenceIndex].Selection, withFixedBoxes: false).CloneSubtree(),
                            carriedBlockSize,
                            sequence[splitSequenceIndex].Selection);
                        next = new PageSegmentStart(anchor, areaSize, sequence[segmentEnd - 1].Selection) { FixedBoxes = fixedPlacements, RepeatedSectionsDisabled = GetRepeatedSectionsDisabled(flow), BreakPosition = breakPosition, Carried = carriedContent };
                        nextIndex = index;
                        break;
                    }

                    // (a float that precedes the anchor and continues in the page, pushed to it or broken by its break, would be placed
                    // again in the strip of the next segment, before the anchor: as a break whose anchor is not the content of its
                    // page, the page may be split after that content, see FindPageSplit)
                    // (also content of the previous page that overflows a box before the anchor, e.g. a grid item of a definite block size,
                    // and the boxes after the one that the anchor overflows)
                    if (HasFloatBeforeAnchor(placedFragments, baseIndex, index, candidate) || ContinuesInPages(candidate, placedFragments, index)
                        || ((candidate.ColumnContent ?? candidate) is { IsInRows: false } start && HasContentBeforeAnchor(placedFragments[index], placedBoxPages: null, index, fragmentainers.Count, start.Box, writingDirection, inFlowOnly: true)))
                    {
                        if ((unresolvedBreaks ??= []).Add(breakPosition))
                        {
                            unresolvedIndex = Math.Min(unresolvedIndex, index);
                        }

                        continue;
                    }

                    if (candidate.IsInRows)
                    {
                        if (ResolveAnchorOfPage(candidate, placedFragments[index - 1], placedFragments[index], writingDirection) is not { } resolved)
                        {
                            if ((unresolvedBreaks ??= []).Add(breakPosition))
                            {
                                unresolvedIndex = Math.Min(unresolvedIndex, index);
                            }

                            continue;
                        }

                        anchor = resolved;
                    }
                    else if (candidate.ColumnContent is { IsInRows: true } columnContent)
                    {
                        // (a break between the rows of a container in the columns of a multi-column container, or in its only row that
                        // the break crosses: the rows are checked against the content of the pages, the columns of the container)
                        if (ResolveAnchorOfPage(columnContent, placedFragments[index - 1], placedFragments[index], writingDirection) is not { } resolved)
                        {
                            if ((unresolvedBreaks ??= []).Add(breakPosition))
                            {
                                unresolvedIndex = Math.Min(unresolvedIndex, index);
                            }

                            continue;
                        }

                        anchor = candidate with { ColumnContent = resolved };
                    }

                    // (a blank page before the page is inserted again by the next segment)
                    segmentEnd = sequenceIndex > 0 && !sequence[sequenceIndex - 1].HasContent ? sequenceIndex - 1 : sequenceIndex;
                    next = new PageSegmentStart(anchor, areaSize, sequence[segmentEnd - 1].Selection) { FixedBoxes = fixedPlacements, RepeatedSectionsDisabled = GetRepeatedSectionsDisabled(flow), BreakPosition = breakPosition };
                    nextIndex = index;
                    break;
                }
            }

            // (the split page whose rest has content before the anchor is laid out again without the split; the pages whose content
            // after the break is not the anchor of their rows, before the end of the segment, may be split after that content)
            if (isSplitRejected)
                continue;

            if (unresolvedIndex < nextIndex && split is null && splitAttempts < MaxPageSplitAttempts)
            {
                pass--;
                continue;
            }

            if (next is not null)
            {
                var finishedBoxes = GetFinishedBoxes(placedFragments, placedBoxPages, baseIndex, nextIndex, fragmentainers.Count, segment?.FinishedBoxes, out var continued);
                if (next.Anchor.GetAllFinishedAfter() is { } finishedAfter)
                {
                    finishedBoxes = finishedBoxes is null ? finishedAfter : [.. finishedBoxes, .. finishedAfter];
                }

                var precedingBlockSize = segment?.PrecedingBlockSize ?? 0;
                foreach (var (_, selection, hasContent) in sequence.Take(segmentEnd))
                {
                    precedingBlockSize += hasContent ? writingDirection.ToLogical(GetPageGeometry(geometries, selection).LayoutAreaSize).Block : 0;
                }

                next = next with
                {
                    FinishedBoxes = finishedBoxes,
                    ContinuedBoxes = continued is null ? null : GetContinuedContent(flow, continued, nextIndex, writingDirection),
                    OutOfFlowOffsets = FindOutOfFlowOffsets(flow, map, blockSizes, continued, nextIndex - (next.Carried is null ? 0 : 1)),
                    PrecedingBlockSize = precedingBlockSize,
                };
            }

            // The fragments of a content page (by its index in the fragmentainers): the fragments of the strip, the absolutely
            // positioned boxes of the initial containing block at their position, and the boxes fixed to the viewport
            BoxFragment BuildPageContent(int index, PageSelection selection, bool withFixedBoxes)
            {
                var areaSize = GetPageGeometry(geometries, selection).LayoutAreaSize;
                var builder = new FragmentBuilder(writingDirection);

                // (the first page of the segment starts with the content kept from the previous segment, see CarriedContent)
                if (index == baseIndex && carried is not null)
                {
                    foreach (var child in ((BoxFragment)carried.Content.CloneSubtree()).ChildrenSpan)
                    {
                        builder.AddChild(child, writingDirection.ToLogical(child.Offset - (child is BoxFragment childBox ? childBox.RelativeOffset : default), areaSize, child.Size));
                    }
                }

                foreach (var (fragment, offset) in placedFragments[index])
                {
                    builder.AddChild(fragment, offset);
                }

                // The absolutely positioned boxes of the initial containing block at their static position or anchored are on
                // the page where the content at their position is, unbroken
                if (placedBoxPages is not null)
                {
                    foreach (var (box, boxIndex, offset) in placedBoxPages)
                    {
                        var logical = writingDirection.ToLogical(box.Offset - box.RelativeOffset, stripIcbSize, box.Size);
                        if (Math.Clamp(boxIndex, 0, fragmentainers.Count - 1) == index)
                        {
                            builder.AddChild(box, new LogicalOffset(logical.Inline, boxIndex == index ? offset : logical.Block - fragmentainers[index].Start + fragmentainers[index].DisplayOffset));
                        }
                    }
                }

                // https://drafts.csswg.org/css-position-3/#fixed-pos: "the box is positioned relative to the page area of each
                // page" and repeated on every page
                if (withFixedBoxes && fixedPlacements is not null)
                {
                    foreach (var (box, logical) in fixedPlacements)
                    {
                        builder.AddChild(pages.Count == 0 ? box : box.CloneSubtree(isRepeated: true), logical);
                    }
                }

                return new BoxFragment(viewport, areaSize, default, default, default, builder.Build(areaSize));
            }

            // (before the content of the pages is created: the fixed boxes and the table headers are copied to each page)
            if (_printSession!.Options.MaxPages is { } maxPages && pages.Count + segmentEnd > maxPages)
                throw new InvalidOperationException($"The document has more than {maxPages.ToString(CultureInfo.InvariantCulture)} pages.");

            contentIndex = 0;
            var interruptCheck = Scripting.RunningScript.InterruptCheck;
            for (var sequenceIndex = 0; sequenceIndex < segmentEnd; sequenceIndex++)
            {
                interruptCheck?.Invoke();
                var (_, selection, hasContent) = sequence[sequenceIndex];
                var geometry = GetPageGeometry(geometries, selection);
                var areaSize = geometry.LayoutAreaSize;
                BoxFragment content;
                if (hasContent)
                {
                    content = BuildPageContent(baseIndex + contentIndex, selection, withFixedBoxes: true);
                    contentIndex++;
                }
                else
                {
                    content = new BoxFragment(viewport, areaSize, default, default, default, children: null);
                }

                // (the fragments of a segment followed by another one are copied: the layout of the next strip may return and move
                // the fragments that are laid out the same way)
                if (next is not null)
                {
                    content = (BoxFragment)content.CloneSubtree();
                }

                pages.Add(new LayoutPage
                {
                    Index = pages.Count,
                    Name = selection.Name,
                    IsBlank = !hasContent,
                    IsLeft = selection.IsLeft,
                    Geometry = geometry,
                    Content = content,
                });
                selections.Add(selection);
            }

            return next;
        }

        HashSet<ContainerBox>? GetContinuedBoxes() => segment?.ContinuedBoxes is { } boxes ? [.. boxes.Keys] : null;
    }

    /// <summary>
    /// Returns whether an absolutely positioned box of the initial containing block is at a position of the content (its static
    /// position, or the position of its anchor), else its insets place it in the initial containing block.
    /// </summary>
    private static bool FollowsContent(BoxFragment box)
    {
        var anchor = box.Box.Style.Layout.Anchor;
        return PageBreakRules.IsAtStaticBlockPosition(box) || box.Box.Style.PositionBaseStyle is not null || anchor.UsesAnchorFunctions
            || anchor.PositionArea is not null || anchor.PositionAnchor is PositionAnchorKind.Auto or PositionAnchorKind.Name or PositionAnchorKind.MatchParent;
    }

    /// <summary>
    /// Returns the offsets from the start of the next segment of the absolutely positioned boxes of a strip that its content does
    /// not move (see <see cref="ResumedOutOfFlow.StartOffsets"/>), or null.
    /// </summary>
    /// <param name="continued">The boxes that start before the next segment and continue in it.</param>
    /// <param name="nextIndex">The index of the fragmentainer of the first page of the next segment.</param>
    private static Dictionary<ContainerBox, double>? FindOutOfFlowOffsets(FragmentationFlow flow, FlowMap map, List<double> blockSizes, HashSet<ContainerBox>? continued, int nextIndex)
    {
        Dictionary<ContainerBox, double>? result = null;
        foreach (var item in flow.OutOfFlowItems ?? [])
        {
            if (item is not { Box: { } box, Map: not null, OutOfFlow: { } placement })
                continue;

            // (a box that the insets place from the block-start edge of a containing block that starts before the segment)
            var isInStartedBlock = !placement.IsPlacedInContent && placement.EndRatio == 0 && !FollowsContent(box)
                && (placement.Owner is null ? map : placement.Owner.Map)?.Map(placement.ContainerStart).Index < nextIndex;
            if (!isInStartedBlock && continued?.Contains(box.Box) != true)
                continue;

            var offset = placement.StartOffset;
            for (var i = nextIndex; i < placement.StartIndex; i++)
            {
                offset += blockSizes[Math.Min(i, blockSizes.Count - 1)];
            }

            for (var i = placement.StartIndex; i < nextIndex; i++)
            {
                offset -= blockSizes[i];
            }

            (result ??= [])[box.Box] = offset;
        }

        return result;
    }

    /// <summary>
    /// Returns the offsets of the absolutely positioned boxes of the strip of a segment that its content does not move: the ones
    /// found in the strip of the previous segment, and the boxes that the insets place in the initial containing block (which the
    /// previous strip may not have fragmented apart), or null.
    /// </summary>
    private static Dictionary<ContainerBox, double>? GetOutOfFlowOffsets(PageSegmentStart segment, FragmentationFlow flow)
    {
        Dictionary<ContainerBox, double>? result = null;
        foreach (var item in flow.OutOfFlowItems ?? [])
        {
            if (item is { Box: { } box, OutOfFlow.Container.Box.Kind: ContainerBoxKind.Viewport } && !FollowsContent(box) && segment.OutOfFlowOffsets?.ContainsKey(box.Box) != true)
            {
                (result ??= segment.OutOfFlowOffsets is { } offsets ? new(offsets) : [])[box.Box] = item.Start - segment.PrecedingBlockSize;
            }
        }

        return result ?? segment.OutOfFlowOffsets;
    }

    /// <summary>Returns the part of the content of the absolutely positioned boxes broken by the start of the next segment that is before it (see <see cref="ContinuedBox"/>).</summary>
    private static Dictionary<ContainerBox, ContinuedBox> GetContinuedContent(FragmentationFlow flow, HashSet<ContainerBox> continued, int nextIndex, WritingDirection writingDirection)
    {
        var result = new Dictionary<ContainerBox, ContinuedBox>(continued.Count);
        foreach (var box in continued)
        {
            result[box] = default;
        }

        foreach (var item in flow.OutOfFlowItems ?? [])
        {
            if (item is { Box: { } box, Map: not null } && result.ContainsKey(box.Box))
            {
                result[box.Box] = MeasureContinuedBox(item, box, nextIndex, writingDirection);
            }
        }

        return result;
    }

    /// <summary>Returns whether the absolutely positioned boxes that continue in a segment have the same content before it in its strip as in the one of the previous segment.</summary>
    private static bool ContinueFromSamePosition(FragmentationFlow flow, Dictionary<ContainerBox, ContinuedBox> continued, int baseIndex, WritingDirection writingDirection)
    {
        var items = new Dictionary<ContainerBox, ParallelItem>();
        foreach (var item in flow.OutOfFlowItems ?? [])
        {
            if (item is { Box: { } box, Map: not null })
            {
                items[box.Box] = item;
            }
        }

        foreach (var (continuedBox, previous) in continued)
        {
            if (previous == default)
                continue;

            if (!items.TryGetValue(continuedBox, out var item) || item.Box is not { } box)
                return false;

            if (double.IsNaN(previous.Consumed))
                continue;

            var current = MeasureContinuedBox(item, box, baseIndex, writingDirection);
            if (double.IsPositiveInfinity(previous.Consumed) ? !double.IsPositiveInfinity(current.Consumed)
                : !(Math.Abs(current.Consumed - previous.Consumed) <= BreakAnchorEpsilon && Math.Abs(current.InlineSize - previous.InlineSize) <= BreakAnchorEpsilon && Math.Abs(current.ContentSize - previous.ContentSize) <= BreakAnchorEpsilon))
            {
                return false;
            }
        }

        return true;
    }

    private static ContinuedBox MeasureContinuedBox(ParallelItem item, BoxFragment box, int index, WritingDirection writingDirection)
    {
        // (the content of a multi-column container and monolithic content continue from the block size used before the break)
        var consumed = item.Nested is not null || (item.Flow.Candidates.Count == 0 && item.Flow.Groups is null) ? double.NaN
            : item.Map!.GetRange(index) is not { Start: var start } || start >= item.Flow.ContentEnd - BreakAnchorEpsilon ? double.PositiveInfinity
            : start - item.Start;
        return new ContinuedBox(consumed, writingDirection.ToLogical(box.Size).Inline, item.Flow.ContentEnd - item.Start);
    }

    /// <summary>
    /// Returns the first possible break of the strip in a page of another inline size (after its break, at
    /// <paramref name="start"/>, and before its end) whose content after it can be found again in a strip of another inline size
    /// and starts the rest of the page (see <see cref="IsCarriedEnd"/>), or null: the content of the page before that break (the
    /// content after the break of the page, which cannot be laid out again in its page area) keeps the layout of the strip (see
    /// <see cref="CarriedContent"/>).
    /// </summary>
    private static double? FindCarriedEnd(FragmentationFlow flow, Fragment[] children, PhysicalSize stripSize, WritingDirection writingDirection, double start, double end, HashSet<double>? failedSplits, HashSet<double>? rejectedBreaks)
    {
        foreach (ref readonly var candidate in flow.Candidates)
        {
            var position = candidate.Position;
            if (position <= start + BreakAnchorEpsilon)
                continue;

            if (position >= end - BreakAnchorEpsilon)
                break;

            if (failedSplits?.Contains(position) != true && rejectedBreaks?.Contains(position) != true && IsCarriedEnd(flow, children, stripSize, writingDirection, position))
                return position;
        }

        return null;
    }

    /// <summary>
    /// Returns whether the content after a position of the strip is a box of the block flow of the root element or a line box of
    /// a block container of that block flow (see <see cref="FindBreakAnchor"/>), outside of the parallel flows: the content
    /// before it ends there, whatever the inline size. Not the content that overflows a box that ends before the position: it
    /// breaks at other positions than the content after that box (see <see cref="GetInnerBreakPosition"/>).
    /// </summary>
    private static bool IsCarriedEnd(FragmentationFlow flow, Fragment[] children, PhysicalSize stripSize, WritingDirection writingDirection, double position)
    {
        return !CrossesParallelFlow(flow, position)
            && flow.Groups?.Exists(group => group.Start < position - BreakAnchorEpsilon && group.Items.Exists(item => item.HasContentAfter(position + BreakAnchorEpsilon))) != true
            && FindSegmentAnchor(children, stripSize, writingDirection, position) is { SliceOffset: null, IsInRows: false, IsInColumns: false, Items: null, Container: null, FinishedAfter: null };
    }

    /// <summary>
    /// Returns the floats and the absolutely positioned boxes that are printed in the pages before a segment, none of them in its
    /// pages, with the ones of the previous segments: as in Blink, where the content after a break continues from the break, the
    /// strip of the segment does not place them (it would print them again, and place the content after the break beside the
    /// floats, see <see cref="LayoutContext.FinishedBoxes"/>).
    /// </summary>
    /// <param name="placedFragments">The fragments of the pages of the strip, by index of fragmentainer.</param>
    /// <param name="placedBoxPages">The absolutely positioned boxes of the initial containing block placed in one page, with the index of its fragmentainer.</param>
    /// <param name="baseIndex">The index of the fragmentainer of the first page of the strip (the content before it is printed by the previous segments).</param>
    /// <param name="nextIndex">The index of the fragmentainer of the first page of the segment.</param>
    /// <param name="previous">The boxes of the previous segments, which the strip did not place.</param>
    /// <param name="continued">The absolutely positioned boxes that are in the pages before the segment and in its pages, or null.</param>
    private static HashSet<ContainerBox>? GetFinishedBoxes(List<FragmentSlicer.PlacedFragment>[] placedFragments, List<(BoxFragment Box, int Index, double Offset)>? placedBoxPages, int baseIndex, int nextIndex, int fragmentainerCount, HashSet<ContainerBox>? previous, out HashSet<ContainerBox>? continued)
    {
        HashSet<ContainerBox>? continuedBoxes = null;
        HashSet<ContainerBox>? result = previous is null ? null : [.. previous];
        VisitPages(baseIndex, nextIndex, add: true);

        // (not a box that continues in the pages of the segment)
        if (result is { Count: > 0 })
        {
            VisitPages(Math.Max(0, nextIndex), int.MaxValue, add: false);
        }

        continued = continuedBoxes;
        return result is { Count: > 0 } ? result : null;

        void VisitPages(int first, int end, bool add)
        {
            for (var index = first; index < end && index < placedFragments.Length; index++)
            {
                foreach (var (fragment, _) in placedFragments[index])
                {
                    Visit(fragment, add);
                }
            }

            foreach (var (box, boxIndex, _) in placedBoxPages ?? [])
            {
                if (Math.Clamp(boxIndex, 0, fragmentainerCount - 1) is var index && index >= first && index < end)
                {
                    Visit(box, add);
                }
            }
        }

        void Visit(Fragment fragment, bool add)
        {
            // (the fragments are visited with a stack instead of a recursion: the tree may be deeper than the stack allows)
            var pending = new Stack<Fragment>();
            pending.Push(fragment);
            while (pending.TryPop(out var current))
            {
                if (current is not BoxFragment box)
                    continue;

                if (box.Box is { IsOutOfFlow: true, Style.Layout.IsFloating: true } floatBox)
                {
                    // (a float is printed once wherever it is in the tree: a float after the content that starts the segment is before
                    // the break when that content overflows a box before the float)
                    if (add)
                    {
                        (result ??= []).Add(floatBox);
                    }
                    else
                    {
                        result?.Remove(floatBox);
                    }
                }
                else if (box.Box.IsOutOfFlow && PositionedLayout.IsAbsolutelyPositioned(box.Box) && !box.Box.IsFixedToViewport)
                {
                    // (an absolutely positioned box is printed once wherever it is in the tree: its insets may place it in a page
                    // before the content that precedes it)
                    if (add)
                    {
                        (result ??= []).Add(box.Box);
                    }
                    else if (result?.Remove(box.Box) == true)
                    {
                        (continuedBoxes ??= []).Add(box.Box);
                    }
                }

                foreach (var child in box.ChildrenSpan)
                {
                    pending.Push(child);
                }
            }
        }
    }

    /// <summary>
    /// Returns whether the fragments of a page have a float that the strip of a segment that starts with the page would not place
    /// there: a float that precedes the content that starts the page in the tree order (it is pushed to the page, see
    /// <see cref="FloatPusher"/>, or continues in it), or a float that starts in a previous page and continues in the page (e.g. a
    /// float of the inline content that the page continues, or a float after the box that the content of the page overflows). The
    /// other floats are placed again in the strip of the segment (see <see cref="LayoutContext.InlineResumes"/>).
    /// </summary>
    /// <param name="placedFragments">The fragments of the pages of the strip, by index of fragmentainer.</param>
    /// <param name="baseIndex">The index of the fragmentainer of the first page of the strip.</param>
    /// <param name="index">The index of the fragmentainer of the page.</param>
    /// <param name="anchor">The content that starts the page.</param>
    private static bool HasFloatBeforeAnchor(List<FragmentSlicer.PlacedFragment>[] placedFragments, int baseIndex, int index, BreakAnchor anchor)
    {
        // (a page that starts inside a multi-column container starts with the content of its first column)
        var start = (anchor.ColumnContent ?? anchor).Box;
        var ancestors = new HashSet<ContainerBox>();
        for (var box = start.Parent; box is not null; box = box.Parent)
        {
            ancestors.Add(box);
        }

        HashSet<ContainerBox>? floats = null;
        if (VisitFloats(placedFragments[index], floatBox =>
            {
                // (the footer of a table is repeated in the pages)
                if (!IsInTableFooter(floatBox))
                {
                    (floats ??= []).Add(floatBox);
                }

                return !ancestors.Contains(floatBox) && IsBeforeInTreeOrder(floatBox, start);
            }))
        {
            return true;
        }

        if (floats is not null)
        {
            for (var i = baseIndex; i < index; i++)
            {
                if (VisitFloats(placedFragments[i], floats.Contains))
                    return true;
            }
        }

        return false;

        static bool IsInTableFooter(ContainerBox box)
        {
            for (var ancestor = box.Parent; ancestor is not null; ancestor = ancestor.Parent)
            {
                if (ancestor.Display.Internal == DisplayInternal.TableFooterGroup)
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Returns whether a float starts before a position of the strip of a segment, other than the ones that the pages before the
    /// segment print (<paramref name="finished"/>), and than the ones of the headers and of the footers of the tables, repeated in the pages.
    /// </summary>
    private static bool HasFloatBefore(ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection, double position, HashSet<ContainerBox>? finished)
    {
        // (the fragments are visited with a stack instead of a recursion: the tree may be deeper than the stack allows)
        var pending = new Stack<(BoxFragment Box, double Top)>();
        Push(children, stripSize, parentTop: 0);
        while (pending.TryPop(out var current))
        {
            if (current.Box.Box is { IsOutOfFlow: true, Style.Layout.IsFloating: true } floatBox && current.Top < position - BreakAnchorEpsilon && finished?.Contains(floatBox) != true)
                return true;

            Push(current.Box.ChildrenSpan, current.Box.Size, current.Top);
        }

        return false;

        void Push(ReadOnlySpan<Fragment> fragments, PhysicalSize parentSize, double parentTop)
        {
            foreach (var fragment in fragments)
            {
                if (fragment is BoxFragment { Box.Display.Internal: not (DisplayInternal.TableHeaderGroup or DisplayInternal.TableFooterGroup) } box)
                {
                    pending.Push((box, FragmentationFlow.GetBlockRange(box, parentSize, writingDirection, parentTop).Top));
                }
            }
        }
    }

    /// <summary>Calls a function with the floats of the fragments of a page until it returns true, and returns whether it did.</summary>
    private static bool VisitFloats(List<FragmentSlicer.PlacedFragment> page, Func<ContainerBox, bool> visit)
    {
        // (the fragments are visited with a stack instead of a recursion: the tree may be deeper than the stack allows)
        var pending = new Stack<Fragment>();
        foreach (var (fragment, _) in page)
        {
            pending.Push(fragment);
        }

        while (pending.TryPop(out var current))
        {
            if (current is not BoxFragment box)
                continue;

            if (box.Box is { IsOutOfFlow: true, Style.Layout.IsFloating: true } floatBox && visit(floatBox))
                return true;

            foreach (var child in box.ChildrenSpan)
            {
                pending.Push(child);
            }
        }

        return false;
    }

    /// <summary>
    /// Returns whether the fragments of a page have content that is before a box in the tree order (other than its ancestors):
    /// the content of the previous page that continues in it (e.g. an absolutely positioned box, a float), which a strip laid out
    /// from that box does not have.
    /// </summary>
    /// <param name="inFlowOnly">Whether to ignore the out-of-flow boxes, and the boxes that paint nothing in the page (e.g. the empty rest of a box, see <see cref="IsEmptyAfter"/>).</param>
    private static bool HasContentBeforeAnchor(List<FragmentSlicer.PlacedFragment> page, List<(BoxFragment Box, int Index, double Offset)>? placedBoxPages, int index, int fragmentainerCount, ContainerBox anchor, WritingDirection writingDirection, bool inFlowOnly = false)
    {
        var ancestors = new HashSet<ContainerBox>();
        for (var box = anchor.Parent; box is not null; box = box.Parent)
        {
            ancestors.Add(box);
        }

        foreach (var (fragment, _) in page)
        {
            if (IsBefore(fragment))
                return true;
        }

        if (placedBoxPages is not null)
        {
            foreach (var (box, boxIndex, _) in placedBoxPages)
            {
                if (Math.Clamp(boxIndex, 0, fragmentainerCount - 1) == index && IsBefore(box))
                    return true;
            }
        }

        return false;

        bool IsBefore(Fragment fragment)
        {
            if (fragment is not BoxFragment box || ReferenceEquals(box.Box, anchor))
                return false;

            if (!ancestors.Contains(box.Box))
                return (!inFlowOnly || (!box.Box.IsOutOfFlow && HasInFlowContent(box, writingDirection))) && IsBeforeInTreeOrder(box.Box, anchor);

            foreach (var child in box.ChildrenSpan)
            {
                if (IsBefore(child))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Returns whether content before a break of the strip continues in the page after it: a parallel flow that ends before the
    /// break in the strip (the cells of a table row, the items of a grid row or of a flex line) ends in the page or after it, its
    /// own breaks being before the break of the strip (e.g. its lines do not fill the pages). The content after the break does
    /// not start that page: it is not laid out again in another inline size from there. The parallel flows nested in the items
    /// are checked too: the item of a nested grid may end after the item that contains it (e.g. a paragraph beside a block in
    /// a grid item).
    /// </summary>
    private static bool ContinuesBeforeBreak(FragmentationFlow flow, double position, int index)
    {
        if (flow.Groups is not { } groups)
            return false;

        foreach (var group in groups)
        {
            // (a row without block size at the position, whose items have contents that overflow them, may start before the break:
            // its contents are in the previous pages too)
            var startsAtPosition = group.Start >= position - BreakAnchorEpsilon;
            if (startsAtPosition && (group.Start > position + BreakAnchorEpsilon || group.TrackEnds[^1] > position + BreakAnchorEpsilon))
                continue;

            foreach (var item in group.Items)
            {
                if (item.End > position + BreakAnchorEpsilon)
                    continue;

                if (startsAtPosition)
                {
                    if (item.HasOverflowBefore(index))
                        return true;

                    continue;
                }

                // (not a box whose block size does not follow its contents, alone in its track, whose contents continue after the
                // position: they break there, see GetInnerBreakPosition, e.g. a body as tall as the page area of the first page
                // whose content overflows it; its own parallel flows are checked)
                if (item.IsDefiniteBox && item.GetContentEnd() > position + BreakAnchorEpsilon && item.StartTrack == item.EndTrack
                    && group.StartingItems is { } starting && item.StartTrack < starting.Length && starting[item.StartTrack].Count == 1)
                {
                    if (ContinuesBeforeBreak(item.Flow, position, index))
                        return true;

                    continue;
                }

                // (not an empty item without contents, e.g. an empty paragraph in a column flex container between two forced breaks,
                // placed in the page after the second one, see ColumnBreaker: there is nothing of it to lay out again)
                if (item.End - item.Start <= BreakAnchorEpsilon && item.Flow.ContentEnd <= item.End + BreakAnchorEpsilon && item.Flow.Candidates.Count == 0 && item.Flow.Groups is null)
                    continue;

                if (item.EndIndex >= index || ContinuesBeforeBreak(item.Flow, position, index))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the position of the strip where the content of a page starts, when its break is after the end of the content of a
    /// parallel flow that contains it (see <see cref="ParallelItem"/>): the flow of the container breaks at the end of the
    /// fragmentainer, the flow of the item before it (e.g. at a forced break, or between two lines), and the page starts with
    /// the content of the item after that break. This is the case of the contents of a box whose block size does not follow
    /// them (e.g. a root element as tall as the page area of the first page), and of an item of a column flex container. The
    /// items of a row (table cells, grid items, items of a flex line) keep the layout of the strip: the break of a track with
    /// several items is kept. Else the position of the break.
    /// </summary>
    private static double GetInnerBreakPosition(FragmentationFlow flow, double position, int index)
    {
        if (flow.Groups is not { } groups)
            return position;

        foreach (var group in groups)
        {
            ParallelItem? breakItem = null;
            var count = 0;
            foreach (var item in group.Items)
            {
                // (also a box whose block size does not follow its contents that ends before the break while its contents continue
                // after it, e.g. a body as tall as the page area of the first page followed by its block-end margin; and an item whose
                // contents break before its end for the page, e.g. at a forced break, while the flow of the container breaks at its
                // end, after the item: the contents of the page are shorter than the page, e.g. the body of a root element that is a
                // column flex container)
                // (also a box without block size at the break, e.g. a block with height: 0: the flow of the container ends with it)
                if ((item.Start < position - BreakAnchorEpsilon || (item.Start <= position + BreakAnchorEpsilon && item.End <= position + BreakAnchorEpsilon && item.HasContentAfter(position + BreakAnchorEpsilon)))
                    && (item.End >= position - BreakAnchorEpsilon || item.HasContentAfter(position + BreakAnchorEpsilon)
                    || (item.Map?.GetRange(index) is { Start: var itemStart } && itemStart > item.Start + BreakAnchorEpsilon && itemStart < position - BreakAnchorEpsilon)))
                {
                    breakItem = item;
                    count++;
                }
            }

            // (an item alone in its track: the items of a row keep the layout of the strip, even after the end of the other ones)
            if (count != 1 || breakItem!.StartTrack != breakItem.EndTrack || group.StartingItems is not { } starting || breakItem.StartTrack >= starting.Length || starting[breakItem.StartTrack].Count != 1)
                continue;

            // (the contents that overflow the box break after its end, where the flow of the container breaks: a root element as
            // tall as the page area of the first page overflowed by the content of several pages. The contents of the item may
            // be parallel flows too, e.g. a body as tall as the root element, whose margins make it overflow the root: their
            // contents break before)
            // The item may also break after the break of the flow of the container, at the end of a truncated margin that contains it
            // (a forced break after a block whose block-end margin ends after the end of the fragmentainer, or a break between two
            // blocks whose margins are truncated, the first one ending at the end of the fragmentainer), or at its own start (a
            // forced break after empty boxes whose margins collapse with the start of the box, see ColumnBreaker.GetForcedBreakBefore:
            // the first range of the map starts at negative infinity, a range that starts at the start of the item follows a break)
            var start = breakItem.Map?.GetRange(index) is { Start: var rangeStart } && rangeStart > breakItem.Start - BreakAnchorEpsilon
                && (rangeStart < position - BreakAnchorEpsilon || (breakItem.End <= position + BreakAnchorEpsilon && (breakItem.IsDefiniteBox || breakItem.HasContentAfter(position + BreakAnchorEpsilon)))
                    || (rangeStart > position && (breakItem.Flow.GetGapStart(rangeStart) <= position + BreakAnchorEpsilon || IsBreakAfterTruncatedMargins(breakItem.Flow, rangeStart, position)))) ? rangeStart : position;
            var inner = GetInnerBreakPosition(breakItem.Flow, start, index);
            if (Math.Abs(inner - position) > BreakAnchorEpsilon)
                return inner;
        }

        return position;
    }

    /// <summary>
    /// Returns whether a flow has a break between two boxes at a position whose margins are truncated (the space before it is made
    /// of their margins), and whose content before it ends at another position, or before it.
    /// </summary>
    private static bool IsBreakAfterTruncatedMargins(FragmentationFlow flow, double position, double contentEnd)
    {
        foreach (ref readonly var candidate in flow.Candidates)
        {
            if (candidate.Position > position + BreakAnchorEpsilon)
                break;

            if (candidate.Position >= position - BreakAnchorEpsilon && double.IsNaN(candidate.RangeEnd) && candidate.IsBetweenMargins && candidate.ContentEnd <= contentEnd + BreakAnchorEpsilon)
                return true;
        }

        return false;
    }

    /// <summary>The number of layouts of a strip that move the content after the break of the items of a broken row to the same position (see <see cref="MeasureRowBreak"/>).</summary>
    private const int MaxRowAlignmentPasses = 4;

    /// <summary>
    /// Returns the containers whose flex lines or rows depend on the inline size and whose items after a break start a new flex
    /// line or row in the strip of a segment (see <see cref="LayoutContext.RowResumes"/>): the container of the anchor, and the
    /// containers of the rows broken in the items of a broken row (see <see cref="BreakAnchor.NestedRows"/>), or null.
    /// </summary>
    private static Dictionary<ContainerBox, RowResume>? GetRowResumes(BreakAnchor anchor)
    {
        if (anchor.ColumnContent is { } content)
            return GetRowResumes(content);

        Dictionary<ContainerBox, RowResume>? resumes = null;
        Add(anchor);
        if (anchor.NestedRows is { } nestedRows)
        {
            foreach (var nestedRow in nestedRows)
            {
                Add(nestedRow);
            }
        }

        return resumes;

        void Add(BreakAnchor row)
        {
            if (row is { Container: { } container } && (row.Following is not null || row.RowItems is not null) && (IsFlexLineContainer(container) || IsAutoRepeatGridContainer(container)))
            {
                (resumes ??= [])[container] = new RowResume(row.Following ?? [], row.RowItems) { Preceding = row.Preceding };
            }
        }
    }

    /// <summary>Returns the items of a broken row and of the rows broken in its items (see <see cref="LayoutContext.ResumedRowItems"/>).</summary>
    private static HashSet<ContainerBox>? GetResumedRowItems(BreakAnchor anchor)
    {
        if (anchor.NestedRows is not { } nestedRows)
            return anchor.RowItems;

        var items = new HashSet<ContainerBox>(anchor.RowItems ?? []);
        foreach (var nestedRow in nestedRows)
        {
            items.UnionWith(nestedRow.RowItems ?? []);
        }

        return items;
    }

    /// <summary>Returns the block containers whose line boxes start at a position of their inline content in the strip of a segment (see <see cref="LayoutContext.InlineResumes"/>), or null.</summary>
    private static Dictionary<ContainerBox, InlineResume>? GetInlineResumes(BreakAnchor anchor)
    {
        if (anchor.Resume is { } resume)
            return new() { [anchor.Box] = resume };

        if (anchor.ColumnContent is { } content)
            return GetInlineResumes(content);

        Dictionary<ContainerBox, InlineResume>? resumes = null;
        if (anchor.Items is { } items)
        {
            foreach (var item in items)
            {
                if (item.Resume is { } itemResume)
                {
                    (resumes ??= [])[item.Box] = itemResume;
                }
            }
        }

        return resumes;
    }

    /// <summary>Returns whether the header and the footer of the tables of a flow are not repeated (see <see cref="PageSegmentStart.RepeatedSectionsDisabled"/>), or null.</summary>
    private static Dictionary<ContainerBox, (bool IsHeaderDisabled, bool IsFooterDisabled)>? GetRepeatedSectionsDisabled(FragmentationFlow flow)
    {
        if (flow.AllRepeatedSections is not { Count: > 0 } repeatedSections)
            return null;

        var result = new Dictionary<ContainerBox, (bool IsHeaderDisabled, bool IsFooterDisabled)>(repeatedSections.Count);
        foreach (var (tableGrid, sections) in repeatedSections)
        {
            result[tableGrid.Box] = (sections.IsHeaderDisabled, sections.IsFooterDisabled);
        }

        return result;
    }

    /// <summary>Returns the first fragment of a box in the strip and its block-start border edge (in the block axis of the strip), or null.</summary>
    private static (BoxFragment Fragment, double Top)? FindBoxFragment(ReadOnlySpan<Fragment> children, PhysicalSize parentSize, WritingDirection writingDirection, ContainerBox box, double parentTop)
    {
        foreach (var child in children)
        {
            if (child is not BoxFragment childBox)
                continue;

            var (top, _, _) = FragmentationFlow.GetBlockRange(child, parentSize, writingDirection, parentTop);
            if (ReferenceEquals(childBox.Box, box))
                return (childBox, top);

            if (!childBox.Box.IsOutOfFlow && childBox.WritingDirection.BlockStart == writingDirection.BlockStart && FindBoxFragment(childBox.ChildrenSpan, childBox.Size, writingDirection, box, top) is { } result)
                return result;
        }

        return null;
    }

    /// <summary>
    /// Returns the block-start border edge of a box in the strip (see <see cref="FindBoxFragment"/>), and the block-end edge of
    /// the in-flow boxes before it in its parent: of their content when their rest paints nothing (see <see cref="IsEmptyAfter"/>),
    /// else of their border box. Null when the box is not in the strip.
    /// </summary>
    private static (double Top, double PrecedingEnd)? FindBoxAfterContent(ReadOnlySpan<Fragment> children, PhysicalSize parentSize, WritingDirection writingDirection, ContainerBox box, double parentTop)
    {
        var precedingEnd = double.NegativeInfinity;
        foreach (var child in children)
        {
            var (top, bottom, _) = FragmentationFlow.GetBlockRange(child, parentSize, writingDirection, parentTop);
            if (child is not BoxFragment childBox)
            {
                precedingEnd = Math.Max(precedingEnd, bottom);
                continue;
            }

            if (ReferenceEquals(childBox.Box, box))
                return (top, precedingEnd);

            if (childBox.Box.IsOutOfFlow || childBox.Box.IsOutsideMarker)
                continue;

            if (childBox.WritingDirection.BlockStart == writingDirection.BlockStart && FindBoxAfterContent(childBox.ChildrenSpan, childBox.Size, writingDirection, box, top) is { } result)
                return result;

            precedingEnd = Math.Max(precedingEnd, IsEmptyAfter(childBox, writingDirection, top, double.PositiveInfinity) ? GetSubtreeBlockEnd(childBox, writingDirection, top, top) : bottom);
        }

        return null;
    }

    /// <summary>
    /// Returns the position in the strip where the content of a segment starts (see <see cref="BreakAnchor"/>): the block-start
    /// border edge of the anchor box, offset by the break, but not before the end of the content of the boxes before it whose
    /// empty rest the break crosses (see <see cref="BreakAnchor.StartAfterEmptyRest"/>: their content may end later in another
    /// inline size); or, at a break between the rows of a container, the block-start edge
    /// of its first child after the break offset by the break, but not before the end of its children before the break (they
    /// may end later in another inline size, e.g. with another alignment). Null when the anchor is not in the strip, or when the
    /// content before it hides its start.
    /// </summary>
    private static double? FindSegmentStart(ReadOnlySpan<Fragment> children, PhysicalSize parentSize, WritingDirection writingDirection, BreakAnchor anchor)
    {
        if (anchor.Container is null || anchor.Following is null)
        {
            if (anchor.StartAfterEmptyRest is null)
                return FindBoxFragment(children, parentSize, writingDirection, anchor.Box, parentTop: 0) is var (_, top) ? top + anchor.Offset : null;

            // (a break that crosses the empty rest of the boxes before the anchor box: their content may end later in another
            // inline size, and it is in the previous page, so the content starts after it, but not after the start of the anchor
            // box: the content that overflows a box of a fixed size into the anchor box does not hide the anchor box)
            return FindBoxAfterContent(children, parentSize, writingDirection, anchor.Box, parentTop: 0) is var (anchorTop, precedingEnd) ? Math.Max(Math.Min(precedingEnd, anchorTop), anchorTop + anchor.Offset) : null;
        }

        if (FindBoxFragment(children, parentSize, writingDirection, anchor.Container, parentTop: 0) is not var (container, containerTop))
            return null;

        var firstTop = double.PositiveInfinity;
        var previousEnd = double.NegativeInfinity;
        Visit(container, containerTop);

        // (a child before the break that ends after the start of the first child after it, such as a grid item that overflows its
        // rows: the segment would start after the start of its content)
        return double.IsPositiveInfinity(firstTop) || previousEnd > firstTop + BreakAnchorEpsilon ? null : Math.Max(previousEnd, firstTop + anchor.Offset);

        // (the items of a subgrid of the rows of a grid are the children of the grid, see FindBreakAnchorIn: the subgrid spans the
        // rows of the break)
        void Visit(BoxFragment parent, double parentTop)
        {
            var parentChildren = parent.ChildrenSpan;
            for (var i = 0; i < parent.InFlowChildCount && i < parentChildren.Length; i++)
            {
                if (parentChildren[i] is not BoxFragment child || child.Box.IsOutOfFlow || child.Box.IsOutsideMarker)
                    continue;

                var (top, bottom, _) = FragmentationFlow.GetBlockRange(child, parent.Size, writingDirection, parentTop);
                if (anchor.Following.Contains(child.Box))
                {
                    firstTop = Math.Min(firstTop, top);
                }
                else if (parent.Box.Display.Inside == DisplayInside.Grid && !IsAutoRepeatGridContainer(parent.Box) && IsRowSubgrid(child))
                {
                    Visit(child, top);
                }
                else
                {
                    previousEnd = Math.Max(previousEnd, bottom);
                }
            }
        }
    }

    /// <summary>Returns whether a box precedes another box in the tree order of their elements.</summary>
    private static bool IsBeforeInTreeOrder(ContainerBox box, ContainerBox other)
    {
        return GetNode(box) is { } node && GetNode(other) is { } otherNode && !ReferenceEquals(node, otherNode)
            && (node.CompareDocumentPosition(otherNode) & Node.DocumentPositionFollowing) != 0;

        static Node? GetNode(ContainerBox box)
        {
            for (ContainerBox? current = box; current is not null; current = current.FirstChild as ContainerBox)
            {
                if (current.Element is { } element)
                    return element;
            }

            return null;
        }
    }

    /// <summary>
    /// The content after a break of the strip, found again in a strip of another inline size (see <see cref="FindBreakAnchor"/>):
    /// the box after the break and the offset of the break from its block-start border edge (the margin preserved after a forced
    /// break); with <see cref="Resume"/>, the block container whose line boxes the break separates, the offset of its content box
    /// and the position of its inline content where the line box after the break starts; with <see cref="Container"/>, a
    /// container broken between its rows (table rows, flex items, grid items): <see cref="Following"/> are its children after
    /// the break, <see cref="Box"/> the first of them, and <see cref="Offset"/> the offset of the break from its block-start edge.
    /// </summary>
    private sealed record BreakAnchor(ContainerBox Box, double Offset, InlineResume? Resume = null, ContainerBox? Container = null, HashSet<ContainerBox>? Following = null)
    {
        /// <summary>
        /// The rows before the break of the containers broken between or inside their rows: their content must not continue in the
        /// page after the break (the parallel flow of a row may continue after the end of its row, e.g. a grid item that avoids
        /// breaks inside it, or that overflows), else the content after the break is not found again in another inline size.
        /// </summary>
        public HashSet<ContainerBox>? Preceding { get; init; }

        /// <summary>
        /// Whether the break is inside a container broken between or inside its rows: the rows are parallel flows, whose breaks
        /// may differ from the break of the strip, so the anchor is checked against the content of the pages (see
        /// <see cref="ResolveAnchorOfPage"/>).
        /// </summary>
        public bool IsInRows { get; init; }

        /// <summary>
        /// The position of the strip where <see cref="Box"/> starts, when the break crosses a box before it whose rest paints
        /// nothing (see <see cref="IsEmptyAfter"/>): the page must contain the start of the box (it does not when a forced break
        /// is before it, after that rest), else null.
        /// </summary>
        public double? StartAfterEmptyRest { get; init; }

        /// <summary>
        /// When the content after the break overflows a box that ends before it (e.g. a box of a definite block size): the boxes
        /// after that box in the block flow, which end before the break too (they are printed in the previous pages, see
        /// <see cref="RemovePrintedContent"/>), or null.
        /// </summary>
        public HashSet<ContainerBox>? FinishedAfter { get; init; }

        /// <summary>Returns the boxes of <see cref="FinishedAfter"/> of the anchor and of the items of its broken rows, or null.</summary>
        public HashSet<ContainerBox>? GetAllFinishedAfter()
        {
            var result = FinishedAfter;
            foreach (var anchor in (IEnumerable<BreakAnchor>)[.. Items ?? [], .. NestedRows ?? []])
            {
                if (anchor.FinishedAfter is { } finished)
                {
                    result = result is null ? finished : [.. result, .. finished];
                }
            }

            return result;
        }

        /// <summary>
        /// The anchors of the items of a row broken by the break, whose items are side by side (a table row, a flex line, a grid
        /// row, see <see cref="FindRowBreakAnchor"/>): the content after the break in each item that continues after it (a box
        /// or a block container resumed at a line box, see <see cref="Resume"/>). <see cref="Container"/> is the box whose row
        /// is broken. Null otherwise.
        /// </summary>
        public IReadOnlyList<BreakAnchor>? Items { get; init; }

        /// <summary>The items of the broken row whose content ends before the break (see <see cref="Items"/>), or null.</summary>
        public HashSet<ContainerBox>? Finished { get; init; }

        /// <summary>The items of the broken row (see <see cref="Items"/>), or null.</summary>
        public HashSet<ContainerBox>? RowItems { get; init; }

        /// <summary>The items of <see cref="RowItems"/> that span the rows before the broken row, which start before it, or null.</summary>
        public HashSet<ContainerBox>? SpanningItems { get; init; }

        /// <summary>
        /// At a break between the rows of a grid in an item of a broken row: the other items of the first row after the break,
        /// moved down with <see cref="Box"/> (see <see cref="LayoutContext.AnchorPushes"/>), or null.
        /// </summary>
        public HashSet<ContainerBox>? PushedWith { get; init; }

        /// <summary>
        /// The rows broken by the break in the items of the broken row (a grid row, a table row, a flex line of an item), or null:
        /// their items are in <see cref="Items"/> (the content after the break of all the items starts at the same position), and
        /// each one keeps the items of its row (<see cref="RowItems"/>, <see cref="Finished"/>, <see cref="SpanningItems"/>), the
        /// items before and after the break of its container (<see cref="Preceding"/>, <see cref="Following"/>), and its
        /// container (see <see cref="LayoutContext.RowResumes"/>, <see cref="LayoutContext.ResumedRowItems"/>).
        /// </summary>
        public IReadOnlyList<BreakAnchor>? NestedRows { get; init; }

        /// <summary>
        /// When the break slices the content after it (a monolithic box, <see cref="Box"/>, or the line box of <see cref="Resume"/>,
        /// taller than the page): the offset of the break from its block-start edge, else null.
        /// </summary>
        public double? SliceOffset { get; init; }

        /// <summary>The geometry of the content that the break slices in the strip of the break (see <see cref="SliceOffset"/>), or null.</summary>
        public SlicedContent? Slice { get; init; }

        /// <summary>
        /// For the line box of <see cref="Resume"/> that the break crosses in an item of a row: the offset of the break from its
        /// block-start edge, else null. The break of the item may be before the line (the line starts the next page), or the break
        /// slices it, a line taller than the page: then it is in both pages, and the anchor is its rest (see
        /// <see cref="ResolveAnchorOfPage"/>, <see cref="SliceOffset"/>).
        /// </summary>
        public double? SlicedLineOffset { get; init; }

        /// <summary>
        /// Whether the break crosses <see cref="Box"/>, a multi-column container whose rows of columns are placed in the pages (see
        /// <see cref="NestedColumns"/>): the page after the break starts with the content of its first column, found in the strip of
        /// the columns of the container (see <see cref="ColumnContent"/>).
        /// </summary>
        public bool IsInColumns { get; init; }

        /// <summary>
        /// For a break inside a multi-column container (see <see cref="IsInColumns"/>): the content after the break in the strip of
        /// its columns (an anchor of that strip, see <see cref="FindBreakAnchor"/>, but not monolithic content that the break
        /// slices), laid out again in the columns of the inline size of the page, or null.
        /// </summary>
        public BreakAnchor? ColumnContent { get; init; }

        /// <summary>
        /// For a break inside a multi-column container (see <see cref="ColumnContent"/>): the block size of its content box used in
        /// the pages before the break (see <see cref="NestedColumns.ResumeConsumedBlockSize"/>).
        /// </summary>
        public (double Content, double Row) ColumnsConsumedBlockSize { get; init; }
    }

    /// <summary>
    /// The content that a break slices (see <see cref="BreakAnchor.SliceOffset"/>), in a strip: its block-start edge, the extent
    /// of its content in the inline axis, its block size, the rectangles of the fragments of its content (from the start of its
    /// content, in the axes of the strip: the boxes and the text of a line box, the descendants of a monolithic box, whose border
    /// box may keep its size while its content moves) and, for a line box, the position of the inline content where the next
    /// line box starts (or null). The part of the content before the break is in the previous page: the page of another inline
    /// size starts inside it only when it is laid out the same way in the strip of that inline size, the part after the break
    /// continuing the part before it.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct SlicedContent(double Top, double InlineStart, double InlineEnd, double BlockSize, IReadOnlyList<LogicalRect> Contents, InlineResume? NextLine)
    {
        public bool IsSameAs(SlicedContent other)
        {
            return Math.Abs(InlineStart - other.InlineStart) <= BreakAnchorEpsilon && Math.Abs(InlineEnd - other.InlineEnd) <= BreakAnchorEpsilon
                && Math.Abs(BlockSize - other.BlockSize) <= BreakAnchorEpsilon && NextLine == other.NextLine && HasSameContents(other);
        }

        private bool HasSameContents(SlicedContent other)
        {
            if (Contents.Count != other.Contents.Count)
                return false;

            for (var i = 0; i < Contents.Count; i++)
            {
                var (rect, otherRect) = (Contents[i], other.Contents[i]);
                if (Math.Abs(rect.InlineStart - otherRect.InlineStart) > BreakAnchorEpsilon || Math.Abs(rect.BlockStart - otherRect.BlockStart) > BreakAnchorEpsilon
                    || Math.Abs(rect.Size.Inline - otherRect.Size.Inline) > BreakAnchorEpsilon || Math.Abs(rect.Size.Block - otherRect.Size.Block) > BreakAnchorEpsilon)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Returns whether the content has the size of another one: in the items of a row, the content moves with its item, whose
        /// position in the row depends on the inline size of the row (e.g. the columns of a grid).
        /// </summary>
        public bool HasSameSize(SlicedContent other)
        {
            return Math.Abs(InlineEnd - InlineStart - (other.InlineEnd - other.InlineStart)) <= BreakAnchorEpsilon
                && Math.Abs(BlockSize - other.BlockSize) <= BreakAnchorEpsilon && NextLine == other.NextLine && HasSameContents(other);
        }
    }

    /// <summary>Returns the rectangles of the descendants of a fragment, in the axes of the strip, from an origin (the offset of the fragment from it).</summary>
    private static List<LogicalRect> GetContentRects(Fragment fragment, WritingDirection writingDirection, LogicalOffset offset)
    {
        // (in tree order, with a stack of the fragments to visit instead of a recursion: the tree may be deeper than the stack allows)
        var rects = new List<LogicalRect>();
        var pending = new Stack<(Fragment Fragment, PhysicalSize ParentSize, LogicalOffset ParentOffset)>();
        PushChildren(fragment, offset);
        while (pending.TryPop(out var item))
        {
            var rect = writingDirection.ToLogical(item.Fragment.Rect, item.ParentSize);
            var childOffset = new LogicalOffset(item.ParentOffset.Inline + rect.Offset.Inline, item.ParentOffset.Block + rect.Offset.Block);
            rects.Add(new LogicalRect(childOffset, rect.Size));
            PushChildren(item.Fragment, childOffset);
        }

        return rects;

        void PushChildren(Fragment parent, LogicalOffset parentOffset)
        {
            var children = parent.ChildrenSpan;
            for (var i = children.Length - 1; i >= 0; i--)
            {
                pending.Push((children[i], parent.Size, parentOffset));
            }
        }
    }

    /// <summary>
    /// Returns the content after a break of the strip that can be found again in a strip of another inline size (see
    /// <see cref="FindBreakAnchor"/>), with the geometry of the content that it slices (see <see cref="BreakAnchor.Slice"/>), or null.
    /// </summary>
    private static BreakAnchor? FindSegmentAnchor(ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection, double position)
    {
        if (FindBreakAnchor(children, stripSize, writingDirection, position, parentTop: 0) is not { } anchor)
            return null;

        // (the content that the break slices in the items of a broken row)
        // (and the lines that the break crosses, which it may slice)
        if (anchor.Items is { } items && items.Any(item => item.SliceOffset is not null || item.SlicedLineOffset is not null))
        {
            var measured = new List<BreakAnchor>(items.Count);
            foreach (var item in items)
            {
                if (item.SliceOffset is null && item.SlicedLineOffset is null)
                {
                    measured.Add(item);
                }
                else if (MeasureSlicedContent(children, stripSize, writingDirection, item) is { } itemSlice)
                {
                    measured.Add(item with { Slice = itemSlice });
                }
                else if (item.SliceOffset is null)
                {
                    measured.Add(item);
                }
                else
                {
                    return null;
                }
            }

            anchor = anchor with { Items = measured };
        }

        if (anchor.SliceOffset is null)
            return anchor;

        return MeasureSlicedContent(children, stripSize, writingDirection, anchor) is { } slice ? anchor with { Slice = slice } : null;
    }

    /// <summary>
    /// Returns the anchor of a break inside a multi-column container (see <see cref="BreakAnchor.IsInColumns"/>) with the content
    /// that starts the first column of the page after the break (see <see cref="BreakAnchor.ColumnContent"/>), or null: the
    /// columns of the page continue the columns of the previous page, and that content can be found again in columns of another
    /// inline size.
    /// </summary>
    /// <param name="index">The index of the fragmentainer of the page after the break.</param>
    private static BreakAnchor? ResolveColumnAnchor(BreakAnchor anchor, FragmentationFlow flow, ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection, int index)
    {
        if (FindBoxFragment(children, stripSize, writingDirection, anchor.Box, parentTop: 0) is not var (fragment, _)
            || flow.GetNestedColumns(fragment) is not { Nested: { } nested } || !IsResumableColumns(nested, fragment))
        {
            return null;
        }

        // (the first column of the page, which continues the last column of the previous page)
        var columns = nested.Columns;
        var first = -1;
        for (var i = 0; i < columns.Count; i++)
        {
            if (columns[i].OuterIndex == index && !double.IsInfinity(columns[i].Start))
            {
                first = i;
                break;
            }
        }

        // (a column spanner that starts the page, before its first column: the page starts with the spanner, after the columns of
        // the previous page)
        var spanners = nested.Flow.Spanners;
        double position;
        if (nested.Spanners.Find(placed => placed.Map.Map(0).Index == index) is { } startingSpanner
            && spanners.FindIndex(spanner => ReferenceEquals(spanner.Fragment, startingSpanner.Fragment)) is var startingIndex and >= 0
            && (first < 0 || columns[first].Start >= spanners[startingIndex].MarginBoxEnd - BreakAnchorEpsilon))
        {
            position = spanners[startingIndex].MarginBoxStart;
            var previous = columns.FindLastIndex(column => !double.IsInfinity(column.Start) && column.Start < position - BreakAnchorEpsilon);
            if (previous < 0 || columns[previous].OuterIndex != index - 1 || Math.Abs(columns[previous].End - position) > BreakAnchorEpsilon)
                return null;

            first = previous + 1;
        }
        else
        {
            if (first <= 0)
                return null;

            // (the column continues the last column of the previous page, or starts the row of columns after a column spanner that
            // ends in the previous page)
            position = columns[first].Start;
            if (columns[first - 1].OuterIndex != index - 1 || Math.Abs(columns[first - 1].End - position) > BreakAnchorEpsilon)
            {
                var spanner = spanners.FindLastIndex(spanner => spanner.MarginBoxEnd <= position + BreakAnchorEpsilon);
                if (spanner < 0 || Math.Abs(spanners[spanner].MarginBoxEnd - position) > BreakAnchorEpsilon
                    || nested.Spanners.Find(placed => ReferenceEquals(placed.Fragment, spanners[spanner].Fragment)) is not { End.Index: var spannerEnd } || spannerEnd != index - 1)
                {
                    return null;
                }
            }

            // (the content that overflows a box of the columns breaks after the end of the box, where the columns end, see
            // GetInnerBreakPosition)
            position = GetInnerBreakPosition(nested.Flow, position, first);
        }

        // (the content after the break is a box, a block container resumed at a line box, the rows after a break between the rows
        // of a container or in its only row that the break crosses, or the items of a broken row, see FindSegmentAnchor; not
        // monolithic content that the break slices, nor content that overflows a box before boxes printed in the previous pages,
        // see BreakAnchor.FinishedAfter: the columns laid out again would have these boxes)
        // (an absolutely positioned box at its static position broken by the break, in the pages or in the columns, is not
        // continued: the part of it before the break is not known in the columns laid out again)
        if (position <= BreakAnchorEpsilon || ContinuesBeforeBreak(nested.Flow, position, first)
            || ContinuesOutOfFlowBeforeBreak(flow, index) || ContinuesOutOfFlowBeforeBreak(nested.Flow, first)
            || FindSegmentAnchor(nested.Children, nested.StripSize, nested.WritingDirection, position) is not { SliceOffset: null, IsInColumns: false } content
            || content.GetAllFinishedAfter() is not null
            || (!content.IsInRows && CrossesParallelFlow(nested.Flow, position)))
        {
            return null;
        }

        // (a container with a definite or maximum block size continues with the rest of it, which must remain)
        var consumed = nested.ConsumedBlockSizes.GetValueOrDefault(index - 1);
        if ((nested.BlockSize ?? nested.MaxBlockSize) is { } limit && consumed.Content >= limit - BreakAnchorEpsilon)
            return null;

        return anchor with { ColumnContent = content, ColumnsConsumedBlockSize = consumed };
    }

    /// <summary>
    /// Returns the position in the strip where the content of a segment that starts inside a multi-column container starts (see
    /// <see cref="BreakAnchor.ColumnContent"/>), or null: the rows of columns of the container are placed from the content of
    /// the anchor in its strip (see <see cref="ResumeColumns"/>).
    /// </summary>
    private static double? FindColumnsStart(FragmentationFlow flow, ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection, BreakAnchor anchor, BreakAnchor content, HashSet<ContainerBox>? finished)
    {
        if (FindResumableColumns(flow, children, stripSize, writingDirection, anchor) is not var (nested, start)
            || FindSegmentStart(nested.Children, nested.StripSize, nested.WritingDirection, content) is not { } contentStart)
        {
            return null;
        }

        // (a block container resumed at a line box starts with that line box: its content before it is not laid out again)
        return ResumeColumns(nested, Math.Max(0, contentStart), content, anchor.ColumnsConsumedBlockSize, finished) ? start : null;
    }

    /// <summary>
    /// Returns the content of the multi-column container of an anchor inside its columns (see <see cref="BreakAnchor.IsInColumns"/>)
    /// in the strip of a segment, and the position in the strip where the content of the segment starts, or null: the content of
    /// the strip starts inside the container, after its block-start edges (which are in the previous page).
    /// </summary>
    /// <remarks>
    /// The content of the strip after the start follows the block size of the content box of the container used in the previous
    /// pages (<see cref="FragmentationFlow.ResumeShift"/>, from <see cref="BreakAnchor.ColumnsConsumedBlockSize"/>; the start
    /// is a little after the block-start edges of the container when they have no block size, which the shift compensates).
    /// </remarks>
    private static (NestedColumns Nested, double Start)? FindResumableColumns(FragmentationFlow flow, ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection, BreakAnchor anchor)
    {
        if (FindBoxFragment(children, stripSize, writingDirection, anchor.Box, parentTop: 0) is not var (fragment, top)
            || flow.GetNestedColumns(fragment) is not { Nested: { } nested } item || !IsResumableColumns(nested, fragment))
        {
            return null;
        }

        var contentTop = top + writingDirection.ToLogical(fragment.Border.Add(fragment.Padding).Add(fragment.Scrollbars)).BlockStart;
        var start = Math.Max(contentTop, top + (2 * BreakAnchorEpsilon));
        if (start >= item.End - BreakAnchorEpsilon)
            return null;

        flow.ResumeShift = anchor.ColumnsConsumedBlockSize.Content - (start - contentTop);
        return (nested, start);
    }

    /// <summary>
    /// Places the rows of columns of a multi-column container from a position of its strip (see <see cref="NestedColumns.ResumeStart"/>),
    /// or returns false: the position is not in a column spanner, nor in a parallel flow unless the content after the break is
    /// in rows (see <see cref="BreakAnchor.IsInRows"/>: the parallel flows are resumed from it), and no content of the previous
    /// pages is after it, nor a float that they do not print before it (the flow of the columns is already collected: that content
    /// cannot be removed from their strip, as <see cref="RemovePrintedContent"/> does in the strip of the pages).
    /// </summary>
    private static bool ResumeColumns(NestedColumns nested, double position, BreakAnchor content, (double Content, double Row) consumedBlockSize, HashSet<ContainerBox>? finished)
    {
        if (HasOverflowBeforeAnchor(nested.Children, nested.StripSize, nested.WritingDirection, content, position)
            || HasFloatBefore(nested.Children, nested.StripSize, nested.WritingDirection, position, finished))
            return false;

        if ((!content.IsInRows && CrossesParallelFlow(nested.Flow, position)) || nested.Flow.Spanners.Exists(spanner => spanner.MarginBoxStart < position - BreakAnchorEpsilon && spanner.MarginBoxEnd > position + BreakAnchorEpsilon))
            return false;

        nested.ResumeStart = position;
        nested.ResumeConsumedBlockSize = consumedBlockSize;
        return true;
    }

    /// <summary>Returns whether a box before an anchor in a strip, or a row before its break, has in-flow content that overflows the box after a position.</summary>
    private static bool HasOverflowBeforeAnchor(ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection, BreakAnchor anchor, double position)
    {
        var rowItems = GetResumedRowItems(anchor);
        List<ContainerBox> targets = [anchor.Container ?? anchor.Box];
        foreach (var item in anchor.Items ?? [])
        {
            targets.Add(item.Container ?? item.Box);
        }

        foreach (var target in targets)
        {
            var ancestors = new HashSet<ContainerBox> { target };
            for (var box = target.Parent; box is not null; box = box.Parent)
            {
                ancestors.Add(box);
            }

            var siblings = children;
            var parentSize = stripSize;
            var parentTop = 0d;
            var isFound = true;
            while (isFound)
            {
                isFound = false;
                foreach (var sibling in siblings)
                {
                    if (sibling is not BoxFragment { Box.IsOutOfFlow: false } box)
                        continue;

                    var (top, bottom, _) = FragmentationFlow.GetBlockRange(box, parentSize, writingDirection, parentTop);
                    if (ancestors.Contains(box.Box))
                    {
                        if (!ReferenceEquals(box.Box, target) && box.WritingDirection.BlockStart == writingDirection.BlockStart)
                        {
                            siblings = box.ChildrenSpan[..Math.Min(box.InFlowChildCount, box.ChildrenSpan.Length)];
                            parentSize = box.Size;
                            parentTop = top;
                            isFound = true;
                        }

                        break;
                    }

                    // (the content of the items of a broken row beside the anchor is not after the start, see MeasureRowBreak)
                    if (rowItems?.Contains(box.Box) != true && HasContentAfter(box, writingDirection, top, Math.Max(position, bottom), inFlowOnly: true))
                        return true;
                }
            }
        }

        foreach (var row in (IEnumerable<BreakAnchor>)[anchor, .. anchor.NestedRows ?? []])
        {
            foreach (var preceding in row.Preceding ?? [])
            {
                if (FindBoxFragment(children, stripSize, writingDirection, preceding, parentTop: 0) is var (box, top)
                    && HasContentAfter(box, writingDirection, top, Math.Max(position, top + writingDirection.ToLogical(box.Size).Block), inFlowOnly: true))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Returns whether the rows of columns of a multi-column container can be placed from a position of its strip in a page of
    /// another inline size (see <see cref="BreakAnchor.IsInColumns"/>): its rows of columns continue with the block size of its
    /// content box and of its row of a fixed block size used in the previous pages. The absolutely positioned boxes of the
    /// columns whose containing block is in the columns are placed in the columns; the ones that the pages place
    /// (<see cref="NestedColumns.OutOfFlow"/>, the absolutely positioned children of the container) follow their offsets in their
    /// containing block (the virtual first page has the block size of the container used in the previous pages, see
    /// <see cref="FragmentationFlow.ResumeShift"/>), or are in the column of their static position (see
    /// <c>ColumnBreaker.TryGetNestedStaticPosition</c>); they must not be anchored, whose position does not follow the columns
    /// laid out again.
    /// </summary>
    private static bool IsResumableColumns(NestedColumns nested, BoxFragment container)
    {
        if (nested.OutOfFlow is { } outOfFlow)
        {
            foreach (var (candidate, _) in outOfFlow)
            {
                if (IsAnchored(candidate.Box))
                    return false;
            }
        }

        var children = container.ChildrenSpan;
        for (var i = container.InFlowChildCount; i < children.Length; i++)
        {
            if (children[i] is BoxFragment { Box.IsOutOfFlow: true } child && IsAnchored(child.Box))
                return false;
        }

        return true;

        static bool IsAnchored(ContainerBox box)
        {
            var anchor = box.Style.Layout.Anchor;
            return box.Style.PositionBaseStyle is not null || anchor.UsesAnchorFunctions || anchor.PositionArea is not null;
        }
    }

    /// <summary>
    /// Returns whether an absolutely positioned box of a flow at its static position in the block axis starts before a
    /// fragmentainer and continues in it (a box placed by its insets follows its offset in its containing block).
    /// </summary>
    private static bool ContinuesOutOfFlowBeforeBreak(FragmentationFlow flow, int index)
    {
        if (flow.OutOfFlowItems is not { } items)
            return false;

        foreach (var item in items)
        {
            if (item is { OutOfFlow.StartIndex: var start, Box: { } box } && start < index && (!item.IsBoxDone || item.EndIndex >= index) && PageBreakRules.IsAtStaticBlockPosition(box))
                return true;
        }

        return false;
    }

    /// <summary>Returns whether a parallel flow of a flow (the items of a grid, of a flex container, the cells of a table, a float fragmented apart) starts before a position and ends after it.</summary>
    private static bool CrossesParallelFlow(FragmentationFlow flow, double position)
    {
        if (flow.Groups is not { } groups)
            return false;

        foreach (var group in groups)
        {
            if (group.Start < position - BreakAnchorEpsilon && group.TrackEnds[^1] > position + BreakAnchorEpsilon)
                return true;
        }

        // (the group of a float fragmented apart has no block size, see SeparatedFloats)
        return flow.OwnFloats?.Exists(extent => extent.IsSeparated && extent.Start < position - BreakAnchorEpsilon && extent.ExclusionEnd > position + BreakAnchorEpsilon) == true;
    }

    /// <summary>Returns the geometry in a strip of the content that the break of an anchor slices (see <see cref="SlicedContent"/>), or null.</summary>
    private static SlicedContent? MeasureSlicedContent(ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection, BreakAnchor anchor)
    {
        if (FindBoxPosition(children, stripSize, writingDirection, anchor.Box, parentTop: 0, parentInlineStart: 0) is not var (box, top, inlineStart))
            return null;

        if (anchor.Resume is not { } resume)
        {
            var size = writingDirection.ToLogical(box.Size);
            return new SlicedContent(top, inlineStart, inlineStart + size.Inline, size.Block, GetContentRects(box, writingDirection, LogicalOffset.Zero), NextLine: null);
        }

        // (the line box that starts at the position of the anchor, the extent of its content, and the start of the next line box)
        var boxChildren = box.ChildrenSpan;
        for (var i = 0; i < boxChildren.Length; i++)
        {
            if (boxChildren[i] is not LineBoxFragment { StartPosition: var lineStart } line || lineStart != resume)
                continue;

            var (lineTop, lineBottom, lineInlineStart) = FragmentationFlow.GetBlockRange(line, box.Size, writingDirection, top);
            var contentStart = double.PositiveInfinity;
            var contentEnd = double.NegativeInfinity;
            foreach (var child in line.ChildrenSpan)
            {
                var rect = writingDirection.ToLogical(child.Rect, line.Size);
                contentStart = Math.Min(contentStart, rect.InlineStart);
                contentEnd = Math.Max(contentEnd, rect.InlineEnd);
            }

            if (contentStart > contentEnd)
            {
                contentStart = 0;
                contentEnd = 0;
            }

            InlineResume? nextLine = null;
            for (var j = i + 1; j < boxChildren.Length; j++)
            {
                if (boxChildren[j] is LineBoxFragment { StartPosition: var nextStart })
                {
                    nextLine = nextStart;
                    break;
                }
            }

            var lineOrigin = inlineStart + lineInlineStart;
            return new SlicedContent(lineTop, lineOrigin + contentStart, lineOrigin + contentEnd, lineBottom - lineTop, GetContentRects(line, writingDirection, new LogicalOffset(-contentStart, 0)), nextLine);
        }

        return null;
    }

    /// <summary>Returns the first fragment of a box in the strip, its block-start border edge and its inline-start border edge (in the axes of the strip), or null.</summary>
    private static (BoxFragment Fragment, double Top, double InlineStart)? FindBoxPosition(ReadOnlySpan<Fragment> children, PhysicalSize parentSize, WritingDirection writingDirection, ContainerBox box, double parentTop, double parentInlineStart)
    {
        foreach (var child in children)
        {
            if (child is not BoxFragment childBox)
                continue;

            var (top, _, inline) = FragmentationFlow.GetBlockRange(child, parentSize, writingDirection, parentTop);
            var inlineStart = parentInlineStart + inline;
            if (ReferenceEquals(childBox.Box, box))
                return (childBox, top, inlineStart);

            if (!childBox.Box.IsOutOfFlow && childBox.WritingDirection.BlockStart == writingDirection.BlockStart
                && FindBoxPosition(childBox.ChildrenSpan, childBox.Size, writingDirection, box, top, inlineStart) is { } result)
            {
                return result;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the content after a break of the strip when it can be found again in a strip of another inline size: the content
    /// before it is the same whatever the inline size. That is the case of a break before an in-flow block-level box of the
    /// block flow of the root element (the box and its block containers are laid out the same way in a strip of another inline
    /// size), of a break between two line boxes of a block container of that block flow (its line boxes are laid out from
    /// there in the strip of another inline size, see <see cref="InlineResume"/>), of a break between the rows of a
    /// container whose rows are the same whatever its inline size (see <see cref="IsRowContainer"/>), or inside the only row
    /// that the break crosses when the rows are not side by side, and of a break between the flex lines of a multi-line row
    /// flex container or between the rows of a grid container whose columns depend on its inline size (the items after the break
    /// start a new flex line or a new row in the strip of another inline size, see <see cref="LayoutContext.RowResumes"/>), and of a
    /// break that slices a line box or a monolithic box of that block flow, taller than the page (see
    /// <see cref="BreakAnchor.SliceOffset"/>); else null (a break inside a flex line...).
    /// </summary>
    private static BreakAnchor? FindBreakAnchor(ReadOnlySpan<Fragment> children, PhysicalSize parentSize, WritingDirection writingDirection, double position, double parentTop, BoxFragment? parent = null, bool isParallelFlow = false)
    {
        var inFlowCount = parent is null ? children.Length : Math.Min(parent.InFlowChildCount, children.Length);
        (BoxFragment Box, double Top)? overflowingBox = null;
        HashSet<ContainerBox>? finishedAfter = null;

        // (the end of a box that the break crosses whose rest paints nothing: the content starts with the box after it)
        var emptyEnd = position;
        for (var i = 0; i < inFlowCount; i++)
        {
            var child = children[i];
            if (child is BoxFragment { Box.IsOutOfFlow: true } or BoxFragment { Box.IsOutsideMarker: true })
            {
                // (a float after a box whose content overflows it past the break, which is in the page too: it is beside that content, as
                // the boxes below)
                if (overflowingBox is not null && parent is not null && child is BoxFragment { Box.IsOutOfFlow: true }
                    && FragmentationFlow.GetBlockRange(child, parentSize, writingDirection, parentTop).Bottom > position + BreakAnchorEpsilon)
                {
                    return null;
                }

                continue;
            }

            var (top, bottom, _) = FragmentationFlow.GetBlockRange(child, parentSize, writingDirection, parentTop);

            // (the boxes after a box whose content overflows it past the break: the page starts with that content, and the boxes that
            // end before the break are printed in the previous pages, see BreakAnchor.FinishedAfter. When one of them is in the page
            // too, the page has several contents side by side, which a strip of another inline size cannot start with: it would lose
            // the first ones, or print again the start of the last ones)
            if (overflowingBox is not null)
            {
                if (child is not BoxFragment beside)
                    return null;

                if (IsEmptyBox(beside))
                    continue;

                if (bottom > position + BreakAnchorEpsilon || top >= position - BreakAnchorEpsilon || OverflowsPosition(beside, top))
                    return null;

                (finishedAfter ??= []).Add(beside.Box);
                continue;
            }

            if (top >= position - BreakAnchorEpsilon)
            {
                // A line box after the break: the line boxes of its block container are laid out again from its start
                if (child is LineBoxFragment { StartPosition: { } resume } && parent is not null && top - emptyEnd <= BreakAnchorEpsilon)
                    return new BreakAnchor(parent.Box, writingDirection.ToLogical(parent.Border.Add(parent.Padding).Add(parent.Scrollbars)).BlockStart, resume);

                // (the box after the break: at the break, or after its block-start margin preserved after a forced break)
                if (child is not BoxFragment box || box.Box.IsInlineBox || box.Box.IsAtomicInline || top - emptyEnd > Math.Max(0, writingDirection.ToLogical(box.Margin).BlockStart) + BreakAnchorEpsilon)
                    return null;

                // (an empty box at the break that paints nothing, such as an empty block whose margins collapse through it: the content
                // after the break starts with the box after it, the empty box stays in the previous page; not an empty box after the
                // rest of a box that the break crosses, which is in the next page)
                if (bottom - top <= BreakAnchorEpsilon && top <= position + BreakAnchorEpsilon && i + 1 < inFlowCount && IsEmptyBox(box))
                {
                    emptyEnd = Math.Max(emptyEnd, bottom);
                    continue;
                }

                // (a block container whose line boxes start at a position of its inline content in the strip of this segment, see
                // LayoutContext.InlineResumes: the content after the break starts at that position, the content before it is
                // printed in the previous pages)
                return new BreakAnchor(box.Box, position - top, GetResumedStart(box)) { StartAfterEmptyRest = emptyEnd > position + BreakAnchorEpsilon ? top : null };
            }

            if (bottom > position + BreakAnchorEpsilon)
            {
                // (a box whose content ends before the break, and whose rest paints nothing, such as a box of a definite block size
                // or the block-end margin of its last child in it: the content starts with the box after it, see IsEmptyAfter)
                if (child is BoxFragment emptied && IsEmptyAfter(emptied, writingDirection, top, position))
                {
                    emptyEnd = bottom;
                    continue;
                }

                // (in an item of a row, a line box that the break crosses starts the content of the item after its own break)
                // (or, when the break slices it, a line taller than the page, its rest: see BreakAnchor.SlicedLineOffset)
                if (isParallelFlow && child is LineBoxFragment { StartPosition: { } crossedResume } && parent is not null)
                    return new BreakAnchor(parent.Box, writingDirection.ToLogical(parent.Border.Add(parent.Padding).Add(parent.Scrollbars)).BlockStart, crossedResume) { SlicedLineOffset = position - top };

                // (a line box taller than the page, which the break slices: the line boxes of its block container are laid out again
                // from its start, and the page starts inside it, see SlicedContent)
                if (child is LineBoxFragment { StartPosition: { } slicedResume } && parent is not null)
                    return new BreakAnchor(parent.Box, writingDirection.ToLogical(parent.Border.Add(parent.Padding).Add(parent.Scrollbars)).BlockStart, slicedResume) { SliceOffset = position - top };

                return child is BoxFragment container ? FindBreakAnchorIn(container, writingDirection, position, top, isParallelFlow) : null;
            }

            // (a box that ends before the break, but whose in-flow content overflows it past the break, such as a root element whose
            // height is the one of the page area of the first page: the break is in that content)
            if (child is BoxFragment overflowing && OverflowsPosition(overflowing, top))
            {
                overflowingBox = (overflowing, top);
            }
        }

        if (overflowingBox is not var (overflowed, overflowedTop) || FindBreakAnchorIn(overflowed, writingDirection, position, overflowedTop, isParallelFlow) is not { } anchor)
            return null;

        if (finishedAfter is not null && anchor.FinishedAfter is { } nested)
        {
            finishedAfter.UnionWith(nested);
        }

        return finishedAfter is null ? anchor : anchor with { FinishedAfter = finishedAfter };

        // Whether the content of a box that ends before the break continues after it
        bool OverflowsPosition(BoxFragment box, double top)
            => !HidesOverflow(box, writingDirection) && HasContentAfter(box, writingDirection, top, position, inFlowOnly: true);
    }

    /// <summary>
    /// Removes from the strip of a segment the in-flow content printed in the pages before it that is after its start: the content
    /// of the boxes before the anchor, and of the rows before the break, that overflows them (a box of a definite block size, whose
    /// content may also be longer in the inline size of the strip), and the boxes after the content of the anchor that ended before it (see
    /// <see cref="BreakAnchor.FinishedAfter"/>). The boxes keep their size and their position.
    /// </summary>
    /// <param name="start">The position of the strip where the segment starts.</param>
    /// <param name="finished">The boxes printed in the pages before the segment.</param>
    /// <param name="contentEnd">
    /// The end of the flow when no box is after the removed ones, or null: the end of the box that the content of the anchor
    /// overflows (that content breaks apart). The rest of their containers, as tall as the removed boxes, adds no page.
    /// </param>
    /// <param name="firstRemainingTop">
    /// The position of the first box that remains after the content of the anchor, or infinity. The segment would lose it when it
    /// is before its start: it follows a box of a definite block size, and the content of that box before the anchor is longer in
    /// the inline size of the strip.
    /// </param>
    /// <returns>false when the segment would lose content: the removed content has an absolutely positioned box or a float that is not printed yet.</returns>
    private static bool RemovePrintedContent(BoxFragment root, double rootTop, WritingDirection writingDirection, BreakAnchor anchor, double start, HashSet<ContainerBox>? finished, out double? contentEnd, out double firstRemainingTop)
    {
        var remainingTop = double.PositiveInfinity;
        var isPrinted = RemoveFrom(root, rootTop, anchor.Container ?? anchor.Box, out contentEnd);
        if (isPrinted && anchor is { Items: { } items, RowItems: not null })
        {
            // (the content of each item of a broken row is after the break of that item: the items before it in the row are beside it)
            var rowItems = GetResumedRowItems(anchor)!;
            var targets = new List<ContainerBox>(items.Count);
            foreach (var item in items)
            {
                targets.Add(item.Container ?? item.Box);
            }

            foreach (var nestedRow in anchor.NestedRows ?? [])
            {
                targets.Add(nestedRow.Container!);
            }

            var rowEnd = double.NegativeInfinity;
            var hasRemovedBox = false;
            foreach (var target in targets)
            {
                var rowItem = target;
                while (rowItem is not null && !rowItems.Contains(rowItem))
                {
                    rowItem = rowItem.Parent;
                }

                if (rowItem is null || FindBoxFragment(root.ChildrenSpan, root.Size, writingDirection, rowItem, rootTop) is not var (rowFragment, rowTop))
                    continue;

                var end = rowTop + writingDirection.ToLogical(rowFragment.Size).Block;
                if (!ReferenceEquals(rowItem, target))
                {
                    if (!RemoveFrom(rowFragment, rowTop, target, out var itemEnd))
                    {
                        isPrinted = false;
                        break;
                    }

                    hasRemovedBox |= itemEnd is not null;
                    end = itemEnd ?? GetContentBlockEnd(rowFragment, writingDirection, rowTop);
                }

                rowEnd = Math.Max(rowEnd, end);
            }

            if (hasRemovedBox && double.IsPositiveInfinity(remainingTop) && anchor.Following is null && anchor.NestedRows is null)
            {
                contentEnd = rowEnd;
            }
        }

        // (the rows before the break of the containers broken between or inside their rows)
        foreach (var row in (IEnumerable<BreakAnchor>)[anchor, .. anchor.NestedRows ?? []])
        {
            foreach (var box in row.Preceding ?? [])
            {
                if (isPrinted && FindBoxFragment(root.ChildrenSpan, root.Size, writingDirection, box, rootTop) is var (rowFragment, rowTop))
                {
                    isPrinted = RemoveOverflow(rowFragment, rowTop, rowTop + writingDirection.ToLogical(rowFragment.Size).Block);
                }
            }
        }

        firstRemainingTop = remainingTop;
        return isPrinted;

        // Removes the content of a box before the anchor that overflows it after the start; false when it is not all printed
        bool RemoveOverflow(BoxFragment box, double top, double bottom)
        {
            if (box.InFlowChildCount == 0 || !HasContentAfter(box, writingDirection, top, Math.Max(start, bottom), inFlowOnly: true))
                return true;

            var children = box.ChildrenSpan[..Math.Min(box.InFlowChildCount, box.ChildrenSpan.Length)];
            if (box.Box.Display.Internal is DisplayInternal.TableRowGroup or DisplayInternal.TableRow)
            {
                // (the content of a cell, which overflows it: the table keeps its cells)
                foreach (var child in children)
                {
                    if (child is BoxFragment part)
                    {
                        var (partTop, partBottom, _) = FragmentationFlow.GetBlockRange(part, box.Size, writingDirection, top);
                        if (!RemoveOverflow(part, partTop, partBottom))
                            return false;
                    }
                }

                return true;
            }

            if (HasUnprintedOutOfFlowBox(children))
                return false;

            box.ReplaceInFlowChildren([]);
            return true;
        }

        bool RemoveFrom(BoxFragment parent, double parentTop, ContainerBox target, out double? contentEnd)
        {
            contentEnd = null;
            var ancestors = new HashSet<ContainerBox>();
            for (var box = target.Parent; box is not null; box = box.Parent)
            {
                ancestors.Add(box);
            }

            var hasRemainingBox = false;
            while (ancestors.Contains(parent.Box) && parent.WritingDirection.BlockStart == writingDirection.BlockStart)
            {
                var children = parent.ChildrenSpan[..Math.Min(parent.InFlowChildCount, parent.ChildrenSpan.Length)];
                (BoxFragment Box, double Top)? next = null;
                var nextBottom = 0d;
                List<Fragment>? kept = null;
                for (var i = 0; i < children.Length; i++)
                {
                    if (children[i] is BoxFragment { Box.IsOutOfFlow: false } child)
                    {
                        var (top, bottom, _) = FragmentationFlow.GetBlockRange(child, parent.Size, writingDirection, parentTop);
                        if (ReferenceEquals(child.Box, target) || ancestors.Contains(child.Box))
                        {
                            next = (child, top);
                            nextBottom = bottom;
                        }
                        else if (next is null)
                        {
                            if (!RemoveOverflow(child, top, bottom))
                                return false;
                        }
                        else if (finished?.Contains(child.Box) == true)
                        {
                            if (HasUnprintedOutOfFlowBox(children.Slice(i, 1)))
                                return false;

                            kept ??= [.. children[..i]];
                            continue;
                        }
                        else if (!IsEmptyBox(child))
                        {
                            remainingTop = Math.Min(remainingTop, top);
                            hasRemainingBox = true;
                        }
                    }

                    kept?.Add(children[i]);
                }

                if (kept is not null)
                {
                    parent.ReplaceInFlowChildren([.. kept]);
                    contentEnd = nextBottom;
                }

                if (next is null)
                    break;

                (parent, parentTop) = next.Value;
            }

            if (hasRemainingBox)
            {
                contentEnd = null;
            }

            return true;
        }

        bool HasUnprintedOutOfFlowBox(ReadOnlySpan<Fragment> fragments)
        {
            var pending = new Stack<Fragment>();
            foreach (var fragment in fragments)
            {
                pending.Push(fragment);
            }

            while (pending.TryPop(out var fragment))
            {
                if (fragment is BoxFragment { Box.IsOutOfFlow: true } box && finished?.Contains(box.Box) != true)
                    return true;

                foreach (var child in fragment.ChildrenSpan)
                {
                    pending.Push(child);
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Returns whether the boxes after the content of an anchor that ended before the break (see <see cref="BreakAnchor.FinishedAfter"/>)
    /// have content in the pages after it, such as an absolutely positioned box or a float pushed by the break.
    /// </summary>
    private static bool ContinuesInPages(BreakAnchor anchor, List<FragmentSlicer.PlacedFragment>[] placedFragments, int index)
    {
        if (anchor.GetAllFinishedAfter() is not { } finished)
            return false;

        var pending = new Stack<Fragment>();
        for (var i = index; i < placedFragments.Length; i++)
        {
            foreach (var (fragment, _) in placedFragments[i])
            {
                pending.Push(fragment);
            }
        }

        while (pending.TryPop(out var fragment))
        {
            if (fragment is BoxFragment { Box: var box } && (finished.Contains(box) || (box.IsOutOfFlow && IsInFinishedBox(box))))
                return true;

            foreach (var child in fragment.ChildrenSpan)
            {
                pending.Push(child);
            }
        }

        return false;

        bool IsInFinishedBox(ContainerBox box)
        {
            for (var ancestor = box.Parent; ancestor is not null; ancestor = ancestor.Parent)
            {
                if (finished.Contains(ancestor))
                    return true;
            }

            return false;
        }
    }

    private const double BreakAnchorEpsilon = 0.01;

    /// <summary>
    /// Returns the position of the inline content of a block container where its first line box starts, when it is not the start
    /// of that content (the block container is laid out from that position, see <see cref="LayoutContext.InlineResumes"/>), or null.
    /// </summary>
    private static InlineResume? GetResumedStart(BoxFragment box)
    {
        var children = box.ChildrenSpan;
        for (var i = 0; i < box.InFlowChildCount && i < children.Length; i++)
        {
            switch (children[i])
            {
                case BoxFragment { Box.IsOutOfFlow: true } or BoxFragment { Box.IsOutsideMarker: true }:
                    continue;
                case LineBoxFragment { StartPosition: { } start } when start.Item != 0 || start.Position != 0:
                    return start;
                default:
                    return null;
            }
        }

        return null;
    }

    private static BreakAnchor? FindBreakAnchorInOnNewStack(BoxFragment box, WritingDirection writingDirection, double position, double top, bool isParallelFlow)
        => StackGuard.RunOnNewStack(() => FindBreakAnchorIn(box, writingDirection, position, top, isParallelFlow));

    /// <summary>Returns the content after a break that crosses a box (see <see cref="FindBreakAnchor"/>), whose block-start border edge is at <paramref name="top"/>.</summary>
    private static BreakAnchor? FindBreakAnchorIn(BoxFragment box, WritingDirection writingDirection, double position, double top, bool isParallelFlow = false)
    {
        // (the recursion over the boxes that the break crosses continues on a new stack when they are deeply nested)
        if (!StackGuard.HasSufficientStack)
            return FindBreakAnchorInOnNewStack(box, writingDirection, position, top, isParallelFlow);

        if (box.WritingDirection.BlockStart != writingDirection.BlockStart || FragmentationFlow.IsMonolithic(box, writingDirection, scrollContainersAreMonolithic: false))
        {
            // (a multi-column container whose rows of columns are placed in the pages: the page starts in its columns, see
            // BreakAnchor.IsInColumns; not in an item of a row, whose content after the break must start at the same position)
            if (box.Box.Kind == ContainerBoxKind.Normal && box.Box.Style.Layout.IsMultiColumnContainer)
                return !isParallelFlow && box.Box.Style.Layout.WritingMode == writingDirection.WritingMode ? new BreakAnchor(box.Box, position - top) { IsInColumns = true } : null;

            // (a monolithic block-level box, such as an image, taller than the page, which the break slices: the page starts inside
            // it, see SlicedContent)
            if (box.Box.IsInlineBox || box.Box.IsAtomicInline || box.Box.Style.Layout.IsMultiColumnContainer)
                return null;

            return new BreakAnchor(box.Box, position - top) { SliceOffset = position - top };
        }

        // (a block container whose children are block-level, or whose line boxes may be laid out from a position of its content; not
        // a table part, whose children are side by side or are rows)
        if (box.Box.Kind is ContainerBoxKind.Normal && (!box.Box.Display.IsInternal || box.Box.Display.Internal == DisplayInternal.TableCell)
            && box.Box.Display.Inside is DisplayInside.Flow or DisplayInside.FlowRoot && !box.Box.Style.Layout.IsMultiColumnContainer)
        {
            return FindBreakAnchor(box.ChildrenSpan, box.Size, writingDirection, position, top, box, isParallelFlow);
        }

        bool rowsSideBySide;
        var isSingleRow = false;
        if (!IsRowContainer(box.Box, out rowsSideBySide))
        {
            // (a table row, a single-line row flex container: their children are the items of one row)
            if (!IsSingleRowContainer(box.Box))
                return null;

            isSingleRow = true;
            rowsSideBySide = true;
        }

        // The rows before the break, the ones after it and the one that the break crosses
        var children = box.ChildrenSpan;
        BoxFragment? crossed = null;
        var crossedTop = 0d;
        var crossedCount = 0;
        List<(BoxFragment Item, double Top)>? crossedItems = null;
        HashSet<ContainerBox>? following = null;
        HashSet<ContainerBox>? preceding = null;
        HashSet<ContainerBox>? spanning = null;
        BoxFragment? first = null;
        var firstTop = double.PositiveInfinity;

        // (the items of a grid and of a flex container that wraps are in rows, their tracks: the items of the row that the break
        // crosses are the items of that track, also the ones that end before the break or start after it, e.g. aligned in it)
        var itemTracks = rowsSideBySide && !isSingleRow ? GetItemTracks(box, position - top) : null;
        for (var i = 0; i < box.InFlowChildCount && i < children.Length; i++)
        {
            if (children[i] is not BoxFragment child || child.Box.IsOutOfFlow || child.Box.IsOutsideMarker)
                continue;

            var (childTop, childBottom, _) = FragmentationFlow.GetBlockRange(child, box.Size, writingDirection, top);
            if (isSingleRow)
            {
                (crossedItems ??= []).Add((child, childTop));
            }
            else if (itemTracks is { } tracks)
            {
                if (!ClassifyTrackItem(child, childTop, tracks, box))
                    return null;
            }
            else if (childTop >= position - BreakAnchorEpsilon)
            {
                (following ??= []).Add(child.Box);
                if (childTop < firstTop)
                {
                    first = child;
                    firstTop = childTop;
                }
            }
            else if (childBottom > position + BreakAnchorEpsilon)
            {
                crossed = child;
                crossedTop = childTop;
                crossedCount++;
                (crossedItems ??= []).Add((child, childTop));
            }
            else if (child.Box.Display.Internal is not (DisplayInternal.TableHeaderGroup or DisplayInternal.TableFooterGroup)
                && !(childBottom - childTop <= BreakAnchorEpsilon && child.ChildrenSpan.IsEmpty))
            {
                // (the header and the footer of a table are repeated in the pages)
                // (not an empty item, e.g. an empty paragraph between two forced breaks in a column flex container, placed in the page
                // after the second one, see ContinuesBeforeBreak: it has nothing to show in either page)
                (preceding ??= []).Add(child.Box);
            }
        }

        // (the items of a grid whose rows depend on its inline size are placed again after the break in the strip of another inline
        // size: they must be in their order)
        if (itemTracks is not null && IsAutoRepeatGridContainer(box.Box) && !IsPlacedInOrder(box, preceding, crossedItems, following))
            return null;

        // A break between the rows: the rows after it start the content
        if (crossedCount == 0 && !isSingleRow)
        {
            if (first is null)
                return null;

            // (the items of the first row of a grid after the break move down with the first of them, see BreakAnchor.PushedWith)
            HashSet<ContainerBox>? pushedWith = null;
            if (itemTracks is { } firstTracks && box.Box.Display.Inside == DisplayInside.Grid)
            {
                for (var i = 0; i < box.InFlowChildCount && i < children.Length; i++)
                {
                    if (children[i] is BoxFragment child && !ReferenceEquals(child, first) && following!.Contains(child.Box) && firstTracks.Items.TryGetValue(child, out var childTrack) && childTrack.Start == firstTracks.After)
                    {
                        (pushedWith ??= []).Add(child.Box);
                    }
                }
            }

            return new BreakAnchor(first.Box, position - firstTop, Container: box.Box, Following: following) { Preceding = preceding, IsInRows = true, PushedWith = pushedWith };
        }

        // A break inside a row whose items are side by side: the content after it in each item starts the content
        if (rowsSideBySide)
        {
            if (crossedItems is null)
                return null;

            // (without the tracks of the items, an item after the break that overlaps the crossed items may be an item of their row
            // aligned after the break: its position depends on the block size of the row)
            if (!isSingleRow && itemTracks is null && following is not null)
            {
                var crossedBottom = double.NegativeInfinity;
                foreach (var (item, itemTop) in crossedItems)
                {
                    crossedBottom = Math.Max(crossedBottom, itemTop + writingDirection.ToLogical(item.Size).Block);
                }

                foreach (var child in children[..Math.Min(box.InFlowChildCount, children.Length)])
                {
                    if (child is BoxFragment followingChild && following.Contains(followingChild.Box)
                        && FragmentationFlow.GetBlockRange(followingChild, box.Size, writingDirection, top).Top < crossedBottom - BreakAnchorEpsilon)
                        return null;
                }
            }

            return FindRowBreakAnchor(box, crossedItems, following, preceding, spanning, writingDirection, position);
        }

        // A break inside the only row that it crosses, when the rows are stacked: the content after it in that row starts the
        // content (the rows before it end before it, the rows after it start after it). When the rest of that row paints nothing
        // (its content ends before the break, see IsEmptyAfter), the rows after it start the content.
        if (crossedCount != 1)
            return null;

        if (FindBreakAnchorIn(crossed!, writingDirection, position, crossedTop, isParallelFlow) is not { SliceOffset: null, IsInColumns: false } inner)
        {
            return first is not null && IsEmptyAfter(crossed!, writingDirection, crossedTop, position)
                ? new BreakAnchor(first.Box, position - firstTop, Container: box.Box, Following: following) { Preceding = preceding, IsInRows = true, StartAfterEmptyRest = firstTop }
                : null;
        }

        if (preceding is not null && inner.Preceding is not null)
        {
            preceding.UnionWith(inner.Preceding);
        }

        // (the rows after it start after the content after the break of the items of a broken row: a cell that spans them does
        // not end its row, see MeasureRowBreak)
        var innerFollowing = inner.Following;
        if (inner.Items is not null && following is not null)
        {
            innerFollowing = innerFollowing is null ? following : [.. innerFollowing, .. following];
        }

        return inner with { Preceding = preceding ?? inner.Preceding, IsInRows = true, Following = innerFollowing };

        // Classifies an item of a grid or of a multi-line flex container in the rows before the break, after it, or of the row
        // that the break crosses, by its tracks (see GetItemTracks); false when it cannot be found again after the break
        bool ClassifyTrackItem(BoxFragment child, double childTop, (Dictionary<BoxFragment, (int Start, int End)> Items, int Crossed, int After) tracks, BoxFragment grid)
        {
            if (!tracks.Items.TryGetValue(child, out var itemTrack))
                return false;

            var isAutoRepeat = IsAutoRepeatGridContainer(grid.Box);
            if (itemTrack.End < tracks.Crossed || (tracks.Crossed < 0 && itemTrack.End < tracks.After))
            {
                (preceding ??= []).Add(child.Box);
                return true;
            }

            if (itemTrack.Start > tracks.Crossed && itemTrack.Start >= tracks.After)
            {
                (following ??= []).Add(child.Box);
                if (childTop < firstTop)
                {
                    first = child;
                    firstTop = childTop;
                }

                return true;
            }

            // (the items of a subgrid whose rows are the rows of a grid whose rows do not depend on its inline size are in the
            // rows of the grid: they are classified by the rows of the subgrid, the subgrid itself continues with them)
            if (grid.Box.Display.Inside == DisplayInside.Grid && !isAutoRepeat && IsRowSubgrid(child))
            {
                if (GetItemTracks(child, position - childTop) is not { } subgridTracks)
                    return false;

                var subgridChildren = child.ChildrenSpan;
                for (var k = 0; k < child.InFlowChildCount && k < subgridChildren.Length; k++)
                {
                    if (subgridChildren[k] is not BoxFragment subgridItem || subgridItem.Box.IsOutOfFlow)
                        continue;

                    var (subgridItemTop, _, _) = FragmentationFlow.GetBlockRange(subgridItem, child.Size, writingDirection, childTop);
                    if (!ClassifyTrackItem(subgridItem, subgridItemTop, subgridTracks, child))
                        return false;
                }

                return true;
            }

            if (itemTrack.Start == tracks.Crossed)
            {
                // (an item that spans the rows after the row continues beside them, as a table cell that spans rows; in a grid
                // whose rows depend on its inline size, the items after the row start the row after it, beside the item, see
                // GridPlacement.PlaceItems)
                crossedCount++;
                (crossedItems ??= []).Add((child, childTop));
                return true;
            }

            if (grid.Box.Display.Inside == DisplayInside.Grid && !isAutoRepeat
                && itemTrack.Start < (tracks.Crossed >= 0 ? tracks.Crossed : tracks.After) && itemTrack.End >= (tracks.Crossed >= 0 ? tracks.Crossed : tracks.After))
            {
                // (an item of a grid whose rows do not depend on its inline size that spans the rows before the row that the break
                // crosses, or the two rows that the break separates, continues beside them: it starts at the start of its first
                // row, before the start of the others)
                crossedCount++;
                (crossedItems ??= []).Add((child, childTop));
                (spanning ??= []).Add(child.Box);
                return true;
            }

            // (an item that spans the row that the break crosses and the rows before it in a grid whose rows depend on its inline
            // size)
            return false;
        }
    }

    /// <summary>
    /// Returns the content after a break inside a row whose items are side by side (a table row, a flex line, a grid row): the
    /// items are in the same row whatever the inline size (the cells of a table row, the items of a grid whose columns do not
    /// depend on its inline size; the items of a flex line and of a grid with <c>auto-fill</c> columns start a new line or row,
    /// see <see cref="LayoutContext.RowResumes"/>), and the content after the break in each item is found again in another
    /// inline size (a box, a line box of a block container). In the strip of another inline size, the content after the break
    /// of all the items starts at the same position (see <see cref="LayoutContext.AnchorPushes"/>): the items are not aligned in
    /// the row there (see <see cref="LayoutContext.ResumedRowItems"/>). A monolithic item that the break slices (an image)
    /// continues with its rest (see <see cref="BreakAnchor.SliceOffset"/>). Null when an item aligned in the block size of the
    /// row starts after the break, when an item does not start at the start of the row (but it is aligned in it), or has content
    /// after the break that cannot be found again.
    /// </summary>
    private static BreakAnchor? FindRowBreakAnchor(BoxFragment container, List<(BoxFragment Item, double Top)> crossed, HashSet<ContainerBox>? following, HashSet<ContainerBox>? preceding, HashSet<ContainerBox>? spanning, WritingDirection writingDirection, double position)
    {
        var isTableRow = container.Box.Display.Internal == DisplayInternal.TableRow;
        FlexContainerProperties? flexProperties = container.Box.Display.Inside == DisplayInside.Flex ? FlexContainerProperties.Get(container.Box) : null;
        if (flexProperties is { IsCrossReverse: true } or { IsWebkitBox: true })
            return null;

        // (the start of the row: the items that span the rows before it start before it)
        var rowTop = double.PositiveInfinity;
        foreach (var (item, itemTop) in crossed)
        {
            if (spanning?.Contains(item.Box) != true)
            {
                rowTop = Math.Min(rowTop, itemTop);
            }
        }

        List<BreakAnchor>? items = null;
        List<BreakAnchor>? nestedRows = null;
        HashSet<ContainerBox>? finished = null;
        var rowItems = new HashSet<ContainerBox>();
        foreach (var (item, itemTop) in crossed)
        {
            if (item.WritingDirection.BlockStart != writingDirection.BlockStart)
                return null;

            if (!isTableRow)
            {
                // (the items of a flex or grid row start at its block-start edge, or are aligned in it: an aligned item continues
                // at the start of the next page, see LayoutContext.ResumedRowItems; an aligned item that starts after the break
                // starts the next page whole, moved down to the content after the break of the other items, see
                // LayoutContext.AnchorPushes)
                var alignSelf = flexProperties is { } flex ? flex.GetAlignSelf(item.Box.Style.Layout) : BoxAlignment.GetAlignSelf(item.Box.Style.Layout, container.Box.Style.Layout);
                var isAligned = alignSelf.Keyword is not (AlignmentKeyword.Auto or AlignmentKeyword.Normal or AlignmentKeyword.Stretch or AlignmentKeyword.Start or AlignmentKeyword.SelfStart or AlignmentKeyword.FlexStart);
                if (isAligned && itemTop >= position - BreakAnchorEpsilon)
                {
                    rowItems.Add(item.Box);
                    (items ??= []).Add(new BreakAnchor(item.Box, 0));
                    continue;
                }

                if (!isAligned && spanning?.Contains(item.Box) != true && Math.Abs(itemTop - rowTop) > BreakAnchorEpsilon)
                    return null;
            }
            else if (Math.Abs(itemTop - rowTop) > BreakAnchorEpsilon)
            {
                // (the cells of a table row start at its block-start edge; a cell that spans the rows after its row continues beside
                // them)
                return null;
            }

            rowItems.Add(item.Box);

            // (a monolithic item, such as an image, that the break crosses is sliced: its rest continues at the start of the next
            // page, see SlicedContent; not a multi-column container, whose columns are fragmented)
            if (FragmentationFlow.IsMonolithic(item, writingDirection, scrollContainersAreMonolithic: false))
            {
                if (itemTop + writingDirection.ToLogical(item.Size).Block > position + BreakAnchorEpsilon)
                {
                    if (item.Box.Style.Layout.IsMultiColumnContainer)
                        return null;

                    (items ??= []).Add(new BreakAnchor(item.Box, position - itemTop) { SliceOffset = position - itemTop });
                    continue;
                }

                (finished ??= []).Add(item.Box);
                continue;
            }

            if (GetContentBlockEnd(item, writingDirection, itemTop) <= position + BreakAnchorEpsilon)
            {
                (finished ??= []).Add(item.Box);
                continue;
            }

            // (the content after the break of an item may start between the rows of a table or the items of a column flex container
            // of the item, which are moved down with the first of them, see LayoutContext.AnchorPushes)
            // (or inside a row of the item, whose items are items of the row, see BreakAnchor.NestedRows)
            if (FindBreakAnchorIn(item, writingDirection, position, itemTop, isParallelFlow: true) is not { } inner || (inner is { Items: null, Container: { } nested } && !IsPushableRowContainer(nested)))
                return null;

            if (inner.Preceding is not null)
            {
                (preceding ??= []).UnionWith(inner.Preceding);
            }

            if (inner.Items is { } nestedItems)
            {
                (items ??= []).AddRange(nestedItems);
                nestedRows ??= [];
                nestedRows.Add(inner with { NestedRows = null });
                if (inner.NestedRows is { } innerNestedRows)
                {
                    nestedRows.AddRange(innerNestedRows);
                }

                continue;
            }

            (items ??= []).Add(inner with { Preceding = null });
        }

        if (items is null)
            return null;

        return new BreakAnchor(items[0].Box, 0, Container: container.Box, Following: following) { Preceding = preceding, IsInRows = true, Items = items, Finished = finished, RowItems = rowItems, SpanningItems = spanning, NestedRows = nestedRows };
    }

    /// <summary>
    /// Returns the tracks of the items of a grid or of a multi-line row flex container (the first and the last row or flex line of
    /// each item, see <see cref="ParallelStructure"/>), the track that a break crosses (at <paramref name="position"/> from the
    /// block-start edge of the border box of the container), or -1 when it is between two tracks, and the first track after the
    /// break. Null when the tracks are not known.
    /// </summary>
    private static (Dictionary<BoxFragment, (int Start, int End)> Items, int Crossed, int After)? GetItemTracks(BoxFragment box, double position)
    {
        if (ParallelStructure.TryCreate(box) is not { Kind: ParallelStructureKind.FlexRow or ParallelStructureKind.Grid } structure)
            return null;

        var crossed = -1;
        var after = structure.Tracks.Length;
        for (var i = 0; i < structure.Tracks.Length; i++)
        {
            if (structure.Tracks[i].Start >= position - BreakAnchorEpsilon)
            {
                after = i;
                break;
            }

            if (structure.Tracks[i].End > position + BreakAnchorEpsilon)
            {
                crossed = i;
                after = i + 1;
                break;
            }
        }

        var items = new Dictionary<BoxFragment, (int Start, int End)>(structure.Items.Count);
        foreach (var (fragment, startTrack, endTrack, _, _) in structure.Items)
        {
            items[fragment] = (startTrack, endTrack);
        }

        return (items, crossed, after);
    }

    /// <summary>Returns the block-end edge of the in-flow content of a box and of its descendants (in the block axis of the strip), or its block-start edge when it has no content.</summary>
    private static double GetContentBlockEnd(BoxFragment box, WritingDirection writingDirection, double top)
    {
        var end = top;
        var children = box.ChildrenSpan;
        for (var i = 0; i < box.InFlowChildCount && i < children.Length; i++)
        {
            var (childTop, childBottom, _) = FragmentationFlow.GetBlockRange(children[i], box.Size, writingDirection, top);
            end = Math.Max(end, GetSubtreeBlockEnd(children[i], writingDirection, childTop, childBottom));
        }

        return end;
    }

    /// <summary>
    /// Returns whether the part of a box after a break paints nothing: all its content ends before the break (e.g. a box of a
    /// definite block size taller than its content, or a block formatting context root that contains the block-end margin of
    /// its last child), and it has no background, border, outline or shadow. The content after the break then starts with the
    /// box after it, laid out again in another inline size: nothing painted is lost (only the empty rest of the box).
    /// </summary>
    private static bool IsEmptyAfter(BoxFragment box, WritingDirection writingDirection, double top, double position)
    {
        if (box.Box.Kind is not (ContainerBoxKind.Normal or ContainerBoxKind.Anonymous) || box.Box.IsInlineBox || box.Box.IsAtomicInline
            || box.WritingDirection.BlockStart != writingDirection.BlockStart || FragmentationFlow.IsMonolithic(box, writingDirection, scrollContainersAreMonolithic: false)
            || Painter.GetDecorationBounds(box) is not null || box.Box.Style.GetComputedValue("outline-style") is not ("none" or "")
            || box.Box.Style.GetComputedValue("box-shadow") is not ("none" or ""))
        {
            return false;
        }

        return !HasContentAfter(box, writingDirection, top, position);
    }

    /// <summary>Returns whether the content of a box does not overflow it in the pages: it is clipped, or the box is not broken.</summary>
    private static bool HidesOverflow(BoxFragment box, WritingDirection writingDirection)
        => box.IsScrollContainer || (writingDirection.IsHorizontal ? box.ClipsOverflowY : box.ClipsOverflowX) || FragmentationFlow.IsMonolithic(box, writingDirection, scrollContainersAreMonolithic: false);

    /// <summary>Returns whether a box has content that ends after a position (not only empty boxes that paint nothing).</summary>
    /// <param name="inFlowOnly">Whether to ignore the content that does not continue in the next pages with the flow: the out-of-flow boxes, the content of the line boxes that overflows them, and the overflow hidden by a box.</param>
    private static bool HasContentAfter(BoxFragment box, WritingDirection writingDirection, double top, double position, bool inFlowOnly = false)
    {
        // (the descendants are visited with a stack, not recursively: the boxes may be deeply nested)
        var pending = new Stack<(Fragment Fragment, double Top)>();
        pending.Push((box, top));
        while (pending.TryPop(out var current))
        {
            foreach (var child in current.Fragment.ChildrenSpan)
            {
                if (inFlowOnly && child is BoxFragment { Box.IsOutOfFlow: true })
                    continue;

                var (childTop, childBottom, _) = FragmentationFlow.GetBlockRange(child, current.Fragment.Size, writingDirection, current.Top);
                if (childBottom > position + BreakAnchorEpsilon)
                {
                    // (not an empty box without block size that paints nothing, placed after the break by the margins that collapse
                    // through it: e.g. an empty paragraph in a block, an item of a column flex container, that contains its block-end
                    // margin and crosses the break)
                    if (childBottom - childTop <= BreakAnchorEpsilon && child is BoxFragment emptyBox && IsEmptyBox(emptyBox))
                        continue;

                    return true;
                }

                if (!inFlowOnly || (child is BoxFragment childBox && !HidesOverflow(childBox, writingDirection)))
                {
                    pending.Push((child, childTop));
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Returns whether the fragment of a box in a page has content of the flow: text, a line box that has a block size, or a box that
    /// has a block size and paints something, other than the out-of-flow boxes (a box that ends in a previous page has a fragment
    /// without block size in the page of an absolutely positioned descendant). An empty line box beside a block-level box in an
    /// inline box has no block size.
    /// </summary>
    private static bool HasInFlowContent(BoxFragment box, WritingDirection writingDirection)
    {
        // (the descendants are visited with a stack, not recursively: the boxes may be deeply nested)
        var pending = new Stack<Fragment>();
        pending.Push(box);
        while (pending.TryPop(out var current))
        {
            if (current is TextFragment)
                return true;

            if (writingDirection.ToLogical(current.Size).Block > BreakAnchorEpsilon
                && (current is not BoxFragment { Box.Kind: ContainerBoxKind.Normal or ContainerBoxKind.Anonymous } currentBox || Painter.GetDecorationBounds(currentBox) is not null))
            {
                return true;
            }

            foreach (var child in current.ChildrenSpan)
            {
                if (child is not BoxFragment { Box.IsOutOfFlow: true })
                {
                    pending.Push(child);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Returns whether a box and its descendants paint nothing: they have no line box, no replaced or monolithic content, and no
    /// background, border, outline or shadow (e.g. empty blocks).
    /// </summary>
    private static bool IsEmptyBox(BoxFragment box)
    {
        // (the descendants are visited with a stack, not recursively: the boxes may be deeply nested)
        var pending = new Stack<BoxFragment>();
        pending.Push(box);
        while (pending.TryPop(out var current))
        {
            if (current.Box.Kind is not (ContainerBoxKind.Normal or ContainerBoxKind.Anonymous) || current.Box.IsInlineBox || current.Box.IsAtomicInline
                || current.Box.Display.Inside is not (DisplayInside.Flow or DisplayInside.FlowRoot)
                || Painter.GetDecorationBounds(current) is not null || current.Box.Style.GetComputedValue("outline-style") is not ("none" or "")
                || current.Box.Style.GetComputedValue("box-shadow") is not ("none" or ""))
            {
                return false;
            }

            foreach (var child in current.ChildrenSpan)
            {
                if (child is not BoxFragment childBox)
                    return false;

                pending.Push(childBox);
            }
        }

        return true;
    }

    /// <summary>
    /// Returns whether a box is a container whose in-flow children are the items of one row, side by side: a table row, a
    /// single-line row flex container.
    /// </summary>
    private static bool IsSingleRowContainer(ContainerBox box)
    {
        if (box.Display.Internal == DisplayInternal.TableRow)
            return true;

        if (box.Kind is not (ContainerBoxKind.Normal or ContainerBoxKind.Anonymous) || box.Display.IsInternal || box.Display.Inside != DisplayInside.Flex)
            return false;

        return FlexContainerProperties.Get(box) is { IsRow: true, IsMultiLine: false, IsWebkitBox: false };
    }

    /// <summary>
    /// The positions of the content after the break of the items of a row broken by the break of a segment (see
    /// <see cref="BreakAnchor.Items"/>) in the strip of the segment: by item, the box whose space before it moves it
    /// (<see cref="LayoutContext.AnchorPushes"/>) and the position of its content after the break; and the position where the
    /// content of the segment starts: the lowest of them, not before the end of the content of the items that end before the
    /// break. Null when the row is not in the strip, or when its items are not in one row in it (e.g. the items of a flex line
    /// that do not fit in one line in another inline size).
    /// </summary>
    private static (List<(ContainerBox Box, double Position)> Items, double Start)? MeasureRowBreak(ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection, BreakAnchor anchor, Dictionary<ContainerBox, double>? pushes)
    {
        var positions = new List<(ContainerBox Box, double Position)>();
        var start = double.NegativeInfinity;
        foreach (var item in anchor.Items!)
        {
            if (FindBoxFragment(children, stripSize, writingDirection, item.Box, parentTop: 0) is not var (_, top))
                return null;

            // (the space before the first line box of a block container resumed at a line box is in its content box)
            var itemPosition = top + item.Offset + (item.Resume is not null && pushes is not null ? pushes.GetValueOrDefault(item.Box) : 0);
            if (item is { Slice: { } slice, SliceOffset: not null })
            {
                // (the content that the break slices has the same size in this strip: its rest continues the part in the previous
                // page)
                if (MeasureSlicedContent(children, stripSize, writingDirection, item) is not { } sliced || !sliced.HasSameSize(slice))
                    return null;

                itemPosition = sliced.Top + item.SliceOffset.GetValueOrDefault();
            }

            // (at a break between the rows of a container of the item, the rows after the break start after the first of them: they
            // are moved down with it)
            if (item is { Container: not null, Following: { } itemFollowing })
            {
                foreach (var box in itemFollowing)
                {
                    if (FindBoxFragment(children, stripSize, writingDirection, box, parentTop: 0) is (_, var followingTop) && followingTop < top - BreakAnchorEpsilon)
                        return null;
                }
            }

            positions.Add((item.Box, itemPosition));
            start = Math.Max(start, itemPosition);
        }

        // (the items of the row, and of each row broken in its items, are in one row, see MeasureRow)
        if (!MeasureRow(anchor, ref start, children, stripSize, writingDirection, pushes))
            return null;

        if (anchor.NestedRows is { } nestedRows)
        {
            foreach (var nestedRow in nestedRows)
            {
                if (!MeasureRow(nestedRow, ref start, children, stripSize, writingDirection, pushes))
                    return null;
            }
        }

        // (the items after the break are after the start: their content is not in the previous pages)
        if (!StartsAfter(anchor.Following, start, children, stripSize, writingDirection))
            return null;

        if (anchor.NestedRows is { } rows)
        {
            foreach (var nestedRow in rows)
            {
                if (!StartsAfter(nestedRow.Following, start, children, stripSize, writingDirection))
                    return null;
            }
        }

        return (positions, start);

        // Returns whether the items of a row are in one row: they start at the same position, before the space added to the margins
        // of the items moved down (see LayoutContext.AnchorPushes); the start is not before the end of the content of its finished
        // items
        static bool MeasureRow(BreakAnchor row, ref double start, ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection, Dictionary<ContainerBox, double>? pushes)
        {
            double? rowTop = null;
            foreach (var box in row.RowItems!)
            {
                if (FindBoxFragment(children, stripSize, writingDirection, box, parentTop: 0) is not var (_, itemTop))
                    return false;

                if (row.SpanningItems?.Contains(box) == true)
                    continue;

                if (pushes is not null && !row.Items!.Any(item => item.Resume is not null && ReferenceEquals(item.Box, box)))
                {
                    itemTop -= pushes.GetValueOrDefault(box);
                }

                if (rowTop is { } expected && Math.Abs(itemTop - expected) > BreakAnchorEpsilon)
                    return false;

                rowTop = itemTop;
            }

            if (row.Finished is { } finished)
            {
                foreach (var box in finished)
                {
                    if (FindBoxFragment(children, stripSize, writingDirection, box, parentTop: 0) is var (fragment, top))
                    {
                        // (the content of a monolithic item, such as an image, is the item itself)
                        var end = FragmentationFlow.IsMonolithic(fragment, writingDirection, scrollContainersAreMonolithic: false) ? top + writingDirection.ToLogical(fragment.Size).Block : GetContentBlockEnd(fragment, writingDirection, top);
                        start = Math.Max(start, end);
                    }
                }
            }

            // (the content of the rows before the break is in the previous pages: the start is after its end in this strip, e.g. a
            // table cell of a row before the broken row that spans it, whose lines end later in another inline size)
            if (row.Preceding is { } precedingRows)
            {
                foreach (var box in precedingRows)
                {
                    if (FindBoxFragment(children, stripSize, writingDirection, box, parentTop: 0) is not var (fragment, top))
                        continue;

                    if (box.Display.Internal != DisplayInternal.TableRow)
                    {
                        start = Math.Max(start, GetContentBlockEnd(fragment, writingDirection, top));
                        continue;
                    }

                    // (the cells of a table row may span the rows after it: their content, not their box)
                    var cells = fragment.ChildrenSpan;
                    for (var i = 0; i < fragment.InFlowChildCount && i < cells.Length; i++)
                    {
                        if (cells[i] is BoxFragment cell)
                        {
                            var (cellTop, _, _) = FragmentationFlow.GetBlockRange(cell, fragment.Size, writingDirection, top);
                            start = Math.Max(start, GetContentBlockEnd(cell, writingDirection, cellTop));
                        }
                    }
                }
            }

            // (when an item spans the rows before the broken row, its content after the break may start in them in this strip: the
            // start is after the end of the items of these rows, which are in the previous pages)
            if (row is { SpanningItems: not null, Preceding: { } preceding })
            {
                foreach (var box in preceding)
                {
                    if (FindBoxFragment(children, stripSize, writingDirection, box, parentTop: 0) is var (fragment, top))
                    {
                        start = Math.Max(start, top + writingDirection.ToLogical(fragment.Size).Block);
                    }
                }
            }

            return true;
        }

        static bool StartsAfter(HashSet<ContainerBox>? boxes, double start, ReadOnlySpan<Fragment> children, PhysicalSize stripSize, WritingDirection writingDirection)
        {
            if (boxes is not null)
            {
                foreach (var box in boxes)
                {
                    if (FindBoxFragment(children, stripSize, writingDirection, box, parentTop: 0) is (_, var top) && top < start - BreakAnchorEpsilon)
                        return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Returns the anchor of the break of a page when the content of the page starts with it (see <see cref="BreakAnchor.IsInRows"/>),
    /// else null: the rows before the break do not continue in it, the rows after the break and the anchor box are not in the
    /// previous page, and the anchor box is in it, starting with the line box of <see cref="BreakAnchor.Resume"/> (or with the rest
    /// of that line, when the break slices it: the anchor of the item is then its rest, see <see cref="BreakAnchor.SlicedLineOffset"/>).
    /// Then the content before the anchor is in the previous pages, and the content after it is laid out again from it.
    /// </summary>
    private static BreakAnchor? ResolveAnchorOfPage(BreakAnchor anchor, List<FragmentSlicer.PlacedFragment> previousPage, List<FragmentSlicer.PlacedFragment> page, WritingDirection writingDirection)
    {
        if (anchor.Preceding is { } preceding && ContainsAnyBox(page, preceding))
            return null;

        if (anchor.Following is { } following && ContainsAnyBox(previousPage, following))
            return null;

        if (anchor.Items is { } items)
        {
            // (the content after the break of each item of a broken row starts the page)
            List<BreakAnchor>? resolvedItems = null;
            for (var i = 0; i < items.Count; i++)
            {
                if (ResolveAnchorOfPage(items[i], previousPage, page, writingDirection) is not { } resolvedItem)
                    return null;

                if (!ReferenceEquals(resolvedItem, items[i]))
                {
                    resolvedItems ??= [.. items];
                    resolvedItems[i] = resolvedItem;
                }
            }

            // (the items that end before the break of the strip have no content in the page: their own break is not before it, and
            // they are not pushed to the page, e.g. an item that avoids breaks; the same for the rows broken in the items)
            if (!IsFinishedRowOfPage(anchor))
                return null;

            if (anchor.NestedRows is { } nestedRows)
            {
                foreach (var nestedRow in nestedRows)
                {
                    if ((nestedRow.Preceding is { } nestedPreceding && ContainsAnyBox(page, nestedPreceding))
                        || (nestedRow.Following is { } nestedFollowing && ContainsAnyBox(previousPage, nestedFollowing))
                        || !IsFinishedRowOfPage(nestedRow))
                        return null;
                }
            }

            return resolvedItems is null ? anchor : anchor with { Items = resolvedItems };
        }

        if (FindFirstFragment(page, anchor.Box) is not { } fragment)
            return null;

        // (the content that the break slices is in both pages, and its part in the page starts at the break: the break of its
        // own flow is the break of the strip)
        if (anchor.SliceOffset is { } sliceOffset)
            return FindFirstFragment(previousPage, anchor.Box) is not null && FindBlockOffset(page, anchor.Box, writingDirection) is { } offset && Math.Abs(offset + sliceOffset) <= BreakAnchorEpsilon ? anchor : null;

        if (anchor.Resume is { } resume)
        {
            // (the first line box of the page is the line of the anchor)
            var fragmentTop = FindBlockOffset(page, anchor.Box, writingDirection);
            LineBoxFragment? firstLine = null;
            var firstLineTop = 0d;
            foreach (var child in fragment.ChildrenSpan)
            {
                if (child is LineBoxFragment line)
                {
                    firstLine = line;
                    firstLineTop = FragmentationFlow.GetBlockRange(line, fragment.Size, writingDirection, fragmentTop.GetValueOrDefault()).Top;
                    break;
                }
            }

            if (firstLine?.StartPosition != resume)
                return null;

            // (the line box is not in the previous page; a line sliced by the break, which could not be pushed to the next page, is
            // in both: its rest starts the page at the offset of the break)
            if (FindFirstFragment(previousPage, anchor.Box) is { } previousFragment)
            {
                foreach (var child in previousFragment.ChildrenSpan)
                {
                    if (child is LineBoxFragment { StartPosition: var previousStart } && previousStart == resume)
                    {
                        return anchor is { SlicedLineOffset: { } slicedOffset, Slice: not null } && fragmentTop is not null && Math.Abs(firstLineTop + slicedOffset) <= BreakAnchorEpsilon
                            ? anchor with { SliceOffset = slicedOffset }
                            : null;
                    }
                }
            }

            return anchor;
        }

        return FindFirstFragment(previousPage, anchor.Box) is null ? anchor : null;

        // Returns whether the finished items of a broken row have no content in the page
        bool IsFinishedRowOfPage(BreakAnchor row)
        {
            if (row.Finished is { } finished)
            {
                foreach (var box in finished)
                {
                    if (FindFirstFragment(page, box) is { } finishedFragment && (FindFirstFragment(previousPage, box) is null || HasContentStartingInPage(finishedFragment, previousPage)))
                        return false;
                }
            }

            return true;
        }

        // Returns whether a fragment has a line box or a box whose content is not in the previous page
        static bool HasContentStartingInPage(Fragment fragment, List<FragmentSlicer.PlacedFragment> previousPage)
        {
            foreach (var child in fragment.ChildrenSpan)
            {
                if (child is LineBoxFragment || (child is BoxFragment childBox && FindFirstFragment(previousPage, childBox.Box) is null) || HasContentStartingInPage(child, previousPage))
                    return true;
            }

            return false;
        }

        // Returns the block offset in the page of the first fragment of a box, or null
        static double? FindBlockOffset(List<FragmentSlicer.PlacedFragment> fragments, ContainerBox box, WritingDirection writingDirection)
        {
            foreach (var (fragment, offset) in fragments)
            {
                if (Find(fragment, offset.Block, box, writingDirection) is { } result)
                    return result;
            }

            return null;

            static double? Find(Fragment fragment, double top, ContainerBox box, WritingDirection writingDirection)
            {
                if (fragment is BoxFragment boxFragment && ReferenceEquals(boxFragment.Box, box))
                    return top;

                foreach (var child in fragment.ChildrenSpan)
                {
                    if (Find(child, FragmentationFlow.GetBlockRange(child, fragment.Size, writingDirection, top).Top, box, writingDirection) is { } result)
                        return result;
                }

                return null;
            }
        }

        static BoxFragment? FindFirstFragment(List<FragmentSlicer.PlacedFragment> fragments, ContainerBox box)
        {
            foreach (var (fragment, _) in fragments)
            {
                if (Find(fragment, box) is { } result)
                    return result;
            }

            return null;

            static BoxFragment? Find(Fragment fragment, ContainerBox box)
            {
                if (fragment is BoxFragment boxFragment && ReferenceEquals(boxFragment.Box, box))
                    return boxFragment;

                foreach (var child in fragment.ChildrenSpan)
                {
                    if (Find(child, box) is { } result)
                        return result;
                }

                return null;
            }
        }
    }

    /// <summary>Returns whether fragments of a page contain a fragment of one of the boxes (not the header and the footer of a table, which are repeated in the pages).</summary>
    private static bool ContainsAnyBox(List<FragmentSlicer.PlacedFragment> fragments, HashSet<ContainerBox> boxes)
    {
        foreach (var (fragment, _) in fragments)
        {
            if (Contains(fragment))
                return true;
        }

        return false;

        bool Contains(Fragment fragment)
        {
            if (fragment is BoxFragment box && boxes.Contains(box.Box) && box.Box.Display.Internal is not (DisplayInternal.TableHeaderGroup or DisplayInternal.TableFooterGroup))
                return true;

            foreach (var child in fragment.ChildrenSpan)
            {
                if (Contains(child))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Returns whether a box is a container whose rows (its in-flow children, in the block axis) are the same whatever its inline
    /// size: a table wrapper box (the captions and the table grid box), a table grid box (the row groups), a row group (the
    /// rows), a single-line column flex container (the items), and a grid container whose columns do not depend on its inline
    /// size (no <c>auto-fill</c> nor <c>auto-fit</c> repetition, not a subgrid: the items are placed in the same rows), a grid
    /// container whose items are placed in the order of the items (see <see cref="IsAutoRepeatGridContainer"/>: the items after a
    /// break between its rows start a new row in another inline size), and a multi-line row flex container (see
    /// <see cref="IsFlexLineContainer"/>: its flex lines are the rows, the items after a break between them start a new flex line
    /// in another inline size). <paramref name="sideBySide"/> is whether rows may be side by
    /// side (the items of a grid row or of a flex line): a break can only be found again between its rows.
    /// </summary>
    private static bool IsRowContainer(ContainerBox box, out bool sideBySide)
    {
        sideBySide = false;
        if (box.Kind is ContainerBoxKind.TableWrapper or ContainerBoxKind.TableGrid)
            return true;

        if (box.Display.Internal is DisplayInternal.TableRowGroup or DisplayInternal.TableHeaderGroup or DisplayInternal.TableFooterGroup)
            return true;

        if (box.Kind is not (ContainerBoxKind.Normal or ContainerBoxKind.Anonymous) || box.Display.IsInternal)
            return false;

        switch (box.Display.Inside)
        {
            case DisplayInside.Flex:
                var flex = box.Style.Layout.Flex;
                if (IsFlexLineContainer(box))
                {
                    sideBySide = true;
                    return true;
                }

                return flex.Direction is FlexDirection.Column or FlexDirection.ColumnReverse && flex.Wrap == FlexWrap.NoWrap;

            case DisplayInside.Grid:
                var columns = box.Style.Layout.Grid.TemplateColumns;
                sideBySide = true;
                // (a subgrid of the columns of its grid has the number of columns that it spans: its rows are its own, unless it is
                // also a subgrid of the rows, whose items are in the rows of its grid, see FindBreakAnchorIn)
                return (columns.AutoRepeat is null && (!columns.IsSubgrid || !box.Style.Layout.Grid.TemplateRows.IsSubgrid)) || IsAutoRepeatGridContainer(box);

            default:
                return false;
        }
    }

    /// <summary>
    /// Returns whether the rows of a container in an item of a broken row can be moved down from the first row after the break
    /// (see <see cref="LayoutContext.AnchorPushes"/>): the row groups of a table grid box and the rows of a row group (in
    /// <c>TableLayoutAlgorithm</c>), the items of a single-line column flex container (in <c>FlexLayoutAlgorithm</c>).
    /// </summary>
    private static bool IsPushableRowContainer(ContainerBox box)
    {
        if (box.Kind == ContainerBoxKind.TableGrid || box.Display.Internal == DisplayInternal.TableRowGroup)
            return true;

        // (the items of the first row of a grid whose rows do not depend on its inline size, see BreakAnchor.PushedWith)
        if (box.Kind is ContainerBoxKind.Normal or ContainerBoxKind.Anonymous && !box.Display.IsInternal && box.Display.Inside == DisplayInside.Grid)
            return !IsAutoRepeatGridContainer(box) && box.Style.Layout.Grid.TemplateColumns.AutoRepeat is null && !box.Style.Layout.Grid.TemplateRows.IsSubgrid;

        return box.Kind is ContainerBoxKind.Normal or ContainerBoxKind.Anonymous && !box.Display.IsInternal && box.Display.Inside == DisplayInside.Flex
            && FlexContainerProperties.Get(box) is { IsRow: false, IsMainReverse: false, IsMultiLine: false, IsWebkitBox: false };
    }

    /// <summary>
    /// Returns whether a box is a multi-line row flex container whose flex lines are stacked in the block axis in the order of the
    /// items (<c>flex-wrap: wrap</c>, not balanced, not a <c>-webkit-box</c>): the items after a break between two of its flex
    /// lines start a new flex line in the strip of another inline size (see <see cref="LayoutContext.RowResumes"/>).
    /// </summary>
    private static bool IsFlexLineContainer(ContainerBox box)
    {
        if (box.Kind is not (ContainerBoxKind.Normal or ContainerBoxKind.Anonymous) || box.Display.IsInternal || box.Display.Inside != DisplayInside.Flex)
            return false;

        var properties = FlexContainerProperties.Get(box);
        return properties is { IsRow: true, IsMultiLine: true, IsCrossReverse: false, IsBalanced: false, IsWebkitBox: false };
    }

    /// <summary>
    /// Returns whether a grid item is a subgrid whose rows are the rows of its grid (<c>grid-template-rows: subgrid</c>): its items
    /// are in the rows of the grid.
    /// </summary>
    private static bool IsRowSubgrid(BoxFragment item) => item.Box.LayoutState is GridContainerState { Subgrid: { Rows: not null } input } subgrid && input.Pass == subgrid.Pass;

    /// <summary>
    /// Returns whether a box is a grid container whose number of columns depends on its inline size (an <c>auto-fill</c> or
    /// <c>auto-fit</c> repetition of its columns, not a subgrid) and whose items are placed in rows (<c>grid-auto-flow: row</c>,
    /// dense or not): the items after a break between two of its rows start a new row in the strip of another inline size (see
    /// <see cref="LayoutContext.RowResumes"/>). The items must be in their order at the break (see <see cref="IsPlacedInOrder"/>).
    /// </summary>
    private static bool IsAutoRepeatGridContainer(ContainerBox box)
    {
        if (box.Kind is not (ContainerBoxKind.Normal or ContainerBoxKind.Anonymous) || box.Display.IsInternal || box.Display.Inside != DisplayInside.Grid)
            return false;

        var grid = box.Style.Layout.Grid;
        return grid.TemplateColumns.AutoRepeat is not null && !grid.TemplateColumns.IsSubgrid && !grid.TemplateRows.IsSubgrid && !grid.AutoFlow.IsColumn;
    }

    /// <summary>
    /// Returns whether the items of a grid container with <c>auto-fill</c> or <c>auto-fit</c> columns (see
    /// <see cref="IsAutoRepeatGridContainer"/>) are in their order at a break: the items whose row is placed by the auto-placement
    /// (in order-modified document order, the order of their fragments) are the items before the break, then the items of the row
    /// that the break crosses, then the items after the break, and the items with a definite row are before the break. In the strip
    /// of another inline size, the items after the break start a new row after the rows of the items before it, and after the rows of
    /// the items with a definite row (see <see cref="RowResume.Preceding"/>); with <c>dense</c> packing, they do not fill the holes
    /// before it (see <see cref="GridPlacement.PlaceItems"/>).
    /// </summary>
    private static bool IsPlacedInOrder(BoxFragment box, HashSet<ContainerBox>? preceding, List<(BoxFragment Item, double Top)>? crossed, HashSet<ContainerBox>? following)
    {
        var group = 0;
        var children = box.ChildrenSpan;
        for (var i = 0; i < box.InFlowChildCount && i < children.Length; i++)
        {
            if (children[i] is not BoxFragment child || child.Box.IsOutOfFlow)
                continue;

            var itemGrid = child.Box.Style.Layout.Grid;
            var isDefinite = !IsAutomatic(itemGrid.RowStart) || !IsAutomatic(itemGrid.RowEnd);
            var itemGroup = preceding?.Contains(child.Box) == true ? 0 : following?.Contains(child.Box) == true ? 2 : 1;
            if (isDefinite)
            {
                if (itemGroup != 0)
                    return false;

                continue;
            }

            if (itemGroup == 1 && crossed?.Exists(item => ReferenceEquals(item.Item, child)) != true)
                return false;

            if (itemGroup < group)
                return false;

            group = itemGroup;
        }

        return true;

        static bool IsAutomatic(GridLine line) => line.IsAuto || line.IsSpan;
    }

    /// <summary>
    /// Returns whether the in-flow content of a box has a forced page break between two siblings (or a change of the page name,
    /// when <paramref name="namesBreak"/>).
    /// </summary>
    private static bool ContainsForcedPageBreak(PageBreakRules rules, BoxFragment box, bool namesBreak)
    {
        // (a loop with an explicit stack: the boxes can be nested deeper than the stack of the thread can recurse)
        var pending = new Stack<BoxFragment>();
        pending.Push(box);
        while (pending.TryPop(out var current))
        {
            if (current.Box.EstablishesIndependentChildrenLayout || UsedContainment.HasLayoutContainment(current.Box))
                continue;

            var children = current.ChildrenSpan;
            BoxFragment? previous = null;
            for (var i = 0; i < current.InFlowChildCount && i < children.Length; i++)
            {
                if (children[i] is not BoxFragment child || child.Box.IsOutOfFlow)
                    continue;

                if (previous is not null && (PageBreakRules.IsForced(previous.Box.Style.Layout.Fragmentation.BreakAfter) || PageBreakRules.IsForced(child.Box.Style.Layout.Fragmentation.BreakBefore)
                    || (namesBreak && !string.Equals(rules.GetEndPageValue(previous), rules.GetStartPageValue(child), StringComparison.Ordinal))))
                    return true;

                pending.Push(child);
                previous = child;
            }
        }

        return false;
    }

    /// <summary>Returns the block-end edge of a fragment and of its descendants (in the block axis of the strip).</summary>
    private static double GetSubtreeBlockEnd(Fragment fragment, WritingDirection writingDirection, double top, double bottom)
    {
        // (a loop with an explicit stack: the fragments can be nested deeper than the stack of the thread can recurse)
        var end = bottom;
        if (fragment.ChildrenSpan.IsEmpty)
            return end;

        var pending = new Stack<(Fragment Fragment, double Top)>();
        pending.Push((fragment, top));
        while (pending.TryPop(out var item))
        {
            foreach (var child in item.Fragment.ChildrenSpan)
            {
                var (childTop, childBottom, _) = FragmentationFlow.GetBlockRange(child, item.Fragment.Size, writingDirection, item.Top);
                end = Math.Max(end, childBottom);
                if (child.ChildrenSpan.Length > 0)
                {
                    pending.Push((child, childTop));
                }
            }
        }

        return end;
    }

    /// <summary>
    /// Returns the pages of the document from the breaks of the strip (https://drafts.csswg.org/css-page-3/#page-model): the name
    /// of each page is the start page value of the content after its break (or the used page value of the box broken by it),
    /// and a blank page is inserted before a page that starts after a forced break to a left or right page when the page would
    /// be on the other side (https://drafts.csswg.org/css-break-3/#valdef-break-before-left). The first page is a right page
    /// when the pages progress from left to right, unless the content starts with a forced break to a side.
    /// </summary>
    private List<(ContentPage Content, PageSelection Selection, bool HasContent)> GetPageSequence(PageBreakRules rules, Fragment[] children, PhysicalSize stripSize, WritingDirection writingDirection, List<FragmentainerBreak> breaks, BoxFragment? rootFragment, bool rightToLeft, double segmentStart, PageSelection? previousPage)
    {
        var result = new List<(ContentPage, PageSelection, bool)>(breaks.Count + 1);
        var cursor = new PageStartCursor();
        var interruptCheck = Scripting.RunningScript.InterruptCheck;
        for (var i = 0; i <= breaks.Count; i++)
        {
            interruptCheck?.Invoke();
            var start = i == 0 ? segmentStart : breaks[i - 1].Position;
            var (name, side) = i == 0 && rootFragment is not null && previousPage is null
                ? (rules.GetStartPageValue(rootFragment), GetLeadingSide(rootFragment))
                : FindPageStart(rules, children, stripSize, writingDirection, start, cursor);
            var content = new ContentPage(start, name, side);
            bool isLeft;
            if (result.Count == 0 && previousPage is null)
            {
                isLeft = side switch
                {
                    BreakBetween.Left => true,
                    BreakBetween.Right => false,
                    BreakBetween.Recto => rightToLeft,
                    BreakBetween.Verso => !rightToLeft,
                    _ => rightToLeft,
                };
            }
            else
            {
                var previous = result.Count > 0 ? result[^1].Item2 : previousPage!.Value;
                isLeft = !previous.IsLeft;
                var wantsLeft = side switch
                {
                    BreakBetween.Left => true,
                    BreakBetween.Right => false,
                    BreakBetween.Recto => rightToLeft,
                    BreakBetween.Verso => !rightToLeft,
                    _ => (bool?)null,
                };

                if (wantsLeft is { } left && left != isLeft)
                {
                    result.Add((content, new PageSelection(name, IsFirst: false, IsLeft: isLeft, IsBlank: true), false));
                    isLeft = !isLeft;
                }
            }

            result.Add((content, new PageSelection(name, IsFirst: result.Count == 0 && previousPage is null, IsLeft: isLeft, IsBlank: false), true));
        }

        return result;
    }

    /// <summary>
    /// Returns the page name and the side of the page that starts at a position of the strip: the start page value of the first
    /// box that starts at or after the position, and the forced break to a side between it and the box before it (or the used
    /// page value of the box that the position breaks, without side).
    /// </summary>
    /// <remarks>
    /// The children that a search passes are before the position: the search of a position after it starts from the child where the
    /// previous one stopped (see <paramref name="cursor"/>), so the searches of all the pages read each child once.
    /// </remarks>
    private (string Name, BreakBetween Side) FindPageStart(PageBreakRules rules, ReadOnlySpan<Fragment> children, PhysicalSize parentSize, WritingDirection writingDirection, double position, PageStartCursor? cursor = null)
    {
        const double Epsilon = 0.01;
        BoxFragment? parent = null;
        var parentTop = 0d;
        cursor?.MoveTo(position);
        var depth = 0;

        // (the boxes that the position breaks are entered with a loop: a recursion into deeply nested boxes would overflow the stack)
        while (true)
        {
            var (i, previous) = cursor is null ? (0, null) : cursor.Get(depth, parent);
            BoxFragment? next = null;
            var nextTop = 0d;
            var inFlowCount = parent is null ? children.Length : Math.Min(parent.InFlowChildCount, children.Length);
            for (; i < inFlowCount; i++)
            {
                PageStartReadCount++;
                var child = children[i];
                if (child is BoxFragment { Box.IsOutOfFlow: true } or BoxFragment { Box.IsOutsideMarker: true })
                    continue;

                var (top, bottom, _) = FragmentationFlow.GetBlockRange(child, parentSize, writingDirection, parentTop);
                if (top >= position - Epsilon)
                {
                    cursor?.Set(depth, i, previous);
                    if (child is not BoxFragment box || box.Box.IsInlineBox || box.Box.IsAtomicInline)
                        break;

                    var side = GetSide(box.Box.Style.Layout.Fragmentation.BreakBefore);
                    for (var first = PageBreakRules.GetEdgeChild(box, first: true); first is not null && side == BreakBetween.Auto; first = PageBreakRules.GetEdgeChild(first, first: true))
                    {
                        side = GetSide(first.Box.Style.Layout.Fragmentation.BreakBefore);
                    }

                    for (var last = previous; last is not null && side == BreakBetween.Auto; last = PageBreakRules.GetEdgeChild(last, first: false))
                    {
                        side = GetSide(last.Box.Style.Layout.Fragmentation.BreakAfter);
                    }

                    return (rules.GetStartPageValue(box), side);
                }

                if (bottom > position + Epsilon && child is BoxFragment container && !FragmentationFlow.IsMonolithic(container, writingDirection, scrollContainersAreMonolithic: false) && container.WritingDirection.BlockStart == writingDirection.BlockStart)
                {
                    next = container;
                    nextTop = top;
                    break;
                }

                previous = child as BoxFragment;
            }

            cursor?.Set(depth, i, previous);
            if (next is null)
                return (parent is null ? "" : rules.GetUsedPageValue(parent.Box), BreakBetween.Auto);

            depth++;

            children = next.ChildrenSpan;
            parentSize = next.Size;
            parent = next;
            parentTop = nextTop;
        }
    }

    /// <summary>
    /// The children where the searches of the starts of the pages stopped, by depth (see <see cref="FindPageStart"/>): the ones before
    /// them end before the positions searched so far.
    /// </summary>
    private sealed class PageStartCursor
    {
        private readonly List<(BoxFragment? Parent, int Index, BoxFragment? Previous)> _levels = [];
        private double _position = double.NegativeInfinity;

        /// <summary>Starts the search of a position: the children are read again when it is before the previous one.</summary>
        public void MoveTo(double position)
        {
            if (!(position >= _position))
            {
                _levels.Clear();
            }

            _position = position;
        }

        /// <summary>Returns the index of the first child to read in a box, and the in-flow box before it.</summary>
        public (int Index, BoxFragment? Previous) Get(int depth, BoxFragment? parent)
        {
            if (depth < _levels.Count)
            {
                var level = _levels[depth];
                if (ReferenceEquals(level.Parent, parent))
                    return (level.Index, level.Previous);

                _levels.RemoveRange(depth, _levels.Count - depth);
            }

            _levels.Add((parent, 0, null));
            return (0, null);
        }

        /// <summary>Records the child where the search stopped in a box.</summary>
        public void Set(int depth, int index, BoxFragment? previous) => _levels[depth] = (_levels[depth].Parent, index, previous);
    }

    /// <summary>Returns the forced break to a side that starts the content of a box (its break-before value and the ones of its first children).</summary>
    private static BreakBetween GetLeadingSide(BoxFragment box)
    {
        for (BoxFragment? current = box; current is not null; current = PageBreakRules.GetEdgeChild(current, first: true))
        {
            if (GetSide(current.Box.Style.Layout.Fragmentation.BreakBefore) is not BreakBetween.Auto and var side)
                return side;
        }

        return BreakBetween.Auto;
    }

    private static BreakBetween GetSide(BreakBetween value) => value is BreakBetween.Left or BreakBetween.Right or BreakBetween.Recto or BreakBetween.Verso ? value : BreakBetween.Auto;

    /// <summary>
    /// Paints a page (https://drafts.csswg.org/css-page-3/#painting): the background and the borders of the page box, the
    /// page-margin boxes whose <c>z-index</c> is negative, then the document in the page area (its canvas background covers the
    /// padding box of the page box), then the other page-margin boxes. As in Blink, each page-margin box is painted atomically, as a stacking
    /// context, in the order of its <c>z-index</c> (<c>auto</c> is 0), then in the order of the boxes (from the top-left
    /// corner, clockwise). The display list is in the coordinates of the page box. A document whose root element generates no
    /// box has blank pages. Without <paramref name="paper"/>, the page is painted over a transparent sheet.
    /// </summary>
    internal DisplayList PaintPage(LayoutPage page, bool paper = true)
    {
        using var suspension = _document.GetStyleEngine().SuspendUpdates();
        var geometry = page.Geometry;
        var builder = new DisplayListBuilder();

        // The page sheet is white paper
        if (paper)
        {
            builder.Add(new DrawPaintItem(new DisplayPaint(DisplayColor.White)));
        }

        List<(BoxFragment Fragment, int ZIndex)>? marginBoxes = null;
        var viewport = _boxTree?.Viewport;
        // (as in Gecko, a document whose root element generates no box prints blank pages, without page boxes)
        if (geometry.Style is { } style && viewport is { IsEmpty: false })
        {
            // As in the browsers, the background of the page box covers the whole page, its margins included (whatever its
            // background-clip), and its images are positioned in the page box (see Painter.PaintBackground); its borders are in
            // the page margins
            var borderBox = geometry.BorderBox;
            var backgroundStyle = style.CreateOverriddenStyle([("border-top-style", "none"), ("border-right-style", "none"), ("border-bottom-style", "none"), ("border-left-style", "none")]);
            var background = new ContainerBox(ContainerBoxKind.Normal, backgroundStyle, Display.Block, style.Element, StyleEngine.PageContextPseudoElement);
            var backgroundFragment = new BoxFragment(background, borderBox.Size, geometry.Border, geometry.Padding, geometry.Margin, children: null) { Offset = borderBox.Offset };
            var borderStyle = style.CreateOverriddenStyle([("background-color", "transparent"), ("background-image", "none")]);
            var pageBox = new ContainerBox(ContainerBoxKind.Normal, borderStyle, Display.Block, style.Element, StyleEngine.PageContextPseudoElement);
            var pageBoxFragment = new BoxFragment(pageBox, borderBox.Size, geometry.Border, geometry.Padding, geometry.Margin, children: null) { Offset = borderBox.Offset };
            var sheet = new BoxFragment(viewport, geometry.PageSize, default, default, default, [backgroundFragment, pageBoxFragment]);
            builder.AddList(PaintPageDecoration(sheet));

            if (page.MarginBoxes is { Count: > 0 } boxes)
            {
                marginBoxes = new List<(BoxFragment, int)>(boxes.Count);
                foreach (var box in boxes)
                {
                    marginBoxes.Add((box, int.TryParse(box.Box.Style.GetComputedValue("z-index"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var zIndex) ? zIndex : 0));
                }

                // (a stable sort: the boxes keep their order for the same z-index)
                marginBoxes = [.. marginBoxes.OrderBy(static box => box.ZIndex)];
                PaintMarginBoxes(negative: true);
            }
        }

        // The document is painted in the page area; as in Blink, its canvas background covers the padding box of the page box,
        // and the content that overflows it is clipped
        // (the document is painted at the position of the page area, which may be fractional: its painting is snapped to the
        // device pixels of the page)
        // (the content of a scaled page is scaled from the origin of the page area, see PrintOptions.Scale)
        var area = geometry.PageArea;
        var paddingBox = geometry.PaddingBox;
        builder.Save();
        builder.Add(new ClipRectItem(paddingBox));
        if (geometry.ContentScale != 1)
        {
            builder.Transform(DisplayMatrix.Translation(area.X, area.Y).PreConcat(DisplayMatrix.Scale(geometry.ContentScale, geometry.ContentScale)).PreConcat(DisplayMatrix.Translation(-area.X, -area.Y)));
        }

        builder.AddList(Painter.PaintPageContent(this, _document, page.Content, new PhysicalOffset(area.X, area.Y)));
        builder.Restore();
        PaintMarginBoxes(negative: false);
        return builder.ToDisplayList(geometry.PageSize);

        void PaintMarginBoxes(bool negative)
        {
            if (marginBoxes is null || viewport is null)
                return;

            // (the headers and the footers of the pages are not a part of the content of the document)
            builder.IsRepeated = true;
            foreach (var (fragment, zIndex) in marginBoxes)
            {
                if (zIndex < 0 == negative)
                {
                    var sheet = new BoxFragment(viewport, geometry.PageSize, default, default, default, [fragment]);
                    builder.AddList(PaintPageDecoration(sheet));
                }
            }

            builder.IsRepeated = false;
        }
    }

    /// <summary>
    /// Paints a decoration of a page (the background and the borders of the page box, a margin box). Its painting order is much
    /// smaller than the one of the content of the page, so it neither uses nor replaces the size of the painting order of the last
    /// painting (<see cref="LastPaintOrderCount"/>), which stays the one of the content.
    /// </summary>
    private DisplayList PaintPageDecoration(BoxFragment sheet)
    {
        var lastPaintOrderCount = LastPaintOrderCount;
        LastPaintOrderCount = 0;
        try
        {
            return Painter.Paint(this, _document, sheet, PhysicalOffset.Zero, DisplayColor.Transparent);
        }
        finally
        {
            LastPaintOrderCount = lastPaintOrderCount;
        }
    }
}
