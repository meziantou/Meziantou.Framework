using Meziantou.Framework.Fonts;
using Meziantou.Framework.Pdf.Fonts;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>A simple font (Type1, MMType1, TrueType, Type3, ISO 32000-2, 9.6): one byte per code, an encoding of glyph names (9.6.5).</summary>
internal sealed class SimpleFontDecoder : PdfFontDecoder
{
    private readonly string?[] _glyphNames = new string?[256];
    private readonly double[] _widths = new double[256];

    // The codes without width of a font that has no /Widths and no /MissingWidth, which only a standard font can leave out
    private readonly bool[]? _isWidthMissing;
    private readonly bool _hasEstimatedWidths;
    private readonly bool _isZapfDingbats;
    private readonly bool _isSymbolicWithoutEncoding;

    // The text of each code, found when the code is first shown: the glyph names are converted once per font
    private readonly string?[] _texts = new string?[256];
    private readonly bool[] _hasText = new bool[256];

    public SimpleFontDecoder(PdfDictionary font, CMap? toUnicode, DerivedObjectCache cache)
        : this(font, font.Get<PdfDictionary>(PdfNames.FontDescriptor), toUnicode, cache)
    {
    }

    private SimpleFontDecoder(PdfDictionary font, PdfDictionary? descriptor, CMap? toUnicode, DerivedObjectCache cache)
        : base(font, descriptor, toUnicode)
    {
        var subtype = font.GetName(PdfNames.Subtype);
        var baseFont = font.GetName(PdfNames.BaseFont)?.Value ?? "";
        var standardName = StandardFontMetrics.GetStandardName(baseFont);
        _isZapfDingbats = standardName == "ZapfDingbats";
        var flags = descriptor?.GetInteger(PdfNames.Flags, 0) ?? 0;
        var isSymbolic = (flags & 4) != 0 && (flags & 32) == 0;

        // The base encoding: the /Encoding name, the /BaseEncoding of an encoding dictionary, else the built-in encoding of the font
        string?[] baseEncoding;
        var encoding = font.GetResolved(PdfNames.Encoding);
        var encodingName = encoding switch
        {
            PdfName name => name.Value,
            PdfDictionary dictionary => dictionary.GetName(PdfNames.BaseEncoding)?.Value,
            _ => null,
        };
        if (encodingName is not null && FontEncodings.GetByName(encodingName, isTrueType: subtype == PdfNames.TrueType) is { } named)
        {
            baseEncoding = named;
        }
        else if (standardName == "Symbol")
        {
            baseEncoding = FontEncodings.Symbol;
        }
        else if (_isZapfDingbats)
        {
            baseEncoding = FontEncodings.ZapfDingbats;
        }
        else if (subtype == PdfNames.TrueType && isSymbolic)
        {
            // A symbolic TrueType font without encoding: the codes are the characters of its (3,0) or (1,0) cmap
            baseEncoding = new string?[256];
            _isSymbolicWithoutEncoding = encoding is null;
        }
        else
        {
            baseEncoding = FontEncodings.Standard;
        }

        baseEncoding.CopyTo(_glyphNames, 0);
        if (encoding is PdfDictionary encodingDictionary && encodingDictionary.Get<PdfArray>(PdfNames.Differences) is { } differences)
        {
            var names = GetDifferences(differences, cache);
            for (var code = 0; code < names.Length; code++)
            {
                if (names[code] is { } name)
                {
                    _glyphNames[code] = name;
                }
            }
        }

        // Widths: /Widths, else the metrics of the standard font, else /MissingWidth
        var scale = 0.001;
        if (subtype == PdfNames.Type3 && font.Get<PdfArray>(PdfNames.FontMatrix) is { Count: >= 1 } matrix)
        {
            scale = matrix.GetNumber(0, 0.001);
        }

        AfmFontMetrics? metrics = standardName is not null ? StandardFontMetrics.Get(standardName) : null;
        var firstChar = font.GetInteger(PdfNames.FirstChar, 0);
        var widths = font.Get<PdfArray>(PdfNames.Widths);
        var missingWidth = descriptor?.GetNumber(PdfNames.MissingWidth, 0) ?? 0;
        if (widths is null && missingWidth == 0)
        {
            _isWidthMissing = new bool[256];

            _hasEstimatedWidths = metrics is null;

            // The width of a glyph of a Type 3 font is in the space of its glyphs: a standard font tells nothing about it
            if (metrics is null && subtype != PdfNames.Type3)
            {
                metrics = StandardFontMetrics.Get(GetSimilarStandardName(baseFont, flags));
            }

            // The undefined codes of a standard font have the width of its space, as the .notdef glyphs of the fonts of Adobe.
            // The codes of a symbolic font have no names: a digit has about the average width
            missingWidth = metrics is not null ? StandardFontMetrics.GetWidth(metrics, _isSymbolicWithoutEncoding ? "zero" : "space") ?? 0 : 0;
        }

        for (var code = 0; code < 256; code++)
        {
            double width;
            var index = code - firstChar;
            if (widths is not null && index >= 0 && index < widths.Count && widths.TryGetResolved<PdfNumber>((int)index, out var value))
            {
                width = value.DoubleValue;
            }
            else if (metrics is not null && _glyphNames[code] is { } glyphName && StandardFontMetrics.GetWidth(metrics, glyphName) is { } standardWidth)
            {
                width = standardWidth;
                if (_hasEstimatedWidths)
                {
                    _isWidthMissing![code] = true;
                }
            }
            else
            {
                width = missingWidth;
                _isWidthMissing?[code] = true;
            }

            _widths[code] = width * scale;
        }
    }

    /// <summary>Gets the name of the standard font whose widths are the closest to those of a font that gives none: a font of the same kind.</summary>
    private static string GetSimilarStandardName(string baseFont, long flags)
    {
        const int FixedPitch = 1;
        const int Serif = 2;
        const int ForceBold = 1 << 18;

        if ((flags & FixedPitch) != 0 || Contains("Courier") || Contains("Mono"))
            return "Courier";

        var isBold = (flags & ForceBold) != 0 || Contains("Bold") || Contains("Black") || Contains("Heavy");
        if ((flags & Serif) != 0 || Contains("Times"))
            return isBold ? "Times-Bold" : "Times-Roman";

        return isBold ? "Helvetica-Bold" : "Helvetica";

        bool Contains(string value) => baseFont.Contains(value, StringComparison.OrdinalIgnoreCase);
    }

    public override (uint Code, int Length) ReadCode(ReadOnlySpan<byte> data) => (data[0], 1);

    /// <summary>
    /// Gets the names of the glyphs of the codes that a <c>/Differences</c> array changes (9.6.5.1), <see langword="null"/>
    /// for the other codes. The fonts that refer to the array share the result, which must not be changed.
    /// </summary>
    public static string?[] GetDifferences(PdfArray array, DerivedObjectCache cache) => cache.GetOrCreate(array, () => ReadDifferences(array), static names => names.Length)!;

    private static string?[] ReadDifferences(PdfArray array)
    {
        var result = new string?[256];
        var code = 0;
        foreach (var item in array)
        {
            switch (PdfReference.ResolveIfReference(item))
            {
                case PdfNumber number:
                    code = (int)number.DoubleValue;
                    break;
                case PdfName name:
                    if (code is >= 0 and < 256)
                    {
                        result[code] = name.Value;
                    }

                    code++;
                    break;
            }
        }

        return result;
    }

    /// <summary>Gets the glyph name of a code in the encoding of the font: its base encoding and its differences.</summary>
    public string? GetGlyphName(uint code) => code < 256 ? _glyphNames[code] : null;

    public override double GetWidth(uint code) => code < 256 ? _widths[code] : 0;

    public override bool HasWidth(uint code) => code >= 256 || _isWidthMissing?[code] is not true;

    public override bool IsWidthKnown(uint code) => !_hasEstimatedWidths;

    public override string? GetText(uint code)
    {
        if (code >= 256)
            return ToUnicode?.GetUnicode(code, 1);

        if (!_hasText[code])
        {
            _texts[code] = ComputeText(code);
            _hasText[code] = true;
        }

        return _texts[code];
    }

    protected override IEnumerable<(uint Code, byte[] Bytes)> EnumerateEncodableCodes()
    {
        // A code without width is a glyph the font (a subset) may not have; a space has no outline and can be shown anyway
        for (uint code = 0; code < 256; code++)
        {
            if ((HasWidth(code) && _widths[code] > 0) || GetText(code) == " ")
                yield return (code, [(byte)code]);
        }
    }

    private string? ComputeText(uint code)
    {
        if (ToUnicode?.GetUnicode(code, 1) is { } text)
            return text;

        if (_glyphNames[code] is { } name)
        {
            if (AdobeGlyphList.ToUnicode(name, _isZapfDingbats) is { } fromName)
                return fromName;

            // Glyph names such as "g42" or "cid123" say nothing about the character
            return null;
        }

        if (_isSymbolicWithoutEncoding)
            return ((char)code).ToString();

        return null;
    }
}
