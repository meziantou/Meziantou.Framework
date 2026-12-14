using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>
/// The inverse transform of 8 rows or 8 columns at once, in the 16-bit lanes of vectors, for the blocks whose coefficients are
/// small enough (<see cref="FitsShortLanes"/>): the kernels of <see cref="ILanes{TVector}"/> then compute the values of the
/// scalar ones.
/// </content>
internal static partial class Av1InverseTransform
{
    // The largest sum of the magnitudes of the coefficients of a row or of a column that the kernels accept: 32767 without the
    // rounding errors of FitsShortLanes
    private const int MaxShortMagnitudes = 30000;

    /// <summary>
    /// Returns whether every value of the transform of a block fits 16 bits, when <paramref name="magnitudes"/> is at least
    /// the sum of the magnitudes of its dequantized coefficients.
    /// </summary>
    // A value of a DCT or of an ADST, the intermediate ones included, is a sum of the inputs times weights of at most 1, plus
    // the errors of the Round2 of the rotations: at most 63 for 64 points, 24 for 32 points and less for the others (both
    // propagated through the steps of the kernels). The identity transform multiplies by at most 2 (4 and 8 points), 3 (16)
    // or 4 (32), and the scaling of the 2:1 blocks does not increase a magnitude. So the values of a row are at most
    // magnitudes * gain + 63. A column has at most 32 inputs that are not zero: the sum of their magnitudes is at most
    // ( magnitudes * gain + 32 * 63 ) >> shift, plus 16 for their Round2. The shift is at least 1, except for the sizes of at
    // most 8 rows and columns, whose errors are at most 3. The largest gain of a column with rows that are not exact is 3, for
    // 16 rows of 16 points: every value is below 32767, and no clamp of a step, to 16 bits or more, changes it
    internal static bool FitsShortLanes(int magnitudes, int txSz, int txType)
    {
        if (magnitudes > MaxShortMagnitudes)
            return false;

        if (txType < Av1Constants.Idtx)
            return true;

        var rows = magnitudes * GetGain(GetRowKind(txType), Av1Tables.TxWidthLog2[txSz]);
        return rows <= MaxShortMagnitudes && rows * GetGain(GetColumnKind(txType), Av1Tables.TxHeightLog2[txSz]) <= MaxShortMagnitudes << Av1Tables.TransformRowShift[txSz];

        static int GetGain(Kind kind, int n) => kind is Kind.Identity ? Math.Max(n, 3) - 1 : 1;
    }

    /// <summary>
    /// <see cref="TryTransformAdd"/> for a block that <see cref="FitsShortLanes"/> accepts: adds the residual of the block to its
    /// predicted samples.
    /// </summary>
    // The rows by groups of 8 (transposed into the lanes of the vectors), then the columns by groups of 8, whose samples are
    // the lanes of consecutive rows. A block of 4 rows or columns leaves the upper lanes at zero
    [SkipLocalsInit]
    private static void TransformAddShort(ReadOnlySpan<int> dequant, Span<int> scratch, int txSz, int txType, int bitDepth, int rows, int columns, Span<ushort> destination, int stride, bool flipUD)
    {
        var log2W = Av1Tables.TxWidthLog2[txSz];
        var log2H = Av1Tables.TxHeightLog2[txSz];
        var w = 1 << log2W;
        var h = 1 << log2H;
        var tw = Math.Min(32, w);
        var rowShift = Av1Tables.TransformRowShift[txSz];
        var rowKind = GetRowKind(txType);
        var columnKind = GetColumnKind(txType);
        dequant = dequant[..(tw * Math.Min(32, h))];
        var residual = unsafe(MemoryMarshal.Cast<int, short>(scratch))[..(w * h)];

        // Every element is written before it is read: the kernels read the first 2^n elements, which are loaded first
        Span<Vector128<short>> t = unsafe(stackalloc Vector128<short>[64]);
        var sparseRowInputs = GetSparseInputs(rowKind, log2W, columns);
        var rowInputs = sparseRowInputs is 0 ? w : sparseRowInputs;
        for (var i = 0; i < rows; i += 8)
        {
            var count = i + 4 < rows ? 8 : 4;
            LoadRows(dequant[(i * tw)..], tw, count, t[..rowInputs], Math.Min(rowInputs, (columns + 3) & ~3));
            if (Math.Abs(log2W - log2H) is 1)
            {
                foreach (ref var value in t[..rowInputs])
                {
                    value = ShortLanes.MultiplyRound12(value, 2896);
                }
            }

            TransformShort(rowKind, t, log2W, sparseRowInputs);
            if (rowShift is not 0)
            {
                foreach (ref var value in t[..w])
                {
                    value = Av1Simd.ShiftRightArithmeticRounded(value, rowShift);
                }
            }

            if (w is 4)
            {
                StoreRows4(t, residual.Slice(4 * i, 4 * count));
            }
            else
            {
                StoreRows(t[..w], residual.Slice(i * w, count * w));
            }
        }

        // The rows that are not written are zeros
        var writtenRows = (rows + 3) & ~3;
        var sparseColumnInputs = GetSparseInputs(columnKind, log2H, rows);
        var columnInputs = sparseColumnInputs is 0 ? h : sparseColumnInputs;
        var loadedRows = Math.Min(writtenRows, columnInputs);

        // The rows are added from the last one when they are flipped
        var first = flipUD ? (h - 1) * stride : 0;
        var step = flipUD ? -stride : stride;
        if (w is 4)
        {
            for (var i = 0; i < loadedRows; i++)
            {
                t[i] = Vector64.Create(residual.Slice(4 * i, 4)).ToVector128();
            }

            t[loadedRows..columnInputs].Clear();
            TransformShort(columnKind, t, log2H, sparseColumnInputs);
            AddRows4(t[..h], destination, first, step, bitDepth);
            return;
        }

        for (var j = 0; j < w; j += 8)
        {
            LoadColumns(residual[j..], w, t[..loadedRows]);
            t[loadedRows..columnInputs].Clear();
            TransformShort(columnKind, t, log2H, sparseColumnInputs);
            AddRows(t[..h], destination, first + j, step, bitDepth);
        }
    }

    private static void TransformShort(Kind kind, Span<Vector128<short>> t, int n, int sparseInputs)
    {
        if (sparseInputs is not 0)
        {
            InverseDctSparse<ShortLanes, Vector128<short>>(t, n, r: 16, sparseInputs);
        }
        else
        {
            Apply<ShortLanes, Vector128<short>>(kind, t[..(1 << n)], n, r: 16);
        }
    }

    // Loads the coefficients of 8 rows, or of 4 ones, by columns: t receives the first loaded columns (a multiple of 4), and
    // zeros. The lanes 4 to 7 have no use when there are 4 rows
    private static void LoadRows(ReadOnlySpan<int> coefficients, int stride, int count, Span<Vector128<short>> t, int loaded)
    {
        // The coefficients k to k + 3 of the count rows are in the slice, for every k below loaded, which is at most stride
        ref var source = ref unsafe(MemoryMarshal.GetReference(coefficients[..(count * stride)]));
        loaded = Math.Min(loaded, stride);
        for (var k = 0; k < loaded; k += 4)
        {
            Vector128<short> row04, row15, row26, row37;
            unsafe
            {
                ref var row = ref Unsafe.Add(ref source, k);
                row04 = NarrowCoefficients(Vector128.LoadUnsafe(ref row), count is 8 ? Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 4 * stride)) : default);
                row15 = NarrowCoefficients(Vector128.LoadUnsafe(ref Unsafe.Add(ref row, stride)), count is 8 ? Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 5 * stride)) : default);
                row26 = NarrowCoefficients(Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 2 * stride)), count is 8 ? Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 6 * stride)) : default);
                row37 = NarrowCoefficients(Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 3 * stride)), count is 8 ? Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 7 * stride)) : default);
            }

            var group = t.Slice(k, 4);
            Av1Simd.TransposePairs4(row04, row15, row26, row37, out group[0], out group[1], out group[2], out group[3]);
        }

        t[loaded..].Clear();
    }

    // The coefficients fit 16 bits
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> NarrowCoefficients(Vector128<int> lower, Vector128<int> upper)
        => AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.UnzipEven(lower.AsInt16(), upper.AsInt16()) : Sse2.PackSignedSaturate(lower, upper);

    // Stores 8 or 4 rows of t.Length samples, a multiple of 8, from their columns
    private static void StoreRows(ReadOnlySpan<Vector128<short>> t, Span<short> destination)
    {
        var w = t.Length;
        ref var output = ref unsafe(MemoryMarshal.GetReference(destination));
        if (destination.Length == 8 * w)
        {
            for (var k = 0; k <= t.Length - 8; k += 8)
            {
                var group = t.Slice(k, 8);
                Av1Simd.Transpose(group[0], group[1], group[2], group[3], group[4], group[5], group[6], group[7], out var row0, out var row1, out var row2, out var row3, out var row4, out var row5, out var row6, out var row7);
                unsafe
                {
                    // The samples k to k + 7 of the 8 rows of w samples
                    ref var row = ref Unsafe.Add(ref output, k);
                    row0.StoreUnsafe(ref row);
                    row1.StoreUnsafe(ref Unsafe.Add(ref row, w));
                    row2.StoreUnsafe(ref Unsafe.Add(ref row, 2 * w));
                    row3.StoreUnsafe(ref Unsafe.Add(ref row, 3 * w));
                    row4.StoreUnsafe(ref Unsafe.Add(ref row, 4 * w));
                    row5.StoreUnsafe(ref Unsafe.Add(ref row, 5 * w));
                    row6.StoreUnsafe(ref Unsafe.Add(ref row, 6 * w));
                    row7.StoreUnsafe(ref Unsafe.Add(ref row, 7 * w));
                }
            }

            return;
        }

        _ = destination[..(4 * w)];
        for (var k = 0; k <= t.Length - 8; k += 8)
        {
            var group = t.Slice(k, 8);
            Av1Simd.TransposeRows4(group[0], group[1], group[2], group[3], group[4], group[5], group[6], group[7], out var row0, out var row1, out var row2, out var row3);
            unsafe
            {
                // The samples k to k + 7 of the 4 rows of w samples
                ref var row = ref Unsafe.Add(ref output, k);
                row0.StoreUnsafe(ref row);
                row1.StoreUnsafe(ref Unsafe.Add(ref row, w));
                row2.StoreUnsafe(ref Unsafe.Add(ref row, 2 * w));
                row3.StoreUnsafe(ref Unsafe.Add(ref row, 3 * w));
            }
        }
    }

    // StoreRows for rows of 4 samples
    private static void StoreRows4(ReadOnlySpan<Vector128<short>> t, Span<short> destination)
    {
        t = t[..4];
        Av1Simd.TransposePairs4(t[0], t[1], t[2], t[3], out var row04, out var row15, out var row26, out var row37);
        Vector128.Create(row04.GetLower(), row15.GetLower()).CopyTo(destination);
        Vector128.Create(row26.GetLower(), row37.GetLower()).CopyTo(destination[8..]);
        if (destination.Length > 16)
        {
            Vector128.Create(row04.GetUpper(), row15.GetUpper()).CopyTo(destination[16..]);
            Vector128.Create(row26.GetUpper(), row37.GetUpper()).CopyTo(destination[24..]);
        }
    }

    // Loads the 8 samples at the start of each row
    private static void LoadColumns(ReadOnlySpan<short> residual, int stride, Span<Vector128<short>> t)
    {
        // The last row of the slice has 8 samples
        ref var source = ref unsafe(MemoryMarshal.GetReference(residual[..(((t.Length - 1) * stride) + 8)]));
        for (var i = 0; i < t.Length; i++)
        {
            t[i] = unsafe(Vector128.LoadUnsafe(ref Unsafe.Add(ref source, i * stride)));
        }
    }

    // Adds the output of the columns to 8 samples of each row, from destination[first] with a step that may be negative
    private static void AddRows(ReadOnlySpan<Vector128<short>> t, Span<ushort> destination, int first, int step, int bitDepth)
    {
        // The rows between the first and the last one are between them
        ref var source = ref unsafe(MemoryMarshal.GetReference(destination));
        _ = destination.Slice(first, 8);
        _ = destination.Slice(first + ((t.Length - 1) * step), 8);
        var maxSamples = Vector128.Create((short)((1 << bitDepth) - 1));
        for (var i = 0; i < t.Length; i++)
        {
            ref var samples = ref unsafe(Unsafe.Add(ref source, first + (i * step)));
            var sum = AddResidual(unsafe(Vector128.LoadUnsafe(ref samples)), t[i], maxSamples);
            unsafe
            {
                sum.StoreUnsafe(ref samples);
            }
        }
    }

    // AddRows for rows of 4 samples
    private static void AddRows4(ReadOnlySpan<Vector128<short>> t, Span<ushort> destination, int first, int step, int bitDepth)
    {
        ref var source = ref unsafe(MemoryMarshal.GetReference(destination));
        _ = destination.Slice(first, 4);
        _ = destination.Slice(first + ((t.Length - 1) * step), 4);
        var maxSamples = Vector128.Create((short)((1 << bitDepth) - 1));
        for (var i = 0; i < t.Length; i++)
        {
            ref var samples = ref unsafe(Unsafe.Add(ref source, first + (i * step)));
            var sum = AddResidual(unsafe(Vector64.LoadUnsafe(ref samples)).ToVector128(), t[i], maxSamples);
            unsafe
            {
                sum.GetLower().StoreUnsafe(ref samples);
            }
        }
    }

    // The residual, Round2( x, 4 ), is at most 2048 and a sample at most 4095: the sum fits 16 bits
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> AddResidual(Vector128<ushort> predicted, Vector128<short> output, Vector128<short> maxSamples)
    {
        var residual = AdvSimd.IsSupported ? AdvSimd.ShiftRightArithmeticRounded(output, ColumnShift) : Av1Simd.ShiftRightArithmeticRounded(output, ColumnShift);
        return Vector128.Min(Vector128.Max(predicted.AsInt16() + residual, Vector128<short>.Zero), maxSamples).AsUInt16();
    }

    // The operations on 16-bit lanes, for the values that fit them (FitsShortLanes)
    private readonly struct ShortLanes : ILanes<Vector128<short>>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<short> Create(int value) => Vector128.Create((short)value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<short> Negate(Vector128<short> value) => -value;

        // The bounds are those of 16 bits
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<short> Clamp(Vector128<short> value, Vector128<short> min, Vector128<short> max) => value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<short> ShiftLeft(Vector128<short> value, int count) => value << count;

        // ( 2 * value * 8 * factor + 2^15 ) >> 16 is Round2( value * factor, 12 ). The factors of the identity transforms, above
        // 4095, are a multiple of 4096, which gives a multiple of the value without rounding, and a remainder
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<short> MultiplyRound12(Vector128<short> value, int factor)
        {
            var multiple = factor >= 4096 ? factor >> 12 : 0;
            var product = Av1Simd.MultiplyRoundedDoublingHigh(value, Vector128.Create((short)((factor - (multiple << 12)) << 3)));
            return multiple switch
            {
                0 => product,
                1 => product + value,
                _ => product + value + value,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void B(Span<Vector128<short>> t, int a, int b, int angle, bool flip) => (t[a], t[b]) = Rotate(t[a], t[b], angle, flip);

        // 32-bit products and sums
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static (Vector128<short> A, Vector128<short> B) Rotate(Vector128<short> va, Vector128<short> vb, int angle, bool flip)
        {
            var cos = (short)Cos128(angle);
            var sin = (short)Cos128(angle - 64);
            Vector128<short> x;
            Vector128<short> y;
            if (AdvSimd.Arm64.IsSupported)
            {
                var vcos = Vector128.Create(cos);
                var vsin = Vector128.Create(sin);
                var xLow = AdvSimd.MultiplyWideningLowerAndSubtract(AdvSimd.MultiplyWideningLower(va.GetLower(), vcos.GetLower()), vb.GetLower(), vsin.GetLower());
                var xHigh = AdvSimd.MultiplyWideningUpperAndSubtract(AdvSimd.MultiplyWideningUpper(va, vcos), vb, vsin);
                var yLow = AdvSimd.MultiplyWideningLowerAndAdd(AdvSimd.MultiplyWideningLower(va.GetLower(), vsin.GetLower()), vb.GetLower(), vcos.GetLower());
                var yHigh = AdvSimd.MultiplyWideningUpperAndAdd(AdvSimd.MultiplyWideningUpper(va, vsin), vb, vcos);
                x = RoundNarrow12(xLow, xHigh);
                y = RoundNarrow12(yLow, yHigh);
            }
            else
            {
                var low = Sse2.UnpackLow(va, vb);
                var high = Sse2.UnpackHigh(va, vb);
                var xFactors = Vector128.Create(cos, (short)-sin, cos, (short)-sin, cos, (short)-sin, cos, (short)-sin);
                var yFactors = Vector128.Create(sin, cos, sin, cos, sin, cos, sin, cos);
                x = RoundNarrow12(Sse2.MultiplyAddAdjacent(low, xFactors), Sse2.MultiplyAddAdjacent(high, xFactors));
                y = RoundNarrow12(Sse2.MultiplyAddAdjacent(low, yFactors), Sse2.MultiplyAddAdjacent(high, yFactors));
            }

            return flip ? (y, x) : (x, y);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void H(Span<Vector128<short>> t, int a, int b, bool flip, Vector128<short> min, Vector128<short> max) => (t[a], t[b]) = Hadamard(t[a], t[b], flip, min, max);

        // The sums fit 16 bits: they are not clamped
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static (Vector128<short> A, Vector128<short> B) Hadamard(Vector128<short> a, Vector128<short> b, bool flip, Vector128<short> min, Vector128<short> max)
            => flip ? (b - a, b + a) : (a + b, a - b);

        // The steps of the scalar kernel, whose sums of products fit 32 bits
        public static void InverseAdst4(Span<Vector128<short>> t)
        {
            t = t[..4];
            var (t0Low, t0High) = Vector128.Widen(t[0]);
            var (t1Low, t1High) = Vector128.Widen(t[1]);
            var (t2Low, t2High) = Vector128.Widen(t[2]);
            var (t3Low, t3High) = Vector128.Widen(t[3]);
            Outputs(t0Low, t1Low, t2Low, t3Low, out var x0Low, out var x1Low, out var x2Low, out var x3Low);
            Outputs(t0High, t1High, t2High, t3High, out var x0High, out var x1High, out var x2High, out var x3High);
            t[0] = RoundNarrow12(x0Low, x0High);
            t[1] = RoundNarrow12(x1Low, x1High);
            t[2] = RoundNarrow12(x2Low, x2High);
            t[3] = RoundNarrow12(x3Low, x3High);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static void Outputs(Vector128<int> t0, Vector128<int> t1, Vector128<int> t2, Vector128<int> t3, out Vector128<int> x0, out Vector128<int> x1, out Vector128<int> x2, out Vector128<int> x3)
            {
                var s0 = (t0 * Av1Constants.Sinpi19) + (t2 * Av1Constants.Sinpi49) + (t3 * Av1Constants.Sinpi29);
                var s1 = (t0 * Av1Constants.Sinpi29) - (t2 * Av1Constants.Sinpi19) - (t3 * Av1Constants.Sinpi49);
                var s3 = t1 * Av1Constants.Sinpi39;
                x0 = s0 + s3;
                x1 = s1 + s3;
                x2 = (t0 - t2 + t3) * Av1Constants.Sinpi39;
                x3 = s0 + s1 - s3;
            }
        }

        // Round2( x, 12 ) of 32-bit lanes whose result fits 16 bits
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<short> RoundNarrow12(Vector128<int> lower, Vector128<int> upper)
        {
            if (AdvSimd.Arm64.IsSupported)
                return AdvSimd.ShiftRightLogicalRoundedNarrowingUpper(AdvSimd.ShiftRightLogicalRoundedNarrowingLower(lower, 12), upper, 12);

            var rounding = Vector128.Create(1 << 11);
            return Sse2.PackSignedSaturate((lower + rounding) >> 12, (upper + rounding) >> 12);
        }
    }
}
