using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The intra sample prediction of a transform block from its neighbouring samples (Rec. ITU-T H.265, clause 8.4.4.2 "Intra
/// sample prediction").
/// </summary>
/// <remarks>
/// The <c>nTbS * 4 + 1</c> neighbouring samples <c>p[ x ][ y ]</c> are one list, in the order of the substitution process:
/// the left column from the bottom to the top, <c>p[ -1 ][ nTbS * 2 - 1 ]</c> to <c>p[ -1 ][ 0 ]</c>, the corner
/// <c>p[ -1 ][ -1 ]</c>, then the row above from the left to the right, <c>p[ 0 ][ -1 ]</c> to
/// <c>p[ nTbS * 2 - 1 ][ -1 ]</c>.
/// </remarks>
internal static class HevcIntraPredictor
{
    /// <summary>The largest number of neighbouring samples of a block: those of a block of 32 samples.</summary>
    public const int MaxNeighbourCount = (32 * 4) + 1;

    /// <summary>
    /// Substitutes the samples that are not available for intra prediction (clause 8.4.4.2.2 "Reference sample
    /// substitution process for intra sample prediction").
    /// </summary>
    /// <param name="p">The neighbouring samples.</param>
    /// <param name="available">Whether each sample is marked as available for intra prediction.</param>
    /// <param name="bitDepth">The bit depth of the samples.</param>
    /// <returns><see langword="true"/> when a sample was substituted.</returns>
    public static bool Substitute(Span<ushort> p, ReadOnlySpan<bool> available, int bitDepth)
    {
        var first = available.IndexOf(true);
        if (first < 0)
        {
            p.Fill((ushort)(1 << (bitDepth - 1)));
            return true;
        }

        var substituted = first > 0 || available.Contains(false);
        if (!substituted)
            return false;

        // 1. The first sample of the search order takes the value of the first available one
        if (first > 0)
        {
            p[0] = p[first];
        }

        // 2. and 3. A sample that is not available takes the value of the one before it in the search order
        for (var i = 1; i < p.Length; i++)
        {
            if (!available[i])
            {
                p[i] = p[i - 1];
            }
        }

        return true;
    }

    /// <summary>
    /// Gets <c>filterFlag</c> of the filtering process of neighbouring samples (clause 8.4.4.2.3): whether the samples are
    /// filtered for a prediction mode and a block size.
    /// </summary>
    public static bool GetFilterFlag(int predModeIntra, int nTbS)
    {
        if (predModeIntra is HevcConstants.IntraDc || nTbS is 4)
            return false;

        // Table 8-4 - Specification of intraHorVerDistThres[ nTbS ]
        var intraHorVerDistThres = nTbS switch
        {
            8 => 7,
            16 => 1,
            _ => 0,
        };
        var minDistVerHor = Math.Min(Math.Abs(predModeIntra - 26), Math.Abs(predModeIntra - 10));
        return minDistVerHor > intraHorVerDistThres;
    }

    /// <summary>
    /// Filters the neighbouring samples (clause 8.4.4.2.3 "Filtering process of neighbouring samples"), when
    /// <see cref="GetFilterFlag"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="p">The neighbouring samples.</param>
    /// <param name="filtered">The filtered samples <c>pF</c>.</param>
    /// <param name="nTbS">The size of the transform block.</param>
    /// <param name="strongIntraSmoothing">Whether the bi-linear interpolation is considered: <c>strong_intra_smoothing_enabled_flag</c> is 1 and <c>cIdx</c> is 0.</param>
    /// <param name="bitDepth">The bit depth of the samples.</param>
    /// <returns><see langword="true"/> when <c>biIntFlag</c> is 1.</returns>
    public static bool Filter(ReadOnlySpan<ushort> p, Span<ushort> filtered, int nTbS, bool strongIntraSmoothing, int bitDepth)
    {
        var last = nTbS * 4;
        if (!Vector128.IsHardwareAccelerated || bitDepth > 13 || (strongIntraSmoothing && nTbS is 32))
            return FilterScalar(p, filtered, nTbS, strongIntraSmoothing, bitDepth);

        // Equations 8-41 to 8-45, 8 samples at a time: 4 * ( 2^13 - 1 ) + 2 fits in 16 bits
        p = p[..(last + 1)];
        filtered[0] = p[0];
        filtered[last] = p[last];
        var two = Vector128.Create((ushort)2);
        var i = 1;
        for (; i + 9 <= last + 1; i += 8)
        {
            var center = Vector128.Create(p[i..]);
            ((Vector128.Create(p[(i - 1)..]) + center + center + Vector128.Create(p[(i + 1)..]) + two) >>> 2).CopyTo(filtered[i..]);
        }

        for (; i < last; i++)
        {
            filtered[i] = (ushort)((p[i - 1] + (2 * p[i]) + p[i + 1] + 2) >> 2);
        }

        return false;
    }

    /// <summary>The filtering of <see cref="Filter"/>, one sample at a time: the reference of the vector path.</summary>
    internal static bool FilterScalar(ReadOnlySpan<ushort> p, Span<ushort> filtered, int nTbS, bool strongIntraSmoothing, int bitDepth)
    {
        var corner = nTbS * 2;
        var last = nTbS * 4;
        if (strongIntraSmoothing && nTbS is 32)
        {
            // p[ -1 ][ nTbS * 2 - 1 ] is the first sample of the list, p[ nTbS * 2 - 1 ][ -1 ] the last one
            var threshold = 1 << (bitDepth - 5);
            if (Math.Abs(p[corner] + p[last] - (2 * p[corner + nTbS])) < threshold
                && Math.Abs(p[corner] + p[0] - (2 * p[corner - nTbS])) < threshold)
            {
                // Equations 8-36 to 8-40
                filtered[corner] = p[corner];
                filtered[0] = p[0];
                filtered[last] = p[last];
                for (var i = 0; i <= 62; i++)
                {
                    filtered[corner - 1 - i] = (ushort)((((63 - i) * p[corner]) + ((i + 1) * p[0]) + 32) >> 6);
                    filtered[corner + 1 + i] = (ushort)((((63 - i) * p[corner]) + ((i + 1) * p[last]) + 32) >> 6);
                }

                return true;
            }
        }

        // Equations 8-41 to 8-45: the neighbours of a sample of the list are its neighbours in the picture
        filtered[0] = p[0];
        filtered[last] = p[last];
        for (var i = 1; i < last; i++)
        {
            filtered[i] = (ushort)((p[i - 1] + (2 * p[i]) + p[i + 1] + 2) >> 2);
        }

        return false;
    }

    /// <summary>Predicts a block with the mode <c>INTRA_PLANAR</c> (clause 8.4.4.2.4).</summary>
    /// <param name="p">The neighbouring samples.</param>
    /// <param name="destination">The samples of the plane, from the first sample of the block.</param>
    /// <param name="stride">The number of samples of a row of the plane.</param>
    /// <param name="nTbS">The size of the transform block.</param>
    /// <param name="bitDepth">The bit depth of the samples.</param>
    public static void PredictPlanar(ReadOnlySpan<ushort> p, Span<ushort> destination, int stride, int nTbS, int bitDepth)
    {
        if (Vector128.IsHardwareAccelerated && nTbS is 4 && bitDepth <= 12)
        {
            PredictPlanar4x4(p, destination, stride);
            return;
        }

        if (!Vector128.IsHardwareAccelerated || nTbS < 8 || bitDepth > 10)
        {
            PredictPlanarScalar(p, destination, stride, nTbS);
            return;
        }

        // Equation 8-46, 8 columns at a time: each pair of products is at most nTbS * ( 2^10 - 1 ), and their sum with the
        // rounding at most 2 * 32 * 1023 + 32 = 65504, which fits in 16 bits. The terms that do not depend on the sample on the
        // left move by p[ -1 ][ nTbS ] - p[ x ][ -1 ] from a row to the next one
        var corner = nTbS * 2;
        var shift = int.Log2(nTbS) + 1;
        var topRight = Vector128.Create(p[corner + 1 + nTbS]);
        var bottomLeft = Vector128.Create(p[corner - 1 - nTbS]);
        var top = p.Slice(corner + 1, nTbS);
        var left = p.Slice(corner - nTbS, nTbS);
        destination = destination[..(((nTbS - 1) * stride) + nTbS)];
        for (var x = 0; x < nTbS; x += 8)
        {
            var above = Vector128.Create(top[x..]);
            var right = Vector128.Create((ushort)1, 2, 3, 4, 5, 6, 7, 8) + Vector128.Create((ushort)x);
            var weight = Vector128.Create((ushort)nTbS) - right;
            var sum = (right * topRight) + (above * (ushort)(nTbS - 1)) + bottomLeft + Vector128.Create((ushort)nTbS);
            var step = bottomLeft - above;
            var position = x;
            for (var y = nTbS - 1; y >= 0; y--)
            {
                ((sum + (weight * left[y])) >>> shift).CopyTo(destination[position..]);
                sum += step;
                position += stride;
            }
        }
    }

    // Equation 8-46 for a 4x4 block, two rows per vector: the weights of each pair of products sum to 4, so that the sum with
    // the rounding is at most 2 * 4 * ( 2^12 - 1 ) + 4 = 32764, which fits in 16 bits
    private static void PredictPlanar4x4(ReadOnlySpan<ushort> p, Span<ushort> destination, int stride)
    {
        const int Corner = 8;
        var topRight = Vector128.Create(p[Corner + 5]);
        var bottomLeft = Vector128.Create(p[Corner - 5]);
        var top = Vector64.Create(p.Slice(Corner + 1, 4));
        var tops = Vector128.Create(top, top);
        var right = Vector128.Create((ushort)1, 2, 3, 4, 1, 2, 3, 4);
        var left = Vector128.Create((ushort)4) - right;
        var rounding = Vector128.Create((ushort)4);
        for (var y = 0; y < 4; y += 2)
        {
            var leftSamples = Vector128.Create(Vector64.Create(p[Corner - 1 - y]), Vector64.Create(p[Corner - 2 - y]));
            var vertical = Vector128.Create(Vector64.Create((ushort)(3 - y)), Vector64.Create((ushort)(2 - y)));
            var bottom = Vector128.Create(Vector64.Create((ushort)(y + 1)), Vector64.Create((ushort)(y + 2)));
            var sum = (left * leftSamples) + (right * topRight) + (vertical * tops) + (bottom * bottomLeft) + rounding;
            var rows = sum >>> 3;
            rows.GetLower().CopyTo(destination.Slice(y * stride, 4));
            rows.GetUpper().CopyTo(destination.Slice((y + 1) * stride, 4));
        }
    }

    /// <summary>The prediction of <see cref="PredictPlanar"/>, one sample at a time: the reference of the vector path.</summary>
    internal static void PredictPlanarScalar(ReadOnlySpan<ushort> p, Span<ushort> destination, int stride, int nTbS)
    {
        var corner = nTbS * 2;
        var shift = int.Log2(nTbS) + 1;
        int topRight = p[corner + 1 + nTbS];
        int bottomLeft = p[corner - 1 - nTbS];
        for (var y = 0; y < nTbS; y++)
        {
            var row = destination.Slice(y * stride, nTbS);
            int left = p[corner - 1 - y];
            for (var x = 0; x < nTbS; x++)
            {
                // Equation 8-46
                row[x] = (ushort)((((nTbS - 1 - x) * left) + ((x + 1) * topRight) + ((nTbS - 1 - y) * p[corner + 1 + x]) + ((y + 1) * bottomLeft) + nTbS) >> shift);
            }
        }
    }

    /// <summary>Predicts a block with the mode <c>INTRA_DC</c> (clause 8.4.4.2.5).</summary>
    /// <param name="p">The neighbouring samples.</param>
    /// <param name="destination">The samples of the plane, from the first sample of the block.</param>
    /// <param name="stride">The number of samples of a row of the plane.</param>
    /// <param name="nTbS">The size of the transform block.</param>
    /// <param name="edgeFilter">Whether the first row and the first column are filtered: <c>cIdx</c> is 0 and <c>nTbS</c> is less than 32.</param>
    public static void PredictDc(ReadOnlySpan<ushort> p, Span<ushort> destination, int stride, int nTbS, bool edgeFilter)
    {
        var corner = nTbS * 2;

        // Equation 8-47
        var sum = nTbS + Sum(p.Slice(corner - nTbS, nTbS)) + Sum(p.Slice(corner + 1, nTbS));
        var dcVal = sum >> (int.Log2(nTbS) + 1);
        var values = Vector128.Create((ushort)dcVal);
        for (var y = 0; y < nTbS; y++)
        {
            FillRow(destination.Slice(y * stride, nTbS), values);
        }

        if (!edgeFilter)
            return;

        // Equations 8-48 to 8-50
        destination[0] = (ushort)((p[corner - 1] + (2 * dcVal) + p[corner + 1] + 2) >> 2);
        for (var x = 1; x < nTbS; x++)
        {
            destination[x] = (ushort)((p[corner + 1 + x] + (3 * dcVal) + 2) >> 2);
        }

        for (var y = 1; y < nTbS; y++)
        {
            destination[y * stride] = (ushort)((p[corner - 1 - y] + (3 * dcVal) + 2) >> 2);
        }
    }

    // The sum of 4, 8, 16 or 32 samples
    private static int Sum(ReadOnlySpan<ushort> samples)
    {
        if (samples.Length is 4)
            return samples[0] + samples[1] + samples[2] + samples[3];

        var sum = Vector128<uint>.Zero;
        while (samples.Length >= 8)
        {
            var (low, high) = Vector128.Widen(Vector128.Create(samples));
            sum += low + high;
            samples = samples[8..];
        }

        return (int)Vector128.Sum(sum);
    }

    // Sets a row of 4, 8, 16 or 32 samples: a call to Span.Fill costs more than the stores
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FillRow(Span<ushort> row, Vector128<ushort> values)
    {
        if (row.Length is 4)
        {
            values.GetLower().CopyTo(row);
            return;
        }

        while (row.Length >= 8)
        {
            values.CopyTo(row);
            row = row[8..];
        }
    }

    // Copies a row of 4, 8, 16 or 32 samples, as FillRow
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyRow(ReadOnlySpan<ushort> source, Span<ushort> row)
    {
        if (row.Length is 4)
        {
            Vector64.Create(source).CopyTo(row);
            return;
        }

        while (row.Length >= 8)
        {
            Vector128.Create(source).CopyTo(row);
            source = source[8..];
            row = row[8..];
        }
    }

    /// <summary>
    /// Predicts a block with a mode in the range <c>INTRA_ANGULAR2</c> to <c>INTRA_ANGULAR34</c> (clause 8.4.4.2.6).
    /// </summary>
    /// <param name="p">The neighbouring samples.</param>
    /// <param name="destination">The samples of the plane, from the first sample of the block.</param>
    /// <param name="stride">The number of samples of a row of the plane.</param>
    /// <param name="nTbS">The size of the transform block.</param>
    /// <param name="predModeIntra">The prediction mode.</param>
    /// <param name="edgeFilter">Whether the first column of the vertical mode and the first row of the horizontal mode are filtered: <c>cIdx</c> is 0, <c>nTbS</c> is less than 32 and <c>disableIntraBoundaryFilter</c> is 0.</param>
    /// <param name="bitDepth">The bit depth of the samples.</param>
    [SkipLocalsInit]
    public static void PredictAngular(ReadOnlySpan<ushort> p, Span<ushort> destination, int stride, int nTbS, int predModeIntra, bool edgeFilter, int bitDepth)
    {
        if (!Vector128.IsHardwareAccelerated || bitDepth > 11 || (nTbS is 4 ? !HevcSimd.IsSupported : nTbS < 8))
        {
            PredictAngularScalar(p, destination, stride, nTbS, predModeIntra, edgeFilter, bitDepth);
            return;
        }

        var corner = nTbS * 2;
        int intraPredAngle = HevcIntraTables.IntraPredAngle[predModeIntra];
        var vertical = predModeIntra >= 18;
        if (intraPredAngle is 0)
        {
            // Equations 8-59 and 8-67 without projection: each row is the row above the block, or its sample on the left
            for (var y = 0; y < nTbS; y++)
            {
                var row = destination.Slice(y * stride, nTbS);
                if (vertical)
                {
                    CopyRow(p.Slice(corner + 1, nTbS), row);
                }
                else
                {
                    FillRow(row, Vector128.Create(p[corner - 1 - y]));
                }
            }

            if (edgeFilter)
            {
                FilterEdge(p, destination, stride, nTbS, vertical, (1 << bitDepth) - 1);
            }

            return;
        }

        // ref[ x ] for x in the range -nTbS to 2 * nTbS, as in PredictAngularScalar: the elements that the interpolation
        // reads are written before, and the last element of the buffer is never read
        Span<ushort> buffer = unsafe(stackalloc ushort[(3 * 32) + 2]);
        var reference = buffer[..((3 * nTbS) + 2)];
        var mainStep = vertical ? 1 : -1;

        // Equations 8-53 and 8-61, and 8-55 and 8-63 for an angle that is not negative: the samples above, or the samples
        // on the left in reverse order
        var mainCount = (intraPredAngle < 0 ? nTbS : 2 * nTbS) + 1;
        var main = reference.Slice(nTbS, mainCount);
        if (vertical)
        {
            // The first element, then a multiple of 4
            main[0] = p[corner];
            CopyRow(p.Slice(corner + 1, nTbS), main.Slice(1, nTbS));
            if (intraPredAngle > 0)
            {
                CopyRow(p.Slice(corner + 1 + nTbS, nTbS), main.Slice(1 + nTbS, nTbS));
            }
        }
        else
        {
            ReverseCopy(p.Slice(corner - mainCount + 1, mainCount), main);
        }

        if (intraPredAngle < 0)
        {
            var lastIndex = (nTbS * intraPredAngle) >> 5;
            if (lastIndex < -1)
            {
                // Equations 8-54 and 8-62: the samples of the other side, projected on the main reference
                int invAngle = HevcIntraTables.InvAngle[predModeIntra - 11];
                for (var x = lastIndex; x <= -1; x++)
                {
                    reference[nTbS + x] = p[corner - (mainStep * (((x * invAngle) + 128) >> 8))];
                }
            }
        }

        if (nTbS is 4)
        {
            Interpolate4x4(reference, intraPredAngle, vertical, destination, stride);
        }
        else
        {
            // Equations 8-56 to 8-59 and 8-64 to 8-67: the rows of a vertical mode, or the columns of a horizontal mode, which
            // are rows of the transposed block, 8 samples at a time. 32 * ( 2^11 - 1 ) + 16 fits in 16 bits
            Span<ushort> transposed = unsafe(stackalloc ushort[vertical ? 0 : nTbS * nTbS]);
            var round = Vector128.Create((ushort)16);
            for (var y = 0; y < nTbS; y++)
            {
                var iIdx = ((y + 1) * intraPredAngle) >> 5;
                var iFact = ((y + 1) * intraPredAngle) & 31;
                var row = vertical ? destination.Slice(y * stride, nTbS) : transposed.Slice(y * nTbS, nTbS);
                var source = reference.Slice(nTbS + iIdx + 1, nTbS + 1);
                if (iFact is 0)
                {
                    source[..nTbS].CopyTo(row);
                    continue;
                }

                var weight = Vector128.Create((ushort)iFact);
                var otherWeight = Vector128.Create((ushort)(32 - iFact));
                for (var x = 0; x < nTbS; x += 8)
                {
                    (((otherWeight * Vector128.Create(source[x..])) + (weight * Vector128.Create(source[(x + 1)..])) + round) >>> 5).CopyTo(row[x..]);
                }
            }

            if (!vertical)
            {
                Transpose(transposed, destination, stride, nTbS);
            }
        }
    }

    // Copies samples in the reverse order: 1 more than a multiple of 4
    private static void ReverseCopy(ReadOnlySpan<ushort> source, Span<ushort> destination)
    {
        destination = destination[..source.Length];
        destination[0] = source[^1];
        var x = 1;
        for (; x + 8 <= destination.Length; x += 8)
        {
            Vector128.Shuffle(Vector128.Create(source[(source.Length - x - 8)..]), Vector128.Create((ushort)7, 6, 5, 4, 3, 2, 1, 0)).CopyTo(destination[x..]);
        }

        for (; x < destination.Length; x++)
        {
            destination[x] = source[source.Length - 1 - x];
        }
    }

    // The first column of the vertical mode (Equation 8-60), or the first row of the horizontal mode (Equation 8-68)
    private static void FilterEdge(ReadOnlySpan<ushort> p, Span<ushort> destination, int stride, int nTbS, bool vertical, int maxValue)
    {
        var corner = nTbS * 2;
        if (vertical)
        {
            for (var y = 0; y < nTbS; y++)
            {
                destination[y * stride] = (ushort)Math.Clamp(p[corner + 1] + ((p[corner - 1 - y] - p[corner]) >> 1), 0, maxValue);
            }

            return;
        }

        for (var x = 0; x < nTbS; x++)
        {
            destination[x] = (ushort)Math.Clamp(p[corner - 1] + ((p[corner + 1 + x] - p[corner]) >> 1), 0, maxValue);
        }
    }

    // Equations 8-56 to 8-59 and 8-64 to 8-67 for a 4x4 block, two rows (or two columns of a horizontal mode, which are
    // transposed) per vector: ref[ x ] is reference[ 4 + x ]. A weight of 0 copies the samples
    private static void Interpolate4x4(ReadOnlySpan<ushort> reference, int intraPredAngle, bool vertical, Span<ushort> destination, int stride)
    {
        var rows01 = Interpolate2Rows(reference, intraPredAngle, 0).AsInt16();
        var rows23 = Interpolate2Rows(reference, intraPredAngle, 2).AsInt16();
        if (!vertical)
        {
            HevcSimd.Transpose4x4(ref rows01, ref rows23);
        }

        rows01.AsUInt16().GetLower().CopyTo(destination[..4]);
        rows01.AsUInt16().GetUpper().CopyTo(destination.Slice(stride, 4));
        rows23.AsUInt16().GetLower().CopyTo(destination.Slice(2 * stride, 4));
        rows23.AsUInt16().GetUpper().CopyTo(destination.Slice(3 * stride, 4));
    }

    // The rows y and y + 1 of Interpolate4x4: 32 * ( 2^11 - 1 ) + 16 fits in 16 bits
    private static Vector128<ushort> Interpolate2Rows(ReadOnlySpan<ushort> reference, int intraPredAngle, int y)
    {
        var position0 = (y + 1) * intraPredAngle;
        var position1 = (y + 2) * intraPredAngle;
        var source0 = reference.Slice(4 + (position0 >> 5) + 1, 5);
        var source1 = reference.Slice(4 + (position1 >> 5) + 1, 5);
        var first = Vector128.Create(Vector64.Create(source0), Vector64.Create(source1));
        var second = Vector128.Create(Vector64.Create(source0[1..]), Vector64.Create(source1[1..]));
        var weight = Vector128.Create(Vector64.Create((ushort)(position0 & 31)), Vector64.Create((ushort)(position1 & 31)));
        return (((Vector128.Create((ushort)32) - weight) * first) + (weight * second) + Vector128.Create((ushort)16)) >>> 5;
    }

    // Writes the transposed rows of nTbS samples (a multiple of 8) into the rows of the block, by blocks of 8x8 samples
    private static void Transpose(ReadOnlySpan<ushort> transposed, Span<ushort> destination, int stride, int nTbS)
    {
        if (!HevcSimd.IsSupported)
        {
            for (var y = 0; y < nTbS; y++)
            {
                var row = destination.Slice(y * stride, nTbS);
                for (var x = 0; x < nTbS; x++)
                {
                    row[x] = transposed[(x * nTbS) + y];
                }
            }

            return;
        }

        var source = unsafe(MemoryMarshal.Cast<ushort, short>(transposed));
        for (var x = 0; x < nTbS; x += 8)
        {
            for (var y = 0; y < nTbS; y += 8)
            {
                // The rows x to x + 7 of the transposed block, columns y to y + 7, are the columns x to x + 7 of the rows y to y + 7
                var first = (x * nTbS) + y;
                var r0 = Vector128.Create(source[first..]);
                var r1 = Vector128.Create(source[(first + nTbS)..]);
                var r2 = Vector128.Create(source[(first + (2 * nTbS))..]);
                var r3 = Vector128.Create(source[(first + (3 * nTbS))..]);
                var r4 = Vector128.Create(source[(first + (4 * nTbS))..]);
                var r5 = Vector128.Create(source[(first + (5 * nTbS))..]);
                var r6 = Vector128.Create(source[(first + (6 * nTbS))..]);
                var r7 = Vector128.Create(source[(first + (7 * nTbS))..]);
                HevcSimd.Transpose8x8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
                var output = destination[((y * stride) + x)..];
                r0.AsUInt16().CopyTo(output);
                r1.AsUInt16().CopyTo(output[stride..]);
                r2.AsUInt16().CopyTo(output[(2 * stride)..]);
                r3.AsUInt16().CopyTo(output[(3 * stride)..]);
                r4.AsUInt16().CopyTo(output[(4 * stride)..]);
                r5.AsUInt16().CopyTo(output[(5 * stride)..]);
                r6.AsUInt16().CopyTo(output[(6 * stride)..]);
                r7.AsUInt16().CopyTo(output[(7 * stride)..]);
            }
        }
    }

    /// <summary>The prediction of <see cref="PredictAngular"/>, one sample at a time: the reference of the vector path.</summary>
    internal static void PredictAngularScalar(ReadOnlySpan<ushort> p, Span<ushort> destination, int stride, int nTbS, int predModeIntra, bool edgeFilter, int bitDepth)
    {
        var corner = nTbS * 2;
        int intraPredAngle = HevcIntraTables.IntraPredAngle[predModeIntra];
        var vertical = predModeIntra >= 18;

        // ref[ x ] for x in the range -nTbS to 2 * nTbS: the element nTbS + x of the buffer. The main reference is the
        // row above for the modes 18 to 34 and the left column for the other ones; the list of the neighbouring samples
        // has the left column backwards.
        // One more element is never read: it ends the rows of nTbS + 1 values that the interpolation takes.
        Span<ushort> buffer = stackalloc ushort[(3 * 32) + 2];
        var reference = buffer[..((3 * nTbS) + 2)];
        var mainStep = vertical ? 1 : -1;
        for (var x = 0; x <= nTbS; x++)
        {
            // Equations 8-53 and 8-61
            reference[nTbS + x] = p[corner + (mainStep * x)];
        }

        if (intraPredAngle < 0)
        {
            var lastIndex = (nTbS * intraPredAngle) >> 5;
            if (lastIndex < -1)
            {
                // Equations 8-54 and 8-62: the samples of the other side, projected on the main reference
                int invAngle = HevcIntraTables.InvAngle[predModeIntra - 11];
                for (var x = lastIndex; x <= -1; x++)
                {
                    reference[nTbS + x] = p[corner - (mainStep * (((x * invAngle) + 128) >> 8))];
                }
            }
        }
        else
        {
            for (var x = nTbS + 1; x <= 2 * nTbS; x++)
            {
                // Equations 8-55 and 8-63
                reference[nTbS + x] = p[corner + (mainStep * x)];
            }
        }

        var maxValue = (1 << bitDepth) - 1;
        if (vertical)
        {
            for (var y = 0; y < nTbS; y++)
            {
                // Equations 8-56 to 8-59
                var iIdx = ((y + 1) * intraPredAngle) >> 5;
                var iFact = ((y + 1) * intraPredAngle) & 31;
                var row = destination.Slice(y * stride, nTbS);
                var source = reference.Slice(nTbS + iIdx + 1, nTbS + 1);
                if (iFact is not 0)
                {
                    for (var x = 0; x < nTbS; x++)
                    {
                        row[x] = (ushort)((((32 - iFact) * source[x]) + (iFact * source[x + 1]) + 16) >> 5);
                    }
                }
                else
                {
                    source[..nTbS].CopyTo(row);
                }
            }

            if (predModeIntra is HevcConstants.IntraAngular26 && edgeFilter)
            {
                // Equation 8-60
                for (var y = 0; y < nTbS; y++)
                {
                    destination[y * stride] = (ushort)Math.Clamp(p[corner + 1] + ((p[corner - 1 - y] - p[corner]) >> 1), 0, maxValue);
                }
            }
        }
        else
        {
            for (var x = 0; x < nTbS; x++)
            {
                // Equations 8-64 to 8-67
                var iIdx = ((x + 1) * intraPredAngle) >> 5;
                var iFact = ((x + 1) * intraPredAngle) & 31;
                var source = reference.Slice(nTbS + iIdx + 1, nTbS + 1);
                if (iFact is not 0)
                {
                    for (var y = 0; y < nTbS; y++)
                    {
                        destination[(y * stride) + x] = (ushort)((((32 - iFact) * source[y]) + (iFact * source[y + 1]) + 16) >> 5);
                    }
                }
                else
                {
                    for (var y = 0; y < nTbS; y++)
                    {
                        destination[(y * stride) + x] = source[y];
                    }
                }
            }

            if (predModeIntra is HevcConstants.IntraAngular10 && edgeFilter)
            {
                // Equation 8-68
                for (var x = 0; x < nTbS; x++)
                {
                    destination[x] = (ushort)Math.Clamp(p[corner - 1] + ((p[corner + 1 + x] - p[corner]) >> 1), 0, maxValue);
                }
            }
        }
    }
}
