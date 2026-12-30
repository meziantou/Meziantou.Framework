using System.Globalization;
using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.JavaScript;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.Imaging;

#pragma warning disable CA5394 // The drawings need a reproducible sequence, not cryptographic randomness

namespace Meziantou.Framework.WebPlatform.Imaging.Tests;

/// <summary>The canvas 2D context (#379) with the Imaging backend: the drawing, the pixels, the text, the serialization, the painting.</summary>
public sealed class CanvasTests : IDisposable
{
    private readonly TestPages _pages = new();

    public void Dispose() => _pages.Dispose();

    private (BrowsingContext Context, HtmlCanvasElement Canvas, CanvasRenderingContext2D Context2D) Create(int width = 100, int height = 50, CanvasRenderingContext2DSettings? settings = null, RenderingBackendKind backend = RenderingBackendKind.Imaging)
    {
        var context = _pages.Load($"<canvas id=c width={width} height={height}></canvas>", backend: backend);
        var canvas = (HtmlCanvasElement)context.Document!.GetElementById("c")!;
        var context2D = (CanvasRenderingContext2D)canvas.GetContext("2d", settings)!;
        return (context, canvas, context2D);
    }

    private static byte[] GetPixel(CanvasRenderingContext2DBase context, int x, int y) => context.GetImageData(x, y, 1, 1).Data.ToArray();

    [Fact]
    public void GetContext_WithoutBackend_ReturnsNull()
    {
        var context = _pages.Load("<canvas id=c></canvas>", backend: RenderingBackendKind.None);
        var canvas = (HtmlCanvasElement)context.Document!.GetElementById("c")!;
        Assert.Null(canvas.GetContext("2d"));

        // The bitmap renderer does not need a backend, and the canvas can still be serialized
        Assert.IsType<ImageBitmapRenderingContext>(canvas.GetContext("bitmaprenderer"));
        Assert.StartsWith("data:image/png;base64,", canvas.ToDataUrl(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CanvasColorType.Unorm8)]
    [InlineData(CanvasColorType.Float16)]
    public void MaxDegreeOfParallelism_DoesNotChangeThePixels(CanvasColorType colorType)
    {
        var expected = Draw(maxDegreeOfParallelism: 1);
        var actual = Draw(maxDegreeOfParallelism: 4);
        Assert.Equal(expected.Length, expected.AsSpan().CommonPrefixLength(actual));

        byte[] Draw(int maxDegreeOfParallelism)
        {
            var page = _pages.Load("<canvas id=c width=800 height=600></canvas>", maxDegreeOfParallelism: maxDegreeOfParallelism);
            var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
            var context = (CanvasRenderingContext2D)canvas.GetContext("2d", new CanvasRenderingContext2DSettings { ColorType = colorType })!;
            context.FillStyle = "rgba(200, 30, 90, 0.7)";
            context.FillRect(10.5, 10.5, 700, 500);
            context.Filter = "blur(8px)";
            context.FillStyle = "teal";
            context.FillRect(100, 80, 600, 400);
            context.Filter = "none";
            context.ShadowColor = "navy";
            context.ShadowBlur = 20;
            context.BeginPath();
            context.Arc(400, 300, 260, 0, 6);
            context.Fill();
            return context.GetImageData(0, 0, 800, 600).Data.ToArray();
        }
    }

    [Fact]
    public void Gradient_ChangedBetweenTwoPaints()
    {
        var (_, _, context) = Create(200);
        var gradient = context.CreateLinearGradient(0, 0, 100, 0);
        gradient.AddColorStop(0, "rgb(255, 0, 0)");
        context.FillStyle = gradient;
        context.FillRect(0, 0, 100, 10);
        context.FillRect(0, 10, 100, 10);
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 99, 5));
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 99, 15));

        gradient.AddColorStop(1, "rgb(0, 0, 255)");
        context.FillRect(0, 0, 100, 10);
        Assert.Equal([1, 0, 254, 255], GetPixel(context, 99, 5));
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 99, 15));
        var middle = GetPixel(context, 50, 5);
#pragma warning disable WEBPLATEXP0019 // The interpolation methods of the gradients are experimental
        gradient.ColorInterpolationMethod = "oklch";
        context.FillRect(0, 0, 100, 10);
        var polar = GetPixel(context, 50, 5);
        Assert.NotEqual(middle, polar);
        gradient.HueInterpolationMethod = "longer";
#pragma warning restore WEBPLATEXP0019
        context.FillRect(0, 0, 100, 10);
        Assert.NotEqual(polar, GetPixel(context, 50, 5));
    }

    [Fact]
    public void GetContext_ReturnsTheSameContext()
    {
        var (_, canvas, context) = Create();
        Assert.Same(context, canvas.GetContext("2d"));
        Assert.Null(canvas.GetContext("bitmaprenderer"));
        Assert.Same(canvas, context.Canvas);
        Assert.True(context.GetContextAttributes().Alpha);
    }

    [Fact]
    public void Float16_PutGetPreservesHalfBitsAndDirtyRectangles()
    {
        var (_, canvas, context) = Create(3, 2, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 });
        Assert.Equal(CanvasColorType.Float16, context.GetContextAttributes().ColorType);
        Assert.Same(context, canvas.GetContext("2d", new CanvasRenderingContext2DSettings()));

        var settings = new ImageDataSettings { PixelFormat = ImageDataPixelFormat.RgbaFloat16 };
        var input = new ImageData(2, 1, settings);
        Half[] values = [(Half)0.1234, Half.Epsilon, (Half)1.5, Half.One, (Half)(-0.25), (Half)0.501, (Half)0.0001, (Half)0.333];
        var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        bytes.CopyTo(input.Data.Span);
        context.PutImageData(input, 0, 0);
        Assert.Equal(input.Data.ToArray(), context.GetImageData(0, 0, 2, 1, settings).Data.ToArray());
        Assert.Equal(ImageDataPixelFormat.RgbaUnorm8, context.GetImageData(0, 0, 1, 1).PixelFormat);
        Assert.Equal([31, 0, 255, 255], GetPixel(context, 0, 0));

        context.PutImageData(input, 1, 1, 1, 0, 1, 1);
        var output = context.GetImageData(-1, 1, 4, 1, settings);
        Assert.Equal(new byte[24], output.Data.Span[..24].ToArray());
        Assert.Equal(input.Data.Span[8..].ToArray(), output.Data.Span[24..].ToArray());

        canvas.Width = 3;
        Assert.Equal(CanvasColorType.Float16, context.GetContextAttributes().ColorType);
        Assert.Equal(new byte[8], context.GetImageData(0, 0, 1, 1, settings).Data.ToArray());
    }

    [Fact]
    public void Float16_DrawAndSnapshotPreserveMoreThanEightBits()
    {
        var (_, canvas, context) = Create(2, 1, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 });
        var settings = new ImageDataSettings { PixelFormat = ImageDataPixelFormat.RgbaFloat16 };
        var input = new ImageData(1, 1, settings);
        Half[] values = [(Half)0.1234, (Half)0.501, (Half)0.333, Half.One];
        var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        bytes.CopyTo(input.Data.Span);
        context.PutImageData(input, 0, 0);
        context.DrawImage(canvas, 1, 0);
        Assert.Equal(input.Data.ToArray(), context.GetImageData(1, 0, 1, 1, settings).Data.ToArray());

        // The shadow, cast out of the canvas, does not round the components of the image
        context.ShadowColor = "#000";
        context.ShadowOffsetX = 10;
        context.DrawImage(canvas, 1, 0);
        Assert.Equal(input.Data.ToArray(), context.GetImageData(1, 0, 1, 1, settings).Data.ToArray());
        context.ShadowOffsetX = 0;

        context.FillStyle = "rgba(255, 0, 0, 0.5)";
        context.FillRect(0, 0, 1, 1);
        var output = context.GetImageData(0, 0, 1, 1, settings);
        var actual = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(output.Data.Span));
        Assert.InRange((double)actual[0], 0.561, 0.563);
        Assert.InRange((double)actual[1], 0.250, 0.251);
        Assert.Equal(Half.One, actual[3]);
        context.ClearRect(1, 0, 1, 1);
        Assert.Equal(new byte[8], context.GetImageData(1, 0, 1, 1, settings).Data.ToArray());
    }

    [Fact]
    public async Task Float16_ImageBitmapsPreserveFormatAcrossCropResizeAndTransfer()
    {
        var (browsingContext, canvas, context) = Create(2, 1, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 });
        var settings = new ImageDataSettings { PixelFormat = ImageDataPixelFormat.RgbaFloat16 };
        var input = new ImageData(1, 1, settings);
        Half[] values = [(Half)0.1234, (Half)0.501, (Half)0.333, Half.One];
        var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        bytes.CopyTo(input.Data.Span);
        var task = canvas.OwnerDocument!.DefaultView!.CreateImageBitmap(input, new ImageBitmapOptions { ResizeWidth = 2, ResizeQuality = ResizeQuality.Pixelated });
        browsingContext.EventLoop.RunUntilIdle();
        var bitmap = await task;
        Assert.Equal(ImageDataPixelFormat.RgbaFloat16, bitmap.Bitmap!.PixelFormat);
        Assert.Equal(input.Data.ToArray(), bitmap.Bitmap.PixelBytes.AsSpan(8, 8).ToArray());
        context.DrawImage(bitmap, 0, 0);
        Assert.Equal(input.Data.ToArray(), context.GetImageData(1, 0, 1, 1, settings).Data.ToArray());

        var croppedTask = canvas.OwnerDocument.DefaultView.CreateImageBitmap(canvas, 1, 0, 1, 1);
        browsingContext.EventLoop.RunUntilIdle();
        var cropped = await croppedTask;
        Assert.Equal(input.Data.ToArray(), cropped.Bitmap!.PixelBytes);

        var formatted = ImageBitmapFactory.Format(cropped.Bitmap, null, new ImageBitmapOptions { ResizeWidth = 2, ResizeQuality = ResizeQuality.High, ImageOrientation = ImageBitmapOrientation.FlipY })!;
        Assert.Equal(input.Data.ToArray(), formatted.PixelBytes.AsSpan(8, 8).ToArray());

        var sourceCanvas = (HtmlCanvasElement)canvas.OwnerDocument.CreateElement("canvas");
        sourceCanvas.Width = 1;
        sourceCanvas.Height = 1;
        var offscreen = sourceCanvas.TransferControlToOffscreen();
        var offscreenContext = (OffscreenCanvasRenderingContext2D)offscreen.GetContext(OffscreenRenderingContextId.TwoD, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 })!;
        offscreenContext.PutImageData(input, 0, 0);
        var transferred = offscreen.TransferToImageBitmap();
        Assert.Equal(input.Data.ToArray(), transferred.Bitmap!.PixelBytes);
        context.DrawImage(transferred, 0, 0);
        Assert.Equal(input.Data.ToArray(), context.GetImageData(0, 0, 1, 1, settings).Data.ToArray());
        Assert.Equal(new byte[8], offscreenContext.GetImageData(0, 0, 1, 1, settings).Data.ToArray());
    }

    [Fact]
    public void Float16_WideGamutPaintAndReadbackDoNotClipColors()
    {
        var (_, _, context) = Create(1, 1, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 });
        context.FillStyle = "color(display-p3 1 0 0)";
        context.FillRect(0, 0, 1, 1);
        var output = context.GetImageData(0, 0, 1, 1, new ImageDataSettings { ColorSpace = PredefinedColorSpace.DisplayP3, PixelFormat = ImageDataPixelFormat.RgbaFloat16 });
        var values = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(output.Data.Span));
        Assert.InRange((double)values[0], 0.999, 1.001);
        Assert.InRange((double)values[1], -0.001, 0.001);
        Assert.InRange((double)values[2], -0.001, 0.001);
    }

    [Fact]
    public void Float16_ImagesAndPatternsCanBeDrawnOnUnorm8Canvases()
    {
        var (_, targetCanvas, target) = Create(2, 1);
        var canvas = (HtmlCanvasElement)targetCanvas.OwnerDocument!.CreateElement("canvas");
        canvas.Width = 1;
        canvas.Height = 1;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d", new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 })!;
        var input = new ImageData(1, 1, new ImageDataSettings { PixelFormat = ImageDataPixelFormat.RgbaFloat16 });
        Half[] values = [(Half)2, (Half)(-1), (Half)0.501, Half.One];
        var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        bytes.CopyTo(input.Data.Span);
        context.PutImageData(input, 0, 0);

        target.DrawImage(canvas, 0, 0);
        target.FillStyle = target.CreatePattern(canvas, "repeat")!;
        target.FillRect(1, 0, 1, 1);
        Assert.Equal([255, 0, 128, 255], GetPixel(target, 0, 0));
        Assert.Equal([255, 0, 128, 255], GetPixel(target, 1, 0));
        Assert.Equal(CanvasColorType.Unorm8, target.GetContextAttributes().ColorType);
    }

    private static double[] ReadLinearPixel(CanvasRenderingContext2DBase context, int x)
    {
        var output = context.GetImageData(x, 0, 1, 1, new ImageDataSettings { ColorSpace = PredefinedColorSpace.SrgbLinear, PixelFormat = ImageDataPixelFormat.RgbaFloat16 });
        return [.. unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(output.Data.Span)).ToArray().Select(value => (double)value)];
    }

    [Theory]
    [InlineData("image/png", PredefinedColorSpace.Srgb)]
    [InlineData("image/jpeg", PredefinedColorSpace.Srgb)]
    [InlineData("image/webp", PredefinedColorSpace.Srgb)]
    [InlineData("image/png", PredefinedColorSpace.DisplayP3)]
    [InlineData("image/jpeg", PredefinedColorSpace.DisplayP3)]
    [InlineData("image/webp", PredefinedColorSpace.DisplayP3)]
    public async Task ToneMapping_ExtendedIsEncodedInHighDynamicRange(string type, PredefinedColorSpace colorSpace)
    {
        var (browsingContext, canvas, context) = Create(32, 1, new CanvasRenderingContext2DSettings { ColorSpace = colorSpace, ColorType = CanvasColorType.Float16, ToneMapping = new CanvasToneMapping { Mode = CanvasToneMappingMode.Extended } });
        context.FillStyle = "color(srgb-linear 16 16 16)";
        context.FillRect(0, 0, 16, 1);
        context.FillStyle = "color(srgb-linear 4 0.25 0.5)";
        context.FillRect(16, 0, 16, 1);

        var file = Convert.FromBase64String(canvas.ToDataUrl(type, 1)[$"data:{type};base64,".Length..]);
        Assert.True(file.AsSpan().IndexOf(type switch { "image/png" => (ReadOnlySpan<byte>)[(byte)'c', (byte)'I', (byte)'C', (byte)'P', colorSpace == PredefinedColorSpace.Srgb ? (byte)9 : (byte)12, 16, 0, 1], "image/jpeg" => "MPF\0"u8, _ => "ICCP"u8 }) > 0);
        var bitmapTask = canvas.OwnerDocument!.DefaultView!.CreateImageBitmap(new Blob([file]));
        browsingContext.EventLoop.RunUntilIdle();
        var bitmap = await bitmapTask;

        // A half-float canvas draws the high dynamic range colors, also the ones of a part of the bitmap
        var (_, _, target) = Create(32, 1, new CanvasRenderingContext2DSettings { ColorSpace = PredefinedColorSpace.SrgbLinear, ColorType = CanvasColorType.Float16 });
        target.DrawImage(bitmap, 0, 0);
        var tolerance = type == "image/png" ? 0.01 : 0.04;
        var white = ReadLinearPixel(target, 4);
        Assert.All(white[..3], value => Assert.InRange(value, 16 * (1 - tolerance), 16 * (1 + tolerance)));
        var color = ReadLinearPixel(target, 28);
        Assert.InRange(color[0], 4 * (1 - tolerance), 4 * (1 + tolerance));
        Assert.InRange(color[1], 0.25 - tolerance, 0.25 + tolerance);
        Assert.InRange(color[2], 0.5 - tolerance, 0.5 + tolerance);
        var cropped = ImageBitmapFactory.Format(bitmap.Bitmap!, (16, 0, 16, 1), new ImageBitmapOptions())!;
        Assert.NotNull(cropped.HdrRendition);
        Assert.Equal((16, 1), (cropped.HdrRendition.Width, cropped.HdrRendition.Height));

        // An 8-bit canvas draws the colors of the standard dynamic range
        var (_, _, narrow) = Create(32, 1);
        narrow.DrawImage(bitmap, 0, 0);
        var pixel = GetPixel(narrow, 4, 0);
        Assert.All(pixel, value => Assert.InRange(value, 250, 255));
    }

    [Fact]
    public void ToneMapping_OnlyTheHighlightsOfAnExtendedFloat16CanvasAreEncodedInHighDynamicRange()
    {
        var extended = new CanvasToneMapping { Mode = CanvasToneMappingMode.Extended };
        CanvasRenderingContext2DSettings[] settings =
        [
            new() { ColorType = CanvasColorType.Float16 },
            new() { ToneMapping = extended },
            new() { ColorType = CanvasColorType.Float16, ToneMapping = extended },
        ];
        for (var i = 0; i < settings.Length; i++)
        {
            foreach (var type in (string[])["image/png", "image/jpeg", "image/webp"])
            {
                var (_, canvas, context) = Create(1, 1, settings[i]);
                Assert.Equal(settings[i].ToneMapping.Mode, context.GetContextAttributes().ToneMapping.Mode);
                context.FillStyle = i == 2 ? "white" : "color(srgb-linear 16 16 16)";
                context.FillRect(0, 0, 1, 1);
                var file = Convert.FromBase64String(canvas.ToDataUrl(type)[$"data:{type};base64,".Length..]);
                Assert.True(file.AsSpan().IndexOf(type switch { "image/png" => "cICP"u8, "image/jpeg" => "MPF\0"u8, _ => "ICCP"u8 }) < 0);
            }
        }
    }

    [Fact]
    public void ToneMapping_ExtendedWithoutImageEncoderIsAPngImage()
    {
        // The library encodes the PNG images itself: the colors outside of sRGB are kept too, in BT.2020
        var halves = new[] { (Half)2, (Half)(-0.1), (Half)0.5, (Half)0.25 };
        var bitmap = new BitmapPixels(1, 1, unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(halves.AsSpan())).ToArray(), pixelFormat: ImageDataPixelFormat.RgbaFloat16);
        var file = CanvasContexts.Serialize(bitmap, "image/webp", quality: null, backend: null, CanvasToneMappingMode.Extended);
        Assert.NotNull(file);
        Assert.Equal("image/png", file.Value.MimeType);

        using var image = Image.Load<Rgba64>(file.Value.Data);
        Assert.Equal((9, 16), (image.Metadata.Cicp!.ColorPrimaries, image.Metadata.Cicp.TransferCharacteristics));
        Assert.Equal(16384, image.Frames[0][0, 0].A);

        // The light levels: the red component of the color in BT.2020, 2 being 4.95 whites of 203 cd/m²
        Assert.InRange(image.Metadata.ContentLightLevel!.MaxContentLightLevel, 630, 645);
        Assert.Equal(image.Metadata.ContentLightLevel.MaxContentLightLevel, image.Metadata.ContentLightLevel.MaxPictureAverageLightLevel);
        using var decoded = new ImagingRenderingBackend().DecodeImage(file.Value.Data, mimeType: null, applyOrientation: true);
        var pixels = new byte[8];
        decoded!.GetHdrRendition()!.ReadPixels(pixels, ImageDataPixelFormat.RgbaFloat16);
        var actual = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(pixels.AsSpan()));
        for (var i = 0; i < 4; i++)
        {
            Assert.InRange((double)actual[i], (double)halves[i] - 0.005, (double)halves[i] + 0.005);
        }
    }

    [Fact]
    public async Task Float16_PngImageBitmapRoundTripPreservesAGrayscaleRamp()
    {
        var (browsingContext, canvas, context) = Create(1024, 1, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 });
        for (var i = 0; i < 1024; i++)
        {
            var value = i / 1023.0;
            context.FillStyle = FormattableString.Invariant($"color(srgb {value} {value} {value})");
            context.FillRect(i, 0, 1, 1);
        }

        var png = Convert.FromBase64String(canvas.ToDataUrl()["data:image/png;base64,".Length..]);
        var bitmapTask = canvas.OwnerDocument!.DefaultView!.CreateImageBitmap(new Blob([png]));
        browsingContext.EventLoop.RunUntilIdle();
        var bitmap = await bitmapTask;
        Assert.Equal(ImageDataPixelFormat.RgbaFloat16, bitmap.Bitmap!.PixelFormat);
        context.ClearRect(0, 0, 1024, 1);
        context.DrawImage(bitmap, 0, 0);
        var output = context.GetImageData(0, 0, 1024, 1, new ImageDataSettings { PixelFormat = ImageDataPixelFormat.RgbaFloat16 });
        var samples = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(output.Data.Span));
        var distinct = new HashSet<Half>();
        for (var i = 0; i < samples.Length; i += 4)
        {
            distinct.Add(samples[i]);
        }

        Assert.True(distinct.Count > 1000, $"The PNG round trip retained only {distinct.Count} distinct grayscale samples.");
    }

    [Theory]
    [InlineData(ImageSmoothingQuality.Low)]
    [InlineData(ImageSmoothingQuality.Medium)]
    [InlineData(ImageSmoothingQuality.High)]
    public void Float16_DrawImagePreservesHighlightsAndSubnormalSamples(ImageSmoothingQuality quality)
    {
        var (_, canvas, context) = Create(2, 1, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 });
        var input = new ImageData(1, 1, new ImageDataSettings { PixelFormat = ImageDataPixelFormat.RgbaFloat16 });
        Half[] values = [(Half)2, (Half)(-1), Half.Epsilon, Half.One];
        var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        bytes.CopyTo(input.Data.Span);
        context.PutImageData(input, 0, 0);
        context.ImageSmoothingQuality = quality;
        context.DrawImage(canvas, 0, 0, 1, 1, 1, 0, 1, 1);
        Assert.Equal(input.Data.ToArray(), context.GetImageData(1, 0, 1, 1, new ImageDataSettings { PixelFormat = ImageDataPixelFormat.RgbaFloat16 }).Data.ToArray());
    }

    [Fact]
    public void Float16_PngSerializationUsesSixteenBitSamples()
    {
        var (_, canvas, context) = Create(1, 1, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 });
        var input = new ImageData(1, 1, new ImageDataSettings { PixelFormat = ImageDataPixelFormat.RgbaFloat16 });
        Half[] values = [(Half)0.1234, (Half)0.501, (Half)0.333, Half.One];
        var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        bytes.CopyTo(input.Data.Span);
        context.PutImageData(input, 0, 0);
        var png = Convert.FromBase64String(canvas.ToDataUrl()["data:image/png;base64,".Length..]);
        Assert.Equal(16, png[24]);
        using var image = Image.Load<Rgba64>(png);
        var pixels = new Rgba64[1];
        image.Frames[0].CopyPixelDataTo(pixels);
        Assert.InRange(pixels[0].R / 65535.0, (double)values[0] - (1.0 / 65535), (double)values[0] + (1.0 / 65535));
        Assert.Equal(ushort.MaxValue, pixels[0].A);
    }

    [Fact]
    public void Float16_OpaqueCanvasPreservesColorPrecision()
    {
        var (_, _, context) = Create(1, 1, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16, Alpha = false });
        var settings = new ImageDataSettings { PixelFormat = ImageDataPixelFormat.RgbaFloat16 };
        Assert.False(context.GetContextAttributes().Alpha);
        var input = new ImageData(1, 1, settings);
        Half[] values = [(Half)0.1234, (Half)0.501, (Half)0.333, (Half)0.5];
        var bytes = unsafe(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        bytes.CopyTo(input.Data.Span);
        context.PutImageData(input, 0, 0);
        var output = context.GetImageData(0, 0, 1, 1, settings);
        var actual = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(output.Data.Span));
        Assert.Equal((Half)((float)values[0] * 0.5f), actual[0]);
        Assert.Equal(Half.One, actual[3]);
        context.Reset();
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 0, 0));
    }

    [Fact]
    public void FillRect_GetImageData()
    {
        var (_, _, context) = Create();
        context.FillStyle = "#f00";
        Assert.Equal("#ff0000", context.FillStyle);
        context.FillRect(0, 0, 50, 50);
        context.FillStyle = "rgba(0, 255, 0, 0.5)";
        Assert.Equal("rgba(0, 255, 0, 0.5)", context.FillStyle);
        context.FillRect(50, 0, 50, 50);

        Assert.Equal([255, 0, 0, 255], GetPixel(context, 25, 25));
        Assert.Equal([0, 255, 0, 128], GetPixel(context, 75, 25));

        // The pixels outside of the canvas are transparent black
        var data = context.GetImageData(-1, 0, 2, 1);
        Assert.Equal([0, 0, 0, 0, 255, 0, 0, 255], data.Data.ToArray());

        context.ClearRect(0, 0, 10, 10);
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 5, 5));
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => context.GetImageData(0, 0, 0, 1)).Name);
    }

    [Fact]
    public void Paths_FillStrokeAndClip()
    {
        var (_, _, context) = Create();

        // A full circle (an end angle 2π after the start angle) clips the next drawing
        context.Arc(50, 25, 20, 0, 2 * Math.PI);
        Assert.True(context.IsPointInPath(50, 25));
        Assert.False(context.IsPointInPath(5, 5));
        context.Clip();
        context.FillStyle = "#00f";
        context.FillRect(0, 0, 100, 50);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 50, 25));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 5, 5));

        // The stroke is in the coordinates of the current transformation matrix
        var (_, _, other) = Create();
        other.Scale(2, 2);
        other.LineWidth = 4;
        other.BeginPath();
        other.MoveTo(0, 10);
        other.LineTo(50, 10);
        other.Stroke();
        Assert.True(other.IsPointInStroke(50, 23));
        Assert.False(other.IsPointInStroke(50, 30));
        Assert.Equal([0, 0, 0, 255], GetPixel(other, 50, 20));
        Assert.Equal([0, 0, 0, 0], GetPixel(other, 50, 30));

        var path = new Path2D("M 0 0 L 100 0 L 100 50 Z");
        other.ResetTransform();
        Assert.True(other.IsPointInPath(path, 90, 10, CanvasFillRule.EvenOdd));
        Assert.False(other.IsPointInPath(path, 10, 40));
    }

    [Fact(Timeout = 60_000)]
    public async Task Paths_IsPointInStroke_TinyDashesAreSolid()
    {
        await Task.Yield();
        var (_, _, context) = Create();

        // A dash too short for the length of the path gives too many dashes: the stroke is not dashed, as in Chromium
        context.LineWidth = 10;
        context.SetLineDash([1e-300, 1e-300]);
        context.MoveTo(0, 20);
        context.LineTo(100, 20);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.True(context.IsPointInStroke(50.5, 23));
        Assert.False(context.IsPointInStroke(50.5, 26));

        // A pattern with fewer dashes is still dashed
        context.SetLineDash([10, 10]);
        Assert.True(context.IsPointInStroke(5, 23));
        Assert.False(context.IsPointInStroke(15, 23));
    }

    [Fact]
    public void Paths_Stroke_TooManyDashesAreSolid()
    {
        var (_, _, context) = Create();

        // A pattern much shorter than the path (most of it outside the canvas) gives more than 1 million dashes: the stroke is
        // not dashed, as in Chromium. Dashed, a tenth of each pixel of the line would be covered.
        context.LineWidth = 10;
        context.SetLineDash([0.001, 0.009]);
        context.MoveTo(0, 25);
        context.LineTo(100, 25);
        context.LineTo(100, 100_000);
        context.Stroke();
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 50, 25));

        // A pattern with fewer dashes is still dashed
        context.ClearRect(0, 0, 100, 50);
        context.SetLineDash([10, 10]);
        context.Stroke();
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 5, 25));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 15, 25));
    }

    [Fact]
    public void Styles_GradientsPatternsAndShadows()
    {
        var (_, _, context) = Create();
        var gradient = context.CreateLinearGradient(0, 0, 100, 0);
        gradient.AddColorStop(0, "#f00");
        gradient.AddColorStop(1, "#00f");
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => gradient.AddColorStop(0.5, "not a color")).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => gradient.AddColorStop(2, "red")).Name);
        context.FillStyle = gradient;
        Assert.Same(gradient, context.FillStyle);
        context.FillRect(0, 0, 100, 50);
        var pixel = GetPixel(context, 50, 25);
        Assert.InRange(pixel[0], 120, 135);
        Assert.InRange(pixel[2], 120, 135);

        // A pattern of another canvas (of the same document: the same backend), and a shadow offset by 50px (not affected by the transform)
        var sourceCanvas = (HtmlCanvasElement)context.Canvas.OwnerDocument!.CreateElement("canvas");
        sourceCanvas.Width = 10;
        sourceCanvas.Height = 10;
        var source = (CanvasRenderingContext2D)sourceCanvas.GetContext("2d")!;
        source.FillStyle = "#0f0";
        source.FillRect(0, 0, 10, 10);
        var target = (CanvasRenderingContext2D)((HtmlCanvasElement)context.Canvas.OwnerDocument.CreateElement("canvas")).GetContext("2d")!;
        target.FillStyle = target.CreatePattern(sourceCanvas, "repeat")!;
        target.ShadowColor = "#00f";
        target.ShadowOffsetX = 50;
        target.Scale(0.5, 1);
        target.FillRect(0, 0, 100, 20);
        Assert.Equal([0, 255, 0, 255], GetPixel(target, 25, 10));
        Assert.Equal([0, 0, 255, 255], GetPixel(target, 75, 10));
        Assert.Equal([0, 0, 0, 0], GetPixel(target, 25, 40));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.25)]
    public void Clip_SuccessiveClipsAreRecordedOnce(double offset)
    {
        const int Count = 2000;
        var (_, _, context) = Create();
        for (var i = 0; i < Count; i++)
        {
            context.BeginPath();
            context.Rect(offset, 0, 90, 40);
            context.Clip();
            context.FillRect(0, 0, 5, 5);
        }

        // The operations of a drawing do not repeat the paths of the previous clips
        Assert.InRange(context.Bitmap.Builder.Count, Count, 10 * Count);
        if (offset == 0)
        {
            // The clip of the next frames does not grow with the number of clips
            Assert.Equal([0, 0, 0, 255], GetPixel(context, 2, 2));
            context.FillRect(0, 0, 100, 50);
            Assert.InRange(context.Bitmap.Builder.Count, 1, 10);
            Assert.Equal([0, 0, 0, 255], GetPixel(context, 89, 39));
            Assert.Equal([0, 0, 0, 0], GetPixel(context, 90, 39));
        }
    }

    [Fact]
    public void Clip_SharedClipsDrawTheSamePixels()
    {
        // The expected clips are not rectangles for the canvas (a rectangle with a vertex in the middle of a side), and each drawing
        // is rasterized on its own
        var random = new Random(42);
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var (_, _, context) = Create(24, 20);
            var (_, _, expected) = Create(24, 20);
            for (var i = 0; i < 12; i++)
            {
                var action = random.Next(9);
                var (x, y, right, bottom) = (GetCoordinate(8), GetCoordinate(6), 24 - GetCoordinate(8), 20 - GetCoordinate(6));
                var color = $"rgba({random.Next(256)}, {random.Next(256)}, {random.Next(256)}, 0.6)";
                var operation = random.Next(4) == 0 ? "copy" : "source-over";
                foreach (var target in new[] { context, expected })
                {
                    switch (action)
                    {
                        case 0:
                            target.Save();
                            break;

                        case 1:
                            target.Restore();
                            break;

                        case 2 or 3 or 4:
                            target.BeginPath();
                            target.MoveTo(x, y);
                            if (target == expected)
                            {
                                target.LineTo((x + right) / 2, y);
                            }

                            target.LineTo(right, y);
                            target.LineTo(right, bottom);
                            target.LineTo(x, bottom);
                            target.ClosePath();
                            target.Clip();
                            break;

                        case 5:
                            target.BeginPath();
                            target.Arc(12, 10, 6 + (x / 2), 0, 7);
                            target.Clip();
                            break;

                        case 6:
                            target.ClearRect(x, y, 10, 10);
                            break;

                        case 7:
                            target.BeginPath();
                            target.Rect(x, y, right - x, bottom - y);
                            if (target == expected)
                            {
                                target.LineTo(right, y);
                            }

                            target.Clip();
                            break;

                        default:
                            target.GlobalCompositeOperation = operation;
                            target.FillStyle = color;
                            target.FillRect(0, 0, 24, 20);
                            break;
                    }
                }

                _ = GetPixel(expected, 0, 0);
            }

            Assert.Equal(expected.GetImageData(0, 0, 24, 20).Data.ToArray(), context.GetImageData(0, 0, 24, 20).Data.ToArray());
        }

        double GetCoordinate(int max) => random.Next(3) == 0 ? random.NextDouble() * max : random.Next(max);
    }

    [Fact]
    public void Compositing_CopyClearsTheClipRegion()
    {
        var (_, _, context) = Create();
        context.FillStyle = "#f00";
        context.FillRect(0, 0, 100, 50);
        context.GlobalCompositeOperation = "copy";
        context.GlobalCompositeOperation = "not an operator";
        Assert.Equal("copy", context.GlobalCompositeOperation);
        context.FillStyle = "#0f0";
        context.FillRect(0, 0, 50, 50);
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 25, 25));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 75, 25));
    }

    [Fact]
    public void TextClusters_PositionsWithAlignmentAndBaseline()
    {
#pragma warning disable WEBPLATEXP0024
        var (_, _, context) = Create(200, 50);
        context.Font = "20px Ahem";
        context.TextBaseline = CanvasTextBaseline.Top;
        var metrics = context.MeasureText("ABC");
        var clusters = metrics.GetTextClusters();
        Assert.Equal(3, clusters.Count);
        Assert.Equal(20, clusters[1].X);
        Assert.Equal(0, clusters[1].Y);
        Assert.Equal(CanvasTextAlign.Start, clusters[1].Align);

        // The options give the alignment point and the baseline of the clusters
        var centered = metrics.GetTextClusters(1, 2, new TextClusterOptions { Align = CanvasTextAlign.Center, Baseline = CanvasTextBaseline.Alphabetic });
        Assert.Single(centered);
        Assert.Equal(30, centered[0].X);
        Assert.Equal(16, centered[0].Y);

        // The cluster is drawn with the font of the measurement, at the point plus its position
        context.Font = "40px serif";
        context.FillTextCluster(clusters[1], 10, 0);
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 40, 10));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 25, 10));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 55, 10));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 40, 25));

        // The options replace the position, the alignment and the baseline of the cluster
        context.FillTextCluster(clusters[0], 100, 40, new TextClusterOptions { Align = CanvasTextAlign.Right, Baseline = CanvasTextBaseline.Bottom, X = 0, Y = 0 });
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 90, 30));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 105, 30));
#pragma warning restore WEBPLATEXP0024
    }

    [Fact]
    public void TextClusters_SelectionCaretAndBoundingBox()
    {
#pragma warning disable WEBPLATEXP0024
        var (_, _, context) = Create(200, 50);
        context.Font = "20px Ahem";
        context.TextAlign = CanvasTextAlign.Right;
        var metrics = context.MeasureText("ABC");

        Assert.Equal(0u, metrics.GetIndexFromOffset(-100));
        Assert.Equal(1u, metrics.GetIndexFromOffset(-45));
        Assert.Equal(1u, metrics.GetIndexFromOffset(-40));
        Assert.Equal(3u, metrics.GetIndexFromOffset(10));

        var rects = metrics.GetSelectionRects(1, 3);
        Assert.Single(rects);
        Assert.Equal(-40, rects[0].X);
        Assert.Equal(40, rects[0].Width);
        Assert.Equal(-16, rects[0].Y);
        Assert.Equal(20, rects[0].Height);

        // A collapsed range is the caret position of its end
        var caret = metrics.GetSelectionRects(2, 1);
        Assert.Single(caret);
        Assert.Equal(-40, caret[0].X);
        Assert.Equal(0, caret[0].Width);

        var box = metrics.GetActualBoundingBox(0, 1);
        Assert.Equal(-60, box.X);
        Assert.Equal(20, box.Width);
        Assert.Equal(-16, box.Y);
        Assert.Equal(20, box.Height);

        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => metrics.GetTextClusters(3, 3)).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => metrics.GetActualBoundingBox(0, 4)).Name);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => metrics.GetSelectionRects(4, 0)).Name);
        Assert.Single(metrics.GetSelectionRects(3, 3));
#pragma warning restore WEBPLATEXP0024
    }

    [Fact]
    public void TextClusters_RightToLeftAndLigatures()
    {
#pragma warning disable WEBPLATEXP0024
        var (_, _, context) = Create(200, 50);
        context.Font = "20px Ahem";
        context.Direction = CanvasDirection.Rtl;
        context.TextAlign = CanvasTextAlign.Left;
        var metrics = context.MeasureText("\u202EABC");

        // The first character of a right-to-left text is on the right (the override has no width)
        var clusters = metrics.GetTextClusters();
        Assert.Equal(4, clusters.Count);
        Assert.Equal(1u, clusters[1].Start);
        Assert.Equal(40, clusters[1].X);
        Assert.Equal(0, clusters[3].X);
        Assert.Equal(1u, metrics.GetIndexFromOffset(59));
        Assert.Equal(2u, metrics.GetIndexFromOffset(45));
        Assert.Equal(4u, metrics.GetIndexFromOffset(-1));

        // A zero-width joiner extends the cluster of the character before it, a null character is not drawn
        var joined = context.MeasureText("A\u200DB\0C").GetTextClusters();
        Assert.Equal(3, joined.Count);
        Assert.Equal(0u, joined[0].Start);
        Assert.Equal(2u, joined[0].End);
        Assert.Equal(4u, joined[1].End);
#pragma warning restore WEBPLATEXP0024
    }

    [Fact]
    public void ShapedText_GlyphRunsAndMetrics()
    {
#pragma warning disable WEBPLATEXP0025
        var (_, _, context) = Create(200, 50);
        context.Font = "20px Ahem";
        context.TextBaseline = CanvasTextBaseline.Top;
        var shaped = context.ShapeText("AB\u202ECD");
        Assert.Equal(80, shaped.Width);

        // The glyph runs are the bidi runs, from left to right
        var runs = shaped.GlyphRuns();
        Assert.Equal(2, runs.Count);
        Assert.Equal(0u, runs[0].Start);
        Assert.Equal(2u, runs[0].End);
        Assert.Equal(2u, runs[1].Start);
        Assert.Equal(5u, runs[1].End);
        Assert.Equal(40, runs[1].X);
        Assert.Equal(40, runs[1].Width);
        Assert.Equal(40, runs[1].GetTextMetrics().Width);

        Assert.Equal(80, shaped.PositionToAdvance(3));
        Assert.Equal(60, shaped.PositionToAdvance(4));
        Assert.Equal(4u, shaped.AdvanceToPosition(61));
        Assert.Equal(2, shaped.SelectionRects(1, 4).Count);
        Assert.Equal(20, shaped.ActualBoundingBox(1, 2).X);
        Assert.Equal("IndexSizeError", Assert.Throws<DomException>(() => shaped.PositionToAdvance(6)).Name);

        // The runs are drawn with the font of the shaping, at the alignment point of the shaped text
        context.Font = "40px serif";
        context.FillGlyphRun(runs[1], 10, 0);
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 55, 10));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 45, 10));
        context.StrokeGlyphRuns([runs[0]], 100, 0);
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 150, 10));
        Assert.NotEqual([0, 0, 0, 0], GetPixel(context, 100, 10));
#pragma warning restore WEBPLATEXP0025
    }

    [Fact]
    public void ShapedText_ClosingControlIsAtTheStartOfTheNextCharacter()
    {
#pragma warning disable WEBPLATEXP0025
        var (_, _, context) = Create(200, 50);
        context.Font = "20px Ahem";
        var shaped = context.ShapeText("A\u202EB\u202CC");
        Assert.Equal(60, shaped.Width);

        // The closing control is in the run of C, at its left edge: the runs do not overlap
        var runs = shaped.GlyphRuns();
        Assert.Equal(60, runs.Sum(run => run.Width));
        var last = runs[^1];
        Assert.Equal(3u, last.Start);
        Assert.Equal(5u, last.End);
        Assert.Equal(40, last.X);
        Assert.Equal(20, last.Width);

        // Selecting the closing control and C does not select B
        var rect = Assert.Single(shaped.SelectionRects(3, 5));
        Assert.Equal(40, rect.X);
        Assert.Equal(20, rect.Width);
#pragma warning restore WEBPLATEXP0025
    }

    [Fact]
    public void ShapedText_NegativeLetterSpacing()
    {
#pragma warning disable WEBPLATEXP0025
        var (_, _, context) = Create(200, 50);
        context.Font = "20px Ahem";
        context.LetterSpacing = "-30px";
        var shaped = context.ShapeText("ABC");

        // Each character advances by -10px: the caret positions go from right to left
        Assert.Equal(-10, shaped.PositionToAdvance(1));
        Assert.Equal(-20, shaped.PositionToAdvance(2));
        Assert.Equal(1u, shaped.AdvanceToPosition(-10));
        Assert.Equal(2u, shaped.AdvanceToPosition(-19));
        Assert.Equal(0u, shaped.AdvanceToPosition(-4));
        Assert.Equal(0u, shaped.AdvanceToPosition(5));
        Assert.Equal(3u, shaped.AdvanceToPosition(-100));

        // A cluster expanded into several glyphs (the synthesized small capitals of a sharp s) starts at its pen position
        context.Font = "small-caps 20px Ahem";
        var expanded = context.ShapeText("x\u00DF");
        Assert.Equal(0, expanded.PositionToAdvance(0));
        Assert.Equal(expanded.Width, expanded.PositionToAdvance(2));
        Assert.True(expanded.PositionToAdvance(1) > expanded.PositionToAdvance(2));
#pragma warning restore WEBPLATEXP0025
    }

    [Fact]
    public void ShapedText_NullCharactersHaveTheCaretOfTheNextCharacter()
    {
#pragma warning disable WEBPLATEXP0025
        var (_, _, context) = Create(200, 50);
        context.Font = "20px Ahem";
        var shaped = context.ShapeText("\0AB\0C");
        Assert.Equal(60, shaped.Width);
        Assert.Equal(0, shaped.PositionToAdvance(0));
        Assert.Equal(20, shaped.PositionToAdvance(2));
        Assert.Equal(40, shaped.PositionToAdvance(4));
        Assert.Equal(60, shaped.PositionToAdvance(5));
        Assert.Equal(0, Assert.Single(shaped.SelectionRects(0, 0)).X);
#pragma warning restore WEBPLATEXP0025
    }

    [Fact]
    public void StrokeText_TextOfTheGlyphsIsNotRepeated()
    {
        // The glyphs of a stroked text are stroked one by one: the text (e.g. of a PDF) is on the first one only
        var (_, _, context) = Create(200, 50);
        context.Font = "20px Ahem";
        context.StrokeText("ABC", 10, 30);
        var glyphs = context.Bitmap.TakeRecording().Items.ToArray().OfType<Meziantou.Framework.WebPlatform.Rendering.DrawGlyphsItem>().ToList();
        Assert.Equal(3, glyphs.Count);
        Assert.Equal("ABC", string.Concat(glyphs.Select(item => item.Run.Text)));
    }

    [Fact]
    public void ShapedText_LigatureCarets()
    {
#pragma warning disable WEBPLATEXP0025
        // ShapingTest.ttf has a ligature f_i of 13px at 20px, with a caret position at 6px (GDEF)
        var (browsingContext, _, context) = Create(200, 50);
        var face = new Meziantou.Framework.WebPlatform.Css.Om.FontFace("Test", System.IO.File.ReadAllBytes(Path.Combine(TestPaths.Root, "tests", "Meziantou.Framework.WebPlatform.Tests", "Css", "Fonts", "Resources", "ShapingTest.ttf")));
        browsingContext.Document!.Fonts.Add(face);
        browsingContext.EventLoop.RunUntilIdle();
        context.Font = "20px Test";

        var shaped = context.ShapeText("fi");
        Assert.Equal(13, shaped.Width, 1e-9);
        var cluster = Assert.Single(shaped.GlyphClusters());
        Assert.Equal(2u, cluster.End);

        // The caret positions inside the ligature are the ones of the font
        Assert.Equal(6, shaped.PositionToAdvance(1), 1e-9);
        Assert.Equal(1u, shaped.AdvanceToPosition(6.5));
        Assert.Equal(0u, shaped.AdvanceToPosition(2));
        Assert.Equal(2u, shaped.AdvanceToPosition(12));
        Assert.Equal(6, Assert.Single(shaped.SelectionRects(0, 1)).Width, 1e-9);
        Assert.Equal(7, Assert.Single(shaped.SelectionRects(1, 2)).Width, 1e-9);
#pragma warning restore WEBPLATEXP0025
    }

    [Fact]
    public void ShapedText_GlyphRunsAreOneDrawingOperation()
    {
#pragma warning disable WEBPLATEXP0025
        var (_, _, context) = Create(100, 50);
        context.Font = "20px Ahem";
        context.TextBaseline = CanvasTextBaseline.Top;
        var shaped = context.ShapeText("ABC");
        context.FillStyle = "#f00";
        context.FillRect(0, 0, 100, 50);

        // With the copy operator, the clusters drawn together do not erase each other
        context.GlobalCompositeOperation = "copy";
        context.FillStyle = "#0f0";
        context.FillGlyphRuns(shaped.GlyphClusters(), 0, 0);
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 10, 10));
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 50, 10));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 70, 10));
#pragma warning restore WEBPLATEXP0025
    }

    [Fact]
    public void Text_MeasureAndFill()
    {
        var (_, _, context) = Create();
        Assert.Equal("10px sans-serif", context.Font);
        context.Font = "italic bold 20px/3 Ahem, serif";
        Assert.Equal("italic bold 20px Ahem, serif", context.Font);
        context.Font = "inherit";
        Assert.Equal("italic bold 20px Ahem, serif", context.Font);

        // The glyphs of Ahem are 1em squares with a 0.8em ascent
        context.Font = "20px Ahem";
        var metrics = context.MeasureText("AB");
        Assert.Equal(40, metrics.Width);
        Assert.Equal(16, metrics.FontBoundingBoxAscent);
        Assert.Equal(4, metrics.FontBoundingBoxDescent);
        Assert.Equal(16, metrics.ActualBoundingBoxAscent);
        Assert.Equal(0, metrics.ActualBoundingBoxLeft);
        Assert.Equal(40, metrics.ActualBoundingBoxRight);

        context.LetterSpacing = "1EM";
        Assert.Equal("1em", context.LetterSpacing);
        Assert.Equal(80, context.MeasureText("AB").Width);
        context.LetterSpacing = "0px";

        context.TextBaseline = CanvasTextBaseline.Top;
        context.TextAlign = CanvasTextAlign.Center;
        context.FillText("AB", 50, 0);
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 45, 10));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 25, 10));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 45, 30));
    }

    [Theory]
    [InlineData(2560, 1440, 8)]
    [InlineData(1200, 900, 12)]
    public void Filter_GraphThatKeepsManyResultsOnALargeCanvasIsDrawn(int width, int height, int count)
    {
        var (_, canvas, context) = Create(width, height);
        var blurs = string.Concat(Enumerable.Range(0, count).Select(i => $"<feGaussianBlur in=SourceGraphic stdDeviation=1 result=r{i} />"));
        var merge = "<feMerge>" + string.Concat(Enumerable.Range(0, count).Select(i => $"<feMergeNode in=r{i} />")) + "</feMerge>";
        canvas.OwnerDocument!.Body!.InsertAdjacentHtml("beforeend", $"<svg><filter id=f>{blurs}{merge}</filter></svg>");
        context.Filter = "url(#f)";
        context.FillStyle = "#00f";
        context.FillRect(100, 100, width - 200, height - 200);
        context.Filter = "none";
        context.FillStyle = "#f00";
        context.FillRect(0, 0, 50, 50);

        // The drawings that are rasterized with the filtered one are drawn too
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 10, 10));
        Assert.Equal([0, 0, 255, 255], GetPixel(context, width / 2, height / 2));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, width - 10, height - 10));
    }

    [Theory]
    [InlineData("currentcolor", true)]
    [InlineData("color-mix(in srgb, currentcolor 99%, transparent)", true)]
    [InlineData("red", false)]
    public void Filter_CurrentColorTaintsTheCanvas(string color, bool tainted)
    {
        // The color may be the one of a visited link: the pixels of the canvas must not reveal it
        var (_, canvas, context) = Create();
        canvas.OwnerDocument!.Body!.InsertAdjacentHtml("beforeend", $"<svg><filter id=f><feFlood flood-color='{color}'/></filter></svg>");
        context.Filter = "url(#f)";
        Assert.NotEmpty(canvas.ToDataUrl());
        context.FillRect(0, 0, 10, 10);
        if (tainted)
        {
            Assert.Equal("SecurityError", Assert.Throws<DomException>(() => canvas.ToDataUrl()).Name);
        }
        else
        {
            Assert.NotEmpty(canvas.ToDataUrl());
        }
    }

    [Fact]
    public void DrawImage_TaintsTheCanvasWithCrossOriginImages()
    {
        var (_, canvas, context) = Create();
        var sourceCanvas = (HtmlCanvasElement)canvas.OwnerDocument!.CreateElement("canvas");
        sourceCanvas.Width = 10;
        sourceCanvas.Height = 10;
        var source = (CanvasRenderingContext2D)sourceCanvas.GetContext("2d")!;
        source.FillStyle = "#00f";
        source.FillRect(0, 0, 10, 10);
        context.DrawImage(sourceCanvas, 0, 0, 20, 20);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 15, 15));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 25, 25));

        // A bitmap that is not origin-clean taints the canvas: its pixels can no longer be read
        var tainted = new ImageBitmap(new BitmapPixels(1, 1, [255, 0, 0, 255], originClean: false));
        context.DrawImage(tainted, 50, 0);
        Assert.Equal("SecurityError", Assert.Throws<DomException>(() => context.GetImageData(0, 0, 1, 1)).Name);
        Assert.Equal("SecurityError", Assert.Throws<DomException>(() => canvas.ToDataUrl()).Name);

        // Resizing the canvas resets the bitmap and the origin-clean flag
        canvas.Width = 20;
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 15, 15));
    }

    [Fact]
    public async Task SvgImages_AreDrawnAsVectors()
    {
        // A 10x10 SVG image: a lime left half and a blue right half; an image without natural size
        _pages.Resources["/a.svg"] = ("<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='5' height='10' fill='lime'/><rect x='5' width='5' height='10' fill='blue'/></svg>"u8.ToArray(), "image/svg+xml");
        _pages.Resources["/nosize.svg"] = ("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 2 1'><rect width='2' height='1' fill='lime'/></svg>"u8.ToArray(), "image/svg+xml");
        var browsingContext = _pages.Load("<canvas id=c width=100 height=50></canvas><img id=a src='/a.svg'><img id=b src='/nosize.svg'><svg><image id=i href='/a.svg'/><image id=broken href='/missing.png'/></svg>");
        var document = browsingContext.Document!;
        var canvas = (HtmlCanvasElement)document.GetElementById("c")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;

        // Drawn at its natural size, and scaled as vectors (the edge between the halves stays sharp)
        context.DrawImage(document.GetElementById("a")!, 0, 0);
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 2, 5));
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 7, 5));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 12, 5));
        context.DrawImage(document.GetElementById("a")!, 5, 0, 5, 10, 20, 0, 40, 40);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 20, 20));
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 59, 39));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 61, 20));

        // An image without natural dimensions has the concrete object size of its aspect ratio in the canvas (100x50)
        context.ClearRect(0, 0, 100, 50);
        context.DrawImage(document.GetElementById("b")!, 0, 0);
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 99, 49));

        // An SVG image element draws its image; a broken one throws
        context.ClearRect(0, 0, 100, 50);
        context.DrawImage(document.GetElementById("i")!, 0, 0);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 7, 5));
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => context.CreatePattern(document.GetElementById("broken")!, "repeat")).Name);

        // A pattern rasterizes the image at its natural size
        context.FillStyle = context.CreatePattern(document.GetElementById("a")!, "repeat")!;
        context.FillRect(0, 0, 100, 50);
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 12, 5));
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 17, 45));

        // createImageBitmap renders the image at the output size; an image without natural dimensions needs the resize options
        var window = document.DefaultView!;
        var bitmap = window.CreateImageBitmap(document.GetElementById("a")!, new ImageBitmapOptions { ResizeWidth = 40, ResizeHeight = 20 });
        var withoutSize = window.CreateImageBitmap(document.GetElementById("b")!);
        browsingContext.EventLoop.RunUntilIdle();
        var result = await bitmap;
        Assert.Equal((40u, 20u), (result.Width, result.Height));
        Assert.Equal([0, 255, 0, 255], result.Bitmap!.Rgba.AsSpan(19 * 4, 4).ToArray());
        Assert.Equal([0, 0, 255, 255], result.Bitmap!.Rgba.AsSpan(20 * 4, 4).ToArray());
        Assert.Equal("InvalidStateError", Assert.IsType<DomException>(withoutSize.Exception?.InnerException).Name);
    }

    [Fact]
    public void SvgImages_AreDrawnOverTheirShadowWithTheGlobalAlpha()
    {
        _pages.Resources["/a.svg"] = ("<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10' fill='lime'/></svg>"u8.ToArray(), "image/svg+xml");
        var browsingContext = _pages.Load("<canvas id=c width=40 height=20></canvas><img id=a src='/a.svg'>");
        var document = browsingContext.Document!;
        var canvas = (HtmlCanvasElement)document.GetElementById("c")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;

        // The image is drawn with the global alpha over its shadow, and the drawings after it are not inside the shadow
        context.GlobalAlpha = 0.5;
        context.ShadowColor = "#00f";
        context.ShadowOffsetX = 10;
        context.DrawImage(document.GetElementById("a")!, 0, 0);
        context.ShadowColor = "transparent";
        context.GlobalAlpha = 1;
        context.FillStyle = "#f00";
        context.FillRect(30, 0, 10, 10);

        Assert.Equal([0, 255, 0, 128], GetPixel(context, 5, 5));
        Assert.Equal([0, 0, 255, 128], GetPixel(context, 15, 5));
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 35, 5));
    }

    [Fact]
    public void SvgImages_AreDrawnInTheColorSpaceOfTheCanvas()
    {
        // A solid fill on the left, and a CSS gradient of an XHTML element of a foreignObject on the right
        _pages.Resources["/p3.svg"] = ("""
            <svg xmlns='http://www.w3.org/2000/svg' width='4' height='2'>
              <rect width='2' height='2' style='fill: color(display-p3 1 0 0)'/>
              <foreignObject x='2' width='2' height='2'><div xmlns='http://www.w3.org/1999/xhtml' style='width: 2px; height: 2px; background: linear-gradient(color(display-p3 1 0 0), color(display-p3 1 0 0))'></div></foreignObject>
            </svg>
            """u8.ToArray(), "image/svg+xml");
        var browsingContext = _pages.Load("<canvas id=c width=4 height=2></canvas><img id=a src='/p3.svg'>");
        var document = browsingContext.Document!;
        var image = document.GetElementById("a")!;

        // The red of Display P3 is kept on a Display P3 canvas (html/canvas/element/manual/wide-gamut-canvas/canvas-display-p3-drawImage.https.html),
        // and drawing the image again on an sRGB canvas clips it to sRGB, as the colors of the documents
        var (_, _, p3) = Create(4, 2, new CanvasRenderingContext2DSettings { ColorSpace = PredefinedColorSpace.DisplayP3 });
        p3.DrawImage(image, 0, 0);
        var srgb = (CanvasRenderingContext2D)((HtmlCanvasElement)document.GetElementById("c")!).GetContext("2d")!;
        srgb.DrawImage(image, 0, 0);
        foreach (var x in new[] { 1, 3 })
        {
            var pixel = GetPixel(p3, x, 1);
            Assert.InRange(pixel[0], 254, 255);
            Assert.InRange(pixel[1], 0, 1);
            Assert.InRange(pixel[2], 0, 1);

            pixel = GetPixel(srgb, x, 1);
            Assert.Equal(255, pixel[0]);
            Assert.InRange(pixel[1], 0, 1);
        }

        // A canvas of half floats keeps the solid color outside of sRGB (the stops of the gradients have 16-bit components in
        // the drawing API)
        var (_, _, half) = Create(4, 2, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 });
        half.DrawImage(image, 0, 0);
        var halfPixel = half.GetImageData(1, 1, 1, 1, new ImageDataSettings { ColorSpace = PredefinedColorSpace.DisplayP3 }).Data.ToArray();
        Assert.InRange(halfPixel[0], 254, 255);
        Assert.InRange(halfPixel[1], 0, 1);
    }

    [Fact]
    public void DrawImage_ShadowIsCompositedWithTheImageAsInChromium()
    {
        var (_, canvas, context) = Create(40, 40);
        var document = canvas.OwnerDocument!;
        var sourceCanvas = (HtmlCanvasElement)document.CreateElement("canvas");
        sourceCanvas.Width = 40;
        sourceCanvas.Height = 40;
        var source = (CanvasRenderingContext2D)sourceCanvas.GetContext("2d")!;
        source.FillStyle = "rgba(255, 255, 0, 0.8)";
        source.FillRect(10, 10, 20, 20);

        var transparentCanvas = (HtmlCanvasElement)document.CreateElement("canvas");
        transparentCanvas.Width = 40;
        transparentCanvas.Height = 40;
        var transparent = (CanvasRenderingContext2D)transparentCanvas.GetContext("2d")!;
        transparent.ShadowColor = "rgba(200, 100, 50, 0.5)";
        transparent.ShadowOffsetX = 0.0001;
        transparent.DrawImage(sourceCanvas, 0, 0);

        // The translucent image over its shadow is one image of 8-bit premultiplied components (an alpha of 224.4 rounded to
        // 224), as in Chromium, which draws the shadow of an image through a filter
        Assert.Equal([250, 241, 5, 224], GetPixel(transparent, 20, 20));

        // Composited once over the purple, it gives a blue of 4 + 128 x 31/255 = 19.56, rounded to 20, and a red of 220 + 128 x
        // 31/255 = 235.56, rounded to 236, as in Chromium
        context.FillStyle = "purple";
        context.FillRect(0, 0, 40, 40);
        context.ShadowColor = "rgba(200, 100, 50, 0.5)";
        context.ShadowOffsetX = 0.0001;
        context.DrawImage(sourceCanvas, 0, 0);
        Assert.Equal([236, 212, 20, 255], GetPixel(context, 20, 20));

        // The shadow of a filled rectangle is composited before the rectangle, as the drawing model describes
        var (_, _, rectangle) = Create(40, 40);
        rectangle.FillStyle = "purple";
        rectangle.FillRect(0, 0, 40, 40);
        rectangle.ShadowColor = "rgba(200, 100, 50, 0.5)";
        rectangle.ShadowOffsetX = 0.0001;
        rectangle.FillStyle = "rgba(255, 255, 0, 0.8)";
        rectangle.FillRect(10, 10, 20, 20);
        Assert.Equal([235, 212, 19, 255], GetPixel(rectangle, 20, 20));

        // With another operator, the shadow of an image is composited before the image, as the shadow of the other shapes
        var atopCanvas = (HtmlCanvasElement)document.CreateElement("canvas");
        atopCanvas.Width = 40;
        atopCanvas.Height = 40;
        var atop = (CanvasRenderingContext2D)atopCanvas.GetContext("2d")!;
        atop.FillStyle = "purple";
        atop.FillRect(0, 0, 40, 40);
        atop.GlobalCompositeOperation = "source-atop";
        atop.ShadowColor = "rgba(200, 100, 50, 0.5)";
        atop.ShadowOffsetX = 0.0001;
        atop.DrawImage(sourceCanvas, 0, 0);
        Assert.Equal([235, 212, 19, 255], GetPixel(atop, 20, 20));
    }

    [Theory]
    [InlineData(CanvasColorType.Unorm8)]
    [InlineData(CanvasColorType.Float16)]
    public void Canvas_WiderThanTheDefaultLimitOfTheImages(CanvasColorType colorType)
    {
        const int Width = 33_000;
        var page = _pages.Load($"<canvas id=c width={Width} height=2 style='display: block; margin-left: {100 - Width}px'></canvas>", scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d", new CanvasRenderingContext2DSettings { ColorType = colorType })!;
        context.FillStyle = "rgb(255, 0, 0)";
        context.FillRect(Width - 10, 0, 10, 2);
        Assert.Equal([255, 0, 0, 255], GetPixel(context, Width - 5, 1));

        // The pixels of the canvas in another canvas, in an image bitmap and in the page
        var target = (CanvasRenderingContext2D)((HtmlCanvasElement)canvas.CloneNode()).GetContext("2d")!;
        target.DrawImage(canvas, 0, 0);
        Assert.Equal([255, 0, 0, 255], GetPixel(target, Width - 5, 1));
        target.Reset();
        target.DrawImage(new ImageBitmap(context.Bitmap.GetPixels()), 0, 0);
        Assert.Equal([255, 0, 0, 255], GetPixel(target, Width - 5, 1));
        using var screenshot = page.TakeScreenshot();
        Assert.Equal(Colors.Red, screenshot.GetPixel(95, 1));
        Assert.Equal(Colors.White, screenshot.GetPixel(85, 1));
    }

    [Theory]
    [InlineData(CanvasColorType.Unorm8, 11_585)]
    [InlineData(CanvasColorType.Float16, 8192)]
    public void Canvas_BitmapAsLargeAsTheMemoryOfTheDrawings(CanvasColorType colorType, int size)
    {
        // The pixels of the bitmap use 512 MiB
        var (_, _, context) = Create(size, size, new CanvasRenderingContext2DSettings { ColorType = colorType });
        context.FillStyle = "rgb(255, 0, 0)";
        context.FillRect(size - 10, size - 10, 10, 10);

        Assert.Equal([255, 0, 0, 255], GetPixel(context, size - 5, size - 5));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, size - 15, size - 5));
    }

    [Theory]
    [InlineData("canvas.getContext('2d')", "started")]
    [InlineData("canvas.width = 100; canvas.getContext('2d', { colorType: 'float16' }); canvas.width = 4000", "started")]
    [InlineData("canvas.width = 100; canvas.getContext('2d')", "continued")]
    public void Canvas_BitmapAboveTheMemoryLimitOfTheScript_IsNotAllocated(string script, string expected)
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = 32 * 1024 * 1024 });
        var before = GC.GetAllocatedBytesForCurrentThread();
        var page = _pages.Load("<canvas id=c width=4000 height=4000></canvas><script>const canvas = document.getElementById('c'); document.title = 'started'; " + script + "; document.title = 'continued'</script>", scriptEngine: engine);
        Assert.Equal(expected, page.Document!.Title);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40_000_000);
    }

    // The drawings are done by the call that reads the pixels: the limits of the script stop them
    [Theory]
    [InlineData("context.filter = 'blur(500px)'; for (let i = 0; i < 100; i++) context.fillRect(100, 100, 1800, 1800); context.filter = 'none'", 1)]
    [InlineData("context.filter = 'blur(500px)'; for (let i = 0; i < 100; i++) context.fillRect(100, 100, 1800, 1800); context.filter = 'none'", 4)]
    [InlineData("context.setLineDash([0.01, 0.01]); context.lineWidth = 5; for (let i = 0; i < 200; i++) context.strokeRect(100, 100, 1800, 1800)", 1)]
    [InlineData("context.setLineDash([0.01, 0.01]); context.lineWidth = 5; for (let i = 0; i < 200; i++) context.strokeRect(100, 100, 1800, 1800)", 4)]
    public void Drawings_StopAtTheTimeoutOfTheScript(string script, int threads)
    {
        Exception? termination = null;
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TimeSpan.FromSeconds(2), MemoryLimit = null });
        var page = _pages.Load("<canvas id=c width=2000 height=2000></canvas><script>addEventListener('error', () => {}); const context = document.getElementById('c').getContext('2d'); " + script + "; context.fillStyle = 'red'; context.fillRect(0, 0, 10, 10); document.title = 'started'; context.getImageData(0, 0, 1, 1); document.title = 'done'</script>", scriptEngine: engine, unhandledScriptError: error => termination = error.TerminationException, maxDegreeOfParallelism: threads);
        Assert.Equal("started", page.Document!.Title);
        Assert.Equal(JsTerminationReason.Timeout, Assert.IsType<JsTerminationException>(termination).Reason);

        // The last drawing was not done, and the canvas can still be used. The drawings done before the timeout are kept:
        // a fast machine has time for some of the blurred rectangles, whose black shade reaches this pixel.
        var context = (CanvasRenderingContext2D)((HtmlCanvasElement)page.Document.GetElementById("c")!).GetContext("2d")!;
        Assert.Equal(0, GetPixel(context, 5, 5)[0]);
        context.FillStyle = "rgb(0, 128, 0)";
        context.FillRect(0, 0, 10, 10);
        Assert.Equal([0, 128, 0, 255], GetPixel(context, 5, 5));
    }

    // Each pixel of the canvas reads all the pixels of the reduced image: the limits stop the drawing within a row of the canvas
    [Theory]
    [InlineData("context.fillRect(0, 0, 300, 100)", 1)]
    [InlineData("context.fillRect(0, 0, 300, 100)", 4)]
    [InlineData("context.rotate(0.5); context.fillRect(-300, -300, 600, 600)", 1)]
    public void PatternOfAReducedImage_StopsAtTheTimeoutOfTheScript(string script, int threads)
    {
        Exception? termination = null;
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TimeSpan.FromSeconds(3), MemoryLimit = null });

        // The pattern is created by another script, which has its own time
        var page = WebPlatform.Tests.CpuTimeBudget.Run("the pattern", TimeSpan.FromSeconds(20), () => _pages.Load("<canvas id=c width=1000 height=1000></canvas><script>addEventListener('error', () => {}); const source = document.createElement('canvas'); source.width = source.height = 4096; source.getContext('2d').fillRect(0, 0, 4000, 4000); const context = document.getElementById('c').getContext('2d'); const pattern = context.createPattern(source, 'repeat'); pattern.setTransform({ a: 0.0005, d: 0.0005 }); context.fillStyle = pattern</script><script>" + script + "; document.title = 'started'; context.getImageData(0, 0, 1, 1); document.title = 'done'</script>", scriptEngine: engine, unhandledScriptError: error => termination = error.TerminationException, maxDegreeOfParallelism: threads));
        Assert.Equal("started", page.Document!.Title);
        Assert.Equal(JsTerminationReason.Timeout, Assert.IsType<JsTerminationException>(termination).Reason);
    }

    // The memory of the layout of the text counts toward the limit while the text is laid out
    [Theory]
    [InlineData(4_000_000, "started")]
    [InlineData(50_000, "measured")]
    public void MeasureText_LongText_StopsAtTheMemoryLimitOfTheScript(int repeat, string expected)
    {
        const long MemoryLimit = 128 * 1024 * 1024;
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = MemoryLimit, Timeout = null });
        var before = GC.GetAllocatedBytesForCurrentThread();
        var page = _pages.Load("<canvas id=c></canvas><script>document.title = 'started'; document.getElementById('c').getContext('2d').measureText('ab '.repeat(" + repeat.ToString(CultureInfo.InvariantCulture) + ")); document.title = 'measured'</script>", scriptEngine: engine);
        Assert.Equal(expected, page.Document!.Title);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2 * MemoryLimit);
    }

    [Fact(DisableParallelization = true)]
    public async Task Canvas_HalfFloatsLargerThanTheLimit_HasNoPixels()
    {
        // The limit is in bytes: a canvas of 8-bit components of this size has pixels
        const int Size = 16_384;
        Assert.False(BitmapPixels.IsTooLarge(Size, Size));
        var settings = new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 };
        var (page, canvas, context) = Create(Size, Size, settings);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        context.FillRect(0, 0, 10, 10);
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 5, 5));
        Assert.Equal("data:,", canvas.ToDataUrl());
        var isCalled = false;
        canvas.ToBlob(blob =>
        {
            isCalled = true;
            Assert.Null(blob);
        });
        page.EventLoop.RunUntilIdle();
        Assert.True(isCalled);

        var offscreen = ((HtmlCanvasElement)canvas.CloneNode()).TransferControlToOffscreen();
        ((OffscreenCanvasRenderingContext2D)offscreen.GetContext(OffscreenRenderingContextId.TwoD, settings)!).FillRect(0, 0, 10, 10);
        Assert.Equal("UnknownError", Assert.Throws<DomException>(offscreen.TransferToImageBitmap).Name);
        await AssertFails(offscreen.ConvertToBlob(), "EncodingError");
        await AssertFails(canvas.OwnerDocument!.DefaultView!.CreateImageBitmap(canvas), "InvalidStateError");
        await AssertFails(canvas.OwnerDocument!.DefaultView!.CreateImageBitmap(offscreen), "InvalidStateError");
        Assert.InRange(GC.GetTotalAllocatedBytes(precise: true) - allocated, 0, 100_000_000);

        async Task AssertFails(Task task, string name)
        {
            page.EventLoop.RunUntilIdle();
            Assert.Equal(name, (await Assert.ThrowsAsync<DomException>(() => task)).Name);
        }
    }

    [Theory(DisableParallelization = true)]
    [InlineData(20)]
    [InlineData(1000)]
    public void DrawImage_DoesNotKeepTheCopiesOfACanvasThatChanges(int sourceSize)
    {
        var (_, canvas, context) = Create(900, 20);
        var source = (HtmlCanvasElement)canvas.OwnerDocument!.CreateElement("canvas");
        source.Width = 1000;
        source.Height = 1000;
        var sourceContext = (CanvasRenderingContext2D)source.GetContext("2d")!;
        sourceContext.FillStyle = "#f00";
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < 60; i++)
        {
            sourceContext.ClearRect(0, 0, 20, 20);
            sourceContext.FillRect(i % 10, 0, 10, 10);
            context.DrawImage(source, 0, 0, sourceSize, sourceSize, i * 15, 0, sourceSize, sourceSize);
        }

        // A copy of the canvas is 4 MB
        Assert.InRange(GC.GetTotalMemory(forceFullCollection: true) - before, long.MinValue, 100_000_000);
        if (sourceSize == 20)
        {
            Assert.InRange(GC.GetTotalAllocatedBytes(precise: true) - allocated, 0, 60_000_000);
        }

        for (var i = 0; i < 59; i++)
        {
            Assert.Equal([255, 0, 0, 255], GetPixel(context, (i * 15) + (i % 10) + 2, 5));
        }
    }

    [Theory]
    [InlineData(CanvasColorType.Unorm8, true)]
    [InlineData(CanvasColorType.Float16, true)]
    [InlineData(CanvasColorType.Unorm8, false)]
    public void DrawImage_PartOfACanvasIsDrawnAsFromTheWholeCanvas(CanvasColorType colorType, bool alpha)
    {
        var random = new Random(42);
        var (_, canvas, context) = Create(40, 40);
        var expectedCanvas = (HtmlCanvasElement)canvas.CloneNode();
        var expected = (CanvasRenderingContext2D)expectedCanvas.GetContext("2d")!;
        var source = (HtmlCanvasElement)canvas.OwnerDocument!.CreateElement("canvas");
        source.Width = 32;
        source.Height = 32;
        var sourceContext = (CanvasRenderingContext2D)source.GetContext("2d", new CanvasRenderingContext2DSettings { ColorType = colorType, Alpha = alpha })!;
        for (var i = 0; i < 300; i++)
        {
            sourceContext.FillStyle = $"rgba({random.Next(256)}, {random.Next(256)}, {random.Next(256)}, {random.Next(1, 10) / 10d})";
            sourceContext.FillRect(random.Next(-4, 32), random.Next(-4, 32), random.Next(1, 12), random.Next(1, 12));
            var (sx, sy) = (GetCoordinate(-4, 34), GetCoordinate(-4, 34));
            var (sw, sh) = (GetCoordinate(-12, 12), GetCoordinate(-12, 12));
            var (dx, dy) = (GetCoordinate(-4, 34), GetCoordinate(-4, 34));
            var (dw, dh) = (GetCoordinate(-20, 20), GetCoordinate(-20, 20));
            var smoothing = random.Next(3);
            var operation = random.Next(3) == 0 ? "copy" : "source-over";
            Draw(context);

            // The copy of the whole canvas is reused until the canvas changes
            Assert.NotNull(sourceContext.Bitmap.GetRoundedSnapshot());
            Draw(expected);
            Assert.Equal(expected.GetImageData(0, 0, 40, 40).Data.ToArray(), context.GetImageData(0, 0, 40, 40).Data.ToArray());

            void Draw(CanvasRenderingContext2D target)
            {
                target.ImageSmoothingEnabled = smoothing != 0;
                target.ImageSmoothingQuality = smoothing == 1 ? ImageSmoothingQuality.Low : ImageSmoothingQuality.High;
                target.GlobalCompositeOperation = operation;
                target.DrawImage(source, sx, sy, sw, sh, dx, dy, dw, dh);
            }
        }

        double GetCoordinate(int min, int max) => random.Next(2) == 0 ? random.Next(min, max) : min + (random.NextDouble() * (max - min));
    }

    [Fact]
    public void DrawImage_PartsOfACanvasThatDoesNotChangeShareACopy()
    {
        var (_, canvas, context) = Create();
        var source = (HtmlCanvasElement)canvas.OwnerDocument!.CreateElement("canvas");
        source.Width = 100;
        source.Height = 100;
        var sourceContext = (CanvasRenderingContext2D)source.GetContext("2d")!;
        sourceContext.FillRect(0, 0, 100, 100);
        for (var i = 0; i < 100; i++)
        {
            context.DrawImage(source, 10, 10, 20, 20, 0, 0, 20, 20);
        }

        var images = context.Bitmap.Builder.ToDisplayList(new Css.Layout.PhysicalSize(100, 50)).Items.ToArray().OfType<Rendering.DrawImageItem>().Select(item => item.Image).Distinct().ToList();
        Assert.InRange(images.Sum(image => image.Width * image.Height), 100 * 100, 2 * 100 * 100);
    }

#pragma warning disable WEBPLATEXP0017 // The canvas layers are a proposal
    [Theory(DisableParallelization = true)]
    [InlineData(1)]
    [InlineData(2)]
    public void Layers_DoNotKeepTheCopiesOfACanvasThatChanges(int layerCount)
    {
        var (_, canvas, context) = Create(900, 20);
        var source = (HtmlCanvasElement)canvas.OwnerDocument!.CreateElement("canvas");
        source.Width = 1000;
        source.Height = 1000;
        var sourceContext = (CanvasRenderingContext2D)source.GetContext("2d")!;
        sourceContext.FillStyle = "#f00";
        for (var i = 0; i < layerCount; i++)
        {
            context.BeginLayer();
        }

        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (var i = 0; i < 60; i++)
        {
            sourceContext.ClearRect(0, 0, 20, 20);
            sourceContext.FillRect(i % 10, 0, 10, 10);
            context.DrawImage(source, 0, 0, 1000, 1000, i * 15, 0, 1000, 1000);
            if (layerCount > 1 && i % 10 == 9)
            {
                // The images of a closed layer are the ones of its parent
                context.EndLayer();
                context.BeginLayer();
            }
        }

        // A copy of the canvas is 4 MB
        Assert.InRange(GC.GetTotalMemory(forceFullCollection: true) - before, long.MinValue, 150_000_000);
        for (var i = 0; i < layerCount; i++)
        {
            context.EndLayer();
        }

        for (var i = 0; i < 59; i++)
        {
            Assert.Equal([255, 0, 0, 255], GetPixel(context, (i * 15) + (i % 10) + 2, 5));
        }
    }

    [Theory]
    [InlineData("none", null, false)]
    [InlineData("blur(6px)", null, false)]
    [InlineData("none", "drop-shadow(-50px 0 2px blue)", false)]
    [InlineData("none", null, true)]
    [InlineData("drop-shadow(-50px 0 0 blue)", "blur(3px)", true)]
    [InlineData("url(#f)", null, false)]
    [InlineData("none", "url(#f)", true)]
    public void Layers_ManyImagesAreDrawnAsAFewImages(string filter, string? layerFilter, bool hasShadow)
    {
        // The large images outside of the canvas do not change the pixels, but their memory does
        var expected = Draw(imageCount: 0);
        var actual = Draw(imageCount: 40);
        Assert.Contains(expected, value => value is not 0 and not 255);

        // The colors of the transparent pixels are less precise, and an SVG filter converts them to the linear color space
        var tolerance = layerFilter is "url(#f)" ? 2 : 1.01;
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(Math.Abs(Premultiply(expected, i) - Premultiply(actual, i)) <= tolerance, $"{i}: {expected[i]}, {actual[i]}");
        }

        static double Premultiply(byte[] pixels, int index) => index % 4 == 3 ? pixels[index] : pixels[index] * pixels[index | 3] / 255d;

        byte[] Draw(int imageCount)
        {
            var (_, canvas, context) = Create(80, 40);
            canvas.OwnerDocument!.Body!.InsertAdjacentHtml("beforeend", "<svg><filter id=f x=0 y=0 width=1 height=1><feGaussianBlur stdDeviation=3 /><feOffset dx=5 /></filter></svg>");
            var source = (HtmlCanvasElement)canvas.OwnerDocument!.CreateElement("canvas");
            source.Width = 1000;
            source.Height = 1000;
            var sourceContext = (CanvasRenderingContext2D)source.GetContext("2d")!;
            context.Scale(1.5, 1.5);
            context.Filter = filter;
            if (hasShadow)
            {
                context.ShadowColor = "lime";
                context.ShadowOffsetX = -20;
                context.ShadowOffsetY = 5;
                context.ShadowBlur = 4;
            }

            context.GlobalAlpha = 0.7;
            context.BeginLayer(new BeginLayerOptions { Filter = layerFilter });
            context.BeginLayer();
            context.FillStyle = "rgba(255, 0, 0, 0.6)";
            context.FillRect(10, 5, 20, 15);
            context.FillRect(56, 5, 20, 15);
            for (var i = 0; i < imageCount; i++)
            {
                sourceContext.ClearRect(i, 0, 1, 1);
                context.DrawImage(source, 0, 0, 1000, 1000, 5000, 5000, 1000, 1000);
            }

            context.GlobalCompositeOperation = "destination-out";
            context.FillRect(15, 10, 5, 5);
            context.EndLayer();
            context.EndLayer();
            return context.GetImageData(0, 0, 80, 40).Data.ToArray();
        }
    }

    // The images of a layer that is not added to the display list (its shadow is merged with it, or it is not drawn) are counted
    // again when they are drawn after the layer
    [Theory(DisableParallelization = true)]
    [InlineData(true)]
    [InlineData(false)]
    public void Layers_DoNotKeepTheImagesFirstDrawnInADroppedLayer(bool hasShadow)
    {
        var (_, canvas, context) = Create(100, 20);
        var source = (HtmlCanvasElement)canvas.OwnerDocument!.CreateElement("canvas");
        source.Width = 1000;
        source.Height = 1000;
        var sourceContext = (CanvasRenderingContext2D)source.GetContext("2d")!;
        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (var i = 0; i < 60; i++)
        {
            sourceContext.ClearRect(i, 0, 1, 1);
            context.Save();
            if (hasShadow)
            {
                context.ShadowColor = "red";
                context.ShadowOffsetX = 5;
            }
            else
            {
                context.Scale(0, 1);
            }

            context.BeginLayer();
            context.SetTransform(1, 0, 0, 1, 0, 0);
            context.DrawImage(source, 0, 0, 10, 10);
            context.EndLayer();
            context.Restore();
            context.DrawImage(source, 0, 0, 10, 10);
        }

        // A copy of the canvas is 4 MB
        Assert.InRange(GC.GetTotalMemory(forceFullCollection: true) - before, long.MinValue, 150_000_000);
        GC.KeepAlive(context);
    }

    // The image that replaces the drawings of an open layer does not hold the space between the canvas and the source of a far
    // shadow, and it does not convert the images to the precision of the page: the script has a memory limit
    [Theory]
    [InlineData("none", 0)]
    [InlineData("none", 30_000)]
    [InlineData("drop-shadow(30000px 0 0 lime)", 0)]
    public void Layers_ReplacingTheDrawingsDoesNotUseMoreMemoryThanTheImages(string filter, int shadowOffset)
    {
        var (expected, _) = Draw(imageCount: 0);
        var (actual, allocatedBytes) = Draw(imageCount: 40);
        Assert.Contains(expected, value => value is not 0);
        Assert.Equal(expected, actual);

        // The copies of the canvas are 160 MB
        Assert.InRange(allocatedBytes, 0, 250_000_000);

        (byte[] Pixels, long AllocatedBytes) Draw(int imageCount)
        {
            var (_, canvas, context) = Create(300, 300);
            var source = (HtmlCanvasElement)canvas.OwnerDocument!.CreateElement("canvas");
            source.Width = 1000;
            source.Height = 1000;
            var sourceContext = (CanvasRenderingContext2D)source.GetContext("2d")!;
            sourceContext.FillStyle = "red";
            sourceContext.FillRect(0, 0, 1000, 1000);
            var start = GC.GetAllocatedBytesForCurrentThread();
            context.Filter = filter;
            if (shadowOffset > 0)
            {
                context.ShadowColor = "lime";
                context.ShadowOffsetX = shadowOffset;
            }

            context.BeginLayer();
            context.FillStyle = "red";
            context.FillRect(20, 20, 40, 40);
            context.FillRect(-29_900, 100, 40, 40);
            for (var i = 0; i < imageCount; i++)
            {
                sourceContext.ClearRect(999, i, 1, 1);
                context.DrawImage(source, 20, 20, 40, 40);
            }

            context.EndLayer();
            var pixels = context.GetImageData(0, 0, 300, 300).Data.ToArray();
            return (pixels, GC.GetAllocatedBytesForCurrentThread() - start);
        }
    }

    [Fact]
    public void Layers_ManyImagesInARotatedFilteredLayerAreInterpolated()
    {
        // The filter applies in the coordinates of the rotated layer: the image of the drawings is resampled
        var expected = Draw(imageCount: 0);
        var actual = Draw(imageCount: 20);
        var difference = 0L;
        for (var i = 3; i < expected.Length; i += 4)
        {
            var delta = expected[i] - actual[i];
            difference += delta * delta;
        }

        Assert.InRange(Math.Sqrt(difference / (expected.Length / 4d)), 0, 5);

        byte[] Draw(int imageCount)
        {
            var (_, canvas, context) = Create(200, 200);
            var source = (HtmlCanvasElement)canvas.OwnerDocument!.CreateElement("canvas");
            source.Width = 1000;
            source.Height = 1000;
            var sourceContext = (CanvasRenderingContext2D)source.GetContext("2d")!;
            context.Translate(100, 0);
            context.Rotate(0.4);
            context.BeginLayer(new BeginLayerOptions { Filter = "opacity(0.9)" });
            for (var i = 0; i < 30; i++)
            {
                context.StrokeRect(20, 5 + (i * 5), 100, 2);
            }

            for (var i = 0; i < imageCount; i++)
            {
                sourceContext.ClearRect(i, 0, 1, 1);
                context.DrawImage(source, 5000, 5000);
            }

            context.EndLayer();
            return context.GetImageData(0, 0, 200, 200).Data.ToArray();
        }
    }

    [Fact]
    public void Layers_FilteredLayerOnAnOpaqueCanvasMatchesTheShadowOfDrawImage()
    {
        var (_, _, context) = Create(200, 200, new CanvasRenderingContext2DSettings { Alpha = false });
        context.FillStyle = "purple";
        context.FillRect(10, 10, 100, 100);
        context.Filter = "drop-shadow(-10px 10px 0px rgba(200, 100, 50, 0.5))";
        context.BeginLayer();
        context.FillStyle = "green";
        context.FillRect(50, 50, 100, 100);
        context.GlobalAlpha = 0.8;
        context.FillStyle = "yellow";
        context.FillRect(75, 25, 100, 100);
        context.EndLayer();

        // The reference of WPT html/canvas/element/layers/2d.layer.opaque-canvas.ctx-filter.html: the layer drawn with the shadow of drawImage()
        var (_, referenceCanvas, reference) = Create(200, 200);
        var layerCanvas = (HtmlCanvasElement)referenceCanvas.OwnerDocument!.CreateElement("canvas");
        layerCanvas.Width = 200;
        layerCanvas.Height = 200;
        var layer = (CanvasRenderingContext2D)layerCanvas.GetContext("2d")!;
        layer.FillStyle = "green";
        layer.FillRect(50, 50, 100, 100);
        layer.GlobalAlpha = 0.8;
        layer.FillStyle = "yellow";
        layer.FillRect(75, 25, 100, 100);
        reference.FillStyle = "black";
        reference.FillRect(0, 0, 200, 200);
        reference.FillStyle = "purple";
        reference.FillRect(10, 10, 100, 100);
        reference.ShadowColor = "rgba(200, 100, 50, 0.5)";
        reference.ShadowOffsetX = -10;
        reference.ShadowOffsetY = 10;
        reference.DrawImage(layerCanvas, 0, 0);

        // The yellow over its shadow over the purple, and the other areas
        foreach (var (x, y) in ((int, int)[])[(80, 40), (100, 100), (68, 130), (5, 5), (160, 60), (120, 30)])
        {
            Assert.Equal(GetPixel(reference, x, y), GetPixel(context, x, y));
        }

        Assert.Equal([236, 212, 20, 255], GetPixel(context, 80, 40));
    }
#pragma warning restore WEBPLATEXP0017

    [Theory]
    [InlineData(CanvasColorType.Unorm8, ImageDataPixelFormat.RgbaUnorm8)]
    [InlineData(CanvasColorType.Unorm8, ImageDataPixelFormat.RgbaFloat16)]
    [InlineData(CanvasColorType.Float16, ImageDataPixelFormat.RgbaUnorm8)]
    public void PutImageData_OnlyReadsTheDirtyRectangle(CanvasColorType colorType, ImageDataPixelFormat pixelFormat)
    {
        var (_, _, context) = Create(settings: new CanvasRenderingContext2DSettings { ColorType = colorType });
        var imageData = new ImageData(1024, 1024, new ImageDataSettings { PixelFormat = pixelFormat });
        if (pixelFormat == ImageDataPixelFormat.RgbaFloat16)
        {
            var components = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(imageData.Data.Span));
            components.Fill(Half.One);
        }
        else
        {
            imageData.Data.Span.Fill(255);
        }

        context.PutImageData(imageData, 0, 0, 2, 3, 1, 1);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 20; i++)
        {
            context.PutImageData(imageData, 0, 0, 2, 3, 1, 1);
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 1024 * 1024);
        Assert.Equal([255, 255, 255, 255], GetPixel(context, 2, 3));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 3, 3));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 2, 2));
    }

    [Fact]
    public void PutImageData_WritesThePartOfTheDirtyRectangleInTheBitmap()
    {
        var random = new Random(42);
        var imageData = new ImageData(7, 5);
        random.NextBytes(imageData.Data.Span);
        for (var i = 0; i < imageData.Data.Length; i += 4)
        {
            imageData.Data.Span[i + 3] = 255;
        }

        for (var iteration = 0; iteration < 200; iteration++)
        {
            var (_, _, context) = Create(6, 6);
            var (dx, dy) = (random.Next(-8, 8), random.Next(-8, 8));
            var (x, y, width, height) = (random.Next(-3, 9), random.Next(-3, 9), random.Next(-9, 9), random.Next(-9, 9));
            context.PutImageData(imageData, dx, dy, x, y, width, height);

            var expected = new byte[6 * 6 * 4];
            for (var row = Math.Max(0, Math.Min(y, y + height)); row < Math.Min(5, Math.Max(y, y + height)); row++)
            {
                for (var column = Math.Max(0, Math.Min(x, x + width)); column < Math.Min(7, Math.Max(x, x + width)); column++)
                {
                    if (dx + column is >= 0 and < 6 && dy + row is >= 0 and < 6)
                    {
                        imageData.Data.Span.Slice(((row * 7) + column) * 4, 4).CopyTo(expected.AsSpan((((dy + row) * 6) + dx + column) * 4));
                    }
                }
            }

            Assert.Equal(expected, context.GetImageData(0, 0, 6, 6).Data.ToArray());
        }
    }

    [Fact]
    public void PutImageData_ConvertsTheColorSpace()
    {
        var (_, _, context) = Create(settings: new CanvasRenderingContext2DSettings { ColorSpace = PredefinedColorSpace.DisplayP3 });
        Assert.Equal(PredefinedColorSpace.DisplayP3, context.GetContextAttributes().ColorSpace);
        var data = context.CreateImageData(1, 1, new ImageDataSettings { ColorSpace = PredefinedColorSpace.Srgb });
        data.Data.Span[0] = 255;
        data.Data.Span[3] = 255;
        context.PutImageData(data, 0, 0);

        // sRGB red is not the red of Display P3
        var p3 = context.GetImageData(0, 0, 1, 1);
        Assert.Equal(PredefinedColorSpace.DisplayP3, p3.ColorSpace);
        Assert.InRange(p3.Data.Span[0], 230, 240);
        Assert.InRange(p3.Data.Span[1], 45, 55);
        var srgb = context.GetImageData(0, 0, 1, 1, new ImageDataSettings { ColorSpace = PredefinedColorSpace.Srgb });
        Assert.InRange(srgb.Data.Span[0], 253, 255);
        Assert.InRange(srgb.Data.Span[1], 0, 2);
    }

    [Fact]
    public async Task DisplayP3_SerializationAndImageBitmapsKeepTheColorsOutsideOfSrgb()
    {
        var p3 = new CanvasRenderingContext2DSettings { ColorSpace = PredefinedColorSpace.DisplayP3 };
        var (browsingContext, canvas, context) = Create(2, 2, p3);
        context.FillStyle = "color(display-p3 1 0 0)";
        context.FillRect(0, 0, 2, 2);

        // The PNG file is tagged as Display P3 (cICP chunk)
        var png = Convert.FromBase64String(canvas.ToDataUrl()["data:image/png;base64,".Length..]);
        Assert.Equal(new Meziantou.Framework.Imaging.Metadata.CicpColorDescription(12, 13, 0, fullRange: true), Image.Identify(png).Metadata.Cicp);

        var window = canvas.OwnerDocument!.DefaultView!;
        var fromBlob = window.CreateImageBitmap(new Blob([png]));
        var fromCanvas = window.CreateImageBitmap(canvas);
        var fromImageData = window.CreateImageBitmap(context.GetImageData(0, 0, 2, 2));
        browsingContext.EventLoop.RunUntilIdle();
        foreach (var bitmap in (ImageBitmap[])[await fromBlob, await fromCanvas, await fromImageData])
        {
            var (_, _, target) = Create(2, 2, p3);
            target.DrawImage(bitmap, 0, 0);
            var pixel = GetPixel(target, 1, 1);
            Assert.InRange(pixel[0], 254, 255);
            Assert.InRange(pixel[1], 0, 1);
            Assert.InRange(pixel[2], 0, 1);
        }

        // An sRGB canvas of half floats keeps the color outside of its gamut, an sRGB canvas of 8 bits clips it
        var (_, _, half) = Create(2, 2, new CanvasRenderingContext2DSettings { ColorType = CanvasColorType.Float16 });
        half.DrawImage(await fromImageData, 0, 0);
        var halfPixel = half.GetImageData(0, 0, 1, 1, new ImageDataSettings { ColorSpace = PredefinedColorSpace.DisplayP3 }).Data.ToArray();
        Assert.InRange(halfPixel[0], 254, 255);
        Assert.InRange(halfPixel[1], 0, 1);
        var (_, _, srgb) = Create(2, 2);
        srgb.DrawImage(await fromImageData, 0, 0);
        Assert.Equal([234, 51, 35, 255], srgb.GetImageData(0, 0, 1, 1, new ImageDataSettings { ColorSpace = PredefinedColorSpace.DisplayP3 }).Data.ToArray());
    }

    [Fact]
    public async Task Serialization_EncodesThePixels()
    {
        var (context, canvas, context2D) = Create(4, 2);
        context2D.FillStyle = "#0f0";
        context2D.FillRect(0, 0, 2, 2);

        var url = canvas.ToDataUrl();
        Assert.StartsWith("data:image/png;base64,", url, StringComparison.Ordinal);
        using (var bitmap = Image.Load<Rgba32>(Convert.FromBase64String(url["data:image/png;base64,".Length..])))
        {
            Assert.Equal((4, 2), (bitmap.Width, bitmap.Height));
            Assert.Equal(Colors.Lime, bitmap.GetPixel(1, 1));
            Assert.Equal(0, bitmap.GetPixel(3, 1).A);
        }

        // A JPEG image has no alpha channel: the transparent pixels are black
        var jpegUrl = canvas.ToDataUrl("image/JPEG", 0.5);
        Assert.StartsWith("data:image/jpeg;base64,", jpegUrl, StringComparison.Ordinal);
        using (var bitmap = Image.Load<Rgba32>(Convert.FromBase64String(jpegUrl["data:image/jpeg;base64,".Length..])))
        {
            Assert.Equal((4, 2), (bitmap.Width, bitmap.Height));
            var lime = bitmap.GetPixel(0, 0);
            Assert.True(lime is { R: < 120, G: > 150, A: 255 }, $"The pixel (0, 0) is {lime}");
            var black = bitmap.GetPixel(3, 1);
            Assert.True(black is { R: < 100, G: < 100, B: < 100, A: 255 }, $"The pixel (3, 1) is {black}");
        }

        Assert.StartsWith("data:image/png;base64,", canvas.ToDataUrl("image/unknown"), StringComparison.Ordinal);

        // A WebP image of the default quality is lossy (its alpha channel is not), and lossless when its quality is 1
        Blob? blob = null;
        canvas.ToBlob(result => blob = result, "image/webp");
        Blob? losslessBlob = null;
        canvas.ToBlob(result => losslessBlob = result, "image/webp", 1.0);
        context.EventLoop.RunUntilIdle();
        Assert.NotNull(blob);
        Assert.Equal("image/webp", blob.Type);
        using (var bitmap = Image.Load<Rgba32>(await blob.Bytes()))
        {
            Assert.Equal((4, 2), (bitmap.Width, bitmap.Height));
            var lime = bitmap.GetPixel(0, 0);
            Assert.True(lime is { R: < 60, G: > 200, B: < 60, A: 255 }, $"The pixel (0, 0) is {lime}");
            Assert.Equal(0, bitmap.GetPixel(3, 1).A);
        }

        Assert.NotNull(losslessBlob);
        Assert.Equal("image/webp", losslessBlob.Type);
        using (var bitmap = Image.Load<Rgba32>(await losslessBlob.Bytes()))
        {
            Assert.Equal((4, 2), (bitmap.Width, bitmap.Height));
            Assert.Equal(Colors.Lime, bitmap.GetPixel(1, 1));
            Assert.Equal(0, bitmap.GetPixel(3, 1).A);
        }
    }

    [Fact]
    public void Canvas_IsPaintedInThePage()
    {
        // A canvas is rendered (instead of its fallback content) when scripting is enabled
        var context = _pages.Load("<canvas id=c width=20 height=10 style='width: 40px; height: 20px; image-rendering: pixelated'></canvas>", scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)context.Document!.GetElementById("c")!;
        var context2D = (CanvasRenderingContext2D)canvas.GetContext("2d")!;
        context2D.FillStyle = "#f00";
        context2D.FillRect(0, 0, 10, 10);
        using (var screenshot = context.TakeScreenshot())
        {
            Assert.Equal(Colors.Red, screenshot.GetPixel(10, 10));
            Assert.Equal(Colors.White, screenshot.GetPixel(30, 10));
        }

        // The page is painted again when the canvas changes
        context2D.FillStyle = "#00f";
        context2D.FillRect(10, 0, 10, 10);
        using (var screenshot = context.TakeScreenshot())
        {
            Assert.Equal(Colors.Blue, screenshot.GetPixel(30, 10));
        }
    }

    [Fact]
    public void TransferControlToOffscreen_PaintsTheFramesOfTheOffscreenCanvas()
    {
        var context = _pages.Load("<canvas id=c width=20 height=10></canvas>", scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)context.Document!.GetElementById("c")!;
        var offscreen = canvas.TransferControlToOffscreen();
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => canvas.GetContext("2d")).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => canvas.Width = 5).Name);

        var context2D = (OffscreenCanvasRenderingContext2D)offscreen.GetContext(OffscreenRenderingContextId.TwoD)!;
        context2D.FillStyle = "#0f0";
        context2D.FillRect(0, 0, 20, 10);
        offscreen.Width = 30;
        context2D.FillStyle = "#0f0";
        context2D.FillRect(0, 0, 30, 10);
        context.EventLoop.RunUntilIdle();

        // The frame is committed to the placeholder, which takes its size
        Assert.Equal(30u, canvas.Width);
        using var screenshot = context.TakeScreenshot();
        Assert.Equal(Colors.Lime, screenshot.GetPixel(25, 5));

        var bitmap = offscreen.TransferToImageBitmap();
        Assert.Equal((30u, 10u), (bitmap.Width, bitmap.Height));
        Assert.Equal([0, 0, 0, 0], GetPixel(context2D, 5, 5));
    }

#pragma warning disable WEBPLATEXP0019 // The interpolation methods of the gradients are a proposal
    [Fact]
    public void Gradients_AreInterpolatedInTheColorInterpolationMethod()
    {
        var (_, _, context) = Create();

        // The stops that are not legacy sRGB colors are interpolated in Oklab by default, as in the CSS gradients
        var gradient = context.CreateLinearGradient(0, 0, 100, 0);
        gradient.AddColorStop(0, "#f00");
        gradient.AddColorStop(1, "color-mix(in srgb, #0f0, #00f)");
        Assert.Equal("srgb", gradient.ColorInterpolationMethod);
        context.FillStyle = gradient;
        context.FillRect(0, 0, 100, 50);
        var pixel = GetPixel(context, 25, 25);
        Assert.InRange(pixel[0], 209, 215);
        Assert.InRange(pixel[1], 78, 84);
        Assert.InRange(pixel[2], 58, 64);

        // Set explicitly, sRGB is used
        gradient.ColorInterpolationMethod = "srgb";
        gradient.ColorInterpolationMethod = "not a color space";
        Assert.Equal("srgb", gradient.ColorInterpolationMethod);
        context.FillRect(0, 0, 100, 50);
        pixel = GetPixel(context, 25, 25);
        Assert.InRange(pixel[0], 187, 193);
        Assert.InRange(pixel[1], 30, 36);
        Assert.InRange(pixel[2], 30, 36);

        // The hues of the polar color spaces: red to lime through yellow (shorter) or through blue (longer)
        gradient = context.CreateLinearGradient(0, 0, 100, 0);
        gradient.AddColorStop(0, "color(srgb 1 0 0)");
        gradient.AddColorStop(1, "color(srgb 0 1 0)");
        gradient.ColorInterpolationMethod = "hsl";
        Assert.Equal("shorter", gradient.HueInterpolationMethod);
        context.FillStyle = gradient;
        context.FillRect(0, 0, 100, 50);
        Assert.Equal([255, 255, 0, 255], GetPixel(context, 50, 25).Select(value => (byte)(value >= 245 ? 255 : value <= 10 ? 0 : value)).ToArray());

        gradient.HueInterpolationMethod = "longer";
        gradient.HueInterpolationMethod = "not a method";
        Assert.Equal("longer", gradient.HueInterpolationMethod);
        context.FillRect(0, 0, 100, 50);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 50, 25).Select(value => (byte)(value >= 245 ? 255 : value <= 10 ? 0 : value)).ToArray());
    }
#pragma warning restore WEBPLATEXP0019

#pragma warning disable WEBPLATEXP0017 // The canvas layers are a proposal
    [Fact]
    public void Layers_AreDrawnAsOneImageWithTheStateOfBeginLayer()
    {
        var (_, _, context) = Create(30, 10);
        context.FillStyle = "#00f";
        context.FillRect(0, 0, 30, 10);

        // The global alpha is reset in the layer and applies to the layer: the overlap of the two red rectangles is not darker
        context.GlobalAlpha = 0.5;
        context.BeginLayer();
        Assert.Equal(1, context.GlobalAlpha);
        context.FillStyle = "#f00";
        context.FillRect(0, 0, 20, 10);
        context.FillRect(10, 0, 20, 10);
        context.EndLayer();
        Assert.Equal(0.5, context.GlobalAlpha);

        Assert.Equal([128, 0, 128, 255], GetPixel(context, 5, 5));
        Assert.Equal(GetPixel(context, 5, 5), GetPixel(context, 15, 5));
        Assert.Equal(GetPixel(context, 5, 5), GetPixel(context, 25, 5));
    }

    [Fact]
    public void Layers_FilterResultsAreRoundedToPremultipliedEightBitColors()
    {
        var (_, _, context) = Create(200, 200);
        context.BeginLayer(new BeginLayerOptions { Filter = "blur(10px)" });
        context.FillStyle = "teal";
        context.FillRect(50, 50, 100, 100);
        context.EndLayer();

        Assert.Equal([0, 128, 128, 254], GetPixel(context, 100, 72));
        Assert.Equal([0, 129, 129, 254], GetPixel(context, 100, 73));
    }

    [Fact]
    public void Canvas_TranslucentPixelsArePaintedAsPremultipliedEightBitColors()
    {
        // The browsers hold the premultiplied components of the canvas: (0, 128, 128, 254) is (0, 127, 127, 254) premultiplied,
        // which gives 127 + 1 over white, where the straight color would give 128.498 (rounded to 129)
        var context = _pages.Load("<body style='margin: 0'><canvas id=c width=4 height=4 style='display: block'></canvas>", scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)context.Document!.GetElementById("c")!;
        var context2D = (CanvasRenderingContext2D)canvas.GetContext("2d")!;
        context2D.FillStyle = "rgba(0, 128, 128, 0.996)";
        context2D.FillRect(0, 0, 4, 4);
        Assert.Equal([0, 128, 128, 254], GetPixel(context2D, 1, 1));
        using var screenshot = context.TakeScreenshot();
        Assert.Equal(new Rgba32(1, 128, 128, 255), screenshot.GetPixel(1, 1));
    }

    [Fact]
    public void Layers_ClearRectClearsTheLayer()
    {
        var (_, _, context) = Create(30, 10);
        context.FillStyle = "#00f";
        context.FillRect(0, 0, 30, 10);
        context.BeginLayer();
        context.GlobalCompositeOperation = "copy";
        context.FillStyle = "#f00";
        context.FillRect(0, 0, 20, 10);
        context.ClearRect(0, 0, 10, 10);
        context.EndLayer();

        // The copy operator and clearRect() replace the pixels of the layer, not the ones of the canvas
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 5, 5));
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 15, 5));
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 25, 5));
    }

    [Fact]
    public void Layers_ClipAndFilterApplyToTheLayer()
    {
        var (_, _, context) = Create(40, 10);

        // The clip region applies when the layer is drawn: the blur spreads the rectangle drawn outside of the clip into it
        context.Rect(20, 0, 20, 10);
        context.Clip();
        context.BeginLayer(new BeginLayerOptions { Filter = "blur(4px)" });
        context.FillStyle = "#000";
        context.FillRect(0, 0, 18, 10);
        context.EndLayer();

        Assert.Equal([0, 0, 0, 0], GetPixel(context, 10, 5));
        Assert.True(GetPixel(context, 21, 5)[3] > 0);

        // An invalid filter and the CanvasFilter objects are no filter
        context.Reset();
        context.BeginLayer(new BeginLayerOptions { Filter = "not a filter" });
        context.FillRect(0, 0, 10, 10);
        context.EndLayer();
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 11, 5));
    }

    [Fact]
    public void Layers_UnmatchedCallsAndPixelAccessThrow()
    {
        var (_, canvas, context) = Create(10, 10);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(context.EndLayer).Name);

        context.Save();
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(context.EndLayer).Name);
        context.Restore();

        context.BeginLayer();
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(context.Restore).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => context.GetImageData(0, 0, 1, 1)).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => context.PutImageData(new ImageData(1, 1), 0, 0)).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => canvas.ToDataUrl()).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => context.CreatePattern(canvas, "repeat")).Name);

        // A save() in the layer is restored before the layer ends
        context.Save();
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(context.EndLayer).Name);
        context.Restore();
        context.EndLayer();
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 0, 0));

        // reset() discards the open layers
        context.BeginLayer();
        context.FillRect(0, 0, 10, 10);
        context.Reset();
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 0, 0));
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(context.EndLayer).Name);
    }

    [Theory]
    [InlineData("source-over")]
    [InlineData("multiply")]
    public void Layers_NestedLayersWithShadowsDoNotCopyTheirContent(string compositeOperation)
    {
        var (_, _, context) = Create(20, 20);

        // Each layer is drawn with a shadow: the layer is added once to its parent (not once for the shadow and once for the
        // layer), so the display list does not double at each level
        for (var i = 0; i < 40; i++)
        {
            context.GlobalCompositeOperation = compositeOperation;
            context.ShadowColor = "#000";
            context.ShadowOffsetX = 1;
            context.BeginLayer();
        }

        context.FillStyle = "#f00";
        context.FillRect(0, 0, 4, 4);
        for (var i = 0; i < 40; i++)
        {
            context.EndLayer();
        }

        Assert.Equal([255, 0, 0, 255], GetPixel(context, 0, 0));
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 4, 0));
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 18, 0));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 18, 6));
    }

    [Theory]
    [InlineData("source-over")]
    [InlineData("multiply")]
    public void Layers_NestedLayersWithFarShadowsDoNotRepeatTheirContent(string compositeOperation)
    {
        var (_, _, context) = Create(20, 20);

        // The shadows are cast from farther than the margin of a filter, which the backend draws in two passes: each layer is
        // drawn from an image of its drawings, so the work does not double at each level. The rectangle is out of the canvas:
        // only the shadow of the first layer brings it onto the canvas, and the next shadows move it out again
        for (var i = 0; i < 40; i++)
        {
            context.GlobalCompositeOperation = compositeOperation;
            context.ShadowColor = "#000";
            context.ShadowOffsetX = 1000;
            context.BeginLayer();
        }

        context.FillStyle = "#f00";
        context.FillRect(-1000, 0, 4, 4);
        for (var i = 0; i < 40; i++)
        {
            context.EndLayer();
        }

        Assert.Equal([0, 0, 0, 255], GetPixel(context, 0, 0));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 4, 0));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 0, 6));
    }

    [Fact]
    public void Layers_FarShadowIsCastFromTheDrawingsOutsideOfTheCanvas()
    {
        var (_, _, context) = Create(20, 20);
        context.ShadowColor = "#000";
        context.ShadowOffsetX = 100_000;

        // The canvas and the area that casts the shadow onto it are apart: each is drawn from its own image, not from one image
        // that spans the gap between them
        context.BeginLayer();
        context.FillStyle = "#f00";
        context.FillRect(10, 0, 4, 4);
        context.FillRect(-100_000, 10, 4, 4);
        context.EndLayer();

        Assert.Equal([255, 0, 0, 255], GetPixel(context, 10, 0));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 0, 0));
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 0, 10));
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 3, 13));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 4, 10));
    }

    [Fact]
    public void Layers_ShadowIncludesTheDrawingsThatTheFiltersMoveOntoTheCanvas()
    {
        var (_, _, context) = Create(20, 20);
        context.ShadowColor = "#000";
        context.ShadowOffsetX = 1;

        // The rectangle is outside of the canvas: the filter of the layer moves it onto the canvas, then the shadow extends it
        context.BeginLayer(new BeginLayerOptions { Filter = "drop-shadow(-100px 0 0 red)" });
        context.FillStyle = "#00f";
        context.FillRect(100, 0, 4, 4);
        context.EndLayer();

        Assert.Equal([255, 0, 0, 255], GetPixel(context, 0, 0));
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 4, 0));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 5, 0));
    }
#pragma warning restore WEBPLATEXP0017

#pragma warning disable WEBPLATEXP0021 // The CanvasFilter objects are a proposal
    [Fact]
    public void CanvasFilter_IsTheFilterOfTheContext()
    {
        var (_, _, context) = Create(30, 10);
        var filter = new CanvasFilter(new Dictionary<string, object?> { ["name"] = "colorMatrix", ["type"] = "hueRotate", ["values"] = 180 });
        context.Filter = filter;
        Assert.Same(filter, context.Filter);

        // An invalid CSS filter does not replace the CanvasFilter
        context.Filter = "not a filter";
        Assert.Same(filter, context.Filter);

        context.FillStyle = "#f00";
        context.FillRect(0, 0, 10, 10);
        Assert.Equal([0, 109, 109, 255], GetPixel(context, 5, 5));

        context.Filter = "none";
        Assert.Equal("none", context.Filter);
        context.FillRect(10, 0, 10, 10);
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 15, 5));
    }

    [Fact]
    public void CanvasFilter_AppliesThePrimitivesInOrder()
    {
        var (_, _, context) = Create(30, 10);

        // A shadow moved 10 pixels to the right, then the red component of the shape and of the shadow is halved
        context.Filter = new CanvasFilter(new object[]
        {
            new Dictionary<string, object?> { ["name"] = "dropShadow", ["dx"] = 10, ["dy"] = 0, ["stdDeviation"] = 0, ["floodColor"] = "#00f", ["floodOpacity"] = 0.5 },
            new Dictionary<string, object?>
            {
                ["name"] = "componentTransfer",
                ["funcR"] = new Dictionary<string, object?> { ["type"] = "linear", ["slope"] = 0.5, ["intercept"] = 0 },
            },
        });
        context.FillStyle = "#fff";
        context.FillRect(0, 0, 10, 10);

        Assert.Equal([128, 255, 255, 255], GetPixel(context, 5, 5));
        Assert.Equal([0, 0, 255, 128], GetPixel(context, 15, 5));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 25, 5));
    }

    [Fact]
    public void CanvasFilter_ConvertsTheValuesAsChromium()
    {
        var (_, _, context) = Create(40, 10);

        // A number of a pair is a number or a list of two numbers; null is 0 and the strings are converted to numbers
        context.Filter = new CanvasFilter(new Dictionary<string, object?> { ["name"] = "gaussianBlur", ["stdDeviation"] = new object?[] { "2", null } });
        context.FillStyle = "#000";
        context.FillRect(10, 0, 20, 10);

        // The blur is horizontal only: the top edge of the rectangle is not blurred
        Assert.True(GetPixel(context, 8, 0)[3] > 0);
        Assert.Equal(255, GetPixel(context, 20, 0)[3]);

        // The primitives without a name, or with an unknown name, are ignored
        context.Reset();
        context.Filter = new CanvasFilter(new object[] { new Dictionary<string, object?>(), new Dictionary<string, object?> { ["name"] = "unknown" } });
        context.FillRect(0, 0, 10, 10);
        Assert.Equal([0, 0, 0, 255], GetPixel(context, 5, 5));
    }

    [Theory]
    [InlineData("gaussianBlur", "stdDeviation", null)]
    [InlineData("gaussianBlur", "stdDeviation", "foo")]
    [InlineData("gaussianBlur", "stdDeviation", double.NaN)]
    [InlineData("dropShadow", "dx", double.PositiveInfinity)]
    [InlineData("dropShadow", "floodColor", "not a color")]
    [InlineData("colorMatrix", "values", "foo")]
    [InlineData("colorMatrix", "type", "unknown")]
    [InlineData("turbulence", "baseFrequency", -1)]
    [InlineData("turbulence", "stitchTiles", "unknown")]
    [InlineData("convolveMatrix", "divisor", 2)]
    public void CanvasFilter_InvalidDescriptionsThrow(string name, string key, object? value)
    {
        var description = new Dictionary<string, object?> { ["name"] = name };
        if (value is not null)
        {
            description[key] = value;
        }

        Assert.Throws<TypeErrorException>(() => new CanvasFilter(description));
    }

    [Fact]
    public void CanvasFilter_ColorMatricesApplyInSrgbOnDisplayP3Canvases()
    {
        var (_, _, context) = Create(20, 10, new CanvasRenderingContext2DSettings { ColorSpace = PredefinedColorSpace.DisplayP3 });
        context.Filter = new CanvasFilter(new Dictionary<string, object?> { ["name"] = "colorMatrix", ["type"] = "saturate", ["values"] = 0 });
        context.FillStyle = "#f00";
        context.FillRect(0, 0, 10, 10);

        // The gray of the sRGB red (0.213 * 255 = 54), read in sRGB
        var pixel = context.GetImageData(5, 5, 1, 1, new ImageDataSettings { ColorSpace = PredefinedColorSpace.Srgb }).Data.ToArray();
        Assert.All(pixel[..3], component => Assert.InRange(component, 53, 55));
    }

    [Fact]
    public void CanvasFilter_CyclicListsDoNotOverflowTheStack()
    {
        var (_, _, context) = Create(20, 10);
        var values = new List<object?>();
        values.Add(values);

        // A list that contains itself is converted once, as Array.prototype.join does: its string is "", which is the number 0
        context.Filter = new CanvasFilter(new object[]
        {
            new Dictionary<string, object?> { ["name"] = "gaussianBlur", ["stdDeviation"] = values },
            new Dictionary<string, object?> { ["name"] = "dropShadow", ["dx"] = values, ["dy"] = 0, ["stdDeviation"] = 0, ["floodColor"] = new object?[] { "red" } },
        });
        context.FillStyle = "#00f";
        context.FillRect(0, 0, 10, 10);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 5, 5));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 15, 5));
    }

    [Fact]
    public void CanvasFilter_CoversTheDrawingsThatTheShadowMovesOntoTheCanvas()
    {
        var (_, _, context) = Create(20, 10);
        context.Filter = new CanvasFilter(new Dictionary<string, object?> { ["name"] = "colorMatrix", ["values"] = new object[] { 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0 } });
        context.ShadowColor = "#00f";
        context.ShadowOffsetX = -100;
        context.FillStyle = "#f00";
        context.FillRect(100, 0, 10, 10);

        Assert.Equal([0, 0, 255, 255], GetPixel(context, 5, 5));

        // The same with a primitive of a filter graph
        context.Reset();
        context.Filter = new CanvasFilter(new Dictionary<string, object?>
        {
            ["name"] = "componentTransfer",
            ["funcR"] = new Dictionary<string, object?> { ["type"] = "linear", ["slope"] = 0.5, ["intercept"] = 0 },
        });
        context.ShadowColor = "#00f";
        context.ShadowOffsetX = -100;
        context.FillRect(100, 0, 10, 10);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 5, 5));

        // The same with a CSS filter
        context.Reset();
        context.Filter = "grayscale(0)";
        context.ShadowColor = "#00f";
        context.ShadowOffsetX = -100;
        context.FillRect(100, 0, 10, 10);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 5, 5));
    }

    [Fact]
    public void CanvasFilter_ReadsTheListsOnce()
    {
        var (_, _, context) = Create(30, 10);
        context.Filter = new CanvasFilter(new Dictionary<string, object?> { ["name"] = "dropShadow", ["dx"] = SinglePass(10), ["dy"] = 0, ["stdDeviation"] = 0, ["floodColor"] = "#00f" });
        context.FillStyle = "#f00";
        context.FillRect(0, 0, 10, 10);

        Assert.Equal([0, 0, 255, 255], GetPixel(context, 15, 5));

        static IEnumerable<object?> SinglePass(object value) => new SinglePassEnumerable(value);
    }

    /// <summary>A sequence that can be enumerated once: the next enumerations are empty.</summary>
    private sealed class SinglePassEnumerable(object value) : IEnumerable<object?>
    {
        private bool _enumerated;

        public IEnumerator<object?> GetEnumerator()
        {
            if (_enumerated)
                return Enumerable.Empty<object?>().GetEnumerator();

            _enumerated = true;
            return ((IEnumerable<object?>)[value]).GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void CanvasFilter_IsNotADescription()
    {
        Assert.Throws<TypeErrorException>(() => new CanvasFilter(null));
        Assert.Throws<TypeErrorException>(() => new CanvasFilter("blur(2px)"));
        Assert.Throws<TypeErrorException>(() => new CanvasFilter(new Dictionary<string, object?>
        {
            ["name"] = "convolveMatrix",
            ["kernelMatrix"] = new object[] { new object[] { 1, 0 }, new object[] { 0 } },
        }));
    }

    [Fact]
    public void CanvasFilter_ConvolutionAndTurbulence()
    {
        var (_, _, context) = Create(20, 10);

        // An edge detection kernel: the inside of the rectangle is transparent, its edges are not
        context.Filter = new CanvasFilter(new Dictionary<string, object?>
        {
            ["name"] = "convolveMatrix",
            ["kernelMatrix"] = new object[] { new object[] { 0, -1, 0 }, new object[] { -1, 4, -1 }, new object[] { 0, -1, 0 } },
            ["divisor"] = 1,
        });
        context.FillStyle = "#000";
        context.FillRect(2, 2, 16, 6);
        Assert.Equal(0, GetPixel(context, 10, 5)[3]);
        Assert.True(GetPixel(context, 2, 5)[3] > 0);

        // The noise replaces the drawings in the filter region
        context.Reset();
        context.Filter = new CanvasFilter(new Dictionary<string, object?> { ["name"] = "turbulence", ["baseFrequency"] = 0.2, ["numOctaves"] = 2, ["seed"] = 3 });
        context.FillRect(0, 0, 1, 1);
        var pixels = context.GetImageData(0, 0, 20, 10).Data.ToArray();
        Assert.Contains(pixels, value => value is > 0 and < 255);
    }

    [Fact]
    public void CanvasFilter_TurbulenceIsTheNoiseOfAnSvgFeTurbulenceElement()
    {
        var context = _pages.Load("<svg width=0 height=0><filter id=t><feTurbulence baseFrequency='0.05' numOctaves='2' seed='3'/></filter></svg><canvas id=a width=20 height=10></canvas><canvas id=b width=20 height=10></canvas>", scriptingEnabled: true);
        var filtered = (CanvasRenderingContext2D)((HtmlCanvasElement)context.Document!.GetElementById("a")!).GetContext("2d")!;
        var referenced = (CanvasRenderingContext2D)((HtmlCanvasElement)context.Document!.GetElementById("b")!).GetContext("2d")!;
        filtered.Filter = new CanvasFilter(new Dictionary<string, object?> { ["name"] = "turbulence", ["baseFrequency"] = 0.05, ["numOctaves"] = 2, ["seed"] = 3 });
        filtered.FillRect(0, 0, 1, 1);
        referenced.Filter = "url(#t)";
        referenced.FillRect(0, 0, 1, 1);
        Assert.Equal(referenced.GetImageData(0, 0, 20, 10).Data.ToArray(), filtered.GetImageData(0, 0, 20, 10).Data.ToArray());
    }

#pragma warning disable WEBPLATEXP0017 // The canvas layers are a proposal
    [Fact]
    public void CanvasFilter_IsTheFilterOfALayer()
    {
        var (_, _, context) = Create(30, 10);
        context.FillStyle = "#f00";

        // The description of a CanvasFilter applies to the layer, in the coordinates of its transformation matrix
        context.Translate(10, 0);
        context.BeginLayer(new BeginLayerOptions { Filter = new Dictionary<string, object?> { ["name"] = "dropShadow", ["dx"] = 10, ["dy"] = 0, ["stdDeviation"] = 0, ["floodColor"] = "#00f" } });
        context.FillRect(0, 0, 10, 10);
        context.EndLayer();
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 15, 5));
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 25, 5));

        // An invalid description throws, and does not open the layer
        Assert.Throws<TypeErrorException>(() => context.BeginLayer(new BeginLayerOptions { Filter = new Dictionary<string, object?> { ["name"] = "gaussianBlur" } }));
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(context.EndLayer).Name);
    }
#pragma warning restore WEBPLATEXP0017

    [Fact]
    public void CanvasFilter_FromScripts()
    {
        using var engine = TestScriptEngines.CreateDisposable();
        var page = _pages.Load("""
            <canvas id=c width=20 height=10></canvas>
            <script>
            const ctx = document.getElementById('c').getContext('2d');
            const results = [];
            ctx.filter = new CanvasFilter([{name: 'colorMatrix', type: 'saturate', values: '0'}, {name: 'dropShadow', dx: [10], dy: null, stdDeviation: [0, false], floodColor: 'lime'}]);
            results.push(String(ctx.filter));
            ctx.fillStyle = '#f00';
            ctx.fillRect(0, 0, 10, 10);
            for (const description of [{name: 'gaussianBlur', stdDeviation: [1, 2, 3]}, {name: 'gaussianBlur', stdDeviation: undefined}, 'foo']) {
              try { new CanvasFilter(description); results.push('no error'); } catch (e) { results.push(e.name); }
            }
            document.title = results.join(',');
            </script>
            """, scriptEngine: engine);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;

        Assert.Equal("[object CanvasFilter],TypeError,TypeError,TypeError", page.Document.Title);
        Assert.Equal([54, 54, 54, 255], GetPixel(context, 5, 5));
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 15, 5));
    }
#pragma warning restore WEBPLATEXP0021

    [Theory]
    [InlineData("<img src='/a.png' style='display: block'>", "painted")]
    [InlineData("<img src='https://other.example/a.png' style='display: block'>", "omitted")]
    [InlineData("<div style='width: 1px; height: 1px; background: url(https://other.example/a.png)'></div>", "omitted")]
    [InlineData("<div style='width: 1px; height: 1px; background: url(/redirect.png)'></div>", "omitted")]
    [InlineData("<svg width=1 height=1 style='display: block'><image href='https://other.example/a.png' width=1 height=1 /></svg>", "omitted")]
    [InlineData("<iframe src='https://other.example/a.html' style='display: block; width: 10px; height: 10px; border: 0'></iframe>", "omitted")]
    [InlineData("<iframe src='/a.html' style='display: block; width: 10px; height: 10px; border: 0'></iframe>", "painted")]
    [InlineData("<iframe srcdoc=\"<body style='margin: 0'><img src='/a.png' style='display: block'>\" style='display: block; width: 10px; height: 10px; border: 0'></iframe>", "painted")]
    [InlineData("<iframe srcdoc=\"<body style='margin: 0'><img src='https://other.example/a.png' style='display: block'>\" style='display: block; width: 10px; height: 10px; border: 0'></iframe>", "omitted")]
    [InlineData("<iframe srcdoc=\"<body style='margin: 0'><iframe src='https://other.example/a.html' style='display: block; width: 10px; height: 10px; border: 0'></iframe>\" style='display: block; width: 10px; height: 10px; border: 0'></iframe>", "omitted")]
    [InlineData("<div style='width: 1px; height: 1px; filter: url(#f)'></div><svg width=0 height=0><filter id=f x=0 y=0 width=1 height=1><feImage href='/a.png' preserveAspectRatio=none /></filter></svg>", "painted")]
    [InlineData("<div style='width: 1px; height: 1px; filter: url(#f)'></div><svg width=0 height=0><filter id=f x=0 y=0 width=1 height=1><feImage href='https://other.example/a.png' preserveAspectRatio=none /></filter></svg>", "omitted")]
    [InlineData("<div style='width: 1px; height: 1px; backdrop-filter: url(#f)'></div><svg width=0 height=0><filter id=f x=0 y=0 width=1 height=1><feImage href='/a.png' preserveAspectRatio=none /></filter></svg>", "painted")]
    [InlineData("<div style='width: 1px; height: 1px; backdrop-filter: url(#f)'></div><svg width=0 height=0><filter id=f x=0 y=0 width=1 height=1><feImage href='https://other.example/a.png' preserveAspectRatio=none /></filter></svg>", "omitted")]
    public void DrawElementImage_SnapshotLeavesOutTheContentOfOtherOrigins(string content, string expected)
    {
        _pages.Resources["/a.png"] = (TestPages.CreatePng(1, 1, Colors.Red), "image/png");
        _pages.Resources["/a.html"] = ("<body style='margin: 0; background: red'>"u8.ToArray(), "text/html");
        _pages.Redirects["/redirect.png"] = "https://other.example/a.png";
        var page = _pages.Load($"""
            <canvas id=c width=20 height=20 content=drawable>
              <div drawable id=d style="width: 20px; height: 20px">{content}</div>
            </canvas>
            """, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var element = page.Document.GetElementById("d")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        page.EventLoop.RunUntilIdle();

        // The images that are not CORS-same-origin and the documents of other origins are not painted in the snapshot (as in the
        // proposal), also in the nested documents of the same origin
        context.DrawElementImage(element, 0, 0);
        AssertSnapshot();

        // An element image keeps the content and the taint of its snapshot
        var image = canvas.CaptureElementImage(element);
        canvas.Width = 20;
        context.DrawElementImage(image, 0, 0);
        AssertSnapshot();

        void AssertSnapshot()
        {
            switch (expected)
            {
                case "tainted":
                    Assert.Equal("SecurityError", Assert.Throws<DomException>(() => context.GetImageData(0, 0, 1, 1)).Name);
                    break;
                case "painted":
                    Assert.Equal([255, 0, 0, 255], GetPixel(context, 0, 0));
                    break;
                default:
                    Assert.Equal([0, 0, 0, 0], GetPixel(context, 0, 0));
                    break;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawElementImage_VisitedLinkInADeeplyNestedDocumentIsPaintedWithItsUnvisitedColors(bool visited)
    {
        // The nested documents of the same origin are painted again for the snapshot, with the unvisited colors of their links
        _pages.Resources["/a.html"] = ("<body style='margin: 0'><iframe id=g src='/b.html' style='display: block; border: 0; width: 10px; height: 10px'></iframe>"u8.ToArray(), "text/html");
        _pages.Resources["/b.html"] = ("<style>body { margin: 0 } a { display: block; width: 10px; height: 10px } a:link { background: rgb(255, 0, 0) } a:visited { background: rgb(0, 0, 255) }</style><a id=l href=''></a>"u8.ToArray(), "text/html");
        var page = _pages.Load("""
            <canvas id=c width=20 height=20 content=drawable>
              <div drawable id=d style="width: 20px; height: 20px"><iframe id=f src='/a.html' style='display: block; border: 0; width: 10px; height: 10px'></iframe></div>
            </canvas>
            """, scriptingEnabled: true, visitedLinks: visited ? new InMemoryVisitedLinkStore() : null);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var element = page.Document.GetElementById("d")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;

        void Render()
        {
            for (var i = 0; i < 4; i++)
            {
                _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
                page.EventLoop.RunUntilIdle();
            }
        }

        Render();
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 5, 5));

        // Whether the link is visited does not change the snapshot: no paint event is fired when its URL changes
        var events = new List<string>();
        canvas.OnPaint = e => events.Add(string.Join('+', ((CanvasPaintEvent)e).ChangedElements.Select(changed => changed.Id)));
        var nested = ((HtmlIFrameElement)page.Document.GetElementById("f")!).ContentDocument!;
        var link = ((HtmlIFrameElement)nested.GetElementById("g")!).ContentDocument!.GetElementById("l")!;
        link.SetAttribute("href", "/unvisited.html");
        Render();
        link.SetAttribute("href", "");
        Render();
        Assert.Empty(events);
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 5, 5));
    }

    [Fact]
    public void PaintEvent_ChangesOfDocumentsOfAnotherOriginDoNotChangeTheSnapshot()
    {
        // The documents of other origins are left out of the snapshots, also when they are nested in a document of the same
        // origin: their changes, and the paint events of their canvases, do not fire the paint event of the canvas
        _pages.Resources["/a.html"] = ("<body style='margin: 0'><iframe id=x src='https://other.example/b.html' style='display: block; border: 0; width: 5px; height: 5px'></iframe>"u8.ToArray(), "text/html");
        _pages.Resources["/b.html"] = ("<body style='margin: 0; background: red'><canvas id=n width=5 height=5></canvas>"u8.ToArray(), "text/html");
        var page = _pages.Load("""
            <canvas id=c width=20 height=20 content=drawable>
              <div drawable id=d style="width: 20px; height: 20px"><iframe id=f src='/a.html' style='display: block; border: 0; width: 10px; height: 10px'></iframe><iframe id=g src='https://other.example/b.html' style='display: block; border: 0; width: 10px; height: 10px'></iframe></div>
            </canvas>
            """, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var element = page.Document.GetElementById("d")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;

        void Render()
        {
            for (var i = 0; i < 4; i++)
            {
                _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
                page.EventLoop.RunUntilIdle();
            }
        }

        Render();
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 2, 2));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 2, 12));

        var events = new List<string>();
        canvas.OnPaint = e => events.Add(string.Join('+', ((CanvasPaintEvent)e).ChangedElements.Select(changed => changed.Id)));
        var sameOrigin = ((HtmlIFrameElement)page.Document.GetElementById("f")!).ContentDocument!;
        Document[] otherOrigins = [NavigableContainers.GetContentNavigable(sameOrigin.GetElementById("x")!)!.Document!, NavigableContainers.GetContentNavigable(page.Document.GetElementById("g")!)!.Document!];
        foreach (var other in otherOrigins)
        {
            Assert.False(Document.IsSameOrigin(other, page.Document));
            other.Body!.SetAttribute("style", "margin: 0; background: lime");
            ((HtmlCanvasElement)other.GetElementById("n")!).RequestPaint();
            Render();
        }

        Assert.Empty(events);

        // A change of the document of the same origin changes the snapshot
        sameOrigin.Body!.SetAttribute("style", "margin: 0; background: blue");
        Render();
        Assert.Equal(["d"], events);
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 7, 7));
        Assert.Equal([0, 0, 0, 0], GetPixel(context, 2, 12));
    }

    [Theory]
    [InlineData("/a.png", true)]
    [InlineData("https://other.example/a.png", false)]
    public void Filter_FeImage_TaintsTheCanvasWithAnImageOfAnotherOrigin(string url, bool originClean)
    {
        _pages.Resources["/a.png"] = (TestPages.CreatePng(1, 1, Colors.Red), "image/png");
        var page = _pages.Load($"""
            <canvas id=c width=20 height=20></canvas>
            <svg width=0 height=0><filter id=f x=0 y=0 width=1 height=1><feImage href='{url}' preserveAspectRatio=none /></filter></svg>
            """, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        page.EventLoop.RunUntilIdle();

        context.Filter = "url(#f)";
        context.FillRect(0, 0, 20, 20);

        if (originClean)
        {
            Assert.Equal([255, 0, 0, 255], GetPixel(context, 10, 10));
        }
        else
        {
            Assert.Equal("SecurityError", Assert.Throws<DomException>(() => context.GetImageData(0, 0, 1, 1)).Name);
        }
    }

    [Fact]
    public void DrawElementImage_DrawsTheCurrentBitmapOfTheNestedCanvases()
    {
        var page = _pages.Load("""
            <canvas id=c width=20 height=10 content=drawable>
              <div drawable id=d style="width: 20px; height: 10px; background: red"><canvas id=n width=10 height=10 style="display: block"></canvas></div>
            </canvas>
            """, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var nested = (HtmlCanvasElement)page.Document.GetElementById("n")!;
        var element = page.Document.GetElementById("d")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;
        var events = new List<string>();
        canvas.OnPaint = e => events.Add(string.Join('+', ((CanvasPaintEvent)e).ChangedElements.Select(changed => changed.Id)));

        void Render()
        {
            _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
            page.EventLoop.RunUntilIdle();
        }

        // (the canvases are rendered when scripting is enabled)
        Render();
        Assert.Equal(["d"], events);

        // The snapshot was recorded before the nested canvas had a context: it draws its current bitmap
        var nestedContext = (CanvasRenderingContext2D)nested.GetContext("2d")!;
        nestedContext.FillStyle = "blue";
        nestedContext.FillRect(0, 0, 10, 10);
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 5, 5));
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 15, 5));

        // A change of the bitmap changes the snapshot once
        Render();
        Render();
        Assert.Equal(["d", "d"], events);

        // An element image draws the bitmap of the nested canvas when it was captured
        var image = canvas.CaptureElementImage(element);
        nestedContext.FillStyle = "lime";
        nestedContext.FillRect(0, 0, 10, 10);
        context.DrawElementImage(image, 0, 0);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 5, 5));
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 5, 5));
    }

    [Fact]
    public void DrawElementImage_DrawsTheCanvasThatReplacedANestedCanvas()
    {
        var page = _pages.Load("""
            <canvas id=c width=20 height=10 content=drawable>
              <div drawable id=d style="width: 20px; height: 10px; background: red"><canvas id=n width=10 height=10 style="display: block"></canvas></div>
            </canvas>
            """, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var nested = (HtmlCanvasElement)page.Document.GetElementById("n")!;
        var element = page.Document.GetElementById("d")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;
        var nestedContext = (CanvasRenderingContext2D)nested.GetContext("2d")!;
        nestedContext.FillStyle = "blue";
        nestedContext.FillRect(0, 0, 10, 10);

        void Render()
        {
            _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
            page.EventLoop.RunUntilIdle();
        }

        Render();
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 5, 5));

        // A canvas with the same size and ID at the same place does not change the display list of the element: its snapshot draws the new canvas
        var replacement = (HtmlCanvasElement)page.Document.CreateElement("canvas");
        replacement.Width = 10;
        replacement.Height = 10;
        replacement.SetAttribute("style", "display: block");
        replacement.Id = "n";
        var replacementContext = (CanvasRenderingContext2D)replacement.GetContext("2d")!;
        replacementContext.FillStyle = "lime";
        replacementContext.FillRect(0, 0, 10, 10);
        nested.ReplaceWith(replacement);
        Render();
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 5, 5));
    }

    [Fact]
    public void DrawElementImage_KeepsTheWideGamutColorsInADisplayP3Canvas()
    {
        var page = _pages.Load("""
            <canvas id=c width=20 height=10 content=drawable>
              <div drawable id=d style="width: 10px; height: 10px; background: color(display-p3 1 0 0)"></div>
            </canvas>
            """, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var element = page.Document.GetElementById("d")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d", new CanvasRenderingContext2DSettings { ColorSpace = PredefinedColorSpace.DisplayP3 })!;
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        page.EventLoop.RunUntilIdle();

        context.DrawElementImage(element, 0, 0);
        context.FillStyle = "color(display-p3 1 0 0)";
        context.FillRect(10, 0, 10, 10);
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 15, 5));
        Assert.Equal(GetPixel(context, 15, 5), GetPixel(context, 5, 5));
    }

    [Fact]
    public void DrawElementImage_HasTheColorsOfTheElementInThePage()
    {
        // The edges of the circle and the translucent background are rounded once, as in the page
        var page = _pages.Load("""
            <style>
              body { margin: 0 }
              div { box-sizing: border-box; width: 50px; height: 50px; border: 1px solid black; border-radius: 25px; background: rgb(10 200 30 / 0.3); backdrop-filter: invert(1) }
              #page { position: absolute; left: 0; top: 100px; width: 100px; height: 100px; background: green; border: 0; border-radius: 0; backdrop-filter: none }
            </style>
            <canvas id=c width=100 height=100 content=drawable style="position: absolute; left: 0; top: 0"><div drawable id=d></div></canvas>
            <div id=page><div></div></div>
            """, height: 200, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        page.EventLoop.RunUntilIdle();
        context.FillStyle = "green";
        context.FillRect(0, 0, 100, 100);
        context.DrawElementImage(page.Document.GetElementById("d")!, 0, 0);

        using var screenshot = page.TakeScreenshot();
        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 100; x++)
            {
                Assert.Equal(screenshot.GetPixel(x, y + 100), screenshot.GetPixel(x, y));
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Arc_HasTheShapeAndTheColorsOfABoxWithRoundedCorners(bool drawsElement, bool readsPixels)
    {
        // The element drawn over the circle is composited with the pixels of the circle before they are rounded to 8 bits
        var page = _pages.Load("""
            <style>
              body { margin: 0 } canvas, body > div { position: absolute; top: 0; width: 100px; height: 100px } canvas { left: 0 }
              .circle { position: absolute; width: 100px; height: 100px; border-radius: 50px; background: lightgreen }
              .over { position: absolute; width: 100px; height: 100px; background: rgb(128 128 128 / 0.3) }
            </style>
            <canvas id=c width=100 height=100 content=drawable><div drawable id=d class=over></div></canvas>
            <div style="left: 100px; background: green"><div class=circle></div><div class=over id=o></div></div>
            """, scriptingEnabled: true);
        var context = (CanvasRenderingContext2D)((HtmlCanvasElement)page.Document!.GetElementById("c")!).GetContext("2d")!;
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        page.EventLoop.RunUntilIdle();
        context.FillStyle = "green";
        context.FillRect(0, 0, 100, 100);
        context.FillStyle = "lightgreen";
        context.BeginPath();
        context.Arc(50, 50, 50, 0, 2 * Math.PI);
        context.Fill();
        if (readsPixels)
        {
            // (the pixels that are read are rounded, not the ones of the canvas)
            _ = context.GetImageData(0, 0, 100, 100);
        }

        if (drawsElement)
        {
            context.DrawElementImage(page.Document.GetElementById("d")!, 0, 0);
        }
        else
        {
            page.Document.GetElementById("o")!.Remove();
        }

        using var screenshot = page.TakeScreenshot();
        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 100; x++)
            {
                Assert.Equal(screenshot.GetPixel(x + 100, y), screenshot.GetPixel(x, y));
            }
        }
    }

    [Fact]
    public void PaintEvent_DomChangesAreDisplayedByTheNextRenderingUpdate()
    {
        var page = _pages.Load("""
            <style>body { margin: 0 } canvas, div { position: absolute; top: 0 } canvas { left: 0 } div { left: 50px; width: 50px; height: 50px }</style>
            <canvas id=c width=50 height=50></canvas>
            <div id=d style="background: green"></div>
            """, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var div = page.Document.GetElementById("d")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;
        var events = 0;
        canvas.AddEventListener("paint", _ =>
        {
            events++;
            context.FillStyle = "blue";
            context.FillRect(0, 0, 50, 50);
            div.SetAttribute("style", "background: red");
        });
        canvas.RequestPaint();
        NextFrame();
        Assert.Equal(1, events);
        AssertColors(Colors.Blue, Colors.Green);

        // The layout and the styles are the current ones, and the next rendering update displays them without another paint event
        Assert.Equal("rgb(255, 0, 0)", page.Document.DefaultView!.GetComputedStyle(div).GetPropertyValue("background-color"));
        NextFrame();
        Assert.Equal(1, events);
        AssertColors(Colors.Blue, Colors.Red);

        // A change made after the rendering update is displayed, with the ones of the paint event
        div.SetAttribute("style", "background: green");
        NextFrame();
        canvas.RequestPaint();
        NextFrame();
        Assert.Equal(2, events);
        AssertColors(Colors.Blue, Colors.Green);
        div.SetAttribute("style", "background: black");
        AssertColors(Colors.Blue, Colors.Black);

        void NextFrame()
        {
            _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
            page.EventLoop.RunUntilIdle();
        }

        void AssertColors(Rgba32 canvasColor, Rgba32 divColor)
        {
            using var screenshot = page.TakeScreenshot();
            Assert.Equal(canvasColor, screenshot.GetPixel(25, 25));
            Assert.Equal(divColor, screenshot.GetPixel(75, 25));
        }
    }

    [Fact]
    public void DrawElementImage_BlurredShadowOnATransparentCanvasHasTheColorsOfThePage()
    {
        var page = _pages.Load("""
            <style>body { margin: 0 } canvas, body > div { position: absolute; top: 0 } canvas { left: 0 } div { width: 40px; height: 40px; box-shadow: 0 0 20px 5px hotpink }</style>
            <canvas id=c width=100 height=100 content=drawable><div drawable id=d></div></canvas>
            <div style="left: 130px; top: 30px"></div>
            """, scriptingEnabled: true);
        var context = (CanvasRenderingContext2D)((HtmlCanvasElement)page.Document!.GetElementById("c")!).GetContext("2d")!;
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        page.EventLoop.RunUntilIdle();
        context.DrawElementImage(page.Document.GetElementById("d")!, -30, -30, 100, 100, 0, 0);

        using var screenshot = page.TakeScreenshot();
        Assert.NotEqual(new Rgba32(255, 255, 255, 255), screenshot.GetPixel(25, 50));
        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 100; x++)
            {
                Assert.Equal(screenshot.GetPixel(x + 100, y), screenshot.GetPixel(x, y));
            }
        }
    }

    [Fact]
    public void DrawElementImage_HalfOpacityOnATransparentCanvasHasTheColorOfThePage()
    {
        var page = _pages.Load("""
            <style>body { margin: 0 } canvas, body > div { position: absolute; top: 0 } div { width: 50px; height: 50px; background: green; opacity: 0.5 }</style>
            <canvas id=c width=50 height=50 content=drawable style="left: 0"><div drawable id=d></div></canvas>
            <div style="left: 50px"></div>
            """, scriptingEnabled: true);
        var context = (CanvasRenderingContext2D)((HtmlCanvasElement)page.Document!.GetElementById("c")!).GetContext("2d")!;
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        page.EventLoop.RunUntilIdle();
        context.DrawElementImage(page.Document.GetElementById("d")!, 0, 0);

        using var screenshot = page.TakeScreenshot();
        Assert.Equal(new Rgba32(128, 192, 128, 255), screenshot.GetPixel(75, 25));
        Assert.Equal(new Rgba32(128, 192, 128, 255), screenshot.GetPixel(25, 25));
    }

#pragma warning disable WEBPLATEXP0017 // The canvas layers are a proposal
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DropShadow_HasTheColorsOfTheCssFilterInThePage(bool layer)
    {
        var page = _pages.Load("""
            <style>body { margin: 0 } canvas, div { position: absolute; left: 0 }</style>
            <canvas id=c width=140 height=140 style="top: 0"></canvas>
            <div style="top: 140px; width: 140px; height: 50px; background: teal"></div>
            <div style="left: 20px; top: 160px; width: 80px; height: 80px; background: crimson; filter: drop-shadow(9px 12px 3px purple)"></div>
            """, height: 280, scriptingEnabled: true);
        var context = (CanvasRenderingContext2D)((HtmlCanvasElement)page.Document!.GetElementById("c")!).GetContext("2d")!;
        context.FillStyle = "teal";
        context.FillRect(0, 0, 140, 50);
        context.FillStyle = "crimson";
        context.Filter = "drop-shadow(9px 12px 3px purple)";
        if (layer)
        {
            context.BeginLayer();
        }

        context.FillRect(20, 20, 80, 80);
        if (layer)
        {
            context.EndLayer();
        }

        using var screenshot = page.TakeScreenshot();
        for (var y = 0; y < 50; y++)
        {
            for (var x = 0; x < 140; x++)
            {
                Assert.Equal(screenshot.GetPixel(x, y + 140), screenshot.GetPixel(x, y));
            }
        }
    }

    [Theory]
    [InlineData("black")]
    [InlineData("rgba(10, 200, 30, 0.3)")]
    public void DropShadow_ReadingThePixelsDoesNotChangeThem(string shadowColor)
    {
        Assert.Equal(Draw(reads: false), Draw(reads: true));

        byte[] Draw(bool reads)
        {
            var (_, _, context) = Create();
            context.FillStyle = "rgba(0, 0, 0, 0.5)";
            context.FillRect(0, 0, 30, 30);
            Read();
            context.Filter = $"drop-shadow(3px 3px 2px {shadowColor})";
            context.FillStyle = "rgba(200, 100, 50, 0.5)";
            context.FillRect(20, 20, 20, 20);
            Read();
            context.FillRect(25, 25, 20, 20);
            Read();
            context.Filter = "none";
            context.FillRect(10, 10, 30, 30);
            return context.GetImageData(0, 0, 60, 60).Data.ToArray();

            void Read()
            {
                if (reads)
                {
                    _ = context.GetImageData(0, 0, 1, 1);
                }
            }
        }
    }

    [Fact]
    public void DropShadow_DrawImageOfTheCanvasDrawsThePixelsThatAreRead()
    {
        var (_, canvas, context) = Create(60, 60);
        context.Filter = "drop-shadow(3px 3px 2px rgba(10, 200, 30, 0.5))";
        context.FillStyle = "rgba(200, 100, 50, 0.5)";
        context.FillRect(10, 10, 30, 30);
        var (_, copy, copyContext) = Create(60, 60);
        copyContext.PutImageData(context.GetImageData(0, 0, 60, 60), 0, 0);
        Assert.Equal(DrawOnWhite(copy), DrawOnWhite(canvas));

        byte[] DrawOnWhite(HtmlCanvasElement source)
        {
            var (_, _, target) = Create(60, 60);
            target.FillStyle = "white";
            target.FillRect(0, 0, 60, 60);
            target.DrawImage(source, 0, 0);
            return target.GetImageData(0, 0, 60, 60).Data.ToArray();
        }
    }

    [Fact]
    public void DropShadow_KeepsThePixelsThatAreNotDrawn()
    {
        // The straight components of translucent pixels are not changed by the drawings elsewhere on the canvas
        var (_, _, context) = Create(40, 40);
        var data = context.CreateImageData(40, 40);
        for (var i = 0; i < data.Data.Length; i++)
        {
            data.Data.Span[i] = (byte)(i * 7);
        }

        context.PutImageData(data, 0, 0);
        var expected = context.GetImageData(0, 0, 40, 10).Data.ToArray();
        context.Filter = "drop-shadow(2px 2px 0px red)";
        context.FillRect(10, 20, 10, 10);
        Assert.Equal(expected, context.GetImageData(0, 0, 40, 10).Data.ToArray());
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 21, 31));
    }
#pragma warning restore WEBPLATEXP0017

    [Fact]
    public void DrawElementImage_AChangeInANestedIframeChangesTheSnapshot()
    {
        var page = _pages.Load("""
            <canvas id=c width=20 height=10 content=drawable>
              <div drawable id=d style="width: 20px; height: 10px"><iframe id=f style="border: 0; width: 20px; height: 10px; display: block" srcdoc="<!DOCTYPE html><body style='margin: 0; background: red'>"></iframe></div>
            </canvas>
            """, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var element = page.Document.GetElementById("d")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;

        void Render()
        {
            for (var i = 0; i < 4; i++)
            {
                _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
                page.EventLoop.RunUntilIdle();
            }
        }

        Render();
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([255, 0, 0, 255], GetPixel(context, 5, 5));

        var events = new List<string>();
        canvas.OnPaint = e => events.Add(string.Join('+', ((CanvasPaintEvent)e).ChangedElements.Select(changed => changed.Id)));
        Render();
        Assert.Empty(events);

        ((HtmlIFrameElement)page.Document.GetElementById("f")!).ContentDocument!.Body!.SetAttribute("style", "margin: 0; background: lime");
        Render();
        Assert.Equal(["d"], events);
        context.DrawElementImage(element, 0, 0);
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 5, 5));
    }

    [Fact]
    public void DrawElementImage_InlineDrawableElement()
    {
        var page = _pages.Load("""
            <canvas id=c width=50 height=50 content=drawable>
              <div style="width: 20px"><span drawable id=d style="color: lime">X XX<span style="position: fixed; left: 5px; top: 30px; width: 5px; height: 5px; background: blue"></span></span></div>
            </canvas>
            """, scriptingEnabled: true);
        var canvas = (HtmlCanvasElement)page.Document!.GetElementById("c")!;
        var element = page.Document.GetElementById("d")!;
        var context = (CanvasRenderingContext2D)canvas.GetContext("2d")!;
        _pages.Clock.Advance(TimeSpan.FromMilliseconds(20));
        page.EventLoop.RunUntilIdle();

        // The fragments of the element on its two lines, and its fixed positioned descendant, which it contains
        context.DrawElementImage(element, 0, 0, 40, 40, 0, 0);
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 5, 5));
        Assert.Equal([0, 255, 0, 255], GetPixel(context, 15, 15));
        Assert.Equal([0, 0, 255, 255], GetPixel(context, 7, 32));
    }
}
