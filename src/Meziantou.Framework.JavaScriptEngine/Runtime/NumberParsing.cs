using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The conversions of strings to numbers (https://tc39.es/ecma262/#sec-stringtonumber).</summary>
internal static class NumberParsing
{
    /// <summary>StringToNumber(str): the StringNumericLiteral grammar, NaN when the string does not match it.</summary>
    public static double StringToNumber(string value)
    {
        var span = TrimWhiteSpace(value.AsSpan());
        if (span.Length == 0)
            return 0;

        if (span.Length > 2 && span[0] == '0')
        {
            var radix = span[1] switch
            {
                'x' or 'X' => 16,
                'o' or 'O' => 8,
                'b' or 'B' => 2,
                _ => 0,
            };

            if (radix != 0)
                return ParseNonDecimal(span[2..], radix);
        }

        return ParseDecimal(span);
    }

    /// <summary>Parses the digits of a non-decimal integer literal (radix 2, 8 or 16, no sign, no separator); NaN when a character is not a digit.</summary>
    public static double ParseNonDecimal(ReadOnlySpan<char> digits, int radix)
    {
        if (digits.Length == 0)
            return double.NaN;

        double result = 0;
        var steps = 0;
        foreach (var c in digits)
        {
            JsEngine.CountCurrentStep(ref steps);
            var digit = GetDigitValue(c);
            if (digit < 0 || digit >= radix)
                return double.NaN;

            result = (result * radix) + digit;
        }

        // Large values: rounded once, from the digits
        if (result >= 9007199254740992)
            return ParseLargeInteger(digits, radix);

        return result;
    }

    /// <summary>
    /// The number closest to an integer (round half to even), Infinity when it is too large. The digits are valid in the
    /// radix, which is not 10. The cost is linear in the number of digits, and nothing is allocated.
    /// </summary>
    public static double ParseLargeInteger(ReadOnlySpan<char> digits, int radix)
    {
        Debug.Assert(radix is >= 2 and <= 36 and not 10);
        var firstSignificant = digits.IndexOfAnyExcept('0');
        if (firstSignificant < 0)
            return 0;

        digits = digits[firstSignificant..];

        // The first digit is not 0: a longer integer is at least 2^1024
        if (digits.Length > 1024)
            return double.PositiveInfinity;

        return BitOperations.IsPow2(radix) ? ParseLargeIntegerPowerOfTwoRadix(digits, BitOperations.Log2((uint)radix)) : ParseLargeIntegerAnyRadix(digits, (uint)radix);
    }

    /// <summary>The digits are groups of bits: the first ones give the significand, the next ones only matter when one of them is not 0.</summary>
    private static double ParseLargeIntegerPowerOfTwoRadix(ReadOnlySpan<char> digits, int bitsPerDigit)
    {
        ulong significand = 0;
        var i = 0;
        while (i < digits.Length && significand >> (64 - bitsPerDigit) == 0)
        {
            significand = (significand << bitsPerDigit) | (uint)GetDigitValue(digits[i]);
            i++;
        }

        return RoundToNumber(significand, (digits.Length - i) * bitsPerDigit, hasLowerBits: digits[i..].ContainsAnyExcept('0'));
    }

    /// <summary>Computes the integer exactly: value = value × radix^n + (the next n digits), for the largest n such that radix^n fits in 64 bits.</summary>
    private static double ParseLargeIntegerAnyRadix(ReadOnlySpan<char> digits, uint radix)
    {
        // Little-endian. The value before each step is less than 2^1024 (16 elements), and a step adds at most an element
        Span<ulong> value = stackalloc ulong[17];
        var length = 0;
        var i = 0;
        while (i < digits.Length)
        {
            ulong chunk = 0;
            ulong power = 1;
            while (i < digits.Length && power <= ulong.MaxValue / radix)
            {
                chunk = (chunk * radix) + (uint)GetDigitValue(digits[i]);
                power *= radix;
                i++;
            }

            var carry = chunk;
            for (var j = 0; j < length; j++)
            {
                var high = Math.BigMul(value[j], power, out var low);
                low += carry;
                value[j] = low;
                carry = high + (low < carry ? 1UL : 0UL);
            }

            if (carry != 0)
            {
                value[length++] = carry;

                // The value is at least 2^1024, and the next digits only make it greater
                if (length > 16)
                    return double.PositiveInfinity;
            }
        }

        // The 64 most significant bits
        var last = length - 1;
        var significand = value[last];
        var shift = BitOperations.LeadingZeroCount(significand);
        var hasLowerBits = false;
        if (last > 0)
        {
            var next = value[last - 1];
            if (shift > 0)
            {
                significand = (significand << shift) | (next >> (64 - shift));
                next <<= shift;
            }

            hasLowerBits = next != 0 || value[..(last - 1)].ContainsAnyExcept(0UL);
        }
        else
        {
            shift = 0;
        }

        return RoundToNumber(significand, (last * 64) - shift, hasLowerBits);
    }

    /// <summary>
    /// The number closest to an integer (round half to even), given by its most significant bits: the integer is
    /// significand × 2^exponent, plus less than 2^exponent when <paramref name="hasLowerBits"/>. When the exponent is not 0,
    /// the significand has at least 55 bits: a number has 53, then the first bit that is rounded, and the next ones.
    /// </summary>
    private static double RoundToNumber(ulong significand, int exponent, bool hasLowerBits)
    {
        Debug.Assert((exponent == 0 && !hasLowerBits) || significand >> 54 != 0);

        // The lowest bit is below the bit that is rounded: it only tells whether the integer is halfway between two numbers.
        // The significand is converted from 63 bits, the size of the conversion instructions of all the processors
        if (exponent > 0 || significand > long.MaxValue)
        {
            significand = (significand >> 1) | (significand & 1) | (hasLowerBits ? 1UL : 0UL);
            exponent++;
        }

        // An integer has no subnormal value: the scaling is exact, or gives Infinity
        return Math.ScaleB((double)(long)significand, exponent);
    }

    /// <summary>Parses StrDecimalLiteral with an optional sign (Infinity, digits, '.', exponent); NaN otherwise.</summary>
    public static double ParseDecimal(ReadOnlySpan<char> span)
    {
        var sign = 1.0;
        var body = span;
        if (body.Length > 0 && (body[0] == '+' || body[0] == '-'))
        {
            if (body[0] == '-')
            {
                sign = -1;
            }

            body = body[1..];
        }

        if (body.SequenceEqual("Infinity"))
            return sign * double.PositiveInfinity;

        if (!IsStrUnsignedDecimalLiteral(body))
            return double.NaN;

        return sign * ParseDecimalLiteral(body);
    }

    /// <summary>
    /// The number closest to a decimal literal: an optional sign, digits with an optional '.', and an optional exponent. The
    /// literal is valid. The runtime reads a literal at once: a long one is shortened first, and the limits are checked while
    /// it is read.
    /// </summary>
    public static double ParseDecimalLiteral(ReadOnlySpan<char> literal)
    {
        const int MaxLength = 4096;
        if (literal.Length <= MaxLength)
            return double.Parse(literal, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);

        return ParseLongDecimalLiteral(literal);
    }

    private static double ParseLongDecimalLiteral(ReadOnlySpan<char> literal)
    {
        // The exact value of a number, or of the middle of two numbers, has at most 768 significant digits: after them, it
        // only matters whether a digit is not 0
        const int MaxSignificantDigits = 800;
        Span<char> shortened = stackalloc char[MaxSignificantDigits + 32];
        var length = 0;
        var hasLowerDigits = false;

        // The value is the digits × 10^scale
        long scale = 0;
        var i = 0;
        var negative = false;
        if (literal[0] is '+' or '-')
        {
            negative = literal[0] == '-';
            i++;
        }

        var steps = 0;
        var isFraction = false;
        for (; i < literal.Length; i++)
        {
            JsEngine.CountCurrentStep(ref steps);
            var c = literal[i];
            if (c == '.')
            {
                isFraction = true;
                continue;
            }

            if (!char.IsAsciiDigit(c))
                break;

            if (length == MaxSignificantDigits)
            {
                hasLowerDigits |= c != '0';
                scale += isFraction ? 0 : 1;
                continue;
            }

            if (length > 0 || c != '0')
            {
                shortened[length++] = c;
            }

            scale -= isFraction ? 1 : 0;
        }

        if (length == 0)
            return negative ? -0.0 : 0.0;

        if (hasLowerDigits)
        {
            shortened[length++] = '1';
            scale--;
        }

        // Every exponent this large gives 0 or Infinity, whatever the digits: a literal has less than 2^31 digits
        const long MaxExponent = 1L << 40;
        if (i < literal.Length)
        {
            i++;
            var negativeExponent = literal[i] == '-';
            if (literal[i] is '+' or '-')
            {
                i++;
            }

            long exponent = 0;
            for (; i < literal.Length; i++)
            {
                JsEngine.CountCurrentStep(ref steps);
                exponent = Math.Min((exponent * 10) + (literal[i] - '0'), MaxExponent);
            }

            scale += negativeExponent ? -exponent : exponent;
        }

        shortened[length++] = 'E';
        Math.Clamp(scale, -99_999, 99_999).TryFormat(shortened[length..], out var charsWritten, provider: CultureInfo.InvariantCulture);
        length += charsWritten;
        var result = double.Parse(shortened[..length], NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
        return negative ? -result : result;
    }

    /// <summary>Gets the position of the first character that is not a digit, from a position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SkipDigits(ReadOnlySpan<char> text, int position)
    {
        // A longer sequence is read by parts, and the limits are checked between them
        const int MaxShortLength = 64;
        var limit = Math.Min(text.Length, position + MaxShortLength);
        while (position < limit && char.IsAsciiDigit(text[position]))
        {
            position++;
        }

        return position < limit || position == text.Length ? position : SkipManyDigits(text, position);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SkipManyDigits(ReadOnlySpan<char> text, int position)
    {
        var steps = 0;
        while (position < text.Length && char.IsAsciiDigit(text[position]))
        {
            position++;
            JsEngine.CountCurrentStep(ref steps);
        }

        return position;
    }

    private static bool IsStrUnsignedDecimalLiteral(ReadOnlySpan<char> body)
    {
        var i = SkipDigits(body, 0);
        var digits = i;
        if (i < body.Length && body[i] == '.')
        {
            var fractionStart = i + 1;
            i = SkipDigits(body, fractionStart);
            digits += i - fractionStart;
        }

        if (digits == 0)
            return false;

        if (i < body.Length && (body[i] == 'e' || body[i] == 'E'))
        {
            i++;
            if (i < body.Length && (body[i] == '+' || body[i] == '-'))
            {
                i++;
            }

            var exponentStart = i;
            i = SkipDigits(body, i);
            if (i == exponentStart)
                return false;
        }

        return i == body.Length;
    }

    public static int GetDigitValue(char c)
    {
        return c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'z' => c - 'a' + 10,
            >= 'A' and <= 'Z' => c - 'A' + 10,
            _ => -1,
        };
    }

    /// <summary>Removes the leading and trailing StrWhiteSpaceChar (WhiteSpace and LineTerminator).</summary>
    public static ReadOnlySpan<char> TrimWhiteSpace(ReadOnlySpan<char> value)
    {
        var steps = 0;
        var start = 0;
        while (start < value.Length && IsWhiteSpaceOrLineTerminator(value[start]))
        {
            start++;
            JsEngine.CountCurrentStep(ref steps);
        }

        var end = value.Length;
        while (end > start && IsWhiteSpaceOrLineTerminator(value[end - 1]))
        {
            end--;
            JsEngine.CountCurrentStep(ref steps);
        }

        return value[start..end];
    }

    /// <summary>WhiteSpace or LineTerminator (https://tc39.es/ecma262/#sec-white-space): the Zs category, TAB, VT, FF, ZWNBSP, LF, CR, LS, PS.</summary>
    public static bool IsWhiteSpaceOrLineTerminator(char c)
    {
        return c switch
        {
            '\t' or '\v' or '\f' or ' ' or '\u00A0' or '\uFEFF' or '\n' or '\r' or '\u2028' or '\u2029' => true,
            < '\u1680' => false,
            _ => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator,
        };
    }
}
