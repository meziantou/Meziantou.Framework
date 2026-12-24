using System.Globalization;
using System.Text;
using Meziantou.Framework.Fonts;

namespace Meziantou.Framework.VectorGraphics;

/// <summary>
/// Measures text with the metrics of Helvetica, Helvetica-Bold, Helvetica-Oblique and Helvetica-BoldOblique, the standard fonts of PDF, without any font file or
/// system font: the measurement is the same on every machine.
/// </summary>
/// <remarks>
/// <para>
/// The characters are mapped to the glyphs of the font through the Adobe Glyph List, and the kerning pairs of the font
/// are applied. The no-break space, the tabs and the line breaks are measured as a space. The text is measured by grapheme
/// cluster: a character the font lacks counts as 1 em when it is wide (East Asian width Wide or Fullwidth, such as CJK
/// ideographs and most emoji) or an emoji sequence (a flag, a keycap, a character with the emoji selector U+FE0F), as its
/// nominal width when it is another space of Unicode, as nothing when it is a combining mark, and as the average width of
/// the font otherwise.
/// </para>
/// <para>Arial and Liberation Sans have the same widths as Helvetica, so the text the SVG draws with
/// <c>Helvetica, Arial, sans-serif</c> fits the layout.</para>
/// </remarks>
public sealed class AfmTextMeasurer : ITextMeasurer
{
    private static readonly Lazy<AfmTextMeasurer> DefaultInstance = new(() => new AfmTextMeasurer());

    private readonly FontMetrics _regular;
    private readonly FontMetrics _bold;
    private readonly FontMetrics _italic;
    private readonly FontMetrics _boldItalic;

    private AfmTextMeasurer()
    {
        _regular = new FontMetrics(AfmFontMetrics.GetStandardFont("Helvetica")!);
        _bold = new FontMetrics(AfmFontMetrics.GetStandardFont("Helvetica-Bold")!);
        _italic = new FontMetrics(AfmFontMetrics.GetStandardFont("Helvetica-Oblique")!);
        _boldItalic = new FontMetrics(AfmFontMetrics.GetStandardFont("Helvetica-BoldOblique")!);
    }

    /// <summary>Gets the measurer. It is thread-safe.</summary>
    public static AfmTextMeasurer Default => DefaultInstance.Value;

    /// <summary>Gets <c>Helvetica, Arial, sans-serif</c>.</summary>
    public string FontFamily => "Helvetica, Arial, sans-serif";

    /// <inheritdoc/>
    public TextMetrics Measure(string text, SceneFont font)
    {
        ArgumentNullException.ThrowIfNull(text);
        var metrics = GetMetrics(font);
        var scale = font.Size / 1000;
        return new TextMetrics(metrics.MeasureUnits(text) * scale, metrics.Ascender * scale, metrics.Descender * scale);
    }

    // Measures a part of a text as Measure does, without making a string of it when it is ASCII: TextFitting measures the lines it tries
    internal TextMetrics Measure(ReadOnlySpan<char> text, SceneFont font)
    {
        var metrics = GetMetrics(font);
        var scale = font.Size / 1000;
        return new TextMetrics(metrics.MeasureUnits(text) * scale, metrics.Ascender * scale, metrics.Descender * scale);
    }

    private FontMetrics GetMetrics(SceneFont font) => (font.IsBold, font.Italic) switch
    {
        (true, true) => _boldItalic,
        (true, false) => _bold,
        (false, true) => _italic,
        _ => _regular,
    };

    private sealed class FontMetrics
    {
        // The printable ASCII characters, from U+0020 to U+007E, which most texts are made of
        private const int FirstAscii = 0x20;
        private const int AsciiCount = 0x7F - FirstAscii;

        private readonly AfmFontMetrics _font;
        private readonly Dictionary<int, (string Name, double Width)> _characters = [];

        // The widths of the printable ASCII characters (NaN for the ones the font lacks), and the kerning of their pairs,
        // or null when a kerning is not a float: the measurement of an ASCII text needs no lookup by name
        private readonly double[] _asciiWidths = new double[AsciiCount];
        private readonly float[]? _asciiKerning;

        public FontMetrics(AfmFontMetrics font)
        {
            _font = font;
            foreach (var character in font.CharacterMetrics)
            {
                if (character.Name is null || character.Width is not { } width)
                    continue;

                if (AdobeGlyphList.TryGetCodePoint(character.Name, out var codePoint))
                {
                    _characters.TryAdd(codePoint, (character.Name, width.X));
                }
            }

            var total = 0.0;
            var count = 0;
            for (var c = 0x21; c <= 0x7E; c++)
            {
                if (_characters.TryGetValue(c, out var value))
                {
                    total += value.Width;
                    count++;
                }
            }

            AverageWidth = count is 0 ? 500 : total / count;

            float[]? kerning = new float[AsciiCount * AsciiCount];
            for (var first = 0; first < AsciiCount; first++)
            {
                _asciiWidths[first] = _characters.TryGetValue(FirstAscii + first, out var firstCharacter) ? firstCharacter.Width : double.NaN;
                for (var second = 0; second < AsciiCount && kerning is not null; second++)
                {
                    if (firstCharacter.Name is null || !_characters.TryGetValue(FirstAscii + second, out var secondCharacter))
                        continue;

                    var value = font.GetKerning(firstCharacter.Name, secondCharacter.Name).X;
                    kerning[(first * AsciiCount) + second] = (float)value;
                    if ((float)value != value)
                    {
                        kerning = null;
                    }
                }
            }

            _asciiKerning = kerning;
            Ascender = font.Ascender ?? 718;
            Descender = -(font.Descender ?? -207);
        }

        public double AverageWidth { get; }

        public double Ascender { get; }

        public double Descender { get; }

        public double MeasureUnits(ReadOnlySpan<char> text)
        {
            if (_asciiKerning is not null && Ascii.IsValid(text))
                return MeasureAsciiUnits(text, _asciiKerning);

            return MeasureUnits(text.ToString());
        }

        public double MeasureUnits(string text)
        {
            if (_asciiKerning is not null && Ascii.IsValid(text))
                return MeasureAsciiUnits(text, _asciiKerning);

            var width = 0.0;
            string? previousName = null;
            var previousCodePoint = 0;
            foreach (var range in Unicode.EnumerateGraphemeClusters(text))
            {
                var cluster = text.AsSpan(range);
                _ = Rune.DecodeFromUtf16(cluster, out var rune, out _);
                var codePoint = rune.Value is '\t' or '\n' or '\r' or 0xA0 ? ' ' : rune.Value;
                if (cluster.Length > rune.Utf16SequenceLength && IsEmojiSequence(rune, cluster[rune.Utf16SequenceLength..]))
                {
                    previousName = null;
                    width += 1000;
                    continue;
                }

                if (_characters.TryGetValue(codePoint, out var character))
                {
                    if (previousName is not null)
                    {
                        // The pairs of ASCII characters are in the table
                        var (first, second) = (previousCodePoint - FirstAscii, codePoint - FirstAscii);
                        width += _asciiKerning is not null && (uint)first < AsciiCount && (uint)second < AsciiCount
                            ? _asciiKerning[(first * AsciiCount) + second]
                            : _font.GetKerning(previousName, character.Name).X;
                    }

                    width += character.Width;
                    previousName = character.Name;
                    previousCodePoint = codePoint;
                    continue;
                }

                previousName = null;
                width += GetFallbackWidth(codePoint);
            }

            return width;
        }

        // MeasureUnits for an ASCII text: each character is a grapheme cluster, except CR LF, which is one space
        private double MeasureAsciiUnits(ReadOnlySpan<char> text, float[] kerning)
        {
            var width = 0.0;
            var previous = -1;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c is '\t' or '\n' or '\r')
                {
                    if (c is '\r' && i + 1 < text.Length && text[i + 1] is '\n')
                    {
                        i++;
                    }

                    c = ' ';
                }

                var index = c - FirstAscii;
                if ((uint)index < AsciiCount && _asciiWidths[index] is var characterWidth && !double.IsNaN(characterWidth))
                {
                    if (previous >= 0)
                    {
                        width += kerning[(previous * AsciiCount) + index];
                    }

                    width += characterWidth;
                    previous = index;
                    continue;
                }

                previous = -1;
                width += GetFallbackWidth(c);
            }

            return width;
        }

        // Unicode Technical Standard #51: what follows the first character makes it an emoji, or a flag
        private static bool IsEmojiSequence(Rune first, ReadOnlySpan<char> others)
        {
            const char TextSelector = '\uFE0E';
            const char EmojiSelector = '\uFE0F';
            const char ZeroWidthJoiner = '\u200D';
            const char Keycap = '\u20E3';
            if (!UnicodeEmoji.IsEmoji(first) || others[0] is TextSelector)
                return false;

            // A digit with the selector alone is drawn as a digit
            if (first.IsAscii)
                return others.Contains(EmojiSelector) && others.Contains(Keycap);

            if (others.ContainsAny(EmojiSelector, ZeroWidthJoiner))
                return true;

            _ = Rune.DecodeFromUtf16(others, out var second, out _);
            return UnicodeEmoji.IsEmojiModifier(second) || (IsRegionalIndicator(first) && IsRegionalIndicator(second));

            static bool IsRegionalIndicator(Rune rune) => rune.Value is >= 0x1F1E6 and <= 0x1F1FF;
        }

        private double GetFallbackWidth(int codePoint)
        {
            // The widths the Unicode Standard gives to the spaces (chapter 6.2); the figure space and the punctuation space
            // are the ones of a digit and of a period, and the narrow no-break space is a thin space
            switch (codePoint)
            {
                case 0x2000 or 0x2002:
                    return 500;
                case 0x2001 or 0x2003:
                    return 1000;
                case 0x2004:
                    return 1000.0 / 3;
                case 0x2005:
                    return 250;
                case 0x2006:
                    return 1000.0 / 6;
                case 0x2007:
                    return _characters.TryGetValue('0', out var digit) ? digit.Width : AverageWidth;
                case 0x2008:
                    return _characters.TryGetValue('.', out var period) ? period.Width : AverageWidth;
                case 0x2009 or 0x202F:
                    return 200;
                case 0x200A:
                    return 1000.0 / 12;
                case 0x205F:
                    return 4000.0 / 18;
            }

            var category = UnicodeProperties.GetGeneralCategory(codePoint);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Control or UnicodeCategory.Format)
                return 0;

            return UnicodeProperties.GetEastAsianWidth(codePoint) is UnicodeEastAsianWidth.Wide or UnicodeEastAsianWidth.Fullwidth ? 1000 : AverageWidth;
        }
    }
}
