using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.BloomFilters;

/// <summary>
/// The pair of hashes the positions of a value are derived from.
/// </summary>
/// <remarks>
/// <para>
/// A <see cref="BloomFilter"/> and a <see cref="CountingBloomFilter"/> start from <c>Hash1</c> and <c>Hash2</c>, and call
/// <see cref="MoveToNextPosition"/> after each position, which is <c>Reduce(position, range)</c>. A
/// <see cref="BlockedBloomFilter"/> chooses the block with <c>Hash1</c> and the bits of the block with <c>Hash2</c>.
/// </para>
/// <para>
/// Both halves are 64 bits wide whatever the width of the source hash. The multiply-shift reduction can only produce as
/// many distinct positions as the accumulator has values, so 32-bit halves cap a filter at 2^32 reachable positions: a
/// 2^34-bit filter would only ever use every fourth bit, silently multiplying its false positive rate.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal readonly struct BloomFilterHash
{
    private const ulong GoldenRatio = 0x9E3779B97F4A7C15UL;

    public readonly ulong Hash1;
    public readonly ulong Hash2;

    private BloomFilterHash(ulong hash1, ulong hash2)
    {
        Hash1 = hash1;
        Hash2 = hash2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BloomFilterHash FromUInt32(uint value)
    {
        // A 32-bit hash has too little entropy to be split into two halves, so it is spread over 64 bits first.
        return FromUInt64(SplitMix64(value));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BloomFilterHash FromUInt64(ulong value)
    {
        // Splitting a 64-bit hash into two halves would leave 32-bit halves, so the step is derived by remixing the
        // whole value instead. An odd step keeps the positions from cycling before the word size is exhausted.
        return new BloomFilterHash(value, SplitMix64(value) | 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BloomFilterHash FromUInt128(UInt128 value)
    {
        var high = (ulong)(value >> 64);
        return new BloomFilterHash((ulong)value, high == 0 ? GoldenRatio : high);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BloomFilterHash FromUInt128(ulong low, ulong high)
    {
        return new BloomFilterHash(low, high == 0 ? GoldenRatio : high);
    }

    /// <summary>
    /// Moves to the next position of a value. The first position is <see cref="Hash1"/>, and the first step <see cref="Hash2"/>.
    /// </summary>
    /// <remarks>
    /// The step changes at each position. With a constant step (<c>Hash1 + i * Hash2</c>), two values whose hashes are both
    /// close share all their positions, however many there are. This adds about <c>n / m²</c> to the false positive rate
    /// of a filter of <c>n</c> values and <c>m</c> positions, more than the whole requested probability when the filter is
    /// small and the probability low.
    /// </remarks>
    // The step is multiplied by 2^21 + 1, so the lower bits of the step reach the high bits, the ones Reduce keeps, after
    // one or two positions. The factor is odd, so no bit of the step is lost. The false positive rate is the same as with
    // independent positions, like with a random 64-bit factor, but the shift and the addition cost less than the
    // multiplication: its latency is in the dependency chain of the loop, and Arm64 needs 4 instructions to load the factor.
    // Changing this method changes the positions of the values: see BloomFilterSnapshot.GetHashDerivationVersion
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void MoveToNextPosition(ref ulong position, ref ulong step)
    {
        position += step;
        step += step << 21;
    }

    /// <summary>
    /// Maps a 64-bit hash to <c>[0, range)</c> without a division: the high 64 bits of <c>hash * range</c>.
    /// </summary>
    // Math.BigMul is a JIT intrinsic (umulh on Arm64, mul on x64). The UInt128 multiplication computes the same value,
    // but the .NET 10 JIT does not always inline it, and a call in a loop makes the caller rematerialize its constants
    // for every value.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Reduce(ulong hash, ulong range) => (long)Math.BigMul(hash, range, out _);

    /// <summary>
    /// The splitmix64 finalizer, which spreads every input bit over the whole output.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong SplitMix64(ulong value)
    {
        var result = value + GoldenRatio;
        result = (result ^ (result >> 30)) * 0xBF58476D1CE4E5B9UL;
        result = (result ^ (result >> 27)) * 0x94D049BB133111EBUL;
        return result ^ (result >> 31);
    }
}
