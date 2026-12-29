using System.Numerics;
using Meziantou.Framework.JavaScriptEngine;

namespace Meziantou.Framework.Globalization.Cldr;

// The parsing of the strings of ECMAScript, which only the engine needs (IntlDecimal is shared with the
// Meziantou.Framework.Globalization.* packages)
internal readonly partial struct IntlDecimal
{
    /// <summary>The mathematical value of a BigInt that is going to be formatted.</summary>
    public static IntlDecimal FromBigInt(BigInteger value)
    {
        CountFormattingWork((long)value.GetBitLength());
        return FromBigInteger(value);
    }

    // BigInteger formats a large integer in quadratic time before .NET 11, and cannot be interrupted
    static partial void FormatIntegerWithLimits(BigInteger value, ref string? text) => text = BigIntAlgorithms.ToString(value, 10);

    /// <summary>
    /// Counts the work of the formatting of a large integer, before it: the powers, the divisions and the conversion to
    /// decimal digits of the runtime cannot be interrupted, and their cost grows faster than the size of the value.
    /// </summary>
    private static void CountFormattingWork(long bitLength)
    {
        if (bitLength >= 1 << 12)
        {
            JsEngine.CountCurrentWork((long)Math.Pow(bitLength / 64, 1.6));
        }
    }

    /// <summary>
    /// The mathematical value of a string (ToIntlMathematicalValue): the StringNumericLiteral grammar with its exact
    /// value; NaN when the string does not match it. A value that rounds to an infinity or to zero as a Number becomes
    /// that infinity or (negative) zero.
    /// </summary>
    public static IntlDecimal Parse(string text)
    {
        var number = NumberParsing.StringToNumber(text);
        if (double.IsNaN(number))
            return NaN;

        if (double.IsInfinity(number))
            return number > 0 ? PositiveInfinity : NegativeInfinity;

        if (number == 0)
            return new IntlDecimal(double.IsNegative(number), BigInteger.Zero, 0);

        var span = NumberParsing.TrimWhiteSpace(text.AsSpan());
        if (span.Length > 2 && span[0] == '0' && span[1] is 'x' or 'X' or 'o' or 'O' or 'b' or 'B')
        {
            var radix = span[1] switch
            {
                'x' or 'X' => 16,
                'o' or 'O' => 8,
                _ => 2,
            };

            // The value is less than 2^1024: only the zeros before it can be long
            var value = BigInteger.Zero;
            foreach (var c in span[2..].TrimStart('0'))
            {
                value = (value * radix) + NumberParsing.GetDigitValue(c);
            }

            return new IntlDecimal(isNegative: false, value, 0);
        }

        var negative = false;
        if (span[0] is '+' or '-')
        {
            negative = span[0] == '-';
            span = span[1..];
        }

        JsEngine.EnsureCurrentCanAllocate((long)span.Length * sizeof(char));
        var digits = new StringBuilder(span.Length);
        var steps = 0;
        var exponent = 0;
        var index = 0;
        while (index < span.Length && char.IsAsciiDigit(span[index]))
        {
            digits.Append(span[index++]);
            JsEngine.CountCurrentStep(ref steps);
        }

        if (index < span.Length && span[index] == '.')
        {
            index++;
            while (index < span.Length && char.IsAsciiDigit(span[index]))
            {
                digits.Append(span[index++]);
                exponent--;
                JsEngine.CountCurrentStep(ref steps);
            }
        }

        if (index < span.Length && span[index] is 'e' or 'E')
        {
            index++;
            var exponentNegative = false;
            if (index < span.Length && span[index] is '+' or '-')
            {
                exponentNegative = span[index] == '-';
                index++;
            }

            long value = 0;
            while (index < span.Length && char.IsAsciiDigit(span[index]))
            {
                value = Math.Min((value * 10) + (span[index++] - '0'), 100_000_000);
                JsEngine.CountCurrentStep(ref steps);
            }

            exponent += (int)(exponentNegative ? -value : value);
        }

        // (the algorithm of the engine checks the limits)
        CountFormattingWork(digits.Length * 4L);
        var coefficient = digits.Length == 0 ? BigInteger.Zero : BigIntAlgorithms.Parse(digits.ToString(), 10);
        return new IntlDecimal(negative, coefficient, exponent);
    }
}
