using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Hashing;

/// <summary>The compression function G of Argon2 (RFC 9106 section 3.5).</summary>
internal static class Argon2Compression
{
    /// <summary>The compression function G: next = G(previous, reference), XOR next when <paramref name="withXor"/> is set.</summary>
    /// <remarks><paramref name="next"/> may be the same block as <paramref name="reference"/>.</remarks>
    public static void FillBlock(ReadOnlySpan<ulong> previous, ReadOnlySpan<ulong> reference, Span<ulong> next, bool withXor, Span<ulong> r, Span<ulong> z)
    {
        if (Argon2Avx512Operations.IsSupported)
        {
            FillBlockVector<Argon2Avx512Operations, Vector512<ulong>>(previous, reference, next, withXor, r);
        }
        else if (Argon2Avx2Operations.IsSupported)
        {
            FillBlockVector<Argon2Avx2Operations, Vector256<ulong>>(previous, reference, next, withXor, r);
        }
        else if (Argon2Vector128Operations.IsSupported)
        {
            FillBlockVector<Argon2Vector128Operations, Vector128<ulong>>(previous, reference, next, withXor, r);
        }
        else
        {
            FillBlockScalar(previous, reference, next, withXor, r, z);
        }
    }

    /// <summary>
    /// <see cref="FillBlock"/> on vectors, as the optimized implementation of the reference. A row or a column of the block is 8
    /// pairs of 64-bit words (A0, A1, B0, B1, C0, C1, D0, D1): the permutation P computes GB on the columns of the 4x4 matrix of
    /// words two at a time, then on its diagonals once the pairs are rotated. A vector contains the same pair of 1, 2 or 4 rows
    /// or columns, which are independent.
    /// </summary>
    internal static void FillBlockVector<TOperations, TVector>(ReadOnlySpan<ulong> previous, ReadOnlySpan<ulong> reference, Span<ulong> next, bool withXor, Span<ulong> r)
        where TOperations : struct, IArgon2Operations<TVector>
        where TVector : struct
    {
        var width = TOperations.PairCount;
        var vectorCount = Argon2Memory.WordsPerBlock / 2 / width;
        var previousVectors = unsafe(MemoryMarshal.Cast<ulong, TVector>(previous))[..vectorCount];
        var referenceVectors = unsafe(MemoryMarshal.Cast<ulong, TVector>(reference))[..vectorCount];
        var nextVectors = unsafe(MemoryMarshal.Cast<ulong, TVector>(next))[..vectorCount];
        var state = unsafe(MemoryMarshal.Cast<ulong, TVector>(r))[..vectorCount];
        var pairs = unsafe(MemoryMarshal.Cast<ulong, Vector128<ulong>>(r))[..(Argon2Memory.WordsPerBlock / 2)];

        // R = X XOR Y in the state; next receives R (XOR its previous content), to which P(R) is XORed at the end
        for (var i = 0; i < state.Length; i++)
        {
            var value = TOperations.Xor(referenceVectors[i], previousVectors[i]);
            state[i] = value;
            nextVectors[i] = withXor ? TOperations.Xor(value, nextVectors[i]) : value;
        }

        // The rows: 16 consecutive 64-bit words, 8 consecutive pairs
        for (var i = 0; i < 8; i += width)
        {
            var rows = pairs.Slice(i * 8, width * 8);
            var a0 = TOperations.LoadRows(rows, 0);
            var a1 = TOperations.LoadRows(rows, 1);
            var b0 = TOperations.LoadRows(rows, 2);
            var b1 = TOperations.LoadRows(rows, 3);
            var c0 = TOperations.LoadRows(rows, 4);
            var c1 = TOperations.LoadRows(rows, 5);
            var d0 = TOperations.LoadRows(rows, 6);
            var d1 = TOperations.LoadRows(rows, 7);
            Permute<TOperations, TVector>(ref a0, ref a1, ref b0, ref b1, ref c0, ref c1, ref d0, ref d1);
            TOperations.StoreRows(rows, 0, a0);
            TOperations.StoreRows(rows, 1, a1);
            TOperations.StoreRows(rows, 2, b0);
            TOperations.StoreRows(rows, 3, b1);
            TOperations.StoreRows(rows, 4, c0);
            TOperations.StoreRows(rows, 5, c1);
            TOperations.StoreRows(rows, 6, d0);
            TOperations.StoreRows(rows, 7, d1);
        }

        // The columns: 8 pairs of 64-bit words, 16 words apart; the pairs of consecutive columns are consecutive
        var stride = 8 / width;
        for (var i = 0; i < stride; i++)
        {
            var column = state.Slice(i, (7 * stride) + 1);
            Permute<TOperations, TVector>(
                ref column[0], ref column[stride], ref column[2 * stride], ref column[3 * stride],
                ref column[4 * stride], ref column[5 * stride], ref column[6 * stride], ref column[7 * stride]);
        }

        for (var i = 0; i < state.Length; i++)
        {
            nextVectors[i] = TOperations.Xor(nextVectors[i], state[i]);
        }
    }

    // The permutation P on the pairs (v0, v1), (v2, v3), ..., (v14, v15)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Permute<TOperations, TVector>(
        ref TVector a0Ref, ref TVector a1Ref, ref TVector b0Ref, ref TVector b1Ref,
        ref TVector c0Ref, ref TVector c1Ref, ref TVector d0Ref, ref TVector d1Ref)
        where TOperations : struct, IArgon2Operations<TVector>
        where TVector : struct
    {
        var a0 = a0Ref;
        var a1 = a1Ref;
        var b0 = b0Ref;
        var b1 = b1Ref;
        var c0 = c0Ref;
        var c1 = c1Ref;
        var d0 = d0Ref;
        var d1 = d1Ref;

        // The columns (v0, v4, v8, v12), (v1, v5, v9, v13), (v2, v6, v10, v14) and (v3, v7, v11, v15)
        Mix<TOperations, TVector>(ref a0, ref b0, ref c0, ref d0);
        Mix<TOperations, TVector>(ref a1, ref b1, ref c1, ref d1);

        // The diagonals (v0, v5, v10, v15), (v1, v6, v11, v12), (v2, v7, v8, v13) and (v3, v4, v9, v14): b becomes
        // (v5, v6), (v7, v4), c becomes (v10, v11), (v8, v9) and d becomes (v15, v12), (v13, v14)
        var b0Diagonal = TOperations.Concatenate(b0, b1);
        var b1Diagonal = TOperations.Concatenate(b1, b0);
        var d0Diagonal = TOperations.Concatenate(d1, d0);
        var d1Diagonal = TOperations.Concatenate(d0, d1);
        Mix<TOperations, TVector>(ref a0, ref b0Diagonal, ref c1, ref d0Diagonal);
        Mix<TOperations, TVector>(ref a1, ref b1Diagonal, ref c0, ref d1Diagonal);

        a0Ref = a0;
        a1Ref = a1;
        b0Ref = TOperations.Concatenate(b1Diagonal, b0Diagonal);
        b1Ref = TOperations.Concatenate(b0Diagonal, b1Diagonal);
        c0Ref = c0;
        c1Ref = c1;
        d0Ref = TOperations.Concatenate(d0Diagonal, d1Diagonal);
        d1Ref = TOperations.Concatenate(d1Diagonal, d0Diagonal);
    }

    // GB on every pair of the vectors
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Mix<TOperations, TVector>(ref TVector a, ref TVector b, ref TVector c, ref TVector d)
        where TOperations : struct, IArgon2Operations<TVector>
        where TVector : struct
    {
        a = TOperations.BlaMka(a, b);
        d = TOperations.RotateRight32(TOperations.Xor(d, a));
        c = TOperations.BlaMka(c, d);
        b = TOperations.RotateRight24(TOperations.Xor(b, c));
        a = TOperations.BlaMka(a, b);
        d = TOperations.RotateRight16(TOperations.Xor(d, a));
        c = TOperations.BlaMka(c, d);
        b = TOperations.RotateRight63(TOperations.Xor(b, c));
    }

    public static void Xor(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right, Span<ulong> destination)
    {
        var length = destination.Length;
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i <= length - Vector<ulong>.Count; i += Vector<ulong>.Count)
            {
                (new Vector<ulong>(left[i..]) ^ new Vector<ulong>(right[i..])).CopyTo(destination[i..]);
            }
        }

        for (; i < length; i++)
        {
            destination[i] = left[i] ^ right[i];
        }
    }

    /// <summary><see cref="FillBlock"/> on 64-bit words, the reference of the vector path.</summary>
    internal static void FillBlockScalar(ReadOnlySpan<ulong> previous, ReadOnlySpan<ulong> reference, Span<ulong> next, bool withXor, Span<ulong> r, Span<ulong> z)
    {
        // R = X XOR Y; the result is P(R) XOR R (XOR the previous content of the block for the passes after the first one)
        Xor(reference, previous, r);
        if (withXor)
        {
            Xor(r, next, z);
        }
        else
        {
            r.CopyTo(z);
        }

        // The slices have a constant length, so the JIT removes the bounds checks of the constant indices: one check per slice.
        // The rows: (Q_0, ..., Q_7) <- P(R_0, ..., R_7), each R_i being 16 consecutive 64-bit words
        for (var i = 0; i < 8; i++)
        {
            var row = r.Slice(i * 16, 16);
            Permute(
                ref row[0], ref row[1], ref row[2], ref row[3], ref row[4], ref row[5], ref row[6], ref row[7],
                ref row[8], ref row[9], ref row[10], ref row[11], ref row[12], ref row[13], ref row[14], ref row[15]);
        }

        // The columns: (Z_i, Z_(8+i), ..., Z_(56+i)) <- P(Q_i, Q_(8+i), ..., Q_(56+i)), each Z_j being 2 consecutive 64-bit words
        for (var i = 0; i < 8; i++)
        {
            var column = r.Slice(i * 2, 114);
            Permute(
                ref column[0], ref column[1], ref column[16], ref column[17], ref column[32], ref column[33], ref column[48], ref column[49],
                ref column[64], ref column[65], ref column[80], ref column[81], ref column[96], ref column[97], ref column[112], ref column[113]);
        }

        Xor(z, r, next);
    }

    // https://www.rfc-editor.org/rfc/rfc9106#section-3.6: the permutation P, on 8 16-byte registers (v_0, ..., v_15)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Permute(
        ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3, ref ulong v4, ref ulong v5, ref ulong v6, ref ulong v7,
        ref ulong v8, ref ulong v9, ref ulong v10, ref ulong v11, ref ulong v12, ref ulong v13, ref ulong v14, ref ulong v15)
    {
        Mix(ref v0, ref v4, ref v8, ref v12);
        Mix(ref v1, ref v5, ref v9, ref v13);
        Mix(ref v2, ref v6, ref v10, ref v14);
        Mix(ref v3, ref v7, ref v11, ref v15);
        Mix(ref v0, ref v5, ref v10, ref v15);
        Mix(ref v1, ref v6, ref v11, ref v12);
        Mix(ref v2, ref v7, ref v8, ref v13);
        Mix(ref v3, ref v4, ref v9, ref v14);
    }

    // The function GB: the mixing function of BLAKE2b with the multiplications of the 32-bit halves
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Mix(ref ulong a, ref ulong b, ref ulong c, ref ulong d)
    {
        a = a + b + (2 * (ulong)(uint)a * (uint)b);
        d = BitOperations.RotateRight(d ^ a, 32);
        c = c + d + (2 * (ulong)(uint)c * (uint)d);
        b = BitOperations.RotateRight(b ^ c, 24);
        a = a + b + (2 * (ulong)(uint)a * (uint)b);
        d = BitOperations.RotateRight(d ^ a, 16);
        c = c + d + (2 * (ulong)(uint)c * (uint)d);
        b = BitOperations.RotateRight(b ^ c, 63);
    }
}
