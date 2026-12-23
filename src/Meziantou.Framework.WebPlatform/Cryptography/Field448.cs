using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Cryptography;

/// <summary>
/// An element of the prime field GF(2^448 - 2^224 - 1) of Curve448 and edwards448 (RFC 7748 section 4.2, RFC 8032
/// section 5.2), in radix 2^56: eight 64-bit limbs of 56 bits, multiplied with 128-bit products. The reduction uses
/// 2^448 = 2^224 + 1 (mod p).
/// </summary>
/// <remarks>
/// The limbs are loosely reduced: every operation returns limbs that are slightly larger than 2^56 at most, and only
/// <see cref="ToBytes(in Field448, Span{byte})"/> computes the canonical value (less than p). The arithmetic does not
/// branch on the values, but the multiplications are not guaranteed to run in constant time on every processor.
/// </remarks>
[InlineArray(LimbCount)]
internal struct Field448
{
    public const int EncodedSize = 56;

    private const int LimbCount = 8;
    private const ulong Mask56 = (1UL << 56) - 1;

    private ulong _limb;

    public static Field448 Zero => default;

    public static Field448 One => FromUInt64(1);

    public static Field448 FromUInt64(ulong value)
    {
        var result = default(Field448);
        result[0] = value & Mask56;
        result[1] = value >> 56;
        return result;
    }

    /// <summary>
    /// Decodes a little-endian 56-byte string (RFC 7748 section 5). The values from p to 2^448 - 1 are accepted and
    /// represent their value modulo p.
    /// </summary>
    public static Field448 FromBytes(ReadOnlySpan<byte> bytes)
    {
        var result = default(Field448);
        for (var i = 0; i < LimbCount; i++)
        {
            var limb = 0UL;
            for (var j = 6; j >= 0; j--)
            {
                limb = (limb << 8) | bytes[(i * 7) + j];
            }

            result[i] = limb;
        }

        return result;
    }

    /// <summary>Encodes the canonical value (less than p) as a little-endian 56-byte string.</summary>
    public static void ToBytes(in Field448 value, Span<byte> destination)
    {
        // Carry until every limb is less than 2^56, that is until the value is less than 2^448 (< 2p)
        var v = value;
        for (var pass = 0; pass < 4; pass++)
        {
            var carry = 0UL;
            for (var i = 0; i < LimbCount; i++)
            {
                var limb = v[i] + carry;
                v[i] = limb & Mask56;
                carry = limb >> 56;
            }

            v[0] += carry;
            v[4] += carry;
        }

        // w = v + 2^224 + 1 = v - p + 2^448: when the addition carries out of 2^448, v is at least p and w mod 2^448 is v - p
        var w = default(Field448);
        var c = 1UL;
        for (var i = 0; i < LimbCount; i++)
        {
            var limb = v[i] + c + (i == 4 ? 1UL : 0UL);
            w[i] = limb & Mask56;
            c = limb >> 56;
        }

        var mask = 0UL - c;
        for (var i = 0; i < LimbCount; i++)
        {
            var limb = (w[i] & mask) | (v[i] & ~mask);
            for (var j = 0; j < 7; j++)
            {
                destination[(i * 7) + j] = (byte)(limb >> (8 * j));
            }
        }
    }

    /// <summary>Returns whether the canonical value is odd, the "sign" of RFC 8032 section 5.2.2.</summary>
    public static bool IsOdd(in Field448 value)
    {
        Span<byte> bytes = stackalloc byte[EncodedSize];
        ToBytes(value, bytes);
        return (bytes[0] & 1) != 0;
    }

    public static bool IsZero(in Field448 value)
    {
        Span<byte> bytes = stackalloc byte[EncodedSize];
        ToBytes(value, bytes);
        return X25519.IsAllZero(bytes);
    }

    public static bool AreEqual(in Field448 a, in Field448 b) => IsZero(Subtract(a, b));

    public static Field448 Add(in Field448 a, in Field448 b)
    {
        var result = default(Field448);
        for (var i = 0; i < LimbCount; i++)
        {
            result[i] = a[i] + b[i];
        }

        Carry(ref result);
        return result;
    }

    public static Field448 Subtract(in Field448 a, in Field448 b)
    {
        // a + 4p - b: the limbs of 4p (4 * (2^56 - 1), except 4 * (2^56 - 2) for the limb of 2^224) are larger than the limbs of b
        var result = default(Field448);
        for (var i = 0; i < LimbCount; i++)
        {
            result[i] = a[i] + (i == 4 ? 0x3FFFFFFFFFFFFF8UL : 0x3FFFFFFFFFFFFFCUL) - b[i];
        }

        Carry(ref result);
        return result;
    }

    public static Field448 Negate(in Field448 a) => Subtract(Zero, a);

    // With t = 2^224, t^2 = t + 1 (mod p): (al + ah t) (bl + bh t) = (al bl + ah bh) + ((al + ah) (bl + bh) - al bl) t. The
    // products of four limbs have seven coefficients: the three last ones, of weight 2^224 or more, are folded the same way.
    public static Field448 Multiply(in Field448 a, in Field448 b)
    {
        var al0 = a[0];
        var al1 = a[1];
        var al2 = a[2];
        var al3 = a[3];
        var ah0 = a[4];
        var ah1 = a[5];
        var ah2 = a[6];
        var ah3 = a[7];
        var as0 = al0 + ah0;
        var as1 = al1 + ah1;
        var as2 = al2 + ah2;
        var as3 = al3 + ah3;
        var bl0 = b[0];
        var bl1 = b[1];
        var bl2 = b[2];
        var bl3 = b[3];
        var bh0 = b[4];
        var bh1 = b[5];
        var bh2 = b[6];
        var bh3 = b[7];
        var bs0 = bl0 + bh0;
        var bs1 = bl1 + bh1;
        var bs2 = bl2 + bh2;
        var bs3 = bl3 + bh3;

        var low0 = Math.BigMul(al0, bl0);
        var low1 = Math.BigMul(al0, bl1) + Math.BigMul(al1, bl0);
        var low2 = Math.BigMul(al0, bl2) + Math.BigMul(al1, bl1) + Math.BigMul(al2, bl0);
        var low3 = Math.BigMul(al0, bl3) + Math.BigMul(al1, bl2) + Math.BigMul(al2, bl1) + Math.BigMul(al3, bl0);
        var low4 = Math.BigMul(al1, bl3) + Math.BigMul(al2, bl2) + Math.BigMul(al3, bl1);
        var low5 = Math.BigMul(al2, bl3) + Math.BigMul(al3, bl2);
        var low6 = Math.BigMul(al3, bl3);

        var high0 = Math.BigMul(ah0, bh0);
        var high1 = Math.BigMul(ah0, bh1) + Math.BigMul(ah1, bh0);
        var high2 = Math.BigMul(ah0, bh2) + Math.BigMul(ah1, bh1) + Math.BigMul(ah2, bh0);
        var high3 = Math.BigMul(ah0, bh3) + Math.BigMul(ah1, bh2) + Math.BigMul(ah2, bh1) + Math.BigMul(ah3, bh0);
        var high4 = Math.BigMul(ah1, bh3) + Math.BigMul(ah2, bh2) + Math.BigMul(ah3, bh1);
        var high5 = Math.BigMul(ah2, bh3) + Math.BigMul(ah3, bh2);
        var high6 = Math.BigMul(ah3, bh3);

        var sum0 = Math.BigMul(as0, bs0);
        var sum1 = Math.BigMul(as0, bs1) + Math.BigMul(as1, bs0);
        var sum2 = Math.BigMul(as0, bs2) + Math.BigMul(as1, bs1) + Math.BigMul(as2, bs0);
        var sum3 = Math.BigMul(as0, bs3) + Math.BigMul(as1, bs2) + Math.BigMul(as2, bs1) + Math.BigMul(as3, bs0);
        var sum4 = Math.BigMul(as1, bs3) + Math.BigMul(as2, bs2) + Math.BigMul(as3, bs1);
        var sum5 = Math.BigMul(as2, bs3) + Math.BigMul(as3, bs2);
        var sum6 = Math.BigMul(as3, bs3);

        return Reduce(
            low0 + high0 + (sum4 - low4),
            low1 + high1 + (sum5 - low5),
            low2 + high2 + (sum6 - low6),
            low3 + high3,
            (sum0 - low0) + high4 + sum4,
            (sum1 - low1) + high5 + sum5,
            (sum2 - low2) + high6 + sum6,
            (sum3 - low3));
    }

    public static Field448 Square(in Field448 a)
    {
        var al0 = a[0];
        var al1 = a[1];
        var al2 = a[2];
        var al3 = a[3];
        var ah0 = a[4];
        var ah1 = a[5];
        var ah2 = a[6];
        var ah3 = a[7];
        var as0 = al0 + ah0;
        var as1 = al1 + ah1;
        var as2 = al2 + ah2;
        var as3 = al3 + ah3;
        var al0x2 = al0 * 2;
        var al1x2 = al1 * 2;
        var al2x2 = al2 * 2;
        var ah0x2 = ah0 * 2;
        var ah1x2 = ah1 * 2;
        var ah2x2 = ah2 * 2;
        var as0x2 = as0 * 2;
        var as1x2 = as1 * 2;
        var as2x2 = as2 * 2;

        var low0 = Math.BigMul(al0, al0);
        var low1 = Math.BigMul(al0x2, al1);
        var low2 = Math.BigMul(al0x2, al2) + Math.BigMul(al1, al1);
        var low3 = Math.BigMul(al0x2, al3) + Math.BigMul(al1x2, al2);
        var low4 = Math.BigMul(al1x2, al3) + Math.BigMul(al2, al2);
        var low5 = Math.BigMul(al2x2, al3);
        var low6 = Math.BigMul(al3, al3);

        var high0 = Math.BigMul(ah0, ah0);
        var high1 = Math.BigMul(ah0x2, ah1);
        var high2 = Math.BigMul(ah0x2, ah2) + Math.BigMul(ah1, ah1);
        var high3 = Math.BigMul(ah0x2, ah3) + Math.BigMul(ah1x2, ah2);
        var high4 = Math.BigMul(ah1x2, ah3) + Math.BigMul(ah2, ah2);
        var high5 = Math.BigMul(ah2x2, ah3);
        var high6 = Math.BigMul(ah3, ah3);

        var sum0 = Math.BigMul(as0, as0);
        var sum1 = Math.BigMul(as0x2, as1);
        var sum2 = Math.BigMul(as0x2, as2) + Math.BigMul(as1, as1);
        var sum3 = Math.BigMul(as0x2, as3) + Math.BigMul(as1x2, as2);
        var sum4 = Math.BigMul(as1x2, as3) + Math.BigMul(as2, as2);
        var sum5 = Math.BigMul(as2x2, as3);
        var sum6 = Math.BigMul(as3, as3);

        return Reduce(
            low0 + high0 + (sum4 - low4),
            low1 + high1 + (sum5 - low5),
            low2 + high2 + (sum6 - low6),
            low3 + high3,
            (sum0 - low0) + high4 + sum4,
            (sum1 - low1) + high5 + sum5,
            (sum2 - low2) + high6 + sum6,
            (sum3 - low3));
    }

    /// <summary>Computes a^(p-2), the inverse of a (0 for 0): p - 2 = 4 * (p-3)/4 + 1.</summary>
    public static Field448 Invert(in Field448 a) => Multiply(Square(PowP34(a), 2), a);

    /// <summary>Computes a^((p-3)/4), used by the square root of RFC 8032 section 5.2.3: (p-3)/4 = 2^223 * (2^223 - 1) + 2^222 - 1.</summary>
    public static Field448 PowP34(in Field448 a)
    {
        // xN is a^(2^N - 1): x(M + N) = xM^(2^N) * xN
        var x2 = Multiply(Square(a), a);
        var x3 = Multiply(Square(x2), a);
        var x6 = Multiply(Square(x3, 3), x3);
        var x9 = Multiply(Square(x6, 3), x3);
        var x18 = Multiply(Square(x9, 9), x9);
        var x19 = Multiply(Square(x18), a);
        var x37 = Multiply(Square(x19, 18), x18);
        var x74 = Multiply(Square(x37, 37), x37);
        var x111 = Multiply(Square(x74, 37), x37);
        var x222 = Multiply(Square(x111, 111), x111);
        var x223 = Multiply(Square(x222), a);
        return Multiply(Square(x223, 223), x222);
    }

    /// <summary>Returns <paramref name="b"/> when the mask has all its bits set, and <paramref name="a"/> when it is 0, without branching on it.</summary>
    public static Field448 Select(in Field448 a, in Field448 b, ulong mask)
    {
        var result = a;
        for (var i = 0; i < LimbCount; i++)
        {
            result[i] ^= mask & (a[i] ^ b[i]);
        }

        return result;
    }

    /// <summary>Swaps a and b when <paramref name="swap"/> is 1, without branching on it.</summary>
    public static void ConditionalSwap(ref Field448 a, ref Field448 b, ulong swap)
    {
        var mask = 0UL - swap;
        for (var i = 0; i < LimbCount; i++)
        {
            var t = mask & (a[i] ^ b[i]);
            a[i] ^= t;
            b[i] ^= t;
        }
    }

    // a^(2^count)
    private static Field448 Square(in Field448 a, int count)
    {
        var result = a;
        for (var i = 0; i < count; i++)
        {
            result = Square(result);
        }

        return result;
    }

    // The coefficients are less than 2^119: the carries fit in 64 bits
    private static Field448 Reduce(UInt128 r0, UInt128 r1, UInt128 r2, UInt128 r3, UInt128 r4, UInt128 r5, UInt128 r6, UInt128 r7)
    {
        r1 += (ulong)(r0 >> 56);
        r2 += (ulong)(r1 >> 56);
        r3 += (ulong)(r2 >> 56);
        r4 += (ulong)(r3 >> 56);
        r5 += (ulong)(r4 >> 56);
        r6 += (ulong)(r5 >> 56);
        r7 += (ulong)(r6 >> 56);

        // The carry out of 2^448 is added to the limbs 0 and 4
        var carry = (ulong)(r7 >> 56);
        var l0 = ((ulong)r0 & Mask56) + carry;
        var l4 = ((ulong)r4 & Mask56) + carry;
        var result = default(Field448);
        result[0] = l0 & Mask56;
        result[1] = ((ulong)r1 & Mask56) + (l0 >> 56);
        result[2] = (ulong)r2 & Mask56;
        result[3] = (ulong)r3 & Mask56;
        result[4] = l4 & Mask56;
        result[5] = ((ulong)r5 & Mask56) + (l4 >> 56);
        result[6] = (ulong)r6 & Mask56;
        result[7] = (ulong)r7 & Mask56;
        return result;
    }

    private static void Carry(ref Field448 value)
    {
        var carry = 0UL;
        for (var i = 0; i < LimbCount; i++)
        {
            var limb = value[i] + carry;
            value[i] = limb & Mask56;
            carry = limb >> 56;
        }

        value[0] += carry;
        value[4] += carry;
    }
}
