using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The hash codes of the keys that a script chooses freely (the numbers, the array indices), in the hash tables of the
/// engine. They depend on a random seed of the process: a script that could compute the keys of a bucket would make each
/// lookup visit all the entries.
/// </summary>
/// <remarks>
/// The hash is the "folded multiply" of wyhash: the xor of the two halves of the 128-bit product of the key, xored with a
/// first secret, by a second one. The two secrets take part in the choice of the bucket: xoring a seed with the result of a
/// function that a script can invert would keep the keys of a bucket together. Nothing that a script can observe depends on
/// the hash codes: the tables enumerate their entries in insertion order.
/// </remarks>
internal static class KeyHash
{
    private static readonly ulong Seed = CreateSecret();
    private static readonly ulong Multiplier = CreateSecret() | 1;

    /// <summary>Gets the hash code of a number: all the NaN values have the same, and +0 and -0 too.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FromNumber(double value)
    {
        var bits = BitConverter.DoubleToUInt64Bits(value);

        // NaN and the zeros, as double.GetHashCode
        if (((bits - 1) & ~(1UL << 63)) >= 0x7FF0_0000_0000_0000UL)
        {
            bits &= 0x7FF0_0000_0000_0000UL;
        }

        return Mix(bits, Seed, Multiplier);
    }

    /// <summary>Gets the hash code of an array index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FromIndex(uint index) => Mix(index, Seed, Multiplier);

    /// <summary>Mixes a hash code whose low bits a script may choose (e.g. the one of a small BigInt is its value).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FromHashCode(int hashCode) => Mix((uint)hashCode, Seed, Multiplier);

    /// <summary>The hash function, for given secrets (the multiplier is odd).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Mix(ulong value, ulong seed, ulong multiplier)
    {
        var high = Math.BigMul(value ^ seed, multiplier, out var low);
        return (int)(high ^ low);
    }

    private static ulong CreateSecret()
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        RandomNumberGenerator.Fill(bytes);
        return BitConverter.ToUInt64(bytes);
    }
}
