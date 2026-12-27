using System.Buffers;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>
/// A <see cref="RenderingSurface"/> of an <see cref="ImagingRenderingBackend"/>: an image of RGBA pixels (straight alpha) drawn by
/// the drawing API of Meziantou.Framework.Imaging. A canvas has 8-bit or half-float components; the other
/// surfaces (the snapshots of the view transitions, the SVG images) have 16 bits per component, as the screenshots.
/// </summary>
internal sealed class ImagingRenderingSurface : RenderingSurface
{
    /// <summary>The maximum number of pixels of a canvas with the precision of the page (128 MiB).</summary>
    private const long MaxWidePixelCount = 16_777_216;

    private readonly ImagingRenderingBackend _backend;
    private Image<Rgba32>? _image;
    private Image<Rgba64>? _wideImage;

    /// <summary>Whether the 16-bit image is the one of a canvas of 8-bit components: the alpha ties of the pixels that are read are rounded down.</summary>
    private bool _isWideCanvas;
    private Image<RgbaHalf>? _halfImage;
    private readonly RenderingColorSpace _colorSpace;
    private readonly bool _hasAlpha;

    private ImagingRenderingSurface(ImagingRenderingBackend backend, Image<Rgba32>? image, Image<Rgba64>? wideImage, RenderingSurfaceOptions options, Image<RgbaHalf>? halfImage = null)
    {
        _backend = backend;
        _image = image;
        _wideImage = wideImage;
        _halfImage = halfImage;
        _colorSpace = options.ColorSpace;
        _hasAlpha = options.HasAlpha;
    }

    /// <inheritdoc/>
    public override int Width => _image?.Width ?? _wideImage?.Width ?? _halfImage!.Width;

    /// <inheritdoc/>
    public override int Height => _image?.Height ?? _wideImage?.Height ?? _halfImage!.Height;

    private ImageFrame Frame => _image is not null ? _image.Frames[0] : _wideImage is not null ? _wideImage.Frames[0] : _halfImage!.Frames[0];

    /// <summary>Creates a surface, or returns null when it is too large or cannot be allocated.</summary>
    public static ImagingRenderingSurface? Create(ImagingRenderingBackend backend, int width, int height, RenderingSurfaceOptions options)
    {
        var isHalfFloat = options.IsCanvasBitmap && options.ColorType == CanvasColorType.Float16;
        var isNarrow = options.IsCanvasBitmap && !isHalfFloat && (!options.KeepsPagePrecision || (long)width * height > MaxWidePixelCount);
        if (width < 1 || height < 1 || BitmapPixels.IsTooLarge(width, height, isNarrow ? ImageDataPixelFormat.RgbaUnorm8 : ImageDataPixelFormat.RgbaFloat16))
            return null;

        try
        {
            var configuration = CreateConfiguration(backend, width, height, bytesPerPixel: isNarrow ? 4 : 8);
            // A transparent surface is initially transparent black, an opaque one opaque black
            if (isHalfFloat)
            {
                var halfImage = options.HasAlpha ? new Image<RgbaHalf>(width, height, configuration) : new Image<RgbaHalf>(width, height, new RgbaHalf(Half.Zero, Half.Zero, Half.Zero, Half.One), configuration);
                return new ImagingRenderingSurface(backend, image: null, wideImage: null, options, halfImage);
            }

            if (isNarrow)
            {
                var image = options.HasAlpha ? new Image<Rgba32>(width, height, configuration) : new Image<Rgba32>(width, height, new Rgba32(0, 0, 0, 255), configuration);
                return new ImagingRenderingSurface(backend, image, wideImage: null, options);
            }

            var wideImage = options.HasAlpha ? new Image<Rgba64>(width, height, configuration) : new Image<Rgba64>(width, height, new Rgba64(0, 0, 0, ushort.MaxValue), configuration);
            return new ImagingRenderingSurface(backend, image: null, wideImage, options) { _isWideCanvas = options.IsCanvasBitmap };
        }
        catch (Exception exception) when (exception is OutOfMemoryException or OverflowException or ImageResourceLimitException)
        {
            return null;
        }
    }

    /// <summary>The configuration of an image of the surface: its pixels do not reduce the memory that the drawings can use.</summary>
    private static ImageConfiguration CreateConfiguration(ImagingRenderingBackend backend, int width, int height, int bytesPerPixel)
        => backend.CreateDrawingConfiguration(width, height, ((long)width * height * bytesPerPixel) + ImageResourceLimits.DefaultMaxLiveAllocationBytes);

    /// <inheritdoc/>
    public override void Draw(DisplayList displayList)
    {
        ArgumentNullException.ThrowIfNull(displayList);
        try
        {
            if (DisplayListRasterizer.IsWithinWorkingMemory(displayList, Width, Height))
            {
                _backend.Rasterize(Frame, displayList, _colorSpace, WebPlatformTelemetry.RasterTargetSurface);
            }
            else if (_image is not null)
            {
                DrawInBands(ref _image, displayList);
            }
            else if (_wideImage is not null)
            {
                DrawInBands(ref _wideImage, displayList);
            }
            else
            {
                DrawInBands(ref _halfImage!, displayList);
            }
        }
        catch (ImageResourceLimitException)
        {
            // A single row needs more memory than the limit: it is not drawn, as the browsers lose the drawings they have no memory for
        }
        finally
        {
            // (also when the limits of the script stop the drawing: the canvas keeps its first drawings)
            MakeOpaque();
        }
    }

    private void DrawInBands<TPixel>(ref Image<TPixel> image, DisplayList displayList)
        where TPixel : unmanaged
    {
        if (!DisplayListRasterizer.ReadsOtherRows(displayList))
        {
            var target = (ImageFrame<TPixel>)image.Frames[0];
            _backend.RasterizeInBands(target, Width, Height, displayList, _colorSpace, WebPlatformTelemetry.RasterTargetSurface, (frame, frameRow, row, count) => DisplayListRasterizer.CopyRows(frame, frameRow, target, row, count));
            return;
        }

        // The bands read the initial pixels of the rows of the previous ones
        var result = image.Clone();
        try
        {
            var target = (ImageFrame<TPixel>)result.Frames[0];
            _backend.RasterizeInBands((ImageFrame<TPixel>)image.Frames[0], Width, Height, displayList, _colorSpace, WebPlatformTelemetry.RasterTargetSurface, (frame, frameRow, row, count) => DisplayListRasterizer.CopyRows(frame, frameRow, target, row, count));
        }
        catch
        {
            result.Dispose();
            throw;
        }

        image.Dispose();
        image = result;
    }

    /// <inheritdoc/>
    public override void DrawWithPagePrecision(DisplayList displayList)
    {
        ArgumentNullException.ThrowIfNull(displayList);
        if (_image is not null && (long)Width * Height <= MaxWidePixelCount)
        {
            WidenImage(_image);
        }

        Draw(displayList);
    }

    /// <summary>Replaces the 8-bit image of the surface with a 16-bit one: the pixels that are not drawn do not change, as their components give back the 8-bit ones.</summary>
    private void WidenImage(Image<Rgba32> image)
    {
        var width = Width;
        var wideImage = new Image<Rgba64>(width, Height, CreateConfiguration(_backend, width, Height, bytesPerPixel: 8));
        var row = ArrayPool<Rgba64>.Shared.Rent(width);
        try
        {
            for (var y = 0; y < Height; y++)
            {
                image.Frames[0].ProcessPixelRows((row, y), static (accessor, state) => PixelConversions.FromBytes(unsafe(MemoryMarshal.AsBytes(accessor.GetRowSpan(state.y))), state.row.AsSpan(0, accessor.Width)));
                wideImage.Frames[0].ProcessPixelRows((row, y), static (accessor, state) => state.row.AsSpan(0, accessor.Width).CopyTo(accessor.GetRowSpan(state.y)));
            }
        }
        finally
        {
            ArrayPool<Rgba64>.Shared.Return(row);
        }

        _wideImage = wideImage;
        _isWideCanvas = true;
        _image = null;
        image.Dispose();
    }

    /// <inheritdoc/>
    public override void Clear(DisplayColor color)
    {
        var rgba64 = ColorSpaces.ToRgba64(color, _colorSpace);
        if (_image is not null)
        {
            var pixel = new Rgba32(PixelConversions.ToByte(rgba64.R), PixelConversions.ToByte(rgba64.G), PixelConversions.ToByte(rgba64.B), PixelConversions.ToByte(rgba64.A));
            _image.Frames[0].ProcessPixelRows(pixel, static (accessor, pixel) =>
            {
                for (var y = 0; y < accessor.Height; y++)
                {
                    accessor.GetRowSpan(y).Fill(pixel);
                }
            });
        }
        else if (_wideImage is not null)
        {
            _wideImage.Frames[0].ProcessPixelRows(rgba64, static (accessor, pixel) =>
            {
                for (var y = 0; y < accessor.Height; y++)
                {
                    accessor.GetRowSpan(y).Fill(pixel);
                }
            });
        }
        else
        {
            var colorFloat = ColorSpaces.ToRgbaFloat(color, _colorSpace);
            var pixel = new RgbaHalf((Half)colorFloat.R, (Half)colorFloat.G, (Half)colorFloat.B, (Half)colorFloat.A);
            _halfImage!.Frames[0].ProcessPixelRows(pixel, (accessor, pixel) =>
            {
                for (var y = 0; y < accessor.Height; y++)
                {
                    accessor.GetRowSpan(y).Fill(pixel);
                }
            });
        }

        MakeOpaque();
    }

    /// <inheritdoc/>
    public override void ReadPixels(int x, int y, int width, int height, Span<byte> destination, ImageDataPixelFormat pixelFormat = ImageDataPixelFormat.RgbaUnorm8)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        var length = (long)width * height * (pixelFormat == ImageDataPixelFormat.RgbaFloat16 ? 8 : 4);
        if (destination.Length < length)
            throw new ArgumentException("The destination is too small.", nameof(destination));

        // The pixels outside of the surface are transparent black
        destination[..(int)length].Clear();
        var area = Intersect(x, y, width, height);
        if (area.Width <= 0 || area.Height <= 0)
            return;

        if (_halfImage is not null)
        {
            var pixels = new RgbaHalf[area.Width * area.Height];
            _halfImage.Frames[0].ProcessPixelRows((pixels, area), (accessor, state) =>
            {
                var (pixels, area) = state;
                for (var row = 0; row < area.Height; row++)
                {
                    accessor.GetRowSpan(area.Y + row).Slice(area.X, area.Width).CopyTo(pixels.AsSpan(row * area.Width));
                }
            });
            var bytes = unsafe(MemoryMarshal.AsBytes(pixels.AsSpan()));
            var bytesPerPixel = pixelFormat == ImageDataPixelFormat.RgbaFloat16 ? 8 : 4;
            for (var row = 0; row < area.Height; row++)
            {
                var target = destination.Slice((int)(((((long)area.Y + row - y) * width) + (area.X - x)) * bytesPerPixel), area.Width * bytesPerPixel);
                var source = bytes.Slice(row * area.Width * 8, area.Width * 8);
                if (pixelFormat == ImageDataPixelFormat.RgbaFloat16)
                    source.CopyTo(target);
                else
                    CanvasRenderingContext2DBase.CopyHalfToBytes(source, target);
            }

            return;
        }

        if (pixelFormat == ImageDataPixelFormat.RgbaFloat16)
        {
            var bytes = new byte[checked(width * height * 4)];
            ReadPixels(x, y, width, height, bytes);
            var halves = unsafe(MemoryMarshal.Cast<byte, Half>(destination));
            for (var i = 0; i < bytes.Length; i++)
            {
                halves[i] = (Half)(bytes[i] / 255.0);
            }

            return;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(area.Width * area.Height * 4);
        try
        {
            if (_image is not null)
            {
                _image.Frames[0].ProcessPixelRows((buffer, area), static (accessor, state) =>
                {
                    var (buffer, area) = state;
                    for (var row = 0; row < area.Height; row++)
                    {
                        var rowBytes = unsafe(MemoryMarshal.AsBytes(accessor.GetRowSpan(area.Y + row).Slice(area.X, area.Width)));
                        rowBytes.CopyTo(buffer.AsSpan(row * area.Width * 4));
                    }
                });
            }
            else
            {
                var roundedRow = _isWideCanvas ? new Rgba64[area.Width] : null;
                _wideImage!.Frames[0].ProcessPixelRows((buffer, area, roundedRow), static (accessor, state) =>
                {
                    var (buffer, area, roundedRow) = state;
                    for (var row = 0; row < area.Height; row++)
                    {
                        ReadOnlySpan<Rgba64> pixels = accessor.GetRowSpan(area.Y + row).Slice(area.X, area.Width);
                        if (roundedRow is not null)
                        {
                            // (a copy: the pixels of the surface do not change)
                            pixels.CopyTo(roundedRow);
                            PixelConversions.RoundAlphaTiesDown(roundedRow);
                            pixels = roundedRow;
                        }

                        PixelConversions.ToBytes(pixels, buffer.AsSpan(row * area.Width * 4, area.Width * 4));
                    }
                });
            }

            for (var row = 0; row < area.Height; row++)
            {
                buffer.AsSpan(row * area.Width * 4, area.Width * 4).CopyTo(destination[(int)(((((long)area.Y + row - y) * width) + (area.X - x)) * 4)..]);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <inheritdoc/>
    public override void WritePixels(int x, int y, int width, int height, ReadOnlySpan<byte> source, ImageDataPixelFormat pixelFormat = ImageDataPixelFormat.RgbaUnorm8)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (width == 0 || height == 0)
            return;

        var length = (long)width * height * (pixelFormat == ImageDataPixelFormat.RgbaFloat16 ? 8 : 4);
        if (source.Length < length)
            throw new ArgumentException("The source is too small.", nameof(source));

        // The pixels replace the ones of the surface, without compositing
        var area = Intersect(x, y, width, height);
        if (area.Width <= 0 || area.Height <= 0)
            return;

        if (_halfImage is not null)
        {
            var pixels = new RgbaHalf[area.Width * area.Height];
            var halves = unsafe(MemoryMarshal.Cast<RgbaHalf, Half>(pixels.AsSpan()));
            for (var row = 0; row < area.Height; row++)
            {
                var offset = (int)(((((long)area.Y + row - y) * width) + (area.X - x)) * 4);
                if (pixelFormat == ImageDataPixelFormat.RgbaFloat16)
                {
                    var sourceHalves = unsafe(MemoryMarshal.Cast<byte, Half>(source.Slice(offset * 2, area.Width * 8)));
                    sourceHalves.CopyTo(halves.Slice(row * area.Width * 4));
                }
                else
                {
                    for (var i = 0; i < area.Width * 4; i++)
                    {
                        halves[(row * area.Width * 4) + i] = (Half)(source[offset + i] / 255.0);
                    }
                }
            }

            _halfImage.Frames[0].ProcessPixelRows((pixels, area), (accessor, state) =>
            {
                var (pixels, area) = state;
                for (var row = 0; row < area.Height; row++)
                {
                    pixels.AsSpan(row * area.Width, area.Width).CopyTo(accessor.GetRowSpan(area.Y + row).Slice(area.X, area.Width));
                }
            });
            MakeOpaque(area.Y, area.Height);
            return;
        }

        if (pixelFormat == ImageDataPixelFormat.RgbaFloat16)
        {
            var bytes = new byte[checked(width * height * 4)];
            CanvasRenderingContext2DBase.CopyHalfToBytes(source[..(int)length], bytes);
            WritePixels(x, y, width, height, bytes);
            return;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(area.Width * area.Height * 4);
        try
        {
            for (var row = 0; row < area.Height; row++)
            {
                source.Slice((int)(((((long)area.Y + row - y) * width) + (area.X - x)) * 4), area.Width * 4).CopyTo(buffer.AsSpan(row * area.Width * 4));
            }

            if (_image is not null)
            {
                _image.Frames[0].ProcessPixelRows((buffer, area), static (accessor, state) =>
                {
                    var (buffer, area) = state;
                    for (var row = 0; row < area.Height; row++)
                    {
                        buffer.AsSpan(row * area.Width * 4, area.Width * 4).CopyTo(unsafe(MemoryMarshal.AsBytes(accessor.GetRowSpan(area.Y + row).Slice(area.X, area.Width))));
                    }
                });
            }
            else
            {
                _wideImage!.Frames[0].ProcessPixelRows((buffer, area), static (accessor, state) =>
                {
                    var (buffer, area) = state;
                    for (var row = 0; row < area.Height; row++)
                    {
                        PixelConversions.FromBytes(buffer.AsSpan(row * area.Width * 4, area.Width * 4), accessor.GetRowSpan(area.Y + row).Slice(area.X, area.Width));
                    }
                });
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        MakeOpaque(area.Y, area.Height);
    }

    /// <inheritdoc/>
    public override RenderingImage CreateSnapshot() => new ImagingRenderingImage(_image is not null ? _image.Clone() : _wideImage is not null ? _wideImage.Clone() : _halfImage!.Clone(), _colorSpace, isPremultipliedBitmap: _image is not null);

    /// <inheritdoc/>
    public override RenderingImage CreateRoundedSnapshot()
    {
        if (!_isWideCanvas)
            return CreateSnapshot();

        var bytes = new byte[checked(Width * Height * 4)];
        ReadPixels(0, 0, Width, Height, bytes);
        return new ImagingRenderingImage(Image.ImportPixelBytes<Rgba32>(bytes, Width, Height, Width * 4, ImagingImageDecoder.Configuration), _colorSpace, isPremultipliedBitmap: true);
    }

    /// <inheritdoc/>
    public override RenderingImage? CreateRoundedSnapshot(int x, int y, int width, int height)
    {
        // The other surfaces are not read by the canvases
        if (_wideImage is not null && !_isWideCanvas)
            return null;

        var pixelFormat = _halfImage is not null ? ImageDataPixelFormat.RgbaFloat16 : ImageDataPixelFormat.RgbaUnorm8;
        var stride = checked(width * (_halfImage is not null ? 8 : 4));
        var length = checked(stride * height);
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var pixels = buffer.AsSpan(0, length);
            ReadPixels(x, y, width, height, pixels, pixelFormat);
            return _halfImage is not null
                ? new ImagingRenderingImage(Image.ImportPixelBytes<RgbaHalf>(pixels, width, height, stride, ImagingImageDecoder.Configuration), _colorSpace)
                : new ImagingRenderingImage(Image.ImportPixelBytes<Rgba32>(pixels, width, height, stride, ImagingImageDecoder.Configuration), _colorSpace, isPremultipliedBitmap: true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>The intersection of a rectangle with the surface.</summary>
    private (int X, int Y, int Width, int Height) Intersect(int x, int y, int width, int height)
    {
        var left = Math.Max(0, x);
        var top = Math.Max(0, y);
        var right = (int)Math.Min(Width, (long)x + width);
        var bottom = (int)Math.Min(Height, (long)y + height);
        return (left, top, right - left, bottom - top);
    }

    /// <summary>
    /// The pixels of a surface without alpha channel are opaque: a pixel that is not opaque gets the color it has over black,
    /// as on the frames without alpha of Meziantou.Framework.Imaging.
    /// </summary>
    private void MakeOpaque() => MakeOpaque(0, Height);

    /// <summary>Makes the pixels of some rows opaque (see <see cref="MakeOpaque()"/>).</summary>
    private void MakeOpaque(int top, int count)
    {
        if (_hasAlpha)
            return;

        if (_image is not null)
        {
            _image.Frames[0].ProcessPixelRows((top, count), static (accessor, rows) =>
            {
                for (var y = rows.top; y < rows.top + rows.count; y++)
                {
                    foreach (ref var pixel in accessor.GetRowSpan(y))
                    {
                        if (pixel.A != 255)
                        {
                            pixel = new Rgba32(Multiply8(pixel.R, pixel.A), Multiply8(pixel.G, pixel.A), Multiply8(pixel.B, pixel.A), 255);
                        }
                    }
                }
            });
        }
        else if (_wideImage is not null)
        {
            _wideImage.Frames[0].ProcessPixelRows((top, count), static (accessor, rows) =>
            {
                for (var y = rows.top; y < rows.top + rows.count; y++)
                {
                    foreach (ref var pixel in accessor.GetRowSpan(y))
                    {
                        if (pixel.A != ushort.MaxValue)
                        {
                            pixel = new Rgba64(Multiply16(pixel.R, pixel.A), Multiply16(pixel.G, pixel.A), Multiply16(pixel.B, pixel.A), ushort.MaxValue);
                        }
                    }
                }
            });
        }
        else
        {
            _halfImage!.Frames[0].ProcessPixelRows((top, count), static (accessor, rows) =>
            {
                for (var y = rows.top; y < rows.top + rows.count; y++)
                {
                    foreach (ref var pixel in accessor.GetRowSpan(y))
                    {
                        if (pixel.A != Half.One)
                        {
                            var alpha = (float)pixel.A;
                            pixel = new RgbaHalf((Half)((float)pixel.R * alpha), (Half)((float)pixel.G * alpha), (Half)((float)pixel.B * alpha), Half.One);
                        }
                    }
                }
            });
        }

    }

    private static byte Multiply8(byte value, byte alpha) => (byte)(((value * alpha) + 127) / 255);

    private static ushort Multiply16(ushort value, ushort alpha) => (ushort)((((long)value * alpha) + 32767) / 65535);

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _image?.Dispose();
            _wideImage?.Dispose();
            _halfImage?.Dispose();
        }
    }
}
