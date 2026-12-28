using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>The table layout (https://drafts.csswg.org/css-tables-3/).</summary>
public sealed class TableFormattingContextTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a document whose body has no margin and the 10px/1 Ahem font, in a 800x600 viewport (no-quirks unless a doctype is given).</summary>
    private Document Parse(string html, string doctype = "<!DOCTYPE html>")
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => doctype + "<style>body { margin: 0; font: 10px/1 Ahem } td { padding: 0 } table { border-spacing: 0 }</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static PhysicalRect GetRect(Document document, string id) => document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById(id)!) ?? throw new InvalidOperationException("No box");

    private static PhysicalRect Rect(double x, double y, double width, double height) => new(x, y, width, height);

    private static string GetComputed(Document document, string id, string property) => document.DefaultView!.GetComputedStyle(document.GetElementById(id)!).GetPropertyValue(property);

    private static int OffsetWidth(Document document, string id) => ((HtmlElement)document.GetElementById(id)!).OffsetWidth;

    private static int OffsetHeight(Document document, string id) => ((HtmlElement)document.GetElementById(id)!).OffsetHeight;

    [Fact]
    public void AutoLayout_ColumnsGetTheirMaxContentWidth()
    {
        var document = Parse("<table id=t style='border-spacing: 5px'><tr><td id=a>XX</td><td id=b>XXXX</td></tr></table>");
        Assert.Equal(Rect(5, 5, 20, 10), GetRect(document, "a"));
        Assert.Equal(Rect(30, 5, 40, 10), GetRect(document, "b"));
        Assert.Equal(75, OffsetWidth(document, "t"));
        Assert.Equal(20, OffsetHeight(document, "t"));
    }

    [Fact]
    public void CollapsedBorders_OrthogonalCellContributesTheHalvesOfItsBorders()
    {
        // WPT css/css-writing-modes/orthogonal-cell-rowspan-003.html: the column of a vertical cell is as wide as its content (one
        // 10px line), its paddings and the halves of its collapsed left and right borders (4px and 2px), as a horizontal cell
        var document = Parse("<table style='border-collapse: collapse'><tr><td id=c style='writing-mode: vertical-rl; padding: 0 10px 0 20px; border: solid transparent; border-width: 0 4px 0 8px'>X</td></tr></table>");
        Assert.Equal(46, GetRect(document, "c").Width);
    }

    [Theory]
    [InlineData("", "width: stretch(100px)")]
    [InlineData("", "width: stretch(100px); margin: 0 50px; box-sizing: border-box")]
    [InlineData("", "width: 200px; max-width: stretch(100px)")]
    [InlineData("table-layout: fixed; width: 1px", "width: stretch(100px)")]
    public void Cell_StretchFunction(string tableStyle, string cellStyle)
    {
        // https://drafts.csswg.org/css-sizing-4/#funcdef-width-stretch: the margins do not apply to the cells, so the border box
        // of the cell fits the argument, whatever the box-sizing
        var document = Parse($"<table style='{tableStyle}'><tr><td id=c style='height: 10px; padding-right: 20px; {cellStyle}'></td></tr></table>");
        Assert.Equal(100, GetRect(document, "c").Width);
    }

    [Fact]
    public void Table_StretchFunction()
    {
        // The margins of the table wrapper box are taken off the arguments (the percentage margins resolve against the inline size
        // of the containing block)
        var document = Parse("<div style='width: 200px; height: 400px'><table id=t style='width: stretch(75%); margin-right: 50px; height: stretch(37.5%); margin-bottom: 25%'><tr><td></td></tr></table></div>");
        Assert.Equal(Rect(0, 0, 100, 100), GetRect(document, "t"));
    }

    [Fact]
    public void TableWithoutRows_IgnoresItsColumns()
    {
        // https://drafts.csswg.org/css-tables-3/#table-layout-algorithm: a table without slot is empty
        var document = Parse("<table id=t style='min-width: 50px; border-spacing: 2px'><col style='width: 100px'><col style='width: 100px'></table>");
        Assert.Equal(50, OffsetWidth(document, "t"));
    }

    [Theory]
    [InlineData("<tr style='height: 100px'></tr>")]
    [InlineData("<tbody style='height: 100px'><tr></tr></tbody>")]
    public void TableWithoutColumns_IgnoresTheHeightsOfItsRows(string rows)
    {
        // https://drafts.csswg.org/css-tables-3/#table-layout-algorithm: a table without slot is empty, it is as tall as its height
        var document = Parse("<table id=t style='height: 50px'>" + rows + "</table>");
        Assert.Equal(50, OffsetHeight(document, "t"));
    }

    [Fact]
    public void AutoLayout_NarrowTable_ColumnsShrinkToTheirMinContentWidth()
    {
        // https://drafts.csswg.org/css-tables-3/#distribution-algorithm: between the min-content and the max-content guesses, the
        // columns grow in proportion to the difference between their max-content and min-content widths
        var document = Parse("<table style='width: 120px'><tr><td id=a>XX XX XX</td><td id=b>XXXXXXXX XX</td></tr></table>");
        var a = GetRect(document, "a");
        var b = GetRect(document, "b");
        Assert.Equal(120, a.Width + b.Width);
        Assert.InRange(a.Width, 20, 40);
        Assert.InRange(b.Width, 80, 100);
    }

    [Fact]
    public void AutoLayout_ExtraWidthGoesToTheAutoColumns()
    {
        var document = Parse("<table style='width: 300px'><tr><td id=a style='width: 100px'>X</td><td id=b>X</td><td id=c>XXX</td></tr></table>");
        Assert.Equal(100, GetRect(document, "a").Width);

        // The auto columns grow in proportion to their max-content widths
        Assert.Equal(50, GetRect(document, "b").Width);
        Assert.Equal(150, GetRect(document, "c").Width);
    }

    [Fact]
    public void AutoLayout_PercentageColumns()
    {
        var document = Parse("<table style='width: 200px'><tr><td id=a style='width: 25%'>X</td><td id=b>X</td></tr></table>");
        Assert.Equal(50, GetRect(document, "a").Width);
        Assert.Equal(150, GetRect(document, "b").Width);
    }

    [Fact]
    public void FixedLayout_UsesTheColumnsAndTheFirstRow()
    {
        var document = Parse("""
            <table style='table-layout: fixed; width: 300px'>
              <col style='width: 50px'>
              <tr><td id=a>XXXXXXXXXXXX</td><td id=b style='width: 100px'></td><td id=c></td><td id=d></td></tr>
              <tr><td>X</td><td style='width: 10px'></td><td></td><td>XXXXXXXXXXXXXXXXXXXXX</td></tr>
            </table>
            """);
        Assert.Equal(50, GetRect(document, "a").Width);
        Assert.Equal(100, GetRect(document, "b").Width);
        Assert.Equal(75, GetRect(document, "c").Width);
        Assert.Equal(75, GetRect(document, "d").Width);
    }

    [Fact]
    public void ColumnAndRowSpans()
    {
        var document = Parse("""
            <table>
              <tr><td id=a colspan=2>XXXXXX</td><td id=b rowspan=2>X</td></tr>
              <tr><td id=c>XX</td><td id=d>XX</td></tr>
            </table>
            """);
        Assert.Equal(Rect(0, 0, 60, 10), GetRect(document, "a"));
        Assert.Equal(Rect(60, 0, 10, 20), GetRect(document, "b"));
        Assert.Equal(Rect(0, 10, 30, 10), GetRect(document, "c"));
        Assert.Equal(Rect(30, 10, 30, 10), GetRect(document, "d"));
    }

    [Fact]
    public void ColumnSpans_AreDistributedInTheOrderOfTheirFirstColumn()
    {
        // The rows of the second table are swapped: the widths of the columns do not depend on their order
        const string FirstRow = "<tr><td colspan=2><div style='width: 200px'></div></td><td><div style='width: 50px'></div></td></tr>";
        const string SecondRow = "<tr><td><div style='width: 50px'></div></td><td colspan=2><div style='width: 400px'></div></td></tr>";
        var document = Parse($"<table>{FirstRow}{SecondRow}<tr><td id=a><td id=b><div style='width: 50px'></div><td id=c></table><table>{SecondRow}{FirstRow}<tr><td id=d><td id=e><div style='width: 50px'></div><td id=f></table>");
        Assert.Equal(100, GetRect(document, "a").Width);
        Assert.Equal(GetRect(document, "a").Width, GetRect(document, "d").Width);
        Assert.Equal(GetRect(document, "b").Width, GetRect(document, "e").Width);
        Assert.Equal(GetRect(document, "c").Width, GetRect(document, "f").Width);
    }

    [Fact]
    public void RowSpanZero_SpansTheRestOfTheRowGroup()
    {
        var document = Parse("""
            <table>
              <tbody>
                <tr><td id=a rowspan=0>X</td><td>X</td></tr>
                <tr><td>X</td></tr>
                <tr><td>X</td></tr>
              </tbody>
              <tbody><tr><td id=b>X</td><td>X</td></tr></tbody>
            </table>
            """);
        Assert.Equal(Rect(0, 0, 10, 30), GetRect(document, "a"));
        Assert.Equal(Rect(0, 30, 10, 10), GetRect(document, "b"));
    }

    [Theory]
    [InlineData("separate")]
    [InlineData("collapse")]
    public void RowSpanZero_RowsWithoutRowGroup_SpansTheRestOfTheTable(string borderCollapse)
    {
        const int RowCount = 4;
        for (var spanningRow = 0; spanningRow < RowCount; spanningRow++)
        {
            // (the HTML parser would add a row group)
            var document = Parse($"<table id=t style='border-collapse: {borderCollapse}'></table>");
            var table = document.GetElementById("t")!;
            for (var row = 0; row < RowCount; row++)
            {
                var tableRow = (Element)table.AppendChild(document.CreateElement("tr"));
                for (var column = 0; column < 2; column++)
                {
                    if (row > spanningRow && column == 0)
                        continue;

                    var cell = (HtmlTableCellElement)tableRow.AppendChild(document.CreateElement("td"));
                    cell.TextContent = "X";
                    if (row == spanningRow && column == 0)
                    {
                        cell.Id = "a";
                        cell.RowSpan = 0;
                    }
                }
            }

            Assert.Equal(Rect(0, spanningRow * 10, 10, (RowCount - spanningRow) * 10), GetRect(document, "a"));
            Assert.Equal(40, OffsetHeight(document, "t"));
        }
    }

    /// <summary>Returns the layout state of the table grid box of a table that is laid out.</summary>
    private static TableState GetTableState(Document document, string id)
    {
        var wrapper = (ContainerBox)document.GetLayoutEngine().BoxTree!.GetPrincipalBox(document.GetElementById(id)!)!;
        foreach (var child in wrapper.Children)
        {
            if (child is ContainerBox { Kind: ContainerBoxKind.TableGrid } grid)
                return Assert.IsType<TableState>(grid.LayoutState);
        }

        throw new InvalidOperationException("No table grid box");
    }

    [Fact]
    public void ColumnCount_IsLimited()
    {
        // The columns and the cells after the maximum number of columns: the spans are clamped, the cells that start after it are
        // in the last column and span one row
        var columns = string.Concat(Enumerable.Repeat("<col span=1000>", 11));
        var cells = string.Concat(Enumerable.Repeat("<td colspan=1000></td>", 11));
        var document = Parse($"<table id=t1>{columns}<tr><td id=a>X</td></tr></table><table id=t2><tr>{cells}<td id=b rowspan=2>X</td></tr><tr><td>X</td></tr></table>");
        Assert.Equal(10, GetRect(document, "a").Width);
        Assert.Equal(10, GetRect(document, "b").Height);

        var model = GetTableState(document, "t1").Model;
        Assert.Equal(TableGridModel.MaxColumns, model.Columns.Count);
        Assert.Equal(new[] { (9000, 1000), (10_000, 0), (0, 10_000) }, model.ColumnBoxes.TakeLast(3).Select(box => (box.StartColumn, box.ColumnCount)).ToArray()); // (the cols are in an implied colgroup)

        model = GetTableState(document, "t2").Model;
        Assert.Equal(TableGridModel.MaxColumns, model.Columns.Count);
        Assert.Equal(new[] { (9000, 1000, 1), (9999, 1, 1), (9999, 1, 1) }, model.Cells.Skip(9).Take(3).Select(cell => (cell.Column, cell.ColumnSpan, cell.RowSpan)).ToArray());
        Assert.Equal((0, 1), (model.Cells[^1].Column, model.Cells[^1].Row));
    }

    [Fact(Timeout = 60_000)]
    public async Task CollapsedBorders_LargeGridOfFewCells()
    {
        await Task.Yield();

        // A few cells that span many columns and many empty rows: the rows do not cost the columns of the table, and the borders of
        // a grid that is much larger than its cells are not resolved (the table and its cells have no border)
        var cells = string.Concat(Enumerable.Repeat("<td colspan=1000 style='border: 2px solid'></td>", 100));
        var rows = string.Concat(Enumerable.Repeat("<tr>", 20_000));
        var document = Parse($"<table id=t style='border-collapse: collapse; border: 4px solid'><tr>{cells}<td id=a>X</td>{rows}</table><table id=small style='border-collapse: collapse'><tr><td id=b style='border: 2px solid'>X</td></tr></table>");
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal(10, GetRect(document, "a").Width);
        Assert.Equal(12, GetRect(document, "b").Width);

        var state = GetTableState(document, "t");
        Assert.Equal(TableGridModel.MaxColumns, state.Model.Columns.Count);
        Assert.Equal(20_001, state.Model.Rows.Count);
        Assert.Equal(0, state.CollapsedBorders!.RowCount);
        Assert.Equal(0, state.CollapsedBorders.TableBorder.InlineStart);
    }

#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
    [Fact]
    public void CollapsedBorders_OfAGridLine_AreTheOnesOfItsSegments()
    {
        // The runs of segments give the same borders as an array of the segments
        const int SegmentCount = 24;
        var random = new Random(42);
        var document = Parse("<table id=t style='border-collapse: collapse'><tr><td>X<td>X<td>X</table>");
        document.GetLayoutEngine().EnsureLayout();
        var owners = GetTableState(document, "t").Model.Cells.Select(cell => cell.Box.Style).ToArray();
        for (var iteration = 0; iteration < 2000; iteration++)
        {
            var line = new TableCollapsedBorders.GridLine();
            var segments = new TableCollapsedBorders.Edge[SegmentCount];
            for (var i = 0; i < 30; i++)
            {
                var style = (BorderStyle)random.Next(0, 5);
                var edge = new TableCollapsedBorders.Edge
                {
                    Style = style,
                    Width = style is BorderStyle.None or BorderStyle.Hidden ? 0 : random.Next(1, 4),
                    Source = (TableCollapsedBorders.Source)random.Next(1, 7),
                    Owner = owners[random.Next(owners.Length)],
                    Side = (PhysicalSide)random.Next(0, 4),
                };
                var start = random.Next(0, SegmentCount + 1);
                var end = random.Next(0, SegmentCount + 1);
                line.Apply(start, end, edge);
                for (var segment = start; segment < end; segment++)
                {
                    if (style != BorderStyle.None && TableCollapsedBorders.Compare(edge, segments[segment]) > 0)
                    {
                        segments[segment] = edge;
                    }
                }

                for (var segment = 0; segment < SegmentCount; segment++)
                {
                    Assert.True(segments[segment].IsSame(line.Get(segment)), $"Segment {segment}, iteration {iteration}");
                }

                Assert.Equal(start < end ? segments[start..end].Max(segment => segment.Width) : 0, line.GetMaxWidth(start, end));
            }
        }
    }
#pragma warning restore CA5394

    [Fact]
    public void CollapsedBorders_TheMemoryDependsOnTheBoxesWithABorder()
    {
        // 10,000 columns and 104 rows (just below the limit of the slots): 100 MB for an array of the segments
        var document = Parse("<table id=t style='border-collapse: collapse; border: 1px solid'>" + string.Concat(Enumerable.Repeat("<col span=1000>", 10)) + "<tr><td id=a style='border: 3px solid'>X</td></tr>" + string.Concat(Enumerable.Repeat("<tr></tr>", 102)) + "</table>");
        document.GetLayoutEngine().EnsureLayout();
        var state = GetTableState(document, "t");
        Assert.Equal((103, 10_000), (state.CollapsedBorders!.RowCount, state.CollapsedBorders.ColumnCount));
        var grid = state.Model.Cells[0].Box.Parent!.Parent!.Parent!;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var borders = TableCollapsedBorders.Compute(grid, state.Model, WritingDirection.FromStyle(grid.Style.Layout));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1.5, borders.TableBorder.InlineStart);
        Assert.Equal(3, borders.GetInlineSegment(0, 1).Width);
        Assert.Equal(0, borders.GetInlineSegment(1, 1).Width);
        Assert.Equal(1, borders.GetBlockSegment(0, 9999).Width);
        Assert.True(allocated < 2_000_000, $"Allocated {allocated} bytes");
    }

    // Each cell is laid out to measure it, then in the height of its row when it differs: with twice the layouts at each level, 12
    // more levels would multiply the allocations by 4096. The printed documents and the ones with scroll markers do not keep the layouts
    // of a pass for the next ones
    [Theory]
    [InlineData("screen", "")]
    [InlineData("print", "")]
    [InlineData("scroll-markers", "")]
    [InlineData("quirks", "")]
    [InlineData("quirks", "height: 1000px } div { height: 50%")]
    [InlineData("screen", "height: 100%")]
    [InlineData("print", "height: 100%")]
    [InlineData("print", "border-collapse: collapse")]
    public void NestedTables_StretchedCells_AreLaidOutInPolynomialTime(string mode, string style)
    {
        Measure(4);
        var allocated = Measure(12);
        var allocatedDeeper = Measure(24);
        Assert.True(allocatedDeeper < allocated * 8, $"Allocated {allocated} bytes for 12 levels and {allocatedDeeper} bytes for 24 levels");

        // (work that allocates nothing must not be exponential either: this layout would not end)
        Measure(40);

        long Measure(int depth)
        {
            var html = $"<style>table {{ {style} }}</style>" + string.Concat(Enumerable.Range(0, depth).Select(i => $"<table><tr><td style='height: {(depth - i) * 20}px'></td><td><div>")) + "x";
            var document = Parse((mode == "scroll-markers" ? "<style>#s { overflow: auto; height: 10px; scroll-marker-group: after } #s div::scroll-marker { content: '' }</style><div id=s><div>x</div></div>" : "") + html, doctype: mode == "quirks" ? "" : "<!DOCTYPE html>");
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
    public void HeaderAndFooterGroupsAreReordered()
    {
        var document = Parse("<table><tfoot id=f><tr><td>F</td></tr></tfoot><tbody id=b><tr><td>B</td></tr></tbody><thead id=h><tr><td>H</td></tr></thead></table>");
        Assert.Equal(0, GetRect(document, "h").Y);
        Assert.Equal(10, GetRect(document, "b").Y);
        Assert.Equal(20, GetRect(document, "f").Y);
    }

    [Fact]
    public void VerticalAlign_InCells()
    {
        var document = Parse("""
            <table>
              <tr style='height: 50px'>
                <td id=top style='vertical-align: top'><span id=t>X</span></td>
                <td id=middle style='vertical-align: middle'><span id=m>X</span></td>
                <td style='vertical-align: bottom'><span id=b>X</span></td>
                <td style='vertical-align: baseline; font-size: 20px'><span id=big>X</span></td>
                <td style='vertical-align: baseline'><span id=small>X</span></td>
              </tr>
            </table>
            """);
        Assert.Equal(0, GetRect(document, "t").Y);
        Assert.Equal(20, GetRect(document, "m").Y);
        Assert.Equal(40, GetRect(document, "b").Y);

        // The baselines of the baseline-aligned cells are aligned (Ahem: the ascent is 0.8em)
        Assert.Equal(GetRect(document, "big").Y + 16, GetRect(document, "small").Y + 8);
    }

    [Fact]
    public void TableHeight_IsDistributedToTheRows()
    {
        var document = Parse("<table style='height: 100px'><tr id=a><td>X</td></tr><tr id=b><td>XX<br>XX<br>XX</td></tr></table>");

        // The rows grow in proportion to their heights
        Assert.Equal(25, GetRect(document, "a").Height);
        Assert.Equal(75, GetRect(document, "b").Height);
    }

    [Fact]
    public void CollapsingBorders_AreHalvedAndTheWidestWins()
    {
        var document = Parse("""
            <table id=t style='border-collapse: collapse; border: 4px solid'>
              <tr><td id=a style='border: 10px solid'>X</td><td id=b style='border: 2px solid'>X</td></tr>
            </table>
            """);

        // The table border is the half of the widest border of its sides, the border between the cells is the widest one
        var a = GetRect(document, "a");
        var b = GetRect(document, "b");
        Assert.Equal(5, a.X);
        Assert.Equal(5 + 10 + 5, a.Width);
        Assert.Equal(a.Right, b.X);
        Assert.Equal(5 + 10 + 2, b.Width);
        Assert.Equal(5 + 20 + 17 + 2, OffsetWidth(document, "t"));
    }

    [Fact]
    public void Captions_AreInTheTableWrapperBox()
    {
        var document = Parse("""
            <table id=t style='width: 100px; margin-left: 20px'>
              <caption id=top>X</caption>
              <caption id=bottom style='caption-side: bottom'>X</caption>
              <tr><td id=c>X</td></tr>
            </table>
            """);
        Assert.Equal(Rect(20, 0, 100, 10), GetRect(document, "top"));
        Assert.Equal(Rect(20, 10, 100, 10), GetRect(document, "c"));
        Assert.Equal(Rect(20, 20, 100, 10), GetRect(document, "bottom"));

        // The offset and client sizes of a table are the ones of its wrapper box (with its captions), as in the browsers
        Assert.Equal(30, OffsetHeight(document, "t"));
        Assert.Equal(30, ((Element)document.GetElementById("t")!).ClientHeight);
    }

    [Fact]
    public void WrapperAndGridBox_ShareTheStyleOfTheTable()
    {
        // The percentage width applies to the table grid box, relative to the containing block of the wrapper; the margins apply
        // to the wrapper; the borders and paddings to the grid box
        var document = Parse("<div style='width: 400px'><table id=t width=50% style='margin: 10px; border: 5px solid; padding: 3px'><tr><td>X</td></tr></table></div>");
        Assert.Equal(Rect(10, 10, 200, 26), GetRect(document, "t"));
        Assert.Equal("200px", GetComputed(document, "t", "width"));
        Assert.Equal("10px", GetComputed(document, "t", "margin-left"));
        Assert.Equal("3px", GetComputed(document, "t", "padding-left"));
    }

    [Fact]
    public void AutoMargins_CenterTheTable()
    {
        var document = Parse("<div style='width: 400px'><table id=t style='margin: 0 auto'><tr><td>XXXXXXXXXX</td></tr></table></div>");
        Assert.Equal(Rect(150, 0, 100, 10), GetRect(document, "t"));
    }

    [Fact]
    public void VisibilityCollapse_RemovesTheRow()
    {
        var document = Parse("<table id=t><tr><td>X</td></tr><tr style='visibility: collapse'><td>XXXX</td></tr><tr><td id=c>X</td></tr></table>");

        // The collapsed row does not take space; the columns keep its width
        Assert.Equal(20, OffsetHeight(document, "t"));
        Assert.Equal(Rect(0, 10, 40, 10), GetRect(document, "c"));
    }

    [Fact]
    public void ShrinkToFitContainer_UsesTheIntrinsicSizesOfTheTable()
    {
        var document = Parse("<div id=f style='float: left'><table><tr><td>XXX XXX</td><td style='width: 100px'></td></tr></table></div>");
        Assert.Equal(170, GetRect(document, "f").Width);
    }

    [Fact]
    public void InlineTable_IsAlignedByTheBaselineOfItsFirstRow()
    {
        var document = Parse("<div>X<table style='display: inline-table'><tr><td style='padding-top: 20px'><span id=s>X</span></td></tr><tr><td>X</td></tr></table></div>");
        Assert.Equal(20, GetRect(document, "s").Y);
    }

    [Fact]
    public void AbsolutelyPositionedBoxInAPositionedTable_IsRelativeToTheWrapperBox()
    {
        var document = Parse("<table style='position: relative'><caption>X</caption><tr><td>XXXX<div id=a style='position: absolute; top: 0; left: 0; width: 5px; height: 5px'></div></td></tr></table>");
        Assert.Equal(Rect(0, 0, 5, 5), GetRect(document, "a"));
    }

    [Fact]
    public void Quirks_CellHeightIsTheBorderBoxHeight()
    {
        // https://quirks.spec.whatwg.org/#the-table-cell-height-box-sizing-quirk
        var document = Parse("<table><tr><td id=c style='height: 30px; padding: 5px'>X</td></tr></table>", doctype: string.Empty);
        Assert.Equal(30, GetRect(document, "c").Height);
    }

    [Fact]
    public void Baseline_RowOfEmptyCells_IsTheBottomOfTheirContentBox()
    {
        // The baseline of an inline-table is the one of its first row: the bottom content edge of its cells without content
        var document = Parse("""
            <div id=c><span id=t style='display: inline-table'>
              <span style='display: table-row'><span style='display: table-cell; height: 48px'></span></span>
              <span style='display: table-row'><span style='display: table-cell; height: 48px'></span></span>
            </span></div>
            """);
        Assert.Equal(0, GetRect(document, "t").Y);
        Assert.Equal(96, GetRect(document, "t").Height);
        Assert.Equal(96, GetRect(document, "c").Height);
    }

    [Fact]
    public void Baseline_EmptyCellDoesNotMoveTheContentsOfTheOtherCells()
    {
        var document = Parse("""
            <table style='border-spacing: 0'><tr style='vertical-align: baseline'><td style='height: 30px; padding: 0'><span id=s>X</span></td><td style='height: 30px; padding: 0'></td></tr></table>
            """);
        Assert.Equal(0, GetRect(document, "s").Y);
    }

    [Fact]
    public void Overflow_ClipsAtThePaddingBoxOfTheGridBox()
    {
        // The rows are clipped inside the borders of the table: the table grid box clips, the wrapper box (and the captions) do not
        var document = Parse("<table id=t style='overflow: hidden; border: 5px solid; width: 50px; table-layout: fixed'><tr><td style='white-space: nowrap'>XXXXXXXXXX</td></tr></table>");
        var wrapper = document.GetLayoutEngine().GetFragments(document.GetElementById("t")!)[0];
        Assert.Equal((OverflowKind.Visible, OverflowKind.Visible), ScrollContainers.GetUsedOverflow(wrapper.Box));
        var grid = wrapper.Children.OfType<BoxFragment>().Single(child => child.Box.Kind == ContainerBoxKind.TableGrid);
        Assert.Equal((OverflowKind.Clip, OverflowKind.Clip), ScrollContainers.GetUsedOverflow(grid.Box));
        Assert.Equal(new PhysicalRect(5, 5, 40, grid.Size.Height - 10), grid.OverflowClipRect);
    }

    [Fact]
    public void Cell_SpecifiedHeightIsAMinimumWhateverItsOverflow()
    {
        var document = Parse("<table><tr><td id=c style='height: 20px; overflow: hidden'><div style='height: 300px'></div></td></tr></table>");
        Assert.Equal(300, GetRect(document, "c").Height);
    }

    [Fact]
    public void Cell_PercentageHeightOfAScrollContainer_IsZeroInARestrictedCellOnly()
    {
        // https://drafts.csswg.org/css-tables-3/#row-layout: in the first layout of a cell, 0px for a scroll container; as in the
        // browsers, only when the block size of the cell is restricted (here, by the height of the table)
        var document = Parse("""
            <div style='display: table'><div id=a style='overflow: auto; height: 100%'><div style='width: 100px; height: 100px'></div></div></div>
            <div style='display: table; height: 50px'><div id=b style='overflow: auto; height: 100%'><div style='width: 100px; height: 100px'></div></div></div>
            """);
        Assert.Equal(100, GetRect(document, "a").Height);
        Assert.Equal(50, GetRect(document, "b").Height);
    }

    [Fact]
    public void Cell_PercentagePaddings_ResolveAgainstTheColumnsAndTheSpacingBetweenThem()
    {
        // The columns are 110px and 100px wide, separated by 10px: 50% of 220px + 10px
        var document = Parse("<table style='border-spacing: 10px 0'><tr><td style='padding-left: calc(50% + 10px)'><div id=d style='width: 100px; height: 10px'></div></td><td><div style='width: 100px; height: 10px'></div></td></tr></table>");
        Assert.Equal(130, GetRect(document, "d").X);
    }

    [Fact]
    public void Cell_PercentagesOfTheChildren_TableWhoseHeightDoesNotResolve()
    {
        // The percentage height of the table behaves as auto: the cell is not "considered to have its height specified explicitly"
        var document = Parse("<div style='display: table; height: 100%; width: 100px'><div id=a style='height: 50%'><div style='height: 100px'></div></div></div>");
        Assert.Equal(100, GetRect(document, "a").Height);
    }

    [Theory]
    [InlineData("end", 0)]
    [InlineData("unsafe end", -30)]
    [InlineData("unsafe center", -15)]
    public void Cell_AlignContent_OverflowingContents(string alignment, double y)
    {
        // The collapsed row makes the cell (30px) shorter than its contents (60px): only an unsafe alignment moves them
        var document = Parse($"<table><tr style='height: 30px'><td rowspan=2 style='align-content: {alignment}'><div id=a style='width: 10px; height: 60px'></div></td></tr><tr style='visibility: collapse; height: 30px'></tr></table>");
        Assert.Equal(y, GetRect(document, "a").Y);
    }

    [Fact]
    public void OverflowClip_ClipsTheAbsolutelyPositionedChildren()
    {
        // The table grid box takes the overflow of the table: it also clips the absolutely positioned children of the table,
        // which are not scrollable overflow of the scroll container
        var document = Parse("<div id=s style='overflow: auto; height: 100px'><div style='display: table; position: relative; overflow: clip; width: 50px; height: 50px'><div style='position: absolute; width: 10px; height: 1000px'></div></div></div>");
        Assert.Equal(100, document.GetElementById("s")!.ScrollHeight);
    }

    [Theory]
    [InlineData("min-width: fit-content(120px)", 120)]
    [InlineData("min-width: fit-content(120px); max-width: max-content", 120)]
    [InlineData("min-width: fit-content(120px); max-width: min-content", 120)]
    [InlineData("min-width: fit-content(20px); max-width: max-content", 50)]
    [InlineData("min-width: fit-content(500px); max-width: max-content", 150)]
    public void Cell_MinWidthFitContentFunction(string style, double width)
    {
        // The min-content width of the cell is 50px and its max-content width is 150px
        const string Item = "<span style='display: inline-block; width: 50px; height: 10px'></span>";
        var document = Parse($"<table style='width: 0; font-size: 0'><tr><td id=d style='{style}'>{Item} {Item} {Item}</td></tr></table>");
        Assert.Equal(width, GetRect(document, "d").Width);
    }
}
