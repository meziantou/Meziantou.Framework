using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>
/// The fragmentation of the parallel flows (https://drafts.csswg.org/css-break-3/#parallel-flows): the items of the flex
/// containers (https://drafts.csswg.org/css-flexbox-1/#pagination), of the grids (https://drafts.csswg.org/css-grid-2/#pagination)
/// and the cells of the table rows break independently in the columns of a multi-column container.
/// </summary>
public sealed class ParallelFlowFragmentationTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses the content of a multi-column container of two columns of 50px by 100px filled sequentially, at the origin of a 800x600 viewport.</summary>
    private Document Parse(string html, string multicolStyle = "")
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => $"<!DOCTYPE html><style>body {{ margin: 0; font: 10px/1 Ahem; orphans: 1; widows: 1 }} table {{ border-spacing: 0 }} td {{ padding: 0 }}</style><div style='columns: 2; column-gap: 0; column-fill: auto; width: 100px; height: 100px; {multicolStyle}'>{html}</div>");
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static PhysicalRect Rect(double x, double y, double width, double height) => new(x, y, width, height);

    private static List<PhysicalRect> GetClientRects(Document document, string id)
        => [.. document.GetElementById(id)!.GetClientRects().Select(rect => new PhysicalRect(rect.X, rect.Y, rect.Width, rect.Height))];

    [Fact]
    public void FlexRow_ItemsBreakIndependently()
    {
        // The second child of the first item does not fit: it is pushed to the next column, while the second item breaks at the end of the column
        var document = Parse("""
            <div id=flex style='display: flex'>
              <div id=a style='width: 25px'><div id=a1 style='contain: size; height: 80px'></div><div id=a2 style='contain: size; height: 30px'></div></div>
              <div id=b style='width: 25px; height: 200px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 25, 80)], GetClientRects(document, "a1"));
        Assert.Equal([Rect(50, 0, 25, 30)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(25, 0, 25, 100), Rect(75, 0, 25, 100)], GetClientRects(document, "b"));

        // The fragment of the first item extends to the end of the column, and the item is stretched to the line in the next one
        Assert.Equal([Rect(0, 0, 25, 100), Rect(50, 0, 25, 100)], GetClientRects(document, "a"));
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 100)], GetClientRects(document, "flex"));
    }

    [Fact]
    public void FlexRow_ItemThatGrowsPushesTheContentAfterTheLine()
    {
        // The item is 110px tall; its second child is pushed to the next column, so the item ends 30px after the break and the
        // line grows: the block after the container follows it
        var document = Parse("""
            <div id=flex style='display: flex'>
              <div id=a style='width: 50px'><div style='contain: size; height: 80px'></div><div id=a2 style='contain: size; height: 30px'></div></div>
            </div>
            <div id=after style='height: 20px'></div>
            """);
        Assert.Equal([Rect(50, 0, 50, 30)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 30)], GetClientRects(document, "a"));
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 30)], GetClientRects(document, "flex"));
        Assert.Equal([Rect(50, 30, 50, 20)], GetClientRects(document, "after"));
    }

    [Fact]
    public void FlexRow_ItemWithDefiniteBlockSizeDoesNotGrow()
    {
        // The contents of the item are pushed, but its block size is specified: it ends 10px after the break, and its contents overflow it
        var document = Parse("""
            <div id=flex style='display: flex'>
              <div id=a style='width: 50px; height: 110px'><div style='contain: size; height: 80px'></div><div id=a2 style='contain: size; height: 30px'></div></div>
            </div>
            <div id=after style='height: 20px'></div>
            """);
        Assert.Equal([Rect(50, 0, 50, 30)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 10)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 10, 50, 20)], GetClientRects(document, "after"));
    }

    [Fact]
    public void FlexRow_LineIsPushedWhenAnItemAvoidsBreaks()
    {
        // A break inside the line would break the second item: the break before the container violates no rule
        var document = Parse("""
            <div style='height: 20px'></div>
            <div id=flex style='display: flex'>
              <div style='width: 25px; height: 100px'></div>
              <div id=b style='width: 25px; break-inside: avoid'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 0, 50, 100)], GetClientRects(document, "flex"));
        Assert.Equal([Rect(75, 0, 25, 100)], GetClientRects(document, "b"));
    }

    [Fact]
    public void FlexRow_MonolithicItemIsPushedWithoutItsLine()
    {
        // The second item is aligned at the end of the line and does not fit in the first column: it is pushed to the next one,
        // the first item is broken at the end of the column
        var document = Parse("""
            <div id=flex style='display: flex; height: 150px'>
              <div id=a style='width: 25px'></div>
              <div id=b style='width: 25px; height: 80px; contain: size; align-self: end'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 25, 100), Rect(50, 0, 25, 50)], GetClientRects(document, "a"));
        Assert.Equal([Rect(75, 0, 25, 80)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "flex"));
    }

    [Fact]
    public void FlexColumn_GapDisappearsAtTheBreakButNotTheMargins()
    {
        // The gap that coincides with the break disappears; the margin of the item after the break is preserved
        var document = Parse("""
            <div style='display: flex; flex-direction: column; gap: 10px'>
              <div style='height: 95px'></div>
              <div id=b style='height: 20px'></div>
              <div id=c style='height: 20px; margin-top: 5px'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 0, 50, 20)], GetClientRects(document, "b"));
        Assert.Equal([Rect(50, 35, 50, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void FlexColumn_ForcedBreakInsideAnItemWithDefiniteBlockSize()
    {
        // The item fills the first column (its block size is specified); its contents after the forced break and the next item are in the next column
        var document = Parse("""
            <div style='display: flex; flex-direction: column'>
              <div id=a style='height: 100px'><div style='height: 50px'></div><div id=a2 style='height: 10px; break-before: column'></div></div>
              <div id=b style='height: 50px; margin-top: 10px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 0)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 50, 10)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(50, 10, 50, 50)], GetClientRects(document, "b"));
    }

    [Fact]
    public void Grid_RowGrowsWithItsItemAndShiftsTheNextRows()
    {
        // The forced break in the first item pushes its second child to the next column: the row ends after it, and the second row follows
        var document = Parse("""
            <div id=grid style='display: grid'>
              <div id=a><div style='height: 30px'></div><div id=a2 style='height: 50px; break-before: column'></div></div>
              <div id=b style='height: 40px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 50, 50)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(50, 50, 50, 40)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 90)], GetClientRects(document, "grid"));
    }

    [Fact]
    public void Grid_ItemsOfARowBreakIndependently()
    {
        var document = Parse("""
            <div style='display: grid; grid-template-columns: 25px 25px'>
              <div id=a><div style='contain: size; height: 70px'></div><div id=a2 style='contain: size; height: 60px'></div></div>
              <div id=b style='height: 130px'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 0, 25, 60)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(25, 0, 25, 100), Rect(75, 0, 25, 30)], GetClientRects(document, "b"));
    }

    [Fact]
    public void Table_CellsOfARowBreakIndependently()
    {
        // The forced break in the cell of the first row pushes its second child to the next column, where the second row follows it
        var document = Parse("""
            <table id=table>
              <tr><td><div style='height: 10px; width: 50px'></div><div id=a2 style='height: 10px; break-before: column'></div></td></tr>
              <tr><td id=b><div style='height: 90px'></div></td></tr>
            </table>
            """);
        Assert.Equal([Rect(50, 0, 50, 10)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(50, 10, 50, 90)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 100)], GetClientRects(document, "table"));
    }

    [Fact]
    public void Table_MonolithicOverflowOfACellTakesNoBlockSizeInTheNextColumn()
    {
        // The monolithic child overflows the first column by 30px, and the child after it starts the second column: the cell is
        // 200px tall once fragmented, as its row, so the percentage of the other cell resolves against 200px
        var document = Parse("""
            <div id=table style='display: table; width: 100%; height: 200px'>
              <div style='display: table-cell; width: 50%'><div id=a style='height: 100%'></div></div>
              <div id=b style='display: table-cell; width: 50%'><div style='contain: size; height: 130px'></div><div id=b2 style='height: 100px'></div></div>
            </div>
            """);
        Assert.Equal([Rect(75, 0, 25, 100)], GetClientRects(document, "b2"));
        Assert.Equal([Rect(0, 0, 25, 100), Rect(50, 0, 25, 100)], GetClientRects(document, "a"));

        // (as in Blink, the first fragments extend over the monolithic overflow)
        Assert.Equal([Rect(25, 0, 25, 130), Rect(75, 0, 25, 100)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 0, 50, 130), Rect(50, 0, 50, 100)], GetClientRects(document, "table"));
    }

    [Fact]
    public void Table_CellEncompassesTheMonolithicContentsAfterTheOverflowOfThePreviousColumn()
    {
        // The row is measured without the 30px that overflow the first column: the cell still encompasses its contents in the
        // second column, as its table
        var document = Parse("""
            <div id=table style='display: table; width: 100%'>
              <div id=b style='display: table-cell'><div style='contain: size; height: 130px'></div><div id=b2 style='contain: size; height: 130px'></div></div>
            </div>
            <div id=after style='height: 10px'></div>
            """);
        Assert.Equal([Rect(50, 0, 50, 130)], GetClientRects(document, "b2"));
        Assert.Equal([Rect(0, 0, 50, 130), Rect(50, 0, 50, 130)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 0, 50, 130), Rect(50, 0, 50, 130)], GetClientRects(document, "table"));
        Assert.Equal([Rect(100, 0, 50, 10)], GetClientRects(document, "after"));
    }

    [Fact]
    public void ForcedBreak_IsHonoredWhenTheContentFitsInTheColumn()
    {
        var document = Parse("<div style='height: 20px'></div><div id=b style='height: 20px; break-before: column'></div>");
        Assert.Equal([Rect(50, 0, 50, 20)], GetClientRects(document, "b"));
    }

    [Fact]
    public void BreakBeforeAvoid_IsNotBypassedByTheEndOfThePreviousBox()
    {
        // The break between the second and third boxes is avoided: the columns break between the first and second ones
        var document = Parse("""
            <div style='height: 50px'></div>
            <div id=b style='height: 50px'></div>
            <div id=c style='height: 60px; break-before: avoid'></div>
            """);
        Assert.Equal([Rect(50, 0, 50, 50)], GetClientRects(document, "b"));
        Assert.Equal([Rect(50, 50, 50, 50), Rect(100, 0, 50, 10)], GetClientRects(document, "c"));
    }

    [Fact]
    public void AbsolutelyPositionedChild_IsPlacedInTheExtendedFragmentOfItsContainingBlock()
    {
        // The second line is pushed to the next column; the first fragment of the container extends to the end of the column, and
        // contains the absolutely positioned box
        var document = Parse("""
            <div id=flex style='display: flex; flex-wrap: wrap; position: relative'>
              <div style='width: 50px; height: 20px'></div>
              <div style='width: 50px; height: 100px; break-inside: avoid'></div>
              <div id=abs style='position: absolute; top: 20px; width: 50px; height: 80px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 20, 50, 80)], GetClientRects(document, "abs"));
    }

    [Fact]
    public void DefiniteBox_ContentsThatOverflowAreAParallelFlow()
    {
        // The contents of the box overflow it and are broken at the end of the column; the block after the box follows its
        // block-end edge in the first column (its margin is truncated: it starts the second column)
        var document = Parse("""
            <div id=box style='height: 70px'><div id=tall style='height: 150px'></div></div>
            <div id=after style='margin-top: 60px; height: 50px'></div>
            """);
        Assert.Equal([Rect(0, 0, 50, 70), Rect(50, 0, 50, 0)], GetClientRects(document, "box"));
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "tall"));
        Assert.Equal([Rect(50, 0, 50, 50)], GetClientRects(document, "after"));
    }

    [Fact]
    public void DefiniteBox_UsesTheBlockSizeOfTheFragmentainersItIsBrokenBy()
    {
        // The second child is pushed to the next column: the box still uses the 60px that remain in the first column, and has
        // 90px left in the second one (not the 120px that follow the break in the strip)
        var document = Parse("""
            <div style='height: 40px'></div>
            <div id=box style='height: 150px'><div style='contain: size; height: 30px'></div><div id=b style='contain: size; height: 50px'></div></div>
            <div id=after style='height: 10px'></div>
            """);
        Assert.Equal([Rect(50, 0, 50, 50)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 40, 50, 60), Rect(50, 0, 50, 90)], GetClientRects(document, "box"));
        Assert.Equal([Rect(50, 90, 50, 10)], GetClientRects(document, "after"));
    }

    [Fact]
    public void DefiniteBox_ThatFitsKeepsItsFirstMonolithicContent()
    {
        // https://github.com/w3c/csswg-drafts/issues/6056: the box fits in the first column, so its first monolithic child is
        // placed with it (it overflows the column) instead of pushing the box; the second child is in the next column
        var document = Parse("""
            <div style='height: 50px'></div>
            <div id=box style='height: 25px'><div id=a style='contain: size; height: 80px'></div><div id=b style='contain: size; height: 40px'></div></div>
            """);
        Assert.Equal([Rect(0, 50, 50, 80)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 50, 40)], GetClientRects(document, "b"));
        Assert.Equal(Rect(0, 50, 50, 25), GetClientRects(document, "box")[0]);
    }

    [Fact]
    public void TrailingMarginOfTheLastChild_IsTruncatedAtTheBreak()
    {
        // The margin of the child crosses the end of the column: the box ends there, and the next block starts the second column
        var document = Parse("""
            <div id=root style='display: flow-root'><div style='height: 70px; margin-bottom: 50px'></div></div>
            <div id=after style='height: 20px'></div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100)], GetClientRects(document, "root"));
        Assert.Equal([Rect(50, 0, 50, 20)], GetClientRects(document, "after"));
    }

    [Fact]
    public void BoxWithoutBlockSize_AtTheEndOfAColumnStaysInIt()
    {
        var document = Parse("""
            <div style='height: 100px'></div>
            <div id=empty></div>
            <div id=after style='contain: size; height: 20px'></div>
            """);
        Assert.Equal([Rect(0, 100, 50, 0)], GetClientRects(document, "empty"));
        Assert.Equal([Rect(50, 0, 50, 20)], GetClientRects(document, "after"));
    }

    [Fact]
    public void ForcedBreak_AfterABoxWithoutBlockSizeAtTheStartIsTaken()
    {
        // A class A break point: the break is taken although the first column has no content...
        var document = Parse("<div style='break-after: column'></div><div id=b style='height: 20px'></div>");
        Assert.Equal([Rect(50, 0, 50, 20)], GetClientRects(document, "b"));

        // ... but not before the first child of a box
        document = Parse("<div><div id=b style='height: 20px; break-before: column'></div></div>");
        Assert.Equal([Rect(0, 0, 50, 20)], GetClientRects(document, "b"));

        // ... also in a box of a definite block size at the start of the column, whose contents are a parallel flow
        document = Parse("<div style='height: 50px'><div style='break-after: column'></div><div id=b style='height: 20px'></div></div>");
        Assert.Equal([Rect(50, 0, 50, 20)], GetClientRects(document, "b"));
    }

    [Fact]
    public void NegativeMargin_AfterABrokenSiblingStaysInItsFragmentainer()
    {
        // The second box follows the end of the first one, which is in the second column: it is there, above the column
        var document = Parse("""
            <div style='height: 120px'></div>
            <div id=b style='margin-top: -50px; height: 20px'></div>
            """);
        Assert.Equal([Rect(50, -30, 50, 20)], GetClientRects(document, "b"));
    }

    [Fact]
    public void AbsolutelyPositionedBox_IsPlacedInTheSequenceOfTheColumns()
    {
        // The box is 250px below its containing block: in the third column (a new column), and it continues in a fourth one
        var document = Parse("""
            <div style='position: relative'><div id=abs style='position: absolute; top: 250px; width: 50px; height: 100px'></div></div>
            """);
        Assert.Equal([Rect(100, 50, 50, 50), Rect(150, 0, 50, 50)], GetClientRects(document, "abs"));
    }

    [Fact]
    public void AbsolutelyPositionedBox_DoesNotChangeTheBreaksOfTheInFlowContent()
    {
        var document = Parse("""
            <div style='position: relative'>
              <div id=a style='height: 80px'></div>
              <div id=abs style='position: absolute; top: 0; width: 50px; height: 150px'><div style='height: 90px'></div><div id=inner style='contain: size; height: 20px'></div></div>
              <div id=b style='contain: size; height: 40px'></div>
            </div>
            """);

        // The in-flow content breaks before its second box; the box breaks at the end of the first column, with its own content
        Assert.Equal([Rect(50, 0, 50, 40)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "abs"));
        Assert.Equal([Rect(50, 0, 50, 20)], GetClientRects(document, "inner"));
    }

    [Fact]
    public void AbsolutelyPositionedBox_AtTheBlockEndOfABrokenContainingBlock()
    {
        // The containing block is 100px tall in the first column (its second child is pushed) and 40px in the second one: the
        // box is at the end of these fragments stitched together
        var document = Parse("""
            <div style='position: relative'>
              <div style='contain: size; height: 70px'></div>
              <div style='contain: size; height: 40px'></div>
              <div id=abs style='position: absolute; bottom: 0; width: 50px; height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 20, 50, 20)], GetClientRects(document, "abs"));
    }

    [Fact]
    public void AbsolutelyPositionedBoxes_AreContentOfTheBalancedColumns()
    {
        // The box of 200px is balanced in the two columns, which have no in-flow content
        var document = Parse("<div style='position: relative'><div id=abs style='position: absolute; width: 50px; height: 200px'></div></div>", multicolStyle: "column-fill: balance; height: auto");
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 100)], GetClientRects(document, "abs"));
    }

    [Fact]
    public void ColumnFillAuto_WithoutBlockSizeFillsTheFirstColumn()
    {
        var document = Parse("<div id=a style='height: 150px'></div>", multicolStyle: "height: auto");
        Assert.Equal([Rect(0, 0, 50, 150)], GetClientRects(document, "a"));
    }

    [Fact]
    public void FlexColumn_ItemsAlignedToTheEndBreakInTheSpaceBeforeThem()
    {
        // The space before the items of a container with a definite block size breaks anywhere; the container uses the block
        // size of the columns
        var document = Parse("""
            <div id=flex style='display: flex; flex-direction: column; justify-content: flex-end; height: 150px'>
              <div id=item style='contain: size; height: 30px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "flex"));
        Assert.Equal([Rect(50, 20, 50, 30)], GetClientRects(document, "item"));
    }

    [Fact]
    public void BoxThatStartsAfterTheEndOfTheColumnIsPushed()
    {
        // The block-start margin of the first box does not fit in the column: as in Blink, the box is pushed to the next column
        // and the margin is truncated
        var document = Parse("<div id=a style='margin-top: 150px; height: 50px'></div>");
        Assert.Equal([Rect(50, 0, 50, 50)], GetClientRects(document, "a"));
    }

    [Fact]
    public void FlexColumn_MarginAfterAForcedBreakIsPreserved()
    {
        // The margin after the forced break fills the second column: the item, which starts at its end, is pushed to the third one
        var document = Parse("""
            <div style='display: flex; flex-direction: column'>
              <div id=a style='height: 50px'></div>
              <div id=b style='height: 50px; margin-top: 100px; break-before: column'></div>
              <div id=c style='height: 20px; margin-top: 10px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 50)], GetClientRects(document, "a"));
        Assert.Equal([Rect(100, 0, 50, 50)], GetClientRects(document, "b"));
        Assert.Equal([Rect(100, 60, 50, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void FlexColumn_ForcedBreakBeforeAnItemThatOverlapsThePreviousOne()
    {
        // The second item overlaps the first one (a negative margin): after the forced break, it starts the column after the one
        // where the first item ends, at the offset its margin gives it
        var document = Parse("""
            <div style='display: flex; flex-direction: column'>
              <div id=a style='height: 150px'></div>
              <div id=b style='height: 100px; margin-top: -150px; break-before: column'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "a"));
        Assert.Equal([Rect(100, -150, 50, 100)], GetClientRects(document, "b"));
    }

    [Fact]
    public void FlexColumn_GapAtAForcedBreakDisappears()
    {
        var document = Parse("""
            <div style='display: flex; flex-direction: column; row-gap: 10px'>
              <div id=a style='height: 100px'></div>
              <div id=b style='height: 90px; break-before: column'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 50, 90)], GetClientRects(document, "b"));
    }

    [Fact]
    public void FlexColumn_ItemEncompassesItsContents()
    {
        // The item is 10px tall in the container (its flex basis); it cannot shrink and its block size is automatic: as in Blink,
        // it is as tall as its contents once fragmented
        var document = Parse("""
            <div style='display: flex; flex-direction: column'>
              <div id=a style='flex-basis: 10px; min-height: 10px'><div style='contain: size; height: 80px'></div><div id=a2 style='contain: size; height: 60px'></div></div>
            </div>
            <div id=after style='height: 10px'></div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 60)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 50, 60)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(50, 60, 50, 10)], GetClientRects(document, "after"));
    }

    [Fact]
    public void FlexColumnMultiLine_BreakValuesOfTheFirstItemsOfTheLinesArePropagated()
    {
        // The forced break before the first item of the second line is a forced break before the container
        var document = Parse("""
            <div style='height: 50px'></div>
            <div id=flex style='display: flex; flex-direction: column; flex-wrap: wrap; height: 50px'>
              <div style='width: 10px; height: 50px'></div>
              <div id=b style='width: 10px; height: 50px; break-before: column'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 0, 50, 50)], GetClientRects(document, "flex"));
        Assert.Equal([Rect(75, 0, 10, 50)], GetClientRects(document, "b"));
    }

    [Fact]
    public void FlexColumnMultiLine_ForcedBreakBeforeTheFirstItemOfALineSeparatedByItsMargin()
    {
        // The first item of the second line is separated from the start of the line by its margin: the forced break is taken,
        // the margin fills the second column, and the item is pushed to the third one
        var document = Parse("""
            <div style='display: flex; flex-direction: column; flex-wrap: wrap; height: 150px'>
              <div id=a style='width: 10px; height: 150px'></div>
              <div id=b style='width: 10px; height: 50px; margin-top: 100px; break-before: column'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 10, 100), Rect(50, 0, 10, 50)], GetClientRects(document, "a"));
        Assert.Equal([Rect(125, 0, 10, 50)], GetClientRects(document, "b"));
    }

    [Fact]
    public void Grid_RowWithAFixedSizeDoesNotGrow()
    {
        // The row has a fixed track sizing function: as in Blink, the stretched item does not grow when its contents are pushed
        // by the break; they overflow it in the next column
        var document = Parse("""
            <div id=grid style='display: grid; grid-template-rows: 150px'>
              <div id=a><div style='contain: size; height: 80px'></div><div id=a2 style='contain: size; height: 80px'></div></div>
            </div>
            <div id=after style='height: 10px'></div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 50, 80)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(50, 50, 50, 10)], GetClientRects(document, "after"));
    }

    [Fact]
    public void Grid_RowAfterASpannedGapThatDisappearsStartsAtTheBreak()
    {
        // The column ends in the gap between the two rows, which the first item spans across: the gap disappears, and, as in
        // Blink, the second row starts at the break (its stretched item grows by the rest of the gap)
        var document = Parse("""
            <div style='display: grid; grid-template-columns: 25px 25px; grid-template-rows: 90px 30px; row-gap: 20px'>
              <div style='grid-row: 1 / 3'></div>
              <div id=b style='grid-column: 2; grid-row: 2'></div>
            </div>
            """);
        Assert.Equal([Rect(75, 0, 25, 40)], GetClientRects(document, "b"));
    }

    [Fact]
    public void Grid_SubgridIsShorterWhenAGapOfItsRowsDisappears()
    {
        // The gap between the second and the third rows of the subgrid disappears at the break: its third row starts the second
        // column, and, as in Blink, the subgrid ends with it; the item of the parent in the third row starts at the break
        var document = Parse("""
            <div style='display: grid; grid-template-columns: 25px 25px; grid-template-rows: 40px 40px 40px; row-gap: 20px'>
              <div id=subgrid style='display: grid; grid-template-rows: subgrid; grid-row: 1 / 4'><div id=s3 style='grid-row: 3'></div></div>
              <div id=c style='grid-column: 2; grid-row: 3'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 25, 100), Rect(50, 0, 25, 40)], GetClientRects(document, "subgrid"));
        Assert.Equal([Rect(50, 0, 25, 40)], GetClientRects(document, "s3"));
        Assert.Equal([Rect(75, 0, 25, 60)], GetClientRects(document, "c"));
    }

    [Fact]
    public void GridLanes_PushedItemIsPlacedAgainInTheNextFragmentainer()
    {
        // The third item cannot be broken and does not fit in the first column: it is pushed, and its track is closed (the fourth
        // item is placed in the other track); the pushed item is placed again in the next column, in its first track
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-columns: 25px 25px'>
              <div id=a style='height: 60px'></div>
              <div id=b style='height: 30px'></div>
              <div id=c style='height: 80px; break-inside: avoid'></div>
              <div id=d style='height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 60, 25, 20)], GetClientRects(document, "d"));
        Assert.Equal([Rect(50, 0, 25, 80)], GetClientRects(document, "c"));
    }

    [Fact]
    public void GridLanes_BrokenItemClosesItsTrack()
    {
        // The third item is broken at the end of the first column: the rest of it starts its track in the next column, where the
        // fourth item, which cannot be broken, is placed in the other track
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-columns: 25px 25px'>
              <div id=a style='height: 90px'></div>
              <div id=b style='height: 40px'></div>
              <div id=c style='height: 70px'></div>
              <div id=d style='height: 20px; break-inside: avoid'></div>
            </div>
            """);
        Assert.Equal([Rect(25, 40, 25, 60), Rect(75, 0, 25, 10)], GetClientRects(document, "c"));
        Assert.Equal([Rect(50, 0, 25, 20)], GetClientRects(document, "d"));
    }

    [Fact]
    public void GridLanes_AvoidedBreakMovesToAnEarlierBreak()
    {
        // The third item cannot be broken and does not fit in the first column, but the break before it is avoided: the break moves
        // before the second item, which is pushed with it (https://drafts.csswg.org/css-break-3/#breaking-rules); the other lane is
        // fragmented independently
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-columns: 25px 25px'>
              <div id=a style='grid-column: 1; height: 20px'></div>
              <div id=b style='grid-column: 1; height: 40px; break-inside: avoid'></div>
              <div id=c style='grid-column: 1; height: 60px; break-inside: avoid; break-before: avoid'></div>
              <div id=d style='grid-column: 2; height: 150px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 25, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 25, 40)], GetClientRects(document, "b"));
        Assert.Equal([Rect(50, 40, 25, 60)], GetClientRects(document, "c"));
        Assert.Equal([Rect(25, 0, 25, 100), Rect(75, 0, 25, 50)], GetClientRects(document, "d"));
    }

    [Fact]
    public void GridLanes_AvoidedBreakMovesToAnEarlierBreakInAResumedContainer()
    {
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-columns: 25px 25px'>
              <div id=a style='grid-column: 1; height: 120px; break-inside: avoid'></div>
              <div id=b style='grid-column: 1; height: 20px; break-inside: avoid'></div>
              <div id=c style='grid-column: 1; height: 40px; break-inside: avoid'></div>
              <div id=d style='grid-column: 1; height: 60px; break-inside: avoid; break-before: avoid'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 25, 100), Rect(50, 0, 25, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 20, 25, 20)], GetClientRects(document, "b"));
        Assert.Equal([Rect(100, 0, 25, 40)], GetClientRects(document, "c"));
        Assert.Equal([Rect(100, 40, 25, 60)], GetClientRects(document, "d"));
    }

    [Fact]
    public void RowGridLanes_TheGapAtABreakDisappears()
    {
        // WPT css/css-gaps/grid-lanes/fragmentation/row-gap-decorations-fragmentation-002.html: the gap between the lanes (rows) at the
        // break before the second row disappears, so the second row starts the second column
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-rows: 90px 40px; row-gap: 20px'>
              <div id=a style='grid-row: 1; width: 20px'></div>
              <div id=b style='grid-row: 2; width: 20px; break-inside: avoid'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 20, 90)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 20, 40)], GetClientRects(document, "b"));
    }

    [Fact]
    public void RowGridLanes_ForcedBreakBeforeAnItemIsPropagatedToItsRow()
    {
        // WPT css/css-gaps/grid-lanes/fragmentation/row-gap-decorations-fragmentation-003.html: the break-before of the second item
        // of the second row is a forced break before the row
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-rows: 20px 20px; row-gap: 10px'>
              <div id=a style='grid-row: 1; width: 20px'></div>
              <div id=b style='grid-row: 2; width: 20px'></div>
              <div id=c style='grid-row: 2; width: 20px; break-before: column'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 20, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 20, 20)], GetClientRects(document, "b"));
        Assert.Equal([Rect(70, 0, 20, 20)], GetClientRects(document, "c"));
    }

    [Fact(DisableParallelization = true)]
    public void RowGridLanes_ManyItems_AreFragmentedInLinearTime()
    {
        // The break values of the items are combined per row once, not for each break between two items of different rows
        const int Count = 6_000;
        var html = new System.Text.StringBuilder($"<div style='display: grid-lanes; grid-template-rows: repeat({Count}, 0px) 20px'>");
        for (var i = 1; i <= Count; i++)
        {
            html.Append("<div style='width: 10px; grid-row: ").Append(i).Append("'></div>");
        }

        html.Append("<div id=c style='width: 20px; break-before: column; grid-row: ").Append(Count + 1).Append("'></div></div>");
        var rects = CpuTimeBudget.Run("Fragmenting a row grid-lanes container with many items", TimeSpan.FromSeconds(10), () => GetClientRects(Parse(html.ToString()), "c"));
        Assert.Equal([Rect(50, 0, 20, 20)], rects);
    }

    [Fact(DisableParallelization = true)]
    public void FlexColumnMultiLine_ManyItemsAndLines_AreFragmentedInLinearTime()
    {
        // The items of a line are sorted without searching their indexes, and the lines without searching theirs
        const int Count = 20_000;
        var html = new System.Text.StringBuilder("<div style='display: flex; flex-direction: column; flex-wrap: wrap; height: 50px'>");
        html.Insert(html.Length, "<div style='width: 0; height: 0'></div>", Count);
        html.Insert(html.Length, "<div style='width: 0; height: 50px'></div>", Count);
        html.Append("<div id=b style='width: 10px; height: 50px; break-before: column'></div></div>");
        var rects = CpuTimeBudget.Run("Fragmenting a multi-line column flex container with many items and lines", TimeSpan.FromSeconds(30), () => GetClientRects(Parse(html.ToString()), "b"));
        Assert.Single(rects);
    }

    [Fact]
    public void GridLanes_ForcedBreakInContainerThatFits()
    {
        // The container fits in the first column, but the forced break before the second item pushes it to the next column, where
        // the third item follows it
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-columns: 25px 25px'>
              <div id=a style='grid-column: 1; height: 20px'></div>
              <div id=b style='grid-column: 1; height: 40px; break-before: column'></div>
              <div id=c style='grid-column: 1; height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 25, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 25, 40)], GetClientRects(document, "b"));
        Assert.Equal([Rect(50, 40, 25, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void GridLanes_MarginIsTruncatedAfterAnUnforcedBreak()
    {
        // The second item does not fit and cannot be broken: it is pushed to the next column, where its block-start margin is
        // truncated (https://drafts.csswg.org/css-break-3/#break-margins); after a forced break, the margin is preserved
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-columns: 25px 25px'>
              <div style='grid-column: 1; height: 90px'></div>
              <div id=a style='grid-column: 1; height: 20px; margin-top: 10px; break-inside: avoid'></div>
              <div id=b style='grid-column: 1; height: 20px'></div>
            </div>
            <div style='display: grid-lanes; grid-template-columns: 25px 25px; break-before: column'>
              <div style='grid-column: 1; height: 20px; break-after: column'></div>
              <div id=c style='grid-column: 1; height: 20px; margin-top: 10px'></div>
            </div>
            """, multicolStyle: "columns: 4; width: 200px");
        Assert.Equal([Rect(50, 0, 25, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 20, 25, 20)], GetClientRects(document, "b"));
        Assert.Equal([Rect(150, 10, 25, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void GridLanes_ItemsAfterTheClipEdgeAreNotFragmented()
    {
        // The items after the block-end edge of a container that clips its overflow are clipped: the forced break before the last
        // item does not create a column
        var document = Parse("""
            <div id=lanes style='display: grid-lanes; overflow: clip; height: 150px'>
              <div style='height: 150px'></div>
              <div id=a style='height: 100px'></div>
              <div id=b style='height: 10px; break-before: column'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "lanes"));
        Assert.Single(GetClientRects(document, "a"));
        Assert.Equal(50, Assert.Single(GetClientRects(document, "b")).X);
    }

    [Fact]
    public void Grid_ForcedBreakBetweenTwoRowsBesideAMonolithicItemThatOverflows()
    {
        var document = Parse("""
            <div style='display: grid; grid-template-rows: 20px 50px'>
              <div style='contain: size; height: 150px'></div>
              <div id=b style='break-before: column; height: 50px'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 0, 50, 50)], GetClientRects(document, "b"));
    }

    [Fact]
    public void Grid_ItemWithANegativeMarginStartsWithItsRow()
    {
        // The item starts 10px before its row, which starts the second column: it is not broken by the end of the first column
        var document = Parse("""
            <div style='display: grid; grid-template-rows: 100px 50px'>
              <div></div>
              <div id=b style='margin-top: -10px; height: 60px'></div>
            </div>
            """);
        Assert.Equal([Rect(50, -10, 50, 60)], GetClientRects(document, "b"));
    }

    [Fact]
    public void Grid_RowAfterAMonolithicItemThatOverflowsItsRowStartsTheNextColumn()
    {
        // WPT css/css-break/grid/grid-item-skipped-fragmentainer.html: the first row grows with its monolithic item, which
        // overflows the first column; the break before the second row is after the overflow, not beside it
        var document = Parse("""
            <div style='display: grid; grid-template-rows: 110px 100px'>
              <div style='contain: size; height: 150px'></div>
              <div id=b style='height: 100px'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 0, 50, 100)], GetClientRects(document, "b"));
    }

    [Fact]
    public void RowGridLanes_ForcedBreakInsideAnItemOfAFixedRowDoesNotBreakTheRow()
    {
        // WPT css/css-break/grid/grid-lanes/row-breaks-004.html: the rows are tracks of parallel flows, as in a grid; the item is as
        // tall as its fixed row, its contents after the forced break overflow it in the next column
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-rows: 60px 20px'>
              <div style='grid-row: 1; width: 25px'><div style='height: 30px'></div><div id=a2 style='height: 30px; break-before: column'></div></div>
              <div id=b style='grid-row: 1; width: 25px'></div>
              <div id=c style='grid-row: 2; width: 25px'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 0, 25, 30)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(25, 0, 25, 60)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 60, 25, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void RowGridLanes_ForcedBreakPropagatedFromAWrapperInsideAnItemOfAFixedRowDoesNotBreakTheRow()
    {
        // The forced break of the first child of a wrapper is propagated to the start of the wrapper, between it and its previous sibling
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-rows: 60px 20px'>
              <div style='grid-row: 1; width: 25px'><div style='height: 30px'></div><div><div id=a2 style='height: 30px; break-before: column'></div></div></div>
              <div id=b style='grid-row: 1; width: 25px'></div>
              <div id=c style='grid-row: 2; width: 25px'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 0, 25, 30)], GetClientRects(document, "a2"));
        Assert.Equal([Rect(25, 0, 25, 60)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 60, 25, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void RowGridLanes_ItemWithANegativeMarginStartsWithItsRow()
    {
        // WPT css/css-break/grid/grid-lanes/row-breaks-017.html: the second row starts 50px down the second column, and its item
        // starts 100px before it: it stays in the second column
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-rows: 150px 20px'>
              <div style='grid-row: 1; width: 50px'></div>
              <div id=b style='grid-row: 2; width: 50px; height: 20px; margin-top: -100px; align-self: start'></div>
            </div>
            """);
        Assert.Equal([Rect(50, -50, 50, 20)], GetClientRects(document, "b"));
    }

    [Fact]
    public void RowGridLanes_ItemThatSpansRowsKeepsTheirBlockSize()
    {
        // WPT css/css-break/grid/grid-lanes/row-expansion-005.html: the second row is pushed to the next column by a forced break
        // and grows there; the item that spans the two rows keeps their block size in the strip, in the first column
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-rows: 40px auto'>
              <div style='grid-row: 1; width: 10px'></div>
              <div id=b style='grid-row: 1 / 3; width: 10px'></div>
              <div id=c style='grid-row: 2; width: 10px; break-before: column'><div style='height: 20px'></div><div style='height: 20px; break-before: column'></div></div>
            </div>
            """);
        Assert.Equal([Rect(10, 0, 10, 80)], GetClientRects(document, "b"));
        Assert.Equal(Rect(70, 0, 10, 100), GetClientRects(document, "c")[0]);
    }

    [Fact]
    public void RowGridLanes_ItemThatSpansARowThatBreaksInsideGrowsWithIt()
    {
        // WPT css/css-break/grid/grid-lanes/row-expansion-002.html: the forced break inside the first row makes it grow to the end of
        // the first column; the item that spans the two rows grows with it
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-rows: auto 20px'>
              <div style='grid-row: 1; width: 10px'><div style='height: 20px'></div><div style='height: 20px; break-before: column'></div></div>
              <div id=b style='grid-row: 1 / span 2; width: 10px'></div>
              <div id=c style='grid-row: 2; width: 10px'></div>
            </div>
            """);
        Assert.Equal([Rect(10, 0, 10, 100), Rect(60, 0, 10, 40)], GetClientRects(document, "b"));
        Assert.Equal([Rect(70, 20, 10, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void RowGridLanes_RowIsPushedRatherThanBreakingAStretchedItemThatAvoidsBreaks()
    {
        // WPT css/css-break/grid/grid-lanes/row-expansion-007.html: the forced break inside the first item of the second row makes the
        // row grow after the first column, which would break the stretched item with break-inside: avoid: the row is pushed
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-rows: 40px auto'>
              <div style='grid-row: 1; width: 10px'></div>
              <div id=c style='grid-row: 2; width: 10px'><div style='height: 20px'></div><div style='height: 20px; break-before: column'></div></div>
              <div id=d style='grid-row: 2; width: 10px; break-inside: avoid'></div>
            </div>
            """);
        Assert.Equal([Rect(50, 0, 10, 100), Rect(100, 0, 10, 20)], GetClientRects(document, "c"));
        Assert.Equal([Rect(60, 0, 10, 100), Rect(110, 0, 10, 20)], GetClientRects(document, "d"));
    }

    [Fact]
    public void Grid_ItemOffsetInItsRowIsNotPushedWhenItCanBeBroken()
    {
        // The item aligned to the end of its row is broken between its line boxes (which violates orphans and widows): as in
        // Blink, a break before the first content of a row is not a possible break
        var document = Parse("""
            <div style='display: grid; grid-template-columns: 25px 25px; orphans: 2; widows: 2; line-height: 0'>
              <div><div style='display: inline-block; width: 25px; height: 80px'></div><div style='display: inline-block; width: 25px; height: 50px'></div></div>
              <div id=b style='align-self: end'><div id=b1 style='display: inline-block; width: 25px; height: 60px'></div><div id=b2 style='display: inline-block; width: 25px; height: 60px'></div></div>
            </div>
            """);
        Assert.Equal([Rect(25, 10, 25, 60)], GetClientRects(document, "b1"));
        Assert.Equal([Rect(75, 0, 25, 60)], GetClientRects(document, "b2"));
    }

    [Theory]
    [InlineData(50, "<div id=g style='display: grid; grid-template-columns: 1fr 1fr'><div></div><div id=i style='contain: size; width: 0; height: 0'></div></div>")]
    [InlineData(0, "<div id=g style='display: grid'><div style='height: 50px'></div><div id=i></div></div>")]
    public void Grid_ItemsWithoutBlockSizeAtAForcedBreakAfterTheGridAreBeforeIt(int offset, string grid)
    {
        // The forced break is after the grid, at the position of its items without block size (in a grid without block size, in
        // the last row of a grid): they are before it, in the first column with their grid
        var document = Parse($$"""
            <div style='height: {{offset}}px'></div>
            {{grid}}
            <div id=b style='height: 10px; break-before: column'></div>
            """);
        Assert.Single(GetClientRects(document, "g"));
        Assert.Equal([50d], GetClientRects(document, "i").Select(rect => rect.Y));
        Assert.Equal([Rect(50, 0, 50, 10)], GetClientRects(document, "b"));
    }

    [Fact]
    public void FlexRow_ItemWithADefiniteBlockSizeBreaksBesideAMonolithicItemThatOverflows()
    {
        // The monolithic item overflows the first column; the item with a specified block size is broken at the end of the
        // column, and the item whose block size follows the line ends with the monolithic item
        var document = Parse("""
            <div style='display: flex; flex-wrap: wrap; height: 240px'>
              <div id=a style='width: 20px; height: 120px'></div>
              <div id=b style='width: 20px; height: 120px; contain: size'></div>
              <div id=c style='width: 50px; height: 120px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 20, 100), Rect(50, 0, 20, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(20, 0, 20, 120)], GetClientRects(document, "b"));
        Assert.Equal([Rect(50, 20, 50, 80), Rect(100, 0, 50, 40)], GetClientRects(document, "c"));
    }

    [Fact]
    public void Flex_MaxBlockSizeLimitsTheFragmentsOfTheContainer()
    {
        // The forced breaks push the items: the container grows with them, up to its maximum block size (as in Blink), and its last
        // item overflows it
        var document = Parse("""
            <div id=flex style='display: flex; flex-flow: column; align-items: start; max-height: 150px'>
              <div style='flex: none; width: 50px; height: 20px; break-after: column'></div>
              <div style='flex: none; width: 50px; height: 20px; break-after: column'></div>
              <div id=c style='flex: none; width: 50px; height: 20px'></div>
            </div>
            """, multicolStyle: "columns: 3; width: 150px");
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "flex").Where(rect => rect.Height > 0));
        Assert.Equal([Rect(100, 0, 50, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void Flex_MinBlockSizeOverridesMaxBlockSize()
    {
        var document = Parse("""
            <div id=flex style='display: flex; flex-flow: row wrap; align-content: start; min-height: 150px; max-height: 50px'>
              <div style='flex: none; width: 50px; height: 20px; break-after: column'></div>
              <div style='flex: none; width: 50px; height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "flex"));
    }

    [Fact]
    public void Flex_ForcedBreakBeforeTheStartOfTheMultiColumnContainer()
    {
        // The container starts above the multi-column container (a negative margin), in a box with a specified block size (whose
        // contents are a parallel flow): the forced break after its first item is taken, the second item starts the next column
        var document = Parse("""
            <div style='height: 60px; padding-top: 1px'>
              <div style='display: flex; flex-wrap: wrap; align-items: start; margin-top: -1001px'>
                <div id=a style='flex: none; width: 50px; height: 20px; break-after: column'></div>
                <div id=b style='flex: none; width: 50px; height: 30px'></div>
              </div>
            </div>
            """);
        Assert.Equal([Rect(0, -1000, 50, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 50, 30)], GetClientRects(document, "b"));
    }

    [Fact]
    public void Flex_ForcedBreakBeforeTheStartOfTheStrip()
    {
        // (the negative margin collapses through the block: the forced break is in the flow of the multi-column container)
        var document = Parse("""
            <div style='height: 60px'>
              <div style='display: flex; flex-wrap: wrap; align-items: start; margin-top: -1000px'>
                <div id=a style='flex: none; width: 50px; height: 20px; break-after: column'></div>
                <div id=b style='flex: none; width: 50px; height: 30px'></div>
              </div>
            </div>
            """);
        Assert.Equal([Rect(0, -1000, 50, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(50, 0, 50, 30)], GetClientRects(document, "b"));
    }

    [Fact]
    public void Table_ClipsItsFragmentedAbsolutelyPositionedChild()
    {
        // The table grid box takes the overflow of the table and clips its absolutely positioned children: their contents after
        // its block-end edge stay in its last fragment, they do not create columns
        var document = Parse("""
            <div style='display: table; position: relative; overflow: clip; width: 100%; height: 200px'>
              <div id=abs style='position: absolute; width: 100%'>
                <div style='height: 300px'></div>
                <div id=b style='height: 100px; break-before: column'></div>
              </div>
            </div>
            """);
        Assert.Equal(2, GetClientRects(document, "abs").Count);
        Assert.Equal(50, Assert.Single(GetClientRects(document, "b")).X);
    }
}
