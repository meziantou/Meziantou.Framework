using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>
/// A fully managed <see cref="RenderingBackend"/>: set it as the <see cref="BrowsingContextOptions.RenderingBackend"/> of a
/// browsing context to rasterize its documents (see <see cref="ImagingScreenshotExtensions"/> to take screenshots), to draw its
/// canvases and to decode its images. The display lists are drawn, and the images are decoded and encoded, by
/// <see href="https://www.nuget.org/packages/Meziantou.Framework.Imaging">Meziantou.Framework.Imaging</see> (no native library).
/// </summary>
/// <remarks>
/// <para>
/// The backend only rasterizes: the layout, the font matching and the text shaping are done by the library, and the glyphs
/// are drawn by id at the positions the layout computed, from the same font files. No font of the system is used, and the same
/// document gives the same pixels on every platform.
/// </para>
/// <para>
/// A backend can be shared by several browsing contexts and threads. It caches the fonts and the coverages of the glyphs it draws.
/// </para>
/// </remarks>
public sealed class ImagingRenderingBackend : RenderingBackend
{
    /// <summary>Creates a backend with the default options.</summary>
    public ImagingRenderingBackend()
        : this(options: null)
    {
    }

    /// <summary>Creates a backend.</summary>
    /// <param name="options">The options, or null for the default options.</param>
    public ImagingRenderingBackend(ImagingRenderingBackendOptions? options)
    {
        Options = options ?? new ImagingRenderingBackendOptions();
    }

    /// <summary>Gets the options of the backend.</summary>
    public ImagingRenderingBackendOptions Options { get; }

    /// <summary>The fonts of the display lists.</summary>
    internal FontCache Fonts { get; } = new();

    /// <summary>The coverages of the glyphs drawn by the backend (shared by its threads: the cache is thread-safe).</summary>
    internal Meziantou.Framework.Imaging.Typography.GlyphCache GlyphCache { get; } = new(MaxGlyphCacheBytes);

    /// <summary>The most bytes of the coverages of the glyphs kept by a backend.</summary>
    private const long MaxGlyphCacheBytes = 32L * 1024 * 1024;

    /// <summary>The fewest pixels of a drawing for each of its threads (the ones of a batch of rows of the drawing API).</summary>
    private const long MinPixelsPerThread = 32 * 1024;

    /// <summary>The bytes of the buffers of a thread that do not depend on the width of the bitmap (more than what the drawing API uses).</summary>
    private const long MaxThreadBytes = 512 * 1024;

    /// <summary>The bytes of the buffers of a thread for each pixel of the width of the bitmap (more than what the drawing API uses).</summary>
    private const long MaxThreadBytesPerColumn = 128;

    /// <summary>Creates the configuration of a bitmap to draw on, with the threads of <see cref="ImagingRenderingBackendOptions.MaxDegreeOfParallelism"/>.</summary>
    /// <param name="width">The width of the bitmap.</param>
    /// <param name="height">The height of the bitmap.</param>
    /// <param name="maxLiveAllocationBytes">
    /// The most bytes of the pixels and of the buffers of a drawing by one thread. The buffers of the threads are added to it, so
    /// that the drawings that fit in the memory, and the bands of rows, do not depend on the number of threads.
    /// </param>
    internal Meziantou.Framework.Imaging.ImageConfiguration CreateDrawingConfiguration(int width, int height, long maxLiveAllocationBytes)
    {
        var threads = Options.ImageConfiguration.EffectiveMaxDegreeOfParallelism;
        if (threads > 1)
        {
            // The layer of a filter can be larger than the bitmap
            var maxPixels = DisplayListRasterizer.GetMaxLayerPixels((double)width * height);
            var usedThreads = Math.Min(threads, (long)(maxPixels / MinPixelsPerThread) + 1);
            maxLiveAllocationBytes += usedThreads * (MaxThreadBytes + (MaxThreadBytesPerColumn * width));
        }

        return ImagingImageDecoder.CreateConfiguration(maxLiveAllocationBytes, Options.MaxDegreeOfParallelism);
    }

    /// <inheritdoc/>
    internal override long MaxImageBytesPerPage => Options.MaxImageBytesPerPage;

    /// <inheritdoc/>
    internal override RenderingSurface? CreateSurface(int width, int height, RenderingSurfaceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ImagingRenderingSurface.Create(this, width, height, options);
    }

    /// <inheritdoc/>
    internal override RenderingImageDecoder? CreateImageDecoder(ReadOnlyMemory<byte> data, string? mimeType) => ImagingImageDecoder.Create(data, Options.MaxPixelsPerImage);

    /// <inheritdoc/>
    internal override RenderingImage? CreateImage(int width, int height, ReadOnlySpan<byte> pixels, ImageDataPixelFormat pixelFormat = ImageDataPixelFormat.RgbaUnorm8, RenderingColorSpace colorSpace = RenderingColorSpace.Srgb)
    {
        var bytesPerPixel = pixelFormat == ImageDataPixelFormat.RgbaFloat16 ? 8 : 4;
        if (width < 1 || height < 1 || pixels.Length < (long)width * height * bytesPerPixel)
            return null;

        if (pixelFormat == ImageDataPixelFormat.RgbaFloat16)
            return new ImagingRenderingImage(Meziantou.Framework.Imaging.Image.ImportPixelBytes<Meziantou.Framework.Imaging.RgbaHalf>(pixels[..(width * height * 8)], width, height, width * 8, ImagingImageDecoder.Configuration), colorSpace);

        return new ImagingRenderingImage(Meziantou.Framework.Imaging.Image.ImportPixelBytes<Meziantou.Framework.Imaging.Rgba32>(pixels[..(width * height * 4)], width, height, width * 4, ImagingImageDecoder.Configuration), colorSpace);
    }

    /// <inheritdoc/>
    internal override byte[]? EncodeImage(int width, int height, ReadOnlySpan<byte> pixels, string mimeType, double? quality, RenderingColorSpace colorSpace = RenderingColorSpace.Srgb)
    {
        if (width < 1 || height < 1 || pixels.Length < (long)width * height * 4)
            return null;

        return ImagingImageEncoder.Encode(width, height, pixels[..(width * height * 4)], mimeType, quality, colorSpace);
    }

    /// <inheritdoc/>
    internal override byte[]? EncodeHdrImage(int width, int height, ReadOnlySpan<byte> pixels, string mimeType, double? quality, RenderingColorSpace colorSpace)
    {
        if (width < 1 || height < 1 || pixels.Length < (long)width * height * 8)
            return null;

        return ImagingImageEncoder.EncodeHdr(width, height, pixels[..(width * height * 8)], mimeType, quality, colorSpace);
    }

    /// <summary>Draws a display list over the pixels of a frame (the coordinates of the display list are the pixels of the frame).</summary>
    /// <param name="target">The frame to draw on.</param>
    /// <param name="displayList">The display list to draw.</param>
    /// <param name="colorSpace">The color space of the pixels of the frame.</param>
    /// <param name="kind">What the frame is, for the telemetry (see <see cref="WebPlatformTelemetry.RasterTargetTagName"/>).</param>
    internal void Rasterize(Meziantou.Framework.Imaging.ImageFrame target, DisplayList displayList, RenderingColorSpace colorSpace, string kind)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(displayList);
        Measure(kind, target.Width, target.Height, displayList, () => DisplayListRasterizer.Rasterize(this, target, displayList, colorSpace));
    }

    /// <summary>
    /// Draws a display list over the pixels of a bitmap, in as many bands of rows as the memory requires, and gives the rows of
    /// the result to <paramref name="write"/> (see <see cref="DisplayListRasterizer.RasterizeInBands"/>).
    /// </summary>
    /// <param name="source">The initial pixels of the bitmap, or null for transparent black pixels.</param>
    /// <param name="width">The width of the bitmap.</param>
    /// <param name="height">The height of the bitmap.</param>
    /// <param name="displayList">The display list to draw.</param>
    /// <param name="colorSpace">The color space of the pixels.</param>
    /// <param name="kind">What the bitmap is, for the telemetry (see <see cref="WebPlatformTelemetry.RasterTargetTagName"/>).</param>
    /// <param name="write">Receives the pixels.</param>
    internal void RasterizeInBands<TPixel>(Meziantou.Framework.Imaging.ImageFrame<TPixel>? source, int width, int height, DisplayList displayList, RenderingColorSpace colorSpace, string kind, DisplayListRasterizer.BandAction<TPixel> write)
        where TPixel : unmanaged
        => Measure(kind, width, height, displayList, () => DisplayListRasterizer.RasterizeInBands(this, source, width, height, displayList, colorSpace, write));

    private static void Measure(string kind, int width, int height, DisplayList displayList, Action rasterize)
    {
        var measure = WebPlatformTelemetry.StartRaster(kind, width, height, displayList.Count);
        Exception? exception = null;
        try
        {
            rasterize();
        }
        catch (Exception ex)
        {
            exception = ex;
            throw;
        }
        finally
        {
            WebPlatformTelemetry.StopRaster(measure, kind, exception);
        }
    }

    /// <summary>Returns the pixels of an image of a display list (decoded the first time), or null when it cannot be decoded.</summary>
    /// <remarks>The images are decoded and cached by the <see cref="PaintImage"/> for this backend, so they are always images of this backend.</remarks>
    internal ImagingRenderingImage? GetImage(PaintImage image) => image.GetDecodedImage(this) as ImagingRenderingImage;
}
