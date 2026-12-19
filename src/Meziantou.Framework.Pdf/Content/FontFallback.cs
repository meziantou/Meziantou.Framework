using System.Globalization;

namespace Meziantou.Framework.Pdf;

/// <summary>Splits a text into the parts each font of a list shows: each grapheme cluster has the first font that has its glyphs.</summary>
internal static class FontFallback
{
    /// <summary>Splits a text by font.</summary>
    /// <param name="text">The text.</param>
    /// <param name="font">The font of the text.</param>
    /// <param name="fallbackFonts">The fonts of the clusters the font does not have, in order of preference.</param>
    /// <returns>The parts of the text, in order. A cluster no font has keeps <paramref name="font"/>.</returns>
    /// <remarks>
    /// A cluster with a variation selector, such as an emoji followed by U+FE0F, prefers the first font that has the
    /// variation sequence in its <c>cmap</c> table (format 14). A font that has the base character only shows the cluster
    /// too: the variation selectors the font has no glyph for are not shown.
    /// </remarks>
    public static List<(int Start, int Length, PdfFont Font)> Split(string text, PdfFont font, IReadOnlyList<PdfFont>? fallbackFonts)
    {
        var result = new List<(int Start, int Length, PdfFont Font)>();
        if (text.Length == 0)
            return result;

        if (fallbackFonts is null || fallbackFonts.Count == 0 || (!ContainsVariationSelector(text) && font.CanEncode(text)))
        {
            result.Add((0, text.Length, font));
            return result;
        }

        var start = 0;
        var current = font;
        var index = 0;
        while (index < text.Length)
        {
            var length = StringInfo.GetNextTextElementLength(text, index);
            var cluster = text.Substring(index, length);
            var selected = SelectFont(cluster, font, fallbackFonts);
            if (!ReferenceEquals(selected, current) && index > start)
            {
                result.Add((start, index - start, current));
                start = index;
            }

            current = selected;
            index += length;
        }

        result.Add((start, text.Length - start, current));
        return result;
    }

    /// <summary>Gets a value indicating whether a code point is a variation selector (U+FE00 to U+FE0F, U+E0100 to U+E01EF).</summary>
    public static bool IsVariationSelector(int codePoint) => codePoint is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);

    private static bool ContainsVariationSelector(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsVariationSelector(rune.Value))
                return true;
        }

        return false;
    }

    private static PdfFont SelectFont(string cluster, PdfFont font, IReadOnlyList<PdfFont> fallbackFonts)
    {
        // The font that has the variation sequences of the cluster, then the first one that has its characters
        if (ContainsVariationSelector(cluster))
        {
            if (font.CanEncode(cluster) && font.HasVariationSequences(cluster))
                return font;

            foreach (var fallback in fallbackFonts)
            {
                if (fallback.CanEncode(cluster) && fallback.HasVariationSequences(cluster))
                    return fallback;
            }
        }

        if (font.CanEncode(cluster))
            return font;

        foreach (var fallback in fallbackFonts)
        {
            if (fallback.CanEncode(cluster))
                return fallback;
        }

        return font;
    }
}
