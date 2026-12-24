using System.Globalization;
#if !NET
using System.Numerics;
#endif

namespace Meziantou.Framework.WasmEngine.Text;

/// <summary>The numbers of the text format (https://webassembly.github.io/spec/core/text/values.html).</summary>
internal static class WatNumbers
{
    // An exponent beyond the number of digits that a text can have: a larger exponent gives the same result
    private const long MaxExponent = 1L << 50;

    /// <summary>Parses an unsigned integer (<c>u32</c>, <c>u64</c>), or returns false.</summary>
    public static bool TryParseUnsigned(ReadOnlySpan<char> text, ulong max, out ulong value) => TryParseMagnitude(text, out value) && value <= max;

    /// <summary>Parses the digits of a hexadecimal number, without prefix, or returns false.</summary>
    public static bool TryParseHexDigits(ReadOnlySpan<char> digits, ulong max, out ulong value) => TryParseDigits(digits, radix: 16, out value) && value <= max;

    /// <summary>Parses an integer of <paramref name="bits"/> bits: a signed value in [-2^(n-1), 2^(n-1)) or an unsigned value in [0, 2^n).</summary>
    public static bool TryParseInteger(ReadOnlySpan<char> text, int bits, out long value)
    {
        value = 0;
        if (text.Length == 0)
            return false;

        var negative = text[0] == '-';
        var signed = text[0] is '+' or '-';
        if (!TryParseMagnitude(signed ? text[1..] : text, out var magnitude))
            return false;

        var signBit = 1UL << (bits - 1);
        if (negative)
        {
            if (magnitude > signBit)
                return false;

            value = unchecked(-(long)magnitude);
            return true;
        }

        // An explicit '+' is a signed value
        if (magnitude > (signed ? signBit - 1 : signBit - 1 + signBit))
            return false;

        // Sign-extend the value of n bits
        value = unchecked((long)magnitude) << (64 - bits) >> (64 - bits);
        return true;
    }

    /// <summary>Parses an integer without sign, or returns false when it is malformed or does not fit in 64 bits.</summary>
    private static bool TryParseMagnitude(ReadOnlySpan<char> text, out ulong magnitude)
        => text.StartsWith("0x".AsSpan(), StringComparison.Ordinal) ? TryParseDigits(text[2..], radix: 16, out magnitude) : TryParseDigits(text, radix: 10, out magnitude);

    /// <summary>Parses a non-empty sequence of digits; an underscore is between two digits.</summary>
    private static bool TryParseDigits(ReadOnlySpan<char> digits, uint radix, out ulong value)
    {
        value = 0;
        var limit = ulong.MaxValue / radix;
        var afterDigit = false;
        foreach (var c in digits)
        {
            if (c == '_')
            {
                if (!afterDigit)
                    return false;

                afterDigit = false;
                continue;
            }

            if (!TryGetDigit(c, radix, out var digit) || value > limit)
                return false;

            var next = unchecked((value * radix) + digit);
            if (next < digit)
                return false;

            value = next;
            afterDigit = true;
        }

        return afterDigit;
    }

    private static bool TryGetDigit(char c, uint radix, out uint digit)
    {
        digit = unchecked((uint)(c - '0'));
        if (digit <= 9)
            return true;

        // The bit 0x20 makes a letter lower case
        digit = unchecked((uint)((c | 0x20) - 'a')) + 10;
        return radix == 16 && digit is >= 10 and <= 15;
    }

    public static bool TryParseF32(ReadOnlySpan<char> text, out uint bits)
    {
        bits = 0;
        if (!TryParseFloat(text, mantissaBits: 23, exponentBits: 8, out var result))
            return false;

        bits = (uint)result;
        return true;
    }

    public static bool TryParseF64(ReadOnlySpan<char> text, out ulong bits) => TryParseFloat(text, mantissaBits: 52, exponentBits: 11, out bits);

    private static bool TryParseFloat(ReadOnlySpan<char> text, int mantissaBits, int exponentBits, out ulong bits)
    {
        bits = 0;
        if (text.Length == 0)
            return false;

        var sign = text[0] == '-' ? 1UL << (mantissaBits + exponentBits) : 0;
        var body = text[0] is '+' or '-' ? text[1..] : text;
        var exponentMask = ((1UL << exponentBits) - 1) << mantissaBits;
        if (body.SequenceEqual("inf".AsSpan()))
        {
            bits = sign | exponentMask;
            return true;
        }

        if (body.SequenceEqual("nan".AsSpan()))
        {
            bits = sign | exponentMask | (1UL << (mantissaBits - 1));
            return true;
        }

        if (body.StartsWith("nan:0x".AsSpan(), StringComparison.Ordinal))
        {
            if (!TryParseHexDigits(body[6..], (1UL << mantissaBits) - 1, out var payload) || payload == 0)
                return false;

            bits = sign | exponentMask | payload;
            return true;
        }

        ulong magnitude;
        if (body.StartsWith("0x".AsSpan(), StringComparison.Ordinal))
        {
            // The value is mantissa * 2^exponent
            if (!TryParseHexFloat(body[2..], out var mantissa, out var inexact, out var exponent) || !TryRound(mantissa, inexact, exponent, mantissaBits, exponentBits, out magnitude))
                return false;
        }
        else if (!TryParseDecimalFloat(body, mantissaBits, exponentBits, out magnitude))
        {
            return false;
        }

        bits = sign | magnitude;
        return true;
    }

    /// <summary>
    /// Reads the digits of a float without prefix and sign: <c>digits (. digits?)? (exponentChar sign? digits)?</c>, where an
    /// underscore is between two digits. The digits start at 0 and end at <paramref name="digitsEnd"/>.
    /// </summary>
    private static bool TryReadFloatParts(ReadOnlySpan<char> text, uint radix, char exponentChar, out int digitsEnd, out bool hasUnderscore, out long exponent)
    {
        digitsEnd = text.Length;
        exponent = 0;
        hasUnderscore = false;
        var afterDigit = false;
        var inFraction = false;
        var index = 0;
        for (; index < text.Length; index++)
        {
            var c = text[index];
            if (TryGetDigit(c, radix, out _))
            {
                afterDigit = true;
            }
            else if (c == '_' && afterDigit)
            {
                afterDigit = false;
                hasUnderscore = true;
            }
            else if (c == '.' && afterDigit && !inFraction)
            {
                afterDigit = false;
                inFraction = true;
            }
            else
            {
                break;
            }
        }

        // The integer part is not empty, and the fraction can be empty
        if (index == 0 || (!afterDigit && text[index - 1] != '.'))
            return false;

        digitsEnd = index;
        if (index == text.Length)
            return true;

        if ((text[index] | 0x20) != exponentChar)
            return false;

        index++;
        var negative = index < text.Length && text[index] == '-';
        if (index < text.Length && text[index] is '+' or '-')
        {
            index++;
        }

        afterDigit = false;
        for (; index < text.Length; index++)
        {
            if (TryGetDigit(text[index], radix: 10, out var digit))
            {
                exponent = Math.Min((exponent * 10) + digit, MaxExponent);
                afterDigit = true;
            }
            else if (text[index] == '_' && afterDigit)
            {
                afterDigit = false;
                hasUnderscore = true;
            }
            else
            {
                return false;
            }
        }

        if (negative)
        {
            exponent = -exponent;
        }

        return afterDigit;
    }

    /// <summary>
    /// Parses a hexadecimal float: its value is <paramref name="mantissa"/> * 2^<paramref name="exponent"/>. When the mantissa has
    /// more than 60 bits, the following digits are dropped, and <paramref name="inexact"/> is whether one of them is not zero.
    /// </summary>
    private static bool TryParseHexFloat(ReadOnlySpan<char> text, out ulong mantissa, out bool inexact, out long exponent)
    {
        mantissa = 0;
        inexact = false;
        if (!TryReadFloatParts(text, radix: 16, 'p', out var digitsEnd, out _, out exponent))
            return false;

        var inFraction = false;
        foreach (var c in text[..digitsEnd])
        {
            if (c == '.')
            {
                inFraction = true;
            }
            else if (c != '_')
            {
                _ = TryGetDigit(c, radix: 16, out var digit);
                var dropped = mantissa >> 60 != 0;
                if (dropped)
                {
                    inexact |= digit != 0;
                }
                else
                {
                    mantissa = (mantissa << 4) | digit;
                }

                if (dropped != inFraction)
                {
                    exponent += dropped ? 4 : -4;
                }
            }
        }

        return true;
    }

    /// <summary>The position of the highest bit of a value that is not zero.</summary>
    public static int Log2(ulong value)
    {
#if NET
        return System.Numerics.BitOperations.Log2(value);
#else
        var result = 0;
        while ((value >>= 1) != 0)
        {
            result++;
        }

        return result;
#endif
    }

    /// <summary>
    /// Rounds mantissa * 2^exponent to the nearest float (ties to even): returns false when it is too large. When
    /// <paramref name="inexact"/> is true, the value is a little larger, and the mantissa has more than 60 bits.
    /// </summary>
    private static bool TryRound(ulong mantissa, bool inexact, long exponent, int mantissaBits, int exponentBits, out ulong bits)
    {
        bits = 0;
        if (mantissa == 0)
            return true;

        var bias = (1 << (exponentBits - 1)) - 1;

        // The exponent of the leading bit, and the exponent of the last bit that the float keeps
        var leading = exponent + Log2(mantissa);
        var lastKept = Math.Max(leading - mantissaBits, 1 - bias - mantissaBits);
        var shift = lastKept - exponent;
        ulong kept;
        if (shift > 64)
        {
            kept = 0;
        }
        else if (shift > 0)
        {
            kept = shift == 64 ? 0 : mantissa >> (int)shift;
            var half = 1UL << (int)(shift - 1);
            var dropped = mantissa & (half | (half - 1));
            if (dropped > half || (dropped == half && (inexact || (kept & 1) != 0)))
            {
                kept++;
            }
        }
        else
        {
            kept = mantissa << (int)-shift;
        }

        // The rounding can carry into a new leading bit
        if (kept >> (mantissaBits + 1) != 0)
        {
            kept >>= 1;
            lastKept++;
        }

        if (kept >> mantissaBits == 0)
        {
            // A subnormal number (or zero)
            bits = kept;
            return true;
        }

        var biasedExponent = lastKept + mantissaBits + bias;
        if (biasedExponent >= (1 << exponentBits) - 1)
            return false;

        bits = ((ulong)biasedExponent << mantissaBits) | (kept & ((1UL << mantissaBits) - 1));
        return true;
    }

#if NET
    private static bool TryParseDecimalFloat(ReadOnlySpan<char> text, int mantissaBits, int exponentBits, out ulong bits)
    {
        bits = 0;
        if (!TryReadFloatParts(text, radix: 10, 'e', out _, out var hasUnderscore, out _))
            return false;

        if (hasUnderscore)
        {
            text = text.ToString().Replace("_", "", StringComparison.Ordinal).AsSpan();
        }

        if (mantissaBits == 23)
        {
            var single = float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            bits = BitConverter.SingleToUInt32Bits(single);
            return !float.IsInfinity(single);
        }

        _ = exponentBits;
        var value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        bits = BitConverter.DoubleToUInt64Bits(value);
        return !double.IsInfinity(value);
    }
#else
    // The source generator can run on .NET Framework, whose float.Parse and double.Parse do not always return the nearest number
    private static bool TryParseDecimalFloat(ReadOnlySpan<char> text, int mantissaBits, int exponentBits, out ulong bits)
    {
        // More digits than the exact value of the middle of two numbers has
        const int MaxDigits = 800;
        bits = 0;
        if (!TryReadFloatParts(text, radix: 10, 'e', out var digitsEnd, out _, out var exponent))
            return false;

        // The value is digits * 10^exponent
        var digits = BigInteger.Zero;
        var digitCount = 0;
        var inFraction = false;
        var inexact = false;
        foreach (var c in text[..digitsEnd])
        {
            if (c == '.')
            {
                inFraction = true;
            }
            else if (c != '_')
            {
                var dropped = digitCount == MaxDigits;
                if (dropped)
                {
                    inexact |= c != '0';
                }
                else if (digitCount > 0 || c != '0')
                {
                    digits = (digits * 10) + (c - '0');
                    digitCount++;
                }

                if (dropped != inFraction)
                {
                    exponent += dropped ? 1 : -1;
                }
            }
        }

        if (digits.IsZero || digitCount + exponent < -400)
            return true;

        if (digitCount + exponent > 400)
            return false;

        // The first 64 bits of the value
        var numerator = exponent > 0 ? digits * BigInteger.Pow(10, (int)exponent) : digits;
        var denominator = exponent < 0 ? BigInteger.Pow(10, (int)-exponent) : BigInteger.One;
        var binaryExponent = GetBitLength(numerator) - GetBitLength(denominator) - 63;
        if (binaryExponent > 0)
        {
            denominator <<= binaryExponent;
        }
        else
        {
            numerator <<= -binaryExponent;
        }

        // The quotient has 63 or 64 bits
        var mantissa = (ulong)BigInteger.DivRem(numerator, denominator, out var remainder);
        return TryRound(mantissa, inexact || !remainder.IsZero, binaryExponent, mantissaBits, exponentBits, out bits);
    }

    private static int GetBitLength(BigInteger value)
    {
        // The bytes are in little-endian order; the last one can be the zero of the sign
        var bytes = value.ToByteArray();
        var last = bytes.Length - 1;
        if (last > 0 && bytes[last] == 0)
        {
            last--;
        }

        return (last * 8) + Log2(bytes[last]) + 1;
    }
#endif
}
