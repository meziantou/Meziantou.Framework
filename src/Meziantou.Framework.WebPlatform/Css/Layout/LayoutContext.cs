using Meziantou.Framework.WebPlatform.Infra;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The state of a layout pass of a document (see <see cref="LayoutEngine"/>): the initial containing block, the environment,
/// the buffers reused by the formatting contexts, and the hooks of the layout steps that interleave with the style (the
/// size container queries).
/// </summary>
internal sealed class LayoutContext
{
    internal LayoutContext(LayoutEngine engine, Document document, MediaEnvironment environment)
    {
        Engine = engine;
        Document = document;
        Environment = environment;
        Pass = engine.LayoutCount + 1;
        BoxTreeContentsVersion = engine.BoxTree?.ContentsVersion ?? 0;
        ContainingBlocks = new ContainingBlockCache(engine);

        // https://drafts.csswg.org/css-display/#initial-containing-block: the size of the viewport (the iframe for a nested
        // browsing context, see StyleEngine.CreateEnvironment)
        ViewportSize = new PhysicalSize(environment.Width, environment.Height);
        InitialContainingBlockSize = ViewportSize;
        ScrollbarThickness = document.BrowsingContext is { } browsingContext ? browsingContext.Top.Viewport.EffectiveScrollbarThickness : 0;
    }

    /// <summary>
    /// The number of units of work (see <see cref="CountWork"/>) between two checks of the limits of the running script: the
    /// layout of so many characters takes less than a millisecond and a few megabytes.
    /// </summary>
    private const int WorkPerInterruptCheck = 4096;

    /// <summary>The check of the limits of the script that forces the layout, or null when the host lays out the document.</summary>
    private readonly Action? _interruptCheck = RunningScript.InterruptCheck;
    private int _workBeforeInterruptCheck = WorkPerInterruptCheck;

    /// <summary>
    /// Counts the work of the layout, in characters of text (a line box counts as <see cref="LineWork"/> characters), and checks the
    /// limits of the running script periodically: one operation of a script can lay out a text of any length. The layout that
    /// throws is discarded by <see cref="LayoutEngine"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CountWork(int count)
    {
        _workBeforeInterruptCheck -= count;
        if (_workBeforeInterruptCheck < 0)
        {
            CheckInterrupt();
        }
    }

    /// <summary>The work of a line box or of an inline formatting context, without its text (see <see cref="CountWork"/>).</summary>
    internal const int LineWork = 32;

    /// <summary>The work of the layout of a box, without its contents (see <see cref="CountWork"/>).</summary>
    internal const int BoxWork = 64;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CheckInterrupt()
    {
        _workBeforeInterruptCheck = WorkPerInterruptCheck;
        _interruptCheck?.Invoke();
    }

    public LayoutEngine Engine { get; }

    /// <summary>The containing blocks of the absolutely positioned boxes found in the pass.</summary>
    internal ContainingBlockCache ContainingBlocks { get; }

    /// <summary>
    /// The intrinsic sizes of the column spanners of the multi-column container whose content is being measured
    /// (<see cref="MultiColumnFormattingContext.ComputeIntrinsicInlineSizes"/>), or null: the spanners are not content of the columns.
    /// </summary>
    internal ColumnSpannerIntrinsicSizes? ColumnSpannerSizes { get; set; }

    /// <summary>The number of multi-column containers whose strip is being laid out: a multi-column container laid out in a strip is nested (see <see cref="NestedColumns"/>).</summary>
    internal int MultiColumnDepth { get; set; }

    /// <summary>
    /// The number of block containers whose children are being laid out to trim the margins adjacent to their block-end edge:
    /// each of them may lay out its children twice (see <see cref="BlockFormattingContext.MaxNestedBlockEndMarginTrimDepth"/>).
    /// </summary>
    internal int BlockEndMarginTrimDepth { get; set; }

    /// <summary>
    /// The number of munder, mover and munderover elements whose children all stretch along the inline axis and are being laid out:
    /// each of them lays out its children twice (see <see cref="MathFormattingContext.MaxNestedInlineStretchDepth"/>).
    /// </summary>
    internal int MathInlineStretchDepth { get; set; }

    /// <summary>
    /// Whether a limit of the number of layouts of the nested boxes was reached in the pass (e.g. <see cref="NestedLineClampRelayoutCount"/>):
    /// the next nested boxes got a cheaper layout, so the result of the pass depends on the number of boxes it laid out again,
    /// which the layout result cache reduces (see <see cref="LayoutEngine.VerifyIncrementalLayout"/>).
    /// </summary>
    internal bool ReachedRelayoutLimit { get; set; }

    /// <summary>The number of line-clamp containers whose contents are being laid out (see <see cref="LineClamp.Layout"/>).</summary>
    internal int LineClampDepth { get; set; }

    /// <summary>The number of layouts of the line-clamp containers nested in another one, after their first layout (see <see cref="LineClamp.Layout"/>).</summary>
    internal int NestedLineClampRelayoutCount { get; set; }

    /// <summary>The number of boxes that avoid the floats being laid out again in a layout opportunity beside the floats (see <see cref="BlockFormattingContext"/>).</summary>
    internal int FloatAvoiderRelayoutDepth { get; set; }

    /// <summary>
    /// The number of layouts of the boxes that avoid the floats in a layout opportunity beside the floats, during the layout of
    /// another one laid out again for the same reason, in the pass (see <see cref="BlockFormattingContext.MaxNestedFloatAvoiderRelayouts"/>).
    /// </summary>
    internal int NestedFloatAvoiderRelayoutCount { get; set; }

    /// <summary>The number of steps the line boxes were moved down along the float areas defined by <c>shape-outside</c> in the pass (see <see cref="ExclusionSpace.ShapeStep"/>).</summary>
    internal int ShapeStepCount { get; set; }

    /// <summary>
    /// The largest number of vertices and rows of the float areas read in a layout pass (see <see cref="ShapeWork"/>): beyond it, the lines are
    /// next to the margin boxes of the floats. A page of a few kilobytes can have thousands of lines next to float areas of thousands of
    /// vertices, which each line reads at each step (see <see cref="ExclusionSpace.ShapeStep"/>).
    /// </summary>
    internal const long MaxShapeWork = 250_000_000;

    /// <summary>The number of vertices and rows of the float areas defined by <c>shape-outside</c> read by the lines in the pass (see <see cref="FloatShape.ReadCount"/>).</summary>
    internal long ShapeWork { get; private set; }

    /// <summary>Returns the space available to a line next to the float areas of a block formatting context (see <see cref="ExclusionSpace.GetOpportunity"/>).</summary>
    internal LayoutOpportunity GetLineOpportunity(ExclusionSpace exclusions, double blockStart, double blockSize, double lineLeft, double inlineSize, bool skipsConstantShape = false)
    {
        var usesFloatAreas = ShapeWork < MaxShapeWork;
        ReachedRelayoutLimit |= !usesFloatAreas;
        var readCount = exclusions.ShapeReadCount;
        var opportunity = exclusions.GetOpportunity(blockStart, blockSize, lineLeft, inlineSize, usesFloatAreas, skipsConstantShape, isLine: true);
        readCount = exclusions.ShapeReadCount - readCount;
        ShapeWork += readCount;
        Engine.ShapeReadCount += readCount;
        return opportunity;
    }

    private GeneratedTextBudget _marginBoxText;

    /// <summary>The length of the texts generated in the margin boxes of the pages of the pass (see <see cref="GeneratedTextBudget"/>).</summary>
    internal ref GeneratedTextBudget MarginBoxText => ref _marginBoxText;

    /// <summary>The number of lines laid out in the current layout of the viewport to balance the lines next to floats (<c>text-wrap-style: balance</c>).</summary>
    internal int BalancedLineLayoutCount { get; set; }

    /// <summary>The number of boxes with position options being laid out with one of them (see <see cref="AnchorPositioning.Layout"/>).</summary>
    internal int AnchorPositionOptionDepth { get; set; }

    /// <summary>The number of layouts of the boxes with position options nested in another one (see <see cref="AnchorPositioning.Layout"/>).</summary>
    internal int NestedAnchorPositionOptionCount { get; set; }

    /// <summary>The number of scroll containers being laid out again with the scrollbars that their overflow needs (see <see cref="FormattingContext.Layout"/>).</summary>
    internal int ScrollbarRelayoutDepth { get; set; }

    /// <summary>The number of layouts of the scroll containers nested in another one laid out again for its scrollbars, after their first layout (see <see cref="FormattingContext.Layout"/>).</summary>
    internal int NestedScrollbarRelayoutCount { get; set; }

    /// <summary>The scrollbars of the last layout of the scroll containers in the pass: the first guess of their next layout in the pass (see <see cref="FormattingContext.Layout"/>).</summary>
    private Dictionary<ContainerBox, Scrollbars>? _lastScrollbars;

    /// <summary>Records the scrollbars of the last layout of a scroll container in the pass (see <see cref="TryGetLastScrollbars"/>).</summary>
    internal void SetLastScrollbars(ContainerBox box, Scrollbars scrollbars) => (_lastScrollbars ??= [])[box] = scrollbars;

    /// <summary>Returns the scrollbars of the last layout of a scroll container in the pass, when it was laid out in the pass.</summary>
    internal bool TryGetLastScrollbars(ContainerBox box, out Scrollbars scrollbars)
    {
        scrollbars = Scrollbars.None;
        return _lastScrollbars is not null && _lastScrollbars.TryGetValue(box, out scrollbars);
    }

    /// <summary>
    /// Whether the layout that measures the remaining space of the line boxes of a group (<c>text-group-align</c>, see
    /// <see cref="TextGroupAlignment"/>) is in progress: the groups of its contents are measured, but not aligned.
    /// </summary>
    internal bool MeasuresTextGroup { get; set; }

    /// <summary>Whether a group laid out by the layout that measures an enclosing group (see <see cref="MeasuresTextGroup"/>) was not aligned: that layout is not kept.</summary>
    internal bool HasUnalignedTextGroup { get; set; }

    /// <summary>The states of the nested multi-column containers laid out in the strip of the outermost one: they keep the layout pass until it is fragmented.</summary>
    internal List<MultiColumnState> NestedColumnStates { get; } = [];

    private readonly Dictionary<ContainerBox, List<(ContentArea Content, SegmentResumes Resumes, int Depth, NestedColumnTrials Trials)>> _nestedColumnTrials = [];

    /// <summary>
    /// Returns the block sizes tried for the columns of a nested multi-column container (see <see cref="NestedColumnTrials"/>): the
    /// ones of its other strips in the strip of the outermost fragmentation context, when their layouts have the same inputs.
    /// </summary>
    /// <param name="box">The container.</param>
    /// <param name="content">The content box of the container.</param>
    /// <param name="resumes">The content after the break of the strip of the outer fragmentation context.</param>
    /// <param name="depth">The number of fragmentation contexts that the container is nested in.</param>
    /// <param name="createFlow">Lays out the strip that the block sizes are tried on.</param>
    internal NestedColumnTrials GetNestedColumnTrials(ContainerBox box, in ContentArea content, SegmentResumes resumes, int depth, Func<FragmentationFlow> createFlow)
    {
        // (an outside marker is placed by the first line box of a single layout)
        if (content.OutsideMarker is not null)
            return new NestedColumnTrials(createFlow);

        // (the inputs of the layout of the strip, see MultiColumnFormattingContext.LayoutStrip)
        var inputs = new ContentArea(content.WritingDirection, LogicalOffset.Zero, content.InlineSize, content.BlockSize)
        {
            TrimsBlockStartMargins = content.TrimsBlockStartMargins,
            TrimsBlockEndMargins = content.TrimsBlockEndMargins,
            IsBlockSizeIndefinite = content.IsBlockSizeIndefinite,
            IsTableCellMeasure = content.IsTableCellMeasure,
            QuirksPercentageBlockSize = content.QuirksPercentageBlockSize,
            AnonymousPercentageBlockSize = content.PercentageBlockSize,
        };

        if (!_nestedColumnTrials.TryGetValue(box, out var list))
        {
            list = [];
            _nestedColumnTrials.Add(box, list);
        }

        foreach (var item in list)
        {
            if (item.Depth == depth && item.Content == inputs && item.Resumes == resumes)
                return item.Trials;
        }

        var trials = new NestedColumnTrials(createFlow);
        list.Add((inputs, resumes, depth, trials));
        return trials;
    }

    /// <summary>The nested multi-column containers of the strip are fragmented (or laid out again): their states no longer need the layout pass.</summary>
    internal void ClearNestedColumnStates()
    {
        foreach (var nestedState in NestedColumnStates)
        {
            nestedState.Clear();
        }

        NestedColumnStates.Clear();
        _nestedColumnTrials.Clear();
    }

    /// <summary>
    /// The floats of the strip that is being laid out that the multi-column layout pushed to the start of a fragmentainer (see
    /// <see cref="FloatPush"/>): they are placed at or below a position of their block formatting context. Null otherwise.
    /// </summary>
    internal Dictionary<ContainerBox, FloatPush>? FloatPushes { get; set; }

    /// <summary>
    /// The fragmentainers of the grid lanes containers of the strip that is being laid out that are fragmented in their stacking
    /// axis (see <see cref="GridLanesBreaks"/>): their items are placed in each fragmentainer. Null otherwise.
    /// </summary>
    internal Dictionary<ContainerBox, GridLanesBreaks>? GridLanesBreaks { get; set; }

    /// <summary>
    /// The block containers of the strip that is being laid out whose line boxes start at a position of their inline content
    /// (see <see cref="InlineResume"/>): the content of a page of another inline size that starts between two of their line
    /// boxes (see <c>LayoutEngine.LayoutPageSegment</c>). Null otherwise.
    /// </summary>
    internal Dictionary<ContainerBox, InlineResume>? InlineResumes { get; set; }

    /// <summary>
    /// The multi-line flex containers and the grid containers of the strip that is being laid out whose items after a break start
    /// a new flex line or a new grid row: the content of a page of another inline size that starts between two of their flex
    /// lines or grid rows (see <c>LayoutEngine.LayoutPageSegment</c>). The first of these items in the order of the items starts
    /// a line or a row. Null otherwise.
    /// </summary>
    internal Dictionary<ContainerBox, RowResume>? RowResumes { get; set; }

    /// <summary>
    /// The space added before the content after a break of the items of a row broken by a page of another inline size (a table
    /// row, a flex line, a grid row: see <c>LayoutEngine.LayoutPageSegment</c>), so that the content after the break of all the
    /// items starts at the same position of the strip: by block container whose line boxes start at a position of its inline
    /// content (see <see cref="InlineResumes"/>), the space before its first line box; by block-level box, the space before it;
    /// by item of a flex line or of a grid row, or of a single-line column flex container, the space added to its block-start
    /// margin; by row or row group of a table, the space before it. Null otherwise.
    /// </summary>
    internal Dictionary<ContainerBox, double>? AnchorPushes { get; set; }

    /// <summary>
    /// The identifier of the layout of the strip whose inputs change the sizes of its boxes, or 0: each layout of the strip of the pages
    /// (see <c>LayoutEngine.LayoutPageSegment</c>) has its own content after a break (<see cref="InlineResumes"/>, <see cref="RowResumes"/>) and its own <see cref="AnchorPushes"/>, so the intrinsic
    /// block sizes measured in another one are not valid in it (e.g. the block size of a flex item of a column flex container
    /// whose line boxes are moved down). The strip of a nested multi-column container, which is laid out again for the fragmentation of the
    /// strip that contains it (see <see cref="MultiColumnState"/>), has the content after the break of that strip, and its identifier.
    /// </summary>
    internal int StripLayoutCount { get; set; }

    /// <summary>
    /// The items of a row broken by a page of another inline size (see <see cref="AnchorPushes"/>: the cells of a table row, the
    /// items of a flex line or of a grid row): the contents of the cells and the items that are not stretched are aligned at the
    /// block-start edge of the row (as in Blink, the cells of a fragmented row are not aligned), so that the content after the
    /// break does not depend on the block size of the row. Null otherwise.
    /// </summary>
    internal HashSet<ContainerBox>? ResumedRowItems { get; set; }

    /// <summary>
    /// The floats and the absolutely positioned boxes printed in the pages before the strip of a page of another inline size that
    /// is being laid out (see <c>LayoutEngine.LayoutPageSegment</c>): they have no fragment in the strip, which would print them
    /// again, and the content after the break is not placed beside these floats. Null otherwise.
    /// </summary>
    internal HashSet<ContainerBox>? FinishedBoxes { get; set; }

    /// <summary>
    /// The floats of the strip that is being laid out, and of its nested multi-column containers, that are fragmented apart from the
    /// flow of their containing block (see <see cref="Layout.SeparatedFloats"/>). Null otherwise.
    /// </summary>
    internal SeparatedFloats? SeparatedFloats { get; set; }

    /// <summary>
    /// Returns the content after the break of the strip of a page of another inline size (<see cref="InlineResumes"/>,
    /// <see cref="RowResumes"/>, <see cref="AnchorPushes"/>, <see cref="ResumedRowItems"/>, <see cref="FinishedBoxes"/>) and the floats that are fragmented apart (<see cref="SeparatedFloats"/>): the
    /// nested multi-column containers of the strip lay out their content again with it, once the strip is laid out (see
    /// <see cref="MultiColumnState"/>).
    /// </summary>
    internal SegmentResumes GetSegmentResumes() => new(InlineResumes, RowResumes, AnchorPushes, ResumedRowItems, FinishedBoxes, SeparatedFloats);

    /// <summary>Sets the content after the break of the strip of a page of another inline size (see <see cref="GetSegmentResumes"/>) and returns the previous one.</summary>
    internal SegmentResumes SetSegmentResumes(SegmentResumes resumes)
    {
        var previous = GetSegmentResumes();
        (InlineResumes, RowResumes, AnchorPushes, ResumedRowItems, FinishedBoxes, SeparatedFloats) = resumes;
        return previous;
    }

    /// <summary>
    /// The inputs of the layout of the strip that is being laid out that depend on its fragmentation, and the records of the
    /// boxes whose layout may depend on it (see <see cref="Layout.StripRelayout"/>). Null otherwise (also in the strips of the
    /// nested multi-column containers).
    /// </summary>
    internal StripRelayout? StripRelayout { get; set; }

    /// <summary>Whether a box is being laid out in the area of its next fragments (see <see cref="InlineVariant"/>).</summary>
    internal bool LaysOutNextFragments { get; set; }

    /// <summary>
    /// The position of the block-start margin edge of the floats laid out in a strip (<see cref="MultiColumnDepth"/>), in their
    /// block formatting context: the multi-column layout converts the positions of the strip to them (see <see cref="FloatPush"/>).
    /// </summary>
    internal Dictionary<ContainerBox, double> FloatPlacements { get; } = [];

    /// <summary>
    /// The number of the layout pass: the caches attached to the boxes for a pass (e.g. <see cref="ContainerBox.IntrinsicSizesCache"/>)
    /// are valid while it matches, and in the next passes while the layout result cache keeps them (see <see cref="IsCacheOfPreviousPassValid"/>).
    /// </summary>
    public int Pass { get; }

    /// <summary>The flex items that the flex layouts of the pass do not use anymore (see <see cref="FlexLayoutAlgorithm.FlexItem.Rent"/>).</summary>
    internal List<FlexLayoutAlgorithm.FlexItem> FreeFlexItems { get; } = [];

    /// <summary>
    /// The version of the contents of the box tree when the pass started (see <see cref="BoxTree.ContentsVersion"/>): the layout
    /// result cache returns again in the pass only the fragments of a pass that did not build boxes again (see <see cref="LayoutResultCache"/>).
    /// </summary>
    internal int BoxTreeContentsVersion { get; }

    public Document Document { get; }

    /// <summary>The environment the styles were computed with (the viewport size, the device pixel ratio...).</summary>
    public MediaEnvironment Environment { get; }

    /// <summary>The size of the viewport, including its scrollbars (<c>innerWidth</c>, <c>innerHeight</c>).</summary>
    public PhysicalSize ViewportSize { get; internal set; }

    /// <summary>
    /// The size of the initial containing block (https://drafts.csswg.org/css-display/#initial-containing-block): the viewport
    /// without its classic scrollbars (set by the layout of the viewport).
    /// </summary>
    public PhysicalSize InitialContainingBlockSize { get; internal set; }

    /// <summary>The thickness of the classic scrollbars (<see cref="ViewportOptions.ScrollbarThickness"/>), 0 for the overlay scrollbars or without browsing context.</summary>
    public double ScrollbarThickness { get; }

    /// <summary>Whether the document is in quirks mode (https://quirks.spec.whatwg.org/).</summary>
    public bool IsQuirksMode => Document.Mode == DocumentMode.Quirks;

    /// <summary>
    /// Whether the document is in quirks mode or in limited-quirks mode: the line height calculation quirk and the blocks ignore
    /// line-height quirk apply (https://quirks.spec.whatwg.org/#the-line-height-calculation-quirk).
    /// </summary>
    public bool UsesLineHeightQuirks => Document.Mode != DocumentMode.NoQuirks;

    /// <summary>
    /// Returns an instance of the inline layout algorithm, with its buffers (the line breaker, the bidi resolver, the text):
    /// the instances are reused by the layout engine. An atomic inline laid out by an inline formatting context rents another one.
    /// </summary>
    internal InlineLayoutAlgorithm RentInlineLayout() => Engine.RentInlineLayout();

    /// <summary>Returns an instance of the inline layout algorithm to the pool of the layout engine.</summary>
    internal void ReturnInlineLayout(InlineLayoutAlgorithm algorithm) => Engine.ReturnInlineLayout(algorithm);

    /// <summary>
    /// The data of the items of the inline formatting contexts measured during the pass, reused by their layout (see
    /// <see cref="InlineLayoutAlgorithm.InlineItemsData"/>).
    /// </summary>
    internal Dictionary<ContainerBox, InlineLayoutAlgorithm.InlineItemsData>? InlineItemsData { get; set; }

    /// <summary>
    /// The anchor elements by anchor name (https://drafts.csswg.org/css-anchor-position-1/#name), built by the first anchor query of
    /// the pass (see <see cref="AnchorQuery"/>).
    /// </summary>
    internal AnchorNameIndex? AnchorNameIndex { get; set; }

    /// <summary>
    /// Builds again the boxes of the contents of a container whose descendants were styled again (see <see cref="BoxTree.RebuildContents"/>),
    /// and updates the data of the pass that refer to them.
    /// </summary>
    internal void RebuildContents(ContainerBox box)
    {
        if (Engine.BoxTree is not { } boxTree)
            return;

        if (boxTree.RebuildContents(box))
        {
            AnchorNameIndex?.OnContentsRebuilt(box);
        }
        else
        {
            AnchorNameIndex = null;
        }
    }

    /// <summary>
    /// The boxes of the lists of the absolutely positioned boxes laid out by a containing block (see <see cref="AnchorQuery"/>),
    /// extended as the boxes are laid out (<c>Count</c>: the number of fragments of the list in the set).
    /// </summary>
    internal Dictionary<List<BoxFragment>, (int Count, HashSet<ContainerBox> Boxes)> LaidOutBoxes => field ??= new(ReferenceEqualityComparer.Instance);

    /// <summary>The embellished operators of the MathML boxes, found once during the pass (see <see cref="MathOperatorCache"/>).</summary>
    internal MathOperatorCache MathOperators => field ??= new();

    private static bool IsBlockSizeQueryContainer(ContainerBox box)
        => box.Kind != ContainerBoxKind.Replaced && (box.Style.Layout.ContainerType & ContainerType.Size) != ContainerType.Normal && UsedContainment.CanApplySizeContainment(box);

    /// <summary>
    /// Whether the pass uses the results of the previous passes (see <see cref="LayoutResultCache"/>), and the intrinsic sizes they
    /// computed: false when the layout engine does not (e.g. a document with scroll navigation controls, the printing), and for the
    /// layout that verifies the incremental layout (see <see cref="LayoutEngine.VerifyIncrementalLayout"/>). The pass may still use its own
    /// results again (see <see cref="ReusesLayoutsOfPass"/>).
    /// </summary>
    public bool UsesLayoutCache { get; init; }

    /// <summary>
    /// Whether the pass uses again its own results: the measures of the boxes, and the fragments of its discarded layouts (see
    /// <see cref="BeginLayoutUse"/>). The time of the layout of nested boxes that are laid out twice by their parent (e.g. the grid
    /// items, the cells of the tables) would be exponential otherwise. False for the layout that verifies the incremental layout, which
    /// lays out all the boxes.
    /// </summary>
    public bool ReusesLayoutsOfPass { get; init; }

    /// <summary>
    /// Whether the results of the boxes being laid out are kept for the next passes: not in a fragmentation context, where the layout of
    /// a box also depends on the fragmentainers. They are only used again in the layout of the same strip then (see <see cref="Strip"/>).
    /// </summary>
    internal bool KeepsLayoutsForNextPasses => UsesLayoutCache && MultiColumnDepth == 0 && FloatPushes is null && GridLanesBreaks is null;

    /// <summary>
    /// The identifier of the layout of the strip of a fragmentation context that is in progress, or 0 outside of the strips: each
    /// layout of a strip has its own inputs (e.g. <see cref="FloatPushes"/>), and its fragments are fragmented once it is laid out.
    /// </summary>
    internal int Strip { get; private set; }

    private int _lastStrip;

    /// <summary>Starts the layout of a strip (see <see cref="Strip"/>), and returns the values to restore with <see cref="EndStrip"/>.</summary>
    /// <param name="hasInputs">Whether the strip has inputs that change the sizes of its boxes: the measures made outside of it are not valid in it (see <see cref="StripLayoutCount"/>).</param>
    internal (int Strip, int StripLayoutCount) BeginStrip(bool hasInputs)
    {
        var previous = (Strip, StripLayoutCount);
        if (Strip == 0)
        {
            _stripRecords?.Clear();
        }

        Strip = ++_lastStrip;
        if (hasInputs)
        {
            StripLayoutCount = _lastStrip;
        }

        return previous;
    }

    /// <summary>Ends the layout of a strip (see <see cref="BeginStrip"/>).</summary>
    internal void EndStrip((int Strip, int StripLayoutCount) previous) => (Strip, StripLayoutCount) = previous;

    private StripRecords? _stripRecords;

    /// <summary>
    /// The records of the strip being laid out by boxes whose layout may be used again (see <see cref="Layout.StripRecords"/>), or null
    /// when no result can be used again.
    /// </summary>
    internal StripRecords? StripRecords => Strip != 0 && CurrentLayoutUse > 0 ? _stripRecords ??= new StripRecords() : null;

    /// <summary>
    /// The number of layouts whose effects outside of their fragments are needed by the next passes (see <see cref="PreventLayoutCaching"/>):
    /// the results of the boxes being laid out are not kept when it changes during their layout.
    /// </summary>
    internal int LayoutCachingPreventionCount { get; private set; }

    /// <summary>The number of results of the previous passes, and of the discarded layouts of the pass, used by the pass (see <see cref="LayoutResultCache"/>).</summary>
    internal int LayoutCacheHitCount { get; set; }

    /// <summary>
    /// The layouts whose fragments may be discarded by the formatting contexts that requested them (see <see cref="BeginLayoutUse"/>):
    /// the parent of each one (the use that was current when it began, 0 for none) and whether its fragment was discarded.
    /// </summary>
    private List<(int Parent, bool Discarded)>? _layoutUses;

    /// <summary>
    /// The innermost layout whose fragment may be discarded by its caller (see <see cref="BeginLayoutUse"/>), or 0: the fragments
    /// returned by <see cref="LayoutBox"/> are tagged with it (<see cref="BoxFragment.LayoutUse"/>).
    /// </summary>
    internal int CurrentLayoutUse { get; private set; }

    /// <summary>
    /// Starts a layout whose fragment the caller may discard (e.g. a grid item laid out to measure its contribution to the rows,
    /// laid out again in its grid area): the fragments returned by <see cref="LayoutBox"/> until <see cref="EndLayoutUse"/> are
    /// tagged with the returned identifier, and the caller calls <see cref="DiscardLayoutUse"/> once it does not use the fragment
    /// anymore. The layout result cache returns again in the same pass only the fragments of discarded layouts (see <see cref="LayoutResultCache"/>).
    /// </summary>
    /// <param name="previous">The use to restore with <see cref="EndLayoutUse"/>.</param>
    /// <returns>The identifier of the layout, or 0 when the pass does not use its own results again.</returns>
    internal int BeginLayoutUse(out int previous)
    {
        previous = CurrentLayoutUse;
        if (!ReusesLayoutsOfPass)
            return 0;

        var uses = _layoutUses ??= [];
        uses.Add((previous, false));
        CurrentLayoutUse = uses.Count;
        return CurrentLayoutUse;
    }

    /// <summary>Ends a layout started by <see cref="BeginLayoutUse"/>.</summary>
    internal void EndLayoutUse(int previous) => CurrentLayoutUse = previous;

    /// <summary>
    /// Records that the fragment of a layout started by <see cref="BeginLayoutUse"/> was discarded: its caller does not read it
    /// anymore, nor places it, and it is not in the fragment tree of the pass.
    /// </summary>
    internal void DiscardLayoutUse(int use)
    {
        if (use > 0)
        {
            _layoutUses![use - 1] = (_layoutUses[use - 1].Parent, true);
        }
    }

    /// <summary>
    /// Returns whether a fragment returned by <see cref="LayoutBox"/> in this pass is only used by discarded layouts (see
    /// <see cref="DiscardLayoutUse"/>): the last layout that returned it, and the layouts that returned its ancestors in this pass
    /// since then (e.g. an ancestor returned again by the layout result cache, which makes it the parent of its children again).
    /// </summary>
    internal bool IsOnlyUsedByDiscardedLayouts(BoxFragment fragment)
    {
        // (the parent of a fragment is set when its parent is created, or used again by the layout result cache: the parents
        // that are not returned by LayoutBox, e.g. the line boxes, are crossed; a fragment returned by a previous pass ends the
        // chain: the ancestors of the layout that returned the fragment in this pass are not its parents)
        for (Fragment? current = fragment; current is not null; current = current.Parent)
        {
            if (current is not BoxFragment { LayoutPass: not 0 and var pass } box)
                continue;

            if (pass != Pass)
                break;

            if (!IsLayoutUseDiscarded(box.LayoutUse))
                return false;
        }

        return true;
    }

    /// <summary>Returns whether a layout started by <see cref="BeginLayoutUse"/>, or one of the layouts that contain it, was discarded.</summary>
    private bool IsLayoutUseDiscarded(int use)
    {
        while (use > 0)
        {
            var (parent, discarded) = _layoutUses![use - 1];
            if (discarded)
                return true;

            use = parent;
        }

        return false;
    }

    /// <summary>
    /// Prevents the layout result cache from keeping the results of the boxes being laid out (the box and its ancestors): the
    /// layout has effects outside of the fragments that the next passes need (e.g. the size of a size container is recorded for
    /// the container queries, the boxes of the cues of a video are built again).
    /// </summary>
    internal void PreventLayoutCaching() => LayoutCachingPreventionCount++;

    /// <summary>
    /// Whether a cache of a box computed by a previous pass (its intrinsic sizes, see <see cref="IntrinsicSizesCache"/>) can be used:
    /// the pass uses the layout result cache, the cache was computed for the same generation of the layout engine and the same
    /// initial containing block, and the box is not laid out in a fragmentation context. The caches are dropped with the results
    /// of the boxes when the box tree changes (see <see cref="LayoutResultCache.Invalidate"/>).
    /// </summary>
    internal bool IsCacheOfPreviousPassValid(int generation, PhysicalSize initialContainingBlockSize)
        => UsesLayoutCache && generation >= 0 && generation == Engine.LayoutCacheGeneration && initialContainingBlockSize == InitialContainingBlockSize
            && MultiColumnDepth == 0 && ColumnSpannerSizes is null && FloatPushes is null && GridLanesBreaks is null;

    /// <summary>The generation a cache computed now is valid for (see <see cref="IsCacheOfPreviousPassValid"/>): -1 when the computation prevented the caching (it is valid for the pass only).</summary>
    internal int GetCacheGeneration(int preventionCountBefore) => UsesLayoutCache && preventionCountBefore == LayoutCachingPreventionCount ? Engine.LayoutCacheGeneration : -1;

    // (a lambda that captures the parameters of a method is allocated by each call of the method: it is in its own method)
    private BoxFragment LayoutBoxOnNewStack(ContainerBox box, ConstraintSpace space) => StackGuard.RunOnNewStack(() => LayoutBox(box, space));

    /// <summary>The containing blocks whose exclusion areas changed during their layout (see <see cref="WrappingContext.Update"/>), or null.</summary>
    private HashSet<ContainerBox>? _wrapRelayouts;

    /// <summary>Requests a new layout of a containing block whose exclusion areas changed (see <see cref="WrappingContext"/>).</summary>
    internal void RequestWrapRelayout(ContainerBox box) => (_wrapRelayouts ??= []).Add(box);

    /// <summary>Returns whether a new layout of a containing block was requested, and removes the request.</summary>
    internal bool TakeWrapRelayout(ContainerBox box) => _wrapRelayouts is not null && _wrapRelayouts.Remove(box);

    /// <summary>The number of containing blocks being laid out again because their exclusion areas changed (see <see cref="LayoutBox"/>).</summary>
    internal int WrapRelayoutDepth { get; set; }

    /// <summary>
    /// The number of layouts of the containing blocks laid out again because their exclusion areas changed, during the layout of
    /// a containing block laid out again for the same reason, in the pass (see <see cref="WrappingContext.MaxNestedRelayouts"/>).
    /// </summary>
    internal int NestedWrapRelayoutCount { get; set; }

    /// <summary>
    /// Returns whether a containing block whose exclusion areas changed during its layout is laid out again, and removes the
    /// request: a containing block nested in one laid out again for its exclusion areas is laid out again by each of these
    /// layouts, so once these nested containing blocks were laid out again <see cref="WrappingContext.MaxNestedRelayouts"/>
    /// times in the pass, the next ones keep their layout (with the areas of their previous layout).
    /// </summary>
    internal bool TakeAllowedWrapRelayout(ContainerBox box)
    {
        if (!TakeWrapRelayout(box))
            return false;

        if (WrapRelayoutDepth > 0)
        {
            if (NestedWrapRelayoutCount >= WrappingContext.MaxNestedRelayouts)
            {
                ReachedRelayoutLimit = true;
                return false;
            }

            NestedWrapRelayoutCount++;
        }

        return true;
    }

    /// <summary>Lays out a box with the layout algorithm of its formatting context (see <see cref="FormattingContext.For"/>).</summary>
    public BoxFragment LayoutBox(ContainerBox box, in ConstraintSpace space)
    {
        // The result of a previous pass, when the box was laid out in the same constraint space (see LayoutResultCache)
        if (LayoutResultCache.TryGet(this, box, space, out var cached))
        {
            box.LastLayoutFragment = cached;
            cached.LayoutPass = Pass;
            cached.LayoutUse = CurrentLayoutUse;
            if (cached.IsScrollContainer && ScrollbarThickness > 0)
            {
                SetLastScrollbars(box, cached.ScrollbarsDisplayed);
            }

            return cached;
        }

        // A deeply nested box is laid out on a new stack (each level of the recursion of the formatting contexts uses ~20 KB)
        if (!StackGuard.HasSufficientStack)
            return LayoutBoxOnNewStack(box, space);

        Engine.BoxLayoutCount++;
        CountWork(BoxWork);
        var cacheState = LayoutResultCache.BeginLayout(this, box, space);
        var stateBeforeBox = space.BlockFormattingContext?.Save();
        var fragment = FormattingContext.For(box).Layout(this, box, space);

        // https://drafts.csswg.org/css-exclusions/#exclusions-processing-model: the box is laid out again when the exclusion
        // areas of its absolutely positioned boxes changed (see WrappingContext), unless the budget of the nested relayouts of the
        // pass is used up (see TakeAllowedWrapRelayout)
        for (var relayout = 0; relayout < WrappingContext.MaxRelayouts && TakeAllowedWrapRelayout(box); relayout++)
        {
            if (stateBeforeBox is { } snapshot)
            {
                space.BlockFormattingContext!.Restore(snapshot);
            }

            if (space.OutsideMarker is { } outsideMarker)
            {
                outsideMarker.IsPlaced = false;
            }

            WrapRelayoutDepth++;
            fragment = FormattingContext.For(box).Layout(this, box, space);
            WrapRelayoutDepth--;
        }

        // The fragmentation of the strip reads the state of the last layout of the container
        if (StripRecords is { } stripRecords && box.Display.Inside is DisplayInside.Flex or DisplayInside.WebkitBox or DisplayInside.Grid)
        {
            stripRecords.AddLayoutState(box);
        }

        // The anchor queries find the fragment of an anchor box from its box (the last layout of the box in the pass)
        box.LastLayoutFragment = fragment;
        fragment.LayoutPass = Pass;
        fragment.LayoutUse = CurrentLayoutUse;

        // https://drafts.csswg.org/css-contain-2/#containment-layout: "For the purpose of the vertical-align property, or any other
        // property whose effects need to relate the position of the layout containment box's baseline to something other than
        // its descendants, the containment box is treated as having no baseline"
        // As in the browsers, `contain: size` alone keeps the baselines of the contents (WPT
        // css/css-contain/contain-size-baseline-001.html), but a size query container (`container-type: size`, which has no
        // layout containment: csswg-drafts#10544) gives no baseline to its parent (WPT
        // css/css-conditional/container-queries/nested-query-containers.html)
        if ((fragment.FirstBaseline is not null || fragment.LastBaseline is not null)
            && (UsedContainment.HasLayoutContainment(box) || IsBlockSizeQueryContainer(box)))
        {
            fragment.FirstBaseline = null;
            fragment.LastBaseline = null;
        }

        // https://github.com/w3c/csswg-drafts/issues/7660: the baselines of a scroll container are clamped to its border box (its
        // contents may be scrolled out of it)
        if (fragment.IsScrollContainer && (fragment.FirstBaseline is not null || fragment.LastBaseline is not null))
        {
            var blockSize = fragment.WritingDirection.ToLogical(fragment.Size).Block;
            fragment.FirstBaseline = fragment.FirstBaseline is { } first ? Math.Clamp(first, 0, blockSize) : null;
            fragment.LastBaseline = fragment.LastBaseline is { } last ? Math.Clamp(last, 0, blockSize) : null;
        }

        LayoutResultCache.Store(this, box, space, fragment, cacheState);
        return fragment;
    }

    /// <summary>
    /// Returns the intrinsic block size of a box (<see cref="BoxFragment.IntrinsicBlockSize"/>) laid out in a constraint space
    /// that measures it (<see cref="ConstraintSpace.MeasuresIntrinsicBlockSize"/>), cached for the layout pass (and the next ones,
    /// see <see cref="IsCacheOfPreviousPassValid"/>): a box measured
    /// again with the same space (e.g. by the layouts of its parent with and without a definite size) is not laid out again,
    /// which keeps the cost of nested flex containers linear.
    /// </summary>
    public double MeasureIntrinsicBlockSize(ContainerBox box, in ConstraintSpace space) => MeasureWithIntrinsicBlockSize(box, space).IntrinsicBlockSize;

    /// <summary>
    /// Returns the measure of a box laid out in a constraint space that measures its intrinsic block size (see
    /// <see cref="MeasureIntrinsicBlockSize"/>): its size is the one it has when its preferred block size behaves as <c>auto</c>.
    /// </summary>
    public BoxMeasure MeasureWithIntrinsicBlockSize(ContainerBox box, in ConstraintSpace space)
    {
        Debug.Assert(space.MeasuresIntrinsicBlockSize, "The space must measure the intrinsic block size");
        var cache = box.IntrinsicBlockSizeCache;
        var subgrid = SubgridInput.Get(this, box);
        if (cache is not null && SubgridInput.HaveSameContent(cache.Subgrid, subgrid) && LayoutResultCache.IsSameSpace(this, box, cache.Space, space) && cache.StripLayout == StripLayoutCount && cache.InitialContainingBlockSize == InitialContainingBlockSize && (cache.Pass == Pass || IsCacheOfPreviousPassValid(cache.Generation, cache.InitialContainingBlockSize)))
            return cache.Measure;

        subgrid = subgrid?.ToSnapshot();
        var preventionCount = LayoutCachingPreventionCount;
        var measure = LayoutBoxToMeasure(box, space);
        cache ??= box.IntrinsicBlockSizeCache = new IntrinsicBlockSizeCache();
        cache.Pass = Pass;
        cache.Space = space;
        cache.Measure = measure;
        cache.Subgrid = subgrid;
        cache.Generation = GetCacheGeneration(preventionCount);
        cache.StripLayout = StripLayoutCount;
        cache.InitialContainingBlockSize = InitialContainingBlockSize;
        return measure;
    }

    /// <summary>
    /// The number of measures of the automatic block size of a box nested in another one measured for the same reason, in a layout
    /// pass (see <see cref="TryMeasureAutomaticBlockSize"/>).
    /// </summary>
    private const int MaxNestedAutomaticBlockSizeMeasures = 10_000;

    /// <summary>The number of boxes being laid out to measure their automatic block size (see <see cref="TryMeasureAutomaticBlockSize"/>).</summary>
    private int _automaticBlockSizeMeasureDepth;

    /// <summary>The number of measures of the automatic block size of the boxes nested in another one being measured, in the pass (see <see cref="TryMeasureAutomaticBlockSize"/>).</summary>
    private int _nestedAutomaticBlockSizeMeasureCount;

    /// <summary>
    /// Returns the automatic block size of a box laid out in its specified block size (see
    /// <see cref="ConstraintSpace.MeasuresAutomaticBlockSize"/>), or null when it is not measured: a box nested in a box measured this
    /// way is measured by each of the two layouts of its ancestor, so the time would be exponential in the number of the nested
    /// boxes when their layouts are not cached (see <see cref="LayoutResultCache"/>). Once <see cref="MaxNestedAutomaticBlockSizeMeasures"/>
    /// nested boxes were measured in the pass, the next ones are not. The measure is cached as the contribution of the box (see
    /// <see cref="StoreContribution"/>): the layouts of a parent that lay out the box in the same space measure it once.
    /// </summary>
    internal double? TryMeasureAutomaticBlockSize(ContainerBox box, in ConstraintSpace space)
    {
        Debug.Assert(space.MeasuresAutomaticBlockSize, "The space must measure the automatic block size");

        // (the automatic block size of a box with size containment does not depend on its contents, nor on its specified block size)
        if (IntrinsicSizing.HasSizeContainment(box, inlineAxis: false))
        {
            var isOrthogonal = WritingDirection.FromStyle(box.Style.Layout).IsOrthogonalTo(space.WritingDirection);
            return MeasureIntrinsicBlockSize(box, space with
            {
                FixedInlineSize = isOrthogonal ? null : space.FixedInlineSize,
                FixedBlockSize = isOrthogonal ? space.FixedBlockSize : null,
                MeasuresAutomaticBlockSize = false,
                MeasuresIntrinsicBlockSize = true,
            });
        }

        if (TryGetContribution(box, space, out var measure))
            return measure.IntrinsicBlockSize;

        if (_automaticBlockSizeMeasureDepth > 0)
        {
            if (_nestedAutomaticBlockSizeMeasureCount >= MaxNestedAutomaticBlockSizeMeasures)
            {
                ReachedRelayoutLimit = true;
                return null;
            }

            _nestedAutomaticBlockSizeMeasureCount++;
        }

        _automaticBlockSizeMeasureDepth++;
        var preventionCount = LayoutCachingPreventionCount;
        measure = LayoutBoxToMeasure(box, space);
        StoreContribution(box, space, measure, preventionCount);
        _automaticBlockSizeMeasureDepth--;
        return measure.IntrinsicBlockSize;
    }

    /// <summary>
    /// Returns the size of the fragment of a box laid out in a constraint space that measures its contribution
    /// (<see cref="ConstraintSpace.MeasuresContribution"/>) and its intrinsic block size, cached for the layout pass (and the next
    /// ones, see <see cref="IsCacheOfPreviousPassValid"/>): a nested grid container measured again with the same space (by the
    /// measure and by the layout of its parent grid) is not laid out again, which keeps the cost of nested grids linear.
    /// </summary>
    public BoxMeasure MeasureContribution(ContainerBox box, in ConstraintSpace space)
    {
        Debug.Assert(space.MeasuresContribution, "The space must measure the contribution");
        if (TryGetContribution(box, space, out var measure))
            return measure;

        var preventionCount = LayoutCachingPreventionCount;
        measure = LayoutBoxToMeasure(box, space);
        StoreContribution(box, space, measure, preventionCount);
        return measure;
    }

    /// <summary>
    /// Returns the measure of a box kept by <see cref="StoreContribution"/> for a constraint space (and the same input of its parent grid
    /// when it is a subgrid), when it is still valid.
    /// </summary>
    internal bool TryGetContribution(ContainerBox box, in ConstraintSpace space, out BoxMeasure measure)
    {
        measure = default;
        if (box.ContributionCache is not { } head)
            return false;

        // (the viewport may be laid out several times in a pass, with other scrollbars: the size of the initial containing block, which
        // the orthogonal flows use, is not in the constraint space)
        var subgrid = SubgridInput.Get(this, box);
        for (var cache = head; cache is not null; cache = cache.Previous)
        {
            if (LayoutResultCache.IsSameSpace(this, box, cache.Space, space) && cache.StripLayout == StripLayoutCount
                && cache.InitialContainingBlockSize == InitialContainingBlockSize
                && SubgridInput.HaveSameContent(cache.Subgrid, subgrid)
                && (cache.Pass == Pass || IsCacheOfPreviousPassValid(cache.Generation, cache.InitialContainingBlockSize)))
            {
                measure = cache.Measure;
                if (cache.PreventsLayoutCaching)
                {
                    // As the layout of the box: a result computed from this measure is not kept for the next passes either
                    PreventLayoutCaching();
                }

                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Keeps the measure of a box laid out in a constraint space, for the layout pass (and the next ones, see
    /// <see cref="IsCacheOfPreviousPassValid"/>): the last one, or the last <see cref="SubgridInput.MaxCachedMeasures"/> ones for
    /// a grid container, a box whose layout is not kept by the layout result cache (e.g. it contains a subgrid), or a box whose
    /// automatic block size is also measured (see <see cref="TryMeasureAutomaticBlockSize"/>).
    /// </summary>
    /// <param name="preventionCount">The value of <see cref="LayoutCachingPreventionCount"/> before the layout.</param>
    internal void StoreContribution(ContainerBox box, in ConstraintSpace space, in BoxMeasure measure, int preventionCount)
    {
        var subgrid = SubgridInput.Get(this, box)?.ToSnapshot();
        var head = box.ContributionCache;
        var isMeasuredOnce = box.Display.Inside != DisplayInside.Grid && preventionCount == LayoutCachingPreventionCount
            && !space.MeasuresAutomaticBlockSize && head?.Space.MeasuresAutomaticBlockSize != true;
        var maxCount = isMeasuredOnce ? 1 : SubgridInput.MaxCachedMeasures;
        ContributionCache? newer = null;
        var cache = head;
        for (var count = 1; cache is not null && count < maxCount; count++)
        {
            (newer, cache) = (cache, cache.Previous);
        }

        // (the oldest measure is replaced when there are too many of them)
        cache ??= new ContributionCache();
        if (newer is not null)
        {
            newer.Previous = null;
            cache.Previous = head;
        }
        else
        {
            cache.Previous = null;
        }

        box.ContributionCache = cache;
        cache.Subgrid = subgrid;
        cache.Pass = Pass;
        cache.Space = space;
        cache.Measure = measure;
        cache.Generation = GetCacheGeneration(preventionCount);
        cache.PreventsLayoutCaching = preventionCount != LayoutCachingPreventionCount;
        cache.StripLayout = StripLayoutCount;
        cache.InitialContainingBlockSize = InitialContainingBlockSize;
    }

    /// <summary>
    /// Lays out a box to measure it: the caller reads the measure of its fragment, and discards it (see
    /// <see cref="BeginLayoutUse"/>: the fragments of the layout can be returned again by the layout result cache in the same pass).
    /// </summary>
    internal BoxMeasure LayoutBoxToMeasure(ContainerBox box, in ConstraintSpace space)
    {
        var use = BeginLayoutUse(out var previous);
        var fragment = LayoutBox(box, space);
        EndLayoutUse(previous);
        DiscardLayoutUse(use);
        return new BoxMeasure(fragment);
    }

    /// <summary>
    /// Called by the formatting contexts when the content box of a size container
    /// (https://drafts.csswg.org/css-contain-3/#size-container, <c>container-type: size</c> or <c>inline-size</c>) is sized,
    /// before its contents are laid out: size containment makes its size independent of its contents. The block size of the
    /// content area is null when it depends on the contents (<c>inline-size</c> containment and an <c>auto</c> block size).
    /// </summary>
    /// <remarks>
    /// This is the style and layout interleaving of the container queries (https://drafts.csswg.org/css-conditional-5/#container-queries):
    /// the size is recorded (see <see cref="LayoutEngine.TryGetLaidOutContainerSize"/>), the size queries and the container
    /// units use it from now on. When the styles of the descendants of the container (and of its pseudo-elements) were computed
    /// with another size of the container (before its layout: the size of the previous layout, or the size known without
    /// layout), they are computed again, and the boxes of the contents of the container are built again, before they are laid
    /// out. The size of the container does not depend on the styles of its descendants, so this does not loop: the contents
    /// are styled again at most once per layout of the container (a box may be laid out more than once by a pass, e.g. with and
    /// without scrollbars, or to measure it).
    /// </remarks>
    public void OnSizeContainerLaidOut(ContainerBox box, in ContentArea content)
    {
        // (the sizes of the containers are recorded by each pass; the layouts of a box in the areas of its next fragments do not
        // change the size of the query containers: as in Blink, the size of a fragmented container is the size of its first
        // fragment, see InlineVariant)
        PreventLayoutCaching();
        if (box.Element is not { } element || box.PseudoElement is not null || LaysOutNextFragments)
            return;

        var size = content.WritingDirection.ToPhysical(new LogicalSize(content.InlineSize, content.BlockSize ?? 0));
        var hasBlockSize = content.BlockSize is not null;
        Engine.RecordContainerSize(element, size, hasBlockSize, Pass);

        // The sizes queried by the styles are in the coordinates of the computed values of the container (see ContainerQueries)
        var styleEngine = Document.GetStyleEngine();
        var zoom = box.Style.Layout.EffectiveZoom;
        var vertical = !content.WritingDirection.IsHorizontal;
        double? width = vertical && !hasBlockSize ? null : size.Width / zoom;
        double? height = !vertical && !hasBlockSize ? null : size.Height / zoom;
        if (!styleEngine.IsQueriedWithAnotherSize(element, width, height))
            return;

        styleEngine.InvalidateQueryContainerDescendants(element);
        RebuildContents(box);
    }
}

/// <summary>The content after the break of the strip of a page of another inline size (see <see cref="LayoutContext.GetSegmentResumes"/>).</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SegmentResumes(Dictionary<ContainerBox, InlineResume>? InlineResumes, Dictionary<ContainerBox, RowResume>? RowResumes, Dictionary<ContainerBox, double>? AnchorPushes, HashSet<ContainerBox>? ResumedRowItems, HashSet<ContainerBox>? FinishedBoxes, SeparatedFloats? SeparatedFloats);
