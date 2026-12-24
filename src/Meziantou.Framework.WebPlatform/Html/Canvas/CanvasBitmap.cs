using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The output bitmap of a 2D context (https://html.spec.whatwg.org/multipage/canvas.html#output-bitmap): a surface of the
/// rendering backend, and its origin-clean flag. The drawing operations of the context are recorded in a display list, which
/// is rasterized on the surface when the pixels are needed (read by <c>getImageData()</c>, drawn into another canvas or into
/// the page, serialized), so a sequence of drawing operations is rasterized at once. The surface lives as long as the context
/// (it is released by the garbage collector).
/// </summary>
internal sealed class CanvasBitmap
{
    /// <summary>The most bytes of images that the operations that are not rasterized yet keep in memory (see <see cref="CountImage"/>).</summary>
    internal const long MaxRetainedImageBytes = 64L * 1024 * 1024;

    private static int s_lastId;

    private readonly RenderingBackend _backend;
    // Identifies the images counted by CountImage: it changes when the drawings of counted images are dropped
    private int _countId = Interlocked.Increment(ref s_lastId);
    private RenderingSurface? _surface;
    private DisplayListBuilder? _pending;
    private bool _pagePrecision;
    private PaintImage? _snapshot;
    private PaintImage? _roundedSnapshot;
    private bool _isRecording;

    // The pixels copied by GetRoundedRegion since the last change
    private long _copiedPixels;

    // The bytes of the images that the operations of _pending draw
    private long _retainedImageBytes;

    public CanvasBitmap(RenderingBackend backend, int width, int height, RenderingSurfaceOptions options)
    {
        _backend = backend;
        Options = options;
        Resize(width, height);
    }

    private CanvasBitmap(RenderingBackend backend, RenderingSurfaceOptions options)
    {
        _backend = backend;
        Options = options;
        _isRecording = true;
    }

    /// <summary>
    /// Creates a bitmap that only records its drawing operations (the output bitmap of a <see cref="PaintRenderingContext2D"/>):
    /// it has no surface, and its display list is taken by <see cref="TakeRecording"/> to be drawn at any resolution. Its
    /// pixels cannot be read.
    /// </summary>
    public static CanvasBitmap CreateRecording(RenderingBackend backend, int width, int height, RenderingSurfaceOptions options)
    {
        var bitmap = new CanvasBitmap(backend, options);
        bitmap.Resize(width, height);
        return bitmap;
    }

    /// <summary>The rendering backend of the surface.</summary>
    public RenderingBackend Backend => _backend;

    /// <summary>The properties of the surface (alpha, color space, will read frequently).</summary>
    public RenderingSurfaceOptions Options { get; }

    /// <summary>The width of the bitmap in pixels.</summary>
    public int Width { get; private set; }

    /// <summary>The height of the bitmap in pixels.</summary>
    public int Height { get; private set; }

    /// <summary>The component format of the pixels.</summary>
    private ImageDataPixelFormat PixelFormat => Options.ColorType == CanvasColorType.Float16 ? ImageDataPixelFormat.RgbaFloat16 : ImageDataPixelFormat.RgbaUnorm8;

    /// <summary>Whether the bitmap has pixels: false for a bitmap of zero width or height, or too large for the backend.</summary>
    public bool HasPixels => _surface is not null || (_isRecording && Width > 0 && Height > 0);

    /// <summary>Whether the bitmap only records its drawing operations (see <see cref="CreateRecording"/>).</summary>
    public bool IsRecording => _isRecording;

    /// <summary>
    /// The origin-clean flag of the bitmap (https://html.spec.whatwg.org/multipage/canvas.html#concept-canvas-origin-clean):
    /// false once an image of another origin was drawn; the pixels can then no longer be read by the scripts.
    /// </summary>
    public bool IsOriginClean { get; set; } = true;

    /// <summary>Incremented each time the pixels change.</summary>
    public int Version { get; private set; }

    /// <summary>The display list of the drawing operations that are not rasterized yet.</summary>
    public DisplayListBuilder Builder => _pending ??= new DisplayListBuilder();

    /// <summary>Records that drawing operations were added to <see cref="Builder"/> (the snapshot of the pixels is outdated).</summary>
    public void OnChanged()
    {
        _snapshot = null;
        _roundedSnapshot = null;
        _copiedPixels = 0;
        Version++;
    }

    /// <summary>
    /// Replaces the bitmap with a new one of the given size, transparent black (opaque black without alpha), with a clean
    /// origin (https://html.spec.whatwg.org/multipage/canvas.html#concept-canvas-set-bitmap-dimensions).
    /// </summary>
    public void Resize(int width, int height)
    {
        _surface?.Dispose();
        _pending = null;
        _retainedImageBytes = 0;
        _pagePrecision = false;
        Width = width;
        Height = height;
        _surface = null;
        IsOriginClean = true;
        OnChanged();
        if (!_isRecording && width > 0 && height > 0 && !BitmapPixels.IsTooLarge(width, height, PixelFormat))
        {
            // A script stopped by its memory limit leaves a bitmap without pixels
            RunningScript.EnsureCanAllocate((long)width * height * (PixelFormat == ImageDataPixelFormat.RgbaFloat16 ? 8 : 4));
            _surface = _backend.CreateSurface(width, height, Options with { IsCanvasBitmap = true });
        }
    }

    /// <summary>Clears the bitmap to transparent black (opaque black without alpha), dropping the operations not rasterized yet.</summary>
    public void Clear()
    {
        _pending = null;
        _retainedImageBytes = 0;
        _surface?.Clear(Options.HasAlpha ? DisplayColor.Transparent : DisplayColor.Black);
        OnChanged();
    }

    /// <summary>
    /// Returns the display list of the drawing operations of a recording bitmap (see <see cref="CreateRecording"/>), and
    /// stops the recording: the next drawing operations are ignored.
    /// </summary>
    public DisplayList TakeRecording()
    {
        var list = _pending?.ToDisplayList(new PhysicalSize(Width, Height)) ?? DisplayList.Empty;
        _pending = null;
        _isRecording = false;
        return list;
    }

    /// <summary>
    /// Composites the next drawing operations with the precision of the page, until the bitmap is replaced (see
    /// <see cref="RenderingSurface.DrawWithPagePrecision"/>). The operations that are not rasterized yet are rasterized first, with
    /// the precision of the canvas: the pixels do not depend on when they are read (a read rasterizes the recorded operations).
    /// </summary>
    public void UsePagePrecision()
    {
        if (_pagePrecision)
            return;

        Flush();
        _pagePrecision = true;
    }

    /// <summary>Rasterizes the drawing operations recorded since the last call.</summary>
    public void Flush()
    {
        // The operations of a recording bitmap are kept in the display list
        if (_isRecording)
            return;

        if (_pending is not { Count: > 0 } pending)
            return;

        _pending = null;
        _retainedImageBytes = 0;
        if (_surface is null)
            return;

        var displayList = pending.ToDisplayList(new PhysicalSize(Width, Height));
        if (_pagePrecision)
        {
            _surface.DrawWithPagePrecision(displayList);
        }
        else
        {
            _surface.Draw(displayList);
        }
    }

    /// <summary>
    /// Returns the bytes of the pixels of an image that a drawing operation keeps in memory until it is rasterized. An image is
    /// counted the first time the bitmap draws it (0 is returned the next times): the image of a source that does not change is kept
    /// by its source.
    /// </summary>
    public long CountImage(PaintImage image)
    {
        if (image.CountedBy == _countId || image.IsSvg || image.GetDecodedImage(_backend) is not { } decoded)
            return 0;

        image.CountedBy = _countId;
        return (long)decoded.Width * decoded.Height * (decoded.PixelFormat == ImageDataPixelFormat.RgbaFloat16 ? 8 : 4);
    }

    /// <summary>
    /// The operations that draw images counted by <see cref="CountImage"/> were dropped, or replaced by their pixels, without
    /// being added to the ones of the bitmap: the images are counted again when they are drawn again.
    /// </summary>
    public void ForgetCountedImages() => _countId = Interlocked.Increment(ref s_lastId);

    /// <summary>Records that the operations of <see cref="Builder"/> draw images, whose bytes were counted by <see cref="CountImage"/> (see <see cref="FlushRetainedImages"/>).</summary>
    public void RetainImages(long bytes) => _retainedImageBytes += bytes;

    /// <summary>
    /// Rasterizes the recorded operations when the images they draw use too much memory: each drawing of a canvas that changes
    /// between the drawings has its own copy of the pixels.
    /// </summary>
    public void FlushRetainedImages()
    {
        if (_retainedImageBytes > MaxRetainedImageBytes)
        {
            Flush();
        }
    }

    /// <summary>Copies the pixels of a rectangle (RGBA, not premultiplied, in the color space of the bitmap); the pixels outside of the bitmap are transparent black.</summary>
    public void ReadPixels(int x, int y, int width, int height, Span<byte> destination, ImageDataPixelFormat pixelFormat = ImageDataPixelFormat.RgbaUnorm8)
    {
        Flush();
        if (_surface is null)
        {
            destination[..(width * height * (pixelFormat == ImageDataPixelFormat.RgbaFloat16 ? 8 : 4))].Clear();
            return;
        }

        _surface.ReadPixels(x, y, width, height, destination, pixelFormat);
    }

    /// <summary>Replaces the pixels of a rectangle (RGBA, not premultiplied, in the color space of the bitmap), without compositing.</summary>
    public void WritePixels(int x, int y, int width, int height, ReadOnlySpan<byte> source, ImageDataPixelFormat pixelFormat = ImageDataPixelFormat.RgbaUnorm8)
    {
        Flush();
        _surface?.WritePixels(x, y, width, height, source, pixelFormat);
        OnChanged();
    }

    /// <summary>
    /// Returns an immutable image of the current pixels (cached until they change) to display the canvas in its page, or null when
    /// the bitmap has no pixels. The image has the components of the bitmap, unless the content of the page is drawn on the canvas
    /// (see <see cref="RenderingSurfaceOptions.KeepsPagePrecision"/>): it then has the precision of the page.
    /// </summary>
    public PaintImage? GetSnapshot()
    {
        if (_pagePrecision && !Options.KeepsPagePrecision)
            return GetRoundedSnapshot();

        if (_snapshot is not null)
            return _snapshot;

        Flush();
        if (_surface is null)
            return null;

        _snapshot = new PaintImage("", _backend, _surface.CreateSnapshot());
        return _snapshot;
    }

    /// <summary>
    /// Returns an immutable image of the current pixels (cached until they change) to draw the canvas into another one, or null when
    /// the bitmap has no pixels. The image has the components of the bitmap: its pixels are the ones <see cref="ReadPixels"/> returns.
    /// </summary>
    public PaintImage? GetRoundedSnapshot()
    {
        if (!_pagePrecision && !Options.KeepsPagePrecision)
            return GetSnapshot();

        if (_roundedSnapshot is not null)
            return _roundedSnapshot;

        Flush();
        if (_surface is null)
            return null;

        _roundedSnapshot = new PaintImage("", _backend, _surface.CreateRoundedSnapshot());
        return _roundedSnapshot;
    }

    /// <summary>
    /// Returns an immutable image that has the pixels of an area of the bitmap, as <see cref="GetRoundedSnapshot"/>, and the position of its
    /// first pixel in the bitmap. Only the area is copied, unless the areas copied since the last change are as large as the
    /// bitmap: the image is then the cached one of the whole bitmap.
    /// </summary>
    public (PaintImage Image, int X, int Y)? GetRoundedRegion(PhysicalRect area)
    {
        var cached = _pagePrecision || Options.KeepsPagePrecision ? _roundedSnapshot : _snapshot;
        if (cached is null && _surface is not null)
        {
            // A pixel around the area, which the sampling of its edges can read
            var left = (int)Math.Clamp(Math.Floor(area.Left) - 1, 0, Width - 1);
            var top = (int)Math.Clamp(Math.Floor(area.Top) - 1, 0, Height - 1);
            var right = (int)Math.Clamp(Math.Ceiling(area.Right) + 1, left + 1, Width);
            var bottom = (int)Math.Clamp(Math.Ceiling(area.Bottom) + 1, top + 1, Height);
            var pixels = (long)(right - left) * (bottom - top);
            if (_copiedPixels + pixels < (long)Width * Height)
            {
                Flush();
                if (_surface.CreateRoundedSnapshot(left, top, right - left, bottom - top) is { } image)
                {
                    _copiedPixels += pixels;
                    return (new PaintImage("", _backend, image), left, top);
                }
            }
        }

        return GetRoundedSnapshot() is { } snapshot ? (snapshot, 0, 0) : null;
    }

    /// <summary>
    /// Returns a copy of the pixels (RGBA, not premultiplied, in the color space of the bitmap) and the origin-clean flag
    /// (e.g. for <c>createImageBitmap()</c> and the serialization).
    /// </summary>
    public BitmapPixels GetPixels()
    {
        var pixelFormat = PixelFormat;

        // A bitmap larger than the limit, or than the available memory, has no surface: it has no pixels (it is serialized as "data:,",
        // as in the browsers)
        if (Width > 0 && Height > 0 && !HasPixels)
            return new BitmapPixels(0, 0, [], IsOriginClean, pixelFormat, Options.ColorSpace);

        var pixels = new byte[(long)Width * Height * (pixelFormat == ImageDataPixelFormat.RgbaFloat16 ? 8 : 4)];
        if (Width > 0 && Height > 0)
        {
            ReadPixels(0, 0, Width, Height, pixels, pixelFormat);
        }

        return new BitmapPixels(Width, Height, pixels, IsOriginClean, pixelFormat, Options.ColorSpace);
    }
}
