using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the painting of the viewport, which skips the content outside of it: the input is decoded to nested boxes, texts and tables with
/// what moves the pixels out of the boxes (shadows, outlines, filters, transforms...) or the boxes themselves (positions, scroll containers). For
/// several scroll positions, the viewport has the same pixels as when the whole document is painted, and the display list is not larger.
/// Painting the document again gives the same display list, also with the print media type. The hit testing finds the same boxes with
/// and without the index of the fragments.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int ViewportPaintingWidth = 200;
    private const int ViewportPaintingHeight = 180;
    private const int ViewportPaintingMaxBoxes = 40;

    /// <summary>The content of the 3D planes that intersect is painted again for each of their parts, up to a limit of 200,000 items (see <c>docs/WebPlatform/09-Limitations.md</c>).</summary>
    private const int ViewportPaintingMaxItems = 250_000;

    private static readonly ImagingRenderingBackend ViewportPaintingBackend = new();

    private static readonly string[] ViewportPaintingContents =
    [
        "<div{0}>",
        "<div{0}>Text",
        "<span{0}>inline",
        "<div{0}><u>underlined</u> <b>bold</b><br>second line",
        "<table{0}><tr style='background: #cfc'><td>a<td rowspan=2>b<tr style='background: #ffc'><td>c</table><div>",
        "<table{0} class=c><tr style='background: #ccf'><td>a<td rowspan=2>b<tr style='position: relative; left: 5px; background: #ffc'><td>c<tr><td colspan=2>d</table><div>",
        "<table{0} class=c><thead><tr><th style='position: sticky; top: 0'>h<th>i<tbody style='box-shadow: 0 60px red'><tr><td>a<td>b<tr><td>c<td>d</table><div>",
        "<div{0}><svg width=40 height=30 style='overflow: visible'><circle cx=20 cy=15 r=30 fill=teal /></svg><input value=text><input type=checkbox checked><hr>",
    ];

    private static readonly string[] ViewportPaintingPositions =
    [
        "", "", "", "position: relative; top: -90px; ", "position: relative; left: 70px; z-index: 1; ", "position: absolute; ", "position: absolute; left: 150px; top: 250px; ",
        "position: absolute; right: -40px; bottom: -120px; z-index: -1; ", "position: fixed; ", "position: fixed; left: 30px; top: 150px; ", "position: fixed; bottom: -30px; right: 0; ",
        "position: sticky; top: 10px; ", "position: sticky; bottom: 5px; left: 3px; ", "float: left; ", "float: right; margin-top: -70px; ", "display: inline-block; ",
    ];

    private static readonly string[] ViewportPaintingEffects =
    [
        "", "", "", "opacity: 0.5; ", "transform: translate(60px, -150px); ", "transform: rotate(40deg) scale(1.6); ", "transform: perspective(200px) rotateX(50deg); ",
        "transform-style: preserve-3d; transform: rotateY(30deg); ", "filter: drop-shadow(0 -160px 2px red); ", "filter: blur(12px); ", "backdrop-filter: invert(1) blur(3px); ",
        "mix-blend-mode: difference; ", "clip-path: circle(60%); ", "mask-image: linear-gradient(black, transparent); ", "will-change: transform; ", "isolation: isolate; ",
    ];

    private static readonly string[] ViewportPaintingOverflows =
    [
        "", "", "", "overflow: hidden; ", "overflow: clip; ", "overflow: auto; ", "overflow: scroll; text-overflow: ellipsis; white-space: nowrap; ", "overflow-x: clip; overflow-clip-margin: 20px; ",
    ];

    /// <summary>The filters that move the pixels of a box into the clip of an ancestor, and the clips of an ancestor.</summary>
    private static readonly string[] ViewportPaintingClippedFilters =
    [
        "contain: paint; ", "overflow: clip; transform: rotate(10deg); ", "overflow-y: clip; ", "clip-path: inset(0); ",
        "position: relative; left: -60px; filter: blur(20px); ", "position: relative; top: -70px; filter: drop-shadow(0 70px red); ",
        "margin-left: -80px; filter: drop-shadow(90px 0 2px red); ", "position: relative; left: 240px; filter: blur(15px); ",
    ];

    private static readonly string[] ViewportPaintingDecorations =
    [
        "", "", "", "border: 4px solid blue; ", "box-shadow: 0 170px 10px 5px blue; ", "box-shadow: inset 0 0 9px red; ", "outline: 5px dashed orange; outline-offset: 60px; ", "outline: auto; ",
        "text-shadow: 90px 110px 6px green; ", "font: 70px/8px serif; ", "letter-spacing: -30px; ", "text-decoration: underline wavy 6px red; text-underline-offset: 80px; ", "-webkit-text-stroke: 9px navy; ",
        "border: 30px solid; border-image: linear-gradient(red, blue) 30 / 30px / 50px; ", "display: grid; gap: 30px; grid-template: 20px 20px / 30px 30px; row-rule: 4px solid red; column-rule: 6px solid blue; ",
        "writing-mode: vertical-rl; direction: rtl; ",
    ];

    [FuzzTarget("webplatform-viewport-painting", MaxLength = 200)]
    [FuzzSeedSource(nameof(GetViewportPaintingSeeds))]
    internal static void ViewportPainting(ReadOnlySpan<byte> data)
    {
        // The scroll positions are 4 bytes (the document is printed when the second one is 128 or more). Each box is 4 bytes:
        // its content and its position (a first byte of 0 ends a box), its effect and its overflow (or its clip or filter when the
        // second byte is 128 or more), its decoration and its margin, its size
        if (data.Length < 4)
            return;

        var scrolls = data[..4].ToArray();
        var markup = new StringBuilder("<!DOCTYPE html><style>body { margin: 0; font: 12px/1.2 sans-serif } table { border-spacing: 2px } .c { border-collapse: collapse } .c td, .c th { border: 5px solid purple } .c tr + tr td { border-color: olive }</style>");
        var open = new Stack<string>();
        var boxCount = 0;
        for (var i = 4; i < data.Length && boxCount < ViewportPaintingMaxBoxes; i++)
        {
            var kind = data[i];
            if (kind == 0)
            {
                if (open.TryPop(out var end))
                {
                    markup.Append(end);
                }

                continue;
            }

            var effect = i + 1 < data.Length ? data[i + 1] : 0;
            var decoration = i + 2 < data.Length ? data[i + 2] : 0;
            var size = i + 3 < data.Length ? data[i + 3] : 0;
            i += 3;
            var content = ViewportPaintingContents[kind % 8];
            var style = string.Create(CultureInfo.InvariantCulture, $" style='background: rgb({size * 7 % 256} {kind} {effect} / 70%); margin: {decoration / 16 * 6}px {decoration / 16}px; width: {20 + (size % 16 * 10)}px; height: {8 + (size / 16 * 12)}px; ")
                + ViewportPaintingPositions[kind / 8 % 16] + ViewportPaintingEffects[effect % 16] + (effect >= 128 ? ViewportPaintingClippedFilters : ViewportPaintingOverflows)[effect / 16 % 8] + ViewportPaintingDecorations[decoration % 16] + "'";
            markup.Append(content.Replace("{0}", style, StringComparison.Ordinal));
            open.Push(content.StartsWith("<span", StringComparison.Ordinal) ? "</span>" : "</div>");
            boxCount++;
        }

        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            TimeProvider = FrozenTimeProvider.Instance,
            Viewport = new ViewportOptions { Width = ViewportPaintingWidth, Height = ViewportPaintingHeight, MediaType = scrolls[1] >= 128 ? "print" : "screen" },
            RenderingBackend = ViewportPaintingBackend,
        });
        var document = context.Navigate("https://example.com/", _ => markup.ToString());
        if (document.DocumentElement is not { } root)
            return;

        var engine = document.GetLayoutEngine();
        var scrollers = new List<Element>();
        foreach (var node in document.QuerySelectorAll("[style*='overflow: auto'], [style*='overflow: scroll']"))
        {
            scrollers.Add((Element)node);
        }

        Compare();
        root.ScrollTop = scrolls[0] * 3;
        root.ScrollLeft = scrolls[1];
        Compare();
        foreach (var scroller in scrollers)
        {
            scroller.ScrollTop = scrolls[2];
            scroller.ScrollLeft = scrolls[3];
        }

        Compare();
        root.ScrollTop += ViewportPaintingHeight / 2;
        Compare();

        void Compare()
        {
            if (engine.EnsureLayout() is not { } fragment)
                return;

            // The painting adds a margin of 64px to the window: the window is smaller so that only 2px remain around the viewport
            const int Inset = 62;
            var window = new PhysicalRect(Inset, Inset, ViewportPaintingWidth - (2 * Inset), ViewportPaintingHeight - (2 * Inset));
            var expected = Paint(null);
            var again = Paint(null);
            FuzzAssert.True(expected.Items.Length == again.Items.Length && (expected.Items.Length > 10_000 || expected.Dump() == again.Dump()), $"the document is painted with {expected.Items.Length} items, then with {again.Items.Length} other items: {markup}");
            var actual = Paint(window);
            FuzzAssert.True(expected.Items.Length <= ViewportPaintingMaxItems, $"{boxCount} boxes are painted with {expected.Items.Length} items: {markup}");
            FuzzAssert.True(actual.Items.Length <= expected.Items.Length, $"the viewport is painted with {actual.Items.Length} items, and the document with {expected.Items.Length}: {markup}");
            var expectedPixels = Rasterize(expected);
            var index = expectedPixels.AsSpan().CommonPrefixLength(Rasterize(actual));
            CompareHitTesting();
            FuzzAssert.True(index == expectedPixels.Length, $"the pixel ({index % ViewportPaintingWidth}, {index / ViewportPaintingWidth}) of the viewport scrolled to {engine.ViewportScrollState.Offset} is not the one of the document: {markup}");

            DisplayList Paint(PhysicalRect? part) => Painter.Paint(engine, document, fragment, engine.ViewportScrollState.Offset, DisplayColor.White, hidesAnimatedCaret: false, out _, out _, part);
        }

        void CompareHitTesting()
        {
            // (the index is created by the second hit testing, and used after the document is scrolled)
            var expected = new List<HitTestResult>();
            var actual = new List<HitTestResult>();
            for (var y = 0.5; y < ViewportPaintingHeight; y += 22)
            {
                for (var x = 0.5; x < ViewportPaintingWidth; x += 21)
                {
                    foreach (var all in (ReadOnlySpan<bool>)[true, false])
                    {
                        expected.Clear();
                        actual.Clear();
                        HitTesting.HitTest(engine, new PhysicalOffset(x, y), expected, all, minIndexedItemCount: int.MaxValue);
                        HitTesting.HitTest(engine, new PhysicalOffset(x, y), actual, all, minIndexedItemCount: 0);
                        FuzzAssert.True(expected.SequenceEqual(actual), $"the {actual.Count} boxes hit at ({x}, {y}) with the index are not the {expected.Count} ones hit without it, scrolled to {engine.ViewportScrollState.Offset}: {markup}");
                    }
                }
            }
        }

        static Rgba64[] Rasterize(DisplayList displayList)
        {
            using var image = new Image<Rgba64>(ViewportPaintingWidth, ViewportPaintingHeight);
            DisplayListRasterizer.Rasterize(ViewportPaintingBackend, image.Frames[0], displayList, RenderingColorSpace.Srgb);
            var pixels = new Rgba64[ViewportPaintingWidth * ViewportPaintingHeight];
            image.Frames[0].CopyPixelDataTo(pixels);
            return pixels;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetViewportPaintingSeeds()
    {
        // A tall box moves the next ones below the viewport
        byte[] spacer = [1, 0, 0, 255, 0, 1, 0, 0, 255, 0];
        byte[] scrolls = [70, 10, 40, 20];

        // Each position, each effect with each decoration, and each overflow with each content
        for (var i = 0; i < 16; i++)
        {
            yield return ($"position-{i}", [.. scrolls, .. spacer, (byte)(1 + (i * 8)), 0, 3, 0x22, (byte)(2 + (i * 8)), (byte)i, 4, 0x33, 0, .. spacer]);
            yield return ($"effect-{i}", [.. scrolls, .. spacer, 1, (byte)i, (byte)i, 0x33, 3, (byte)(15 - i), 0x24, 0x11, 0, 0, .. spacer]);
            yield return ($"decoration-{i}", [.. scrolls, .. spacer, 3, 0, (byte)(i + 0x30), 0x35, 0, 1, (byte)(0x30 + i), (byte)(15 - i), 0x26, .. spacer]);
        }

        for (var i = 0; i < 16; i++)
        {
            // A box with each position in two nested stacking contexts that are scrolled out of the viewport, in or around a scroll container
            yield return ($"escaped-{i}", [100, 0, 0, 0, 1, 0x33, 0, 0x33, 1, 0x03, 0, 0x33, (byte)(1 + (i * 8)), 0, 0, 0x33, 0, 0, 0, .. spacer, .. spacer]);
            yield return ($"escaped-inner-{i}", [100, 0, 0, 0, 1, 0x03, 0, 0x33, 1, 0x33, 0, 0x33, 1, 0x03, 0, 0x33, (byte)(1 + (i * 8)), 0, 0, 0x33, 0, 0, 0, 0, .. spacer, .. spacer]);

            // A clip, and a box in it with each filter; a block and floats in an inline box of a printed document, with each effect
            yield return ($"clipped-filter-{i}", [0, 0, 0, 0, 1, (byte)(i < 8 ? 0x80 | (i % 4 * 16) : 0x40), 0x33, 0x5A, 1, (byte)(0xC0 | (i % 4 * 16)), 0, 0x43, 0, 0, .. spacer]);
            yield return ($"print-inline-{i}", [0, 128, 0, 0, (byte)(2 + (i * 8)), (byte)i, 0, 0x33, 1, 0, 0, 0x33, 0, 105, 0, 0, 0x22, 0, 2, 0, 0, 0, 1, (byte)(i * 16), 0, 0x22, 0, 0, 0, .. spacer]);
        }

        for (var i = 0; i < 8; i++)
        {
            yield return ($"content-{i}", [.. scrolls, .. spacer, (byte)(i + 128), 0, 0, 0x34, 0, (byte)(i + 128), 5, 0, 0x34, 0, (byte)(i + 128), 0, 4, 0x34, .. spacer]);
            yield return ($"overflow-{i}", [.. scrolls, .. spacer, 8, (byte)(i * 16), 0, 0x55, 41, 0, 0, 0x33, 0, 73, 0, 4, 0x33, 0, 89, 0, 0, 0x33, 0, 6, 0, 0, 0xFF, 0, 7, 0, 0, 0x33, 0, 0, .. spacer]);
        }
    }
}
