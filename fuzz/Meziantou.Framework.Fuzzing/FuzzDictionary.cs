using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Fuzzing;

/// <summary>
/// Creates the dictionaries of the targets that read bytes (binary formats). The targets that read a text do not need it:
/// the members named by <c>[FuzzDictionary]</c> can return strings, which are written as UTF-8 (<c>"\u00E9"</c> is the two bytes <c>C3 A9</c>).
/// </summary>
public static class FuzzDictionary
{
    /// <summary>Creates tokens with one byte per character (ISO-8859-1): <c>"\u00FF\u00D8"</c> is the two bytes <c>FF D8</c>.</summary>
    /// <exception cref="ArgumentException">A token has a character above <c>U+00FF</c>.</exception>
    public static byte[][] Binary(params ReadOnlySpan<string> tokens)
    {
        var result = new byte[tokens.Length][];
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.AsSpan().IndexOfAnyExceptInRange('\0', '\u00FF') is >= 0 and var index)
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The binary token {FuzzText.Escape(token)} has the character U+{(int)token[index]:X4}, which is not a byte."), nameof(tokens));

            result[i] = Encoding.Latin1.GetBytes(token);
        }

        return result;
    }

    /// <summary>Gets the token of <see cref="Binary"/> that holds bytes: one character per byte.</summary>
    public static string Bytes(params ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);
}
