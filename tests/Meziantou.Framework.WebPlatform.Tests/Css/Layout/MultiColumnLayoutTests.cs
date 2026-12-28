using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>The multi-column layout (https://drafts.csswg.org/css-multicol-1/) and the block fragmentation (https://drafts.csswg.org/css-break-3/).</summary>
public sealed class MultiColumnLayoutTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a document whose body has no margin and the 10px/1 Ahem font, in a 800x600 viewport.</summary>
    private Document Parse(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0; font: 10px/1 Ahem; orphans: 1; widows: 1 }</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static PhysicalRect Rect(double x, double y, double width, double height) => new(x, y, width, height);

    private static List<PhysicalRect> GetClientRects(Document document, string id)
        => [.. document.GetElementById(id)!.GetClientRects().Select(rect => new PhysicalRect(rect.X, rect.Y, rect.Width, rect.Height))];

    private static PhysicalRect GetBoundingRect(Document document, string id)
    {
        var rect = document.GetElementById(id)!.GetBoundingClientRect();
        return new PhysicalRect(rect.X, rect.Y, rect.Width, rect.Height);
    }

    private static HtmlElement Get(Document document, string id) => (HtmlElement)document.GetElementById(id)!;

    private static IReadOnlyList<BoxFragment> GetFragments(Document document, string id) => document.GetLayoutEngine().GetFragments(document.GetElementById(id)!);

    [Fact(DisableParallelization = true)]
    public void ManyEmptyBoxes_AreFragmentedInLinearTime()
    {
        // The breaks inside the empty block size of the boxes are searched from the first box that ends after the start of the
        // column up to the first one after its end, not over the whole flow
        const int Count = 40_000;
        var html = new System.Text.StringBuilder("<div style='width: 100px; height: 100px; columns: 1; column-gap: 0; column-fill: auto'>");
        html.Insert(html.Length, "<div style='height: 20px'></div>", Count);
        html.Append("<div id=last style='height: 20px'></div></div>");
        var rects = CpuTimeBudget.Run("Fragmenting many empty boxes", TimeSpan.FromSeconds(20), () => GetClientRects(Parse(html.ToString()), "last"));
        Assert.Equal([Rect(Count / 5 * 100, 0, 100, 20)], rects);
    }

    [Fact(DisableParallelization = true)]
    public void ManyMonolithicBoxes_AreFragmentedInLinearTime()
    {
        // Whether a position is inside a monolithic box is found without scanning the boxes before it that end before it
        const int Count = 90_000;
        var html = new System.Text.StringBuilder("<div style='width: 100px; height: 100px; columns: 1; column-gap: 0; column-fill: auto'>");
        html.Insert(html.Length, "<div style='height: 10px; contain: size'></div>", Count);
        html.Append("<div id=last style='height: 10px; contain: size'></div></div>");
        var rects = CpuTimeBudget.Run("Fragmenting many monolithic boxes", TimeSpan.FromSeconds(20), () => GetClientRects(Parse(html.ToString()), "last"));
        Assert.Equal([Rect(Count / 10 * 100, 0, 100, 10)], rects);
    }

    [Fact(DisableParallelization = true)]
    public void FlowMap_ManyFragmentainers_AreFoundInConstantTime()
    {
        // The break end and the range of positions of a fragmentainer are found without scanning the other fragmentainers
        const int Count = 50_000;
        var map = new FlowMap();
        var blockSizes = new List<double>();
        for (var i = 0; i < Count; i++)
        {
            map.Add(i * 10, i, i * 10, isBreak: i > 0);
            map.SetBreakEnd(i, 11);
            map.SetBreakEnd(i, 12);
            blockSizes.Add(10);
        }

        var results = CpuTimeBudget.Run("Finding the break ends and ranges of many fragmentainers", TimeSpan.FromSeconds(1), () =>
        {
            var breakEnds = new double?[Count];
            var ranges = new (double Start, double End)?[Count + 1];
            for (var i = 0; i < Count; i++)
            {
                breakEnds[i] = map.GetBreakEnd(i);
                ranges[i] = map.GetRange(i);
            }

            ranges[Count] = map.GetRange(Count);
            return (BreakEnds: breakEnds, Ranges: ranges, UnbreakableOverflow: map.GetUnbreakableOverflow(0, blockSizes));
        });

        for (var i = 0; i < Count; i++)
        {
            Assert.Equal(12, results.BreakEnds[i]);
            Assert.Equal((i * 10d, i == Count - 1 ? double.PositiveInfinity : (i + 1) * 10d), results.Ranges[i]);
        }

        Assert.Equal(Count * 2, results.UnbreakableOverflow);
        Assert.Null(results.Ranges[Count]);
    }

    [Fact]
    public void AlignContent_BrokenBoxes_AreLaidOutAgainALimitedNumberOfTimes()
    {
        // The contents of a broken box are not aligned: the strip is laid out again, which moves the boxes inside it. Here each
        // box breaks only once its parent is not aligned, so each layout finds one more broken box: the number of these layouts is
        // limited, the boxes found after it stay aligned
        const int Depth = 24;
        var x = new double[Depth + 1];
        var heights = new double[Depth + 1];
        var y = 90d;
        for (var k = 0; k <= Depth; k++)
        {
            x[k] = 0.25 * (Depth + 1 - k);
            heights[k] = k == 0 ? x[0] + y : y - 0.5;
            if (k > 0)
            {
                y = heights[k] - x[k];
            }
        }

        var html = new System.Text.StringBuilder(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"<div style='width: 400px; height: 100px; columns: 4; column-gap: 0; column-fill: auto'><div style='height: {100 - x[0]}px'></div>"));
        for (var k = 0; k <= Depth; k++)
        {
            html.Append(System.Globalization.CultureInfo.InvariantCulture, $"<div id=b{k} style='height: {heights[k]}px; align-content: end'>");
            if (k < Depth)
            {
                html.Append("<div style='height: 0.25px'></div>");
            }
        }

        html.Insert(html.Length, "</div>", Depth + 2);
        var document = Parse(html.ToString());
        Assert.Equal(2, GetClientRects(document, "b0").Count);
        Assert.Equal(2, GetClientRects(document, "b15").Count);
        Assert.Equal(2, GetClientRects(document, "b16").Count);
        var aligned = Assert.Single(GetClientRects(document, "b17"));
        Assert.Equal(GetClientRects(document, "b16")[1].Bottom, aligned.Bottom, 2);
    }

    [Fact]
    public void ColumnCountAndWidth_PseudoAlgorithm()
    {
        // https://drafts.csswg.org/css-multicol-1/#pseudo-algorithm: N = floor((U + gap) / (column-width + gap)), W = (U + gap) / N - gap
        var document = Parse("""
            <div style='width: 300px; column-width: 90px; column-gap: 10px'><div id=a style='height: 30px'></div></div>
            <div style='width: 300px; columns: 2; column-gap: 20px'><div id=b style='height: 30px'></div></div>
            <div style='width: 300px; columns: 5 100px; column-gap: 0'><div id=c style='height: 30px'></div></div>
            """);
        Assert.Equal(Rect(0, 0, 93.328125, 10), GetClientRects(document, "a")[0]);
        Assert.Equal(140, GetClientRects(document, "b")[0].Width);
        Assert.Equal(100, GetClientRects(document, "c")[0].Width);
    }

    [Fact]
    public void ColumnGap_NormalIsOneEm()
    {
        var document = Parse("<div style='width: 210px; columns: 2'><div style='height: 20px'></div><div id=a style='height: 20px'></div></div>");
        Assert.Equal(Rect(110, 0, 100, 20), GetBoundingRect(document, "a"));
    }

    [Fact]
    public void BalancedColumns_LinesAreDistributed()
    {
        // 4 lines of 10px in 2 columns: the columns are 20px tall
        var document = Parse("<div id=mc style='width: 210px; columns: 2; column-gap: 10px'><span id=s>XXXXXXXXXX XXXXXXXXXX XXXXXXXXXX XXXXXXXXXX</span></div>");
        Assert.Equal(20, Get(document, "mc").OffsetHeight);
        Assert.Equal([Rect(0, 0, 100, 10), Rect(0, 10, 100, 10), Rect(110, 0, 100, 10), Rect(110, 10, 100, 10)], GetClientRects(document, "s"));
    }

    [Fact]
    public void BalancedColumns_BlockIsSplitIntoOneFragmentPerColumn()
    {
        var document = Parse("<div id=mc style='width: 320px; columns: 3; column-gap: 10px'><div id=a style='height: 300px'></div></div>");
        Assert.Equal(100, Get(document, "mc").OffsetHeight);
        Assert.Equal([Rect(0, 0, 100, 100), Rect(110, 0, 100, 100), Rect(220, 0, 100, 100)], GetClientRects(document, "a"));

        var fragments = GetFragments(document, "a");
        Assert.Equal(3, fragments.Count);
        Assert.True(fragments[0].IsFirstFragment);
        Assert.False(fragments[0].IsLastFragment);
        Assert.False(fragments[2].IsFirstFragment);
        Assert.True(fragments[2].IsLastFragment);

        // offsetTop and offsetLeft come from the first fragment, offsetWidth and offsetHeight from the union of the fragments
        var a = Get(document, "a");
        Assert.Equal(0, a.OffsetTop);
        Assert.Equal(320, a.OffsetWidth);
        Assert.Equal(100, a.OffsetHeight);

        // getComputedStyle returns the size of the box before the fragmentation
        Assert.Equal("300px", document.DefaultView!.GetComputedStyle(a).GetPropertyValue("height"));
    }

    [Fact]
    public void BalancedColumns_MonolithicContentGivesTheMinimumHeight()
    {
        // https://drafts.csswg.org/css-break-3/#monolithic: a box with size containment is not fragmented: the columns are stretched
        // until the content fits in 2 columns
        var document = Parse("""
            <div id=mc style='width: 200px; columns: 2; column-gap: 0'>
              <div id=a style='height: 10px'></div><div id=b style='contain: size; height: 60px'></div><div id=c style='height: 10px'></div>
            </div>
            """);
        Assert.Equal(70, Get(document, "mc").OffsetHeight);
        Assert.Equal([Rect(0, 10, 100, 60)], GetClientRects(document, "b"));
        Assert.Equal(Rect(100, 0, 100, 10), GetBoundingRect(document, "c"));
    }

    [Fact]
    public void BalancedColumns_BoxesThatAvoidBreaksStretchTheColumns()
    {
        // The boxes with break-inside: avoid have a padding: the content before their block-end padding fits in a column of 160px,
        // but not their padding; the columns are stretched until the boxes fit in 2 columns (200px: 40 + 10 + 60, then 90 + 10 + 100)
        var document = Parse("""
            <div id=mc style='width: 210px; columns: 2; column-gap: 10px'>
              <div id=a style='height: 30px; padding: 5px 0; margin-bottom: 10px; break-inside: avoid'></div>
              <div id=b style='height: 50px; padding: 5px 0; margin-bottom: 10px; break-inside: avoid'></div>
              <div id=c style='height: 80px; padding: 5px 0; margin-bottom: 10px; break-inside: avoid'></div>
              <div id=d style='height: 90px; padding: 5px 0; break-inside: avoid'></div>
            </div>
            """);
        Assert.Equal(200, Get(document, "mc").OffsetHeight);
        Assert.Equal(Rect(0, 50, 100, 60), GetBoundingRect(document, "b"));
        Assert.Equal(Rect(110, 0, 100, 90), GetBoundingRect(document, "c"));
        Assert.Equal(Rect(110, 100, 100, 100), GetBoundingRect(document, "d"));
    }

    [Fact]
    public void IntrinsicSizes_ColumnCountWithAColumnWidthNarrowerThanTheContent()
    {
        // https://drafts.csswg.org/css-sizing-3/#multicol-intrinsic: the max-content inline size is the column count times the larger
        // of the column width and the largest min-content contribution of the contents (120px), plus the gaps
        var document = Parse("""
            <div id=mc style='display: inline-block; columns: 2 100px; column-gap: 10px'>
              <div style='width: 120px; height: 10px'></div><div style='width: 120px; height: 10px'></div>
            </div>
            """);
        Assert.Equal(250, Get(document, "mc").OffsetWidth);
    }

    [Fact]
    public void ColumnFillAuto_FillsTheColumnsSequentially()
    {
        var document = Parse("""
            <div id=mc style='width: 320px; height: 100px; columns: 3; column-gap: 10px; column-fill: auto'>
              <div id=a style='height: 60px'></div><div id=b style='height: 60px'></div>
            </div>
            """);
        Assert.Equal(Rect(0, 0, 100, 60), GetBoundingRect(document, "a"));
        Assert.Equal([Rect(0, 60, 100, 40), Rect(110, 0, 100, 20)], GetClientRects(document, "b"));
    }

    [Fact]
    public void OverflowColumns_AreCreatedInTheInlineDirection()
    {
        var document = Parse("<div style='width: 210px; height: 50px; columns: 2; column-gap: 10px; column-fill: auto'><div id=a style='height: 200px'></div></div>");
        Assert.Equal([Rect(0, 0, 100, 50), Rect(110, 0, 100, 50), Rect(220, 0, 100, 50), Rect(330, 0, 100, 50)], GetClientRects(document, "a"));
    }

    [Fact]
    public void ForcedBreaks()
    {
        // https://drafts.csswg.org/css-break-3/#break-between: break-before/break-after: column (propagated from the first child)
        var document = Parse("""
            <div id=mc style='width: 320px; columns: 3; column-gap: 10px'>
              <div id=a style='height: 10px; break-after: column'></div>
              <div><div id=b style='height: 10px; break-before: column'></div></div>
              <div id=c style='height: 10px; break-before: page'></div>
            </div>
            """);
        Assert.Equal(Rect(0, 0, 100, 10), GetBoundingRect(document, "a"));
        Assert.Equal(Rect(110, 0, 100, 10), GetBoundingRect(document, "b"));

        // The page breaks do not apply to the columns
        Assert.Equal(Rect(220, 0, 100, 10), GetBoundingRect(document, "c"));
    }

    [Fact]
    public void BreakInsideAvoid_MovesTheBoxToTheNextColumn()
    {
        var document = Parse("""
            <div style='width: 210px; height: 100px; columns: 2; column-gap: 10px; column-fill: auto'>
              <div style='height: 70px'></div>
              <div id=a style='break-inside: avoid'><div style='height: 20px'></div><div style='height: 20px'></div></div>
            </div>
            """);
        Assert.Equal([Rect(110, 0, 100, 40)], GetClientRects(document, "a"));
    }

    [Fact]
    public void OrphansAndWidows()
    {
        // 4 lines, the column has room for 3: widows: 2 moves the third line to the next column
        var document = Parse("""
            <div style='width: 210px; height: 30px; columns: 2; column-gap: 10px; column-fill: auto'>
              <div id=a style='widows: 2'><span id=s>XXXXXXX XXXXXXX XXXXXXX XXXXXXX</span></div>
            </div>
            """);
        var rects = GetClientRects(document, "s");
        Assert.Equal(4, rects.Count);
        Assert.Equal(Rect(0, 10, 70, 10), rects[1]);
        Assert.Equal(Rect(110, 0, 70, 10), rects[2]);
    }

    [Fact]
    public void ColumnSpanAll_SpansTheColumnsBetweenTheRows()
    {
        var document = Parse("""
            <div id=mc style='width: 210px; columns: 2; column-gap: 10px'>
              <div id=a style='height: 40px'></div>
              <div id=spanner style='column-span: all; height: 10px'></div>
              <div id=b style='height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 100, 20), Rect(110, 0, 100, 20)], GetClientRects(document, "a"));
        Assert.Equal(Rect(0, 20, 210, 10), GetBoundingRect(document, "spanner"));
        Assert.Equal([Rect(0, 30, 100, 10), Rect(110, 30, 100, 10)], GetClientRects(document, "b"));
        Assert.Equal(40, Get(document, "mc").OffsetHeight);
    }

    [Fact]
    public void IntrinsicSize_IsTheColumnCountTimesTheContent()
    {
        var document = Parse("<div id=mc style='float: left; columns: 2; column-gap: 10px'><div style='width: 20px; height: 10px'></div></div>");
        Assert.Equal(50, Get(document, "mc").OffsetWidth);
    }

    [Fact]
    public void VerticalWritingMode()
    {
        // The columns progress downwards, the block axis goes from right to left
        var document = Parse("<div style='writing-mode: vertical-rl; width: 50px; height: 210px; columns: 2; column-gap: 10px; column-fill: auto'><div id=a style='width: 70px'></div></div>");
        Assert.Equal([Rect(0, 0, 50, 100), Rect(30, 110, 20, 100)], GetClientRects(document, "a"));
    }

    [Fact]
    public void BoxDecorationBreakSlice_TheEdgesAreOnTheFirstAndLastFragments()
    {
        var document = Parse("<div style='width: 210px; columns: 2; column-gap: 10px'><div id=a style='border: 5px solid; height: 30px'></div></div>");
        var fragments = GetFragments(document, "a");
        Assert.Equal(2, fragments.Count);
        Assert.Equal(5, fragments[0].Border.Top);
        Assert.Equal(0, fragments[0].Border.Bottom);
        Assert.Equal(0, fragments[1].Border.Top);
        Assert.Equal(5, fragments[1].Border.Bottom);
    }

    [Fact]
    public void BoxDecorationBreakClone_EveryFragmentHasTheEdges()
    {
        var document = Parse("<div style='width: 210px; height: 30px; columns: 2; column-gap: 10px; column-fill: auto'><div id=a style='border: 5px solid; box-decoration-break: clone'><div style='height: 15px'></div><div style='height: 15px'></div></div></div>");
        var fragments = GetFragments(document, "a");
        Assert.Equal(2, fragments.Count);
        Assert.Equal(5, fragments[0].Border.Top);
        Assert.Equal(5, fragments[0].Border.Bottom);
        Assert.Equal(5, fragments[1].Border.Top);
        Assert.Equal(5, fragments[1].Border.Bottom);
    }

    [Fact]
    public void BoxDecorationBreakClone_EdgesTallerThanTheColumns()
    {
        // The repeated borders (10px) do not fit in the columns (1px at least): each fragment has 1px of the content of the box
        // and overflows its column; no fragment has the borders only
        var document = Parse("<div style='width: 320px; height: 0; columns: 3; column-gap: 10px; column-fill: auto'><div id=a style='height: 2px; border: 5px solid; box-decoration-break: clone'></div></div>");
        var fragments = GetFragments(document, "a");
        Assert.Equal(2, fragments.Count);
        Assert.All(fragments, fragment => Assert.Equal(11, fragment.Size.Height));
        Assert.All(fragments, fragment => Assert.Equal(new Sides<double>(5, 5, 5, 5), fragment.Border));
    }

    [Fact]
    public void OverflowClip_OverflowingContentIsNotFragmented()
    {
        var document = Parse("""
            <div style='width: 320px; height: 100px; columns: 3; column-gap: 10px; column-fill: auto'>
              <div style='overflow: clip; height: 150px'><div style='height: 150px'></div><div id=a style='height: 100px'></div></div>
            </div>
            """);
        Assert.Equal([Rect(110, 50, 100, 100)], GetClientRects(document, "a"));
    }

    [Fact]
    public void AlignContent_AlignsTheColumns()
    {
        var document = Parse("<div style='width: 210px; height: 100px; columns: 2; column-gap: 10px; align-content: end'><div id=a style='height: 40px'></div></div>");
        Assert.Equal([Rect(0, 80, 100, 20), Rect(110, 80, 100, 20)], GetClientRects(document, "a"));
    }

    [Fact]
    public void ColumnHeight_WrapsTheColumnsInRows()
    {
        // https://drafts.csswg.org/css-multicol-2/#ch: column-height fixes the block size of the rows, column-wrap: auto wraps the
        // columns; the content of the last row is balanced (column-fill: balance), and the row keeps its block size
        var document = Parse("<div id=mc style='width: 210px; columns: 2; column-gap: 10px; column-height: 50px; row-gap: 10px'><div id=a style='height: 150px'></div></div>");
        Assert.Equal([Rect(0, 0, 100, 50), Rect(110, 0, 100, 50), Rect(0, 60, 100, 25), Rect(110, 60, 100, 25)], GetClientRects(document, "a"));
        Assert.Equal(110, Get(document, "mc").OffsetHeight);

        document = Parse("<div id=mc style='width: 210px; columns: 2; column-gap: 10px; column-height: 50px; row-gap: 10px; column-fill: auto'><div id=a style='height: 150px'></div></div>");
        Assert.Equal([Rect(0, 0, 100, 50), Rect(110, 0, 100, 50), Rect(0, 60, 100, 50)], GetClientRects(document, "a"));
        Assert.Equal(110, Get(document, "mc").OffsetHeight);
    }

    [Fact]
    public void AbsolutelyPositionedBox_IsFragmented()
    {
        var document = Parse("""
            <div style='position: relative; width: 210px; height: 100px; columns: 2; column-gap: 10px; column-fill: auto'>
              <div style='height: 80px'></div>
              <div style='position: relative; height: 20px'><div id=a style='position: absolute; top: 0; width: 10px; height: 40px'></div></div>
            </div>
            """);
        Assert.Equal([Rect(0, 80, 10, 20), Rect(110, 0, 10, 20)], GetClientRects(document, "a"));
    }

    [Fact]
    public void ColumnSpannerInANestedBlock_IsNotDuplicated()
    {
        var document = Parse("""
            <style>
              .relpos { position: relative; }
              .columns { column-count: 2; column-fill: auto; column-gap: 10px; width: 210px; height: 100px; }
              .t { position: absolute; width: 10px; height: 10px; }
            </style>
            <div class="columns relpos"><div style="height: 40px"></div><div class=relpos><div style="column-span: all"><div class=relpos><div id=t1 class=t></div></div></div></div></div>
            """);

        // The block that contains the spanner is not sliced: the spanner is placed by the multi-column container only
        Assert.Single(Get(document, "t1").GetClientRects());
    }

    [Fact]
    public void Spanner_InsideABlock_MarginsDoNotCollapseWithTheBlock()
    {
        // WPT css/css-multicol/multicol-span-all-007.html: the margins of a spanner do not collapse with the ones of its parent
        var document = Parse("""
            <div style='columns: 2; column-gap: 0; width: 200px'>
              <div style='height: 10px'></div>
              <div id=wrapper>
                <div id=spanner style='column-span: all; height: 10px; margin: 20px 0'></div>
              </div>
              <div id=last style='height: 10px'></div>
            </div>
            """);
        // The first row is balanced (5px), the spanner is 20px below it
        Assert.Equal(Rect(0, 25, 200, 10), document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById("spanner")!));
        Assert.Equal(55, document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById("last")!)!.Value.Y);
    }

    [Fact]
    public void Spanner_MarginsCollapseWithTheAdjacentSpannerOnly()
    {
        // https://drafts.csswg.org/css-multicol-1/#spanning-columns: "margins of two adjacent spanners collapse with each other";
        // the margins of the content of the columns do not collapse with the ones of a spanner (they are kept after it)
        var document = Parse("""
            <div id=mc style='width: 200px; columns: 2; column-gap: 0'>
              <div style='height: 40px'></div>
              <div id=s1 style='column-span: all; height: 10px; margin-bottom: 20px'></div>
              <div id=s2 style='column-span: all; height: 10px; margin: 30px 0 10px'></div>
              <div id=b style='height: 40px; margin-top: 10px'></div>
            </div>
            """);
        Assert.Equal(Rect(0, 20, 200, 10), GetBoundingRect(document, "s1"));
        Assert.Equal(Rect(0, 60, 200, 10), GetBoundingRect(document, "s2"));
        Assert.Equal([Rect(0, 90, 100, 15), Rect(100, 80, 100, 25)], GetClientRects(document, "b"));
        Assert.Equal(105, Get(document, "mc").OffsetHeight);
    }

    [Fact]
    public void Spanner_MarginCollapsesWithTheMarginOfItsParent()
    {
        // WPT css/css-multicol/multicol-span-all-margin-nested-002.xht: the margin of a spanner that is the first content of its
        // parent collapses with the margin of the parent, not with the margin of the spanner before the parent
        var document = Parse("""
            <div style='width: 200px; columns: 2; column-gap: 0'>
              <div style='height: 40px'></div>
              <div id=s1 style='column-span: all; height: 10px; margin-bottom: 20px'></div>
              <div style='margin-top: 30px'><div id=s2 style='column-span: all; height: 10px; margin-top: 20px'></div></div>
            </div>
            """);
        Assert.Equal(Rect(0, 20, 200, 10), GetBoundingRect(document, "s1"));
        Assert.Equal(Rect(0, 80, 200, 10), GetBoundingRect(document, "s2"));
    }

    [Fact]
    public void Spanner_IsBelowTheFloatsAndTheOverflowingContentBeforeIt()
    {
        // The floats and the content that overflows a box before a spanner are in the row of columns before the spanner
        var document = Parse("""
            <div style='width: 200px; columns: 2; column-gap: 0'>
              <div id=f style='float: left; width: 50px; height: 60px'></div>
              <div id=s style='column-span: all; height: 10px'></div>
            </div>
            <div style='width: 200px; columns: 2; column-gap: 0'>
              <div style='height: 10px'><div id=a style='height: 80px'></div></div>
              <div id=b style='height: 10px'></div>
              <div id=s2 style='column-span: all; height: 10px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 30), Rect(100, 0, 50, 30)], GetClientRects(document, "f"));
        Assert.Equal(Rect(0, 30, 200, 10), GetBoundingRect(document, "s"));
        Assert.Equal([Rect(0, 40, 100, 40), Rect(100, 40, 100, 40)], GetClientRects(document, "a"));
        Assert.Equal(Rect(0, 50, 100, 10), GetBoundingRect(document, "b"));
        Assert.Equal(Rect(0, 80, 200, 10), GetBoundingRect(document, "s2"));
    }

    [Fact]
    public void Spanner_InterruptsTheBoxThatContainsIt()
    {
        // WPT css/css-multicol/multicol-span-all-children-height-004a.html: a box with a definite block size continues after the
        // spanner it contains, with the block size that remains
        var document = Parse("""
            <div style='width: 200px; columns: 2; column-gap: 0'>
              <div id=box style='height: 90px'>
                <div style='height: 40px'></div>
                <div id=s style='column-span: all; height: 10px'></div>
                <div id=b style='height: 40px'></div>
              </div>
              <div id=c style='height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 100, 20), Rect(100, 0, 100, 20), Rect(0, 30, 100, 35), Rect(100, 30, 100, 15)], GetClientRects(document, "box"));
        Assert.Equal(Rect(0, 20, 200, 10), GetBoundingRect(document, "s"));
        Assert.Equal([Rect(0, 30, 100, 35), Rect(100, 30, 100, 5)], GetClientRects(document, "b"));
        Assert.Equal([Rect(100, 45, 100, 20)], GetClientRects(document, "c"));

        // WPT css/css-multicol/multicol-span-all-children-height-009.html: the content after a box that ends before the spanner it
        // contains is after the spanner
        document = Parse("""
            <div style='width: 200px; columns: 2; column-gap: 0'>
              <div style='height: 10px'>
                <div style='height: 40px'></div>
                <div id=s style='column-span: all; height: 10px'></div>
              </div>
              <div id=c style='height: 20px'></div>
            </div>
            """);
        Assert.Equal(Rect(0, 20, 200, 10), GetBoundingRect(document, "s"));
        Assert.Equal([Rect(0, 30, 100, 10), Rect(100, 30, 100, 10)], GetClientRects(document, "c"));
    }

    [Fact]
    public void Spanner_ContentAfterItWithANegativeMarginIsInTheNextRow()
    {
        // WPT css/css-multicol/multicol-span-all-015.html: the margin of the content after a spanner is kept: a negative margin
        // moves the box above its row of columns
        var document = Parse("""
            <div id=mc style='width: 200px; columns: 2; column-gap: 0'>
              <div style='height: 30px'></div>
              <div id=s style='column-span: all; height: 10px'></div>
              <div id=b style='height: 60px; margin-top: -20px'></div>
            </div>
            """);
        Assert.Equal(Rect(0, 15, 200, 10), GetBoundingRect(document, "s"));
        Assert.Equal([Rect(0, 5, 100, 40), Rect(100, 25, 100, 20)], GetClientRects(document, "b"));
        Assert.Equal(45, Get(document, "mc").OffsetHeight);
    }

    [Fact]
    public void Spanner_InABoxWithATransform_IsNotASpanner()
    {
        // WPT css/css-multicol/multicol-span-all-010.html: as in Blink, no spanner in a box that is a containing block for the fixed positioned boxes
        var document = Parse("<div style='width: 200px; columns: 2; column-gap: 0'><div style='transform: scale(1)'><div id=s style='column-span: all; height: 40px'></div></div></div>");
        Assert.Equal([Rect(0, 0, 100, 20), Rect(100, 0, 100, 20)], GetClientRects(document, "s"));
    }

    [Fact]
    public void IntrinsicSize_SpannersAndColumnWidth()
    {
        // The spanners are not in a column: the container is at least as wide as they are; the max-content size
        // of a container without column count is the one of its contents, when it is larger than its column-width
        var document = Parse("""
            <div id=mc style='width: fit-content; columns: 3; column-gap: 0'>
              <div style='width: 20px; height: 10px'></div>
              <div style='column-span: all'><div style='width: 100px; height: 10px'></div></div>
            </div>
            <div id=mc2 style='width: max-content; column-width: 80px; column-gap: 0'><div style='width: 100px; height: 10px'></div></div>
            <div id=mc3 style='width: max-content; column-width: 80px; column-gap: 0'><div style='width: 20px; height: 10px'></div></div>
            """);
        Assert.Equal(100, Get(document, "mc").OffsetWidth);
        Assert.Equal(100, Get(document, "mc2").OffsetWidth);
        Assert.Equal(80, Get(document, "mc3").OffsetWidth);
    }

    [Fact]
    public void ColumnFillAuto_WithAMaximumBlockSize()
    {
        // WPT css/css-multicol/columnfill-auto-max-height-003.html: the columns are filled up to the maximum block size, and the
        // container is as tall as its content
        var document = Parse("""
            <div id=mc style='width: 200px; columns: 2; column-gap: 0; column-fill: auto; max-height: 100px'><div id=a style='height: 60px'></div></div>
            <div id=mc2 style='width: 200px; columns: 2; column-gap: 0; column-fill: auto; max-height: 100px'><div id=b style='height: 150px'></div></div>
            """);
        Assert.Equal([Rect(0, 0, 100, 60)], GetClientRects(document, "a"));
        Assert.Equal(60, Get(document, "mc").OffsetHeight);
        Assert.Equal([Rect(0, 60, 100, 100), Rect(100, 60, 100, 50)], GetClientRects(document, "b"));
        Assert.Equal(100, Get(document, "mc2").OffsetHeight);
    }

    [Fact]
    public void BalancedColumns_TheMarginsAtTheBreaksAreTruncated()
    {
        // https://drafts.csswg.org/css-break-3/#break-margins: a column may end in the margins between two boxes (the content of
        // the columns is 20 + 60, 60 and 60px)
        var document = Parse("""
            <div id=mc style='width: 300px; columns: 3; column-gap: 0'>
              <div id=a style='height: 60px; margin-top: 20px'></div>
              <div id=b style='height: 60px; margin-top: 20px'></div>
              <div id=c style='height: 60px; margin-top: 20px'></div>
            </div>
            """);
        Assert.Equal(80, Get(document, "mc").OffsetHeight);
        Assert.Equal(Rect(0, 20, 100, 60), GetBoundingRect(document, "a"));
        Assert.Equal(Rect(100, 0, 100, 60), GetBoundingRect(document, "b"));
        Assert.Equal(Rect(200, 0, 100, 60), GetBoundingRect(document, "c"));
    }

    [Fact]
    public void ColumnHeight_SpannersAreInTheRows()
    {
        // WPT css/css-multicol/column-height-018.html: the rows are at fixed positions; a spanner that does not fit in what remains
        // of its row is in the next row, and the content after it is in the next row too
        var document = Parse("""
            <div id=mc style='width: 200px; columns: 2; column-gap: 0; column-height: 20px; row-gap: 10px'>
              <div id=a style='height: 20px'></div>
              <div id=s style='column-span: all; height: 25px'></div>
              <div id=b style='height: 60px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 100, 10), Rect(100, 0, 100, 10)], GetClientRects(document, "a"));
        Assert.Equal(Rect(0, 30, 200, 25), GetBoundingRect(document, "s"));
        Assert.Equal([Rect(0, 60, 100, 20), Rect(100, 60, 100, 20), Rect(0, 90, 100, 10), Rect(100, 90, 100, 10)], GetClientRects(document, "b"));
        Assert.Equal(110, Get(document, "mc").OffsetHeight);

        // WPT css/css-multicol/column-height-020.html: a spanner that fits is after the content of its row, and the content after
        // it fills what remains of the row
        document = Parse("""
            <div style='width: 200px; columns: 2; column-gap: 0; column-height: 20px; row-gap: 10px'>
              <div id=a style='height: 50px'></div>
              <div id=s style='column-span: all; height: 10px'></div>
              <div id=b style='height: 70px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 100, 20), Rect(100, 0, 100, 20), Rect(0, 30, 100, 5), Rect(100, 30, 100, 5)], GetClientRects(document, "a"));
        Assert.Equal(Rect(0, 35, 200, 10), GetBoundingRect(document, "s"));
        Assert.Equal([Rect(0, 45, 100, 5), Rect(100, 45, 100, 5), Rect(0, 60, 100, 20), Rect(100, 60, 100, 20), Rect(0, 90, 100, 10), Rect(100, 90, 100, 10)], GetClientRects(document, "b"));
    }

    [Fact]
    public void ColumnWrap_TheForcedBreaksWrapTheColumnsOfAContainerWithoutBlockSize()
    {
        // WPT css/css-multicol/column-wrap-no-constraints-002.html: each row is as tall as its content
        var document = Parse("""
            <div id=mc style='width: 200px; columns: 2; column-gap: 0; column-wrap: wrap; row-gap: 10px'>
              <div id=a style='height: 20px; break-after: column'></div>
              <div id=b style='height: 30px; break-after: column'></div>
              <div id=c style='height: 50px; break-after: column'></div>
              <div id=d style='height: 10px'></div>
            </div>
            """);
        Assert.Equal(Rect(0, 0, 100, 20), GetBoundingRect(document, "a"));
        Assert.Equal(Rect(100, 0, 100, 30), GetBoundingRect(document, "b"));
        Assert.Equal(Rect(0, 40, 100, 50), GetBoundingRect(document, "c"));
        Assert.Equal(Rect(100, 40, 100, 10), GetBoundingRect(document, "d"));
        Assert.Equal(90, Get(document, "mc").OffsetHeight);
    }

    [Fact]
    public void NestedMulticol_IsFragmentedByTheOuterColumns()
    {
        // https://drafts.csswg.org/css-multicol-1/#nested-multicol: the row of the inner container is as tall as what remains of the
        // outer column (2 x 40px), and its content continues in a row of the next outer column (balanced: 2 x 60px)
        var document = Parse("""
            <div style='width: 200px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div style='height: 60px'></div>
              <div id=inner style='columns: 2; column-gap: 0'><div id=b style='height: 200px'></div></div>
              <div id=c style='height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 60, 100, 40), Rect(100, 0, 100, 60)], GetClientRects(document, "inner"));
        Assert.Equal([Rect(0, 60, 50, 40), Rect(50, 60, 50, 40), Rect(100, 0, 50, 60), Rect(150, 0, 50, 60)], GetClientRects(document, "b"));
        Assert.Equal([Rect(100, 60, 100, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void NestedMulticol_TheOuterColumnsAreBalancedWithTheInnerRows()
    {
        // WPT css/css-multicol/multicol-fill-balance-026.html: the inner columns fill the outer columns (5 x 2 columns of 100px)
        var document = Parse("""
            <div id=outer style='width: 200px; columns: 5; column-gap: 0'>
              <div id=inner style='columns: 2; column-gap: 0; column-fill: auto'><div id=b style='height: 1000px'></div></div>
            </div>
            """);
        Assert.Equal(100, Get(document, "outer").OffsetHeight);
        Assert.Equal(5, GetClientRects(document, "inner").Count);
        Assert.Equal(10, GetClientRects(document, "b").Count);
        Assert.Equal(Rect(180, 0, 20, 100), GetClientRects(document, "b")[9]);
    }

    [Fact]
    public void NestedMulticol_SpannersAreFragmentedByTheOuterColumns()
    {
        // WPT css/css-multicol/spanner-fragmentation-000.html
        var document = Parse("""
            <div style='width: 200px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div id=inner style='columns: 2; column-gap: 0'>
                <div id=a style='height: 40px'></div>
                <div id=s1 style='column-span: all; height: 60px'></div>
                <div id=s2 style='column-span: all; height: 60px'></div>
              </div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 20), Rect(50, 0, 50, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(0, 20, 100, 60)], GetClientRects(document, "s1"));
        Assert.Equal([Rect(0, 80, 100, 20), Rect(100, 0, 100, 40)], GetClientRects(document, "s2"));
        Assert.Equal([Rect(0, 0, 100, 100), Rect(100, 0, 100, 40)], GetClientRects(document, "inner"));

        // WPT css/css-multicol/spanner-fragmentation-010.html: a forced break before a spanner breaks the outer columns
        document = Parse("""
            <div style='width: 200px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div style='height: 50px'></div>
              <div style='columns: 2; column-gap: 0'>
                <div id=b style='height: 100px'></div>
                <div id=s style='column-span: all; height: 100px; break-before: column'></div>
              </div>
            </div>
            """);
        Assert.Equal([Rect(0, 50, 50, 50), Rect(50, 50, 50, 50)], GetClientRects(document, "b"));
        Assert.Equal([Rect(100, 0, 100, 100)], GetClientRects(document, "s"));
    }

    [Fact]
    public void NestedMulticol_DefiniteBlockSizeContinuesInTheOuterColumns()
    {
        // The content box of the inner container (150px) is in two outer columns; its content is balanced in the first one
        var document = Parse("""
            <div style='width: 200px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div id=inner style='columns: 2; column-gap: 0; height: 150px; border-bottom: 10px solid'><div id=a style='height: 40px'></div></div>
              <div id=c style='height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 100, 100), Rect(100, 0, 100, 60)], GetClientRects(document, "inner"));
        Assert.Equal([Rect(0, 0, 50, 20), Rect(50, 0, 50, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(100, 60, 100, 20)], GetClientRects(document, "c"));
    }

    [Fact]
    public void NestedMulticol_ARowThatViolatesARuleIsMovedToTheNextOuterColumn()
    {
        // WPT css/css-multicol/multicol-nested-007.html: the two lines cannot be in two columns (orphans, widows) and do not fit in
        // one column of the 60px that remain in the first outer column
        var document = Parse("""
            <div style='width: 200px; height: 160px; columns: 2; column-gap: 0; column-fill: auto; line-height: 50px; orphans: 2; widows: 2'>
              <div style='height: 100px'></div>
              <div id=inner style='columns: 2; column-gap: 0; column-fill: auto'><span id=l1>x</span><br><span id=l2>x</span></div>
            </div>
            """);
        Assert.Equal([Rect(100, 0, 100, 100)], GetClientRects(document, "inner"));
        Assert.Equal(Rect(100, 20, 10, 10), GetBoundingRect(document, "l1"));
        Assert.Equal(Rect(100, 70, 10, 10), GetBoundingRect(document, "l2"));
    }

    [Fact]
    public void NestedMulticol_TheColumnsOfARowAfterTheColumnMovedToTheNextOuterColumnHaveTheBrokenBoxes()
    {
        // WPT css/css-multicol/multicol-nested-016.html: the three lines cannot start the third inner column (orphans, widows), so
        // they are moved to the next outer column; as in Blink, the inner columns 3 to 5 of the first row are laid out without
        // content progress: the block broken before the lines has a fragment in each of them
        var document = Parse("""
            <div style='width: 100px; height: 100px; columns: 2; column-gap: 0; column-fill: auto; orphans: 2; widows: 2'>
              <div style='contain: size; height: 70px'></div>
              <div style='break-before: avoid; columns: 5; column-gap: 0; column-fill: auto'>
                <div id=a>
                  <div style='height: 60px'></div>
                  <div style='display: inline-block; width: 10px; height: 30px; vertical-align: top'></div><br>
                  <div style='display: inline-block; width: 10px; height: 30px; vertical-align: top'></div><br>
                  <div id=l3 style='display: inline-block; width: 10px; height: 30px; vertical-align: top'></div>
                </div>
              </div>
            </div>
            """);
        Assert.Equal([Rect(0, 70, 10, 30), Rect(10, 70, 10, 30), Rect(20, 70, 10, 30), Rect(30, 70, 10, 30), Rect(40, 70, 10, 30), Rect(50, 0, 10, 90)], GetClientRects(document, "a"));
        Assert.Equal(Rect(50, 60, 10, 30), GetBoundingRect(document, "l3"));
    }

    [Fact]
    public void ItemsThatEndAfterTheirContainer_EndWithTheirContent()
    {
        // Each container of 100px has an item of 400px: the 20 containers are in 10 columns of 200px, and the
        // content of the last ones ends 2 columns after them, as in Blink, not in thousands of columns
        var items = string.Concat(Enumerable.Repeat("<div style='height: 100px; display: flex; align-items: start'><div style='width: 10px'><div style='height: 200px'></div><div style='height: 200px'></div></div></div>", 20));
        var document = Parse($"<div id=c style='columns: 2; column-gap: 0; height: 200px; width: 400px'>{items}</div>");
        Assert.Equal(200 * 12, document.GetElementById("c")!.ScrollWidth);
    }

    [Fact]
    public void ItemsThatEndAfterTheirTrack_BesideAFloatThatEndsAfterTheTrack_EndWithTheirContent()
    {
        // The columns can break between the lines of the float, before the end of the track: the item ends in the next columns
        var lines = string.Concat(Enumerable.Repeat("x<br>", 4));
        var blocks = string.Concat(Enumerable.Repeat("<div style='height: 20px'></div>", 25));
        var document = Parse($"<div id=c style='columns: 2; column-gap: 0; column-fill: auto; height: 300px; width: 400px; line-height: 16px'><div style='float: left'>{lines}</div><div style='display: grid; grid-template-rows: 60px; align-items: start'><div>{blocks}</div></div></div>");
        Assert.True(document.GetElementById("c")!.ScrollWidth <= 600);
    }

    [Fact]
    public void NestedMulticol_ContainersNestedTooDeeplyAreMonolithic()
    {
        // Each fragmentation context lays out the content of the containers nested in it again to fragment them: a container
        // nested in more than 4 of them is monolithic (its columns are laid out as in a container that is not nested), so that
        // the cost of the layout does not grow exponentially with the depth
        static string CreateNestedContainers(int depth)
        {
            var html = "<div id=d0 style='width: 1600px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>";
            for (var i = 1; i <= depth; i++)
            {
                html += $"<div id=d{i} style='columns: 2; column-gap: 0'>";
            }

            return html + "<div id=b style='height: 1600px'></div>";
        }

        // (the container nested in 4 fragmentation contexts is fragmented by them: 8 outer columns of 100px)
        var document = Parse(CreateNestedContainers(4));
        Assert.Equal(8, GetClientRects(document, "d4").Count);
        Assert.Equal(Rect(700, 0, 100, 100), GetClientRects(document, "d4")[7]);
        Assert.Equal(16, GetClientRects(document, "b").Count);

        // (the container nested in 5 fragmentation contexts is laid out in a single column of the container that contains it)
        document = Parse(CreateNestedContainers(16));
        Assert.Equal([Rect(0, 0, 50, 800)], GetClientRects(document, "d5"));
        Assert.Equal([Rect(0, 0, 800, 100)], GetClientRects(document, "d1"));
    }

    [Fact]
    public void NestedMulticol_BalancedColumnsAfterABreakInATable_HaveTheHeaderThatTheTableRepeats()
    {
        // The header is not taller than a quarter of the columns where the table starts: it is repeated. The columns of the second outer
        // column are balanced with it at their start, although the balancing tried shorter columns that do not repeat it
        var document = Parse("""
            <style>table { border-spacing: 0 } thead, tr, #d { break-inside: avoid } td { padding: 0 }</style>
            <div style="columns: 2; column-gap: 0; height: 240px; column-fill: balance">
            <div id=n style="columns: 2; column-gap: 0"><table><thead><tr><td style="height: 50px"></thead>
             <tbody><tr id=r0><td style="height: 95px"><tr id=r1><td style="height: 120px"><tr id=r2><td style="height: 80px"></table></div>
            <div id=d style="height: 148px"></div></div>
            """);
        Assert.Equal([Rect(0, 0, 400, 240), Rect(400, 0, 400, 130)], GetClientRects(document, "n"));
        Assert.Equal([Rect(0, 50, 0, 95)], GetClientRects(document, "r0"));
        Assert.Equal([Rect(200, 50, 0, 120)], GetClientRects(document, "r1"));
        Assert.Equal([Rect(400, 50, 0, 80)], GetClientRects(document, "r2"));
        Assert.Equal([Rect(800, 0, 400, 148)], GetClientRects(document, "d"));
    }

    [Fact]
    public void NestedMulticol_BalancedColumnsAfterABreakInATable_DoNotHaveTheHeaderThatTheTableDoesNotRepeat()
    {
        // The header is taller than a quarter of the columns where the table starts: it is not repeated. The balancing also tries taller
        // columns, where it is
        var document = Parse("""
            <style>table { border-spacing: 0 } thead, tr, #d { break-inside: avoid } td { padding: 0; width: 20px }</style>
            <div style="columns: 2; column-gap: 0; height: 165px; column-fill: auto">
            <div id=n style="columns: 3; column-gap: 0"><table><thead><tr><td style="height: 65px"></thead>
             <tbody><tr id=r0><td style="height: 10px"><tr id=r1><td style="height: 125px"><tr id=r2><td style="height: 95px"><tr id=r3><td style="height: 120px"><tr id=r4><td style="height: 90px"></table></div>
            <div id=d style="height: 80px"></div></div>
            """);
        Assert.Equal([Rect(0, 0, 400, 165), Rect(400, 0, 400, 120)], GetClientRects(document, "n"));
        Assert.Equal([0, 0, 0, 0], new[] { "r1", "r2", "r3", "r4" }.Select(id => GetClientRects(document, id).Single().Y));
        Assert.Equal([Rect(800, 0, 400, 80)], GetClientRects(document, "d"));
    }

    [Fact]
    public void NestedMulticol_BalancedColumnsAfterABreakInABoxWithClonedEdges_HaveTheEdgesAtTheirStart()
    {
        // The box starts again with its padding in each column: the columns after a break are balanced with it
        var document = Parse("""
            <style>#c > div, #d { break-inside: avoid }</style>
            <div style="columns: 2; column-gap: 0; width: 600px; height: 245px"><div id=n style="columns: 2; column-gap: 0"><div id=c style="box-decoration-break: clone; padding: 20px 0">
            <div style="height: 100px"></div><div style="height: 125px"></div><div id=b2 style="height: 145px"></div><div id=b3 style="height: 60px"></div></div></div><div id=d style="height: 10px"></div></div>
            """);
        Assert.Equal([Rect(0, 0, 300, 195), Rect(300, 0, 300, 185)], GetClientRects(document, "n"));
        Assert.Equal([Rect(300, 20, 150, 145)], GetClientRects(document, "b2"));
        Assert.Equal([Rect(450, 20, 150, 60)], GetClientRects(document, "b3"));
        Assert.Equal([Rect(300, 185, 300, 10)], GetClientRects(document, "d"));
    }

    [Fact]
    public void NestedMulticol_TheTrialsOfTheBalancingShareTheLayoutsAndTheProgressOfTheInnerContainers()
    {
        // The strip that the balancing breaks is laid out once for the layouts of the outer strips in the same space, and the
        // balancing of the outer columns does not balance the same part of an inner container again
        var html = string.Concat(Enumerable.Repeat("<div style='columns: 2'>some words of text ", 8));
        Parse(html).GetLayoutEngine().EnsureLayout();
        var engine = Parse(html).GetLayoutEngine();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        engine.EnsureLayout();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.True(engine.BoxLayoutCount is > 0 and < 300, $"{engine.BoxLayoutCount} boxes are laid out");
        Assert.True(allocated < 4_000_000, $"{allocated} bytes are allocated");
    }

    [Fact(Timeout = 60_000)]
    public async Task NestedMulticol_TheNumberOfInnerColumnsIsLimited()
    {
        await Task.Yield();

        // Rows of 1px for a tall content: 100 rows in each outer column, until the inner container has the maximum number of
        // columns; its last column has the rest of the content
        var document = Parse("""
            <div style='width: 100px; height: 100px; columns: 1; column-gap: 0; column-fill: auto'>
              <div style='columns: 1; column-gap: 0; column-height: 1px; row-gap: 0'><div id=a style='height: 10000000px'></div></div>
              <div id=c style='height: 20px'></div>
            </div>
            """);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var rects = GetClientRects(document, "a");
        Assert.Equal(ColumnBreaker.MaxFragmentainers, rects.Count);
        Assert.Equal(Rect(0, 0, 100, 1), rects[0]);
        Assert.Equal(Rect(9_900, 99, 100, 10_000_000 - (ColumnBreaker.MaxFragmentainers - 1)), rects[^1]);
        Assert.Equal([Rect(10_000, 0, 100, 20)], GetClientRects(document, "c"));
    }

    [Theory(Timeout = 60_000)]
    [InlineData("height: 1px")]
    [InlineData("column-height: 1px")]
    public async Task Spanners_TheNumberOfColumnsOfTheContainerIsLimited(string style)
    {
        await Task.Yield();

        // Sets of columns of 1px for a tall content: the container has the maximum number of columns, then a single column for
        // each set; the last column of a set has the rest of its content
        var document = Parse($"""
            <div style='width: 100px; columns: 1; column-gap: 0; row-gap: 0; {style}'>
              <div id=a style='height: 20000px'></div>
              <div style='column-span: all; height: 1px'></div>
              <div id=b style='height: 20000px'></div>
              <div style='column-span: all; height: 1px'></div>
              <div id=c style='height: 20000px'></div>
            </div>
            """);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var a = GetClientRects(document, "a");
        Assert.Equal(ColumnBreaker.MaxFragmentainers, a.Count);
        Assert.Equal(20_000 - (ColumnBreaker.MaxFragmentainers - 1), a[^1].Height);
        Assert.Equal(20_000, Assert.Single(GetClientRects(document, "b")).Height);
        Assert.Equal(20_000, Assert.Single(GetClientRects(document, "c")).Height);
    }

    [Fact]
    public void NestedMulticol_AbsolutelyPositionedBoxesAreInTheSequenceOfTheInnerColumns()
    {
        // WPT css/css-break/out-of-flow-in-multicolumn-021.html: the box starts 250px after the start of its containing block, in
        // the third inner column. The inner columns are as tall as the outer column (the container has no in-flow content: its
        // block size is 0), and the columns created for the box are in new rows in the next outer columns
        var document = Parse("""
            <div id=outer style='width: 200px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div id=inner style='columns: 2; column-gap: 0; column-fill: auto'>
                <div style='position: relative'><div id=a style='position: absolute; top: 250px; width: 50px; height: 300px'></div></div>
              </div>
              <div id=c style='height: 20px'></div>
            </div>
            """);
        Assert.Equal([Rect(100, 50, 50, 50), Rect(150, 0, 50, 100), Rect(200, 0, 50, 100), Rect(250, 0, 50, 50)], GetClientRects(document, "a"));
        Assert.Equal(0, Get(document, "inner").OffsetHeight);
        Assert.Equal([Rect(0, 0, 100, 20)], GetClientRects(document, "c"));

        // The boxes use the columns of the in-flow content first: the last row has room for one more column
        document = Parse("""
            <div style='width: 200px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div style='height: 40px'></div>
              <div id=inner style='columns: 2; column-gap: 0; column-fill: auto'>
                <div style='position: relative; height: 30px'><div id=a style='position: absolute; top: 0; width: 50px; height: 200px'></div></div>
              </div>
            </div>
            """);
        // (the row of the second outer column is in an empty fragment of the container, which has ended)
        Assert.Equal([Rect(0, 40, 100, 30), Rect(100, 0, 100, 0)], GetClientRects(document, "inner"));
        Assert.Equal([Rect(0, 40, 50, 60), Rect(50, 40, 50, 60), Rect(100, 0, 50, 80)], GetClientRects(document, "a"));
    }

    [Fact]
    public void NestedMulticol_AbsolutelyPositionedBoxesContinueAfterASpanner()
    {
        // WPT css/css-break/out-of-flow-in-multicolumn-117.html: the row before the spanner is balanced with the box (2 x 20px),
        // which uses all its columns
        var document = Parse("""
            <div style='width: 200px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div style='height: 40px'></div>
              <div id=inner style='columns: 2; column-gap: 0; column-fill: auto'>
                <div id=r style='position: relative; height: 20px'><div id=a style='position: absolute; top: 0; width: 50px; height: 40px'></div></div>
                <div id=s style='column-span: all; height: 40px'></div>
              </div>
            </div>
            """);
        Assert.Equal(Rect(0, 40, 50, 20), GetClientRects(document, "r")[0]);
        Assert.Equal([Rect(0, 40, 50, 20), Rect(50, 40, 50, 20)], GetClientRects(document, "a"));
        Assert.Equal([Rect(0, 60, 100, 40)], GetClientRects(document, "s"));
    }

    [Fact]
    public void NestedMulticol_AbsolutelyPositionedChildrenOfTheContainerAreFragmentedByTheOuterColumns()
    {
        // WPT css/css-break/out-of-flow-in-multicolumn-047.html: the containing block of the box is the nested container, not
        // a box of its columns
        var document = Parse("""
            <div style='width: 200px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div id=inner style='position: relative; columns: 2; column-gap: 0; column-fill: auto'>
                <div id=a style='position: absolute; top: 50px; width: 100px; height: 100px'></div>
                <div id=b style='height: 150px'></div>
              </div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 100), Rect(50, 0, 50, 50)], GetClientRects(document, "b"));
        Assert.Equal([Rect(0, 50, 100, 50), Rect(100, 0, 100, 50)], GetClientRects(document, "a"));
    }

    [Fact]
    public void NestedMulticol_StaticPositionOfABoxWhoseContainingBlockIsOutsideOfTheContainer()
    {
        // WPT css/css-break/out-of-flow-in-multicolumn-040.html: the static position is in the third inner column, which is in
        // the second outer column (the container is laid out in the outer strip with two balanced columns of 125px)
        var document = Parse("""
            <div style='width: 200px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div style='position: relative'>
                <div style='columns: 2; column-gap: 0; column-fill: auto'>
                  <div style='height: 250px'></div>
                  <div id=a style='position: absolute; width: 10px; height: 20px'></div>
                </div>
              </div>
            </div>
            """);
        Assert.Equal([Rect(100, 50, 10, 20)], GetClientRects(document, "a"));
    }

    [Fact]
    public void AbsolutelyPositionedBox_StretchedInAContainingBlockInterruptedByASpanner()
    {
        // WPT css/css-break/out-of-flow-in-multicolumn-018.html: the box is as tall as the fragments of its containing block
        // (360px), which the spanner interrupts
        var document = Parse("""
            <div style='width: 100px; height: 200px; columns: 2; column-gap: 0; column-fill: auto'>
              <div style='position: relative; height: 360px'>
                <div style='height: 180px'></div>
                <div style='column-span: all; height: 20px'></div>
                <div id=a style='position: absolute; top: 0; bottom: 0; width: 50px'></div>
              </div>
            </div>
            """);
        Assert.Equal([Rect(0, 0, 50, 90), Rect(50, 0, 50, 90), Rect(0, 110, 50, 90), Rect(50, 110, 50, 90)], GetClientRects(document, "a"));
    }

    [Fact]
    public void AbsolutelyPositionedBox_StaticPositionInTheContentsThatOverflowItsContainingBlock()
    {
        // WPT css/css-break/out-of-flow-in-multicolumn-120.html: the static position follows the breaks of the contents of the
        // containing block (a parallel flow: its block size is specified), 10px after the start of the second column
        var document = Parse("""
            <div style='width: 100px; height: 100px; columns: 2; column-gap: 0; column-fill: auto'>
              <div style='position: relative; height: 50px'>
                <div style='height: 60px'></div>
                <div style='height: 50px'></div>
                <div id=a style='position: absolute; width: 50px; height: 90px'></div>
              </div>
            </div>
            """);
        Assert.Equal([Rect(50, 10, 50, 90)], GetClientRects(document, "a"));
    }

    [Fact]
    public void MarginTrim_TrimsTheMarginsOfTheSpannersAtTheEdgesOfTheContainer()
    {
        // https://drafts.csswg.org/css-box-4/#margin-trim applies to the multi-column containers: the block-start margin of the
        // first spanner and the block-end margin of the last one, when no content of the columns separates them from the edges
        var document = Parse("""
            <div id=a style='columns: 2; column-gap: 0; width: 100px; margin-trim: block'>
              <div id=s1 style='column-span: all; height: 10px; margin: 20px 0'></div>
              <div id=s2 style='column-span: all; height: 10px; margin: 20px 0'></div>
            </div>
            <div id=b style='columns: 2; column-gap: 0; width: 100px; margin-trim: block'>
              <div style='height: 40px'></div>
              <div id=s3 style='column-span: all; height: 10px; margin: 20px 0'></div>
            </div>
            <div id=c style='columns: 2; column-gap: 0; width: 100px; margin-trim: block'>
              <div id=content style='height: 40px; margin: 6px 0'></div>
            </div>
            """);
        Assert.Equal(0, GetBoundingRect(document, "s1").Y);
        Assert.Equal(30, GetBoundingRect(document, "s2").Y);
        Assert.Equal(40, GetBoundingRect(document, "a").Height);

        // The margin of the spanner after the content of the columns is not at the block-start edge
        var b = GetBoundingRect(document, "b");
        Assert.Equal(b.Y + 40, GetBoundingRect(document, "s3").Y);
        Assert.Equal(50, b.Height);

        // The margins of the content of the columns
        Assert.Equal(20, GetBoundingRect(document, "c").Height);
    }

    [Fact]
    public void TextBoxTrim_TrimsTheFirstAndLastLinesOfEachColumn()
    {
        // https://drafts.csswg.org/css-inline-3/#text-box-trim: "each column of a multi-column container". The lines are 20px
        // tall with a half-leading of 5px: 4 lines take 20 * 4 - 10 = 70px in a column, where 3 untrimmed lines would fit
        var document = Parse("""
            <div id=m style='columns: 2; column-gap: 0; column-fill: auto; width: 100px; height: 70px; line-height: 2; text-box-trim: trim-both'>
              <span id=a>x</span><br><span>x</span><br><span>x</span><br><span id=d>x</span><br><span id=e>x</span><br><span id=f>x</span>
            </div>
            """);
        Assert.Equal(Rect(0, 0, 10, 10), GetBoundingRect(document, "a"));
        Assert.Equal(Rect(0, 60, 10, 10), GetBoundingRect(document, "d"));
        Assert.Equal(Rect(50, 0, 10, 10), GetBoundingRect(document, "e"));
        Assert.Equal(Rect(50, 20, 10, 10), GetBoundingRect(document, "f"));
    }

    [Fact]
    public void TextBoxTrim_OfADescendantIsNotAppliedAtTheColumnBreaks()
    {
        // A box with its own text-box-trim on a side trims that side in its first (last) fragment only: here the block-start
        // side of the lines that start the next columns is not trimmed, the block-end side of the last line of a column is
        // (the text-box-trim of the multi-column container)
        var document = Parse("""
            <div style='columns: 2; column-gap: 0; column-fill: auto; width: 100px; height: 65px; line-height: 2; text-box-trim: trim-both'>
              <div style='text-box-trim: trim-start'><span id=a>x</span><br><span>x</span><br><span id=c>x</span><br><span id=d>x</span><br><span id=e>x</span></div>
            </div>
            """);
        Assert.Equal(0, GetBoundingRect(document, "a").Y);
        Assert.Equal(Rect(0, 40, 10, 10), GetBoundingRect(document, "c"));
        Assert.Equal(Rect(50, 5, 10, 10), GetBoundingRect(document, "d"));

        // With box-decoration-break: clone, each fragment of the box is trimmed
        document = Parse("""
            <div style='columns: 2; column-gap: 0; column-fill: auto; width: 100px; height: 50px; line-height: 2'>
              <div style='text-box-trim: trim-both; box-decoration-break: clone'><span id=a>x</span><br><span>x</span><br><span id=c>x</span><br><span id=d>x</span><br><span id=e>x</span></div>
            </div>
            """);
        Assert.Equal(Rect(0, 40, 10, 10), GetBoundingRect(document, "c"));
        Assert.Equal(Rect(50, 0, 10, 10), GetBoundingRect(document, "d"));
    }

    [Fact]
    public void TextBoxTrim_OnlyTrimsTheColumnsAdjacentToTheEdgesOfTheContainer()
    {
        // https://github.com/w3c/csswg-drafts/issues/11363: "Apply text-box-trim to a column box or spanner iff it is adjacent to
        // the relevant edge". The first row of columns is trimmed on its block-start side, the last one on its block-end side
        var document = Parse("""
            <div id=m style='columns: 2; column-gap: 0; width: 100px; line-height: 2; text-box-trim: trim-both'>
              <span id=a>x</span>
              <div id=s style='column-span: all'>x</div>
              <span id=c>x</span><br><span id=d>x</span>
              <div id=t style='column-span: all'>x</div>
              <span id=e>x</span>
            </div>
            """);
        Assert.Equal(Rect(0, 0, 10, 10), GetBoundingRect(document, "a"));
        Assert.Equal(15, GetBoundingRect(document, "s").Y);

        // The columns between the two spanners are not trimmed
        Assert.Equal(Rect(0, 40, 10, 10), GetBoundingRect(document, "c"));
        Assert.Equal(Rect(50, 40, 10, 10), GetBoundingRect(document, "d"));
        Assert.Equal(55, GetBoundingRect(document, "t").Y);
        Assert.Equal(Rect(0, 80, 10, 10), GetBoundingRect(document, "e"));
        Assert.Equal(90, GetBoundingRect(document, "m").Height);
    }

    [Fact]
    public void ContinueDiscard_DiscardsTheOverflowColumns()
    {
        // https://drafts.csswg.org/css-overflow-4/#valdef-continue-discard: the content after the first region break (the end of
        // the last column) is not rendered: the overflow columns, the spanners and the rows after them
        var document = Parse("""
            <div id=multicol style='width: 300px; columns: 3; gap: 0; continue: discard'>
              <div id=a style='height: 10px; break-after: column'></div>
              <div id=b style='height: 10px; break-after: column'></div>
              <div id=c style='height: 10px; break-after: column'></div>
              <div id=d style='height: 20px'></div>
              <div id=spanner style='column-span: all; height: 10px'></div>
              <div id=e style='height: 10px'></div>
            </div>
            """);
        Assert.Equal(10, GetBoundingRect(document, "multicol").Height);
        Assert.Equal(Rect(200, 0, 100, 10), GetBoundingRect(document, "c"));
        Assert.Empty(GetFragments(document, "d"));
        Assert.Empty(GetFragments(document, "spanner"));
        Assert.Empty(GetFragments(document, "e"));
        Assert.Equal(300, Get(document, "multicol").ScrollWidth);
    }

    [Fact]
    public void ContinueDiscard_BlockEllipsisOnTheLastLineBeforeTheRegionBreak()
    {
        var document = Parse("<div id=multicol style='width: 200px; height: 20px; columns: 2; gap: 0; continue: discard; block-ellipsis: ellipsis'>a<br>b<br>c<br>d<br>e</div>");
        var lines = new List<LineBoxFragment>();
        Collect(GetFragments(document, "multicol")[0]);
        Assert.Equal(4, lines.Count);
        Assert.Null(lines[2].BlockEllipsis);
        Assert.NotNull(lines[3].BlockEllipsis);

        void Collect(Fragment fragment)
        {
            foreach (var child in fragment.Children)
            {
                if (child is LineBoxFragment line)
                {
                    lines.Add(line);
                }
                else
                {
                    Collect(child);
                }
            }
        }
    }

    [Fact]
    public void OverflowColumns_ContributeTheirColumnBoxesToTheScrollableOverflow()
    {
        // As in Blink: the scroll container of a multi-column container whose content overflows in overflow columns can scroll to
        // the end of the last column box, not only to the end of its content
        var document = Parse("""
            <div id=scroller style='width: 200px; overflow: hidden'>
              <div style='width: 200px; height: 10px; columns: 2; gap: 0; column-fill: auto'>
                <div style='width: 10px; height: 30px'></div>
              </div>
            </div>
            """);
        Assert.Equal(300, Get(document, "scroller").ScrollWidth);
    }

    [Theory]
    [InlineData("writing-mode: vertical-lr")]
    [InlineData("overflow: hidden")]
    public void GridLanes_OverflowOfAMonolithicItemDoesNotPreventTheOtherItemsFromBreaking(string style)
    {
        var document = Parse($"""
            <div style="columns: 2; column-gap: 0; column-fill: auto; width: 160px; height: 100px">
              <div style="display: grid-lanes; grid-template-rows: auto 20px; width: 80px">
                <div style="width: 40px; height: 150px; grid-row: 1; {style}"></div>
                <div id=parallel style="width: 40px; grid-row: 1"></div>
                <div id=last style="width: 40px; grid-row: 2"></div>
              </div>
            </div>
            """);
        Assert.Equal([100d, 0d], GetClientRects(document, "parallel").Select(rect => rect.Height));
        var last = GetBoundingRect(document, "last");
        Assert.Equal((80d, 0d, 20d), (last.X, last.Y, last.Height));
    }

    [Theory]
    [InlineData("top: 0", 1, 65, 2, 0, 2, 20)]
    [InlineData("", 2, 0, 2, 20, 2, 40)]
    public void AbsolutelyPositionedBoxInAnInlineContainingBlock_BreaksAtTheColumnBoundary(string style, int columnA, double topA, int columnB, double topB, int columnC, double topC)
    {
        var document = Parse($"""
            <div style="position: relative; columns: 2; column-gap: 0; column-fill: auto; width: 400px; height: 100px; font: 20px/30px Ahem">XX<br>XX<br>XX <span id=s style="position: relative">XX<div style="position: absolute; left: 0; width: 100px; line-height: 20px; {style}"><div id=a>A</div><div id=b>B</div><div id=c>C</div></div></span></div>
            """);
        var left = GetBoundingRect(document, "s").X;
        var lines = new[] { "a", "b", "c" }.Select(id => GetBoundingRect(document, id)).Select(rect => (rect.X - left >= 200 ? 2 : 1, rect.Y, rect.Height));
        Assert.Equal([(columnA, topA, 20d), (columnB, topB, 20d), (columnC, topC, 20d)], lines);
    }

    [Fact]
    public void FloatNotAlignedWithTheTextBesideIt_BreaksBetweenItsOwnLines()
    {
        // The lines of the float are 5px after the ones of the text: each of them ends the column at its own break, and the text
        // after the float in the second column is below it
        var document = Parse($"""
            <div style="columns: 3; column-gap: 0; column-fill: auto; width: 300px; height: 100px">
              <div id=float style="float: left; width: 50px; padding-top: 5px">{Lines("f", 12)}</div>
              <div id=text>{Lines("t", 25)}</div>
            </div>
            """);
        Assert.Equal([Rect(0, 5, 30, 10), Rect(0, 85, 30, 10), Rect(100, 0, 30, 10), Rect(100, 20, 30, 10)], new[] { "f0", "f8", "f9", "f11" }.Select(id => GetBoundingRect(document, id)));
        Assert.Equal([Rect(50, 0, 30, 10), Rect(50, 90, 30, 10), Rect(150, 0, 30, 10), Rect(150, 20, 30, 10), Rect(100, 30, 30, 10), Rect(200, 0, 30, 10)], new[] { "t0", "t9", "t10", "t12", "t13", "t20" }.Select(id => GetBoundingRect(document, id)));

        static string Lines(string prefix, int count) => string.Join("<br>", Enumerable.Range(0, count).Select(i => $"<span id={prefix}{i}>XXX</span>"));
    }

    [Fact]
    public void Spanners_TheBalancingOfTheColumnsReadsTheirContents()
    {
        // The columns between two spanners do not read the breaks and the lines of the rest of the content
        Assert.InRange(CountReads(400), 1, 12 * CountReads(50));

        long CountReads(int count)
        {
            var document = Parse("<div style='columns: 2'>" + string.Concat(Enumerable.Repeat("<p>a<br>b</p><p>c</p><h1 style='column-span: all'>d</h1>", count)) + "</div>");
            var engine = document.GetLayoutEngine();
            engine.EnsureLayout();
            return engine.ColumnCandidateReadCount;
        }
    }
}
