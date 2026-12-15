using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The vector operations of the HEVC kernels that the cross-platform <see cref="Vector128"/> API does not express: the
/// AdvSimd instructions on Arm64, the SSE2 ones on x64. Both compute the same lanes. The kernels use them when
/// <see cref="IsSupported"/> is true and run their scalar reference otherwise.
/// </summary>
internal static class HevcSimd
{
    /// <summary>Whether the operations are hardware accelerated.</summary>
    public static bool IsSupported => AdvSimd.Arm64.IsSupported || Sse41.IsSupported;

    /// <summary>An 8x8 transposition of 16-bit lanes, in place: the lane i of the vector j becomes the lane j of the vector i.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose8x8(ref Vector128<short> r0, ref Vector128<short> r1, ref Vector128<short> r2, ref Vector128<short> r3, ref Vector128<short> r4, ref Vector128<short> r5, ref Vector128<short> r6, ref Vector128<short> r7)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            // Pairs of 16-bit lanes, then of 32-bit lanes, then of 64-bit lanes
            var t0 = AdvSimd.Arm64.TransposeEven(r0, r1).AsInt32();
            var t1 = AdvSimd.Arm64.TransposeOdd(r0, r1).AsInt32();
            var t2 = AdvSimd.Arm64.TransposeEven(r2, r3).AsInt32();
            var t3 = AdvSimd.Arm64.TransposeOdd(r2, r3).AsInt32();
            var t4 = AdvSimd.Arm64.TransposeEven(r4, r5).AsInt32();
            var t5 = AdvSimd.Arm64.TransposeOdd(r4, r5).AsInt32();
            var t6 = AdvSimd.Arm64.TransposeEven(r6, r7).AsInt32();
            var t7 = AdvSimd.Arm64.TransposeOdd(r6, r7).AsInt32();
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
        }
        else
        {
            // Lanes 0-3 and 4-7 of pairs of rows, then pairs of columns of 4 rows, then the columns
            var a0 = Sse2.UnpackLow(r0, r1).AsInt32();
            var a1 = Sse2.UnpackHigh(r0, r1).AsInt32();
            var a2 = Sse2.UnpackLow(r2, r3).AsInt32();
            var a3 = Sse2.UnpackHigh(r2, r3).AsInt32();
            var a4 = Sse2.UnpackLow(r4, r5).AsInt32();
            var a5 = Sse2.UnpackHigh(r4, r5).AsInt32();
            var a6 = Sse2.UnpackLow(r6, r7).AsInt32();
            var a7 = Sse2.UnpackHigh(r6, r7).AsInt32();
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

    /// <summary>
    /// A 4x4 transposition of 16-bit lanes, in place, two rows per vector: <paramref name="rows01"/> has the rows 0 and 1 in
    /// its lanes 0 to 3 and 4 to 7, <paramref name="rows23"/> the rows 2 and 3.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose4x4(ref Vector128<short> rows01, ref Vector128<short> rows23)
    {
        // The lanes of the rows 0 and 2, then 1 and 3, interleaved; then those of both halves
        if (AdvSimd.Arm64.IsSupported)
        {
            var t0 = AdvSimd.Arm64.ZipLow(rows01, rows23);
            var t1 = AdvSimd.Arm64.ZipHigh(rows01, rows23);
            rows01 = AdvSimd.Arm64.ZipLow(t0, t1);
            rows23 = AdvSimd.Arm64.ZipHigh(t0, t1);
        }
        else
        {
            var t0 = Sse2.UnpackLow(rows01, rows23);
            var t1 = Sse2.UnpackHigh(rows01, rows23);
            rows01 = Sse2.UnpackLow(t0, t1);
            rows23 = Sse2.UnpackHigh(t0, t1);
        }
    }

    /// <summary>Exchanges the lanes 0 to 3 and 4 to 7.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> SwapHalves(Vector128<short> value) => Vector128.Shuffle(value.AsInt64(), Vector128.Create(1L, 0)).AsInt16();

    /// <summary>The lanes 4 to 7 in both halves.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> BroadcastUpperHalf(Vector128<short> value) => Vector128.Shuffle(value.AsInt64(), Vector128.Create(1L, 1)).AsInt16();

    /// <summary>
    /// The columns of 4 rows of 8 samples around an edge, p3, p2, p1, p0, q0, q1, q2 and q3: each result has the 4 values of
    /// a column p in its lanes 0 to 3 and those of the column q at the same distance of the edge in its lanes 4 to 7.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TransposeToSides(Vector128<short> r0, Vector128<short> r1, Vector128<short> r2, Vector128<short> r3, out Vector128<short> x0, out Vector128<short> x1, out Vector128<short> x2, out Vector128<short> x3)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            // The columns 2i and 2i + 1 of the rows 0 and 1, then 2 and 3; then one column in each half
            var t0 = AdvSimd.Arm64.TransposeEven(r0, r1).AsInt32();
            var t1 = AdvSimd.Arm64.TransposeOdd(r0, r1).AsInt32();
            var t2 = AdvSimd.Arm64.TransposeEven(r2, r3).AsInt32();
            var t3 = AdvSimd.Arm64.TransposeOdd(r2, r3).AsInt32();
            var p3q0 = AdvSimd.Arm64.TransposeEven(t0, t2).AsInt64();
            var p2q1 = AdvSimd.Arm64.TransposeEven(t1, t3).AsInt64();
            var p1q2 = AdvSimd.Arm64.TransposeOdd(t0, t2).AsInt64();
            var p0q3 = AdvSimd.Arm64.TransposeOdd(t1, t3).AsInt64();
            x0 = AdvSimd.Arm64.InsertSelectedScalar(p0q3, 1, p3q0, 1).AsInt16();
            x1 = AdvSimd.Arm64.InsertSelectedScalar(p1q2, 1, p2q1, 1).AsInt16();
            x2 = AdvSimd.Arm64.InsertSelectedScalar(p2q1, 1, p1q2, 1).AsInt16();
            x3 = AdvSimd.Arm64.InsertSelectedScalar(p3q0, 1, p0q3, 1).AsInt16();
        }
        else
        {
            var t0 = Sse2.UnpackLow(r0, r1).AsInt32();
            var t1 = Sse2.UnpackLow(r2, r3).AsInt32();
            var t2 = Sse2.UnpackHigh(r0, r1).AsInt32();
            var t3 = Sse2.UnpackHigh(r2, r3).AsInt32();
            var p3p2 = Sse2.UnpackLow(t0, t1).AsDouble();
            var p1p0 = Sse2.UnpackHigh(t0, t1).AsDouble();
            var q0q1 = Sse2.UnpackLow(t2, t3).AsDouble();
            var q2q3 = Sse2.UnpackHigh(t2, t3).AsDouble();
            x0 = Sse2.Shuffle(p1p0, q0q1, 0b01).AsInt16();
            x1 = Sse2.Shuffle(p1p0, q0q1, 0b10).AsInt16();
            x2 = Sse2.Shuffle(p3p2, q2q3, 0b01).AsInt16();
            x3 = Sse2.Shuffle(p3p2, q2q3, 0b10).AsInt16();
        }
    }

    /// <summary>The inverse of <see cref="TransposeToSides"/>: the 4 rows from the 8 columns.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TransposeFromSides(Vector128<short> x0, Vector128<short> x1, Vector128<short> x2, Vector128<short> x3, out Vector128<short> r0, out Vector128<short> r1, out Vector128<short> r2, out Vector128<short> r3)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            var p3q0 = AdvSimd.Arm64.InsertSelectedScalar(x3.AsInt64(), 1, x0.AsInt64(), 1).AsInt16();
            var p2q1 = AdvSimd.Arm64.InsertSelectedScalar(x2.AsInt64(), 1, x1.AsInt64(), 1).AsInt16();
            var p1q2 = AdvSimd.Arm64.InsertSelectedScalar(x1.AsInt64(), 1, x2.AsInt64(), 1).AsInt16();
            var p0q3 = AdvSimd.Arm64.InsertSelectedScalar(x0.AsInt64(), 1, x3.AsInt64(), 1).AsInt16();
            var t0 = AdvSimd.Arm64.TransposeEven(p3q0, p2q1).AsInt32();
            var t1 = AdvSimd.Arm64.TransposeOdd(p3q0, p2q1).AsInt32();
            var t2 = AdvSimd.Arm64.TransposeEven(p1q2, p0q3).AsInt32();
            var t3 = AdvSimd.Arm64.TransposeOdd(p1q2, p0q3).AsInt32();
            r0 = AdvSimd.Arm64.TransposeEven(t0, t2).AsInt16();
            r1 = AdvSimd.Arm64.TransposeEven(t1, t3).AsInt16();
            r2 = AdvSimd.Arm64.TransposeOdd(t0, t2).AsInt16();
            r3 = AdvSimd.Arm64.TransposeOdd(t1, t3).AsInt16();
        }
        else
        {
            // p3 p2 and p1 p0 interleaved, then the pairs of both; the same for the side q
            var p32 = Sse2.UnpackLow(x3, x2).AsInt32();
            var p10 = Sse2.UnpackLow(x1, x0).AsInt32();
            var q01 = Sse2.UnpackHigh(x0, x1).AsInt32();
            var q23 = Sse2.UnpackHigh(x2, x3).AsInt32();
            var p01 = Sse2.UnpackLow(p32, p10).AsInt64();
            var p23 = Sse2.UnpackHigh(p32, p10).AsInt64();
            var s01 = Sse2.UnpackLow(q01, q23).AsInt64();
            var s23 = Sse2.UnpackHigh(q01, q23).AsInt64();
            r0 = Sse2.UnpackLow(p01, s01).AsInt16();
            r1 = Sse2.UnpackHigh(p01, s01).AsInt16();
            r2 = Sse2.UnpackLow(p23, s23).AsInt16();
            r3 = Sse2.UnpackHigh(p23, s23).AsInt16();
        }
    }

    /// <summary>A 4x4 transposition of 32-bit lanes, in place: the lane i of the vector j becomes the lane j of the vector i.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose4x4(ref Vector128<int> r0, ref Vector128<int> r1, ref Vector128<int> r2, ref Vector128<int> r3)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            var t0 = AdvSimd.Arm64.TransposeEven(r0, r1).AsInt64();
            var t1 = AdvSimd.Arm64.TransposeOdd(r0, r1).AsInt64();
            var t2 = AdvSimd.Arm64.TransposeEven(r2, r3).AsInt64();
            var t3 = AdvSimd.Arm64.TransposeOdd(r2, r3).AsInt64();
            r0 = AdvSimd.Arm64.TransposeEven(t0, t2).AsInt32();
            r1 = AdvSimd.Arm64.TransposeEven(t1, t3).AsInt32();
            r2 = AdvSimd.Arm64.TransposeOdd(t0, t2).AsInt32();
            r3 = AdvSimd.Arm64.TransposeOdd(t1, t3).AsInt32();
        }
        else
        {
            var t0 = Sse2.UnpackLow(r0, r1).AsInt64();
            var t1 = Sse2.UnpackLow(r2, r3).AsInt64();
            var t2 = Sse2.UnpackHigh(r0, r1).AsInt64();
            var t3 = Sse2.UnpackHigh(r2, r3).AsInt64();
            r0 = Sse2.UnpackLow(t0, t1).AsInt32();
            r1 = Sse2.UnpackHigh(t0, t1).AsInt32();
            r2 = Sse2.UnpackLow(t2, t3).AsInt32();
            r3 = Sse2.UnpackHigh(t2, t3).AsInt32();
        }
    }

    /// <summary><see cref="Transpose4x4(ref Vector128{int}, ref Vector128{int}, ref Vector128{int}, ref Vector128{int})"/> in each 128-bit half, with AVX2.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose4x4(ref Vector256<int> r0, ref Vector256<int> r1, ref Vector256<int> r2, ref Vector256<int> r3)
    {
        var t0 = Avx2.UnpackLow(r0, r1).AsInt64();
        var t1 = Avx2.UnpackLow(r2, r3).AsInt64();
        var t2 = Avx2.UnpackHigh(r0, r1).AsInt64();
        var t3 = Avx2.UnpackHigh(r2, r3).AsInt64();
        r0 = Avx2.UnpackLow(t0, t1).AsInt32();
        r1 = Avx2.UnpackHigh(t0, t1).AsInt32();
        r2 = Avx2.UnpackLow(t2, t3).AsInt32();
        r3 = Avx2.UnpackHigh(t2, t3).AsInt32();
    }
}
