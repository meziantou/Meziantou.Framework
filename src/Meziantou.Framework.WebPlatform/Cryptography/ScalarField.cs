using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Meziantou.Framework.WebPlatform.Cryptography;

/// <summary>
/// The arithmetic modulo the order L of the base point of an Edwards curve, on little-endian scalars (RFC 8032). The
/// operations run in a time that depends only on the lengths of their operands, not on their values: they use fixed-width
/// 32-bit limbs, a schoolbook multiplication and a bit-by-bit reduction whose conditional subtractions are masks.
/// </summary>
internal sealed class ScalarField
{
    // The largest operands: the 114-byte hashes of Ed448 and the products of two 57-byte scalars plus a scalar
    private const int MaxLimbs = 32;

    // The limbs of L, followed by a zero limb so that the subtraction covers the extra limb of the remainder
    private readonly uint[] _modulus;

    public ScalarField(BigInteger modulus, int scalarSize)
    {
        var bytes = modulus.ToByteArray(isUnsigned: true, isBigEndian: false);
        var limbCount = (bytes.Length + 3) / 4;
        _modulus = new uint[limbCount + 1];
        for (var i = 0; i < bytes.Length; i++)
        {
            _modulus[i / 4] |= (uint)bytes[i] << (8 * (i % 4));
        }

        ScalarSize = scalarSize;
    }

    /// <summary>The length, in bytes, of the scalars that the operations write.</summary>
    public int ScalarSize { get; }

    /// <summary>Writes <paramref name="value"/> mod L to <paramref name="destination"/>.</summary>
    public void Reduce(ReadOnlySpan<byte> value, Span<byte> destination)
    {
        Span<uint> limbs = stackalloc uint[MaxLimbs];
        var valueLimbs = limbs[..ToLimbs(value, limbs)];
        ReduceLimbs(valueLimbs, destination);
        limbs.Clear();
    }

    /// <summary>Writes (<paramref name="a"/> * <paramref name="b"/> + <paramref name="c"/>) mod L to <paramref name="destination"/>.</summary>
    public void MultiplyAdd(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c, Span<byte> destination)
    {
        Span<uint> buffer = stackalloc uint[MaxLimbs * 3];
        var aLimbs = buffer[..ToLimbs(a, buffer[..MaxLimbs])];
        var bLimbs = buffer.Slice(MaxLimbs, ToLimbs(b, buffer.Slice(MaxLimbs, MaxLimbs)));
        var productLength = aLimbs.Length + bLimbs.Length + 1;
        if (productLength > MaxLimbs || (c.Length + 3) / 4 > productLength)
        {
            throw new ArgumentException("The operands are too long.", nameof(a));
        }

        var product = buffer.Slice(MaxLimbs * 2, productLength);
        product.Clear();
        for (var i = 0; i < aLimbs.Length; i++)
        {
            ulong carry = 0;
            for (var j = 0; j < bLimbs.Length; j++)
            {
                var value = ((ulong)aLimbs[i] * bLimbs[j]) + product[i + j] + carry;
                product[i + j] = (uint)value;
                carry = value >> 32;
            }

            product[i + bLimbs.Length] = (uint)carry;
        }

        Span<uint> cLimbs = stackalloc uint[MaxLimbs];
        ToLimbs(c, cLimbs);
        ulong sum = 0;
        for (var i = 0; i < product.Length; i++)
        {
            sum += (ulong)product[i] + cLimbs[i];
            product[i] = (uint)sum;
            sum >>= 32;
        }

        ReduceLimbs(product, destination);
        buffer.Clear();
        cLimbs.Clear();
    }

    private static int ToLimbs(ReadOnlySpan<byte> value, Span<uint> limbs)
    {
        var count = (value.Length + 3) / 4;
        if (count > limbs.Length)
        {
            throw new ArgumentException("The operand is too long.", nameof(value));
        }

        limbs.Clear();
        for (var i = 0; i < value.Length; i++)
        {
            limbs[i / 4] |= (uint)value[i] << (8 * (i % 4));
        }

        return count;
    }

    // Shifts the bits of the value, from the most significant one, into a remainder r < L: r = 2r + bit, then r - L
    // replaces r when it does not borrow. 2r + bit < 2L, so one subtraction keeps r < L.
    private void ReduceLimbs(ReadOnlySpan<uint> value, Span<byte> destination)
    {
        var modulus = _modulus;
        Span<uint> remainder = stackalloc uint[modulus.Length];
        Span<uint> difference = stackalloc uint[modulus.Length];
        remainder.Clear();
        for (var bitIndex = (value.Length * 32) - 1; bitIndex >= 0; bitIndex--)
        {
            var carry = (value[bitIndex / 32] >> (bitIndex % 32)) & 1;
            for (var i = 0; i < remainder.Length; i++)
            {
                var limb = remainder[i];
                remainder[i] = (limb << 1) | carry;
                carry = limb >> 31;
            }

            ulong borrow = 0;
            for (var i = 0; i < remainder.Length; i++)
            {
                var diff = (ulong)remainder[i] - modulus[i] - borrow;
                difference[i] = (uint)diff;
                borrow = diff >> 63;
            }

            // borrow is 1 when remainder < L: keep the remainder, otherwise take the difference
            var mask = (uint)borrow - 1;
            for (var i = 0; i < remainder.Length; i++)
            {
                remainder[i] = (remainder[i] & ~mask) | (difference[i] & mask);
            }
        }

        if (destination.Length < ScalarSize)
        {
            throw new ArgumentException("The destination is too short.", nameof(destination));
        }

        destination.Clear();
        Span<byte> limbBytes = stackalloc byte[4];
        for (var i = 0; i < ScalarSize && i / 4 < remainder.Length; i += 4)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(limbBytes, remainder[i / 4]);
            limbBytes[..Math.Min(4, ScalarSize - i)].CopyTo(destination[i..]);
        }

        remainder.Clear();
        difference.Clear();
        CryptographicOperations.ZeroMemory(limbBytes);
    }
}
