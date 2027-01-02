using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>A break between two fragmentainers chosen by <see cref="ColumnBreaker"/>.</summary>
/// <param name="Position">The position of the strip where the next fragmentainer starts.</param>
/// <param name="DisplayOffset">
/// The space at the start of the next fragmentainer taken by the block-start edges repeated by the boxes with
/// <c>box-decoration-break: clone</c> that contain the break: the content is displayed after it. It is reduced by the part
/// of the first line box of the fragmentainer that <c>text-box-trim</c> trims (see <see cref="BreakCandidate.StartTrim"/>):
/// the offset is then negative.
/// </param>
/// <param name="ContentEnd">The position of the strip where the content before the break ends (before the margins and the gaps that are truncated at the break).</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct FragmentainerBreak(double Position, double DisplayOffset, double ContentEnd);

/// <summary>
/// The block sizes of the fragmentainers of a portion of a strip: the fragmentainers of a row of columns have the same block
/// size (the rows after the last block size have it too).
/// </summary>
/// <param name="RowBlockSizes">The block size of the fragmentainers of each row.</param>
/// <param name="ColumnsPerRow">The number of fragmentainers of a row.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct FragmentainerSizes(double[] RowBlockSizes, int ColumnsPerRow)
{
    public double Get(int index) => RowBlockSizes[Math.Min(index / ColumnsPerRow, RowBlockSizes.Length - 1)];
}

/// <summary>
/// Chooses the breaks of the content of a fragmentation context (https://drafts.csswg.org/css-break-3/#breaking-rules) laid out in a
/// single strip (<see cref="FragmentationFlow"/>) for fragmentainers of a given block size, and the block size of balanced columns
/// (https://drafts.csswg.org/css-multicol-1/#cf).
/// </summary>
internal static partial class ColumnBreaker
{
    private const double Epsilon = 0.01;

    /// <summary>The maximum number of fragmentainers (a guard against degenerate inputs).</summary>
    internal const int MaxFragmentainers = 10_000;

    /// <summary>
    /// Fills fragmentainers of a block size with the content of a portion of the strip (https://drafts.csswg.org/css-break-3/#best-breaks):
    /// each fragmentainer ends at the forced break it contains, else at the latest possible break that keeps its content in it,
    /// preferring the breaks that violate no rule; when no possible break fits (monolithic content taller than the fragmentainer),
    /// the fragmentainer overflows and ends at the next possible break.
    /// </summary>
    /// <param name="flow">The strip.</param>
    /// <param name="start">The position where the first fragmentainer starts.</param>
    /// <param name="end">The end of the content of the portion (the next fragmentainers are not created when the content ends before them).</param>
    /// <param name="blockSize">The block size of the fragmentainers.</param>
    /// <param name="breaks">Receives the breaks: the starts of the fragmentainers after the first one.</param>
    /// <param name="minimalShortage">
    /// The smallest increase of the block size that lets a fragmentainer contain more content (the "minimal space shortage" of the
    /// column balancing), or +∞.
    /// </param>
    /// <param name="map">Receives the breaks of the flow: the fragmentainer and the offset of each position of the strip (the breaks of the parallel flows are in <see cref="ParallelItem.Map"/>).</param>
    /// <param name="baseIndex">The index of the first fragmentainer.</param>
    /// <returns>Whether a break that violates a rule was chosen.</returns>
    public static bool FindBreaks(FragmentationFlow flow, double start, double end, double blockSize, List<FragmentainerBreak> breaks, out double minimalShortage, FlowMap? map = null, int baseIndex = 0)
        => FindBreaks(flow, start, end, new FragmentainerSizes([blockSize], int.MaxValue), breaks, out minimalShortage, map, baseIndex);

    /// <summary>Fills fragmentainers of several block sizes with the content of a portion of the strip (see <see cref="FindBreaks(FragmentationFlow, double, double, double, List{FragmentainerBreak}, out double, FlowMap?, int)"/>).</summary>
    public static bool FindBreaks(FragmentationFlow flow, double start, double end, in FragmentainerSizes sizes, List<FragmentainerBreak> breaks, out double minimalShortage, FlowMap? map = null, int baseIndex = 0)
        => FindBreaks(flow, start, end, sizes, breaks, out minimalShortage, out _, map, baseIndex);

    /// <summary>Fills fragmentainers with the content of a portion of the strip (see <see cref="FindBreaks(FragmentationFlow, double, double, double, List{FragmentainerBreak}, out double, FlowMap?, int)"/>).</summary>
    /// <param name="lastExtent">Receives the block size of the last fragmentainer that is used by the content and by its parallel flows.</param>
    /// <param name="startSequence">
    /// The order in the content of the column spanner that ends at <paramref name="start"/> (<see cref="ColumnSpannerPlacement.Sequence"/>),
    /// or 0: a box without block size at its position, before it in the content, is in the fragmentainers before the portion.
    /// </param>
    /// <param name="maxBreaks">The maximum number of breaks: the content after the last one is in the last fragmentainer.</param>
    /// <param name="startOffset">The space at the start of the first fragmentainer when the portion continues after a break (see <see cref="FragmentainerBreak.DisplayOffset"/>), e.g. a repeated table header.</param>
    public static bool FindBreaks(FragmentationFlow flow, double start, double end, in FragmentainerSizes sizes, List<FragmentainerBreak> breaks, out double minimalShortage, out double lastExtent, FlowMap? map = null, int baseIndex = 0, int startSequence = 0, int maxBreaks = MaxFragmentainers, double startOffset = 0)
    {
        breaks.Clear();
        flow.ClearMonolithicSlices();
        flow.ClearKeptFloats();
        minimalShortage = double.PositiveInfinity;
        lastExtent = 0;
        map ??= new FlowMap();

        // (the pages of another inline size, laid out again from a break: the content before it is in the previous pages, and the
        // first page starts with the space of the break, e.g. a repeated table header)
        // (also from the start of the strip, after content kept at the start of the first page: the anchor of the page, e.g. the
        // rest of a paragraph after a sliced line box, is at the start of the strip of the new inline size)
        var resumes = flow.IsPaged && ((baseIndex > 0 && start > Epsilon) || flow.ResumeLeadingBlockSize > Epsilon);
        var startDisplayOffset = resumes ? GetDisplayOffsetAt(flow, start) - flow.ResumeShift + flow.ResumeLeadingBlockSize : startOffset;
        map.Add(map.Count == 0 ? double.NegativeInfinity : start, baseIndex, start - startDisplayOffset, isBreak: true, startSequence);
        if (flow.IsPaged && baseIndex > 0)
        {
            KeepFloatsBefore(flow, start, baseIndex);
        }

        // (at the start of the flow, the contents pulled before it by a negative margin may have a forced break, see GetForcedBreakBefore)
        var cursorStart = start <= Epsilon ? GetForcedBreakBefore(flow, start) : start;
        // (a flow laid out again after content kept at the start of the first page can be pushed to the next page: the page is not
        // empty, see LayoutEngine.CarriedContent)
        var cursor = new FlowCursor(flow, map, cursorStart, end, baseIndex, flow.NextGeneration(), canBreakBefore: resumes && flow.ResumeLeadingBlockSize > Epsilon, includesStart: start <= Epsilon);
        if (cursorStart < start)
        {
            cursor.SetOrigin(start);
        }
        else if (startOffset != 0)
        {
            cursor.SetOrigin(start - startOffset);
        }

        // (the parallel flows that start before the break are in the previous pages, or continue from it)
        if (resumes)
        {
            cursor.SetOrigin(start - startDisplayOffset);
            cursor.ResumeAt(start);
        }
        var violating = false;
        while (breaks.Count < Math.Min(maxBreaks, MaxFragmentainers))
        {
            var result = cursor.Advance(sizes.Get(breaks.Count));
            if (result.Shortage > Epsilon)
            {
                minimalShortage = Math.Min(minimalShortage, result.Shortage);
            }

            violating |= result.Appeal is BreakAppeal.Avoid or BreakAppeal.OrphansWidows or BreakAppeal.LastResort || cursor.BreaksOrphansOfItem;
            if (result.IsFinished)
            {
                lastExtent = cursor.LastExtent;
                break;
            }

            breaks.Add(new FragmentainerBreak(result.Position, result.DisplayOffset, result.ContentEnd));
        }

        return violating;
    }

    /// <summary>
    /// Keeps the floats that start before the start of a flow laid out again from a break (the pages of another inline size) in the
    /// fragmentainer before the one of <paramref name="index"/>, see <c>FlowCursor.KeepFloatsBeforeForcedBreak</c>.
    /// </summary>
    private static void KeepFloatsBefore(FragmentationFlow flow, double start, int index)
    {
        if (flow.Floats is not { } floats)
            return;

        foreach (var extent in floats)
        {
            if (extent.Start < start - Epsilon && extent.End > start + Epsilon && !extent.IsPushed && !extent.IsSeparated && flow.GetFloatMap(extent.Fragment) is null)
            {
                var floatMap = new FlowMap();
                floatMap.Add(double.NegativeInfinity, index - 1, 0, isBreak: false);
                flow.KeepFloat(extent, floatMap, start);
            }
        }
    }

    /// <summary>The result of the placement of the content of a flow in a fragmentainer.</summary>
    /// <param name="IsFinished">Whether the content of the flow ends in the fragmentainer.</param>
    /// <param name="Position">The position of the strip where the flow continues in the next fragmentainer.</param>
    /// <param name="DisplayOffset">The offset of that position in the next fragmentainer.</param>
    /// <param name="Appeal">The appeal of the break (<see cref="BreakAppeal.LastResort"/> when the content overflows the fragmentainer).</param>
    /// <param name="Shortage">The smallest increase of the block size of the fragmentainer that lets it contain more content, or +∞.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct AdvanceResult(bool IsFinished, double Position, double DisplayOffset, BreakAppeal Appeal, double Shortage)
    {
        /// <summary>The position of the strip where the content before the break ends (before the margins and the gaps that are truncated at the break).</summary>
        public double ContentEnd { get; init; } = Position;

        /// <summary>Whether the break slices monolithic content that does not fit in an empty page (see <see cref="FragmentationFlow.SlicesMonolithicContent"/>).</summary>
        public bool IsMonolithicSlice { get; init; }

        /// <summary>Whether the break slices monolithic content, of the flow (see <see cref="IsMonolithicSlice"/>) or of its parallel flows.</summary>
        public bool SlicesContent { get; init; }

        /// <summary>
        /// Whether parallel flows of the flow continue after the break (e.g. the items of a grid or flex container that is the
        /// box of the flow): the position of the break can be the end of the flow while its contents are not all placed.
        /// </summary>
        public bool HasUnfinishedFlows { get; init; }
    }

    /// <summary>The progress of the breaker in a parallel flow (see <see cref="FlowCursor"/>, <see cref="NestedColumnsCursor"/>).</summary>
    private interface IItemCursor
    {
        /// <summary>Places the content of the flow in the next fragmentainer.</summary>
        /// <param name="blockSize">The block size of the fragmentainer.</param>
        /// <param name="index">The index of the fragmentainer.</param>
        AdvanceResult Advance(double blockSize, int index);

        /// <summary>Returns the offset of a position in the fragmentainer that was just filled (before the break).</summary>
        double GetPlacedOffset(double position);
    }

    /// <summary>
    /// The progress of the breaker in a flow: the fragmentainers are filled one after the other (<see cref="Advance"/>). The
    /// parallel flows of the flow (<see cref="ParallelGroup"/>) have their own cursors: they are placed in the same fragmentainers,
    /// break independently, and resume at the start of the next fragmentainer; a track ends after its items (it grows when its
    /// items are pushed by their breaks), and the content of the flow that follows it is shifted.
    /// </summary>
    private sealed class FlowCursor : IItemCursor
    {
        private readonly FragmentationFlow _flow;
        private readonly FlowMap _map;
        private double _end;
        private readonly int _generation;

        /// <summary>The origins of the positions of the flow in the current fragmentainer (the offset of a position is its distance to the origin of the last piece that starts before it): the content after a track that grew is shifted.</summary>
        private readonly List<(double From, double Origin)> _pieces = [];

        /// <summary>The parallel flows that were advanced in the current fragmentainer and constrain its break: where they start, the appeal of their break, and whether they continue in the next fragmentainer.</summary>
        private readonly List<(double Start, int Sequence, BreakAppeal Appeal, bool IsUnfinished, bool IsSliced)> _penalties = [];

        /// <summary>The possible breaks that fit in the current fragmentainer but are inside unbreakable content (see <see cref="SeparatedFloats"/>).</summary>
        private readonly List<double> _rejected = [];

        /// <summary>The parallel flows that started in the current fragmentainer (they have not started if the flow breaks before them).</summary>
        private readonly List<ParallelItem> _started = [];

        /// <summary>The parallel flows that started in a previous fragmentainer and continue.</summary>
        private List<ParallelItem> _open = [];
        private List<ParallelItem> _nextOpen = [];

        /// <summary>The extent of the parallel flows that overflow the current fragmentainer: the flow does not break beside them.</summary>
        private double _overflowStart;
        private double _overflowEnd;

        /// <summary>The offset in the current fragmentainer where the parallel flows that overflow it break.</summary>
        private double _overflowOffset;

        /// <summary>The offset in the current fragmentainer where the parallel flows that overflow it end.</summary>
        private double _overflowEndOffset;

        /// <summary>
        /// Whether an item of a track that started is after the end of the current fragmentainer (an item offset in its track by
        /// a margin or its alignment): it is placed in a next one, so the flow continues.
        /// </summary>
        private bool _hasDeferredItems;

        /// <summary>
        /// Whether an item at the start of the current fragmentainer is pushed alone to the next one (see <see cref="StartBreakAppeal"/>):
        /// the fragmentainer ends before it.
        /// </summary>
        private bool _isItemPushedFromStart;

        /// <summary>The parallel flows that were placed in the current fragmentainer.</summary>
        private readonly List<ParallelItem> _advanced = [];
        private double _position;

        /// <summary>The position of the flow where the cursor starts: the content before it was placed by another cursor.</summary>
        private readonly double _start;
        private double _displayOffset;
        private int _index;
        private int _candidateIndex;
        private int _groupIndex;
        private bool _canBreakBefore;

        /// <summary>
        /// The block-end edge of the first content of the flow when it is monolithic and must be placed in the first fragmentainer
        /// of the flow even when it overflows it, else NaN: the contents of a box with a specified block size that fits in the
        /// fragmentainer (as in the browsers, https://github.com/w3c/csswg-drafts/issues/6056: the box is not pushed to the
        /// next fragmentainer because of its first line or monolithic child).
        /// </summary>
        private double _leadingEnd = double.NaN;

        /// <summary>The pushed floats of the flow that are fragmented apart and continue in the current fragmentainer (see <see cref="ApplyFloatShift"/>): the block size they used in the previous fragmentainers, and their breaks.</summary>
        private List<(FloatExtent Extent, double Consumed, FlowMap Map)>? _floats;

        /// <summary>The index of the first pushed float of the flow that has not started.</summary>
        private int _floatIndex;

        /// <summary>The shift of the content of the flow at the start of the current fragmentainer (see <see cref="ApplyFloatShift"/>).</summary>
        private double _shift;

        /// <summary>The offset of <see cref="_position"/> in the current fragmentainer, before the tracks that end in it shift the content (see <see cref="IsStartShifted"/>).</summary>
        private double _startOffset;

        /// <summary>The index of the first possible break at the start of the current fragmentainer that was not taken (see <see cref="IsStartShifted"/>).</summary>
        private int _startCandidateIndex;

        /// <summary>Whether an item at the start of the current fragmentainer is shifted after its end (see <see cref="IsStartShifted"/>): it is placed in a next one.</summary>
        private bool _hasShiftedItems;

        /// <summary>The box whose content is shifted at the start of the current fragmentainer, or null for the whole flow.</summary>
        private BoxFragment? _shiftedBox;

        /// <summary>
        /// The shift of the whole flow at the start of the next fragmentainer it is placed in: the flow is the contents of a box
        /// that is shifted by the flow of its container (see <see cref="ApplyFloatShift"/>).
        /// </summary>
        public double StartShift { get; set; }

        /// <summary>The box that is shifted by <see cref="StartShift"/>.</summary>
        public BoxFragment? StartShiftBox { get; set; }

        /// <summary>
        /// Whether the flow is pushed to the next fragmentainer only when it has no possible break in the current one (an item
        /// of a grid that is offset in its row: as in Blink, a break before it is not a possible break), else when it has no
        /// break that violates no rule.
        /// </summary>
        public bool BreaksBeforeAsLastResort { get; init; }

        /// <summary>
        /// The appeal of a break before the first content of a box that resumes at the start of the next fragmentainer, or null
        /// when it is not a possible break: as in Blink (<c>MinBreakAppeal</c>), in a column of a nested multi-column container
        /// after the first one of its row, the worst appeal of the breaks of the previous columns of the row (the content may be
        /// pushed to the next row, in the next outer fragmentainer, where it may have more space).
        /// </summary>
        public BreakAppeal? StartBreakAppeal { get; set; }

        /// <param name="includesStart">Whether the flow starts with its content: a forced break at its start, after a box without block size, is taken.</param>
        public FlowCursor(FragmentationFlow flow, FlowMap map, double start, double end, int index, int generation, bool canBreakBefore, bool includesStart = false)
        {
            _flow = flow;
            _map = map;
            _start = start;
            _position = start;
            _end = end;
            _index = index;
            _generation = generation;
            _canBreakBefore = canBreakBefore;
            _candidateIndex = FindFirstAfter(flow.Candidates, includesStart || flow.BalanceStartBreaks == BalanceStartBreaks.NotTaken ? start - (2 * Epsilon) : start);
            _startCandidateIndex = flow.BalanceStartBreaks == BalanceStartBreaks.TakenAgain ? FindFirstAfter(flow.Candidates, start - (2 * Epsilon)) : _candidateIndex;

            // The parallel flows that end before the start were placed by the cursor of the previous portion of the flow
            if (flow.Groups is { } groups)
            {
                while (_groupIndex < groups.Count && groups[_groupIndex].Start < start - Epsilon && groups[_groupIndex].TrackEnds[^1] <= start + Epsilon && !groups[_groupIndex].HasBalanceResume)
                {
                    _groupIndex++;
                }
            }
        }

        /// <summary>The position of the flow where the content of the next fragmentainer starts.</summary>
        public double Position => _position;

        /// <summary>The generation of the parallel flows placed by the cursor (see <see cref="ParallelItem.Generation"/>).</summary>
        public int Generation => _generation;

        /// <summary>The state of the forced breaks at the start of the next fragmentainer.</summary>
        public BalanceStartBreaks StartBreaks
        {
            get
            {
                var isTaken = true;
                for (var i = Math.Min(_startCandidateIndex, _candidateIndex); i < _flow.Candidates.Count && _flow.Candidates[i].Position <= _position + Epsilon; i++)
                {
                    if (_flow.Candidates[i].Appeal != BreakAppeal.Forced || _flow.Candidates[i].Position < _position - Epsilon)
                        continue;

                    if (i >= _candidateIndex)
                        return BalanceStartBreaks.NotTaken;

                    isTaken = false;
                }

                return isTaken ? BalanceStartBreaks.Taken : BalanceStartBreaks.TakenAgain;
            }
        }

        /// <summary>Whether parallel flows that started in a previous fragmentainer continue in the next one.</summary>
        public bool HasOpenParallelFlows => _open.Count > 0;

        /// <summary>
        /// Whether the last fragmentainer broke a parallel flow after too few lines (the orphans are violated, not only the widows):
        /// the track of the item is not pushed (see <see cref="AdvanceItem"/>), but, as in Blink, the balanced columns are stretched
        /// to avoid it.
        /// </summary>
        public bool BreaksOrphansOfItem { get; private set; }

        /// <summary>Whether the last fragmentainer ends after too few lines of a block container of the flow.</summary>
        private bool _breaksOrphans;

        /// <summary>The space at the start of the next fragmentainer before the content (see <see cref="FragmentainerBreak.DisplayOffset"/>).</summary>
        public double DisplayOffset => _displayOffset;

        /// <summary>The block size of the fragmentainer where the flow ended that is used by its content and by its parallel flows.</summary>
        public double LastExtent { get; private set; }

        AdvanceResult IItemCursor.Advance(double blockSize, int index) => Advance(blockSize);

        /// <summary>The offset of a position of the flow in the current fragmentainer.</summary>
        public double GetOffset(double position) => position - GetOrigin(position);

        private double GetOrigin(double position)
        {
            for (var i = _pieces.Count - 1; i > 0; i--)
            {
                if (_pieces[i].From <= position + Epsilon)
                    return _pieces[i].Origin;
            }

            return _pieces[0].Origin;
        }

        /// <summary>Sets the origin of the positions of the flow when it starts in the middle of a fragmentainer.</summary>
        public void SetOrigin(double origin) => _displayOffset = _position - origin;

        /// <summary>
        /// Skips fragmentainers where the content does not progress: the next fragmentainer starts at the same position (the boxes
        /// broken at that position have an empty fragment in each skipped fragmentainer).
        /// </summary>
        public void SkipFragmentainers(int count)
        {
            for (var i = 0; i < count; i++)
            {
                _index++;
                _map.Add(_position, _index, _position - _displayOffset, isBreak: true);
            }
        }

        /// <summary>
        /// Starts the flow from a break of a strip laid out again in another inline size (the pages of another inline size, see
        /// <c>LayoutEngine.FindBreakAnchor</c>), whose content before the break is in the previous fragmentainer (the index before
        /// the one of the cursor): the items of the parallel flows that end before the break are placed in it, and the items that
        /// the break crosses (the rows of a container that are stacked) continue from the break, as the flow does.
        /// </summary>
        public void ResumeAt(double start)
        {
            if (_flow.Groups is not { } groups)
                return;

            // (a group that ends before the start, whose box does not follow its contents that overflow it after the start, e.g. a
            // root element as tall as the page area of the first page, or a flex item that contains such a box: the contents continue
            // from the start, see Resume)
            for (var i = 0; i < _groupIndex; i++)
            {
                if (groups[i].Items.Exists(item => item.End <= start + Epsilon && item.HasContentAfter(start + Epsilon)))
                {
                    _groupIndex = i;
                    break;
                }
            }

            // (no cursor placed the groups before it: the previous pages are laid out in another strip)
            for (var i = 0; i < _groupIndex; i++)
            {
                groups[i].Items.ForEach(PlaceBefore);
            }

            for (var i = _groupIndex; i < groups.Count && groups[i].Start < start - Epsilon; i++)
            {
                var group = groups[i];
                group.Generation = _generation;
                group.ClosedTracks = 0;
                for (var track = 0; track < group.TrackStarts.Length && group.TrackStarts[track] < start - Epsilon; track++)
                {
                    foreach (var item in group.StartingItems[track])
                    {
                        if (item.End <= start + Epsilon && !item.HasContentAfter(start + Epsilon))
                        {
                            PlaceBefore(item);
                        }
                        else if (item.Nested is null)
                        {
                            Resume(item, start);
                            if (item.End <= start + Epsilon)
                            {
                                // (the contents that overflow a box whose block size does not follow them, e.g. a root element as tall as
                                // the page area of the first page, continue after its block-end edge, placed in the previous pages; also
                                // the ones of a box in the item, e.g. a box of a definite block size in a flex item)
                                item.IsBoxDone = true;
                                item.EndIndex = _index - 1;
                                item.EndOffset = item.End;
                            }
                        }
                        else if (item.Nested.ResumeStart is { } nestedStart)
                        {
                            ResumeNested(item, item.Nested, nestedStart);
                        }
                    }

                    if (group.TrackEnds[track] <= start + Epsilon && group.ClosedTracks == track)
                    {
                        group.ClosedTracks = track + 1;
                    }
                }
            }

            void PlaceBefore(ParallelItem item)
            {
                item.Generation = _generation;
                item.Map = new FlowMap();
                item.Map.Add(double.NegativeInfinity, _index - 1, 0, isBreak: false);
                item.Cursor = null;
                item.PushShift = 0;
                item.IsBoxDone = true;
                item.IsFlowDone = true;
                item.IsContentPlaced = true;
                item.EndIndex = _index - 1;
                item.EndOffset = item.End;
            }

            void Resume(ParallelItem item, double start)
            {
                item.Generation = _generation;
                item.Group!.HasEnded = false;
                item.PushShift = 0;
                item.IsBoxDone = false;
                item.IsFlowDone = false;
                item.IsContentPlaced = false;
                item.Map = new FlowMap();
                item.Map.Add(double.NegativeInfinity, _index - 1, 0, isBreak: false);
                item.Map.Add(start, _index, start, isBreak: true);
                item.MaxStart = (_index, 0);
                item.MaxConsumed = 0;
                item.MaxIndex = (_index, double.NaN);
                var cursor = new FlowCursor(item.Flow, item.Map, start, item.Flow.ContentEnd, _index, item.Flow.NextGeneration(), canBreakBefore: false);
                cursor.ResumeAt(start);
                item.Cursor = cursor;
                _open.Add(item);
            }

            // (a multi-column container whose rows of columns continue from a position of its strip, see NestedColumns.ResumeStart)
            void ResumeNested(ParallelItem item, NestedColumns nested, double nestedStart)
            {
                item.Generation = _generation;
                item.Group!.HasEnded = false;
                item.PushShift = 0;
                item.IsBoxDone = false;
                item.IsFlowDone = false;
                item.IsContentPlaced = false;
                // (the box continues after the block size of its content box used in the previous pages, see FragmentationFlow.ResumeShift)
                item.Map = new FlowMap();
                item.Map.Add(double.NegativeInfinity, _index - 1, 0, isBreak: false);
                item.Map.Add(start, _index, start + _flow.ResumeShift, isBreak: true);
                item.MaxStart = (_index, 0);
                item.MaxConsumed = 0;
                item.MaxIndex = (_index, double.NaN);
                var cursor = new NestedColumnsCursor(item, nested, 0);
                cursor.ResumeAt(nestedStart, nested.ResumeConsumedBlockSize, _index);
                item.Cursor = cursor;
                _open.Add(item);
            }
        }

        /// <summary>Sets the block-end edge of the first content of the flow, which is placed in its first fragmentainer even when it overflows it.</summary>
        public void SetLeadingEnd(double end) => _leadingEnd = end;

        /// <summary>
        /// Shifts the content that follows, in the current page, monolithic content sliced by the previous pages: the boxes with
        /// <c>box-decoration-break: clone</c> that contain the possible break between them end their fragment before it, and start
        /// another one after it (see <see cref="CloneRestart"/>). The page has no such break when the content after it does not
        /// fit, or when the flow has contents beside it (floats, parallel flows).
        /// </summary>
        private void RestartClonedBoxes(double blockSize)
        {
            if (!_flow.StartsInMonolithicSlice(_index) || _flow.Groups is { Count: > 0 } || _flow.OwnFloats is { Count: > 0 })
                return;

            // (the edges of the boxes around a parallel flow are repeated by the flow of its container)
            if (_flow.OwnerItem is { Group: var ownerGroup } && (ownerGroup is null || ownerGroup.CloneStartEdges + ownerGroup.CloneEndEdges > Epsilon))
                return;

            // (the sliced content may be in another parallel flow)
            if (_flow.ClampToValidPosition(_position, _position - 1) is var valid && Math.Abs(valid - _position) < Epsilon)
                return;

            if (FindFirstValid(_flow, _candidateIndex, _position, _end) is not { } unresolved)
                return;

            // (the first break is between the monolithic content and its next sibling: not in the empty block size of a box, nor
            // before the end of a box)
            var candidate = unresolved.ResolveRepeated();
            if (candidate.Appeal == BreakAppeal.Forced || candidate.IsBeforeEndEdges || unresolved.Repeated is not null || candidate.CloneStartEdges + candidate.CloneEndEdges <= Epsilon)
                return;

            var end = GetOffset(_flow.GetContentEndBefore(candidate)) + candidate.CloneEndEdges;
            var contentStart = end + candidate.CloneStartEdges;
            var shift = contentStart - GetOffset(candidate.Position);
            var hasContentAfter = GetOffset(_end) + shift <= blockSize + Epsilon;
            foreach (ref readonly var range in _flow.Ranges)
            {
                if (range.Position < candidate.Position - Epsilon && range.RangeEnd > _position + Epsilon)
                    return;

                hasContentAfter |= range.Position >= candidate.Position - Epsilon && GetOffset(range.Position) + shift + MinimumContentProgress + range.CloneEndEdges <= blockSize + Epsilon;
            }

            if (!hasContentAfter && FindFirstValid(_flow, _candidateIndex, candidate.Position, _end) is { } next)
            {
                hasContentAfter = GetOffset(_flow.GetContentEndBefore(next)) + shift + next.CloneEndEdges <= blockSize + Epsilon;
            }

            if (!hasContentAfter)
                return;

            _pieces.Add((candidate.Position, GetOrigin(candidate.Position) - shift));
            _map.AddCloneRestart(_index, new CloneRestart(candidate.Position, end, contentStart));
        }

        private AdvanceResult AdvanceOnNewStack(double blockSize) => StackGuard.RunOnNewStack(() => Advance(blockSize));

        /// <summary>
        /// Places the content of the flow in the next fragmentainer (https://drafts.csswg.org/css-break-3/#best-breaks): it ends at
        /// the forced break it contains, else at the latest possible break that keeps its content in it, preferring the breaks that
        /// violate no rule; when no possible break fits (monolithic content taller than the fragmentainer), the fragmentainer
        /// overflows and ends at the next possible break.
        /// </summary>
        public AdvanceResult Advance(double blockSize)
        {
            // (the recursion over the nested parallel flows continues on a new stack when they are deeply nested)
            if (!StackGuard.HasSufficientStack)
                return AdvanceOnNewStack(blockSize);

            _pieces.Clear();
            _pieces.Add((double.NegativeInfinity, _position - _displayOffset));
            if (!double.IsNaN(_leadingEnd))
            {
                blockSize = Math.Max(blockSize, GetOffset(_leadingEnd));
                _leadingEnd = double.NaN;
            }

            ApplyFloatShift(blockSize);
            RestartClonedBoxes(blockSize);
            _startOffset = GetOffset(_position);
            if (_flow.RepeatedTables is { } tables)
            {
                // https://drafts.csswg.org/css-tables-3/#repeated-headers: as in Blink, the header and the footer of a table are
                // repeated when they are not taller than a quarter of the fragmentainer where the table starts
                // (the tables after the fragmentainer do not keep what another run of the breaker decided)
                foreach (var (tableStart, _, sections) in tables)
                {
                    if (tableStart >= _position - Epsilon)
                    {
                        var startsInFragmentainer = GetOffset(tableStart) < blockSize - Epsilon;
                        sections.IsHeaderDisabled = startsInFragmentainer && sections.HeaderBlockSize * 4 > blockSize + Epsilon;
                        sections.IsFooterDisabled = startsInFragmentainer && sections.FooterBlockSize * 4 > blockSize + Epsilon;
                    }
                }
            }

            _penalties.Clear();
            _rejected.Clear();
            _started.Clear();
            _overflowStart = double.PositiveInfinity;
            _overflowEnd = double.NegativeInfinity;
            _overflowOffset = 0;
            _overflowEndOffset = 0;
            _hasDeferredItems = false;
            _hasShiftedItems = false;
            _isItemPushedFromStart = false;
            BreaksOrphansOfItem = false;
            _breaksOrphans = false;
            _advanced.Clear();
            var shortage = double.PositiveInfinity;

            // The parallel flows: the ones that continue, then the ones that start in the fragmentainer, track after track
            foreach (var item in _open)
            {
                if (_shift > Epsilon && item.Cursor is FlowCursor itemCursor && (_shiftedBox is null || IsInside(item, _shiftedBox)))
                {
                    itemCursor.StartShift = _shift;
                    itemCursor.StartShiftBox = _shiftedBox;
                }

                AdvanceItem(item, blockSize, ref shortage);
            }

            var blockedFrom = double.PositiveInfinity;
            ParallelGroup? blockingGroup = null;
            var groups = _flow.Groups;
            if (groups is not null)
            {
                for (var i = _groupIndex; i < groups.Count; i++)
                {
                    var group = groups[i];
                    if (group.Generation != _generation)
                    {
                        group.Generation = _generation;
                        group.ClosedTracks = 0;
                    }

                    if (group.ClosedTracks == group.TrackStarts.Length)
                        continue;

                    // (a group without block size at the end of the flow is a part of it)
                    if ((group.Start >= _end - Epsilon && group.TrackEnds[^1] > _end + Epsilon) || group.Start > _end + Epsilon || !PlaceTracks(group, blockSize, ref shortage, ref blockedFrom))
                        break;

                    if (blockedFrom < double.PositiveInfinity)
                    {
                        blockingGroup = group;
                        break;
                    }
                }
            }

            // The boxes that are broken by the end of the fragmentainer. A box whose own block is not finished grows the box of the
            // flow (its contents are pushed by the breaks); a box that is finished but whose flow continues only overflows it.
            var hasUnfinishedBoxes = false;
            foreach (var item in _advanced)
            {
                var itemAppeal = item.Appeal;
                var isBoxUnfinished = !TryFinishBox(item, blockSize, ref shortage);
                hasUnfinishedBoxes |= isBoxUnfinished;
                var isItemUnfinished = isBoxUnfinished || !item.IsFlowDone;
                if (isItemUnfinished && item.Avoid)
                {
                    itemAppeal = Worst(itemAppeal, BreakAppeal.Avoid);
                }

                if (isItemUnfinished || itemAppeal != BreakAppeal.Perfect)
                {
                    _penalties.Add((item.Start, item.Group?.Sequence ?? int.MaxValue, itemAppeal, isItemUnfinished, item.SlicesContent && !item.IsFlowDone));
                }
            }

            // As in Blink, a grid item with break-inside: avoid that is stretched in its row is broken when an item that ends in the
            // same row continues in the next fragmentainer (the row grows): the break inside the row violates the rule, so the row is
            // rather pushed to the next fragmentainer (WPT css/css-break/grid/grid-lanes/row-expansion-007.html)
            // (the rows where an item continues are collected once, when such an item is found)
            HashSet<(ParallelGroup Group, int Track)>? continuingRows = null;
            foreach (var item in _advanced)
            {
                if (!item.Avoid || !item.Stretches || !item.IsBoxDone || item.EndIndex != _index
                    || item.Group!.Container.Box.Display.Inside is not (DisplayInside.Grid or DisplayInside.GridLanes))
                {
                    continue;
                }

                if (continuingRows is null)
                {
                    continuingRows = [];
                    foreach (var other in _advanced)
                    {
                        if (other.Group is not null && (!other.IsBoxDone || other.EndIndex != _index))
                        {
                            continuingRows.Add((other.Group, other.EndTrack));
                        }
                    }
                }

                if (continuingRows.Contains((item.Group, item.EndTrack)))
                {
                    _penalties.Add((item.Start, item.Group.Sequence, BreakAppeal.Avoid, false, false));
                }
            }

            var isUnfinished = _hasDeferredItems;
            var worstAppeal = BreakAppeal.Perfect;
            foreach (var penalty in _penalties)
            {
                isUnfinished |= penalty.IsUnfinished;
                worstAppeal = Worst(worstAppeal, penalty.Appeal);
            }

            // (the contents of a parallel flow end before the edges that the boxes around it repeat at the end of the fragmentainer)
            var candidates = _flow.Candidates;
            var endReserve = _flow.OwnerItem?.Group is { } ownerGroup ? ownerGroup.CloneEndEdges + (ownerGroup.HasEnded ? 0 : ownerGroup.OwnCloneEnd) : 0;
            // (the block-end margin of the last child of the strip is truncated at the end of the last fragmentainer when the
            // content before it fits: it would only make an empty fragmentainer, https://drafts.csswg.org/css-break-3/#break-margins)
            var flowEnd = GetOffset(_end) <= blockSize - endReserve + Epsilon || _flow.TrailingMargin is not { } trailingMargin || Math.Abs(trailingMargin.End - _end) > Epsilon ? _end : trailingMargin.Start;
            if (!isUnfinished && GetOffset(flowEnd) <= blockSize - endReserve + Epsilon && !HasForcedBreak())
            {
                SetLastExtent(flowEnd);
                if (flowEnd < _end)
                {
                    // (the truncated margin fills the rest of the fragmentainer)
                    LastExtent = Math.Max(LastExtent, Math.Min(blockSize, GetOffset(_end)));
                }

                Commit(double.PositiveInfinity);
                return new AdvanceResult(IsFinished: true, _end, 0, worstAppeal, shortage);
            }

            // The possible breaks of the flow
            BreakCandidate? forced = null;
            BreakCandidate? perfect = null;

            // The first break between line boxes that has enough line boxes before it (orphans) but not after it (widows)
            BreakCandidate? widows = null;
            BreakCandidate? avoid = null;
            BreakCandidate? lastResort = null;
            var isLastResortSliced = false;
            var scannedAll = true;

            // The breaks after a forced break that does not fit are not considered: the fragmentainer must end before it
            var scanEnd = Math.Min(_end, blockedFrom);

            // (the content at the start of the fragmentainer, shifted after a track that ends in it, may be pushed to the next one:
            // a forced break at that position is taken)
            var isStartBreakForced = RecordStart();
            if (isStartBreakForced)
            {
                scanEnd = Math.Min(scanEnd, _position);
            }

            BreakCandidate resolved = default;
            for (var i = _candidateIndex; i < candidates.Count && !isStartBreakForced; i++)
            {
                ref readonly var candidate = ref BreakCandidate.ResolveRepeated(in candidates[i], ref resolved);
                // (the forced breaks between the tracks without block size at the end of the flow, at the start of the fragmentainer, are taken)
                // (also, in the pages, the break in the margins before the empty boxes at the end of the contents of a box, after the
                // page, when the content before it fits: the margins are truncated, and the empty boxes are in the next page)
                if (candidate.Position >= _end - Epsilon && !(candidate.Appeal == BreakAppeal.Forced && candidate.Position <= _position + Epsilon && IsTrackForcedBreak(candidate.Sequence))
                    && !IsBreakInMarginsAtTheEnd(candidate, blockSize))
                    break;

                if ((candidate.IsBeforeFloat && !_flow.BreaksBeforeFloats) || candidate.IsAfterRepeatedHeader)
                    continue;

                // The content after a track that continues in the next fragmentainer
                if (candidate.Position >= blockedFrom - Epsilon)
                {
                    scannedAll = false;
                    break;
                }

                if (candidate.IsPastEndOnly && GetOffset(candidate.Position) < blockSize - Epsilon)
                    continue;

                if (GetOffset(candidate.Position) > blockSize + Epsilon || candidate.IsPastEndOnly)
                {
                    // The fragmentainer ends in the gap before the content after the break: the gap disappears
                    if (_flow.GetGapStart(candidate.Position) is var gapStart && gapStart < candidate.Position - Epsilon
                        && GetOffset(gapStart) <= blockSize + Epsilon && IsValid(candidate.Position))
                    {
                        if (candidate.Appeal == BreakAppeal.Forced)
                        {
                            forced = candidate;
                            break;
                        }

                        Record(candidate);
                        continue;
                    }

                    // A forced break after a track whose monolithic item overflows the fragmentainer (the tracks after it are
                    // shifted after the item): the next track starts the next fragmentainer
                    if (candidate.Appeal == BreakAppeal.Forced && candidate.Position > _overflowStart + Epsilon && candidate.Position <= _overflowEnd + Epsilon
                        && candidate.Position > _position + Epsilon && ColumnBreaker.IsValid(_flow, candidate.Position, _position))
                    {
                        forced = candidate;
                        break;
                    }

                    // The fragmentainer ends in the margins between the content before the break and the content after it: the
                    // margins adjoining the break are truncated (https://drafts.csswg.org/css-break-3/#break-margins)
                    var endBefore = GetOffset(_flow.GetContentEndBefore(candidate)) + candidate.CloneEndEdges;
                    // (a forced break is taken there: the margins before it are truncated)
                    if (candidate is { Appeal: BreakAppeal.Forced, IsBetweenMargins: true } && endBefore <= blockSize + Epsilon && candidate.Position > _position + Epsilon
                        && ColumnBreaker.IsValid(_flow, candidate.Position, _position))
                    {
                        forced = candidate;
                        break;
                    }

                    // (also in the part of the last line box that text-box-trim trims at the end of the fragmentainer)
                    if ((candidate.IsBetweenMargins || candidate.EndTrim > Epsilon) && endBefore <= blockSize + Epsilon && candidate.Position > _position + Epsilon && IsValid(candidate.Position))
                    {
                        if (candidate.IsPastEndOnly)
                        {
                            // (a fragmentainer that contains the box avoids the break: the balanced columns are stretched)
                            shortage = Math.Min(shortage, GetOffset(candidate.BoxEnd) - blockSize);
                        }

                        Record(candidate);
                        scannedAll = false;
                        break;
                    }

                    // The first content that does not fit. The content before a break inside a box, before its block-end edges,
                    // may fit while the edges do not (an empty box with a block size): the content after the next breaks, or the
                    // end of the flow, tells by how much the fragmentainer is too short
                    if (endBefore <= blockSize + Epsilon)
                        continue;

                    shortage = Math.Min(shortage, endBefore - blockSize);
                    scannedAll = false;
                    break;
                }

                if (candidate.Position <= _position + Epsilon)
                {
                    // https://drafts.csswg.org/css-break-3/#forced-breaks: a forced break at the start of the fragmentainer is taken
                    // when it is at a class A break point (after a box without block size), as in the browsers. In the pages,
                    // as in Gecko, it is not: the page would only contain boxes without block size (also the breaks of the
                    // page names, WPT css/css-page/page-name-zero-height-001-print.html)
                    if (candidate.Appeal == BreakAppeal.Forced && !_flow.IsPaged && candidate.Position >= _position - Epsilon)
                    {
                        forced = candidate;
                        break;
                    }

                    continue;
                }

                // (a forced break between two tracks is taken beside the monolithic item of the first one that overflows the fragmentainer)
                if (!(candidate.Appeal == BreakAppeal.Forced ? ColumnBreaker.IsValid(_flow, candidate.Position, _position) : IsValid(candidate.Position)) || candidate.OnlyEdgesFrom <= _position + Epsilon
                    || (_flow.SlicesMonolithicContent && candidate.EdgesOnlyFrom <= _position + Epsilon))
                {
                    if (GetOffset(candidate.ContentEnd) + candidate.CloneEndEdges <= blockSize + Epsilon)
                    {
                        _rejected.Add(candidate.Position);
                    }

                    continue;
                }

                var contentEnd = GetOffset(_flow.GetContentEndBefore(candidate)) + candidate.CloneEndEdges;
                var fits = contentEnd <= blockSize + Epsilon;
                if (candidate.Appeal == BreakAppeal.Forced)
                {
                    if (fits)
                    {
                        forced = candidate;
                    }
                    else
                    {
                        shortage = Math.Min(shortage, contentEnd - blockSize);
                    }

                    scanEnd = candidate.Position;
                    scannedAll = false;
                    break;
                }

                if (fits)
                {
                    Record(candidate);
                }
                else
                {
                    shortage = Math.Min(shortage, contentEnd - blockSize);
                }
            }

            // The ranges of breakable positions: the latest position in the fragmentainer
            // (from the first range that ends after the position: the ranges before it were passed)
            var ranges = _flow.Ranges;
            for (var rangeIndex = _flow.GetFirstRangeEndingAfter(_position); rangeIndex < ranges.Count; rangeIndex++)
            {
                ref readonly var range = ref BreakCandidate.ResolveRepeated(in ranges[rangeIndex], ref resolved);
                if (range.Position >= scanEnd - Epsilon)
                    break;

                if (range.RangeEnd <= _position + Epsilon)
                    continue;

                var limit = GetOrigin(Math.Max(range.Position, _position)) + blockSize;
                if (range.Position > limit + Epsilon)
                {
                    shortage = Math.Min(shortage, range.Position + range.CloneEndEdges - limit);

                    // (with a single origin, the next ranges start after the limit too, and their shortage is not smaller)
                    if (_pieces.Count == 1 && range.Position - limit >= shortage - Epsilon)
                        break;

                    continue;
                }

                // (the monolithic content after the range starts in the fragmentainer, and does not fit in any one)
                if (range.FollowingMonolithicBlockSize > blockSize + Epsilon && range.RangeEnd < limit - Epsilon && !_flow.SlicesMonolithicContent)
                    continue;

                // A break at the start of the range would be a break before the content of the box, which is not a possible break
                // (https://drafts.csswg.org/css-break-3/#possible-breaks: no class C break point without a gap)
                var rangePosition = _flow.ClampToValidPosition(Math.Min(Math.Min(range.RangeEnd, scanEnd), limit - range.CloneEndEdges), _position);
                if (double.IsNaN(rangePosition) || rangePosition < range.Position - Epsilon || (!range.IncludesRangeStart && rangePosition <= range.Position + Epsilon) || IsBesideOverflow(rangePosition))
                    continue;

                // A break at the end of the range is not a break inside the box: it is the break after its content (the class A
                // break between the box and its next sibling, with its own rules, or a class C break)
                if (range.ExcludesRangeEnd && rangePosition >= range.RangeEnd - Epsilon && HasCandidateAt(range.RangeEnd))
                    continue;

                if (range.IsInFloat && HasCandidateAt(rangePosition))
                    continue;

                Record(range with { Position = rangePosition, ContentEnd = rangePosition });
            }

            // A break inside a track: its parallel flows break independently (or the track has no content at the break)
            var limitPosition = GetLimitPosition(Math.Max(blockSize, _overflowOffset));
            if (forced is null)
            {
                if (blockingGroup is not null && IsBlockedByConsumedOverflow(blockingGroup, blockedFrom))
                {
                    // (the fragmentainer is as tall as the overflow, but the other items of the row are broken at its end)
                    foreach (var item in blockingGroup.EndingItems[blockingGroup.ClosedTracks])
                    {
                        if (!item.IsBoxDone)
                        {
                            item.Map!.SetBreakEnd(_index, Math.Max(0, blockSize - blockingGroup.CloneEndEdges));
                        }
                    }

                    RecordInside(blockingGroup, blockedFrom, besideOverflow: true);
                }
                else if (blockingGroup is not null)
                {
                    // (the items of the track that continue are broken beside the monolithic item of the track that overflows)
                    var blockedInside = limitPosition - blockingGroup.CloneEndEdges - (RepeatsOwnEdges(blockingGroup) ? blockingGroup.OwnCloneEnd : 0);
                    if (RepeatsOwnEdges(blockingGroup) && blockingGroup.ClosedTracks < blockingGroup.TrackStarts.Length)
                    {
                        blockedInside = WithContentProgress(blockingGroup, blockingGroup.ClosedTracks, blockedInside, blockedFrom);
                    }

                    for (var track = blockingGroup.ClosedTracks; track < blockingGroup.TrackStarts.Length; track++)
                    {
                        blockedInside = Math.Min(blockedInside, GetPushedItemStart(blockingGroup, track));
                    }

                    RecordInside(blockingGroup, Math.Min(blockedFrom, blockedInside), besideOverflow: true);
                }
                else if (groups is not null)
                {
                    for (var i = _groupIndex; i < groups.Count && groups[i].Start < limitPosition - Epsilon; i++)
                    {
                        var group = groups[i];
                        if (group.Generation != _generation)
                            continue;

                        // In a track, or in the gutter after it when it does not disappear at the breaks (an item spans across it)
                        for (var track = group.ClosedTracks; track < group.TrackStarts.Length; track++)
                        {
                            // (a box that repeats its own edges at the break is broken in its content box)
                            var repeatsOwnEdges = RepeatsOwnEdges(group);
                            var inside = limitPosition - group.CloneEndEdges - (repeatsOwnEdges ? group.OwnCloneEnd : 0);
                            var end = track + 1 < group.TrackStarts.Length ? group.TrackStarts[track + 1] : group.TrackEnds[track];
                            if (repeatsOwnEdges)
                            {
                                inside = WithContentProgress(group, track, inside, end);
                            }

                            // (the content of the track from an item pushed to the next fragmentainer is in it: the break is before
                            // the item, fuzz regression)
                            inside = Math.Min(inside, GetPushedItemStart(group, track));
                            if (group.TrackStarts[track] + (repeatsOwnEdges ? group.OwnCloneStart : 0) < inside - Epsilon && inside < end - Epsilon && (inside < group.TrackEnds[track] - Epsilon || _flow.SkipGap(inside) <= inside))
                            {
                                RecordInside(group, inside);
                            }
                        }
                    }
                }

                // The content of the flow ends in the fragmentainer, but not the one of its parallel flows (the boxes without block
                // size at the end of the flow are before the break: the contents that overflow them continue from this fragmentainer)
                if (isUnfinished && blockingGroup is null && GetOffset(_end) <= blockSize + Epsilon && !IsBesideOverflow(_end))
                {
                    // (a flow that starts again in a page of another inline size after its own end, with the contents that overflow its
                    // boxes, does not go back)
                    var end = Math.Max(_end, _position);
                    Record(new BreakCandidate(end, end, BreakAppeal.Perfect) { Sequence = FlowMap.AfterContentSequence });
                }

                // The whole flow is pushed to the next fragmentainer (also the content that does not fit below the floats of
                // the fragmentainer, see ApplyFloatShift; and an item at its start that is pushed alone, see StartBreakAppeal)
                // (an item starts the next fragmentainer after the edges that the boxes around its container repeat there, e.g. a table
                // header)
                var pushedStartEdges = _canBreakBefore ? _flow.OwnerItem?.Group?.CloneStartEdges ?? 0 : 0;
                if (_isItemPushedFromStart)
                {
                    perfect ??= new BreakCandidate(_position, _position, BreakAppeal.Perfect) { CloneStartEdges = pushedStartEdges };
                }
                else if (_shift <= Epsilon && _canBreakBefore && BreaksBeforeAsLastResort)
                {
                    // (a break before the first content of a row: only when the item cannot be broken)
                    lastResort ??= new BreakCandidate(_position, _position, BreakAppeal.LastResort) { CloneStartEdges = pushedStartEdges };
                }
                else if (_canBreakBefore || _shift > Epsilon)
                {
                    perfect ??= new BreakCandidate(_position, _position, BreakAppeal.Perfect) { CloneStartEdges = pushedStartEdges };
                }
            }

            // (the end of the content fits: it does not hide the shortage of a parallel flow that continues after it, e.g. a nested
            // multi-column container whose rows of columns need more block size than its block size in the strip)
            if (scannedAll && GetOffset(_end) - blockSize is var endShortage && endShortage > Epsilon)
            {
                shortage = Math.Min(shortage, endShortage);
            }

            BreakCandidate next;
            BreakAppeal appeal;
            var isMonolithicSlice = false;
            var slicesContent = false;
            if (forced is { } forcedBreak)
            {
                (next, appeal) = (forcedBreak, BreakAppeal.Perfect);
            }
            else if (perfect is { } perfectBreak)
            {
                (next, appeal) = (perfectBreak, BreakAppeal.Perfect);
            }
            else if (widows is { } widowsBreak)
            {
                (next, appeal) = (widowsBreak, BreakAppeal.OrphansWidows);
            }
            else if (avoid is { } avoidBreak)
            {
                (next, appeal) = (avoidBreak, avoidBreak.Appeal == BreakAppeal.OrphansWidows ? BreakAppeal.OrphansWidows : BreakAppeal.Avoid);
                _breaksOrphans = appeal == BreakAppeal.OrphansWidows;
            }
            else if (lastResort is { } lastResortBreak)
            {
                (next, appeal) = (lastResortBreak, BreakAppeal.LastResort);
                slicesContent = isLastResortSliced;
            }
            else if (_flow.SlicesMonolithicContent && FindFirstValid(_flow, _candidateIndex, _position, Math.Min(_end, blockedFrom), _overflowStart, _overflowEnd, blockSize) is { } nextBreak && _flow.GetContentEndBefore(nextBreak) <= _position + Epsilon)
            {
                // No content of the page is before the next break: only the end of a parallel flow does not fit (e.g. the padding of a
                // cell, before the footer that the table repeats). There is nothing to slice, the page ends there
                (next, appeal) = (nextBreak.ResolveRepeated(), BreakAppeal.LastResort);
            }
            else if (_flow.SlicesMonolithicContent && GetLimitPosition(blockSize) is var sliceEnd && sliceEnd > _position + Epsilon && sliceEnd < _end - Epsilon)
            {
                // The pages slice the monolithic content that does not fit in an empty page (PageBreakRules): the next page shows
                // the rest of it, as in the browsers (https://drafts.csswg.org/css-break-3/#monolithic-breaking)
                (next, appeal) = (new BreakCandidate(sliceEnd, sliceEnd, BreakAppeal.LastResort), BreakAppeal.LastResort);
                isMonolithicSlice = true;
            }
            else if (FindFirstValid(_flow, _candidateIndex, _position, Math.Min(_end, blockedFrom), _overflowStart, _overflowEnd, blockSize) is { } overflow)
            {
                // Nothing fits: the fragmentainer overflows with its unbreakable content, and the next one starts at the next possible
                // break (a taller fragmentainer would avoid it: as a break that violates a rule, it makes the balancing stretch the columns)
                (next, appeal) = (overflow.ResolveRepeated(), BreakAppeal.LastResort);
            }
            else if (isUnfinished && blockingGroup is null && _end > _position + Epsilon)
            {
                // The content of the flow overflows the fragmentainer and ends; its parallel flows continue in the next one
                (next, appeal) = (new BreakCandidate(_end, _end, BreakAppeal.LastResort), BreakAppeal.LastResort);
            }
            else
            {
                // The rest of the content does not fit in the last fragmentainer
                RequestSeparatedFloats(double.NegativeInfinity);
                SetLastExtent();
                Commit(double.PositiveInfinity);
                return new AdvanceResult(IsFinished: true, _end, 0, BreakAppeal.LastResort, shortage);
            }

            RequestSeparatedFloats(appeal == BreakAppeal.LastResort ? double.NegativeInfinity : next.Position);
            if (forced is not null && _flow.IsPaged)
            {
                KeepFloatsBeforeForcedBreak(next.Position, blockSize);
            }

            // A flow that is pushed to the next fragmentainer starts again there
            var isStartShifted = IsStartShifted() && Math.Abs(next.Position - _position) <= Epsilon;
            var isPushed = (_canBreakBefore || _shift > Epsilon) && next.Position <= _position + Epsilon;
            Commit(next.Position, isPushed, isAfterContent: next.Sequence == FlowMap.AfterContentSequence, next.Sequence, isStartShifted);

            // https://drafts.csswg.org/css-gaps-1/#gaps: "the gap disappears when it coincides with a fragmentation break"
            // (also the block-end margin of the last child of a box: https://drafts.csswg.org/css-break-3/#break-margins)
            var position = next.Position;
            if (!next.KeepsGap && _flow.SkipGap(position) is var afterGap && afterGap > position && afterGap <= _end + Epsilon)
            {
                position = afterGap;
            }

            // (the edges repeated at the break by a box whose border box has a specified block size are taken from it)
            position += next.SkipAfter;

            // (the flow does not progress while an item that was pushed alone, taller than what remains of its track, is broken after
            // the end of the track, or while an item that ends after its track in the strip is broken after the end of the track: each
            // fragmentainer takes its block size from the box of the item, which would never end). The break can also be before the end
            // of a track that ends in the fragmentainer (e.g. between the lines of a float beside it): the flow stays there.
            var consumesOverflow = false;
            var isBlocked = !isPushed && next.Position <= _position + Epsilon;
            foreach (var item in _open)
            {
                var isPushedItem = item.PushShift > Epsilon && item.End <= position + Epsilon;
                var trackEnd = item.Group!.TrackEnds[item.EndTrack];
                if (isPushedItem || (item.End > position + Epsilon && (trackEnd <= position + Epsilon || (isBlocked && item.End > trackEnd + Epsilon && GetOffset(trackEnd) <= blockSize + Epsilon))))
                {
                    var remaining = Math.Max(0, GetItemEndOffset(item) - (blockSize - next.CloneEndEdges));
                    item.PushShift = Math.Min(item.PushShift, Math.Max(isPushedItem ? 2 * Epsilon : double.NegativeInfinity, position - item.End + remaining));
                    consumesOverflow |= !isPushedItem && !item.IsFloat;
                }
            }

            // (the flow does not continue after its other content either: the items continue apart)
            if (consumesOverflow)
            {
                _end = Math.Min(_end, Math.Max(position, _flow.GetEndWithoutItemOverflow()));
            }

            // The boxes that end in the truncated gap end at the end of the fragmentainer
            var endBeforeBreak = Math.Min(next.ContentEnd, next.Position);
            if (_flow.GetGapStart(position) is var truncatedFrom && truncatedFrom < position - Epsilon)
            {
                // (the content of a float is not truncated with the gap beside it)
                _flow.RequestSeparatedFloats(Math.Min(position, GetLimitPosition(blockSize)), position);
                endBeforeBreak = Math.Min(endBeforeBreak, Math.Max(truncatedFrom, _position));
                _map.AddTruncation(truncatedFrom, position, _index, Math.Max(blockSize, GetPlacedOffset(truncatedFrom)));
            }

            if (position >= _end - Epsilon && !isUnfinished && next.Appeal != BreakAppeal.Forced)
            {
                // The flow ends with the truncated gap
                LastExtent = Math.Min(blockSize, GetPlacedOffset(position));
                return new AdvanceResult(IsFinished: true, _end, 0, appeal, shortage);
            }

            // (the breaks at the same position that follow the break in the content are not taken yet)
            var sequence = Math.Abs(position - next.Position) <= Epsilon ? next.Sequence : 0;
            if (next.EndsWithContent && Math.Abs(position - next.Position) <= Epsilon)
            {
                // (the boxes broken at the break end with the content before it, see BreakCandidate.EndsWithContent)
                _map.SetBreakEnd(_index, Math.Min(blockSize, GetPlacedOffset(endBeforeBreak)));
            }
            else if (_flow.OwnerItem is not null)
            {
                _map.SetBreakEnd(_index, Math.Max(blockSize, GetPlacedOffset(endBeforeBreak)));
            }

            // https://drafts.csswg.org/css-inline-3/#text-box-trim: the first formatted line of the fragmentainer is trimmed on its
            // block-start side: the trimmed part of the line box is before the block-start edge of the fragmentainer
            var displayOffset = next.CloneStartEdges - (Math.Abs(position - next.Position) <= Epsilon ? next.StartTrim : 0);
            _index++;
            _map.Add(position, _index, position - displayOffset, isBreak: true, sequence);

            // (a break inside a track, at the end of the track, takes none of the possible breaks at its position)
            if (sequence != 0 || Math.Abs(position - _position) > Epsilon)
            {
                _startCandidateIndex = FindFirstAfter(candidates, position - (2 * Epsilon));
                while (sequence != 0 && _startCandidateIndex < candidates.Count && candidates[_startCandidateIndex].Position <= position + Epsilon && candidates[_startCandidateIndex].Sequence <= sequence)
                {
                    _startCandidateIndex++;
                }
            }

            _position = position;
            _displayOffset = displayOffset;
            _canBreakBefore = false;
            _candidateIndex = FindFirstAfter(candidates, position - (2 * Epsilon));
            while (_candidateIndex < candidates.Count && candidates[_candidateIndex].Position <= position + Epsilon && (sequence == 0 || candidates[_candidateIndex].Sequence <= sequence))
            {
                _candidateIndex++;
            }

            // (the content before the break ends with the edges that the boxes broken there repeat: they overflow the fragmentainer
            // when the repeated edges do not fit in it)
            if (isMonolithicSlice)
            {
                _flow.AddMonolithicSlice(_index);
            }

            return new AdvanceResult(IsFinished: false, position, displayOffset, appeal, shortage) { ContentEnd = endBeforeBreak + next.CloneEndEdges, IsMonolithicSlice = isMonolithicSlice, SlicesContent = slicesContent || isMonolithicSlice, HasUnfinishedFlows = hasUnfinishedBoxes };

            // Asks to fragment apart the floats whose content prevents a break that fits after the one that is taken instead
            void RequestSeparatedFloats(double taken)
            {
                for (var i = _rejected.Count - 1; i >= 0 && _rejected[i] > Math.Max(taken, _position) + Epsilon; i--)
                {
                    if (_flow.RequestSeparatedFloats(_rejected[i], _rejected[i]))
                        return;
                }
            }

            // Records a possible break that fits: the latest one of the best appeal is chosen. The parallel flows that start before the
            // break and are broken by the end of the fragmentainer lower its appeal
            void Record(BreakCandidate candidate)
            {
                // A break beside a box with break-inside: avoid (in a parallel flow, or overflowing content) breaks the box
                var effective = candidate.Appeal;
                var violatesWidowsOnly = false;
                if (candidate.Lines is { } lines && effective is BreakAppeal.Perfect or BreakAppeal.OrphansWidows)
                {
                    // https://drafts.csswg.org/css-break-3/#widows-orphans: as in Blink, the line boxes before the break are counted
                    // in the fragmentainer (the fragment of the block container)
                    var before = candidate.LineIndex - lines.GetFirstLine(_position);
                    var after = lines.Tops.Length - candidate.LineIndex;
                    effective = before >= lines.Orphans && after >= lines.Widows ? BreakAppeal.Perfect : BreakAppeal.OrphansWidows;
                    violatesWidowsOnly = effective == BreakAppeal.OrphansWidows && before >= lines.Orphans;
                }

                if (effective == BreakAppeal.Perfect && _flow.IsInsideAvoidedBox(candidate.Position, GetOrigin(candidate.Position)))
                {
                    effective = BreakAppeal.Avoid;
                }

                var isSliced = false;
                foreach (var penalty in _penalties)
                {
                    // (an item that starts at the position of the break is broken by it when the break follows it in the content, e.g.
                    // a cell that spans several rows in a row without block size: see IsBeforeBreakAt)
                    if (penalty.Start < candidate.Position - Epsilon || (candidate.Sequence > penalty.Sequence && penalty.Start <= candidate.Position + Epsilon))
                    {
                        effective = Worst(effective, penalty.Appeal);
                        isSliced |= penalty.IsSliced;
                    }
                }

                if (violatesWidowsOnly && effective == BreakAppeal.OrphansWidows)
                {
                    // (the first one of the last block container)
                    if (widows is not { } firstBreak || !ReferenceEquals(firstBreak.Lines, candidate.Lines))
                    {
                        widows = candidate with { Appeal = effective };
                    }

                    return;
                }

                ref var best = ref perfect;
                if (effective is BreakAppeal.Avoid or BreakAppeal.OrphansWidows)
                {
                    best = ref avoid;
                    candidate = candidate with { Appeal = effective };
                }
                else if (effective == BreakAppeal.LastResort)
                {
                    best = ref lastResort;

                    // (the pages slice the monolithic content of an item only when no break before the item fits, e.g. a row beside
                    // a cell that spans it and that has no better break: the slice does not follow the header repeated by the table)
                    if (best is not null && isSliced && !isLastResortSliced)
                        return;

                    isLastResortSliced = isSliced;
                }

                // (the breaks inside boxes with break-inside: avoid prefer the ones inside fewer of them, see BreakCandidate.AvoidDepth)
                if (best is not { } current
                    || (current.AvoidDepth > 0 && candidate.AvoidDepth > 0 && current.AvoidDepth != candidate.AvoidDepth && effective == BreakAppeal.Avoid && current.Appeal == BreakAppeal.Avoid
                        ? candidate.AvoidDepth < current.AvoidDepth
                        : candidate.Position >= current.Position))
                {
                    best = candidate;
                }
            }

            // Records the possible breaks at the start of the fragmentainer when its content is shifted after a track that ends in it
            // (see IsStartShifted). Returns whether one of them is forced
            bool RecordStart()
            {
                if (!IsStartShifted())
                    return false;

                var startCandidates = _flow.Candidates;
                for (var i = _startCandidateIndex; i < startCandidates.Count && startCandidates[i].Position <= _position + Epsilon; i++)
                {
                    var candidate = startCandidates[i].ResolveRepeated();
                    if (candidate.Position >= _end - Epsilon && !(candidate.Appeal == BreakAppeal.Forced && IsTrackForcedBreak(candidate.Sequence)))
                        break;

                    if (candidate.Appeal == BreakAppeal.Forced)
                    {
                        forced = candidate;
                        return true;
                    }

                    if ((candidate.IsBeforeFloat && !_flow.BreaksBeforeFloats) || candidate.IsAfterRepeatedHeader || (candidate.IsPastEndOnly && GetOffset(_position) < blockSize - Epsilon)
                        || candidate.OnlyEdgesFrom <= _position + Epsilon || (_flow.SlicesMonolithicContent && candidate.EdgesOnlyFrom <= _position + Epsilon) || IsBesideOverflow(_position))
                        continue;

                    Record(candidate);
                }

                if (_hasShiftedItems)
                {
                    lastResort ??= new BreakCandidate(_position, _position, BreakAppeal.LastResort) { KeepsGap = true };
                }

                return false;
            }

            void RecordInside(ParallelGroup group, double position, bool besideOverflow = false)
            {
                position = _flow.ClampToValidPosition(position, _position - (2 * Epsilon));
                if (double.IsNaN(position) || position < _position - Epsilon || (IsBesideOverflow(position) && !besideOverflow))
                    return;

                var repeatsOwnEdges = RepeatsOwnEdges(group);
                if (repeatsOwnEdges && position <= _position + Epsilon)
                    return;

                // (no break inside the block-end edges of the box: a break before them, when the content progresses)
                var groupEnd = group.TrackEnds[^1];
                if (group.BlockEndEdges > Epsilon && position > groupEnd - group.BlockEndEdges + Epsilon && position < groupEnd - Epsilon)
                {
                    position = groupEnd - group.BlockEndEdges;
                    if (position <= _position + Epsilon)
                        return;
                }

                Record(new BreakCandidate(position, position, group.InRepeatedFooter is { IsFooterDisabled: false } ? BreakAppeal.LastResort : group.Avoid ? BreakAppeal.Avoid : BreakAppeal.Perfect)
                {
                    AvoidDepth = group.AvoidDepth,
                    CloneStartEdges = group.CloneStartEdges + (repeatsOwnEdges ? group.OwnCloneStart : 0),
                    CloneEndEdges = group.CloneEndEdges + (repeatsOwnEdges ? group.OwnCloneEnd : 0),
                    KeepsGap = true,
                    SkipAfter = repeatsOwnEdges && group.ShrinksAtBreaks ? Math.Min(group.OwnCloneStart + group.OwnCloneEnd, Math.Max(0, group.TrackEnds[^1] - group.OwnCloneEnd - position)) : 0,
                });
            }

            // The repeated edges of a box take the whole fragmentainer: as in Blink and Gecko, each fragment of the box has 1px
            // of its content at least (the fragmentation makes progress), and overflows the fragmentainer
            double WithContentProgress(ParallelGroup group, int track, double inside, double end)
            {
                // (the box ends in the fragmentainer when the rest of its content is not taller: no fragment with its edges only)
                var progress = Math.Max(group.TrackStarts[track] + group.OwnCloneStart, _position) + MinimumContentProgress;
                return progress < end - group.OwnCloneEnd - Epsilon ? Math.Max(inside, progress) : inside;
            }

            bool IsValid(double position) => !IsBesideOverflow(position) && _flow.ClampToValidPosition(position, _position) is var clamped && !double.IsNaN(clamped) && Math.Abs(clamped - position) < Epsilon;

            // (a box does not repeat its edges at a break that slices its monolithic contents: as in Blink, the page grows over them)
            bool RepeatsOwnEdges(ParallelGroup group)
                => !group.HasEnded && group.OwnCloneStart + group.OwnCloneEnd > 0 && !group.Items.Exists(item => item.IsMonolithicSlice && item.AdvancedIndex == _index);
        }

        /// <summary>
        /// Keeps in the current page the floats that start before a forced break and whose margin box ends after it (a float
        /// whose block-start margin places it after the break, in the strip) when they fit in the rest of the page (see
        /// <see cref="FragmentationFlow.KeepFloat"/>, WPT css/css-page/fixedpos-010-print-ref.html).
        /// </summary>
        private void KeepFloatsBeforeForcedBreak(double breakPosition, double blockSize)
        {
            if (_flow.OwnFloats is not { } floats)
                return;

            foreach (var extent in floats)
            {
                if (extent.Start >= _position - Epsilon && extent.Start < breakPosition - Epsilon && extent.End > breakPosition + Epsilon
                    && !extent.IsPushed && !extent.IsSeparated && GetOffset(extent.End) <= blockSize + Epsilon && _flow.GetFloatMap(extent.Fragment) is null)
                {
                    var map = new FlowMap();
                    map.Add(double.NegativeInfinity, _index, GetOrigin(extent.Start), isBreak: false);
                    _flow.KeepFloat(extent, map, breakPosition);
                }
            }
        }

        /// <summary>The smallest block size of the content of a fragment of a box whose repeated edges (<c>box-decoration-break: clone</c>) do not fit in a fragmentainer.</summary>
        private const double MinimumContentProgress = 1;

        /// <summary>
        /// Returns whether a break is between the block-end margin of the last content of the contents of a box in the pages (a
        /// body of a fixed block size) and the empty boxes after it (whose margins collapse through them), after the end of the
        /// page, when that content fits in it.
        /// </summary>
        private bool IsBreakInMarginsAtTheEnd(in BreakCandidate candidate, double blockSize) =>
            _flow.IsPaged && _flow.OwnerItem is not null
            && candidate.IsBetweenMargins && candidate.Appeal != BreakAppeal.Forced && GetOffset(candidate.Position) > blockSize + Epsilon
            && candidate.Position > _position + Epsilon && GetOffset(_flow.GetContentEndBefore(candidate)) + candidate.CloneEndEdges <= blockSize + Epsilon;

        /// <summary>
        /// Returns whether the content at the start of the current fragmentainer is shifted by the tracks of parallel flows that end
        /// in it: the items of a track pushed by their breaks end in fragmentainers after the one that the end of the track is in, so
        /// the flow breaks at the end of the track in each of them. The content after the track follows the items in the last one:
        /// it does not start that fragmentainer, so a break before it is a possible break, although it is at the position of the
        /// previous break.
        /// </summary>
        private bool IsStartShifted() => !_canBreakBefore && _shift <= Epsilon && GetOffset(_position) > _startOffset + Epsilon;

        private bool IsBesideOverflow(double position) => position > _overflowStart + Epsilon && position < _overflowEnd - Epsilon;

        /// <summary>
        /// Shifts the content of the flow at the start of the current fragmentainer below the pushed floats that a box of the flow
        /// avoids (see <see cref="FragmentationFlow.GetFloatAvoider"/>): the box was laid out in the strip before the float, which
        /// is in a later fragmentainer, so its part in the fragmentainer of the float (and in the next ones, while the float
        /// continues) starts below the float, as in Blink. These floats are fragmented apart, by the block size of the
        /// fragmentainers (they are not shifted with the content).
        /// </summary>
        private void ApplyFloatShift(double blockSize)
        {
            _shift = StartShift;
            _shiftedBox = null;
            StartShift = 0;
            if (_shift > Epsilon && StartShiftBox is { } shiftedBox && ReferenceEquals(_flow.OwnerItem?.Box, shiftedBox))
            {
                // (the flow is the contents of the box that is shifted: the slicer places its fragment with the breaks of its contents)
                _map.AddStartShift(_index, _shift, shiftedBox);
            }

            StartShiftBox = null;
            if (_flow.HasPushedFloats && _flow.OwnFloats is { } floats)
            {
                // The floats that start the fragmentainer
                for (; _floatIndex < floats.Count && floats[_floatIndex].Start <= _position + Epsilon; _floatIndex++)
                {
                    var extent = floats[_floatIndex];
                    if (extent.IsPushed && extent.Start >= _position - Epsilon && _flow.GetFloatAvoider(extent, _position) is not null)
                    {
                        var map = new FlowMap();
                        _flow.SetFloatMap(extent.Fragment, map);
                        (_floats ??= []).Add((extent, 0, map));
                    }
                }

                if (_floats is not null)
                {
                    var shift = 0d;
                    for (var i = 0; i < _floats.Count; i++)
                    {
                        var (extent, consumed, map) = _floats[i];
                        var remaining = extent.End - extent.Start - consumed;
                        if (remaining <= Epsilon)
                            continue;

                        map.Add(consumed == 0 ? double.NegativeInfinity : extent.Start + consumed, _index, extent.Start + consumed - _displayOffset, isBreak: true);
                        if (_flow.GetFloatAvoider(extent, _position) is { } avoider)
                        {
                            shift = Math.Max(shift, Math.Min(remaining, blockSize - _displayOffset));
                            _shiftedBox = avoider;
                        }

                        _floats[i] = (extent, extent.IsMonolithic ? consumed + remaining : consumed + Math.Max(MinFloatProgress, blockSize - _displayOffset), map);
                    }

                    if (shift > Epsilon && _shift <= Epsilon)
                    {
                        _shift = shift;
                        _map.AddStartShift(_index, shift, _shiftedBox!);
                    }
                    else
                    {
                        _shiftedBox = null;
                    }
                }
            }

            if (_shift > Epsilon)
            {
                AddShift(_position, _shift);
            }
        }

        /// <summary>The smallest block size of a float that a fragmentainer consumes (the fragmentation makes progress).</summary>
        private const double MinFloatProgress = 1;

        /// <summary>Returns whether a parallel flow is in a box (the box of its container, or a descendant).</summary>
        private static bool IsInside(ParallelItem item, BoxFragment box)
        {
            for (Fragment? current = item.Group?.Container; current is not null; current = current.Parent)
            {
                if (ReferenceEquals(current, box))
                    return true;
            }

            return false;
        }

        /// <summary>Sets <see cref="LastExtent"/> when the flow ends in the current fragmentainer.</summary>
        private void SetLastExtent() => SetLastExtent(_end);

        /// <summary>Sets <see cref="LastExtent"/> when the flow ends in the current fragmentainer at a position (the end of the flow, or the start of its truncated block-end margin).</summary>
        private void SetLastExtent(double end)
        {
            var extent = GetOffset(end);
            foreach (var item in _advanced)
            {
                if (item.IsBoxDone && item.EndIndex == _index)
                {
                    extent = Math.Max(extent, item.EndOffset);
                }

                if (item.AdvancedIndex == _index && item.Cursor is FlowCursor cursor)
                {
                    extent = Math.Max(extent, cursor.LastExtent);
                }
            }

            LastExtent = extent;
        }

        /// <summary>Shifts the content of the flow from a position in the current fragmentainer.</summary>
        private void AddShift(double from, double delta)
        {
            var index = _pieces.Count;
            while (index > 1 && _pieces[index - 1].From > from + Epsilon)
            {
                index--;
            }

            var origin = _pieces[index - 1].Origin - delta;
            if (index > 1 && Math.Abs(_pieces[index - 1].From - from) <= Epsilon)
            {
                _pieces[index - 1] = (from, origin);
            }
            else
            {
                _pieces.Insert(index, (from, origin));
                index++;
            }

            for (var i = index; i < _pieces.Count; i++)
            {
                _pieces[i] = (_pieces[i].From, _pieces[i].Origin - delta);
            }
        }

        /// <summary>Returns whether the flow has a possible break at a position (not in a range).</summary>
        private bool HasCandidateAt(double position)
        {
            var candidates = _flow.Candidates;
            for (var i = FindFirstAfter(candidates, position - (2 * Epsilon)); i < candidates.Count && candidates[i].Position <= position + Epsilon; i++)
            {
                if (Math.Abs(candidates[i].Position - position) <= Epsilon && (!candidates[i].IsBeforeFloat || _flow.BreaksBeforeFloats))
                    return true;
            }

            return false;
        }

        /// <summary>Returns whether the rest of the flow has a forced break.</summary>
        private bool HasForcedBreak()
        {
            var candidates = _flow.Candidates;
            var isStartShifted = IsStartShifted();
            var first = isStartShifted ? _startCandidateIndex : _candidateIndex;
            for (var i = first; i < candidates.Count && candidates[i].Position <= _end + Epsilon; i++)
            {
                // (not a forced break at the start of a page that does not start after a track, which is not taken (see Advance): the
                // rest of the flow may fit in the page)
                if (_flow.IsPaged && _shift <= Epsilon && first == _candidateIndex && candidates[i].Position <= _position + Epsilon && !IsTrackForcedBreak(candidates[i].Sequence))
                    continue;

                // (also a forced break between tracks without block size at the end of the flow, at the start of the fragmentainer)
                // (in the pages, not a forced break between siblings at the start of a parallel flow at the start of the page, which is
                // not taken there, see GetForcedBreakBefore: e.g. the contents of a body after empty boxes and a forced break, laid out
                // again in the page after that break; in the columns, such a break makes an empty column)
                var isAtStart = candidates[i].Position <= _position + Epsilon;
                if (candidates[i].Appeal == BreakAppeal.Forced && candidates[i].Position >= _position - Epsilon
                    && ((candidates[i].Position < _end - Epsilon && (!isAtStart || isStartShifted || !candidates[i].IsBetweenSiblings || _flow.OwnerItem is null || !_flow.IsPaged))
                        || (isAtStart && IsTrackForcedBreak(candidates[i].Sequence))))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Returns the position of the flow that is at the end of the current fragmentainer.</summary>
        private double GetLimitPosition(double blockSize)
        {
            for (var i = 0; i < _pieces.Count; i++)
            {
                var position = _pieces[i].Origin + blockSize;
                if (i + 1 == _pieces.Count || position < _pieces[i + 1].From)
                    return Math.Max(position, i == 0 ? position : _pieces[i].From);
            }

            return _pieces[^1].Origin + blockSize;
        }

        /// <summary>
        /// The start of the item of a track that is pushed alone from the start of the current fragmentainer to the next one (see
        /// <see cref="StartBreakAppeal"/>), when it is the only item of the track (e.g. an item of a column flex container), or +∞.
        /// (The items beside a pushed item in its track, e.g. in a line of a row flex container, break inside the fragmentainer.)
        /// </summary>
        private double GetPushedItemStart(ParallelGroup group, int track)
        {
            if (!_isItemPushedFromStart || group.StartingItems[track] is not [var item] || item.PushedGeneration != _generation || item.PushedIndex != _index)
                return double.PositiveInfinity;

            return item.Start;
        }

        /// <summary>
        /// Places the tracks of a group that are in the current fragmentainer: starts their parallel flows, and ends the tracks whose
        /// items all end in the fragmentainer (the content after a track that grew is shifted). Returns false when the next track
        /// starts after the fragmentainer; sets <paramref name="blockedFrom"/> to the end of the track that continues in the next
        /// fragmentainer.
        /// </summary>
        private bool PlaceTracks(ParallelGroup group, double blockSize, ref double shortage, ref double blockedFrom)
        {
            for (var track = group.ClosedTracks; track < group.TrackStarts.Length; track++)
            {
                // A track after a forced break at the start of the fragmentainer that the flow has not taken yet (several tracks
                // without block size at the same position, e.g. the lines of items with negative margins) starts a next one
                if (group.ForcedBreakSequences is { } forcedSequences && forcedSequences[track] != 0 && group.TrackStarts[track] <= _position + Epsilon
                    && IsCandidateLeft(group.TrackStarts[track], forcedSequences[track]))
                {
                    return false;
                }

                var isAfterFragmentainer = false;
                var isTrackStarted = false;
                var spillover = GetSpannedGapSpillover(group, track, _position);
                foreach (var item in group.StartingItems[track])
                {
                    if (item.Generation == _generation)
                    {
                        isTrackStarted = true;
                        continue;
                    }

                    // An item at the start of the fragmentainer is placed in it even when it does not fit
                    // (an item that starts before its track, with a negative margin, starts with the track)
                    var origin = GetOrigin(item.Start) + spillover;
                    var flowStart = Math.Max(item.Start, group.TrackStarts[track]);
                    var isShiftedStart = flowStart <= _position + Epsilon && IsStartShifted();

                    // (an item without block size at the end of the fragmentainer is started: it is before the break when the break
                    // follows its group in the content, as the boxes without block size of the flow, see Commit and IsBeforeBreakAt)
                    var flowStartOffset = GetOffset(flowStart) - spillover;
                    var isEmptyAtEnd = item.End - item.Start <= Epsilon && flowStartOffset <= blockSize + Epsilon;

                    // (a float that was pushed to the next fragmentainer is at the position where that fragmentainer starts, which may also
                    // be the end of the content of the flow in this one, above its end: the float does not start in what remains of it)
                    var isPushedFloat = flowStart >= _end - Epsilon && item.PushedLeadingEnd - item.Start + flowStartOffset > blockSize + Epsilon;
                    if ((flowStartOffset >= blockSize - Epsilon || isPushedFloat) && !isEmptyAtEnd && (flowStart > _position + Epsilon || isShiftedStart))
                    {
                        _hasShiftedItems |= isShiftedStart;

                        // (an item that spans the next tracks and starts in one of them, e.g. aligned at the end of its grid area,
                        // does not keep them out of the fragmentainer: they are placed, and the item in a next fragmentainer)
                        if (track + 1 < group.TrackStarts.Length && item.Start >= group.TrackStarts[track + 1] - Epsilon)
                        {
                            _hasDeferredItems = true;
                            continue;
                        }

                        item.DeferredGeneration = _generation;
                        isAfterFragmentainer = true;
                        continue;
                    }

                    // As in Blink, an item that was after the end of a previous fragmentainer and starts before the start of this one
                    // (its track grew with monolithic content that overflowed that fragmentainer) starts it: its offset is truncated
                    // (also an item that was pushed alone from the start of a previous one, see StartBreakAppeal)
                    var wasPushed = item.IsPushedBeforeBalance || (item.PushedGeneration == _generation && item.PushedIndex < _index);
                    // (after the edges that the boxes around it repeat there, e.g. a table header)
                    item.PushShift = item.BalanceResume?.PushShift ?? 0;
                    var truncatedOrigin = item.Start - group.CloneStartEdges;
                    var isTruncated = false;
                    if (item.BalanceResume is null && item.Start < _position - Epsilon && (item.Start > group.TrackStarts[track] + Epsilon || wasPushed))
                    {
                        // (the box of the item is displaced from the flow of its container: its block-end edge follows)
                        item.PushShift = origin - truncatedOrigin;
                        origin = truncatedOrigin;
                        isTruncated = true;
                    }
                    else if (item.BalanceResume is null && flowStart < _position - Epsilon && (item.DeferredGeneration == _generation || (item.IsFloat && flowStart >= _start - Epsilon)))
                    {
                        // (an item of a track without block size at the end of the previous fragmentainer, which does not start in it, e.g.
                        // a cell that spans the next rows: the gap after the track is truncated at the break. The box of the item still
                        // ends with its last track when it grows with its contents)
                        // (also a float fragmented apart that follows such a float: the tracks after the first one that is after the end of the
                        // fragmentainer are not visited, but a float that the cursor reaches only now was not in its previous fragmentainers)
                        item.PushShift = item.CanGrow ? 0 : origin - truncatedOrigin;
                        origin = truncatedOrigin;
                        isTruncated = true;
                    }

                    // As in Blink, an item at the start of a track that starts the fragmentainer, in a container that started in a
                    // previous one, may be pushed alone when the break before it is a possible break (see StartBreakAppeal)
                    // (an item at the start of the content of the fragmentainer, after the repeated edges, is not pushed again to the next one)
                    var offset = item.Start - origin;
                    var pushOffset = isTruncated ? 0 : offset;
                    var isResumedStart = StartBreakAppeal == BreakAppeal.Perfect && !item.BreaksBeforeAsLastResort && Math.Abs(pushOffset) <= Epsilon
                        && group.TrackStarts[track] <= _position + Epsilon && group.Start < _position - Epsilon;

                    // An item with break-inside: avoid that can be pushed alone and does not fit is pushed (also when it has no
                    // content to push: its box would be broken). It does not fit when it covers the edges that the boxes around it repeat at
                    // the end, e.g. a table footer
                    if (((item.CanBreakBefore && pushOffset > Epsilon) || isResumedStart) && item.Avoid && item.Nested is null && GetItemEndOffset(item) > blockSize - group.CloneEndEdges + Epsilon)
                    {
                        item.PushedGeneration = _generation;
                        item.PushedIndex = _index;
                        _hasDeferredItems = true;
                        _isItemPushedFromStart |= !(item.CanBreakBefore && pushOffset > Epsilon) && group.StartingItems[track].Count == 1;
                        continue;
                    }

                    isTrackStarted = true;
                    item.Generation = _generation;
                    item.IsBoxDone = false;
                    item.Group!.HasEnded = false;
                    item.IsFlowDone = false;
                    item.IsContentPlaced = false;
                    item.IsPushRequested = false;
                    item.Map = new FlowMap();
                    item.Map.Add(double.NegativeInfinity, _index, origin, isBreak: false);
                    item.MaxStart = (_index, offset);
                    item.MaxConsumed = 0;
                    item.MaxIndex = (_index, double.NaN);
                    if (item.Nested is { } nested)
                    {
                        var nestedCursor = new NestedColumnsCursor(item, nested, offset);
                        if (nested.BalanceResume is { } resume && offset < -Epsilon)
                        {
                            // (a container that continues from the previous fragmentainers of the placement in progress, whose
                            // rows of columns are balanced on a trial flow, see NestedColumns.BalanceResume)
                            nestedCursor.ResumeAt(resume.Position, resume.Consumed, _index);
                        }

                        item.Cursor = nestedCursor;
                    }
                    else if (item.BalanceResume is var (resumePosition, resumeDisplayOffset, _))
                    {
                        // (an item that continues from the previous fragmentainers of the placement in progress, see BalanceResume)
                        item.Map.Add(resumePosition, _index, resumePosition - resumeDisplayOffset, isBreak: true);
                        var cursor = new FlowCursor(item.Flow, item.Map, resumePosition, item.Flow.ContentEnd, _index, item.Flow.NextGeneration(), canBreakBefore: false);
                        cursor.SetOrigin(resumePosition - resumeDisplayOffset);
                        item.Cursor = cursor;
                    }
                    else
                    {
                        // (a new generation: the parallel flows of the item start again when the item does, after a break before it)
                        // (the box of an item without block size at the end of the fragmentainer stays in it, but there is no room for the
                        // contents that overflow it: they start the next fragmentainer, as in Blink)
                        var isContentAfterEnd = isEmptyAtEnd && pushOffset > Epsilon && flowStartOffset >= blockSize - Epsilon;
                        var canBreakBefore = (item.CanBreakBefore && pushOffset > Epsilon) || isResumedStart || isContentAfterEnd;
                        var cursor = new FlowCursor(item.Flow, item.Map, GetForcedBreakBefore(item.Flow, item.Start, breaksAtStart: pushOffset > Epsilon), item.Flow.ContentEnd, _index, item.Flow.NextGeneration(), canBreakBefore, includesStart: true) { BreaksBeforeAsLastResort = item.BreaksBeforeAsLastResort };
                        cursor.SetOrigin(origin);
                        // (the pages slice the monolithic content that does not fit in the page instead: SlicesMonolithicContent)
                        if (!isContentAfterEnd && !item.CanGrow && !double.IsNaN(item.LeadingMonolithicEnd) && GetItemEndOffset(item) <= blockSize + Epsilon
                            && !(_flow.SlicesMonolithicContent && GetOffset(item.LeadingMonolithicEnd) > blockSize + Epsilon))
                        {
                            cursor.SetLeadingEnd(item.LeadingMonolithicEnd);
                        }

                        item.Cursor = cursor;
                    }

                    _started.Add(item);
                    AdvanceItem(item, blockSize, ref shortage);
                }

                if (isAfterFragmentainer)
                {
                    // (the items of the track that are after the end of the fragmentainer are placed in a next one, also a float fragmented
                    // apart at the end of the flow, which has no content after the fragmentainer)
                    _hasDeferredItems |= isTrackStarted || group.Items[0].IsFloat;
                    return false;
                }

                // The track ends when its items end
                var isNestedTrack = group.Items is [{ Nested: not null }] && ReferenceEquals(group.Container, group.Items[0].Box);
                var trackEnd = group.TrackEnds[track];
                var end = GetOffset(trackEnd);
                var endMargin = 0d;

                // (the pages slice the monolithic content of the track: its end follows the flows of its items, which follow the
                // slices, while the position of its end in the strip does not, see TryFinishBox)
                var isSlicedTrack = _flow.StartsInMonolithicSlice(_index);
                var slicedEnd = double.NegativeInfinity;
                foreach (var item in group.EndingItems[track])
                {
                    if (!item.CountsForTrack)
                        continue;

                    if (item.Generation != _generation || !TryFinishBox(item, blockSize, ref shortage))
                    {
                        blockedFrom = trackEnd;
                        return true;
                    }

                    if (item.EndIndex == _index && group.CanGrow)
                    {
                        // (a nested multi-column container may also be shorter than in the strip, where its rows are not limited)
                        end = isNestedTrack ? item.EndOffset : Math.Max(end, item.EndOffset + item.MarginEnd);
                        endMargin = Math.Max(endMargin, item.MarginEnd);
                        slicedEnd = Math.Max(slicedEnd, item.EndOffset + item.MarginEnd);
                    }
                }

                if (isSlicedTrack && !isNestedTrack && double.IsFinite(slicedEnd))
                {
                    // (as in Blink, the edges repeated at the start of the page, a table header, are placed over the rest of the
                    // monolithic content: the content after the track follows them)
                    end = Math.Max(slicedEnd, GetOffset(_position));
                }

                if (end > GetOffset(trackEnd) + Epsilon || (end < GetOffset(trackEnd) - Epsilon && (isNestedTrack || isSlicedTrack)))
                {
                    // The content after the track is shifted (it may overlap the end margins of the items)
                    AddShift(Math.Max(_position, trackEnd - endMargin), end - GetOffset(trackEnd));
                }
            }

            return true;
        }

        /// <summary>
        /// Returns whether the rest of a row of a grid lanes container that continues after the fragmentainer is the overflow of its
        /// monolithic items: the other items of the row have no content left, so the overflow takes no space in the next fragmentainer,
        /// where they end and the next row starts (https://drafts.csswg.org/css-grid-3/#pagination).
        /// </summary>
        private bool IsBlockedByConsumedOverflow(ParallelGroup group, double blockedFrom)
        {
            if (group.Container.Box.Display.Inside != DisplayInside.GridLanes || blockedFrom > _overflowEnd + Epsilon || group.ClosedTracks >= group.TrackStarts.Length)
                return false;

            foreach (var item in group.EndingItems[group.ClosedTracks])
            {
                if (item.Generation != _generation || !item.IsFlowDone || (!item.IsBoxDone && !item.CanGrow))
                    return false;
            }

            return true;
        }

        /// <summary>Returns the offset of the block-end edge of the box of a parallel flow in the current fragmentainer (the box may be displaced, see <see cref="ParallelItem.PushShift"/>).</summary>
        private double GetItemEndOffset(ParallelItem item) => GetOffset(item.End + item.PushShift);

        /// <summary>Returns whether a forced break is between two tracks of a group of the flow (see <see cref="ParallelGroup.ForcedBreakSequences"/>).</summary>
        private bool IsTrackForcedBreak(int sequence)
        {
            if (_flow.Groups is { } groups)
            {
                foreach (var group in groups)
                {
                    if (group.ForcedBreakSequences is { } sequences && Array.IndexOf(sequences, sequence) > 0)
                        return true;
                }
            }

            return false;
        }

        /// <summary>Returns whether the possible break of a sequence at a position is after the start of the fragmentainer (it was not taken yet).</summary>
        private bool IsCandidateLeft(double position, int sequence)
        {
            var candidates = _flow.Candidates;
            for (var i = _candidateIndex; i < candidates.Count && candidates[i].Position <= position + Epsilon; i++)
            {
                if (candidates[i].Sequence == sequence)
                    return true;
            }

            return false;
        }

        /// <summary>Places a parallel flow in the current fragmentainer.</summary>
        private void AdvanceItem(ParallelItem item, double blockSize, ref double shortage)
        {
            _advanced.Add(item);
            item.Appeal = BreakAppeal.Perfect;
            item.OverflowExtent = 0;
            if (item.IsFlowDone)
                return;

            var cursor = (IItemCursor)item.Cursor!;

            if (item.Group is { OwnCloneStart: > 0 } or { OwnCloneEnd: > 0 })
            {
                // The edges that the box of the flow repeats are not repeated once the box has ended
                item.Group.HasEnded = item.IsBoxDone || GetItemEndOffset(item) <= blockSize - item.Group.CloneEndEdges + Epsilon;
            }

            var result = cursor.Advance(blockSize, _index);
            shortage = Math.Min(shortage, result.Shortage);
            BreaksOrphansOfItem |= cursor is FlowCursor { _breaksOrphans: true } or FlowCursor { BreaksOrphansOfItem: true };
            item.IsFlowDone = result.IsFinished;
            // (as in Blink, the orphans and widows of an item do not push its track to the next fragmentainer)
            // (they do in the contents of a box of a block container that are a parallel flow)
            item.Appeal = result.Appeal == BreakAppeal.Forced || (result.Appeal == BreakAppeal.OrphansWidows && !item.IsDefiniteBox) ? BreakAppeal.Perfect : result.Appeal;
            item.AdvancedIndex = _index;
            item.IsMonolithicSlice = result.IsMonolithicSlice;
            item.SlicesContent = result.SlicesContent;
            if (item.IsDefiniteBox && !item.CanGrow && item.Map?.GetCloneRestart(_index) is { } restart)
            {
                // The edges repeated in the middle of the page do not consume the block size of the box
                var contentEnd = restart.End - item.Group!.OwnCloneEnd;
                var position = contentEnd + GetOrigin(_position);
                AddShift(position, restart.ContentStart - contentEnd);
                _map.AddCloneRestart(_index, restart with { Position = position });
            }

            // (the contents of the box are not placed while its parallel flows continue, e.g. the items of a grid item that is a grid
            // container: the box grows with them)
            item.IsContentPlaced = result.IsFinished || (!item.IsMonolithic && result.Position >= item.IntrinsicEnd - Epsilon && !result.HasUnfinishedFlows);
            if (item.IsFloat)
            {
                // As in Blink, the breaks of a float do not count for the content beside it: a float whose first break violates a
                // rule, or whose first content does not fit, is pushed alone to the next fragmentainer (see FloatPusher), except at
                // the start of the fragmentainer
                item.IsPushRequested |= item.Appeal != BreakAppeal.Perfect && item.MaxStart.Index == _index && item.MaxStart.Offset > Epsilon;
                item.Appeal = BreakAppeal.Perfect;
                item.OverflowExtent = result.Appeal == BreakAppeal.LastResort ? cursor.GetPlacedOffset(result.IsFinished ? item.Flow.ContentEnd : item.Flow.GetGapStart(result.Position)) : 0;
                return;
            }

            if (item.Appeal != BreakAppeal.LastResort)
                return;

            if (item.IsDefiniteBox)
            {
                // The box extends over its monolithic contents that overflow the fragmentainer, up to its block size (as in
                // Blink); the flow of the container breaks beside the contents that overflow the box
                item.OverflowExtent = cursor.GetPlacedOffset(result.IsFinished ? item.Flow.ContentEnd : item.Flow.GetGapStart(result.Position));
                _overflowOffset = Math.Max(_overflowOffset, Math.Min(item.OverflowExtent, GetItemEndOffset(item)));
                return;
            }

            if (result.IsFinished)
            {
                // The item overflows the fragmentainer (monolithic content): its track ends after it
                _overflowStart = Math.Min(_overflowStart, item.Start);
                var overflowEnd = item.OverflowsTrack ? Math.Max(item.End, item.Group!.TrackEnds[item.EndTrack]) : Math.Max(item.End, item.Flow.ContentEnd);
                if (item.Group!.CanGrow && item.Group.Container.Box.Display.Inside is DisplayInside.Grid or DisplayInside.GridLanes && item.EndTrack + 1 < item.Group.TrackStarts.Length)
                {
                    // As in Blink, the row of a grid grows with its monolithic item that overflows its grid area (the next rows are
                    // shifted after the item, see PlaceTracks): the break before the next row is after the overflow, not beside it
                    // (WPT css/css-break/grid/grid-item-skipped-fragmentainer.html)
                    overflowEnd = Math.Min(overflowEnd, Math.Max(item.Start, item.Group.TrackStarts[item.EndTrack + 1]));
                }

                _overflowEnd = Math.Max(_overflowEnd, overflowEnd);
                _overflowEndOffset = Math.Max(_overflowEndOffset, cursor.GetPlacedOffset(item.End));

                // (the item ends after the fragmentainer; the other items of its track are broken at the end of the fragmentainer)
                item.OverflowExtent = cursor.GetPlacedOffset(Math.Max(item.End, item.Flow.ContentEnd));
            }
            else
            {
                // The fragmentainer overflows with the unbreakable content of the item: the flow continues after it
                // (after the content: the gap before the next content disappears at the break)
                _overflowOffset = Math.Max(_overflowOffset, cursor.GetPlacedOffset(item.Flow.GetGapStart(result.Position)));
            }
        }

        /// <summary>
        /// Places the block-end edge of the box of a parallel flow when it is in the current fragmentainer: it follows the contents
        /// of the box when its block size is automatic, and is at least where the flow of the container places it.
        /// </summary>
        private bool TryFinishBox(ParallelItem item, double blockSize, ref double shortage)
        {
            if (item.IsBoxDone)
                return true;

            // The block-end edges repeated by the boxes with box-decoration-break: clone need room at the end of the fragmentainer
            // (as in Blink, an item whose block size follows its track ends with the monolithic item of the track that overflows
            // the fragmentainer, except in a grid lanes container; an item with a definite block size is broken at the end of the
            // fragmentainer beside it)
            var endsWithOverflow = item.CanGrow && item.Group!.Container.Box.Display.Inside != DisplayInside.GridLanes;
            var available = Math.Max(Math.Max(blockSize - item.Group!.CloneEndEdges, endsWithOverflow ? _overflowEndOffset : 0), item.OverflowExtent);
            // (the contents of a box that grows with them are placed when their flow is done: the parallel flows they contain may
            // grow after the position of the automatic block size of the box in the strip)
            var placed = item.IsFlowDone || (item.IsContentPlaced && !(item.IsDefiniteBox && item.CanGrow));
            var end = GetItemEndOffset(item);
            if (placed && item.CanGrow && item.AdvancedIndex == _index && _flow.StartsInMonolithicSlice(_index))
            {
                // (the pages slice the monolithic content of the item: the box ends with its flow, which follows the slices,
                // while the position of its end in the strip does not)
                end = Math.Min(end, ((IItemCursor)item.Cursor!).GetPlacedOffset(item.IntrinsicEnd));
            }

            // (the fragments of a box that grows with its contents are not taller together than its maximum block size: the box ends
            // there, its contents overflow it)
            var maxEnd = item.CanGrow && double.IsFinite(item.MaxEnd) ? GetMaxEndOffset(item, blockSize) : double.PositiveInfinity;
            var reachesMax = !placed && maxEnd <= available + Epsilon;
            var isNested = item.Nested is not null && item.CanGrow;
            if ((placed || !item.CanGrow || reachesMax) && (item.IsMonolithic ? item.IsFlowDone : isNested || end <= available + Epsilon || reachesMax))
            {
                if (reachesMax)
                {
                    end = maxEnd;
                }
                else if (placed && item.CanGrow && item.AdvancedIndex == _index)
                {
                    var placedEnd = ((IItemCursor)item.Cursor!).GetPlacedOffset(item.IntrinsicEnd);
                    end = Math.Min((isNested && !item.HasMinimumEnd) || item.IsRowSubgrid ? placedEnd : Math.Max(end, placedEnd), Math.Max(end, maxEnd));
                }
                else if (item.IsRowSubgrid && item.IsFlowDone && item.AdvancedIndex == _index)
                {
                    // (a subgrid ends with its rows, without the gaps that disappeared at its breaks)
                    end = Math.Min(end, ((IItemCursor)item.Cursor!).GetPlacedOffset(item.IntrinsicEnd));
                }

                item.IsBoxDone = true;
                item.EndIndex = _index;
                item.EndOffset = end;
                return true;
            }

            if (!item.CanGrow || placed)
            {
                shortage = Math.Min(shortage, end - available);
            }

            return false;
        }

        /// <summary>
        /// Returns the offset of the block-end edge of a box that grows with its contents at its maximum block size (see
        /// <see cref="ParallelItem.MaxEnd"/>) in the current fragmentainer: its fragments in the previous fragmentainers consumed their
        /// block size (the position of the maximum in the strip does not follow the breaks of the contents that push them).
        /// </summary>
        private double GetMaxEndOffset(ParallelItem item, double blockSize)
        {
            var (start, startOffset) = item.MaxStart;
            if (_index <= start)
            {
                item.MaxIndex = (_index, blockSize);
                return GetOffset(item.MaxEnd + item.PushShift);
            }

            var (index, previousBlockSize) = item.MaxIndex;
            if (index < _index)
            {
                // (the fragmentainers between the last one and this one are consumed as a whole)
                var previous = double.IsNaN(previousBlockSize) ? blockSize : previousBlockSize;
                item.MaxConsumed += Math.Max(0, previous - (index == start ? startOffset : 0)) + ((_index - index - 1) * blockSize);
                item.MaxIndex = (_index, blockSize);
            }

            return item.MaxEnd - item.Start - item.MaxConsumed;
        }

        /// <summary>Returns the offset of a position in the fragmentainer that was just filled (before the break).</summary>
        public double GetPlacedOffset(double position) => _lastPieces.Count == 0 ? GetOffset(position) : position - GetLastOrigin(position);

        private readonly List<(double From, double Origin)> _lastPieces = [];

        private double GetLastOrigin(double position)
        {
            for (var i = _lastPieces.Count - 1; i > 0; i--)
            {
                if (_lastPieces[i].From <= position + Epsilon)
                    return _lastPieces[i].Origin;
            }

            return _lastPieces[0].Origin;
        }

        /// <summary>
        /// Ends the current fragmentainer with a break at a position: the parallel flows that start after the break have not
        /// started, the tracks whose items are placed are closed, and the shifts of the content before the break are recorded.
        /// </summary>
        /// <param name="sequence">The order of the break in the content (<see cref="BreakCandidate.Sequence"/>), or 0.</param>
        /// <param name="isStartShifted">Whether the break is before the content at the start of the fragmentainer (see <see cref="IsStartShifted"/>).</param>
        private void Commit(double position, bool isPushed = false, bool isAfterContent = false, int sequence = 0, bool isStartShifted = false)
        {
            _lastPieces.Clear();
            _lastPieces.AddRange(_pieces);
            for (var i = 1; i < _pieces.Count; i++)
            {
                if (_pieces[i].From <= position + Epsilon)
                {
                    // (the content that ends where the cloned boxes start another fragment is before it, as at a break)
                    _map.Add(_pieces[i].From, _index, _pieces[i].Origin, isBreak: _map.GetCloneRestart(_index) is { } restart && Math.Abs(restart.Position - _pieces[i].From) <= Epsilon);
                }
            }

            _nextOpen.Clear();
            foreach (var item in _open)
            {
                if (!item.IsFlowDone || !item.IsBoxDone)
                {
                    _nextOpen.Add(item);
                }
            }

            foreach (var item in _started)
            {
                // (an item starts with its track at the earliest)
                var itemStart = Math.Max(item.Start, item.Group!.TrackStarts[item.StartTrack]);
                if (isPushed || (itemStart >= position - (isAfterContent ? -Epsilon : Epsilon) && (itemStart > _position + Epsilon || (isStartShifted && item.MaxStart.Offset > _startOffset + Epsilon)) && !IsBeforeBreakAt(item.Group, itemStart, position, sequence)))
                {
                    // The item is after the break: it starts in the next fragmentainer (the monolithic content that it sliced in
                    // the current one is not sliced there)
                    item.Flow.RemoveMonolithicSlices();
                    item.Generation = 0;
                    item.Map = null;
                    item.Cursor = null;
                }
                else if (!item.IsFlowDone || !item.IsBoxDone)
                {
                    _nextOpen.Add(item);
                }
            }

            (_open, _nextOpen) = (_nextOpen, _open);
            var groups = _flow.Groups;
            if (groups is null || isPushed)
                return;

            for (var i = _groupIndex; i < groups.Count; i++)
            {
                var group = groups[i];
                if (group.Generation != _generation)
                    break;

                var track = group.ClosedTracks;
                for (; track < group.TrackStarts.Length; track++)
                {
                    if (!IsClosed(group, track, position, sequence))
                        break;
                }

                group.ClosedTracks = track;
                if (track == group.TrackStarts.Length && i == _groupIndex)
                {
                    _groupIndex++;
                }
            }
        }

        private bool IsClosed(ParallelGroup group, int track, double position, int sequence)
        {
            if (group.TrackStarts[track] >= position - Epsilon && group.TrackStarts[track] > _position + Epsilon && !IsBeforeBreakAt(group, group.TrackStarts[track], position, sequence))
                return false;

            foreach (var item in group.StartingItems[track])
            {
                if (item.Generation != _generation)
                    return false;
            }

            foreach (var item in group.EndingItems[track])
            {
                if (item.CountsForTrack && (item.Generation != _generation || !item.IsBoxDone))
                    return false;
            }

            // (a row whose cells all span the next rows is not closed by a break before its end: it continues in the next
            // fragmentainer, which may break it again before the footer of the table repeated there)
            if (group.TrackEnds[track] > position + Epsilon && group.EndingItems[track].Count > 0 && !group.EndingItems[track].Exists(static item => item.CountsForTrack))
                return false;

            return group.StartingItems[track].Count > 0 || group.EndingItems[track].Count > 0 || group.TrackEnds[track] <= position + Epsilon;
        }

        /// <summary>
        /// Returns whether the content of a group that starts at the position of a break is before the break in the content: the break
        /// follows the group (e.g. a break after its container, whose items, or the items of its last track, have no block size), not
        /// a break between its tracks nor before its container. Its items stay in the fragmentainer, with its container, which is
        /// before the break too (see <see cref="FlowMap.MapEmpty"/>).
        /// </summary>
        private static bool IsBeforeBreakAt(ParallelGroup group, double start, double position, int sequence)
            => sequence > group.Sequence && Math.Abs(start - position) <= Epsilon;

        private static BreakAppeal Worst(BreakAppeal a, BreakAppeal b) => a > b ? a : b;
    }

    /// <summary>
    /// Returns the block size of balanced columns (https://drafts.csswg.org/css-multicol-1/#cf): the smallest block size for which
    /// the content of the portion of the strip fits in <paramref name="columnCount"/> columns, as in the browsers: the initial
    /// block size distributes the content between the forced breaks into the columns (and is at least the tallest unbreakable
    /// content), then the columns are stretched by the minimal space shortage until the content fits without violating a rule,
    /// or the maximum block size is reached.
    /// </summary>
    /// <param name="flow">The strip.</param>
    /// <param name="start">The start of the portion of the strip.</param>
    /// <param name="end">The end of the portion.</param>
    /// <param name="columnCount">The number of columns.</param>
    /// <param name="maxBlockSize">The maximum block size of the columns (the available block size), or +∞.</param>
    /// <param name="breaks">A buffer for the breaks.</param>
    /// <param name="extentEnd">The end of the content of the portion and of its parallel flows.</param>
    /// <param name="includesEnd">Whether the portion is the last one of the strip.</param>
    /// <param name="outOfFlow">The fragmentainers before the portion, when the columns are the last ones of the strip: they are stretched until the absolutely positioned boxes fit in them (see <see cref="PlaceOutOfFlow"/>).</param>
    /// <param name="startOffset">The space at the start of the first column when the portion continues after a break (see <see cref="FragmentainerBreak.DisplayOffset"/>), e.g. a repeated table header.</param>
    public static double Balance(FragmentationFlow flow, double start, double end, int columnCount, double maxBlockSize, List<FragmentainerBreak> breaks, double extentEnd = double.NaN, bool includesEnd = false, OutOfFlowFragmentainers? outOfFlow = null, double startOffset = 0)
    {
        BalanceProgress? progress = null;
        return Balance(flow, start, end, columnCount, maxBlockSize, breaks, extentEnd, includesEnd, outOfFlow, startOffset, ref progress);
    }

    /// <summary>Returns the block size of balanced columns (see <see cref="Balance(FragmentationFlow, double, double, int, double, List{FragmentainerBreak}, double, bool, OutOfFlowFragmentainers?, double)"/>).</summary>
    /// <param name="progress">The progress of the previous call for the same columns with another maximum block size (see <see cref="BalanceProgress"/>), which this call continues.</param>
    private static double Balance(FragmentationFlow flow, double start, double end, int columnCount, double maxBlockSize, List<FragmentainerBreak> breaks, double extentEnd, bool includesEnd, OutOfFlowFragmentainers? outOfFlow, double startOffset, ref BalanceProgress? progress)
    {
        if (progress is { } previous && (previous.IsFinished || previous.BlockSize >= maxBlockSize))
            return Math.Min(previous.BlockSize, maxBlockSize);

        if (flow.Floats is null)
            return BalanceCore(flow, start, end, columnCount, maxBlockSize, breaks, extentEnd, includesEnd, outOfFlow, startOffset, ref progress);

        // The floats that do not fit in a column are pushed to the next one: the columns are balanced as if the flow could
        // break before them (the content is laid out again once the floats are pushed, see FloatPush)
        flow.BreaksBeforeFloats = true;
        try
        {
            return BalanceCore(flow, start, end, columnCount, maxBlockSize, breaks, extentEnd, includesEnd, outOfFlow, startOffset, ref progress);
        }
        finally
        {
            flow.BreaksBeforeFloats = false;
        }
    }

    private static double BalanceCore(FragmentationFlow flow, double start, double end, int columnCount, double maxBlockSize, List<FragmentainerBreak> breaks, double extentEnd, bool includesEnd, OutOfFlowFragmentainers? outOfFlow, double startOffset, ref BalanceProgress? progress)
    {
        // (as in Blink, the absolutely positioned boxes are content of the columns for their balancing)
        extentEnd = double.IsNaN(extentEnd) ? end : Math.Max(end, extentEnd);
        extentEnd = flow.GetOutOfFlowExtent(start, end, includesEnd, extentEnd);
        if (flow.OutOfFlowItems is null)
        {
            outOfFlow = null;
        }

        if (extentEnd + flow.BalanceContinuedExtent - start <= Epsilon && outOfFlow is null)
            return 0;

        // The content runs between the forced breaks, and the implicit breaks distributed to the tallest runs
        // (each break in a table that repeats its header and its footer adds their block size to the content)
        var repeatedSize = flow.GetRepeatedSize(start, end);
        var runs = new List<(double Length, int Breaks)>();
        var runStart = start;
        var includesStart = flow.BalanceStartBreaks == BalanceStartBreaks.NotTaken || (flow.BalanceStartBreaks == BalanceStartBreaks.TakenAgain && flow.BalanceContinuedExtent > Epsilon);
        foreach (var candidate in flow.GetForcedBreaks(start, end, includesStart))
        {
            runs.Add((Math.Max(0, candidate.ContentEnd - runStart), 0));
            runStart = candidate.Position;
        }

        runs.Add((Math.Max(0, extentEnd - runStart), 0));

        // (the parallel flows that continue from the previous fragmentainers started before the first forced break)
        runs[0] = (runs[0].Length + startOffset + flow.BalanceContinuedExtent, 0);
        var forcedBreakCount = runs.Count - 1;
        for (var found = runs.Count; found < columnCount; found++)
        {
            var tallest = 0;
            for (var i = 1; i < runs.Count; i++)
            {
                if (GetRunBlockSize(runs[i]) > GetRunBlockSize(runs[tallest]))
                {
                    tallest = i;
                }
            }

            runs[tallest] = (runs[tallest].Length, runs[tallest].Breaks + 1);
        }

        var blockSize = 0d;
        foreach (var run in runs)
        {
            blockSize = Math.Max(blockSize, GetRunBlockSize(run));
        }

        blockSize = Math.Max(blockSize, flow.GetOutOfFlowTallestUnbreakable(start, end, includesEnd));
        blockSize = CeilToLayoutUnit(Math.Max(blockSize, flow.GetTallestUnbreakable(start, end)));
        var firstIteration = 0;
        if (progress is { } previous)
        {
            (blockSize, firstIteration, _) = previous;
        }

        for (var iteration = firstIteration; iteration < 64; iteration++)
        {
            // (no trial is needed for the maximum block size: the columns are not taller)
            if (blockSize >= maxBlockSize)
            {
                progress = new BalanceProgress(blockSize, iteration, IsFinished: false);
                return maxBlockSize;
            }

            bool violating;
            double shortage;
            var count = 0;
            if (outOfFlow is null)
            {
                // (only the breaks of the columns matter: whether the content fits in them and the shortage that changes one of
                // them; the content that does not fit is in a single fragmentainer after them, so that a trial does not grow
                // with it, e.g. columns of 1px for a tall content)
                violating = FindBreaks(flow, start, end, new FragmentainerSizes([blockSize], int.MaxValue), breaks, out shortage, out _, maxBreaks: columnCount, startOffset: startOffset);
            }
            else
            {
                // The absolutely positioned boxes need new columns after the last ones, or overflow them: a block size that is
                // too small by the block size of what is in the new columns, shared between the columns, at least
                var baseIndex = outOfFlow.BlockSizes.Count;
                var map = outOfFlow.Map.Clone();
                violating = FindBreaks(flow, start, end, new FragmentainerSizes([blockSize], int.MaxValue), breaks, out shortage, out _, map, baseIndex, startOffset: startOffset);
                var placed = PlaceOutOfFlow(flow, map, outOfFlow.BlockSizes, blockSize, outOfFlow.PortionStarts, baseIndex + columnCount);
                violating |= placed.IsViolating;
                count = placed.Count - baseIndex;
                shortage = Math.Min(shortage, placed.Shortage);
                if (placed.Overflow > Epsilon)
                {
                    var needed = placed.Overflow / columnCount;
                    shortage = double.IsPositiveInfinity(shortage) ? needed : Math.Max(shortage, needed);
                }
            }

            count = Math.Max(count, breaks.Count + 1);
            if (!violating && count <= columnCount)
                break;

            // No stretching avoids the overflow when the forced breaks already create the columns
            if (columnCount <= forcedBreakCount + 1 || double.IsPositiveInfinity(shortage))
                break;

            var stretched = CeilToLayoutUnit(blockSize + shortage);
            if (stretched <= blockSize)
                break;

            blockSize = stretched;
        }

        progress = new BalanceProgress(blockSize, 64, IsFinished: true);
        return Math.Min(blockSize, maxBlockSize);

        double GetRunBlockSize((double Length, int Breaks) run) => CeilToLayoutUnit((run.Length + (run.Breaks * repeatedSize)) / (run.Breaks + 1));
    }

    /// <summary>Rounds a block size up to the precision of the layout units of the browsers (1/64 px), so that the balanced columns are not shorter than their contents.</summary>
    private static double CeilToLayoutUnit(double value) => Math.Ceiling(value * 64 - 1e-6) / 64;

    /// <summary>
    /// Returns the position where the cursor of a parallel flow starts: the start of its first content when the contents before the
    /// start of the box (pulled before it by a negative margin) have a forced break, else the start of the box. As in Blink, the
    /// forced break is taken: the contents after it start the next fragmentainer, the ones before it stay before the start of the
    /// box (the origin of the fragmentainer does not change).
    /// </summary>
    /// <param name="breaksAtStart">
    /// Whether a forced break between two siblings at the start of the box is taken too: the box starts after the start of the
    /// fragmentainer, after the empty boxes whose margins collapse with its start (e.g. an empty paragraph at the start of a body
    /// as tall as the page area of the first page). As in Chromium, the boxes before the break are content of the fragmentainer.
    /// </param>
    private static double GetForcedBreakBefore(FragmentationFlow flow, double start, bool breaksAtStart = false)
    {
        if (!HasForcedBreakBefore(flow, start, breaksAtStart, depth: 0))
            return start;

        var contentStart = start;
        foreach (ref readonly var candidate in flow.Candidates)
        {
            if (candidate.Position >= start - Epsilon)
                break;

            contentStart = Math.Min(contentStart, candidate.Position);
        }

        if (flow.Groups is { } groups)
        {
            foreach (var group in groups)
            {
                contentStart = Math.Min(contentStart, group.Start);
            }
        }

        return contentStart - (4 * Epsilon);

        // (also in the parallel flows of the contents before the start: the items of a flex container)
        static bool HasForcedBreakBefore(FragmentationFlow flow, double start, bool breaksAtStart, int depth)
        {
            foreach (ref readonly var candidate in flow.Candidates)
            {
                if (candidate.Position > start + Epsilon)
                    break;

                if (candidate.Appeal == BreakAppeal.Forced && (candidate.Position < start - Epsilon || (breaksAtStart && candidate.IsBetweenSiblings)))
                    return true;
            }

            if (flow.Groups is { } groups && depth < 8)
            {
                foreach (var group in groups)
                {
                    if (group.Start >= start - Epsilon)
                        continue;

                    foreach (var item in group.Items)
                    {
                        if (HasForcedBreakBefore(item.Flow, start, breaksAtStart, depth + 1))
                            return true;
                    }
                }
            }

            return false;
        }
    }

    private static bool IsValid(FragmentationFlow flow, double position, double current)
        => flow.ClampToValidPosition(position, current) is var clamped && !double.IsNaN(clamped) && Math.Abs(clamped - position) < Epsilon;

    /// <summary>Returns the first possible break after a position (any appeal), or null.</summary>
    private static BreakCandidate? FindFirstValid(FragmentationFlow flow, int index, double current, double end, double excludedStart = double.PositiveInfinity, double excludedEnd = double.NegativeInfinity, double blockSize = double.PositiveInfinity)
    {
        BreakCandidate? result = null;
        var candidates = flow.Candidates;
        for (var i = index; i < candidates.Count; i++)
        {
            ref readonly var candidate = ref candidates[i];
            if (candidate.Position >= end - Epsilon)
                break;

            // (as in Blink, the block-end edges of a box are placed with its last content when it overflows the fragmentainer)
            if ((candidate.IsBeforeFloat && !flow.BreaksBeforeFloats) || candidate.IsBeforeEndEdges || candidate.IsPastEndOnly || (candidate.IsAfterRepeatedHeader && candidate.ResolveRepeated().IsAfterRepeatedHeader))
                continue;

            if (candidate.Position > current + Epsilon && !(candidate.OnlyEdgesFrom <= current + Epsilon) && !(flow.SlicesMonolithicContent && candidate.EdgesOnlyFrom <= current + Epsilon) && IsValid(flow, candidate.Position, current) && !(candidate.Position > excludedStart + Epsilon && candidate.Position < excludedEnd - Epsilon))
            {
                result = candidate;
                break;
            }
        }

        var ranges = flow.Ranges;
        for (var rangeIndex = flow.GetFirstRangeEndingAfter(current); rangeIndex < ranges.Count; rangeIndex++)
        {
            ref readonly var range = ref ranges[rangeIndex];

            // (the ranges are sorted by start: the next ones start after the end, or after the break that was found)
            if (range.Position >= end - Epsilon || (result is { } best && best.Position <= range.Position))
                break;

            if (range.RangeEnd <= current + Epsilon || (range.FollowingMonolithicBlockSize > blockSize + Epsilon && !flow.SlicesMonolithicContent))
                continue;

            // The start of the range when it is a possible break, else its end (the empty block size of the box overflows the
            // fragmentainer with the content before it)
            var position = range.IncludesRangeStart && range.Position > current + Epsilon ? range.Position : range.RangeEnd;
            if (result is { } found && found.Position <= position)
                continue;

            if (position > excludedStart + Epsilon && position < excludedEnd - Epsilon)
                continue;

            if (IsValid(flow, position, current))
            {
                result = range with { Position = position, ContentEnd = position };
            }
        }

        return result;
    }

    /// <summary>Returns the index of the first candidate after a position.</summary>
    /// <summary>
    /// Returns the space at the start of a fragmentainer that starts at a position of the flow (see
    /// <see cref="FragmentainerBreak.DisplayOffset"/>): the edges repeated at the possible break there (the repeated table
    /// headers that are not disabled, the edges of the boxes with <c>box-decoration-break: clone</c>), or 0.
    /// </summary>
    public static double GetDisplayOffsetAt(FragmentationFlow flow, double position)
    {
        var candidates = flow.Candidates;
        var result = 0d;
        for (var i = FindFirstAfter(candidates, position - (2 * Epsilon)); i < candidates.Count && candidates[i].Position <= position + Epsilon; i++)
        {
            result = Math.Max(result, candidates[i].ResolveRepeated().CloneStartEdges);
        }

        return result;
    }

    internal static int FindFirstAfter(BlockList<BreakCandidate> candidates, double position)
    {
        var low = 0;
        var high = candidates.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (candidates[middle].Position <= position + Epsilon)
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
