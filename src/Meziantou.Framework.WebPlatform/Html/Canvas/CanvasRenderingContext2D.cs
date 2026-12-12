using System.Globalization;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The 2D rendering context of a <c>canvas</c> element (https://html.spec.whatwg.org/multipage/canvas.html#canvasrenderingcontext2d):
/// <c>canvas.getContext("2d")</c>. The drawing is rasterized by the rendering backend of the browsing context; the bitmap is
/// painted in the box of the canvas.
/// </summary>
/// <seealso href="https://html.spec.whatwg.org/multipage/canvas.html#canvasrenderingcontext2d"/>
[IdlInterface("CanvasRenderingContext2D", "https://html.spec.whatwg.org/multipage/canvas.html#canvasrenderingcontext2d")]
public sealed class CanvasRenderingContext2D : CanvasRenderingContext2DBase
{
    internal CanvasRenderingContext2D(HtmlCanvasElement canvas, CanvasBitmap bitmap, CanvasRenderingContext2DSettings settings)
        : base(bitmap, settings)
    {
        Canvas = canvas;
    }

    /// <summary>Gets the canvas element of the context (https://html.spec.whatwg.org/multipage/canvas.html#dom-context-2d-canvas).</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/canvas.html#dom-context-2d-canvas"/>
    [IdlMember("canvas", "https://html.spec.whatwg.org/multipage/canvas.html#dom-context-2d-canvas")]
    public HtmlCanvasElement Canvas { get; }

    /// <inheritdoc/>
    internal override HtmlCanvasElement? CanvasElement => Canvas;

    /// <inheritdoc/>
    internal override GlobalScope? Global => Canvas.RelevantGlobal;

    /// <inheritdoc/>
    private protected override void OnBitmapChanged() => Canvas.OnBitmapChanged();
}

/// <summary>
/// The 2D rendering context of an <see cref="OffscreenCanvas"/> (https://html.spec.whatwg.org/multipage/canvas.html#offscreencanvasrenderingcontext2d):
/// the same drawing as <see cref="CanvasRenderingContext2D"/>, without the focus rings; it is available in the workers.
/// </summary>
/// <seealso href="https://html.spec.whatwg.org/multipage/canvas.html#offscreencanvasrenderingcontext2d"/>
[IdlInterface("OffscreenCanvasRenderingContext2D", "https://html.spec.whatwg.org/multipage/canvas.html#offscreencanvasrenderingcontext2d")]
public sealed class OffscreenCanvasRenderingContext2D : CanvasRenderingContext2DBase
{
    internal OffscreenCanvasRenderingContext2D(OffscreenCanvas canvas, CanvasBitmap bitmap, CanvasRenderingContext2DSettings settings)
        : base(bitmap, settings)
    {
        Canvas = canvas;
    }

    /// <summary>Gets the canvas of the context (https://html.spec.whatwg.org/multipage/canvas.html#dom-offscreencontext2d-canvas).</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/canvas.html#dom-offscreencontext2d-canvas"/>
    [IdlMember("canvas", "https://html.spec.whatwg.org/multipage/canvas.html#dom-offscreencontext2d-canvas")]
    public OffscreenCanvas Canvas { get; }

    /// <inheritdoc/>
    internal override HtmlCanvasElement? CanvasElement => null;

    /// <inheritdoc/>
    internal override GlobalScope? Global => Canvas.RelevantGlobal;

    /// <inheritdoc/>
    private protected override void OnBitmapChanged() => Canvas.OnBitmapChanged();
}

/// <summary>A canvas whose bitmap a rendering context draws: a <c>canvas</c> element or an <see cref="OffscreenCanvas"/>.</summary>
internal interface ICanvasHost
{
    /// <summary>The width of the bitmap in pixels.</summary>
    int BitmapWidth { get; }

    /// <summary>The height of the bitmap in pixels.</summary>
    int BitmapHeight { get; }

    /// <summary>Called when the pixels of the bitmap changed.</summary>
    void OnBitmapChanged();
}

/// <summary>The creation of the 2D contexts, and the serialization of the bitmaps of the canvases as image files.</summary>
internal static class CanvasContexts
{
    /// <summary>
    /// Creates a 2D context for a canvas of the given size (https://html.spec.whatwg.org/multipage/canvas.html#2d-context-creation-algorithm),
    /// or returns null when there is no rendering backend or the canvas feature is disabled.
    /// </summary>
    /// <param name="global">The global object of the canvas.</param>
    /// <param name="backend">The rendering backend, or null for the one of <paramref name="global"/>.</param>
    /// <param name="width">The width of the canvas.</param>
    /// <param name="height">The height of the canvas.</param>
    /// <param name="settings">The settings of the context.</param>
    /// <param name="keepsPagePrecision">Whether the content of the page is drawn on the canvas (see <see cref="RenderingSurfaceOptions.KeepsPagePrecision"/>).</param>
    public static CanvasBitmap? CreateBitmap(GlobalScope? global, RenderingBackend? backend, int width, int height, CanvasRenderingContext2DSettings settings, bool keepsPagePrecision = false)
    {
        backend ??= global?.Options.RenderingBackend;
        if (backend is null || (global is not null && !global.Options.EffectiveFeatures.CanvasEnabled))
            return null;

        var colorSpace = settings.ColorSpace is PredefinedColorSpace.DisplayP3 or PredefinedColorSpace.DisplayP3Linear ? RenderingColorSpace.DisplayP3 : RenderingColorSpace.Srgb;
        return new CanvasBitmap(backend, width, height, new RenderingSurfaceOptions(settings.Alpha, colorSpace, settings.WillReadFrequently) { ColorType = settings.ColorType, KeepsPagePrecision = keepsPagePrecision });
    }

    /// <summary>
    /// Serializes a bitmap as a file (https://html.spec.whatwg.org/multipage/canvas.html#a-serialisation-of-the-bitmap-as-a-file):
    /// PNG (encoded by the library), JPEG or WebP (encoded by the rendering backend); the other types are serialized as PNG.
    /// Returns the bytes and the MIME type of the file, or null when the bitmap has no pixels.
    /// </summary>
    /// <param name="pixels">The pixels of the bitmap.</param>
    /// <param name="type">The requested MIME type (compared ASCII case-insensitively).</param>
    /// <param name="quality">The quality of the lossy formats from 0 to 1, else (or null) the default quality.</param>
    /// <param name="backend">The rendering backend that encodes the lossy formats, or null.</param>
    /// <param name="toneMapping">
    /// The tone mapping of the bitmap: the colors of an <see cref="CanvasToneMappingMode.Extended"/> bitmap that are brighter
    /// than the white are kept, in a high dynamic range image, instead of being clipped.
    /// </param>
    public static (byte[] Data, string MimeType)? Serialize(BitmapPixels pixels, string? type, double? quality, RenderingBackend? backend, CanvasToneMappingMode toneMapping = CanvasToneMappingMode.Standard)
    {
        if (pixels.Width == 0 || pixels.Height == 0)
            return null;

        var measure = WebPlatformTelemetry.StartImageEncode(WebPlatformTelemetry.ImagePurposeCanvas, pixels.Width, pixels.Height);
        (byte[] Data, string MimeType)? result = null;
        Exception? exception = null;
        try
        {
            result = SerializeCore(pixels, type, quality, backend, toneMapping);
            return result;
        }
        catch (Exception ex)
        {
            exception = ex;
            throw;
        }
        finally
        {
            WebPlatformTelemetry.StopImageEncode(measure, WebPlatformTelemetry.ImagePurposeCanvas, result?.MimeType, exception);
        }
    }

    private static (byte[] Data, string MimeType) SerializeCore(BitmapPixels pixels, string? type, double? quality, RenderingBackend? backend, CanvasToneMappingMode toneMapping)
    {

        var mimeType = InfraAscii.ToAsciiLowercase(type ?? "image/png");
        var isHdr = toneMapping == CanvasToneMappingMode.Extended && pixels.PixelFormat == ImageDataPixelFormat.RgbaFloat16 && HdrPixels.HasHighlights(pixels.PixelBytes);
        if (mimeType is "image/jpeg" or "image/webp" && backend is not null)
        {
            if (isHdr && backend.EncodeHdrImage(pixels.Width, pixels.Height, pixels.PixelBytes, mimeType, quality is >= 0 and <= 1 ? quality : null, pixels.ColorSpace) is { } encodedHdr)
                return (encodedHdr, mimeType);

            if (backend.EncodeImage(pixels.Width, pixels.Height, pixels.Rgba, mimeType, quality is >= 0 and <= 1 ? quality : null, pixels.ColorSpace) is { } encoded)
                return (encoded, mimeType);
        }

        if (isHdr)
        {
            var samples = HdrPixels.ToPq(pixels.PixelBytes, pixels.ColorSpace, out var maxContentLightLevel, out var maxFrameAverageLightLevel);
            var rgba = new byte[samples.Length * 2];
            for (var i = 0; i < samples.Length; i++)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(rgba.AsSpan(i * 2), samples[i]);
            }

            return (PngEncoder.EncodePq(pixels.Width, pixels.Height, rgba, HdrPixels.GetColorPrimaries(pixels.ColorSpace), maxContentLightLevel, maxFrameAverageLightLevel), "image/png");
        }

        if (pixels.PixelFormat == ImageDataPixelFormat.RgbaFloat16)
        {
            var halves = unsafe(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(pixels.PixelBytes));
            var rgba16 = new byte[pixels.PixelBytes.Length];
            for (var i = 0; i < halves.Length; i++)
            {
                var value = (double)halves[i];
                var sample = double.IsNaN(value) ? (ushort)0 : (ushort)Math.Round(Math.Clamp(value, 0, 1) * ushort.MaxValue, MidpointRounding.AwayFromZero);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(rgba16.AsSpan(i * 2), sample);
            }

            return (PngEncoder.Encode(pixels.Width, pixels.Height, rgba16, bitDepth: 16, colorSpace: pixels.ColorSpace), "image/png");
        }

        return (PngEncoder.Encode(pixels.Width, pixels.Height, pixels.Rgba, colorSpace: pixels.ColorSpace), "image/png");
    }

    /// <summary>Returns how the colors of the bitmap of a context that are brighter than the white are serialized.</summary>
    public static CanvasToneMappingMode GetToneMapping(object? context) => context switch
    {
        CanvasRenderingContext2DBase context2D => context2D.Settings.ToneMapping.Mode,
        ICanvasPixelContext pixelContext => pixelContext.ToneMapping,
        _ => CanvasToneMappingMode.Standard,
    };

    /// <summary>Returns a <c>data:</c> URL of an image file (https://html.spec.whatwg.org/multipage/canvas.html#dom-canvas-todataurl).</summary>
    public static string ToDataUrl((byte[] Data, string MimeType)? file) => file is var (data, mimeType) ? string.Create(CultureInfo.InvariantCulture, $"data:{mimeType};base64,{Convert.ToBase64String(data)}") : "data:,";
}
