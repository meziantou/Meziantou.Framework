using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The constrained directional enhancement filter of AV1 (AV1 specification, section 7.15), applied in place to a deblocked
/// frame. The filter of an 8x8 block reads the samples of the frame before the filter up to two rows and columns around the
/// block: the frame is filtered by rows of 8x8 blocks, from a copy of the rows of the band and of the two rows above it.
/// </summary>
internal static class Av1Cdef
{
    /// <summary>The number of rows of the unfiltered copy of a band: 8 rows, and 2 rows above and below.</summary>
    public const int SourceRows = 12;

    // The rows of the copy of the edge of a band of each plane: 2 rows above the edge and 2 rows below it
    private const int BandEdgeRows = 4;

    // The size of the blocks that have a filter index of their own, 64 samples, in units of 4x4 samples
    private const int UnitSize = 16;

    // The taps of a sample: 4 primary taps and 8 secondary taps
    private const int TapCount = 12;

    // The entries of the offsets of the taps of a direction: the 12 offsets, then their lowest and highest values
    private const int TapStride = TapCount + 2;

    // The value of the samples outside the frame in the window of a block on an edge of the frame
    private const ushort Unavailable = 0x8000;

    // The number of samples of a row of the window of a block on an edge: 8 samples, and 2 on each side
    private const int EdgeWindowStride = 8 + 4;

    /// <summary>Filters the planes of <paramref name="frame"/>.</summary>
    /// <param name="frame">The deblocked frame.</param>
    /// <param name="state">The block-level state of the frame.</param>
    /// <param name="source">Scratch for the unfiltered rows: <see cref="SourceRows"/> rows of the stride of the luma plane, for each plane.</param>
    /// <param name="cancellationToken">The cancellation token of the operation.</param>
    /// <param name="directions">
    /// Empty, or the directions and variances of the 8x8 blocks of a frame that is filtered several times from the same
    /// deblocked samples (an encoder that searches the strengths): <see cref="GetDirectionCacheLength"/> entries, -1 for a
    /// block whose direction is not known yet, which receives it.
    /// </param>
    public static void Apply(Av1FrameBuffer frame, Av1FrameState state, Span<ushort> source, CancellationToken cancellationToken, Span<int> directions = default)
        => ApplyRows(frame, state, source, default, default, 0, frame.DecodedMiRows, cancellationToken, directions);

    /// <summary>Returns the number of samples of the copies of <see cref="SaveBandEdge"/>: 2 rows above and 2 rows below the edge of a band, for each plane.</summary>
    public static int GetBandEdgeLength(Av1FrameBuffer frame) => frame.Sequence.PlaneCount * BandEdgeRows * frame.GetPlane(0).Stride;

    /// <summary>
    /// Copies the unfiltered rows around the edge of two bands of <see cref="ApplyRows"/> at the row of blocks
    /// <paramref name="row"/>, before either band is filtered: the 2 rows of each plane above the edge, then the 2 rows below
    /// it.
    /// </summary>
    public static void SaveBandEdge(Av1FrameBuffer frame, int row, Span<ushort> edge)
    {
        var lumaStride = frame.GetPlane(0).Stride;
        for (var plane = 0; plane < frame.Sequence.PlaneCount; plane++)
        {
            var buffer = frame.GetPlane(plane);
            var stride = buffer.Stride;
            var y = (row * Av1Constants.MiSize) >> (plane > 0 ? frame.Sequence.SubsamplingY : 0);
            var planeEdge = edge.Slice(plane * BandEdgeRows * lumaStride, BandEdgeRows * lumaStride);
            buffer.Samples.Slice((y - 2) * stride, Math.Min(BandEdgeRows, buffer.AllocatedHeight - y + 2) * stride).CopyTo(planeEdge);
        }
    }

    /// <summary>
    /// Filters the rows of blocks from <paramref name="rowStart"/> to <paramref name="rowEnd"/> (two even rows) of the planes
    /// of <paramref name="frame"/>, while other bands may be filtered concurrently: the unfiltered rows of the neighbouring
    /// bands come from the copies of <see cref="SaveBandEdge"/>.
    /// </summary>
    /// <param name="frame">The deblocked frame.</param>
    /// <param name="state">The block-level state of the frame.</param>
    /// <param name="source">Scratch for the unfiltered rows: <see cref="SourceRows"/> rows of the stride of the luma plane, for each plane.</param>
    /// <param name="above">The copy of <see cref="SaveBandEdge"/> at <paramref name="rowStart"/>; empty for the first band.</param>
    /// <param name="below">The copy of <see cref="SaveBandEdge"/> at <paramref name="rowEnd"/>; empty for the last band.</param>
    /// <param name="rowStart">The first row of blocks.</param>
    /// <param name="rowEnd">The row of blocks after the band.</param>
    /// <param name="cancellationToken">The cancellation token of the operation.</param>
    /// <param name="directions">The direction cache of <see cref="Apply"/>.</param>
    public static void ApplyRows(Av1FrameBuffer frame, Av1FrameState state, Span<ushort> source, ReadOnlySpan<ushort> above, ReadOnlySpan<ushort> below, int rowStart, int rowEnd, CancellationToken cancellationToken, Span<int> directions = default)
    {
        var header = frame.Header;
        var sequence = frame.Sequence;
        var planeCount = sequence.PlaneCount;
        var bitDepth = sequence.BitDepth;
        var coeffShift = bitDepth - 8;
        var lumaStride = frame.GetPlane(0).Stride;
        var sourceLength = SourceRows * lumaStride;
        var cdefIdx = state.CdefIdx;
        var flags = state.Flags;
        var miCols = header.MiCols;
        // A frame decoded for a window ends with its decoded rows
        var miRows = frame.DecodedMiRows;

        // The offsets of the taps of the interior blocks of each plane in each direction, and their lowest and highest values
        Span<int> taps = stackalloc int[3 * 8 * TapStride];
        for (var plane = 0; plane < planeCount; plane++)
        {
            for (var dir = 0; dir < 8; dir++)
            {
                var entry = taps.Slice(((plane * 8) + dir) * TapStride, TapStride);
                GetTapOffsets(entry[..TapCount], frame.GetPlane(plane).Stride, dir);
                GetTapExtent(entry[..TapCount], out entry[TapCount], out entry[TapCount + 1]);
            }
        }

        var lumaPlane = new FilteredPlane(frame.GetPlane(0), source[..sourceLength], taps[..(8 * TapStride)], 0, 0, bitDepth);
        var uPlane = planeCount is 1 ? default : new FilteredPlane(frame.GetPlane(1), source.Slice(sourceLength, sourceLength), taps.Slice(8 * TapStride, 8 * TapStride), sequence.SubsamplingX, sequence.SubsamplingY, bitDepth);
        var vPlane = planeCount is 1 ? default : new FilteredPlane(frame.GetPlane(2), source.Slice(2 * sourceLength, sourceLength), taps.Slice(16 * TapStride, 8 * TapStride), sequence.SubsamplingX, sequence.SubsamplingY, bitDepth);
        for (var r = rowStart; r < rowEnd; r += 2)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The unfiltered rows of the band: rows 0 and 1 are the two rows above it, saved from the previous band, and the
            // two rows below it belong to the next band
            for (var plane = 0; plane < planeCount; plane++)
            {
                var subY = plane > 0 ? sequence.SubsamplingY : 0;
                var buffer = frame.GetPlane(plane);
                var stride = buffer.Stride;
                var h = 8 >> subY;
                var y0 = (r * Av1Constants.MiSize) >> subY;
                var planeSource = source.Slice(plane * sourceLength, sourceLength);
                if (r > rowStart)
                {
                    planeSource.Slice(h * stride, 2 * stride).CopyTo(planeSource);
                }
                else if (!above.IsEmpty)
                {
                    above.Slice(plane * BandEdgeRows * lumaStride, 2 * stride).CopyTo(planeSource);
                }

                var rows = Math.Min(h + 2, buffer.AllocatedHeight - y0);
                var bandRows = r + 2 >= rowEnd && !below.IsEmpty ? Math.Min(rows, h) : rows;
                buffer.Samples.Slice(y0 * stride, bandRows * stride).CopyTo(planeSource[(2 * stride)..]);
                if (bandRows < rows)
                    below.Slice((plane * BandEdgeRows * lumaStride) + (2 * stride), (rows - bandRows) * stride).CopyTo(planeSource[((2 + bandRows) * stride)..]);
            }

            // The taps reach two samples around a block: those of the blocks that are not on an edge of the frame are all inside it
            var isInteriorRow = r >= 2 && r + 2 < miRows;
            for (var unit = 0; unit < miCols; unit += UnitSize)
            {
                var idx = cdefIdx[((r >> 4) * state.CdefCols) + (unit >> 4)];
                if (idx is -1)
                    continue;

                var lumaPriStr = header.CdefYPriStrength[idx] << coeffShift;
                var lumaSecStr = header.CdefYSecStrength[idx] << coeffShift;
                var chromaPriStr = planeCount is 1 ? 0 : header.CdefUvPriStrength[idx] << coeffShift;
                var chromaSecStr = planeCount is 1 ? 0 : header.CdefUvSecStrength[idx] << coeffShift;
                var damping = header.CdefDamping + coeffShift;
                var chromaFilter = new BlockFilter(chromaPriStr, chromaSecStr, damping - 1, coeffShift);
                BlockFilter lumaFilter = default;
                var lumaFilterKey = -1;
                var unitEnd = Math.Min(unit + UnitSize, miCols);
                for (var c = unit; c < unitEnd; c += 2)
                {
                    var index = (r * miCols) + c;
                    var skip = (flags[index] & flags[index + 1] & flags[index + miCols] & flags[index + miCols + 1] & Av1FrameState.SkipFlag) is not 0;
                    if (skip)
                        continue;

                    int yDir;
                    int variance;
                    if (lumaPriStr is 0 && chromaPriStr is 0)
                    {
                        // Without primary strength, the direction is 0 and the variance is not used
                        yDir = 0;
                        variance = 0;
                    }
                    else if (directions.IsEmpty)
                    {
                        FindDirection(lumaPlane.Source, lumaPlane.Stride, c * Av1Constants.MiSize, bitDepth, out yDir, out variance);
                    }
                    else
                    {
                        ref var cached = ref directions[((r >> 1) * ((miCols + 1) >> 1)) + (c >> 1)];
                        if (cached < 0)
                        {
                            FindDirection(lumaPlane.Source, lumaPlane.Stride, c * Av1Constants.MiSize, bitDepth, out yDir, out variance);
                            cached = (variance << 3) | yDir;
                        }
                        else
                        {
                            yDir = cached & 7;
                            variance = cached >> 3;
                        }
                    }

                    // The adjusted strength depends on the variance through its logarithm: 0 without variance, otherwise 4 to 16 sixteenths
                    var key = variance is 0 ? 0 : (variance >> 6) is 0 ? 4 : 4 + Math.Min(BitOperations.Log2((uint)(variance >> 6)), 12);
                    if (key != lumaFilterKey)
                    {
                        lumaFilter = new BlockFilter(key is 0 ? 0 : ((lumaPriStr * key) + 8) >> 4, lumaSecStr, damping, coeffShift);
                        lumaFilterKey = key;
                    }

                    var dir = lumaPriStr is 0 ? 0 : yDir;
                    var chromaDir = chromaPriStr is 0 ? 0 : Av1Tables.CdefUvDir[(((sequence.SubsamplingX * 2) + sequence.SubsamplingY) * 8) + yDir];
                    if (isInteriorRow && c >= 2 && c + 2 < miCols)
                    {
                        if (lumaFilter.IsActive)
                            FilterInteriorBlock(in lumaPlane, in lumaFilter, r, c, dir);

                        if (chromaFilter.IsActive)
                        {
                            FilterInteriorBlock(in uPlane, in chromaFilter, r, c, chromaDir);
                            FilterInteriorBlock(in vPlane, in chromaFilter, r, c, chromaDir);
                        }

                        continue;
                    }

                    if (lumaFilter.IsActive)
                        FilterFrameEdgeBlock(in lumaPlane, in lumaFilter, r, c, miRows, miCols, damping, coeffShift, dir);

                    if (chromaFilter.IsActive)
                    {
                        FilterFrameEdgeBlock(in uPlane, in chromaFilter, r, c, miRows, miCols, damping - 1, coeffShift, chromaDir);
                        FilterFrameEdgeBlock(in vPlane, in chromaFilter, r, c, miRows, miCols, damping - 1, coeffShift, chromaDir);
                    }
                }
            }
        }
    }

    /// <summary>Returns the number of entries of the direction cache of <see cref="Apply"/> for a frame.</summary>
    public static int GetDirectionCacheLength(Av1FrameHeader header) => ((header.MiRows + 1) >> 1) * ((header.MiCols + 1) >> 1);

    /// <summary>
    /// Section 7.15.2 "CDEF direction process" for the 8x8 luma block at column <paramref name="x0"/> of row 2 of
    /// <paramref name="source"/>.
    /// </summary>
    internal static void FindDirection(ReadOnlySpan<ushort> source, int stride, int x0, int bitDepth, out int yDir, out int variance)
    {
        if (Av1Simd.IsSupported)
        {
            FindDirectionVector(source, stride, x0, bitDepth, out yDir, out variance);
        }
        else
        {
            FindDirectionScalar(source, stride, x0, bitDepth, out yDir, out variance);
        }
    }

    // FindDirectionScalar with the 8 samples of a row in the lanes of a vector: a partial sum of a direction adds the
    // samples whose index (a linear function of the row and of the column) is the same, so the samples of a row, shifted
    // by the part of the index that depends on the row, are added to 15 (or 11) lanes held by 2 vectors. The weights of the
    // squares are symmetric, so the sums of a direction can be in the reverse order: 14 - k is 7 - i + j for the direction 4,
    // and 10 - k is 7 - i + j / 2 for the direction 3. The costs are the same sums of products as the scalar code, in 32-bit
    // lanes
    private static void FindDirectionVector(ReadOnlySpan<ushort> source, int stride, int x0, int bitDepth, out int yDir, out int variance)
    {
        // The rows 2 to 9 of the source: the last of them ends with the slice
        var shift = bitDepth - 8;
        ref var block = ref unsafe(MemoryMarshal.GetReference(source.Slice((2 * stride) + x0, (7 * stride) + 8)));
        var row0 = Load(ref block, stride, 0, shift);
        var row1 = Load(ref block, stride, 1, shift);
        var row2 = Load(ref block, stride, 2, shift);
        var row3 = Load(ref block, stride, 3, shift);
        var row4 = Load(ref block, stride, 4, shift);
        var row5 = Load(ref block, stride, 5, shift);
        var row6 = Load(ref block, stride, 6, shift);
        var row7 = Load(ref block, stride, 7, shift);

        // The sum of c equal samples x is c * x and its weight is 840 / c, so the costs of a flat block are all 840 * 64 * x^2: the
        // best one is the first, and the variance is 0
        var first = Vector128.Create(row0.ToScalar());
        if (((row0 ^ first) | (row7 ^ first)) == Vector128<short>.Zero
            && ((row1 ^ first) | (row2 ^ first) | (row3 ^ first) | (row4 ^ first) | (row5 ^ first) | (row6 ^ first)) == Vector128<short>.Zero)
        {
            yDir = 0;
            variance = 0;
            return;
        }

        // Direction 0: i + j, and direction 4 reversed: 7 - i + j
        var low = row0;
        var high = Vector128<short>.Zero;
        AddShifted(ref low, ref high, row1, 7);
        AddShifted(ref low, ref high, row2, 6);
        AddShifted(ref low, ref high, row3, 5);
        AddShifted(ref low, ref high, row4, 4);
        AddShifted(ref low, ref high, row5, 3);
        AddShifted(ref low, ref high, row6, 2);
        AddShifted(ref low, ref high, row7, 1);
        var cost0 = WeightedSquares15(low, high);

        low = row7;
        high = Vector128<short>.Zero;
        AddShifted(ref low, ref high, row6, 7);
        AddShifted(ref low, ref high, row5, 6);
        AddShifted(ref low, ref high, row4, 5);
        AddShifted(ref low, ref high, row3, 4);
        AddShifted(ref low, ref high, row2, 3);
        AddShifted(ref low, ref high, row1, 2);
        AddShifted(ref low, ref high, row0, 1);
        var cost4 = WeightedSquares15(low, high);

        // Direction 1: i + j / 2, from the sums of the pairs of samples. The 4 sums of the row i + 4 follow the ones of the row i
        var pairs04 = Av1Simd.AddPairwise(row0, row4);
        var pairs15 = Av1Simd.AddPairwise(row1, row5);
        var pairs26 = Av1Simd.AddPairwise(row2, row6);
        var pairs37 = Av1Simd.AddPairwise(row3, row7);
        low = pairs04;
        high = Vector128<short>.Zero;
        AddShifted(ref low, ref high, pairs15, 7);
        AddShifted(ref low, ref high, pairs26, 6);
        AddShifted(ref low, ref high, pairs37, 5);
        var cost1 = WeightedSquares11(low, high);

        // Direction 3 reversed: 7 - i + j / 2, where the sums of the row i follow the ones of the row i + 4
        low = SwapHalves(pairs37);
        high = Vector128<short>.Zero;
        AddShifted(ref low, ref high, SwapHalves(pairs26), 7);
        AddShifted(ref low, ref high, SwapHalves(pairs15), 6);
        AddShifted(ref low, ref high, SwapHalves(pairs04), 5);
        var cost3 = WeightedSquares11(low, high);

        // Direction 2: the sums of the rows, in any order because their weights are the same
        var cost2 = WeightedSquares8(Av1Simd.AddPairwise(Av1Simd.AddPairwise(pairs04, pairs15), Av1Simd.AddPairwise(pairs26, pairs37)));

        // Directions 5 and 7: 3 - i / 2 + j and i / 2 + j, from the sums of two rows, and direction 6: j
        var rows01 = row0 + row1;
        var rows23 = row2 + row3;
        var rows45 = row4 + row5;
        var rows67 = row6 + row7;
        low = rows67;
        high = Vector128<short>.Zero;
        AddShifted(ref low, ref high, rows45, 7);
        AddShifted(ref low, ref high, rows23, 6);
        AddShifted(ref low, ref high, rows01, 5);
        var cost5 = WeightedSquares11(low, high);
        low = rows01;
        high = Vector128<short>.Zero;
        AddShifted(ref low, ref high, rows23, 7);
        AddShifted(ref low, ref high, rows45, 6);
        AddShifted(ref low, ref high, rows67, 5);
        var cost7 = WeightedSquares11(low, high);
        var cost6 = WeightedSquares8(rows01 + rows23 + rows45 + rows67);

        Span<int> cost = [cost0, cost1, cost2, cost3, cost4, cost5, cost6, cost7];
        var bestCost = 0;
        yDir = 0;
        for (var i = 0; i < cost.Length; i++)
        {
            if (cost[i] > bestCost)
            {
                bestCost = cost[i];
                yDir = i;
            }
        }

        variance = (bestCost - cost[(yDir + 4) & 7]) >> 10;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> Load(ref ushort block, int stride, int row, int shift)
            => (unsafe(Vector128.LoadUnsafe(ref Unsafe.Add(ref block, row * stride))) >>> shift).AsInt16() - Vector128.Create((short)128);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> SwapHalves(Vector128<short> value) => Vector128.Shuffle(value.AsInt64(), Vector128.Create(1L, 0)).AsInt16();
    }

    // The sum of the squares of the 15 sums of a diagonal times their weights, Div_Table[ count ] for the sums of count
    // samples: the sums k and 14 - k have the same weight
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WeightedSquares15(Vector128<short> low, Vector128<short> high)
    {
        var mirrored = Vector128.Shuffle(high, Vector128.Create((short)6, 5, 4, 3, 2, 1, 0, 7));
        var lower = Av1Simd.MultiplyWideningLower(low, low) + Av1Simd.MultiplyWideningLower(mirrored, mirrored);
        var upper = Av1Simd.MultiplyWideningUpper(low, low) + Av1Simd.MultiplyWideningUpper(mirrored, mirrored);
        return Av1Simd.AddAcross((lower * Vector128.Create(840, 420, 280, 210)) + (upper * Vector128.Create(168, 140, 120, 105)));
    }

    // WeightedSquares15 for the 11 sums of the directions 1, 3, 5 and 7: the sums k and 10 - k have the same weight
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WeightedSquares11(Vector128<short> low, Vector128<short> high)
    {
        var mirrored = Vector128.Shuffle(high, Vector128.Create((short)2, 1, 0, 3, 4, 5, 6, 7));
        var lower = Av1Simd.MultiplyWideningLower(low, low) + Av1Simd.MultiplyWideningLower(mirrored, mirrored);
        var upper = Av1Simd.MultiplyWideningUpper(low, low);
        return Av1Simd.AddAcross((lower * Vector128.Create(420, 210, 140, 105)) + (upper * Vector128.Create(105)));
    }

    // WeightedSquares15 for 8 sums of 8 samples
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WeightedSquares8(Vector128<short> sums)
        => Av1Simd.AddAcross(Av1Simd.MultiplyWideningLower(sums, sums) + Av1Simd.MultiplyWideningUpper(sums, sums)) * 105;

    // Adds the lanes of x to the lanes 8 - complement to 15 - complement of the 16 lanes of low and high
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddShifted(ref Vector128<short> low, ref Vector128<short> high, Vector128<short> x, [ConstantExpected(Min = 1, Max = 7)] byte complement)
    {
        low += Av1Simd.ExtractVector128(Vector128<short>.Zero, x, complement);
        high += Av1Simd.ExtractVector128(x, Vector128<short>.Zero, complement);
    }

    /// <summary>The scalar reference of <see cref="FindDirection"/>.</summary>
    internal static void FindDirectionScalar(ReadOnlySpan<ushort> source, int stride, int x0, int bitDepth, out int yDir, out int variance)
    {
        Span<int> cost = stackalloc int[8];
        Span<int> partial = stackalloc int[8 * 15];
        partial.Clear();
        cost.Clear();
        for (var i = 0; i < 8; i++)
        {
            var row = source.Slice(((i + 2) * stride) + x0, 8);
            for (var j = 0; j < 8; j++)
            {
                var x = (row[j] >> (bitDepth - 8)) - 128;
                partial[i + j] += x;
                partial[15 + i + (j / 2)] += x;
                partial[30 + i] += x;
                partial[45 + 3 + i - (j / 2)] += x;
                partial[60 + 7 + i - j] += x;
                partial[75 + 3 - (i / 2) + j] += x;
                partial[90 + j] += x;
                partial[105 + (i / 2) + j] += x;
            }
        }

        var divTable = Av1Tables.DivTable;
        for (var i = 0; i < 8; i++)
        {
            cost[2] += partial[30 + i] * partial[30 + i];
            cost[6] += partial[90 + i] * partial[90 + i];
        }

        cost[2] *= divTable[8];
        cost[6] *= divTable[8];
        for (var i = 0; i < 7; i++)
        {
            cost[0] += ((partial[i] * partial[i]) + (partial[14 - i] * partial[14 - i])) * divTable[i + 1];
            cost[4] += ((partial[60 + i] * partial[60 + i]) + (partial[60 + 14 - i] * partial[60 + 14 - i])) * divTable[i + 1];
        }

        cost[0] += partial[7] * partial[7] * divTable[8];
        cost[4] += partial[60 + 7] * partial[60 + 7] * divTable[8];
        for (var i = 1; i < 8; i += 2)
        {
            var p = partial.Slice(i * 15, 15);
            for (var j = 0; j < 4 + 1; j++)
            {
                cost[i] += p[3 + j] * p[3 + j];
            }

            cost[i] *= divTable[8];
            for (var j = 0; j < 4 - 1; j++)
            {
                cost[i] += ((p[j] * p[j]) + (p[10 - j] * p[10 - j])) * divTable[(2 * j) + 2];
            }
        }

        var bestCost = 0;
        yDir = 0;
        for (var i = 0; i < 8; i++)
        {
            if (cost[i] > bestCost)
            {
                bestCost = cost[i];
                yDir = i;
            }
        }

        variance = (bestCost - cost[(yDir + 4) & 7]) >> 10;
    }

    // Section 7.15.3 "CDEF filter process" for a block on an edge of the frame
    private static void FilterFrameEdgeBlock(in FilteredPlane plane, in BlockFilter filter, int r, int c, int miRows, int miCols, int damping, int coeffShift, int dir)
    {
        var tapSet = ((filter.PriStr >> coeffShift) & 1) * 2;
        var subX = plane.SubsamplingX;
        var subY = plane.SubsamplingY;
        FilterEdgeBlock(plane.Samples, plane.Stride, plane.Source, (c * Av1Constants.MiSize) >> subX, (r * Av1Constants.MiSize) >> subY, plane.BlockWidth, plane.BlockHeight, subX, subY, miRows, miCols, filter.PriStr, filter.SecStr, damping, dir, Av1Tables.CdefPriTaps.Slice(tapSet, 2), Av1Tables.CdefSecTaps.Slice(tapSet, 2));
    }

    /// <summary>
    /// Filters a block of a plane whose taps may be outside the frame: those are not available (<c>CdefAvailable</c> is 0).
    /// <paramref name="source"/> holds the unfiltered rows from two rows above the block.
    /// </summary>
    /// <remarks>
    /// With 128-bit hardware vectors, the block and the two rows and columns around it are copied into a window where the
    /// samples outside the frame are <see cref="Unavailable"/>, a value that no sample has, and the rows are filtered with
    /// the kernel of the interior blocks: as a signed value the marker is below every sample, so it is never the maximum, and
    /// as an unsigned value it is above every sample, so it is never the minimum. It is at least 32768 - 4095 away from every
    /// sample, and a tap whose difference is at least 2^(damping + 1), at most 2^11, is constrained to 0.
    /// </remarks>
    internal static void FilterEdgeBlock(Span<ushort> samples, int stride, ReadOnlySpan<ushort> source, int x0, int y0, int w, int h, int subX, int subY, int miRows, int miCols, int priStr, int secStr, int damping, int dir, ReadOnlySpan<byte> priTaps, ReadOnlySpan<byte> secTaps)
    {
        if (!Vector128.IsHardwareAccelerated || w is not (8 or 4) || h is not (8 or 4))
        {
            FilterEdgeBlockScalar(samples, stride, source, x0, y0, w, h, subX, subY, miRows, miCols, priStr, secStr, damping, dir, priTaps, secTaps);
            return;
        }

        // The samples of the plane are those of the 8x8 luma blocks of the frame
        var planeWidth = (miCols * Av1Constants.MiSize) >> subX;
        var planeHeight = (miRows * Av1Constants.MiSize) >> subY;
        var first = Math.Max(0, x0 - 2);
        var end = Math.Min(planeWidth, x0 + w + 2);
        Span<ushort> window = stackalloc ushort[(8 + 4) * EdgeWindowStride];
        window.Fill(Unavailable);
        for (var i = 0; i < h + 4; i++)
        {
            var y = y0 - 2 + i;
            if (y >= 0 && y < planeHeight)
                source[((i * stride) + first)..((i * stride) + end)].CopyTo(window[((i * EdgeWindowStride) + first - (x0 - 2))..]);
        }

        // The taps are at most two rows and two columns away from a sample, inside the window
        Span<int> offsets = stackalloc int[TapCount];
        GetTapOffsets(offsets, EdgeWindowStride, dir);
        var filter = new BlockFilter(priStr, secStr, BlockFilter.GetShift(priStr, damping), BlockFilter.GetShift(secStr, damping), priTaps[0], priTaps[1], secTaps[0], secTaps[1]);
        var destination = samples.Slice((y0 * stride) + x0, ((h - 1) * stride) + w);
        if (w is 8)
        {
            FilterInteriorRowsVector<Rows8>(destination, stride, window, EdgeWindowStride, h, offsets, in filter);
        }
        else
        {
            FilterInteriorRowsVector<Rows4>(destination, stride, window, EdgeWindowStride, h, offsets, in filter);
        }
    }

    /// <summary>The scalar reference of <see cref="FilterEdgeBlock"/>.</summary>
    internal static void FilterEdgeBlockScalar(Span<ushort> samples, int stride, ReadOnlySpan<ushort> source, int x0, int y0, int w, int h, int subX, int subY, int miRows, int miCols, int priStr, int secStr, int damping, int dir, ReadOnlySpan<byte> priTaps, ReadOnlySpan<byte> secTaps)
    {
        for (var i = 0; i < h; i++)
        {
            for (var j = 0; j < w; j++)
            {
                var sum = 0;
                int x = source[((i + 2) * stride) + x0 + j];
                var max = x;
                var min = x;
                for (var k = 0; k < 2; k++)
                {
                    for (var sign = -1; sign <= 1; sign += 2)
                    {
                        if (TryGet(source, stride, x0 + j, y0 + i, i + 2, dir, k, sign, subX, subY, miRows, miCols, out var p))
                        {
                            sum += priTaps[k] * Constrain(p - x, priStr, damping);
                            max = Math.Max(p, max);
                            min = Math.Min(p, min);
                        }

                        for (var dirOff = -2; dirOff <= 2; dirOff += 4)
                        {
                            if (TryGet(source, stride, x0 + j, y0 + i, i + 2, (dir + dirOff) & 7, k, sign, subX, subY, miRows, miCols, out var s))
                            {
                                sum += secTaps[k] * Constrain(s - x, secStr, damping);
                                max = Math.Max(s, max);
                                min = Math.Min(s, min);
                            }
                        }
                    }
                }

                samples[((y0 + i) * stride) + x0 + j] = (ushort)Math.Clamp(x + ((8 + sum - (sum < 0 ? 1 : 0)) >> 4), min, max);
            }
        }
    }

    // The offsets of the taps in a window of the given stride: 4 primary taps, then 8 secondary taps; two taps of opposite
    // signs for each distance, the two taps of the first distance before the ones of the second
    private static void GetTapOffsets(Span<int> offsets, int stride, int dir)
    {
        var directions = Av1Tables.CdefDirections;
        for (var k = 0; k < 2; k++)
        {
            var offset = (directions[((dir * 2) + k) * 2] * stride) + directions[(((dir * 2) + k) * 2) + 1];
            offsets[2 * k] = offset;
            offsets[(2 * k) + 1] = -offset;
            var first = (dir + 6) & 7;
            var second = (dir + 2) & 7;
            var firstOffset = (directions[((first * 2) + k) * 2] * stride) + directions[(((first * 2) + k) * 2) + 1];
            var secondOffset = (directions[((second * 2) + k) * 2] * stride) + directions[(((second * 2) + k) * 2) + 1];
            offsets[4 + (4 * k)] = firstOffset;
            offsets[5 + (4 * k)] = -firstOffset;
            offsets[6 + (4 * k)] = secondOffset;
            offsets[7 + (4 * k)] = -secondOffset;
        }
    }

    /// <summary>
    /// Returns whether the samples of a block of 4 or 8 columns and the ones its taps may read, two rows and two columns around
    /// it, are all the same. <paramref name="window"/> starts two rows above the block and two columns to its left.
    /// </summary>
    internal static bool IsFlat(ReadOnlySpan<ushort> window, int stride, int w, int h)
    {
        // The w + 4 columns of a row: the first 8 ones and the last 8 ones
        var first = Vector128.Create(window[0]);
        var last = w - 4;
        for (var i = h + 3; i >= 0; i--)
        {
            var row = window.Slice(i * stride, w + 4);
            if (((Vector128.Create(row) ^ first) | (Vector128.Create(row[last..]) ^ first)) != Vector128<ushort>.Zero)
                return false;
        }

        return true;
    }

    // The filter of a block whose taps are all inside the frame, in the direction dir of the plane. The window starts two rows
    // above and two samples to the left of the block: the block is at row 2 and column 2 of the window
    private static void FilterInteriorBlock(in FilteredPlane plane, in BlockFilter filter, int r, int c, int dir)
    {
        var stride = plane.Stride;
        var w = plane.BlockWidth;
        var h = plane.BlockHeight;
        var x0 = (c * Av1Constants.MiSize) >> plane.SubsamplingX;
        var window = plane.Source[(x0 - 2)..];

        // The taps of a flat block are equal to its samples: their sum is 0
        if (Vector128.IsHardwareAccelerated && IsFlat(window, stride, w, h))
            return;

        var destination = plane.Samples[((((r * Av1Constants.MiSize) >> plane.SubsamplingY) * stride) + x0)..];
        var taps = plane.Taps.Slice(dir * TapStride, TapStride);
        FilterInteriorRows(destination, window, stride, w, h, plane.IsByte, taps[..TapCount], taps[TapCount], taps[TapCount + 1], in filter);
    }

    /// <summary>
    /// Filters the rows of a block whose taps are all inside the frame, from the offsets of its taps in the window.
    /// </summary>
    /// <remarks>
    /// With 128-bit hardware vectors, the samples of a row of the block (8 or 4 samples) are filtered together in 16-bit
    /// lanes, with the arithmetic of <see cref="FilterInteriorRowsScalar"/>: a sample has at most 12 bits, a difference of
    /// samples 13 bits with its sign, and the sum of the 12 weighted taps (weights of at most 4, magnitudes of at most the
    /// strengths, which are below 256) stays far below 2^15. With <paramref name="isByte"/>, the samples have 8 bits and the
    /// strengths are the ones of the frame header, at most 15 and 4: 16 samples are filtered together in 8-bit lanes.
    /// </remarks>
    internal static void FilterInteriorRows(Span<ushort> destination, ReadOnlySpan<ushort> window, int stride, int w, int h, bool isByte, ReadOnlySpan<int> offsets, int priStr, int secStr, int priShift, int secShift, int priTap0, int priTap1, int secTap0, int secTap1)
    {
        if (offsets.Length is not TapCount)
        {
            FilterInteriorRowsScalar(destination, window, stride, w, h, offsets, priStr, secStr, priShift, secShift, priTap0, priTap1, secTap0, secTap1);
            return;
        }

        GetTapExtent(offsets, out var lowest, out var highest);
        var filter = new BlockFilter(priStr, secStr, priShift, secShift, priTap0, priTap1, secTap0, secTap1);
        FilterInteriorRows(destination, window, stride, w, h, isByte, offsets, lowest, highest, in filter);
    }

    // FilterInteriorRows for the 12 offsets of the taps, whose lowest and highest values are given
    private static void FilterInteriorRows(Span<ushort> destination, ReadOnlySpan<ushort> window, int stride, int w, int h, bool isByte, ReadOnlySpan<int> offsets, int lowest, int highest, in BlockFilter filter)
    {
        if (!Vector128.IsHardwareAccelerated || w is not (8 or 4) || !AreTapsInside(destination, window, stride, w, h, lowest, highest))
        {
            FilterInteriorRowsScalar(destination, window, stride, w, h, offsets, filter.PriStr, filter.SecStr, filter.PriShift, filter.SecShift, filter.PriTap0, filter.PriTap1, filter.SecTap0, filter.SecTap1);
        }
        else if (w is 8)
        {
            if (isByte && Av1Simd.IsSupported && (h & 1) is 0)
            {
                FilterInteriorRowsByteVector<Rows8>(destination, window, stride, h, offsets, in filter);
            }
            else
            {
                FilterInteriorRowsVector<Rows8>(destination, stride, window, stride, h, offsets, in filter);
            }
        }
        else if (isByte && Av1Simd.IsSupported && (h & 3) is 0)
        {
            FilterInteriorRowsByteVector<Rows4>(destination, window, stride, h, offsets, in filter);
        }
        else if ((h & 1) is 0)
        {
            FilterInteriorRowsVector<Rows4>(destination, stride, window, stride, h, offsets, in filter);
        }
        else
        {
            FilterInteriorRowsScalar(destination, window, stride, w, h, offsets, filter.PriStr, filter.SecStr, filter.PriShift, filter.SecShift, filter.PriTap0, filter.PriTap1, filter.SecTap0, filter.SecTap1);
        }
    }

    /// <summary>The scalar reference of <see cref="FilterInteriorRows(Span{ushort}, ReadOnlySpan{ushort}, int, int, int, bool, ReadOnlySpan{int}, int, int, int, int, int, int, int, int)"/>.</summary>
    internal static void FilterInteriorRowsScalar(Span<ushort> destination, ReadOnlySpan<ushort> window, int stride, int w, int h, ReadOnlySpan<int> offsets, int priStr, int secStr, int priShift, int secShift, int priTap0, int priTap1, int secTap0, int secTap1)
    {
        for (var i = 0; i < h; i++)
        {
            var center = ((i + 2) * stride) + 2;
            var row = destination.Slice(i * stride, w);
            for (var j = 0; j < w; j++, center++)
            {
                int x = window[center];
                var max = x;
                var min = x;
                var sum = 0;
                for (var t = 0; t < 4; t++)
                {
                    int p = window[center + offsets[t]];
                    max = Math.Max(p, max);
                    min = Math.Min(p, min);
                    if (priStr is not 0)
                        sum += (t < 2 ? priTap0 : priTap1) * ConstrainShifted(p - x, priStr, priShift);
                }

                for (var t = 4; t < TapCount; t++)
                {
                    int p = window[center + offsets[t]];
                    max = Math.Max(p, max);
                    min = Math.Min(p, min);
                    if (secStr is not 0)
                        sum += (t < 8 ? secTap0 : secTap1) * ConstrainShifted(p - x, secStr, secShift);
                }

                row[j] = (ushort)Math.Clamp(x + ((8 + sum - (sum < 0 ? 1 : 0)) >> 4), min, max);
            }
        }
    }

    // The lowest and the highest offsets of the taps, and 0 (the center)
    private static void GetTapExtent(ReadOnlySpan<int> offsets, out int lowest, out int highest)
    {
        lowest = 0;
        highest = 0;
        foreach (var offset in offsets)
        {
            lowest = Math.Min(lowest, offset);
            highest = Math.Max(highest, offset);
        }
    }

    // Whether every sample that the vector rows read and write is inside the spans (they are then accessed without checks), for
    // 12 taps whose offsets are from lowest to highest
    private static bool AreTapsInside(Span<ushort> destination, ReadOnlySpan<ushort> window, int stride, int w, int h, int lowest, int highest)
    {
        var firstCenter = (2 * stride) + 2;
        var lastCenter = ((h + 1) * stride) + 2 + (w - 1);
        return h > 0 && stride >= w && firstCenter + lowest >= 0 && lastCenter + highest < window.Length && ((h - 1) * stride) + w <= destination.Length;
    }

    // FilterInteriorRowsScalar for a row of 8 samples or 2 rows of 4 samples together: the 12 taps written out, the
    // loop-invariant values (the offsets, the thresholds, the weights and the damping shifts) out of the loop, and the
    // constrained taps of a weight summed before they are weighted. The sums of 16-bit lanes are those of the scalar sums, which
    // do not overflow.
    // The result is only clamped with both strengths. With one of them, the weights are 12 sixteenths in all and a constrained
    // tap is at most its difference from the sample: for a difference d >= 1 of the farthest tap, (12 * d + 8) >> 4 <= d
    private static void FilterInteriorRowsVector<TRows>(Span<ushort> destination, int destinationStride, ReadOnlySpan<ushort> window, int stride, int h, ReadOnlySpan<int> offsets, in BlockFilter filter)
    {
        var priStr = filter.PriStr;
        var secStr = filter.SecStr;
        ref var source = ref unsafe(MemoryMarshal.GetReference(window));
        ref var output = ref unsafe(MemoryMarshal.GetReference(destination));
        offsets = offsets[..TapCount];
        var o0 = offsets[0];
        var o1 = offsets[1];
        var o2 = offsets[2];
        var o3 = offsets[3];
        var o4 = offsets[4];
        var o5 = offsets[5];
        var o6 = offsets[6];
        var o7 = offsets[7];
        var o8 = offsets[8];
        var o9 = offsets[9];
        var o10 = offsets[10];
        var o11 = offsets[11];
        var priThreshold = Vector128.Create((short)priStr);
        var secThreshold = Vector128.Create((short)secStr);
        var priShiftCount = DampingShift.Create(filter.PriShift);
        var secShiftCount = DampingShift.Create(filter.SecShift);
        var priWeight0 = Vector128.Create((short)filter.PriTap0);
        var priWeight1 = Vector128.Create((short)filter.PriTap1);
        var secWeight0 = Vector128.Create((short)filter.SecTap0);
        var secWeight1 = Vector128.Create((short)filter.SecTap1);
        var eight = Vector128.Create((short)8);
        var rowsPerVector = typeof(TRows) == typeof(Rows8) ? 1 : 2;
        for (var i = 0; i < h; i += rowsPerVector)
        {
            ref var center = ref unsafe(Unsafe.Add(ref source, ((i + 2) * stride) + 2));
            var x = Load(ref center, 0, stride);
            var max = x;
            var min = x.AsUInt16();
            var sum = Vector128<short>.Zero;
            if (priStr is not 0)
            {
                var p0 = Load(ref center, o0, stride);
                var p1 = Load(ref center, o1, stride);
                var p2 = Load(ref center, o2, stride);
                var p3 = Load(ref center, o3, stride);
                sum = ((Constrain(p0, x, priThreshold, priShiftCount) + Constrain(p1, x, priThreshold, priShiftCount)) * priWeight0)
                    + ((Constrain(p2, x, priThreshold, priShiftCount) + Constrain(p3, x, priThreshold, priShiftCount)) * priWeight1);
                if (secStr is not 0)
                {
                    max = Vector128.Max(Vector128.Max(x, Vector128.Max(p0, p1)), Vector128.Max(p2, p3));
                    min = Vector128.Min(Vector128.Min(min, Vector128.Min(p0.AsUInt16(), p1.AsUInt16())), Vector128.Min(p2.AsUInt16(), p3.AsUInt16()));
                }
            }

            if (secStr is not 0)
            {
                var p4 = Load(ref center, o4, stride);
                var p5 = Load(ref center, o5, stride);
                var p6 = Load(ref center, o6, stride);
                var p7 = Load(ref center, o7, stride);
                var p8 = Load(ref center, o8, stride);
                var p9 = Load(ref center, o9, stride);
                var p10 = Load(ref center, o10, stride);
                var p11 = Load(ref center, o11, stride);
                sum += ((Constrain(p4, x, secThreshold, secShiftCount) + Constrain(p5, x, secThreshold, secShiftCount) + Constrain(p6, x, secThreshold, secShiftCount) + Constrain(p7, x, secThreshold, secShiftCount)) * secWeight0)
                    + ((Constrain(p8, x, secThreshold, secShiftCount) + Constrain(p9, x, secThreshold, secShiftCount) + Constrain(p10, x, secThreshold, secShiftCount) + Constrain(p11, x, secThreshold, secShiftCount)) * secWeight1);
                if (priStr is not 0)
                {
                    max = Vector128.Max(max, Vector128.Max(Vector128.Max(Vector128.Max(p4, p5), Vector128.Max(p6, p7)), Vector128.Max(Vector128.Max(p8, p9), Vector128.Max(p10, p11))));
                    min = Vector128.Min(min, Vector128.Min(Vector128.Min(Vector128.Min(p4.AsUInt16(), p5.AsUInt16()), Vector128.Min(p6.AsUInt16(), p7.AsUInt16())), Vector128.Min(Vector128.Min(p8.AsUInt16(), p9.AsUInt16()), Vector128.Min(p10.AsUInt16(), p11.AsUInt16()))));
                }
            }

            // (8 + sum - (sum < 0 ? 1 : 0)) >> 4: the sign of the sum is -1 or 0
            var filtered = x + ((eight + sum + (sum >> 15)) >> 4);
            if (priStr is not 0 && secStr is not 0)
                filtered = Vector128.Min(Vector128.Max(filtered, min.AsInt16()), max);

            var result = filtered.AsUInt16();
            ref var target = ref unsafe(Unsafe.Add(ref output, i * destinationStride));
            unsafe
            {
                if (typeof(TRows) == typeof(Rows8))
                {
                    result.StoreUnsafe(ref target);
                }
                else
                {
                    result.GetLower().StoreUnsafe(ref target);
                    result.GetUpper().StoreUnsafe(ref Unsafe.Add(ref target, destinationStride));
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> Load(ref ushort center, int offset, int stride)
        {
            unsafe
            {
                ref var first = ref Unsafe.Add(ref center, offset);
                return (typeof(TRows) == typeof(Rows8)
                    ? Vector128.LoadUnsafe(ref first)
                    : Vector128.Create(Vector64.LoadUnsafe(ref first), Vector64.LoadUnsafe(ref Unsafe.Add(ref first, stride)))).AsInt16();
            }
        }

        // ConstrainShifted of p - x on every lane, with the shift of DampingShift. The samples are 0 to 4095 or Unavailable and the
        // threshold is not negative: the magnitude is the unsigned absolute difference, and Max( 0, threshold - shifted ) a
        // saturating subtraction
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> Constrain(Vector128<short> p, Vector128<short> x, Vector128<short> threshold, Vector128<short> shift)
        {
            Vector128<short> absolute;
            Vector128<short> sign;
            if (AdvSimd.IsSupported)
            {
                absolute = AdvSimd.AbsoluteDifference(p.AsUInt16(), x.AsUInt16()).AsInt16();
                sign = Vector128.LessThan(p, x);
            }
            else
            {
                var diff = p - x;
                absolute = Vector128.Abs(diff);
                sign = diff >> 15;
            }

            var magnitude = Vector128.Min(absolute.AsUInt16(), Vector128.SubtractSaturate(threshold.AsUInt16(), DampingShift.Apply(absolute, shift).AsUInt16())).AsInt16();
            return (magnitude ^ sign) - sign;
        }
    }

    // FilterInteriorRowsVector for samples of 8 bits, in 8-bit lanes: 2 rows of 8 samples or 4 rows of 4 samples together.
    // The taps above the sample and the taps below it are summed apart: the weights of the primary taps are (4, 2) or (3, 3)
    // and the ones of the secondary taps (2, 1), so each sum is at most 2 * 6 * 15 + 4 * 3 * 4 = 228. The rounded sum of the
    // specification is symmetric, (8 + sum - (sum < 0 ? 1 : 0)) >> 4 is -((8 - sum) >> 4) for a negative sum: one of the
    // differences of the two sums is added, the other one (0 after the saturating subtraction) is subtracted.
    private static void FilterInteriorRowsByteVector<TRows>(Span<ushort> destination, ReadOnlySpan<ushort> window, int stride, int h, ReadOnlySpan<int> offsets, in BlockFilter filter)
    {
        var priStr = filter.PriStr;
        var secStr = filter.SecStr;
        var priTap0 = filter.PriTap0;
        // The caller checked with AreTapsInside the samples of every row
        ref var source = ref unsafe(MemoryMarshal.GetReference(window));
        ref var output = ref unsafe(MemoryMarshal.GetReference(destination));
        offsets = offsets[..TapCount];
        var o0 = offsets[0];
        var o1 = offsets[1];
        var o2 = offsets[2];
        var o3 = offsets[3];
        var o4 = offsets[4];
        var o5 = offsets[5];
        var o6 = offsets[6];
        var o7 = offsets[7];
        var o8 = offsets[8];
        var o9 = offsets[9];
        var o10 = offsets[10];
        var o11 = offsets[11];
        var priThreshold = Vector128.Create((byte)priStr);
        var secThreshold = Vector128.Create((byte)secStr);
        var priShiftCount = new ByteDampingShift(filter.PriShift);
        var secShiftCount = new ByteDampingShift(filter.SecShift);
        var eight = Vector128.Create((byte)8);
        var rowsPerVector = typeof(TRows) == typeof(Rows8) ? 2 : 4;
        for (var i = 0; i < h; i += rowsPerVector)
        {
            ref var center = ref unsafe(Unsafe.Add(ref source, ((i + 2) * stride) + 2));
            var x = Load(ref center, 0, stride);
            var above = Vector128<byte>.Zero;
            var below = Vector128<byte>.Zero;
            var max = x;
            var min = x;
            if (priStr is not 0)
            {
                var p0 = Load(ref center, o0, stride);
                var p1 = Load(ref center, o1, stride);
                var p2 = Load(ref center, o2, stride);
                var p3 = Load(ref center, o3, stride);
                var above0 = Constrain(p0, x, priThreshold, priShiftCount, out var below0);
                above0 += Constrain(p1, x, priThreshold, priShiftCount, out var belowTap);
                below0 += belowTap;
                var above1 = Constrain(p2, x, priThreshold, priShiftCount, out var below1);
                above1 += Constrain(p3, x, priThreshold, priShiftCount, out belowTap);
                below1 += belowTap;

                // 2 * (2 * a + b) for the weights (4, 2), 2 * (a + b) + (a + b) for the weights (3, 3)
                if (priTap0 is 4)
                {
                    above = above0 + above0 + above1;
                    below = below0 + below0 + below1;
                    above += above;
                    below += below;
                }
                else
                {
                    above = above0 + above1;
                    below = below0 + below1;
                    above += above + above;
                    below += below + below;
                }

                if (secStr is not 0)
                {
                    max = Vector128.Max(Vector128.Max(x, Vector128.Max(p0, p1)), Vector128.Max(p2, p3));
                    min = Vector128.Min(Vector128.Min(x, Vector128.Min(p0, p1)), Vector128.Min(p2, p3));
                }
            }

            if (secStr is not 0)
            {
                var p4 = Load(ref center, o4, stride);
                var p5 = Load(ref center, o5, stride);
                var p6 = Load(ref center, o6, stride);
                var p7 = Load(ref center, o7, stride);
                var p8 = Load(ref center, o8, stride);
                var p9 = Load(ref center, o9, stride);
                var p10 = Load(ref center, o10, stride);
                var p11 = Load(ref center, o11, stride);
                var above2 = Constrain(p4, x, secThreshold, secShiftCount, out var below2);
                above2 += Constrain(p5, x, secThreshold, secShiftCount, out var belowTap);
                below2 += belowTap;
                above2 += Constrain(p6, x, secThreshold, secShiftCount, out belowTap);
                below2 += belowTap;
                above2 += Constrain(p7, x, secThreshold, secShiftCount, out belowTap);
                below2 += belowTap;
                above += above2 + above2;
                below += below2 + below2;
                above2 = Constrain(p8, x, secThreshold, secShiftCount, out below2);
                above2 += Constrain(p9, x, secThreshold, secShiftCount, out belowTap);
                below2 += belowTap;
                above2 += Constrain(p10, x, secThreshold, secShiftCount, out belowTap);
                below2 += belowTap;
                above2 += Constrain(p11, x, secThreshold, secShiftCount, out belowTap);
                below2 += belowTap;
                above += above2;
                below += below2;
                if (priStr is not 0)
                {
                    max = Vector128.Max(max, Vector128.Max(Vector128.Max(Vector128.Max(p4, p5), Vector128.Max(p6, p7)), Vector128.Max(Vector128.Max(p8, p9), Vector128.Max(p10, p11))));
                    min = Vector128.Min(min, Vector128.Min(Vector128.Min(Vector128.Min(p4, p5), Vector128.Min(p6, p7)), Vector128.Min(Vector128.Min(p8, p9), Vector128.Min(p10, p11))));
                }
            }

            var increase = ShiftRight4(Vector128.SubtractSaturate(above, below) + eight);
            var decrease = ShiftRight4(Vector128.SubtractSaturate(below, above) + eight);
            var result = Vector128.SubtractSaturate(Vector128.AddSaturate(x, increase), decrease);
            if (priStr is not 0 && secStr is not 0)
                result = Vector128.Min(Vector128.Max(result, min), max);

            ref var target = ref unsafe(Unsafe.Add(ref output, i * stride));
            var (low, high) = Vector128.Widen(result);
            unsafe
            {
                if (typeof(TRows) == typeof(Rows8))
                {
                    low.StoreUnsafe(ref target);
                    high.StoreUnsafe(ref Unsafe.Add(ref target, stride));
                }
                else
                {
                    low.GetLower().StoreUnsafe(ref target);
                    low.GetUpper().StoreUnsafe(ref Unsafe.Add(ref target, stride));
                    high.GetLower().StoreUnsafe(ref Unsafe.Add(ref target, 2 * stride));
                    high.GetUpper().StoreUnsafe(ref Unsafe.Add(ref target, 3 * stride));
                }
            }
        }

        // 2 rows of 8 samples, or 4 rows of 4 samples
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<byte> Load(ref ushort center, int offset, int stride)
        {
            unsafe
            {
                ref var first = ref Unsafe.Add(ref center, offset);
                if (typeof(TRows) == typeof(Rows8))
                    return Av1Simd.NarrowToByte(Vector128.LoadUnsafe(ref first), Vector128.LoadUnsafe(ref Unsafe.Add(ref first, stride)));

                ref var third = ref Unsafe.Add(ref first, 2 * stride);
                return Av1Simd.NarrowToByte(
                    Vector128.Create(Vector64.LoadUnsafe(ref first), Vector64.LoadUnsafe(ref Unsafe.Add(ref first, stride))),
                    Vector128.Create(Vector64.LoadUnsafe(ref third), Vector64.LoadUnsafe(ref Unsafe.Add(ref third, stride))));
            }
        }

        // The magnitude of the constrained difference of p and x, where p is above x; below: where it is below x
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<byte> Constrain(Vector128<byte> p, Vector128<byte> x, Vector128<byte> threshold, ByteDampingShift shift, out Vector128<byte> below)
        {
            var increase = Vector128.SubtractSaturate(p, x);
            var decrease = Vector128.SubtractSaturate(x, p);
            var limit = Vector128.SubtractSaturate(threshold, shift.Apply(increase | decrease));
            below = Vector128.Min(decrease, limit);
            return Vector128.Min(increase, limit);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<byte> ShiftRight4(Vector128<byte> value) => AdvSimd.IsSupported
            ? AdvSimd.ShiftRightLogical(value, 4)
            : (value.AsUInt16() >>> 4).AsByte() & Vector128.Create((byte)0x0F);
    }

    // A right shift of 8-bit lanes by a count of at most 7 that a loop does not change, prepared out of the loop: AdvSimd
    // shifts each lane by the negated count of its lane. SSE2 has no shift of 8-bit lanes: the 16-bit lanes are shifted, and
    // the mask clears the bits that come from the next byte
    [StructLayout(LayoutKind.Auto)]
    private readonly struct ByteDampingShift(int count)
    {
        private readonly Vector128<byte> _count = AdvSimd.IsSupported ? Vector128.Create((sbyte)-count).AsByte() : Vector128.CreateScalar((ushort)count).AsByte();
        private readonly Vector128<byte> _mask = Vector128.Create((byte)(0xFF >> count));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<byte> Apply(Vector128<byte> value)
        {
            if (AdvSimd.IsSupported)
                return AdvSimd.ShiftLogical(value, _count.AsSByte());

            return Sse2.ShiftRightLogical(value.AsUInt16(), _count.AsUInt16()).AsByte() & _mask;
        }
    }

    // A right shift of non-negative 16-bit lanes by a count that a loop does not change, prepared out of the loop: AdvSimd
    // shifts each lane by the negated count of its lane, SSE2 shifts every lane by the count of the low 64 bits
    private static class DampingShift
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<short> Create(int count)
        {
            if (AdvSimd.IsSupported)
                return Vector128.Create((short)-count);

            return Vector128.CreateScalar((short)count);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<short> Apply(Vector128<short> value, Vector128<short> count)
        {
            if (AdvSimd.IsSupported)
                return AdvSimd.ShiftLogical(value, count);

            if (Sse2.IsSupported)
                return Sse2.ShiftRightLogical(value, count);

            return Vector128.ShiftRightLogical(value, count.ToScalar());
        }
    }

    // The constrain function for a threshold that is not zero, whose damping shift is known
    private static int ConstrainShifted(int diff, int threshold, int shift)
    {
        var absolute = Math.Abs(diff);
        var magnitude = Math.Max(0, Math.Min(absolute, threshold - (absolute >> shift)));
        return diff < 0 ? -magnitude : magnitude;
    }

    // cdef_get_at: a sample is available when it is inside the frame
    private static bool TryGet(ReadOnlySpan<ushort> source, int stride, int x, int y, int sourceRow, int direction, int k, int sign, int subX, int subY, int miRows, int miCols, out int value)
    {
        var directions = Av1Tables.CdefDirections;
        var offsetY = sign * directions[((direction * 2) + k) * 2];
        var offsetX = sign * directions[(((direction * 2) + k) * 2) + 1];
        y += offsetY;
        x += offsetX;
        var candidateR = (y << subY) >> Av1Constants.MiSizeLog2;
        var candidateC = (x << subX) >> Av1Constants.MiSizeLog2;
        if (y < 0 || x < 0 || candidateR >= miRows || candidateC >= miCols)
        {
            value = 0;
            return false;
        }

        value = source[((sourceRow + offsetY) * stride) + x];
        return true;
    }

    private static int Constrain(int diff, int threshold, int damping)
    {
        if (threshold is 0)
            return 0;

        var dampingAdj = Math.Max(0, damping - BitOperations.Log2((uint)threshold));
        var magnitude = Math.Clamp(threshold - (Math.Abs(diff) >> dampingAdj), 0, Math.Abs(diff));
        return diff < 0 ? -magnitude : magnitude;
    }

    // A plane to filter, with the unfiltered rows of the current row of blocks and the offsets of the taps of its 8 directions
    private readonly ref struct FilteredPlane(Av1Plane plane, ReadOnlySpan<ushort> source, ReadOnlySpan<int> taps, int subsamplingX, int subsamplingY, int bitDepth)
    {
        public readonly Span<ushort> Samples = plane.Samples;
        public readonly ReadOnlySpan<ushort> Source = source;
        public readonly ReadOnlySpan<int> Taps = taps;
        public readonly int Stride = plane.Stride;
        public readonly int SubsamplingX = subsamplingX;
        public readonly int SubsamplingY = subsamplingY;
        public readonly int BlockWidth = 8 >> subsamplingX;
        public readonly int BlockHeight = 8 >> subsamplingY;
        public readonly bool IsByte = bitDepth is 8;
    }

    // The strengths of the filter of a block, with the damping shifts and the weights of the taps that they give
    [StructLayout(LayoutKind.Auto)]
    private readonly struct BlockFilter(int priStr, int secStr, int priShift, int secShift, int priTap0, int priTap1, int secTap0, int secTap1)
    {
        public readonly int PriStr = priStr;
        public readonly int SecStr = secStr;
        public readonly int PriShift = priShift;
        public readonly int SecShift = secShift;
        public readonly int PriTap0 = priTap0;
        public readonly int PriTap1 = priTap1;
        public readonly int SecTap0 = secTap0;
        public readonly int SecTap1 = secTap1;

        public BlockFilter(int priStr, int secStr, int damping, int coeffShift)
            : this(priStr, secStr, GetShift(priStr, damping), GetShift(secStr, damping), Av1Tables.CdefPriTaps[((priStr >> coeffShift) & 1) * 2], Av1Tables.CdefPriTaps[(((priStr >> coeffShift) & 1) * 2) + 1], Av1Tables.CdefSecTaps[0], Av1Tables.CdefSecTaps[1])
        {
        }

        // Without strength the sum of the taps is zero, and the sample is within the range of its neighbors: it is unchanged
        public bool IsActive => (PriStr | SecStr) is not 0;

        public static int GetShift(int strength, int damping) => strength is 0 ? 0 : Math.Max(0, damping - BitOperations.Log2((uint)strength));
    }

    // The rows of a vector of the filters of the interior blocks: rows of 8 samples, or twice as many rows of 4 samples. A
    // type argument: the JIT compiles the loads of each one without a test
    private readonly struct Rows8;

    private readonly struct Rows4;
}
