using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    private static readonly ImagingRenderingBackend RasterCullingBackend = new();
    private static readonly ImagingRenderingBackend RasterThreadsBackend = new(new ImagingRenderingBackendOptions { MaxDegreeOfParallelism = 3 });

    private static string[] RasterCullingTokens =>
    [
        "<div>", "<p>", "<span>", "<svg>", "<canvas>", " style='", "'", ";", ":", "<style>", "</style>", "{", "}", "position: absolute", "left:", "top:",
        "width:", "height:", "font-size:", "font: bold oblique 20deg 40px Ahem", "line-height:", "overflow: hidden", "border-radius:", "border: 8px dashed red",
        "outline: 6px solid", "box-shadow: 0 50px 10px 5px blue", "text-shadow: 0 40px 6px green", "-webkit-text-stroke: 3px", "filter: blur(4px)",
        "filter: drop-shadow(0 -100px 2px red)", "backdrop-filter: invert(1)", "mix-blend-mode: multiply", "opacity: 0.5", "clip-path: circle(40%)",
        "transform: rotate(30deg)", "transform: scale(3)", "transform: perspective(100px) rotateX(60deg)", "transform-origin: top", "writing-mode: vertical-rl",
        "text-combine-upright: all", "font-family: serif", "corner-shape: superellipse(-1.5)", "corner-shape: squircle scoop notch bevel", "superellipse(-100)", "superellipse(0.5)", "clip-path: polygon(round 12px, 0 0, 100% 0, 50% 100%)", "path('M 0 0 A 30 20 15 1 1 40 40 Z')", "<pattern id=p width=10 height=10 patternUnits=userSpaceOnUse>", "fill='url(#p)'", "-1000px", "1000px", "200px", "50%", "Ég",
    ];

    /// <summary>
    /// Takes a screenshot of the viewport of a document scrolled to a position, with the drawings outside of the bitmap culled and
    /// without culling, drawn in bands of rows, and with several threads for the effects: the pixels are the same. The first byte of the input selects the device pixel
    /// ratio and the height of the bands, the next two the scroll position; the rest is the document.
    /// </summary>
    [FuzzTarget("webplatform-raster-culling")]
    [FuzzSeedSource(nameof(GetRasterCullingSeeds))]
    [FuzzDictionary(nameof(RasterCullingTokens))]
    public static void RasterCulling(byte options, byte scrollTopByte, byte scrollLeftByte, string html)
    {
        var devicePixelRatio = (options & 1) != 0 ? 1.5 : 1;
        var scrollTop = scrollTopByte * 8;
        var scrollLeft = scrollLeftByte * 4;
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            TimeProvider = FrozenTimeProvider.Instance,
            Viewport = new ViewportOptions { Width = 160, Height = 120, DevicePixelRatio = devicePixelRatio },
            RenderingBackend = RasterCullingBackend,
        });
        var document = context.Navigate("https://example.com/", _ => html);
        if (document.DocumentElement is not { } root)
            return;

        var width = (int)Math.Round(160 * devicePixelRatio, MidpointRounding.AwayFromZero);
        var height = (int)Math.Round(120 * devicePixelRatio, MidpointRounding.AwayFromZero);

        // The position of the input, and one half a viewport further (the drawings at the edges of the first one are inside)
        foreach (var (left, top) in new[] { (scrollLeft, scrollTop), (scrollLeft + 80, scrollTop + 60) })
        {
            root.ScrollLeft = left;
            root.ScrollTop = top;
            if (document.PaintScreenshot(transparentCanvas: false, fullPage: false, wholeDocument: true) is not { } displayList)
                return;

            displayList = displayList.WithTransform(DisplayMatrix.Scale(devicePixelRatio, devicePixelRatio));
            using var expected = new Image<Rgba64>(width, height);
            using var actual = new Image<Rgba64>(width, height);
            FuzzAssert.Equal(0, DisplayListRasterizer.Rasterize(RasterCullingBackend, expected.Frames[0], displayList, RenderingColorSpace.Srgb, cull: false), "nothing is culled without culling");
            DisplayListRasterizer.Rasterize(RasterCullingBackend, actual.Frames[0], displayList, RenderingColorSpace.Srgb);

            var expectedPixels = new Rgba64[width * height];
            var actualPixels = new Rgba64[width * height];
            expected.Frames[0].CopyPixelDataTo(expectedPixels);
            actual.Frames[0].CopyPixelDataTo(actualPixels);
            var index = expectedPixels.AsSpan().CommonPrefixLength(actualPixels);
            FuzzAssert.True(index == expectedPixels.Length, $"the culling changes the pixel ({index % width}, {index / width}) of the viewport scrolled to ({left}, {top})");

            // The bitmap is small: the effects use the threads whatever their size. One band gives the bitmap the threads of the backend
            var threadPixels = new Rgba64[width * height];
            EffectWorkers.TestIgnoreMinimumSize = true;
            try
            {
                DisplayListRasterizer.RasterizeInBands<Rgba64>(RasterThreadsBackend, source: null, width, height, displayList, RenderingColorSpace.Srgb, (frame, _, _, _) => frame.CopyPixelDataTo(threadPixels));
            }
            finally
            {
                EffectWorkers.TestIgnoreMinimumSize = false;
            }

            index = expectedPixels.AsSpan().CommonPrefixLength(threadPixels);
            FuzzAssert.True(index == expectedPixels.Length, $"the threads change the pixel ({index % width}, {index / width}) of the viewport scrolled to ({left}, {top})");

            var bandPixels = new Rgba64[width * height];
            var nextRow = 0;
            DisplayListRasterizer.RasterizeInBands<Rgba64>(RasterCullingBackend, source: null, width, height, displayList, RenderingColorSpace.Srgb, (frame, frameRow, row, count) =>
            {
                FuzzAssert.Equal(nextRow, row, "the bands are in order");
                nextRow += count;
                frame.ProcessPixelRows((bandPixels, frameRow, row, count), static (accessor, state) =>
                {
                    for (var y = 0; y < state.count; y++)
                    {
                        accessor.GetRowSpan(state.frameRow + y).CopyTo(state.bandPixels.AsSpan((state.row + y) * accessor.Width));
                    }
                });
            }, maxBandHeight: 16 + (options >> 1));
            FuzzAssert.Equal(height, nextRow, "the bands have all the rows");
            index = expectedPixels.AsSpan().CommonPrefixLength(bandPixels);
            FuzzAssert.True(index == expectedPixels.Length, $"the bands change the pixel ({index % width}, {index / width}) of the viewport scrolled to ({left}, {top})");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRasterCullingSeeds()
    {
        // The drawings of the unit test of the culling (Viewport_DrawingsOutsideOfTheViewportAreCulledWithoutChangingThePixels), in a smaller viewport
        const string Style = """
            <style>
              body { margin: 0; width: 700px; font: 16px/1.2 serif }
              .row { position: relative; height: 120px }
              .row > * { position: absolute; margin: 0 }
            </style>
            """;
        string[] rows =
        [
            "<p style='width: 30px; height: 5px; font: 60px/5px sans-serif'>Ég</p><span style='left: 90px; top: 60px; font: bold oblique 20deg 30px/1 Ahem; -webkit-text-stroke: 3px navy; text-shadow: 0 50px 6px green'>XpX</span>",
            "<div style='left: 10px; top: 30px; width: 50px; height: 20px; background: lime; border-radius: 8px; box-shadow: 0 90px 15px 6px blue'></div><div style='left: 100px; top: 90px; transform: rotate(35deg) scale(1.8)'>Rotated</div>",
            "<div style='left: 20px; top: 110px; width: 30px; height: 30px; background: blue; filter: drop-shadow(0 -130px 3px red) blur(1px)'></div><div style='left: 90px; top: 70px; width: 100px; height: 100px; transform: perspective(80px) rotateX(70deg); transform-origin: top; background: gold'></div>",
            "<div style='left: 10px; top: 10px; overflow: hidden; border-radius: 20px; width: 60px; height: 40px'>Clipped text clipped text clipped text</div><div style='left: 90px; top: 50px; clip-path: circle(40%); width: 80px; height: 80px; background: navy'></div>",
            "<div style='left: 10px; top: 90px; border: 6px dashed purple; border-radius: 12px; outline: 4px solid orange; outline-offset: 6px; width: 40px; height: 20px'></div><div style='left: 100px; top: 80px; mix-blend-mode: multiply; opacity: 0.7; width: 60px; height: 60px; background: red'></div><div style='left: 110px; top: 90px; backdrop-filter: blur(3px) invert(1); width: 40px; height: 40px'></div>",
            "<div style='left: 10px; top: 0; writing-mode: vertical-rl; font-size: 20px'>Vertical <span style='text-combine-upright: all'>2026</span></div><div style='left: 100px; top: 110px; width: 20px; height: 20px; background: green; filter: blur(8px)'></div>",
            "<div style='left: 10px; top: 10px; width: 60px; height: 60px; background: green; border: 5px solid red; border-radius: 25%; corner-shape: superellipse(-0.5) superellipse(1.5) superellipse(-6) superellipse(-100)'></div><div style='left: 90px; top: 20px; width: 60px; height: 60px; border-radius: 40%; corner-shape: squircle scoop notch bevel; background: rgba(0 128 0 / 50%); backdrop-filter: brightness(0); box-shadow: 0 0 0 6px blue'></div>",
            "<div style='left: 10px; top: 10px; width: 60px; height: 60px; background: teal; clip-path: polygon(round 12px, 0 0, 100% 0, 50% 100%)'></div><div style='left: 90px; top: 20px; width: 70px; height: 50px; border-radius: 50%; background: blue; transform: rotate(45deg)'></div><div style='left: 20px; top: 100px; width: 120px; height: 60px; background: olive; clip-path: path(evenodd, \"M 0 0 A 30 20 15 1 1 40 40 Z\")'></div>",
        ];

        var all = new StringBuilder(Style);
        for (var i = 0; i < rows.Length; i++)
        {
            all.Append("<div class=row>").Append(rows[i]).Append("</div>");
            yield return CreateRasterCullingSeed($"row-{i + 1}", flags: (byte)i, scrollTop: 0, scrollLeft: 0, Style + "<div class=row>" + rows[i] + "</div><div style='height: 400px'></div>");
        }

        var document = all.ToString();
        yield return CreateRasterCullingSeed("all-top", flags: 0, scrollTop: 0, scrollLeft: 0, document);
        yield return CreateRasterCullingSeed("all-middle", flags: 1, scrollTop: 37, scrollLeft: 25, document);
        yield return CreateRasterCullingSeed("all-bottom", flags: 0, scrollTop: 80, scrollLeft: 120, document);

        // The glyphs of the long runs are culled one by one, and the shapes share the stops of a gradient and the glyphs of a text
        const string Gradient = "<linearGradient id=g gradientTransform='rotate(30)'><stop stop-color=red /><stop offset='.4' stop-color=blue stop-opacity='.3' /><stop offset=1 stop-color=lime /></linearGradient>";
        var words = string.Concat(Enumerable.Repeat("Égj Wq ", 40));
        yield return CreateRasterCullingSeed("long-run", flags: 0, scrollTop: 0, scrollLeft: 60, $"<div style='width: 3000px; height: 400px; white-space: pre; font: italic 30px/1 serif'>{words}\n<span style='-webkit-text-stroke: 3px red; text-shadow: 3px 40px blue'>{words}</span></div>");
        yield return CreateRasterCullingSeed("long-vertical-run", flags: 1, scrollTop: 50, scrollLeft: 0, $"<div style='width: 100px; height: 3000px; white-space: pre; font: 25px/1 serif; writing-mode: vertical-rl'>{words}</div>");
        yield return CreateRasterCullingSeed("shared-gradient-and-text", flags: 0, scrollTop: 0, scrollLeft: 0, $"<svg width=400 height=400>{Gradient}<text id=t x=-300 y=30 fill='url(#g)' text-decoration=underline>{words}<tspan x=5 y=60 rotate='10 20 30'>{words}</tspan></text><use href='#t' x=20 y=70 stroke='url(#g)' /><rect y=90 width=50 height=50 fill='url(#g)' opacity='.5' /><circle cx=90 cy=110 r=30 fill='url(#g)' stroke='url(#g)' stroke-width=5 /></svg>");

        // The patterns that are nested too deeply are not painted
        var patterns = string.Concat(Enumerable.Range(1, 10).Select(static index => $"<pattern id=p{index} width=10 height=10 patternUnits=userSpaceOnUse><rect width=10 height=5 fill=blue /><rect y=5 width=10 height=5 fill='{(index == 10 ? "lime" : $"url(#p{index + 1})")}' /></pattern>"));
        yield return CreateRasterCullingSeed("nested-patterns", flags: 0, scrollTop: 0, scrollLeft: 0, $"<svg width=60 height=60>{patterns}<rect width=60 height=60 fill='url(#p1)' /></svg>");

        static (string Name, byte[] Data) CreateRasterCullingSeed(string name, byte flags, byte scrollTop, byte scrollLeft, string html) => (name, (byte[])[flags, scrollTop, scrollLeft, .. Encoding.UTF8.GetBytes(html)]);
    }
}
