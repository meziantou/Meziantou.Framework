using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Hashing;

/// <summary>
/// The Keccak-p[1600] permutation on several states at the same time, and the leaves of KangarooTwelve, which are independent
/// (RFC 9861 §3.2). <see cref="KeccakSponge.PermuteScalar"/> is the reference.
/// </summary>
internal static class KeccakVectorPermutation
{
    /// <summary>
    /// Computes the chaining values of consecutive leaves of KangarooTwelve, TurboSHAKE(S_i, 0x0B, 32 or 64), one leaf per
    /// state of <typeparamref name="TOperations"/>.
    /// </summary>
    /// <param name="leaves">The leaves, of <see cref="KangarooTwelveTree.ChunkSize"/> bytes each.</param>
    /// <param name="rate">The rate, in bytes.</param>
    /// <param name="chainingValues">The buffer that receives the chaining values, one after the other.</param>
    public static void HashLeaves<TOperations, TVector>(ReadOnlySpan<byte> leaves, int rate, Span<byte> chainingValues)
        where TOperations : struct, IKeccakOperations<TVector>
        where TVector : struct
    {
        const int LeafSize = KangarooTwelveTree.ChunkSize;
        Debug.Assert(leaves.Length == LeafSize * TOperations.StateCount);

        KeccakVectorLanes<TVector> lanes = default;
        Span<TVector> state = lanes;
        var rateLanes = rate / 8;
        var offset = 0;
        for (; offset + rate <= LeafSize; offset += rate)
        {
            for (var i = 0; i < rateLanes; i++)
            {
                state[i] = TOperations.Xor(state[i], TOperations.Load(leaves, LeafSize, offset + (i * 8)));
            }

            Permute<TOperations, TVector>(state, rounds: 12);
        }

        // The size of a leaf and the rate are multiples of 8: the last block has whole lanes, then the padding
        var remainingLanes = (LeafSize - offset) / 8;
        for (var i = 0; i < remainingLanes; i++)
        {
            state[i] = TOperations.Xor(state[i], TOperations.Load(leaves, LeafSize, offset + (i * 8)));
        }

        state[remainingLanes] = TOperations.Xor(state[remainingLanes], TOperations.Create(KangarooTwelveTree.LeafDomainSeparation));
        state[rateLanes - 1] = TOperations.Xor(state[rateLanes - 1], TOperations.Create(0x80UL << 56));
        Permute<TOperations, TVector>(state, rounds: 12);

        var chainingValueLength = chainingValues.Length / TOperations.StateCount;
        for (var leaf = 0; leaf < TOperations.StateCount; leaf++)
        {
            for (var i = 0; i < chainingValueLength / 8; i++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(chainingValues[((leaf * chainingValueLength) + (i * 8))..], TOperations.GetLane(state[i], leaf));
            }
        }

        state.Clear();
    }

    /// <summary>The last <paramref name="rounds"/> rounds of Keccak-f[1600] on every state (see <see cref="KeccakSponge.PermuteScalar"/>).</summary>
    public static void Permute<TOperations, TVector>(Span<TVector> state, int rounds)
        where TOperations : struct, IKeccakOperations<TVector>
        where TVector : struct
    {
        Permute<TOperations, TVector, TVector, VectorAccessor<TVector>>(state, rounds);
    }

    /// <summary>The last <paramref name="rounds"/> rounds of Keccak-f[1600] on one state, in the low lanes of the vectors.</summary>
    public static void PermuteSingle<TOperations>(Span<ulong> state, int rounds)
        where TOperations : struct, IKeccakOperations<Vector128<ulong>>
    {
        Permute<TOperations, Vector128<ulong>, ulong, LowLaneAccessor>(state, rounds);
    }

    private static void Permute<TOperations, TVector, TElement, TAccessor>(Span<TElement> state, int rounds)
        where TOperations : struct, IKeccakOperations<TVector>
        where TVector : struct
        where TElement : struct
        where TAccessor : struct, IAccessor<TVector, TElement>
    {
        Debug.Assert(state.Length == 25);
        state = state[..25];
        var a00 = TAccessor.Load(state[0]);
        var a01 = TAccessor.Load(state[1]);
        var a02 = TAccessor.Load(state[2]);
        var a03 = TAccessor.Load(state[3]);
        var a04 = TAccessor.Load(state[4]);
        var a05 = TAccessor.Load(state[5]);
        var a06 = TAccessor.Load(state[6]);
        var a07 = TAccessor.Load(state[7]);
        var a08 = TAccessor.Load(state[8]);
        var a09 = TAccessor.Load(state[9]);
        var a10 = TAccessor.Load(state[10]);
        var a11 = TAccessor.Load(state[11]);
        var a12 = TAccessor.Load(state[12]);
        var a13 = TAccessor.Load(state[13]);
        var a14 = TAccessor.Load(state[14]);
        var a15 = TAccessor.Load(state[15]);
        var a16 = TAccessor.Load(state[16]);
        var a17 = TAccessor.Load(state[17]);
        var a18 = TAccessor.Load(state[18]);
        var a19 = TAccessor.Load(state[19]);
        var a20 = TAccessor.Load(state[20]);
        var a21 = TAccessor.Load(state[21]);
        var a22 = TAccessor.Load(state[22]);
        var a23 = TAccessor.Load(state[23]);
        var a24 = TAccessor.Load(state[24]);

        foreach (var roundConstant in KeccakSponge.GetRoundConstants(rounds))
        {
            // θ: C[x] = A[x, 0] ^ ... ^ A[x, 4], D[x] = C[x - 1] ^ ROT(C[x + 1], 1)
            var c0 = TOperations.Xor(TOperations.Xor(a00, a05, a10), a15, a20);
            var c1 = TOperations.Xor(TOperations.Xor(a01, a06, a11), a16, a21);
            var c2 = TOperations.Xor(TOperations.Xor(a02, a07, a12), a17, a22);
            var c3 = TOperations.Xor(TOperations.Xor(a03, a08, a13), a18, a23);
            var c4 = TOperations.Xor(TOperations.Xor(a04, a09, a14), a19, a24);
            var d0 = TOperations.RotateLeft1AndXor(c4, c1);
            var d1 = TOperations.RotateLeft1AndXor(c0, c2);
            var d2 = TOperations.RotateLeft1AndXor(c1, c3);
            var d3 = TOperations.RotateLeft1AndXor(c2, c4);
            var d4 = TOperations.RotateLeft1AndXor(c3, c0);

            // ρ and π: B[y, 2x + 3y] = ROT(A[x, y] ^ D[x], r[x, y]); a rotation to the left by r is a rotation to the right by 64 - r
            var b00 = TOperations.Xor(a00, d0);
            var b16 = TOperations.XorAndRotateRight(a05, d0, 64 - 36);
            var b07 = TOperations.XorAndRotateRight(a10, d0, 64 - 3);
            var b23 = TOperations.XorAndRotateRight(a15, d0, 64 - 41);
            var b14 = TOperations.XorAndRotateRight(a20, d0, 64 - 18);
            var b10 = TOperations.XorAndRotateRight(a01, d1, 64 - 1);
            var b01 = TOperations.XorAndRotateRight(a06, d1, 64 - 44);
            var b17 = TOperations.XorAndRotateRight(a11, d1, 64 - 10);
            var b08 = TOperations.XorAndRotateRight(a16, d1, 64 - 45);
            var b24 = TOperations.XorAndRotateRight(a21, d1, 64 - 2);
            var b20 = TOperations.XorAndRotateRight(a02, d2, 64 - 62);
            var b11 = TOperations.XorAndRotateRight(a07, d2, 64 - 6);
            var b02 = TOperations.XorAndRotateRight(a12, d2, 64 - 43);
            var b18 = TOperations.XorAndRotateRight(a17, d2, 64 - 15);
            var b09 = TOperations.XorAndRotateRight(a22, d2, 64 - 61);
            var b05 = TOperations.XorAndRotateRight(a03, d3, 64 - 28);
            var b21 = TOperations.XorAndRotateRight(a08, d3, 64 - 55);
            var b12 = TOperations.XorAndRotateRight(a13, d3, 64 - 25);
            var b03 = TOperations.XorAndRotateRight(a18, d3, 64 - 21);
            var b19 = TOperations.XorAndRotateRight(a23, d3, 64 - 56);
            var b15 = TOperations.XorAndRotateRight(a04, d4, 64 - 27);
            var b06 = TOperations.XorAndRotateRight(a09, d4, 64 - 20);
            var b22 = TOperations.XorAndRotateRight(a14, d4, 64 - 39);
            var b13 = TOperations.XorAndRotateRight(a19, d4, 64 - 8);
            var b04 = TOperations.XorAndRotateRight(a24, d4, 64 - 14);

            // χ: A[x, y] = B[x, y] ^ (~B[x + 1, y] & B[x + 2, y]), and ι
            a00 = TOperations.Xor(TOperations.BitwiseClearAndXor(b00, b02, b01), TOperations.Create(roundConstant));
            a01 = TOperations.BitwiseClearAndXor(b01, b03, b02);
            a02 = TOperations.BitwiseClearAndXor(b02, b04, b03);
            a03 = TOperations.BitwiseClearAndXor(b03, b00, b04);
            a04 = TOperations.BitwiseClearAndXor(b04, b01, b00);
            a05 = TOperations.BitwiseClearAndXor(b05, b07, b06);
            a06 = TOperations.BitwiseClearAndXor(b06, b08, b07);
            a07 = TOperations.BitwiseClearAndXor(b07, b09, b08);
            a08 = TOperations.BitwiseClearAndXor(b08, b05, b09);
            a09 = TOperations.BitwiseClearAndXor(b09, b06, b05);
            a10 = TOperations.BitwiseClearAndXor(b10, b12, b11);
            a11 = TOperations.BitwiseClearAndXor(b11, b13, b12);
            a12 = TOperations.BitwiseClearAndXor(b12, b14, b13);
            a13 = TOperations.BitwiseClearAndXor(b13, b10, b14);
            a14 = TOperations.BitwiseClearAndXor(b14, b11, b10);
            a15 = TOperations.BitwiseClearAndXor(b15, b17, b16);
            a16 = TOperations.BitwiseClearAndXor(b16, b18, b17);
            a17 = TOperations.BitwiseClearAndXor(b17, b19, b18);
            a18 = TOperations.BitwiseClearAndXor(b18, b15, b19);
            a19 = TOperations.BitwiseClearAndXor(b19, b16, b15);
            a20 = TOperations.BitwiseClearAndXor(b20, b22, b21);
            a21 = TOperations.BitwiseClearAndXor(b21, b23, b22);
            a22 = TOperations.BitwiseClearAndXor(b22, b24, b23);
            a23 = TOperations.BitwiseClearAndXor(b23, b20, b24);
            a24 = TOperations.BitwiseClearAndXor(b24, b21, b20);
        }

        state[0] = TAccessor.Store(a00);
        state[1] = TAccessor.Store(a01);
        state[2] = TAccessor.Store(a02);
        state[3] = TAccessor.Store(a03);
        state[4] = TAccessor.Store(a04);
        state[5] = TAccessor.Store(a05);
        state[6] = TAccessor.Store(a06);
        state[7] = TAccessor.Store(a07);
        state[8] = TAccessor.Store(a08);
        state[9] = TAccessor.Store(a09);
        state[10] = TAccessor.Store(a10);
        state[11] = TAccessor.Store(a11);
        state[12] = TAccessor.Store(a12);
        state[13] = TAccessor.Store(a13);
        state[14] = TAccessor.Store(a14);
        state[15] = TAccessor.Store(a15);
        state[16] = TAccessor.Store(a16);
        state[17] = TAccessor.Store(a17);
        state[18] = TAccessor.Store(a18);
        state[19] = TAccessor.Store(a19);
        state[20] = TAccessor.Store(a20);
        state[21] = TAccessor.Store(a21);
        state[22] = TAccessor.Store(a22);
        state[23] = TAccessor.Store(a23);
        state[24] = TAccessor.Store(a24);
    }

    /// <summary>Loads and stores the elements of the state.</summary>
    private interface IAccessor<TVector, TElement>
    {
        static abstract TVector Load(TElement element);

        static abstract TElement Store(TVector vector);
    }

    private readonly struct VectorAccessor<TVector> : IAccessor<TVector, TVector>
        where TVector : struct
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Load(TVector element) => element;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Store(TVector vector) => vector;
    }

    private readonly struct LowLaneAccessor : IAccessor<Vector128<ulong>, ulong>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ulong> Load(ulong element) => Vector128.CreateScalar(element);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Store(Vector128<ulong> vector) => vector.ToScalar();
    }

    [InlineArray(25)]
    private struct KeccakVectorLanes<TVector>
        where TVector : struct
    {
        private TVector _element0;
    }
}
