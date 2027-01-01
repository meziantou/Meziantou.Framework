using System.Buffers;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>Decodes the escape sequences of the <c>$'...'</c> strings of bash and zsh.</summary>
internal static class AnsiCString
{
    /// <summary>The <c>\C-</c> and <c>\M-</c> prefixes of zsh, which change the byte that follows them.</summary>
    [Flags]
    private enum Modifiers
    {
        None = 0,
        Control = 1,
        Meta = 2,

        /// <summary><c>\M-</c> after <c>\C-</c>, which is applied first: <c>\C-\M-?</c> is not <c>\M-\C-?</c>.</summary>
        MetaBeforeControl = 4,
    }

    /// <summary>Returns the value of the string whose content starts at <paramref name="position"/>.</summary>
    /// <param name="text">The text holding the string.</param>
    /// <param name="position">The position after the opening quote.</param>
    /// <param name="isZsh">
    /// Whether the escapes are the ones of zsh, where a NUL character does not end the value, instead of the ones of bash.
    /// </param>
    /// <param name="end">The position of the closing quote, or the end of the text.</param>
    public static string Decode(string text, int position, bool isZsh, out int end)
    {
        var value = new StringBuilder();

        // `\x` and octal escapes are bytes, so several of them can encode one character.
        var bytes = new List<byte>();
        var modifiers = Modifiers.None;
        while (position < text.Length && text[position] != '\'')
        {
            var isEscape = text[position] == '\\' && position + 1 < text.Length;
            if (isEscape && isZsh && text[position + 1] is 'C' or 'M')
            {
                modifiers = AddModifier(modifiers, text[position + 1]);
                position += position + 2 < text.Length && text[position + 2] == '-' ? 3 : 2;
                continue;
            }

            if (isEscape && TryReadByte(text, isZsh, ref position, out var octet))
            {
                bytes.Add(Apply(modifiers, octet));
                modifiers = Modifiers.None;
                continue;
            }

            // zsh keeps the modifiers in front of a code point for what follows it.
            if (modifiers is not Modifiers.None && !(isEscape && text[position + 1] is 'u' or 'U'))
            {
                var character = new StringBuilder();
                position = isEscape ? AppendEscape(text, position + 1, isZsh, character) : AppendCharacter(text, position, character);
                var encodedCharacter = Encoding.UTF8.GetBytes(character.ToString());
                encodedCharacter[0] = Apply(modifiers, encodedCharacter[0]);
                bytes.AddRange(encodedCharacter);
                modifiers = Modifiers.None;
                continue;
            }

            FlushBytes(value, bytes);
            position = isEscape ? AppendEscape(text, position + 1, isZsh, value) : AppendCharacter(text, position, value);
        }

        FlushBytes(value, bytes);
        end = position;

        var result = value.ToString();
        if (!isZsh && result.IndexOf('\0', StringComparison.Ordinal) is >= 0 and var nullPosition)
            return result[..nullPosition];

        return result;
    }

    private static Modifiers AddModifier(Modifiers modifiers, char modifier)
    {
        if (modifier == 'C')
            return modifiers | Modifiers.Control;

        return (modifiers & Modifiers.Control) | (modifiers.HasFlag(Modifiers.Control) ? Modifiers.MetaBeforeControl : Modifiers.Meta);
    }

    private static byte Apply(Modifiers modifiers, byte value)
    {
        if (modifiers.HasFlag(Modifiers.MetaBeforeControl))
        {
            value |= 0x80;
        }

        if (modifiers.HasFlag(Modifiers.Control))
        {
            value = value == (byte)'?' ? (byte)0x7F : (byte)(value & 0x9F);
        }

        if (modifiers.HasFlag(Modifiers.Meta))
        {
            value |= 0x80;
        }

        return value;
    }

    private static bool TryReadByte(string text, bool isZsh, ref int position, out byte value)
    {
        var scan = position + 1;
        uint result;
        if (text[scan] == 'x' && isZsh)
        {
            scan++;
            result = ReadZshHexadecimalByte(text, ref scan);
        }
        else if (text[scan] == 'x')
        {
            // `\x{...}` takes any number of digits, and keeps the last two.
            var hasBraces = scan + 1 < text.Length && text[scan + 1] == '{';
            scan += hasBraces ? 2 : 1;
            var digitStart = scan;
            result = ReadNumber(text, ref scan, radix: 16, hasBraces ? int.MaxValue : 2);
            if (scan == digitStart)
            {
                value = 0;
                return false;
            }

            if (hasBraces && scan < text.Length && text[scan] == '}')
            {
                scan++;
            }
        }
        else if (text[scan] is >= '0' and <= '7')
        {
            result = ReadNumber(text, ref scan, radix: 8, maxDigits: 3);
        }
        else
        {
            value = 0;
            return false;
        }

        position = scan;
        value = (byte)(result & 0xFF);

        return true;
    }

    /// <summary>
    /// Reads the two characters after <c>\x</c> the way zsh does, as the C function <c>strtol</c> reads a number: blanks and
    /// a sign can come first, and there can be no digit at all.
    /// </summary>
    private static uint ReadZshHexadecimalByte(string text, ref int position)
    {
        var end = Math.Min(position + 2, text.Length);
        while (position < end && text[position] is ' ' or '\t')
        {
            position++;
        }

        var isNegative = position < end && text[position] == '-';
        if (isNegative || (position < end && text[position] == '+'))
        {
            position++;
        }

        var result = ReadNumber(text, ref position, radix: 16, maxDigits: end - position);

        return isNegative ? unchecked(0u - result) : result;
    }

    /// <summary>Appends the character at <paramref name="position"/>, and returns the position after it.</summary>
    private static int AppendCharacter(string text, int position, StringBuilder value)
    {
        var length = char.IsSurrogatePair(text, position) ? 2 : 1;
        value.Append(text, position, length);

        return position + length;
    }

    /// <summary>Appends the characters named by the escape whose letter is at <paramref name="position"/>, and returns the position after it.</summary>
    private static int AppendEscape(string text, int position, bool isZsh, StringBuilder value)
    {
        var escape = text[position];
        position++;

        switch (escape)
        {
            case 'a': value.Append('\a'); break;
            case 'b': value.Append('\b'); break;
            case 'e' or 'E': value.Append('\u001b'); break;
            case 'f': value.Append('\f'); break;
            case 'n': value.Append('\n'); break;
            case 'r': value.Append('\r'); break;
            case 't': value.Append('\t'); break;
            case 'v': value.Append('\v'); break;
            case '\\' or '\'' or '"' or '?': value.Append(escape); break;

            // `\cx` is the control character of `x`, and the backslash of `\c\\` is itself quoted.
            case 'c' when !isZsh && position < text.Length && text[position] != '\'':
                var control = text[position];
                position++;
                if (control == '\\' && position < text.Length && text[position] == '\\')
                {
                    position++;
                }

                value.Append(control == '?' ? '\u007f' : (char)(char.ToUpperInvariant(control) & 0x1F));
                break;

            // Without a digit, zsh reads the code point 0.
            case 'u' or 'U' when isZsh || (position < text.Length && GetDigitValue(text[position], radix: 16) >= 0):
                AppendCodePoint(value, ReadNumber(text, ref position, radix: 16, maxDigits: escape == 'u' ? 4 : 8));
                break;

            default:
                if (isZsh)
                    return AppendCharacter(text, position - 1, value);

                // An unknown escape keeps both characters, as bash does.
                value.Append('\\').Append(escape);
                break;
        }

        return position;
    }

    private static void AppendCodePoint(StringBuilder value, uint codePoint)
    {
        if (codePoint <= char.MaxValue)
        {
            // A surrogate is not a character of its own, but two of them can form one, as in `\ud83d\ude00`.
            value.Append((char)codePoint);
        }
        else
        {
            value.Append(Rune.TryCreate(codePoint, out var rune) ? rune.ToString() : "\uFFFD");
        }
    }

    private static uint ReadNumber(string text, ref int position, uint radix, int maxDigits)
    {
        var result = 0u;
        for (var digits = 0; digits < maxDigits && position < text.Length; digits++)
        {
            var digit = GetDigitValue(text[position], radix);
            if (digit < 0)
                break;

            result = unchecked((result * radix) + (uint)digit);
            position++;
        }

        return result;
    }

    private static int GetDigitValue(char value, uint radix)
    {
        var digit = value switch
        {
            >= '0' and <= '9' => value - '0',
            >= 'a' and <= 'f' => value - 'a' + 10,
            >= 'A' and <= 'F' => value - 'A' + 10,
            _ => -1,
        };

        return digit < radix ? digit : -1;
    }

    /// <summary>Appends the characters that the bytes encode in UTF-8, or the bytes themselves where they encode none.</summary>
    private static void FlushBytes(StringBuilder value, List<byte> bytes)
    {
        Span<char> characters = stackalloc char[2];
        var remaining = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bytes);
        while (remaining.Length > 0)
        {
            if (Rune.DecodeFromUtf8(remaining, out var rune, out var length) is OperationStatus.Done)
            {
                value.Append(characters[..rune.EncodeToUtf16(characters)]);
                remaining = remaining[length..];
            }
            else
            {
                value.Append((char)remaining[0]);
                remaining = remaining[1..];
            }
        }

        bytes.Clear();
    }
}
