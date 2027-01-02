using System.Runtime.InteropServices;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>A glyph of a <c>Glyphs</c> element, in the order of the text.</summary>
/// <param name="GlyphId">The glyph of the font.</param>
/// <param name="Advance">The distance to the next glyph, in em, or null for the one of the font.</param>
/// <param name="OffsetX">The displacement of the glyph in the direction of the text, in em.</param>
/// <param name="OffsetY">The displacement of the glyph upward, in em.</param>
/// <param name="Text">The characters the glyph shows: the ones of its cluster for the first glyph of a cluster, an empty string for the others.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct XpsGlyph(int GlyphId, double? Advance, double OffsetX, double OffsetY, string Text)
{
    /// <summary>
    /// Parses the glyphs of a text. <paramref name="indices"/> has an entry per glyph, separated by semicolons:
    /// <c>(characters:glyphs)glyph,advance,offsetX,offsetY</c>, where every part is optional (XPS specification, "Glyph Indices").
    /// The characters without an entry have the glyph the font maps them to.
    /// </summary>
    /// <param name="text">The text, or an empty string when only the glyphs are known.</param>
    /// <param name="indices">The entries.</param>
    /// <param name="mapCodePoint">Gets the glyph of a character.</param>
    public static List<XpsGlyph> Parse(string text, string indices, Func<int, int> mapCodePoint)
    {
        var result = new List<XpsGlyph>();
        var position = 0;
        var clusterGlyphs = 0;
        if (!string.IsNullOrWhiteSpace(indices))
        {
            foreach (var range in indices.AsSpan().Split(';'))
            {
                var entry = indices.AsSpan(range).Trim();

                // A cluster: the next glyphs show the next characters together
                string? glyphText = null;
                if (entry is ['(', ..] && entry.IndexOf(')') is var end and > 0)
                {
                    var cluster = entry[1..end];
                    var separator = cluster.IndexOf(':');
                    var characterCount = ParseCount(separator < 0 ? cluster : cluster[..separator]);
                    clusterGlyphs = separator < 0 ? 1 : ParseCount(cluster[(separator + 1)..]);
                    glyphText = text.Substring(position, Math.Min(characterCount, text.Length - position));
                    position += glyphText.Length;
                    entry = entry[(end + 1)..].TrimStart();
                }

                if (glyphText is null)
                {
                    if (clusterGlyphs > 0)
                    {
                        glyphText = "";
                    }
                    else
                    {
                        // The end of the indices: a semicolon after the last glyph
                        if (entry.IsEmpty && position >= text.Length)
                            continue;

                        glyphText = ReadCharacter();
                    }
                }

                clusterGlyphs = Math.Max(0, clusterGlyphs - 1);
                Span<double?> values = [null, null, null, null];
                var index = 0;
                foreach (var valueRange in entry.Split(','))
                {
                    if (index == values.Length)
                        break;

                    values[index++] = XpsValues.ParseNumber(entry[valueRange]);
                }

                var glyph = values[0] is { } id ? (int)Math.Clamp(id, 0, ushort.MaxValue) : MapText(glyphText);
                result.Add(new XpsGlyph(glyph, values[1] / 100, (values[2] ?? 0) / 100, (values[3] ?? 0) / 100, glyphText));
            }
        }

        while (position < text.Length)
        {
            var glyphText = ReadCharacter();
            result.Add(new XpsGlyph(MapText(glyphText), Advance: null, OffsetX: 0, OffsetY: 0, glyphText));
        }

        return result;

        string ReadCharacter()
        {
            if (position >= text.Length)
                return "";

            var length = char.IsSurrogatePair(text, position) ? 2 : 1;
            position += length;
            return text.Substring(position - length, length);
        }

        int MapText(string value) => value.Length is 0 || !Rune.TryGetRuneAt(value, 0, out var rune) ? 0 : mapCodePoint(rune.Value);

        static int ParseCount(ReadOnlySpan<char> value) => int.TryParse(value, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var count) ? Math.Max(1, count) : 1;
    }
}
