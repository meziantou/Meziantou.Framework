using Meziantou.Framework.WebPlatform.Css.Fonts;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The glyph assemblies made of the Unicode characters that are the pieces of the stretchy characters, for the fonts without
/// MathVariants table (https://w3c.github.io/mathml-core/#unicode-based-glyph-assemblies).
/// </summary>
internal static partial class MathUnicodeAssemblies
{
    private const int ColumnCount = 6;

    /// <summary>Returns the assembly of a character in a direction, or null when it has none or when the font does not have all its pieces.</summary>
    public static MathConstruction? GetConstruction(MatchedFont font, int codePoint, bool vertical)
    {
        for (var i = 0; i < Table.Length; i += ColumnCount)
        {
            var row = Table.Slice(i, ColumnCount);
            if (row[0] == codePoint && (row[1] != 0) == vertical)
                return CreateConstruction(font, row[2], row[3], row[4], row[5], vertical);
        }

        return null;
    }

    private static MathConstruction? CreateConstruction(MatchedFont font, int extender, int bottom, int middle, int top, bool vertical)
    {
        // "A (non-extender) bottom/left character, followed by an extender character, optionally followed by [...] a middle
        // character and the same extender character [and] a top/right character"
        var parts = new List<MathAssemblyPart>(5);
        var isComplete = (bottom == 0 || TryAdd(bottom, isExtender: false))
            && TryAdd(extender, isExtender: true)
            && (middle == 0 || (TryAdd(middle, isExtender: false) && TryAdd(extender, isExtender: true)))
            && (top == 0 || TryAdd(top, isExtender: false));
        return isComplete ? new MathConstruction([], [.. parts], ItalicsCorrection: 0, MinConnectorOverlap: 0) : null;

        bool TryAdd(int character, bool isExtender)
        {
            var glyph = font.GetGlyph(character);
            if (glyph == 0)
                return false;

            int advance;
            if (!vertical)
            {
                advance = font.Font.GetAdvanceWidth(glyph);
            }
            else if (font.Font.TryGetGlyphBounds(glyph, out var bounds))
            {
                advance = (int)Math.Round((double)(bounds.YMax - bounds.YMin), MidpointRounding.AwayFromZero);
            }
            else
            {
                return false;
            }

            parts.Add(new MathAssemblyPart(glyph, StartConnectorLength: 0, EndConnectorLength: 0, advance, isExtender));
            return true;
        }
    }
}
