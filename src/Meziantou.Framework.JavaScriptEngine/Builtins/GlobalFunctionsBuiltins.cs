using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The value properties and the function properties of the global object (https://tc39.es/ecma262/#sec-global-object),
/// and escape/unescape (https://tc39.es/ecma262/#sec-additional-properties-of-the-global-object).
/// </summary>
internal static class GlobalFunctionsBuiltins
{
    private const string UriReservedPlusHash = ";/?:@&=+$,#";

    internal static JsBuiltinFunction CreateIsFinite(JsRealm realm) => realm.CreateBuiltinFunction("isFinite", 1, IsFinite);

    internal static JsBuiltinFunction CreateIsNaN(JsRealm realm) => realm.CreateBuiltinFunction("isNaN", 1, IsNaN);

    internal static JsBuiltinFunction CreateDecodeUri(JsRealm realm) => realm.CreateBuiltinFunction("decodeURI", 1, DecodeUri);

    internal static JsBuiltinFunction CreateDecodeUriComponent(JsRealm realm) => realm.CreateBuiltinFunction("decodeURIComponent", 1, DecodeUriComponent);

    internal static JsBuiltinFunction CreateEncodeUri(JsRealm realm) => realm.CreateBuiltinFunction("encodeURI", 1, EncodeUri);

    internal static JsBuiltinFunction CreateEncodeUriComponent(JsRealm realm) => realm.CreateBuiltinFunction("encodeURIComponent", 1, EncodeUriComponent);

    internal static JsBuiltinFunction CreateEscape(JsRealm realm) => realm.CreateBuiltinFunction("escape", 1, Escape);

    internal static JsBuiltinFunction CreateUnescape(JsRealm realm) => realm.CreateBuiltinFunction("unescape", 1, Unescape);

    private static JsValue IsFinite(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        return double.IsFinite(JsOperations.ToNumber(arguments.Length > 0 ? arguments[0] : default));
    }

    private static JsValue IsNaN(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        return double.IsNaN(JsOperations.ToNumber(arguments.Length > 0 ? arguments[0] : default));
    }

    /// <summary>Creates %parseInt% (Number.parseInt is the same function object).</summary>
    internal static JsBuiltinFunction CreateParseInt(JsRealm realm) => realm.CreateBuiltinFunction("parseInt", 2, ParseInt);

    /// <summary>Creates %parseFloat% (Number.parseFloat is the same function object).</summary>
    internal static JsBuiltinFunction CreateParseFloat(JsRealm realm) => realm.CreateBuiltinFunction("parseFloat", 1, ParseFloat);

    /// <summary>parseInt(string, radix)</summary>
    private static JsValue ParseInt(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var input = JsOperations.ToString(arguments.Length > 0 ? arguments[0] : default);
        var s = TrimLeadingWhiteSpace(input.AsSpan());
        var negative = false;
        if (s.Length > 0 && (s[0] == '-' || s[0] == '+'))
        {
            negative = s[0] == '-';
            s = s[1..];
        }

        var radix = JsOperations.ToInt32(arguments.Length > 1 ? arguments[1] : default);
        var stripPrefix = true;
        if (radix != 0)
        {
            if (radix is < 2 or > 36)
                return double.NaN;

            if (radix != 16)
            {
                stripPrefix = false;
            }
        }
        else
        {
            radix = 10;
        }

        if (stripPrefix && s.Length >= 2 && s[0] == '0' && (s[1] == 'x' || s[1] == 'X'))
        {
            s = s[2..];
            radix = 16;
        }

        // The value is exact while it is less than 2^53: most integers are parsed here
        const ulong MaxExactInteger = 1UL << 53;
        ulong small = 0;
        var end = 0;
        while (end < s.Length && small < MaxExactInteger / 36)
        {
            var digit = NumberParsing.GetDigitValue(s[end]);
            if ((uint)digit >= (uint)radix)
                break;

            small = (small * (uint)radix) + (uint)digit;
            end++;
        }

        if (end == 0)
            return double.NaN;

        double value = small;
        if (small >= MaxExactInteger / 36)
        {
            end += CountDigits(s[end..], radix);
            value = ParseIntegerDigits(s[..end], radix);
        }

        JsEngine.CountCurrentLongWork(end);
        return negative ? -value : value;
    }

    /// <summary>Gets the number of characters at the start of the text that are digits in the radix.</summary>
    private static int CountDigits(ReadOnlySpan<char> text, int radix)
    {
        if (radix <= 10)
        {
            var end = text.IndexOfAnyExceptInRange('0', (char)('0' + radix - 1));
            return end < 0 ? text.Length : end;
        }

        var count = 0;
        var steps = 0;
        while (count < text.Length && (uint)NumberParsing.GetDigitValue(text[count]) < (uint)radix)
        {
            count++;
            JsEngine.CountCurrentStep(ref steps);
        }

        return count;
    }

    /// <summary>The number closest to the integer written with the digits (round half to even).</summary>
    internal static double ParseIntegerDigits(ReadOnlySpan<char> digits, int radix)
    {
        if (radix == 10)
            return NumberParsing.ParseDecimalLiteral(digits);

        return NumberParsing.ParseLargeInteger(digits, radix);
    }

    /// <summary>parseFloat(string)</summary>
    private static JsValue ParseFloat(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var input = JsOperations.ToString(arguments.Length > 0 ? arguments[0] : default);
        return ParseFloat(TrimLeadingWhiteSpace(input.AsSpan()));
    }

    /// <summary>The value of the longest prefix of the string that satisfies StrDecimalLiteral; NaN when there is none.</summary>
    internal static double ParseFloat(ReadOnlySpan<char> s)
    {
        var i = 0;
        var negative = false;
        if (s.Length > 0 && (s[0] == '+' || s[0] == '-'))
        {
            negative = s[0] == '-';
            i++;
        }

        if (s[i..].StartsWith("Infinity", StringComparison.Ordinal))
            return negative ? double.NegativeInfinity : double.PositiveInfinity;

        var integerStart = i;
        i = NumberParsing.SkipDigits(s, i);

        var integerDigits = i - integerStart;
        if (i < s.Length && s[i] == '.')
        {
            var j = NumberParsing.SkipDigits(s, i + 1);
            if (integerDigits > 0 || j > i + 1)
            {
                i = j;
            }
        }

        if (i == integerStart)
            return double.NaN;

        if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
        {
            var j = i + 1;
            if (j < s.Length && (s[j] == '+' || s[j] == '-'))
            {
                j++;
            }

            var exponentStart = j;
            j = NumberParsing.SkipDigits(s, j);
            if (j > exponentStart)
            {
                i = j;
            }
        }

        return NumberParsing.ParseDecimalLiteral(s[..i]);
    }

    private static ReadOnlySpan<char> TrimLeadingWhiteSpace(ReadOnlySpan<char> value)
    {
        var start = 0;
        var steps = 0;
        while (start < value.Length && NumberParsing.IsWhiteSpaceOrLineTerminator(value[start]))
        {
            start++;
            JsEngine.CountCurrentStep(ref steps);
        }

        return value[start..];
    }

    // ------------------------------------------------------------------------------------------------------------------
    // URI handling functions (https://tc39.es/ecma262/#sec-uri-handling-functions)
    // ------------------------------------------------------------------------------------------------------------------

    private static JsValue DecodeUri(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var uriString = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        return CreateUriResult(Decode(uriString, UriReservedPlusHash));
    }

    private static JsValue DecodeUriComponent(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var componentString = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        return CreateUriResult(Decode(componentString, ""));
    }

    private static JsValue EncodeUri(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var uriString = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        return CreateUriResult(Encode(uriString, UriReservedPlusHash));
    }

    private static JsValue EncodeUriComponent(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var componentString = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        return CreateUriResult(Encode(componentString, ""));
    }

    /// <summary>The result of a URI function: the string, or a URIError when it is null.</summary>
    private static JsValue CreateUriResult(JsString? result) => result is null ? ThrowHelper.ReturnError(ErrorType.URIError, "URI malformed") : JsValue.FromJsString(result);

    /// <summary>uriUnreserved: uriAlpha, DecimalDigit and uriMark.</summary>
    private static bool IsUriUnreserved(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '!' or '~' or '*' or '\'' or '(' or ')';

    /// <summary>Encode(string, extraUnescaped): null when the string has a lone surrogate.</summary>
    private static JsString? Encode(JsString value, string extraUnescaped)
    {
        var s = value.ToString();
        var k = 0;
        var steps = 0;
        while (k < s.Length && (IsUriUnreserved(s[k]) || extraUnescaped.Contains(s[k], StringComparison.Ordinal)))
        {
            k++;
            JsEngine.CountCurrentStep(ref steps);
        }

        if (k == s.Length)
            return value;

        JsEngine.EnsureCurrentCanAllocate((long)s.Length * sizeof(char));
        var builder = new StringBuilder(s.Length + 16);
        builder.Append(s, 0, k);
        Span<byte> octets = stackalloc byte[4];
        for (; k < s.Length; k++)
        {
            JsEngine.CountCurrentStep(ref steps);
            var c = s[k];
            if (IsUriUnreserved(c) || extraUnescaped.Contains(c, StringComparison.Ordinal))
            {
                builder.Append(c);
                continue;
            }

            int codePoint;
            if (char.IsHighSurrogate(c))
            {
                if (k + 1 >= s.Length || !char.IsLowSurrogate(s[k + 1]))
                    return null;

                codePoint = char.ConvertToUtf32(c, s[k + 1]);
                k++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return null;
            }
            else
            {
                codePoint = c;
            }

            // An escaped code point is up to 12 characters long
            JsEngine.CountCurrentWork(12);
            var length = new Rune(codePoint).EncodeToUtf8(octets);
            for (var i = 0; i < length; i++)
            {
                builder.Append('%').Append(HexUpper(octets[i] >> 4)).Append(HexUpper(octets[i] & 0xF));
            }
        }

        return CreateString(builder);
    }

    /// <summary>Decode(string, preserveEscapeSet): null when an escape sequence is not valid.</summary>
    private static JsString? Decode(JsString value, string preserveEscapeSet)
    {
        var s = value.ToString();
        var k = s.IndexOf('%', StringComparison.Ordinal);
        JsEngine.CountCurrentLongWork(s.Length);
        if (k < 0)
            return value;

        JsEngine.EnsureCurrentCanAllocate((long)s.Length * sizeof(char));
        var builder = new StringBuilder(s.Length);
        var steps = 0;
        builder.Append(s, 0, k);
        for (; k < s.Length; k++)
        {
            JsEngine.CountCurrentStep(ref steps);
            var c = s[k];
            if (c != '%')
            {
                builder.Append(c);
                continue;
            }

            var start = k;
            if (k + 3 > s.Length)
                return null;

            var b = ParseHexOctet(s, k + 1);
            if (b < 0)
                return null;

            k += 2;
            if ((b & 0x80) == 0)
            {
                var asciiChar = (char)b;
                if (preserveEscapeSet.Contains(asciiChar, StringComparison.Ordinal))
                {
                    builder.Append(s, start, 3);
                }
                else
                {
                    builder.Append(asciiChar);
                }

                continue;
            }

            var n = BitOperations.LeadingZeroCount((uint)~(b << 24));
            if (n is 1 or > 4)
                return null;

            var codePoint = b & (0xFF >> (n + 1));
            for (var j = 1; j < n; j++)
            {
                k++;
                if (k + 3 > s.Length || s[k] != '%')
                    return null;

                var continuation = ParseHexOctet(s, k + 1);
                if (continuation < 0 || (continuation & 0xC0) != 0x80)
                    return null;

                codePoint = (codePoint << 6) | (continuation & 0x3F);
                k += 2;
            }

            var minimum = n switch
            {
                2 => 0x80,
                3 => 0x800,
                _ => 0x10000,
            };

            if (codePoint < minimum || codePoint > 0x10FFFF || (codePoint >= 0xD800 && codePoint <= 0xDFFF))
                return null;

            if (codePoint >= 0x10000)
            {
                builder.Append(char.ConvertFromUtf32(codePoint));
            }
            else
            {
                builder.Append((char)codePoint);
            }
        }

        return CreateString(builder);
    }

    /// <summary>ParseHexOctet(string, position): the value of the two hexadecimal digits, or -1.</summary>
    private static int ParseHexOctet(string s, int position)
    {
        var high = GetHexValue(s[position]);
        var low = GetHexValue(s[position + 1]);
        if (high < 0 || low < 0)
            return -1;

        return (high << 4) | low;
    }

    private static int GetHexValue(char c)
    {
        return c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };
    }

    private static char HexUpper(int value) => "0123456789ABCDEF"[value];

    private static JsString CreateString(StringBuilder builder)
    {
        if (builder.Length > JsString.MaxLength)
        {
            ThrowHelper.ThrowRangeError("Invalid string length");
        }

        JsEngine.EnsureCurrentCanAllocate((long)builder.Length * sizeof(char));
        return JsString.Create(builder.ToString());
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Annex B
    // ------------------------------------------------------------------------------------------------------------------

    private static bool IsEscapeUnescaped(char c) => char.IsAsciiLetterOrDigit(c) || c is '@' or '*' or '_' or '+' or '-' or '.' or '/';

    /// <summary>escape(string)</summary>
    private static JsValue Escape(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var value = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        var s = value.ToString();
        var k = 0;
        var steps = 0;
        while (k < s.Length && IsEscapeUnescaped(s[k]))
        {
            k++;
            JsEngine.CountCurrentStep(ref steps);
        }

        if (k == s.Length)
            return JsValue.FromJsString(value);

        JsEngine.EnsureCurrentCanAllocate((long)s.Length * sizeof(char));
        var builder = new StringBuilder(s.Length + 16);
        builder.Append(s, 0, k);
        for (; k < s.Length; k++)
        {
            JsEngine.CountCurrentStep(ref steps);
            var c = s[k];
            if (IsEscapeUnescaped(c))
            {
                builder.Append(c);
            }
            else if (c < 256)
            {
                JsEngine.CountCurrentWork(3);
                builder.Append('%').Append(HexUpper(c >> 4)).Append(HexUpper(c & 0xF));
            }
            else
            {
                JsEngine.CountCurrentWork(6);
                builder.Append("%u").Append(HexUpper(c >> 12)).Append(HexUpper((c >> 8) & 0xF)).Append(HexUpper((c >> 4) & 0xF)).Append(HexUpper(c & 0xF));
            }
        }

        return JsValue.FromJsString(CreateString(builder));
    }

    /// <summary>unescape(string)</summary>
    private static JsValue Unescape(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var value = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        var s = value.ToString();
        var k = s.IndexOf('%', StringComparison.Ordinal);
        JsEngine.CountCurrentLongWork(s.Length);
        if (k < 0)
            return JsValue.FromJsString(value);

        JsEngine.EnsureCurrentCanAllocate((long)s.Length * sizeof(char));
        var builder = new StringBuilder(s.Length);
        var steps = 0;
        builder.Append(s, 0, k);
        for (; k < s.Length; k++)
        {
            JsEngine.CountCurrentStep(ref steps);
            var c = s[k];
            if (c == '%')
            {
                if (k + 6 <= s.Length && s[k + 1] == 'u')
                {
                    var high = ParseHexOctet(s, k + 2);
                    var low = ParseHexOctet(s, k + 4);
                    if (high >= 0 && low >= 0)
                    {
                        c = (char)((high << 8) | low);
                        k += 5;
                    }
                }
                else if (k + 3 <= s.Length)
                {
                    var octet = ParseHexOctet(s, k + 1);
                    if (octet >= 0)
                    {
                        c = (char)octet;
                        k += 2;
                    }
                }
            }

            builder.Append(c);
        }

        return JsValue.FromJsString(CreateString(builder));
    }
}
