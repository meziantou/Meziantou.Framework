using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>The gap decorations (https://drafts.csswg.org/css-gaps-1/#gap-decorations) of the grid, flex and multi-column containers.</summary>
public sealed class GapDecorationsTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a document whose body has no margin, in a 800x600 viewport.</summary>
    private Document Parse(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0; font: 10px/1 Ahem; orphans: 1; widows: 1 }</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static PhysicalRect Rect(double x, double y, double width, double height) => new(x, y, width, height);

    /// <summary>Returns the rectangles of the gap decorations of the fragments of an element, in painting order.</summary>
    private static List<PhysicalRect>[] GetDecorations(Document document, string id = "c")
        => [.. document.GetLayoutEngine().GetFragments(document.GetElementById(id)!).Select(fragment => (GapDecorations.GetDecorations(fragment) ?? []).ConvertAll(decoration => decoration.Rect))];

    private const string Grid = "display: grid; grid-template: 100px 100px / 100px 100px; gap: 10px; width: 210px;";

    private const string SpanningItems = "<div style='grid-column: 1 / 3'></div><div></div><div></div>";

    [Fact]
    public void MultiColumn_RulesAreBetweenTheColumnsWithContent()
    {
        var document = Parse("<div id=c style='width: 320px; columns: 3; column-gap: 10px; column-rule: 2px solid'><div style='height: 300px'></div></div>");
        Assert.Equal([Rect(104, 0, 2, 100), Rect(214, 0, 2, 100)], GetDecorations(document)[0]);

        // "Column rules are only drawn between two columns that both have content", unless rule-visibility-items says otherwise
        document = Parse("<div id=c style='width: 320px; height: 100px; columns: 3; column-fill: auto; column-gap: 10px; column-rule: 2px solid'><div style='height: 150px'></div></div>");
        Assert.Equal([Rect(104, 0, 2, 100)], GetDecorations(document)[0]);
        document = Parse("<div id=c style='width: 320px; height: 100px; columns: 3; column-fill: auto; column-gap: 10px; column-rule: 2px solid; column-rule-visibility-items: all'><div style='height: 150px'></div></div>");
        Assert.Equal([Rect(104, 0, 2, 100), Rect(214, 0, 2, 100)], GetDecorations(document)[0]);
    }

    [Fact]
    public void Grid_RulesBreakAtTheSpanningItems()
    {
        // The column rule starts after the item that spans the two columns; the row rule continues through the intersection
        var document = Parse($"<div id=c style='{Grid} rule: 4px solid'>{SpanningItems}</div>");
        Assert.Equal([Rect(103, 110, 4, 100), Rect(0, 103, 210, 4)], GetDecorations(document)[0]);
    }

    [Fact]
    public void Grid_RuleBreak()
    {
        // intersection: the row rule breaks at the intersection that is not flanked by spanning items
        var document = Parse($"<div id=c style='{Grid} rule: 4px solid; rule-break: intersection'>{SpanningItems}</div>");
        Assert.Equal([Rect(103, 110, 4, 100), Rect(0, 103, 100, 4), Rect(110, 103, 100, 4)], GetDecorations(document)[0]);

        // none: one decoration from one end of the gap to the other, behind the items
        document = Parse($"<div id=c style='{Grid} rule: 4px solid; rule-break: none'>{SpanningItems}</div>");
        Assert.Equal([Rect(103, 0, 4, 210), Rect(0, 103, 210, 4)], GetDecorations(document)[0]);
    }

    [Fact]
    public void Grid_VisibilityItemsAndInsets()
    {
        // The cell after the second row of the column gap is empty: the rule is only painted between the items of the first row
        var style = Grid + " column-rule: 2px solid; column-rule-visibility-items: between;";
        var document = Parse($"<div id=c style='{style}'><div></div><div></div><div></div></div>");
        Assert.Equal([Rect(104, 0, 2, 100)], GetDecorations(document)[0]);

        // The start of the rule is a cap (the edge of the content), its end a junction: the percentages resolve against the crossing gap
        document = Parse($"<div id=c style='{style} column-rule-inset-cap-start: 10px; column-rule-inset-junction-end: 50%'><div></div><div></div><div></div></div>");
        Assert.Equal([Rect(104, 10, 2, 85)], GetDecorations(document)[0]);

        // overlap-join extends the rule to the far edge of the crossing rule
        document = Parse($"<div id=c style='{Grid} rule: 2px solid; rule-break: intersection; column-rule-inset-junction: overlap-join'><div></div><div></div><div></div><div></div></div>");
        Assert.Equal([Rect(104, 0, 2, 106), Rect(104, 104, 2, 106), Rect(0, 104, 100, 2), Rect(110, 104, 100, 2)], GetDecorations(document)[0]);
    }

    [Fact]
    public void Grid_CollapsedTracksAndSpanningItems()
    {
        // The third column is empty: auto-fit collapses it and its gutters coincide with the ones of the fourth column
        var document = Parse("""
            <div id=c style='display: grid; grid-template-columns: repeat(auto-fit, 50px); grid-template-rows: 50px 50px 50px; gap: 10px; width: 290px; rule: 2px solid; rule-break: intersection; rule-visibility-items: between'>
              <div style='grid-area: 1 / 1 / 2 / 3'></div><div style='grid-area: 1 / 4 / 3 / 5'></div><div style='grid-area: 1 / 5'></div>
              <div style='grid-area: 2 / 2 / 3 / 5'></div><div style='grid-area: 3 / 1'></div><div style='grid-area: 3 / 4 / 4 / 6'></div>
            </div>
            """);
        Assert.Equal([Rect(234, 0, 2, 50), Rect(60, 54, 50, 2), Rect(180, 114, 50, 2)], GetDecorations(document)[0]);
    }

    [Fact]
    public void Grid_OverlargeGridsHaveNoDecorations()
    {
        // Every gap of an axis intersects every gap of the other axis: the decorations of a grid of more than a million cells are not painted
        var document = Parse("<div id=c style='display: grid; grid-template: repeat(2000, 1px) / repeat(2000, 1px); gap: 1px; rule: 1px solid; rule-visibility-items: all'><div></div></div>");
        Assert.Equal([], GetDecorations(document)[0]);

        document = Parse("<div id=c style='display: grid; grid-template: repeat(5000, 1px) / 1px; gap: 1px; rule: 1px solid; rule-visibility-items: all'><div></div></div>");
        Assert.Equal(4999, GetDecorations(document)[0].Count);
    }

    [Fact]
    public void MultiColumn_OverlargeContainersHaveNoDecorations()
    {
        // The overflow columns of the first set give their column gaps to every row (the sets and the spanners after it): the
        // decorations of a container of more than a million cells (columns x rows) are not painted
        static string Html(int spanners) => "<div id=c style='width: 100px; height: 1px; column-count: 1; column-fill: auto; column-gap: 0; column-rule: 1px solid; column-rule-visibility-items: all'><div style='height: 2000px'></div>"
            + string.Concat(Enumerable.Repeat("<div style='column-span: all'></div><div style='height: 1px'></div>", spanners)) + "</div>";

        var document = Parse(Html(spanners: 600));
        Assert.Equal([], GetDecorations(document)[0]);

        document = Parse(Html(spanners: 100));
        Assert.NotEmpty(GetDecorations(document)[0]);
    }

    [Fact]
    public void MultiColumn_AdjacentSpannersAreOneRow()
    {
        const int Spanner = MultiColumnFormattingContext.GapRow.Spanner;
        List<MultiColumnFormattingContext.GapRow> rows = [new(2, 0, 1), new(Spanner, 1, 2), new(Spanner, 2, 3), new(Spanner, 3, 4), new(2, 4, 5), new(Spanner, 5, 6), new(2, 6, 7), new(Spanner, 7, 8), new(Spanner, 8, 9)];
        var geometry = MultiColumnFormattingContext.BuildGapGeometry(rows, default, contentInlineSize: 100, specifiedColumnCount: null, columnStride: 50, columnGap: 0, rowGap: 0);
        Assert.Equal([new(2, 0, 1), new(Spanner, 1, 4), new(2, 4, 5), new(Spanner, 5, 6), new(2, 6, 7), new(Spanner, 7, 9)], rows);
        Assert.NotNull(geometry);
        Assert.Equal(7, Assert.Single(geometry.ColumnGaps).Intersections.Length);
    }

    [Fact]
    public void Lists_AreAssignedToTheGaps()
    {
        // The leading value, the values of the auto repeater, then the trailing value
        var document = Parse("""
            <div id=c style='display: grid; grid-template: 50px / repeat(4, 50px); gap: 10px; width: 230px; column-rule-style: solid; column-rule-width: 2px, repeat(auto, 4px), 6px'>
              <div></div><div></div><div></div><div></div>
            </div>
            """);
        Assert.Equal([Rect(54, 0, 2, 50), Rect(113, 0, 4, 50), Rect(172, 0, 6, 50)], GetDecorations(document)[0]);
    }

    [Fact]
    public void RuleOverlap_ColumnOverRow()
    {
        var document = Parse($"<div id=c style='{Grid} rule: 4px solid; rule-overlap: column-over-row'>{SpanningItems}</div>");
        Assert.Equal([Rect(0, 103, 210, 4), Rect(103, 110, 4, 100)], GetDecorations(document)[0]);
    }

    [Fact]
    public void Flex_GapsOfTheItemsAndOfTheLines()
    {
        const string Items = "<div style='width: 100px; height: 50px'></div><div style='width: 100px; height: 50px'></div><div style='width: 100px; height: 50px'></div>";

        // The gap between the items is confined to its line; the gap between the lines runs across the container (break: none)
        var document = Parse($"<div id=c style='display: flex; flex-wrap: wrap; width: 210px; gap: 10px; rule: 2px solid'>{Items}</div>");
        Assert.Equal([Rect(104, 0, 2, 50), Rect(0, 54, 210, 2)], GetDecorations(document)[0]);

        // intersection: the rule of the gap between the lines breaks where the gap of the first line abuts it
        document = Parse($"<div id=c style='display: flex; flex-wrap: wrap; width: 210px; gap: 10px; rule: 2px solid; row-rule-break: intersection'>{Items}</div>");
        Assert.Equal([Rect(104, 0, 2, 50), Rect(0, 54, 100, 2), Rect(110, 54, 100, 2)], GetDecorations(document)[0]);
    }

    [Fact]
    public void Flex_ValuesAreAssignedInThePlacementOrder()
    {
        var document = Parse("""
            <div id=c style='display: flex; flex-direction: row-reverse; width: 170px; gap: 10px; column-rule-style: solid; column-rule-width: 2px, 4px'>
              <div style='width: 50px; height: 20px'></div><div style='width: 50px; height: 20px'></div><div style='width: 50px; height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(53, 0, 4, 20), Rect(114, 0, 2, 20)], GetDecorations(document)[0]);
    }

    [Fact]
    public void GridLanes_GuttersOfTheTracksAndOfTheItems()
    {
        // The gutter before the second item of the second track is confined to its track
        var document = Parse("""
            <div id=c style='display: grid-lanes; grid-template-columns: 100px 100px; gap: 10px; width: 210px; rule: 2px solid; flow-tolerance: 0'>
              <div style='height: 50px'></div><div style='height: 30px'></div><div style='height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(104, 0, 2, 60), Rect(110, 34, 100, 2)], GetDecorations(document)[0]);
    }

    [Fact]
    public void GridLanes_BetweenStopsAtTheEdgesOfTheAlignedItems()
    {
        // The rule is only painted where both tracks have an item: it stops at the end of the shorter track
        const string Style = "display: grid-lanes; grid-template-columns: 100px 100px; gap: 10px; width: 210px; height: 200px; column-rule: 2px solid; column-rule-visibility-items: between";
        var document = Parse($"<div id=c style='{Style}'><div style='grid-column: 1; height: 50px'></div><div style='grid-column: 2; height: 30px'></div></div>");
        Assert.Equal([Rect(104, 0, 2, 30)], GetDecorations(document)[0]);

        // The alignment space around a centered item is empty
        document = Parse($"<div id=c style='{Style}'><div style='grid-column: 1; height: 40px; align-self: center'></div><div style='grid-column: 2; height: 200px'></div></div>");
        Assert.Equal([Rect(104, 80, 2, 40)], GetDecorations(document)[0]);
    }

    [Fact]
    public void GridLanes_RulesContinueAroundACenteredSpanningItem()
    {
        // The rule stops at the gap of the stacking axis before and after the spanning item: these endpoints are caps
        var document = Parse("""
            <div id=c style='display: grid-lanes; grid-template-columns: 60px 60px; gap: 20px; width: 140px; height: 240px; column-rule: 4px solid; column-rule-inset-cap: 8px; column-rule-inset-junction: 30px'>
              <div style='grid-column: 1 / -1; height: 40px; align-self: center'></div>
            </div>
            """);
        Assert.Equal([Rect(68, 8, 4, 64), Rect(68, 168, 4, 64)], GetDecorations(document)[0]);
    }

    [Fact]
    public void GridLanes_OverlapJoinUsesTheWidestRuleOfTheGuttersAtAJunction()
    {
        // WPT css/css-gaps/grid-lanes/column-gap-decorations-inset-overlap-join-multi-width.html: the gutters of the two tracks
        // before the spanning item are at the same position (one gap junction), with rules of 4px (first gutter of the first
        // track) and 12px (second gutter of the second track): the column rule is extended by half the widest one
        var document = Parse("""
            <div id=c style='display: grid-lanes; grid-template-columns: 80px 80px; gap: 20px; width: 180px; column-rule: 8px solid; row-rule-width: 4px, 12px; row-rule-style: solid; column-rule-inset-junction-end: overlap-join'>
              <div style='grid-column: 1; height: 60px'></div><div style='grid-column: 2; height: 20px'></div><div style='grid-column: 2; height: 20px'></div><div style='grid-column: 1 / -1; height: 60px'></div>
            </div>
            """);
        Assert.Equal([Rect(86, 0, 8, 76)], GetDecorations(document)[0].Where(rect => rect.Width == 8).ToList());
    }

    [Fact]
    public void Fragmentation_TheGapAtABreakDisappears()
    {
        // The break is in the row gap: the second row starts the second column, no row rule is painted, and the column rule runs to
        // the end of the first fragment
        var document = Parse("""
            <div style='columns: 2; column-fill: auto; column-gap: 10px; width: 210px; height: 85px'>
              <div id=c style='display: grid; grid-template: 80px 80px / 45px 45px; gap: 10px; rule: 2px solid'>
                <div></div><div></div><div id=item></div><div></div>
              </div>
            </div>
            """);
        var rect = document.GetElementById("item")!.GetBoundingClientRect();
        Assert.Equal((110d, 0d), (rect.X, rect.Y));
        var decorations = GetDecorations(document);
        Assert.Equal(2, decorations.Length);
        Assert.Equal([Rect(49, 0, 2, 85)], decorations[0]);
        Assert.Equal([Rect(49, 0, 2, 80)], decorations[1]);
    }

    [Fact]
    public void Fragmentation_TheGapsOfARowGridLanesContainerAfterABreakAreNotInTheFragmentBeforeIt()
    {
        // WPT css/css-gaps/grid-lanes/fragmentation/row-gap-decorations-fragmentation-003.html and -008.html: the column gap of the
        // second lane starts at the end of the row gap the break is in, so no part of its rule is painted in the first fragment
        var document = Parse("""
            <div style='columns: 2; column-fill: auto; column-gap: 10px; width: 210px; height: 60px'>
              <div id=c style='display: grid-lanes; grid-template-rows: 40px 40px; gap: 20px; column-rule: 2px solid; column-rule-inset-junction: -10px'>
                <div style='grid-row: 1; width: 40px'></div><div style='grid-row: 1; width: 40px'></div>
                <div style='grid-row: 2; width: 40px'></div><div style='grid-row: 2; width: 40px'></div>
              </div>
            </div>
            """);
        var decorations = GetDecorations(document);
        Assert.Equal(2, decorations.Length);
        Assert.Equal([Rect(49, 0, 2, 40)], decorations[0]);
        Assert.Equal([Rect(49, 0, 2, 40)], decorations[1]);

        document = Parse("""
            <div style='columns: 2; column-fill: auto; column-gap: 10px; width: 210px; height: 100px'>
              <div id=c style='display: grid-lanes; grid-template-rows: 40px 40px; gap: 20px; column-rule: 2px solid'>
                <div style='grid-row: 1; width: 40px'></div><div style='grid-row: 1; width: 40px'></div>
                <div style='grid-row: 2; width: 40px'></div><div style='grid-row: 2; width: 40px; break-before: column'></div>
              </div>
            </div>
            """);
        decorations = GetDecorations(document);
        Assert.Equal(2, decorations.Length);
        Assert.Equal([Rect(49, 0, 2, 40)], decorations[0]);
        Assert.Equal([Rect(49, 0, 2, 40)], decorations[1]);
    }

    [Fact]
    public void Fragmentation_TheGapsFollowTheItemsOfTheLinesOfAColumnFlexContainer()
    {
        // The two lines of the column container are parallel flows: the second item of the first line is monolithic and pushed
        // to the second column, where the gap before it disappears; the gap between the items of the second line stays in the
        // first column, and the gap after the pushed item follows it in the second column
        var document = Parse("""
            <div style='columns: 2; column-fill: auto; column-gap: 10px; width: 210px; height: 100px'>
              <div id=c style='display: flex; flex-direction: column; flex-wrap: wrap; height: 160px; gap: 10px; row-rule: 2px solid'>
                <div style='width: 40px; height: 60px'></div><div id=b style='width: 40px; height: 60px; contain: size'></div><div id=d style='width: 40px; height: 20px'></div>
                <div style='width: 40px; height: 30px'></div><div style='width: 40px; height: 30px'></div>
              </div>
            </div>
            """);
        var b = document.GetElementById("b")!.GetBoundingClientRect();
        var d = document.GetElementById("d")!.GetBoundingClientRect();
        Assert.Equal((110d, 0d, 60d), (b.X, b.Y, b.Height));
        Assert.Equal((110d, 70d, 20d), (d.X, d.Y, d.Height));
        var decorations = GetDecorations(document);
        Assert.Equal(2, decorations.Length);
        Assert.Equal([Rect(55, 34, 45, 2)], decorations[0]);
        Assert.Equal([Rect(0, 64, 45, 2)], decorations[1]);
    }

    [Theory]
    [InlineData("", 10)]
    [InlineData("row-rule: 4px none", 10)]
    [InlineData("row-rule: 4px solid", 12)]
    public void OverlapJoin_OnlyCountsTheCrossingRulesThatPaint(string rowRule, double extension)
    {
        var document = Parse($"<div id=c style='display: grid; grid-template: 100px 100px / 100px 100px; gap: 20px; width: 220px; column-rule: 6px solid; rule-inset: overlap-join; rule-break: intersection; {rowRule}'><div></div><div></div><div></div><div></div></div>");
        var columns = GetDecorations(document)[0].Where(rect => rect.Width == 6).ToList();
        Assert.Equal([Rect(107, 0, 6, 100 + extension), Rect(107, 120 - extension, 6, 100 + extension)], columns);
    }

    [Fact]
    public void Flex_TheRowRuleBreaksAtTheColumnGapsInTheOrderOfTheirPositions()
    {
        // The negative margin moves the third item before the first one: the second column gap (40px to 60px) is before the
        // first one (180px to 200px)
        var document = Parse("""
            <style>#c > div { flex: none; width: 60px; height: 50px }</style>
            <div id=c style='display: flex; flex-wrap: wrap; gap: 20px; width: 260px; row-rule: 6px solid; row-rule-break: intersection; row-rule-inset-junction: 50%'>
              <div style='margin-left: 120px'></div><div style='margin-right: -220px'></div><div></div><div style='width: 260px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 57, 30, 6), Rect(70, 57, 100, 6), Rect(210, 57, 50, 6)], GetDecorations(document).SelectMany(rects => rects));
    }
}
