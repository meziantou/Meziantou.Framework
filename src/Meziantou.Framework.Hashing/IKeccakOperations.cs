using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Hashing;

/// <summary>The operations of the Keccak-p[1600] permutation on one or several states: a lane of each state per 64-bit element of <typeparamref name="TVector"/>.</summary>
internal interface IKeccakOperations<TVector>
    where TVector : struct
{
    static abstract bool IsSupported { get; }

    /// <summary>The number of states.</summary>
    static abstract int StateCount { get; }

    /// <summary>The same value in every state.</summary>
    static abstract TVector Create(ulong value);

    /// <summary>Loads the lane at <paramref name="offset"/> of each state, the data of the states being <paramref name="stride"/> bytes apart.</summary>
    static abstract TVector Load(ReadOnlySpan<byte> data, int stride, int offset);

    /// <summary>Gets the lane of a state.</summary>
    static abstract ulong GetLane(TVector value, int state);

    static abstract TVector Xor(TVector a, TVector b);

    static abstract TVector Xor(TVector a, TVector b, TVector c);

    /// <summary>xor ^ ROTL(value, 1).</summary>
    static abstract TVector RotateLeft1AndXor(TVector xor, TVector value);

    /// <summary>ROTR(a ^ b, count).</summary>
    static abstract TVector XorAndRotateRight(TVector a, TVector b, [ConstantExpected(Min = 1, Max = 63)] byte count);

    /// <summary>xor ^ (value &amp; ~mask).</summary>
    static abstract TVector BitwiseClearAndXor(TVector xor, TVector value, TVector mask);
}
