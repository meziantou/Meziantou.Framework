using System.Globalization;

namespace Meziantou.Framework.Charts.Tests;

public sealed class PlotTests
{
    [Fact]
    public void Plot_ValidatesItsArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new Plot { Width = 0 });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new Plot { Height = double.NaN });
        Assert.Throws<ArgumentNullException>("mark", () => new Plot().Add(null!));
        Assert.Throws<ArgumentNullException>("stream", () => new Plot().WriteSvg((Stream)null!));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new SvgRenderOptions { Precision = 16 });
        Assert.Throws<ArgumentNullException>("scene", () => SvgSceneRenderer.Render(null!));
        Assert.Throws<ArgumentNullException>("writer", () => SvgSceneRenderer.Render(new Scene(1, 1, "a"), (TextWriter)null!));
        Assert.Throws<ArgumentNullException>("data", () => new BarMark<int>(null!, x: i => i, y: i => i));
        Assert.Throws<ArgumentNullException>("x", () => new BarMark<int>([], x: null!, y: i => i));
        Assert.Throws<ArgumentNullException>("root", () => new PackMark<int>(null!));
        Assert.Throws<ArgumentNullException>("data", () => new ScenePath(null!));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new FacetOptions { Columns = 0 });
    }

    [Fact]
    public void BarWidth_IsAFractionOfTheBand()
    {
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new BarMark<int>([], x: i => i, y: i => i) { BarWidth = 1.5 });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new BarMark<int>([], x: i => i, y: i => i) { BarWidth = double.NaN });

        var plot = new Plot();
        plot.Add(new BarMark<int>([1, 2], x: i => i, y: i => i) { BarWidth = 0.5 });
        var full = new Plot();
        full.Add(new BarMark<int>([1, 2], x: i => i, y: i => i));
        var narrow = GetMarkShapes<SceneRectangle>(plot)[0];
        var wide = GetMarkShapes<SceneRectangle>(full)[0];
        Assert.Equal(wide.Width / 2, narrow.Width, 1e-9);
        Assert.Equal(wide.X + (wide.Width / 4), narrow.X, 1e-9);
    }

    [Fact]
    public void Rules_SpanTheBandOfACategory()
    {
        var plot = new Plot();
        plot.Add(new RectMark<string>(["a", "b"]) { Y = name => name, X1 = _ => 0, X2 = _ => 10, Inset = 0 });
        plot.Add(new RuleXMark<string>(["a"], x: _ => 5) { Y = name => name });
        var band = GetMarkShapes<SceneRectangle>(plot)[0];
        var rule = GetMarkShapes<SceneLine>(plot)[0];

        // A vertical line at 5, from the top to the bottom of the band of "a"
        Assert.Equal(rule.X1, rule.X2);
        Assert.Equal(band.X + (band.Width / 2), rule.X1, 1e-9);
        Assert.Equal(band.Y, Math.Min(rule.Y1, rule.Y2), 1e-9);
        Assert.Equal(band.Y + band.Height, Math.Max(rule.Y1, rule.Y2), 1e-9);
    }

    private static List<T> GetMarkShapes<T>(Plot plot)
        where T : SceneElement
    {
        var marks = plot.CreateScene().Root.Children.OfType<SceneGroup>().Single(group => group.CssClass == "marks");
        return [.. GetShapes(marks).OfType<T>()];
    }

    [Fact]
    public void Plot_AddReturnsThePlotAndKeepsTheOrder()
    {
        var first = new RuleYMark(1);
        var second = new RuleXMark(2);
        var plot = new Plot().Add(first).Add(second);
        Assert.Equal([first, second], plot.Marks);
        Assert.Equal(640, plot.Width);
        Assert.Equal(400, plot.Height);
    }

    [Fact]
    public void Scene_IsRendererNeutral()
    {
        #region Charts_CreateScene
        var plot = new Plot { Title = "Sales" };
        plot.Add(new BarMark<Sale>(SampleData.Sales.Where(sale => sale.Year == 2024), x: sale => sale.Region, y: sale => sale.Amount));

        // The layout, as drawing primitives: rectangles, paths, lines, texts and groups, in pixels
        var scene = plot.CreateScene();
        var bars = scene.Root.Children.OfType<SceneGroup>().Single(group => group.CssClass == "marks");
        Assert.HasCount(4, bars.Children.OfType<SceneGroup>().Single().Children.OfType<SceneRectangle>());
        #endregion

        Assert.Equal("Sales", scene.Title);
        Assert.Equal(SceneColor.White, scene.Background);
        Assert.Equal(SvgSceneRenderer.Render(scene), plot.ToSvg());
    }

    [Fact]
    public void Svg_EscapesTextAndRemovesInvalidCharacters()
    {
        var scene = new Scene(100, 50, "\"Font\" & <co>") { Title = "a < b & \"c\"", Description = "d\u0001e\uD800f😀" };
        scene.Root.Add(new SceneText(0, 10, "x > y\u0000", new SceneFont(10), SceneColor.Black) { Tooltip = "tip & <tip>" });
        var svg = SvgSceneRenderer.Render(scene);
        Assert.Contains("font-family=\"&quot;Font&quot; &amp; &lt;co&gt;\"", svg);
        Assert.Contains("<title>a &lt; b &amp; &quot;c&quot;</title>", svg);
        Assert.Contains("<desc>def😀</desc>", svg);
        Assert.Contains("<title>tip &amp; &lt;tip&gt;</title>x &gt; y</text>", svg);
        _ = System.Xml.Linq.XDocument.Parse(svg);
    }

    [Fact]
    public void Svg_WritesDataAttributesSortedAndEscaped()
    {
        var scene = new Scene(100, 50, "sans-serif");
        var group = scene.Root.Add(new SceneGroup { CssClass = "g" });
        group.SetDataAttribute("series", "a");
        var circle = group.Add(new SceneCircle(5, 5, 5) { Tooltip = "circle" });
        circle.SetDataAttribute("value", "x & \"y\" <z>");
        circle.SetDataAttribute("a.b_c-1", "1");
        circle.SetDataAttribute("removed", "1");
        circle.SetDataAttribute("removed", value: null);
        circle.SetDataAttribute("replaced", "1");
        circle.SetDataAttribute("replaced", "2");
        scene.Root.Add(new SceneText(0, 10, "text", new SceneFont(10), SceneColor.Black)).SetDataAttribute("kind", "label");

        var svg = SvgSceneRenderer.Render(scene);
        Assert.Contains("<g class=\"g\" data-series=\"a\">", svg);
        Assert.Contains("data-a.b_c-1=\"1\" data-replaced=\"2\" data-value=\"x &amp; &quot;y&quot; &lt;z&gt;\"><title>circle</title></circle>", svg);
        Assert.Contains("data-kind=\"label\">text</text>", svg);
        Assert.DoesNotContain("data-removed", svg);
        Assert.HasCount(3, circle.DataAttributes);
        Assert.Empty(scene.Root.DataAttributes);
        _ = System.Xml.Linq.XDocument.Parse(svg);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Region")]
    [InlineData("data:x")]
    [InlineData("a b")]
    [InlineData("caf\u00e9")]
    [InlineData("on\"click")]
    public void SetDataAttribute_RejectsInvalidNames(string name)
    {
        var element = new SceneCircle(0, 0, 1);
        Assert.Throws<ArgumentException>(nameof(name), () => element.SetDataAttribute(name, "value"));
        Assert.Empty(element.DataAttributes);
    }

    [Fact]
    public void Svg_WritesEveryPrimitive()
    {
        var scene = new Scene(100, 100, "sans-serif");
        var gradient = new LinearGradientPaint(0, 0, 100, 0, [new SceneGradientStop(0, SceneColor.Black), new SceneGradientStop(1, SceneColor.White.WithOpacity(0.5))]);
        var group = scene.Root.Add(new SceneGroup { Clip = new SceneBounds(0, 0, 50, 50), Transform = SceneTransform.Rotate(45), Opacity = 0.5, CssClass = "g", Tooltip = "group" });
        group.Add(new SceneRectangle(0, 0, 10, 10) { Fill = gradient, Stroke = gradient, StrokeWidth = 2, StrokeDashArray = [1, 2], LineCap = SceneLineCap.Square, LineJoin = SceneLineJoin.Bevel, CornerRadius = 2 });
        group.Add(new SceneCircle(5, 5, 5) { Fill = SceneColor.Black.WithOpacity(0.25), Stroke = (SceneColor)"#ff0000", LineCap = SceneLineCap.Round, LineJoin = SceneLineJoin.Round, Tooltip = "circle" });
        group.Add(new SceneLine(0, 0, 1, 1) { Stroke = (SceneColor)"#00ff00" });
        group.Add(new ScenePath(new PathBuilder().AddCircle(5, 5, 2).Build()) { FillRule = SceneFillRule.EvenOdd, Fill = (SceneColor)"#0000ff" });
        scene.Root.Add(new SceneGroup { Clip = new SceneBounds(1, 2, 3, 4) });
        scene.Root.Add(new SceneGroup { Transform = SceneTransform.Translate(1, 2) });
        scene.Root.Add(new SceneText(10, 10, "rotated", new SceneFont(10, Weight: SceneFont.BoldWeight), SceneColor.Black) { Rotation = 30, Anchor = SceneTextAnchor.End, Opacity = 0.5, CssClass = "label" });
        scene.Root.Add(new SceneText(10, 10, "middle", new SceneFont(10), SceneColor.Black) { Anchor = SceneTextAnchor.Middle });

        var svg = SvgSceneRenderer.Render(scene, new SvgRenderOptions { IdPrefix = "p", Precision = 3 });
        Assert.Contains("<linearGradient id=\"p-gradient0\" gradientUnits=\"userSpaceOnUse\" x1=\"0\" y1=\"0\" x2=\"100\" y2=\"0\">", svg);
        Assert.Contains("<stop offset=\"1\" stop-color=\"#ffffff\" stop-opacity=\"0.502\"/>", svg);
        Assert.Contains("<g clip-path=\"url(#p-clip0)\">\n<g opacity=\"0.5\" class=\"g\" transform=\"matrix(0.707106781 0.707106781 -0.707106781 0.707106781 0 0)\">\n<title>group</title>\n", svg);
        Assert.Contains("<g clip-path=\"url(#p-clip1)\">\n</g>", svg);
        Assert.Contains("<g transform=\"translate(1 2)\">", svg);
        Assert.Contains("fill=\"url(#p-gradient0)\" stroke=\"url(#p-gradient0)\" stroke-width=\"2\" stroke-dasharray=\"1 2\" stroke-linecap=\"square\" stroke-linejoin=\"bevel\"", svg);
        Assert.Contains("<circle cx=\"5\" cy=\"5\" r=\"5\" fill=\"#000000\" fill-opacity=\"0.251\" stroke=\"#ff0000\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><title>circle</title></circle>", svg);
        Assert.Contains("<line x1=\"0\" y1=\"0\" x2=\"1\" y2=\"1\" stroke=\"#00ff00\"/>", svg);
        Assert.Contains("fill-rule=\"evenodd\"", svg);
        Assert.Contains("text-anchor=\"end\" font-size=\"10\" font-weight=\"bold\" fill=\"#000000\" transform=\"rotate(30 10 10)\" opacity=\"0.5\" class=\"label\"", svg);
        Assert.Contains("text-anchor=\"middle\"", svg);
        Assert.DoesNotContain("<rect width=\"100\"", svg);
        _ = System.Xml.Linq.XDocument.Parse(svg);
    }

    [Fact]
    public void Hierarchy_Stratify()
    {
        #region Charts_HierarchyStratify
        var rows = new[]
        {
            (Id: "root", Parent: (string?)null, Size: 0.0),
            (Id: "a", Parent: "root", Size: 0.0),
            (Id: "a1", Parent: "a", Size: 3.0),
            (Id: "a2", Parent: "a", Size: 5.0),
            (Id: "b", Parent: "root", Size: 4.0),
        };
        var root = Hierarchy.Stratify(rows, row => row.Id, row => row.Parent, row => row.Size);
        #endregion

        Assert.Equal(12, root.Value);
        Assert.Equal(2, root.Height);
        Assert.Equal(["root", "a", "a1", "a2", "b"], root.Descendants().Select(node => node.Name).ToArray());
        Assert.Equal(["a1", "a2", "b"], root.Leaves().Select(node => node.Name).ToArray());
        var a1 = root.Descendants().Single(node => node.Name == "a1");
        Assert.Equal(["a1", "a", "root"], a1.Ancestors().Select(node => node.Name).ToArray());
        Assert.Equal("root/a/a1", a1.Path);
        Assert.Equal("root/a/a1", a1.ToString());
        Assert.Equal(2, a1.Depth);
        Assert.Equal(3, root.Count().Value);
        Assert.Equal(["b", "a"], root.Sort((x, y) => string.CompareOrdinal(y.Name, x.Name)).Children.Select(node => node.Name).ToArray());
        Assert.Equal(-1, root.Sum(_ => -1).Value is 0 ? -1 : 0);
    }

    [Fact]
    public void Hierarchy_StratifyRejectsInvalidTrees()
    {
        Assert.Throws<ArgumentException>("rows", () => Hierarchy.Stratify(["a", "b"], id => id, _ => "x"));
        Assert.Throws<ArgumentException>("rows", () => Hierarchy.Stratify(["a", "b"], id => id, _ => null));
        Assert.Throws<ArgumentException>("rows", () => Hierarchy.Stratify(["a", "a"], id => id, id => id is "a" ? null : "a"));
        Assert.Throws<ArgumentException>("rows", () => Hierarchy.Stratify(["root", "a"], id => id, id => id is "root" ? null : "missing"));
        Assert.Throws<ArgumentException>("rows", () => Hierarchy.Stratify(["root", "a", "b"], id => id, id => id switch { "root" => null, "a" => "b", _ => "a" }));
        Assert.Throws<ArgumentException>("children", () => Hierarchy.FromTree(0, i => [i + 1]));
    }

    [Fact]
    public void Hierarchy_FromPaths()
    {
        var root = Hierarchy.FromPaths(["a/b", "a/c", "/a//d/", "e"], path => path, value: _ => 1, separator: '/');
        Assert.Equal(string.Empty, root.Name);
        Assert.Null(root.Data);
        Assert.Equal(4, root.Value);
        Assert.Equal(["a", "e"], root.Children.Select(node => node.Name).ToArray());
        Assert.Equal("e", root.Children[1].Data);
        Assert.Null(root.Children[0].Data);

        var unvalued = Hierarchy.FromPaths(["x.y"], path => path, separator: '.');
        Assert.Equal(0, unvalued.Value);
        Assert.Equal("/x/y", unvalued.Leaves().Single().Path);

        var tree = Hierarchy.FromTree("root", item => item is "root" ? ["child"] : null);
        Assert.Equal("child", tree.Children.Single().Name);
    }

    /// <summary>Returns the texts of the axes, in the order they are drawn.</summary>
    private static List<SceneText> GetAxisTexts(Plot plot, SceneTextAnchor anchor)
    {
        var axes = plot.CreateScene().Root.Children.OfType<SceneGroup>().Single(group => group.CssClass == "axes");
        return [.. axes.Children.OfType<SceneText>().Where(text => text.Anchor == anchor)];
    }

    private static List<List<T>> GetShapesByFacet<T>(Plot plot)
        where T : SceneElement
    {
        var marks = plot.CreateScene().Root.Children.OfType<SceneGroup>().Single(group => group.CssClass == "marks");
        return [.. marks.Children.OfType<SceneGroup>().Select(facet => GetShapes(facet).OfType<T>().ToList())];
    }

    private static IEnumerable<SceneElement> GetShapes(SceneElement element) => element is SceneGroup group ? group.Children.SelectMany(GetShapes) : [element];

    private static double Center(SceneRectangle rectangle) => rectangle.X + (rectangle.Width / 2);

    [Fact]
    public void Transforms_KeepTheSubgroupsOfTheBars()
    {
        (string Quarter, string Region, string Product, int Sales)[] rows =
        [
            ("Q1", "EU", "x", 10), ("Q1", "EU", "y", 10),
            ("Q1", "US", "x", 10), ("Q1", "US", "y", 10),
        ];
        var plot = new Plot();
        plot.Add(new BarMark<(string Quarter, string Region, string Product, int Sales)>(rows, r => r.Quarter, r => r.Sales) { Group = r => r.Region, Fill = r => r.Product, Transform = new StackTransform() });
        var bars = GetMarkShapes<SceneRectangle>(plot);
        Assert.HasCount(4, bars);

        // Two stacks side by side, on the same baseline, as high as the plot
        var stacks = bars.GroupBy(bar => bar.X).ToList();
        Assert.HasCount(2, stacks);
        Assert.Equal(stacks[0].Max(bar => bar.Y + bar.Height), stacks[1].Max(bar => bar.Y + bar.Height), 1e-9);
        Assert.Equal(stacks[0].Min(bar => bar.Y), stacks[1].Min(bar => bar.Y), 1e-9);
        Assert.Equal("20", GetAxisTexts(plot, SceneTextAnchor.End)[^1].Text);

        var totals = new Plot();
        totals.Add(new BarMark<(string Quarter, string Region, string Product, int Sales)>([("Q1", "EU", "", 10), ("Q1", "US", "", 100), ("Q1", "EU", "", 5), ("Q2", "EU", "", 10), ("Q2", "US", "", 100)], r => r.Quarter, r => r.Sales) { Group = r => r.Region, Transform = new GroupTransform() });
        var totalBars = GetMarkShapes<SceneRectangle>(totals);
        Assert.HasCount(4, totalBars);
        var unit = totalBars[1].Height / 100;
        Assert.Equal([15, 100, 10, 100], totalBars.Select(bar => Math.Round(bar.Height / unit, 6, MidpointRounding.AwayFromZero)).ToArray());
    }

    [Fact]
    public void GroupedBars_HaveTheSamePlaceInEveryFacet()
    {
        (string Facet, string Group, int Value)[] rows = [("F1", "g1", 1), ("F1", "g2", 2), ("F2", "g2", 2), ("F2", "g1", 1), ("F3", "g2", 2)];
        var plot = new Plot();
        plot.Add(new BarMark<(string Facet, string Group, int Value)>(rows, r => "A", r => r.Value) { FacetX = r => r.Facet, Group = r => r.Group });
        var bars = GetShapesByFacet<SceneRectangle>(plot);
        Assert.Equal([2, 2, 1], bars.Select(facet => facet.Count).ToArray());
        Assert.Single(bars.SelectMany(facet => facet).Select(bar => Math.Round(bar.Width, 6, MidpointRounding.AwayFromZero)).Distinct());

        // The offset of each bar in its facet: g1 at the left, g2 at the right
        var gap = bars[0][1].X - bars[0][0].X;
        Assert.True(gap > 0);
        Assert.Equal(gap, bars[1][0].X - bars[1][1].X, 1e-6);
        Assert.Equal(bars[1][0].X - bars[0][1].X, bars[2][0].X - bars[1][0].X, 1e-6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarksOfABand_AreCenteredOnTheirValue(bool points)
    {
        var rows = Enumerable.Range(0, 40).Select(i => (X: (i % 4 * 10) + 10, Y: i * 7 % 13)).ToArray();
        Mark[] marks =
        [
            new BarMark<(int X, int Y)>(rows.Take(4), r => r.X, r => r.Y),
            new BoxMark<(int X, int Y)>(rows, r => r.X, r => r.Y),
            new WaterfallMark<(int X, int Y)>(rows.Take(4), r => r.X, r => r.Y),
        ];
        foreach (var mark in marks)
        {
            var plot = new Plot { XScale = points ? new PointScale() : new LinearScale { Minimum = 0, Maximum = 50 } };
            plot.Add(mark);
            plot.Add(new RuleXMark<int>([10, 20, 30, 40], x: i => i) { CssClass = "rule" });
            var groups = plot.CreateScene().Root.Children.OfType<SceneGroup>().Single(group => group.CssClass == "marks").Children.OfType<SceneGroup>().ToList();
            var rules = groups.Single(group => group.CssClass == "rule").Children.OfType<SceneLine>().Select(line => line.X1).ToArray();
            var rectangles = GetShapes(groups[0]).OfType<SceneRectangle>().ToList();
            Assert.HasCount(4, rectangles);
            for (var i = 0; i < 4; i++)
            {
                Assert.Equal(rules[i], Center(rectangles[i]), 1e-6);
            }
        }

        var violins = new Plot { XScale = points ? new PointScale() : new LinearScale { Minimum = 0, Maximum = 50 } };
        violins.Add(new ViolinMark<(int X, int Y)>(rows, r => r.X, r => r.Y) { CssClass = "violin" });
        violins.Add(new RuleXMark<int>([10, 20, 30, 40], x: i => i) { CssClass = "rule" });
        var violinRules = GetMarkShapes<SceneLine>(violins).Select(line => line.X1).ToArray();
        var violinPaths = GetMarkShapes<ScenePath>(violins);
        Assert.HasCount(4, violinPaths);
        for (var i = 0; i < 4; i++)
        {
            var bounds = violinPaths[i].GetBounds(_ => null)!.Value;
            Assert.Contains(violinRules, rule => Math.Abs(rule - (bounds.X + (bounds.Width / 2))) < 1e-6);
        }
    }

    [Fact]
    public void LogAxis_DrawsTheBarsFromTheBottom()
    {
        var histogram = new Plot { YScale = new LogScale() };
        histogram.Add(new RectMark<int>(Enumerable.Range(0, 1000).Select(i => i * i % 977)) { X = i => i, Transform = new BinTransform() });
        var bins = GetMarkShapes<SceneRectangle>(histogram);
        Assert.HasCount(10, bins);
        Assert.Single(bins.Select(bin => Math.Round(bin.Y + bin.Height, 6, MidpointRounding.AwayFromZero)).Distinct());
        Assert.All(bins, bin => Assert.True(bin.Height > 0));

        // A bin with a single row has a height, as its bar would
        var small = new Plot { YScale = new LogScale() };
        small.Add(new RectMark<int>([1, 2, 2, 3, 3]) { X = i => i, Transform = new BinTransform { Edges = [0, 2, 3, 4] } });
        Assert.HasCount(3, GetMarkShapes<SceneRectangle>(small));
        Assert.All(GetMarkShapes<SceneRectangle>(small), bin => Assert.True(bin.Height > 10));

        var stacks = new Plot { YScale = new LogScale() };
        stacks.Add(new BarMark<Sale>(SampleData.Sales, sale => sale.Region, sale => sale.Amount) { Fill = sale => sale.Year, Transform = new StackTransform() });
        Assert.HasCount(SampleData.Sales.Length, GetMarkShapes<SceneRectangle>(stacks));

        // The smallest bar has a height too: the axis starts under it
        var bars = new Plot { YScale = new LogScale() };
        bars.Add(new BarMark<int>([10, 100, 1000], i => i, i => i));
        Assert.All(GetMarkShapes<SceneRectangle>(bars), bar => Assert.True(bar.Height > 1));
    }

    [Fact]
    public void LogAxis_IgnoresABoundThatIsNotPositive()
    {
        var plot = new Plot { YScale = new LogScale { Minimum = 0 } };
        plot.Add(new DotMark<int>([10, 50], i => i, i => i));
        Assert.HasCount(2, GetMarkShapes<SceneCircle>(plot));
        Assert.NotEmpty(GetAxisTexts(plot, SceneTextAnchor.End));

        // Without a power of the base in the domain, the ticks are those of a linear scale
        var decade = new Plot { YScale = new LogScale { Minimum = 2.1, Maximum = 4.9 } };
        decade.Add(new DotMark<double>([2.5, 4], y => 1, y => y));
        Assert.InRange(GetAxisTexts(decade, SceneTextAnchor.End).Count, 2, 20);
    }

    [Fact]
    public void ExplicitTicks_AreLabeledWithTheirValue()
    {
        Assert.Equal(["0.0", "2.5", "5.0"], GetLabels([0, 2.5, 5]));
        Assert.Equal(["0.00", "0.25", "0.50"], GetLabels([0, 0.25, 0.5]));
        Assert.Equal(["0.0", "1.0", "1.5", "2.0"], GetLabels([0, 1, 1.5, 2]));
        Assert.Equal(["0", "3", "5"], GetLabels([0, 3, 5]));

        // The noise of the computed values is removed, but two values never have the same label
        Assert.Equal(["0.3", "1.0"], GetLabels([0.1 + 0.2, 1]));
        Assert.Equal(["0.333333", "0.666667"], GetLabels([1 / 3.0, 2 / 3.0]));
        Assert.Equal(["0.3333333", "0.3333334"], GetLabels([1 / 3.0, (1 / 3.0) + 1e-7]));
        Assert.Equal(["1.0000001", "1.0000002"], GetLabels([1.0000001, 1.0000002]));
        Assert.Equal(["1.2345678E-7", "1"], GetLabels([1.2345678e-7, 1]));
        Assert.Equal(["1,234,567,890,123,456", "1,234,567,890,123,457"], GetLabels([1234567890123456, 1234567890123457], new LinearScale { Minimum = 1234567890123450, Maximum = 1234567890123460 }));

        // Each label of a log axis has its own decimals
        Assert.Equal(["0.001", "1.0000001", "1.0000002", "1,000"], GetLabels([0.001, 1.0000001, 1.0000002, 1000], new LogScale { Minimum = 0.001, Maximum = 1000 }));
        Assert.Equal(["1", "3.16228", "1E+20"], GetLabels([1, Math.Sqrt(10), 1e20], new LogScale { Minimum = 1, Maximum = 1e20 }));

        static string[] GetLabels(double[] ticks, ContinuousScale? scale = null)
        {
            scale ??= new LinearScale { Minimum = 0, Maximum = 5 };
            scale.Ticks = ticks;
            var resolved = Assert.IsType<ResolvedContinuousScale>(ScaleResolver.ResolvePosition(scale, [], band: false, zero: false, exact: false));
            resolved.Configure(0, 1000, 10);
            return [.. resolved.GetTicks().Select(tick => tick.Label)];
        }
    }

    [Theory]
    [InlineData(123456, "123,456")]
    [InlineData(1e15, "1,000,000,000,000,000")]
    [InlineData(1234567890123456, "1,234,567,890,123,456")]
    [InlineData(-9007199254740991, "-9,007,199,254,740,991")]
    [InlineData(1.5e20, "1.5E+20")]
    public void Labels_HaveAllTheDigitsOfTheIntegers(double value, string expected) => Assert.Equal(expected, NumberFormats.Label(value));

    [Fact]
    public void ASingleBoundPastTheData_DoesNotReverseTheAxis()
    {
        foreach (var scale in (LinearScale[])[new LinearScale { Minimum = 100 }, new LinearScale { Maximum = 5 }])
        {
            var plot = new Plot { YScale = scale };
            plot.Add(new LineMark<int>([10, 50], i => i, i => i));
            var labels = GetAxisTexts(plot, SceneTextAnchor.End);
            Assert.HasCountGreaterThan(1, labels);
            var values = labels.OrderByDescending(label => label.Y).Select(label => double.Parse(label.Text, CultureInfo.InvariantCulture)).ToArray();
            Assert.Equal(values.Order().ToArray(), values);
        }
    }

    [Fact]
    public void AFacetWithoutAnyDate_KeepsTheTimeAxis()
    {
        (string Facet, DateTime? Date, int Value)[] rows = [("F1", new DateTime(2024, 1, 1), 1), ("F1", new DateTime(2024, 3, 1), 2), ("F2", null, 3)];
        var plot = new Plot();
        plot.Add(new DotMark<(string Facet, DateTime? Date, int Value)>(rows, r => r.Date, r => r.Value) { FacetX = r => r.Facet });
        Assert.DoesNotContain("2024-01-01", GetAxisTexts(plot, SceneTextAnchor.Middle).Select(text => text.Text));
        var dots = GetShapesByFacet<SceneCircle>(plot);
        Assert.Equal([2, 0], dots.Select(facet => facet.Count).ToArray());
    }

    [Fact]
    public void Boxes_FacetsOfDifferentKinds()
    {
        (string Facet, object Value)[] rows = [("dates", new DateTime(2024, 1, 1)), ("dates", new DateTime(2024, 1, 3)), ("numbers", 1), ("numbers", 5)];
        Mark[] marks =
        [
            new BoxMark<(string Facet, object Value)>(rows, r => "A", r => r.Value) { FacetX = r => r.Facet },
            new ViolinMark<(string Facet, object Value)>(rows, r => "A", r => r.Value) { FacetX = r => r.Facet },
        ];
        foreach (var mark in marks)
        {
            var plot = new Plot();
            plot.Add(mark);
            Assert.DoesNotContain("NaN", plot.ToSvg(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Dates_KeepTheirKindInTheMarksAndTheTransforms()
    {
        var rows = Enumerable.Range(0, 10).Select(i => new DateTime(2024, 1, 1).AddDays(i)).ToArray();
        Mark[] marks =
        [
            new BoxMark<DateTime>(rows, r => "A", r => r),
            new ViolinMark<DateTime>(rows, r => "A", r => r),
            new DotMark<DateTime>(rows, r => r.Day, r => r) { Transform = new GroupTransform { Reducer = GroupReducer.Max } },
            new DotMark<DateTime>(rows, r => r.Day, r => r) { Transform = new WindowTransform { Reducer = GroupReducer.Mean } },
        ];
        foreach (var mark in marks)
        {
            var plot = new Plot();
            plot.Add(mark);
            var labels = GetAxisTexts(plot, SceneTextAnchor.End).Select(text => text.Text).ToArray();
            Assert.NotEmpty(labels);
            Assert.All(labels, label => Assert.DoesNotContain(",000", label, StringComparison.Ordinal));
        }

        // The number of dates is not a date
        var counts = new Plot();
        counts.Add(new BarMark<DateTime>(rows, r => "A", r => r) { Transform = new GroupTransform { Reducer = GroupReducer.Count } });
        Assert.Equal("10", GetAxisTexts(counts, SceneTextAnchor.End)[^1].Text);
    }

    [Fact]
    public void HistogramOfDates_HasBinsOfTheCalendar()
    {
        var rows = Enumerable.Range(0, 100).Select(i => new DateTime(2024, 1, 1).AddDays(i * 3.1)).ToArray();
        var plot = new Plot();
        plot.Add(new RectMark<DateTime>(rows) { X = r => r, Transform = new BinTransform() });
        var tooltips = GetMarkShapes<SceneRectangle>(plot).Select(bin => bin.Tooltip).ToArray();
        Assert.Equal("[2024-01-01, 2024-02-01): 10", tooltips[0]);
        Assert.HasCount(11, tooltips);
    }

    [Fact]
    public void Labels_KeepTheIntegersExact()
    {
        (string Step, int Count)[] rows = [("Visits", 1234567), ("Orders", 1000004)];
        var plot = new Plot();
        plot.Add(new FunnelMark<(string Step, int Count)>(rows, r => r.Step, r => r.Count));
        var svg = plot.ToSvg();
        Assert.Contains("1,234,567", svg, StringComparison.Ordinal);
        Assert.Contains("1,000,004", svg, StringComparison.Ordinal);

        long[] ids = [1234567890123456788, 1234567890123456789];
        var categories = new Plot();
        categories.Add(new BarMark<long>(ids, id => id, id => 1));
        Assert.HasCount(2, GetMarkShapes<SceneRectangle>(categories).Select(bar => bar.X).Distinct());
        Assert.Contains("1234567890123456789", categories.ToSvg(), StringComparison.Ordinal);
    }

    [Fact]
    public void IsolatedPointsOfALine_AreDrawnAsDots()
    {
        double?[] rows = [1, null, 3, null, 5];
        var plot = new Plot();
        plot.Add(new LineMark<double?>(rows, y => y ?? 2, y => y));
        var paths = GetMarkShapes<ScenePath>(plot).SelectMany(path => path.Data.Commands).ToList();
        Assert.Equal(3, paths.Count(command => command.Kind is PathCommandKind.MoveTo));
        Assert.Equal(3, paths.Count(command => command.Kind is PathCommandKind.Close));
    }

    [Fact]
    public void NullAndEmptyText_AreTwoSeries()
    {
        (string? Name, int X)[] rows = [(null, 1), ("", 2), (null, 3), ("", 4)];
        var plot = new Plot();
        plot.Add(new LineMark<(string? Name, int X)>(rows, r => r.X, r => r.X) { Stroke = r => r.Name });
        Assert.HasCount(2, GetMarkShapes<ScenePath>(plot));
    }

    [Fact]
    public void LocalTimes_DoNotDependOnTheMachine()
    {
        string? expected = null;
        foreach (var kind in (DateTimeKind[])[DateTimeKind.Utc, DateTimeKind.Local, DateTimeKind.Unspecified])
        {
            var plot = new Plot();
            plot.Add(new BarMark<DateTime>([new DateTime(2024, 7, 1, 0, 0, 0, kind)], d => d, d => 1));
            var svg = plot.ToSvg();
            Assert.Contains(">2024-07-01<", svg, StringComparison.Ordinal);
            Assert.Equal(expected ?? svg, svg);
            expected = svg;
        }
    }

    [Fact]
    public void MonotoneCurve_FollowsTheXAxisOnTransposedCoordinates()
    {
        (int X, double Y)[] rows = [(0, 0), (1, 10), (2, 10), (3, 0), (4, 5)];
        var straight = GetPoints(transposed: false);
        var swapped = GetPoints(transposed: true);
        Assert.HasCount(straight.Count, swapped);

        // Between two equal values, the curve is flat: its y values do not change
        Assert.Equal(swapped[3].X, swapped[4].X, 1e-6);
        Assert.Equal(swapped[3].X, swapped[6].X, 1e-6);
        Assert.Equal(straight[3].Y, straight[4].Y, 1e-6);
        Assert.Equal(straight[3].Y, straight[6].Y, 1e-6);

        List<(double X, double Y)> GetPoints(bool transposed)
        {
            var plot = new Plot { Coordinates = new CartesianCoordinates { Transposed = transposed } };
            plot.Add(new LineMark<(int X, double Y)>(rows, r => r.X, r => r.Y) { Curve = Curve.MonotoneX });
            return [.. GetMarkShapes<ScenePath>(plot).Single().Data.Commands.SelectMany(GetCommandPoints)];
        }
    }

    private static (double X, double Y)[] GetCommandPoints(PathCommand command) => command.Kind switch
    {
        PathCommandKind.CubicTo => [(command.X1, command.Y1), (command.X2, command.Y2), (command.X, command.Y)],
        PathCommandKind.MoveTo or PathCommandKind.LineTo => [(command.X, command.Y)],
        _ => [],
    };

    [Fact]
    public void Colors_ThatAreNotDrawnHaveNoLegend()
    {
        (int Day, double Open, double Close)[] rows = [(1, 1, 2), (2, 2, 1)];
        var candles = new Plot();
        candles.Add(new CandlestickMark<(int Day, double Open, double Close)>(rows, r => r.Day, r => r.Open, r => 3, r => 0, r => r.Close) { Fill = r => "series " + r.Day });
        Assert.DoesNotContain("class=\"legend\"", candles.ToSvg(), StringComparison.Ordinal);

        // The bars of a waterfall and of a funnel have a stroke
        var waterfall = new Plot();
        waterfall.Add(new WaterfallMark<int>([1, 2], i => i, i => i) { StrokeColor = SceneColor.Black });
        Assert.All(GetMarkShapes<SceneRectangle>(waterfall), bar => Assert.NotNull(bar.Stroke));
        var funnel = new Plot();
        funnel.Add(new FunnelMark<int>([2, 1], i => i, i => i) { StrokeColor = SceneColor.Black });
        Assert.All(GetMarkShapes<SceneRectangle>(funnel), shape => Assert.NotNull(shape.Stroke));
    }

    [Fact]
    public void FacetsShareTheScaleOfTheDensities()
    {
        var rows = Enumerable.Range(0, 400).Select(i => (Facet: i < 200 ? "wide" : "narrow", Value: ((i * 7 % 101) + (i * 13 % 97)) / 99.0 * (i < 200 ? 10 : 1))).ToArray();
        var plot = new Plot();
        plot.Add(new ViolinMark<(string Facet, double Value)>(rows, r => "c", r => r.Value) { FacetX = r => r.Facet });
        var widths = GetShapesByFacet<ScenePath>(plot).Select(facet => facet.Max(path => path.GetBounds(_ => null)!.Value.Width)).ToArray();
        Assert.True(widths[1] > 5 * widths[0], $"{widths[0]} {widths[1]}");
    }

    [Fact]
    public void LongTexts_StayInTheChart()
    {
        // The title is on several lines
        var titled = new Plot { Title = string.Join(' ', Enumerable.Repeat("A long title", 12)), Subtitle = string.Join(' ', Enumerable.Repeat("A long subtitle", 40)) };
        titled.Add(new DotMark<int>([1, 2], i => i, i => i));
        var lines = titled.CreateScene().Root.Children.OfType<SceneText>().ToList();
        Assert.InRange(lines.Count, 4, 10);
        Assert.All(lines, line => Assert.InRange(line.MeasuredWidth, 0, titled.Width));
        Assert.EndsWith("…", lines[^1].Text, StringComparison.Ordinal);

        // The labels of a polar chart leave room for it
        (string Name, int Value)[] rows = [(new string('W', 40), 1), ("b", 2), ("c", 3)];
        var polar = new Plot { Coordinates = new PolarCoordinates(), XScale = new PointScale() };
        polar.Add(new LineMark<(string Name, int Value)>(rows, r => r.Name, r => r.Value));
        Assert.True(GetMarkShapes<ScenePath>(polar)[0].GetBounds(_ => null)!.Value.Height > 60);
        Assert.Contains(new string('W', 40), polar.ToSvg(), StringComparison.Ordinal);

        // The nodes of a horizontal tree go from the left to the right
        var root = Hierarchy.FromPaths(["a/" + new string('w', 120), "a/b"], path => path);
        var tree = new Plot { Coordinates = new CartesianCoordinates { Transposed = true } };
        tree.Add(new TreeMark<string?>(root));
        var nodes = GetMarkShapes<SceneCircle>(tree);
        Assert.HasCount(4, nodes);
        Assert.All(nodes, node => Assert.InRange(node.CenterX, 0, tree.Width));
        Assert.True(nodes[^1].CenterX > nodes[0].CenterX + 100);
    }

    [Fact]
    public void PositiveTickRotation_DrawsTheLabelsUnderTheAxis()
    {
        foreach (var (rotation, anchor) in ((double, SceneTextAnchor)[])[(45, SceneTextAnchor.Start), (90, SceneTextAnchor.Start), (-45, SceneTextAnchor.End)])
        {
            var plot = new Plot();
            plot.Add(new BarMark<string>(["Long category A", "Long category B"], s => s, s => 1));
            plot.XAxis.TickRotation = rotation;
            var labels = GetAxisTexts(plot, anchor).Where(text => text.Rotation == rotation).ToList();
            Assert.HasCount(2, labels);
            var bottom = GetMarkShapes<SceneRectangle>(plot).Max(bar => bar.Y + bar.Height);
            Assert.All(labels, label => Assert.True(label.Y > bottom));
        }
    }

    [Fact]
    public void Legend_LeavesRoomForTheMarks()
    {
        var plot = new Plot();
        plot.Add(new DotMark<int>(Enumerable.Range(0, 300), i => i, i => i) { Fill = i => "Series " + i });
        var dots = GetMarkShapes<SceneCircle>(plot);
        Assert.HasCount(300, dots);
        Assert.InRange(dots.Max(dot => dot.CenterY) - dots.Min(dot => dot.CenterY), 150, plot.Height);
        Assert.All(dots, dot => Assert.InRange(dot.CenterY, 0, plot.Height));
        var entries = GetLegend(plot);
        Assert.Matches(@"^\+ \d+ more$", entries[^1].Text);
        Assert.Equal(300, entries.Count - 1 + int.Parse(entries[^1].Text.Split(' ')[1], CultureInfo.InvariantCulture));

        // On the right, and with an explicit height
        plot.Legend.Position = LegendPosition.Right;
        Assert.EndsWith(" more", GetLegend(plot)[^1].Text, StringComparison.Ordinal);
        plot.Legend.MaxHeight = double.PositiveInfinity;
        Assert.HasCount(300, GetLegend(plot));
        plot.Legend.MaxHeight = 1;
        Assert.Equal("+ 300 more", Assert.Single(GetLegend(plot)).Text);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => plot.Legend.MaxHeight = 0);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => plot.Legend.MaxHeight = double.NaN);

        // With long titles, in a small chart
        var small = new Plot { Height = 200, Title = string.Join(' ', Enumerable.Repeat("A long title", 40)), Subtitle = string.Join(' ', Enumerable.Repeat("A long subtitle", 40)) };
        small.Add(new DotMark<int>(Enumerable.Range(0, 300), i => i, i => i) { Fill = i => "Series " + i });
        foreach (var position in (LegendPosition[])[LegendPosition.Top, LegendPosition.Bottom])
        {
            small.Legend.Position = position;
            var smallDots = GetMarkShapes<SceneCircle>(small);
            Assert.InRange(smallDots.Max(dot => dot.CenterY) - smallDots.Min(dot => dot.CenterY), 30, small.Height);
        }

        static List<SceneText> GetLegend(Plot plot)
            => [.. plot.CreateScene().Root.Children.OfType<SceneGroup>().Single(group => group.CssClass == "legend").Children.OfType<SceneText>()];
    }

    [Fact]
    public void ExtremeCoordinates_AreRejectedOrLimited()
    {
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new PolarCoordinates { StartAngle = 1e20 });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new PolarCoordinates { EndAngle = double.NaN });
        Assert.Equal(-3600, new PolarCoordinates { StartAngle = -3600 }.StartAngle);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new GeoCoordinates { GraticuleStep = 1e-6 });
        Assert.Equal(0.01, new GeoCoordinates { GraticuleStep = 0.01 }.GraticuleStep);

        var plot = new Plot { Coordinates = new GeoCoordinates { Projection = new AlbersProjection() } };
        plot.Add(new RectMark<int>([1]) { X1 = i => 0, X2 = i => 1e9, Y1 = i => 0, Y2 = i => 10 });
        Assert.InRange(plot.ToSvg().Length, 1, 50_000);
    }

    [Fact]
    public void Durations_HaveAContinuousAxis()
    {
        int[] minutes = [1, 2, 10];
        var plot = new Plot();
        plot.Add(new DotMark<int>(minutes, i => TimeSpan.FromMinutes(i), i => i));
        var dots = GetMarkShapes<SceneCircle>(plot);
        Assert.Equal((dots[1].CenterX - dots[0].CenterX) * 8, dots[2].CenterX - dots[1].CenterX, 1e-6);
        Assert.All(GetAxisTexts(plot, SceneTextAnchor.Middle), text => Assert.EndsWith(" min", text.Text, StringComparison.Ordinal));

        var times = new Plot();
        times.Add(new DotMark<int>([6, 12, 18], hour => new TimeOnly(hour, 0), hour => hour));
        Assert.Contains("12:00", GetAxisTexts(times, SceneTextAnchor.Middle).Select(text => text.Text));
    }

    [Fact]
    public void TimeScale_DrawsTheTicksInATimeZone()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(5), "test", "test");
        DateTimeOffset[] rows = [new(2024, 7, 1, 19, 0, 0, TimeSpan.Zero), new(2024, 7, 2, 19, 0, 0, TimeSpan.Zero)];
        var plot = new Plot { XScale = new TimeScale { TimeZone = zone, TickFormat = value => TimeFormatsForTests(value) } };
        plot.Add(new DotMark<DateTimeOffset>(rows, r => r, r => 1));
        var dots = GetMarkShapes<SceneCircle>(plot);
        var ticks = GetAxisTexts(plot, SceneTextAnchor.Middle).Select(text => text.X).ToArray();

        // 19:00 UTC is midnight in the time zone, where the ticks are
        Assert.Contains(ticks, tick => Math.Abs(tick - dots[0].CenterX) < 1e-6);
        Assert.Contains(ticks, tick => Math.Abs(tick - dots[1].CenterX) < 1e-6);

        static string TimeFormatsForTests(double value) => DateTimeOffset.FromUnixTimeMilliseconds((long)value).ToString("dd HH:mm", CultureInfo.InvariantCulture);
    }

    [Fact]
    public void TimeScale_DrawsTheTicksOfARepeatedHour()
    {
        // The clock goes back from 2:00 to 1:00 on 2024-11-03 at 06:00 UTC, and forward from 2:00 to 3:00 on 2024-03-10
        var start = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 10);
        var end = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 3);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-5), "test", "test", "test", [rule]);

        Assert.Equal(["05:10", "05:15", "05:20", "05:25", "05:30", "05:35", "05:40", "05:45", "05:50"], GetTicks(new(2024, 11, 3, 5, 10, 0), new(2024, 11, 3, 5, 50, 0), nice: false));
        Assert.Equal(["06:10", "06:15", "06:20", "06:25", "06:30", "06:35", "06:40", "06:45", "06:50"], GetTicks(new(2024, 11, 3, 6, 10, 0), new(2024, 11, 3, 6, 50, 0), nice: false));

        // The clock shows an earlier time at the end than at the start
        Assert.Equal(["05:45", "05:50", "05:55", "06:00", "06:05", "06:10"], GetTicks(new(2024, 11, 3, 5, 44, 0), new(2024, 11, 3, 6, 14, 0), nice: false, count: 6));
        Assert.Equal(["03:00", "04:00", "05:00", "06:00", "07:00", "08:00"], GetTicks(new(2024, 11, 3, 3, 0, 0), new(2024, 11, 3, 8, 0, 0), nice: false, count: 6));

        // The hour that is skipped has no tick
        Assert.Equal(["05:00", "06:00", "07:00", "08:00"], GetTicks(new(2024, 3, 10, 5, 0, 0), new(2024, 3, 10, 8, 0, 0), nice: false, count: 4));

        // The rounded domain has all the values
        Assert.Equal("06:00", GetTicks(new(2024, 11, 3, 6, 11, 0), new(2024, 11, 3, 6, 49, 0), nice: true, count: 3)[0]);
        Assert.Equal("05:00", GetTicks(new(2024, 11, 3, 5, 11, 0), new(2024, 11, 3, 5, 49, 0), nice: true, count: 3)[0]);

        string[] GetTicks(DateTime first, DateTime last, bool nice, int count = 10)
        {
            var options = new TimeScale { TimeZone = zone, TickFormat = value => DateTimeOffset.FromUnixTimeMilliseconds((long)value).ToString("HH:mm", CultureInfo.InvariantCulture) };
            var values = ChannelValues.FromObjects([DateTime.SpecifyKind(first, DateTimeKind.Utc), DateTime.SpecifyKind(last, DateTimeKind.Utc)]);
            var scale = new ResolvedContinuousScale(ContinuousTransformKind.Linear, ChannelKind.Time, values.Numbers[0], values.Numbers[1], options, 0, nice);
            scale.Configure(0, 100, count);
            Assert.InRange(values.Numbers[0], scale.DomainStart, scale.DomainEnd);
            Assert.InRange(values.Numbers[1], scale.DomainStart, scale.DomainEnd);
            return [.. scale.GetTicks().Select(tick => tick.Label)];
        }
    }

    [Fact]
    public void StackedAreas_FollowTheCornersOfTheOtherSeries()
    {
        (int X, string Name, int Y)[] rows = [(0, "a", 1), (1, "a", 5), (2, "a", 1), (0, "b", 1), (2, "b", 1)];
        var plot = new Plot();
        plot.Add(new AreaMark<(int X, string Name, int Y)>(rows, r => r.X, r => r.Y) { Fill = r => r.Name, Transform = new StackTransform() });
        var areas = GetMarkShapes<ScenePath>(plot);
        Assert.HasCount(2, areas);

        // The bottom of b is the top of a, on its three points
        var a = areas[0].Data.Commands.SelectMany(GetCommandPoints).ToList();
        var b = areas[1].Data.Commands.SelectMany(GetCommandPoints).ToList();
        Assert.HasCount(6, a);
        Assert.HasCount(6, b);
        Assert.Equal(a.Take(3).OrderBy(point => point.X).Select(point => Math.Round(point.Y, 6, MidpointRounding.AwayFromZero)).ToArray(), b.Skip(3).OrderBy(point => point.X).Select(point => Math.Round(point.Y, 6, MidpointRounding.AwayFromZero)).ToArray());
    }

    [Theory]
    [InlineData(false, StackOffset.Diverging)]
    [InlineData(true, StackOffset.Diverging)]
    [InlineData(true, StackOffset.Silhouette)]
    public void Areas_TheStrokeNamesTheSeriesWithoutAFill(bool stacked, StackOffset offset)
    {
        (int X, int Y, string Name)[] rows = [(0, 1, "a"), (1, 2, "a"), (0, 2, "b"), (1, 1, "b")];
        var strokeOnly = CreatePlot(series: null, row => row.Name);
        Assert.HasCount(2, GetMarkShapes<ScenePath>(strokeOnly));
        Assert.Equal(CreatePlot(row => row.Name, row => row.Name).ToSvg(), strokeOnly.ToSvg());

        // The numbers are categories, as for the lines
        var areas = GetMarkShapes<ScenePath>(CreatePlot(series: null, row => row.Name is "a" ? 1 : 2));
        var lines = new Plot();
        lines.Add(new LineMark<(int X, int Y, string Name)>(rows, row => row.X, row => row.Y) { Stroke = row => row.Name is "a" ? 1 : 2 });
        Assert.Equal(GetMarkShapes<ScenePath>(lines).Select(line => ((SolidPaint)line.Stroke!).Color).ToArray(), areas.Select(area => ((SolidPaint)area.Stroke!).Color).ToArray());

        // A fill still names the series, and the stroke is then only a color
        var filled = new Plot();
        filled.Add(new AreaMark<(int X, int Y, string Name)>(rows, row => row.X, row => row.Y) { Fill = _ => "all", Stroke = row => row.Name });
        Assert.Single(GetMarkShapes<ScenePath>(filled));

        Plot CreatePlot(Func<(int X, int Y, string Name), object?>? series, Func<(int X, int Y, string Name), object?> stroke)
        {
            var plot = new Plot();
            plot.Add(new AreaMark<(int X, int Y, string Name)>(rows, row => row.X, row => row.Y) { Series = series, Stroke = stroke, Transform = stacked ? new StackTransform { Offset = offset } : null });
            return plot;
        }
    }

    [Fact]
    public void StackedAreas_TooManyMissingPoints()
    {
        // Two rows per series, at 0 and at a place of its own: a series gets a point for each series that ends before it
        (int X, string Name)[] rows = [.. Enumerable.Range(1, 1500).SelectMany(i => ((int X, string Name)[])[(0, "s" + i.ToString(CultureInfo.InvariantCulture)), (i, "s" + i.ToString(CultureInfo.InvariantCulture))])];
        var plot = new Plot();
        plot.Add(new AreaMark<(int X, string Name)>(rows, r => r.X, r => 1) { Fill = r => r.Name, Transform = new StackTransform() });
        var exception = Assert.Throws<InvalidOperationException>(() => plot.ToSvg());
        Assert.Contains("1,000,000 points", exception.Message, StringComparison.Ordinal);

        // The bars of the same rows do not need these points
        var bars = new Plot();
        bars.Add(new BarMark<(int X, string Name)>(rows.Take(400), r => r.X, r => 1) { Fill = r => r.Name, Transform = new StackTransform() });
        Assert.HasCount(400, GetMarkShapes<SceneRectangle>(bars));
    }

    [Fact]
    public void Facets_TooManyPairs()
    {
        var plot = new Plot();
        plot.Add(new DotMark<int>(Enumerable.Range(0, 101), i => i, i => i) { FacetX = i => i, FacetY = i => i });
        var exception = Assert.Throws<InvalidOperationException>(() => plot.ToSvg());
        Assert.Contains("101 values of FacetX and 101 values of FacetY", exception.Message, StringComparison.Ordinal);

        // The domains choose the facets that are drawn
        plot.Facets.XDomain = ["0", "1"];
        plot.Facets.YDomain = ["0", "1"];
        Assert.NotEmpty(plot.ToSvg());
    }

    [Fact]
    public void Hierarchy_DeepPathsAreRejected()
    {
        var path = string.Join('/', Enumerable.Repeat("a", 3000));
        Assert.Throws<ArgumentException>("rows", () => Hierarchy.FromPaths([path], p => p, p => 1));

        var root = Hierarchy.FromPaths([string.Join('/', Enumerable.Repeat("a", 1000))], p => p, p => 1);
        Assert.Equal(1000, root.Height);
        var plot = new Plot();
        plot.Add(new PartitionMark<string?>(root));
        Assert.NotEmpty(plot.ToSvg());

        // The same name in two folders is two nodes
        var tree = Hierarchy.FromPaths(["a/x", "b/x", "a/x/y"], p => p);
        Assert.HasCount(6, tree.Descendants());
    }

    [Fact]
    public void Treemap_BinaryTilingOfUnevenSiblings()
    {
        var root = Hierarchy.FromPaths(Enumerable.Range(0, 15_000).Select(i => "f" + i), p => p, p => p == "f0" ? 1 : 0);
        var plot = new Plot();
        plot.Add(new TreemapMark<string?>(root) { Tiling = TreemapTiling.Binary });
        Assert.NotEmpty(plot.ToSvg());
    }
}
