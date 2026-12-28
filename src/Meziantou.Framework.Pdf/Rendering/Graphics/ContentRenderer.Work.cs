using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Pdf.Rendering.Colors;

namespace Meziantou.Framework.Pdf.Rendering.Graphics;

/// <content>
/// The work of the paintings that their operators do not show: the pixels they change on the device, and the dashes of the
/// lines. The weights are proportional to the time a pixel takes, measured on a page painted whole: an operation of
/// <see cref="PdfRenderOptions.MaxOperations"/> is less than a microsecond.
/// </content>
internal sealed partial class ContentRenderer
{
    private const int PixelsPerOperation = 4096;
    private const int DashesPerOperation = 4;

    // An opaque color that replaces the pixels
    private const int OpaqueWeight = 1;

    // A color composited with the pixels: an alpha, or a blend mode whose components are independent
    private const int CompositedWeight = 4;

    // Hue, Saturation, Color and Luminosity
    private const int NonSeparableBlendWeight = 64;

    // The resampling of an image, without interpolation and with it
    private const int NearestImageWeight = 16;
    private const int InterpolatedImageWeight = 32;

    // The repeated image of a tiling pattern, whose axes can have any direction
    private const int TilingWeight = 64;

    // The layers of a drawing and of its mask, of a filter, and of an element of a knockout group
    private const int MaskWeight = 32;
    private const int FilterWeight = 32;
    private const int KnockoutWeight = 32;

    // The outline of a glyph
    private const int GlyphStrokeOperations = 16;

    // The clipping paths a page usually has: the ones of the page and of a figure
    private const int FreeClipDepth = 2;

    // The rows of the device that a clipping path is read on, for each painting
    private const int ClipRowsPerOperation = 256;

    // The coverage of a clipping path
    private const int ClipWeight = 2;

    /// <summary>Charges the pixels of the device a painting changes, those that the clipping region leaves.</summary>
    /// <param name="bounds">The pixels the painting can change.</param>
    /// <param name="weight">The weight of a pixel, without the one of the clipping paths.</param>
    private void ChargePixels(Imaging.Rectangle bounds, int weight)
    {
        var clipDepth = _state.Clip?.Depth ?? 0;
        weight += clipDepth * ClipWeight;

        // The clipping paths are read again for each painting, even a small one, and take longer on a larger device
        if (clipDepth > FreeClipDepth)
        {
            _cache.Charge(clipDepth * (1L + ((long)DeviceSize.Height / ClipRowsPerOperation)));
        }

        // The operators already count the small paintings, such as the glyphs of a text
        if ((long)bounds.Width * bounds.Height * weight < PixelsPerOperation)
            return;

        if (_state.Clip is not null)
        {
            var area = RectangleD.Intersect(GetClipBounds(), new RectangleD(bounds.X, bounds.Y, bounds.Width, bounds.Height));
            if (ToPixelBounds(area, margin: 1) is not { } visible)
                return;

            bounds = Imaging.Rectangle.Intersect(bounds, visible);
        }

        var operations = (long)bounds.Width * bounds.Height * weight / PixelsPerOperation;
        if (operations > 0)
        {
            _cache.Charge(operations);
        }
    }

    /// <summary>Gets the weight of a pixel painted with the fill or stroke color, through the soft mask and the transfer functions of the graphics state.</summary>
    private int GetPaintWeight(bool stroke)
    {
        var weight = GetCompositionWeight(stroke ? _state.StrokeAlpha : _state.FillAlpha) + GetLayerWeight();
        if (ForcedColor is null && (stroke ? _state.StrokeColorSpace : _state.FillColorSpace) is RenderColorSpace.PatternSpace)
        {
            // A tiling pattern is a stream; the rasterizer charges the pixels of a shading pattern
            weight += (stroke ? _state.StrokePattern : _state.FillPattern) is Objects.PdfStream ? TilingWeight : NearestImageWeight;
        }

        return weight;
    }

    /// <summary>Gets the weight of the composition of a pixel with an alpha and the blend mode of the graphics state.</summary>
    private int GetCompositionWeight(double alpha) => _state.BlendMode switch
    {
        BlendMode.Hue or BlendMode.Saturation or BlendMode.Color or BlendMode.Luminosity => NonSeparableBlendWeight,
        BlendMode.Normal when alpha >= 1 => OpaqueWeight,
        _ => CompositedWeight,
    };

    /// <summary>Gets the weight of the layers a painting is drawn on.</summary>
    private int GetLayerWeight() => (HasSoftMaskLayer() ? MaskWeight : 0) + (_state.Transfer is not null ? FilterWeight : 0);

    /// <summary>Charges the dashes of a line that the device can show.</summary>
    /// <param name="path">The path, in the space the dashes are measured in.</param>
    /// <param name="transform">The transform from the space of the path to device space.</param>
    /// <param name="margin">The pixels the line paints around its path.</param>
    private void ChargeDashes(VectorPath path, AffineTransform transform, double margin)
    {
        var dashes = _state.DashArray;
        var patternLength = dashes.Sum();
        if (!(patternLength > 0))
            return;

        // The canvas cuts the part of a segment that is on the device, whose length is at most its diagonal
        var visible = new RectangleD(-margin, -margin, DeviceSize.Width + (2 * margin), DeviceSize.Height + (2 * margin));
        var diagonal = double.Hypot(visible.Width, visible.Height);
        var length = 0.0;
        PointD start = default;
        PointD current = default;
        foreach (var segment in path.EnumerateSegments())
        {
            switch (segment.Kind)
            {
                case PathSegmentKind.MoveTo:
                    start = segment.Point;
                    break;

                // The curve is shorter than the lines between its points, and inside their box
                case PathSegmentKind.QuadraticBezierTo:
                    AddLine(current, segment.Control1);
                    AddLine(segment.Control1, segment.Point);
                    break;
                case PathSegmentKind.CubicBezierTo:
                    AddLine(current, segment.Control1);
                    AddLine(segment.Control1, segment.Control2);
                    AddLine(segment.Control2, segment.Point);
                    break;
                case PathSegmentKind.LineTo:
                    AddLine(current, segment.Point);
                    break;
                case PathSegmentKind.Close:
                    AddLine(current, start);
                    current = start;
                    continue;
            }

            current = segment.Point;
        }

        // Half of the lengths of the pattern are dashes
        var count = length / patternLength * Math.Max(1, dashes.Length / 2.0) / DashesPerOperation;
        if (count >= 1)
        {
            _cache.Charge((long)Math.Min(count, long.MaxValue / 2));
        }

        void AddLine(PointD from, PointD to)
        {
            var deviceFrom = transform.Transform(from);
            var deviceTo = transform.Transform(to);
            var deviceLength = double.Hypot(deviceTo.X - deviceFrom.X, deviceTo.Y - deviceFrom.Y);
            if (deviceLength > 0 && Math.Max(deviceFrom.X, deviceTo.X) >= visible.Left && Math.Min(deviceFrom.X, deviceTo.X) <= visible.Right && Math.Max(deviceFrom.Y, deviceTo.Y) >= visible.Top && Math.Min(deviceFrom.Y, deviceTo.Y) <= visible.Bottom)
            {
                length += double.Hypot(to.X - from.X, to.Y - from.Y) * Math.Min(1, diagonal / deviceLength);
            }
        }
    }
}
