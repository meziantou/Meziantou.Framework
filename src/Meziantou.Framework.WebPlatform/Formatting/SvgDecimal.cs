using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Formatting;

/// <summary>
/// A decimal number of the SVG syntax, stored exactly as <c>Mantissa × 10^Exponent</c>: the sums, differences and products
/// are exact, and <see cref="ToString"/> writes the shortest text of the same value.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct SvgDecimal : IEquatable<SvgDecimal>
{
    /// <summary>The maximum number of significant digits of a number that is read: longer numbers are written as is by the callers.</summary>
    private const int MaxDigits = 1000;

    /// <summary>The maximum number of significant digits of the numbers whose sums and products are computed (see <see cref="IsArithmeticSafe"/>).</summary>
    private const int MaxArithmeticDigits = 40;

    /// <summary>The maximum absolute exponent of the numbers whose sums and products are computed (see <see cref="IsArithmeticSafe"/>).</summary>
    private const int MaxArithmeticExponent = 100;

    /// <summary>The saturation of the exponents that are read: the numbers of an SVG attribute are single-precision floats.</summary>
    private const int MaxExponent = 1_000_000;

    private static readonly BigInteger MaxArithmeticMantissa = BigInteger.Pow(10, MaxArithmeticDigits);

    private SvgDecimal(BigInteger mantissa, int exponent)
    {
        if (mantissa.IsZero)
        {
            Mantissa = BigInteger.Zero;
            Exponent = 0;
            return;
        }

        // The trailing zeros are moved to the exponent: the representation of a value is unique
        while (true)
        {
            var quotient = BigInteger.DivRem(mantissa, 10, out var remainder);
            if (!remainder.IsZero)
                break;

            mantissa = quotient;
            exponent++;
        }

        Mantissa = mantissa;
        Exponent = exponent;
    }

    public BigInteger Mantissa { get; }

    public int Exponent { get; }

    public bool IsZero => Mantissa.IsZero;

    /// <summary>-1, 0 or 1: the sign of the value.</summary>
    public int Sign => Mantissa.Sign;

    /// <summary>Whether the sums and products of the number are computed in bounded time: its digits and its exponent are small.</summary>
    public bool IsArithmeticSafe => IsZero || (Exponent is >= -MaxArithmeticExponent and <= MaxArithmeticExponent && BigInteger.Abs(Mantissa) < MaxArithmeticMantissa);

    /// <summary>Whether the value is lower than the largest single-precision float, so the renderers parse it as a finite number.</summary>
    public bool FitsInFloat => IsZero || BigInteger.Log10(BigInteger.Abs(Mantissa)) + Exponent < 38.5;

    public static SvgDecimal Zero => default;

    public static SvgDecimal One => new(BigInteger.One, 0);

    public static SvgDecimal Half => new(5, -1);

    /// <summary>The value <c>10^exponent</c>.</summary>
    public static SvgDecimal PowerOfTen(int exponent) => new(BigInteger.One, exponent);

    /// <summary>
    /// Reads a number at <paramref name="position"/>: an optional sign, digits with an optional fractional part (a decimal
    /// point is only read when a digit follows it), and an optional exponent (only read when digits follow it), as
    /// <see cref="Svg.SvgParsing.TryParseNumber"/>. Returns false when there is no number, or when it has too many digits.
    /// </summary>
    public static bool TryRead(ReadOnlySpan<char> value, ref int position, out SvgDecimal result)
    {
        result = default;
        var i = position;
        var negative = false;
        if (i < value.Length && value[i] is '+' or '-')
        {
            negative = value[i] == '-';
            i++;
        }

        var integerStart = i;
        while (i < value.Length && char.IsAsciiDigit(value[i]))
        {
            i++;
        }

        var integerEnd = i;
        var fractionStart = i;
        var fractionEnd = i;
        if (i + 1 < value.Length && value[i] == '.' && char.IsAsciiDigit(value[i + 1]))
        {
            i++;
            fractionStart = i;
            while (i < value.Length && char.IsAsciiDigit(value[i]))
            {
                i++;
            }

            fractionEnd = i;
        }

        if (integerEnd == integerStart && fractionEnd == fractionStart)
            return false;

        long exponent = 0;
        if (i < value.Length && value[i] is 'e' or 'E')
        {
            var j = i + 1;
            var negativeExponent = false;
            if (j < value.Length && value[j] is '+' or '-')
            {
                negativeExponent = value[j] == '-';
                j++;
            }

            if (j < value.Length && char.IsAsciiDigit(value[j]))
            {
                while (j < value.Length && char.IsAsciiDigit(value[j]))
                {
                    exponent = Math.Min((exponent * 10) + (value[j] - '0'), MaxExponent);
                    j++;
                }

                if (negativeExponent)
                {
                    exponent = -exponent;
                }

                i = j;
            }
        }

        // The significant digits: the integer and fractional digits, without the leading and trailing zeros
        var integerDigits = value[integerStart..integerEnd];
        var fractionDigits = value[fractionStart..fractionEnd];
        exponent -= fractionDigits.Length;
        Span<char> buffer = integerDigits.Length + fractionDigits.Length <= 256 ? stackalloc char[integerDigits.Length + fractionDigits.Length] : new char[integerDigits.Length + fractionDigits.Length];
        integerDigits.CopyTo(buffer);
        fractionDigits.CopyTo(buffer[integerDigits.Length..]);
        ReadOnlySpan<char> digits = buffer.TrimStart('0');
        var length = digits.Length;
        digits = digits.TrimEnd('0');
        exponent += length - digits.Length;
        if (digits.Length > MaxDigits)
            return false;

        position = i;
        if (digits.IsEmpty)
            return true;

        var mantissa = digits.Length <= 18
            ? new BigInteger(long.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture))
            : BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
        result = new SvgDecimal(negative ? -mantissa : mantissa, (int)Math.Clamp(exponent, -2 * MaxExponent, 2 * MaxExponent));
        return true;
    }

    public static SvgDecimal operator +(SvgDecimal left, SvgDecimal right)
    {
        if (left.IsZero)
            return right;

        if (right.IsZero)
            return left;

        var exponent = Math.Min(left.Exponent, right.Exponent);
        var mantissa = (left.Mantissa * BigInteger.Pow(10, left.Exponent - exponent)) + (right.Mantissa * BigInteger.Pow(10, right.Exponent - exponent));
        return new SvgDecimal(mantissa, exponent);
    }

    public static SvgDecimal operator -(SvgDecimal value) => value.IsZero ? value : new SvgDecimal(-value.Mantissa, value.Exponent);

    public static SvgDecimal operator -(SvgDecimal left, SvgDecimal right) => left + (-right);

    public static SvgDecimal operator *(SvgDecimal left, SvgDecimal right) => left.IsZero || right.IsZero ? Zero : new SvgDecimal(left.Mantissa * right.Mantissa, left.Exponent + right.Exponent);

    public static bool operator ==(SvgDecimal left, SvgDecimal right) => left.Equals(right);

    public static bool operator !=(SvgDecimal left, SvgDecimal right) => !left.Equals(right);

    public static SvgDecimal Add(SvgDecimal left, SvgDecimal right) => left + right;

    public static SvgDecimal Subtract(SvgDecimal left, SvgDecimal right) => left - right;

    public static SvgDecimal Negate(SvgDecimal value) => -value;

    public static SvgDecimal Multiply(SvgDecimal left, SvgDecimal right) => left * right;

    public SvgDecimal Abs() => Sign < 0 ? -this : this;

    /// <summary>
    /// Returns the closest value with at most <paramref name="digits"/> digits after the decimal point. When two values are as
    /// close, the highest one is returned, whatever the sign: two values keep their difference when it has no more digits.
    /// </summary>
    public SvgDecimal Round(int digits)
    {
        if (Exponent >= -digits)
            return this;

        // A value that is much lower than the last digit: the sum below would have a lot of digits
        if (BigInteger.Log10(BigInteger.Abs(Mantissa)) + Exponent < -digits - 1)
            return Zero;

        return (this + new SvgDecimal(5, -digits - 1)).Floor(digits);
    }

    /// <summary>Returns the highest value with at most <paramref name="digits"/> digits after the decimal point that is not greater than the value (see <see cref="IsArithmeticSafe"/>).</summary>
    public SvgDecimal Floor(int digits)
    {
        if (Exponent >= -digits)
            return this;

        var quotient = BigInteger.DivRem(Mantissa, BigInteger.Pow(10, -digits - Exponent), out var remainder);
        return new SvgDecimal(remainder.Sign < 0 ? quotient - 1 : quotient, -digits);
    }

    /// <summary>Returns the lowest value with at most <paramref name="digits"/> digits after the decimal point that is not lower than the value (see <see cref="IsArithmeticSafe"/>).</summary>
    public SvgDecimal Ceiling(int digits) => -(-this).Floor(digits);

    public double ToDouble() => double.Parse(ToString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    public bool Equals(SvgDecimal other) => Exponent == other.Exponent && Mantissa.Equals(other.Mantissa);

    public override bool Equals([NotNullWhen(true)] object? obj) => obj is SvgDecimal other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Mantissa, Exponent);

    /// <summary>
    /// Returns the shortest text of the value: without the leading zero of the integer part (<c>.5</c>), and with an exponent
    /// when it is shorter (<c>1e3</c>, <c>12e-5</c>). Zero is written <c>0</c>, without sign.
    /// </summary>
    public override string ToString()
    {
        if (IsZero)
            return "0";

        var digits = BigInteger.Abs(Mantissa).ToString(CultureInfo.InvariantCulture);
        var sign = Mantissa.Sign < 0 ? "-" : "";
        var exponent = Exponent;
        var integerDigitCount = digits.Length + exponent;
        var plainLength = exponent >= 0 ? digits.Length + exponent : integerDigitCount > 0 ? digits.Length + 1 : 1 - exponent;
        var exponentText = exponent.ToString(CultureInfo.InvariantCulture);
        if (exponent != 0 && digits.Length + 1 + exponentText.Length < plainLength)
            return sign + digits + "e" + exponentText;

        if (exponent >= 0)
            return sign + digits + new string('0', exponent);

        if (integerDigitCount > 0)
            return sign + digits[..integerDigitCount] + "." + digits[integerDigitCount..];

        return sign + "." + new string('0', -integerDigitCount) + digits;
    }
}
