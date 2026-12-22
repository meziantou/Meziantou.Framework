using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Language.Regex.Internals;

/// <summary>Reads the strings of a JavaScript <c>\q{…}</c> disjunction.</summary>
internal static class JavaScriptClassString
{
    /// <summary>Splits <paramref name="text"/>, the text between the braces, at its bars, and decodes the escapes.</summary>
    /// <remarks>
    /// An escaped bar does not separate anything, and a disjunction without bars is one string, which may be empty. The parser
    /// reports the escapes that are not valid; here they stand for the character after the backslash.
    /// </remarks>
    public static ImmutableArray<string> Split(string text)
    {
        var strings = ImmutableArray.CreateBuilder<string>();
        var current = new StringBuilder();
        var index = 0;
        while (index < text.Length)
        {
            var ch = text[index++];
            if (ch == '|')
            {
                strings.Add(current.ToString());
                current.Clear();
            }
            else if (ch == '\\' && index < text.Length)
            {
                AppendEscape(text, ref index, current);
            }
            else
            {
                current.Append(ch);
            }
        }

        strings.Add(current.ToString());

        return strings.ToImmutable();
    }

    /// <summary>Appends the character that an escape stands for.</summary>
    /// <param name="text">The text that contains the escape.</param>
    /// <param name="index">The position after the backslash, updated to the position after the escape.</param>
    /// <param name="result">Where the character is added.</param>
    private static void AppendEscape(string text, ref int index, StringBuilder result)
    {
        var ch = text[index++];
        switch (ch)
        {
            case 'b':
                result.Append('\b');
                return;

            case 'f':
                result.Append('\f');
                return;

            case 'n':
                result.Append('\n');
                return;

            case 'r':
                result.Append('\r');
                return;

            case 't':
                result.Append('\t');
                return;

            case 'v':
                result.Append('\v');
                return;

            case '0':
                result.Append('\0');
                return;

            case 'c' when index < text.Length && char.IsAsciiLetter(text[index]):
                result.Append((char)(text[index] % 32));
                index++;
                return;

            case 'x' when TryReadHex(text.AsSpan(index), 2, out var value):
                result.Append((char)value);
                index += 2;
                return;

            // The two escapes of a surrogate pair give the two halves of the character
            case 'u' when TryReadHex(text.AsSpan(index), 4, out var value):
                result.Append((char)value);
                index += 4;
                return;

            case 'u' when index < text.Length && text[index] == '{':
                var end = text.AsSpan(index).IndexOf('}');
                if (end < 0 || !int.TryParse(text.AsSpan(index + 1, end - 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var codePoint) || codePoint is < 0 or > 0x10FFFF)
                    break;

                result.Append(codePoint is >= 0xD800 and <= 0xDFFF ? ((char)codePoint).ToString() : char.ConvertFromUtf32(codePoint));
                index += end + 1;
                return;
        }

        result.Append(ch);
    }

    private static bool TryReadHex(ReadOnlySpan<char> text, int length, out int value)
    {
        value = 0;

        return text.Length >= length && int.TryParse(text[..length], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }
}
