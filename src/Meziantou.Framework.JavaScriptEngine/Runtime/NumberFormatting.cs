using System.Globalization;
using System.Numerics;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The conversions of numbers to strings (https://tc39.es/ecma262/#sec-numeric-types-number-tostring).</summary>
internal static class NumberFormatting
{
    // The longest results of toFixed ("-", 21 digits, ".", 100 digits), toExponential ("-", 101 digits, ".", "e-324") and toPrecision
    private const int MaxFormattedLength = 128;

    /// <summary>The maximum length of Number::toString(x, 10): "-1.2345678901234567e-308" or "-0.0000012345678901234567".</summary>
    public const int MaxLength = 32;

    private static readonly string[] SmallIntegers = CreateSmallIntegers();
    private static readonly JsString[] SmallIntegerStrings = CreateSmallIntegerStrings();

    /// <summary>Number::toString(x, 10)</summary>
    public static string ToString(double value)
    {
        if (double.IsNaN(value))
            return "NaN";

        if (value == 0)
            return "0";

        if (value >= 0 && value < SmallIntegers.Length && value == Math.Floor(value))
            return SmallIntegers[(int)value];

        // The integers that are exactly representable are formatted as integers (no shortest digits search)
        if (value is > -9007199254740992 and < 9007199254740992 && value == Math.Truncate(value))
            return ((long)value).ToString(CultureInfo.InvariantCulture);

        if (double.IsInfinity(value))
            return value > 0 ? "Infinity" : "-Infinity";

        Span<char> buffer = stackalloc char[MaxLength];
        var length = FormatShortest(value, buffer);
        return new string(buffer[..length]);
    }

    /// <summary>Returns the cached string of a small non-negative integer, or null.</summary>
    public static string? TryGetSmallInteger(double value) => value >= 0 && value < SmallIntegers.Length && value == Math.Floor(value) ? SmallIntegers[(int)value] : null;

    /// <summary>Number::toString(x, 10) as a string value (the small integers are cached).</summary>
    public static JsString ToJsString(double value)
    {
        // -0 is "0"
        if (value >= 0 && value < SmallIntegerStrings.Length && value == Math.Floor(value))
            return SmallIntegerStrings[(int)value];

        return JsString.Create(ToString(value));
    }

    /// <summary>Writes Number::toString(x, 10); the destination has at least <see cref="MaxLength"/> characters.</summary>
    public static int Format(double value, Span<char> destination)
    {
        if (double.IsNaN(value))
            return Copy("NaN", destination);

        if (value == 0)
            return Copy("0", destination);

        if (value is > -9007199254740992 and < 9007199254740992 && value == Math.Truncate(value))
        {
            ((long)value).TryFormat(destination, out var written, provider: CultureInfo.InvariantCulture);
            return written;
        }

        if (double.IsInfinity(value))
            return Copy(value > 0 ? "Infinity" : "-Infinity", destination);

        return FormatShortest(value, destination);

        static int Copy(string text, Span<char> destination)
        {
            text.CopyTo(destination);
            return text.Length;
        }
    }

    /// <summary>Number::toString(x, 10) of a finite non-zero number, from its shortest round-tripping digits.</summary>
    private static int FormatShortest(double value, Span<char> destination)
    {
        value.TryFormat(destination, out var written, GetShortestRoundTripFormat(value), CultureInfo.InvariantCulture);
        var exponentIndex = destination[..written].IndexOf('E');

        // .NET writes an exponent below 1e-4 and from 1e15, JavaScript below 1e-6 and from 1e21: the other numbers have the same text
        if (exponentIndex < 0)
            return written;

        // d.dddE+xx: the sign of the exponent is always written, and the exponent has at least 2 digits
        var isNegativeExponent = destination[exponentIndex + 1] == '-';
        var exponent = 0;
        foreach (var c in destination[(exponentIndex + 2)..written])
        {
            exponent = (exponent * 10) + (c - '0');
        }

        if (exponent >= (isNegativeExponent ? 7 : 21))
        {
            destination[exponentIndex] = 'e';
            if (destination[exponentIndex + 2] == '0')
            {
                destination[exponentIndex + 2] = destination[exponentIndex + 3];
                written--;
            }

            return written;
        }

        var position = value < 0 ? 1 : 0;
        Span<char> buffer = stackalloc char[MaxLength];
        buffer[0] = destination[position];
        var digitCount = 1;
        if (exponentIndex > position + 1)
        {
            var fraction = destination[(position + 2)..exponentIndex];
            fraction.CopyTo(buffer[1..]);
            digitCount += fraction.Length;
        }

        var digits = buffer[..digitCount];
        if (isNegativeExponent)
        {
            destination[position++] = '0';
            destination[position++] = '.';
            destination.Slice(position, exponent - 1).Fill('0');
            position += exponent - 1;
            digits.CopyTo(destination[position..]);
            return position + digitCount;
        }

        var integerDigitCount = exponent + 1;
        if (digitCount <= integerDigitCount)
        {
            digits.CopyTo(destination[position..]);
            destination.Slice(position + digitCount, integerDigitCount - digitCount).Fill('0');
            return position + integerDigitCount;
        }

        digits[..integerDigitCount].CopyTo(destination[position..]);
        position += integerDigitCount;
        destination[position++] = '.';
        digits[integerDigitCount..].CopyTo(destination[position..]);
        return position + digitCount - integerDigitCount;
    }

    /// <summary>
    /// Writes the shortest decimal digits that round-trip a positive finite number (at most 17 digits, the destination
    /// has at least <see cref="MaxLength"/> characters) and returns their number: value = digits x 10^(n \u2212 length).
    /// </summary>
    private static int GetShortestDigits(double value, Span<char> digits, out int n)
    {
        Span<char> text = stackalloc char[MaxLength];
        value.TryFormat(text, out var written, GetShortestRoundTripFormat(value), CultureInfo.InvariantCulture);
        text = text[..written];

        var exponent = 0;
        var exponentIndex = text.IndexOfAny('E', 'e');
        if (exponentIndex >= 0)
        {
            exponent = int.Parse(text[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            text = text[..exponentIndex];
        }

        var pointIndex = text.IndexOf('.');
        var integerDigits = pointIndex >= 0 ? pointIndex : text.Length;

        // value = 0.allDigits x 10^(integerDigits + exponent)
        var length = 0;
        foreach (var c in text)
        {
            if (c != '.')
            {
                digits[length++] = c;
            }
        }

        var leadingZeros = 0;
        while (leadingZeros < length - 1 && digits[leadingZeros] == '0')
        {
            leadingZeros++;
        }

        digits[leadingZeros..length].CopyTo(digits);
        length -= leadingZeros;
        while (length > 1 && digits[length - 1] == '0')
        {
            length--;
        }

        n = integerDigits + exponent - leadingZeros;
        return length;
    }

    /// <summary>The format that gives the shortest decimal digits that round-trip a finite number.</summary>
    internal static string GetShortestRoundTripFormat(double value) => IntlDecimal.GetShortestRoundTripFormat(value);

    /// <summary>Number::toString(x, radix) (https://tc39.es/ecma262/#sec-numeric-types-number-tostring).</summary>
    public static string ToString(double value, int radix)
    {
        if (radix == 10 || double.IsNaN(value) || double.IsInfinity(value) || value == 0)
            return ToString(value);

        return ToRadixString(value, radix);
    }

    /// <summary>
    /// Formats a finite non-zero number in a radix other than 10: the digits of the integer part, then the shortest
    /// fraction digits that identify the number (a port of DoubleToRadixCString of V8).
    /// </summary>
    private static string ToRadixString(double value, int radix)
    {
        const string Chars = "0123456789abcdefghijklmnopqrstuvwxyz";

        // A safe integer (e.g. a code point in hexadecimal) has no fraction digits, and its digits are exact: they are computed
        // with integer arithmetic, in a buffer that does not need the size (and the zeroing) of the general case
        if (Math.Abs(value) is var magnitude && magnitude < 9007199254740992 && Math.Floor(magnitude) == magnitude)
        {
            Span<char> digits = stackalloc char[65];
            var position = digits.Length;
            var remaining = (ulong)magnitude;
            do
            {
                digits[--position] = Chars[(int)(remaining % (uint)radix)];
                remaining /= (uint)radix;
            }
            while (remaining > 0);

            if (value < 0)
            {
                digits[--position] = '-';
            }

            return digits[position..].ToString();
        }

        // The integer part has at most 1024 digits (radix 2) and the fraction part at most 1074 + 52 digits
        const int BufferSize = 2200;
        Span<char> buffer = stackalloc char[BufferSize];
        var integerCursor = BufferSize / 2;
        var fractionCursor = integerCursor;

        var negative = value < 0;
        if (negative)
        {
            value = -value;
        }

        var integer = Math.Floor(value);
        var fraction = value - integer;

        // Only compute the fraction digits up to the precision of the number
        var delta = 0.5 * (Math.BitIncrement(value) - value);
        delta = Math.Max(double.Epsilon, delta);
        if (fraction >= delta)
        {
            buffer[fractionCursor++] = '.';
            do
            {
                fraction *= radix;
                delta *= radix;
                var digit = (int)fraction;
                buffer[fractionCursor++] = Chars[digit];
                fraction -= digit;

                // Round to even
                if (fraction > 0.5 || (fraction == 0.5 && (digit & 1) != 0))
                {
                    if (fraction + delta > 1)
                    {
                        // Propagate the carry to the digits already written
                        while (true)
                        {
                            fractionCursor--;
                            if (fractionCursor == BufferSize / 2)
                            {
                                integer += 1;
                                break;
                            }

                            var c = buffer[fractionCursor];
                            var previousDigit = c > '9' ? c - 'a' + 10 : c - '0';
                            if (previousDigit + 1 < radix)
                            {
                                buffer[fractionCursor++] = Chars[previousDigit + 1];
                                break;
                            }
                        }

                        break;
                    }
                }
            }
            while (fraction >= delta);
        }

        // The digits of the integer part; the digits that are not represented by the number are zeros
        while (GetBinaryExponent(integer / radix) > 0)
        {
            integer /= radix;
            buffer[--integerCursor] = '0';
        }

        do
        {
            var remainder = integer % radix;
            buffer[--integerCursor] = Chars[(int)remainder];
            integer = (integer - remainder) / radix;
        }
        while (integer > 0);

        if (negative)
        {
            buffer[--integerCursor] = '-';
        }

        return buffer[integerCursor..fractionCursor].ToString();
    }

    /// <summary>The exponent e of a positive number m \u00D7 2^e whose significand m is a 53-bit integer (-1074 for the subnormal numbers).</summary>
    private static int GetBinaryExponent(double value)
    {
        var biasedExponent = (int)((BitConverter.DoubleToUInt64Bits(value) >> 52) & 0x7FF);
        return biasedExponent == 0 ? -1074 : biasedExponent - 1075;
    }

    /// <summary>Splits a finite number into an integer significand and a binary exponent: |value| = significand \u00D7 2^exponent.</summary>
    internal static void Decompose(double value, out ulong significand, out int exponent)
    {
        var bits = BitConverter.DoubleToUInt64Bits(value);
        var biasedExponent = (int)((bits >> 52) & 0x7FF);
        significand = bits & 0xF_FFFF_FFFF_FFFF;
        if (biasedExponent == 0)
        {
            exponent = -1074;
        }
        else
        {
            significand |= 1UL << 52;
            exponent = biasedExponent - 1075;
        }
    }

    /// <summary>
    /// <see cref="RoundScaled"/> in 128-bit integers, without allocation: for a value that is not an integer (a negative
    /// binary exponent) and a scale between 0 and 19. The significand (53 bits) times 10^scale (64 bits) fits in 128 bits.
    /// False when the value or the scale is outside these ranges.
    /// </summary>
    private static bool TryRoundScaled(double value, int scale, out UInt128 result)
    {
        Decompose(value, out var significand, out var binaryExponent);
        if ((uint)scale >= (uint)PowersOfTen.Length || binaryExponent is >= 0 or < -127)
        {
            result = default;
            return false;
        }

        // value \u00D7 10^scale = numerator / 2^shift
        var numerator = (UInt128)significand * PowersOfTen[scale];
        var shift = -binaryExponent;
        result = numerator >> shift;
        var remainder = numerator - (result << shift);

        // remainder \u00D7 2 >= 2^shift: rounded up (the larger integer when two are as close)
        if (remainder >= UInt128.One << (shift - 1))
        {
            result++;
        }

        return true;
    }

    // 10^0 to 10^19: the powers of ten that fit in 64 bits
    private static readonly ulong[] PowersOfTen = CreatePowersOfTen();

    private static ulong[] CreatePowersOfTen()
    {
        var powers = new ulong[20];
        powers[0] = 1;
        for (var i = 1; i < powers.Length; i++)
        {
            powers[i] = powers[i - 1] * 10;
        }

        return powers;
    }

    /// <summary>
    /// Rounds value \u00D7 10^scale to an integer, exactly: the integer closest to it, the larger one when two are as close
    /// (the rounding of toFixed, toExponential and toPrecision).
    /// </summary>
    private static BigInteger RoundScaled(double value, int scale)
    {
        Decompose(value, out var significand, out var binaryExponent);
        var numerator = new BigInteger(significand);
        var denominator = BigInteger.One;
        if (binaryExponent >= 0)
        {
            numerator <<= binaryExponent;
        }
        else
        {
            denominator <<= -binaryExponent;
        }

        if (scale >= 0)
        {
            numerator *= BigInteger.Pow(10, scale);
        }
        else
        {
            denominator *= BigInteger.Pow(10, -scale);
        }

        var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        if (remainder * 2 >= denominator)
        {
            quotient++;
        }

        return quotient;
    }

    /// <summary>Compares a positive finite number with 10^exponent, exactly.</summary>
    private static int CompareWithPowerOfTen(double value, int exponent)
    {
        Decompose(value, out var significand, out var binaryExponent);
        var left = new BigInteger(significand);
        var right = BigInteger.One;
        if (binaryExponent >= 0)
        {
            left <<= binaryExponent;
        }
        else
        {
            right <<= -binaryExponent;
        }

        if (exponent >= 0)
        {
            right *= BigInteger.Pow(10, exponent);
        }
        else
        {
            left *= BigInteger.Pow(10, -exponent);
        }

        return left.CompareTo(right);
    }

    /// <summary>
    /// Writes the digits of the integer n of <paramref name="precision"/> digits, and gets the exponent e, for which
    /// n \u00D7 10^(e \u2212 precision + 1) is the closest to a positive finite number (the larger n when two are as close).
    /// </summary>
    private static void GetFixedPrecisionDigits(double value, int precision, Span<char> digits, out int exponent)
    {
        if (TryGetFixedPrecisionInteger(value, precision, out var integer, out exponent))
        {
            integer.TryFormat(digits, out _, provider: CultureInfo.InvariantCulture);
            return;
        }

        // e is the exponent of the value (10^e <= value < 10^(e + 1)): Math.Log10 can be off by one close to a power of ten,
        // and an exponent too large can give a value of n in range that is not the closest (e.g. 9.999999999999999e-22)
        var e = (int)Math.Floor(Math.Log10(value));
        if (CompareWithPowerOfTen(value, e) < 0)
        {
            e--;
        }
        else if (CompareWithPowerOfTen(value, e + 1) >= 0)
        {
            e++;
        }

        var lower = BigInteger.Pow(10, precision - 1);
        var upper = lower * 10;
        while (true)
        {
            var n = RoundScaled(value, precision - 1 - e);
            if (n >= upper)
            {
                e++;
            }
            else if (n < lower)
            {
                e--;
            }
            else
            {
                exponent = e;
                n.TryFormat(digits, out _, provider: CultureInfo.InvariantCulture);
                return;
            }
        }
    }

    // The numbers closest to 10^-20 to 10^38 (10^0 to 10^22 are exact)
    private const int MinDoublePowerOfTen = -20;

    private static ReadOnlySpan<double> DoublePowersOfTen =>
    [
        1e-20, 1e-19, 1e-18, 1e-17, 1e-16, 1e-15, 1e-14, 1e-13, 1e-12, 1e-11, 1e-10, 1e-9, 1e-8, 1e-7, 1e-6, 1e-5, 1e-4, 1e-3, 1e-2, 1e-1,
        1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19,
        1e20, 1e21, 1e22, 1e23, 1e24, 1e25, 1e26, 1e27, 1e28, 1e29, 1e30, 1e31, 1e32, 1e33, 1e34, 1e35, 1e36, 1e37, 1e38,
    ];

    /// <summary>
    /// <see cref="GetFixedPrecisionDigits"/> in 128-bit integers, exactly and without allocation, for the usual numbers and
    /// precisions. False when the operands do not fit.
    /// </summary>
    private static bool TryGetFixedPrecisionInteger(double value, int precision, out ulong integer, out int exponent)
    {
        integer = 0;
        exponent = 0;

        // n has at most 19 digits, and 10^19 fits in 64 bits
        if (precision >= PowersOfTen.Length || value is not (> 1e-20 and < 1e38))
            return false;

        // 2^b <= value < 2^(b + 1): the exponent is floor(b \u00D7 log10(2)), or the next one.
        Decompose(value, out var significand, out var binaryExponent);
        exponent = ((binaryExponent + 52) * 78913) >> 18;

        // A number compares to a power of ten as to the number closest to this power, unless they are equal
        var next = DoublePowersOfTen[exponent + 1 - MinDoublePowerOfTen];
        if (value >= next)
        {
            exponent++;
            if (value == next && exponent is < 0 or > 22)
                return false;
        }

        var scale = precision - 1 - exponent;
        if (scale >= 0)
        {
            if (binaryExponent >= 0)
            {
                // The value is an integer, and the result has at most 19 digits. The product is an integer too
                integer = (significand << binaryExponent) * PowersOfTen[scale];
                return true;
            }

            if (!TryRoundScaled(value, scale, out var rounded))
                return false;

            integer = (ulong)rounded;
        }
        else
        {
            if (-scale >= PowersOfTen.Length)
                return false;

            // The divisor is even: the half is an integer, so the fraction of the value does not change the comparison with it
            var divisor = PowersOfTen[-scale];
            UInt128 dividend = binaryExponent >= 0 ? (UInt128)significand << binaryExponent : significand >> -binaryExponent;
            ulong remainder;
            if (dividend <= ulong.MaxValue)
            {
                (integer, remainder) = Math.DivRem((ulong)dividend, divisor);
            }
            else
            {
                var (quotient, largeRemainder) = UInt128.DivRem(dividend, divisor);
                integer = (ulong)quotient;
                remainder = (ulong)largeRemainder;
            }

            if (remainder >= divisor / 2)
            {
                integer++;
            }
        }

        // 9.99 rounded to 10.0
        if (integer == PowersOfTen[precision])
        {
            integer = PowersOfTen[precision - 1];
            exponent++;
        }

        return true;
    }

    /// <summary>The result of Number.prototype.toFixed(fractionDigits) (fractionDigits is between 0 and 100).</summary>
    public static string ToFixed(double value, int fractionDigits)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) >= 1e21)
            return ToString(value);

        if (fractionDigits == 0 && value is >= 0 and < 9007199254740992)
        {
            // Rounded half up. The difference is exact
            var integer = Math.Floor(value);
            return ToString(value - integer >= 0.5 ? integer + 1 : integer);
        }

        Span<char> buffer = stackalloc char[MaxFormattedLength];
        var start = 0;
        if (value < 0)
        {
            buffer[start++] = '-';
            value = -value;
        }

        // The digits of value \u00D7 10^fractionDigits are after the place of the point
        var digits = buffer[(fractionDigits == 0 ? start : start + 1)..];
        int length;
        if (value < 9007199254740992 && value == Math.Floor(value))
        {
            ((ulong)value).TryFormat(digits, out length, provider: CultureInfo.InvariantCulture);
            digits.Slice(length, fractionDigits).Fill('0');
            length += fractionDigits;
        }
        else if (TryRoundScaled(value, fractionDigits, out var rounded))
        {
            if (rounded <= ulong.MaxValue)
            {
                ((ulong)rounded).TryFormat(digits, out length, provider: CultureInfo.InvariantCulture);
            }
            else
            {
                rounded.TryFormat(digits, out length, provider: CultureInfo.InvariantCulture);
            }
        }
        else
        {
            RoundScaled(value, fractionDigits).TryFormat(digits, out length, provider: CultureInfo.InvariantCulture);
        }

        if (fractionDigits == 0)
            return buffer[..(start + length)].ToString();

        // At least a digit before the point
        var missingZeros = fractionDigits + 1 - length;
        if (missingZeros > 0)
        {
            digits[..length].CopyTo(digits[missingZeros..]);
            digits[..missingZeros].Fill('0');
            length = fractionDigits + 1;
        }

        var integerDigits = length - fractionDigits;
        digits[..integerDigits].CopyTo(buffer[start..]);
        buffer[start + integerDigits] = '.';
        return buffer[..(start + length + 1)].ToString();
    }

    /// <summary>The result of Number.prototype.toExponential(fractionDigits); a null fractionDigits gives as many digits as necessary.</summary>
    public static string ToExponential(double value, int? fractionDigits)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return ToString(value);

        Span<char> buffer = stackalloc char[MaxFormattedLength];
        var start = 0;
        if (value < 0)
        {
            buffer[start++] = '-';
            value = -value;
        }

        var digits = buffer[(start + 1)..];
        var length = (fractionDigits ?? 0) + 1;
        var exponent = 0;
        if (value == 0)
        {
            digits[..length].Fill('0');
        }
        else if (fractionDigits is not null)
        {
            GetFixedPrecisionDigits(value, length, digits, out exponent);
        }
        else
        {
            length = GetShortestDigits(value, digits, out var n);
            exponent = n - 1;
        }

        return CreateExponential(buffer, start, length, exponent);
    }

    /// <summary>The result of Number.prototype.toPrecision(precision) (precision is between 1 and 100).</summary>
    public static string ToPrecision(double value, int precision)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return ToString(value);

        Span<char> buffer = stackalloc char[MaxFormattedLength];
        var start = 0;
        if (value < 0)
        {
            buffer[start++] = '-';
            value = -value;
        }

        var digits = buffer.Slice(start + 1, precision);
        var e = 0;
        if (value == 0)
        {
            digits.Fill('0');
        }
        else
        {
            GetFixedPrecisionDigits(value, precision, digits, out e);
            if (e < -6 || e >= precision)
                return CreateExponential(buffer, start, precision, e);
        }

        if (e == precision - 1)
            return string.Concat(buffer[..start], digits);

        if (e >= 0)
        {
            digits[..(e + 1)].CopyTo(buffer[start..]);
            buffer[start + e + 1] = '.';
            return buffer[..(start + precision + 1)].ToString();
        }

        return string.Concat(buffer[..start], "0.00000".AsSpan(0, 1 - e), digits);
    }

    /// <summary>
    /// Creates the text d.ddde+x: the sign is at the start of the buffer, and the <paramref name="length"/> digits are at
    /// <paramref name="start"/> + 1.
    /// </summary>
    private static string CreateExponential(Span<char> buffer, int start, int length, int exponent)
    {
        buffer[start] = buffer[start + 1];
        var position = start + 1;
        if (length > 1)
        {
            buffer[position] = '.';
            position += length;
        }

        buffer[position++] = 'e';
        buffer[position++] = exponent < 0 ? '-' : '+';
        Math.Abs(exponent).TryFormat(buffer[position..], out var written, provider: CultureInfo.InvariantCulture);
        return buffer[..(position + written)].ToString();
    }

    private static JsString[] CreateSmallIntegerStrings()
    {
        var result = new JsString[SmallIntegers.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = JsString.Create(SmallIntegers[i]);
        }

        return result;
    }

    private static string[] CreateSmallIntegers()
    {
        var result = new string[1024];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = i.ToString(CultureInfo.InvariantCulture);
        }

        return result;
    }
}
