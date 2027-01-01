using Meziantou.Framework.Imaging;
using JpegChromaSubsampling = Meziantou.Framework.Imaging.Formats.JpegChromaSubsampling;
using JpegEncoder = Meziantou.Framework.Imaging.Formats.JpegEncoder;
using PngEncoder = Meziantou.Framework.Imaging.Formats.PngEncoder;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>
/// Takes screenshots of the documents of a browsing context: the viewport of a browsing context or of a document, or the area
/// of an element (its border box, as <c>getBoundingClientRect()</c>), at the device pixel ratio of the viewport.
/// </summary>
/// <remarks>
/// <para>
/// A screenshot paints the current state of the document: the layout is computed when it is out of date (as by the geometry
/// APIs), so call it from the thread of the <see cref="DomEventLoop"/> of the browsing context, after the resources you expect
/// are loaded (e.g. after <see cref="DomEventLoop.RunUntilIdleAsync"/>). The pixels are in sRGB, not premultiplied by alpha:
/// a top-level document is painted over the color of its canvas (white, or a dark color for a dark color scheme) unless
/// <see cref="ScreenshotOptions.OmitBackground"/> is set, and the parts that nothing paints (e.g. a nested document, which has
/// no canvas color) are transparent.
/// </para>
/// <para>
/// The <see cref="ImagingRenderingBackend"/> of the browsing context (<see cref="BrowsingContextOptions.RenderingBackend"/>)
/// rasterizes the screenshot. Without one, a temporary backend with the default options is used, but the images are not
/// drawn: their encoded bytes are only kept by the documents of a browsing context that has a rendering backend.
/// </para>
/// </remarks>
public static class ImagingScreenshotExtensions
{
    /// <summary>The pool of the arrays of the pixels, which are copied to the image or encoded (they are only used by the call).</summary>
    private static readonly System.Buffers.ArrayPool<byte> Pool = System.Buffers.ArrayPool<byte>.Shared;

    /// <summary>Renders the viewport of the active document of a browsing context.</summary>
    /// <param name="browsingContext">The browsing context.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <returns>An image of the size of the viewport in device pixels. The caller owns it.</returns>
    /// <exception cref="InvalidOperationException">The document is not rendered.</exception>
    /// <exception cref="ImageResourceLimitException">The screenshot has more than 268,435,456 pixels, or the drawing of a row of pixels needs more than 512 MiB of memory.</exception>
    public static Image<Rgba32> TakeScreenshot(this BrowsingContext browsingContext, ScreenshotOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(browsingContext);
        return TakeScreenshot(browsingContext.Document, options);
    }

    /// <summary>Renders the viewport of the active document of a browsing context, until <paramref name="cancellationToken"/> is canceled.</summary>
    /// <param name="browsingContext">The browsing context.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <inheritdoc cref="TakeScreenshot(BrowsingContext, ScreenshotOptions?)" path="/exception"/>
    /// <param name="cancellationToken">The token that stops the layout, the painting and the drawing of the screenshot. The document does not change, and it can be used again.</param>
    /// <returns>An image of the size of the viewport in device pixels. The caller owns it.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static Image<Rgba32> TakeScreenshot(this BrowsingContext browsingContext, ScreenshotOptions? options, CancellationToken cancellationToken)
    {
        using var operation = RunningScript.EnterHostOperation(cancellationToken);
        return TakeScreenshot(browsingContext, options);
    }

    /// <summary>Renders the viewport of a document (the area of its <c>iframe</c> for the document of a nested browsing context).</summary>
    /// <param name="document">The document, which must be the active document of a browsing context.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <returns>An image of the size of the viewport in device pixels. The caller owns it.</returns>
    /// <exception cref="InvalidOperationException">The document is not rendered (it has no browsing context).</exception>
    /// <exception cref="ImageResourceLimitException">The screenshot has more than 268,435,456 pixels, or the drawing of a row of pixels needs more than 512 MiB of memory.</exception>
    public static Image<Rgba32> TakeScreenshot(this Document document, ScreenshotOptions? options = null)
    {
        var (pixels, width, height) = RenderViewport(document, options, Pool);
        return ToImageAndReturn(pixels, width, height);
    }

    /// <summary>Renders the viewport of a document, until <paramref name="cancellationToken"/> is canceled.</summary>
    /// <param name="document">The document, which must be the active document of a browsing context.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <inheritdoc cref="TakeScreenshot(Document, ScreenshotOptions?)" path="/exception"/>
    /// <param name="cancellationToken">The token that stops the layout, the painting and the drawing of the screenshot. The document does not change, and it can be used again.</param>
    /// <returns>An image of the size of the viewport in device pixels. The caller owns it.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static Image<Rgba32> TakeScreenshot(this Document document, ScreenshotOptions? options, CancellationToken cancellationToken)
    {
        using var operation = RunningScript.EnterHostOperation(cancellationToken);
        return TakeScreenshot(document, options);
    }

    /// <summary>
    /// Renders the area of an element: its border box in the viewport (the rectangle of <c>getBoundingClientRect()</c>, which
    /// includes its transforms), with what is painted over it. The parts of the element outside of the viewport are painted too.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <returns>An image of the size of the border box of the element in device pixels (rounded outwards). The caller owns it.</returns>
    /// <exception cref="InvalidOperationException">The document of the element is not rendered, or the element has no box or an empty box.</exception>
    /// <exception cref="ImageResourceLimitException">The screenshot has more than 268,435,456 pixels, or the drawing of a row of pixels needs more than 512 MiB of memory.</exception>
    public static Image<Rgba32> TakeScreenshot(this Element element, ScreenshotOptions? options = null)
    {
        var (pixels, width, height) = RenderElement(element, options, Pool);
        return ToImageAndReturn(pixels, width, height);
    }

    /// <summary>Renders the area of an element, until <paramref name="cancellationToken"/> is canceled.</summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <inheritdoc cref="TakeScreenshot(Element, ScreenshotOptions?)" path="/exception"/>
    /// <param name="cancellationToken">The token that stops the layout, the painting and the drawing of the screenshot. The document does not change, and it can be used again.</param>
    /// <returns>An image of the size of the border box of the element in device pixels. The caller owns it.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static Image<Rgba32> TakeScreenshot(this Element element, ScreenshotOptions? options, CancellationToken cancellationToken)
    {
        using var operation = RunningScript.EnterHostOperation(cancellationToken);
        return TakeScreenshot(element, options);
    }

    /// <summary>Renders the viewport of the active document of a browsing context, encoded as PNG.</summary>
    /// <inheritdoc cref="TakeScreenshot(BrowsingContext, ScreenshotOptions?)" path="/param"/>
    /// <inheritdoc cref="TakeScreenshot(BrowsingContext, ScreenshotOptions?)" path="/exception"/>
    /// <returns>The bytes of the PNG image.</returns>
    public static byte[] TakeScreenshotAsPng(this BrowsingContext browsingContext, ScreenshotOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(browsingContext);
        return TakeScreenshotAsPng(browsingContext.Document, options);
    }

    /// <summary>Renders the viewport of the active document of a browsing context, encoded as PNG, until <paramref name="cancellationToken"/> is canceled.</summary>
    /// <param name="browsingContext">The browsing context.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <inheritdoc cref="TakeScreenshot(BrowsingContext, ScreenshotOptions?)" path="/exception"/>
    /// <param name="cancellationToken">The token that stops the layout, the painting and the drawing of the screenshot. The document does not change, and it can be used again.</param>
    /// <returns>The bytes of the PNG image.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static byte[] TakeScreenshotAsPng(this BrowsingContext browsingContext, ScreenshotOptions? options, CancellationToken cancellationToken)
    {
        using var operation = RunningScript.EnterHostOperation(cancellationToken);
        return TakeScreenshotAsPng(browsingContext, options);
    }

    /// <summary>Renders the viewport of a document, encoded as PNG.</summary>
    /// <inheritdoc cref="TakeScreenshot(Document, ScreenshotOptions?)" path="/param"/>
    /// <inheritdoc cref="TakeScreenshot(Document, ScreenshotOptions?)" path="/exception"/>
    /// <returns>The bytes of the PNG image.</returns>
    public static byte[] TakeScreenshotAsPng(this Document document, ScreenshotOptions? options = null)
    {
        var (pixels, width, height) = RenderViewport(document, options, Pool);
        return EncodePngAndReturn(pixels, width, height);
    }

    /// <summary>Renders the viewport of a document, encoded as PNG, until <paramref name="cancellationToken"/> is canceled.</summary>
    /// <param name="document">The document, which must be the active document of a browsing context.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <inheritdoc cref="TakeScreenshot(Document, ScreenshotOptions?)" path="/exception"/>
    /// <param name="cancellationToken">The token that stops the layout, the painting and the drawing of the screenshot. The document does not change, and it can be used again.</param>
    /// <returns>The bytes of the PNG image.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static byte[] TakeScreenshotAsPng(this Document document, ScreenshotOptions? options, CancellationToken cancellationToken)
    {
        using var operation = RunningScript.EnterHostOperation(cancellationToken);
        return TakeScreenshotAsPng(document, options);
    }

    /// <summary>Renders the area of an element (see <see cref="TakeScreenshot(Element, ScreenshotOptions?)"/>), encoded as PNG.</summary>
    /// <inheritdoc cref="TakeScreenshot(Element, ScreenshotOptions?)" path="/param"/>
    /// <inheritdoc cref="TakeScreenshot(Element, ScreenshotOptions?)" path="/exception"/>
    /// <returns>The bytes of the PNG image.</returns>
    public static byte[] TakeScreenshotAsPng(this Element element, ScreenshotOptions? options = null)
    {
        var (pixels, width, height) = RenderElement(element, options, Pool);
        return EncodePngAndReturn(pixels, width, height);
    }

    /// <summary>Renders the area of an element, encoded as PNG, until <paramref name="cancellationToken"/> is canceled.</summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <inheritdoc cref="TakeScreenshot(Element, ScreenshotOptions?)" path="/exception"/>
    /// <param name="cancellationToken">The token that stops the layout, the painting and the drawing of the screenshot. The document does not change, and it can be used again.</param>
    /// <returns>The bytes of the PNG image.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static byte[] TakeScreenshotAsPng(this Element element, ScreenshotOptions? options, CancellationToken cancellationToken)
    {
        using var operation = RunningScript.EnterHostOperation(cancellationToken);
        return TakeScreenshotAsPng(element, options);
    }

    /// <summary>Renders the viewport of the active document of a browsing context, encoded as JPEG (composited over white).</summary>
    /// <inheritdoc cref="TakeScreenshot(BrowsingContext, ScreenshotOptions?)" path="/param"/>
    /// <inheritdoc cref="TakeScreenshot(BrowsingContext, ScreenshotOptions?)" path="/exception"/>
    /// <returns>The bytes of the JPEG image, of the quality of <see cref="ScreenshotOptions.Quality"/>.</returns>
    public static byte[] TakeScreenshotAsJpeg(this BrowsingContext browsingContext, ScreenshotOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(browsingContext);
        return TakeScreenshotAsJpeg(browsingContext.Document, options);
    }

    /// <summary>Renders the viewport of the active document of a browsing context, encoded as JPEG (composited over white), until <paramref name="cancellationToken"/> is canceled.</summary>
    /// <param name="browsingContext">The browsing context.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <inheritdoc cref="TakeScreenshot(BrowsingContext, ScreenshotOptions?)" path="/exception"/>
    /// <param name="cancellationToken">The token that stops the layout, the painting and the drawing of the screenshot. The document does not change, and it can be used again.</param>
    /// <returns>The bytes of the JPEG image, of the quality of <see cref="ScreenshotOptions.Quality"/>.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static byte[] TakeScreenshotAsJpeg(this BrowsingContext browsingContext, ScreenshotOptions? options, CancellationToken cancellationToken)
    {
        using var operation = RunningScript.EnterHostOperation(cancellationToken);
        return TakeScreenshotAsJpeg(browsingContext, options);
    }

    /// <summary>Renders the viewport of a document, encoded as JPEG (composited over white).</summary>
    /// <inheritdoc cref="TakeScreenshot(Document, ScreenshotOptions?)" path="/param"/>
    /// <inheritdoc cref="TakeScreenshot(Document, ScreenshotOptions?)" path="/exception"/>
    /// <returns>The bytes of the JPEG image, of the quality of <see cref="ScreenshotOptions.Quality"/>.</returns>
    public static byte[] TakeScreenshotAsJpeg(this Document document, ScreenshotOptions? options = null)
    {
        var (pixels, width, height) = RenderViewport(document, WithoutTransparency(options), Pool);
        return EncodeJpegAndReturn(pixels, width, height, options);
    }

    /// <summary>Renders the viewport of a document, encoded as JPEG (composited over white), until <paramref name="cancellationToken"/> is canceled.</summary>
    /// <param name="document">The document, which must be the active document of a browsing context.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <inheritdoc cref="TakeScreenshot(Document, ScreenshotOptions?)" path="/exception"/>
    /// <param name="cancellationToken">The token that stops the layout, the painting and the drawing of the screenshot. The document does not change, and it can be used again.</param>
    /// <returns>The bytes of the JPEG image, of the quality of <see cref="ScreenshotOptions.Quality"/>.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static byte[] TakeScreenshotAsJpeg(this Document document, ScreenshotOptions? options, CancellationToken cancellationToken)
    {
        using var operation = RunningScript.EnterHostOperation(cancellationToken);
        return TakeScreenshotAsJpeg(document, options);
    }

    /// <summary>Renders the area of an element (see <see cref="TakeScreenshot(Element, ScreenshotOptions?)"/>), encoded as JPEG (composited over white).</summary>
    /// <inheritdoc cref="TakeScreenshot(Element, ScreenshotOptions?)" path="/param"/>
    /// <inheritdoc cref="TakeScreenshot(Element, ScreenshotOptions?)" path="/exception"/>
    /// <returns>The bytes of the JPEG image, of the quality of <see cref="ScreenshotOptions.Quality"/>.</returns>
    public static byte[] TakeScreenshotAsJpeg(this Element element, ScreenshotOptions? options = null)
    {
        var (pixels, width, height) = RenderElement(element, WithoutTransparency(options), Pool);
        return EncodeJpegAndReturn(pixels, width, height, options);
    }

    /// <summary>Renders the area of an element, encoded as JPEG (composited over white), until <paramref name="cancellationToken"/> is canceled.</summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The options, or null for the default options.</param>
    /// <inheritdoc cref="TakeScreenshot(Element, ScreenshotOptions?)" path="/exception"/>
    /// <param name="cancellationToken">The token that stops the layout, the painting and the drawing of the screenshot. The document does not change, and it can be used again.</param>
    /// <returns>The bytes of the JPEG image, of the quality of <see cref="ScreenshotOptions.Quality"/>.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static byte[] TakeScreenshotAsJpeg(this Element element, ScreenshotOptions? options, CancellationToken cancellationToken)
    {
        using var operation = RunningScript.EnterHostOperation(cancellationToken);
        return TakeScreenshotAsJpeg(element, options);
    }

    /// <summary>The JPEG images have no alpha channel: the background of the canvas is not omitted.</summary>
    private static ScreenshotOptions? WithoutTransparency(ScreenshotOptions? options)
        => options is { OmitBackground: true } ? new ScreenshotOptions { DevicePixelRatio = options.DevicePixelRatio, FullPage = options.FullPage, Clip = options.Clip, Quality = options.Quality } : options;

    private static byte[] EncodeJpegAndReturn(byte[] pixels, int width, int height, ScreenshotOptions? options)
    {
        try
        {
            return EncodeJpeg(pixels, width, height, options);
        }
        finally
        {
            Pool.Return(pixels);
        }
    }

    private static byte[] EncodeJpeg(byte[] pixels, int width, int height, ScreenshotOptions? options)
    {
        // The quality of the JPEG screenshots of Chromium (Page.captureScreenshot)
        const int DefaultQuality = 80;
        var quality = options?.Quality ?? DefaultQuality;
        if (quality is < 0 or > 100)
            throw new ArgumentException("The quality must be between 0 and 100.", nameof(options));

        // The parts that the document does not paint (e.g. a transparent iframe) are white. The chroma is subsampled (4:2:0),
        // as by Chromium.
        var encoder = new JpegEncoder
        {
            // The lowest quality of the encoder is 1
            Quality = Math.Max(1, quality),
            ChromaSubsampling = JpegChromaSubsampling.Ratio420,
            BackgroundColor = new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue),
        };

        var measure = WebPlatformTelemetry.StartImageEncode(WebPlatformTelemetry.ImagePurposeScreenshot, width, height);
        Exception? exception = null;
        try
        {
            using var image = ToImage(pixels, width, height);
            using var stream = new MemoryStream();
            image.Save(stream, encoder);
            return stream.ToArray();
        }
        catch (Exception ex)
        {
            exception = ex;
            throw;
        }
        finally
        {
            WebPlatformTelemetry.StopImageEncode(measure, WebPlatformTelemetry.ImagePurposeScreenshot, exception is null ? "image/jpeg" : null, exception);
        }
    }

    /// <summary>Renders the viewport of a document as pixels in the format of <c>ImageData</c> (red, green, blue, alpha; not premultiplied).</summary>
    /// <remarks>With a <paramref name="pool"/>, the array is rented from it (it can be longer than the pixels): the caller returns it.</remarks>
    internal static (byte[] Pixels, int Width, int Height) RenderViewport(Document document, ScreenshotOptions? options, System.Buffers.ArrayPool<byte>? pool = null)
    {
        ArgumentNullException.ThrowIfNull(document);

        // The content near the viewport is in its display list: at a small device pixel ratio, the pixels of its edges cover more
        var isScaledDown = options?.DevicePixelRatio is < 0.25;
        var displayList = GetDisplayList(document, options?.OmitBackground ?? false, options?.FullPage ?? false, wholeDocument: isScaledDown);
        var area = new PhysicalRect(0, 0, displayList.Size.Width, displayList.Size.Height);

        // On a mobile device, the viewport of a top-level document is its visual viewport: the viewport of the device scaled by
        // the page scale (the layout viewport is wider when the page is scaled down), whole CSS pixels as in Chromium
        var pageScale = document.GetPageScale();
        if (pageScale != 1 && options?.FullPage != true && document.BrowsingContext?.Top.Options.Viewport is { IsMobile: true } viewport)
        {
            const double Epsilon = 1e-6;
            area = new PhysicalRect(0, 0, Math.Min(area.Width, Math.Floor((viewport.Width / pageScale) + Epsilon)), Math.Min(area.Height, Math.Floor((viewport.Height / pageScale) + Epsilon)));
        }

        // The pinch zoom of the user magnifies the visual viewport: a smaller area of the layout viewport, at its offset, is
        // rendered at the same size
        var (pinchScale, pinchOffset) = document.GetPinchZoom();
        if (pinchScale != 1 && options?.FullPage != true)
        {
            area = new PhysicalRect(pinchOffset.X, pinchOffset.Y, area.Width / pinchScale, area.Height / pinchScale);
            pageScale *= pinchScale;
        }

        // The size of the screenshot of a viewport is rounded to device pixels (e.g. a viewport of 839px at a device pixel ratio
        // of 2.625 is 2202 pixels high), as in Chromium; a clip is rounded outwards
        var roundSize = options?.Clip is null;

        if (options?.Clip is { } clip)
        {
            if (!double.IsFinite(clip.X) || !double.IsFinite(clip.Y) || !double.IsFinite(clip.Width) || !double.IsFinite(clip.Height) || clip.Width <= 0 || clip.Height <= 0)
                throw new ArgumentException("The clip must have a finite position and a positive size.", nameof(options));

            // As in Playwright, the clip is clipped to the viewport (or to the document)
            var left = Math.Max(area.Left, clip.X);
            var top = Math.Max(area.Top, clip.Y);
            var right = Math.Min(area.Right, clip.X + clip.Width);
            var bottom = Math.Min(area.Bottom, clip.Y + clip.Height);
            if (right <= left || bottom <= top)
                throw new ArgumentException("The clip is outside of the viewport (or of the document).", nameof(options));

            area = new PhysicalRect(left, top, right - left, bottom - top);
        }

        return Render(document, displayList, area, options, pool, pageScale, roundSize);
    }

    private static (byte[] Pixels, int Width, int Height) RenderElement(Element element, ScreenshotOptions? options, System.Buffers.ArrayPool<byte>? pool)
    {
        ArgumentNullException.ThrowIfNull(element);
        var document = element.OwnerDocument ?? throw new InvalidOperationException("The element has no document.");

        if (document.BrowsingContext is null)
            throw CreateNotRenderedException();

        var rect = element.GetBoundingClientRect();
        var area = new PhysicalRect(Math.Min(rect.Left, rect.Right), Math.Min(rect.Top, rect.Bottom), Math.Abs(rect.Width), Math.Abs(rect.Height));

        // (the element may be outside of the viewport)
        var displayList = GetDisplayList(document, options?.OmitBackground ?? false, fullPage: false, wholeDocument: true, area);
        if (area.IsEmpty)
            throw new InvalidOperationException("The element is not rendered or its border box is empty.");

        return Render(document, displayList, area, options, pool, pageScale: document.GetPageScale());
    }

    private static InvalidOperationException CreateNotRenderedException() => new("The document is not rendered: it is not the active document of a browsing context.");

    private static DisplayList GetDisplayList(Document document, bool transparentCanvas, bool fullPage, bool wholeDocument, PhysicalRect? area = null)
    {
        if (document.BrowsingContext is null)
            throw CreateNotRenderedException();

        return document.PaintScreenshot(transparentCanvas, fullPage, wholeDocument, area) ?? throw new InvalidOperationException("The document is not rendered.");
    }

    /// <summary>
    /// Rasterizes an area of the viewport (in CSS px), rounded outwards to device pixels (or with a size rounded to device pixels
    /// with <paramref name="roundSize"/>): the device pixel ratio is multiplied by the page scale of a mobile device.
    /// </summary>
    internal static (byte[] Pixels, int Width, int Height) Render(Document document, DisplayList displayList, PhysicalRect area, ScreenshotOptions? options, System.Buffers.ArrayPool<byte>? pool = null, double pageScale = 1, bool roundSize = false)
    {
        var devicePixelRatio = (options?.DevicePixelRatio ?? StyleEngine.CreateEnvironment(document).DevicePixelRatio) * pageScale;
        if (!double.IsFinite(devicePixelRatio) || devicePixelRatio <= 0)
            throw new ArgumentException("The device pixel ratio must be a positive number.", nameof(options));

        // A small tolerance avoids an extra row or column of pixels for the rounding errors of the layout
        const double Epsilon = 1e-6;
        var left = Math.Floor((area.Left * devicePixelRatio) + Epsilon);
        var top = Math.Floor((area.Top * devicePixelRatio) + Epsilon);
        var imageWidth = Math.Max(1, roundSize ? Math.Round(area.Width * devicePixelRatio, MidpointRounding.AwayFromZero) : Math.Ceiling((area.Right * devicePixelRatio) - Epsilon) - left);
        var imageHeight = Math.Max(1, roundSize ? Math.Round(area.Height * devicePixelRatio, MidpointRounding.AwayFromZero) : Math.Ceiling((area.Bottom * devicePixelRatio) - Epsilon) - top);
        if (imageWidth * imageHeight > ImagingImageDecoder.MaxPixelCount)
            throw new ImageResourceLimitException(ImageResourceLimitKind.FramePixels, ImagingImageDecoder.MaxPixelCount, (long)(imageWidth * imageHeight));

        var width = (int)imageWidth;
        var height = (int)imageHeight;

        var backend = document.BrowsingContext?.Options.RenderingBackend as ImagingRenderingBackend ?? new ImagingRenderingBackend();
        var transform = DisplayMatrix.Translation(-left, -top).PreConcat(DisplayMatrix.Scale(devicePixelRatio, devicePixelRatio));
        var transformed = displayList.WithTransform(transform);

        // The page is drawn with 16-bit samples (the layers too): the colors are rounded to 8 bits once
        var length = width * height * 4;
        var pixels = pool is null ? new byte[length] : pool.Rent(length);
        using var rendering = document.DecodedImages?.BeginRendering() ?? default;
        try
        {
            backend.RasterizeInBands<Rgba64>(source: null, width, height, transformed, RenderingColorSpace.Srgb, WebPlatformTelemetry.RasterTargetScreenshot, (frame, frameRow, row, count) => frame.ProcessPixelRows((pixels, frameRow, row, count), static (accessor, state) =>
            {
                for (var y = 0; y < state.count; y++)
                {
                    PixelConversions.ToBytes(accessor.GetRowSpan(state.frameRow + y), state.pixels.AsSpan((state.row + y) * accessor.Width * 4, accessor.Width * 4));
                }
            }));
        }
        catch
        {
            pool?.Return(pixels);
            throw;
        }

        return (pixels, width, height);
    }

    /// <summary>Copies the pixels to a new image (the array can be longer than the pixels: it can be rented).</summary>
    /// <remarks>The image has the default configuration, unless its limits are lower than the size of the image.</remarks>
    internal static Image<Rgba32> ToImage(byte[] pixels, int width, int height)
    {
        var isWithinDefaultLimits = width <= ImageResourceLimits.DefaultMaxDimension && height <= ImageResourceLimits.DefaultMaxDimension && (long)width * height <= ImageResourceLimits.DefaultMaxFramePixels;
        return Image.ImportPixelBytes<Rgba32>(pixels.AsSpan(0, width * height * 4), width, height, width * 4, isWithinDefaultLimits ? null : ImagingImageDecoder.Configuration);
    }

    private static Image<Rgba32> ToImageAndReturn(byte[] pixels, int width, int height)
    {
        try
        {
            return ToImage(pixels, width, height);
        }
        finally
        {
            Pool.Return(pixels);
        }
    }

    /// <summary>Encodes the pixels as a PNG image (the array can be longer than the pixels: it can be rented).</summary>
    internal static byte[] EncodePng(byte[] pixels, int width, int height)
    {
        // The color type, the row filters and the compression level follow the content of the page: no single effort suits both
        // text, where the filters make the files larger, and photos, where the default effort takes several times longer for
        // files that are hardly smaller
        using var image = Image.ImportPixelBytes<Rgba32>(pixels.AsSpan(0, width * height * 4), width, height, width * 4, ImagingImageDecoder.Configuration);
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder { ScreenContent = true });
        return stream.ToArray();
    }

    private static byte[] EncodePngAndReturn(byte[] pixels, int width, int height)
    {
        var measure = WebPlatformTelemetry.StartImageEncode(WebPlatformTelemetry.ImagePurposeScreenshot, width, height);
        Exception? exception = null;
        try
        {
            return EncodePng(pixels, width, height);
        }
        catch (Exception ex)
        {
            exception = ex;
            throw;
        }
        finally
        {
            WebPlatformTelemetry.StopImageEncode(measure, WebPlatformTelemetry.ImagePurposeScreenshot, exception is null ? "image/png" : null, exception);
            Pool.Return(pixels);
        }
    }
}
