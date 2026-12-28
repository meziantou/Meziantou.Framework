using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>
/// What the text of a font dictionary is (ISO 32000-2, 9.5 to 9.10): how a string splits into codes, the width of each
/// code, and its Unicode text (the <c>/ToUnicode</c> CMap, else the glyph names of the encoding, 9.10.2).
/// </summary>
/// <remarks>
/// The code <see cref="ReadCode"/> returns identifies the code for the other methods: the byte of a simple font, a value
/// that also says the length of the code for a composite font (see <see cref="CompositeFontDecoder"/>).
/// </remarks>
internal abstract class PdfFontDecoder
{
    // The ascent and descent of a font without metrics, in thousandths of the font size
    private const double DefaultAscent = 0.8;
    private const double DefaultDescent = -0.2;

    // The most codes read to find the codes of the texts: a ToUnicode CMap can map large ranges
    private const int MaxEncodableCodes = 65536;

    private Dictionary<string, byte[]>? _encodings;
    private int _longestText;

    private protected PdfFontDecoder(PdfDictionary font, PdfDictionary? descriptor, CMap? toUnicode)
    {
        ToUnicode = toUnicode;
        FontName = font.GetName(PdfNames.BaseFont)?.Value;
        var ascent = descriptor?.GetNumber(PdfNames.Ascent, 0) ?? 0;
        var descent = descriptor?.GetNumber(PdfNames.Descent, 0) ?? 0;
        if (font.GetName(PdfNames.Subtype) == PdfNames.Type3)
        {
            // The metrics of a Type 3 font are in its glyph space, not in thousandths of the font size (9.6.4)
            (EmSize, Ascent, Descent) = GetType3Metrics(font);
        }
        else if (ascent <= descent || ascent <= 0)
        {
            Ascent = DefaultAscent;
            Descent = DefaultDescent;
        }
        else
        {
            Ascent = Math.Min(ascent, 4000) / 1000;
            Descent = Math.Clamp(descent, -4000, 0) / 1000;
        }
    }

    protected CMap? ToUnicode { get; }

    /// <summary>Gets the PostScript name of the font (<c>/BaseFont</c>), or <see langword="null"/>.</summary>
    public string? FontName { get; }

    /// <summary>Gets the height of the font above the baseline, a fraction of the font size (<c>/Ascent</c> of the font descriptor).</summary>
    public double Ascent { get; }

    /// <summary>Gets the depth of the font below the baseline, a negative fraction of the font size (<c>/Descent</c> of the font descriptor).</summary>
    public double Descent { get; }

    /// <summary>
    /// Gets the size of the em for a font size of 1: 1 for every font but the Type 3 fonts whose glyphs are not drawn at the
    /// font size, such as a font of a <c>/FontMatrix</c> of [1 0 0 1 0 0] shown with a font size of 1. The gaps between the
    /// glyphs and the font size of the glyphs are relative to it; <see cref="Ascent"/> and <see cref="Descent"/> are not.
    /// </summary>
    public double EmSize { get; } = 1;

    /// <summary>Gets a value indicating whether the font is written vertically (Identity-V).</summary>
    public virtual bool IsVertical => false;

    /// <summary>Creates the decoder of a font.</summary>
    /// <param name="font">The font dictionary, or <see langword="null"/>.</param>
    /// <param name="cache">What the fonts share: CMaps, widths, encodings.</param>
    public static PdfFontDecoder Create(PdfDictionary? font, DerivedObjectCache cache)
    {
        if (font is null)
            return new SimpleFontDecoder(new PdfDictionary(), toUnicode: null, cache);

        // Without a ToUnicode CMap, or with a damaged one, the encoding gives the text
        var toUnicode = font.Get<PdfStream>(PdfNames.ToUnicode) is { } toUnicodeStream ? CMap.Get(toUnicodeStream, cache) : null;

        if (font.GetName(PdfNames.Subtype) == PdfNames.Type0)
            return new CompositeFontDecoder(font, toUnicode, cache);

        if (ChineseTrueTypeFont.TryGetFamily(font) is not null)
            return new GbkFontDecoder(font, toUnicode);

        return new SimpleFontDecoder(font, toUnicode, cache);
    }

    /// <summary>
    /// Gets the size of the em of a Type 3 font, its ascent and its descent, for a font size of 1. The font size is the size
    /// of the em when the glyphs have about that size through the font matrix; otherwise the em is the height of the glyphs
    /// (<c>/FontBBox</c>), or the width of the widest one when the font has no box (9.6.4).
    /// </summary>
    private static (double EmSize, double Ascent, double Descent) GetType3Metrics(PdfDictionary font)
    {
        // A font drawn at the font size has glyphs between a quarter of the em (a font subset to a few small characters) and
        // four times the em
        const double MaxRatio = 4;
        const double MaxEmSize = 1e9;

        var defaults = (1d, DefaultAscent, DefaultDescent);
        if (font.Get<PdfArray>(PdfNames.FontMatrix) is not { Count: 6 } array)
            return defaults;

        // The most common matrix: thousandths of the font size
        var matrix = new PdfMatrix(array.GetNumber(0), array.GetNumber(1), array.GetNumber(2), array.GetNumber(3), 0, 0);
        if (Math.Abs(matrix.A) == 0.001 && Math.Abs(matrix.D) == 0.001)
            return defaults;

        if (font.Get<PdfArray>(PdfNames.FontBBox) is { Count: 4 } box)
        {
            var low = double.PositiveInfinity;
            var high = double.NegativeInfinity;
            foreach (var (x, y) in (ReadOnlySpan<(int, int)>)[(0, 1), (2, 1), (2, 3), (0, 3)])
            {
                var height = matrix.Transform(box.GetNumber(x), box.GetNumber(y)).Y;
                low = Math.Min(low, height);
                high = Math.Max(high, height);
            }

            var size = high - low;
            if (size is > 0 and < MaxEmSize)
                return size is >= 1 / MaxRatio and <= MaxRatio ? defaults : (size, high, low);
        }

        var width = 0d;
        if (font.Get<PdfArray>(PdfNames.Widths) is { } widths)
        {
            for (var i = 0; i < Math.Min(widths.Count, 256); i++)
            {
                width = Math.Max(width, Math.Abs(widths.GetNumber(i) * matrix.A));
            }
        }

        return width is > 0 and < MaxEmSize and (< 1 / MaxRatio or > MaxRatio) ? (width, width * DefaultAscent, width * DefaultDescent) : defaults;
    }

    /// <summary>Reads the next code of a string.</summary>
    public abstract (uint Code, int Length) ReadCode(ReadOnlySpan<byte> data);

    /// <summary>Gets the horizontal displacement of a code, in text space units (glyph width / 1000 for most fonts).</summary>
    public abstract double GetWidth(uint code);

    /// <summary>Gets a value indicating whether the document, or the metrics of a standard font, give the width of a code. The undefined codes of a standard font have a width, the one of its space, but it is not one of these.</summary>
    public virtual bool HasWidth(uint code) => true;

    /// <summary>
    /// Gets a value indicating whether every reader gives a code the width that <see cref="GetWidth"/> returns. It is
    /// <see langword="false"/> for a font that is not a standard one and gives no width: the width is an estimate, and a reader
    /// shows the glyphs with the widths of the font it has, so the position of what follows is not known.
    /// </summary>
    public virtual bool IsWidthKnown(uint code) => true;

    /// <summary>
    /// Gets the metrics of a code in vertical writing (9.7.4.3), in text space units: the vertical displacement (negative
    /// downward), and the position vector from the origin of the glyph in horizontal writing to its origin in vertical writing.
    /// </summary>
    public virtual (double Advance, double OriginX, double OriginY) GetVerticalMetrics(uint code) => (-1, GetWidth(code) / 2, 0.88);

    /// <summary>Gets the text of a code, or <see langword="null"/> when it is unknown.</summary>
    public abstract string? GetText(uint code);

    /// <summary>
    /// Enumerates the codes the font can show again: the codes whose text is known and whose glyph the font has, as far
    /// as the font dictionary tells (a simple font: a code with a width; a composite font: a code of its ToUnicode CMap).
    /// </summary>
    /// <returns>The codes and their bytes in a string.</returns>
    protected virtual IEnumerable<(uint Code, byte[] Bytes)> EnumerateEncodableCodes() => [];

    /// <summary>
    /// Encodes a text with the codes of the font: each part of the text (the longest first, so that a ligature is shown
    /// as one glyph) is the text of a code the font shows. The first code of a text, in the order of
    /// <see cref="EnumerateEncodableCodes"/>, is used.
    /// </summary>
    /// <returns>The bytes of the string, or <see langword="null"/> when a part of the text has no code.</returns>
    public byte[]? Encode(string text)
    {
        if (_encodings is null)
        {
            var encodings = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var (code, bytes) in EnumerateEncodableCodes().Take(MaxEncodableCodes))
            {
                if (GetText(code) is { Length: > 0 } codeText && encodings.TryAdd(codeText, bytes))
                {
                    _longestText = Math.Max(_longestText, codeText.Length);
                }
            }

            _encodings = encodings;
        }

        var lookup = _encodings.GetAlternateLookup<ReadOnlySpan<char>>();
        var result = new List<byte>(text.Length * 2);
        var position = 0;
        while (position < text.Length)
        {
            var found = false;
            for (var length = Math.Min(_longestText, text.Length - position); length > 0; length--)
            {
                if (lookup.TryGetValue(text.AsSpan(position, length), out var bytes))
                {
                    result.AddRange(bytes);
                    position += length;
                    found = true;
                    break;
                }
            }

            if (!found)
                return null;
        }

        return [.. result];
    }
}
