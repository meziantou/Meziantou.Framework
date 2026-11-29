using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>
/// The outlines of <see cref="DrawingCanvas.FillGlyphOutline"/>: filled from a coverage mask computed once for each
/// outline, linear part of the transformation and position of the origin in a pixel, and kept in a cache.
/// </content>
internal sealed partial class DrawingSession
{
    /// <summary>The positions of the origin of an outline in a pixel, along each axis, with antialiasing.</summary>
    private const int OutlinePositionsPerPixel = 4;

    public void FillGlyphOutline(Brush brush, VectorPath outline, AffineTransform transform, GlyphCache cache)
    {
        ArgumentNullException.ThrowIfNull(brush);
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(cache);
        _cancellationToken.ThrowIfCancellationRequested();

        // An outline with an ellipse or an arc, and a projective transformation of the canvas, keep the fill of the shape
        if (_isProjective || !outline.TryValidateTransform(transform))
        {
            Fill(brush, outline.Transform(transform), FillRule.NonZero);
            return;
        }

        if (outline.IsEmpty)
            return;

        // The origin on the canvas: the nearest quarter of a pixel along each axis, the nearest pixel without antialiasing
        var placement = ToCanvas(new Affine2D(transform.M11, transform.M12, transform.M21, transform.M22, transform.OffsetX, transform.OffsetY));
        var positions = _isAliased ? 1 : OutlinePositionsPerPixel;
        var x = Math.Floor((placement.Tx * positions) + 0.5) / positions;
        var y = Math.Floor((placement.Ty * positions) + 0.5) / positions;
        const double Limit = 1 << 28;
        if (!(Math.Abs(x) < Limit && Math.Abs(y) < Limit))
        {
            Fill(brush, outline.Transform(transform), FillRule.NonZero);
            return;
        }

        var left = Math.Floor(x);
        var top = Math.Floor(y);
        var fractionX = (int)((x - left) * positions);
        var fractionY = (int)((y - top) * positions);
        // The tolerance of the curves changes the coverage: it takes the place of the size of a glyph of a font
        var key = new GlyphCacheKey(Face: null, Glyph: 0, IsColor: false, Size: _curveTolerance, Palette: 0, placement.A, placement.B, placement.C, placement.D, fractionX, fractionY, _isAliased, BoldWidth: 0, Outline: outline);

        // Every rental happens before the first pixel is written: the mask, then the paint
        if (!cache.TryGet(key, out var value))
        {
            var renderer = _glyphMasks ??= new GlyphMaskRenderer(_image.Owner.Scope);
            var linear = new Affine2D(placement.A, placement.B, placement.C, placement.D, 0, 0);
            value = renderer.Render(outline, linear, (double)fractionX / positions, (double)fractionY / positions, _curveTolerance, _isAliased, _cancellationToken)
                ? new GlyphMask(renderer.Left, renderer.Top, renderer.Width, renderer.Height, renderer.Coverage.ToArray())
                : GlyphMask.TooLarge;

            // The entry holds the outline: its bytes are counted, once for each entry that holds it
            var mask = (GlyphMask)value;
            cache.Add(key, mask, mask.Bytes + outline.EstimatedBytes);
        }

        var glyphMask = (GlyphMask)value!;
        if (ReferenceEquals(glyphMask, GlyphMask.TooLarge))
        {
            // Too large for a mask: filled as a shape, where it is
            Fill(brush, outline.Transform(transform), FillRule.NonZero);
            return;
        }

        if (_isPreparing || glyphMask.Width == 0 || !PrepareBrush(brush, out var color, out var evaluator))
            return;

        PaintMask(color, evaluator, brush, (int)left + glyphMask.Left, (int)top + glyphMask.Top, glyphMask.Width, glyphMask.Height, glyphMask.Coverage, correction: null);
    }
}
