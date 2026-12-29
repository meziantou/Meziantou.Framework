using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ArmAes = System.Runtime.Intrinsics.Arm.Aes;
using ArmCrc32 = System.Runtime.Intrinsics.Arm.Crc32;

namespace Meziantou.Framework.Hashing;

/// <summary>
/// Computes the 32-bit CRCs whose bits are reflected and whose initial value and final XOR are 0xFFFFFFFF: CRC-32 and CRC-32C,
/// which only differ by their polynomial <typeparamref name="TPolynomial"/>.
/// </summary>
/// <remarks>
/// <para>
/// The implementation uses the carry-less multiplication of Arm64 and x64 processors and their CRC instructions when they are
/// available; it computes the same value as the byte-at-a-time method of the PNG specification, Annex D.
/// </para>
/// <para>
/// <see cref="UpdateTables"/> processes 8 bytes per step with eight derived tables ("slicing by 8"): table <c>k</c> gives the
/// contribution of a byte followed by <c>k</c> zero bytes, <c>T[k][i] = (T[k - 1][i] &gt;&gt; 8) ^ T[0][T[k - 1][i] &amp; 0xFF]</c>,
/// which is the byte-at-a-time recurrence applied <c>k</c> more times. The result is the CRC of the reference loop
/// (<see cref="UpdateScalar"/>); about 5 times faster on the chunk sizes of PNG files.
/// </para>
/// <para>
/// Arm64 processors have instructions for the polynomials of CRC-32 and CRC-32C (the CRC32 extension), and x64 processors for
/// the one of CRC-32C (SSE4.2): <see cref="UpdateCrcInstructions"/> uses them, 8 bytes per instruction, which is several times
/// faster again and gives the same value. Each instruction depends on the result of the previous one, so their latency bounds
/// the speed.
/// </para>
/// <para>
/// x64 processors have a carry-less multiplication (PCLMULQDQ), which <see cref="UpdateCarrylessMultiply"/> uses to fold
/// the data 64 bytes at a time, and 16 bytes at a time for inputs of 32 to 63 bytes. The CRC is linear: the CRC of a
/// message equals the CRC of any shorter message whose polynomial is congruent modulo the generator <c>P</c> once aligned.
/// A 128-bit block <c>A = A_hi x^64 + A_lo</c> followed
/// by <c>D</c> bits contributes like <c>A_hi (x^(D+64) mod P) + A_lo (x^D mod P)</c>, which has fewer than 96 bits and
/// is added to the block <c>D</c> bits further. The running CRC is added to the first 4 bytes, the blocks are folded onto
/// the last 16 bytes of the whole blocks, and the CRC of these 16 bytes and of the remaining bytes, from zero, is the
/// result. The CRC of the 16 bytes is computed by folding their first 8 bytes, of degrees 127 to 64, twice onto the bytes
/// that follow with the constant of <c>x^64</c>: the product has at most 95 bits, so 64 bits remain after the second
/// fold, whose CRC is one step of <see cref="UpdateTables"/>. When the processor has CRC instructions for the polynomial, they
/// compute the CRC of the 16 bytes instead. In the reflected bit order of this CRC, a block loaded as a little-endian 128-bit
/// value has the coefficient of <c>x^(127 - i)</c> at bit <c>i</c>; a constant <c>c = x (x^(n-1) mod P)</c>, of degree 1 to
/// 32, is stored with the coefficient of <c>x^(64 - j)</c> at bit <c>j</c>, so that the carry-less product of a half and a constant has the same
/// layout as a block, without a shift. The constants are computed from <c>P</c> when the type is initialized.
/// </para>
/// <para>
/// The processors with 256-bit or 512-bit carry-less multiplication (VPCLMULQDQ) fold 2 or 4 blocks per instruction, each
/// 128-bit lane being a block: <see cref="UpdateCarrylessMultiply256"/> and <see cref="UpdateCarrylessMultiply512"/> fold four
/// vectors (128 or 256 bytes) per step, then fold the lanes of the last vector onto its last lane, each by its distance to it.
/// They are 2 and 4 times faster than <see cref="UpdateCarrylessMultiply"/> on large inputs, and are used only when the
/// runtime accelerates vectors of their width.
/// </para>
/// <para>
/// Arm64 processors have the same 64-bit carry-less multiplication (PMULL, of the AES extension):
/// <see cref="UpdatePolynomialMultiply"/> folds the data with eight independent blocks (128 bytes per step), with the
/// constants and the layout of the x64 version, then computes the CRC of the folded block and of the remaining bytes with
/// the CRC32 instructions. It is 3 to 5 times faster than <see cref="UpdateCrcInstructions"/> on inputs of 256 bytes or
/// more; shorter inputs use the CRC32 instructions alone, which are faster there.
/// </para>
/// </remarks>
internal static class Crc32Core<TPolynomial>
    where TPolynomial : struct, ICrc32Polynomial
{
    private static readonly uint[] Table = CreateTable();
    private static readonly uint[] SlicingTables = CreateSlicingTables(Table);

    // Folding by 128 bits (one block) and by 512 bits (four blocks): the constant of the high half, then of the low half
    private static readonly Vector128<ulong> Fold128 = GetFoldingConstants(128);

    // Folding the high half of a block onto its low half (x^64), in the low lane only
    private static readonly Vector128<ulong> FoldHalf = Vector128.CreateScalar(GetFoldingConstant(64));
    private static readonly Vector128<ulong> Fold512 = GetFoldingConstants(512);
    private static readonly Vector128<ulong> Fold1024 = GetFoldingConstants(1024);

    // The same constants in every 128-bit lane: folding by one vector of 256 bits and by four of them, then the lanes of the
    // last vector onto its last lane (the last lane is not folded)
    private static readonly Vector256<ulong> Fold256Lanes = Vector256.Create(GetFoldingConstants(256));
    private static readonly Vector256<ulong> Fold1024Lanes = Vector256.Create(Fold1024);
    private static readonly Vector256<ulong> Reduce256Lanes = Vector256.Create(Fold128, Vector128<ulong>.Zero);

    // Folding by one vector of 512 bits and by four of them, then the lanes of the last vector onto its last lane
    private static readonly Vector512<ulong> Fold512Lanes = Vector512.Create(Fold512);
    private static readonly Vector512<ulong> Fold2048Lanes = Vector512.Create(GetFoldingConstants(2048));
    private static readonly Vector512<ulong> Reduce512Lanes = Vector512.Create(Vector256.Create(GetFoldingConstants(384), GetFoldingConstants(256)), Reduce256Lanes);

    /// <summary>Gets the initial running value of <see cref="Update"/>.</summary>
    internal const uint Initial = 0xFFFFFFFF;

    /// <summary>
    /// The length below which no x64 version of <see cref="Update"/> folds the data: the smallest of the thresholds of
    /// <see cref="UpdateCarrylessMultiply"/>, <see cref="UpdateCarrylessMultiply256"/> and <see cref="UpdateCarrylessMultiply512"/>.
    /// </summary>
    private static int MinimumFoldingLength => TPolynomial.IsSupported ? 6 * Vector256<byte>.Count : 2 * Vector128<byte>.Count;

    /// <summary>Updates a running (non-finalized) CRC with more bytes.</summary>
    /// <remarks>The JIT keeps only the calls for the current processor, but does not inline the method on its own because of its size in IL.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        if (ArmCrc32.Arm64.IsSupported)
            return ArmAes.IsSupported ? UpdatePolynomialMultiply(crc, data) : UpdateCrcInstructions(crc, data);

        // The versions with carry-less multiplications call one another down to this one for such lengths: these calls take
        // longer than computing the CRC of a few bytes
        if (!Pclmulqdq.IsSupported || data.Length < MinimumFoldingLength)
            return UpdateWithoutFolding(crc, data);

        if (Vector512.IsHardwareAccelerated && Pclmulqdq.V512.IsSupported)
            return UpdateCarrylessMultiply512(crc, data);

        if (Vector256.IsHardwareAccelerated && Pclmulqdq.V256.IsSupported)
            return UpdateCarrylessMultiply256(crc, data);

        return UpdateCarrylessMultiply(crc, data);
    }

    /// <summary>The version of <see cref="Update"/> with the CRC instructions of the processor when it has them for this polynomial, and with the tables otherwise.</summary>
    private static uint UpdateWithoutFolding(uint crc, ReadOnlySpan<byte> data) => TPolynomial.IsSupported ? UpdateCrcInstructions(crc, data) : UpdateTables(crc, data);

    /// <summary>The version of <see cref="Update"/> with the CRC instructions of the processor alone, 8 bytes per instruction.</summary>
    internal static uint UpdateCrcInstructions(uint crc, ReadOnlySpan<byte> data)
    {
        while (data.Length >= 8)
        {
            crc = TPolynomial.Compute(crc, BinaryPrimitives.ReadUInt64LittleEndian(data));
            data = data[8..];
        }

        foreach (var value in data)
        {
            crc = TPolynomial.Compute(crc, value);
        }

        return crc;
    }

    /// <summary>
    /// The Arm64 version of <see cref="Update"/>: the data is folded with polynomial multiplications (PMULL), 128 bytes per
    /// step, then the CRC32 instructions compute the CRC of the folded block and of the remaining bytes.
    /// </summary>
    internal static uint UpdatePolynomialMultiply(uint crc, ReadOnlySpan<byte> data)
    {
        // Below 128 bytes, the CRC32 instructions are faster than folding and reducing the blocks
        if (data.Length < 8 * Vector128<byte>.Count)
            return UpdateCrcInstructions(crc, data);

        // The constants are read once: in code compiled with a profile where the loops never ran, each read of a static
        // field in the loop can call the helper that checks the class is initialized
        var fold128 = Fold128;
        var fold512 = Fold512;
        var fold1024 = Fold1024;

        Vector128<ulong> x;
        if (data.Length < 16 * Vector128<byte>.Count)
        {
            // Four independent blocks hide the latency of the multiplications
            var x0 = Vector128.Create(data).AsUInt64() ^ Vector128.CreateScalar(crc).AsUInt64();
            var x1 = Vector128.Create(data[16..]).AsUInt64();
            var x2 = Vector128.Create(data[32..]).AsUInt64();
            var x3 = Vector128.Create(data[48..]).AsUInt64();
            data = data[64..];
            while (data.Length >= 64)
            {
                x0 = FoldPolynomialMultiply(Vector128.Create(data).AsUInt64(), x0, fold512);
                x1 = FoldPolynomialMultiply(Vector128.Create(data[16..]).AsUInt64(), x1, fold512);
                x2 = FoldPolynomialMultiply(Vector128.Create(data[32..]).AsUInt64(), x2, fold512);
                x3 = FoldPolynomialMultiply(Vector128.Create(data[48..]).AsUInt64(), x3, fold512);
                data = data[64..];
            }

            x = FoldPolynomialMultiply(x3, FoldPolynomialMultiply(x2, FoldPolynomialMultiply(x1, x0, fold128), fold128), fold128);
        }
        else
        {
            // Eight independent blocks: twice as many multiplications in flight as the latency needs
            var x0 = Vector128.Create(data).AsUInt64() ^ Vector128.CreateScalar(crc).AsUInt64();
            var x1 = Vector128.Create(data[16..]).AsUInt64();
            var x2 = Vector128.Create(data[32..]).AsUInt64();
            var x3 = Vector128.Create(data[48..]).AsUInt64();
            var x4 = Vector128.Create(data[64..]).AsUInt64();
            var x5 = Vector128.Create(data[80..]).AsUInt64();
            var x6 = Vector128.Create(data[96..]).AsUInt64();
            var x7 = Vector128.Create(data[112..]).AsUInt64();
            data = data[128..];
            while (data.Length >= 128)
            {
                x0 = FoldPolynomialMultiply(Vector128.Create(data).AsUInt64(), x0, fold1024);
                x1 = FoldPolynomialMultiply(Vector128.Create(data[16..]).AsUInt64(), x1, fold1024);
                x2 = FoldPolynomialMultiply(Vector128.Create(data[32..]).AsUInt64(), x2, fold1024);
                x3 = FoldPolynomialMultiply(Vector128.Create(data[48..]).AsUInt64(), x3, fold1024);
                x4 = FoldPolynomialMultiply(Vector128.Create(data[64..]).AsUInt64(), x4, fold1024);
                x5 = FoldPolynomialMultiply(Vector128.Create(data[80..]).AsUInt64(), x5, fold1024);
                x6 = FoldPolynomialMultiply(Vector128.Create(data[96..]).AsUInt64(), x6, fold1024);
                x7 = FoldPolynomialMultiply(Vector128.Create(data[112..]).AsUInt64(), x7, fold1024);
                data = data[128..];
            }

            x = FoldPolynomialMultiply(x1, x0, fold128);
            x = FoldPolynomialMultiply(x2, x, fold128);
            x = FoldPolynomialMultiply(x3, x, fold128);
            x = FoldPolynomialMultiply(x4, x, fold128);
            x = FoldPolynomialMultiply(x5, x, fold128);
            x = FoldPolynomialMultiply(x6, x, fold128);
            x = FoldPolynomialMultiply(x7, x, fold128);
        }

        while (data.Length >= 16)
        {
            x = FoldPolynomialMultiply(Vector128.Create(data).AsUInt64(), x, fold128);
            data = data[16..];
        }

        // The CRC of the 16 bytes of the folded block, from zero, then of the remaining bytes
        crc = TPolynomial.Compute(0, x.GetElement(0));
        crc = TPolynomial.Compute(crc, x.GetElement(1));
        return UpdateCrcInstructions(crc, data);
    }

    /// <summary>
    /// Folds <paramref name="value"/> onto <paramref name="target"/>, the block at the distance of the constants, with the
    /// polynomial multiplications of Arm64. The target is added first, so that only one addition follows the
    /// multiplications on the dependency chain of <paramref name="value"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> FoldPolynomialMultiply(Vector128<ulong> target, Vector128<ulong> value, Vector128<ulong> constants)
    {
        target ^= ArmAes.PolynomialMultiplyWideningUpper(value, constants);
        target ^= ArmAes.PolynomialMultiplyWideningLower(value.GetLower(), constants.GetLower());
        return target;
    }

    /// <summary>
    /// The x64 version of <see cref="Update"/>: the data is folded with carry-less multiplications, 64 bytes per step, or
    /// 16 bytes per step when there are 32 to 63 bytes.
    /// </summary>
    internal static uint UpdateCarrylessMultiply(uint crc, ReadOnlySpan<byte> data)
    {
        // A single block costs two dependent multiplications to reduce, more than two steps of the tables. The CRC instructions
        // are faster than the tables, and than folding up to about 256 bytes.
        if (data.Length < (TPolynomial.IsSupported ? 16 : 2) * Vector128<byte>.Count)
            return UpdateWithoutFolding(crc, data);

        if (data.Length < 4 * Vector128<byte>.Count)
            return FinishCarrylessMultiply(Vector128.Create(data).AsUInt64() ^ Vector128.CreateScalar(crc).AsUInt64(), data[16..]);

        // The constants are read once: in code compiled with a profile where the loops never ran, each read of a static
        // field in the loop can call the helper that checks the class is initialized
        var fold128 = Fold128;
        var fold512 = Fold512;

        // Four independent blocks hide the latency of the multiplications
        var x0 = Vector128.Create(data).AsUInt64() ^ Vector128.CreateScalar(crc).AsUInt64();
        var x1 = Vector128.Create(data[16..]).AsUInt64();
        var x2 = Vector128.Create(data[32..]).AsUInt64();
        var x3 = Vector128.Create(data[48..]).AsUInt64();
        data = data[64..];
        while (data.Length >= 64)
        {
            x0 = Fold(x0, fold512) ^ Vector128.Create(data).AsUInt64();
            x1 = Fold(x1, fold512) ^ Vector128.Create(data[16..]).AsUInt64();
            x2 = Fold(x2, fold512) ^ Vector128.Create(data[32..]).AsUInt64();
            x3 = Fold(x3, fold512) ^ Vector128.Create(data[48..]).AsUInt64();
            data = data[64..];
        }

        var x = Fold(Fold(Fold(x0, fold128) ^ x1, fold128) ^ x2, fold128) ^ x3;
        return FinishCarrylessMultiply(x, data);
    }

    /// <summary>The version of <see cref="UpdateCarrylessMultiply"/> with 256-bit carry-less multiplications: 128 bytes per step.</summary>
    internal static uint UpdateCarrylessMultiply256(uint crc, ReadOnlySpan<byte> data)
    {
        // The CRC instructions are faster than folding up to about 192 bytes
        if (data.Length < (TPolynomial.IsSupported ? 6 : 4) * Vector256<byte>.Count)
            return UpdateCarrylessMultiply(crc, data);

        // The constants are read once: in code compiled with a profile where the loops never ran, each read of a static
        // field in the loop can call the helper that checks the class is initialized
        var fold256Lanes = Fold256Lanes;
        var fold1024Lanes = Fold1024Lanes;
        var reduce256Lanes = Reduce256Lanes;

        var x0 = Vector256.Create(data).AsUInt64() ^ Vector256.CreateScalar(crc).AsUInt64();
        var x1 = Vector256.Create(data[32..]).AsUInt64();
        var x2 = Vector256.Create(data[64..]).AsUInt64();
        var x3 = Vector256.Create(data[96..]).AsUInt64();
        data = data[128..];
        while (data.Length >= 128)
        {
            x0 = Fold(x0, fold1024Lanes) ^ Vector256.Create(data).AsUInt64();
            x1 = Fold(x1, fold1024Lanes) ^ Vector256.Create(data[32..]).AsUInt64();
            x2 = Fold(x2, fold1024Lanes) ^ Vector256.Create(data[64..]).AsUInt64();
            x3 = Fold(x3, fold1024Lanes) ^ Vector256.Create(data[96..]).AsUInt64();
            data = data[128..];
        }

        var x = Fold(Fold(Fold(x0, fold256Lanes) ^ x1, fold256Lanes) ^ x2, fold256Lanes) ^ x3;
        while (data.Length >= 32)
        {
            x = Fold(x, fold256Lanes) ^ Vector256.Create(data).AsUInt64();
            data = data[32..];
        }

        // The first lane is 128 bits before the last one; the folding constant of the last lane is zero
        return FinishCarrylessMultiply(Fold(x, reduce256Lanes).GetLower() ^ x.GetUpper(), data);
    }

    /// <summary>The version of <see cref="UpdateCarrylessMultiply"/> with 512-bit carry-less multiplications: 256 bytes per step.</summary>
    internal static uint UpdateCarrylessMultiply512(uint crc, ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 * Vector512<byte>.Count)
            return UpdateCarrylessMultiply(crc, data);

        // The constants are read once: in code compiled with a profile where the loops never ran, each read of a static
        // field in the loop can call the helper that checks the class is initialized
        var fold512Lanes = Fold512Lanes;
        var fold2048Lanes = Fold2048Lanes;
        var reduce512Lanes = Reduce512Lanes;

        var x0 = Vector512.Create(data).AsUInt64() ^ Vector512.CreateScalar(crc).AsUInt64();
        var x1 = Vector512.Create(data[64..]).AsUInt64();
        var x2 = Vector512.Create(data[128..]).AsUInt64();
        var x3 = Vector512.Create(data[192..]).AsUInt64();
        data = data[256..];
        while (data.Length >= 256)
        {
            x0 = Fold(x0, fold2048Lanes) ^ Vector512.Create(data).AsUInt64();
            x1 = Fold(x1, fold2048Lanes) ^ Vector512.Create(data[64..]).AsUInt64();
            x2 = Fold(x2, fold2048Lanes) ^ Vector512.Create(data[128..]).AsUInt64();
            x3 = Fold(x3, fold2048Lanes) ^ Vector512.Create(data[192..]).AsUInt64();
            data = data[256..];
        }

        var x = Fold(Fold(Fold(x0, fold512Lanes) ^ x1, fold512Lanes) ^ x2, fold512Lanes) ^ x3;
        while (data.Length >= 64)
        {
            x = Fold(x, fold512Lanes) ^ Vector512.Create(data).AsUInt64();
            data = data[64..];
        }

        // The lanes are 384, 256 and 128 bits before the last one; the folding constant of the last lane is zero
        var folded = Fold(x, reduce512Lanes);
        var block = folded.GetLower().GetLower() ^ folded.GetLower().GetUpper() ^ folded.GetUpper().GetLower() ^ x.GetUpper().GetUpper();
        return FinishCarrylessMultiply(block, data);
    }

    /// <summary>Folds the remaining whole blocks onto the folded block, then computes the CRC of the result and of the remaining bytes.</summary>
    /// <remarks>
    /// Inlined so that the block stays in a register: x64 Windows passes a <see cref="Vector128{T}"/> argument by reference,
    /// and the code of the method otherwise stores the block to memory and reloads it after every fold.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint FinishCarrylessMultiply(Vector128<ulong> x, ReadOnlySpan<byte> data)
    {
        var fold128 = Fold128;
        while (data.Length >= 16)
        {
            x = Fold(x, fold128) ^ Vector128.Create(data).AsUInt64();
            data = data[16..];
        }

        // The CRC of the 16 bytes of the folded block, from zero, then of the remaining bytes
        if (TPolynomial.IsSupported)
            return UpdateCrcInstructions(TPolynomial.Compute(TPolynomial.Compute(0, x.GetElement(0)), x.GetElement(1)), data);

        // The high half (degrees 127 to 64) times x^64 mod P has degrees 94 to 33: two folds leave 64 bits in the high lane
        var lowHalf = Vector128.Create(0UL, ulong.MaxValue);
        var foldHalf = FoldHalf;
        x = Pclmulqdq.CarrylessMultiply(x, foldHalf, 0x00) ^ (x & lowHalf);
        x = Pclmulqdq.CarrylessMultiply(x, foldHalf, 0x00) ^ (x & lowHalf);
        return UpdateTables(UpdateTables8(0, x.GetElement(1)), data);
    }

    // The folding helpers are always inlined: when the method calling them is promoted to Tier 1 after short inputs only,
    // the profile marks the folding loops as cold and the inliner would otherwise leave calls there, which pass the vectors
    // through memory on every block
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> Fold(Vector128<ulong> value, Vector128<ulong> constants)
        => Pclmulqdq.CarrylessMultiply(value, constants, 0x00) ^ Pclmulqdq.CarrylessMultiply(value, constants, 0x11);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ulong> Fold(Vector256<ulong> value, Vector256<ulong> constants)
        => Pclmulqdq.V256.CarrylessMultiply(value, constants, 0x00) ^ Pclmulqdq.V256.CarrylessMultiply(value, constants, 0x11);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<ulong> Fold(Vector512<ulong> value, Vector512<ulong> constants)
        => Pclmulqdq.V512.CarrylessMultiply(value, constants, 0x00) ^ Pclmulqdq.V512.CarrylessMultiply(value, constants, 0x11);

    /// <summary>The table-driven version of <see cref="Update"/>, 8 bytes per step.</summary>
    internal static uint UpdateTables(uint crc, ReadOnlySpan<byte> data)
    {
        while (data.Length >= 8)
        {
            crc = UpdateTables8(crc, BinaryPrimitives.ReadUInt64LittleEndian(data));
            data = data[8..];
        }

        return UpdateScalar(crc, data);
    }

    /// <summary>Updates a running CRC with 8 bytes, read as a little-endian value, with the slicing tables.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint UpdateTables8(uint crc, ulong value)
    {
        var tables = SlicingTables.AsSpan();
        var low = crc ^ (uint)value;
        var high = (uint)(value >> 32);
        return tables[(7 * 256) + (int)(low & 0xFF)]
            ^ tables[(6 * 256) + (int)((low >> 8) & 0xFF)]
            ^ tables[(5 * 256) + (int)((low >> 16) & 0xFF)]
            ^ tables[(4 * 256) + (int)(low >> 24)]
            ^ tables[(3 * 256) + (int)(high & 0xFF)]
            ^ tables[(2 * 256) + (int)((high >> 8) & 0xFF)]
            ^ tables[256 + (int)((high >> 16) & 0xFF)]
            ^ tables[(int)(high >> 24)];
    }

    /// <summary>The byte-at-a-time reference of <see cref="Update"/> (PNG specification, Annex D).</summary>
    internal static uint UpdateScalar(uint crc, ReadOnlySpan<byte> data)
    {
        var table = Table;
        foreach (var value in data)
        {
            crc = table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    /// <summary>Finalizes a running CRC, or turns a final CRC back into a running CRC.</summary>
    internal static uint Finish(uint crc) => crc ^ 0xFFFFFFFF;

    private static uint[] CreateTable()
    {
        // The lowest bit of the bytes is the highest degree: the bits of the polynomial are reversed
        var polynomial = 0U;
        for (var i = 0; i < 32; i++)
        {
            polynomial |= ((TPolynomial.Polynomial >> i) & 1) << (31 - i);
        }

        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? polynomial ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    /// <summary>Gets the constants that fold a 128-bit block onto the block <paramref name="distance"/> bits further: the constant of its high half, then of its low half.</summary>
    private static Vector128<ulong> GetFoldingConstants(int distance) => Vector128.Create(GetFoldingConstant(distance + 64), GetFoldingConstant(distance));

    /// <summary>
    /// Gets <c>x (x^(n-1) mod P)</c>, congruent to <c>x^n</c>, with the coefficient of <c>x^(64 - j)</c> at bit <c>j</c>
    /// (see the remarks of the type).
    /// </summary>
    private static ulong GetFoldingConstant(int n)
    {
        // x^(n-1) mod P, the coefficient of x^d at bit d
        ulong remainder = 1;
        for (var i = 0; i < n - 1; i++)
        {
            remainder <<= 1;
            if ((remainder & (1UL << 32)) != 0)
            {
                remainder ^= (1UL << 32) | TPolynomial.Polynomial;
            }
        }

        // Multiplied by x, the coefficient of x^(d + 1) goes to bit 64 - (d + 1)
        ulong constant = 0;
        for (var d = 0; d < 32; d++)
        {
            if ((remainder & (1UL << d)) != 0)
            {
                constant |= 1UL << (63 - d);
            }
        }

        return constant;
    }

    private static uint[] CreateSlicingTables(uint[] table)
    {
        var tables = new uint[8 * 256];
        table.CopyTo(tables, 0);
        for (var k = 1; k < 8; k++)
        {
            for (var i = 0; i < 256; i++)
            {
                var previous = tables[((k - 1) * 256) + i];
                tables[(k * 256) + i] = (previous >> 8) ^ table[previous & 0xFF];
            }
        }

        return tables;
    }
}
