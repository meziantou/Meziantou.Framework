using System.Buffers.Binary;
using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Cryptography;

/// <summary>
/// The multiplication of the generator of a NIST prime curve, y^2 = x^3 - 3x + b (<see cref="EcCurve"/>), by a secret scalar.
/// </summary>
/// <remarks>
/// The field elements have a fixed number of 64-bit limbs, in Montgomery form (x * 2^(64 * limbs) mod p), and are always reduced
/// with a mask. The points are in projective coordinates (X:Y:Z), with x = X/Z and y = Y/Z, and use the complete addition
/// formula of "Complete addition formulas for prime order elliptic curves" (Renes, Costello, Batina,
/// https://eprint.iacr.org/2015/1060, algorithm 4), which is also valid for the doublings and the point at infinity (0:1:0).
/// The operations, the branches and the addresses do not depend on the scalar.
/// </remarks>
internal sealed class EcGeneratorMultiplier
{
    private const int WindowSize = 4;
    private const int TableLength = 1 << WindowSize;

    // P-521: 9 limbs
    private const int MaxLimbCount = 9;

    private readonly BigInteger _p;
    private readonly int _limbCount;
    private readonly ulong[] _modulus;
    private readonly ulong _modulusInverse; // -1/p mod 2^64
    private readonly ulong[] _montgomeryFactor; // 2^(128 * limbs) mod p
    private readonly ulong[] _b;
    private readonly byte[] _inverseExponent; // p - 2, big-endian

    // The multiples of the generator, from 0 to 15: the 3 coordinates of a point follow each other
    private readonly ulong[] _table;

    public EcGeneratorMultiplier(BigInteger p, BigInteger b, (BigInteger X, BigInteger Y) generator)
    {
        _p = p;
        _limbCount = (int)((p.GetBitLength() + 63) / 64);
        _modulus = ToLimbs(p);

        // Newton's iteration: each step doubles the number of correct low bits of 1/p
        var inverse = _modulus[0];
        for (var i = 0; i < 6; i++)
        {
            inverse *= 2 - (_modulus[0] * inverse);
        }

        _modulusInverse = 0 - inverse;
        _montgomeryFactor = ToLimbs((BigInteger.One << (128 * _limbCount)) % p);
        _b = ToMontgomery(b);
        _inverseExponent = (p - 2).ToByteArray(isUnsigned: true, isBigEndian: true);

        _table = new ulong[TableLength * PointLength];
        ToMontgomery(BigInteger.One).CopyTo(_table, _limbCount);
        ToProjective(generator, _table.AsSpan(PointLength, PointLength));
        for (var i = 2; i < TableLength; i++)
        {
            Add(_table.AsSpan((i - 1) * PointLength, PointLength), _table.AsSpan(PointLength, PointLength), _table.AsSpan(i * PointLength, PointLength));
        }
    }

    private int PointLength => 3 * _limbCount;

    /// <summary>
    /// scalar * G, or scalar * G + addend, in affine coordinates, or null for the point at infinity. The scalar is big-endian;
    /// it does not have to be less than the order.
    /// </summary>
    public (BigInteger X, BigInteger Y)? Multiply(ReadOnlySpan<byte> scalar, (BigInteger X, BigInteger Y)? addend = null)
    {
        Span<ulong> result = stackalloc ulong[PointLength];
        Span<ulong> entry = stackalloc ulong[PointLength];
        _table.AsSpan(0, PointLength).CopyTo(result);
        foreach (var value in scalar)
        {
            for (var shift = 8 - WindowSize; shift >= 0; shift -= WindowSize)
            {
                for (var i = 0; i < WindowSize; i++)
                {
                    Add(result, result, result);
                }

                Select((value >> shift) & (TableLength - 1), entry);
                Add(result, entry, result);
            }
        }

        if (addend is { } point)
        {
            ToProjective(point, entry);
            Add(result, entry, result);
        }

        var affine = ToAffine(result);
        result.Clear();
        entry.Clear();
        return affine;
    }

    // Every entry of the table is read
    private void Select(int index, Span<ulong> destination)
    {
        destination.Clear();
        for (var i = 0; i < TableLength; i++)
        {
            var mask = EdwardsScalar.EqualMask(index, i);
            var entry = _table.AsSpan(i * PointLength, destination.Length);
            for (var j = 0; j < entry.Length; j++)
            {
                destination[j] |= entry[j] & mask;
            }
        }
    }

    private void ToProjective((BigInteger X, BigInteger Y) point, Span<ulong> destination)
    {
        ToMontgomery(point.X).CopyTo(destination);
        ToMontgomery(point.Y).CopyTo(destination[_limbCount..]);
        ToMontgomery(BigInteger.One).CopyTo(destination[(2 * _limbCount)..]);
    }

    private (BigInteger X, BigInteger Y)? ToAffine(ReadOnlySpan<ulong> point)
    {
        // 1/Z = Z^(p - 2): the exponent is public
        var z = point[(2 * _limbCount)..];
        if (!z.ContainsAnyExcept(0UL))
            return null;

        Span<ulong> inverse = stackalloc ulong[_limbCount];
        z.CopyTo(inverse);
        var isFirst = true;
        foreach (var value in _inverseExponent)
        {
            for (var mask = 0x80; mask != 0; mask >>= 1)
            {
                if (isFirst)
                {
                    // The most significant bit that is set
                    isFirst = (value & mask) == 0;
                    continue;
                }

                Multiply(inverse, inverse, inverse);
                if ((value & mask) != 0)
                {
                    Multiply(inverse, z, inverse);
                }
            }
        }

        Span<ulong> one = stackalloc ulong[_limbCount];
        one.Clear();
        one[0] = 1;
        Span<ulong> coordinate = stackalloc ulong[_limbCount];
        Multiply(point[.._limbCount], inverse, coordinate);
        Multiply(coordinate, one, coordinate);
        var x = ToInteger(coordinate);
        Multiply(point.Slice(_limbCount, _limbCount), inverse, coordinate);
        Multiply(coordinate, one, coordinate);
        return (x, ToInteger(coordinate));
    }

    // Algorithm 4 of https://eprint.iacr.org/2015/1060 (a = -3): the names and the order of the operations are the ones of the
    // paper. The destination can be one of the operands.
    private void Add(ReadOnlySpan<ulong> p, ReadOnlySpan<ulong> q, Span<ulong> destination)
    {
        var n = _limbCount;
        Span<ulong> buffer = stackalloc ulong[8 * MaxLimbCount];
        var t0 = buffer[..n];
        var t1 = buffer.Slice(MaxLimbCount, n);
        var t2 = buffer.Slice(2 * MaxLimbCount, n);
        var t3 = buffer.Slice(3 * MaxLimbCount, n);
        var t4 = buffer.Slice(4 * MaxLimbCount, n);
        var x3 = buffer.Slice(5 * MaxLimbCount, n);
        var y3 = buffer.Slice(6 * MaxLimbCount, n);
        var z3 = buffer.Slice(7 * MaxLimbCount, n);
        var x1 = p[..n];
        var y1 = p.Slice(n, n);
        var z1 = p.Slice(2 * n, n);
        var x2 = q[..n];
        var y2 = q.Slice(n, n);
        var z2 = q.Slice(2 * n, n);

        Multiply(x1, x2, t0);
        Multiply(y1, y2, t1);
        Multiply(z1, z2, t2);
        AddField(x1, y1, t3);
        AddField(x2, y2, t4);
        Multiply(t3, t4, t3);
        AddField(t0, t1, t4);
        SubtractField(t3, t4, t3);
        AddField(y1, z1, t4);
        AddField(y2, z2, x3);
        Multiply(t4, x3, t4);
        AddField(t1, t2, x3);
        SubtractField(t4, x3, t4);
        AddField(x1, z1, x3);
        AddField(x2, z2, y3);
        Multiply(x3, y3, x3);
        AddField(t0, t2, y3);
        SubtractField(x3, y3, y3);
        Multiply(_b, t2, z3);
        SubtractField(y3, z3, x3);
        AddField(x3, x3, z3);
        AddField(x3, z3, x3);
        SubtractField(t1, x3, z3);
        AddField(t1, x3, x3);
        Multiply(_b, y3, y3);
        AddField(t2, t2, t1);
        AddField(t1, t2, t2);
        SubtractField(y3, t2, y3);
        SubtractField(y3, t0, y3);
        AddField(y3, y3, t1);
        AddField(t1, y3, y3);
        AddField(t0, t0, t1);
        AddField(t1, t0, t0);
        SubtractField(t0, t2, t0);
        Multiply(t4, y3, t1);
        Multiply(t0, y3, t2);
        Multiply(x3, z3, y3);
        AddField(y3, t2, y3);
        Multiply(t3, x3, x3);
        SubtractField(x3, t1, x3);
        Multiply(t4, z3, z3);
        Multiply(t3, t0, t1);
        AddField(z3, t1, z3);

        x3.CopyTo(destination);
        y3.CopyTo(destination[n..]);
        z3.CopyTo(destination[(2 * n)..]);
    }

    private void AddField(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> destination)
    {
        Span<ulong> sum = stackalloc ulong[MaxLimbCount];
        sum = sum[.._limbCount];
        var carry = 0UL;
        for (var i = 0; i < sum.Length; i++)
        {
            var limb = (UInt128)a[i] + b[i] + carry;
            sum[i] = (ulong)limb;
            carry = (ulong)(limb >> 64);
        }

        ReduceOnce(sum, carry, destination);
    }

    private void SubtractField(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> destination)
    {
        var modulus = _modulus;
        var borrow = 0UL;
        for (var i = 0; i < modulus.Length; i++)
        {
            var limb = (UInt128)a[i] - b[i] - borrow;
            destination[i] = (ulong)limb;
            borrow = (ulong)(limb >> 64) & 1;
        }

        // Adds p when a < b
        var mask = 0UL - borrow;
        var carry = 0UL;
        for (var i = 0; i < modulus.Length; i++)
        {
            var limb = (UInt128)destination[i] + (modulus[i] & mask) + carry;
            destination[i] = (ulong)limb;
            carry = (ulong)(limb >> 64);
        }
    }

    // The Montgomery multiplication a * b / 2^(64 * limbs) mod p, with the reduction interleaved ("CIOS")
    private void Multiply(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> destination)
    {
        var modulus = _modulus;
        var n = modulus.Length;
        a = a[..n];
        b = b[..n];
        Span<ulong> product = stackalloc ulong[MaxLimbCount + 1];
        product = product[..(n + 1)];
        product.Clear();
        for (var i = 0; i < n; i++)
        {
            var bi = b[i];
            var carry = 0UL;
            for (var j = 0; j < n; j++)
            {
                var limb = Math.BigMul(a[j], bi) + product[j] + carry;
                product[j] = (ulong)limb;
                carry = (ulong)(limb >> 64);
            }

            var top = (UInt128)product[n] + carry;

            // Adds the multiple of p that clears the lowest limb, and removes this limb
            var m = product[0] * _modulusInverse;
            carry = (ulong)((Math.BigMul(m, modulus[0]) + product[0]) >> 64);
            for (var j = 1; j < n; j++)
            {
                var limb = Math.BigMul(m, modulus[j]) + product[j] + carry;
                product[j - 1] = (ulong)limb;
                carry = (ulong)(limb >> 64);
            }

            top += carry;
            product[n - 1] = (ulong)top;
            product[n] = (ulong)(top >> 64);
        }

        ReduceOnce(product[..n], product[n], destination);
    }

    // value + carry * 2^(64 * limbs), which is less than 2p, minus p when it is at least p
    private void ReduceOnce(ReadOnlySpan<ulong> value, ulong carry, Span<ulong> destination)
    {
        var modulus = _modulus;
        Span<ulong> difference = stackalloc ulong[MaxLimbCount];
        difference = difference[..modulus.Length];
        var borrow = 0UL;
        for (var i = 0; i < modulus.Length; i++)
        {
            var limb = (UInt128)value[i] - modulus[i] - borrow;
            difference[i] = (ulong)limb;
            borrow = (ulong)(limb >> 64) & 1;
        }

        // The value is less than p when the subtraction borrows more than the carry
        var mask = 0UL - (borrow & ~carry);
        for (var i = 0; i < modulus.Length; i++)
        {
            destination[i] = (value[i] & mask) | (difference[i] & ~mask);
        }
    }

    private ulong[] ToMontgomery(BigInteger value) => ToLimbs((value << (64 * _limbCount)) % _p);

    private ulong[] ToLimbs(BigInteger value)
    {
        var limbs = new ulong[_limbCount];
        for (var i = 0; i < limbs.Length; i++)
        {
            limbs[i] = (ulong)((value >> (64 * i)) & ulong.MaxValue);
        }

        return limbs;
    }

    private static BigInteger ToInteger(ReadOnlySpan<ulong> limbs)
    {
        Span<byte> bytes = stackalloc byte[MaxLimbCount * sizeof(ulong)];
        bytes = bytes[..(limbs.Length * sizeof(ulong))];
        for (var i = 0; i < limbs.Length; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes[(i * sizeof(ulong))..], limbs[i]);
        }

        var result = new BigInteger(bytes, isUnsigned: true, isBigEndian: false);
        bytes.Clear();
        return result;
    }
}
