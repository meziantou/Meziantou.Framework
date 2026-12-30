using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Rendering;
using D = Meziantou.Framework.Imaging.Drawing;
using FontOutlineKind = Meziantou.Framework.Fonts.FontOutlineKind;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <content>
/// The culling of the items the bitmap cannot show: a long document has its whole display list drawn for a screenshot of its
/// viewport. Only the top-level rasterizer, which draws on the bitmap, culls: a drawing whose bounds, spread by everything
/// that can paint beyond its geometry (a stroke, a blur, the ink of the glyphs, the antialiasing), are outside of the bitmap
/// changes no pixel of it. The items are not culled where the pixels outside of the bitmap can be moved into it: under a 3D
/// transform, and in a layer with filters (a blur, the offset of a shadow); nor are the drawings with an operator that changes
/// the pixels where the drawing is transparent (copy, clear, ...).
/// </content>
internal sealed partial class DisplayListRasterizer
{
    /// <summary>
    /// The margin in pixels of the bitmap around the bounds of a drawing: the antialiasing, the snapping of the origins of the
    /// glyphs to the pixels, and the rounding of the radius of a blur.
    /// </summary>
    private const double CullingMargin = 4;

    /// <summary>The ink of a glyph is in this many ems around its origin, unless the box of the glyphs of the font is larger.</summary>
    private const double GlyphInkReach = 4;

    /// <summary>The number of glyphs from which the glyphs of a run are culled one by one.</summary>
    private const int MinCulledRunLength = 64;

    /// <summary>Whether the drawings outside of the bitmap are skipped (in the top-level rasterizer, outside of the layers with filters).</summary>
    private bool _culls;

    /// <summary>The size of the bitmap, in pixels, when the rasterizer culls.</summary>
    private double _cullingWidth;

    private double _cullingHeight;

    /// <summary>The number of drawings and of scopes of clips that were skipped because the bitmap cannot show them.</summary>
    private int _culledCount;

    /// <summary>Skips the drawings outside of a bitmap of a size.</summary>
    private void EnableCulling(int width, int height)
    {
        _culls = true;
        _cullingWidth = width;
        _cullingHeight = height;
    }

    /// <summary>Whether the items in the current state can be culled: the transform to the pixels is 2D.</summary>
    private bool CanCull => _culls && _transform3DDepth == 0 && _matrix.Matrix3d is null;

    /// <summary>Whether the items of a layer can be culled: its filters can move the pixels outside of the bitmap into it.</summary>
    private static bool CanCullIn(SaveLayerItem layer) => layer.Filters is not { Length: > 0 } && layer.BackdropFilters is not { Length: > 0 };

    /// <summary>Whether a clip shows nothing of the bitmap (its scope is then skipped).</summary>
    private bool IsCulled(PhysicalRect clipBounds)
    {
        if (!CanCull || !IsOutsideOfBitmap(clipBounds, reach: 0))
            return false;

        _culledCount++;
        return true;
    }

    /// <summary>Whether a drawing changes no pixel of the bitmap (it is then skipped).</summary>
    private bool IsCulled(DisplayItem item)
    {
        if (!CanCull)
            return false;

        var culled = item switch
        {
            DrawRectItem draw => CanCullPaint(draw.Paint) && IsOutsideOfBitmap(draw.Rect, GetReach(draw.Paint)),
            DrawRoundedRectItem draw => CanCullPaint(draw.Paint) && IsOutsideOfBitmap(draw.Rect.Rect, GetReach(draw.Paint)),
            DrawRingItem draw => CanCullPaint(draw.Paint) && IsOutsideOfBitmap(Union(draw.Outer.Rect, draw.Inner.Rect), GetReach(draw.Paint)),
            DrawGlyphsItem draw => CanCullPaint(draw.Paint) && TryGetInkBounds(draw, out var bounds, out var reach) && IsOutsideOfBitmap(bounds, reach),
            _ => false,
        };

        if (culled)
        {
            _culledCount++;
        }

        return culled;
    }

    /// <summary>Whether a drawing with a paint changes nothing where it is transparent (its operator keeps the backdrop there).</summary>
    private static bool CanCullPaint(DisplayPaint paint) => !ChangesBackdropWithTransparentSource(GetModes(paint.BlendMode).Composite);

    /// <summary>
    /// The distance, in the coordinates of the items, beyond the geometry of a drawing that a paint can change pixels at: the
    /// joins and the caps of a stroke, and the reach of a blur.
    /// </summary>
    private static double GetReach(DisplayPaint paint) => GetStrokeReach(paint) + GetBlurReach(paint);

    /// <summary>
    /// The distance beyond an outline that its stroke reaches: half the width times the miter limit for a miter join, half the
    /// width times √2 for a square cap (twice that, to be safe).
    /// </summary>
    private static double GetStrokeReach(DisplayPaint paint)
    {
        if (paint.Style != PaintStyle.Stroke)
            return 0;

        var width = paint.Stroke?.Width ?? 1;
        var miterLimit = paint.Stroke?.MiterLimit ?? 4;
        return Math.Abs(width) * Math.Max(miterLimit, 2);
    }

    /// <summary>The distance a blur of a paint spreads the drawing: the radius of its kernel is 3 standard deviations (4 to be safe).</summary>
    private static double GetBlurReach(DisplayPaint paint) => double.IsFinite(paint.BlurSigma) && paint.BlurSigma > 0 ? 4 * Math.Min(paint.BlurSigma, MaxDeviation) : 0;

    /// <summary>The box of two rectangles (whose width or height can be negative).</summary>
    private static PhysicalRect Union(PhysicalRect first, PhysicalRect second)
    {
        var left = Math.Min(Math.Min(first.X, first.X + first.Width), Math.Min(second.X, second.X + second.Width));
        var top = Math.Min(Math.Min(first.Y, first.Y + first.Height), Math.Min(second.Y, second.Y + second.Height));
        var right = Math.Max(Math.Max(first.X, first.X + first.Width), Math.Max(second.X, second.X + second.Width));
        var bottom = Math.Max(Math.Max(first.Y, first.Y + first.Height), Math.Max(second.Y, second.Y + second.Height));
        return new PhysicalRect(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// Returns the box of the origins of the glyphs of a run, and the distance from their origins the ink of the glyphs can reach
    /// (in the coordinates of the items); false when it is not known.
    /// </summary>
    /// <remarks>
    /// The outline of a glyph is in the box of the glyphs of its font (<c>head.xMin</c> to <c>head.yMax</c>, which Skia culls the
    /// text with), and within <see cref="GlyphInkReach"/> ems of its origin: the larger of the two is used, so that an instance
    /// of a variable font, whose outlines vary beyond the box of the default instance, is covered too. The glyphs a font draws
    /// with its own colors or with bitmaps can draw beyond their outlines: their runs are not culled.
    /// </remarks>
    private static bool TryGetInkBounds(DrawGlyphsItem draw, out PhysicalRect bounds, out double reach)
    {
        bounds = default;
        reach = 0;
        var run = draw.Run;
        var font = run.Font;
        var count = Math.Min(run.Glyphs.Length, run.Positions.Length);
        if (count == 0 || !(font.Size > 0) || font.Size > PathConversions.MaxCoordinate || (uint)font.FaceIndex >= (uint)font.File.Faces.Count)
            return false;

        var face = font.File.Faces[font.FaceIndex].Face;
        if (face.HasColorGlyphs || face.HasBitmapGlyphs || face.Outlines == FontOutlineKind.None || face.UnitsPerEm <= 0)
            return false;

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        foreach (var position in run.Positions.AsSpan(0, count))
        {
            minX = Math.Min(minX, position.X);
            minY = Math.Min(minY, position.Y);
            maxX = Math.Max(maxX, position.X);
            maxY = Math.Max(maxY, position.Y);
        }

        bounds = new PhysicalRect(minX, minY, maxX - minX, maxY - minY);

        // The outline, thickened by a synthetic bold (a stroke with miter joins limited to 2) or by the stroke (whose pen a synthetic
        // bold widens), then slanted by a synthetic oblique and scaled along the line
        var fontBox = Math.Max(Math.Max(Math.Abs(face.XMin), Math.Abs(face.XMax)), Math.Max(Math.Abs(face.YMin), Math.Abs(face.YMax)));
        var ink = Math.Max(GlyphInkReach, (double)fontBox / face.UnitsPerEm) * font.Size;
        var boldWidth = font.SyntheticBold ? font.Size * GetBoldRatio(font.Size) : 0;
        if (draw.Paint.Style == PaintStyle.Stroke)
        {
            ink += (Math.Abs(draw.Paint.Stroke?.Width ?? 1) + boldWidth) * Math.Max(draw.Paint.Stroke?.MiterLimit ?? 4, 2);
        }
        else
        {
            ink += 2 * boldWidth;
        }

        var shear = font.SyntheticObliqueAngle == 0 || !double.IsFinite(font.SyntheticObliqueAngle) ? 0 : Math.Min(Math.Abs(Math.Tan(font.SyntheticObliqueAngle * Math.PI / 180)), 16);
        var scaleX = double.IsFinite(run.ScaleX) && run.ScaleX > 0 ? run.ScaleX : 1;
        reach = (ink * (1 + shear) * Math.Max(scaleX, 1)) + GetBlurReach(draw.Paint);
        return true;
    }

    /// <summary>
    /// Whether a rectangle of the items, spread by a distance in the coordinates of the items, is outside of the bitmap: its box
    /// on the bitmap, spread by the longest distance the transform can map that distance to and by <see cref="CullingMargin"/>,
    /// does not intersect the bitmap. A coordinate that is not a finite number is never outside.
    /// </summary>
    private bool IsOutsideOfBitmap(PhysicalRect rect, double reach)
    {
        var m = _matrix;
        var (left, right) = (rect.X, rect.X + rect.Width);
        var (top, bottom) = (rect.Y, rect.Y + rect.Height);

        // The box of the transformed rectangle: each coordinate is a sum of terms that are each the smallest (or the largest) at a corner
        var minX = Math.Min(m.A * left, m.A * right) + Math.Min(m.C * top, m.C * bottom) + m.E;
        var maxX = Math.Max(m.A * left, m.A * right) + Math.Max(m.C * top, m.C * bottom) + m.E;
        var minY = Math.Min(m.B * left, m.B * right) + Math.Min(m.D * top, m.D * bottom) + m.F;
        var maxY = Math.Max(m.B * left, m.B * right) + Math.Max(m.D * top, m.D * bottom) + m.F;

        var margin = GetBitmapMargin(reach);
        return maxX + margin < 0 || maxY + margin < 0 || minX - margin > _cullingWidth || minY - margin > _cullingHeight;
    }

    /// <summary>Whether a point of the items, spread by a margin in pixels of the bitmap, is outside of the bitmap. A coordinate that is not a finite number is never outside.</summary>
    private bool IsOutsideOfBitmap(PhysicalOffset point, double margin)
    {
        var x = (_matrix.A * point.X) + (_matrix.C * point.Y) + _matrix.E;
        var y = (_matrix.B * point.X) + (_matrix.D * point.Y) + _matrix.F;
        return x + margin < 0 || y + margin < 0 || x - margin > _cullingWidth || y - margin > _cullingHeight;
    }

    /// <summary>Returns the longest distance on the bitmap that the transform can map a distance to, with <see cref="CullingMargin"/>.</summary>
    private double GetBitmapMargin(double reach)
    {
        // The Frobenius norm of the linear part bounds the length of a transformed vector of length 1
        var m = _matrix;
        return (reach * Math.Sqrt((m.A * m.A) + (m.B * m.B) + (m.C * m.C) + (m.D * m.D))) + CullingMargin;
    }

    /// <summary>Draws the items of a layer, culled unless the filters of the layer can move the pixels outside of the bitmap into it.</summary>
    private void DrawLayerCulled(D.DrawingCanvas canvas, SaveLayerItem layer)
    {
        var culls = _culls;
        _culls = culls && CanCullIn(layer);
        try
        {
            DrawLayer(canvas, layer);
        }
        finally
        {
            _culls = culls;
        }
    }
}
