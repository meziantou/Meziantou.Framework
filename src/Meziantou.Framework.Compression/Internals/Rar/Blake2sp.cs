using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>
/// BLAKE2sp, the hash of the content of RAR5 entries: 8 BLAKE2s leaves (RFC 7693) that hash the interleaved 64-byte
/// blocks of the data, and a root BLAKE2s that hashes the 8 leaf digests. The digest is 32 bytes.
/// </summary>
/// <remarks>
/// The leaves compress the stripes of 512 bytes (one block per leaf) in lockstep: with AVX2, the 8 leaves are the 8 lanes
/// of a <see cref="Vector256{T}"/>. The last block of a leaf is compressed with the final flag, so a stripe is compressed
/// only once more than 448 bytes follow it (the block of the last leaf starts 448 bytes after the stripe). The bytes that
/// follow the last compressed stripe, at most 960, are hashed by <see cref="GetHash"/>.
/// </remarks>
internal sealed class Blake2sp
{
    public const int HashSize = 32;
    private const int BlockSize = 64;
    private const int Leaves = 8;
    private const int StripeSize = BlockSize * Leaves;
    private const int MaxPendingLength = StripeSize + ((Leaves - 1) * BlockSize);

    // The states of the leaves, word-major (_h[word * Leaves + leaf]): a word of the 8 leaves is a Vector256<uint>
    private readonly uint[] _h = new uint[8 * Leaves];
    private readonly byte[] _pending = new byte[MaxPendingLength];
    private readonly bool _vectorize;
    private int _pendingLength;

    // The number of bytes each leaf has compressed: the leaves compress the same number of blocks
    private ulong _counter;

    public Blake2sp()
        : this(vectorize: true)
    {
    }

    /// <param name="vectorize"><see langword="false"/> to use the scalar code even when AVX2 is supported, to compare both paths.</param>
    internal Blake2sp(bool vectorize)
    {
        _vectorize = vectorize && Avx2.IsSupported;
        for (var leaf = 0; leaf < Leaves; leaf++)
        {
            InitializeState(_h, leaf, Leaves, nodeOffset: (uint)leaf, nodeDepth: 0);
        }
    }

    private static ReadOnlySpan<uint> Iv => [0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19];

    private static ReadOnlySpan<byte> Sigma =>
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
        11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4,
        7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
        9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13,
        2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
        12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11,
        13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
        6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5,
        10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0,
    ];

    public static byte[] Hash(ReadOnlySpan<byte> data)
    {
        var hash = new Blake2sp();
        hash.Append(data);
        return hash.GetHash();
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        while (true)
        {
            if (_pendingLength is 0)
            {
                while (data.Length > MaxPendingLength)
                {
                    CompressStripe(data[..StripeSize]);
                    data = data[StripeSize..];
                }

                data.CopyTo(_pending);
                _pendingLength = data.Length;
                return;
            }

            if (_pendingLength + data.Length <= MaxPendingLength)
            {
                data.CopyTo(_pending.AsSpan(_pendingLength));
                _pendingLength += data.Length;
                return;
            }

            // More than 960 bytes are pending: the first stripe can be compressed
            if (_pendingLength >= StripeSize)
            {
                CompressStripe(_pending.AsSpan(0, StripeSize));
                _pending.AsSpan(StripeSize, _pendingLength - StripeSize).CopyTo(_pending);
                _pendingLength -= StripeSize;
            }
            else
            {
                var count = StripeSize - _pendingLength;
                data[..count].CopyTo(_pending.AsSpan(_pendingLength));
                data = data[count..];
                CompressStripe(_pending.AsSpan(0, StripeSize));
                _pendingLength = 0;
            }
        }
    }

    public byte[] GetHash()
    {
        Span<uint> leaves = stackalloc uint[8 * Leaves];
        _h.CopyTo(leaves);
        var pending = _pending.AsSpan(0, _pendingLength);
        Span<byte> block = stackalloc byte[BlockSize];
        Span<byte> digests = stackalloc byte[Leaves * HashSize];
        for (var leaf = 0; leaf < Leaves; leaf++)
        {
            // The pending bytes contain at most 2 blocks of each leaf. A leaf has no pending byte only when it has no data at
            // all: a stripe is compressed only when every leaf has data after it.
            var counter = _counter;
            var start = leaf * BlockSize;
            while (true)
            {
                var length = Math.Clamp(pending.Length - start, 0, BlockSize);
                var isLast = pending.Length - start <= StripeSize;
                counter += (ulong)length;
                block.Clear();
                if (length > 0)
                {
                    pending.Slice(start, length).CopyTo(block);
                }

                Compress(leaves, leaf, Leaves, block, counter, final: isLast, lastNode: isLast && leaf == Leaves - 1);
                if (isLast)
                    break;

                start += StripeSize;
            }

            WriteDigest(leaves, leaf, Leaves, digests.Slice(leaf * HashSize, HashSize));
        }

        Span<uint> root = stackalloc uint[8];
        InitializeState(root, 0, 1, nodeOffset: 0, nodeDepth: 1);
        for (var i = 0; i < Leaves * HashSize / BlockSize; i++)
        {
            var isLast = i == (Leaves * HashSize / BlockSize) - 1;
            Compress(root, 0, 1, digests.Slice(i * BlockSize, BlockSize), (ulong)((i + 1) * BlockSize), final: isLast, lastNode: isLast);
        }

        var result = new byte[HashSize];
        WriteDigest(root, 0, 1, result);
        return result;
    }

    // The parameter block of a node of the BLAKE2sp tree: digest length 32, key length 0, fanout 8, depth 2, leaf length 0,
    // node offset, node depth, inner length 32
    private static void InitializeState(Span<uint> state, int index, int stride, uint nodeOffset, byte nodeDepth)
    {
        for (var i = 0; i < 8; i++)
        {
            state[(i * stride) + index] = Iv[i];
        }

        state[index] ^= 32u | (8u << 16) | (2u << 24);
        state[(2 * stride) + index] ^= nodeOffset;
        state[(3 * stride) + index] ^= ((uint)nodeDepth << 16) | (32u << 24);
    }

    private static void WriteDigest(ReadOnlySpan<uint> state, int index, int stride, Span<byte> digest)
    {
        for (var i = 0; i < 8; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(digest[(i * 4)..], state[(i * stride) + index]);
        }
    }

    private void CompressStripe(ReadOnlySpan<byte> stripe)
    {
        _counter += BlockSize;
        if (_vectorize)
        {
            CompressStripeAvx2(_h, stripe, _counter);
        }
        else
        {
            for (var leaf = 0; leaf < Leaves; leaf++)
            {
                Compress(_h, leaf, Leaves, stripe.Slice(leaf * BlockSize, BlockSize), _counter, final: false, lastNode: false);
            }
        }
    }

    /// <summary>Compresses a block into the state whose word <c>i</c> is <c>state[i * stride + index]</c>.</summary>
    private static void Compress(Span<uint> state, int index, int stride, ReadOnlySpan<byte> block, ulong counter, bool final, bool lastNode)
    {
        Span<uint> m = stackalloc uint[16];
        for (var i = 0; i < m.Length; i++)
        {
            m[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(i * 4)..]);
        }

        var iv = Iv;
        var v0 = state[index];
        var v1 = state[stride + index];
        var v2 = state[(2 * stride) + index];
        var v3 = state[(3 * stride) + index];
        var v4 = state[(4 * stride) + index];
        var v5 = state[(5 * stride) + index];
        var v6 = state[(6 * stride) + index];
        var v7 = state[(7 * stride) + index];
        var v8 = iv[0];
        var v9 = iv[1];
        var v10 = iv[2];
        var v11 = iv[3];
        var v12 = iv[4] ^ (uint)counter;
        var v13 = iv[5] ^ (uint)(counter >> 32);
        var v14 = final ? ~iv[6] : iv[6];
        var v15 = lastNode ? ~iv[7] : iv[7];
        var sigma = Sigma;
        for (var round = 0; round < 10; round++)
        {
            var s = sigma.Slice(round * 16, 16);
            G(ref v0, ref v4, ref v8, ref v12, m[s[0]], m[s[1]]);
            G(ref v1, ref v5, ref v9, ref v13, m[s[2]], m[s[3]]);
            G(ref v2, ref v6, ref v10, ref v14, m[s[4]], m[s[5]]);
            G(ref v3, ref v7, ref v11, ref v15, m[s[6]], m[s[7]]);
            G(ref v0, ref v5, ref v10, ref v15, m[s[8]], m[s[9]]);
            G(ref v1, ref v6, ref v11, ref v12, m[s[10]], m[s[11]]);
            G(ref v2, ref v7, ref v8, ref v13, m[s[12]], m[s[13]]);
            G(ref v3, ref v4, ref v9, ref v14, m[s[14]], m[s[15]]);
        }

        state[index] ^= v0 ^ v8;
        state[stride + index] ^= v1 ^ v9;
        state[(2 * stride) + index] ^= v2 ^ v10;
        state[(3 * stride) + index] ^= v3 ^ v11;
        state[(4 * stride) + index] ^= v4 ^ v12;
        state[(5 * stride) + index] ^= v5 ^ v13;
        state[(6 * stride) + index] ^= v6 ^ v14;
        state[(7 * stride) + index] ^= v7 ^ v15;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void G(ref uint a, ref uint b, ref uint c, ref uint d, uint x, uint y)
    {
        a = a + b + x;
        d = BitOperations.RotateRight(d ^ a, 16);
        c += d;
        b = BitOperations.RotateRight(b ^ c, 12);
        a = a + b + y;
        d = BitOperations.RotateRight(d ^ a, 8);
        c += d;
        b = BitOperations.RotateRight(b ^ c, 7);
    }

    /// <summary>Compresses a stripe of 8 blocks, not the last ones of their leaf, with the leaves in the lanes of the vectors.</summary>
    private static void CompressStripeAvx2(Span<uint> state, ReadOnlySpan<byte> stripe, ulong counter)
    {
        // m[i] holds the word i of the block of each leaf
        Span<Vector256<uint>> m = stackalloc Vector256<uint>[16];
        Transpose(stripe[..StripeSize], m[..8]);
        Transpose(stripe[32..StripeSize], m[8..]);

        var iv = Iv;
        var v0 = Load(state, 0);
        var v1 = Load(state, 1);
        var v2 = Load(state, 2);
        var v3 = Load(state, 3);
        var v4 = Load(state, 4);
        var v5 = Load(state, 5);
        var v6 = Load(state, 6);
        var v7 = Load(state, 7);
        var v8 = Vector256.Create(iv[0]);
        var v9 = Vector256.Create(iv[1]);
        var v10 = Vector256.Create(iv[2]);
        var v11 = Vector256.Create(iv[3]);
        var v12 = Vector256.Create(iv[4] ^ (uint)counter);
        var v13 = Vector256.Create(iv[5] ^ (uint)(counter >> 32));
        var v14 = Vector256.Create(iv[6]);
        var v15 = Vector256.Create(iv[7]);
        var sigma = Sigma;
        for (var round = 0; round < 10; round++)
        {
            var s = sigma.Slice(round * 16, 16);
            G(ref v0, ref v4, ref v8, ref v12, m[s[0]], m[s[1]]);
            G(ref v1, ref v5, ref v9, ref v13, m[s[2]], m[s[3]]);
            G(ref v2, ref v6, ref v10, ref v14, m[s[4]], m[s[5]]);
            G(ref v3, ref v7, ref v11, ref v15, m[s[6]], m[s[7]]);
            G(ref v0, ref v5, ref v10, ref v15, m[s[8]], m[s[9]]);
            G(ref v1, ref v6, ref v11, ref v12, m[s[10]], m[s[11]]);
            G(ref v2, ref v7, ref v8, ref v13, m[s[12]], m[s[13]]);
            G(ref v3, ref v4, ref v9, ref v14, m[s[14]], m[s[15]]);
        }

        (Load(state, 0) ^ v0 ^ v8).CopyTo(state.Slice(0 * Leaves, Leaves));
        (Load(state, 1) ^ v1 ^ v9).CopyTo(state.Slice(1 * Leaves, Leaves));
        (Load(state, 2) ^ v2 ^ v10).CopyTo(state.Slice(2 * Leaves, Leaves));
        (Load(state, 3) ^ v3 ^ v11).CopyTo(state.Slice(3 * Leaves, Leaves));
        (Load(state, 4) ^ v4 ^ v12).CopyTo(state.Slice(4 * Leaves, Leaves));
        (Load(state, 5) ^ v5 ^ v13).CopyTo(state.Slice(5 * Leaves, Leaves));
        (Load(state, 6) ^ v6 ^ v14).CopyTo(state.Slice(6 * Leaves, Leaves));
        (Load(state, 7) ^ v7 ^ v15).CopyTo(state.Slice(7 * Leaves, Leaves));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void G(ref Vector256<uint> a, ref Vector256<uint> b, ref Vector256<uint> c, ref Vector256<uint> d, Vector256<uint> x, Vector256<uint> y)
    {
        a = a + b + x;
        d = RotateRight16(d ^ a);
        c += d;
        b = RotateRight(b ^ c, 12);
        a = a + b + y;
        d = RotateRight8(d ^ a);
        c += d;
        b = RotateRight(b ^ c, 7);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> RotateRight(Vector256<uint> value, [ConstantExpected] byte count)
    {
        if (Avx512F.VL.IsSupported)
            return Avx512F.VL.RotateRight(value, count);

        return Vector256.ShiftRightLogical(value, count) | Vector256.ShiftLeft(value, 32 - count);
    }

    // The rotations by a multiple of 8 bits are byte shuffles
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> RotateRight16(Vector256<uint> value)
    {
        if (Avx512F.VL.IsSupported)
            return Avx512F.VL.RotateRight(value, 16);

        return Avx2.Shuffle(value.AsByte(), Vector256.Create((byte)2, 3, 0, 1, 6, 7, 4, 5, 10, 11, 8, 9, 14, 15, 12, 13, 2, 3, 0, 1, 6, 7, 4, 5, 10, 11, 8, 9, 14, 15, 12, 13)).AsUInt32();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> RotateRight8(Vector256<uint> value)
    {
        if (Avx512F.VL.IsSupported)
            return Avx512F.VL.RotateRight(value, 8);

        return Avx2.Shuffle(value.AsByte(), Vector256.Create((byte)1, 2, 3, 0, 5, 6, 7, 4, 9, 10, 11, 8, 13, 14, 15, 12, 1, 2, 3, 0, 5, 6, 7, 4, 9, 10, 11, 8, 13, 14, 15, 12)).AsUInt32();
    }

    // The words of the leaves are little-endian: the vectorized code only runs on x64
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> Load(ReadOnlySpan<uint> state, int word) => Vector256.Create(state.Slice(word * Leaves, Leaves));

    /// <summary>
    /// Transposes the 8x8 matrix of words whose row <c>i</c> is the 32 bytes at <c>blocks[(i * 64)..]</c> (8 words of the
    /// block of the leaf <c>i</c>): <c>result[j]</c> is the column <c>j</c>.
    /// </summary>
    private static void Transpose(ReadOnlySpan<byte> blocks, Span<Vector256<uint>> result)
    {
        var r0 = Vector256.Create(blocks.Slice(0 * BlockSize, 32)).AsUInt32();
        var r1 = Vector256.Create(blocks.Slice(1 * BlockSize, 32)).AsUInt32();
        var r2 = Vector256.Create(blocks.Slice(2 * BlockSize, 32)).AsUInt32();
        var r3 = Vector256.Create(blocks.Slice(3 * BlockSize, 32)).AsUInt32();
        var r4 = Vector256.Create(blocks.Slice(4 * BlockSize, 32)).AsUInt32();
        var r5 = Vector256.Create(blocks.Slice(5 * BlockSize, 32)).AsUInt32();
        var r6 = Vector256.Create(blocks.Slice(6 * BlockSize, 32)).AsUInt32();
        var r7 = Vector256.Create(blocks.Slice(7 * BlockSize, 32)).AsUInt32();

        // Pairs of rows: (r0[0], r1[0], r0[1], r1[1] | r0[4], r1[4], r0[5], r1[5]), ...
        var t0 = Avx2.UnpackLow(r0, r1);
        var t1 = Avx2.UnpackHigh(r0, r1);
        var t2 = Avx2.UnpackLow(r2, r3);
        var t3 = Avx2.UnpackHigh(r2, r3);
        var t4 = Avx2.UnpackLow(r4, r5);
        var t5 = Avx2.UnpackHigh(r4, r5);
        var t6 = Avx2.UnpackLow(r6, r7);
        var t7 = Avx2.UnpackHigh(r6, r7);

        // Groups of 4 rows: (r0[0], r1[0], r2[0], r3[0] | r0[4], r1[4], r2[4], r3[4]), ...
        var u0 = Avx2.UnpackLow(t0.AsUInt64(), t2.AsUInt64()).AsUInt32();
        var u1 = Avx2.UnpackHigh(t0.AsUInt64(), t2.AsUInt64()).AsUInt32();
        var u2 = Avx2.UnpackLow(t1.AsUInt64(), t3.AsUInt64()).AsUInt32();
        var u3 = Avx2.UnpackHigh(t1.AsUInt64(), t3.AsUInt64()).AsUInt32();
        var u4 = Avx2.UnpackLow(t4.AsUInt64(), t6.AsUInt64()).AsUInt32();
        var u5 = Avx2.UnpackHigh(t4.AsUInt64(), t6.AsUInt64()).AsUInt32();
        var u6 = Avx2.UnpackLow(t5.AsUInt64(), t7.AsUInt64()).AsUInt32();
        var u7 = Avx2.UnpackHigh(t5.AsUInt64(), t7.AsUInt64()).AsUInt32();

        // The lower 128-bit halves hold the columns 0 to 3, the upper ones the columns 4 to 7
        result[0] = Avx2.Permute2x128(u0, u4, 0x20);
        result[1] = Avx2.Permute2x128(u1, u5, 0x20);
        result[2] = Avx2.Permute2x128(u2, u6, 0x20);
        result[3] = Avx2.Permute2x128(u3, u7, 0x20);
        result[4] = Avx2.Permute2x128(u0, u4, 0x31);
        result[5] = Avx2.Permute2x128(u1, u5, 0x31);
        result[6] = Avx2.Permute2x128(u2, u6, 0x31);
        result[7] = Avx2.Permute2x128(u3, u7, 0x31);
    }
}
