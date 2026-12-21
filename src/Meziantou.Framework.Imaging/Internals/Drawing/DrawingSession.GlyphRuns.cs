using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>Runs of glyphs placed by the caller: the glyphs of a font at positions a text shaper gives.</content>
/// <remarks>
/// <para>
/// <b>Contract.</b> Each glyph is drawn on its own, over the ones before it: the glyphs of a translucent text that overlap
/// are composited one over the other, as browsers draw them. Under a transformation that keeps the axes (or swaps them),
/// the origin of a glyph on the canvas is moved to the nearest quarter of a pixel along the line and to the nearest pixel
/// across it (to the nearest pixel without antialiasing), as the glyph caches of browsers do, and the glyph is drawn
/// from its coverage in the pixels around the pixel of its origin (<see cref="GlyphMaskRenderer"/>), kept in a
/// <see cref="GlyphCache"/> when one is given: the pixels are the same with or without the cache. A glyph too large for a
/// mask, and every glyph under a transformation that turns, skews or is projective, is filled as a shape where it is.
/// </para>
/// <para>
/// A glyph the font draws with its own colors (<c>COLR</c>, <c>SVG </c>, <c>sbix</c>, <c>CBDT</c>) is drawn as a text draws it, from
/// its display list, kept in the cache too. A synthetic bold fills the glyphs with the stroke of their outline; a
/// synthetic oblique shears them.
/// </para>
/// </remarks>
internal sealed partial class DrawingSession
{
    private GlyphMaskRenderer? _glyphMasks;

    /// <summary>The corrected coverages of a row of a glyph mask (see <see cref="PaintMask"/>).</summary>
    private uint[]? _correctedCoverage;

    public void FillGlyphs(Brush brush, Font font, double size, ReadOnlySpan<PositionedGlyph> glyphs, GlyphRunOptions? options)
    {
        ArgumentNullException.ThrowIfNull(brush);
        ArgumentNullException.ThrowIfNull(font);
        ValidateGlyphs(font, size, glyphs);
        _cancellationToken.ThrowIfCancellationRequested();
        options ??= GlyphRunOptions.Default;

        // Every rental happens before the first pixel is written: the run is drawn a first time without being painted
        _isPreparing = true;
        try
        {
            FillGlyphsCore(brush, font.Face, size, glyphs, options);
        }
        finally
        {
            _isPreparing = false;
        }

        FillGlyphsCore(brush, font.Face, size, glyphs, options);
    }

    public void StrokeGlyphs(Pen pen, Font font, double size, ReadOnlySpan<PositionedGlyph> glyphs, GlyphRunOptions? options)
    {
        ArgumentNullException.ThrowIfNull(pen);
        ArgumentNullException.ThrowIfNull(font);
        ValidateGlyphs(font, size, glyphs);
        options ??= GlyphRunOptions.Default;
        var face = font.Face;
        var scale = size / face.UnitsPerEm;
        var shear = options.GetShear();
        var glyphSink = _glyphSink ??= new GlyphPathSink();
        var scratch = _glyphScratch ??= new GlyphScratch(_image.Owner.Scope);
        var sink = BeginStroke(pen);
        foreach (ref readonly var positioned in glyphs)
        {
            glyphSink.Begin(sink, Affine2D.ForGlyph(scale, positioned.Origin.X, positioned.Origin.Y, shear));
            var budget = new GlyphBudget(face.Data.Limits);
            face.DecodeOutline(positioned.Glyph, size, glyphSink, scratch, ref budget);
        }

        sink.End();
        RenderStroke(pen);
    }

    private static void ValidateGlyphs(Font font, double size, ReadOnlySpan<PositionedGlyph> glyphs)
    {
        DrawingGuard.Length(size, nameof(size));
        foreach (ref readonly var glyph in glyphs)
        {
            if ((uint)glyph.Glyph >= (uint)font.GlyphCount)
                throw new ArgumentOutOfRangeException(nameof(glyphs), glyph.Glyph, "A glyph is not a glyph of the font.");

            DrawingGuard.Point(glyph.Origin, nameof(glyphs));
        }
    }

    private void FillGlyphsCore(Brush brush, FontFace face, double size, ReadOnlySpan<PositionedGlyph> glyphs, GlyphRunOptions options)
    {
        var scale = size / face.UnitsPerEm;
        var shear = options.GetShear();
        var boldWidth = options.GetBoldWidth(size);
        var scratch = _glyphScratch ??= new GlyphScratch(_image.Owner.Scope);

        // On the pixels: under a transformation that keeps the axes or swaps them, the glyphs are masks
        var swapsAxes = _hasTransform && _transform.M11 == 0 && _transform.M22 == 0;
        var isMasked = !_isProjective && (!_hasTransform || (_transform.M12 == 0 && _transform.M21 == 0) || swapsAxes);
        var isForegroundSet = false;
        var isBrushPrepared = false;
        DrawingColor color = default;
        PaintEvaluator? evaluator = null;
        var isPaintable = false;
        uint[]? correction = null;
        foreach (ref readonly var positioned in glyphs)
        {
            var glyph = positioned.Glyph;
            var placement = Affine2D.ForGlyph(scale, positioned.Origin.X, positioned.Origin.Y, shear);
            if ((face.HasColorGlyphs || face.HasBitmapGlyphs) && GetColorGlyph(face, glyph, options.Palette, size, options.Cache, scratch) is { } colorGlyph)
            {
                DrawRunColorGlyph(brush, colorGlyph, face, placement, ref isForegroundSet);
                continue;
            }

            var source = GlyphOutlineSource.FromFont(face, glyph, size);
            if (isMasked && TryGetGlyphMask(source, placement, boldWidth, swapsAxes, options.Cache, scratch, out var mask, out var pixelX, out var pixelY))
            {
                if (!isBrushPrepared)
                {
                    isPaintable = PrepareBrush(brush, out color, out evaluator);
                    isBrushPrepared = true;
                    correction = options.CorrectsCoverage ? GlyphCoverageCorrection.GetTable(options.Contrast, options.Gamma) : null;
                }

                if (isPaintable && !_isPreparing)
                {
                    if (mask is null)
                    {
                        var renderer = _glyphMasks!;
                        PaintMask(color, evaluator, brush, pixelX + renderer.Left, pixelY + renderer.Top, renderer.Width, renderer.Height, renderer.Coverage, correction);
                    }
                    else
                    {
                        PaintMask(color, evaluator, brush, pixelX + mask.Left, pixelY + mask.Top, mask.Width, mask.Height, mask.Coverage, correction);
                    }
                }

                continue;
            }

            FillGlyphOutline(brush, source, placement, boldWidth, scratch);
            isBrushPrepared = false;
        }
    }

    /// <summary>
    /// Gets the coverage of a glyph from the cache, or computes it: in the renderer (<paramref name="mask"/> is then
    /// <see langword="null"/>), copied to the cache when there is one.
    /// </summary>
    /// <param name="source">The outline of the glyph.</param>
    /// <param name="placement">The transformation from the units of the glyph to the coordinates of the drawing.</param>
    /// <param name="boldWidth">The width of the stroke of a synthetic bold, in units of the drawing, or 0.</param>
    /// <param name="isLineVertical">Whether the line goes along the y axis of the canvas: the origin is then snapped to a quarter of a pixel along y.</param>
    /// <param name="cache">The cache, or <see langword="null"/>.</param>
    /// <param name="scratch">The scratch of the outlines.</param>
    /// <param name="mask">The mask from the cache, or <see langword="null"/> when it is in the renderer.</param>
    /// <param name="pixelX">The column of the pixel of the origin.</param>
    /// <param name="pixelY">The row of the pixel of the origin.</param>
    /// <returns><see langword="false"/> when the glyph is too large for a mask, or its origin is too far from the canvas.</returns>
    private bool TryGetGlyphMask(in GlyphOutlineSource source, in Affine2D placement, double boldWidth, bool isLineVertical, GlyphCache? cache, GlyphScratch scratch, out GlyphMask? mask, out int pixelX, out int pixelY)
    {
        mask = null;
        pixelX = 0;
        pixelY = 0;

        // The origin on the canvas: a quarter of a pixel along the line, a pixel across it; a pixel without antialiasing
        var canvas = ToCanvas(placement);
        var along = _isAliased ? 1 : 4;
        var x = Snap(canvas.Tx, isLineVertical ? 1 : along);
        var y = Snap(canvas.Ty, isLineVertical ? along : 1);
        const double Limit = 1 << 28;
        if (!(Math.Abs(x) < Limit && Math.Abs(y) < Limit))
            return false;

        var left = Math.Floor(x);
        var top = Math.Floor(y);
        pixelX = (int)left;
        pixelY = (int)top;
        var fractionX = x - left;
        var fractionY = y - top;
        var deviceBold = boldWidth * (_hasTransform ? _transformScale : 1);
        var key = new GlyphCacheKey(source.Face, source.Glyph, IsColor: false, source.Size, Palette: 0, canvas.A, canvas.B, canvas.C, canvas.D, (int)(fractionX * 4), (int)(fractionY * 4), _isAliased, deviceBold, source.Hinting);
        if (cache is not null && cache.TryGet(key, out var value))
        {
            mask = (GlyphMask)value!;
            return !ReferenceEquals(mask, GlyphMask.TooLarge);
        }

        // Without a cache, the pass that prepares the run only needs the rentals: the paint pass computes the mask again
        var renderer = _glyphMasks ??= new GlyphMaskRenderer(_image.Owner.Scope);
        if (!renderer.Render(source, canvas, fractionX, fractionY, deviceBold, _isAliased, scratch, _cancellationToken, prepareOnly: _isPreparing && cache is null))
        {
            cache?.Add(key, GlyphMask.TooLarge, GlyphMask.TooLarge.Bytes);
            return false;
        }

        if (cache is not null)
        {
            mask = new GlyphMask(renderer.Left, renderer.Top, renderer.Width, renderer.Height, renderer.Coverage.ToArray());
            cache.Add(key, mask, mask.Bytes);
        }

        return true;

        static double Snap(double value, int positions) => Math.Floor((value * positions) + 0.5) / positions;
    }

    /// <summary>
    /// Paints the coverages of a mask at a position of the canvas: row by row, corrected by the table of <paramref name="correction"/>
    /// when it is not null (see <see cref="GlyphCoverageCorrection"/>), through the clip and the opacity.
    /// </summary>
    private void PaintMask(DrawingColor color, PaintEvaluator? evaluator, Brush brush, int left, int top, int width, int height, ReadOnlySpan<uint> coverage, uint[]? correction)
    {
        evaluator?.Begin();
        try
        {
            RemoveStaleThumbnail();
            for (var row = 0; row < height; row++)
            {
                var y = top + row;
                if (y < 0 || y >= Height)
                    continue;

                // The covered pixels of the row on the canvas
                var start = Math.Max(0, -left);
                var end = Math.Min(width, Width - left);
                var values = coverage.Slice(row * width, width);
                while (start < end && values[start] == 0)
                {
                    start++;
                }

                while (end > start && values[end - 1] == 0)
                {
                    end--;
                }

                if (start < end)
                {
                    var span = values[start..end];
                    if (correction is not null)
                    {
                        if (_correctedCoverage is null || _correctedCoverage.Length < span.Length)
                        {
                            _correctedCoverage = new uint[Math.Max(span.Length, width)];
                        }

                        var corrected = _correctedCoverage.AsSpan(0, span.Length);
                        GlyphCoverageCorrection.Apply(correction, span, corrected);
                        span = corrected;
                    }

                    PaintSpan(color, evaluator, brush.CompositeMode, brush.BlendMode, CoverageRasterizer.FullCoverage, y, left + start, span, brush.Opacity);
                }
            }
        }
        finally
        {
            evaluator?.End();
        }
    }

    /// <summary>Fills a glyph as a shape where it is, thickened by a synthetic bold.</summary>
    private void FillGlyphOutline(Brush brush, in GlyphOutlineSource source, in Affine2D placement, double boldWidth, GlyphScratch scratch)
    {
        var glyphSink = _glyphSink ??= new GlyphPathSink();
        var sink = BeginFill();
        var edges = _edges!;
        glyphSink.Begin(sink, placement);
        source.Send(glyphSink, scratch);
        if (glyphSink.SignedArea < 0)
        {
            edges.NegateDirections(0);
        }

        var coversFrame = false;
        if (boldWidth > 0)
        {
            // The fill of the glyph is complete before the edges of its stroke follow it
            sink.End();
            var emboldener = _stroker ??= new Stroker(edges);
            if (UsesProjectiveGeometry)
            {
                emboldener.SetOutput(GeometryView.Inflate(0, DrawingGuard.MaxCoordinate));
            }
            else
            {
                emboldener.SetOutput(_hasTransform, _transformMatrix, _transformScale, _originX, _originY, IsRangeChecked);
                SetLargeCurves(emboldener, GeometryView.Inflate(0, boldWidth / 2, boldWidth * GlyphRun.BoldMiterLimit / 2).WithOutline(boldWidth / 2, along: 0), keepsLengths: false);
            }

            emboldener.Configure(boldWidth, LineJoin.Miter, GlyphRun.BoldMiterLimit);
            glyphSink.Begin(emboldener, placement);
            source.Send(glyphSink, scratch);
            emboldener.End();
            coversFrame = emboldener.CoversFrame;
        }

        sink.End();
        FillFrameWhenCovered(coversFrame);
        Render(brush, FillRule.NonZero);
    }

    /// <summary>Gets the display list of a glyph the font draws with its own colors, from the cache or built; <see langword="null"/> for a glyph that is an outline.</summary>
    private static ColorGlyph? GetColorGlyph(FontFace face, int glyph, int palette, double size, GlyphCache? cache, GlyphScratch scratch)
    {
        var isPainted = face.IsColorGlyph(glyph);
        var svg = default(SvgGlyph);
        var isSvg = !isPainted && face.TryGetSvgGlyph(glyph, out svg);
        var key = new GlyphCacheKey(face, glyph, IsColor: true, isPainted ? 0 : size, isPainted || isSvg ? palette : 0, 0, 0, 0, 0, 0, 0, IsAliased: false, 0);
        if (cache is not null && cache.TryGet(key, out var value))
            return (ColorGlyph?)value;

        ColorGlyph? colorGlyph = null;
        var budget = new GlyphBudget(face.Data.Limits);
        if (isPainted)
        {
            colorGlyph = face.BuildColorGlyph(glyph, palette, scratch, ref budget);
        }
        else
        {
            if (isSvg)
            {
                colorGlyph = SvgGlyphRenderer.CreateGlyph(face, svg, palette, size, ref budget);
            }

            if (colorGlyph is null && face.TryGetBitmapGlyph(glyph, size, out var bitmap))
            {
                colorGlyph = BitmapGlyphDecoder.CreateGlyph(face, bitmap, size, ref budget);
            }
        }

        cache?.Add(key, colorGlyph, GetBytes(colorGlyph));
        return colorGlyph;

        static long GetBytes(ColorGlyph? glyph) => glyph is null
            ? 64
            : 256 + (32L * glyph.Ops.Length) + (64L * glyph.Paints.Length) + (32L * glyph.Stops.Length) + (8L * glyph.Numbers.Length) + (glyph.Image?.Pixels.Length ?? 0);
    }

    /// <summary>Draws a color glyph of a run: in the pixels of the canvas, or on an image of the plane under a projective transformation.</summary>
    private void DrawRunColorGlyph(Brush brush, ColorGlyph glyph, FontFace face, in Affine2D placement, ref bool isForegroundSet)
    {
        if (_isProjective)
        {
            if (!_isPreparing && !glyph.IsEmpty)
            {
                DrawProjectedColorGlyph(brush, glyph, face, placement, brush.CompositeMode, brush.BlendMode);
            }

            return;
        }

        var canvas = ToCanvas(placement);
        if (glyph.IsMask)
        {
            DrawMaskGlyph(brush, glyph, canvas, brush.CompositeMode, brush.BlendMode, paint: !_isPreparing);
            return;
        }

        var surface = _colorSurface ??= new ColorSurface(_image.Owner.Scope);
        if (!surface.Reserve(glyph, canvas, Width, Height))
            return;

        if (!isForegroundSet)
        {
            SetForeground(surface, brush);
            isForegroundSet = true;
        }

        DrawColorGlyph(surface, glyph, face, canvas, brush.CompositeMode, brush.BlendMode, paint: !_isPreparing);
    }
}
