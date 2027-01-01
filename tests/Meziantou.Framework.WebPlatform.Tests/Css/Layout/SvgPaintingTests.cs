using System.Globalization;
using System.Text;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Svg;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>
/// The painting of the SVG content (#377): the paint servers, the strokes, the markers, the texts, the use elements, the images,
/// the SVG viewports and the SVG images.
/// </summary>
public sealed class SvgPaintingTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    private Document Parse(string html, IReadOnlyList<string>? languages = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 }, Languages = languages });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0; font: 10px/1 Ahem }</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static string Dump(Document document) => document.GetDisplayList()!.Dump();

    private static DisplayItem[] Items(Document document) => document.GetDisplayList()!.Items.ToArray();

    [Theory]
    // The plane at z = -200px in a perspective of 200px is scaled by 0.5 around the origin of the perspective
    [InlineData("", "transform: perspective(200px) translateZ(-200px); transform-origin: 100px 100px", 70, 70, 60)]
    [InlineData("perspective: 200px", "transform: translateZ(-200px)", 70, 70, 60)]
    [InlineData("perspective: 200px; perspective-origin: 0 0", "transform: translateZ(-200px)", 20, 20, 60)]
    [InlineData("perspective: 200px; perspective-origin: 0 0; padding: 10px", "transform: translateZ(-200px)", 25, 25, 60)]
    // Without perspective, the translation along the z axis has no effect
    [InlineData("", "transform: translateZ(-200px)", 40, 40, 120)]
    // Behind the viewer
    [InlineData("perspective: 200px", "transform: translateZ(300px)", 0, 0, 0)]
    public void Transform3D_IsProjectedInThePerspective(string svgStyle, string rectStyle, double x, double y, double size)
    {
        var document = Parse($"<svg width=200 height=200 style='display: block; {svgStyle}'><rect x=40 y=40 width=120 height=120 fill=green style='{rectStyle}'/></svg>");
        var rect = document.QuerySelector("rect")!.GetBoundingClientRect();
        Assert.Equal(size, rect.Width, 6);
        Assert.Equal(size, rect.Height, 6);
        if (size > 0)
        {
            Assert.Equal(x, rect.X, 6);
            Assert.Equal(y, rect.Y, 6);
            Assert.Equal("rect", document.ElementFromPoint(x + 1, y + 1)!.LocalName);
            Assert.NotEqual("rect", document.ElementFromPoint(x - 1, y - 1)!.LocalName);
        }
    }

    [Fact]
    public void Transform3D_NotParallelPlaneIsPaintedWithAProjection()
    {
        var document = Parse("<svg width=200 height=200 style='display: block; perspective: 200px'><g style='transform: rotateY(45deg); transform-origin: 100px 100px'><rect width=200 height=200 fill=green /></g></svg>");
        var projection = Assert.Single(Items(document).OfType<TransformItem>(), item => item.Matrix.Matrix3d is not null).Matrix;
        Assert.Equal(new PhysicalOffset(100, 100), projection.Apply(new PhysicalOffset(100, 100)));

        // The left edge is nearer to the viewer than the right edge
        Assert.True(projection.Apply(new PhysicalOffset(0, 0)).Y < 0);
        Assert.True(projection.Apply(new PhysicalOffset(200, 0)).Y > 0);
    }

    [Fact]
    public void LinearGradient_ObjectBoundingBoxShader()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <linearGradient id=g><stop offset=0 stop-color='rgb(255, 0, 0)'/><stop offset=1 stop-color='rgb(0, 0, 255)'/></linearGradient>
              <rect id=r x=10 y=20 width=50 height=40 fill='url(#g)'/>
            </svg>
            """);
        var item = Items(document).OfType<DrawPathItem>().Single();
        var shader = Assert.IsType<LinearGradientShader>(item.Paint.Shader);
        Assert.Equal(new PhysicalOffset(0, 0), shader.Start);
        Assert.Equal(new PhysicalOffset(1, 0), shader.End);
        Assert.Equal(2, shader.Stops.Length);
        Assert.False(shader.InterpolatesPremultiplied);

        // The objectBoundingBox units map the unit square to the bounding box
        Assert.Equal(new PhysicalOffset(10, 20), shader.LocalTransform!.Value.Apply(new PhysicalOffset(0, 0)));
        Assert.Equal(new PhysicalOffset(60, 60), shader.LocalTransform!.Value.Apply(new PhysicalOffset(1, 1)));
    }

    [Fact]
    public void Gradient_InheritsTheStopsAndTheAttributesOfItsTemplate()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <radialGradient id=base cx=0.25 spreadMethod=reflect><stop offset=0 stop-color='rgb(255, 0, 0)'/><stop offset=1 stop-color='rgb(0, 0, 255)'/></radialGradient>
              <radialGradient id=g href='#base' r=0.75 gradientUnits=userSpaceOnUse />
              <rect width=100 height=100 fill='url(#g)'/>
            </svg>
            """);
        var shader = Assert.IsType<RadialGradientShader>(Items(document).OfType<DrawPathItem>().Single().Paint.Shader);
        Assert.Equal(SpreadMode.Reflect, shader.Spread);
        Assert.Equal(0.75, shader.EndRadius);
        Assert.Equal(0.25, shader.EndCenter.X);
        Assert.Equal(2, shader.Stops.Length);
    }

    [Fact]
    public void PaintServer_InvalidReferenceUsesTheFallback()
    {
        var document = Parse("<svg width=100 height=100 style='display: block'><rect width=10 height=10 fill='url(#missing) rgb(0, 128, 0)'/></svg>");
        Assert.Contains("fill #008000", Dump(document), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("M0 0H10V10", new double[] { 0, 45, 90 })]

    // A segment of zero length takes the direction of the next segments at its start, and the one of the previous segments at its end
    [InlineData("M0 0h0H10h0V10v0", new double[] { 0, 0, 45, 45, 90, 90 })]
    [InlineData("M0 0h0h0", new double[] { 0, 0, 0 })]
    [InlineData("M0 0h0H10V10Z", new double[] { -67.5, 0, 45, 157.5, -67.5 })]
    [InlineData("M0 0h0ZM0 0V10h0", new double[] { 0, 0, 0, 90, 90, 90 })]
    public void Marker_Directions(string data, double[] expected)
    {
        // (a rotation of the content, so that the display list has a matrix for the markers that are not rotated)
        var document = Parse("<svg width=100 height=100 style='display: block'><marker id=m orient=auto overflow=visible markerUnits=userSpaceOnUse><rect width=1 height=1 fill=red transform=rotate(10) /></marker><path fill=none d='" + data + "' style='marker: url(#m)' /></svg>");
        var angles = Items(document).OfType<TransformItem>().Select(item => item.Matrix).Where(matrix => matrix.Matrix3d is null).Select(matrix => GetAngle(matrix.Apply(new PhysicalOffset(0, 0)), matrix.Apply(new PhysicalOffset(1, 0))));
        Assert.Equal(expected, angles);

        static double GetAngle(PhysicalOffset origin, PhysicalOffset unit) => Math.Round(Math.Atan2(unit.Y - origin.Y, unit.X - origin.X) * 180 / Math.PI, 6, MidpointRounding.ToEven) - 10;
    }

    [Fact(DisableParallelization = true)]
    public void Marker_ManySegmentsOfZeroLength()
    {
        var document = Parse("<svg><marker id=m></marker><path marker-mid='url(#m)' d='M0 0" + string.Concat(Enumerable.Repeat("h0", 300_000)) + "' /></svg>");
        _ = CpuTimeBudget.Run("Painting the markers of segments without direction", TimeSpan.FromSeconds(20), () => document.GetDisplayList());
    }

    [Fact]
    public void Pattern_TileIsADisplayList()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <pattern id=p width=20 height=10 patternUnits=userSpaceOnUse><rect width=10 height=10 fill='rgb(0, 128, 0)'/></pattern>
              <rect width=100 height=100 fill='url(#p)'/>
            </svg>
            """);
        var tiled = Assert.IsType<TiledShader>(Items(document).OfType<DrawPathItem>().Single().Paint.Shader);
        Assert.Equal(new PhysicalSize(20, 10), tiled.TileSize);
        var content = Assert.IsType<DisplayListShader>(tiled.Content);
        Assert.Contains("fill #008000", content.Content.Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void Pattern_ReferenceFormingACycleUsesTheFallback()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <pattern id=p2 width=1 height=1><line y2=1 x2=2 stroke='url(#p1) rgb(0, 128, 0)'/></pattern>
              <pattern id=p1 href='#p2' width=1 height=1></pattern>
              <rect width=100 height=100 fill='url(#p1) rgb(255, 0, 0)'/>
            </svg>
            """);
        var tiled = Assert.IsType<TiledShader>(Items(document).OfType<DrawPathItem>().Single().Paint.Shader);
        var content = Assert.IsType<DisplayListShader>(tiled.Content);
        Assert.All(content.Content.Items.ToArray().OfType<DrawPathItem>(), item => Assert.Null(item.Paint.Shader));
        Assert.Contains("stroke #008000", content.Content.Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void Pattern_TileIsPaintedOnceForTheElementsItFills()
    {
        // 1,100 shapes and 100 elements by tile: more elements than the limit of the nested contents of a painting
        var document = Parse($"""
            <svg width=800 height=600 style='display: block'>
              <pattern id=p width=8 height=8 patternUnits=userSpaceOnUse>{string.Concat(Enumerable.Repeat("<rect width=8 height=8 fill='rgb(0, 0, 255)'/>", 100))}</pattern>
              {string.Concat(Enumerable.Range(0, 1100).Select(i => string.Create(CultureInfo.InvariantCulture, $"<rect x={i % 60 * 10} y={i / 60 * 10} width={5 + (i % 3)} height=9 fill='url(#p)'/>")))}
            </svg>
            """);
        var tiles = Items(document).OfType<DrawPathItem>().Select(item => GetTile(item)).ToArray();
        Assert.Equal(1100, tiles.Length);
        Assert.All(tiles, tile => Assert.Same(tiles[0], tile));
        Assert.Equal(100, tiles[0].Items.ToArray().OfType<DrawPathItem>().Count());
    }

    [Theory]
    [InlineData("patternUnits=objectBoundingBox width='.5' height='.5'", "<rect width=10 height=10 />")]
    [InlineData("patternUnits=userSpaceOnUse width=10 height=10 patternContentUnits=objectBoundingBox", "<rect width='.1' height='.1' />")]
    [InlineData("patternUnits=userSpaceOnUse width=10 height=10", "<rect width=10 height=10 fill='context-fill' />")]
    [InlineData("patternUnits=userSpaceOnUse width=10 height=10", "<rect width=10 height=10 fill='url(#n)' />")]
    public void Pattern_TileIsPaintedForTheContextOfTheElement(string attributes, string content)
    {
        // The two uses give another bounding box and other context paints to the element filled by the pattern
        var shape = "<rect width=20 height=20 fill='url(#p)' />";
        string Svg(string uses) => $"""
            <svg width=800 height=600 style='display: block'>
              <pattern id=p {attributes}>{content}</pattern>
              <pattern id=n width=5 height=5 patternUnits=userSpaceOnUse><rect width=5 height=5 fill='context-fill' /></pattern>
              <g id=a>{shape}</g><g id=b>{shape.Replace("width=20", "width=40", StringComparison.Ordinal)}</g>{uses}
            </svg>
            """;
        const string First = "<use href='#a' fill='rgb(255, 0, 0)' />";
        const string Second = "<use href='#b' fill='rgb(0, 0, 255)' />";
        var expected = new[] { First, Second }.Select(use => GetTile(Items(Parse(Svg(use))).OfType<DrawPathItem>().Last()).Dump());
        var tiles = Items(Parse(Svg(First + Second))).OfType<DrawPathItem>().TakeLast(2).Select(item => GetTile(item).Dump());
        Assert.Equal(expected, tiles);
    }

    [Fact]
    public void Pattern_TileWithACycleIsNotReusedOutsideOfTheCycle()
    {
        // The reference of b to a is only invalid in the content of a
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <pattern id=a width=10 height=10 patternUnits=userSpaceOnUse><rect width=10 height=10 fill='url(#b) rgb(1, 1, 1)'/></pattern>
              <pattern id=b width=10 height=10 patternUnits=userSpaceOnUse><rect width=10 height=10 fill='url(#a) rgb(2, 2, 2)'/></pattern>
              <rect width=50 height=50 fill='url(#a)'/><rect width=50 height=50 fill='url(#b)'/><rect width=50 height=50 fill='url(#a)'/>
            </svg>
            """);
        Assert.Equal(["#020202", "#010101", "#020202"], Items(document).OfType<DrawPathItem>().Select(item =>
        {
            var nested = GetTile(Assert.Single(GetTile(item).Items.ToArray().OfType<DrawPathItem>()));
            return nested.Dump().Split("fill ")[1][..7];
        }));
    }

    [Fact(DisableParallelization = true)]
    public void Pattern_ElementsPaintedByNestedPatternsAreLimited()
    {
        // Each pattern has 10 rects filled by the previous one: the rendering of the last one draws 10^8 rects
        var patterns = new StringBuilder("<pattern id=p0 width=9 height=9 patternUnits=userSpaceOnUse><rect width=9 height=9 /></pattern>");
        for (var i = 1; i <= 8; i++)
        {
            patterns.Append(CultureInfo.InvariantCulture, $"<pattern id=p{i} width=9 height=9 patternUnits=userSpaceOnUse>").Insert(patterns.Length, $"<rect width=9 height=9 fill='url(#p{i - 1})' />", 10).Append("</pattern>");
        }

        var document = Parse($"<svg width=100 height=100 style='display: block'>{patterns}<rect width=100 height=100 fill='url(#p8)' /></svg>");
        var count = CpuTimeBudget.Run("Painting nested patterns", TimeSpan.FromSeconds(10), () => Count(document.GetDisplayList()!));
        Assert.InRange(count, 10_000, 300_000);

        static long Count(DisplayList list) => list.Items.ToArray().OfType<DrawPathItem>().Sum(item => 1 + (item.Paint.Shader is TiledShader ? Count(GetTile(item)) : 0));
    }

    private static DisplayList GetTile(DrawPathItem item)
        => Assert.IsType<DisplayListShader>(Assert.IsType<TiledShader>(item.Paint.Shader).Content).Content;

    [Fact]
    public void Stroke_PathLengthScalesTheDashes()
    {
        var document = Parse("<svg width=100 height=100 style='display: block'><path d='M0 10H100' pathLength=10 stroke='rgb(0, 0, 0)' stroke-dasharray='1 1'/></svg>");
        Assert.Contains("stroke #000000 width=1 dashes=10,10", Dump(document), StringComparison.Ordinal);
    }

    [Fact]
    public void Stroke_NonScalingStrokeIsInTheCoordinatesOfThePainting()
    {
        var document = Parse("""
            <svg width=100 height=100 viewBox='0 0 10 10' style='display: block'>
              <line x1=0 y1=5 x2=10 y2=5 stroke='rgb(0, 0, 0)' stroke-width=2 vector-effect=non-scaling-stroke />
            </svg>
            """);
        var dump = Dump(document);
        Assert.Contains("draw-path M0 50L100 50 stroke #000000 width=2", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_NonScalingStroke()
    {
        var document = Parse("""
            <svg width=200 height=200 style='display: block'>
              <text y=10 font-family=Ahem font-size=10 fill=none stroke='rgb(0, 0, 0)' stroke-width=4 stroke-dasharray='8 2' vector-effect=non-scaling-stroke transform='scale(2)' style='text-shadow: 1px 1px rgb(255, 0, 0)'>a</text>
            </svg>
            """);

        // The lengths of the stroke are in the host coordinate space: they are half as long in the user space of the text. The
        // shadow has the same stroke as the glyphs.
        var strokes = Items(document).OfType<DrawGlyphsItem>().Where(item => item.Paint.Style == PaintStyle.Stroke).Select(item => item.Paint.Stroke!).ToList();
        Assert.Equal(2, strokes.Count);
        Assert.All(strokes, stroke =>
        {
            Assert.Equal(2, stroke.Width);
            Assert.Equal([4d, 1d], stroke.Dashes!);
        });
    }

    [Theory]
    [InlineData("will-change: opacity", true)]
    [InlineData("isolation: isolate", true)]
    [InlineData("will-change: color", false)]
    public void WillChange_IsolatesTheGroup(string style, bool isIsolated)
    {
        var document = Parse("<svg width=100 height=100 style='display: block'><rect width=100 height=100 fill='rgb(255, 0, 0)' /><g style='" + style + "'><rect width=50 height=50 fill='rgb(0, 255, 0)' style='mix-blend-mode: multiply' /></g></svg>");
        Assert.Equal(isIsolated, Items(document).OfType<SaveLayerItem>().Any(item => item.Source is SvgElement { LocalName: "g" }));
    }

    [Fact]
    public void Markers_ArePaintedAtTheVerticesWithTheirOrientation()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <marker id=m markerWidth=4 markerHeight=4 refX=2 refY=2 orient=auto markerUnits=userSpaceOnUse><rect width=4 height=4 fill='context-stroke'/></marker>
              <polyline points='10,10 50,10 50,50' fill=none stroke='rgb(0, 0, 255)' marker-start='url(#m)' marker-mid='url(#m)' marker-end='url(#m)'/>
            </svg>
            """);
        var markers = Items(document).OfType<DrawPathItem>().Where(item => item.Source is SvgElement { LocalName: "rect" }).ToList();
        Assert.Equal(3, markers.Count);
        Assert.All(markers, item => Assert.Equal(DisplayColor.FromRgb(0, 0, 255), item.Paint.Color));

        // The middle vertex turns from 0 to 90 degrees: the marker is rotated by 45 degrees
        Assert.Contains("transform matrix(0.707, 0.707, -0.707, 0.707, 50, 7.172)", Dump(document), StringComparison.Ordinal);
    }

    [Fact]
    public void Markers_ShorthandSetsTheThreeProperties()
    {
        var document = Parse("<svg><g id=g style='marker: url(#m)'/></svg>");
        var style = document.GetStyleEngine().GetStyle(document.GetElementById("g")!);
        Assert.Equal(style.GetComputedValue("marker-start"), style.GetComputedValue("marker-end"));
        Assert.StartsWith("url(", style.GetComputedValue("marker-mid"), StringComparison.Ordinal);
    }

    [Fact]
    public void PaintOrder_KeepsTheSpecifiedOrder()
    {
        var document = Parse("<svg><g id=a style='paint-order: stroke fill markers'/><g id=b style='paint-order: markers stroke fill'/></svg>");
        Assert.Equal("stroke", document.GetStyleEngine().GetStyle(document.GetElementById("a")!).GetComputedValue("paint-order"));
        Assert.Equal("markers stroke", document.GetStyleEngine().GetStyle(document.GetElementById("b")!).GetComputedValue("paint-order"));
    }

    [Fact]
    public void Text_PaintsTheGlyphsOfTheCharacters()
    {
        var document = Parse("<svg width=200 height=100 style='display: block'><text x=10 y=50 font-family=Ahem font-size=20 fill='rgb(0, 128, 0)'>ab</text></svg>");
        var glyphs = Items(document).OfType<DrawGlyphsItem>().Single();
        Assert.Equal("ab", glyphs.Run.Text);
        Assert.Equal(DisplayColor.FromRgb(0, 128, 0), glyphs.Paint.Color);
        Assert.Equal(new PhysicalOffset(10, 50), glyphs.Run.Positions[0]);
        Assert.Equal(new PhysicalOffset(30, 50), glyphs.Run.Positions[1]);
    }

    [Fact]
    public void Text_SelectionPaintsWithTheHighlightPaints()
    {
        var document = Parse("""
            <style>::selection { background-color: rgb(255, 255, 0); fill: rgb(0, 0, 255); stroke: rgb(255, 0, 0); stroke-width: 2px }</style>
            <svg width=200 height=100 style='display: block'><text id=t x=10 y=50 font-family=Ahem font-size=20 fill='rgb(0, 128, 0)'>abcd</text></svg>
            """);
        var text = document.GetElementById("t")!.FirstChild!;
        var range = document.CreateRange();
        range.SetStart(text, 1);
        range.SetEnd(text, 3);
        document.GetSelection()!.AddRange(range);

        // The background of the selection covers the glyph cells of "bc", under the glyphs
        var items = Items(document);
        var background = items.OfType<DrawPathItem>().Single();
        Assert.Equal(DisplayColor.FromRgb(255, 255, 0), background.Paint.Color);
        Assert.Equal(new PhysicalRect(30, 34, 40, 20), background.Path.GetBounds());
        Assert.True(Array.IndexOf(items, background) < Array.FindIndex(items, item => item is DrawGlyphsItem));

        // "bc" is filled and stroked with the paints of the selection, "a" and "d" with the fill of the text
        var glyphs = items.OfType<DrawGlyphsItem>().ToArray();
        Assert.Equal(["a", "bc", "d", "bc"], glyphs.Select(item => item.Run.Text));
        Assert.Equal(DisplayColor.FromRgb(0, 128, 0), glyphs[0].Paint.Color);
        Assert.Equal(DisplayColor.FromRgb(0, 0, 255), glyphs[1].Paint.Color);
        Assert.Equal(DisplayColor.FromRgb(0, 128, 0), glyphs[2].Paint.Color);
        Assert.Equal(PaintStyle.Stroke, glyphs[3].Paint.Style);
        Assert.Equal(DisplayColor.FromRgb(255, 0, 0), glyphs[3].Paint.Color);
        Assert.Equal(2, glyphs[3].Paint.Stroke!.Width);
    }

    [Fact]
    public void Text_SelectionColorIsTheFillOfTheSelectedText()
    {
        // A selection that only specifies color: no default background, the glyphs are filled with the color
        var document = Parse("""
            <style>::selection { color: rgb(0, 0, 255) }</style>
            <svg width=200 height=100 style='display: block'><text id=t x=10 y=50 font-family=Ahem font-size=20 fill='rgb(0, 128, 0)'>ab</text></svg>
            """);
        var range = document.CreateRange();
        range.SelectNodeContents(document.GetElementById("t")!);
        document.GetSelection()!.AddRange(range);
        var items = Items(document);
        Assert.Empty(items.OfType<DrawPathItem>());
        Assert.Equal(DisplayColor.FromRgb(0, 0, 255), items.OfType<DrawGlyphsItem>().Single().Paint.Color);
    }

    [Fact]
    public void Text_RightToLeftRunIsPaintedFromItsLeftEdge()
    {
        // The glyphs of "bc", reordered by the override, are painted at their visual positions in the direction of the line
        var document = Parse("<svg width=200 height=100 style='display: block'><text x=10 y=50 font-family=Ahem font-size=20>a<tspan style='unicode-bidi: bidi-override; direction: rtl'>bc</tspan></text></svg>");
        var glyphs = Items(document).OfType<DrawGlyphsItem>().ToArray();
        Assert.Equal(2, glyphs.Length);
        Assert.Equal("bc", glyphs[1].Run.Text);
        Assert.Equal(new PhysicalOffset(50, 50), glyphs[1].Run.Positions[0]);
        Assert.Equal(new PhysicalOffset(30, 50), glyphs[1].Run.Positions[1]);
    }

    [Fact]
    public void Use_InstanceInheritsFromTheUseElement()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <style>.container rect { fill: rgb(255, 0, 0) }</style>
              <defs><g class=container><rect id=r width=10 height=10 /></g></defs>
              <use href='#r' fill='rgb(0, 128, 0)'/>
            </svg>
            """);

        // The selectors do not cross the root of the use-element shadow tree: the rect inherits the fill of the use element
        var item = Items(document).OfType<DrawPathItem>().Single();
        Assert.Equal(DisplayColor.FromRgb(0, 128, 0), item.Paint.Color);
    }

    [Fact(DisableParallelization = true)]
    public void Use_ElementsPaintedByAFanOutAreLimited()
    {
        // Each group references the previous one 10 times: 10^8 instances of the rect, under the depth limit of the use elements
        var groups = new StringBuilder("<g id=g0><rect width=1 height=1 /></g>");
        for (var i = 1; i <= 8; i++)
        {
            groups.Append(CultureInfo.InvariantCulture, $"<g id=g{i}>");
            for (var j = 0; j < 10; j++)
            {
                groups.Append(CultureInfo.InvariantCulture, $"<use href='#g{i - 1}'/>");
            }

            groups.Append("</g>");
        }

        var document = Parse($"<svg width=100 height=100 style='display: block'><defs>{groups}</defs><use href='#g8'/></svg>");
        var count = CpuTimeBudget.Run("Painting a fan-out of use elements", TimeSpan.FromSeconds(10), () => Items(document).OfType<DrawPathItem>().Count());
        Assert.InRange(count, 10_000, 100_000);
    }

    [Theory]
    [InlineData("clipPath", "clip-path")]
    [InlineData("mask", "mask")]
    public void ClipPathsAndMasks_ContentIsPaintedOnceForTheElementsThatReferenceIt(string elementName, string property)
    {
        var document = Parse($"""
            <svg width=800 height=600 style='display: block'>
              <{elementName} id=r>{string.Concat(Enumerable.Range(0, 20).Select(i => string.Create(CultureInfo.InvariantCulture, $"<circle cx={i * 9} cy=9 r=5 fill=white />")))}</{elementName}>
              {string.Concat(Enumerable.Range(0, 30).Select(i => string.Create(CultureInfo.InvariantCulture, $"<rect y={i * 10} width={100 + i} height=9 {property}='url(#r)' />")))}
            </svg>
            """);
        var shapes = Items(document).OfType<DrawPathItem>().Where(item => item.Source is SvgCircleElement).ToArray();
        Assert.Equal(20 * 30, shapes.Length);
        Assert.Equal(20, shapes.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Theory]
    [InlineData("<clipPath id=r0 clipPathUnits=objectBoundingBox><circle r='.5'/><rect width='.4' height='.4'/></clipPath>")]
    [InlineData("<clipPath id=n0 clipPathUnits=objectBoundingBox><rect width='.7' height='.7'/></clipPath><clipPath id=r0 clip-path='url(#n0)'><circle r=20 /><rect width=9 height=9 /></clipPath>")]
    [InlineData("<clipPath id=n0 clipPathUnits=objectBoundingBox><circle r='.5'/><rect width='.4' height='.4'/></clipPath><clipPath id=r0><circle r=20 clip-path='url(#n0)' /><rect width=9 height=9 /></clipPath>")]
    [InlineData("<clipPath id=r0><rect width='50%' height=9 /><text y=20>text</text></clipPath>")]
    [InlineData("<mask id=r0 maskContentUnits=objectBoundingBox><rect width='.5' height='.5' fill=white /></mask>")]
    [InlineData("<mask id=n0><rect width=9 height=9 fill=white /></mask><mask id=r0><g mask='url(#n0)'><rect width='50%' height=9 fill=white /></g></mask>")]
    [InlineData("<pattern id=n0 width='.2' height='.2'><rect width=9 height=9 fill=white /></pattern><mask id=r0><rect width=90 height=90 fill='url(#n0)' /></mask>")]
    public void ClipPathsAndMasks_ContentIsPaintedForTheContextOfTheElement(string resource)
    {
        // The elements have other boxes, transforms and viewports; the content of each one is the same as with a resource of its own
        var property = resource.Contains("<mask", StringComparison.Ordinal) ? "mask" : "clip-path";
        string Svg(bool shared)
        {
            var svg = new StringBuilder("<svg width=800 height=600 style='display: block'><defs>");
            string[] shapes =
            [
                "<rect width=50 height=40 {0} />",
                "<rect width=50 height=40 {0} />",
                "<rect width=70 height=40 {0} />",
                "<g transform='scale(2)'><rect width=50 height=40 {0} /></g>",
                "<svg width=300 height=200 viewBox='0 0 30 20'><rect width=50 height=40 {0} /></svg>",
                "<rect width=50 height=40 {0} />",
            ];
            for (var i = 0; i < shapes.Length; i++)
            {
                svg.Append(resource.Replace("n0", $"n{i}", StringComparison.Ordinal).Replace("r0", $"r{i}", StringComparison.Ordinal));
            }

            svg.Append("</defs>");
            for (var i = 0; i < shapes.Length; i++)
            {
                svg.Append(string.Format(CultureInfo.InvariantCulture, shapes[i], $"{property}='url(#r{(shared ? 0 : i)})'"));
            }

            return svg.Append("</svg>").ToString();
        }

        Assert.Equal(Dump(Parse(Svg(shared: false))), Dump(Parse(Svg(shared: true))));
    }

    [Theory(DisableParallelization = true)]
    [InlineData("clipPath", "clip-path", 3, false)]
    [InlineData("clipPath", "clip-path", 8, true)]
    [InlineData("mask", "mask", 3, false)]
    [InlineData("mask", "mask", 7, true)]
    public void NestedClipPathsAndMasks_LayersOpenedByAFanOutAreLimited(string elementName, string property, int depth, bool isLimited)
    {
        // Each element has 8 children that use the previous one: 8^depth references, that open layers
        var elements = new StringBuilder($"<{elementName} id=e0><rect width=5 height=5 fill=white /></{elementName}>");
        for (var i = 1; i <= depth; i++)
        {
            elements.Append(CultureInfo.InvariantCulture, $"<{elementName} id=e{i}>");
            elements.Insert(elements.Length, string.Create(CultureInfo.InvariantCulture, $"<rect width=9 height=9 fill=white {property}='url(#e{i - 1})' />"), 8);
            elements.Append(CultureInfo.InvariantCulture, $"</{elementName}>");
        }

        var document = Parse(string.Create(CultureInfo.InvariantCulture, $"<svg width=100 height=100 style='display: block'><defs>{elements}</defs><rect width=100 height=100 {property}='url(#e{depth})' /></svg>"));
        var count = CpuTimeBudget.Run("Painting a fan-out of nested SVG resources", TimeSpan.FromSeconds(10), () => Items(document).OfType<SaveLayerItem>().Count());
        if (isLimited)
        {
            Assert.InRange(count, 5_000, 20_000);
        }
        else
        {
            // The layer of each clipped rect (8 + 8^2 + 8^3), and the one of its clip path or its mask (and of the mask layer)
            Assert.Equal((8 + 64 + 512 + 1) * (elementName == "mask" ? 3 : 2), count);
        }

        // The point is in the clipping path of the rects, and not in the one of the first element of the chain
        if (elementName == "clipPath")
        {
            Assert.Null(CpuTimeBudget.Run("Hit testing a fan-out of nested clip paths", TimeSpan.FromSeconds(10), () => document.ElementFromPoint(7, 7) as SvgRectElement));
        }
    }

    [Theory]
    [InlineData("<mask id=a><rect id=r width=50 height=50 fill=white mask='url(#a)' /></mask>")]
    [InlineData("<mask id=a><rect id=r width=50 height=50 fill=white mask='url(#b)' /></mask><mask id=b><rect width=20 height=20 fill=white mask='url(#a)' /></mask>")]
    [InlineData("<mask id=a><rect id=r width=50 height=50 fill='url(#p)' /></mask><pattern id=p width=10 height=10 patternUnits=userSpaceOnUse><rect width=10 height=10 fill=white mask='url(#a)' /></pattern>")]
    public void Mask_ReferenceCycleIsIgnored(string elements)
    {
        // https://drafts.fxtf.org/css-masking/#MaskElement: the reference to the mask being painted is invalid
        var document = Parse($"<svg width=100 height=100 style='display: block'>{elements}<rect width=100 height=100 mask='url(#a)' /></svg>");
        Assert.Contains(Items(document).OfType<DrawPathItem>(), item => ReferenceEquals(item.Source, document.GetElementById("r")));
    }

    [Theory]
    [InlineData("<marker id=m><path id=r d='M0 0L4 2L0 4z' marker-mid='url(#m)' /></marker><polyline points='10,30 20,40 30,30' marker-mid='url(#m)' />", 2)]
    [InlineData("<polyline points='10,30 20,40 30,30' marker-mid='url(#m)'><marker id=m><path id=r d='M0 0L4 2L0 4z' /></marker></polyline>", 2)]
    [InlineData("<marker id=m><path id=r d='M0 0L4 2L0 4z' marker-mid='url(#n)' /></marker><marker id=n><path d='M0 0L4 2L0 4z' marker-mid='url(#m)' /></marker><polyline points='10,30 20,40 30,30' marker-mid='url(#m)' />", 4)]
    [InlineData("<marker id=m><path id=r d='M0 0L4 2L0 4z' fill='url(#p)' /></marker><pattern id=p width=10 height=10 patternUnits=userSpaceOnUse><path d='M0 0L4 2L0 4z' marker-mid='url(#m)' /></pattern><polyline points='10,30 20,40 30,30' marker-mid='url(#m)' />", 2)]
    public void Marker_ReferenceCycleIsIgnored(string elements, int expectedCount)
    {
        // The reference to the marker being painted is invalid (also when the content of the marker inherits it): else, each vertex of a
        // path of its content paints the content again
        var document = Parse($"<svg width=100 height=100 style='display: block'>{elements}</svg>");
        var items = Items(document).OfType<DrawPathItem>().ToArray();
        Assert.Equal(expectedCount, items.Length);
        Assert.Single(items, item => ReferenceEquals(item.Source, document.GetElementById("r")));
    }

    [Fact]
    public void Marker_TileWithACycleIsNotReusedOutsideOfTheCycle()
    {
        // The reference of the pattern to the marker is only invalid in the content of the marker
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <marker id=m markerUnits=userSpaceOnUse><rect width=5 height=5 fill='url(#p) rgb(1, 1, 1)'/></marker>
              <pattern id=p width=10 height=10 patternUnits=userSpaceOnUse><path d='M0 0L4 2L0 4z' marker-start='url(#m)'/></pattern>
              <path d='M10 10h20' marker-start='url(#m)'/><rect width=50 height=50 fill='url(#p)'/><path d='M10 30h20' marker-start='url(#m)'/>
            </svg>
            """);
        var tiles = Items(document).OfType<DrawPathItem>().Where(item => item.Source is SvgElement { LocalName: "rect" }).Select(item => GetTile(item).Items.ToArray().OfType<DrawPathItem>().Count());
        Assert.Equal([1, 2, 1], tiles);
    }

    [Fact(DisableParallelization = true)]
    public void Marker_ElementsPaintedByNestedMarkersAreLimited()
    {
        // The path of each marker has 8 vertices whose marker-mid is the previous marker: 8^10 instances
        var markers = new StringBuilder("<marker id=m0 markerUnits=userSpaceOnUse><path d='M0 0h1' fill=none stroke=black /></marker>");
        for (var i = 1; i <= 10; i++)
        {
            markers.Append(CultureInfo.InvariantCulture, $"<marker id=m{i} markerUnits=userSpaceOnUse markerWidth=10 markerHeight=10><path d='M0 0 L1 0 L2 0 L3 0 L4 0 L5 0 L6 0 L7 0 L8 0 L9 0' fill=none stroke=black marker-mid='url(#m{i - 1})'/></marker>");
        }

        var document = Parse($"<svg width=100 height=100 style='display: block'>{markers}<path d='M10 10 L20 10 L30 10' fill=none stroke=black marker-mid='url(#m10)'/></svg>");
        var count = CpuTimeBudget.Run("Painting nested markers", TimeSpan.FromSeconds(5), () => Items(document).OfType<DrawPathItem>().Count());
        Assert.InRange(count, 10_000, 100_001);
    }

    [Fact(DisableParallelization = true)]
    public void FeImage_ElementsPaintedByAFanOutAreLimited()
    {
        // Each of the 200 feImage primitives of the filter paints a rect filtered by the same filter: 200^4 nested images under
        // the depth limit of feImage. The primitives of the filters built for the painted rects are counted.
        var images = new StringBuilder();
        for (var i = 0; i < 200; i++)
        {
            images.Append("<feImage href='#r'/>");
        }

        var document = Parse($"<svg width=100 height=100 style='display: block'><filter id=f>{images}</filter><defs><rect id=r width=10 height=10 filter='url(#f)'/></defs><rect width=10 height=10 filter='url(#f)'/></svg>");
        var displayList = CpuTimeBudget.Run("Painting a fan-out of feImage primitives", TimeSpan.FromSeconds(5), () => document.GetDisplayList()!);
        var count = 0L;
        var lists = new Stack<DisplayList>([displayList]);
        while (lists.TryPop(out var list))
        {
            foreach (var item in list.Items)
            {
                if (item is not SaveLayerItem { Filters: { } filters })
                    continue;

                foreach (var primitive in filters.OfType<FilterGraph>().SelectMany(graph => graph.Primitives))
                {
                    count++;
                    if (primitive is ImagePrimitive image)
                    {
                        lists.Push(image.Content);
                    }
                }
            }
        }

        Assert.InRange(count, 1_000, 200_000);
    }

    [Fact]
    public void NestedSvg_ClipsToItsViewport()
    {
        var document = Parse("<svg width=100 height=100 style='display: block'><svg x=10 y=10 width=20 height=20><rect width=50 height=50 /></svg></svg>");
        Assert.Contains("clip-rect (10, 10, 20x20)", Dump(document), StringComparison.Ordinal);
    }

    [Fact]
    public void ConditionalProcessing_SwitchPaintsTheFirstMatchingChild()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'><switch>
              <rect width=10 height=10 fill='rgb(255, 0, 0)' requiredExtensions='http://example.com/unknown'/>
              <rect width=10 height=10 fill='rgb(0, 0, 255)' systemLanguage='fr'/>
              <rect width=10 height=10 fill='rgb(0, 128, 0)' systemLanguage='en-GB'/>
              <rect width=10 height=10 fill='rgb(255, 0, 0)'/>
            </switch></svg>
            """);
        Assert.Equal(DisplayColor.FromRgb(0, 128, 0), Items(document).OfType<DrawPathItem>().Single().Paint.Color);
    }

    [Theory]
    [InlineData(null, "en")]
    [InlineData("fr-FR", "fr")]
    [InlineData("FR", "fr")]
    [InlineData("de,fr", "fr")]
    [InlineData("de", "other")]
    public void ConditionalProcessing_SystemLanguageMatchesTheLanguagesOfTheBrowsingContext(string? languages, string expected)
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'><switch>
              <rect id=en width=10 height=10 fill='rgb(0, 0, 1)' systemLanguage='en-GB'/>
              <rect id=fr width=10 height=10 fill='rgb(0, 0, 2)' systemLanguage='es, fr-CA'/>
              <rect id=other width=10 height=10 fill='rgb(0, 0, 3)'/>
            </switch></svg>
            """, languages?.Split(','));
        var ids = new[] { "en", "fr", "other" };
        Assert.Equal(DisplayColor.FromRgb(0, 0, (byte)(Array.IndexOf(ids, expected) + 1)), Items(document).OfType<DrawPathItem>().Single().Paint.Color);
        Assert.Equal([expected], ids.Where(id => document.GetElementById(id)!.GetBoundingClientRect().Width > 0));
        Assert.Same(document.GetElementById(expected), document.ElementFromPoint(5, 5));
    }

    [Theory]
    [InlineData(null, "#000003")]
    [InlineData("fr-FR", "#000002")]
    public void ConditionalProcessing_SvgImageUsesTheLanguagesOfItsHost(string? language, string expected)
    {
        var host = Parse("<p>x</p>", language is null ? null : [language]);
        var bytes = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='50' height='50'><switch><rect systemLanguage='fr' width='50' height='50' fill='#000002'/><rect width='50' height='50' fill='#000003'/></switch></svg>");
        var image = SvgImage.Get(new PaintImage("data:image/svg+xml,", 50, 50, bytes, "image/svg+xml"), host)!;
        Assert.Equal(DisplayColor.FromRgb(0, 0, (byte)(expected[^1] - '0')), image.GetDisplayList(new PhysicalSize(50, 50))!.Items.ToArray().OfType<DrawPathItem>().Single().Paint.Color);

        // An image in the image has the languages of the document that uses the outer image
        var nested = SvgImage.Get(new PaintImage("data:image/svg+xml,", 50, 50, bytes, "image/svg+xml"), image.Document)!;
        Assert.Equal(DisplayColor.FromRgb(0, 0, (byte)(expected[^1] - '0')), nested.GetDisplayList(new PhysicalSize(50, 50))!.Items.ToArray().OfType<DrawPathItem>().Single().Paint.Color);
    }

    [Theory]
    [InlineData(null, 3)]
    [InlineData("fr-FR", 2)]
    public void ConditionalProcessing_ExternalDocumentOfAUseElementUsesTheLanguagesOfItsHost(string? language, int expected)
    {
        const string Sprite = "<svg xmlns='http://www.w3.org/2000/svg'><switch id='s'><rect systemLanguage='fr' width='5' height='5' fill='#000002'/><rect width='5' height='5' fill='#000003'/></switch></svg>";
        var context = _contexts.Create(new BrowsingContextOptions
        {
            TimeProvider = _clock,
            Viewport = new ViewportOptions { Width = 800, Height = 600 },
            Languages = language is null ? null : [language],
            DocumentLoader = new DelegateLoader(_ => new DocumentResource(Encoding.UTF8.GetBytes(Sprite)) { Headers = [new("Content-Type", "image/svg+xml")] }),
        });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><svg width=100 height=100 style='display: block'><use href='a.svg#s'/></svg>");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(DisplayColor.FromRgb(0, 0, (byte)expected), Items(document).OfType<DrawPathItem>().Single().Paint.Color);
    }

    [Fact]
    public void ShapeRendering_CrispEdgesTurnsOffTheAntialiasing()
    {
        var document = Parse("<svg width=100 height=100 style='display: block'><rect width=10 height=10 shape-rendering=crispEdges /></svg>");
        Assert.False(Items(document).OfType<DrawPathItem>().Single().Paint.AntiAlias);
    }

    [Fact]
    public void SvgImage_DocumentIsLaidOutAtTheSizeOfTheImage()
    {
        var host = HtmlDocumentParser.ParseDocument("<p>x</p>");
        var bytes = System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='50' height='50'><rect width='50' height='50' fill='blue'/></svg>");
        var image = new PaintImage("data:image/svg+xml,", 50, 50, bytes, "image/svg+xml");
        var svgImage = SvgImage.Get(image, host);
        Assert.NotNull(svgImage);
        Assert.Equal(50, svgImage.NaturalSize.Width);

        // The viewBox of the natural size is synthesized: the image is scaled to the size it is drawn at
        var list = svgImage.GetDisplayList(new PhysicalSize(100, 100));
        Assert.NotNull(list);
        Assert.Contains("transform matrix(2, 0, 0, 2, 0, 0)", list.Dump(), StringComparison.Ordinal);
        Assert.Same(list, svgImage.GetDisplayList(new PhysicalSize(100, 100)));
    }

    [Fact]
    public void SvgImage_ViewOfTheFragmentOverridesTheViewBox()
    {
        var host = HtmlDocumentParser.ParseDocument("<p>x</p>");
        var bytes = System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='200' height='200' viewBox='0 0 200 200'><view id='half' viewBox='0 0 100 100'/><rect width='50' height='50' fill='blue'/></svg>");

        // svgView(): the viewBox of the view replaces the one of the root (0 0 200 200), and its transform applies to the content
        var image = new PaintImage("https://example.com/a.svg#svgView(viewBox(100,0,100,100);transform(scale(2)))", 200, 200, bytes, "image/svg+xml");
        var list = SvgImage.Get(image, host)!.GetDisplayList(new PhysicalSize(100, 100));
        Assert.Contains("transform matrix(2, 0, 0, 2, -100, 0)", list!.Dump(), StringComparison.Ordinal);

        // The id of a view element
        image = new PaintImage("https://example.com/a.svg#half", 200, 200, bytes, "image/svg+xml");
        list = SvgImage.Get(image, host)!.GetDisplayList(new PhysicalSize(100, 100));
        Assert.DoesNotContain("transform matrix(0.5", list!.Dump(), StringComparison.Ordinal);

        // A view specification followed by something else than a time segment is ignored
        image = new PaintImage("https://example.com/a.svg#svgView(viewBox(100,0,100,100))&xywh=0,0,10,10", 200, 200, bytes, "image/svg+xml");
        list = SvgImage.Get(image, host)!.GetDisplayList(new PhysicalSize(100, 100));
        Assert.Contains("transform matrix(0.5, 0, 0, 0.5, 0, 0)", list!.Dump(), StringComparison.Ordinal);

        // White space is not permitted around the parameters: the view specification is ignored
        image = new PaintImage("https://example.com/a.svg#svgView(viewBox(100,0,100,100) ;transform(scale(2)))", 200, 200, bytes, "image/svg+xml");
        list = SvgImage.Get(image, host)!.GetDisplayList(new PhysicalSize(100, 100));
        Assert.Contains("transform matrix(0.5, 0, 0, 0.5, 0, 0)", list!.Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void SvgImage_LinkParametersAreEnvironmentVariablesOfTheImage()
    {
        var host = Parse("""
            <div id=a style='color: rgb(0, 128, 0); link-parameters: param(--bg <color>: currentcolor)'></div>
            <div id=b style='--bg: rgb(0, 0, 255); link-parameters: param(--bg: red), param(--bg <color>: notacolor), param(--bg)'></div>
            <div id=c></div>
            """);
        var bytes = System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10' fill='env(--bg, rgb(255, 0, 255))'/></svg>");
        var image = new PaintImage("https://example.com/a.svg", 10, 10, bytes, "image/svg+xml");
        var svgImage = SvgImage.Get(image, host)!;
        string Paint(string id, string url)
        {
            var style = host.GetStyleEngine().GetStyle(host.GetElementById(id)!);
            return svgImage.GetDisplayList(new PhysicalSize(10, 10), linkParameters: CssLinkParameters.Resolve(style, url, urlModifiers: null, host))!.Dump();
        }

        // A typed value is resolved against the element (currentcolor is its color)
        Assert.Contains("fill #008000", Paint("a", image.Url), StringComparison.Ordinal);

        // The last valid parameter of a name wins: a typed value that does not match its type is ignored, a parameter without
        // value takes the value of the custom property of the element
        Assert.Contains("fill #0000ff", Paint("b", image.Url), StringComparison.Ordinal);

        // Without parameters, env() uses its fallback; the link parameter directives of the fragment are parameters too
        Assert.Contains("fill #ff00ff", Paint("c", image.Url), StringComparison.Ordinal);
        Assert.Contains("fill #ffff00", Paint("c", image.Url + "#:~:param(--bg:%20rgb(255,%20255,%200))"), StringComparison.Ordinal);

        // The fragment directive comes after the link-parameters property
        Assert.Contains("fill #ffff00", Paint("a", image.Url + "#:~:text=x&param(--bg:%20rgb(255,%20255,%200))"), StringComparison.Ordinal);
        Assert.Contains("fill #008000", Paint("a", image.Url), StringComparison.Ordinal);
    }

    [Fact]
    public void SvgImage_FragmentDirectiveIsNotPartOfTheFragmentOfTheDocument()
    {
        var host = HtmlDocumentParser.ParseDocument("<p>x</p>");
        var bytes = System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><style>#box:target { fill: rgb(0, 128, 0) }</style><rect id='box' width='10' height='10' fill='red'/></svg>");
        var image = new PaintImage("https://example.com/a.svg#box:~:param(--bg:green)", 10, 10, bytes, "image/svg+xml");
        var svgImage = SvgImage.Get(image, host)!;
        Assert.Equal("#box", svgImage.Document.UrlRecord.Fragment is { } fragment ? "#" + fragment : null);
        Assert.Contains("fill #008000", svgImage.GetDisplayList(new PhysicalSize(10, 10))!.Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void Use_PercentagesOfTheReferencedSvgReferToTheViewportOfTheUseElement()
    {
        var document = Parse("""
            <svg width=800 height=600 style='display: block'>
              <defs><svg id=s><rect width='100%' height='100%' fill='rgb(0, 128, 0)'/></svg></defs>
              <svg width=10 height=10 overflow=visible><use href='#s' x=90 y=90 /><use href='#s' width=90 height=40 /></svg>
            </svg>
            """);

        // Without width and height, the svg element is 100% of the viewport of the use element (10x10), not of its own parent
        Assert.Equal(2, Items(document).OfType<DrawPathItem>().Count());
        var dump = Dump(document);
        Assert.Contains("draw-path M0 0L10 0L10 10L0 10Z", dump, StringComparison.Ordinal);
        Assert.Contains("draw-path M0 0L90 0L90 40L0 40Z", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void Use_HrefIsTrimmedAndItsFragmentPercentDecoded()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <defs><rect id='a b' width=10 height=10 fill='rgb(0, 128, 0)'/></defs>
              <use href=' #a%20b '/>
            </svg>
            """);
        Assert.Equal(DisplayColor.FromRgb(0, 128, 0), Items(document).OfType<DrawPathItem>().Single().Paint.Color);
    }

    [Fact]
    public void Use_ExternalResourceDocumentIsFetched()
    {
        var requests = new List<string>();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            TimeProvider = _clock,
            Viewport = new ViewportOptions { Width = 800, Height = 600 },
            DocumentLoader = new ResourceLoader(requests),
        });
        var document = context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html><svg width=100 height=100 style='display: block'>
              <use id=u href='sprites.svg#green'/>
              <use href='sprites.svg#none'/>
              <use href='missing.svg#green'/>
              <use href='data:image/svg+xml,<svg xmlns="http://www.w3.org/2000/svg"><rect id="green" width="1" height="1"/></svg>#green'/>
            </svg>
            """);
        _contexts.EventLoop.RunUntilIdle();

        // The referenced element of the resource document is painted with the style sheets of the resource document, where it
        // matches :target; the data: URL is not loaded. The resource is fetched once for the use elements that reference it
        Assert.Equal(["https://example.com/sprites.svg#green", "https://example.com/missing.svg#green"], requests);
        Assert.Equal(DisplayColor.FromRgb(0, 128, 0), Items(document).OfType<DrawPathItem>().Single().Paint.Color);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);

        // A same-document reference replaces the external one
        document.GetElementById("u")!.SetAttribute("href", "#none");
        Assert.Empty(Items(document).OfType<DrawPathItem>());
    }

    [Fact]
    public void Use_ExternalResourceDocumentsPerFragment_AreLimited()
    {
        // The resource is parsed for each fragment up to a limit: the other use elements share one document
        const int Count = 40;
        var sprite = "<svg xmlns='http://www.w3.org/2000/svg'>" + string.Concat(Enumerable.Range(0, Count).Select(i => $"<rect id='e{i}' width='1' height='1' fill='rgb(0, 128, 0)'/>")) + "</svg>";
        var context = _contexts.Create(new BrowsingContextOptions
        {
            TimeProvider = _clock,
            Viewport = new ViewportOptions { Width = 800, Height = 600 },
            DocumentLoader = new DelegateLoader(_ => new DocumentResource(System.Text.Encoding.UTF8.GetBytes(sprite)) { Headers = [new("Content-Type", "image/svg+xml")] }),
        });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><svg width=100 height=100 style='display: block'>" + string.Concat(Enumerable.Range(0, Count).Select(i => $"<use href='a.svg#e{i}' y='{i}'/>")) + "</svg>");
        _contexts.EventLoop.RunUntilIdle();

        var referenced = document.Descendants().OfType<SvgUseElement>().Select(use => use.GetReferencedElement()).ToList();
        Assert.All(referenced, element => Assert.NotNull(element));
        Assert.Equal(Enumerable.Range(0, Count).Select(i => $"e{i}"), referenced.Select(element => element!.Id));
        Assert.InRange(referenced.Select(element => element!.OwnerDocument).Distinct().Count(), 2, SvgResourceDocumentCache.MaxDocumentsPerResource + 1);
        Assert.Equal(Count, Items(document).OfType<DrawPathItem>().Count());
    }

    private sealed class DelegateLoader(Func<DocumentRequest, DocumentResource?> load) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken) => ValueTask.FromResult(load(request));
    }

    [Theory]
    [InlineData("xlink:href", "/icons/sprite.svg#copy", "https://example.com/")]
    [InlineData("href", "/icons/sprite.svg#copy", "https://example.com/")]
    [InlineData("xlink:href", "icons/sprite.svg#copy", "https://example.com/")]
    [InlineData("xlink:href", "/icons/sprite.svg#copy", "http://localhost:5000/")]
    [InlineData("xlink:href", "/icons/sprite.svg#copy", "http://127.0.0.1:5000/")]
    public void Use_SymbolOfAnExternalSprite(string attribute, string href, string pageUrl)
    {
        var requests = new List<string>();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            TimeProvider = _clock,
            Viewport = new ViewportOptions { Width = 800, Height = 600 },
            DocumentLoader = new SpriteLoader(requests),
        });

        // An icon whose only content is a use element that references a symbol of a sprite. The page upgrades the insecure
        // requests: as in Chromium, the requests of a page served over http://localhost are not upgraded, so the request of
        // the sprite (same-origin mode) is a same-origin request
        var document = context.Navigate(pageUrl, _ => $$"""
            <!DOCTYPE html><meta http-equiv=Content-Security-Policy content=upgrade-insecure-requests>
            <style>body { margin: 0; font: 10px/1 Ahem; color: rgb(0, 128, 0) } .icon { height: 1em; fill: currentColor } button { all: unset }</style>
            <button class=action type=button><svg class=icon role=img style='width:1em'><use {{attribute}}='{{href}}'></use></svg>copy</button>
            """);
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal([pageUrl + "icons/sprite.svg#copy"], requests);
        var path = Items(document).OfType<DrawPathItem>().Single();
        Assert.Equal(DisplayColor.FromRgb(0, 128, 0), path.Paint.Color);
        Assert.Contains("draw-path M0 0L448 0L448 512L0 512Z", Dump(document), StringComparison.Ordinal);
    }

    /// <summary>Serves an icon sprite (symbols with a viewBox, as UTF-8 bytes with a BOM and an XML declaration) for /icons/sprite.svg, and a 404 response for the other URLs.</summary>
    private sealed class SpriteLoader(List<string> requests) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            requests.Add(request.Url);
            if (!request.Url.Contains("/icons/sprite.svg", StringComparison.Ordinal))
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource("") { StatusCode = 404, Headers = [new("Content-Type", "text/plain")] });

            const string Sprite = "\uFEFF<?xml version=\"1.0\" encoding=\"utf-8\"?><svg xmlns=\"http://www.w3.org/2000/svg\"><symbol id=\"a\" viewBox=\"0 0 512 512\"><path d=\"M0 0H512V512Z\"/></symbol><symbol id=\"copy\" viewBox=\"0 0 448 512\"><path d=\"M0 0H448V512H0Z\"/></symbol></svg>";
            return ValueTask.FromResult<DocumentResource?>(new DocumentResource(System.Text.Encoding.UTF8.GetBytes(Sprite)) { Headers = [new("Content-Type", "image/svg+xml")] });
        }
    }

    [Fact]
    public void Properties_ReferenceTheElementsOfExternalResourceDocuments()
    {
        var requests = new List<string>();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            TimeProvider = _clock,
            Viewport = new ViewportOptions { Width = 800, Height = 600 },
            DocumentLoader = new PaintServerLoader(requests),
        });
        var document = context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html><style>body { margin: 0 } #box { width: 50px; height: 50px; background: rgb(255, 0, 0); clip-path: url(servers.svg#clip) }</style>
            <svg width=100 height=100 style='display: block'>
              <rect id=gradient width=10 height=10 fill='url(servers.svg#gradient) rgb(255, 0, 0)'/>
              <rect id=missing y=20 width=10 height=10 fill='url(servers.svg#missing) rgb(0, 0, 255)'/>
              <rect id=error y=40 width=10 height=10 fill='url(missing.svg#gradient) rgb(0, 0, 255)'/>
              <rect id=other y=60 width=10 height=10 style='fill: url("https://other.example/servers.svg#gradient") rgb(0, 0, 255)'/>
              <g style='display: none'><rect fill='url(hidden.svg#gradient)'/></g>
            </svg>
            <div id=box></div>
            """);
        _contexts.EventLoop.RunUntilIdle();

        // The document of a reference is fetched once, when the property is required for rendering an element (not for the
        // elements that are not rendered), with a CORS request: the cross-origin response without CORS headers is a network error
        Assert.Equal(["https://example.com/missing.svg", "https://example.com/servers.svg", "https://other.example/servers.svg"], requests.Select(url => url.Split('#')[0]).Order(StringComparer.Ordinal));
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);

        var paths = Items(document).OfType<DrawPathItem>().ToArray();
        Assert.Equal(4, paths.Length);
        Assert.IsType<LinearGradientShader>(paths[0].Paint.Shader);

        // An invalid reference (no element with this id, a network error) uses the fallback
        Assert.Equal(DisplayColor.FromRgb(0, 0, 255), paths[1].Paint.Color);
        Assert.Equal(DisplayColor.FromRgb(0, 0, 255), paths[2].Paint.Color);
        Assert.Equal(DisplayColor.FromRgb(0, 0, 255), paths[3].Paint.Color);

        // The clip path of the CSS box is the one of the resource document
        Assert.Single(Items(document).OfType<ClipPathItem>());
    }

    /// <summary>Serves an SVG document with a gradient and a clip path for servers.svg (without CORS headers), and a 404 response for the other URLs.</summary>
    private sealed class PaintServerLoader(List<string> requests) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            requests.Add(request.Url);
            var resource = request.Url.Contains("/servers.svg", StringComparison.Ordinal)
                ? new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg'><linearGradient id='gradient'><stop offset='0' stop-color='rgb(0, 128, 0)'/><stop offset='1' stop-color='rgb(0, 255, 0)'/></linearGradient><clipPath id='clip'><rect width='25' height='25'/></clipPath></svg>") { Headers = [new("Content-Type", "image/svg+xml")] }
                : new DocumentResource("") { StatusCode = 404, Headers = [new("Content-Type", "text/plain")] };
            return ValueTask.FromResult<DocumentResource?>(resource);
        }
    }

    [Fact]
    public void SvgImage_SpatialMediaFragmentOverridesTheViewBox()
    {
        var host = HtmlDocumentParser.ParseDocument("<p>x</p>");
        var bytes = System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='200' height='200'><rect width='50' height='50' fill='blue'/></svg>");
        string Draw(string fragment) => SvgImage.Get(new PaintImage("https://example.com/a.svg#" + fragment, 200, 200, bytes, "image/svg+xml"), host)!.GetDisplayList(new PhysicalSize(200, 200))!.Dump();

        // The region is the viewBox of the image (in pixels, or in percentages of the size of the image); the last valid one wins
        Assert.Contains("transform matrix(2, 0, 0, 2, -200, -100)", Draw("xywh=100,50,100,100"), StringComparison.Ordinal);
        Assert.Contains("transform matrix(2, 0, 0, 2, -200, -100)", Draw("xywh=pixel:100,50,100,100"), StringComparison.Ordinal);
        Assert.Contains("transform matrix(2, 0, 0, 2, -200, -100)", Draw("xywh=percent:50,25,50,50"), StringComparison.Ordinal);
        Assert.Contains("transform matrix(2, 0, 0, 2, -200, -100)", Draw("xywh=0,0,10,10&t=5&xywh=100,50,100,100&xywh=0,0,0,10"), StringComparison.Ordinal);

        // A region that extends past the image is clipped to it
        Assert.Contains("transform matrix(2, 0, 0, 2, -200, -200)", Draw("xywh=100,100,500,500"), StringComparison.Ordinal);

        // An invalid region is ignored: no area, not integers, a percentage past the image
        foreach (var fragment in (string[])["xywh=100,50,0,100", "xywh=100.5,50,100,100", "xywh=-1,0,100,100", "xywh=percent:50,50,60,50", "xywh=300,0,10,10", "xywh=1,2,3"])
        {
            Assert.DoesNotContain("transform matrix(2", Draw(fragment), StringComparison.Ordinal);
        }
    }

    /// <summary>Serves an SVG document for sprites.svg, and a 404 response for the other URLs.</summary>
    private sealed class ResourceLoader(List<string> requests) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            requests.Add(request.Url);
            var resource = request.Url.Contains("/sprites.svg", StringComparison.Ordinal)
                ? new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg'><style>:target { fill: rgb(0, 128, 0) }</style><rect id='green' width='10' height='10' fill='rgb(255, 0, 0)'/></svg>") { Headers = [new("Content-Type", "image/svg+xml")] }
                : new DocumentResource("") { StatusCode = 404, Headers = [new("Content-Type", "text/plain")] };
            return ValueTask.FromResult<DocumentResource?>(resource);
        }
    }

    [Fact]
    public void ContextFill_CurrentColorIsTheColorOfTheElementThatUsesIt()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block' color='rgb(255, 0, 0)'>
              <defs><g id=g color='rgb(0, 128, 0)'><rect width=10 height=10 fill=context-fill /></g></defs>
              <use href='#g' fill=currentcolor />
            </svg>
            """);
        Assert.Equal(DisplayColor.FromRgb(0, 128, 0), Items(document).OfType<DrawPathItem>().Single().Paint.Color);
    }

    [Fact]
    public void Markers_StrokeWidthUnitsWithNonScalingStroke()
    {
        var document = Parse("""
            <svg width=200 height=200 style='display: block'>
              <marker id=m markerWidth=10 markerHeight=10 refY=5><rect width=10 height=10 fill='rgb(0, 128, 0)'/></marker>
              <line x2=10 y1=5 y2=5 stroke='rgb(255, 0, 0)' stroke-width=10 vector-effect=non-scaling-stroke marker-start='url(#m)' transform='scale(10)'/>
            </svg>
            """);

        // The stroke width (10 px of the host coordinate space) is 1 user unit: the marker is not scaled in the user space
        Assert.Contains("transform matrix(10, 0, 0, 10, 0, 0)", Dump(document), StringComparison.Ordinal);
        Assert.DoesNotContain("transform matrix(100, 0, 0, 100", Dump(document), StringComparison.Ordinal);
    }

    [Fact]
    public void Stroke_DashArrayWithMathFunctionsAndPathLengthProperty()
    {
        var document = Parse("""
            <svg width=200 height=200 style='display: block'>
              <line id=a x2=100 stroke='rgb(0, 0, 0)' stroke-dasharray='calc(25% + 25px) 10' />
              <line id=b x2=100 stroke='rgb(0, 0, 0)' stroke-dasharray=1 pathLength=10 style='path-length: 4px' />
            </svg>
            """);
        var a = SvgStrokeStyle.FromElement(document.GetElementById("a")!);
        Assert.Equal([75, 10], a.DashArray!);

        // The pathLength attribute is the presentation attribute of the path-length property
        var b = SvgStrokeStyle.FromElement(document.GetElementById("b")!);
        Assert.Equal(4, b.PathLength);
        document.GetElementById("b")!.RemoveAttribute("style");
        Assert.Equal(10, SvgStrokeStyle.FromElement(document.GetElementById("b")!).PathLength);
        Assert.Equal("10px", document.DefaultView!.GetComputedStyle(document.GetElementById("b")!).GetPropertyValue("path-length"));
    }

    [Fact]
    public void Text_LengthAdjustSpacingAndGlyphsScalesTheGlyphs()
    {
        var document = Parse("<svg width=200 height=100 style='display: block'><text x=10 y=50 font-family=Ahem font-size=20 textLength=80 lengthAdjust=spacingAndGlyphs>ab</text></svg>");

        // The advance of the 2 characters (40) is stretched to 80: the glyphs are drawn in a frame scaled by 2 along the progression
        Assert.Contains("transform matrix(2, 0, 0, 1, 0, 0)", Dump(document), StringComparison.Ordinal);
        var glyphs = Items(document).OfType<DrawGlyphsItem>().Single();
        Assert.Equal(new PhysicalOffset(5, 50), glyphs.Run.Positions[0]);
        Assert.Equal(new PhysicalOffset(25, 50), glyphs.Run.Positions[1]);
    }

    [Fact]
    public void Text_UniformOpacityOfTheContentElementsIsTheGroupOfTheText()
    {
        var document = Parse("<svg width=200 height=100 style='display: block'><text x=10 y=50 opacity=0.5><tspan opacity=0.5>ab</tspan></text></svg>");

        // One group of opacity 0.25, not a group of 0.5 in a group of 0.5
        var layers = Items(document).OfType<SaveLayerItem>().ToList();
        Assert.Equal(0.25, Assert.Single(layers).Opacity);
    }

    [Fact]
    public void Outline_IsPaintedAroundTheBoundingBox()
    {
        var document = Parse("<svg width=100 height=100 style='display: block'><rect x=10 y=10 width=20 height=20 style='outline: 2px solid rgb(0, 0, 255)'/></svg>");
        Assert.Contains("draw-ring (8, 8, 24x24) - (10, 10, 20x20) fill #0000ff", Dump(document), StringComparison.Ordinal);
    }

    [Fact]
    public void RootSvg_IsClippedToItsViewport()
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/a.svg", _ => new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg' width='100' height='50'><circle r='200'/></svg>") { Headers = [new("Content-Type", "image/svg+xml")] });
        _contexts.EventLoop.RunUntilIdle();
        Assert.Contains("clip-rect (0, 0, 100x50)", Dump(document), StringComparison.Ordinal);
    }

    [Fact]
    public void ForeignObject_IsAnIsolatedGroupForTheBlendModes()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <rect width=100 height=100 fill='rgb(255, 255, 0)'/>
              <foreignObject width=100 height=100><div style='width: 100px; height: 100px; background: lime; mix-blend-mode: difference'></div></foreignObject>
            </svg>
            """);

        // A layer isolates the content of the foreignObject element, then the layer of the blend mode
        var layers = Items(document).OfType<SaveLayerItem>().ToList();
        Assert.Equal(2, layers.Count);
        Assert.Equal(BlendMode.Normal, layers[0].BlendMode);
        Assert.Equal(BlendMode.Difference, layers[1].BlendMode);
    }

    [Fact]
    public void Mask_InADisplayNoneSubtreeIsNotApplied()
    {
        var document = Parse("""
            <div id=d style='width: 100px; height: 100px; background: rgb(0, 128, 0); mask: url(#m)'></div>
            <svg style='display: none'><mask id=m><rect width=10 height=10 fill='white'/></mask></svg>
            """);
        Assert.Empty(Items(document).OfType<SaveLayerItem>());
    }

    [Theory]
    [InlineData("systemLanguage='x-none'")]
    [InlineData("requiredExtensions=''")]
    public void ConditionalProcessing_OutermostSvgElementThatIsNotRenderedIsNotPainted(string attribute)
    {
        var expected = Dump(Parse("<p>a</p>"));
        Assert.Equal(expected, Dump(Parse($"<svg width=100 height=100 style='display: block; background: red' {attribute}><rect width=10 height=10 /><foreignObject width=50 height=50><p>b</p></foreignObject></svg><p>a</p>")));
    }

    [Fact]
    public void ConditionalProcessing_ElementThatIsNotRenderedHasNoBoundingBox()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <rect id=a width=10 height=10 systemLanguage='x-none'/>
              <switch><rect id=b width=10 height=10 /><rect id=c width=10 height=10 /></switch>
            </svg>
            """);
        Assert.Equal(0, document.GetElementById("a")!.GetBoundingClientRect().Width);
        Assert.Equal(10, document.GetElementById("b")!.GetBoundingClientRect().Width);
        Assert.Equal(0, document.GetElementById("c")!.GetBoundingClientRect().Width);
    }

    [Fact]
    public void PresentationAttributes_NegativeRadiusAndNestedSvgSize()
    {
        var document = Parse("""
            <svg width=100 height=100 style='display: block'>
              <circle id=c r='-10'/><svg id=nested width=20 height=30 /><animate id=a fill=freeze />
              <text id=t dominant-baseline=text-before-edge>a</text>
            </svg>
            """);
        string Computed(string id, string property) => document.DefaultView!.GetComputedStyle(document.GetElementById(id)!).GetPropertyValue(property);

        // A negative radius is invalid; the width and height attributes of a nested svg element and the fill attribute of the
        // animation elements are not presentation attributes; text-before-edge is a legacy alias of text-top
        Assert.Equal("0px", Computed("c", "r"));
        Assert.Equal(0, ((SvgCircleElement)document.GetElementById("c")!).R.BaseVal.Value);
        Assert.Equal("auto", Computed("nested", "width"));
        Assert.Equal("rgb(0, 0, 0)", Computed("a", "fill"));
        Assert.Equal("text-top", Computed("t", "dominant-baseline"));
    }

    [Fact]
    public void SvgImage_NotWellFormedIsNotPainted()
    {
        var host = HtmlDocumentParser.ParseDocument("<p>x</p>");
        var image = new PaintImage("data:image/svg+xml,", 0, 0, System.Text.Encoding.UTF8.GetBytes("<svg"), "image/svg+xml");
        Assert.Null(SvgImage.Get(image, host));
        Assert.True(image.SvgImageFailed);
    }

    [Theory]
    [InlineData("width='10' height='20'", "transform matrix(4, 0, 0, 1, 0, 0)")]
    [InlineData("width='10'", "transform matrix(4, 0, 0, 1, 0, 0)")]
    [InlineData("width='50%' height='10'", "transform matrix(2, 0, 0, 2, 0, 0)")]
    [InlineData("width='-5' height='10'", "transform matrix(1, 0, 0, 2, 0, 0)")]
    public void SvgImage_WithoutViewBox_SynthesizesTheViewBoxPerAxis(string attributes, string expected)
    {
        var host = HtmlDocumentParser.ParseDocument("<p>x</p>");
        var bytes = System.Text.Encoding.UTF8.GetBytes($"<svg xmlns='http://www.w3.org/2000/svg' {attributes}><rect width='5' height='5' fill='blue'/></svg>");
        var image = new PaintImage("data:image/svg+xml,", 40, 20, bytes, "image/svg+xml");
        Assert.Contains(expected, SvgImage.Get(image, host)!.GetDisplayList(new PhysicalSize(40, 20))!.Dump(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("width='100%' height='100%'")]
    [InlineData("width='0%' height='10'")]
    public void SvgImage_WithoutViewBox_IsNotScaledWithoutSizeOrWhenItIsEmpty(string attributes)
    {
        var host = HtmlDocumentParser.ParseDocument("<p>x</p>");
        var bytes = System.Text.Encoding.UTF8.GetBytes($"<svg xmlns='http://www.w3.org/2000/svg' {attributes}><rect width='5' height='5' fill='blue'/></svg>");
        var image = new PaintImage("data:image/svg+xml,", 40, 20, bytes, "image/svg+xml");
        Assert.DoesNotContain("transform matrix", SvgImage.Get(image, host)!.GetDisplayList(new PhysicalSize(40, 20))?.Dump() ?? "", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("contain: paint")]
    [InlineData("position: sticky")]
    [InlineData("position: relative; z-index: 0")]
    public void StackingContext_IsAnIsolatedGroupForTheBlendModesOfItsShapes(string style)
    {
        var document = Parse($"<div style='width: 100px; height: 100px; background: rgb(0, 128, 0)'><svg width=100 height=100 style='display: block; {style}'><rect width=100 height=100 style='mix-blend-mode: difference' /></svg></div>");
        var layers = Items(document).OfType<SaveLayerItem>().ToList();
        Assert.Equal([BlendMode.Normal, BlendMode.Difference], layers.Select(layer => layer.BlendMode));
    }

    // The path data was parsed for each instance: 1,500 instances of a path of 1,500 points allocated 2.5 GB
    [Theory]
    [InlineData("<path id=p d='M0 0L{0}'/>")]
    [InlineData("<polyline id=p points='{0}'/>")]
    [InlineData("<polygon id=p points='{0}'/>")]
    public void Use_ManyInstances_ShareTheGeometry(string shape)
    {
        const int Count = 1000;
        var points = string.Join(' ', Enumerable.Range(0, Count).Select(i => string.Create(CultureInfo.InvariantCulture, $"{i * 7 % 200} {i * 13 % 200}")));
        var document = Parse($"<svg width=200 height=200><defs>{string.Format(CultureInfo.InvariantCulture, shape, points)}</defs>{string.Concat(Enumerable.Repeat("<use href=#p />", Count))}</svg>");
        document.GetLayoutEngine().EnsureLayout();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var paths = Items(document).OfType<DrawPathItem>().Select(item => item.Path).ToArray();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.Equal(Count, paths.Length);
        Assert.All(paths, path => Assert.Same(paths[0], path));
        Assert.True(allocated < 150_000_000, $"{allocated} bytes allocated");

        // The geometry follows the attribute
        var element = document.GetElementById("p")!;
        element.SetAttribute(element.LocalName == "path" ? "d" : "points", element.LocalName == "path" ? "M1 2L3 4" : "1 2 3 4");
        paths = Items(document).OfType<DrawPathItem>().Select(item => item.Path).ToArray();
        Assert.Equal(Count, paths.Length);
        Assert.All(paths, path => Assert.StartsWith("M1 2L3 4", path.ToString(), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<linearGradient id=g>STOPS</linearGradient>", "<rect width=10 height=10 fill='url(#g)' />", 3)]
    [InlineData("<linearGradient id=g>STOPS</linearGradient>", "<rect width=10 height=10 stroke='url(#g)' fill=none />", 3)]
    [InlineData("<radialGradient id=g>STOPS</radialGradient>", "<rect width=10 height=10 fill='url(#g)' />", 3)]
    [InlineData("<linearGradient id=g color-interpolation=linearRGB>STOPS</linearGradient>", "<rect width=10 height=10 fill='url(#g)' />", 33)]
    [InlineData("<linearGradient id=h>STOPS</linearGradient><linearGradient id=g href='#h' x1='.2' />", "<rect width=10 height=10 fill='url(#g)' />", 3)]
    [InlineData("<linearGradient id=g>STOPS</linearGradient>", "<text fill='url(#g)'><tspan x=1 y=10>x</tspan><tspan x=2 y=20>x</tspan></text>", 3)]
    public void Gradient_StopsAreSharedByTheElementsPaintedWithIt(string gradient, string element, int expectedStopCount)
    {
        gradient = gradient.Replace("STOPS", "<stop stop-color=red /><stop offset='50%' stop-color='rgb(0, 128, 0)' stop-opacity='.5' /><stop id=s offset=1 stop-color=blue />", StringComparison.Ordinal);
        var document = Parse($"<svg width=200 height=200>{gradient}{string.Concat(Enumerable.Repeat(element, 20))}</svg>");
        var stops = GetStops(document);
        Assert.Equal(expectedStopCount, stops.Length);
        Assert.Equal(DisplayColor.FromRgb(0, 0, 255), stops[^1].Color);
        Assert.Equal(new GradientStop(0.5, DisplayColor.FromRgb(0, 128, 0).MultiplyAlpha(0.5)), stops[expectedStopCount / 2]);

        // The next painting follows the changes of the stops
        document.GetElementById("s")!.SetAttribute("stop-color", "lime");
        Assert.Equal(DisplayColor.FromRgb(0, 255, 0), GetStops(document)[^1].Color);
        document.GetElementById("s")!.Remove();
        Assert.Equal(0.5, GetStops(document)[^1].Offset);

        static GradientStop[] GetStops(Document document)
        {
            var stops = Items(document).Select(item => item switch
            {
                DrawPathItem path => path.Paint.Shader,
                DrawGlyphsItem glyphs => glyphs.Paint.Shader,
                _ => null,
            }).OfType<GradientShader>().Select(shader => shader.Stops).ToArray();
            Assert.InRange(stops.Length, 20, 40);
            Assert.All(stops, item => Assert.Same(stops[0], item));
            return stops[0];
        }
    }

    [Fact]
    public void Use_ManyInstances_ShareTheGlyphsAndTheDecorationsOfTheText()
    {
        const string Text = "<text id=t x=5 y=20 text-decoration=underline>abc<tspan rotate='10 20' fill=red>def</tspan></text>";
        var document = Parse($"<svg width=200 height=200><defs>{Text}</defs>{string.Concat(Enumerable.Range(0, 30).Select(i => string.Create(CultureInfo.InvariantCulture, $"<use href='#t' x={i} fill='rgb({i}, 0, 0)' />")))}</svg>");
        var glyphs = Items(document).OfType<DrawGlyphsItem>().ToArray();
        var runCount = glyphs.Length / 30;
        Assert.InRange(runCount, 2, 6);
        Assert.Equal(runCount * 30, glyphs.Length);
        Assert.Equal(runCount, glyphs.Select(item => item.Run).Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Single(Items(document).OfType<DrawPathItem>().Select(item => item.Path).Distinct(ReferenceEqualityComparer.Instance));

        // Each instance has its own style
        for (var i = 0; i < 30; i++)
        {
            Assert.Equal(DisplayColor.FromRgb((byte)i, 0, 0), glyphs[i * runCount].Paint.Color);
            Assert.Equal(DisplayColor.FromRgb(255, 0, 0), glyphs[(i * runCount) + 1].Paint.Color);
        }

        // An instance is painted as a text that is not shared
        var expected = Items(Parse($"<svg width=200 height=200>{Text}</svg>")).OfType<DrawGlyphsItem>().Select(item => (item.Run.Text, string.Join(' ', item.Run.Positions)));
        Assert.Equal(expected, glyphs.Take(runCount).Select(item => (item.Run.Text, string.Join(' ', item.Run.Positions))));

        document.GetElementById("t")!.FirstChild!.NodeValue = "xyz";
        Assert.StartsWith("xyz", Items(document).OfType<DrawGlyphsItem>().First().Run.Text, StringComparison.Ordinal);
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<use href='#t' />", "x", 200_000, 60, 50)] // 10,000,000 characters
    [InlineData("<use href='#t' />", "<tspan>x</tspan>", 1000, 150, 100)] // 100,000 elements
    [InlineData("<rect width=9 height=9 clip-path='url(#c)' transform='translate(INDEX)' />", "x", 200_000, 60, 50)]
    public void Text_PaintedByReferenceIsLimited(string reference, string content, int count, int referenceCount, int expectedCount)
    {
        var text = $"<text id=t>{string.Concat(Enumerable.Repeat(content, count))}</text>";
        var references = string.Concat(Enumerable.Range(0, referenceCount).Select(i => reference.Replace("INDEX", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)));
        var document = Parse($"<svg width=100 height=100><defs>{text}<clipPath id=c>{text.Replace("id=t", "", StringComparison.Ordinal)}</clipPath></defs>{references}</svg>");
        var painted = Items(document).OfType<DrawGlyphsItem>().Sum(item => (long)item.Run.Glyphs.Length) / count;
        Assert.InRange(painted, expectedCount - 1, expectedCount);
    }

    [Fact]
    public void SharedGeometry_FollowsTheFillRuleAndTheProperties()
    {
        var document = Parse("""
            <style>.b { d: path("M5 5H9V9Z") }</style>
            <svg width=200 height=200>
              <defs><path id=p d='M0 0H10V10Z'/><clipPath id=c clip-rule=evenodd><use href=#p clip-rule=evenodd /></clipPath></defs>
              <use href=#p fill-rule=evenodd /><use href=#p /><rect width=20 height=20 clip-path='url(#c)' />
            </svg>
            """);
        var paths = Items(document).OfType<DrawPathItem>().Select(item => item.Path).ToArray();
        Assert.Equal([FillRule.EvenOdd, FillRule.NonZero], paths.Take(2).Select(path => path.FillRule));
        Assert.Contains(paths.Skip(2), path => path.FillRule == FillRule.EvenOdd);

        document.GetElementById("p")!.ClassName = "b";
        Assert.StartsWith("M5 5L9 5", Items(document).OfType<DrawPathItem>().First().Path.ToString(), StringComparison.Ordinal);
        document.GetElementById("p")!.ClassName = "";
        Assert.StartsWith("M0 0L10 0", Items(document).OfType<DrawPathItem>().First().Path.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<path id=p d='M0 50H100' transform='scale(2)'/>", "<text><textPath href=#p>x</textPath></text>")]
    [InlineData("<path id=p d='M0 50H100'/>", "<text><textPath href=#p>x</textPath></text>")]
    public void TextPath_FollowsTheChangesOfThePath(string path, string text)
    {
        var document = Parse($"<svg width=200 height=200><defs>{path}</defs>{text}{text}</svg>");
        var before = Dump(document);
        document.GetElementById("p")!.SetAttribute("d", "M0 80H100");
        var after = Dump(document);
        Assert.NotEqual(before, after);
        Assert.Equal(Dump(Parse($"<svg width=200 height=200><defs>{path.Replace("50", "80", StringComparison.Ordinal)}</defs>{text}{text}</svg>")), after);
        if (path.Contains("transform", StringComparison.Ordinal))
        {
            document.GetElementById("p")!.SetAttribute("transform", "scale(1)");
            Assert.NotEqual(after, Dump(document));
        }
    }

    [Theory]
    [InlineData("<defs><path id=p d='M0 0H10V10Z'/></defs>{0}", "<use href=#p />")]
    [InlineData("<defs><text id=p y=10>x</text></defs>{0}", "<use href=#p />")]
    [InlineData("{0}", "<rect width=10 height=10 />")]
    [InlineData("<text>{0}</text>", "<tspan x=1 y=10>x</tspan>")]
    [InlineData("<defs><clipPath id=c><text>{0}</text></clipPath></defs><rect width=100 height=100 clip-path='url(#c)'/>", "<tspan x=1 y=10>x</tspan>")]
    [InlineData("<linearGradient id=g>{0}</linearGradient><rect width=100 height=100 fill='url(#g)'/>", "<stop stop-color=red />")]
    [InlineData("<defs><marker id=m><path d='M0 0H1V1Z'/></marker></defs><polyline marker-mid='url(#m)' points='{0}'/>", "1 2 3 4 ")]
    [InlineData("<defs><marker id=m></marker></defs><polyline marker-mid='url(#m)' points='{0}'/>", "1 2 3 4 ")]
    [InlineData("<defs><clipPath id=c>{0}</clipPath></defs><rect width=100 height=100 clip-path='url(#c)'/>", "<rect width=10 height=10 />")]
    [InlineData("<defs><mask id=c>{0}</mask></defs><rect width=100 height=100 mask='url(#c)'/>", "<rect width=10 height=10 />")]
    public void Painting_CanceledByTheHost_Stops(string format, string repeated)
    {
        var document = Parse($"<svg width=200 height=200>{string.Format(CultureInfo.InvariantCulture, format, string.Concat(Enumerable.Repeat(repeated, 200)))}</svg>");
        AssertPaintingIsCanceled(document);
    }

    [Theory]
    [InlineData("<div style='position: relative; width: 5px; height: 5px; background: red'></div>", 200)]
    [InlineData("<div style='width: 100px; height: 100px; background-image: LAYERS'></div>", 1)]
    public void Painting_OfBoxesCanceledByTheHost_Stops(string html, int count)
    {
        html = html.Replace("LAYERS", string.Join(',', Enumerable.Repeat("linear-gradient(red, blue)", 200)), StringComparison.Ordinal);
        AssertPaintingIsCanceled(Parse(string.Concat(Enumerable.Repeat(html, count))));
    }

    // The styles are computed and the document is laid out before the cancellation: only the painting can stop
    private static void AssertPaintingIsCanceled(Document document)
    {
        var expected = Dump(document);
        document.GetLayoutEngine().InvalidatePaint();
        using (var source = new CancellationTokenSource())
        using (RunningScript.EnterHostOperation(source.Token))
        {
            source.Cancel();
            Assert.Throws<OperationCanceledException>(() => document.GetDisplayList());
        }

        // The next painting is complete
        Assert.Equal(expected, Dump(document));
    }

    [Fact]
    public void SvgImage_PaintingCanceledByTheHost_IsNotCachedAsAnEmptyImage()
    {
        var host = HtmlDocumentParser.ParseDocument("<p>x</p>");
        var bytes = Encoding.UTF8.GetBytes($"<svg xmlns='http://www.w3.org/2000/svg' width='40' height='20'>{string.Concat(Enumerable.Repeat("<rect width='5' height='5' fill='blue'/>", 200))}</svg>");
        var image = new PaintImage("data:image/svg+xml,", 40, 20, bytes, "image/svg+xml");
        var svgImage = SvgImage.Get(image, host)!;
        using (var source = new CancellationTokenSource())
        using (RunningScript.EnterHostOperation(source.Token))
        {
            source.Cancel();
            Assert.Throws<OperationCanceledException>(() => svgImage.GetDisplayList(new PhysicalSize(40, 20)));
        }

        Assert.Equal(200, svgImage.GetDisplayList(new PhysicalSize(40, 20))!.Items.ToArray().OfType<DrawPathItem>().Count());
    }
}
