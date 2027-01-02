using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.Imaging;
using PngEncoder = Meziantou.Framework.Imaging.Formats.PngEncoder;

namespace Meziantou.Framework.WebPlatform.Imaging.Tests;

/// <summary>The screenshots of simple documents (Ahem text, colored boxes) compared to the expected PNG files of <c>Screenshots/</c>.</summary>
public sealed class ScreenshotTests : IDisposable
{
    private readonly TestPages _pages = new();

    public void Dispose() => _pages.Dispose();

    [Fact]
    public void Screenshot_IsTraced()
    {
        var context = _pages.Load("<div style='width: 40px; height: 30px; background: red'></div>");

        // Only the activities of this test: the ones of the trace of its parent activity
        using var parent = new Activity("test");
        parent.Start();
        var activities = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Meziantou.Framework.WebPlatform",
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.TraceId == parent.TraceId ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
            ActivityStopped = activities.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        using var screenshot = context.TakeScreenshot();

        var raster = Assert.Single(activities, activity => activity.OperationName == "webplatform.raster");
        Assert.Equal("screenshot", raster.GetTagItem("webplatform.raster.target"));
        Assert.Equal((long)screenshot.Width * screenshot.Height, raster.GetTagItem("webplatform.raster.pixels"));
        Assert.Contains(activities, activity => activity.OperationName == "webplatform.paint");
        Assert.DoesNotContain(activities, activity => activity.OperationName == "webplatform.image.encode");

        // The screenshots encoded as files are traced
        context.TakeScreenshotAsPng();
        context.TakeScreenshotAsJpeg();
        var encodings = activities.Where(activity => activity.OperationName == "webplatform.image.encode").ToArray();
        Assert.Equal(["image/png", "image/jpeg"], encodings.Select(activity => activity.GetTagItem("webplatform.image.format")));
        Assert.All(encodings, activity => Assert.Equal("screenshot", activity.GetTagItem("webplatform.image.purpose")));
        Assert.All(encodings, activity => Assert.Equal((long)screenshot.Width * screenshot.Height, activity.GetTagItem("webplatform.image.pixels")));
    }

    [Theory]
    [InlineData("<feDiffuseLighting surfaceScale='{0}' lighting-color='#fc8'><fePointLight x='{1}' y='{2}' z='{3}' /></feDiffuseLighting>")]
    [InlineData("<feDiffuseLighting surfaceScale='{0}' lighting-color='#fc8'><feDistantLight azimuth='225' elevation='40' /></feDiffuseLighting>")]
    [InlineData("<feSpecularLighting surfaceScale='{0}' specularExponent='10' lighting-color='#fc8'><feSpotLight x='{1}' y='{2}' z='{3}' pointsAtX='{4}' pointsAtY='{5}' /></feSpecularLighting>")]
    public void SvgLighting_IsScaledWithTheContent(string lighting)
    {
        // The height of the surface is a length of the user space: twice as many pixels make a surface twice as high, as in Chromium
        var small = CreateContent(1);
        var expected = GetPixels($"<svg style='display: block' width='160' height='120'>{CreateContent(2)}</svg>", devicePixelRatio: 1);
        Assert.Equal(expected, GetPixels($"<svg style='display: block' width='80' height='60'>{small}</svg>", devicePixelRatio: 2));
        Assert.Equal(expected, GetPixels($"<svg style='display: block' width='160' height='120' viewBox='0 0 80 60'>{small}</svg>", devicePixelRatio: 1));
        Assert.Equal(expected, GetPixels($"<svg style='display: block; zoom: 2' width='80' height='60'>{small}</svg>", devicePixelRatio: 1));
        Assert.Equal(expected, GetPixels($"<svg style='display: block' width='160' height='120'><g transform='scale(2)'>{small}</g></svg>", devicePixelRatio: 1));

        string CreateContent(int unit)
        {
            var primitive = string.Format(CultureInfo.InvariantCulture, lighting, 5 * unit, 20 * unit, 10 * unit, 25 * unit, 40 * unit, 30 * unit);
            return string.Create(CultureInfo.InvariantCulture, $"<filter id='f' filterUnits='userSpaceOnUse' x='{10 * unit}' y='{5 * unit}' width='{60 * unit}' height='{50 * unit}'><feGaussianBlur in='SourceAlpha' stdDeviation='{2 * unit}' />{primitive}</filter><rect x='{24 * unit}' y='{18 * unit}' width='{32 * unit}' height='{24 * unit}' filter='url(#f)' />");
        }

        Rgba32[] GetPixels(string html, double devicePixelRatio)
        {
            using var screenshot = _pages.Load(html, width: 160 / devicePixelRatio, height: 120 / devicePixelRatio, devicePixelRatio).TakeScreenshot();
            Assert.Equal((160, 120), (screenshot.Width, screenshot.Height));
            return [.. Enumerable.Range(0, 160 * 120).Select(i => screenshot.GetPixel(i % 160, i / 160))];
        }
    }

    [Fact]
    public void SystemFonts_TheColorEmojiFontOfMacOsIsDrawn()
    {
        Assert.SkipUnless(System.IO.File.Exists("/System/Library/Fonts/Apple Color Emoji.ttc"), "The color emoji font of macOS is not installed");

        // A face, a runner who faces right (the mirror image of a glyph) and a family (a glyph that some strikes do not have)
        foreach (var emoji in new[] { "\U0001F600", "\U0001F3C3\u200D\u27A1\uFE0F", "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466" })
        {
            using var context = new BrowsingContext(new BrowsingContextOptions
            {
                Viewport = new ViewportOptions { Width = 100, Height = 100 },
                RenderingBackend = new ImagingRenderingBackend(),
                UseSystemFonts = true,
            });
            context.Navigate("https://example.com/", _ => $"<!DOCTYPE html><meta charset=utf-8><style>body {{ margin: 10px; font-size: 48px }}</style>{emoji}");
            context.EventLoop.RunUntilIdle();
            using var screenshot = context.TakeScreenshot();
            var colored = Enumerable.Range(0, 100 * 100).Select(i => screenshot.GetPixel(i % 100, i / 100)).Count(pixel => Math.Abs(pixel.R - pixel.B) > 30);
            Assert.True(colored > 100, $"{emoji} has {colored} colored pixels");
        }
    }

    [Fact]
    public void NestedClipsContinueOnANewStack()
    {
        const int Depth = 1500;
        var context = _pages.Load(string.Concat(Enumerable.Repeat("<div style='overflow: hidden; width: 40px; height: 30px'>", Depth)) + "<div style='width: 80px; height: 80px; background: blue'></div>" + string.Concat(Enumerable.Repeat("</div>", Depth)));

        // The size of the stack of a thread of the thread pool on macOS
        Image<Rgba32>? screenshot = null;
        Exception? exception = null;
        var thread = new Thread(() => exception = Record.Exception(() => screenshot = context.TakeScreenshot()), maxStackSize: 1536 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(exception);
        Assert.NotNull(screenshot);
        using (screenshot)
        {
            Assert.Equal(Colors.Blue, screenshot.GetPixel(39, 29));
            Assert.Equal(Colors.White, screenshot.GetPixel(41, 10));
            Assert.Equal(Colors.White, screenshot.GetPixel(10, 31));
        }
    }

    [Fact]
    public void Boxes()
    {
        var context = _pages.Load("""
            <style>
              div { position: absolute; width: 40px; height: 30px }
              #a { left: 10px; top: 10px; background: red; border: 5px solid blue }
              #b { left: 40px; top: 30px; background: lime; z-index: 1 }
              #c { left: 100px; top: 10px; background: blue; opacity: 0.5 }
              #d { left: 100px; top: 50px; border-width: 4px 8px; border-style: solid; border-color: red lime blue black; width: 60px }
            </style>
            <div id=a></div><div id=b></div><div id=c></div><div id=d></div>
            """);

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(200, screenshot.Width);
        Assert.Equal(100, screenshot.Height);
        Assert.Equal(Colors.White, screenshot.GetPixel(199, 99));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(12, 12));
        Assert.Equal(Colors.Red, screenshot.GetPixel(20, 20));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(45, 35));
        Assert.Equal(new Rgba32(128, 128, 255), screenshot.GetPixel(110, 20), ColorComparer(2));
        ScreenshotAssert.Matches(screenshot, "boxes");
    }

    [Fact]
    public void AhemText()
    {
        var context = _pages.Load("""
            <style>
              p { margin: 0 0 10px 0 }
            </style>
            <p>Hello <span style="color: blue">world</span></p>
            <p style="color: green; font-size: 20px">AB <span style="background: yellow">C</span></p>
            <p style="text-align: right; color: red">xyz</p>
            """);

        using var screenshot = context.TakeScreenshot();

        // "H" covers the first 10x10 pixels, minus the descent of Ahem (0.2em below the baseline is ink too: the glyph is the em square)
        Assert.Equal(Colors.Black, screenshot.GetPixel(5, 5));
        Assert.Equal(Colors.White, screenshot.GetPixel(55, 5)); // the space
        Assert.Equal(Colors.Blue, screenshot.GetPixel(75, 5));
        Assert.Equal(Colors.Green, screenshot.GetPixel(5, 30));
        Assert.Equal(Colors.Red, screenshot.GetPixel(195, 55));
        ScreenshotAssert.Matches(screenshot, "ahem-text");
    }

    [Fact]
    public void AhemText_NotAntialiased()
    {
        // The ascent of a 16px Ahem glyph is 12.8px and its descent 3.2px: the glyph paints the same pixels as a 16px box (as
        // in the browsers, the glyphs of Ahem are not antialiased), also at a fractional position
        var context = _pages.Load("""
            <div style="font: 16px/1 Ahem; margin-left: 0.4px">X</div>
            <div style="width: 16px; height: 16px; margin-left: 0.4px; background: black"></div>
            """);

        using var screenshot = context.TakeScreenshot();
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 20; x++)
            {
                Assert.Equal(x < 16 ? Colors.Black : Colors.White, screenshot.GetPixel(x, y));
                Assert.Equal(screenshot.GetPixel(x, y + 16), screenshot.GetPixel(x, y));
            }
        }
    }

    [Theory]
    [InlineData("dashed")]
    [InlineData("dotted")]
    public void RoundedDashedBorder_DoesNotPaintOutsideOfTheCurves(string style)
    {
        // The stroke along the middle of a border with unequal radii goes up to 3px past the curves of the border edge (the
        // parallel curve of an ellipse is not an ellipse): nothing is painted more than 1px outside of them
        var context = _pages.Load($"<style>body {{ margin: 0 }}</style><div style='width: 200px; height: 40px; border: 20px {style} rgb(255, 0, 0); border-radius: 100px / 20px'></div>", width: 240, height: 80);

        using var screenshot = context.TakeScreenshot();
        var painted = 0;
        for (var y = 0; y < 80; y++)
        {
            for (var x = 0; x < 240; x++)
            {
                // The distance to the curve of the corner (radii 100 and 20, centered 100px and 20px from the corner of the box)
                var dx = Math.Max(0, Math.Abs(x + 0.5 - 120) - 20);
                var dy = Math.Max(0, Math.Abs(y + 0.5 - 40) - 20);
                var f = ((dx / 100) * (dx / 100)) + ((dy / 20) * (dy / 20));
                var gradient = Math.Sqrt(((2 * dx / 10000) * (2 * dx / 10000)) + ((2 * dy / 400) * (2 * dy / 400)));
                if (f > 1 && (f - 1) / gradient > 1 && screenshot.GetPixel(x, y) != Colors.White)
                {
                    painted++;
                }
            }
        }

        Assert.Equal(0, painted);
    }

    [Fact]
    public void DevicePixelRatio()
    {
        var context = _pages.Load("<div style='margin: 10px; width: 30px; height: 20px; background: blue'></div><span>ab</span>", width: 100, height: 50, devicePixelRatio: 2);

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(200, screenshot.Width);
        Assert.Equal(100, screenshot.Height);
        Assert.Equal(Colors.Blue, screenshot.GetPixel(21, 21));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(79, 59));
        Assert.Equal(Colors.White, screenshot.GetPixel(81, 61));
        ScreenshotAssert.Matches(screenshot, "device-pixel-ratio");

        // The ratio of the screenshot can differ from the one of the viewport
        using var scaled = context.TakeScreenshot(new ScreenshotOptions { DevicePixelRatio = 0.5 });
        Assert.Equal(50, scaled.Width);
        Assert.Equal(25, scaled.Height);
    }

    [Fact]
    public void Element()
    {
        var context = _pages.Load("""
            <div style="height: 15px"></div>
            <div id=target style="margin-left: 20px; width: 50px; border: 2px solid red; color: blue">ab<br>c</div>
            <div style="position: absolute; left: 30px; top: 20px; width: 10px; height: 10px; background: lime"></div>
            """);

        var target = context.Document.GetElementById("target")!;
        using var screenshot = target.TakeScreenshot();
        Assert.Equal(54, screenshot.Width);
        Assert.Equal(24, screenshot.Height);
        Assert.Equal(Colors.Red, screenshot.GetPixel(0, 0));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(3, 3));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(12, 7));
        ScreenshotAssert.Matches(screenshot, "element");

        var png = target.TakeScreenshotAsPng();
        using var decoded = Image.Load<Rgba32>(png);
        Assert.Equal(54, decoded.Width);
        Assert.Equal(Colors.Lime, decoded.GetPixel(12, 7));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Png_HasThePixelsOfTheScreenshot(bool omitBackground)
    {
        var context = _pages.Load("""
            <style>body { margin: 0; font: 20px sans-serif } div { width: 150px; height: 40px }</style>
            <div style="background: linear-gradient(to right, red, rgba(0, 0, 255, 0.3))">Text</div>
            <div style="background: rgba(0, 128, 0, 0.5); border-radius: 20px"></div>
            """, width: 201, height: 99);
        var options = new ScreenshotOptions { OmitBackground = omitBackground };
        using var expected = context.TakeScreenshot(options);
        Assert.Equal(omitBackground ? 0 : 255, expected.GetPixel(200, 98).A);

        var png = context.TakeScreenshotAsPng(options);
        using var actual = Image.Load<Rgba32>(png);
        ScreenshotAssert.SamePixels(expected, actual);

        // 8 bits per channel, with alpha only when a pixel needs it, and no metadata: the pixels without tag are sRGB
        Assert.Equal((8, omitBackground ? 6 : 2), (png[24], png[25]));
        var chunks = new List<string>();
        for (var position = 8; position < png.Length; position += System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(position)) + 12)
        {
            chunks.Add(System.Text.Encoding.ASCII.GetString(png, position + 4, 4));
        }

        Assert.Equal(["IHDR", "IDAT", "IEND"], chunks.Distinct(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("#000", new byte[] { 0 }, 0.55)] // black text on white and gray rows: gray levels
    [InlineData("#06c", new byte[] { 2, 6 }, 0.95)] // blue text, antialiased with more than 256 colors: the smaller of RGB and RGBA
    public void Png_OfAPageOfTextIsSmall(string color, byte[] colorTypes, double maxRatio)
    {
        var rows = string.Concat(Enumerable.Range(1, 60).Select(i => string.Create(CultureInfo.InvariantCulture, $"<tr><td>{i}<td>Product {i * 7919 % 1000}<td>{i * 104729 % 100000}<td>customer {i * 37 % 211}</tr>")));
        var context = _pages.Load($"<style>body {{ font: 14px sans-serif; color: {color} }} table {{ border-collapse: collapse; width: 100% }} td {{ border: 1px solid #ddd; padding: 4px }} tr:nth-child(even) {{ background: #f5f5f5 }}</style><table>{rows}</table>", width: 800, height: 600);
        var options = new ScreenshotOptions { FullPage = true };
        using var screenshot = context.TakeScreenshot(options);
        var png = context.TakeScreenshotAsPng(options);
        using var decoded = Image.Load<Rgba32>(png);
        ScreenshotAssert.SamePixels(screenshot, decoded);
        Assert.Contains(png[25], colorTypes);

        // Against the fastest effort with the layout of the pixels and the same filters on every page
        using var reference = new MemoryStream();
        screenshot.Save(reference, new PngEncoder { Effort = 1 });
        Assert.InRange(png.Length / (double)reference.Length, 0, maxRatio);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 40)]
    [InlineData(40, 1)]
    public void Png_OfASinglePixelSide(int width, int height)
    {
        var context = _pages.Load("<body style='margin: 0; background: linear-gradient(red, blue)'>", width, height);
        using var screenshot = context.TakeScreenshot();
        using var decoded = Image.Load<Rgba32>(context.TakeScreenshotAsPng());
        Assert.Equal((width, height), (decoded.Width, decoded.Height));
        ScreenshotAssert.SamePixels(screenshot, decoded);
    }

    [Fact]
    public void Element_OutsideOfTheViewport()
    {
        var context = _pages.Load("<style>html { scrollbar-width: none }</style><div style='height: 5000px'></div><div id=target style='width: 40px; height: 20px; background: blue'></div>");
        using var viewport = context.TakeScreenshot();
        using var screenshot = context.Document.GetElementById("target")!.TakeScreenshot();
        Assert.Equal((40, 20), (screenshot.Width, screenshot.Height));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(20, 10));
    }

    [Theory]
    [InlineData("")]
    [InlineData("html { scrollbar-gutter: stable both-edges }")]
    [InlineData("html { overflow: scroll }")]
    public void Element_OutsideOfAViewportWithScrollbars(string style)
    {
        var context = _pages.Load($$"""
            <style>{{style}} body { margin: 0; height: 9000px } div { position: absolute; width: 40px; height: 20px; background: blue }</style>
            <div id=below style='top: 5000px; left: 0'></div>
            <div id=right style='top: 0; left: 3000px'></div>
            <div id=corner style='top: 5000px; left: 3000px'></div>
            """);
        foreach (var id in (string[])["below", "right", "corner"])
        {
            using var screenshot = context.Document.GetElementById(id)!.TakeScreenshot();
            Assert.Equal((40, 20), (screenshot.Width, screenshot.Height));
            for (var y = 0; y < screenshot.Height; y++)
            {
                for (var x = 0; x < screenshot.Width; x++)
                {
                    Assert.Equal(Colors.Blue, screenshot.GetPixel(x, y));
                }
            }
        }
    }

    [Fact]
    public void Element_AfterALargerScreenshot()
    {
        // The pixels of each screenshot are only those of its area, whatever the size of the previous screenshots
        var context = _pages.Load("""
            <style>body { margin: 0; background: red } #target { margin: 7px; width: 13px; height: 5px; background: lime }</style>
            <div id=target></div>
            """);
        var target = context.Document.GetElementById("target")!;
        for (var i = 0; i < 2; i++)
        {
            using var viewport = context.TakeScreenshot();
            Assert.Equal(Colors.Red, viewport.GetPixel(viewport.Width - 1, viewport.Height - 1));
            _ = context.TakeScreenshotAsPng();

            using var element = target.TakeScreenshot();
            using var png = Image.Load<Rgba32>(target.TakeScreenshotAsPng());
            using var jpeg = Image.Load<Rgba32>(target.TakeScreenshotAsJpeg(new ScreenshotOptions { Quality = 100 }));
            Assert.Equal((13, 5), (element.Width, element.Height));
            Assert.Equal((13, 5), (png.Width, png.Height));
            Assert.Equal((13, 5), (jpeg.Width, jpeg.Height));
            for (var y = 0; y < element.Height; y++)
            {
                for (var x = 0; x < element.Width; x++)
                {
                    Assert.Equal(Colors.Lime, element.GetPixel(x, y));
                    Assert.Equal(Colors.Lime, png.GetPixel(x, y));
                    Assert.Equal(Colors.Lime, jpeg.GetPixel(x, y), ColorComparer(8));
                }
            }
        }
    }

    [Fact]
    public void Gradient_PixelCentersOnAHardStopHaveTheColorAfterIt()
    {
        // The centers of the pixels of the diagonal of each box are at 50% of its gradient
        var context = _pages.Load("""
            <style>
              body { margin: 0 }
              div { position: absolute; background: linear-gradient(45deg, red 50%, lime 50%) }
            </style>
            <div style="left: 0; top: 0; width: 50px; height: 50px"></div>
            <div style="left: 60px; top: 10px; width: 47px; height: 47px"></div>
            <div style="left: 120px; top: 30px; width: 90px; height: 90px"></div>
            """, width: 220, height: 120);
        using var screenshot = context.TakeScreenshot();
        foreach (var (left, top, size) in ((int, int, int)[])[(0, 0, 50), (60, 10, 47), (120, 30, 90)])
        {
            for (var i = 0; i < size; i++)
            {
                Assert.Equal(Colors.Lime, screenshot.GetPixel(left + i, top + i));
                if (i > 0)
                {
                    Assert.Equal(Colors.Red, screenshot.GetPixel(left + i - 1, top + i));
                }
            }
        }
    }

    [Theory]
    [InlineData("will-change: transform", true)]
    [InlineData("will-change: transform; transform: translate(10px, 0)", true)]
    [InlineData("transform: translate(10px, 0)", false)]
    [InlineData("", false)]
    public void WillChangeTransform_DropsTheFractionalPositionOfTheBox(string declarations, bool snapped)
    {
        // The clip path is not snapped to the pixels: its edges are antialiased when the position of the box is fractional
        var context = _pages.Load("<style>body { margin: 0; background: white } div { position: absolute; left: 20.4px; top: 10px; width: 30px; height: 30px; background: black; clip-path: rect(0 20px 30px 10px); " + declarations + " }</style><div></div>");
        using var screenshot = context.TakeScreenshot();
        var edges = Enumerable.Range(0, 100).Select(x => screenshot.GetPixel(x, 20)).Where(color => color != Colors.White && color != Colors.Black);
        Assert.Equal(snapped, !edges.Any());
    }

    [Theory]
    [InlineData("<div style='width: 2000px; height: 2000px; background: green; filter: url(#f)'></div>", "<feTurbulence baseFrequency='0.5' numOctaves='100' /><feTurbulence baseFrequency='0.4' numOctaves='100' />")]
    [InlineData("<div style='width: 2000px; height: 2000px; background: green; filter: url(#f)'></div>", "<feConvolveMatrix order='15' kernelMatrix='KERNEL' />")]
    public void Screenshot_CanceledDuringTheDrawing_Stops(string html, string primitives)
    {
        // A matrix of 16x16 exceeds MaxTotalPixels before the first convolution, which can happen before the cancellation
        primitives = primitives.Replace("KERNEL", string.Join(' ', Enumerable.Repeat("1", 15 * 15)), StringComparison.Ordinal);
        var context = _pages.Load("<svg width=0 height=0 style='position: absolute'><filter id=f x=0 y=0 width=1 height=1>" + string.Concat(Enumerable.Repeat(primitives, 5)) + "</filter></svg>" + html, width: 2000, height: 2000);
        using (var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        {
            Assert.Throws<OperationCanceledException>(() => context.TakeScreenshot(options: null, source.Token));
        }

        // The layout and the painting are done: the drawing of the filter itself stops
        var displayList = context.Document!.PaintScreenshot(transparentCanvas: false, fullPage: false, wholeDocument: true)!;
        using (var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        using (RunningScript.EnterHostOperation(source.Token))
        using (var image = new Image<Rgba64>(2000, 2000))
        {
            Assert.Throws<OperationCanceledException>(() => DisplayListRasterizer.Rasterize(new ImagingRenderingBackend(), image.Frames[0], displayList, RenderingColorSpace.Srgb));
        }

        // The document can be used again, with another token or without one
        context.Document!.QuerySelector("div")!.SetAttribute("style", "width: 2000px; height: 2000px; background: green");
        using var otherSource = new CancellationTokenSource();
        using var screenshot = context.TakeScreenshot(options: null, otherSource.Token);
        Assert.Equal(new Rgba32(0, 128, 0, 255), screenshot.Frames[0][1000, 1000]);
        Assert.Equal(context.TakeScreenshotAsPng(), context.TakeScreenshotAsPng(options: null, otherSource.Token));
    }

    [Fact]
    public void Screenshot_CanceledToken_Throws()
    {
        var context = _pages.Load("<p id=p>a</p>");
        var element = context.Document!.GetElementById("p")!;
        var token = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => context.TakeScreenshot(options: null, token));
        Assert.Throws<OperationCanceledException>(() => context.TakeScreenshotAsPng(options: null, token));
        Assert.Throws<OperationCanceledException>(() => context.TakeScreenshotAsJpeg(options: null, token));
        Assert.Throws<OperationCanceledException>(() => context.Document.TakeScreenshot(options: null, token));
        Assert.Throws<OperationCanceledException>(() => context.Document.TakeScreenshotAsPng(options: null, token));
        Assert.Throws<OperationCanceledException>(() => context.Document.TakeScreenshotAsJpeg(options: null, token));
        Assert.Throws<OperationCanceledException>(() => element.TakeScreenshot(options: null, token));
        Assert.Throws<OperationCanceledException>(() => element.TakeScreenshotAsPng(options: null, token));
        Assert.Throws<OperationCanceledException>(() => element.TakeScreenshotAsJpeg(options: null, token));
        Assert.NotEmpty(context.TakeScreenshotAsPng());
    }

    // Chromium draws the source graphic for the kernels of more than 256 values
    [Theory]
    [InlineData(16, 16, true)]
    [InlineData(17, 15, true)]
    [InlineData(255, 1, true)]
    [InlineData(17, 16, false)]
    [InlineData(40, 40, false)]
    [InlineData(1, 257, false)]
    public void ConvolveMatrix_LargeKernel_IsTheSourceGraphic(int orderX, int orderY, bool convolved)
    {
        var context = _pages.Load($"""
            <svg width=0 height=0 style='position: absolute'><filter id=f x=0 y=0 width=1 height=1 color-interpolation-filters=sRGB>
              <feFlood flood-color=red /><feConvolveMatrix order='{orderX} {orderY}' kernelMatrix='{string.Join(' ', Enumerable.Repeat("1", orderX * orderY))}' />
            </filter></svg>
            <div style='width: 50px; height: 50px; background: green; filter: url(#f)'></div>
            """);
        using var screenshot = context.TakeScreenshot();
        Assert.Equal(convolved ? new Rgba32(255, 0, 0, 255) : new Rgba32(0, 128, 0, 255), screenshot.Frames[0][25, 25]);
    }

    [Fact]
    public void Element_NotRendered()
    {
        var context = _pages.Load("<div id=hidden style='display: none'></div>");
        Assert.Throws<InvalidOperationException>(() => context.Document.GetElementById("hidden")!.TakeScreenshot());
    }

    [Fact]
    public void Document_WithoutBrowsingContext()
    {
        var document = HtmlDocumentParser.ParseDocument("<p>a</p>");
        Assert.Throws<InvalidOperationException>(() => document.TakeScreenshot());
    }

    [Fact]
    public void Images()
    {
        // A 2x2 image scaled 20 times without smoothing, and stretched with object-fit: fill
        _pages.Resources["/checker.png"] = (TestPages.CreatePng(2, 2, Colors.Red, Colors.Lime, Colors.Blue, Colors.Yellow), "image/png");
        var context = _pages.Load("""
            <img src=checker.png style="width: 40px; height: 40px; image-rendering: pixelated">
            <img src=checker.png style="width: 60px; height: 20px; image-rendering: pixelated; vertical-align: top">
            """);

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.Red, screenshot.GetPixel(5, 5));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(35, 5));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(5, 35));
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(35, 35));
        ScreenshotAssert.Matches(screenshot, "images");
    }

    [Fact]
    public void Images_WithoutBackend_AreNotDrawn()
    {
        // The documents of a browsing context without backend do not keep the bytes of their images: a screenshot (with a temporary backend) does not draw them
        _pages.Resources["/red.png"] = (TestPages.CreatePng(1, 1, Colors.Red), "image/png");
        var context = _pages.Load("<img src=red.png style='width: 20px; height: 20px'><span style='color: blue'>a</span>", backend: RenderingBackendKind.None);

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.White, screenshot.GetPixel(5, 5));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(25, 15));
    }

    [Fact]
    public async Task Video_ImagesAndMediaExample()
    {
        #region WebPlatformImaging_ImagesAndMedia
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            // Paints the pages: the images, the posters of the videos, the canvases
            RenderingBackend = new ImagingRenderingBackend(),

            // Reads the duration, the dimensions and the tracks of the audio and video resources
            MediaBackend = MetadataMediaBackend.Instance,
        });

        await context.NavigateAsync("https://example.com/", _ => "<video style='width: 40px; height: 20px; background: blue'></video>");
        var video = (HtmlVideoElement)context.Document.QuerySelector("video")!;

        // A WAVE file of 2 seconds of silence: 8 kHz, 8-bit mono PCM
        byte[] wave = [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVEfmt "u8, 16, 0, 0, 0, 1, 0, 1, 0, 0x40, 0x1F, 0, 0, 0x40, 0x1F, 0, 0, 1, 0, 8, 0, .. "data"u8, 0x80, 0x3E, 0, 0, .. new byte[16000]];
        video.SrcObject = new Blob([wave]);
        await context.EventLoop.RunUntilIdleAsync();
        Assert.Equal(2, video.Duration);

        // The video has no frame: its background is painted
        using var screenshot = context.TakeScreenshot();
        Assert.Equal(new Rgba32(0, 0, 255), screenshot.GetPixel(20, 15));
        #endregion
    }

    [Fact]
    public void Video_MetadataBackendPaintsThePosterWhilePlaying()
    {
        // The metadata backend gives no frame: the poster frame stays painted after the metadata is read, while the video
        // plays, and once it ended (the show poster flag is cleared by play())
        _pages.Resources["/poster.png"] = (TestPages.CreatePng(2, 1, Colors.Red, Colors.Lime), "image/png");
        _pages.Resources["/movie.webm"] = (CreateWebM(), "video/webm");
        var context = _pages.Load("<video src=movie.webm poster=poster.png style='width: 100px; height: 50px; object-fit: fill'></video>", mediaBackend: MetadataMediaBackend.Instance);
        var video = (HtmlVideoElement)context.Document.QuerySelector("video")!;
        Advance(context, 0.1);
        Assert.Equal((HtmlMediaElement.HaveEnoughData, 64u, 48u), (video.ReadyState, video.VideoWidth, video.VideoHeight));
        AssertPoster();

        _ = video.Play();
        Advance(context, 1);
        Assert.False(video.Paused);
        AssertPoster();

        Advance(context, 2);
        Assert.True(video.Ended);
        AssertPoster();

        void AssertPoster()
        {
            using var screenshot = context.TakeScreenshot();
            Assert.Equal(Colors.Red, screenshot.GetPixel(10, 25));
            Assert.Equal(Colors.Lime, screenshot.GetPixel(90, 25));
        }
    }

    [Fact]
    public void Video_MetadataBackendWithoutPosterPaintsNothing()
    {
        // The box has the natural size of the video, and nothing is painted in it
        _pages.Resources["/movie.webm"] = (CreateWebM(), "video/webm");
        var context = _pages.Load("<video src=movie.webm style='background: transparent'></video>", mediaBackend: MetadataMediaBackend.Instance);
        var video = (HtmlVideoElement)context.Document.QuerySelector("video")!;
        Advance(context, 0.1);
        _ = video.Play();
        Advance(context, 0.5);
        Assert.Equal("64px", context.Document.DefaultView!.GetComputedStyle(video).GetPropertyValue("width"));
        Assert.Equal("48px", context.Document.DefaultView!.GetComputedStyle(video).GetPropertyValue("height"));

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.White, screenshot.GetPixel(30, 20));
    }

    [Fact]
    public void Video_MetadataBackendHasNoFrameToDraw()
    {
        // drawImage() draws nothing, and createImageBitmap() is rejected: the video has no frame
        _pages.Resources["/movie.webm"] = (CreateWebM(), "video/webm");
        using var engine = TestScriptEngines.CreateDisposable();
        var context = _pages.Load("""
            <video src=movie.webm></video><canvas width=10 height=10></canvas>
            <script>
              const video = document.querySelector('video');
              video.addEventListener('canplaythrough', () => {
                const context = document.querySelector('canvas').getContext('2d');
                context.fillStyle = 'blue';
                context.fillRect(0, 0, 10, 10);
                context.drawImage(video, 0, 0, 10, 10);
                const pixel = context.getImageData(5, 5, 1, 1).data.join(',');
                createImageBitmap(video).then(() => document.title = 'bitmap', e => document.title = pixel + ' ' + e.name);
              });
            </script>
            """, scriptEngine: engine, mediaBackend: MetadataMediaBackend.Instance);
        Advance(context, 0.1);
        Assert.Equal("0,0,255,255 InvalidStateError", context.Document.Title);
    }

    [Fact]
    public void Video_MediaSourcePaintsThePosterWhilePlaying()
    {
        // The coded frames appended to a source buffer are not decoded: the poster frame stays painted while the video plays
        _pages.Resources["/poster.png"] = (TestPages.CreatePng(2, 1, Colors.Red, Colors.Lime), "image/png");
        var data = string.Join(',', SetClusterSizes(CreateWebM()));
        using var engine = TestScriptEngines.CreateDisposable();
        var context = _pages.Load($$"""
            <video poster=poster.png style='width: 100px; height: 50px; object-fit: fill'></video>
            <script>
              const video = document.querySelector('video');
              const source = new MediaSource();
              video.src = URL.createObjectURL(source);
              source.addEventListener('sourceopen', () => {
                const buffer = source.addSourceBuffer('video/webm; codecs="vp8"');
                buffer.addEventListener('updateend', () => video.play().then(() => document.title = 'playing'));
                buffer.appendBuffer(new Uint8Array([{{data}}]));
              });
            </script>
            """, scriptEngine: engine, mediaBackend: MetadataMediaBackend.Instance);
        var video = (HtmlVideoElement)context.Document.QuerySelector("video")!;
        Advance(context, 0.1);
        Assert.Equal("playing", context.Document.Title);
        Assert.True(video.ReadyState >= HtmlMediaElement.HaveCurrentData);
        Assert.Equal((64u, 48u), (video.VideoWidth, video.VideoHeight));

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.Red, screenshot.GetPixel(10, 25));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(90, 25));
    }

    /// <summary>Gives their size to the clusters of a WebM file (<see cref="WebMWriter"/> writes clusters of unknown size, which the Media Source Extensions do not support).</summary>
    private static byte[] SetClusterSizes(byte[] webm)
    {
        ReadOnlySpan<byte> clusterHeader = [0x1F, 0x43, 0xB6, 0x75, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        var start = webm.AsSpan().IndexOf(clusterHeader);
        while (start >= 0)
        {
            var next = webm.AsSpan(start + clusterHeader.Length).IndexOf(clusterHeader);
            var end = next < 0 ? webm.Length : start + clusterHeader.Length + next;
            var size = (1L << 56) + end - start - clusterHeader.Length;
            for (var i = 0; i < 8; i++)
            {
                webm[start + 4 + i] = (byte)(size >> (8 * (7 - i)));
            }

            start = next < 0 ? -1 : end;
        }

        return webm;
    }

    /// <summary>Runs the tasks and the timers of the event loop for a duration of the virtual clock.</summary>
    private void Advance(BrowsingContext context, double seconds)
    {
        var eventLoop = context.EventLoop;
        var remaining = TimeSpan.FromSeconds(seconds);
        while (remaining > TimeSpan.Zero)
        {
            eventLoop.RunUntilIdle();
            var next = eventLoop.PromoteDueTimers();
            if (next is null || next.Value > remaining)
                break;

            if (next.Value > TimeSpan.Zero)
            {
                _pages.Clock.Advance(next.Value);
                remaining -= next.Value;
            }
        }

        if (remaining > TimeSpan.Zero)
        {
            _pages.Clock.Advance(remaining);
        }

        eventLoop.PromoteDueTimers();
        eventLoop.RunUntilIdle();
    }

    /// <summary>A WebM file of 2 seconds with a VP8 video track of 64x48 (the frames are not decodable).</summary>
    private static byte[] CreateWebM()
    {
        var writer = new WebMWriter([new WebMTrack(1, IsVideo: true, "V_VP8", Width: 64, Height: 48)]);
        byte[] keyFrame = [0x10, 0, 0, 0x9D, 0x01, 0x2A, 64, 0, 48, 0, 0, 0, 0, 0];
        writer.WriteFrame(1, 0, isKeyFrame: true, keyFrame);
        writer.WriteFrame(1, 1000, isKeyFrame: false, [0x11, 0, 0]);
        writer.WriteFrame(1, 2000, isKeyFrame: false, [0x11, 0, 0]);
        return writer.TakeBytes();
    }

    [Fact]
    public void CornerShapes()
    {
        // https://drafts.csswg.org/css-borders-4/#corner-shaping: the corners of the backgrounds, of the borders (one color, or
        // a color per side), of the shadows, of the outlines and of the overflow clips are shaped by corner-shape
        var context = _pages.Load("""
            <style>
              div { position: absolute; box-sizing: border-box; width: 50px; height: 50px; border-radius: 15px; background: yellow }
              #bevel { left: 10px; top: 10px; corner-shape: bevel; border: 5px solid blue }
              #scoop { left: 70px; top: 10px; corner-shape: scoop; border: 5px solid blue }
              #notch { left: 130px; top: 10px; corner-shape: notch; border: 5px solid blue }
              #squircle { left: 190px; top: 10px; border-radius: 25px; corner-shape: squircle; background: green }
              #mixed { left: 250px; top: 10px; corner-shape: bevel scoop notch square; border-width: 5px 10px; border-style: solid; border-color: red lime blue black }
              #shadow { left: 20px; top: 80px; corner-shape: scoop; box-shadow: 0 0 0 8px blue, inset 0 0 0 5px red }
              #outline { left: 90px; top: 80px; corner-shape: bevel; outline: 3px solid blue; outline-offset: 4px }
              #clip { left: 160px; top: 80px; corner-shape: superellipse(-2); overflow: hidden; background: none }
              #clip > div { position: static; width: 100px; height: 100px; border-radius: 0; background: green }
              #overlap { left: 220px; top: 80px; width: 80px; border-radius: 50%; corner-shape: scoop; border: 8px solid blue }
            </style>
            <div id=bevel></div><div id=scoop></div><div id=notch></div><div id=squircle></div><div id=mixed></div>
            <div id=shadow></div><div id=outline></div><div id=clip><div></div></div><div id=overlap></div>
            """, width: 320, height: 150);

        using var screenshot = context.TakeScreenshot();

        // The bevel: the corner area is cut along its diagonal, the border follows it
        Assert.Equal(Colors.White, screenshot.GetPixel(13, 13));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(19, 19));
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(24, 24));

        // The scoop: the curve is concave (the middle of the corner area is outside of the box, in the ellipse of a round corner)
        Assert.Equal(Colors.White, screenshot.GetPixel(77, 17));
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(95, 35));

        // The notch: the corner area is outside of the box, its two sides have a border
        Assert.Equal(Colors.White, screenshot.GetPixel(140, 20));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(147, 15));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(135, 27));
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(155, 35));

        // The squircle of the size of the box covers more than its inscribed circle
        Assert.Equal(Colors.Green, screenshot.GetPixel(197, 17));
        Assert.Equal(Colors.White, screenshot.GetPixel(191, 11));

        // The spread of the shadow follows the scoop, the inset shadow too
        Assert.Equal(Colors.Blue, screenshot.GetPixel(16, 105));
        Assert.Equal(Colors.Red, screenshot.GetPixel(22, 105));
        Assert.Equal(Colors.White, screenshot.GetPixel(15, 75));

        // The contents are clipped by the padding edge of the concave corners
        Assert.Equal(Colors.Green, screenshot.GetPixel(185, 105));
        Assert.Equal(Colors.White, screenshot.GetPixel(165, 85));

        // A color per side: each side is painted between the diagonals of its corners, also in the walls of the notch
        Assert.Equal(Colors.Black, screenshot.GetPixel(252, 40));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(296, 35));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(275, 58));

        // Four scoops of 50%: the corner areas of the padding edge overlap in the middle of the sides (their union is outside
        // of the padding edge: the border is painted there)
        Assert.Equal(Colors.White, screenshot.GetPixel(240, 90));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(260, 95));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(232, 105));
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(260, 105));
        ScreenshotAssert.Matches(screenshot, "corner-shapes", maxDifferentPixels: 30);
    }

    [Fact]
    public void BorderShapes()
    {
        // https://drafts.csswg.org/css-borders-4/#border-shape: the border is the stroke of a shape or the area between two
        // shapes; the backgrounds, the shadows, the outline and the overflow clip follow its edges
        var context = _pages.Load("""
            <style>
              div { position: absolute; box-sizing: border-box; width: 50px; height: 50px; background: yellow }
              #stroke { left: 10px; top: 10px; border: 5px solid blue; border-shape: circle() }
              #polygon { left: 70px; top: 10px; border: 6px solid red; border-shape: polygon(50% 0, 100% 50%, 50% 100%, 0 50%); background: green }
              #two { left: 130px; top: 10px; border-color: blue; border-shape: inset(0) circle(30%) }
              #shadow { left: 20px; top: 80px; width: 40px; height: 40px; border-shape: circle(); box-shadow: 0 0 0 6px blue, inset 0 0 0 5px red }
              #outline { left: 90px; top: 80px; width: 40px; height: 40px; border-shape: polygon(50% 0, 100% 50%, 50% 100%, 0 50%); outline: 3px solid blue; outline-offset: 4px }
              #clip { left: 160px; top: 80px; border: 5px solid blue; border-shape: circle(); overflow: hidden; background: none }
              #clip > div { position: static; width: 100px; height: 100px; background: green }
              #area { left: 230px; top: 80px; border: 8px solid transparent; border-shape: circle(); background: linear-gradient(red, red) border-area }
            </style>
            <div id=stroke></div><div id=polygon></div><div id=two></div>
            <div id=shadow></div><div id=outline></div><div id=clip><div></div></div><div id=area></div>
            """, width: 320, height: 150);

        using var screenshot = context.TakeScreenshot();

        // One shape: the stroke of a circle in the middle of the border, over the background, which is clipped to the outer edge of the stroke
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(35, 35));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(35, 12));
        Assert.Equal(Colors.White, screenshot.GetPixel(13, 13));

        // The stroke of a polygon has miter joins
        Assert.Equal(Colors.Green, screenshot.GetPixel(95, 35));
        Assert.Equal(Colors.Red, screenshot.GetPixel(95, 11));
        Assert.Equal(Colors.White, screenshot.GetPixel(73, 13));

        // Two shapes: the area between them has the border color (without border style), over the background, visible in the inner one
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(155, 35));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(135, 15));

        // The outer shadow is outside of the outer edge, the inset shadow inside of the inner edge
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(40, 100));
        Assert.Equal(Colors.Red, screenshot.GetPixel(40, 83));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(40, 77));
        Assert.Equal(Colors.White, screenshot.GetPixel(16, 76));

        // The outline follows the outer edge at the distance of its offset
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(110, 100));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(110, 72));
        Assert.Equal(Colors.White, screenshot.GetPixel(110, 77));

        // The contents are clipped by the inner edge of the stroke
        Assert.Equal(Colors.Green, screenshot.GetPixel(185, 105));
        Assert.Equal(Colors.Green, screenshot.GetPixel(185, 88));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(185, 83));
        Assert.Equal(Colors.White, screenshot.GetPixel(163, 83));

        // background-clip: border-area is the area of the stroke
        Assert.Equal(Colors.Red, screenshot.GetPixel(255, 84));
        Assert.Equal(Colors.White, screenshot.GetPixel(255, 105));
        ScreenshotAssert.Matches(screenshot, "border-shapes", maxDifferentPixels: 30);
    }

    [Fact]
    public void RoundedBordersAndTransforms()
    {
        var context = _pages.Load("""
            <style>
              div { position: absolute; width: 30px; height: 30px }
            </style>
            <div style="left: 10px; top: 10px; border: 5px solid blue; border-radius: 15px; background: yellow"></div>
            <div style="left: 70px; top: 20px; background: red; transform: rotate(45deg)"></div>
            <div style="left: 130px; top: 20px; background: green; transform: perspective(100px) rotateY(45deg)"></div>
            """);

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.White, screenshot.GetPixel(11, 11)); // outside of the rounded corner
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(30, 30));
        Assert.Equal(Colors.Red, screenshot.GetPixel(85, 18)); // near the top corner of the rotated square
        Assert.Equal(Colors.White, screenshot.GetPixel(72, 22)); // the top-left corner of the box before the rotation

        // The perspective makes the left side of the box (rotated towards the viewer) taller than its right side
        Assert.Equal(Colors.Green, screenshot.GetPixel(137, 22));
        Assert.Equal(Colors.White, screenshot.GetPixel(153, 18));
        ScreenshotAssert.Matches(screenshot, "rounded-transforms", maxDifferentPixels: 20);
    }

    [Fact]
    public void SyntheticStylesAndVariations()
    {
        var context = _pages.Load("""
            <p id=ahem style="margin: 0; font: 40px/1 Ahem; width: 160px">I<i>I</i><b>I</b></p>
            <p style="margin: 0; font: 20px/1 sans-serif">Il<b>Il</b></p>
            """);

        using var screenshot = context.TakeScreenshot();

        // Ahem has no italic and no bold face: the italic glyph is slanted (synthesized oblique), the bold one emboldened (its
        // outline grows beyond its em square). The glyphs of Ahem are not antialiased: a pixel is painted when its center is in
        // the outline
        Assert.Equal(Colors.Black, screenshot.GetPixel(20, 2));
        Assert.Equal(Colors.White, screenshot.GetPixel(42, 2)); // the top of the slanted glyph moved to the right
        Assert.Equal(Colors.Black, screenshot.GetPixel(76, 2));
        Assert.Equal(Colors.Black, screenshot.GetPixel(82, 2));
        Assert.Equal(Colors.Black, screenshot.GetPixel(120, 20)); // the bold glyph is wider than its em square
        Assert.Equal(Colors.White, screenshot.GetPixel(122, 20));

        // Arimo (sans-serif) is a variable font: the bold text uses its wght axis (more ink than the regular text)
        var pixels = ScreenshotAssert.GetPixels(screenshot);
        var regularInk = CountInk(pixels, screenshot.Width, 0, 10, 40, 60);
        var boldInk = CountInk(pixels, screenshot.Width, 10, 22, 40, 60);
        Assert.True(boldInk > regularInk * 1.2, $"bold {boldInk}, regular {regularInk}");

        // The glyphs are rasterized by the font engine of the platform (CoreText, DirectWrite, FreeType): only the squares of
        // Ahem give the same pixels everywhere
        using var ahem = context.Document.GetElementById("ahem")!.TakeScreenshot();
        ScreenshotAssert.Matches(ahem, "synthetic-styles", maxDifferentPixels: 40);
    }

    [Fact]
    public void Effects()
    {
        var context = _pages.Load("""
            <style>
              div { position: absolute; width: 40px; height: 40px; top: 10px }
              #clip { left: 0; background: lime; clip-path: inset(0 20px 0 0) }
              #mask { left: 50px; background: blue; mask-image: linear-gradient(black, black) ; mask-size: 20px 40px; mask-repeat: no-repeat }
              #filter { left: 100px; background: red; filter: url(#f) }
              #backdrop-under { left: 150px; background: rgb(0, 0, 255) }
              #backdrop { left: 150px; backdrop-filter: invert(1) }
            </style>
            <svg width=0 height=0 style="position: absolute"><filter id=f color-interpolation-filters=sRGB><feFlood flood-color=lime /><feComposite in2=SourceAlpha operator=in /></filter></svg>
            <div id=clip></div><div id=mask></div><div id=filter></div><div id=backdrop-under></div><div id=backdrop></div>
            """);

        using var screenshot = context.TakeScreenshot();

        // clip-path: the right half is clipped
        Assert.Equal(Colors.Lime, screenshot.GetPixel(10, 20));
        Assert.Equal(Colors.White, screenshot.GetPixel(30, 20));

        // mask: the mask image covers the left half
        Assert.Equal(Colors.Blue, screenshot.GetPixel(60, 20));
        Assert.Equal(Colors.White, screenshot.GetPixel(80, 20));

        // SVG filter: the flood color in the alpha of the source
        Assert.Equal(Colors.Lime, screenshot.GetPixel(120, 20));
        Assert.Equal(Colors.White, screenshot.GetPixel(120, 55));

        // backdrop-filter: the blue box below is inverted
        Assert.Equal(new Rgba32(255, 255, 0), screenshot.GetPixel(170, 30));
    }

    [Fact]
    public void Effects_NestedBackdropFilterDoesNotFilterTheFilteredBackdropOfItsBackdropRoot()
    {
        var context = _pages.Load("""
            <style>.backdrop { width: 100%; height: 100%; backdrop-filter: invert(1) }</style>
            <div style="width: 40px; height: 40px; background: red"><div class=backdrop><div class=backdrop></div></div></div>
            """);

        using var screenshot = context.TakeScreenshot();

        // The outer element is the backdrop root of the inner one: its backdrop is transparent, not the inverted red
        Assert.Equal(Colors.Cyan, screenshot.GetPixel(20, 20));
    }

    // The clip of a container applies to the result of the filters of an inline box, not to each of the parts that they read, and
    // the clip of a box does not apply to the next one
    [Theory]
    [InlineData("<span class=filtered>a a <b></b> a</span>")]
    [InlineData("<span class=filtered>aa aa aaa aa aaaa a aa</span>")]
    [InlineData("<i>aa <span class=filtered>aa <u></u>aaa aa <b></b> aaaa a aa</span></i>")]
    [InlineData("aa</div><p>first line of the text and second line</p><div>")]
    public void Clip_OfAContainerAppliesOnceToTheGroupsInIt(string content)
    {
        using var expectedPage = Load("clip-path: inset(0)");
        using var actualPage = Load("overflow: hidden");
        using var expected = expectedPage.TakeScreenshot();
        using var actual = actualPage.TakeScreenshot();
        for (var y = 0; y < expected.Height; y++)
        {
            for (var x = 0; x < expected.Width; x++)
            {
                Assert.True(expected.Frames[0][x, y] == actual.Frames[0][x, y], $"The pixel ({x}, {y}) is {actual.Frames[0][x, y]} instead of {expected.Frames[0][x, y]}");
            }
        }

        BrowsingContext Load(string clip) => _pages.Load($$"""
            <style>
              body { margin: 80px 0 0; font: 10px/1 Ahem }
              div { display: flow-root; width: 80px; background: #ccf; {{clip}} }
              .filtered { position: relative; top: -70px; background: yellow; filter: drop-shadow(0 70px 0 red) }
              b { display: block; height: 10px; background: pink }
              u { float: left; width: 10px; height: 15px; background: lime }
              p { margin: 0; width: 200px }
              p::first-line { opacity: 0.5 }
            </style>
            <div>{{content}}</div>
            """, height: 200);
    }

    [Theory]
    [InlineData("opacity: 0.4")]
    [InlineData("opacity: 0.4; position: relative; z-index: -1")]
    [InlineData("position: relative; z-index: -1")]
    [InlineData("position: relative; z-index: 1")]
    [InlineData("filter: invert(1)")]
    [InlineData("filter: opacity(0.5) drop-shadow(10px 10px 0 red)")]
    [InlineData("mix-blend-mode: multiply")]
    [InlineData("isolation: isolate")]
    [InlineData("will-change: opacity")]
    public void Effects_OfAnInlineBoxApplyToTheLayersOfTheBlocksInIt(string style)
    {
        // The stacking context of an inline box that contains blocks is the one of the same box with display: block
        string[] contents =
        [
            "<div class=card style='position: relative'></div>",
            "<div class=card style='opacity: 0.5'></div>",
            "<div class=card style='transform: translate(20px, 5px)'></div>",
            "<div class=card><div class=badge></div></div>",
            "<div class=card><div class=badge style='z-index: -1'></div></div>",
            "<div class=card style='position: relative'><div class=badge style='z-index: 1'></div></div>",
            "<div class=card style='position: relative; z-index: -1'></div><div class=card style='width: 50px'></div><div class=badge style='z-index: -1'></div>",
            "<div class=card></div><div style='float: left'><div class=badge style='position: relative; z-index: 1'></div></div><div class=card style='position: relative; z-index: 0; top: -20px; background: olive'></div>",
            "<div class=card></div><b style='isolation: isolate'><div class=card style='position: relative; top: -20px; background: olive'></div><div class=badge></div></b>",
        ];
        foreach (var content in contents)
        {
            using var expectedPage = Load("display: block");
            using var actualPage = Load("display: inline");
            using var expected = expectedPage.TakeScreenshot();
            using var actual = actualPage.TakeScreenshot();
            for (var y = 0; y < expected.Height; y++)
            {
                for (var x = 0; x < expected.Width; x++)
                {
                    Assert.True(expected.Frames[0][x, y] == actual.Frames[0][x, y], $"The pixel ({x}, {y}) is {actual.Frames[0][x, y]} instead of {expected.Frames[0][x, y]}: {content}");
                }
            }

            for (var y = 5; y < 200; y += 10)
            {
                Assert.True(GetElementIndex(expectedPage.Document!, y) == GetElementIndex(actualPage.Document!, y), $"The element at {y} is {GetElementIndex(actualPage.Document!, y)} instead of {GetElementIndex(expectedPage.Document!, y)}: {content}");
            }

            static int GetElementIndex(Document document, double y) => document.ElementFromPoint(15, y) is { } element ? document.QuerySelectorAll("*").ToList().IndexOf(element) : -1;

            BrowsingContext Load(string display) => _pages.Load($$"""
                <style>
                  body { margin: 0 }
                  .card { height: 60px; background: teal }
                  .badge { position: absolute; top: 40px; left: 10px; width: 50px; height: 60px; background: gold }
                </style>
                <p style="margin: 0; height: 30px; background: #ccf"></p>
                <a style="{{display}}; {{style}}">{{content}}</a>
                <p style="margin: -10px 0 0 5px; height: 30px; background: #fcc"></p>
                """, height: 200);
        }
    }

    [Theory]
    // The badge is at (170, 10) in the track, whose transform is around the point (150, 50)
    [InlineData("translateX(-150px)", 20, 10, 80, 70)]
    [InlineData("translateX(-60px)", 110, 10, 150, 70)]
    [InlineData("rotate(180deg)", 70, 30, 130, 90)]
    [InlineData("translateX(-100px) scale(0.5)", 60, 30, 90, 60)]
    public void OverflowClip_OutsideOfATransformedStackingContext(string transform, int left, int top, int right, int bottom)
    {
        // The containing block of the badge is the track: the slide, a stacking context, does not contain it in the fragment tree. The
        // viewport clips the badge in its own coordinates, not in the ones of the track
        foreach (var slideStyle in (string[])["", "opacity: 0.999", "isolation: isolate", "will-change: opacity", "filter: brightness(1)", "clip-path: inset(-1000px)", "mix-blend-mode: normal; z-index: 0"])
        {
            using var image = _pages.Load($$"""
                <style>
                  .viewport { overflow: hidden; width: 150px; height: 100px }
                  .track { width: 600px; height: 100px; transform-origin: 150px 50px; transform: {{transform}} }
                  .badge { position: absolute; top: 10px; left: 170px; width: 60px; height: 60px; background: rgb(0, 128, 0) }
                </style>
                <div class=viewport><div class=track><div style='{{slideStyle}}'><div class=badge></div></div></div></div>
                """).TakeScreenshot();
            AssertGreenRectangle(image, new Rectangle(left, top, right - left, bottom - top));
        }
    }

    [Theory]
    [InlineData("opacity: 0.999")]
    [InlineData("isolation: isolate")]
    [InlineData("will-change: opacity")]
    public void OverflowClip_DoesNotClipABoxWhoseContainingBlockIsOutsideOfTheClippingBox(string slideStyle)
    {
        // The containing block of the badge is the outer viewport, which clips it: neither the inner one nor the clip of the slide do
        using var image = _pages.Load($$"""
            <style>
              .outer { position: relative; overflow: hidden; width: 120px; height: 90px; transform: translateX(20px) }
              .inner, .slide { overflow: hidden; width: 30px; height: 30px }
              .badge { position: absolute; top: 40px; left: 70px; width: 60px; height: 60px; background: rgb(0, 128, 0) }
            </style>
            <div class=outer><div class=inner><div class=slide style='{{slideStyle}}'><div class=badge></div></div></div></div>
            """).TakeScreenshot();
        AssertGreenRectangle(image, new Rectangle(90, 40, 50, 50));
    }

    /// <summary>Asserts that a rectangle is painted in rgb(0, 128, 0), and the other pixels in white.</summary>
    private static void AssertGreenRectangle(Image<Rgba32> image, Rectangle expected)
    {
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var color = image.Frames[0][x, y];
                var isInside = x >= expected.Left && x < expected.Right && y >= expected.Top && y < expected.Bottom;
                if (isInside ? color.R > 1 || color.G is < 127 or > 129 : color.R < 255)
                {
                    Assert.Fail($"The color of the pixel ({x}, {y}) is {color}");
                }
            }
        }
    }

    [Fact]
    public void Svg()
    {
        // An SVG image (scaled to the size of the img element), a gradient, a pattern and a marker
        var image = Uri.EscapeDataString("<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10' fill='lime'/></svg>");
        var context = _pages.Load($"""
            <img src="data:image/svg+xml,{image}" style="display: block; width: 40px; height: 40px">
            <svg width=200 height=60 style="display: block">
              <linearGradient id=g><stop offset=0 stop-color=red /><stop offset=1 stop-color=blue /></linearGradient>
              <pattern id=p width=10 height=10 patternUnits=userSpaceOnUse><rect width=5 height=10 fill=blue /></pattern>
              <marker id=m markerWidth=10 markerHeight=10 refX=5 refY=5 markerUnits=userSpaceOnUse><rect width=10 height=10 fill=lime /></marker>
              <rect width=50 height=50 fill="url(#g)" />
              <rect x=60 width=50 height=50 fill="url(#p)" />
              <path d="M130 25H180" stroke=black marker-end="url(#m)" />
            </svg>
            """, width: 200, height: 100);
        context.EventLoop.RunUntilIdle();

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.Lime, screenshot.GetPixel(35, 35));
        Assert.Equal(Colors.Red, screenshot.GetPixel(0, 60), ColorComparer(16));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(49, 60), ColorComparer(16));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(62, 60));
        Assert.Equal(Colors.White, screenshot.GetPixel(67, 60));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(183, 63));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(8, true)]
    [InlineData(9, false)]
    [InlineData(20, false)]
    public void Svg_NestedPatterns(int count, bool isLastPainted)
    {
        // The bottom half of each pattern is filled with the next one: a pattern that is nested too deeply is not painted
        var patterns = string.Concat(Enumerable.Range(1, count).Select(index => $"""
            <pattern id=p{index} width=10 height=10 patternUnits=userSpaceOnUse>
              <rect width=10 height=5 fill=blue /><rect y=5 width=10 height=5 fill="{(index == count ? "lime" : $"url(#p{index + 1})")}" />
            </pattern>
            """));
        var context = _pages.Load($"""<body style="margin: 0"><svg width=40 height=40 style="display: block">{patterns}<rect width=40 height=40 fill="url(#p1)" /></svg>""", width: 40, height: 40);

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.Blue, screenshot.GetPixel(12, 12));
        Assert.Equal(isLastPainted ? Colors.Lime : Colors.White, screenshot.GetPixel(12, 17));
    }

    [Theory]
    [InlineData("xlink:href", "/icons/sprite.svg#copy", "https://example.com/")]
    [InlineData("href", "/icons/sprite.svg#copy", "https://example.com/")]
    [InlineData("xlink:href", "#copy", "https://example.com/")]
    [InlineData("href", "#copy", "https://example.com/")]
    [InlineData("xlink:href", "/icons/sprite.svg#copy", "http://localhost:5000/")]
    public void Svg_UseOfASymbolOfASprite(string attribute, string href, string url)
    {
        // An icon (an inline svg element sized by CSS) whose only content is a use element that references a symbol of a sprite,
        // in an external resource document or in the document. The page served over http://localhost upgrades the insecure
        // requests, which does not apply to localhost: the sprite is a same-origin resource
        const string Sprite = "<svg xmlns='http://www.w3.org/2000/svg'><symbol id='a' viewBox='0 0 512 512'><path d='M0 0H512V512Z'/></symbol><symbol id='copy' viewBox='0 0 448 512'><path d='M0 0H448V512H0Z'/></symbol></svg>";
        _pages.Resources["/icons/sprite.svg"] = (System.Text.Encoding.UTF8.GetBytes(Sprite), "image/svg+xml");
        var inlineSprite = href[0] == '#' ? Sprite.Replace("<svg xmlns='http://www.w3.org/2000/svg'>", "<svg style='display: none'>", StringComparison.Ordinal) : "";
        var context = _pages.Load($$"""
            <meta http-equiv=Content-Security-Policy content=upgrade-insecure-requests>
            <style>body { color: lime } .icon { height: 1em; fill: currentColor } button { all: unset; font: 20px/1 Ahem }</style>
            {{inlineSprite}}
            <button class=action type=button><svg class=icon role=img style="width:1em"><use {{attribute}}="{{href}}"></use></svg>copy</button>
            """, url: url);

        using var screenshot = context.TakeScreenshot(new ScreenshotOptions { FullPage = true });

        // The symbol (448x512) is scaled to the 20x20 viewport of the icon and centered: 17.5px wide, from x=1.25
        Assert.Equal(Colors.Lime, screenshot.GetPixel(10, 10));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(2, 19));
        Assert.Equal(Colors.White, screenshot.GetPixel(0, 10));
        Assert.Equal(Colors.White, screenshot.GetPixel(19, 10));
    }

    [Fact]
    public void FragmentedBox_DecorationsAreSlicedFromTheStitchedBox()
    {
        // https://drafts.csswg.org/css-break-3/#valdef-box-decoration-break-slice: the box is 100px tall in two columns of 50px
        var context = _pages.Load("""
            <div style="margin: 10px; columns: 2; column-gap: 20px; column-fill: auto; width: 100px; height: 50px">
              <div style="height: 100px; background: linear-gradient(red 50%, blue 50%); box-shadow: 0 0 0 5px lime"></div>
            </div>
            """);

        using var screenshot = context.TakeScreenshot();

        // The gradient is positioned in the two fragments stitched together: the first one is red, the second one blue
        Assert.Equal(Colors.Red, screenshot.GetPixel(20, 55));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(80, 15));

        // The shadow is painted around the stitched box, not at the breaks (below the first fragment, above the second one)
        Assert.Equal(Colors.Lime, screenshot.GetPixel(20, 7));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(7, 30));
        Assert.Equal(Colors.White, screenshot.GetPixel(20, 62));
        Assert.Equal(Colors.White, screenshot.GetPixel(80, 7));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(80, 62));
    }

    [Fact]
    public void RoundedBorder_WithAMissingSideKeepsItsCurve()
    {
        // The inner curve of the top corners belongs to the top, left and right sides: it is painted although the border has no
        // bottom side (the sides are not one ring)
        var context = _pages.Load("""
            <div style="width: 100px; height: 60px; border: 20px solid blue; border-bottom: none; border-radius: 60px 60px 0 0; background: yellow"></div>
            """);

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.Blue, screenshot.GetPixel(24, 24));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(115, 24));
        Assert.Equal(Colors.Yellow, screenshot.GetPixel(70, 40));
        Assert.Equal(Colors.White, screenshot.GetPixel(3, 3));
    }

    [Fact]
    public void SvgAnimations()
    {
        // SMIL animations: an attribute (width), a property (fill), a transform and a motion path; an animated SVG image is
        // painted at the begin of its timeline
        var image = Uri.EscapeDataString("<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10' fill='lime'><set attributeName='fill' to='red' begin='1s'/></rect></svg>");
        var context = _pages.Load($"""
            <svg id=svg width=200 height=60 style="display: block">
              <rect width=10 height=20 fill=blue><animate attributeName=width from=10 to=50 dur=4s /></rect>
              <rect x=60 width=20 height=20 fill=red><set attributeName=fill to=lime begin=1s /></rect>
              <rect width=20 height=20 fill=blue><animateTransform attributeName=transform type=translate from="100 0" to="100 40" dur=4s /></rect>
              <rect width=20 height=20 fill=blue><animateMotion path="M 140 0 V 40" dur=4s /></rect>
            </svg>
            <img src="data:image/svg+xml,{image}" style="display: block; width: 40px; height: 40px">
            """, width: 200, height: 100);
        var svg = (Dom.SvgSvgElement)context.Document.GetElementById("svg")!;
        svg.PauseAnimations();
        svg.SetCurrentTime(2);

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.Blue, screenshot.GetPixel(28, 10));
        Assert.Equal(Colors.White, screenshot.GetPixel(32, 10));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(70, 10));
        Assert.Equal(Colors.White, screenshot.GetPixel(110, 10));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(110, 30));
        Assert.Equal(Colors.White, screenshot.GetPixel(150, 10));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(150, 30));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(20, 80));

        // The painting follows the timeline
        svg.SetCurrentTime(0);
        using var first = context.TakeScreenshot();
        Assert.Equal(Colors.White, first.GetPixel(28, 10));
        Assert.Equal(Colors.Red, first.GetPixel(70, 10));
        Assert.Equal(Colors.Blue, first.GetPixel(110, 10));
    }

    [Fact]
    public void ScopedViewTransition()
    {
        // The pseudo-elements of a scoped view transition are painted above the contents of its root element (also above its
        // descendants with a z-index), with its transform, without its opacity, and they are not clipped by its overflow
        var context = _pages.Load("""
            <style>
              body { margin: 0 }
              #scope { position: relative; width: 100px; height: 60px; background: yellow; overflow: hidden; view-transition-name: none }
              #scope.updated { opacity: 0.5; transform: translateX(200px) }
              #part { width: 40px; height: 30px; background: red; view-transition-name: part }
              #part.moved { margin-left: 80px; background: lime }
              #above { position: absolute; z-index: 5; left: 0; top: 0; width: 20px; height: 20px; background: blue }
              ::view-transition-group(*) { animation-duration: 100s; animation-timing-function: steps(1, jump-start) }
              ::view-transition-old(*) { animation: none; opacity: 0 }
              ::view-transition-new(*) { animation: none; opacity: 1 }
            </style>
            <div id=scope><div id=part></div><div id=above></div></div>
            """, width: 400);
        var document = context.Document;
        var scope = document.GetElementById("scope")!;
        var pending = new TaskCompletionSource();
        var transition = scope.StartViewTransition(() =>
        {
            document.GetElementById("part")!.ClassList.Add("moved");
            scope.ClassList.Add("updated");
            return pending.Task;
        });
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        context.EventLoop.RunUntilIdle();
        Assert.False(transition.Ready.IsCompleted);

        // The rendering is paused within the root element: the frame of its old state is displayed, with its new transform
        using (var screenshot = context.TakeScreenshot())
        {
            Assert.Equal(Colors.Blue, screenshot.GetPixel(210, 10));
            Assert.Equal(Colors.Red, screenshot.GetPixel(230, 10));
            Assert.Equal(Colors.Yellow, screenshot.GetPixel(290, 10));
            Assert.Equal(Colors.White, screenshot.GetPixel(10, 10));
        }

        pending.SetResult();
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        context.EventLoop.RunUntilIdle();
        Assert.True(transition.Ready.IsCompletedSuccessfully);
        using (var screenshot = context.TakeScreenshot())
        {
            // The image of the part is opaque above the translucent root element, over the blue box, and overflows the root element
            Assert.Equal(Colors.Lime, screenshot.GetPixel(285, 10));
            Assert.Equal(Colors.Lime, screenshot.GetPixel(310, 10));
            Assert.Equal(new Rgba32(128, 128, 255), screenshot.GetPixel(210, 10));
            Assert.Equal(new Rgba32(255, 255, 128), screenshot.GetPixel(250, 50));
        }

        transition.SkipTransition();
        using (var screenshot = context.TakeScreenshot())
        {
            Assert.Equal(Colors.White, screenshot.GetPixel(310, 10));
            Assert.Equal(new Rgba32(128, 255, 128), screenshot.GetPixel(285, 10));
        }
    }

    [Fact]
    public void ViewTransition()
    {
        // The old state is rasterized by the backend when it is captured (with its ink overflow: the shadow), and painted by the
        // ::view-transition-old() pseudo-element; the captured element is not painted in the document while the transition runs
        var context = _pages.Load("""
            <style>
              #target { width: 40px; height: 30px; background: red; box-shadow: 4px 4px blue; view-transition-name: target }
              #target.moved { margin-left: 100px; background: lime; box-shadow: none }
              ::view-transition-group(*) { animation-duration: 100s }
              ::view-transition-old(*) { animation: none; opacity: 1 }
              ::view-transition-new(*) { animation: none; opacity: 0 }
            </style>
            <div id=target></div>
            """);
        var document = context.Document;
        var target = document.GetElementById("target")!;
        var transition = document.StartViewTransition(() =>
        {
            target.ClassList.Add("moved");
            return null;
        });
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        context.EventLoop.RunUntilIdle();
        Assert.True(transition.Ready.IsCompletedSuccessfully);

        using (var screenshot = context.TakeScreenshot())
        {
            Assert.Equal(Colors.Red, screenshot.GetPixel(10, 10));
            Assert.Equal(Colors.Blue, screenshot.GetPixel(42, 20));
            Assert.Equal(Colors.Blue, screenshot.GetPixel(20, 32));
            Assert.Equal(Colors.White, screenshot.GetPixel(110, 10));
            ScreenshotAssert.Matches(screenshot, "view-transition");
        }

        // The images of the new state are live: the new element is painted by ::view-transition-new()
        var style = document.CreateElement("style");
        style.TextContent = "::view-transition-old(*) { opacity: 0 } ::view-transition-new(*) { opacity: 1 } ::view-transition-group(*) { animation: none }";
        document.Head!.AppendChild(style);
        target.SetAttribute("style", "background: blue");
        using (var screenshot = context.TakeScreenshot())
        {
            Assert.Equal(Colors.White, screenshot.GetPixel(10, 10));
            Assert.Equal(Colors.Blue, screenshot.GetPixel(110, 10));
        }

        transition.SkipTransition();
        using (var screenshot = context.TakeScreenshot())
        {
            Assert.Equal(Colors.White, screenshot.GetPixel(10, 10));
            Assert.Equal(Colors.Blue, screenshot.GetPixel(110, 10));
        }
    }

    [Fact]
    public void OmitBackground_TheCanvasIsTransparent()
    {
        var context = _pages.Load("<div style='width: 20px; height: 20px; background: blue'></div><div style='width: 20px; height: 20px; background: rgba(255, 0, 0, 0.5)'></div>");

        using var screenshot = context.TakeScreenshot(new ScreenshotOptions { OmitBackground = true });
        Assert.Equal(new Rgba32(0, 0, 0, 0), screenshot.GetPixel(100, 50));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(10, 10));
        Assert.Equal(new Rgba32(255, 0, 0, 128), screenshot.GetPixel(10, 30), ColorComparer(1));

        // Without the option, the canvas is white
        using var opaque = context.TakeScreenshot();
        Assert.Equal(Colors.White, opaque.GetPixel(100, 50));
        Assert.Equal(new Rgba32(255, 128, 128), opaque.GetPixel(10, 30), ColorComparer(1));
    }

    [Fact]
    public void OmitBackground_TheBackgroundsOfTheDocumentArePainted()
    {
        // The background of the body is propagated to the canvas: it is painted (only the color below the canvas is omitted)
        var context = _pages.Load("<style>body { background: rgba(0, 0, 255, 0.5) }</style><div style='height: 10px'></div>");

        using var screenshot = context.TakeScreenshot(new ScreenshotOptions { OmitBackground = true });
        Assert.Equal(new Rgba32(0, 0, 255, 128), screenshot.GetPixel(100, 50), ColorComparer(1));
    }

    [Fact]
    public void OmitBackground_SvgDocument()
    {
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            Viewport = new ViewportOptions { Width = 100, Height = 50 },
            RenderingBackend = new ImagingRenderingBackend(),
        });
        context.Navigate("https://example.com/image.svg", _ => new DocumentResource(System.Text.Encoding.UTF8.GetBytes("""
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="50">
              <rect width="20" height="20" fill="lime"/>
              <rect x="30" width="20" height="20" fill="blue" fill-opacity="0.5"/>
            </svg>
            """)) { Headers = [new("Content-Type", "image/svg+xml")] });
        context.EventLoop.RunUntilIdle();

        using var screenshot = context.TakeScreenshot(new ScreenshotOptions { OmitBackground = true });
        Assert.Equal(Colors.Lime, screenshot.GetPixel(10, 10));
        Assert.Equal(new Rgba32(0, 0, 255, 128), screenshot.GetPixel(40, 10), ColorComparer(1));
        Assert.Equal(new Rgba32(0, 0, 0, 0), screenshot.GetPixel(80, 40));
    }

    [Fact]
    public void FullPage_PaintsTheScrollingArea()
    {
        // A 200x100 viewport, a document of 300x250 scrolled by 50px: the fixed header is painted once, where it is in the
        // document at the current scroll position
        var context = _pages.Load("""
            <div style="position: fixed; top: 0; left: 0; width: 200px; height: 10px; background: red"></div>
            <div style="width: 300px; height: 250px; background: linear-gradient(blue 0 50%, lime 50%)"></div>
            """);
        context.Document.DocumentElement!.ScrollTop = 50;

        using var screenshot = context.TakeScreenshot(new ScreenshotOptions { FullPage = true });
        Assert.Equal(300, screenshot.Width);
        Assert.Equal(250, screenshot.Height);
        Assert.Equal(Colors.Blue, screenshot.GetPixel(5, 5));
        Assert.Equal(Colors.Red, screenshot.GetPixel(5, 55));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(250, 50));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(250, 240));

        // A document smaller than the viewport is painted in the whole viewport
        var small = _pages.Load("<div style='width: 10px; height: 10px; background: blue'></div>");
        using var smallScreenshot = small.TakeScreenshot(new ScreenshotOptions { FullPage = true });
        Assert.Equal((200, 100), (smallScreenshot.Width, smallScreenshot.Height));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    public void Viewport_DrawingsOutsideOfTheViewportAreCulledWithoutChangingThePixels(double devicePixelRatio)
    {
        var context = _pages.Load(CreateDocumentOfOverflowingDrawings(), width: 400, height: 300, devicePixelRatio: devicePixelRatio);
        var document = context.Document;
        var backend = (ImagingRenderingBackend)context.Options.RenderingBackend!;
        var width = (int)Math.Round(400 * devicePixelRatio, MidpointRounding.AwayFromZero);
        var height = (int)Math.Round(300 * devicePixelRatio, MidpointRounding.AwayFromZero);
        var culled = 0;
        foreach (var (scrollLeft, scrollTop) in new[] { (0, 0), (0, 133), (37, 290), (400, 555), (650, 1010), (1000, 1777), (220, 2600), (1000, 3340) })
        {
            document.DocumentElement!.ScrollLeft = scrollLeft;
            document.DocumentElement.ScrollTop = scrollTop;
            var displayList = document.PaintScreenshot(transparentCanvas: false, fullPage: false, wholeDocument: true)!.WithTransform(DisplayMatrix.Scale(devicePixelRatio, devicePixelRatio));

            using var expected = new Image<Rgba64>(width, height);
            using var actual = new Image<Rgba64>(width, height);
            Assert.Equal(0, DisplayListRasterizer.Rasterize(backend, expected.Frames[0], displayList, RenderingColorSpace.Srgb, cull: false));
            culled += DisplayListRasterizer.Rasterize(backend, actual.Frames[0], displayList, RenderingColorSpace.Srgb);

            var expectedPixels = new Rgba64[width * height];
            var actualPixels = new Rgba64[width * height];
            expected.Frames[0].CopyPixelDataTo(expectedPixels);
            actual.Frames[0].CopyPixelDataTo(actualPixels);
            var index = expectedPixels.AsSpan().CommonPrefixLength(actualPixels);
            Assert.True(index == expectedPixels.Length, $"Scrolled to ({scrollLeft}, {scrollTop}): the pixel ({index % width}, {index / width}) differs");
        }

        // The culling did skip drawings
        Assert.True(culled > 1000, $"{culled} drawings culled");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    public void Viewport_ContentOutsideOfTheViewportIsNotPaintedWithoutChangingThePixels(double devicePixelRatio)
    {
        // The overflowing drawings, then what moves when something is scrolled and the tables, whose rows are painted together
        var html = CreateDocumentOfOverflowingDrawings() + """
            <div style="position: fixed; left: 20px; top: 250px; box-shadow: 0 -200px 5px red">Fixed</div>
            <div style="position: sticky; left: 0; top: 10px; width: 200px; background: yellow">Sticky</div>
            <div id=scroller style="overflow: scroll; width: 300px; height: 200px">
              <div style="position: sticky; top: 0; background: silver">Title</div>
              <div style="height: 500px; background: linear-gradient(red, blue)"></div>
              <div style="transform: translate(20px, -100px) rotate(20deg); width: 100px; height: 60px; background: green">Moved</div>
              <div style="height: 500px"></div>
            </div>
            <table style="border-collapse: collapse; width: 1300px">
              <thead style="background: silver"><tr><th style="position: sticky; top: 0">x<th>y<th>z
              <tbody>
            """ + string.Concat(Enumerable.Range(0, 60).Select(i => $"<tr style='background: hsl({i * 20} 80% 80%); {(i % 7 == 0 ? "position: relative; top: 9px" : "")}'><td style='border: {i % 4}px solid red'>{i}<td {(i % 5 == 0 ? "rowspan=3" : "")} style='border: 2px dashed blue'>b<td style='border: 1px solid'>c")) + "</table><div style='height: 500px'></div>";
        var context = _pages.Load(html, width: 400, height: 300, devicePixelRatio: devicePixelRatio);
        var document = context.Document;
        var scroller = document.GetElementById("scroller")!;
        var (items, wholeItems) = (0, 0);
        for (var i = 0; i < 24; i++)
        {
            document.DocumentElement!.ScrollTop = i * 230;
            document.DocumentElement.ScrollLeft = i % 5 * 170;
            scroller.ScrollTop = i % 4 * 160;

            // (the display list of the whole document replaces the one of the viewport)
            var displayList = document.PaintScreenshot(transparentCanvas: false, fullPage: false)!;
            var actual = Render(displayList);
            var wholeDisplayList = document.PaintScreenshot(transparentCanvas: false, fullPage: false, wholeDocument: true)!;
            var index = Render(wholeDisplayList).AsSpan().CommonPrefixLength(actual) / 4;
            Assert.True(index == actual.Length / 4, $"Scrolled to {document.DocumentElement.ScrollTop}: the pixel {index} differs");
            items += displayList.Items.Length;
            wholeItems += wholeDisplayList.Items.Length;
        }

        Assert.True(items * 5 < wholeItems, $"{items} items instead of {wholeItems}");

        byte[] Render(Meziantou.Framework.WebPlatform.Rendering.DisplayList displayList)
            => ImagingScreenshotExtensions.Render(document, displayList, new Meziantou.Framework.WebPlatform.Css.Layout.PhysicalRect(0, 0, 400, 300), options: null).Pixels;
    }

    [Theory]
    [InlineData("overflow: clip", "left: -60px; filter: blur(20px)")]
    [InlineData("overflow: clip", "top: -70px; filter: drop-shadow(0 70px red)")]
    [InlineData("contain: paint", "left: 230px; filter: blur(15px)")]
    [InlineData("overflow: hidden", "left: 60px; top: 110px; filter: blur(12px)")]
    [InlineData("overflow: clip; transform: rotate(10deg)", "left: -80px; filter: drop-shadow(90px 0 2px red)")]
    public void Viewport_FilterThatMovesPixelsIntoTheClipOfAnAncestor(string container, string content)
    {
        var context = _pages.Load($"<div style='margin: 20px; width: 200px; height: 100px; {container}'><div style='position: relative; width: 50px; height: 60px; background: red; {content}'></div></div>", width: 300, height: 200);
        var document = context.Document;
        var actual = Render(document.PaintScreenshot(transparentCanvas: false, fullPage: false)!);
        var expected = Render(document.PaintScreenshot(transparentCanvas: false, fullPage: false, wholeDocument: true)!);
        Assert.True(expected.AsSpan().ContainsAnyExcept(byte.MaxValue));
        Assert.Equal(expected.Length, expected.AsSpan().CommonPrefixLength(actual));

        byte[] Render(Meziantou.Framework.WebPlatform.Rendering.DisplayList displayList)
            => ImagingScreenshotExtensions.Render(document, displayList, new Meziantou.Framework.WebPlatform.Css.Layout.PhysicalRect(0, 0, 300, 200), options: null).Pixels;
    }

    [Theory]
    [InlineData(1, 97)]
    [InlineData(1.5, 301)]
    [InlineData(1, 1000)]
    public void FullPage_BandsHaveThePixelsOfTheWholeBitmap(double devicePixelRatio, int bandHeight)
    {
        var context = _pages.Load(CreateDocumentOfOverflowingDrawings(), width: 400, height: 300, devicePixelRatio: devicePixelRatio);
        var backend = (ImagingRenderingBackend)context.Options.RenderingBackend!;
        var width = (int)(400 * devicePixelRatio);
        var height = (int)(2000 * devicePixelRatio);
        var displayList = context.Document.PaintScreenshot(transparentCanvas: false, fullPage: true)!.WithTransform(DisplayMatrix.Scale(devicePixelRatio, devicePixelRatio));
        using var initial = new Image<Rgba64>(width, height, new Rgba64(10_000, 20_000, 30_000, 40_000));
        using var expected = initial.Clone();
        DisplayListRasterizer.Rasterize(backend, expected.Frames[0], displayList, RenderingColorSpace.Srgb);
        using var actual = new Image<Rgba64>(width, height);
        var nextRow = 0;
        DisplayListRasterizer.RasterizeInBands(backend, (ImageFrame<Rgba64>)initial.Frames[0], width, height, displayList, RenderingColorSpace.Srgb, (frame, frameRow, row, count) =>
        {
            Assert.Equal(nextRow, row);
            Assert.InRange(count, 1, bandHeight);
            nextRow += count;
            DisplayListRasterizer.CopyRows(frame, frameRow, (ImageFrame<Rgba64>)actual.Frames[0], row, count);
        }, bandHeight);

        Assert.Equal(height, nextRow);
        var expectedPixels = new Rgba64[width * height];
        var actualPixels = new Rgba64[width * height];
        expected.Frames[0].CopyPixelDataTo(expectedPixels);
        actual.Frames[0].CopyPixelDataTo(actualPixels);
        var index = expectedPixels.AsSpan().CommonPrefixLength(actualPixels);
        Assert.True(index == expectedPixels.Length, index == expectedPixels.Length ? "" : $"The pixel ({index % width}, {index / width}) differs: {expectedPixels[index]}, {actualPixels[index]}");
    }

    [Theory]
    [InlineData("<div class=t style='border-radius: 30px; background: teal; outline: 6px solid orange; outline-offset: 5px'></div>")]
    [InlineData("<div class=t style='border: 9px dashed purple; border-radius: 50px; opacity: 0.7'></div>")]
    [InlineData("<div class=t style='font: 40px sans-serif; -webkit-text-stroke: 2px navy'>S8g&amp;</div>")]
    [InlineData("<div class=t style='font: 40px sans-serif'><div style='opacity: 0.5'>S8g&amp;<div style='mix-blend-mode: multiply; border-radius: 40%; background: gold'>O</div></div></div>")]
    public void FullPage_BandsHaveThePixelsOfTheCurvesInPerspective(string html)
    {
        // The curves are cut into chords for their size where they are seen: in each band, as in the whole bitmap
        var context = _pages.Load("<style>.t { position: absolute; left: 40px; top: 20px; width: 120px; height: 120px; transform: perspective(80px) rotateX(60deg) rotateZ(10deg); transform-origin: top }</style>" + html, width: 240, height: 180);
        var backend = (ImagingRenderingBackend)context.Options.RenderingBackend!;
        var displayList = context.Document.PaintScreenshot(transparentCanvas: false, fullPage: false)!;
        using var expected = new Image<Rgba64>(240, 180);
        using var actual = new Image<Rgba64>(240, 180);
        DisplayListRasterizer.Rasterize(backend, expected.Frames[0], displayList, RenderingColorSpace.Srgb);
        DisplayListRasterizer.RasterizeInBands<Rgba64>(backend, source: null, 240, 180, displayList, RenderingColorSpace.Srgb, (frame, frameRow, row, count) => DisplayListRasterizer.CopyRows(frame, frameRow, (ImageFrame<Rgba64>)actual.Frames[0], row, count), maxBandHeight: 17);
        var expectedPixels = new Rgba64[240 * 180];
        var actualPixels = new Rgba64[240 * 180];
        expected.Frames[0].CopyPixelDataTo(expectedPixels);
        actual.Frames[0].CopyPixelDataTo(actualPixels);
        var index = expectedPixels.AsSpan().CommonPrefixLength(actualPixels);
        Assert.True(index == expectedPixels.Length, index == expectedPixels.Length ? "" : $"The pixel ({index % 240}, {index / 240}) differs: {expectedPixels[index]}, {actualPixels[index]}");
    }

    [Theory]
    [InlineData("0 -160px", "0 -160px")]
    [InlineData("0 -600px", "0 -600px")]
    [InlineData("0 160px", "0 -160px")]
    [InlineData("-9000px 0", "9000px 0")]
    [InlineData("70px 90px", "0 -160px")]
    public void NestedDropShadows_TakeATimeAndAMemoryThatDoNotGrowWithTheDistanceOfTheShadows(string first, string second)
    {
        // The layer of each shadow would be larger than the one it is drawn on by the offset, or its content drawn twice
        const int Depth = 24;
        var boxes = string.Concat(Enumerable.Range(0, Depth).Select(i => $"<div style='position: absolute; width: 100px; height: 32px; margin: 2px; background: rgb(10 40 40 / 70%); filter: drop-shadow({(i % 2 == 0 ? first : second)} 2px red)'>"));
        var context = _pages.Load("<!DOCTYPE html><style>body { margin: 0 }</style>" + boxes + string.Concat(Enumerable.Repeat("</div>", Depth)), width: 200, height: 180);
        using var screenshot = CpuTimeBudget.Run("Drawing nested shadows", TimeSpan.FromSeconds(30), () => context.TakeScreenshot());
        Assert.NotEqual(Colors.White, screenshot.GetPixel(50, 20));
    }

    [Fact]
    public void Filter_ATransparentChildWithoutBoundsDoesNotChangeTheShadow()
    {
        // The child crosses the plane of the viewer: its bounds are not known, but it draws nothing
        const string Style = "<!DOCTYPE html><style>body { margin: 0; perspective: 300px } div { position: absolute; will-change: transform } .f { width: 200px; height: 200px; transform: rotateY(50deg); perspective: 100px; filter: drop-shadow(20px 20px black) } .detail { top: 20px; left: 20px; width: 100px; height: 100px; background: repeating-linear-gradient(90deg, green 0 4px, white 4px 8px) } .inf { top: 0; left: 0; width: 2000px; height: 100px; background: green; transform: rotateY(70deg); opacity: 0 }</style>";
        using var expected = _pages.Load(Style + "<div class=f><div class=detail></div></div>", width: 240, height: 200).TakeScreenshot();
        using var actual = _pages.Load(Style + "<div class=f><div class=inf></div><div class=detail></div></div>", width: 240, height: 200).TakeScreenshot();
        var differences = 0;
        for (var y = 0; y < 200; y++)
        {
            for (var x = 0; x < 240; x++)
            {
                differences += expected.GetPixel(x, y) == actual.GetPixel(x, y) ? 0 : 1;
            }
        }

        Assert.Equal(0, differences);
        Assert.NotEqual(Colors.White, expected.GetPixel(100, 80));
    }

    [Fact]
    public void Filter_TheShadowsOfTheFragmentsOfAnInlineBoxAreNotCut()
    {
        // The two lines of the inline box are filtered as one group: the shadow of the second one is within its bounds
        var context = _pages.Load("<!DOCTYPE html><style>body { margin: 0; font: 20px/30px sans-serif } b { display: inline-block; width: 40px; height: 20px; background: blue }</style><span style='filter: drop-shadow(100px 0 0 lime)'><b></b><br><b></b></span>", width: 200, height: 80);
        using var screenshot = context.TakeScreenshot();
        var lines = Enumerable.Range(0, 80).Count(y => screenshot.GetPixel(120, y) == Colors.Lime);
        Assert.Equal(lines, Enumerable.Range(0, 80).Count(y => screenshot.GetPixel(20, y) == Colors.Blue));
        Assert.Equal(40, lines);
    }

    [Fact]
    public void FullPage_HigherThanTheDefaultLimitOfTheImages()
    {
        var context = _pages.Load("<body style='margin: 0'><div style='height: 39990px; background: lime'></div><div style='height: 10px; background: blue'></div>", width: 40, height: 100);
        var options = new ScreenshotOptions { FullPage = true };

        using var screenshot = context.TakeScreenshot(options);
        Assert.Equal((40, 40_000), (screenshot.Width, screenshot.Height));
        Assert.Equal(Colors.Lime, screenshot.GetPixel(10, 39_989));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(10, 39_990));
        using var copy = screenshot.Clone();
        Assert.Equal(Colors.Blue, copy.GetPixel(10, 39_999));

        using var png = Image.Load<Rgba32>(context.TakeScreenshotAsPng(options), new ImageDecodeOptions { Configuration = screenshot.Configuration });
        Assert.Equal((40, 40_000), (png.Width, png.Height));
        Assert.Equal(Colors.Blue, png.GetPixel(10, 39_995));
        Assert.NotEmpty(context.TakeScreenshotAsJpeg(options));
    }

    [Fact]
    public void FullPage_MorePixelsThanTheLimit()
    {
        var context = _pages.Load("<div style='height: 1400000px'></div>");

        var exception = Assert.Throws<ImageResourceLimitException>(() => context.TakeScreenshot(new ScreenshotOptions { FullPage = true }));
        Assert.Equal(ImageResourceLimitKind.FramePixels, exception.Kind);
    }

    [Theory]
    [InlineData("opacity: 0.99999", 10_000)]
    [InlineData("overflow: hidden; transform: translate(0)", 10_000)]
    [InlineData("filter: opacity(1)", 1000)]
    public void FullPage_NestedScopesThatNeedMoreMemoryThanTheLimit(string style, int depth)
    {
        var context = _pages.Load("<body style='margin: 0'>" + string.Concat(Enumerable.Repeat($"<div style='{style}'>", depth)) + "<div style='width: 30px; height: 100px; background: linear-gradient(blue 50px, red 50px)'></div>", width: 100, height: 100);

        using var screenshot = context.TakeScreenshot(new ScreenshotOptions { FullPage = true });
        Assert.Equal((100, 100), (screenshot.Width, screenshot.Height));
        Assert.Equal(Colors.White, screenshot.GetPixel(35, 10));
        var (top, bottom) = (screenshot.GetPixel(10, 10), screenshot.GetPixel(10, 90));
        Assert.True(top.B > top.R && bottom.R > bottom.B, $"{top}, {bottom}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public void MaxDegreeOfParallelism_InvalidValue(int value)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new ImagingRenderingBackendOptions { MaxDegreeOfParallelism = value });

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    public void MaxDegreeOfParallelism_DoesNotChangeThePixels(int maxDegreeOfParallelism)
    {
        const string LargeEffects = """
            <style>.large { position: absolute; left: 60px; width: 900px; height: 420px }</style>
            <div class=large style='top: 40px; background: linear-gradient(red, blue); border-radius: 60px; box-shadow: 0 20px 40px 10px teal, inset 0 0 50px gold'></div>
            <div class=large style='top: 500px; background: radial-gradient(gold, purple); filter: blur(9px) hue-rotate(40deg)'></div>
            <div class=large style='top: 700px; opacity: 0.6; background: orange; transform: rotate(4deg)'><div style='margin: 40px; height: 200px; background: navy; mix-blend-mode: screen'></div></div>
            <div class=large style='top: 900px; backdrop-filter: blur(6px) invert(1)'></div>
            """;
        var html = CreateDocumentOfOverflowingDrawings() + LargeEffects;
        var expected = Render(threads: 1, out var sequentialPasses);
        var actual = Render(maxDegreeOfParallelism, out var parallelPasses);
        Assert.Equal(expected.Length, expected.AsSpan().CommonPrefixLength(actual));
        Assert.Empty(sequentialPasses);
        Assert.NotEmpty(parallelPasses);
        Assert.All(parallelPasses, workers => Assert.InRange(workers, 2, maxDegreeOfParallelism));

        byte[] Render(int threads, out List<int> passes)
        {
            var observed = new List<int>();
            var context = _pages.Load(html, width: 1100, height: 1400, maxDegreeOfParallelism: threads);
            Meziantou.Framework.Imaging.Internals.EffectWorkers.TestPassObserver = observed.Add;
            try
            {
                using var screenshot = context.TakeScreenshot();
                passes = observed;
                var pixels = new byte[screenshot.Width * screenshot.Height * 4];
                screenshot.Frames[0].CopyPixelBytesTo(pixels, 0);
                return pixels;
            }
            finally
            {
                Meziantou.Framework.Imaging.Internals.EffectWorkers.TestPassObserver = null;
            }
        }
    }

    [Fact]
    public void MaxDegreeOfParallelism_AddsTheBuffersOfTheThreadsToTheMemoryLimit()
    {
        const long Limit = 512L * 1024 * 1024;
        Assert.Equal(Limit, GetLimit(threads: 1));

        // A buffer of 32768 pixels and one of a few rows for each thread, at least
        Assert.InRange(GetLimit(threads: 8) - Limit, 8 * 320 * 1024, 64L * 1024 * 1024);

        // The threads that would have nothing to draw do not count
        Assert.InRange(GetLimit(int.MaxValue) - Limit, 8 * 320 * 1024, Limit);

        // -1 is one thread per processor
        Assert.Equal(GetLimit(Environment.ProcessorCount), GetLimit(threads: -1));

        static long GetLimit(int threads)
        {
            var configuration = new ImagingRenderingBackend(new ImagingRenderingBackendOptions { MaxDegreeOfParallelism = threads }).CreateDrawingConfiguration(2000, 1000, Limit);
            Assert.Equal(threads, configuration.MaxDegreeOfParallelism);
            return configuration.Limits.MaxLiveAllocationBytes;
        }
    }

    private static string CreateDocumentOfOverflowingDrawings()
    {
        // A long and wide document whose drawings reach beyond their boxes: text overflowing its box (large, slanted, emboldened,
        // stroked, compressed, vertical, in long lines), shadows, blurs, transforms, 3D transforms, filters that move the pixels (a drop shadow
        // cast from outside of the viewport), backdrop filters, blend modes, rounded clips and dashed rounded borders
        var html = new System.Text.StringBuilder("""
            <style>
              body { width: 1400px; font: 16px/1.2 serif }
              .row { position: relative; height: 260px }
              .row > * { position: absolute; margin: 0 }
              .big { width: 60px; height: 10px; font: 90px/10px sans-serif }
              .ahem { font: bold oblique 20deg 40px/1 Ahem; color: teal; -webkit-text-stroke: 3px navy; text-shadow: 0 70px 8px green }
              .shadow { width: 80px; height: 40px; background: lime; border-radius: 12px; box-shadow: 0 150px 25px 10px rgba(0, 0, 255, 0.6) }
              .rotated { transform: rotate(35deg) scale(1.8); background: rgba(255, 128, 0, 0.5) }
              .dropped { filter: drop-shadow(0 -270px 3px red) blur(1px); background: blue; width: 40px; height: 40px }
              .tilted { transform: perspective(150px) rotateX(70deg); transform-origin: top; width: 200px; height: 200px; background: repeating-linear-gradient(45deg, gold 0 10px, purple 10px 20px) }
              .rounded { overflow: hidden; border-radius: 30px; width: 100px; height: 60px; background: pink }
              .circle { clip-path: circle(40%); width: 120px; height: 120px; background: navy; color: white }
              .ring { border: 8px dashed purple; border-radius: 20px; outline: 6px solid orange; outline-offset: 10px; width: 60px; height: 30px }
              .blend { mix-blend-mode: multiply; opacity: 0.7; background: linear-gradient(red, yellow); width: 90px; height: 90px }
              .backdrop { backdrop-filter: blur(4px) invert(1); width: 70px; height: 70px }
              .vertical { writing-mode: vertical-rl; font-size: 30px }
              .blurred { filter: blur(12px); background: green; width: 30px; height: 30px }
              .long { white-space: pre; font-style: italic; -webkit-text-stroke: 2px olive }
            </style>
            """);

        // The glyphs of a long run are culled one by one
        var longText = string.Concat(Enumerable.Repeat("Égjf Wq ", 30));
        for (var i = 0; i < 14; i++)
        {
            var x = (i * 37) % 160;
            html.Append(CultureInfo.InvariantCulture, $"""
                <div class=row>
                  <p class=big style="left: {x}px; top: {i % 3 * 20}px">Ég{i}</p>
                  <span class=ahem style="left: {x + 200}px; top: 120px">XpX</span>
                  <div class=shadow style="left: {x + 380}px; top: 60px"></div>
                  <div class=rotated style="left: {x + 520}px; top: 200px">Rotated text {i}</div>
                  <div class=dropped style="left: {x + 700}px; top: 230px"></div>
                  <div class=tilted style="left: {x + 800}px; top: 150px"></div>
                  <div class=rounded style="left: {x + 1050}px; top: 20px">Clipped text clipped text clipped text clipped text</div>
                  <div class=circle style="left: {x + 1180}px; top: 100px">Text in a circle, text in a circle</div>
                  <div class=ring style="left: {x + 30}px; top: 190px"></div>
                  <div class=blend style="left: {x + 300}px; top: 170px"></div>
                  <div class=backdrop style="left: {x + 330}px; top: 190px"></div>
                  <div class=vertical style="left: {x + 620}px; top: 0">Vertical <span style="text-combine-upright: all">2026</span></div>
                  <div class=blurred style="left: {x + 960}px; top: 245px"></div>
                  <div class=long style="left: {x}px; top: 90px">{longText}</div>
                </div>
                """);
        }

        return html.ToString();
    }

    [Fact]
    public void Clip()
    {
        var context = _pages.Load("<div style='margin-left: 20px; width: 30px; height: 30px; background: blue'></div><div style='height: 200px'></div>");

        using var screenshot = context.TakeScreenshot(new ScreenshotOptions { Clip = new ScreenshotClip(10, 5, 20, 10) });
        Assert.Equal((20, 10), (screenshot.Width, screenshot.Height));
        Assert.Equal(Colors.White, screenshot.GetPixel(5, 5));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(15, 5));

        // The clip is clipped to the viewport, or to the document with FullPage
        using var clipped = context.TakeScreenshot(new ScreenshotOptions { Clip = new ScreenshotClip(190, 90, 50, 50) });
        Assert.Equal((10, 10), (clipped.Width, clipped.Height));
        using var fullPage = context.TakeScreenshot(new ScreenshotOptions { FullPage = true, Clip = new ScreenshotClip(0, 150, 50, 200) });
        Assert.Equal((50, 80), (fullPage.Width, fullPage.Height));

        Assert.Throws<ArgumentException>("options", () => context.TakeScreenshot(new ScreenshotOptions { Clip = new ScreenshotClip(300, 0, 10, 10) }));
        Assert.Throws<ArgumentException>("options", () => context.TakeScreenshot(new ScreenshotOptions { Clip = new ScreenshotClip(0, 0, 0, 10) }));
    }

    [Fact]
    public void Jpeg()
    {
        var context = _pages.Load("<div style='width: 100px; height: 50px; background: blue'></div>");

        var jpeg = context.TakeScreenshotAsJpeg(new ScreenshotOptions { Quality = 90, OmitBackground = true });
        Assert.Equal((byte)0xFF, jpeg[0]);
        Assert.Equal((byte)0xD8, jpeg[1]);
        using var decoded = Image.Load<Rgba32>(jpeg);
        Assert.Equal((200, 100), (decoded.Width, decoded.Height));

        // The JPEG images are opaque: the canvas is white, even when its background is omitted
        Assert.Equal(Colors.White, decoded.GetPixel(150, 80), ColorComparer(4));
        Assert.Equal(Colors.Blue, decoded.GetPixel(50, 25), ColorComparer(8));

        var element = context.Document.Body!.FirstElementChild!.TakeScreenshotAsJpeg();
        using var decodedElement = Image.Load<Rgba32>(element);
        Assert.Equal((100, 50), (decodedElement.Width, decodedElement.Height));

        Assert.Throws<ArgumentException>("options", () => context.TakeScreenshotAsJpeg(new ScreenshotOptions { Quality = 101 }));
    }

    [Fact]
    public void IsMobile_TheScreenshotIsTheVisualViewport()
    {
        // A 100x50 mobile viewport at a device pixel ratio of 2: the page without viewport meta element is laid out in a layout
        // viewport of 980px and scaled down to fit the device; the screenshot is the viewport of the device
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            Viewport = new ViewportOptions { Width = 100, Height = 50, DevicePixelRatio = 2, IsMobile = true },
            RenderingBackend = new ImagingRenderingBackend(),
        });
        context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0 }</style><div style='width: 490px; height: 245px; background: blue'></div>");
        context.EventLoop.RunUntilIdle();

        using var screenshot = context.TakeScreenshot();
        Assert.Equal((200, 100), (screenshot.Width, screenshot.Height));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(10, 10));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(98, 23));
        Assert.Equal(Colors.White, screenshot.GetPixel(102, 27));
    }

    [Fact]
    public void PinchZoom_TheScreenshotIsTheMagnifiedVisualViewport()
    {
        // The 200x100 viewport zoomed 2x around (150, 50): the screenshot shows the area (75, 25)-(175, 75) of the layout
        // viewport, magnified, at the size of the viewport
        var context = _pages.Load("""
            <style>body { margin: 0 } div { position: absolute; width: 10px; height: 10px }</style>
            <div style="left: 75px; top: 25px; background: red"></div>
            <div style="left: 165px; top: 65px; background: blue"></div>
            <div style="left: 60px; top: 10px; background: lime"></div>
            """);

        Assert.True(context.Input.Pinch(150, 50, 2));

        using var screenshot = context.TakeScreenshot();
        Assert.Equal((200, 100), (screenshot.Width, screenshot.Height));
        Assert.Equal(Colors.Red, screenshot.GetPixel(0, 0));
        Assert.Equal(Colors.Red, screenshot.GetPixel(19, 19));
        Assert.Equal(Colors.White, screenshot.GetPixel(21, 21));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(199, 99));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(180, 80));
        Assert.Equal(Colors.White, screenshot.GetPixel(178, 78));

        // A full page screenshot is not zoomed
        using var fullPage = context.TakeScreenshot(new ScreenshotOptions { FullPage = true });
        Assert.Equal((200, 100), (fullPage.Width, fullPage.Height));
        Assert.Equal(Colors.Lime, fullPage.GetPixel(65, 15));
    }

    [Fact]
    public async Task ConcurrentPages_TheLoadsCompleteInTheTasksOfTheEventLoopOfEachPage()
    {
        // Each page is rendered on its own thread, which has a synchronization context (as the threads of a UI framework or of
        // the "aggressive" parallel algorithm of xUnit). The images are loaded asynchronously: their responses must be
        // processed in the tasks of the event loop of the page, on its thread, not on a thread-pool thread while the page is
        // styled and painted.
        var pages = new Task<int>[4];
        for (var i = 0; i < pages.Length; i++)
        {
            var width = 200 + (i * 50);
            pages[i] = Task.Factory.StartNew(
                () =>
                {
                    var previous = SynchronizationContext.Current;
                    SynchronizationContext.SetSynchronizationContext(new ThreadSynchronizationContext());
                    try
                    {
                        return RenderPageWithAsynchronousImages(width);
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(previous);
                    }
                },
                TestContext.Current.CancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        var loadsOnOtherThreads = await Task.WhenAll(pages);
        Assert.All(loadsOnOtherThreads, count => Assert.Equal(0, count));
    }

    /// <summary>Renders a page whose images are loaded asynchronously, and returns the number of load events fired on another thread.</summary>
    private static int RenderPageWithAsynchronousImages(double width)
    {
        const int ImageCount = 20;
        var thread = Environment.CurrentManagedThreadId;
        var png = TestPages.CreatePng(1, 1, Colors.Lime);
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            Viewport = new ViewportOptions { Width = width, Height = 100 },
            RenderingBackend = new ImagingRenderingBackend(),
            DocumentLoader = new DelayedImageLoader(png),
        });

        var html = new System.Text.StringBuilder("<!DOCTYPE html><style>body { margin: 0 } div p img { width: 20px; height: 20px; vertical-align: top } div > p { margin: 0 }</style><div><p>");
        for (var i = 0; i < ImageCount; i++)
        {
            html.Append(System.Globalization.CultureInfo.InvariantCulture, $"<img src='/{i}.png'>");
        }

        html.Append("</p></div>");
        context.Navigate("https://example.com/", _ => html.ToString());

        var loads = 0;
        var loadsOnOtherThreads = 0;
        foreach (var image in context.Document.QuerySelectorAll<HtmlImageElement>("img"))
        {
            image.AddEventListener("load", _ =>
            {
                Interlocked.Increment(ref loads);
                if (Environment.CurrentManagedThreadId != thread)
                {
                    Interlocked.Increment(ref loadsOnOtherThreads);
                }
            });
        }

        // The event loop is run on the thread of the page until the images are loaded
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (Volatile.Read(ref loads) < ImageCount && timeout.Elapsed < TimeSpan.FromSeconds(60))
        {
            context.EventLoop.RunUntilIdle();
            Thread.Sleep(1);
        }

        context.EventLoop.RunUntilIdle();
        Assert.Equal(ImageCount, Volatile.Read(ref loads));
        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.Lime, screenshot.GetPixel(10, 10));
        return Volatile.Read(ref loadsOnOtherThreads);
    }

    /// <summary>A synchronization context that is not the default one: the runtime does not run the continuations inline on its thread.</summary>
    private sealed class ThreadSynchronizationContext : SynchronizationContext
    {
        public override SynchronizationContext CreateCopy() => new ThreadSynchronizationContext();
    }

    /// <summary>A loader whose responses complete asynchronously, on a thread-pool thread.</summary>
    private sealed class DelayedImageLoader(byte[] png) : DocumentLoader
    {
        public override async ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            return new DocumentResource(png) { Headers = [new("Content-Type", "image/png")] };
        }
    }

    private static Func<Rgba32, Rgba32, bool> ColorComparer(int tolerance) => (a, b) => Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance && Math.Abs(a.A - b.A) <= tolerance;

    /// <summary>Returns the sum of the darkness of the pixels of an area.</summary>
    private static int CountInk(byte[] pixels, int width, int left, int right, int top, int bottom)
    {
        var ink = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                ink += 255 - pixels[((y * width) + x) * 4];
            }
        }

        return ink;
    }

    [Fact]
    public async Task DelegatedInkTrail()
    {
        var context = _pages.Load("<div id=area style='position: absolute; left: 10px; top: 10px; width: 100px; height: 60px'></div>");
        var area = context.Document.GetElementById("area")!;
        var presenter = await context.Window.Navigator.Ink.RequestPresenter(new InkPresenterParam { PresentationArea = area });
        var style = new InkTrailStyle { Color = "lime", Diameter = 6 };
        var started = false;
        area.AddEventListener("pointermove", e =>
        {
            if (!started)
            {
                presenter.UpdateInkTrailStartPoint((PointerEvent)e, style);
                started = true;
            }
        });

        var pen = context.Input.CreatePointer("pen");
        pen.Move(20, 30);
        pen.Move(80, 30);
        pen.Move(150, 30);

        // The trail goes from the start point through the later positions of the pen, clipped to the presentation area
        using (var screenshot = context.TakeScreenshot())
        {
            Assert.Equal(Colors.White, screenshot.GetPixel(15, 30));
            Assert.Equal(Colors.Lime, screenshot.GetPixel(20, 30));
            Assert.Equal(Colors.Lime, screenshot.GetPixel(50, 31));
            Assert.Equal(Colors.Lime, screenshot.GetPixel(105, 30));
            Assert.Equal(Colors.White, screenshot.GetPixel(115, 30));
            Assert.Equal(Colors.White, screenshot.GetPixel(50, 36));
        }

        // The trail is removed after the next animation frame
        for (var i = 0; i < 2; i++)
        {
            context.Window.RequestAnimationFrame(_ => { });
            _pages.Clock.Advance(TimeSpan.FromMilliseconds(17));
            context.EventLoop.RunUntilIdle();
        }

        using (var screenshot = context.TakeScreenshot())
        {
            Assert.Equal(Colors.White, screenshot.GetPixel(50, 30));
        }
    }

    [Fact]
    public async Task DelegatedInkTrail_InfiniteDiameter_CoversThePresentationArea()
    {
        var context = _pages.Load("<div id=area style='position: absolute; left: 10px; top: 0; width: 100px; height: 100px'></div>");
        var area = context.Document.GetElementById("area")!;
        var presenter = await context.Window.Navigator.Ink.RequestPresenter(new InkPresenterParam { PresentationArea = area });
        var style = new InkTrailStyle { Color = "blue", Diameter = double.PositiveInfinity };
        area.AddEventListener("pointermove", e => presenter.UpdateInkTrailStartPoint((PointerEvent)e, style), new AddEventListenerOptions { Once = true });

        // A short trail in a corner covers the opposite corner too
        var pen = context.Input.CreatePointer("pen");
        pen.Move(11, 1);
        pen.Move(12, 1);

        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.Blue, screenshot.GetPixel(10, 0));
        Assert.Equal(Colors.Blue, screenshot.GetPixel(109, 99));
        Assert.Equal(Colors.White, screenshot.GetPixel(9, 50));
        Assert.Equal(Colors.White, screenshot.GetPixel(110, 50));
    }
}
