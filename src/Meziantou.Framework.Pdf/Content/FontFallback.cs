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
    public static List<(int Start, int Length, PdfFont Font)> Split(string text, PdfFont font, IReadOnlyList<PdfFont>? fallbackFonts)
    {
        var result = new List<(int Start, int Length, PdfFont Font)>();
        if (text.Length == 0)
            return result;

        if (fallbackFonts is null || fallbackFonts.Count == 0 || font.CanEncode(text))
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
            var selected = font;
            if (!font.CanEncode(cluster))
            {
                foreach (var fallback in fallbackFonts)
                {
                    if (fallback is not null && fallback.CanEncode(cluster))
                    {
                        selected = fallback;
                        break;
                    }
                }
            }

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
}
