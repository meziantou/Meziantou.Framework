using System.Globalization;
using System.Text;

namespace Meziantou.Framework;

/// <summary>Writes bytes and strings as C# expressions. The two formats of the bytes have the same value, so the format only changes how the code reads.</summary>
/// <remarks>The MSBuild task of Meziantou.Framework.EmbeddedConstantsGenerator targets .NET Standard 2.0 without System.Memory, so this file does not use spans.</remarks>
internal static class CSharpByteLiteral
{
    // Analyzers visit a concatenation recursively: one of a thousand literals overflows their stack
    private const int MaxLiteralCount = 128;

    private static readonly UTF8Encoding Utf8NoBomThrowOnInvalidBytes = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Appends the bytes on the lines that follow the <c>=&gt;</c> of a property. The new lines are <c>\n</c>, and the code needs C# 12.</summary>
    /// <param name="sb">The code. It ends with <c>=&gt;</c>, and the caller appends the semicolon.</param>
    /// <param name="bytes">The bytes.</param>
    /// <param name="indentation">The indentation of the expression.</param>
    /// <param name="bytesPerLine">The number of bytes of each line. The lines of a long text are longer, to limit the number of literals.</param>
    /// <param name="detectText"><see langword="true"/> to write a UTF-8 string literal when the bytes look like a text, and a collection expression otherwise; <see langword="false"/> to always write a collection expression, for the tables of numbers: some of them look like a text.</param>
    public static void AppendExpression(StringBuilder sb, byte[] bytes, string indentation, int bytesPerLine, bool detectText)
    {
        if (bytes.Length == 0)
        {
            sb.Append(" []");
        }
        else if (detectText && TryDecodeUtf8(bytes, out var text) && IsMostlyPrintable(text))
        {
            // A line can be 3 bytes shorter than the limit, when the next character does not fit
            while (bytes.Length / Math.Max(1, bytesPerLine - 3) >= MaxLiteralCount)
            {
                bytesPerLine *= 2;
            }

            AppendUtf8Lines(sb, text, indentation, bytesPerLine);
        }
        else
        {
            AppendCollectionExpression(sb, bytes, indentation, bytesPerLine);
        }
    }

    /// <summary>Decodes the bytes when they are valid UTF-8, which is what a UTF-8 string literal can represent. A byte order mark is kept.</summary>
    public static bool TryDecodeUtf8(byte[] bytes, [NotNullWhen(true)] out string? text)
    {
        try
        {
            text = Utf8NoBomThrowOnInvalidBytes.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = null;
            return false;
        }
    }

    /// <summary>Appends a regular string literal, on a single line.</summary>
    public static void AppendStringLiteral(StringBuilder sb, string value)
    {
        sb.Append('"');
        foreach (var ch in value)
        {
            AppendEscapedCharacter(sb, ch);
        }

        sb.Append('"');
    }

    // A text can have a few control characters, such as line feeds or the length of each string. The numbers of a table are
    // mostly control characters, whose escape sequences are longer than the numbers.
    private static bool IsMostlyPrintable(string text)
    {
        var controlCount = 0;
        foreach (var ch in text)
        {
            if (char.IsControl(ch))
            {
                controlCount++;
            }
        }

        return controlCount <= text.Length / 4;
    }

    // One literal per line, so that a change of the data only changes some lines. The compiler concatenates them.
    private static void AppendUtf8Lines(StringBuilder sb, string text, string indentation, int bytesPerLine)
    {
        sb.Append('\n').Append(indentation).Append('"');
        var lineLength = 0;
        for (var i = 0; i < text.Length; i++)
        {
            // The text is valid, so a high surrogate always has a low surrogate. A literal cannot have only one of them.
            var isSurrogatePair = char.IsHighSurrogate(text[i]);
            var length = isSurrogatePair ? 4 : text[i] < 0x80 ? 1 : text[i] < 0x800 ? 2 : 3;
            if (lineLength > 0 && lineLength + length > bytesPerLine)
            {
                sb.Append("\"u8 +\n").Append(indentation).Append('"');
                lineLength = 0;
            }

            AppendEscapedCharacter(sb, text[i]);
            if (isSurrogatePair)
            {
                i++;
                AppendEscapedCharacter(sb, text[i]);
            }

            lineLength += length;
        }

        sb.Append("\"u8");
    }

    private static void AppendCollectionExpression(StringBuilder sb, byte[] bytes, string indentation, int bytesPerLine)
    {
        sb.Append('\n').Append(indentation).Append("[\n");
        for (var i = 0; i < bytes.Length; i++)
        {
            if (i % bytesPerLine == 0)
            {
                sb.Append(indentation).Append("    ");
            }

            sb.Append("0x").Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(i % bytesPerLine == bytesPerLine - 1 || i == bytes.Length - 1 ? '\n' : ' ');
        }

        sb.Append(indentation).Append(']');
    }

    private static void AppendEscapedCharacter(StringBuilder sb, char ch)
    {
        switch (ch)
        {
            case '\\':
                sb.Append(@"\\");
                break;
            case '"':
                sb.Append("\\\"");
                break;
            case '\0':
                sb.Append(@"\0");
                break;
            case '\a':
                sb.Append(@"\a");
                break;
            case '\b':
                sb.Append(@"\b");
                break;
            case '\f':
                sb.Append(@"\f");
                break;
            case '\n':
                sb.Append(@"\n");
                break;
            case '\r':
                sb.Append(@"\r");
                break;
            case '\t':
                sb.Append(@"\t");
                break;
            case '\v':
                sb.Append(@"\v");
                break;
            default:
                // The byte order mark is invisible, and the first character of the bytes of many files
                if (char.IsControl(ch) || ch is '\uFEFF' || char.GetUnicodeCategory(ch) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                {
                    AppendUnicodeEscapeSequence(sb, ch);
                }
                else
                {
                    sb.Append(ch);
                }

                break;
        }
    }

    private static void AppendUnicodeEscapeSequence(StringBuilder sb, char ch)
    {
        const string HexDigits = "0123456789ABCDEF";
        sb.Append(@"\u").Append(HexDigits[ch >> 12]).Append(HexDigits[(ch >> 8) & 0xF]).Append(HexDigits[(ch >> 4) & 0xF]).Append(HexDigits[ch & 0xF]);
    }
}
