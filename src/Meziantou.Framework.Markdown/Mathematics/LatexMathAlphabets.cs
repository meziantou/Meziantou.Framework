using System.Text;

namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>The mathematical alphanumeric symbols of Unicode, which MathML Core has instead of <c>mathvariant</c>.</summary>
internal static class LatexMathAlphabets
{
    public static string Map(LatexMathAlphabet alphabet, string text, bool upright)
    {
        if (alphabet is LatexMathAlphabet.None or LatexMathAlphabet.Roman)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length * 2);
        foreach (var rune in text.EnumerateRunes())
        {
            builder.Append(new Rune(MapCodePoint(alphabet, rune.Value, upright)));
        }

        return builder.ToString();
    }

    private static int MapCodePoint(LatexMathAlphabet alphabet, int c, bool upright)
    {
        if (alphabet == LatexMathAlphabet.BoldSymbol)
        {
            alphabet = upright || c is >= '0' and <= '9' ? LatexMathAlphabet.Bold : LatexMathAlphabet.BoldItalic;
        }

        var (upper, lower, digit, greekUpper, greekLower) = alphabet switch
        {
            LatexMathAlphabet.Bold => (0x1D400, 0x1D41A, 0x1D7CE, 0x1D6A8, 0x1D6C2),
            LatexMathAlphabet.Italic => (0x1D434, 0x1D44E, 0, 0x1D6E2, 0x1D6FC),
            LatexMathAlphabet.BoldItalic => (0x1D468, 0x1D482, 0x1D7CE, 0x1D71C, 0x1D736),
            LatexMathAlphabet.Script => (0x1D49C, 0x1D4B6, 0, 0, 0),
            LatexMathAlphabet.BoldScript => (0x1D4D0, 0x1D4EA, 0x1D7CE, 0, 0),
            LatexMathAlphabet.BoldFraktur => (0x1D56C, 0x1D586, 0x1D7CE, 0, 0),
            LatexMathAlphabet.SansSerifBold => (0x1D5D4, 0x1D5EE, 0x1D7EC, 0x1D756, 0x1D770),
            LatexMathAlphabet.Fraktur => (0x1D504, 0x1D51E, 0, 0, 0),
            LatexMathAlphabet.DoubleStruck => (0x1D538, 0x1D552, 0x1D7D8, 0, 0),
            LatexMathAlphabet.SansSerif => (0x1D5A0, 0x1D5BA, 0x1D7E2, 0, 0),
            LatexMathAlphabet.SansSerifItalic => (0x1D608, 0x1D622, 0x1D7E2, 0, 0),
            _ => (0x1D670, 0x1D68A, 0x1D7F6, 0, 0),
        };

        return c switch
        {
            >= 'A' and <= 'Z' or >= 'a' and <= 'z' when GetLetterlikeSymbol(alphabet, (char)c) is var symbol and not 0 => symbol,
            >= 'A' and <= 'Z' => upper + c - 'A',
            >= 'a' and <= 'z' => lower + c - 'a',
            >= '0' and <= '9' when digit != 0 => digit + c - '0',
            >= 0x391 and <= 0x3A9 and not 0x3A2 when greekUpper != 0 => greekUpper + c - 0x391,
            0x2207 when greekUpper != 0 => greekUpper + 25,
            >= 0x3B1 and <= 0x3C9 when greekLower != 0 => greekLower + c - 0x3B1,
            0x2202 when greekLower != 0 => greekLower + 25,
            0x3F5 when greekLower != 0 => greekLower + 26,
            0x3D1 when greekLower != 0 => greekLower + 27,
            0x3F0 when greekLower != 0 => greekLower + 28,
            0x3D5 when greekLower != 0 => greekLower + 29,
            0x3F1 when greekLower != 0 => greekLower + 30,
            0x3D6 when greekLower != 0 => greekLower + 31,
            _ => c,
        };
    }

    // The letters that Unicode had before the mathematical alphanumeric symbols: their place there is not assigned
    private static int GetLetterlikeSymbol(LatexMathAlphabet alphabet, char c) => (alphabet, c) switch
    {
        (LatexMathAlphabet.Italic, 'h') => 0x210E,
        (LatexMathAlphabet.Script, 'B') => 0x212C,
        (LatexMathAlphabet.Script, 'E') => 0x2130,
        (LatexMathAlphabet.Script, 'F') => 0x2131,
        (LatexMathAlphabet.Script, 'H') => 0x210B,
        (LatexMathAlphabet.Script, 'I') => 0x2110,
        (LatexMathAlphabet.Script, 'L') => 0x2112,
        (LatexMathAlphabet.Script, 'M') => 0x2133,
        (LatexMathAlphabet.Script, 'R') => 0x211B,
        (LatexMathAlphabet.Script, 'e') => 0x212F,
        (LatexMathAlphabet.Script, 'g') => 0x210A,
        (LatexMathAlphabet.Script, 'o') => 0x2134,
        (LatexMathAlphabet.Fraktur, 'C') => 0x212D,
        (LatexMathAlphabet.Fraktur, 'H') => 0x210C,
        (LatexMathAlphabet.Fraktur, 'I') => 0x2111,
        (LatexMathAlphabet.Fraktur, 'R') => 0x211C,
        (LatexMathAlphabet.Fraktur, 'Z') => 0x2128,
        (LatexMathAlphabet.DoubleStruck, 'C') => 0x2102,
        (LatexMathAlphabet.DoubleStruck, 'H') => 0x210D,
        (LatexMathAlphabet.DoubleStruck, 'N') => 0x2115,
        (LatexMathAlphabet.DoubleStruck, 'P') => 0x2119,
        (LatexMathAlphabet.DoubleStruck, 'Q') => 0x211A,
        (LatexMathAlphabet.DoubleStruck, 'R') => 0x211D,
        (LatexMathAlphabet.DoubleStruck, 'Z') => 0x2124,
        _ => 0,
    };
}
