using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>The grid layout (https://drafts.csswg.org/css-grid-2/).</summary>
public sealed class GridFormattingContextTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a no-quirks document whose body has no margin and the 10px/1 Ahem font, in a 800x600 viewport.</summary>
    private Document Parse(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0; font: 10px/1 Ahem }</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static PhysicalRect GetRect(Document document, string id) => document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById(id)!) ?? throw new InvalidOperationException("No box");

    private static PhysicalRect Rect(double x, double y, double width, double height) => new(x, y, width, height);

    private static string GetComputed(Document document, string id, string property) => document.DefaultView!.GetComputedStyle(document.GetElementById(id)!).GetPropertyValue(property);

    [Fact]
    public void FixedAndFlexibleTracks()
    {
        var document = Parse("<div id=g style='display: grid; width: 400px; grid-template-columns: 100px 1fr 2fr; grid-template-rows: 30px'><div id=a></div><div id=b></div><div id=c></div></div>");
        Assert.Equal(Rect(0, 0, 100, 30), GetRect(document, "a"));
        Assert.Equal(Rect(100, 0, 100, 30), GetRect(document, "b"));
        Assert.Equal(Rect(200, 0, 200, 30), GetRect(document, "c"));
        Assert.Equal("100px 100px 200px", GetComputed(document, "g", "grid-template-columns"));
    }

    [Fact]
    public void AutoTracks_AreSizedByTheirItemsAndStretched()
    {
        // The auto tracks get the max-content contributions of the items, then share the free space (justify-content: normal)
        var document = Parse("<div id=g style='display: grid; width: 200px; grid-template-columns: auto auto'><div id=a>XX</div><div id=b>XXXX</div></div>");
        Assert.Equal("90px 110px", GetComputed(document, "g", "grid-template-columns"));
        Assert.Equal(Rect(90, 0, 110, 10), GetRect(document, "b"));
    }

    [Fact]
    public void IntrinsicTracks_SpanningItems()
    {
        // https://drafts.csswg.org/css-grid-2/#algo-spanning-items: the item spanning both min-content tracks distributes its
        // min-content contribution equally
        var document = Parse("<div id=g style='display: grid; grid-template-columns: min-content min-content; justify-content: start'><div style='grid-column: span 2'>XXXX XXXX</div></div>");
        Assert.Equal("20px 20px", GetComputed(document, "g", "grid-template-columns"));
    }

    [Theory]
    [InlineData("overflow: auto; height: 100px; aspect-ratio: 2/1", "0px 100px")]
    [InlineData("overflow: auto", "0px 100px")]
    [InlineData("min-width: 40px", "40px 100px")]
    [InlineData("overflow: auto; width: 200px", "200px 100px")]
    [InlineData("height: 100px; aspect-ratio: 2/1", "200px 100px")]
    public void AutoTracks_UnderMinContentConstraint_UseTheMinimumSizeThatIsNotContentBased(string style, string expected)
    {
        // As in Blink, an item whose minimum size is not content-based does not contribute its contents to the min-content size
        var document = Parse($"<div id=g style='display: grid; width: min-content; grid-auto-flow: column'><div style='{style}'><div style='width: 150px'></div></div><div style='width: 100px'></div></div>");
        Assert.Equal(expected, GetComputed(document, "g", "grid-template-columns"));
    }

    [Fact]
    public void FitContentTrack_IsClampedByItsArgument()
    {
        var document = Parse("<div id=g style='display: grid; width: 300px; grid-template-columns: fit-content(50px) 1fr'><div>XXX XXX XXX</div><div></div></div>");
        Assert.Equal("50px 250px", GetComputed(document, "g", "grid-template-columns"));
    }

    [Fact]
    public void Gaps_AreBetweenTheTracks()
    {
        var document = Parse("<div style='display: grid; width: 230px; grid-template-columns: 100px 100px; grid-auto-rows: 20px; gap: 5px 30px'><div></div><div></div><div id=c></div></div>");
        Assert.Equal(Rect(0, 25, 100, 20), GetRect(document, "c"));
    }

    [Fact]
    public void Placement_LineNumbersNamesAndAreas()
    {
        var document = Parse("""
            <div style='display: grid; grid-template-columns: [a] 10px [b] 20px [c] 30px; grid-template-rows: 10px 10px; grid-template-areas: "x x y" "z z z"'>
              <div id=n style='grid-column: -2; grid-row: 1'></div>
              <div id=named style='grid-column: b / c; grid-row: 2'></div>
              <div id=area style='grid-area: y'></div>
            </div>
            """);
        Assert.Equal(Rect(30, 0, 30, 10), GetRect(document, "n"));
        Assert.Equal(Rect(10, 10, 20, 10), GetRect(document, "named"));
        Assert.Equal(Rect(30, 0, 30, 10), GetRect(document, "area"));
    }

    [Fact]
    public void AutoPlacement_SparseAndDense()
    {
        const string Items = "<div id=a style='grid-column: span 2'></div><div id=b style='grid-column: span 3'></div><div id=c></div>";
        var sparse = Parse("<div style='display: grid; grid-template-columns: repeat(3, 10px); grid-auto-rows: 10px'>" + Items + "</div>");
        Assert.Equal(Rect(0, 20, 10, 10), GetRect(sparse, "c"));

        var dense = Parse("<div style='display: grid; grid-template-columns: repeat(3, 10px); grid-auto-rows: 10px; grid-auto-flow: dense'>" + Items + "</div>");
        Assert.Equal(Rect(20, 0, 10, 10), GetRect(dense, "c"));
    }

    [Fact(Timeout = 60_000)]
    public async Task AutoPlacement_Dense_SkipsTheOccupiedCellsOfLargeItems()
    {
        await Task.Yield();

        // The first item fills the rows of the limited grid but the last one: each auto-placed item skips its cells, not one cell
        // at a time
        const int Max = GridExplicitAxis.MaxLine;
        const int Count = 300;
        var columns = new GridAxisPlacement[Count + 2];
        var rows = new GridAxisPlacement[Count + 2];
        columns[0] = GridAxisPlacement.Definite(-Max, Max);
        rows[0] = GridAxisPlacement.Definite(0, Max - 1);
        columns[1] = GridAxisPlacement.Definite(-Max, 0);
        rows[1] = GridAxisPlacement.Definite(Max - 1, Max);
        for (var i = 2; i < columns.Length; i++)
        {
            columns[i] = GridAxisPlacement.Auto(2);
            rows[i] = GridAxisPlacement.Auto(1);
        }

        GridPlacement.PlaceItems(columns, rows, explicitColumns: 1, explicitRows: 1, new GridAutoFlow(IsColumn: false, IsDense: true));

        for (var i = 2; i < columns.Length; i++)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(GridAxisPlacement.Definite(2 * (i - 2), 2 * (i - 1)), columns[i]);
            Assert.Equal(GridAxisPlacement.Definite(Max - 1, Max), rows[i]);
        }
    }

    [Fact(DisableParallelization = true)]
    public void AutoPlacement_Dense_ItemsLockedToARow_ArePlacedInLinearTime()
    {
        // With dense packing, the search of each item locked to a row starts from the first column: it skips the cells of the
        // items placed before it at once, not one item at a time
        const int Count = 8000;
        var columns = new GridAxisPlacement[Count + 2];
        var rows = new GridAxisPlacement[Count + 2];
        columns[0] = GridAxisPlacement.Definite(1, 2);
        rows[0] = GridAxisPlacement.Definite(0, 1);
        columns[1] = GridAxisPlacement.Definite(3, 5);
        rows[1] = GridAxisPlacement.Definite(0, 1);
        for (var i = 2; i < columns.Length; i++)
        {
            columns[i] = GridAxisPlacement.Auto(1);
            rows[i] = GridAxisPlacement.Definite(0, 1);
        }

        var placed = CpuTimeBudget.Run("Placing items locked to a row with dense packing", TimeSpan.FromSeconds(5), () =>
        {
            GridPlacement.PlaceItems(columns, rows, explicitColumns: 1, explicitRows: 1, new GridAutoFlow(IsColumn: false, IsDense: true));
            return columns;
        });

        Assert.Equal(GridAxisPlacement.Definite(0, 1), placed[2]);
        Assert.Equal(GridAxisPlacement.Definite(2, 3), placed[3]);
        for (var i = 4; i < placed.Length; i++)
        {
            Assert.Equal(GridAxisPlacement.Definite(i + 1, i + 2), placed[i]);
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task AutoPlacement_Dense_LargeSpans_SkipTheRowsWithoutRoom()
    {
        await Task.Yield();

        // Two items do not fit side by side: one row at a time from the first row, the search would read
        // Count^2 * MajorSpan^2 / 2 rows of the grid (1.6 * 10^10). The items of a column that is not full are placed below each other too
        const int Count = 1600;
        const int MajorSpan = 6;
        foreach (var minorIsDefinite in new[] { false, true })
        {
            var columns = new GridAxisPlacement[Count];
            var rows = new GridAxisPlacement[Count];
            for (var i = 0; i < Count; i++)
            {
                columns[i] = minorIsDefinite ? GridAxisPlacement.Definite(0, 3) : GridAxisPlacement.Auto(3);
                rows[i] = GridAxisPlacement.Auto(MajorSpan);
            }

            GridPlacement.PlaceItems(columns, rows, explicitColumns: 4, explicitRows: 1, new GridAutoFlow(IsColumn: false, IsDense: true));
            for (var i = 0; i < Count; i++)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                Assert.Equal(GridAxisPlacement.Definite(0, 3), columns[i]);
                Assert.Equal(GridAxisPlacement.Definite(i * MajorSpan, (i + 1) * MajorSpan), rows[i]);
            }
        }
    }

#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutoPlacement_SameResultAsASearchOfEachCell(bool dense)
    {
        var random = new Random(42);
        for (var iteration = 0; iteration < 3000; iteration++)
        {
            var count = random.Next(1, 40);
            var maxSpan = random.Next(1, 7);
            var explicitColumns = random.Next(1, 8);
            var columns = new GridAxisPlacement[count];
            var rows = new GridAxisPlacement[count];
            var definiteRate = random.Next(0, 4);
            for (var i = 0; i < count; i++)
            {
                columns[i] = CreatePlacement(explicitColumns);
                rows[i] = CreatePlacement(12);
            }

            List<int>? newRows = random.Next(4) == 0 ? [random.Next(0, count)] : null;
            var (expectedColumns, expectedRows) = ((GridAxisPlacement[])columns.Clone(), (GridAxisPlacement[])rows.Clone());
            PlaceItemsCellByCell(expectedColumns, expectedRows, explicitColumns, dense, newRows);
            GridPlacement.PlaceItems(columns, rows, explicitColumns, explicitRows: 1, new GridAutoFlow(IsColumn: false, dense), newRows: newRows);
            Assert.Equal(expectedColumns, columns);
            Assert.Equal(expectedRows, rows);

            GridAxisPlacement CreatePlacement(int end)
            {
                var span = random.Next(1, maxSpan + 1);
                var start = random.Next(-1, end);
                return random.Next(10) < definiteRate ? GridAxisPlacement.Definite(start, start + span) : GridAxisPlacement.Auto(span);
            }
        }

        // The auto-placement algorithm as in the specification (https://drafts.csswg.org/css-grid-2/#auto-placement-algo): one cell at a time
        static void PlaceItemsCellByCell(GridAxisPlacement[] columns, GridAxisPlacement[] rows, int explicitColumns, bool dense, List<int>? newRows)
        {
            var occupied = new HashSet<(int Column, int Row)>();
            var firstColumn = Math.Min(0, columns.Where(column => column.IsDefinite).Select(column => column.Start).DefaultIfEmpty().Min());
            var firstRow = Math.Min(0, rows.Where(row => row.IsDefinite).Select(row => row.Start).DefaultIfEmpty().Min());
            for (var i = 0; i < columns.Length; i++)
            {
                if (columns[i].IsDefinite && rows[i].IsDefinite)
                {
                    Place(i, columns[i].Start, rows[i].Start);
                }
            }

            var ends = new Dictionary<int, int>();
            for (var i = 0; i < columns.Length; i++)
            {
                if (rows[i].IsDefinite && !columns[i].IsDefinite)
                {
                    var column = dense ? firstColumn : ends.GetValueOrDefault(rows[i].Start, firstColumn);
                    while (!IsFree(i, column, rows[i].Start))
                    {
                        column++;
                    }

                    Place(i, column, rows[i].Start);
                    ends[rows[i].Start] = columns[i].End;
                }
            }

            var lastColumn = explicitColumns;
            foreach (var column in columns)
            {
                lastColumn = Math.Max(lastColumn, column.IsDefinite ? column.End : firstColumn + column.Span);
            }

            var (cursorColumn, cursorRow) = (firstColumn, firstRow);
            var denseRow = firstRow;
            for (var i = 0; i < columns.Length; i++)
            {
                if (newRows?.Contains(i) == true)
                {
                    for (var j = 0; j < i; j++)
                    {
                        cursorRow = Math.Max(cursorRow, rows[j].End);
                    }

                    cursorColumn = firstColumn;
                    denseRow = cursorRow;
                }

                if (rows[i].IsDefinite)
                    continue;

                if (columns[i].IsDefinite)
                {
                    if (dense)
                    {
                        cursorRow = denseRow;
                    }
                    else if (columns[i].Start < cursorColumn)
                    {
                        cursorRow++;
                    }

                    cursorColumn = columns[i].Start;
                    while (!IsFree(i, cursorColumn, cursorRow))
                    {
                        cursorRow++;
                    }
                }
                else
                {
                    if (dense)
                    {
                        (cursorColumn, cursorRow) = (firstColumn, denseRow);
                    }

                    while (cursorColumn + columns[i].Span > lastColumn || !IsFree(i, cursorColumn, cursorRow))
                    {
                        if (++cursorColumn + columns[i].Span > lastColumn)
                        {
                            (cursorColumn, cursorRow) = (firstColumn, cursorRow + 1);
                        }
                    }
                }

                Place(i, cursorColumn, cursorRow);
                if (!dense)
                {
                    cursorColumn = columns[i].End;
                }
            }

            bool IsFree(int item, int column, int row)
            {
                for (var x = 0; x < columns[item].Span; x++)
                {
                    for (var y = 0; y < rows[item].Span; y++)
                    {
                        if (occupied.Contains((column + x, row + y)))
                            return false;
                    }
                }

                return true;
            }

            void Place(int item, int column, int row)
            {
                (columns[item], rows[item]) = (GridAxisPlacement.Definite(column, column + columns[item].Span), GridAxisPlacement.Definite(row, row + rows[item].Span));
                for (var x = columns[item].Start; x < columns[item].End; x++)
                {
                    for (var y = rows[item].Start; y < rows[item].End; y++)
                    {
                        occupied.Add((x, y));
                    }
                }
            }
        }
    }
#pragma warning restore CA5394

    [Theory(Timeout = 60_000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoPlacement_ItemsAfterTheLimitedGrid_AreClampedToItsLastTrack(bool dense)
    {
        await Task.Yield();

        // https://drafts.csswg.org/css-grid-2/#overlarge-grids: the items placed after the end of the limited grid overlap in its
        // last track, in the axis of the auto-placement (definite column) and in the other axis (definite row)
        const int Max = GridExplicitAxis.MaxLine;
        const int Count = 500;
        var columns = new GridAxisPlacement[2 * Count];
        var rows = new GridAxisPlacement[2 * Count];
        for (var i = 0; i < Count; i++)
        {
            columns[i] = GridAxisPlacement.Definite(0, 1);
            rows[i] = GridAxisPlacement.Auto(Max);
            columns[Count + i] = GridAxisPlacement.Auto(Max);
            rows[Count + i] = GridAxisPlacement.Definite(-1, 0);
        }

        GridPlacement.PlaceItems(columns, rows, explicitColumns: 1, explicitRows: 1, new GridAutoFlow(IsColumn: false, IsDense: dense));

        for (var i = 0; i < Count; i++)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(GridAxisPlacement.Definite(0, 1), columns[i]);
            Assert.Equal(i is 0 ? GridAxisPlacement.Definite(0, Max) : GridAxisPlacement.Definite(Max - 1, Max), rows[i]);
            Assert.Equal(i is 0 ? GridAxisPlacement.Definite(0, Max) : GridAxisPlacement.Definite(Max - 1, Max), columns[Count + i]);
            Assert.Equal(GridAxisPlacement.Definite(-1, 0), rows[Count + i]);
        }
    }

    [Fact]
    public void AutoPlacement_ItemsAfterTheLimitedGrid_OverlapInItsLastTrack()
    {
        // The implicit grid does not grow past the limited grid (https://drafts.csswg.org/css-grid-2/#overlarge-grids)
        const string Item = "<div style='grid-column: 1; grid-row: span 10000'></div>";
        var document = Parse("<div id=g style='display: grid; width: 10px; grid-auto-rows: 1px'>" + Item + Item + "<div id=c style='grid-column: 1; grid-row: span 10000'></div></div>");
        Assert.Equal(Rect(0, 9999, 10, 1), GetRect(document, "c"));
        Assert.Equal(GridExplicitAxis.MaxLine, GetComputed(document, "g", "grid-template-rows").Split(' ').Length);
    }

    [Fact]
    public void ImplicitTracks_BeforeTheExplicitGrid()
    {
        // A negative line beyond the explicit grid creates implicit tracks before it, sized by grid-auto-columns
        var document = Parse("<div id=g style='display: grid; grid-template-columns: 50px; grid-auto-columns: 20px; justify-content: start'><div id=a style='grid-column: -3'></div><div id=b style='grid-column: 1'></div></div>");
        Assert.Equal(Rect(0, 0, 20, 0), GetRect(document, "a"));
        Assert.Equal(Rect(20, 0, 50, 0), GetRect(document, "b"));
        Assert.Equal("20px 50px", GetComputed(document, "g", "grid-template-columns"));
    }

    [Fact]
    public void AutoFill_And_AutoFit()
    {
        var fill = Parse("<div id=g style='display: grid; width: 230px; grid-template-columns: repeat(auto-fill, 50px); gap: 10px'><div></div></div>");
        Assert.Equal("50px 50px 50px 50px", GetComputed(fill, "g", "grid-template-columns"));

        var fit = Parse("<div id=g style='display: grid; width: 230px; grid-template-columns: repeat(auto-fit, 50px); gap: 10px'><div></div></div>");
        Assert.Equal("50px 0px 0px 0px", GetComputed(fit, "g", "grid-template-columns"));
    }

    [Fact]
    public void ExplicitGrid_RepetitionsStopAtTheLimitOfTheGrid()
    {
        // The first repeat() fills the explicit grid (https://drafts.csswg.org/css-grid-2/#overlarge-grids): the names of its
        // last line are kept, and the following segments are not expanded
        var columns = "repeat(10000, [a] 1px) [b] 1px [c] " + string.Join(' ', Enumerable.Repeat("repeat(10000, 1px)", 200));
        var document = Parse($"<div id=g style='display: grid; grid-template-columns: {columns}'></div>");
        var grid = document.GetStyleEngine().GetStyle(document.GetElementById("g")!).Layout.Grid;

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var axis = GridExplicitAxis.Create(grid, GridAxis.Columns, size: null, maxSize: null, minSize: null, gap: 0);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.Equal(GridExplicitAxis.MaxLine, axis.TrackCount);
        Assert.Equal(GridExplicitAxis.MaxLine, axis.TemplateTracks.Length);
        Assert.Equal(GridExplicitAxis.MaxLine, Assert.Single(axis.GetLines("b")!));
        Assert.Null(axis.GetLines("c"));
        Assert.True(allocated < 10_000_000, $"Allocated {allocated} bytes");
    }

    [Fact]
    public void ExplicitGrid_RepeatCountIsClampedToTheLimitOfTheGrid()
    {
        // The count of repeat() is clamped so that its tracks stay below the limit of the grid (as Chromium does), so the size
        // of the other tracks is computed from at most 10000 tracks when computing the number of auto-fill repetitions
        var document = Parse("<div id=g style='display: grid; grid-template-columns: repeat(auto-fill, 10px) repeat(2147483647, 0px 0px)'></div>");
        var grid = document.GetStyleEngine().GetStyle(document.GetElementById("g")!).Layout.Grid;
        Assert.Equal(GridExplicitAxis.MaxLine / 2, grid.TemplateColumns.Segments[1].Count);

        var axis = GridExplicitAxis.Create(grid, GridAxis.Columns, size: 100, maxSize: null, minSize: null, gap: 0);

        Assert.Equal(10, axis.AutoRepeatCount);
        Assert.Equal(GridExplicitAxis.MaxLine, axis.TrackCount);
    }

    [Fact(DisableParallelization = true)]
    public void ExplicitGrid_ManyRepeatedSegments_AreCountedUpToTheLimitOfTheGrid()
    {
        // The number of auto-fill repetitions is computed from the size of at most 10000 other tracks, whatever the number of
        // repeat() of the track list (the track list has at most 1000 repetitions: the explicit grid is computed many times)
        const int Count = 900;
        var html = new System.Text.StringBuilder("<div id=g style='display: grid; grid-template-columns: repeat(auto-fill, 10px)");
        html.Insert(html.Length, " repeat(10000, 0px)", Count);
        html.Append("'></div>");
        var document = Parse(html.ToString());
        var grid = document.GetStyleEngine().GetStyle(document.GetElementById("g")!).Layout.Grid;
        Assert.Equal(Count + 1, grid.TemplateColumns.Segments.Length);

        var counts = CpuTimeBudget.Run("Computing an explicit grid with many repeated segments", TimeSpan.FromSeconds(2), () =>
        {
            var found = new HashSet<(int AutoRepeatCount, int TrackCount)>();
            for (var i = 0; i < 200; i++)
            {
                var axis = GridExplicitAxis.Create(grid, GridAxis.Columns, size: 100, maxSize: null, minSize: null, gap: 0);
                found.Add((axis.AutoRepeatCount, axis.TrackCount));
            }

            return found;
        });

        Assert.Equal([(10, GridExplicitAxis.MaxLine)], counts);
    }

    [Fact]
    public void SelfAlignment_AndAutoMargins()
    {
        var document = Parse("""
            <div style='display: grid; grid-template-columns: 100px; grid-auto-rows: 50px'>
              <div id=a style='justify-self: end; align-self: center'>XX</div>
              <div id=b style='margin: auto'>XX</div>
              <div id=c>XX</div>
            </div>
            """);
        Assert.Equal(Rect(80, 20, 20, 10), GetRect(document, "a"));
        Assert.Equal(Rect(40, 70, 20, 10), GetRect(document, "b"));
        Assert.Equal(Rect(0, 100, 100, 50), GetRect(document, "c"));
    }

    [Fact]
    public void ContentAlignment_DistributesTheFreeSpace()
    {
        var document = Parse("<div style='display: grid; width: 100px; height: 100px; grid-template: 20px 20px / 20px 20px; justify-content: space-between; align-content: center'><div></div><div id=b></div></div>");
        Assert.Equal(Rect(80, 30, 20, 20), GetRect(document, "b"));
    }

    [Fact]
    public void BaselineAlignment_InARow()
    {
        var document = Parse("<div style='display: grid; grid-template-columns: 50px 50px; align-items: baseline'><div id=a style='font-size: 20px'>X</div><div id=b>X</div></div>");

        // Ahem: the baseline is at 0.8em
        Assert.Equal(0, GetRect(document, "a").Y);
        Assert.Equal(8, GetRect(document, "b").Y);
    }

    [Theory]
    [InlineData("baseline", "<div style='height: 30px'></div><div style='height: 80px'></div><div>X</div><div>X</div>", 20)] // Synthesized from the highest first item
    [InlineData("baseline", "<div style='height: 30px'></div><div style='padding-top: 80px'>X</div><div>X</div>", 78)] // The first item of a track with a baseline
    [InlineData("last baseline", "<div>X</div><div>X</div><div style='height: 30px'></div><div style='height: 80px'></div>", 80)] // Synthesized from the lowest last item
    public void GridLanes_BaselinesOfTheContainer(string alignment, string items, double expected)
    {
        // The box next to the container is aligned with the baseline of the container
        var document = Parse($"<div style='display: flex; align-items: {alignment}'><div style='display: grid-lanes; grid-template-columns: 50px 50px'>{items}</div><div id=a style='width: 10px; height: 10px'></div></div>");
        Assert.Equal(expected, GetRect(document, "a").Y);
    }

    [Fact]
    public void IntrinsicSize_OfAnInlineGrid()
    {
        var document = Parse("<div id=g style='display: inline-grid; grid-template-columns: auto 30px; column-gap: 5px'><div>XXX X</div></div>");
        Assert.Equal(85, GetRect(document, "g").Width);
    }

    [Fact]
    public void PercentageRows_IndefiniteHeight()
    {
        // The percentages are treated as auto to find the height of the grid, then resolved against it
        var document = Parse("<div id=g style='display: grid; grid-template-rows: 50%'><div>X<br>X</div></div>");
        Assert.Equal(20, GetRect(document, "g").Height);
        Assert.Equal("10px", GetComputed(document, "g", "grid-template-rows"));
    }

    [Fact]
    public void AbsolutelyPositioned_GridAreaIsTheContainingBlock()
    {
        var document = Parse("""
            <div style='display: grid; position: relative; width: 300px; height: 100px; padding: 10px; grid-template-columns: 100px 100px 100px; grid-template-rows: 100px'>
              <div id=a style='position: absolute; grid-column: 2 / 3; inset: 0'></div>
              <div id=b style='position: absolute; grid-column: 3; inset: 0 0 auto 0; height: 10px'></div>
              <div id=c style='position: absolute; grid-column: auto / 2; inset: 0'></div>
            </div>
            """);
        // The auto lines are the padding edges of the container
        Assert.Equal(Rect(110, 0, 100, 120), GetRect(document, "a"));
        Assert.Equal(Rect(210, 0, 110, 10), GetRect(document, "b"));
        Assert.Equal(Rect(0, 0, 110, 120), GetRect(document, "c"));
    }

    [Fact]
    public void SizeContainment_SizesTheTracksWithoutTheItems()
    {
        // https://drafts.csswg.org/css-contain-2/#containment-size: "as if the element had no content", but the explicit tracks remain
        var document = Parse("<div id=g style='display: inline-grid; contain: size; grid-template: 20px 15px / 70px 30px; gap: 10px'><div>XXXXXXXXXXXXXXXXXXXX</div><div></div><div></div><div></div><div></div></div>");
        Assert.Equal(Rect(0, 0, 110, 45), GetRect(document, "g"));
    }

    [Fact]
    public void Order_ChangesThePlacementAndThePaintingOrder()
    {
        var document = Parse("<div style='display: grid; grid-template-columns: 10px 10px'><div id=a style='order: 2'></div><div id=b></div></div>");
        Assert.Equal(10, GetRect(document, "a").X);
        Assert.Equal(0, GetRect(document, "b").X);
    }

    [Fact]
    public void Subgrid_ItemsSizeTheParentTracks()
    {
        var document = Parse("""
            <div id=g style='display: grid; grid-template-columns: auto auto; justify-content: start'>
              <div style='grid-column: span 2; display: grid; grid-template-columns: subgrid; padding-left: 5px'>
                <div id=a>XXX</div><div id=b>X</div>
              </div>
              <div id=c>X</div><div id=d>XXXXX</div>
            </div>
            """);

        // The first column fits the 30px item of the subgrid plus the padding of the subgrid (an extra margin of the item at its
        // start edge); the second column fits the 50px item of the parent
        Assert.Equal("35px 50px", GetComputed(document, "g", "grid-template-columns"));
        Assert.Equal(Rect(5, 0, 30, 10), GetRect(document, "a"));
        Assert.Equal(Rect(35, 0, 50, 10), GetRect(document, "b"));
        Assert.Equal(Rect(35, 10, 50, 10), GetRect(document, "d"));
    }

    [Fact]
    public void Subgrid_ResolvedTrackList()
    {
        var document = Parse("<div style='display: grid; grid-template-columns: [x] 10px 10px 10px'><div id=s style='grid-column: span 3; display: grid; grid-template-columns: subgrid [] [a]'></div></div>");
        Assert.Equal("subgrid [] [a] [] []", GetComputed(document, "s", "grid-template-columns"));
    }

    [Fact]
    public void Subgrid_InheritsTheLineNames()
    {
        var document = Parse("""
            <div style='display: grid; grid-template-columns: [a] 10px [b] 10px [c] 10px'>
              <div style='grid-column: 2 / 4; display: grid; grid-template-columns: subgrid'>
                <div id=i style='grid-column: b / c'></div>
              </div>
            </div>
            """);
        Assert.Equal(10, GetRect(document, "i").X);
        Assert.Equal(10, GetRect(document, "i").Width);
    }

    [Theory]
    [InlineData("ltr")]
    [InlineData("rtl")]
    public void Subgrid_InheritsTheLineNamesOfAllItsAncestors(string direction)
    {
        // The names of the outer grid, the ones of the subgrid between them, and the ones of the edges of the areas clamped to the
        // subgrids; the lines of the inner subgrid are numbered from its own start edge
        var document = Parse($$"""
            <style>div > div { display: grid; grid-template-columns: subgrid; height: 1px } p { margin: 0 }</style>
            <div style='display: grid; width: 100px; grid-template-columns: [a] 10px [b] 10px [c x] 20px [d] 30px [x] 10px [e] 20px [f]; grid-template-areas: "m m n n n o"'>
              <div style='grid-column: b / f; grid-template-columns: subgrid [p] [] [q]'>
                <div style='grid-column: c / e; direction: {{direction}}'>
                  <p id=own style='grid-column: 1 / -1'></p>
                  <p id=names style='grid-column: c / e'></p>
                  <p id=repeated style='grid-column: x 1 / x 2'></p>
                  <p id=area style='grid-column: n'></p>
                  <p id=nested style='grid-column: q / d'></p>
                  <p id=outside style='grid-column: m'></p>
                </div>
              </div>
            </div>
            """);
        Assert.Equal((20, 60), GetColumns("own"));
        Assert.Equal((20, 60), GetColumns("names"));
        Assert.Equal((20, 50), GetColumns("repeated"));
        Assert.Equal((20, 60), GetColumns("area"));

        // (both names are on the same line: the item spans the track after it)
        Assert.Equal(direction == "ltr" ? (40, 30) : (20, 20), GetColumns("nested"));

        // (an area that ends at the edge of the subgrid is not inherited: its name is not the one of a line, and the implicit lines after
        // the explicit grid have every name)
        Assert.Equal(direction == "ltr" ? (70, 10) : (20, 20), GetColumns("outside"));

        (double X, double Width) GetColumns(string id) => (GetRect(document, id).X, GetRect(document, id).Width);
    }

    [Fact]
    public void Subgrid_TheLineNamesOfTheParentAreNotCopied()
    {
        // The layout of a subgrid allocates its tracks, but not the 6,000 names of the lines of its parent (1 MB for each subgrid)
        var allocatedByNames = Measure("[a] 1px [b]") - Measure("1px");
        Assert.True(allocatedByNames < 10 * 50_000, $"Allocated {allocatedByNames / 10} bytes for the names of each subgrid");

        // Returns the bytes allocated by the layout of 10 more subgrids
        long Measure(string track) => MeasureLayout(track, 15) - MeasureLayout(track, 5);

        long MeasureLayout(string track, int count)
        {
            var document = Parse($"<div style='display: grid; grid-template-columns: repeat(3000, {track})'>"
                + string.Concat(Enumerable.Repeat("<div style='display: grid; grid-template-columns: subgrid; grid-column: 1 / -1'><p style='grid-column: 1 / -1'>x</p></div>", count)) + "</div>");
            var engine = document.GetLayoutEngine();
            document.GetStyleEngine();
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.EnsureLayout();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void Subgrid_EmptyEdgeTracksGetTheMarginsBordersAndPaddingsOfTheSubgrid()
    {
        // https://drafts.csswg.org/css-grid-2/#subgrid-edge-placeholders: WPT css/css-grid/subgrid/subgrid-no-items-on-edges-001.html
        // (an empty subgrid), css/css-grid/subgrid/grid-gap-002.html (the edge track of a subgrid whose items do not reach its edge)
        var document = Parse("""
            <div id=g style='display: inline-grid; grid-template-columns: repeat(3, auto)'>
              <div style='display: grid; grid-column: 1 / -1; grid-template-columns: subgrid; padding: 0 7px 0 13px'></div>
            </div>
            <div id=h style='display: inline-grid; grid-template-columns: repeat(3, auto)'>
              <div style='display: grid; grid-column: 1 / -1; grid-template-columns: subgrid; padding-right: 40px'>
                <div id=i style='width: 20px; height: 10px'></div>
              </div>
            </div>
            """);
        Assert.Equal(20, GetRect(document, "g").Width);
        Assert.Equal(60, GetRect(document, "h").Width);
        Assert.Equal(20, GetRect(document, "i").Width);
    }

    [Fact]
    public void Subgrid_EachEdgeTakesSpaceInItsEdgeTrack()
    {
        // WPT css/css-grid/subgrid/orthogonal-writing-mode-002.html: the edges of an empty subgrid are not distributed over the
        // tracks it spans
        var document = Parse("""
            <div style='display: inline-grid; grid-template-rows: repeat(3, auto); grid-template-columns: 50px'>
              <div id=a style='grid-area: 1 / 1'></div><div id=b style='grid-area: 2 / 1'></div><div id=c style='grid-area: 3 / 1'></div>
              <div style='display: grid; grid-area: 1 / 1 / -1 / 1; grid-template-rows: subgrid; padding: 4px 0 30px'></div>
            </div>
            """);
        Assert.Equal(4, GetRect(document, "a").Height);
        Assert.Equal(0, GetRect(document, "b").Height);
        Assert.Equal(30, GetRect(document, "c").Height);
    }

    [Fact]
    public void Subgrid_EdgeTrackIsNotSmallerThanTheEdgeWhenAnItemHasANegativeExtraMargin()
    {
        // WPT css/css-grid/subgrid/item-percentage-height-001.html: the gutters of the subgrid are 20px smaller than the ones of
        // its parent (an extra margin of -10px for its items beside the gutter): the first row still contains the 5px padding
        // of the subgrid, so the rows are 5px and 100px before the remaining 135px are shared
        var document = Parse("""
            <div style='display: grid; grid: auto auto / auto; row-gap: 60px; height: 300px'>
              <div style='display: grid; grid: subgrid / auto; grid-row: span 2; row-gap: 40px; padding: 5px 10px 10px'>
                <div id=a style='align-self: start; height: 100%; width: 100px'></div>
                <div id=b style='align-self: start; height: 100px; width: 100px'></div>
              </div>
            </div>
            """);
        Assert.Equal(Rect(10, 5, 100, 77.5), GetRect(document, "a"));
        Assert.Equal(Rect(10, 122.5, 100, 100), GetRect(document, "b"));
    }

    [Fact]
    public void Subgrid_EdgeLinesAreTheContentEdgesForTheAbsolutelyPositionedBoxes()
    {
        // WPT css/css-grid/subgrid/abs-pos-002.html
        var document = Parse("""
            <div style='display: grid; grid-template-columns: repeat(4, 30px)'>
              <div style='position: relative; display: grid; grid-column: 1 / -1; grid-template-columns: subgrid; padding: 0 20px 0 10px; height: 20px'>
                <div id=a style='position: absolute; inset: 0; grid-column: 1 / -1'></div>
                <div id=b style='position: absolute; inset: 0; grid-column: 2 / 3'></div>
                <div id=c style='position: absolute; inset: 0; grid-column: auto / 1'></div>
              </div>
            </div>
            """);
        Assert.Equal(Rect(10, 0, 90, 20), GetRect(document, "a"));
        Assert.Equal(Rect(30, 0, 30, 20), GetRect(document, "b"));
        Assert.Equal(Rect(0, 0, 10, 20), GetRect(document, "c"));
    }

    [Fact]
    public void Subgrid_ItemsAreMeasuredWithTheStandaloneAxisSizedFirst()
    {
        // WPT css/css-grid/subgrid/orthogonal-writing-mode-001.html: the standalone columns of the vertical subgrid (the block
        // axis of the grid) are sized as if its grid area were infinite before its item is measured for the columns of the grid:
        // the text is on one line. WPT css/css-grid/subgrid/standalone-axis-size-011.html: the rows of the subgrid stretched in a
        // fixed row are known, its orthogonal item wraps its text in them
        var document = Parse("""
            <div id=g style='display: inline-grid; grid-template-columns: auto auto'>
              <div style='writing-mode: vertical-rl; display: grid; grid-template-rows: subgrid; grid-column: 1 / -1'>A B</div>
            </div>
            <div id=h style='display: inline-grid; grid-template: 20px / auto'>
              <div style='display: grid; grid-template-columns: subgrid'>
                <div style='writing-mode: vertical-rl'>A B C D</div>
              </div>
            </div>
            """);
        Assert.Equal(10, GetRect(document, "g").Width);
        Assert.Equal(40, GetRect(document, "h").Width);
    }

    [Theory]
    [InlineData("", "height: 100px", 100)]
    [InlineData("height: 100px", "height: 100%", 100)]
    [InlineData("", "height: 100px; max-height: 50px", 50)]
    [InlineData("", "height: 100px; min-height: 150px; max-height: 50px", 150)]
    public void Subgrid_StandaloneAxisIsSizedWithTheDefinitePreferredSizeOfTheSubgrid(string gridStyle, string subgridSize, double expected)
    {
        // WPT css/css-grid/grid-lanes/subgrid/grid-lanes-subgridded-to-grid/column/grid-lanes-subgrid-003-ref.html and -004-ref.html:
        // the standalone columns of the vertical subgrid (its inline axis, the rows of the grid) are sized with its height (a length,
        // or a percentage of its grid area once the rows are sized), so the height of its item resolves (100px) and, with its aspect
        // ratio, the item contributes 100px to the column of the grid. The size is clamped by the minimum and maximum sizes of the
        // subgrid (the minimum wins)
        var document = Parse($"""
            <div id=g style="display: inline-grid; grid-template-columns: max-content; {gridStyle}">
              <div style="display: grid; writing-mode: vertical-rl; grid-template-rows: subgrid; grid-column: 1; {subgridSize}">
                <div id=a style="display: grid; height: 100%; aspect-ratio: 1; min-width: 0; justify-self: start"></div>
              </div>
            </div>
            """);
        Assert.Equal($"{expected}px", GetComputed(document, "g", "grid-template-columns"));
        Assert.Equal(Rect(0, 0, expected, expected), GetRect(document, "a"));
    }

    [Fact]
    public void ScrollableOverflow_IncludesTheGridAndThePaddingAfterIt()
    {
        // https://drafts.csswg.org/css-grid-2/#overflow: "the grid is also included in a grid container's scrollable overflow
        // region" (WPT css/css-grid/grid-overflow-001.html): the 140px of columns, between the 10px paddings
        var document = Parse("<div id=g style='display: grid; overflow: hidden; width: 100px; height: 100px; padding: 10px; grid-template: 110px 10px / 120px 20px'><div></div></div>");
        var grid = document.GetElementById("g")!;
        Assert.Equal(160, grid.ScrollWidth);
        Assert.Equal(140, grid.ScrollHeight);
    }

    [Fact]
    public void ResolvedValue_GridTemplateUsesTheComputedTrackLists()
    {
        // WPT css/css-grid/grid-layout-properties.html
        var document = Parse("""
            <div id=g style='display: grid; width: 150px; grid-template: [a] auto [b] auto [c] / [d] auto [e] auto [f]'><div>X</div></div>
            <div id=h style='display: grid; width: 150px; grid-template: "a b" 100px / 50px'><div>X</div></div>
            <div id=i style='display: grid; width: 150px'><div>X</div></div>
            """);
        Assert.Equal("[a] auto [b] auto [c] / [d] auto [e] auto [f]", GetComputed(document, "g", "grid-template"));
        Assert.Equal("\"a b\" 100px / 50px", GetComputed(document, "h", "grid-template"));
        Assert.Equal("10px / 150px", GetComputed(document, "i", "grid-template"));
    }

    [Fact]
    public void Subgrid_NormalGapIsTheGapOfTheParentSubgrid()
    {
        // WPT css/css-grid/subgrid/subgrid-no-items-on-edges-002.html: the gap of a nested subgrid is the one of its parent subgrid,
        // which the items get as extra margins (the tracks are the ones of the root grid, without gap)
        var document = Parse("""
            <div id=g style='display: inline-grid; grid-template-columns: repeat(2, auto)'>
              <div style='display: grid; grid-column: span 2; grid-template-columns: subgrid; column-gap: 10px'>
                <div style='display: grid; grid-column: span 2; grid-template-columns: subgrid'>
                  <div style='width: 20px; height: 10px'></div>
                  <div id=b style='width: 20px; height: 10px'></div>
                </div>
              </div>
            </div>
            """);
        Assert.Equal(50, GetRect(document, "g").Width);
        Assert.Equal(30, GetRect(document, "b").X);
    }

    [Fact]
    public void Subgrid_DefinitePlacementsAreClampedBeforeTheAutoPlacement()
    {
        // WPT css/css-grid/subgrid/repeat-auto-fill-001.html: an item placed after the last line of a subgridded axis is clamped
        // to its last track, and the automatic placement of the rows sees it there
        var document = Parse("""
            <div style='display: grid; grid-template-columns: repeat(4, 20px)'>
              <div style='display: grid; grid-column: 1 / span 2; grid-template-columns: subgrid; grid-auto-rows: 10px'>
                <div id=a style='grid-column: 2'></div>
                <div id=b style='grid-column: 5'></div>
              </div>
            </div>
            """);
        Assert.Equal(Rect(20, 0, 20, 10), GetRect(document, "a"));
        Assert.Equal(Rect(20, 10, 20, 10), GetRect(document, "b"));
    }

    [Fact]
    public void Subgrid_SizeContainerIsNotASubgrid()
    {
        // WPT css/css-grid/subgrid/independent-formatting-context.html
        var document = Parse("""
            <div style='display: grid; grid-template-rows: 0px 100px; width: 100px'>
              <div style='display: grid; grid-template-rows: subgrid; grid-row: 1 / 3; container-type: inline-size'>
                <div id=a style='grid-row: 1; height: 100px'></div>
              </div>
            </div>
            """);
        Assert.Equal(100, GetRect(document, "a").Height);
    }

    [Theory]
    [InlineData("aspect-ratio: 1 / 1; min-height: 60px", 100)]
    [InlineData("min-width: 60px", 100)]
    [InlineData("max-width: 120px; width: max-content", 100)]
    public void AutoRepeat_IntrinsicSizeUsesTheMinimumAndMaximumSizes(string style, double width)
    {
        // https://drafts.csswg.org/css-grid-2/#auto-repeat: WPT css/css-grid/grid-definition/grid-auto-repeat-aspect-ratio-001.html,
        // grid-auto-repeat-dynamic-001.html, grid-auto-repeat-max-size-002.html
        var document = Parse($"<div id=g style='display: inline-grid; grid-template-columns: repeat(auto-fill, 50px); {style}'></div>");
        Assert.Equal(width, GetRect(document, "g").Width);
    }

    [Fact]
    public void FlexibleRows_FractionalFlexSumIsResolvedAgainInTheResultingBlockSize()
    {
        // WPT css/css-grid/layout-algorithm/flex-sizing-rows-indefinite-height-002.html
        var document = Parse("""
            <div id=g style='display: grid; width: 100px; grid-template-rows: repeat(2, minmax(0, 0.4fr))'>
              <div id=a style='grid-row: 2; height: 100px'></div>
            </div>
            """);
        Assert.Equal(80, GetRect(document, "g").Height);
        Assert.Equal(32, GetRect(document, "a").Y);
    }

    [Fact]
    public void Rows_IgnoreTheMaximumBlockSizeOfTheContainer()
    {
        // WPT css/css-grid/layout-algorithm/grid-track-ignores-max-size-001.html
        var document = Parse("<div id=g style='display: grid; width: 100px; max-height: 10px'><div id=a style='min-height: 0'><div style='height: 100px'></div></div></div>");
        Assert.Equal(10, GetRect(document, "g").Height);
        Assert.Equal(100, GetRect(document, "a").Height);
    }

    [Fact]
    public void ColumnContributions_UseTheStretchedBlockSizeOfTheItems()
    {
        // WPT css/css-grid/grid-items/grid-item-inline-contribution-003.html: the columns are sized again when the contribution of
        // an item changed with the sizes of the rows (a replaced element with a percentage block size in a stretched item)
        var document = Parse("""
            <div style='display: grid; width: 0; grid-template: auto / auto auto'>
              <div id=a><canvas width=10 height=10 style='height: 100%; display: block'></canvas></div>
              <div><div style='height: 100px'></div></div>
            </div>
            """);
        Assert.Equal(100, GetRect(document, "a").Width);
    }

    [Fact]
    public void ReplacedItem_NormalAlignmentDoesNotStretch()
    {
        // WPT css/css-grid/alignment/grid-item-no-aspect-ratio-stretch-1.html: a replaced item without natural size has the default object size
        var document = Parse("""
            <div style='display: grid; width: 350px; height: 250px'><svg id=a></svg></div>
            <div style='display: grid; width: 350px; height: 250px'><svg id=b style='align-self: stretch; justify-self: stretch'></svg></div>
            """);
        Assert.Equal(Rect(0, 0, 300, 150), GetRect(document, "a"));
        Assert.Equal(Rect(0, 250, 350, 250), GetRect(document, "b"));
    }

    [Fact]
    public void AbsolutelyPositionedChild_LineOneOfAGridWithoutTrack()
    {
        // WPT css/css-grid/abspos/positioned-grid-items-022.html: a grid without track has one line, at its content edge
        var document = Parse("""
            <div style='display: grid; position: relative; width: 100px; height: 100px; padding: 5px'>
              <div id=a style='position: absolute; inset: 0; grid-area: 1 / 1 / auto / auto'></div>
              <div id=b style='position: absolute; inset: 0; grid-area: auto / auto / 1 / 1'></div>
            </div>
            """);
        Assert.Equal(Rect(5, 5, 105, 105), GetRect(document, "a"));
        Assert.Equal(Rect(0, 0, 5, 5), GetRect(document, "b"));
    }

    [Fact]
    public void FlexibleSpanningItem_MinContentSizeUsesTheLimitedMinContentContribution()
    {
        // WPT css/css-grid/grid-flex-spanning-items-001.html: under a min-content constraint, the "For intrinsic minimums" step
        // uses the limited min-content contribution of the item, which the flexible track accommodates
        var document = Parse("""
            <div id=g style='display: grid; grid-template-columns: 1fr 30px; width: min-content'>
              <div style='grid-column: 1 / span 2'><div style='width: 300px; height: 50px'></div></div>
            </div>
            """);
        Assert.Equal(300, GetRect(document, "g").Width);
        Assert.Equal("270px 30px", GetComputed(document, "g", "grid-template-columns"));
    }

    [Fact]
    public void AutoTracks_UnderMaxContentConstraint_BaseSizeIsTheLimitedMinContentContribution()
    {
        // WPT css/css-grid/layout-algorithm/grid-intrinsic-width-minmax-tracks-001.html: the base size of the second track is the
        // min-content contribution of its item (20px), so the spanning item distributes its max-content contribution (80px) to
        // both tracks (30px and 50px), which then grow to their growth limits (30px and 80px)
        var document = Parse("<div id=g style='display: grid; grid-template-columns: auto auto; width: max-content'><div style='grid-column: 1 / span 2'>XX XX XX</div><div style='grid-column: 2'>XX XX XX</div></div>");
        Assert.Equal(110, GetRect(document, "g").Width);
    }

    [Fact]
    public void FitContentTrack_GrowsBeyondItsArgumentForASpanningItem()
    {
        // The spanning item needs 120px in the fit-content() row beside the fixed row: the row reaches its argument (100px), is then
        // treated as fixed, and as the only affected track it gets the rest (https://drafts.csswg.org/css-grid-2/#extra-space)
        var document = Parse("""
            <div id=g style='display: grid; grid-template-rows: fit-content(100px) 80px; grid-template-columns: 50px 50px'>
              <div style='height: 15px'></div>
              <div style='grid-row: 1 / span 2; height: 200px'></div>
            </div>
            """);
        Assert.Equal("120px 80px", GetComputed(document, "g", "grid-template-rows"));
    }

    [Fact]
    public void NestedGrids_InSubgrid_WithSizeContainer()
    {
        // WPT css/css-grid/subgrid/nested-grid-subgrid-resize.html with 24 levels: each grid measures the contribution of its item
        // (a grid) to its rows, then lays it out in its area; without the measures that skip the layout of the items and the cache
        // of the intrinsic sizes of the last two inputs, the layout doubles with each level (2^24 layouts)
        const int Depth = 24;
        var document = Parse("<style>.grid { display: grid } #subgrid { display: grid; grid-template-columns: subgrid } #box { width: 100px; height: 20px } #container { container-type: inline-size; width: 100% } #panel { height: 10px } @container (width < 150px) { #panel { display: none } }</style>"
            + "<div id=grid class=grid style='width: 100px'><div id=subgrid>" + string.Concat(Enumerable.Repeat("<div class=grid>", Depth))
            + "<div id=box></div><div id=container><div id=panel></div></div>" + string.Concat(Enumerable.Repeat("</div>", Depth)) + "</div></div>");
        var grid = (HtmlElement)document.GetElementById("grid")!;
        Assert.Equal(Rect(0, 20, 100, 0), GetRect(document, "container"));

        grid.Style.SetProperty("width", "200px");
        Assert.Equal(Rect(0, 20, 200, 10), GetRect(document, "container"));
        Assert.Equal(Rect(0, 20, 200, 10), GetRect(document, "panel"));

        grid.Style.SetProperty("width", "100px");
        Assert.Equal(Rect(0, 20, 100, 0), GetRect(document, "container"));
    }

    /// <summary>
    /// The levels of nested subgrids: each of them sized all the deeper ones each time, and a grid lanes container laid out each level
    /// once for each of its ancestors, so the time of a layout was cubic in the number of levels (300 levels took more than 10 seconds).
    /// </summary>
    [Theory(DisableParallelization = true)]
    [InlineData("display: grid; grid-template-columns: 50px 50px", "display: grid; grid-template-columns: subgrid; grid-column: 1 / -1")]
    [InlineData("display: grid; grid-template: 10px / auto auto", "display: grid; grid-template: subgrid / subgrid; grid-area: 1 / 1 / -1 / -1; grid-auto-flow: column")]
    [InlineData("display: grid-lanes; grid-template-columns: 50px 50px", "display: grid; grid-template-columns: subgrid; grid-column: 1 / -1")]
    [InlineData("display: grid-lanes; grid-template-columns: 50px 50px", "display: grid-lanes; grid-template-columns: subgrid; grid-column: 1 / -1")]
    [InlineData("display: grid-lanes; grid-template-columns: 50px 50px 50px", "display: grid-lanes; grid-template-columns: subgrid; grid-column: span 2; padding-left: 0.0625px")]
    public void NestedSubgrids_AreNotSizedAgainByEachLevel(string container, string subgrid)
    {
        const int Depth = 300;
        var document = Parse($"<style>#grid {{ {container}; width: 300px }} .subgrid {{ {subgrid} }} #item {{ width: 10px; height: 10px }}</style><div id=grid>"
            + string.Concat(Enumerable.Repeat("<div class=subgrid>", Depth)) + "<div id=item></div>" + string.Concat(Enumerable.Repeat("</div>", Depth)) + "</div>");
        var padding = subgrid.Contains("padding", StringComparison.Ordinal) ? Depth * 0.0625 : 0;
        Assert.Equal(Rect(padding, 0, 10, 10), CpuTimeBudget.Run(subgrid, TimeSpan.FromSeconds(6), () => GetRect(document, "item")));
    }

    /// <summary>The recursions over the nested subgrids continue on another stack: they overflowed the stack of a thread with a small one, which ends the process.</summary>
    [Theory]
    [InlineData("display: grid; grid-template-columns: 50px 50px", "display: grid; grid-template-columns: subgrid; grid-column: 1 / -1")]
    [InlineData("display: grid-lanes; grid-template-columns: 50px 50px 50px", "display: grid-lanes; grid-template-columns: subgrid; grid-column: span 2; padding-left: 0.0625px")]
    public void NestedSubgrids_OnASmallStack(string container, string subgrid)
    {
        const int Depth = 200;
        var document = Parse($"<style>#grid {{ {container}; width: 300px }} .subgrid {{ {subgrid} }} #item {{ width: 10px; height: 10px }}</style><div id=grid>"
            + string.Concat(Enumerable.Repeat("<div class=subgrid>", Depth)) + "<div id=item></div>" + string.Concat(Enumerable.Repeat("</div>", Depth)) + "</div>");
        PhysicalRect rect = default;
        Exception? exception = null;
        var thread = new Thread(() => exception = Record.Exception(() => rect = GetRect(document, "item")), maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(exception);
        Assert.Equal(10, rect.Width);
        Assert.Equal(10, rect.Height);
    }

    // Each level measures the next one with a few inputs, whose measures are kept: without them, each level multiplies the layouts of
    // the next one by 2 (grid lanes) or 3, so the allocations by at least 64 for 6 more levels
    [Theory]
    [InlineData("grid-template-columns: subgrid", "<div>")]
    [InlineData("grid-template-rows: subgrid", "<div>")]
    [InlineData("grid-template: subgrid / subgrid", "<div>")]
    [InlineData("grid-template-columns: subgrid; align-items: baseline", "a<div>")]
    [InlineData("grid-template-columns: subgrid; align-items: last baseline", "a<div>")]
    [InlineData("grid-template-rows: subgrid; justify-items: baseline", "a<div>")]
    [InlineData("grid-template-columns: subgrid; overflow: auto", "<div>")]
    [InlineData("grid-template-columns: subgrid; padding: 1px; gap: 3px", "a<div>")]
    [InlineData("grid-template-rows: subgrid", "<div><div style='writing-mode: vertical-rl'>")]
    [InlineData("grid-template-columns: subgrid", "<div><div style='grid-template: subgrid / auto'>")]
    [InlineData("display: grid-lanes; grid-template-columns: subgrid", "<div>")]
    [InlineData("grid-template-columns: subgrid", "<div><div style='display: grid-lanes'>")]
    [InlineData("align-items: last baseline", "<div>a b<div style='grid-template-columns: subgrid'>")]
    [InlineData("justify-items: baseline", "<div>a b<div style='grid-template-rows: subgrid'>")]
    [InlineData("align-items: baseline; justify-items: baseline", "<div>")]
    public void NestedSubgrids_AreLaidOutInPolynomialTime(string style, string level)
    {
        Measure(6);
        var allocated = Measure(6);
        var allocatedDeeper = Measure(12);
        Assert.True(allocatedDeeper < allocated * 24, $"Allocated {allocated} bytes for 6 levels and {allocatedDeeper} bytes for 12 levels");

        long Measure(int depth)
        {
            var document = Parse($"<style>div {{ display: grid; {style} }}</style>" + string.Concat(Enumerable.Repeat(level, depth)) + "x");
            var engine = document.GetLayoutEngine();
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.EnsureLayout();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    // Each grid container is laid out several times by its parent: with twice the layouts at each level, 12 more levels would multiply
    // the allocations by 4096. The printed documents and the ones with scroll markers do not keep the layouts of a pass for the next ones
    [Theory]
    [InlineData("screen", "", "<div>")]
    [InlineData("print", "", "<div>")]
    [InlineData("scroll-markers", "", "<div>")]
    [InlineData("print", "gap: 1px; padding: 1px; align-items: center", "<div>")]
    [InlineData("screen", "grid-template-rows: 50%", "<div>")]
    [InlineData("print", "grid-template-rows: 50%", "<div>")]
    [InlineData("screen", "", "<div style='height: 100%'>")]
    [InlineData("print", "", "<div style='height: 100%'>")]
    [InlineData("print", "", "<div><section style='display: flex'>")]
    [InlineData("print", "grid-template-columns: subgrid", "<div>")]
    [InlineData("print", "", "<div><div style='grid-template-columns: subgrid'>")]
    [InlineData("print", "", "<div style='writing-mode: vertical-rl'><div style='writing-mode: horizontal-tb'>")]
    public void NestedGrids_AreLaidOutInPolynomialTime(string mode, string style, string level)
    {
        Measure(4);
        var allocated = Measure(12);
        var allocatedDeeper = Measure(24);
        Assert.True(allocatedDeeper < allocated * 16, $"Allocated {allocated} bytes for 12 levels and {allocatedDeeper} bytes for 24 levels");

        // (work that allocates nothing must not be exponential either: this layout would not end)
        Measure(40);

        long Measure(int depth)
        {
            var html = $"<!DOCTYPE html><style>div {{ display: grid; {style} }}</style><main>" + string.Concat(Enumerable.Repeat(level, depth)) + "x";
            var document = Parse(mode == "scroll-markers" ? "<style>#s { overflow: auto; height: 10px; scroll-marker-group: after } #s div::scroll-marker { content: '' }</style><div id=s><div>x</div></div>" + html : html);
            document.GetStyleEngine();
            var before = GC.GetAllocatedBytesForCurrentThread();
            if (mode == "print")
            {
                using var session = document.BeginPrint(new PrintOptions());
                Assert.Single(session.GetPages());
            }
            else
            {
                document.GetLayoutEngine().EnsureLayout();
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void GridLanes_ItemMeasuredForItsBaselineBesideASubgridIsLaidOutInItsGridArea()
    {
        // The baselines are measured with an indefinite block size, in which the percentage behaves as auto
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-rows: 100px; grid-auto-flow: row; align-items: last baseline'>
              <div id=a style='height: 50%'>X</div>
              <div style='display: grid; grid-template-rows: subgrid'>X</div>
            </div>
            """);
        Assert.Equal(new PhysicalSize(10, 50), GetRect(document, "a").Size);
    }

    [Fact]
    public void NestedSubgrids_AreMeasuredWithTheTracksOfTheirLayout()
    {
        // The texts of the inner subgrid are measured in the width of its columns, not in the one of a previous measure (as Chromium)
        var document = Parse("""
            <style>div { display: grid } p { margin: 0 }</style>
            <div style='grid-template-columns: auto auto'>
              <div>
                <div style='height: 30px'>
                  t u
                  <div style='grid-template-rows: subgrid; align-items: last baseline; justify-items: baseline'>
                    <div style='grid-template-rows: subgrid; grid-row: 2'>
                      <div id=subgrid style='grid-template: 1fr 2fr / subgrid; border: 1px solid; padding: 1px 2px 3px 4px'>
                        <p id=a>bb cc</p>
                        <p style='justify-self: center'>d<br>e</p>
                      </div>
                    </div>
                  </div>
                </div>
              </div>
            </div>
            """);
        Assert.Equal(new PhysicalSize(50, 10), GetRect(document, "a").Size);
        Assert.Equal(36, GetRect(document, "subgrid").Height);
    }

    [Theory]
    [InlineData("grid-template-rows: 20px", "min-height", 20, 50)]
    [InlineData("grid-template-rows: 100px", "min-height", 100, 100)]
    [InlineData("height: 100px", "max-height", 20, 50)]
    [InlineData("height: 100px; grid-template-rows: 1fr", "max-height", 20, 50)]
    [InlineData("height: 100px; grid-template-rows: auto", "max-height", 20, 50)]
    [InlineData("height: 100px; grid-template-rows: 1fr", "min-height", 100, 100)]
    [InlineData("grid-template-rows: 20px", "max-height", 20, 20)]
    public void StretchedItem_IntrinsicMinAndMaxHeight(string gridStyle, string property, double height20, double height50)
    {
        foreach (var keyword in new[] { "min-content", "max-content", "fit-content" })
        {
            foreach (var (contentHeight, expected) in new[] { (20, height20), (50, height50) })
            {
                var document = Parse($"<div style='display: grid; {gridStyle}'><div id=a style='{property}: {keyword}'><div style='height: {contentHeight}px'></div></div></div>");
                Assert.Equal(expected, GetRect(document, "a").Height);
            }
        }
    }

    // As in Chromium, the percentages of the children resolve against the size that the keywords do not limit
    [Theory]
    [InlineData("grid-template-rows: 20px", "min-height", 40)]
    [InlineData("height: 100px", "min-height", 100)]
    [InlineData("height: 100px", "max-height", 80)]
    [InlineData("grid-template-rows: 20px", "max-height", 20)]
    public void StretchedItem_IntrinsicMinAndMaxHeight_PercentageHeightOfTheChildren(string gridStyle, string property, double expected)
    {
        var document = Parse($"<div style='display: grid; {gridStyle}'><div id=a style='{property}: max-content'><div style='height: 50%'></div><div style='height: 30px'></div></div></div>");
        Assert.Equal(expected, GetRect(document, "a").Height);
    }

    [Theory]
    [InlineData("min-height: min-content; height: 100%", 110, 100)]
    [InlineData("min-height: fit-content; height: 100%", 110, 100)]
    [InlineData("max-height: min-content; height: 50%", 60, 50)]
    [InlineData("max-height: max-content; height: 20%", 30, 20)]
    [InlineData("max-height: fit-content; min-height: 80px; height: 20%", 80, 20)]
    public void StretchedItem_IntrinsicMinAndMaxHeight_ChildrenKeepThePercentageOfTheStretchedSize(string styles, double expected, double expectedChild)
    {
        var index = styles.LastIndexOf(';', StringComparison.Ordinal);
        foreach (var (grid, item, child) in new[]
        {
            ("display: grid; height: 100px", styles[..index], styles[(index + 1)..]),
            ("display: grid; grid-template-columns: 100px; justify-content: start", "writing-mode: vertical-rl; " + styles[..index].Replace("height", "width", StringComparison.Ordinal), styles[(index + 1)..].Replace("height", "width", StringComparison.Ordinal)),
            ("display: grid-lanes; grid-template-rows: 100px", styles[..index], styles[(index + 1)..]),
        })
        {
            var document = Parse($"<div style='{grid}'><div id=a style='{item}'><div style='inline-size: 10px; block-size: 10px'></div><div id=b style='{child}'></div></div></div>");
            var isVertical = item.Contains("vertical", StringComparison.Ordinal);
            var size = GetRect(document, "a").Size;
            var childSize = GetRect(document, "b").Size;
            Assert.Equal((expected, expectedChild), isVertical ? (size.Width, childSize.Width) : (size.Height, childSize.Height));
        }
    }

    // As in Chromium, the rows of a table and the content box of a fieldset fill the size of the grid area: the keywords do not limit it
    [Theory]
    [InlineData("max-height: min-content", 100)]
    [InlineData("max-height: fit-content", 100)]
    [InlineData("min-height: min-content", 100)]
    [InlineData("min-height: fit-content; max-height: 50px", 50)]
    public void StretchedTableAndFieldset_IntrinsicMinAndMaxHeight(string style, double expected)
    {
        var document = Parse($"<div style='display: grid; height: 100px'><div id=a style='display: table; {style}'><div style='height: 20px'></div></div></div>");
        Assert.Equal(expected, GetRect(document, "a").Height);
        document = Parse($"<div style='display: grid; height: 100px'><fieldset id=a style='box-sizing: border-box; {style}'><div style='height: 20px'></div></fieldset></div>");
        Assert.Equal(expected, GetRect(document, "a").Height);
    }

    [Theory]
    [InlineData("display: grid; height: 100px", "", 40)]
    [InlineData("", "display: flex; height: 100px", 40)]
    public void SizeContainment_IntrinsicMaxHeight(string parentStyle, string style, double expected)
    {
        var document = Parse($"<div style='{parentStyle}'><div id=a style='{style}; contain: size; contain-intrinsic-height: 40px; max-height: max-content'><div style='height: 50px'></div></div></div>");
        Assert.Equal(expected, GetRect(document, "a").Height);
    }

    [Fact]
    public void StretchedItem_IntrinsicMinAndMaxWidth_OrthogonalItem()
    {
        // The columns are the block axis of the item
        var document = Parse("""
            <style>.g { display: grid; justify-content: start } .g > div { writing-mode: vertical-rl } i { display: block; width: 50px; height: 10px }</style>
            <div class=g style='grid-template-columns: 100px'><div id=a style='max-width: max-content'><i></i></div></div>
            <div class=g style='grid-template-columns: 20px'><div id=b style='min-width: fit-content'><i></i></div></div>
            """);
        Assert.Equal(50, GetRect(document, "a").Width);
        Assert.Equal(50, GetRect(document, "b").Width);
    }

    // The space is distributed to the tracks that are not affected before it exceeds the limits of the affected tracks
    // (https://drafts.csswg.org/css-grid-2/#distribute-extra-space)
    [Theory]
    [InlineData("minmax(min-content, 20px) 100px", "20px 100px")]
    [InlineData("min-content minmax(20px, min-content)", "100px 20px")]
    public void SpanningItem_SpaceIsDistributedToTheNonAffectedTracks(string columns, string expected)
    {
        var document = Parse($"<div id=g style='display: grid; width: 500px; grid-template-columns: {columns}'><div style='grid-column: 1 / span 2; width: 120px'></div><div style='width: 10px'></div></div>");
        Assert.Equal(expected, GetComputed(document, "g", "grid-template-columns"));
    }

    [Fact]
    public void GridButton_TheRowsAreNotCenteredByTheUserAgentStyleSheet()
    {
        // WPT html/rendering/widgets/button-layout/anonymous-button-content-box.html: the content of a button is centered in its
        // block axis, but not the tracks of a button that is a grid container
        var document = Parse("""
            <style>button { width: 100px; height: 100px; padding: 0; border: 0; display: grid; grid-template: 20px / 20px }</style>
            <button><div id=a></div></button>
            <button style='align-content: end'><div id=b></div></button>
            """);
        Assert.Equal(0, GetRect(document, "a").Y);
        Assert.Equal(180, GetRect(document, "b").Y);
    }
}
