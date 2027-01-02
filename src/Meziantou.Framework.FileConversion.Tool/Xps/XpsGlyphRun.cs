using System.Runtime.InteropServices;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>The glyphs of a <c>Glyphs</c> element, drawn from its origin, on one line.</summary>
internal sealed class XpsGlyphRun(XpsFont font, List<XpsGlyph> glyphs, string text, double size)
{
    // The glyphs of a simulated bold font are 2% of an em larger
    private const double BoldWidth = 0.02;

    // The slope of a simulated italic font: 20 degrees
    private static readonly double ItalicSlope = Math.Tan(20 * Math.PI / 180);

    private readonly double _scale = size / font.Face.UnitsPerEm;
    private (PdfGlyph Glyph, double Advance)[]? _positions;

    public double OriginX { get; init; }

    public double OriginY { get; init; }

    public bool IsBold { get; init; }

    public bool IsItalic { get; init; }

    /// <summary>Gets a value indicating whether each glyph is turned a quarter turn counterclockwise, for a vertical text drawn on a turned page.</summary>
    public bool IsSideways { get; init; }

    public bool IsRightToLeft { get; init; }

    /// <summary>Gets the positions of the glyphs from the origin, with the y axis upward, and the distances to the next glyphs.</summary>
    private (PdfGlyph Glyph, double Advance)[] GetPositions()
    {
        if (_positions is not null)
            return _positions;

        var result = new (PdfGlyph Glyph, double Advance)[glyphs.Count];
        var pen = 0d;
        for (var i = 0; i < result.Length; i++)
        {
            var glyph = glyphs[i];
            var glyphId = glyph.GlyphId < font.Face.GlyphCount ? glyph.GlyphId : 0;
            var width = (IsSideways ? font.Face.GetAdvanceHeight(glyphId) : font.Face.GetAdvanceWidth(glyphId)) * _scale;
            if (IsBold)
            {
                width += BoldWidth * size;
            }

            var advance = glyph.Advance * size ?? width;

            // The origin of a right-to-left text is its right end, and each glyph is at the left of the pen
            var x = pen + (glyph.OffsetX * size);
            result[i] = (new PdfGlyph(glyphId, IsRightToLeft ? -x - width : x, glyph.OffsetY * size), advance);
            pen += advance;
        }

        return _positions = result;
    }

    /// <summary>Gets a rectangle that contains the glyphs.</summary>
    public XpsRect GetBounds()
    {
        var (left, right) = (0d, 0d);
        var (bottom, top) = (0d, 0d);
        foreach (var (glyph, advance) in GetPositions())
        {
            left = Math.Min(left, glyph.X);
            right = Math.Max(right, glyph.X + Math.Max(advance, 0));
            bottom = Math.Min(bottom, glyph.Y);
            top = Math.Max(top, glyph.Y);
        }

        // The box of the font contains its glyphs, but not every font declares a right one
        var ascent = Math.Clamp(font.Face.YMax * _scale, size, 3 * size);
        var descent = Math.Clamp(-font.Face.YMin * _scale, size / 2, 3 * size);
        return new XpsRect(OriginX + left - (size / 2), OriginY - top - ascent, OriginX + right + (size / 2), OriginY - bottom + descent);
    }

    /// <summary>Draws the glyphs with the current colors: as text, or as paths when the font cannot be embedded.</summary>
    public void Draw(PdfContentBuilder builder)
    {
        if (font.PdfFont is null)
        {
            DrawOutlines(builder);
            return;
        }

        builder.BeginText().SetFont(font.PdfFont, size);
        if (IsBold)
        {
            builder.SetTextRenderingMode(PdfTextRenderingMode.FillStroke);
            SetBoldStroke(builder);
        }

        var positions = GetPositions();
        foreach (var (glyph, _) in positions)
        {
            font.UsedGlyphs.Add(glyph.GlyphId);
        }

        if (IsSideways)
        {
            for (var i = 0; i < positions.Length; i++)
            {
                var glyph = positions[i].Glyph;
                builder.SetTextMatrix(GetGlyphMatrix(glyph)).ShowGlyphs([glyph with { X = 0, Y = 0 }], glyphs[i].Text is { Length: > 0 } glyphText ? glyphText : null);
            }
        }
        else
        {
            // The glyphs of a line are in the order of their positions: the readers expect it
            var line = Array.ConvertAll(positions, position => position.Glyph);
            if (IsRightToLeft)
            {
                Array.Reverse(line);
            }

            builder.SetTextMatrix(GetGlyphMatrix(default)).ShowGlyphs(line, text.Length is 0 ? null : text);
        }

        builder.EndText();
    }

    private void DrawOutlines(PdfContentBuilder builder)
    {
        if (IsBold)
        {
            SetBoldStroke(builder);
        }

        var positions = GetPositions();
        using var scratch = font.CreateScratch();
        foreach (var (glyph, _) in positions)
        {
            var sink = new PathSink(builder, new PdfMatrix(_scale, 0, 0, _scale, 0, 0) * GetGlyphMatrix(glyph));
            var budget = new GlyphBudget(FontResourceLimits.Default);
            try
            {
                font.Face.DecodeOutline(glyph.GlyphId, sink, scratch, ref budget);
            }
            catch (FontException)
            {
                // The part of the glyph before the error is drawn
            }

            if (!sink.HasPath)
                continue;

            if (IsBold)
            {
                builder.FillAndStroke();
            }
            else
            {
                builder.Fill();
            }
        }

        // The text can still be selected and searched
        var clusters = new List<PdfTextCluster>();
        for (var i = 0; i < positions.Length; i++)
        {
            if (glyphs[i].Text.Length > 0)
            {
                clusters.Add(new PdfTextCluster(glyphs[i].Text, positions[i].Glyph.X, 0, Math.Max(0, positions[i].Advance)));
            }
        }

        builder.DrawInvisibleText(CollectionsMarshal.AsSpan(clusters), size, new PdfMatrix(1, 0, 0, -1, OriginX, OriginY));
    }

    private void SetBoldStroke(PdfContentBuilder builder) => builder.SetLineWidth(BoldWidth * size).SetLineJoin(PdfLineJoin.Miter).SetMiterLimit(4).SetDashPattern([]);

    /// <summary>Gets the matrix from the space of a glyph, with its y axis upward, to the one of the element.</summary>
    private PdfMatrix GetGlyphMatrix(PdfGlyph glyph)
    {
        if (IsSideways)
        {
            // The top center of the glyph is at the origin
            font.Face.GetVerticalOrigin(glyph.GlyphId, scratch: null, out var x, out var y);
            return new PdfMatrix(0, -1, -1, 0, OriginX + glyph.X + (y * _scale), OriginY - glyph.Y + (x * _scale));
        }

        return new PdfMatrix(1, 0, IsItalic ? ItalicSlope : 0, -1, OriginX + glyph.X, OriginY - glyph.Y);
    }

    /// <summary>Adds the outline of a glyph to the current path.</summary>
    private sealed class PathSink(PdfContentBuilder builder, PdfMatrix matrix) : OutlineSink
    {
        private double _x;
        private double _y;

        public bool HasPath { get; private set; }

        public override void MoveTo(double x, double y)
        {
            HasPath = true;
            (_x, _y) = (x, y);
            var point = matrix.Transform(x, y);
            builder.MoveTo(point.X, point.Y);
        }

        public override void LineTo(double x, double y)
        {
            (_x, _y) = (x, y);
            var point = matrix.Transform(x, y);
            builder.LineTo(point.X, point.Y);
        }

        public override void QuadraticTo(double controlX, double controlY, double x, double y)
            => CubicTo(_x + (2 * (controlX - _x) / 3), _y + (2 * (controlY - _y) / 3), x + (2 * (controlX - x) / 3), y + (2 * (controlY - y) / 3), x, y);

        public override void CubicTo(double control1X, double control1Y, double control2X, double control2Y, double x, double y)
        {
            (_x, _y) = (x, y);
            var (x1, y1) = matrix.Transform(control1X, control1Y);
            var (x2, y2) = matrix.Transform(control2X, control2Y);
            var point = matrix.Transform(x, y);
            builder.CurveTo(x1, y1, x2, y2, point.X, point.Y);
        }

        public override void Close() => builder.ClosePath();
    }
}
