namespace Meziantou.Framework.Barcodes.Internal.Linear;

/// <summary>
/// Finds the linear barcodes of scan lines: each line is read in both directions, a symbol must have its quiet zones, the
/// same symbol on several lines is one result, and the rows of the stacked GS1 DataBar symbols are put together.
/// </summary>
internal static class LinearDecoder
{
    // The quiet zone before and after a symbol, in modules (narrow elements for Code 39, Codabar and ITF). The symbologies
    // require 10 modules or more (GS1 DataBar none: its guards delimit it); less is accepted to read symbols drawn with a
    // smaller quiet zone, but the symbologies without check character need more, so that they are not read inside other
    // symbols.
    private static double GetQuietZoneModules(BarcodeType type) => type switch
    {
        BarcodeType.Code39 or BarcodeType.Codabar or BarcodeType.Itf => 7,
        BarcodeType.Gs1DataBar or BarcodeType.Gs1DataBarLimited => 0,
        _ => 4,
    };

    private const int MaximumCompensatedLines = 16;

    [ThreadStatic]
    private static LineBuffers? s_lineBuffers;

    public static List<BarcodeDecodeResult> Decode(IReadOnlyList<int[]> scanLines)
    {
        var results = new List<BarcodeDecodeResult>();

        // The lines are read one at a time: their buffers are reused from one line to the next, and by the next call on the
        // thread, with the lists of the rows of the stacked symbols. A nested call, which takes them while they are in use,
        // has its own.
        var buffers = s_lineBuffers ?? new LineBuffers();
        s_lineBuffers = null;
        var (forward, backward, compensated, narrowest) = (buffers.Forward, buffers.Backward, buffers.Compensated, buffers.Narrowest);
        var (halves, expandedRows, readings) = (buffers.Halves, buffers.ExpandedRows, buffers.Readings);

        // The lines across the bars of a barcode are often the same as the previous one: what a line reads depends on its runs
        // only, the readings of the previous line are added again for it
        var previousRuns = default(int[]);
        var (previousHalves, previousHalvesEnd, previousRows, previousRowsEnd) = (0, 0, 0, 0);
        for (var lineIndex = 0; lineIndex < scanLines.Count; lineIndex++)
        {
            var runs = scanLines[lineIndex];
            var (halvesStart, rowsStart) = (halves.Count, expandedRows.Count);
            if (previousRuns is not null && runs.AsSpan().SequenceEqual(previousRuns))
            {
                foreach (var reading in readings)
                {
                    AddResult(results, reading.Type, reading.Text, lineIndex, lineIndex, reading.Start, reading.End);
                }

                for (var i = previousHalves; i < previousHalvesEnd; i++)
                {
                    halves.Add(halves[i] with { Line = lineIndex });
                }

                for (var i = previousRows; i < previousRowsEnd; i++)
                {
                    expandedRows.Add(expandedRows[i] with { Line = lineIndex });
                }
            }
            else
            {
                previousRuns = runs;
                readings.Clear();
                forward.Set(runs);
                if (forward.Count >= 2)
                {
                    backward.SetReversed(forward);
                    var totalWidth = (long)Math.Round(forward.TotalWidth, MidpointRounding.AwayFromZero);
                    ScanLineSymbols(forward, isReversed: false, lineIndex, totalWidth, compensated, narrowest, results, readings, halves, expandedRows);
                    ScanLineSymbols(backward, isReversed: true, lineIndex, totalWidth, compensated, narrowest, results, readings, halves, expandedRows);
                }
            }

            (previousHalves, previousHalvesEnd, previousRows, previousRowsEnd) = (halvesStart, halves.Count, rowsStart, expandedRows.Count);
        }

        readings.Clear();

        var resultCount = results.Count;
        AssembleStackedOmnidirectional(halves, results, scanLines.Count);
        var stacked = results[resultCount..];
        results.RemoveAll(result => IsWithoutCheckCharacter(result.Type) && stacked.Exists(symbol => symbol.FirstScanLine <= result.FirstScanLine && result.LastScanLine <= symbol.LastScanLine && symbol.Start <= result.Start && result.End <= symbol.End));
        AssembleExpanded(expandedRows, results);

        // The lists keep their capacity, not their rows
        halves.Clear();
        expandedRows.Clear();
        s_lineBuffers = buffers;

        // Barcodes do not overlap: a symbol read inside the bars of a symbol with a check character, on the same lines, is a
        // part of it that reads as another symbol (a GS1 DataBar in the characters of a Code 128 symbol read backward)
        var containers = results.Where(result => !IsWithoutCheckCharacter(result.Type)).ToList();
        results.RemoveAll(result => containers.Exists(container => IsInside(result, container)));
        return results;
    }

    // The range of the result is in the range of the container, and is smaller, on lines that the container covers too
    private static bool IsInside(BarcodeDecodeResult result, BarcodeDecodeResult container)
    {
        return container.Start <= result.Start && result.End <= container.End && (result.Start, result.End) != (container.Start, container.End)
            && result.FirstScanLine <= container.LastScanLine && container.FirstScanLine <= result.LastScanLine;
    }

    private static bool IsWithoutCheckCharacter(BarcodeType type) => type is BarcodeType.Codabar or BarcodeType.Code39 or BarcodeType.Itf;

    private static void ScanLineSymbols(ScanLine line, bool isReversed, int lineIndex, long totalWidth, CompensatedLines compensatedLines, NarrowestRuns narrowest, List<BarcodeDecodeResult> results, List<(BarcodeType Type, string Text, long Start, long End)> readings, List<(DataBarDecoder.Half Half, int Line, long Start, long End)> halves, List<(DataBarExpandedDecoder.Row Row, int Line, long Start, long End)> expandedRows)
    {
        (long Start, long End) GetRange(int start, int end)
        {
            var from = (long)Math.Round(line.GetPosition(start), MidpointRounding.AwayFromZero);
            var to = (long)Math.Round(line.GetPosition(end), MidpointRounding.AwayFromZero);
            return isReversed ? (totalWidth - to, totalWidth - from) : (from, to);
        }

        bool HasQuietZones(int start, int end, double moduleWidth, double modules)
        {
            var minimum = moduleWidth * modules;
            return line.Runs[start - 1] >= minimum && (end >= line.Count || line.Runs[end] >= minimum);
        }

        // The lines with the growth of the bars removed, by growth: the growth is estimated at each start, and is the same
        // along a symbol
        compensatedLines.Clear();
        narrowest.Set(line);
        ScanLine? GetCompensated(int start)
        {
            var growth = EstimateGrowth(narrowest, start);
            if (growth is not { } value)
                return null;

            return compensatedLines.Get(line, value);
        }

        LinearMatch? WithQuietZones(LinearMatch? match) => match is not null && HasQuietZones(match.Start, match.End, match.ModuleWidth, GetQuietZoneModules(match.Type)) ? match : null;

        // The symbologies with the strongest check characters first: a weaker one can match the bars of another symbol. The
        // decoders are called directly, the calls for each start of each line are many.
        LinearMatch? Decode(ScanLine candidate, int start)
        {
            if (WithQuietZones(LinearSymbolDecoders.TryDecodeCode128(candidate, start)) is { } code128)
                return code128;

            if (WithQuietZones(LinearSymbolDecoders.TryDecodeCode93(candidate, start)) is { } code93)
                return code93;

            if (WithQuietZones(DataBarDecoder.TryDecodeOmnidirectional(candidate, start)) is { } dataBar)
                return dataBar;

            if (WithQuietZones(DataBarDecoder.TryDecodeLimited(candidate, start)) is { } dataBarLimited)
                return dataBarLimited;

            if (WithQuietZones(EanUpcDecoder.TryDecode(candidate, start)) is { } eanUpc)
                return eanUpc;

            if (WithQuietZones(LinearSymbolDecoders.TryDecodeCode39(candidate, start)) is { } code39)
                return code39;

            if (WithQuietZones(LinearSymbolDecoders.TryDecodeCodabar(candidate, start)) is { } codabar)
                return codabar;

            // ITF last. Its symbol starts at the start, and its module is the narrow width of the start pattern: the quiet zone
            // before it is tested before the digits are read, most starts have none.
            var itfQuietZone = GetQuietZoneModules(BarcodeType.Itf);
            if (start + 4 <= candidate.Count && line.Runs[start - 1] >= LinearSymbolDecoders.GetItfNarrowWidth(candidate, start) * itfQuietZone
                && LinearSymbolDecoders.TryDecodeItf(candidate, start) is { } itf && HasQuietZones(itf.Start, itf.End, itf.ModuleWidth, itfQuietZone))
            {
                return itf;
            }

            return null;
        }

        for (var start = 1; start < line.Count; start += 2)
        {
            var compensated = default(ScanLine);
            var match = Decode(line, start);
            if (match is null)
            {
                compensated = GetCompensated(start);
                if (compensated is not null)
                {
                    match = Decode(compensated, start);
                }
            }

            // A symbology without check character can read the bars of a row of a GS1 DataBar Expanded Stacked symbol (a row of
            // Codabar): the row, whose finder patterns are checked, is read instead
            if (match is not null && IsWithoutCheckCharacter(match.Type) && DataBarExpandedDecoder.TryReadRow(compensated ?? line, start) is not null)
            {
                match = null;
            }

            if (match is not null)
            {
                var (from, to) = GetRange(match.Start, match.End);
                AddResult(results, match.Type, match.Text, lineIndex, lineIndex, from, to);
                readings.Add((match.Type, match.Text, from, to));

                // It can also read the bars of a row of a GS1 DataBar Stacked symbol (a Codabar in the top row): the half is a
                // candidate too, and the stacked symbol, whose checksum matches, replaces the symbols read inside it
                if (IsWithoutCheckCharacter(match.Type) && DataBarDecoder.TryReadHalf(compensated ?? line, start) is { } weakHalf)
                {
                    var (halfFrom, halfTo) = GetRange(weakHalf.Start, weakHalf.End);
                    halves.Add((weakHalf, lineIndex, halfFrom, halfTo));
                }

                // The check character of GS1 DataBar Limited is weak (modulo 89): a symbol can be read in the bars of a row of a
                // GS1 DataBar Expanded Stacked symbol, whose finder patterns are checked. The row is a candidate too, and the
                // stacked symbol, whose checksum matches, replaces the symbol read inside it.
                if (match.Type == BarcodeType.Gs1DataBarLimited && DataBarExpandedDecoder.TryReadRow(compensated ?? line, start, isReversed) is { } expandedRow)
                {
                    var (rowFrom, rowTo) = GetRange(expandedRow.Start, expandedRow.End);
                    expandedRows.Add((expandedRow, lineIndex, rowFrom, rowTo));
                }

                // Continue after the symbol: the next dark run
                start = match.End - (ScanLine.IsDark(match.End) ? 2 : 1);
                continue;
            }

            // A row whose bars grew can read as valid characters with other values: both readings are candidates, and the
            // checksum of the whole symbol chooses
            foreach (var candidate in (ReadOnlySpan<ScanLine?>)[line, compensated])
            {
                if (candidate is null)
                    continue;

                if (DataBarDecoder.TryReadHalf(candidate, start) is { } half)
                {
                    var (from, to) = GetRange(half.Start, half.End);
                    halves.Add((half, lineIndex, from, to));
                }

                if (DataBarExpandedDecoder.TryReadRow(candidate, start, isReversed) is { } row)
                {
                    var (from, to) = GetRange(row.Start, row.End);
                    expandedRows.Add((row, lineIndex, from, to));
                }
            }
        }
    }

    /// <summary>
    /// The narrowest bar and the narrowest space of the 24 runs from each start of a line (fewer at its end), computed once
    /// for the line: the minimums of windows of 12 runs of each color (van Herk and Gil-Werman, the minimums from the
    /// start and to the end of blocks of 12 runs). They are the minimums of the runs, whatever the order of the comparisons.
    /// </summary>
    // The lines that the decoder reads, whose buffers grow to the longest line, and the rows of the stacked symbols they read
    private sealed class LineBuffers
    {
        public ScanLine Forward { get; } = new();

        public ScanLine Backward { get; } = new();

        public CompensatedLines Compensated { get; } = new();

        public NarrowestRuns Narrowest { get; } = new();

        public List<(DataBarDecoder.Half Half, int Line, long Start, long End)> Halves { get; } = [];

        public List<(DataBarExpandedDecoder.Row Row, int Line, long Start, long End)> ExpandedRows { get; } = [];

        public List<(BarcodeType Type, string Text, long Start, long End)> Readings { get; } = [];
    }

    private sealed class NarrowestRuns
    {
        private const int Window = 12;

        private readonly SlidingMinimum _bars = new();
        private readonly SlidingMinimum _spaces = new();

        public void Set(ScanLine line)
        {
            _bars.Set(line.Runs, first: 1);
            _spaces.Set(line.Runs, first: 0);
        }

        /// <summary>Gets the narrowest bar and space of the runs from <paramref name="start"/> to <c>start + 24</c> excluded, <see cref="double.MaxValue"/> when there is none.</summary>
        public (double Bar, double Space) Get(int start) => (_bars.Get(start / 2), _spaces.Get((start + 1) / 2));

        // The minimums of windows of Window values: the runs of a color, every other run from the first one
        private sealed class SlidingMinimum
        {
            private double[] _fromBlockStart = [];
            private double[] _toBlockEnd = [];
            private int _count;

            public void Set(ReadOnlySpan<double> runs, int first)
            {
                _count = Math.Max(0, (runs.Length - first + 1) / 2);
                if (_fromBlockStart.Length < _count)
                {
                    var length = Math.Max(_count, _fromBlockStart.Length * 2);
                    _fromBlockStart = new double[length];
                    _toBlockEnd = new double[length];
                }

                for (var i = 0; i < _count; i++)
                {
                    var value = runs[first + (2 * i)];
                    _fromBlockStart[i] = i % Window is 0 ? value : Math.Min(_fromBlockStart[i - 1], value);
                }

                for (var i = _count - 1; i >= 0; i--)
                {
                    var value = runs[first + (2 * i)];
                    _toBlockEnd[i] = i % Window == Window - 1 || i == _count - 1 ? value : Math.Min(_toBlockEnd[i + 1], value);
                }
            }

            // The minimum of the values from index to index + Window - 1, the last one at most
            public double Get(int index)
            {
                if (index >= _count)
                    return double.MaxValue;

                // In one block, the window goes to the end of the block; across two blocks, it is the end of the first one and
                // the start of the second one
                var last = Math.Min(index + Window - 1, _count - 1);
                return index / Window == last / Window ? _toBlockEnd[index] : Math.Min(_toBlockEnd[index], _fromBlockStart[last]);
            }
        }
    }

    /// <summary>
    /// The lines with the growth of the bars removed, by growth, for the line being read: their buffers are reused by the
    /// next lines.
    /// </summary>
    private sealed class CompensatedLines
    {
        private readonly double[] _growths = new double[MaximumCompensatedLines];
        private readonly ScanLine?[] _lines = new ScanLine?[MaximumCompensatedLines];
        private int _count;

        public void Clear() => _count = 0;

        public ScanLine Get(ScanLine line, double growth)
        {
            var nearest = -1;
            for (var i = 0; i < _count; i++)
            {
                if (_growths[i] == growth)
                    return _lines[i]!;

                if (nearest < 0 || Math.Abs(_growths[i] - growth) < Math.Abs(_growths[nearest] - growth))
                {
                    nearest = i;
                }
            }

            // A line with fine widths (sub-pixel edges) has many estimates: beyond a few lines, the nearest one is close enough
            if (_count >= MaximumCompensatedLines)
                return _lines[nearest]!;

            var compensated = _lines[_count] ??= new ScanLine();
            compensated.SetCompensated(line, growth);
            _growths[_count] = growth;
            _count++;
            return compensated;
        }
    }

    // The bars of a printed symbol spread, and a threshold that is not in the middle of the gray levels moves all the edges
    // the same way: the narrowest bar and the narrowest space of the start of a symbol are as wide, the difference is four
    // times the growth of each edge. Returns the growth, rounded to a quarter of a unit, or null when there is none to remove.
    private static double? EstimateGrowth(NarrowestRuns narrowest, int start)
    {
        var (narrowestBar, narrowestSpace) = narrowest.Get(start);

        if (narrowestBar == double.MaxValue || narrowestSpace == double.MaxValue || Math.Abs(narrowestBar - narrowestSpace) < (narrowestBar + narrowestSpace) / 8)
            return null;

        return Math.Round((narrowestBar - narrowestSpace) / 4 * 4, MidpointRounding.AwayFromZero) / 4;
    }

    // The same symbol on several lines, or read in both directions, is one result: it has the same text where it overlaps
    private static void AddResult(List<BarcodeDecodeResult> results, BarcodeType type, string text, int firstLine, int lastLine, long start, long end)
    {
        for (var i = 0; i < results.Count; i++)
        {
            var result = results[i];
            if (result.Type == type && result.Text == text && result.Start < end && start < result.End && firstLine <= result.LastScanLine + 1 && result.FirstScanLine <= lastLine + 1)
            {
                results[i] = new BarcodeDecodeResult(type, text, Math.Min(result.FirstScanLine, firstLine), Math.Max(result.LastScanLine, lastLine), Math.Min(result.Start, start), Math.Max(result.End, end));
                return;
            }
        }

        results.Add(new BarcodeDecodeResult(type, text, firstLine, lastLine, start, end));
    }

    // The scan lines that read the same row of a label are next to each other, but for a few lines that cannot read it
    private const int MaximumLineGap = 3;

    // The detections of the same row data that are near each other: one per row of each label, so that a label printed
    // twice gives two labels
    private static List<List<T>> GroupNearby<T, TKey>(List<T> items, Func<T, TKey> getKey, Func<T, int> getLine, Func<T, long> getStart, Func<T, long> getEnd)
        where TKey : notnull
    {
        // The groups of each key, in the order the keys first appear
        var groupsByKey = new Dictionary<TKey, List<(List<T> Items, int LastLine, long Start, long End)>>();
        var keyGroupsInOrder = new List<List<(List<T> Items, int LastLine, long Start, long End)>>();
        var itemKeyGroups = new List<(List<T> Items, int LastLine, long Start, long End)>[items.Count];
        var isSortedByLine = true;
        for (var i = 0; i < items.Count; i++)
        {
            var key = getKey(items[i]);
            if (!groupsByKey.TryGetValue(key, out var keyGroups))
            {
                keyGroups = [];
                groupsByKey.Add(key, keyGroups);
                keyGroupsInOrder.Add(keyGroups);
            }

            itemKeyGroups[i] = keyGroups;
            isSortedByLine &= i is 0 || getLine(items[i - 1]) <= getLine(items[i]);
        }

        // The items of a key by line: the lines read the items in order, a stable sort is the fallback
        var order = isSortedByLine ? Enumerable.Range(0, items.Count) : Enumerable.Range(0, items.Count).OrderBy(index => getLine(items[index]));
        foreach (var itemIndex in order)
        {
            var item = items[itemIndex];
            var keyGroups = itemKeyGroups[itemIndex];
            var line = getLine(item);
            var start = getStart(item);
            var end = getEnd(item);
            var index = -1;
            for (var i = 0; i < keyGroups.Count; i++)
            {
                var candidate = keyGroups[i];
                if (line - candidate.LastLine <= MaximumLineGap && start < candidate.End && candidate.Start < end)
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                keyGroups.Add(([item], line, start, end));
            }
            else
            {
                var group = keyGroups[index];
                group.Items.Add(item);
                keyGroups[index] = (group.Items, Math.Max(group.LastLine, line), Math.Min(group.Start, start), Math.Max(group.End, end));
            }
        }

        var groups = new List<List<T>>();
        foreach (var keyGroups in keyGroupsInOrder)
        {
            foreach (var group in keyGroups)
            {
                groups.Add(group.Items);
            }
        }

        return groups;
    }

    // The number of lines between two ranges of lines, 0 when they overlap
    private static int GetLineDistance(int firstLine1, int lastLine1, int firstLine2, int lastLine2) => Math.Max(0, Math.Max(firstLine2 - lastLine1, firstLine1 - lastLine2));

    // GS1 DataBar Stacked and Stacked Omnidirectional: a top row above a bottom row, whose checksum matches. The rows of
    // Stacked Omnidirectional are as high as each other, the top row of Stacked is shorter. The bottom row of a top row is
    // the nearest one that matches it: the same label printed twice has two of each.
    private static void AssembleStackedOmnidirectional(List<(DataBarDecoder.Half Half, int Line, long Start, long End)> halves, List<BarcodeDecodeResult> results, int lineCount)
    {
        // A row read by a single line is mostly a pattern that looks like a half, when there are lines enough to cross a row
        // twice
        var minimumLines = lineCount > 4 ? 2 : 1;
        // The items of a group are in the order of the lines: a group read by 2 lines has a first and a last line
        var rows = GroupNearby(halves, item => (item.Half.IsTop, item.Half.Values[0], item.Half.Values[1]), item => item.Line, item => item.Start, item => item.End)
            .Where(group => minimumLines is 1 || group[0].Line != group[^1].Line)
            .Select(group => (group[0].Half, FirstLine: group.Min(item => item.Line), LastLine: group.Max(item => item.Line), Start: group.Min(item => item.Start), End: group.Max(item => item.End)))
            .ToList();
        var usedBottoms = new HashSet<int>();
        foreach (var top in rows.Where(row => row.Half.IsTop))
        {
            // The bottom row is after the top row, or before it when the lines cross an upside-down symbol from the bottom
            // The rows are as wide, aligned, and next to each other: the patterns of a photograph read as halves here and there,
            // and two of them pass the checksum once in 79 pairs
            var topHeight = top.LastLine - top.FirstLine + 1;
            var tolerance = 4 * top.Half.ModuleWidth;
            var bottoms = Enumerable.Range(0, rows.Count)
                .Where(index => !usedBottoms.Contains(index) && !rows[index].Half.IsTop && (rows[index].FirstLine > top.LastLine || rows[index].LastLine < top.FirstLine)
                    && Math.Abs(rows[index].Start - top.Start) <= tolerance && Math.Abs(rows[index].End - top.End) <= tolerance
                    && GetLineDistance(top.FirstLine, top.LastLine, rows[index].FirstLine, rows[index].LastLine) <= Math.Max(MaximumLineGap, 2 * Math.Max(topHeight, rows[index].LastLine - rows[index].FirstLine + 1)))
                .OrderBy(index => GetLineDistance(top.FirstLine, top.LastLine, rows[index].FirstLine, rows[index].LastLine));
            foreach (var index in bottoms)
            {
                var bottom = rows[index];
                var text = DataBarDecoder.TryCombine(top.Half, bottom.Half);
                if (text is null)
                    continue;

                var bottomHeight = bottom.LastLine - bottom.FirstLine + 1;
                var type = topHeight * 6 < bottomHeight * 5 ? BarcodeType.Gs1DataBarStacked : BarcodeType.Gs1DataBarStackedOmnidirectional;
                AddResult(results, type, text, Math.Min(top.FirstLine, bottom.FirstLine), Math.Max(top.LastLine, bottom.LastLine), Math.Min(top.Start, bottom.Start), Math.Max(top.End, bottom.End));
                usedBottoms.Add(index);
                break;
            }
        }
    }

    // GS1 DataBar Expanded and Expanded Stacked: the rows that make a symbol, in the order of their finder patterns. The rows
    // of a stacked symbol are below each other: the lines that read them are in the same order (or the reverse order, for
    // an upside-down symbol), which keeps the combinations of rows of other symbols out. The same label printed twice has
    // two of each row: each is a separate row, and the rows of a symbol are the nearest ones.
    private static void AssembleExpanded(List<(DataBarExpandedDecoder.Row Row, int Line, long Start, long End)> rows, List<BarcodeDecodeResult> results)
    {
        if (rows.Count is 0)
            return;

        var groups = GroupNearby(rows, item => item.Row.Signature, item => item.Line, item => item.Start, item => item.End);
        var budget = DataBarExpandedDecoder.MaximumAssemblySteps;
        var groupRows = groups.Select(group => group[0].Row with { FirstLine = group.Min(item => item.Line), LastLine = group.Max(item => item.Line), Left = group.Min(item => item.Start), Right = group.Max(item => item.End) }).ToList();
        var used = new bool[groups.Count];
        var candidates = new List<int>();
        var candidateRows = new List<DataBarExpandedDecoder.Row>();
        for (var i = 0; i < groups.Count; i++)
        {
            if (used[i])
                continue;

            // The rows of a symbol overlap horizontally. Two groups whose ranges do not overlap have no rows that overlap.
            candidates.Clear();
            for (var other = 0; other < groups.Count; other++)
            {
                if (!used[other] && groupRows[other].Left < groupRows[i].Right && groupRows[i].Left < groupRows[other].Right && HasOverlappingRows(groups[other], groups[i]))
                {
                    candidates.Add(other);
                }
            }

            // No symbol without a first row: the rows are not copied for nothing
            if (!candidates.Exists(index => DataBarExpandedDecoder.CanBeFirst(groupRows[index])))
                continue;

            candidateRows.Clear();
            foreach (var index in candidates)
            {
                candidateRows.Add(groupRows[index]);
            }

            var assembled = DataBarExpandedDecoder.TryAssemble(candidateRows, ref budget);
            if (assembled is null)
                continue;

            var (orderedRows, text) = assembled.Value;
            var memberIndexes = candidates.Where(index => orderedRows.Any(row => ReferenceEquals(row, groupRows[index]))).ToList();
            foreach (var index in memberIndexes)
            {
                used[index] = true;
            }

            var members = memberIndexes.SelectMany(index => groups[index]).ToList();
            var type = orderedRows.Count > 1 ? BarcodeType.Gs1DataBarExpandedStacked : BarcodeType.Gs1DataBarExpanded;
            AddResult(results, type, text, members.Min(item => item.Line), members.Max(item => item.Line), members.Min(item => item.Start), members.Max(item => item.End));
        }
    }

    private static bool HasOverlappingRows(List<(DataBarExpandedDecoder.Row Row, int Line, long Start, long End)> rows, List<(DataBarExpandedDecoder.Row Row, int Line, long Start, long End)> others)
    {
        foreach (var item in rows)
        {
            foreach (var other in others)
            {
                if (item.Start < other.End && other.Start < item.End)
                    return true;
            }
        }

        return false;
    }
}
