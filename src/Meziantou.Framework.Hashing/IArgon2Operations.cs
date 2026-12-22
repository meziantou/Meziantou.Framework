using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Hashing;

/// <summary>The vector operations of the compression function of Argon2: a <typeparamref name="TVector"/> is one or several independent pairs of 64-bit words.</summary>
internal interface IArgon2Operations<TVector>
    where TVector : struct
{
    static abstract bool IsSupported { get; }

    /// <summary>The number of pairs of a vector.</summary>
    static abstract int PairCount { get; }

    /// <summary>Loads the pair <paramref name="index"/> of consecutive rows of 8 pairs.</summary>
    static abstract TVector LoadRows(ReadOnlySpan<Vector128<ulong>> rows, int index);

    /// <summary>Stores the pair <paramref name="index"/> of consecutive rows of 8 pairs.</summary>
    static abstract void StoreRows(Span<Vector128<ulong>> rows, int index, TVector value);

    static abstract TVector Xor(TVector x, TVector y);

    /// <summary>x + y + 2 * trunc(x) * trunc(y), trunc being the low 32 bits.</summary>
    static abstract TVector BlaMka(TVector x, TVector y);

    /// <summary>For each pair, the high word of x, then the low word of y.</summary>
    static abstract TVector Concatenate(TVector x, TVector y);

    static abstract TVector RotateRight32(TVector value);

    static abstract TVector RotateRight24(TVector value);

    static abstract TVector RotateRight16(TVector value);

    static abstract TVector RotateRight63(TVector value);
}
