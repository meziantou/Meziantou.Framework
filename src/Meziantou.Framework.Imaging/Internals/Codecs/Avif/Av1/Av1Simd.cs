using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The vector operations of the AV1 kernels that the cross-platform <see cref="Vector128"/> API does not express: the
/// AdvSimd instruction on Arm64, the SSE2, SSSE3 or SSE4.1 one on x64. Both compute the same lanes. The kernels use them
/// when <see cref="IsSupported"/> is true and run their scalar reference otherwise.
/// </summary>
internal static class Av1Simd
{
    /// <summary>Whether the operations are hardware accelerated.</summary>
    public static bool IsSupported => AdvSimd.Arm64.IsSupported || Sse41.IsSupported;

    /// <summary>The lanes of <paramref name="lower"/> then <paramref name="upper"/>, at most 255, in 8-bit lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> NarrowToByte(Vector128<ushort> lower, Vector128<ushort> upper)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.Arm64.UnzipEven(lower.AsByte(), upper.AsByte());

        return Sse2.PackUnsignedSaturate(lower.AsInt16(), upper.AsInt16());
    }

    /// <summary>The 64-bit products of the lanes 0 and 1 of <paramref name="left"/> and <paramref name="right"/>.</summary>
    // pmuldq multiplies the lanes 0 and 2: the lanes 0 and 1 (or 2 and 3) are first duplicated into the lanes 0 to 3
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplyWideningLower(Vector128<int> left, Vector128<int> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningLower(left.GetLower(), right.GetLower());

        return Sse41.Multiply(Sse2.Shuffle(left, 0x50), Sse2.Shuffle(right, 0x50));
    }

    /// <summary>The 64-bit products of the lanes 2 and 3 of <paramref name="left"/> and <paramref name="right"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplyWideningUpper(Vector128<int> left, Vector128<int> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningUpper(left, right);

        return Sse41.Multiply(Sse2.Shuffle(left, 0xFA), Sse2.Shuffle(right, 0xFA));
    }

    /// <summary><paramref name="addend"/> plus <see cref="MultiplyWideningLower(Vector128{int}, Vector128{int})"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplyWideningLowerAndAdd(Vector128<long> addend, Vector128<int> left, Vector128<int> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningLowerAndAdd(addend, left.GetLower(), right.GetLower());

        return addend + MultiplyWideningLower(left, right);
    }

    /// <summary><paramref name="addend"/> plus <see cref="MultiplyWideningUpper(Vector128{int}, Vector128{int})"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplyWideningUpperAndAdd(Vector128<long> addend, Vector128<int> left, Vector128<int> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningUpperAndAdd(addend, left, right);

        return addend + MultiplyWideningUpper(left, right);
    }

    /// <summary><paramref name="minuend"/> minus <see cref="MultiplyWideningLower(Vector128{int}, Vector128{int})"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplyWideningLowerAndSubtract(Vector128<long> minuend, Vector128<int> left, Vector128<int> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningLowerAndSubtract(minuend, left.GetLower(), right.GetLower());

        return minuend - MultiplyWideningLower(left, right);
    }

    /// <summary><paramref name="minuend"/> minus <see cref="MultiplyWideningUpper(Vector128{int}, Vector128{int})"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplyWideningUpperAndSubtract(Vector128<long> minuend, Vector128<int> left, Vector128<int> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningUpperAndSubtract(minuend, left, right);

        return minuend - MultiplyWideningUpper(left, right);
    }

    /// <summary>
    /// <paramref name="addend"/> plus the 64-bit squares of the lanes of <paramref name="value"/>: of 2 lanes in each lane
    /// of the result (0 and 2 then 1 and 3 on Arm64, 0 and 1 then 2 and 3 on x64).
    /// </summary>
    // pmuldq multiplies the lanes 0 and 2, and the lanes 1 and 3 once shifted into them
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> AddSquaresWidening(Vector128<long> addend, Vector128<int> value)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningUpperAndAdd(AdvSimd.MultiplyWideningLowerAndAdd(addend, value.GetLower(), value.GetLower()), value, value);

        var odd = Sse2.ShiftRightLogical(value.AsInt64(), 32).AsInt32();
        return addend + Sse41.Multiply(value, value) + Sse41.Multiply(odd, odd);
    }

    /// <summary>
    /// The 64-bit products of 2 lanes of <paramref name="value"/> and <paramref name="factor"/>, whose lanes are equal: the
    /// lanes 0 and 1 on Arm64, 0 and 2 on x64. <see cref="RoundNarrow12Split"/> joins them with the products of
    /// <see cref="MultiplySplitSecond"/>.
    /// </summary>
    // pmuldq multiplies the lanes 0 and 2: with a broadcast factor, no lane needs to be moved, and the other lanes are
    // shifted into the lanes 0 and 2 once for every factor
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplySplitFirst(Vector128<int> value, Vector128<int> factor)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningLower(value.GetLower(), factor.GetLower());

        return Sse41.Multiply(value, factor);
    }

    /// <summary>
    /// The 64-bit products of the 2 lanes of <paramref name="value"/> that <see cref="MultiplySplitFirst"/> does not multiply
    /// (2 and 3 on Arm64, 1 and 3 on x64) and <paramref name="factor"/>, whose lanes are equal.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplySplitSecond(Vector128<int> value, Vector128<int> factor)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningUpper(value, factor);

        return Sse41.Multiply(Sse2.ShiftRightLogical(value.AsInt64(), 32).AsInt32(), factor);
    }

    /// <summary><paramref name="addend"/> plus <see cref="MultiplySplitFirst"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplySplitFirstAndAdd(Vector128<long> addend, Vector128<int> value, Vector128<int> factor)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningLowerAndAdd(addend, value.GetLower(), factor.GetLower());

        return addend + MultiplySplitFirst(value, factor);
    }

    /// <summary><paramref name="addend"/> plus <see cref="MultiplySplitSecond"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplySplitSecondAndAdd(Vector128<long> addend, Vector128<int> value, Vector128<int> factor)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningUpperAndAdd(addend, value, factor);

        return addend + MultiplySplitSecond(value, factor);
    }

    /// <summary><paramref name="minuend"/> minus <see cref="MultiplySplitFirst"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplySplitFirstAndSubtract(Vector128<long> minuend, Vector128<int> value, Vector128<int> factor)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningLowerAndSubtract(minuend, value.GetLower(), factor.GetLower());

        return minuend - MultiplySplitFirst(value, factor);
    }

    /// <summary><paramref name="minuend"/> minus <see cref="MultiplySplitSecond"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> MultiplySplitSecondAndSubtract(Vector128<long> minuend, Vector128<int> value, Vector128<int> factor)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningUpperAndSubtract(minuend, value, factor);

        return minuend - MultiplySplitSecond(value, factor);
    }

    /// <summary>
    /// <c>(int)Round2( x, 12 )</c> of the lanes of <paramref name="first"/> and <paramref name="second"/>, values computed
    /// from <see cref="MultiplySplitFirst"/> and <see cref="MultiplySplitSecond"/>, in the lanes of the value they multiplied,
    /// for values whose rounding cannot overflow.
    /// </summary>
    // The lanes 1 and 3 are the upper halves of the 64-bit lanes of second shifted left by 20 bits: their bits 12 to 43
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> RoundNarrow12Split(Vector128<long> first, Vector128<long> second)
    {
        if (AdvSimd.Arm64.IsSupported)
            return RoundNarrow12(first, second);

        var rounding = Vector128.Create(1L << 11);
        return Sse41.Blend(Vector128.ShiftRightLogical(first + rounding, 12).AsInt16(), Vector128.ShiftLeft(second + rounding, 20).AsInt16(), 0xCC).AsInt32();
    }

    /// <summary>
    /// <c>(int)Round2( x, 12 )</c> of the lanes of <paramref name="low"/> (lanes 0 and 1 of the result) and of
    /// <paramref name="high"/> (lanes 2 and 3), for values whose rounding cannot overflow.
    /// </summary>
    // The 32 bits that the narrowing keeps are the bits 12 to 43 of the rounded value: a logical shift gives them too, and
    // x64 has no arithmetic shift of 64-bit lanes before AVX-512
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> RoundNarrow12(Vector128<long> low, Vector128<long> high)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.ExtractNarrowingUpper(AdvSimd.ExtractNarrowingLower(AdvSimd.ShiftRightArithmeticRounded(low, 12)), AdvSimd.ShiftRightArithmeticRounded(high, 12));

        var rounding = Vector128.Create(1L << 11);
        return Vector128.Narrow(Vector128.ShiftRightLogical(low + rounding, 12), Vector128.ShiftRightLogical(high + rounding, 12));
    }

    /// <summary><c>Round2( x, shift )</c> of the lanes, for a shift of at least 1.</summary>
    // Without a rounding shift: the shifted value plus the last bit that the shift drops, which cannot overflow
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> ShiftRightArithmeticRounded(Vector128<int> value, int shift)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            switch (shift)
            {
                case 1:
                    return AdvSimd.ShiftRightArithmeticRounded(value, 1);
                case 2:
                    return AdvSimd.ShiftRightArithmeticRounded(value, 2);
                case 4:
                    return AdvSimd.ShiftRightArithmeticRounded(value, 4);
            }
        }

        return (value >> shift) + ((value >> (shift - 1)) & Vector128<int>.One);
    }

    /// <summary>The sums of the lanes, saturated to the range of <see cref="int"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> AddSaturate(Vector128<int> left, Vector128<int> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.AddSaturate(left, right);

        return Vector128.AddSaturate(left, right);
    }

    /// <summary>The differences of the lanes, saturated to the range of <see cref="int"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> SubtractSaturate(Vector128<int> left, Vector128<int> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.SubtractSaturate(left, right);

        return Vector128.SubtractSaturate(left, right);
    }

    /// <summary>The even lanes of <paramref name="first"/> then of <paramref name="second"/>: 0, 2, 4 and 6 of the 8 lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> UnzipEven(Vector128<int> first, Vector128<int> second)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.Arm64.UnzipEven(first, second);

        return Sse.Shuffle(first.AsSingle(), second.AsSingle(), 0b10_00_10_00).AsInt32();
    }

    /// <summary>The odd lanes of <paramref name="first"/> then of <paramref name="second"/>: 1, 3, 5 and 7 of the 8 lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> UnzipOdd(Vector128<int> first, Vector128<int> second)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.Arm64.UnzipOdd(first, second);

        return Sse.Shuffle(first.AsSingle(), second.AsSingle(), 0b11_01_11_01).AsInt32();
    }

    /// <summary>The lanes 0 and 1 of <paramref name="first"/> and <paramref name="second"/>, interleaved: first 0, second 0, first 1, second 1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> ZipLow(Vector128<int> first, Vector128<int> second)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.Arm64.ZipLow(first, second);

        return Sse2.UnpackLow(first, second);
    }

    /// <summary>The lanes 2 and 3 of <paramref name="first"/> and <paramref name="second"/>, interleaved: first 2, second 2, first 3, second 3.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> ZipHigh(Vector128<int> first, Vector128<int> second)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.Arm64.ZipHigh(first, second);

        return Sse2.UnpackHigh(first, second);
    }

    /// <summary>A 4x4 transposition: the lane i of the output j is the lane j of the input i.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose(Vector128<int> v0, Vector128<int> v1, Vector128<int> v2, Vector128<int> v3, out Vector128<int> r0, out Vector128<int> r1, out Vector128<int> r2, out Vector128<int> r3)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            var t0 = AdvSimd.Arm64.TransposeEven(v0, v1).AsInt64();
            var t1 = AdvSimd.Arm64.TransposeOdd(v0, v1).AsInt64();
            var t2 = AdvSimd.Arm64.TransposeEven(v2, v3).AsInt64();
            var t3 = AdvSimd.Arm64.TransposeOdd(v2, v3).AsInt64();
            r0 = AdvSimd.Arm64.TransposeEven(t0, t2).AsInt32();
            r1 = AdvSimd.Arm64.TransposeEven(t1, t3).AsInt32();
            r2 = AdvSimd.Arm64.TransposeOdd(t0, t2).AsInt32();
            r3 = AdvSimd.Arm64.TransposeOdd(t1, t3).AsInt32();
        }
        else
        {
            var t0 = Sse2.UnpackLow(v0, v1).AsInt64();
            var t1 = Sse2.UnpackLow(v2, v3).AsInt64();
            var t2 = Sse2.UnpackHigh(v0, v1).AsInt64();
            var t3 = Sse2.UnpackHigh(v2, v3).AsInt64();
            r0 = Sse2.UnpackLow(t0, t1).AsInt32();
            r1 = Sse2.UnpackHigh(t0, t1).AsInt32();
            r2 = Sse2.UnpackLow(t2, t3).AsInt32();
            r3 = Sse2.UnpackHigh(t2, t3).AsInt32();
        }
    }

    /// <summary>The 32-bit products of the lanes 0 to 3 of <paramref name="left"/> and <paramref name="right"/>.</summary>
    // pmullw and pmulhw give the low and the high 16 bits of the products, which the unpacking joins
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> MultiplyWideningLower(Vector128<short> left, Vector128<short> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningLower(left.GetLower(), right.GetLower());

        return Sse2.UnpackLow(Sse2.MultiplyLow(left, right), Sse2.MultiplyHigh(left, right)).AsInt32();
    }

    /// <summary>The 32-bit products of the lanes 4 to 7 of <paramref name="left"/> and <paramref name="right"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> MultiplyWideningUpper(Vector128<short> left, Vector128<short> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.MultiplyWideningUpper(left, right);

        return Sse2.UnpackHigh(Sse2.MultiplyLow(left, right), Sse2.MultiplyHigh(left, right)).AsInt32();
    }

    /// <summary>The sum of the products of the lanes, for products whose sums do not overflow 32 bits.</summary>
    // pmaddwd adds the products of the pairs of lanes
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int DotProduct(Vector128<short> left, Vector128<short> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.Arm64.AddAcross(AdvSimd.MultiplyWideningUpperAndAdd(AdvSimd.MultiplyWideningLower(left.GetLower(), right.GetLower()), left, right)).ToScalar();

        return Vector128.Sum(Sse2.MultiplyAddAdjacent(left, right));
    }

    /// <summary>The sum of the lanes, wrapped to 16 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short AddAcross(Vector128<short> value)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.Arm64.AddAcross(value).ToScalar();

        return Vector128.Sum(value);
    }

    /// <summary>The sum of the lanes, wrapped to 32 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int AddAcross(Vector128<int> value)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.Arm64.AddAcross(value).ToScalar();

        return Vector128.Sum(value);
    }

    /// <summary>The sums of the pairs of lanes 2i and 2i + 1 in the lanes 0 to 3, wrapped to 16 bits, and zeros in the lanes 4 to 7.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> AddPairwise(Vector128<short> value)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.Arm64.AddPairwise(value, Vector128<short>.Zero);

        return Ssse3.HorizontalAdd(value, Vector128<short>.Zero);
    }

    /// <summary>
    /// The sums of the pairs of lanes 2i and 2i + 1 in the lanes 0 to 3, for lanes of at most 32767 (the sums of two
    /// samples of at most 12 bits).
    /// </summary>
    // pmaddwd multiplies the signed 16-bit lanes by ones and adds the pairs of products: the lanes are not negative as
    // signed values, so the products are the lanes
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> AddPairwiseWidening(Vector128<ushort> value)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.AddPairwiseWidening(value).AsInt32();

        return Sse2.MultiplyAddAdjacent(value.AsInt16(), Vector128<short>.One);
    }

    /// <summary>
    /// The lanes <paramref name="index"/> to 7 of <paramref name="upper"/>, then the lanes 0 to <paramref name="index"/> - 1
    /// of <paramref name="lower"/> (the operand order of <see cref="AdvSimd.ExtractVector128(Vector128{short}, Vector128{short}, byte)"/>).
    /// </summary>
    // palignr shifts the concatenation of its operands right by a number of bytes, an immediate
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> ExtractVector128(Vector128<short> upper, Vector128<short> lower, [ConstantExpected(Max = (byte)7)] byte index)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.ExtractVector128(upper, lower, index);

        return index switch
        {
            0 => upper,
            1 => Ssse3.AlignRight(lower, upper, 2),
            2 => Ssse3.AlignRight(lower, upper, 4),
            3 => Ssse3.AlignRight(lower, upper, 6),
            4 => Ssse3.AlignRight(lower, upper, 8),
            5 => Ssse3.AlignRight(lower, upper, 10),
            6 => Ssse3.AlignRight(lower, upper, 12),
            _ => Ssse3.AlignRight(lower, upper, 14),
        };
    }

    /// <summary>
    /// Loads 8 consecutive samples of 4 rows, from <paramref name="first"/>, as 8 vectors of 4 lanes (one per row):
    /// the lane i of <c>columns[j]</c> is the sample <c>first + (i * lineStep) + j</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void LoadTransposed(ReadOnlySpan<ushort> samples, int first, int lineStep, Span<Vector128<int>> columns)
    {
        var r0 = Vector128.Create(samples.Slice(first, 8));
        var r1 = Vector128.Create(samples.Slice(first + lineStep, 8));
        var r2 = Vector128.Create(samples.Slice(first + (2 * lineStep), 8));
        var r3 = Vector128.Create(samples.Slice(first + (3 * lineStep), 8));
        if (AdvSimd.Arm64.IsSupported)
        {
            var t0 = AdvSimd.Arm64.TransposeEven(r0, r1).AsUInt32();
            var t1 = AdvSimd.Arm64.TransposeOdd(r0, r1).AsUInt32();
            var t2 = AdvSimd.Arm64.TransposeEven(r2, r3).AsUInt32();
            var t3 = AdvSimd.Arm64.TransposeOdd(r2, r3).AsUInt32();

            // Columns 0 and 4, 2 and 6, 1 and 5, 3 and 7
            var u0 = AdvSimd.Arm64.TransposeEven(t0, t2).AsUInt16();
            var u1 = AdvSimd.Arm64.TransposeOdd(t0, t2).AsUInt16();
            var u2 = AdvSimd.Arm64.TransposeEven(t1, t3).AsUInt16();
            var u3 = AdvSimd.Arm64.TransposeOdd(t1, t3).AsUInt16();
            columns[0] = Vector128.WidenLower(u0).AsInt32();
            columns[4] = Vector128.WidenUpper(u0).AsInt32();
            columns[2] = Vector128.WidenLower(u1).AsInt32();
            columns[6] = Vector128.WidenUpper(u1).AsInt32();
            columns[1] = Vector128.WidenLower(u2).AsInt32();
            columns[5] = Vector128.WidenUpper(u2).AsInt32();
            columns[3] = Vector128.WidenLower(u3).AsInt32();
            columns[7] = Vector128.WidenUpper(u3).AsInt32();
            return;
        }

        Transpose(
            Vector128.WidenLower(r0).AsInt32(),
            Vector128.WidenLower(r1).AsInt32(),
            Vector128.WidenLower(r2).AsInt32(),
            Vector128.WidenLower(r3).AsInt32(),
            out columns[0],
            out columns[1],
            out columns[2],
            out columns[3]);
        Transpose(
            Vector128.WidenUpper(r0).AsInt32(),
            Vector128.WidenUpper(r1).AsInt32(),
            Vector128.WidenUpper(r2).AsInt32(),
            Vector128.WidenUpper(r3).AsInt32(),
            out columns[4],
            out columns[5],
            out columns[6],
            out columns[7]);
    }

    /// <summary>The inverse of <see cref="LoadTransposed"/>: the lanes are truncated to 16 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreTransposed(Span<ushort> samples, int first, int lineStep, ReadOnlySpan<Vector128<int>> columns)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            var u0 = Vector128.Narrow(columns[0].AsUInt32(), columns[4].AsUInt32()).AsUInt32();
            var u1 = Vector128.Narrow(columns[2].AsUInt32(), columns[6].AsUInt32()).AsUInt32();
            var u2 = Vector128.Narrow(columns[1].AsUInt32(), columns[5].AsUInt32()).AsUInt32();
            var u3 = Vector128.Narrow(columns[3].AsUInt32(), columns[7].AsUInt32()).AsUInt32();
            var t0 = AdvSimd.Arm64.TransposeEven(u0, u1).AsUInt16();
            var t2 = AdvSimd.Arm64.TransposeOdd(u0, u1).AsUInt16();
            var t1 = AdvSimd.Arm64.TransposeEven(u2, u3).AsUInt16();
            var t3 = AdvSimd.Arm64.TransposeOdd(u2, u3).AsUInt16();
            AdvSimd.Arm64.TransposeEven(t0, t1).CopyTo(samples.Slice(first, 8));
            AdvSimd.Arm64.TransposeOdd(t0, t1).CopyTo(samples.Slice(first + lineStep, 8));
            AdvSimd.Arm64.TransposeEven(t2, t3).CopyTo(samples.Slice(first + (2 * lineStep), 8));
            AdvSimd.Arm64.TransposeOdd(t2, t3).CopyTo(samples.Slice(first + (3 * lineStep), 8));
            return;
        }

        Transpose(columns[0], columns[1], columns[2], columns[3], out var low0, out var low1, out var low2, out var low3);
        Transpose(columns[4], columns[5], columns[6], columns[7], out var high0, out var high1, out var high2, out var high3);
        Vector128.Narrow(low0.AsUInt32(), high0.AsUInt32()).CopyTo(samples.Slice(first, 8));
        Vector128.Narrow(low1.AsUInt32(), high1.AsUInt32()).CopyTo(samples.Slice(first + lineStep, 8));
        Vector128.Narrow(low2.AsUInt32(), high2.AsUInt32()).CopyTo(samples.Slice(first + (2 * lineStep), 8));
        Vector128.Narrow(low3.AsUInt32(), high3.AsUInt32()).CopyTo(samples.Slice(first + (3 * lineStep), 8));
    }

    /// <summary>
    /// The columns of 8 rows of 4 samples: the lane i of the output j is the lane j of the input i, in the lower half of its
    /// vector.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TransposeRows4(Vector128<short> v0, Vector128<short> v1, Vector128<short> v2, Vector128<short> v3, Vector128<short> v4, Vector128<short> v5, Vector128<short> v6, Vector128<short> v7, out Vector128<short> r0, out Vector128<short> r1, out Vector128<short> r2, out Vector128<short> r3)
    {
        var a0 = ZipLow(v0, v1).AsInt32();
        var a1 = ZipLow(v2, v3).AsInt32();
        var a2 = ZipLow(v4, v5).AsInt32();
        var a3 = ZipLow(v6, v7).AsInt32();
        var b0 = ZipLow(a0, a1).AsInt64();
        var b1 = ZipHigh(a0, a1).AsInt64();
        var b2 = ZipLow(a2, a3).AsInt64();
        var b3 = ZipHigh(a2, a3).AsInt64();
        r0 = ZipLow(b0, b2).AsInt16();
        r1 = ZipHigh(b0, b2).AsInt16();
        r2 = ZipLow(b1, b3).AsInt16();
        r3 = ZipHigh(b1, b3).AsInt16();
    }

    /// <summary>The inverse of <see cref="TransposeRows4"/>, with two rows per output: the rows 2j and 2j + 1 in the output j.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TransposeColumns4(Vector128<short> v0, Vector128<short> v1, Vector128<short> v2, Vector128<short> v3, out Vector128<short> r0, out Vector128<short> r1, out Vector128<short> r2, out Vector128<short> r3)
    {
        var a0 = ZipLow(v0, v1).AsInt32();
        var a1 = ZipHigh(v0, v1).AsInt32();
        var a2 = ZipLow(v2, v3).AsInt32();
        var a3 = ZipHigh(v2, v3).AsInt32();
        r0 = ZipLow(a0, a2).AsInt16();
        r1 = ZipHigh(a0, a2).AsInt16();
        r2 = ZipLow(a1, a3).AsInt16();
        r3 = ZipHigh(a1, a3).AsInt16();
    }

    /// <summary>
    /// Two 4x4 transpositions, of the lanes 0 to 3 and of the lanes 4 to 7: the lane i of the output j is the lane j of the input
    /// i, and the lane 4 + i the lane 4 + j.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TransposePairs4(Vector128<short> v0, Vector128<short> v1, Vector128<short> v2, Vector128<short> v3, out Vector128<short> r0, out Vector128<short> r1, out Vector128<short> r2, out Vector128<short> r3)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            var even0 = AdvSimd.Arm64.TransposeEven(v0, v1).AsInt32();
            var odd0 = AdvSimd.Arm64.TransposeOdd(v0, v1).AsInt32();
            var even1 = AdvSimd.Arm64.TransposeEven(v2, v3).AsInt32();
            var odd1 = AdvSimd.Arm64.TransposeOdd(v2, v3).AsInt32();
            r0 = AdvSimd.Arm64.TransposeEven(even0, even1).AsInt16();
            r1 = AdvSimd.Arm64.TransposeEven(odd0, odd1).AsInt16();
            r2 = AdvSimd.Arm64.TransposeOdd(even0, even1).AsInt16();
            r3 = AdvSimd.Arm64.TransposeOdd(odd0, odd1).AsInt16();
            return;
        }

        // The rows 0 to 3 of two columns, and the rows 4 to 7 of two columns
        TransposeColumns4(v0, v1, v2, v3, out var low01, out var low23, out var high01, out var high23);
        r0 = ZipLow(low01.AsInt64(), high01.AsInt64()).AsInt16();
        r1 = ZipHigh(low01.AsInt64(), high01.AsInt64()).AsInt16();
        r2 = ZipLow(low23.AsInt64(), high23.AsInt64()).AsInt16();
        r3 = ZipHigh(low23.AsInt64(), high23.AsInt64()).AsInt16();
    }

    /// <summary><c>Round2( x, shift )</c> of the lanes, for a shift of at least 1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> ShiftRightArithmeticRounded(Vector128<short> value, int shift)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.ShiftArithmeticRounded(value, Vector128.Create((short)-shift));

        return (value >> shift) + ((value >> (shift - 1)) & Vector128<short>.One);
    }

    /// <summary>The sums of the pairs of consecutive lanes of <paramref name="lower"/>, then of <paramref name="upper"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> AddPairwise(Vector128<short> lower, Vector128<short> upper)
        => AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.AddPairwise(lower, upper) : Ssse3.HorizontalAdd(lower, upper);

    /// <summary><c>(2 * left * right + (1 &lt;&lt; 15)) >> 16</c>, for lanes that are not both -32768.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> MultiplyRoundedDoublingHigh(Vector128<short> left, Vector128<short> right)
        => AdvSimd.IsSupported ? AdvSimd.MultiplyRoundedDoublingSaturateHigh(left, right) : Ssse3.MultiplyHighRoundScale(left, right);

    /// <summary>The magnitudes of the differences of lanes whose difference fits 16 bits with its sign.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> AbsoluteDifference(Vector128<short> left, Vector128<short> right)
        => AdvSimd.IsSupported ? AdvSimd.AbsoluteDifference(left, right).AsInt16() : Vector128.Abs(left - right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> ZipLow(Vector128<short> first, Vector128<short> second)
        => AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipLow(first, second) : Sse2.UnpackLow(first, second);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> ZipHigh(Vector128<short> first, Vector128<short> second)
        => AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipHigh(first, second) : Sse2.UnpackHigh(first, second);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<long> ZipLow(Vector128<long> first, Vector128<long> second)
        => AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipLow(first, second) : Sse2.UnpackLow(first, second);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<long> ZipHigh(Vector128<long> first, Vector128<long> second)
        => AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipHigh(first, second) : Sse2.UnpackHigh(first, second);

    /// <summary>An 8x8 transposition: the lane i of the output j is the lane j of the input i.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose(Vector128<short> v0, Vector128<short> v1, Vector128<short> v2, Vector128<short> v3, Vector128<short> v4, Vector128<short> v5, Vector128<short> v6, Vector128<short> v7, out Vector128<short> r0, out Vector128<short> r1, out Vector128<short> r2, out Vector128<short> r3, out Vector128<short> r4, out Vector128<short> r5, out Vector128<short> r6, out Vector128<short> r7)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            // The pairs of rows, then the pairs of pairs, then the halves: t0 holds the even lanes of rows 0 and 1, u0 the
            // lanes 0 and 4 of rows 0 to 3
            var t0 = AdvSimd.Arm64.TransposeEven(v0, v1).AsInt32();
            var t1 = AdvSimd.Arm64.TransposeOdd(v0, v1).AsInt32();
            var t2 = AdvSimd.Arm64.TransposeEven(v2, v3).AsInt32();
            var t3 = AdvSimd.Arm64.TransposeOdd(v2, v3).AsInt32();
            var t4 = AdvSimd.Arm64.TransposeEven(v4, v5).AsInt32();
            var t5 = AdvSimd.Arm64.TransposeOdd(v4, v5).AsInt32();
            var t6 = AdvSimd.Arm64.TransposeEven(v6, v7).AsInt32();
            var t7 = AdvSimd.Arm64.TransposeOdd(v6, v7).AsInt32();
            var u0 = AdvSimd.Arm64.TransposeEven(t0, t2).AsInt64();
            var u2 = AdvSimd.Arm64.TransposeOdd(t0, t2).AsInt64();
            var u1 = AdvSimd.Arm64.TransposeEven(t1, t3).AsInt64();
            var u3 = AdvSimd.Arm64.TransposeOdd(t1, t3).AsInt64();
            var u4 = AdvSimd.Arm64.TransposeEven(t4, t6).AsInt64();
            var u6 = AdvSimd.Arm64.TransposeOdd(t4, t6).AsInt64();
            var u5 = AdvSimd.Arm64.TransposeEven(t5, t7).AsInt64();
            var u7 = AdvSimd.Arm64.TransposeOdd(t5, t7).AsInt64();
            r0 = AdvSimd.Arm64.TransposeEven(u0, u4).AsInt16();
            r4 = AdvSimd.Arm64.TransposeOdd(u0, u4).AsInt16();
            r1 = AdvSimd.Arm64.TransposeEven(u1, u5).AsInt16();
            r5 = AdvSimd.Arm64.TransposeOdd(u1, u5).AsInt16();
            r2 = AdvSimd.Arm64.TransposeEven(u2, u6).AsInt16();
            r6 = AdvSimd.Arm64.TransposeOdd(u2, u6).AsInt16();
            r3 = AdvSimd.Arm64.TransposeEven(u3, u7).AsInt16();
            r7 = AdvSimd.Arm64.TransposeOdd(u3, u7).AsInt16();
            return;
        }

        // The lanes 0 to 3 and 4 to 7 of the pairs of rows, then the pairs of pairs, then the halves: a0 holds the lanes 0 to 3
        // of rows 0 and 1, b0 the lanes 0 and 1 of rows 0 to 3
        var a0 = Sse2.UnpackLow(v0, v1).AsInt32();
        var a1 = Sse2.UnpackHigh(v0, v1).AsInt32();
        var a2 = Sse2.UnpackLow(v2, v3).AsInt32();
        var a3 = Sse2.UnpackHigh(v2, v3).AsInt32();
        var a4 = Sse2.UnpackLow(v4, v5).AsInt32();
        var a5 = Sse2.UnpackHigh(v4, v5).AsInt32();
        var a6 = Sse2.UnpackLow(v6, v7).AsInt32();
        var a7 = Sse2.UnpackHigh(v6, v7).AsInt32();
        var b0 = Sse2.UnpackLow(a0, a2).AsInt64();
        var b1 = Sse2.UnpackHigh(a0, a2).AsInt64();
        var b2 = Sse2.UnpackLow(a1, a3).AsInt64();
        var b3 = Sse2.UnpackHigh(a1, a3).AsInt64();
        var b4 = Sse2.UnpackLow(a4, a6).AsInt64();
        var b5 = Sse2.UnpackHigh(a4, a6).AsInt64();
        var b6 = Sse2.UnpackLow(a5, a7).AsInt64();
        var b7 = Sse2.UnpackHigh(a5, a7).AsInt64();
        r0 = Sse2.UnpackLow(b0, b4).AsInt16();
        r1 = Sse2.UnpackHigh(b0, b4).AsInt16();
        r2 = Sse2.UnpackLow(b1, b5).AsInt16();
        r3 = Sse2.UnpackHigh(b1, b5).AsInt16();
        r4 = Sse2.UnpackLow(b2, b6).AsInt16();
        r5 = Sse2.UnpackHigh(b2, b6).AsInt16();
        r6 = Sse2.UnpackLow(b3, b7).AsInt16();
        r7 = Sse2.UnpackHigh(b3, b7).AsInt16();
    }
}
