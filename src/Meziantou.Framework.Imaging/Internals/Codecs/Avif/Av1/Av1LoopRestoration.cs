using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The loop restoration filters of AV1 (AV1 specification, sections 7.17.2 to 7.17.5): the Wiener filter and the self-guided
/// filter of a block of samples. The filters read the frame before restoration from a copy of the stripe being restored, padded
/// with the rows and columns that the get source sample process (section 7.17.6) selects around it.
/// The vector paths process 8 samples of a row at a time with the 32-bit arithmetic of their scalar references
/// (<see cref="ApplyWienerScalar"/>, <see cref="ApplySelfGuidedScalar"/>), which they equal bit for bit.
/// </summary>
internal static class Av1LoopRestoration
{
    /// <summary>The number of rows and columns of padding of the source on each side of a stripe.</summary>
    public const int Padding = 3;

    /// <summary>The largest width of a block filtered in one call.</summary>
    public const int MaxBlockWidth = 64;

    /// <summary>The largest height of a block filtered in one call: the height of a stripe.</summary>
    public const int MaxBlockHeight = 64;

    /// <summary>The number of entries of the scratch of the filters.</summary>
    public const int ScratchLength = (2 * (MaxBlockHeight + 2) * (MaxBlockWidth + 2)) + (2 * MaxBlockHeight * MaxBlockWidth);

    // The number of samples of a row processed at a time by the vector paths
    private const int VectorWidth = 8;

    /// <summary>The Wiener filter process (section 7.17.4).</summary>
    /// <param name="source">The padded source: the sample (0, 0) of the block is at <paramref name="sourceOffset"/>.</param>
    /// <param name="sourceStride">The number of samples of a row of <paramref name="source"/>.</param>
    /// <param name="sourceOffset">The position of the top left sample of the block in <paramref name="source"/>.</param>
    /// <param name="destination">The restored block.</param>
    /// <param name="destinationStride">The number of samples of a row of <paramref name="destination"/>.</param>
    /// <param name="w">The width of the block.</param>
    /// <param name="h">The height of the block.</param>
    /// <param name="unit">The parameters of the loop restoration unit.</param>
    /// <param name="bitDepth">The bit depth of the samples.</param>
    /// <param name="scratch">Scratch of <see cref="ScratchLength"/> entries.</param>
    public static void ApplyWiener(ReadOnlySpan<ushort> source, int sourceStride, int sourceOffset, Span<ushort> destination, int destinationStride, int w, int h, ReadOnlySpan<sbyte> unit, int bitDepth, Span<int> scratch)
    {
        if (Vector128.IsHardwareAccelerated && w >= VectorWidth)
        {
            ApplyWienerVector(source, sourceStride, sourceOffset, destination, destinationStride, w, h, unit, bitDepth, scratch);
        }
        else
        {
            ApplyWienerScalar(source, sourceStride, sourceOffset, destination, destinationStride, w, h, unit, bitDepth, scratch);
        }
    }

    /// <summary>The Wiener filter process, one sample at a time: the reference of the vector path.</summary>
    internal static void ApplyWienerScalar(ReadOnlySpan<ushort> source, int sourceStride, int sourceOffset, Span<ushort> destination, int destinationStride, int w, int h, ReadOnlySpan<sbyte> unit, int bitDepth, Span<int> scratch)
    {
        // Section 7.11.3.2 with isCompound equal to 0
        var interRound0 = bitDepth is 12 ? 5 : 3;
        var interRound1 = bitDepth is 12 ? 9 : 11;
        Span<int> vfilter = stackalloc int[7];
        Span<int> hfilter = stackalloc int[7];
        GetWienerCoefficients(unit.Slice(1, 3), vfilter);
        GetWienerCoefficients(unit.Slice(4, 3), hfilter);

        var offset = 1 << (bitDepth + Av1Constants.FilterBits - interRound0 - 1);
        var limit = (1 << (bitDepth + 1 + Av1Constants.FilterBits - interRound0)) - 1;
        var intermediate = scratch[..((h + 6) * w)];
        for (var r = 0; r < h + 6; r++)
        {
            var row = source[(sourceOffset + ((r - 3) * sourceStride) - 3)..];
            for (var c = 0; c < w; c++)
            {
                var s = 0;
                for (var t = 0; t < 7; t++)
                {
                    s += hfilter[t] * row[c + t];
                }

                var v = (s + (1 << (interRound0 - 1))) >> interRound0;
                intermediate[(r * w) + c] = Math.Clamp(v, -offset, limit - offset);
            }
        }

        var maxSample = (1 << bitDepth) - 1;
        for (var r = 0; r < h; r++)
        {
            var row = destination.Slice(r * destinationStride, w);
            for (var c = 0; c < w; c++)
            {
                var s = 0;
                for (var t = 0; t < 7; t++)
                {
                    s += vfilter[t] * intermediate[((r + t) * w) + c];
                }

                row[c] = (ushort)Math.Clamp((s + (1 << (interRound1 - 1))) >> interRound1, 0, maxSample);
            }
        }
    }

    // Section 7.17.5 "Wiener coefficient process"
    private static void GetWienerCoefficients(ReadOnlySpan<sbyte> coeff, Span<int> filter)
    {
        filter[3] = 128;
        for (var i = 0; i < 3; i++)
        {
            int c = coeff[i];
            filter[i] = c;
            filter[6 - i] = c;
            filter[3] -= 2 * c;
        }
    }

    /// <summary>The self-guided filter process (section 7.17.2). The parameters are those of <see cref="ApplyWiener"/>.</summary>
    public static void ApplySelfGuided(ReadOnlySpan<ushort> source, int sourceStride, int sourceOffset, Span<ushort> destination, int destinationStride, int w, int h, ReadOnlySpan<sbyte> unit, int bitDepth, Span<int> scratch)
    {
        if (Vector128.IsHardwareAccelerated && w >= VectorWidth)
        {
            ApplySelfGuidedVector(source, sourceStride, sourceOffset, destination, destinationStride, w, h, unit, bitDepth, scratch);
        }
        else
        {
            ApplySelfGuidedScalar(source, sourceStride, sourceOffset, destination, destinationStride, w, h, unit, bitDepth, scratch);
        }
    }

    /// <summary>
    /// Filters a block with the two box filters of a self-guided parameter set, without combining them: an encoder finds
    /// the weights that bring their combination closest to its source. The parameters are those of <see cref="ApplyWiener"/>.
    /// </summary>
    /// <param name="source">The padded source.</param>
    /// <param name="sourceStride">The number of samples of a row of <paramref name="source"/>.</param>
    /// <param name="sourceOffset">The position of the top left sample of the block in <paramref name="source"/>.</param>
    /// <param name="w">The width of the block.</param>
    /// <param name="h">The height of the block.</param>
    /// <param name="set">The parameter set.</param>
    /// <param name="bitDepth">The bit depth of the samples.</param>
    /// <param name="scratch">The scratch of the filters.</param>
    /// <param name="filtered0">The samples of the first filter, with <see cref="Av1Constants.SgrprojRstBits"/> fractional bits; empty when the set does not use it.</param>
    /// <param name="filtered1">The samples of the second filter.</param>
    public static void ApplyBoxFilters(ReadOnlySpan<ushort> source, int sourceStride, int sourceOffset, int w, int h, int set, int bitDepth, Span<int> scratch, out ReadOnlySpan<int> filtered0, out ReadOnlySpan<int> filtered1)
    {
        var boxLength = (h + 2) * (w + 2);
        var a = scratch[..boxLength];
        var b = scratch.Slice(boxLength, boxLength);
        filtered0 = filtered1 = default;
        for (var pass = 0; pass < 2; pass++)
        {
            if (Av1Tables.SgrParams[(set * 4) + (pass * 2)] is 0)
                continue;

            var output = scratch.Slice((2 * (MaxBlockHeight + 2) * (MaxBlockWidth + 2)) + (pass * MaxBlockHeight * MaxBlockWidth), w * h);
            if (Vector128.IsHardwareAccelerated && w >= VectorWidth)
            {
                BoxFilterVector(source, sourceStride, sourceOffset, w, h, set, pass, bitDepth, a, b, output);
            }
            else
            {
                BoxFilterScalar(source, sourceStride, sourceOffset, w, h, set, pass, bitDepth, a, b, output);
            }

            if (pass is 0)
                filtered0 = output;
            else
                filtered1 = output;
        }
    }

    /// <summary>The self-guided filter process, one sample at a time: the reference of the vector path.</summary>
    internal static void ApplySelfGuidedScalar(ReadOnlySpan<ushort> source, int sourceStride, int sourceOffset, Span<ushort> destination, int destinationStride, int w, int h, ReadOnlySpan<sbyte> unit, int bitDepth, Span<int> scratch)
    {
        int set = unit[7];
        var boxLength = (h + 2) * (w + 2);
        var a = scratch[..boxLength];
        var b = scratch.Slice(boxLength, boxLength);
        var flt0 = scratch.Slice(2 * (MaxBlockHeight + 2) * (MaxBlockWidth + 2), w * h);
        var flt1 = scratch.Slice((2 * (MaxBlockHeight + 2) * (MaxBlockWidth + 2)) + (MaxBlockHeight * MaxBlockWidth), w * h);
        int r0 = Av1Tables.SgrParams[set * 4];
        int r1 = Av1Tables.SgrParams[(set * 4) + 2];
        if (r0 is not 0)
            BoxFilterScalar(source, sourceStride, sourceOffset, w, h, set, pass: 0, bitDepth, a, b, flt0);

        if (r1 is not 0)
            BoxFilterScalar(source, sourceStride, sourceOffset, w, h, set, pass: 1, bitDepth, a, b, flt1);

        int w0 = unit[8];
        int w1 = unit[9];
        var w2 = (1 << Av1Constants.SgrprojPrjBits) - w0 - w1;
        var maxSample = (1 << bitDepth) - 1;
        const int Shift = Av1Constants.SgrprojRstBits + Av1Constants.SgrprojPrjBits;
        for (var i = 0; i < h; i++)
        {
            var row = destination.Slice(i * destinationStride, w);
            for (var j = 0; j < w; j++)
            {
                var u = source[sourceOffset + (i * sourceStride) + j] << Av1Constants.SgrprojRstBits;
                var v = w1 * u;
                v += w0 * (r0 is not 0 ? flt0[(i * w) + j] : u);
                v += w2 * (r1 is not 0 ? flt1[(i * w) + j] : u);
                row[j] = (ushort)Math.Clamp((v + (1 << (Shift - 1))) >> Shift, 0, maxSample);
            }
        }
    }

    // Section 7.17.3 "Box filter process": A and B are valid for the coordinates -1 to h and -1 to w
    private static void BoxFilterScalar(ReadOnlySpan<ushort> source, int sourceStride, int sourceOffset, int w, int h, int set, int pass, int bitDepth, Span<int> a, Span<int> b, Span<int> output)
    {
        int r = Av1Tables.SgrParams[(set * 4) + (pass * 2)];
        int eps = Av1Tables.SgrParams[(set * 4) + (pass * 2) + 1];
        var n = ((2 * r) + 1) * ((2 * r) + 1);
        var n2e = n * n * eps;
        var s = ((1 << Av1Constants.SgrprojMtableBits) + (n2e / 2)) / n2e;
        var oneOverN = ((1 << Av1Constants.SgrprojRecipBits) + (n / 2)) / n;
        var boxStride = w + 2;
        var depthShift = bitDepth - 8;

        // The sums of the samples and of their squares over the 2r + 1 rows of a box, for each column from -1 - r to w + r.
        // A box is the sum of 2r + 1 consecutive columns: from one box to the next, a column leaves and another one enters.
        // A sum of squares of 12-bit samples over 25 samples is below 2^29
        var diameter = (2 * r) + 1;
        var columnCount = w + 2 + (2 * r);
        Span<int> columnSums = stackalloc int[MaxBlockWidth + 2 + 4];
        Span<int> columnSquares = stackalloc int[MaxBlockWidth + 2 + 4];
        columnSums = columnSums[..columnCount];
        columnSquares = columnSquares[..columnCount];
        for (var i = -1; i < h + 1; i++)
        {
            // The first pass only uses the odd rows of A and B (the other rows have a weight of zero)
            if (pass is 0 && (i & 1) is 0)
                continue;

            columnSums.Clear();
            columnSquares.Clear();
            for (var dy = -r; dy <= r; dy++)
            {
                var row = source.Slice(sourceOffset + ((i + dy) * sourceStride) - 1 - r, columnCount);
                for (var k = 0; k < row.Length; k++)
                {
                    int c = row[k];
                    columnSums[k] += c;
                    columnSquares[k] += c * c;
                }
            }

            long sumSquares = 0;
            long sum = 0;
            for (var k = 0; k < diameter - 1; k++)
            {
                sumSquares += columnSquares[k];
                sum += columnSums[k];
            }

            for (var j = -1; j < w + 1; j++)
            {
                // The box of column j: the columns j - r to j + r, at the indexes j + 1 to j + 1 + 2r
                sumSquares += columnSquares[j + diameter];
                sum += columnSums[j + diameter];
                var aa = Round2(sumSquares, 2 * depthShift);
                var d = Round2(sum, depthShift);
                var p = Math.Max(0, (aa * n) - (d * d));
                var z = Round2(p * s, Av1Constants.SgrprojMtableBits);
                long a2;
                if (z >= 255)
                {
                    a2 = 256;
                }
                else if (z is 0)
                {
                    a2 = 1;
                }
                else
                {
                    a2 = ((z << Av1Constants.SgrprojSgrBits) + (z / 2)) / (z + 1);
                }

                var b2 = ((1 << Av1Constants.SgrprojSgrBits) - a2) * sum * oneOverN;
                var index = ((i + 1) * boxStride) + j + 1;
                a[index] = (int)a2;
                b[index] = (int)Round2(b2, Av1Constants.SgrprojRecipBits);
                sumSquares -= columnSquares[j + 1];
                sum -= columnSums[j + 1];
            }
        }

        for (var i = 0; i < h; i++)
        {
            var shift = pass is 0 && (i & 1) is not 0 ? 4 : 5;
            for (var j = 0; j < w; j++)
            {
                var sumA = 0;
                var sumB = 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int weight;
                        if (pass is 0)
                        {
                            if (((i + dy) & 1) is not 0)
                            {
                                weight = dx is 0 ? 6 : 5;
                            }
                            else
                            {
                                weight = 0;
                            }
                        }
                        else
                        {
                            weight = dx is 0 || dy is 0 ? 4 : 3;
                        }

                        var index = ((i + dy + 1) * boxStride) + j + dx + 1;
                        sumA += weight * a[index];
                        sumB += weight * b[index];
                    }
                }

                var v = (sumA * source[sourceOffset + (i * sourceStride) + j]) + sumB;
                var bits = Av1Constants.SgrprojSgrBits + shift - Av1Constants.SgrprojRstBits;
                output[(i * w) + j] = (v + (1 << (bits - 1))) >> bits;
            }
        }
    }

    private static void ApplyWienerVector(ReadOnlySpan<ushort> source, int sourceStride, int sourceOffset, Span<ushort> destination, int destinationStride, int w, int h, ReadOnlySpan<sbyte> unit, int bitDepth, Span<int> scratch)
    {
        var interRound0 = bitDepth is 12 ? 5 : 3;
        var interRound1 = bitDepth is 12 ? 9 : 11;
        Span<int> vfilter = stackalloc int[7];
        Span<int> hfilter = stackalloc int[7];
        GetWienerCoefficients(unit.Slice(1, 3), vfilter);
        GetWienerCoefficients(unit.Slice(4, 3), hfilter);

        var offset = 1 << (bitDepth + Av1Constants.FilterBits - interRound0 - 1);
        var limit = (1 << (bitDepth + 1 + Av1Constants.FilterBits - interRound0)) - 1;
        var vectorEnd = w - (w % VectorWidth);
        var intermediate = scratch[..((h + 6) * w)];
        var round0 = Vector128.Create(1 << (interRound0 - 1));
        var min0 = Vector128.Create(-offset);
        var max0 = Vector128.Create(limit - offset);
        for (var r = 0; r < h + 6; r++)
        {
            var row = source[(sourceOffset + ((r - 3) * sourceStride) - 3)..];
            var output = intermediate.Slice(r * w, w);
            for (var c = 0; c < vectorEnd; c += VectorWidth)
            {
                var low = Vector128<int>.Zero;
                var high = Vector128<int>.Zero;
                for (var t = 0; t < 7; t++)
                {
                    var samples = Vector128.Create(row.Slice(c + t, VectorWidth));
                    var tap = Vector128.Create(hfilter[t]);
                    low += Vector128.WidenLower(samples).AsInt32() * tap;
                    high += Vector128.WidenUpper(samples).AsInt32() * tap;
                }

                Vector128.Min(Vector128.Max((low + round0) >> interRound0, min0), max0).CopyTo(output[c..]);
                Vector128.Min(Vector128.Max((high + round0) >> interRound0, min0), max0).CopyTo(output[(c + 4)..]);
            }

            for (var c = vectorEnd; c < w; c++)
            {
                var s = 0;
                for (var t = 0; t < 7; t++)
                {
                    s += hfilter[t] * row[c + t];
                }

                var v = (s + (1 << (interRound0 - 1))) >> interRound0;
                output[c] = Math.Clamp(v, -offset, limit - offset);
            }
        }

        var maxSample = (1 << bitDepth) - 1;
        var round1 = Vector128.Create(1 << (interRound1 - 1));
        var max1 = Vector128.Create(maxSample);
        for (var r = 0; r < h; r++)
        {
            var row = destination.Slice(r * destinationStride, w);
            for (var c = 0; c < vectorEnd; c += VectorWidth)
            {
                var low = Vector128<int>.Zero;
                var high = Vector128<int>.Zero;
                for (var t = 0; t < 7; t++)
                {
                    var line = intermediate.Slice(((r + t) * w) + c, VectorWidth);
                    var tap = Vector128.Create(vfilter[t]);
                    low += Vector128.Create(line) * tap;
                    high += Vector128.Create(line[4..]) * tap;
                }

                low = Vector128.Min(Vector128.Max((low + round1) >> interRound1, Vector128<int>.Zero), max1);
                high = Vector128.Min(Vector128.Max((high + round1) >> interRound1, Vector128<int>.Zero), max1);
                Vector128.Narrow(low.AsUInt32(), high.AsUInt32()).CopyTo(row[c..]);
            }

            for (var c = vectorEnd; c < w; c++)
            {
                var s = 0;
                for (var t = 0; t < 7; t++)
                {
                    s += vfilter[t] * intermediate[((r + t) * w) + c];
                }

                row[c] = (ushort)Math.Clamp((s + (1 << (interRound1 - 1))) >> interRound1, 0, maxSample);
            }
        }
    }

    private static void ApplySelfGuidedVector(ReadOnlySpan<ushort> source, int sourceStride, int sourceOffset, Span<ushort> destination, int destinationStride, int w, int h, ReadOnlySpan<sbyte> unit, int bitDepth, Span<int> scratch)
    {
        int set = unit[7];
        var boxLength = (h + 2) * (w + 2);
        var a = scratch[..boxLength];
        var b = scratch.Slice(boxLength, boxLength);
        var flt0 = scratch.Slice(2 * (MaxBlockHeight + 2) * (MaxBlockWidth + 2), w * h);
        var flt1 = scratch.Slice((2 * (MaxBlockHeight + 2) * (MaxBlockWidth + 2)) + (MaxBlockHeight * MaxBlockWidth), w * h);
        int r0 = Av1Tables.SgrParams[set * 4];
        int r1 = Av1Tables.SgrParams[(set * 4) + 2];
        if (r0 is not 0)
            BoxFilterVector(source, sourceStride, sourceOffset, w, h, set, pass: 0, bitDepth, a, b, flt0);

        if (r1 is not 0)
            BoxFilterVector(source, sourceStride, sourceOffset, w, h, set, pass: 1, bitDepth, a, b, flt1);

        int w0 = unit[8];
        int w1 = unit[9];
        var w2 = (1 << Av1Constants.SgrprojPrjBits) - w0 - w1;
        var maxSample = (1 << bitDepth) - 1;
        const int Shift = Av1Constants.SgrprojRstBits + Av1Constants.SgrprojPrjBits;
        var vectorEnd = w - (w % VectorWidth);
        var weight0 = Vector128.Create(w0);
        var weight1 = Vector128.Create(w1);
        var weight2 = Vector128.Create(w2);
        var round = Vector128.Create(1 << (Shift - 1));
        var max = Vector128.Create(maxSample);
        for (var i = 0; i < h; i++)
        {
            var samples = source.Slice(sourceOffset + (i * sourceStride), w);
            var row = destination.Slice(i * destinationStride, w);
            for (var j = 0; j < vectorEnd; j += VectorWidth)
            {
                var input = Vector128.Create(samples.Slice(j, VectorWidth));
                var index = (i * w) + j;
                var low = Combine(Vector128.WidenLower(input).AsInt32(), r0 is not 0 ? flt0.Slice(index, 4) : default, r1 is not 0 ? flt1.Slice(index, 4) : default, weight0, weight1, weight2, round, max);
                var high = Combine(Vector128.WidenUpper(input).AsInt32(), r0 is not 0 ? flt0.Slice(index + 4, 4) : default, r1 is not 0 ? flt1.Slice(index + 4, 4) : default, weight0, weight1, weight2, round, max);
                Vector128.Narrow(low.AsUInt32(), high.AsUInt32()).CopyTo(row[j..]);
            }

            for (var j = vectorEnd; j < w; j++)
            {
                var u = samples[j] << Av1Constants.SgrprojRstBits;
                var v = w1 * u;
                v += w0 * (r0 is not 0 ? flt0[(i * w) + j] : u);
                v += w2 * (r1 is not 0 ? flt1[(i * w) + j] : u);
                row[j] = (ushort)Math.Clamp((v + (1 << (Shift - 1))) >> Shift, 0, maxSample);
            }
        }
    }

    // The projection of section 7.17.2 for 4 samples: the filtered values of a pass that is not used are empty (the sample)
    private static Vector128<int> Combine(Vector128<int> sample, ReadOnlySpan<int> filtered0, ReadOnlySpan<int> filtered1, Vector128<int> weight0, Vector128<int> weight1, Vector128<int> weight2, Vector128<int> round, Vector128<int> max)
    {
        const int Shift = Av1Constants.SgrprojRstBits + Av1Constants.SgrprojPrjBits;
        var u = sample << Av1Constants.SgrprojRstBits;
        var v = weight1 * u;
        v += weight0 * (filtered0.IsEmpty ? u : Vector128.Create(filtered0));
        v += weight2 * (filtered1.IsEmpty ? u : Vector128.Create(filtered1));
        return Vector128.Min(Vector128.Max((v + round) >> Shift, Vector128<int>.Zero), max);
    }

    // The box filter process of BoxFilterScalar: the column sums are added 8 columns at a time, a2 comes from a table, and the
    // weights of the 3x3 neighborhoods are applied to 8 samples at a time
    private static void BoxFilterVector(ReadOnlySpan<ushort> source, int sourceStride, int sourceOffset, int w, int h, int set, int pass, int bitDepth, Span<int> a, Span<int> b, Span<int> output)
    {
        int r = Av1Tables.SgrParams[(set * 4) + (pass * 2)];
        int eps = Av1Tables.SgrParams[(set * 4) + (pass * 2) + 1];
        var n = ((2 * r) + 1) * ((2 * r) + 1);
        var n2e = n * n * eps;
        var s = ((1 << Av1Constants.SgrprojMtableBits) + (n2e / 2)) / n2e;
        var oneOverN = ((1 << Av1Constants.SgrprojRecipBits) + (n / 2)) / n;
        var boxStride = w + 2;
        var depthShift = bitDepth - 8;
        var diameter = (2 * r) + 1;
        var columnCount = w + 2 + (2 * r);
        Span<int> columnSums = stackalloc int[MaxBlockWidth + 2 + 4];
        Span<int> columnSquares = stackalloc int[MaxBlockWidth + 2 + 4];
        columnSums = columnSums[..columnCount];
        columnSquares = columnSquares[..columnCount];
        var columnVectorEnd = columnCount - (columnCount % VectorWidth);
        for (var i = -1; i < h + 1; i++)
        {
            // The first pass only uses the odd rows of A and B (the other rows have a weight of zero)
            if (pass is 0 && (i & 1) is 0)
                continue;

            for (var dy = -r; dy <= r; dy++)
            {
                // The first row of the box sets the sums, the next ones add to them
                var row = source.Slice(sourceOffset + ((i + dy) * sourceStride) - 1 - r, columnCount);
                var first = dy == -r;
                for (var k = 0; k < columnVectorEnd; k += VectorWidth)
                {
                    var samples = Vector128.Create(row.Slice(k, VectorWidth));
                    var low = Vector128.WidenLower(samples).AsInt32();
                    var high = Vector128.WidenUpper(samples).AsInt32();
                    var sums = columnSums.Slice(k, VectorWidth);
                    var squares = columnSquares.Slice(k, VectorWidth);
                    if (first)
                    {
                        low.CopyTo(sums);
                        high.CopyTo(sums[4..]);
                        (low * low).CopyTo(squares);
                        (high * high).CopyTo(squares[4..]);
                    }
                    else
                    {
                        (Vector128.Create(sums) + low).CopyTo(sums);
                        (Vector128.Create(sums[4..]) + high).CopyTo(sums[4..]);
                        (Vector128.Create(squares) + (low * low)).CopyTo(squares);
                        (Vector128.Create(squares[4..]) + (high * high)).CopyTo(squares[4..]);
                    }
                }

                for (var k = columnVectorEnd; k < columnCount; k++)
                {
                    int c = row[k];
                    columnSums[k] = first ? c : columnSums[k] + c;
                    columnSquares[k] = first ? c * c : columnSquares[k] + (c * c);
                }
            }

            ComputeBoxes(columnSums, columnSquares, diameter, n, s, oneOverN, depthShift, a.Slice((i + 1) * boxStride, boxStride), b.Slice((i + 1) * boxStride, boxStride));
        }

        // The weighted sums of section 7.17.3 over the 3x3 neighborhood of a sample, whose rows are the rows i, i + 1 and i + 2
        // of A and B (the box rows start at -1). The first pass weights its odd rows only, 6 in the middle column and 5 on its
        // sides, and normalizes by 2^4 on an odd row (one weighted row) and 2^5 on an even one (two); the second pass weights the
        // middle row and column 4 and the corners 3, and normalizes by 2^5.
        var vectorEnd = w - (w % VectorWidth);
        for (var i = 0; i < h; i++)
        {
            var shift = pass is 0 && (i & 1) is not 0 ? 4 : 5;
            var bits = Av1Constants.SgrprojSgrBits + shift - Av1Constants.SgrprojRstBits;
            var samples = source.Slice(sourceOffset + (i * sourceStride), w);
            var outputRow = output.Slice(i * w, w);
            var mode = pass is not 0 ? NeighborhoodMode.Full : (i & 1) is not 0 ? NeighborhoodMode.Middle : NeighborhoodMode.TopAndBottom;
            FilterNeighborhoods(a.Slice(i * boxStride, 3 * boxStride), b.Slice(i * boxStride, 3 * boxStride), boxStride, samples[..vectorEnd], outputRow, mode, bits);

            for (var j = vectorEnd; j < w; j++)
            {
                var sumA = 0;
                var sumB = 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var weight = GetWeight(pass, i, dy, dx);
                        var index = ((i + dy + 1) * boxStride) + j + dx + 1;
                        sumA += weight * a[index];
                        sumB += weight * b[index];
                    }
                }

                var v = (sumA * samples[j]) + sumB;
                outputRow[j] = (v + (1 << (bits - 1))) >> bits;
            }
        }
    }

    // A and B of a row of boxes (section 7.17.3) from the sums of the columns of the row, 4 boxes at a time in 32-bit lanes:
    // the box m (column m - 1 of the block) is the sum of the columns m to m + diameter - 1. The 64-bit arithmetic of the scalar
    // reference fits these lanes for samples of up to 12 bits:
    // - a sum of the squares of 25 samples is at most 25 * 4095^2 < 2^29, so aa < 2^21, aa * n < 2^26 and d * d < 2^26;
    // - z only matters up to 255, and p is limited to the smallest value whose z is 255, which keeps p * s below 255 * 2^20;
    // - b2 = (256 - a2) * oneOverN * sum, where a2 >= 1, sum <= 4095 * n and oneOverN * n is 164 * 25 = 4100 or 455 * 9 = 4095,
    //   is at most 255 * 4100 * 4095 = 4,281,322,500: with its rounding term, it is below 2^32 and is shifted as an unsigned value.
    private static void ComputeBoxes(ReadOnlySpan<int> columnSums, ReadOnlySpan<int> columnSquares, int diameter, int n, int s, int oneOverN, int depthShift, Span<int> aRow, Span<int> bRow)
    {
        var count = aRow.Length;
        var squareShift = 2 * depthShift;
        var squareRound = Vector128.Create(squareShift is 0 ? 0 : 1 << (squareShift - 1));
        var sumRound = Vector128.Create(depthShift is 0 ? 0 : 1 << (depthShift - 1));
        const int ZRound = 1 << (Av1Constants.SgrprojMtableBits - 1);
        var pLimit = Vector128.Create(((255 << Av1Constants.SgrprojMtableBits) - ZRound + s - 1) / s);
        var bRound = Vector128.Create(1 << (Av1Constants.SgrprojRecipBits - 1));
        var maxA2 = Vector128.Create(1 << Av1Constants.SgrprojSgrBits);
        for (var start = 0; start < count; start += 4)
        {
            // When the count is not a multiple of 4, the last boxes overlap the previous ones, which get the same values again
            var m = Math.Min(start, count - 4);
            var sumSquares = Vector128.Create(columnSquares.Slice(m, 4));
            var sum = Vector128.Create(columnSums.Slice(m, 4));
            for (var k = 1; k < diameter; k++)
            {
                sumSquares += Vector128.Create(columnSquares.Slice(m + k, 4));
                sum += Vector128.Create(columnSums.Slice(m + k, 4));
            }

            var aa = (sumSquares + squareRound) >> squareShift;
            var d = (sum + sumRound) >> depthShift;
            var p = Vector128.Min(Vector128.Max((aa * n) - (d * d), Vector128<int>.Zero), pLimit);
            var a2 = GetA2(((p * s) + Vector128.Create(ZRound)) >> Av1Constants.SgrprojMtableBits);
            var b2 = (maxA2 - a2) * oneOverN * sum;
            a2.CopyTo(aRow[m..]);
            ((b2 + bRound) >>> Av1Constants.SgrprojRecipBits).CopyTo(bRow[m..]);
        }
    }

    /// <summary>
    /// a2 of the box filter process (section 7.17.3) for values of z from 0 to 255: 1 for 0, 256 for 255, and otherwise
    /// ((z &lt;&lt; 8) + z / 2) / (z + 1), computed in single precision: the dividend is below 2^16 and the divisor at most 255,
    /// so the rounded quotient is within 2^-16 of the exact one, which is at least 1/255 below the next integer, and its
    /// truncation is the integer quotient.
    /// </summary>
    internal static Vector128<int> GetA2(Vector128<int> z)
    {
        var dividend = Vector128.ConvertToSingle((z << Av1Constants.SgrprojSgrBits) + (z >> 1));
        var quotient = Vector128.ConvertToInt32(dividend / Vector128.ConvertToSingle(z + Vector128<int>.One));
        return Vector128.Max(quotient, Vector128<int>.One) - Vector128.Equals(z, Vector128.Create(255));
    }

    // The filtered values of the samples of a row (a multiple of 8) from the weighted sums of their 3x3 neighborhoods in A and
    // B, whose rows are the rows 0 (above the sample), 1 and 2 of a and b: the first pass weights the columns 5, 6, 5 of the
    // middle row (odd rows) or of the rows above and below (even rows), the second pass weights the corners 3 and the others 4
    private static void FilterNeighborhoods(ReadOnlySpan<int> a, ReadOnlySpan<int> b, int stride, ReadOnlySpan<ushort> samples, Span<int> output, NeighborhoodMode mode, int bits)
    {
        // Every load below reads the columns j to j + 5 of the 3 rows, and every store the samples j to j + 7
        var count = samples.Length;
        if (count % VectorWidth is not 0 || stride < count + 2 || a.Length < 3 * stride || b.Length < 3 * stride || output.Length < count)
            throw new ArgumentOutOfRangeException(nameof(samples));

        ref var aRow = ref unsafe(MemoryMarshal.GetReference(a));
        ref var bRow = ref unsafe(MemoryMarshal.GetReference(b));
        ref var input = ref unsafe(MemoryMarshal.GetReference(samples));
        ref var destination = ref unsafe(MemoryMarshal.GetReference(output));
        var round = Vector128.Create(1 << (bits - 1));
        for (var j = 0; j < count; j += VectorWidth)
        {
            var values = unsafe(Vector128.LoadUnsafe(ref input, (nuint)j));
            for (var half = 0; half < VectorWidth; half += 4)
            {
                var index = (nuint)(j + half);
                var sample = half is 0 ? Vector128.WidenLower(values).AsInt32() : Vector128.WidenUpper(values).AsInt32();
                var sumA = WeighNeighborhood(ref aRow, index, (nuint)stride, mode);
                var sumB = WeighNeighborhood(ref bRow, index, (nuint)stride, mode);
                unsafe { (((sumA * sample) + sumB + round) >> bits).StoreUnsafe(ref destination, index); }
            }
        }
    }

    // The weighted sum of the 3x3 neighborhoods of 4 samples, whose first neighbor is the column index of the row above
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> WeighNeighborhood(ref int values, nuint index, nuint stride, NeighborhoodMode mode)
    {
        if (mode is NeighborhoodMode.Middle)
        {
            var left = unsafe(Vector128.LoadUnsafe(ref values, stride + index));
            var center = unsafe(Vector128.LoadUnsafe(ref values, stride + index + 1));
            var right = unsafe(Vector128.LoadUnsafe(ref values, stride + index + 2));
            return ((left + right) * 5) + (center * 6);
        }

        // The rows above and below are weighted alike: their sums are weighted once
        var outerLeft = unsafe(Vector128.LoadUnsafe(ref values, index) + Vector128.LoadUnsafe(ref values, (2 * stride) + index));
        var outerCenter = unsafe(Vector128.LoadUnsafe(ref values, index + 1) + Vector128.LoadUnsafe(ref values, (2 * stride) + index + 1));
        var outerRight = unsafe(Vector128.LoadUnsafe(ref values, index + 2) + Vector128.LoadUnsafe(ref values, (2 * stride) + index + 2));
        if (mode is NeighborhoodMode.TopAndBottom)
            return ((outerLeft + outerRight) * 5) + (outerCenter * 6);

        var middle = unsafe(Vector128.LoadUnsafe(ref values, stride + index) + Vector128.LoadUnsafe(ref values, stride + index + 1) + Vector128.LoadUnsafe(ref values, stride + index + 2));
        return ((outerLeft + outerRight) * 3) + ((outerCenter + middle) * 4);
    }

    // The rows of the neighborhood of a sample that have a weight in the box filter process
    private enum NeighborhoodMode
    {
        Middle,
        TopAndBottom,
        Full,
    }

    // The weight of the neighbor (dy, dx) of the sample of row i in the box filter process (section 7.17.3)
    private static int GetWeight(int pass, int i, int dy, int dx)
    {
        if (pass is 0)
            return ((i + dy) & 1) is not 0 ? (dx is 0 ? 6 : 5) : 0;

        return dx is 0 || dy is 0 ? 4 : 3;
    }

    private static long Round2(long value, int bits) => bits is 0 ? value : (value + (1L << (bits - 1))) >> bits;
}
