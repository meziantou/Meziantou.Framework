using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>A composite font (Type0, ISO 32000-2, 9.7): an encoding CMap maps the codes to CIDs, the descendant CIDFont gives their widths (9.7.4.3).</summary>
/// <remarks>
/// A code is identified by its value and its length (<c>&lt;41&gt;</c> and <c>&lt;0041&gt;</c> are two codes): the code
/// <see cref="ReadCode"/> returns adds to the value the count of the shorter codes (0, 0x100, 0x10100, 0x1010100 for one
/// to four bytes), so that the codes of each length have their own values. A CMap whose codes all have four bytes (UTF-32)
/// keeps the values. A CMap that mixes four-byte codes from 0xFEFEFF00 with shorter codes is the only one whose codes can
/// collide.
/// </remarks>
internal sealed class CompositeFontDecoder : PdfFontDecoder
{
    private static readonly uint[] LengthOffsets = [0, 0, 0x100, 0x10100, 0x1010100];

    // The predefined CMaps whose ASCII codes are the half-width characters (ISO 32000-2, table 116), without the writing mode
    private static readonly HashSet<string> HalfWidthEncodings = new(StringComparer.Ordinal)
    {
        "78-EUC", "78-RKSJ", "78ms-RKSJ", "90ms-RKSJ", "Add-RKSJ", "EUC", "Ext-RKSJ", "RKSJ", "UniJIS-UCS2-HW", "UniJISPro-UCS2-HW",
        "GB-EUC", "GBK-EUC", "ETen-B5", "KSC-EUC", "KSC-Johab", "KSCms-UHC-HW",
    };

    private readonly CMap _encoding;
    private readonly bool _isHalfWidth;
    private readonly bool _keepsValues;
    private readonly CidCollection? _collection;
    private readonly CidMetrics<double>? _widths;
    private readonly double _defaultWidth = 1;
    private readonly CidMetrics<(double Advance, double OriginX, double OriginY)>? _verticalMetrics;
    private readonly double _defaultVerticalOrigin = 0.88;
    private readonly double _defaultVerticalAdvance = -1;

    public CompositeFontDecoder(PdfDictionary font, CMap? toUnicode, DerivedObjectCache cache)
        : this(font, GetDescendant(font), toUnicode, cache)
    {
    }

    private CompositeFontDecoder(PdfDictionary font, PdfDictionary? cidFont, CMap? toUnicode, DerivedObjectCache cache)
        : base(font, cidFont?.Get<PdfDictionary>(PdfNames.FontDescriptor), toUnicode)
    {
        var encoding = font.GetResolved(PdfNames.Encoding) switch
        {
            PdfName name => CMap.TryGetPredefined(name.Value),
            PdfStream stream => CMap.Get(stream, cache),
            _ => null,
        };
        _encoding = encoding ?? CMap.Identity(vertical: font.GetName(PdfNames.Encoding)?.Value.EndsWith("-V", StringComparison.Ordinal) is true);

        _isHalfWidth = font.GetName(PdfNames.Encoding)?.Value is { Length: > 2 } encodingName && HalfWidthEncodings.Contains(encodingName[..^2]);

        // The CIDs of an encoding that is not known are not those of the collection of the font
        _collection = encoding is not null && cidFont is not null ? CidCollection.TryGet(cidFont) : null;
        _keepsValues = _encoding.HasOnlyCodesOfLength(4);

        if (cidFont is not null)
        {
            _defaultWidth = cidFont.GetNumber(PdfNames.DW, 1000) / 1000;
            if (cidFont.Get<PdfArray>(PdfNames.W) is { } widths)
            {
                _widths = CidMetrics.GetWidths(widths, cache);
            }

            // The default vertical metrics: the position vector's vertical component and the displacement (9.7.4.3)
            if (cidFont.Get<PdfArray>(PdfNames.DW2) is { Count: >= 2 } defaultVertical)
            {
                _defaultVerticalOrigin = defaultVertical.GetNumber(0, 880) / 1000;
                _defaultVerticalAdvance = defaultVertical.GetNumber(1, -1000) / 1000;
            }

            if (cidFont.Get<PdfArray>(PdfNames.W2) is { } verticalMetrics)
            {
                _verticalMetrics = CidMetrics.GetVerticalMetrics(verticalMetrics, cache);
            }
        }
    }

    public override bool IsVertical => _encoding.IsVertical;

    /// <summary>Gets whether the CIDs are the codes of the Identity CMap, not those of a character collection: glyph identifiers for a TrueType font (9.7.4.2).</summary>
    public bool HasIdentityCids => _encoding.IsIdentity && _collection is null;

    public override (uint Code, int Length) ReadCode(ReadOnlySpan<byte> data)
    {
        var (value, length) = _encoding.ReadCode(data);
        return (_keepsValues ? value : unchecked(value + LengthOffsets[length]), length);
    }

    /// <summary>Gets the CID of a code (9.7.6.2): the one of the encoding, else, for a predefined CMap, the one its character has in the collection of the font; 0 when there is none.</summary>
    public int GetCid(uint code)
    {
        var (value, length) = Split(code);
        return GetCid(value, length) ?? 0;
    }

    private int? GetCid(uint value, int length)
    {
        if (_encoding.GetCid(value, length) is { } cid)
            return cid;

        // The CIDs of the predefined CMaps are not in the library: their codes are characters
        if (_collection is null || _encoding.GetCharsetText(value, length) is not { Length: > 0 } text)
            return null;

        var character = char.ConvertToUtf32(text, 0);
        return text.Length == (character > char.MaxValue ? 2 : 1) ? _collection.GetCid(character, _isHalfWidth) : null;
    }

    public override double GetWidth(uint code)
    {
        var (value, length) = Split(code);
        return GetCid(value, length) is { } cid && _widths is not null && _widths.TryGetValue(cid, out var width) ? width : _defaultWidth;
    }

    public override (double Advance, double OriginX, double OriginY) GetVerticalMetrics(uint code)
    {
        var (value, length) = Split(code);
        var cid = GetCid(value, length);
        if (cid is not null && _verticalMetrics is not null && _verticalMetrics.TryGetValue(cid.Value, out var metrics))
            return metrics;

        // The horizontal component of the default position vector is half the width of the glyph
        var width = cid is not null && _widths is not null && _widths.TryGetValue(cid.Value, out var w) ? w : _defaultWidth;
        return (_defaultVerticalAdvance, width / 2, _defaultVerticalOrigin);
    }

    /// <summary>Gets the text of a code: its ToUnicode mapping, else the character encoding of a predefined CMap, else the character of its CID in the character collection of the font (9.10.2).</summary>
    public override string? GetText(uint code)
    {
        var (value, length) = Split(code);
        return ToUnicode?.GetUnicode(value, length) ?? _encoding.GetCharsetText(value, length) ?? (_encoding.GetCid(value, length) is { } cid ? _collection?.GetText(cid) : null);
    }

    protected override IEnumerable<(uint Code, byte[] Bytes)> EnumerateEncodableCodes()
    {
        // The codes of the ToUnicode CMap: a subset lists the glyphs it has
        if (ToUnicode is null)
            yield break;

        foreach (var (value, length) in ToUnicode.EnumerateUnicodeCodes(65536))
        {
            var code = _keepsValues ? value : unchecked(value + LengthOffsets[length]);
            if (_encoding.GetCid(value, length) is null)
                continue;

            var bytes = new byte[length];
            for (var i = 0; i < length; i++)
            {
                bytes[i] = (byte)(value >> (8 * (length - 1 - i)));
            }

            yield return (code, bytes);
        }
    }

    private (uint Value, int Length) Split(uint code)
    {
        if (_keepsValues)
            return (code, 4);

        return code switch
        {
            < 0x100 => (code, 1),
            < 0x10100 => (code - 0x100, 2),
            < 0x1010100 => (code - 0x10100, 3),
            _ => (code - 0x1010100, 4),
        };
    }

    private static PdfDictionary? GetDescendant(PdfDictionary font)
    {
        return font.Get<PdfArray>(PdfNames.DescendantFonts) is { Count: > 0 } descendants && descendants.GetResolved(0) is PdfDictionary cidFont ? cidFont : null;
    }
}
