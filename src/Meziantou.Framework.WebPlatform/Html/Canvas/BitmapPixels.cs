using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The bitmap data of an <see cref="ImageBitmap"/> or of the output bitmap of an <see cref="ImageBitmapRenderingContext"/>
/// (https://html.spec.whatwg.org/multipage/imagebitmap-and-animations.html#concept-imagebitmap-bitmap-data): immutable pixels in
/// the format of the canvases (4 bytes or 4 half floats per pixel, R, G, B, A, not premultiplied) in a color space (sRGB, or
/// Display P3 for the bitmap of a Display P3 canvas or image data, or of an image whose colors are outside of the gamut of
/// sRGB), and its origin-clean flag. The image a rendering backend draws is created on demand (<see cref="GetPaintImage"/>).
/// </summary>
internal sealed class BitmapPixels
{
    /// <summary>The maximum number of bytes of the pixels of a bitmap (the limit of the surfaces of the backends): 268,435,456 pixels of 8-bit components, 134,217,728 pixels of half floats.</summary>
    private const long MaxByteCount = 1024L * 1024 * 1024;

    private readonly Lock _lock = new();
    private PaintImage? _paintImage;
    private byte[]? _rgba;

    public BitmapPixels(int width, int height, byte[] rgba, bool originClean = true, ImageDataPixelFormat pixelFormat = ImageDataPixelFormat.RgbaUnorm8, RenderingColorSpace colorSpace = RenderingColorSpace.Srgb)
    {
        Width = width;
        Height = height;
        PixelBytes = rgba;
        PixelFormat = pixelFormat;
        ColorSpace = colorSpace;
        IsOriginClean = originClean;
    }

    /// <summary>The width in pixels.</summary>
    public int Width { get; }

    /// <summary>The height in pixels.</summary>
    public int Height { get; }

    /// <summary>The pixels, row by row (4 bytes per pixel, not premultiplied, in <see cref="ColorSpace"/>). They must not be modified.</summary>
    public byte[] Rgba
    {
        get
        {
            if (PixelFormat == ImageDataPixelFormat.RgbaUnorm8)
                return PixelBytes;

            lock (_lock)
            {
                if (_rgba is null)
                {
                    _rgba = new byte[(long)Width * Height * 4];
                    CanvasRenderingContext2DBase.CopyHalfToBytes(PixelBytes, _rgba);
                }

                return _rgba;
            }
        }
    }

    /// <summary>The stored pixels, in their original component format.</summary>
    public byte[] PixelBytes { get; }

    /// <summary>The component format of the pixels.</summary>
    public ImageDataPixelFormat PixelFormat { get; }

    /// <summary>The color space of the pixels.</summary>
    public RenderingColorSpace ColorSpace { get; }

    /// <summary>
    /// Whether the pixels do not come from a resource of another origin (https://html.spec.whatwg.org/multipage/canvas.html#concept-canvas-origin-clean):
    /// a canvas that draws a bitmap that is not origin-clean cannot be read.
    /// </summary>
    public bool IsOriginClean { get; }

    /// <summary>
    /// The high dynamic range rendition of the bitmap (half floats, of the same size), which the canvases of half floats draw, or
    /// null: the bitmap of a decoded image (the pixels of this object are the ones of the standard dynamic range).
    /// </summary>
    public BitmapPixels? HdrRendition { get; init; }

    /// <summary>Whether the pixels of a bitmap of a size have more bytes than the limit (1 GiB): a canvas of that size has no pixels.</summary>
    public static bool IsTooLarge(double width, double height, ImageDataPixelFormat pixelFormat = ImageDataPixelFormat.RgbaUnorm8)
        => width * height > MaxByteCount / (pixelFormat == ImageDataPixelFormat.RgbaFloat16 ? 8 : 4);

    /// <summary>Creates a transparent black bitmap, or a bitmap without pixels when the size is too large (<see cref="IsTooLarge"/>).</summary>
    public static BitmapPixels CreateTransparent(int width, int height) => IsTooLarge(width, height) ? new(0, 0, []) : new(width, height, new byte[(long)width * height * 4]);

    /// <summary>Returns the image a backend draws for the bitmap (created the first time), or null when the backend cannot create it.</summary>
    public PaintImage? GetPaintImage(RenderingBackend backend)
    {
        lock (_lock)
        {
            if (_paintImage is not null && _paintImage.GetDecodedImage(backend) is not null)
                return _paintImage;

            if (Width <= 0 || Height <= 0 || backend.CreateImage(Width, Height, PixelBytes, PixelFormat, ColorSpace) is not { } image)
                return null;

            if (HdrRendition is { } hdr && backend.CreateImage(hdr.Width, hdr.Height, hdr.PixelBytes, hdr.PixelFormat, hdr.ColorSpace) is { } hdrImage)
            {
                image.SetHdrRendition(hdrImage);
            }

            _paintImage = new PaintImage("", backend, image);
            return _paintImage;
        }
    }
}
