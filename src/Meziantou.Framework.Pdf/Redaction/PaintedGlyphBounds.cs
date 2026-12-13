using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Fonts;
using Meziantou.Framework.Pdf.Rendering.Graphics;

namespace Meziantou.Framework.Pdf.Redaction;

/// <summary>
/// The boxes of what the glyphs of the fonts paint, in text space (one unit is the font size) with the origin of the glyph
/// at the origin: the box of its outline, or of the content of its procedure for a Type 3 font.
/// </summary>
internal sealed class PaintedGlyphBounds(RenderCache cache, Action<long> charge)
{
    private const int MaxFormDepth = 8;

    private static readonly PdfName FontBBoxName = PdfName.Create("FontBBox");
    private static readonly PdfName LwName = PdfName.Create("LW");
    private static readonly PdfName MlName = PdfName.Create("ML");

    private readonly Dictionary<(PdfDictionary Font, uint Code), PdfRectangle?> _outlines = new(KeyComparer.Instance);
    private readonly Dictionary<(PdfStream Procedure, double LineWidth, double MiterLimit), (bool IsKnown, PdfRectangle? Bounds)> _procedures = [];
    private readonly HashSet<PdfStream> _activeForms = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets the box of what a glyph paints.</summary>
    /// <param name="font">The font dictionary.</param>
    /// <param name="code">The code of the glyph.</param>
    /// <param name="lineWidth">The line width of the graphics state, which a Type 3 glyph strokes with unless it sets its own.</param>
    /// <param name="miterLimit">The miter limit of the graphics state.</param>
    /// <param name="bounds">The box, or <see langword="null"/> when the font has no glyph for the code, or the glyph paints nothing.</param>
    /// <returns><see langword="false"/> when the box cannot be established: the glyph can paint anywhere.</returns>
    public bool TryGet(PdfDictionary font, uint code, double lineWidth, double miterLimit, out PdfRectangle? bounds)
    {
        if (GetFont(font) is not { } renderFont)
        {
            bounds = null;
            return true;
        }

        if (renderFont.Type3 is { } type3)
        {
            bounds = null;
            if (type3.GetProcedure(code) is not { } procedure)
                return true;

            if (!_procedures.TryGetValue((procedure, lineWidth, miterLimit), out var entry))
            {
                entry.IsKnown = TryGetProcedureBounds(font, type3, procedure, lineWidth, miterLimit, out entry.Bounds);
                _procedures[(procedure, lineWidth, miterLimit)] = entry;
            }

            bounds = entry.Bounds;
            return entry.IsKnown;
        }

        if (!_outlines.TryGetValue((font, code), out bounds))
        {
            charge(1);
            if (renderFont.GetGlyphPath(code) is { IsEmpty: false } path)
            {
                var box = path.GetTightBounds();
                bounds = new PdfRectangle(box.Left, box.Top, box.Right, box.Bottom);
            }

            _outlines[(font, code)] = bounds;
        }

        return true;
    }

    /// <summary>Gets the box of the stroke of the outline of a glyph, in user space, or <see langword="null"/> when it cannot be established.</summary>
    /// <param name="font">The font dictionary.</param>
    /// <param name="code">The code of the glyph.</param>
    /// <param name="rendering">The matrix from text space, with the glyph at the origin, to user space.</param>
    /// <param name="lineWidth">The width of the stroke, in user space.</param>
    /// <param name="miterLimit">The miter limit.</param>
    public PdfRectangle? GetStrokeBounds(PdfDictionary font, uint code, PdfMatrix rendering, double lineWidth, double miterLimit)
    {
        if (GetFont(font)?.GetGlyphPath(code) is not { IsEmpty: false } path)
            return null;

        charge(64);
        try
        {
            // The miters contain the other joins
            var pen = new Pen(new Rgba32(0, 0, 0, 255), lineWidth) { LineJoin = LineJoin.Miter, MiterLimit = Math.Max(miterLimit, 1.5) };
            var box = path.Transform(new AffineTransform(rendering.A, rendering.B, rendering.C, rendering.D, rendering.E, rendering.F)).Widen(pen).GetTightBounds();
            return new PdfRectangle(box.Left, box.Top, box.Right, box.Bottom);
        }
        catch (ArgumentException)
        {
            // Beyond the coordinates of the paths
            return null;
        }
    }

    private RenderFont? GetFont(PdfDictionary font) => cache.GetOrCreate(font, (font, cache), static state => RenderFontFactory.Create(state.font, state.cache));

    private bool TryGetProcedureBounds(PdfDictionary font, Type3Glyphs glyphs, PdfStream procedure, double lineWidth, double miterLimit, out PdfRectangle? bounds)
    {
        var walker = new Walker();
        bool isKnown;
        try
        {
            isKnown = Walk(walker, procedure.GetDecodedData(), glyphs.Resources, glyphs.FontMatrix, lineWidth, miterLimit, depth: 0);
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException)
        {
            isKnown = false;
        }

        if (isKnown)
        {
            bounds = walker.Bounds;
            return true;
        }

        // The procedure shows text or shadings: the box it declares (d1), or the box of the font, contains what it paints
        // (9.6.4, table 111). A box without area says nothing.
        bounds = null;
        var declared = walker.Declared;
        if (declared is not { Width: > 0, Height: > 0 } && PdfRectangle.TryRead(font.Get<PdfArray>(FontBBoxName), out var fontBox))
        {
            declared = fontBox;
        }

        if (declared is not { Width: > 0, Height: > 0 } box)
            return false;

        var result = new Walker();
        result.Add(glyphs.FontMatrix, box, 0);
        bounds = result.Bounds;
        return bounds is not null;
    }

    /// <summary>Adds what a content paints to the bounds.</summary>
    /// <returns><see langword="false"/> when the content paints something whose bounds are not computed (a text, a shading).</returns>
    private bool Walk(Walker walker, ReadOnlyMemory<byte> content, PdfDictionary? resources, PdfMatrix ctm, double lineWidth, double miterLimit, int depth)
    {
        charge((content.Length / 4) + 1);
        var reader = new ContentStreamReader(content);
        var operands = new List<PdfObject>();
        var states = new Stack<(PdfMatrix Ctm, double LineWidth, double MiterLimit)>();
        var path = new Walker();
        while (reader.TryRead(operands, out var name))
        {
            charge(1);
            switch (name)
            {
                case "d1" when depth == 0 && operands.Count >= 6:
                    walker.Declared = new PdfRectangle(Math.Min(Number(2), Number(4)), Math.Min(Number(3), Number(5)), Math.Max(Number(2), Number(4)), Math.Max(Number(3), Number(5)));
                    break;
                case "q":
                    states.Push((ctm, lineWidth, miterLimit));
                    break;
                case "Q" when states.Count > 0:
                    (ctm, lineWidth, miterLimit) = states.Pop();
                    break;
                case "cm" when operands.Count >= 6:
                    ctm = new PdfMatrix(Number(0), Number(1), Number(2), Number(3), Number(4), Number(5)) * ctm;
                    break;
                case "w" when operands.Count >= 1:
                    lineWidth = Number(0);
                    break;
                case "M" when operands.Count >= 1:
                    miterLimit = Number(0);
                    break;
                case "gs" when operands is [.., PdfName stateName] && resources?.Get<PdfDictionary>(PdfNames.ExtGState)?.Get<PdfDictionary>(stateName) is { } state:
                    lineWidth = state.GetResolved(LwName) is PdfNumber width ? width.DoubleValue : lineWidth;
                    miterLimit = state.GetResolved(MlName) is PdfNumber limit ? limit.DoubleValue : miterLimit;
                    break;
                case "m" or "l" or "c" or "v" or "y":
                    // The control points of a curve contain it
                    for (var i = 0; i + 1 < operands.Count; i += 2)
                    {
                        path.AddPoint(ctm.Transform(Number(i), Number(i + 1)));
                    }

                    break;
                case "re" when operands.Count >= 4:
                    path.Add(ctm, new PdfRectangle(Number(0), Number(1), Number(0) + Number(2), Number(1) + Number(3)), 0);
                    break;
                case "f" or "F" or "f*":
                    walker.Add(path.Bounds, 0);
                    path = new Walker();
                    break;
                case "S" or "s" or "B" or "B*" or "b" or "b*":
                    var scale = Math.Sqrt((ctm.A * ctm.A) + (ctm.B * ctm.B)) + Math.Sqrt((ctm.C * ctm.C) + (ctm.D * ctm.D));
                    walker.Add(path.Bounds, Math.Abs(lineWidth) / 2 * Math.Max(miterLimit, 1.5) * scale);
                    path = new Walker();
                    break;
                case "n":
                    path = new Walker();
                    break;
                case "BI":
                    walker.Add(ctm, new PdfRectangle(0, 0, 1, 1), 0);
                    break;
                case "Do" when operands is [.., PdfName xobjectName] && resources?.Get<PdfDictionary>(PdfNames.XObject)?.Get<PdfStream>(xobjectName) is { } xobject:
                    if (xobject.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Image)
                    {
                        walker.Add(ctm, new PdfRectangle(0, 0, 1, 1), 0);
                    }
                    else if (xobject.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Form && _activeForms.Add(xobject))
                    {
                        try
                        {
                            var matrix = ContentRenderer.ReadMatrix(xobject.Dictionary.Get<PdfArray>(PdfNames.Matrix)) * ctm;
                            if (depth >= MaxFormDepth || !Walk(walker, xobject.GetDecodedData(), xobject.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? resources, matrix, lineWidth, miterLimit, depth + 1))
                                return false;
                        }
                        finally
                        {
                            _activeForms.Remove(xobject);
                        }
                    }

                    break;
                case "Tj" or "TJ" or "'" or "\"" or "sh":
                    return false;
            }
        }

        return true;

        double Number(int index) => index < operands.Count && operands[index] is PdfNumber number ? number.DoubleValue : 0;
    }

    private sealed class Walker
    {
        private double _left = double.PositiveInfinity;
        private double _bottom = double.PositiveInfinity;
        private double _right = double.NegativeInfinity;
        private double _top = double.NegativeInfinity;

        public PdfRectangle? Declared { get; set; }

        public PdfRectangle? Bounds => _left <= _right && _bottom <= _top ? new PdfRectangle(_left, _bottom, _right, _top) : null;

        public void AddPoint((double X, double Y) point)
        {
            _left = Math.Min(_left, point.X);
            _bottom = Math.Min(_bottom, point.Y);
            _right = Math.Max(_right, point.X);
            _top = Math.Max(_top, point.Y);
        }

        public void Add(PdfRectangle? rectangle, double expansion)
        {
            if (rectangle is { } box)
            {
                AddPoint((box.Left - expansion, box.Bottom - expansion));
                AddPoint((box.Right + expansion, box.Top + expansion));
            }
        }

        public void Add(PdfMatrix matrix, PdfRectangle rectangle, double expansion)
        {
            var box = ContentRedactor.Transform(matrix, rectangle);
            Add(box, expansion);
        }
    }

    private sealed class KeyComparer : IEqualityComparer<(PdfDictionary Font, uint Code)>
    {
        public static KeyComparer Instance { get; } = new();

        public bool Equals((PdfDictionary Font, uint Code) x, (PdfDictionary Font, uint Code) y) => ReferenceEquals(x.Font, y.Font) && x.Code == y.Code;

        public int GetHashCode((PdfDictionary Font, uint Code) obj) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Font), obj.Code);
    }
}
