namespace Meziantou.Framework.WebPlatform.Cryptography;

/// <summary>The recodings of the little-endian scalars that the multiplications of the points of the Edwards curves use.</summary>
internal static class EdwardsScalar
{
    /// <summary>
    /// Writes the digits of a scalar in radix 16, between -8 and 8: two digits for each byte. The operations do not depend on
    /// the scalar, whose most significant bit must be 0 (the last digit receives the carry).
    /// </summary>
    public static void ToSignedRadix16(ReadOnlySpan<byte> scalar, Span<sbyte> digits)
    {
        for (var i = 0; i < scalar.Length; i++)
        {
            digits[2 * i] = (sbyte)(scalar[i] & 15);
            digits[(2 * i) + 1] = (sbyte)(scalar[i] >> 4);
        }

        var carry = 0;
        var last = (2 * scalar.Length) - 1;
        for (var i = 0; i < last; i++)
        {
            var digit = digits[i] + carry;
            carry = (digit + 8) >> 4;
            digits[i] = (sbyte)(digit - (carry << 4));
        }

        digits[last] = (sbyte)(digits[last] + carry);
    }

    /// <summary>
    /// Writes the digits of a scalar in radix 2 in a sliding window form: a digit is 0 or odd, between -15 and 15, and most of
    /// them are 0. The time depends on the scalar, which must be public and less than 2^(8 * length - 1).
    /// </summary>
    public static void ToSlidingWindowVariableTime(ReadOnlySpan<byte> scalar, Span<sbyte> digits)
    {
        const int MaxDigit = 15;
        const int MaxShift = 6;
        var count = scalar.Length * 8;
        for (var i = 0; i < count; i++)
        {
            digits[i] = (sbyte)((scalar[i >> 3] >> (i & 7)) & 1);
        }

        for (var i = 0; i < count; i++)
        {
            if (digits[i] == 0)
                continue;

            // Merges the next bits into the digit: added when the digit stays small enough, else subtracted with a carry
            for (var shift = 1; shift <= MaxShift && i + shift < count; shift++)
            {
                if (digits[i + shift] == 0)
                    continue;

                var value = digits[i + shift] << shift;
                if (digits[i] + value <= MaxDigit)
                {
                    digits[i] = (sbyte)(digits[i] + value);
                    digits[i + shift] = 0;
                }
                else if (digits[i] - value >= -MaxDigit)
                {
                    digits[i] = (sbyte)(digits[i] - value);
                    var j = i + shift;
                    while (digits[j] != 0)
                    {
                        digits[j++] = 0;
                    }

                    digits[j] = 1;
                }
                else
                {
                    break;
                }
            }
        }
    }

    /// <summary>All the bits set when two small values are equal, else 0, without branching on them.</summary>
    public static ulong EqualMask(int a, int b) => 0UL - (((ulong)(uint)(a ^ b) - 1) >> 63);
}
