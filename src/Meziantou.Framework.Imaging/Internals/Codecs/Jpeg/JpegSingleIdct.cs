using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The 8x8 inverse DCT of <see cref="JpegIdct"/> computed in IEEE single precision, with a proof that the samples are the
/// ones of the double-precision reference: a block whose proof fails is not written, and the caller transforms it in
/// double precision.
/// </summary>
/// <remarks>
/// <para>
/// Single precision handles twice as many columns and rows per instruction. Its result differs from the one of the
/// reference, but a sample is <c>floor(x + 128.5)</c>: the two samples can only differ when <c>x + 128.5</c> is closer to an
/// integer than the error of the single-precision value. The transform gives the values in 16.16 fixed point, whose
/// fractional parts are compared with a bound of that error. The bound is a few hundred-thousandths for the coefficients
/// of a photograph, so a few blocks in a hundred are computed twice.
/// </para>
/// <para>
/// The bound. Let <c>u = 2^-24</c> be the relative rounding error of an operation, <c>S</c> the sum of the magnitudes of the 64
/// dequantized coefficients, which are exact (integers below <c>2^24</c>), and <c>c = 0.4904</c> the largest constant of the
/// transform. An output of a pass goes through at most 6 roundings (the one of its constant, the product, up to
/// three fused additions, the final butterfly), so the first pass is wrong by at most <c>6u * c * S(column)</c>, which the
/// second pass scales by <c>c</c>, and the second pass adds its own <c>6u * c^2 * S</c>: <c>12u * c^2 * S = 2.89u * S</c> in
/// total. The offset 128.5, which is added with the DC term, takes part in three roundings: <c>386u</c>. In units of
/// <c>2^-16</c>, <c>u</c> is <c>1/256</c>: <c>(3S + 386) / 256</c>. The bound used adds 4 units to the integer part of <c>3S / 256</c>: 1.51 for
/// the offset, 1 for that truncation, 1 for the truncation of the conversion to fixed point, and the rest for the terms in <c>u^2</c>
/// and the error of the double-precision reference (about <c>10^-12</c>).
/// </para>
/// </remarks>
internal static class JpegSingleIdct
{
    private const float C0 = 0.35355339059327373f;
    private const float C1 = 0.4903926402016152f;
    private const float C2 = 0.46193976625564337f;
    private const float C3 = 0.4157348061512726f;
    private const float C5 = 0.27778511650980114f;
    private const float C6 = 0.19134171618254492f;
    private const float C7 = 0.09754516100806417f;

    /// <summary>The second pass multiplies its constants by this power of two, which is exact: its outputs are in 16.16 fixed point.</summary>
    private const float FixedPointOne = 65536;

    /// <summary>The largest quantization value of the tables this transform accepts: the products and their sum stay exact.</summary>
    private const int MaxQuantizationValue = 255;

    /// <summary>The largest error bound, in units of 2^-16, for which the transform is tried: above it, most blocks would fail.</summary>
    private const int MaxErrorBound = 1024;

    /// <summary>Gets a value indicating whether <see cref="TryTransform"/> can be used.</summary>
    public static bool IsSupported => AdvSimd.Arm64.IsSupported;

    /// <summary>
    /// Gets the table that <see cref="TryTransform"/> takes: the quantization values, or no value when one is too large for
    /// the transform or when it is not supported.
    /// </summary>
    /// <param name="quantization">The 64 quantization values, in natural order.</param>
    public static short[] CreateTable(ReadOnlySpan<ushort> quantization)
    {
        Span<short> values = stackalloc short[64];
        return CreateTable(quantization, values).ToArray();
    }

    /// <summary>Gets the table of <see cref="CreateTable(ReadOnlySpan{ushort})"/> in a buffer.</summary>
    /// <param name="quantization">The 64 quantization values, in natural order.</param>
    /// <param name="buffer">The buffer of the table: 64 values.</param>
    public static ReadOnlySpan<short> CreateTable(ReadOnlySpan<ushort> quantization, Span<short> buffer)
    {
        if (!IsSupported || quantization.Length != 64 || quantization.ContainsAnyExceptInRange((ushort)0, (ushort)MaxQuantizationValue))
            return [];

        var table = buffer[..64];
        for (var i = 0; i < table.Length; i++)
        {
            table[i] = (short)quantization[i];
        }

        return table;
    }

    /// <summary>
    /// Writes the samples of a block, the same as <see cref="JpegIdct.TransformQuantized"/>, or returns <see langword="false"/>
    /// without writing anything when single precision does not prove them.
    /// </summary>
    /// <param name="coefficients">The 64 quantized coefficients, natural order.</param>
    /// <param name="table">The table given by <see cref="CreateTable(ReadOnlySpan{ushort})"/>.</param>
    /// <param name="destination">The first sample of the block.</param>
    /// <param name="stride">The distance between two sample rows.</param>
    /// <param name="sparse">Whether every coefficient outside the top-left 4x4 corner is zero.</param>
    public static bool TryTransform(ReadOnlySpan<short> coefficients, ReadOnlySpan<short> table, Span<byte> destination, int stride, bool sparse)
    {
        if (!AdvSimd.Arm64.IsSupported || table.Length < 64)
            return false;

        // Bounds are checked once here; the loads and stores below use unchecked references
        ArgumentOutOfRangeException.ThrowIfLessThan(coefficients.Length, 64);
        ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, (7 * stride) + 8);
        ref var source = ref unsafe(MemoryMarshal.GetReference(coefficients));
        ref var scales = ref unsafe(MemoryMarshal.GetReference(table));
        ref var output = ref unsafe(MemoryMarshal.GetReference(destination));
        return sparse ? TryTransformSparse(ref source, ref scales, ref output, stride) : TryTransformDense(ref source, ref scales, ref output, stride);
    }

    private static bool TryTransformSparse(ref short source, ref short scales, ref byte output, int stride)
    {
        // Columns 0 to 3, whose rows 4 to 7 are zero
        var sum = Vector128<int>.Zero;
        var even = Vector128.Create(C0, C2, C6, 0);
        var odd = Vector128.Create(C1, C3, C5, C7);
        var x0 = LoadLower(ref source, ref scales, 0, ref sum);
        var x1 = LoadLower(ref source, ref scales, 8, ref sum);
        var x2 = LoadLower(ref source, ref scales, 16, ref sum);
        var x3 = LoadLower(ref source, ref scales, 24, ref sum);
        Transform1D(x0, x1, x2, x3, Vector128<float>.Zero, even, odd, out var o0, out var o1, out var o2, out var o3, out var o4, out var o5, out var o6, out var o7);

        // Rows, whose samples 4 to 7 are zero: lane k of a vector is the row y + k
        var offset = Vector128.Create(128.5f * FixedPointOne);
        var scaledEven = Vector128.Create(C0 * FixedPointOne, C2 * FixedPointOne, C6 * FixedPointOne, 0);
        var scaledOdd = Vector128.Create(C1 * FixedPointOne, C3 * FixedPointOne, C5 * FixedPointOne, C7 * FixedPointOne);
        Transpose(ref o0, ref o1, ref o2, ref o3);
        Transform1D(o0, o1, o2, o3, offset, scaledEven, scaledOdd, out var a0, out var a1, out var a2, out var a3, out var a4, out var a5, out var a6, out var a7);
        Transpose(ref o4, ref o5, ref o6, ref o7);
        Transform1D(o4, o5, o6, o7, offset, scaledEven, scaledOdd, out var b0, out var b1, out var b2, out var b3, out var b4, out var b5, out var b6, out var b7);
        return TryStore(sum, a0, a1, a2, a3, a4, a5, a6, a7, b0, b1, b2, b3, b4, b5, b6, b7, ref output, stride);
    }

    private static bool TryTransformDense(ref short source, ref short scales, ref byte output, int stride)
    {
        // Columns 0 to 3, then 4 to 7
        var sum = Vector128<int>.Zero;
        var even = Vector128.Create(C0, C2, C6, 0);
        var odd = Vector128.Create(C1, C3, C5, C7);
        Load(ref source, ref scales, 0, ref sum, out var l0, out var h0);
        Load(ref source, ref scales, 8, ref sum, out var l1, out var h1);
        Load(ref source, ref scales, 16, ref sum, out var l2, out var h2);
        Load(ref source, ref scales, 24, ref sum, out var l3, out var h3);
        Load(ref source, ref scales, 32, ref sum, out var l4, out var h4);
        Load(ref source, ref scales, 40, ref sum, out var l5, out var h5);
        Load(ref source, ref scales, 48, ref sum, out var l6, out var h6);
        Load(ref source, ref scales, 56, ref sum, out var l7, out var h7);
        Transform1D(l0, l1, l2, l3, l4, l5, l6, l7, Vector128<float>.Zero, even, odd, out l0, out l1, out l2, out l3, out l4, out l5, out l6, out l7);
        Transform1D(h0, h1, h2, h3, h4, h5, h6, h7, Vector128<float>.Zero, even, odd, out h0, out h1, out h2, out h3, out h4, out h5, out h6, out h7);

        // Rows 0 to 3, then 4 to 7: lane k of a vector is the row y + k
        var offset = Vector128.Create(128.5f * FixedPointOne);
        var scaledEven = Vector128.Create(C0 * FixedPointOne, C2 * FixedPointOne, C6 * FixedPointOne, 0);
        var scaledOdd = Vector128.Create(C1 * FixedPointOne, C3 * FixedPointOne, C5 * FixedPointOne, C7 * FixedPointOne);
        Transpose(ref l0, ref l1, ref l2, ref l3);
        Transpose(ref h0, ref h1, ref h2, ref h3);
        Transform1D(l0, l1, l2, l3, h0, h1, h2, h3, offset, scaledEven, scaledOdd, out l0, out l1, out l2, out l3, out h0, out h1, out h2, out h3);
        Transpose(ref l4, ref l5, ref l6, ref l7);
        Transpose(ref h4, ref h5, ref h6, ref h7);
        Transform1D(l4, l5, l6, l7, h4, h5, h6, h7, offset, scaledEven, scaledOdd, out l4, out l5, out l6, out l7, out h4, out h5, out h6, out h7);
        return TryStore(sum, l0, l1, l2, l3, h0, h1, h2, h3, l4, l5, l6, l7, h4, h5, h6, h7, ref output, stride);
    }

    /// <summary>Dequantizes four coefficients, exactly, and adds their magnitudes to a sum.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> LoadLower(ref short source, ref short scales, int index, ref Vector128<int> sum)
    {
        var product = AdvSimd.MultiplyWideningLower(unsafe(Vector64.LoadUnsafe(ref source, (nuint)index)), unsafe(Vector64.LoadUnsafe(ref scales, (nuint)index)));
        sum = AdvSimd.AbsoluteDifferenceAdd(sum, product, Vector128<int>.Zero);
        return AdvSimd.ConvertToSingle(product);
    }

    /// <summary>Dequantizes eight coefficients, exactly, and adds their magnitudes to a sum.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Load(ref short source, ref short scales, int index, ref Vector128<int> sum, out Vector128<float> lower, out Vector128<float> upper)
    {
        var values = unsafe(Vector128.LoadUnsafe(ref source, (nuint)index));
        var factors = unsafe(Vector128.LoadUnsafe(ref scales, (nuint)index));
        var low = AdvSimd.MultiplyWideningLower(values.GetLower(), factors.GetLower());
        var high = AdvSimd.MultiplyWideningUpper(values, factors);
        sum = AdvSimd.AbsoluteDifferenceAdd(sum, low, Vector128<int>.Zero);
        sum = AdvSimd.AbsoluteDifferenceAdd(sum, high, Vector128<int>.Zero);
        lower = AdvSimd.ConvertToSingle(low);
        upper = AdvSimd.ConvertToSingle(high);
    }

    /// <summary>Transposes four rows of four values.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose(ref Vector128<float> r0, ref Vector128<float> r1, ref Vector128<float> r2, ref Vector128<float> r3)
    {
        var t0 = AdvSimd.Arm64.ZipLow(r0, r2);
        var t1 = AdvSimd.Arm64.ZipLow(r1, r3);
        var t2 = AdvSimd.Arm64.ZipHigh(r0, r2);
        var t3 = AdvSimd.Arm64.ZipHigh(r1, r3);
        r0 = AdvSimd.Arm64.ZipLow(t0, t1);
        r1 = AdvSimd.Arm64.ZipHigh(t0, t1);
        r2 = AdvSimd.Arm64.ZipLow(t2, t3);
        r3 = AdvSimd.Arm64.ZipHigh(t2, t3);
    }

    /// <summary>The expressions of the eight-input <c>Transform1D</c> of <see cref="JpegIdct"/>, with fused multiply-adds and an offset added to every output; the constants are given as (C0, C2, C6) and (C1, C3, C5, C7).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transform1D(
        Vector128<float> x0, Vector128<float> x1, Vector128<float> x2, Vector128<float> x3, Vector128<float> x4, Vector128<float> x5, Vector128<float> x6, Vector128<float> x7, Vector128<float> offset, Vector128<float> even, Vector128<float> odd,
        out Vector128<float> o0, out Vector128<float> o1, out Vector128<float> o2, out Vector128<float> o3, out Vector128<float> o4, out Vector128<float> o5, out Vector128<float> o6, out Vector128<float> o7)
    {
        var a = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(offset, x0 + x4, even, 0);
        var b = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(offset, x0 - x4, even, 0);
        var p = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x2, even, 1), x6, even, 2);
        var q = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x2, even, 2), x6, even, 1);
        var e0 = a + p;
        var e1 = b + q;
        var e2 = b - q;
        var e3 = a - p;

        var d0 = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x1, odd, 0), x3, odd, 1);
        d0 = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(d0, x5, odd, 2);
        d0 = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(d0, x7, odd, 3);
        var d1 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x1, odd, 1), x3, odd, 3);
        d1 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(d1, x5, odd, 0);
        d1 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(d1, x7, odd, 2);
        var d2 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x1, odd, 2), x3, odd, 0);
        d2 = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(d2, x5, odd, 3);
        d2 = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(d2, x7, odd, 1);
        var d3 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x1, odd, 3), x3, odd, 2);
        d3 = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(d3, x5, odd, 1);
        d3 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(d3, x7, odd, 0);

        o0 = e0 + d0;
        o7 = e0 - d0;
        o1 = e1 + d1;
        o6 = e1 - d1;
        o2 = e2 + d2;
        o5 = e2 - d2;
        o3 = e3 + d3;
        o4 = e3 - d3;
    }

    /// <summary>The transform of eight inputs whose last four are zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transform1D(
        Vector128<float> x0, Vector128<float> x1, Vector128<float> x2, Vector128<float> x3, Vector128<float> offset, Vector128<float> even, Vector128<float> odd,
        out Vector128<float> o0, out Vector128<float> o1, out Vector128<float> o2, out Vector128<float> o3, out Vector128<float> o4, out Vector128<float> o5, out Vector128<float> o6, out Vector128<float> o7)
    {
        var a = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(offset, x0, even, 0);
        var e0 = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(a, x2, even, 1);
        var e1 = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(a, x2, even, 2);
        var e2 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(a, x2, even, 2);
        var e3 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(a, x2, even, 1);

        var d0 = AdvSimd.Arm64.FusedMultiplyAddBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x1, odd, 0), x3, odd, 1);
        var d1 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x1, odd, 1), x3, odd, 3);
        var d2 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x1, odd, 2), x3, odd, 0);
        var d3 = AdvSimd.Arm64.FusedMultiplySubtractBySelectedScalar(AdvSimd.MultiplyBySelectedScalar(x1, odd, 3), x3, odd, 2);

        o0 = e0 + d0;
        o7 = e0 - d0;
        o1 = e1 + d1;
        o6 = e1 - d1;
        o2 = e2 + d2;
        o5 = e2 - d2;
        o3 = e3 + d3;
        o4 = e3 - d3;
    }

    /// <summary>
    /// Writes the samples when the error bound proves them: <c>a[n]</c> holds the sample <c>n</c> of the rows 0 to 3, <c>b[n]</c> the one
    /// of the rows 4 to 7, with their offset of 128.5, in 16.16 fixed point.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryStore(
        Vector128<int> sum,
        Vector128<float> a0, Vector128<float> a1, Vector128<float> a2, Vector128<float> a3, Vector128<float> a4, Vector128<float> a5, Vector128<float> a6, Vector128<float> a7,
        Vector128<float> b0, Vector128<float> b1, Vector128<float> b2, Vector128<float> b3, Vector128<float> b4, Vector128<float> b5, Vector128<float> b6, Vector128<float> b7,
        ref byte output, int stride)
    {
        // The sum of the magnitudes is below 2^29: 64 products of a 16-bit and an 8-bit value
        var bound = ((3 * AdvSimd.Arm64.AddAcross(sum).ToScalar()) >> 8) + 4;
        if (bound > MaxErrorBound)
            return false;

        // The fractional part f is far enough from 0 and 65536 when (ushort)(f + bound) is at least 2 * bound
        var boundVector = Vector128.Create((ushort)bound);
        var smallest = Vector128<ushort>.AllBitsSet;
        var s0 = Split(a0, a1, boundVector, ref smallest);
        var s1 = Split(a2, a3, boundVector, ref smallest);
        var s2 = Split(a4, a5, boundVector, ref smallest);
        var s3 = Split(a6, a7, boundVector, ref smallest);
        var s4 = Split(b0, b1, boundVector, ref smallest);
        var s5 = Split(b2, b3, boundVector, ref smallest);
        var s6 = Split(b4, b5, boundVector, ref smallest);
        var s7 = Split(b6, b7, boundVector, ref smallest);
        if (AdvSimd.Arm64.MinAcross(smallest).ToScalar() <= 2 * bound)
            return false;

        // Each vector of bytes holds four samples of each of four rows: the sample n of the row k is at 4 * (n % 4) + k
        StoreRows(Narrow(s0, s1), Narrow(s2, s3), ref output, stride);
        StoreRows(Narrow(s4, s5), Narrow(s6, s7), ref unsafe(Unsafe.Add(ref output, 4 * stride)), stride);
        return true;
    }

    /// <summary>Gets the integer parts of eight values, and folds the distance of their fractional parts from an integer into a minimum.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Split(Vector128<float> first, Vector128<float> second, Vector128<ushort> bound, ref Vector128<ushort> smallest)
    {
        // A value out of the range of 16.16 fixed point saturates, to a fractional part that the bound rejects
        var low = AdvSimd.ConvertToInt32RoundToZero(first).AsInt16();
        var high = AdvSimd.ConvertToInt32RoundToZero(second).AsInt16();
        smallest = AdvSimd.Min(smallest, AdvSimd.Arm64.UnzipEven(low, high).AsUInt16() + bound);
        return AdvSimd.Arm64.UnzipOdd(low, high);
    }

    /// <summary>Clamps sixteen integers to 0..255.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Narrow(Vector128<short> first, Vector128<short> second) => AdvSimd.ExtractNarrowingSaturateUnsignedUpper(AdvSimd.ExtractNarrowingSaturateUnsignedLower(first), second);

    /// <summary>Writes four rows of eight samples, given by columns of four.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreRows(Vector128<byte> left, Vector128<byte> right, ref byte output, int stride)
    {
        var r01 = AdvSimd.Arm64.VectorTableLookup((left, right), Vector128.Create((byte)0, 4, 8, 12, 16, 20, 24, 28, 1, 5, 9, 13, 17, 21, 25, 29)).AsUInt64();
        var r23 = AdvSimd.Arm64.VectorTableLookup((left, right), Vector128.Create((byte)2, 6, 10, 14, 18, 22, 26, 30, 3, 7, 11, 15, 19, 23, 27, 31)).AsUInt64();
        unsafe { Unsafe.WriteUnaligned(ref output, r01.ToScalar()); }
        unsafe { Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, stride), r01.GetElement(1)); }
        unsafe { Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, 2 * stride), r23.ToScalar()); }
        unsafe { Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, 3 * stride), r23.GetElement(1)); }
    }
}
