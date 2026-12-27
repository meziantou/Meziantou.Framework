using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>A <see cref="ChineseTrueTypeFont"/>: the codes are those of the <c>GBK-EUC-H</c> CMap, one byte for ASCII and two for the Chinese characters, whose width is the font size.</summary>
internal sealed class GbkFontDecoder : PdfFontDecoder
{
    private const double DefaultNarrowWidth = 0.5;

    // The code of two bytes includes its length, as the one of CompositeFontDecoder
    private const uint TwoByteOffset = 0x100;

    private readonly CMap _encoding = CMap.TryGetPredefined("GBK-EUC-H")!;
    private readonly double[] _widths = new double[256];

    public GbkFontDecoder(PdfDictionary font, CMap? toUnicode)
        : base(font, font.Get<PdfDictionary>(PdfNames.FontDescriptor), toUnicode)
    {
        var firstChar = font.GetInteger(PdfNames.FirstChar, 0);
        var widths = font.Get<PdfArray>(PdfNames.Widths);
        for (var code = 0; code < _widths.Length; code++)
        {
            var index = code - firstChar;
            _widths[code] = widths is not null && index >= 0 && index < widths.Count && widths.TryGetResolved<PdfNumber>((int)index, out var width) ? width.DoubleValue / 1000 : DefaultNarrowWidth;
        }
    }

    public override (uint Code, int Length) ReadCode(ReadOnlySpan<byte> data)
    {
        var (value, length) = _encoding.ReadCode(data);
        return (length == 2 ? value + TwoByteOffset : value, length);
    }

    public override double GetWidth(uint code) => code < TwoByteOffset ? _widths[code] : 1;

    public override string? GetText(uint code)
    {
        var (value, length) = code < TwoByteOffset ? (code, 1) : (code - TwoByteOffset, 2);
        return ToUnicode?.GetUnicode(value, length) ?? _encoding.GetCharsetText(value, length);
    }

    protected override IEnumerable<(uint Code, byte[] Bytes)> EnumerateEncodableCodes()
    {
        for (uint code = ' '; code < 0x7F; code++)
        {
            yield return (code, [(byte)code]);
        }

        for (var high = 0x81; high <= 0xFE; high++)
        {
            for (var low = 0x40; low <= 0xFE; low++)
            {
                if (low != 0x7F)
                    yield return ((uint)((high << 8) | low) + TwoByteOffset, [(byte)high, (byte)low]);
            }
        }
    }
}
