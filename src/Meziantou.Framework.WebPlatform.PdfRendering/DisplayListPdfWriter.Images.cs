using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Rendering;
using ImagingImage = Meziantou.Framework.Imaging.Image;
using PdfImage = Meziantou.Framework.Pdf.PdfImage;
using Rgba32 = Meziantou.Framework.Imaging.Rgba32;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

internal sealed partial class DisplayListPdfWriter
{
    /// <summary>Draws the area of an image scaled into a rectangle: the image is clipped to the rectangle when only a part of it is drawn.</summary>
    private void DrawImage(DrawImageItem draw)
    {
        var source = draw.SourceRect;
        var destination = draw.DestinationRect;
        if (!(source.Width > 0) || !(source.Height > 0) || !(destination.Width > 0) || !(destination.Height > 0))
            return;

        if (_owner.GetImage(draw.Image) is not { } image)
            return;

        // The source rectangle is in the natural pixels of the image
        var naturalWidth = draw.Image.Width > 0 ? draw.Image.Width : image.Width;
        var naturalHeight = draw.Image.Height > 0 ? draw.Image.Height : image.Height;
        var scaleX = destination.Width / source.Width;
        var scaleY = destination.Height / source.Height;
        var x = destination.X - (source.X * scaleX);
        var y = destination.Y - (source.Y * scaleY);
        var width = naturalWidth * scaleX;
        var height = naturalHeight * scaleY;

        Mark(draw);
        _builder.SaveGraphicsState();
        if (draw.Paint is { } paint)
        {
            var alpha = float.IsNaN(paint.Color.A) ? 0 : Math.Clamp(paint.Color.A, 0, 1);
            if (alpha <= 0)
            {
                _builder.RestoreGraphicsState();
                return;
            }

            var blend = ToPdf(paint.BlendMode);
            if (alpha < 1 || blend != Pdf.PdfBlendMode.Normal)
            {
                _builder.SetGraphicsState(_owner.GetGraphicsState(alpha, blend));
            }
        }

        if (source.X > 0 || source.Y > 0 || source.Right < naturalWidth || source.Bottom < naturalHeight)
        {
            _builder.Rectangle(destination.X, destination.Y, destination.Width, destination.Height).Clip().EndPath();
        }

        // The first row of an image is at the top of its unit square: the y axis of the items points down
        _builder.DrawImage(image, x, y + height, width, -height);
        _builder.RestoreGraphicsState();
    }

    /// <summary>
    /// Rasterizes items (a balanced sequence of the display list) in the CSS px of the page, at the rasterization scale of
    /// the document, and draws the image at their place: in the area of their bounds (in the coordinates of the items), or of
    /// the clip when the bounds are not known. The image is cropped to the pixels that are not transparent. The items that are
    /// drawn again at the same place (e.g. a fixed box, on each page) use the same image.
    /// </summary>
    /// <param name="items">The items.</param>
    /// <param name="localBounds">The bounds of the items, or null when they are not known.</param>
    /// <param name="mark">Marks the image as a content or as an artifact; null when it is already marked.</param>
    /// <returns>Whether an image is drawn: the items can be transparent.</returns>
    private bool Rasterize(IReadOnlyList<DisplayItem> items, PhysicalRect? localBounds, Action? mark = null)
    {
        // (with the pixels around the bounds that the antialiasing and the rounding of the filters can cover)
        const double PixelMargin = 2;
        var scale = _owner.Options.RasterizationScale;
        var area = localBounds is { } bounds ? PdfGeometry.Intersect(_state.Clip, PdfGeometry.Inflate(PdfGeometry.Transform(_state.ToPage, bounds), PixelMargin / scale)) : _state.Clip;
        if (area.IsEmpty || PdfGeometry.Invert(_state.ToPage) is not { } toItems)
            return false;

        // The pixels cover the area rounded outwards to the pixels of the scale (as the screenshots)
        const double Epsilon = 1e-6;
        var left = Math.Floor((area.Left * scale) + Epsilon);
        var top = Math.Floor((area.Top * scale) + Epsilon);
        var pixelWidth = (int)Math.Max(1, Math.Ceiling((area.Right * scale) - Epsilon) - left);
        var pixelHeight = (int)Math.Max(1, Math.Ceiling((area.Bottom * scale) - Epsilon) - top);

        var key = new RasterizedItems(items, _state.ToPage, (left, top, pixelWidth, pixelHeight));
        if (!_owner.RasterizedImages.TryGetValue(key, out var rasterized))
        {
            rasterized = RasterizePixels(items, left, top, pixelWidth, pixelHeight);
            _owner.RasterizedImages.Add(key, rasterized);
        }

        if (rasterized is not { } drawing)
            return false;

        var width = drawing.Image.Width / scale;
        var height = drawing.Image.Height / scale;
        left = (left + drawing.Left) / scale;
        top = (top + drawing.Top) / scale;
        mark?.Invoke();
        _builder.SaveGraphicsState();
        _builder.Transform(PdfGeometry.ToPdf(toItems));
        _builder.DrawImage(drawing.Image, left, top + height, width, -height);
        _builder.RestoreGraphicsState();
        return true;
    }

    /// <summary>Rasterizes items in an area of the pixels of the page: returns the image of the painted pixels and its position in the area, or null when the items are transparent.</summary>
    private RasterizedImage? RasterizePixels(IReadOnlyList<DisplayItem> items, double left, double top, int pixelWidth, int pixelHeight)
    {
        // The items are drawn by a surface of the rendering backend, in its pixels
        var scale = _owner.Options.RasterizationScale;
        var list = new DisplayItem[items.Count + 3];
        list[0] = SaveItem.Instance;
        list[1] = new TransformItem(DisplayMatrix.Translation(-left, -top).PreConcat(DisplayMatrix.Scale(scale, scale)).PreConcat(_state.ToPage));
        for (var i = 0; i < items.Count; i++)
        {
            list[i + 2] = items[i];
        }

        list[^1] = RestoreItem.Instance;
        using var surface = _owner.RasterizationBackend.CreateSurface(pixelWidth, pixelHeight, RenderingSurfaceOptions.Default);
        if (surface is null)
            return null;

        surface.Draw(new DisplayList(list, new PhysicalSize(pixelWidth, pixelHeight)));
        var pixels = new byte[checked(pixelWidth * pixelHeight * 4)];
        surface.ReadPixels(0, 0, pixelWidth, pixelHeight, pixels);
        if (GetPaintedPixels(pixels, pixelWidth, pixelHeight) is not { } painted)
            return null;

        using var bitmap = ImagingImage.ImportPixelBytes<Rgba32>(pixels.AsSpan(((painted.Top * pixelWidth) + painted.Left) * 4), painted.Width, painted.Height, pixelWidth * 4);
        return new RasterizedImage(PdfImage.FromImage(bitmap), painted.Left, painted.Top);
    }

    /// <summary>
    /// Returns the smallest rectangle of a bitmap (with 8-bit RGBA components) that contains its pixels that are not transparent,
    /// with the pixels around it: the viewers that interpolate an image read them at the edges of what it shows. Returns null
    /// when every pixel is transparent.
    /// </summary>
    private static (int Left, int Top, int Width, int Height)? GetPaintedPixels(ReadOnlySpan<byte> pixels, int width, int height)
    {
        var (left, top, right, bottom) = (width, -1, 0, 0);
        for (var y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * width * 4, width * 4);
            var first = 0;
            while (first < width && row[(first * 4) + 3] == 0)
            {
                first++;
            }

            if (first == width)
                continue;

            var last = width - 1;
            while (row[(last * 4) + 3] == 0)
            {
                last--;
            }

            left = Math.Min(left, first);
            right = Math.Max(right, last + 1);
            bottom = y + 1;
            if (top < 0)
            {
                top = y;
            }
        }

        if (top < 0)
            return null;

        left = Math.Max(left - 1, 0);
        top = Math.Max(top - 1, 0);
        return (left, top, Math.Min(right + 1, width) - left, Math.Min(bottom + 1, height) - top);
    }
}
