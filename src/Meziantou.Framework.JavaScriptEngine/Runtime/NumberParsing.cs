using System.Diagnostics;
using System.Globalization;
using System.Numerics;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The conversions of strings to numbers (https://tc39.es/ecma262/#sec-stringtonumber).</summary>
internal static class NumberParsing
{
    /// <summary>StringToNumber(str): the StringNumericLiteral grammar, NaN when the string does not match it.</summary>
    public static double StringToNumber(string value)
    {
        JsEngine.CountCurrentLongWork(value.Length);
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
        foreach (var c in digits)
        {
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

        return sign * double.Parse(body, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
    }

    private static bool IsStrUnsignedDecimalLiteral(ReadOnlySpan<char> body)
    {
        var i = 0;
        var integerDigits = 0;
        while (i < body.Length && char.IsAsciiDigit(body[i]))
        {
            i++;
            integerDigits++;
        }

        var fractionDigits = 0;
        if (i < body.Length && body[i] == '.')
        {
            i++;
            while (i < body.Length && char.IsAsciiDigit(body[i]))
            {
                i++;
                fractionDigits++;
            }
        }

        if (integerDigits + fractionDigits == 0)
            return false;

        if (i < body.Length && (body[i] == 'e' || body[i] == 'E'))
        {
            i++;
            if (i < body.Length && (body[i] == '+' || body[i] == '-'))
            {
                i++;
            }

            var exponentDigits = 0;
            while (i < body.Length && char.IsAsciiDigit(body[i]))
            {
                i++;
                exponentDigits++;
            }

            if (exponentDigits == 0)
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
        var start = 0;
        while (start < value.Length && IsWhiteSpaceOrLineTerminator(value[start]))
        {
            start++;
        }

        var end = value.Length;
        while (end > start && IsWhiteSpaceOrLineTerminator(value[end - 1]))
        {
            end--;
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
