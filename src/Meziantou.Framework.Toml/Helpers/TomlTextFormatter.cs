using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace Meziantou.Framework.Toml.Helpers;

// Writes TOML keys and values as UTF-8. The output is TOML 1.0, unless hexadecimal escapes are allowed.
internal static class TomlTextFormatter
{
    // The characters of a basic string that are escaped: the control characters (C0, DEL and C1), the quote and the backslash
    private static readonly SearchValues<char> BasicEscapedChars = SearchValues.Create(CreateEscapedChars(includeNewLineAndTab: true));
    private static readonly SearchValues<char> MultilineBasicEscapedChars = SearchValues.Create(CreateEscapedChars(includeNewLineAndTab: false));

    // The same characters without C1, for an ASCII value: a set of ASCII characters is searched with vectorized instructions
    private static readonly SearchValues<char> BasicEscapedAsciiChars = SearchValues.Create(CreateEscapedChars(includeNewLineAndTab: true, includeC1: false));
    private static readonly SearchValues<char> MultilineBasicEscapedAsciiChars = SearchValues.Create(CreateEscapedChars(includeNewLineAndTab: false, includeC1: false));

    // The same characters in UTF-8: a C1 control character is 0xC2 followed by a byte from 0x80 to 0x9F
    private static readonly SearchValues<byte> BasicEscapedBytes = SearchValues.Create([.. Encoding.ASCII.GetBytes(CreateEscapedChars(includeNewLineAndTab: true, includeC1: false)), 0xC2]);
    private static readonly SearchValues<byte> MultilineBasicEscapedBytes = SearchValues.Create([.. Encoding.ASCII.GetBytes(CreateEscapedChars(includeNewLineAndTab: false, includeC1: false)), 0xC2]);

    private static readonly SearchValues<char> BareKeyChars = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-");
    private static readonly SearchValues<byte> BareKeyBytes = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-"u8);

    // The control characters a comment cannot contain: all of them but tab
    private static readonly SearchValues<char> InvalidCommentChars = SearchValues.Create(CreateInvalidCommentChars());

    private static string CreateEscapedChars(bool includeNewLineAndTab, bool includeC1 = true)
    {
        var builder = new StringBuilder();
        for (var c = 0; c < 0x20; c++)
        {
            if (!includeNewLineAndTab && c is '\n' or '\t')
            {
                continue;
            }

            builder.Append((char)c);
        }

        for (var c = 0x7F; c <= (includeC1 ? 0x9F : 0x7F); c++)
        {
            builder.Append((char)c);
        }

        builder.Append('"').Append('\\');
        return builder.ToString();
    }

    private static string CreateInvalidCommentChars()
    {
        var builder = new StringBuilder();
        for (var c = 0; c < 0x20; c++)
        {
            if (c != '\t')
            {
                builder.Append((char)c);
            }
        }

        builder.Append('\u007F');
        return builder.ToString();
    }

    public static bool IsBareKey(ReadOnlySpan<char> key) => !key.IsEmpty && !key.ContainsAnyExcept(BareKeyChars);

    public static bool IsBareKey(ReadOnlySpan<byte> utf8Key) => !utf8Key.IsEmpty && !utf8Key.ContainsAnyExcept(BareKeyBytes);

    public static void WriteKey(TomlOutputBuffer output, ReadOnlySpan<char> key, bool allowHexEscapes)
    {
        if (IsBareKey(key))
        {
            WriteAscii(output, key);
            return;
        }

        output.Write((byte)'"');
        WriteEscapedBasicContent(output, key, multiline: false, allowHexEscapes, "key");
        output.Write((byte)'"');
    }

    public static void WriteKey(TomlOutputBuffer output, ReadOnlySpan<byte> utf8Key, bool allowHexEscapes)
    {
        if (IsBareKey(utf8Key))
        {
            output.Write(utf8Key);
            return;
        }

        output.Write((byte)'"');
        WriteEscapedBasicContent(output, utf8Key, multiline: false, allowHexEscapes);
        output.Write((byte)'"');
    }

    private static void WriteAscii(TomlOutputBuffer output, ReadOnlySpan<char> text)
    {
        var span = output.GetSpan(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            span[i] = (byte)text[i];
        }

        output.Advance(text.Length);
    }

    public static void WriteString(TomlOutputBuffer output, ReadOnlySpan<char> value, TomlStringStyle style, ReadOnlySpan<byte> newLine, bool allowHexEscapes)
    {
        switch (style)
        {
            // TOML trims a newline right after the opening delimiter, so one is always written to keep a leading newline
            case TomlStringStyle.MultilineBasic:
                output.Write("\"\"\""u8);
                output.Write(newLine);
                WriteEscapedBasicContent(output, value, multiline: true, allowHexEscapes, "string");
                output.Write("\"\"\""u8);
                return;
            case TomlStringStyle.Literal when IsSafeLiteral(value):
                output.Write((byte)'\'');
                WriteUtf8(output, value, "string");
                output.Write((byte)'\'');
                return;
            case TomlStringStyle.MultilineLiteral when IsSafeMultilineLiteral(value):
                output.Write("'''"u8);
                output.Write(newLine);
                WriteUtf8(output, value, "string");
                output.Write("'''"u8);
                return;
        }

        output.Write((byte)'"');
        WriteEscapedBasicContent(output, value, multiline: false, allowHexEscapes, "string");
        output.Write((byte)'"');
    }

    public static void WriteString(TomlOutputBuffer output, ReadOnlySpan<byte> utf8Value, TomlStringStyle style, ReadOnlySpan<byte> newLine, bool allowHexEscapes)
    {
        switch (style)
        {
            case TomlStringStyle.MultilineBasic:
                output.Write("\"\"\""u8);
                output.Write(newLine);
                WriteEscapedBasicContent(output, utf8Value, multiline: true, allowHexEscapes);
                output.Write("\"\"\""u8);
                return;
            case TomlStringStyle.Literal when IsSafeLiteral(utf8Value):
                output.Write((byte)'\'');
                output.Write(utf8Value);
                output.Write((byte)'\'');
                return;
            case TomlStringStyle.MultilineLiteral when IsSafeMultilineLiteral(utf8Value):
                output.Write("'''"u8);
                output.Write(newLine);
                output.Write(utf8Value);
                output.Write("'''"u8);
                return;
        }

        output.Write((byte)'"');
        WriteEscapedBasicContent(output, utf8Value, multiline: false, allowHexEscapes);
        output.Write((byte)'"');
    }

    public static bool IsSafeLiteral(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (char.IsControl(c) || c == '\'')
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsSafeMultilineLiteral(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            // A LF is permitted. A CR cannot be escaped in a literal string, and a parser can read a raw CR LF as LF.
            if (c == '\n')
            {
                continue;
            }

            if (char.IsControl(c))
            {
                return false;
            }

            // Sequence of 3 or more ' are not permitted
            if (c == '\'' && i + 2 < text.Length && text[i + 1] == '\'' && text[i + 2] == '\'')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSafeLiteral(ReadOnlySpan<byte> utf8)
    {
        if (!utf8.ContainsAnyInRange((byte)0x80, (byte)0xFF))
        {
            foreach (var b in utf8)
            {
                if (b < 0x20 || b == 0x7F || b == '\'')
                {
                    return false;
                }
            }

            return true;
        }

        return IsSafeLiteral(Encoding.UTF8.GetString(utf8));
    }

    private static bool IsSafeMultilineLiteral(ReadOnlySpan<byte> utf8) => IsSafeMultilineLiteral(Encoding.UTF8.GetString(utf8));

    public static bool RequiresEscaping(ReadOnlySpan<char> value) => value.ContainsAny(BasicEscapedChars);

    // Writes text as UTF-8, rejecting the unpaired surrogates that UTF-8 cannot represent
    public static void WriteUtf8(TomlOutputBuffer output, ReadOnlySpan<char> text, string kind)
    {
        if (text.IsEmpty)
        {
            return;
        }

        var span = output.GetSpan(text.Length * 3);
        var status = Utf8.FromUtf16(text, span, out var read, out var written, replaceInvalidSequences: false);
        if (status != OperationStatus.Done)
        {
            throw CreateUnpairedSurrogateException(text, read, kind);
        }

        output.Advance(written);
    }

    public static TomlException CreateUnpairedSurrogateException(ReadOnlySpan<char> text, int index, string kind)
    {
        return new TomlException($"The {kind} contains an unpaired surrogate (U+{(int)text[index]:X4}) at index {index}, which TOML cannot represent.");
    }

    public static void WriteEscapedBasicContent(TomlOutputBuffer output, ReadOnlySpan<char> value, bool multiline, bool allowHexEscapes, string kind)
    {
        var escaped = Ascii.IsValid(value)
            ? (multiline ? MultilineBasicEscapedAsciiChars : BasicEscapedAsciiChars)
            : (multiline ? MultilineBasicEscapedChars : BasicEscapedChars);
        var offset = 0;
        while (true)
        {
            var remaining = value[offset..];
            var index = remaining.IndexOfAny(escaped);
            if (index < 0)
            {
                WriteUtf8Run(output, value, offset, remaining.Length, kind);
                return;
            }

            WriteUtf8Run(output, value, offset, index, kind);
            WriteEscape(output, remaining[index], allowHexEscapes);
            offset += index + 1;
        }
    }

    private static void WriteUtf8Run(TomlOutputBuffer output, ReadOnlySpan<char> value, int offset, int length, string kind)
    {
        if (length == 0)
        {
            return;
        }

        var span = output.GetSpan(length * 3);
        var status = Utf8.FromUtf16(value.Slice(offset, length), span, out var read, out var written, replaceInvalidSequences: false);
        if (status != OperationStatus.Done)
        {
            throw CreateUnpairedSurrogateException(value, offset + read, kind);
        }

        output.Advance(written);
    }

    private static void WriteEscapedBasicContent(TomlOutputBuffer output, ReadOnlySpan<byte> utf8, bool multiline, bool allowHexEscapes)
    {
        var escaped = multiline ? MultilineBasicEscapedBytes : BasicEscapedBytes;
        var written = 0;
        var offset = 0;
        while (true)
        {
            var index = utf8[offset..].IndexOfAny(escaped);
            if (index < 0)
            {
                output.Write(utf8[written..]);
                return;
            }

            offset += index;
            var value = utf8[offset];
            var length = 1;
            if (value == 0xC2)
            {
                // The start of a C1 control character, or of a character that is not escaped, such as U+00A9
                if (offset + 1 >= utf8.Length || utf8[offset + 1] is < 0x80 or > 0x9F)
                {
                    offset++;
                    continue;
                }

                value = utf8[offset + 1];
                length = 2;
            }

            output.Write(utf8[written..offset]);
            WriteEscape(output, (char)value, allowHexEscapes);
            offset += length;
            written = offset;
        }
    }

    private static void WriteEscape(TomlOutputBuffer output, char c, bool allowHexEscapes)
    {
        switch (c)
        {
            case '\b':
                output.Write("\\b"u8);
                return;
            case '\t':
                output.Write("\\t"u8);
                return;
            case '\n':
                output.Write("\\n"u8);
                return;
            case '\f':
                output.Write("\\f"u8);
                return;
            case '\r':
                output.Write("\\r"u8);
                return;
            case '"':
                output.Write("\\\""u8);
                return;
            case '\\':
                output.Write("\\\\"u8);
                return;
            case '\u001B' when allowHexEscapes:
                output.Write("\\e"u8);
                return;
            case <= 'ÿ' when allowHexEscapes:
            {
                var span = output.GetSpan(4);
                span[0] = (byte)'\\';
                span[1] = (byte)'x';
                span[2] = HexDigit(c >> 4);
                span[3] = HexDigit(c & 0xF);
                output.Advance(4);
                return;
            }

            default:
            {
                var span = output.GetSpan(6);
                span[0] = (byte)'\\';
                span[1] = (byte)'u';
                span[2] = HexDigit((c >> 12) & 0xF);
                span[3] = HexDigit((c >> 8) & 0xF);
                span[4] = HexDigit((c >> 4) & 0xF);
                span[5] = HexDigit(c & 0xF);
                output.Advance(6);
                return;
            }
        }
    }

    private static byte HexDigit(int value) => (byte)(value < 10 ? '0' + value : 'A' + (value - 10));

    public static void WriteBoolean(TomlOutputBuffer output, bool value) => output.Write(value ? "true"u8 : "false"u8);

    // TOML has no negative hexadecimal, octal or binary integers, so a negative value is written in decimal
    public static void WriteInteger(TomlOutputBuffer output, long value, TomlIntegerFormat format = TomlIntegerFormat.Decimal)
    {
        if (value < 0 || format == TomlIntegerFormat.Decimal)
        {
            var span = output.GetSpan(20);
            Utf8Formatter.TryFormat(value, span, out var written);
            output.Advance(written);
            return;
        }

        var (prefix, shift) = format switch
        {
            TomlIntegerFormat.Hexadecimal => ((byte)'x', 4),
            TomlIntegerFormat.Octal => ((byte)'o', 3),
            _ => ((byte)'b', 1),
        };

        Span<byte> digits = stackalloc byte[64];
        var count = 0;
        var mask = (1L << shift) - 1;
        var remaining = (ulong)value;
        do
        {
            var digit = (int)((long)remaining & mask);
            digits[63 - count] = (byte)(digit < 10 ? '0' + digit : 'a' + (digit - 10));
            count++;
            remaining >>= shift;
        }
        while (remaining != 0);

        output.Write((byte)'0');
        output.Write(prefix);
        output.Write(digits[(64 - count)..]);
    }

    public static void WriteDouble(TomlOutputBuffer output, double value)
    {
        if (double.IsNaN(value))
        {
            output.Write("nan"u8);
            return;
        }

        if (double.IsPositiveInfinity(value))
        {
            output.Write("+inf"u8);
            return;
        }

        if (double.IsNegativeInfinity(value))
        {
            output.Write("-inf"u8);
            return;
        }

        Span<byte> buffer = stackalloc byte[64];
        WriteFloatWithDecimalPoint(output, buffer[..FormatDouble(value, buffer)]);
    }

    /// <summary>Writes the shortest text that reads back as the same finite value, and returns its length.</summary>
    /// <param name="value">The finite value to write.</param>
    /// <param name="destination">The buffer that receives the text: 64 bytes are enough for any value.</param>
    public static int FormatDouble(double value, Span<byte> destination)
    {
        value.TryFormat(destination, out var written, "R", CultureInfo.InvariantCulture);

#if !NET11_0_OR_GREATER
        // .NET 10 writes one digit too few for 2^-25 and 2^-958. Only a power of two can be affected: the doubles below it are closer than the ones
        // above it. A text of at most 15 characters is always exact, so the common values (1.0, 0.5, ...) are not parsed.
        const long MantissaMask = (1L << 52) - 1;
        if (written > 15 && (BitConverter.DoubleToInt64Bits(value) & MantissaMask) is 0 &&
            double.Parse(destination[..written], NumberStyles.Float, CultureInfo.InvariantCulture) != value)
        {
            value.TryFormat(destination, out written, "G17", CultureInfo.InvariantCulture);
        }
#endif

        return written;
    }

    public static void WriteSingle(TomlOutputBuffer output, float value)
    {
        if (float.IsNaN(value))
        {
            output.Write("nan"u8);
            return;
        }

        if (float.IsPositiveInfinity(value))
        {
            output.Write("+inf"u8);
            return;
        }

        if (float.IsNegativeInfinity(value))
        {
            output.Write("-inf"u8);
            return;
        }

        Span<byte> buffer = stackalloc byte[64];
        value.TryFormat(buffer, out var written, "R", CultureInfo.InvariantCulture);
        WriteFloatWithDecimalPoint(output, buffer[..written]);
    }

    // TOML has no decimal type: a decimal is written as a float, with all its digits
    public static void WriteDecimal(TomlOutputBuffer output, decimal value)
    {
        Span<byte> buffer = stackalloc byte[64];
        value.TryFormat(buffer, out var written, "G", CultureInfo.InvariantCulture);
        WriteFloatWithDecimalPoint(output, buffer[..written]);
    }

    public static void WriteFloatWithDecimalPoint(TomlOutputBuffer output, ReadOnlySpan<byte> text)
    {
        output.Write(text);
        if (text.IndexOfAny((byte)'.', (byte)'e', (byte)'E') < 0)
        {
            output.Write(".0"u8);
        }
    }

    public static void WriteFloatWithDecimalPoint(TomlOutputBuffer output, ReadOnlySpan<char> text)
    {
        WriteUtf8(output, text, "float");
        if (text.IndexOfAny('.', 'e', 'E') < 0)
        {
            output.Write(".0"u8);
        }
    }

    public static void WriteDateTime(TomlOutputBuffer output, TomlDateTime value)
    {
        // DateTimeOffset stores 7 fractional digits
        var precision = Math.Clamp(value.SecondPrecision, 0, 7);
        var span = output.GetSpan(40);
        int written;
        switch (value.Kind)
        {
            case TomlDateTimeKind.LocalDate:
                written = WriteDate(span, value.DateTime.DateTime);
                break;
            case TomlDateTimeKind.LocalTime:
                written = WriteTime(span, value.DateTime.DateTime, precision);
                break;
            case TomlDateTimeKind.LocalDateTime:
            {
                var dateTime = value.DateTime.DateTime;
                written = WriteDate(span, dateTime);
                span[written++] = (byte)'T';
                written += WriteTime(span[written..], dateTime, precision);
                break;
            }

            case TomlDateTimeKind.OffsetDateTimeByNumber:
            {
                var dateTime = value.DateTime.DateTime;
                written = WriteDate(span, dateTime);
                span[written++] = (byte)'T';
                written += WriteTime(span[written..], dateTime, precision);
                var offset = value.DateTime.Offset;
                span[written++] = offset < TimeSpan.Zero ? (byte)'-' : (byte)'+';
                var totalMinutes = (int)Math.Abs(offset.TotalMinutes);
                written += WriteTwoDigits(span[written..], totalMinutes / 60);
                span[written++] = (byte)':';
                written += WriteTwoDigits(span[written..], totalMinutes % 60);
                break;
            }

            default:
            {
                var dateTime = value.DateTime.UtcDateTime;
                written = WriteDate(span, dateTime);
                span[written++] = (byte)'T';
                written += WriteTime(span[written..], dateTime, precision);
                span[written++] = (byte)'Z';
                break;
            }
        }

        output.Advance(written);
    }

    private static int WriteDate(Span<byte> span, DateTime value)
    {
        var year = value.Year;
        span[0] = (byte)('0' + (year / 1000));
        span[1] = (byte)('0' + (year / 100 % 10));
        span[2] = (byte)('0' + (year / 10 % 10));
        span[3] = (byte)('0' + (year % 10));
        span[4] = (byte)'-';
        WriteTwoDigits(span[5..], value.Month);
        span[7] = (byte)'-';
        WriteTwoDigits(span[8..], value.Day);
        return 10;
    }

    private static int WriteTime(Span<byte> span, DateTime value, int precision)
    {
        WriteTwoDigits(span, value.Hour);
        span[2] = (byte)':';
        WriteTwoDigits(span[3..], value.Minute);
        span[5] = (byte)':';
        WriteTwoDigits(span[6..], value.Second);
        if (precision == 0)
        {
            return 8;
        }

        span[8] = (byte)'.';
        var fraction = (int)(value.Ticks % TimeSpan.TicksPerSecond);
        for (var i = 6; i >= 0; i--)
        {
            var digit = fraction % 10;
            fraction /= 10;
            if (i < precision)
            {
                span[9 + i] = (byte)('0' + digit);
            }
        }

        return 9 + precision;
    }

    private static int WriteTwoDigits(Span<byte> span, int value)
    {
        span[0] = (byte)('0' + (value / 10));
        span[1] = (byte)('0' + (value % 10));
        return 2;
    }

    public static bool IsValidCommentText(ReadOnlySpan<char> text)
    {
        return !text.ContainsAny(InvalidCommentChars) && CharHelperIndexOfUnpairedSurrogate(text) < 0;
    }

    private static int CharHelperIndexOfUnpairedSurrogate(ReadOnlySpan<char> text) => Text.CharHelper.IndexOfUnpairedSurrogate(text);
}
