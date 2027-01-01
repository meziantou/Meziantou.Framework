using System.Globalization;
using System.Text;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

internal sealed partial class DisplayListPdfWriter
{
    // The glyphs of the run that is being written: the buffer is used again for the next run
    private PdfGlyph[] _glyphs = [];

    /// <summary>
    /// Draws a glyph run: the glyphs of the font file of the layout, embedded as a subset, at the positions the layout
    /// computed, with the text of the run so that it can be extracted. The glyphs of a font that cannot be embedded (a
    /// license that forbids it), the layers of the color glyphs and the glyphs of the runs with a character the font does
    /// not have are filled as paths, and the color glyphs that a font of PDF does not show with their colors
    /// (<see cref="GetColorFont"/>) are rasterized; the text of the run is then an invisible text at the same place.
    /// </summary>
    private void DrawGlyphs(DrawGlyphsItem draw)
    {
        var run = draw.Run;
        var paint = draw.Paint;
        var count = Math.Min(run.Glyphs.Length, run.Positions.Length);

        if (count == 0)
            return;

        // The glyphs of a transparent text draw nothing, but it is a text of the document (the background is often clipped to it)
        if (paint is { Shader: null, BlendMode: BlendMode.Normal } && paint.Color.IsTransparent)
        {
            DrawInvisibleTexts([(draw, DisplayMatrix.Identity, null, _state.ImageSource)]);
            return;
        }

        var font = run.Font;
        if (GetFace(font) is not { } face)
            return;

        var glyphCount = face.GlyphCount;
        Mark(draw);
        var hasColorGlyph = HasColorGlyph(face, run, count, font.Size);
        var colorFont = hasColorGlyph ? GetColorFont(face, draw, count) : null;
        if (hasColorGlyph && colorFont is null)
        {
            if (_originY != 0)
            {
                DrawGlyphsOutOfRow(draw);
                return;
            }

            // The bounds are estimated from the metrics of the font, but the artwork of a color glyph (an SVG document, an
            // image, a COLR glyph) can extend beyond them: the area rasterized has a margin of one em
            var bounds = PdfGeometry.GetBounds(draw) is { } estimate ? PdfGeometry.Inflate(estimate, font.Size) : (PhysicalRect?)null;
            Rasterize([draw], bounds);
            DrawInvisibleText(face, draw);
            return;
        }

        // The glyphs of the layers of a color glyph are those of no character: embedded, they would have no text. The
        // documents that conform to PDF/A or PDF/UA cannot show the glyph of the characters the font does not have (.notdef).
        // Neither would the parts of a symbol drawn by several glyphs (a tall bracket).
        var isAssembly = draw.AlternateText is { } alternateText && alternateText.EnumerateRunes().Count() < count;
        var isText = run.Source is null && !isAssembly && !run.Glyphs.AsSpan(0, count).Contains((ushort)0);
        var pdfFont = colorFont ?? (isText ? _owner.GetFont(font.File, font.FaceIndex, face) : null);
        if (pdfFont is null && _originY != 0)
        {
            DrawGlyphsOutOfRow(draw);
            return;
        }

        var scaleX = double.IsFinite(run.ScaleX) && run.ScaleX > 0 ? run.ScaleX : 1;

        // https://drafts.csswg.org/css-fonts-4/#font-synthesis-weight: the outline is thickened by a stroke;
        // https://drafts.csswg.org/css-fonts-4/#font-synthesis-style: the glyphs are slanted
        var boldWidth = font.SyntheticBold ? font.Size * GetBoldRatio(font.Size) : 0;
        var shear = font.SyntheticObliqueAngle == 0 || !double.IsFinite(font.SyntheticObliqueAngle) ? 0 : Math.Clamp(Math.Tan(font.SyntheticObliqueAngle * Math.PI / 180), -16, 16);
        var stroke = paint.Style == PaintStyle.Stroke ? paint.Stroke ?? new StrokeStyle(1) : null;
        var fills = stroke is null;
        var strokes = stroke is not null || boldWidth > 0;
        if (!BeginPaint(paint, fills, strokes, PdfGeometry.GetBounds(draw), out var restore))
            return;

        // The line style and the text rendering mode of a stroke are not those of the next drawings
        if (strokes)
        {
            if (!restore)
            {
                SaveState();
                restore = true;
            }

            SetStroke(stroke is null ? new StrokeStyle(boldWidth, Join: LineJoin.Round) : stroke with { Width = stroke.Width + boldWidth });
        }

        if (pdfFont is null)
        {
            FillOutlines(face, draw, count, scaleX, shear, fills, strokes);
            DrawInvisibleText(face, draw);
            if (isAssembly)
            {
                // Some readers (Poppler) lose the rest of a content after the replacement text of a bracket
                if (restore)
                {
                    RestoreState();
                }

                CloseMarkedContent();
                return;
            }
        }
        else
        {
            ShowGlyphs(pdfFont, run, draw.AlternateText ?? run.Text, count, glyphCount, scaleX, shear, fills, strokes);
        }

        if (restore)
        {
            RestoreState();
        }
    }

    /// <summary>Draws a glyph run of a row that is not shown with a font (<see cref="BeginRow"/>): its outlines, its image and its invisible text are written in the coordinates of the items.</summary>
    private void DrawGlyphsOutOfRow(DrawGlyphsItem draw)
    {
        var originY = _originY;
        MoveOrigin(0);
        DrawGlyphs(draw);
        MoveOrigin(originY);
    }

    /// <summary>Returns the face of a font, or null when it cannot be drawn.</summary>
    private static FontFace? GetFace(DisplayFont font)
    {
        if (!(font.Size > 0) || !double.IsFinite(font.Size) || font.File.Faces is not { } faces || (uint)font.FaceIndex >= (uint)faces.Count)
            return null;

        var openTypeFont = faces[font.FaceIndex];
        if (font.Variations.Length == 0 || !openTypeFont.Variations.IsVariable)
            return openTypeFont.Face;

        try
        {
            return openTypeFont.Variations.CreateInstance(font.Variations).Face;
        }
        catch (FontException)
        {
            return null;
        }
    }

    /// <summary>Returns whether a glyph of a run is drawn with the colors of the font: a COLR glyph, an SVG document or an image.</summary>
    private static bool HasColorGlyph(FontFace face, GlyphRun run, int count, double size)
    {
        if (!face.HasColorGlyphs && !face.HasBitmapGlyphs)
            return false;

        var glyphCount = face.GlyphCount;
        for (var i = 0; i < count; i++)
        {
            var glyph = run.Glyphs[i];
            if (glyph >= glyphCount)
                continue;

            if (face.IsColorGlyph(glyph) || face.TryGetSvgGlyph(glyph, out _))
                return true;

            if (face.HasBitmapGlyphs)
            {
                try
                {
                    if (face.TryGetBitmapGlyph(glyph, size, out _))
                        return true;
                }
                catch (FontException)
                {
                    // The image of the glyph is malformed: the glyph is drawn as its outline
                }
            }
        }

        return false;
    }

    private void ShowGlyphs(PdfFont pdfFont, GlyphRun run, string text, int count, int glyphCount, double scaleX, double shear, bool fills, bool strokes)
    {
        // The text space has its y axis up: the text matrix flips the coordinates of the items, from the origin of the first glyph
        var origin = run.Positions[0];
        if (_glyphs.Length < count)
        {
            _glyphs = new PdfGlyph[Math.Max(count, 64)];
        }

        var length = 0;
        for (var i = 0; i < count; i++)
        {
            var glyph = run.Glyphs[i];
            var position = run.Positions[i];
            if (glyph >= glyphCount || !double.IsFinite(position.X) || !double.IsFinite(position.Y))
                continue;

            var y = origin.Y - position.Y;
            _glyphs[length] = new PdfGlyph(glyph, (position.X - origin.X - (shear * y)) / scaleX, y);
            length++;
        }

        if (length == 0)
            return;

        _builder.BeginText();
        var paintState = _state.Paint;
        if (paintState.Font != pdfFont || paintState.FontSize != run.Font.Size)
        {
            _builder.SetFont(pdfFont, run.Font.Size);
            _state = _state with { Paint = paintState with { Font = pdfFont, FontSize = run.Font.Size } };
        }

        if (strokes)
        {
            _builder.SetTextRenderingMode(fills ? PdfTextRenderingMode.FillStroke : PdfTextRenderingMode.Stroke);
        }

        _builder.SetTextMatrix(new PdfMatrix(scaleX, 0, shear, -1, origin.X, origin.Y - _originY))
            .ShowGlyphs(_glyphs.AsSpan(0, length), text.Length > 0 ? text : null)
            .EndText();
    }

    /// <summary>Fills (or strokes) the outlines of the glyphs of a run as paths.</summary>
    private void FillOutlines(FontFace face, DrawGlyphsItem draw, int count, double scaleX, double shear, bool fills, bool strokes)
    {
        var run = draw.Run;
        var sink = new PathSink(_builder);
        using var scratch = new GlyphScratch(face.Data.Environment.CreateAllocator("PdfRendering"));

        // The outlines are in font units, y up: they are scaled to the size of the font
        var scale = run.Font.Size / face.UnitsPerEm;
        for (var i = 0; i < count; i++)
        {
            var glyph = run.Glyphs[i];
            var position = run.Positions[i];
            if (glyph >= face.GlyphCount || !double.IsFinite(position.X) || !double.IsFinite(position.Y))
                continue;

            sink.Transform = new DisplayMatrix(scaleX * scale, 0, shear * scale, -scale, position.X, position.Y);
            try
            {
                var budget = new GlyphBudget(face.Data.Limits);
                face.DecodeOutline(glyph, run.Font.Size, sink, scratch, ref budget);
            }
            catch (FontException)
            {
                // A malformed glyph is not drawn
            }
        }

        if (!sink.HasPath)
            return;

        if (fills && strokes)
        {
            _builder.FillAndStroke();
        }
        else if (strokes)
        {
            _builder.Stroke();
        }
        else
        {
            _builder.Fill();
        }
    }

    /// <summary>Adds the texts of items that are drawn as an image, or that draw nothing, with their structure elements.</summary>
    private void DrawInvisibleTexts(IEnumerable<(DisplayItem Item, DisplayMatrix Matrix, PhysicalRect? Clip, Node? ImageSource)> items)
    {
        foreach (var (item, matrix, clip, imageSource) in items)
        {
            if (item is not DrawGlyphsItem { IsDecoration: false } draw || GetFace(draw.Run.Font) is not { } face || PdfGeometry.Flatten(matrix, PdfGeometry.GetBounds(item)) is not { } transform)
                continue;

            Mark(draw, imageSource);
            SaveState();
            if (clip is { } area)
            {
                _builder.Rectangle(area.X, area.Y, area.Width, area.Height).Clip().EndPath();
            }

            _builder.Transform(PdfGeometry.ToPdf(transform));
            DrawInvisibleText(face, draw);
            RestoreState();
            CloseMarkedContent();
        }
    }

    /// <summary>
    /// Adds the text of a run whose glyphs are drawn without a font, invisible, so that it can be selected, searched and
    /// extracted: each grapheme at its glyph when there are as many graphemes as glyphs, or spread over the run.
    /// </summary>
    private void DrawInvisibleText(FontFace face, DrawGlyphsItem draw)
    {
        var run = draw.Run;
        var text = draw.AlternateText ?? run.Text;
        if (text.Length == 0 || draw.IsDecoration)
            return;

        // The layers of color glyphs are drawn by several runs: the first one has the text of the run that was split
        var source = run.Source ?? run;
        var scaleX = double.IsFinite(run.ScaleX) && run.ScaleX > 0 ? run.ScaleX : 1;
        var scale = run.Font.Size / face.UnitsPerEm * scaleX;
        var glyphs = new List<(double X, double Y, double Width)>();
        for (var i = 0; i < Math.Min(source.Glyphs.Length, source.Positions.Length); i++)
        {
            var position = source.Positions[i];
            if (double.IsFinite(position.X) && double.IsFinite(position.Y))
            {
                glyphs.Add((position.X, position.Y, GetAdvance(face, source.Glyphs[i]) * scale));
            }
        }

        if (glyphs.Count == 0)
            return;

        var graphemes = GetGraphemes(text);
        var isRightToLeft = IsRightToLeft(text);
        var clusters = new PdfTextCluster[graphemes.Count];
        var origin = glyphs[0];
        if (graphemes.Count == glyphs.Count)
        {
            // The glyphs of a right-to-left run are in visual order
            for (var i = 0; i < clusters.Length; i++)
            {
                var (x, y, width) = glyphs[isRightToLeft ? glyphs.Count - 1 - i : i];
                clusters[i] = new PdfTextCluster(graphemes[i], x - origin.X, origin.Y - y, width);
            }
        }
        else
        {
            var start = glyphs.Min(glyph => glyph.X);
            var width = Math.Max(0, glyphs.Max(glyph => glyph.X + glyph.Width) - start) / graphemes.Count;
            for (var i = 0; i < clusters.Length; i++)
            {
                var index = isRightToLeft ? graphemes.Count - 1 - i : i;
                clusters[i] = new PdfTextCluster(graphemes[i], start + (index * width) - origin.X, 0, width);
            }
        }

        _builder.DrawInvisibleText(clusters, run.Font.Size, new PdfMatrix(1, 0, 0, -1, origin.X, origin.Y));
    }

    private static double GetAdvance(FontFace face, int glyph)
    {
        try
        {
            return Math.Max(0, face.GetAdvanceWidth(glyph));
        }
        catch (FontException)
        {
            return 0;
        }
    }

    /// <summary>Returns whether the first character of a run that has a direction is in a right-to-left script (the characters of a run have one direction).</summary>
    private static bool IsRightToLeft(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsLetter(rune))
                return rune.Value is (>= 0x0590 and <= 0x08FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF) or (>= 0x10800 and <= 0x10FFF) or (>= 0x1E800 and <= 0x1EFFF);
        }

        return false;
    }

    /// <summary>The width of the stroke of the synthesized bold, as a fraction of the font size: 1/24 up to 9px, 1/32 from 36px.</summary>
    private static double GetBoldRatio(double size)
    {
        const double SmallSize = 9;
        const double LargeSize = 36;
        const double SmallRatio = 1d / 24;
        const double LargeRatio = 1d / 32;
        if (size <= SmallSize)
            return SmallRatio;

        if (size >= LargeSize)
            return LargeRatio;

        return SmallRatio + ((LargeRatio - SmallRatio) * (size - SmallSize) / (LargeSize - SmallSize));
    }

    /// <summary>Writes the outlines of glyphs (y up, from their origin) as the subpaths of a path, transformed to the coordinates of the items.</summary>
    private sealed class PathSink(PdfContentBuilder builder) : OutlineSink
    {
        private (double X, double Y) _current;

        public DisplayMatrix Transform { get; set; } = DisplayMatrix.Identity;

        public bool HasPath { get; private set; }

        public override void MoveTo(double x, double y)
        {
            var point = Map(x, y);
            builder.MoveTo(point.X, point.Y);
            _current = (x, y);
            HasPath = true;
        }

        public override void LineTo(double x, double y)
        {
            var point = Map(x, y);
            builder.LineTo(point.X, point.Y);
            _current = (x, y);
        }

        public override void QuadraticTo(double controlX, double controlY, double x, double y)
        {
            var (x0, y0) = _current;
            CubicTo(x0 + (2d / 3 * (controlX - x0)), y0 + (2d / 3 * (controlY - y0)), x + (2d / 3 * (controlX - x)), y + (2d / 3 * (controlY - y)), x, y);
        }

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y)
        {
            var p1 = Map(control1X, control1Y);
            var p2 = Map(control2X, control2Y);
            var p3 = Map(x, y);
            builder.CurveTo(p1.X, p1.Y, p2.X, p2.Y, p3.X, p3.Y);
            _current = (x, y);
        }

        public override void Close() => builder.ClosePath();

        private PhysicalOffset Map(double x, double y) => Transform.Apply(new PhysicalOffset(x, y));
    }
}
