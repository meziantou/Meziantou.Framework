using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

// The decoding process of the blocks of a transform unit: intra prediction, scaling, transformation and construction of
// the picture
internal ref partial struct HevcSliceCoder
{
    /// <summary>
    /// Decodes a block of a colour component (clause 8.4.4.1 "General decoding process for intra blocks", steps 4 to 11):
    /// the block is predicted from the samples constructed before it, and its residual is added to it.
    /// </summary>
    /// <param name="cIdx">The colour component of the block.</param>
    /// <param name="xTb">The horizontal position of the block, in samples of the component.</param>
    /// <param name="yTb">The vertical position of the block, in samples of the component.</param>
    /// <param name="xTbY">The horizontal position of the block, in luma samples.</param>
    /// <param name="yTbY">The vertical position of the block, in luma samples.</param>
    /// <param name="log2TrafoSize">The base 2 logarithm of the size of the block.</param>
    /// <param name="predModeIntra">The intra prediction mode of the block; or -1 for a block of a coding unit coded in inter prediction mode, whose prediction samples are in the picture already.</param>
    /// <param name="coded">Whether the block has transform coefficient levels: its coded block flag.</param>
    /// <param name="crossComponent">Whether the cross-component prediction applies to the transform unit.</param>
    private void DecodeIntraBlock(int cIdx, int xTb, int yTb, int xTbY, int yTbY, int log2TrafoSize, int predModeIntra, bool coded, bool crossComponent)
    {
        var plane = _picture.GetPlane(cIdx);
        var nTbS = 1 << log2TrafoSize;
        if (predModeIntra >= 0)
        {
            PredictIntra(plane, cIdx, xTb, yTb, xTbY, yTbY, nTbS, predModeIntra);
        }

        var residual = _scratch.Residual[..(nTbS * nTbS)];
        var hasResidual = false;
        if (coded)
        {
            var coefficients = _scratch.Coefficients[..(nTbS * nTbS)];
            var transformSkipFlag = ResidualCoding(log2TrafoSize, cIdx, predModeIntra, coefficients, out var rows, out var columns, out var onlyDc);
            if (cIdx is 0 && (_edgeFlags[((yTb >> 2) * _widthIn4x4) + (xTb >> 2)] & HevcPictureState.CodedLuma) is 0)
            {
                MarkCodedLuma(xTb, yTb, log2TrafoSize);
            }

            if (!transformSkipFlag && !_cuTransquantBypassFlag && !_pps.CrossComponentPredictionEnabledFlag && HevcSimd.IsSupported && _bitDepth <= HevcInverseTransform.MaxAddBitDepth)
            {
                // Nothing reads the residual but its addition to the prediction
                if (!_layout.ScalingFactors.IsEmpty)
                {
                    _tools |= HevcTools.ScalingList;
                }

                var type = GetTransformType(log2TrafoSize, cIdx);
                HevcInverseTransform.TransformAndAdd(coefficients, log2TrafoSize, type, rows, columns, onlyDc, _scratch.Transform, residual, plane.Samples[((yTb * plane.Stride) + xTb)..], plane.Stride, _bitDepth);
                return;
            }

            CopyCoefficients(coefficients, residual, nTbS, rows, columns);
            ScaleAndTransform(residual, log2TrafoSize, cIdx, transformSkipFlag, scaled: true, rows, columns);

            // Step 7: the residual of a block that has no transform is a difference with the residual before it, in the
            // direction of the prediction (clause 8.6.5)
            if (_sps.ImplicitRdpcmEnabledFlag && (transformSkipFlag || _cuTransquantBypassFlag) && predModeIntra is HevcConstants.IntraAngular10 or HevcConstants.IntraAngular26)
            {
                AccumulateResidual(residual, nTbS, vertical: predModeIntra is HevcConstants.IntraAngular26);
                _tools |= HevcTools.ImplicitRdpcm;
            }
            else if (_explicitRdpcmFlag)
            {
                // Clause 8.5.4.2, step 4: the direction is explicit_rdpcm_dir_flag
                AccumulateResidual(residual, nTbS, vertical: _explicitRdpcmDirFlag);
            }

            hasResidual = true;
        }

        if (cIdx is 0)
        {
            if (_pps.CrossComponentPredictionEnabledFlag)
            {
                // The luma residual of the transform unit is an input of the residual of its chroma blocks
                var lumaResidual = _scratch.LumaResidual[..(nTbS * nTbS)];
                if (coded)
                {
                    residual.CopyTo(lumaResidual);
                }
                else
                {
                    lumaResidual.Clear();
                }
            }
        }
        else if (crossComponent && _resScaleVal is not 0)
        {
            // Step 8: clause 8.6.6 "Residual modification process for transform blocks using cross-component prediction".
            // Both bit depths are the same: ( rY << BitDepthC ) >> BitDepthY is rY
            if (!coded)
            {
                residual.Clear();
            }

            var lumaResidual = _scratch.LumaResidual[..(nTbS * nTbS)];
            for (var i = 0; i < residual.Length; i++)
            {
                residual[i] += (_resScaleVal * lumaResidual[i]) >> 3;
            }

            hasResidual = true;
        }

        if (!hasResidual)
            return;

        AddResidual(plane, xTb, yTb, nTbS, residual);
    }

    // The coefficients of a block in 32-bit values, with the zeros outside the rows and the columns that ResidualCoding gives
    private static void CopyCoefficients(ReadOnlySpan<short> coefficients, Span<int> block, int nTbS, int rows, int columns)
    {
        block.Clear();
        for (var y = 0; y < rows; y++)
        {
            var source = coefficients.Slice(y * nTbS, columns);
            var destination = block.Slice(y * nTbS, columns);
            for (var x = 0; x < source.Length; x++)
            {
                destination[x] = source[x];
            }
        }
    }

    // Clause 8.6.7 "Picture construction process prior to in-loop filter process"
    private readonly void AddResidual(Av1Plane plane, int xTb, int yTb, int nTbS, ReadOnlySpan<int> residual)
    {
        var maxValue = (1 << _bitDepth) - 1;
        var samples = plane.Samples;
        if (nTbS is 4 && Vector128.IsHardwareAccelerated)
        {
            AddResidual4x4(samples[((yTb * plane.Stride) + xTb)..], plane.Stride, residual, maxValue);
            return;
        }

        for (var y = 0; y < nTbS; y++)
        {
            AddResidualRow(samples.Slice(((yTb + y) * plane.Stride) + xTb, nTbS), residual.Slice(y * nTbS, nTbS), maxValue);
        }
    }

    /// <summary>
    /// Adds the residual samples of a row to the prediction samples, clipped to the range of the samples (Equation 8-300):
    /// 8 samples at a time.
    /// </summary>
    internal static void AddResidualRow(Span<ushort> row, ReadOnlySpan<int> residual, int maxValue)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var max = Vector128.Create(maxValue);
            for (; x + 8 <= row.Length; x += 8)
            {
                var (low, high) = Vector128.Widen(Vector128.Create(row[x..]));
                var sumLow = Vector128.Min(Vector128.Max(low.AsInt32() + Vector128.Create(residual[x..]), Vector128<int>.Zero), max);
                var sumHigh = Vector128.Min(Vector128.Max(high.AsInt32() + Vector128.Create(residual[(x + 4)..]), Vector128<int>.Zero), max);
                Vector128.Narrow(sumLow.AsUInt32(), sumHigh.AsUInt32()).CopyTo(row[x..]);
            }
        }

        AddResidualRowScalar(row[x..], residual[x..], maxValue);
    }

    /// <summary>
    /// Adds the residual samples of a 4x4 block to its prediction samples, clipped to the range of the samples (Equation
    /// 8-300): two rows per vector.
    /// </summary>
    internal static void AddResidual4x4(Span<ushort> samples, int stride, ReadOnlySpan<int> residual, int maxValue)
    {
        var max = Vector128.Create(maxValue);
        for (var y = 0; y < 4; y += 2)
        {
            var first = samples.Slice(y * stride, 4);
            var second = samples.Slice((y + 1) * stride, 4);
            var (low, high) = Vector128.Widen(Vector128.Create(Vector64.Create<ushort>(first), Vector64.Create<ushort>(second)));
            var sumLow = Vector128.Min(Vector128.Max(low.AsInt32() + Vector128.Create(residual[(4 * y)..]), Vector128<int>.Zero), max);
            var sumHigh = Vector128.Min(Vector128.Max(high.AsInt32() + Vector128.Create(residual[((4 * y) + 4)..]), Vector128<int>.Zero), max);
            var rows = Vector128.Narrow(sumLow.AsUInt32(), sumHigh.AsUInt32());
            rows.GetLower().CopyTo(first);
            rows.GetUpper().CopyTo(second);
        }
    }

    /// <summary>The addition of <see cref="AddResidualRow"/>, one sample at a time: the reference of the vector path.</summary>
    internal static void AddResidualRowScalar(Span<ushort> row, ReadOnlySpan<int> residual, int maxValue)
    {
        for (var x = 0; x < row.Length; x++)
        {
            row[x] = (ushort)Math.Clamp(row[x] + residual[x], 0, maxValue);
        }
    }

    private readonly void MarkCodedLuma(int x0, int y0, int log2Size)
    {
        var count = 1 << (log2Size - 2);
        var index = ((y0 >> 2) * _widthIn4x4) + (x0 >> 2);
        for (var y = 0; y < count; y++)
        {
            var row = _edgeFlags.Slice(index + (y * _widthIn4x4), count);
            for (var x = 0; x < count; x++)
            {
                row[x] |= HevcPictureState.CodedLuma;
            }
        }
    }

    // Clause 8.6.5 "Residual modification process for blocks using a transform bypass"
    private static void AccumulateResidual(Span<int> residual, int nTbS, bool vertical)
    {
        if (vertical)
        {
            for (var i = nTbS; i < residual.Length; i++)
            {
                residual[i] += residual[i - nTbS];
            }
        }
        else
        {
            for (var y = 0; y < nTbS; y++)
            {
                var row = residual.Slice(y * nTbS, nTbS);
                for (var x = 1; x < nTbS; x++)
                {
                    row[x] += row[x - 1];
                }
            }
        }
    }

    /// <summary>
    /// The scaling and transformation process (clause 8.6.2) of a block: the transform coefficient levels, or the scaled
    /// transform coefficients when <paramref name="scaled"/> is set, are replaced by the residual samples.
    /// </summary>
    /// <param name="block">The rows of the block.</param>
    /// <param name="log2TrafoSize">The base 2 logarithm of the size of the block.</param>
    /// <param name="cIdx">The colour component of the block.</param>
    /// <param name="transformSkipFlag"><c>transform_skip_flag</c>.</param>
    /// <param name="scaled">Whether the block has the scaled transform coefficients already (<see cref="ResidualCoding"/>), rather than the levels.</param>
    /// <param name="rows">The number of rows that can have values that are not zero: the others are not read when the block is transformed.</param>
    /// <param name="columns">The number of columns that can have values that are not zero: a multiple of 4.</param>
    private void ScaleAndTransform(Span<int> block, int log2TrafoSize, int cIdx, bool transformSkipFlag, bool scaled = false, int rows = 32, int columns = 32)
    {
        var nTbS = 1 << log2TrafoSize;
        rows = Math.Min(rows, nTbS);
        columns = Math.Min(columns, nTbS);
        var rotateCoeffs = _sps.TransformSkipRotationEnabledFlag && nTbS is 4 && _isIntra;
        if (_cuTransquantBypassFlag)
        {
            // Equation 8-297
            if (rotateCoeffs)
            {
                block.Reverse();
                _tools |= HevcTools.TransformSkipRotation;
            }

            return;
        }

        // Clause 8.6.3 "Scaling process for transform coefficients"
        var scalingList = !_layout.ScalingFactors.IsEmpty && !(transformSkipFlag && nTbS > 4);
        if (!scaled)
        {
            ScaleLevels(block, log2TrafoSize, cIdx, scalingList);
        }

        if (scalingList)
        {
            _tools |= HevcTools.ScalingList;
        }

        var residualShift = 20 - _bitDepth;
        if (transformSkipFlag)
        {
            // Equation 8-298
            if (rotateCoeffs)
            {
                block.Reverse();
                _tools |= HevcTools.TransformSkipRotation;
            }

            var tsShift = 5 + log2TrafoSize;
            for (var i = 0; i < block.Length; i++)
            {
                block[i] = ((block[i] << tsShift) + (1 << (residualShift - 1))) >> residualShift;
            }

            return;
        }

        HevcInverseTransform.Transform(block, log2TrafoSize, GetTransformType(log2TrafoSize, cIdx), _scratch.Transform, rows, columns, residualShift);
    }

    // trType (clause 8.6.4.1): the transform type of the 4x4 luma blocks of an intra coding unit is the discrete sine
    // transform, 1
    private int GetTransformType(int log2TrafoSize, int cIdx)
    {
        var trType = log2TrafoSize is 2 && cIdx is 0 && _isIntra ? 1 : 0;
        _tools |= trType is 1
            ? HevcTools.Dst4x4
            : log2TrafoSize switch
            {
                2 => HevcTools.Transform4x4,
                3 => HevcTools.Transform8x8,
                4 => HevcTools.Transform16x16,
                _ => HevcTools.Transform32x32,
            };
        return trType;
    }

    // Clause 8.6.3 "Scaling process for transform coefficients": the transform coefficient levels of a block are replaced by
    // the scaled transform coefficients
    private readonly void ScaleLevels(Span<int> block, int log2TrafoSize, int cIdx, bool scalingList)
    {
        var qP = cIdx is 0 ? _qpY + _sps.QpBdOffset : GetChromaQp(cIdx);
        var bdShift = _bitDepth + log2TrafoSize + 10 - 15;
        long levelScale = HevcQuantizationTables.LevelScale[qP % 6] << (qP / 6);
        var rounding = 1L << (bdShift - 1);
        if (!scalingList)
        {
            // m[ x ][ y ] is 16
            levelScale *= 16;
            for (var i = 0; i < block.Length; i++)
            {
                if (block[i] is not 0)
                {
                    block[i] = (int)Math.Clamp(((block[i] * levelScale) + rounding) >> bdShift, HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax);
                }
            }

            return;
        }

        // Equation 8-308: matrixId is cIdx for a coding unit coded in intra prediction mode, 3 + cIdx otherwise (Table 7-4)
        var m = _layout.ScalingFactors.Slice(HevcScalingList.GetScalingFactorOffset(log2TrafoSize - 2, _isIntra ? cIdx : 3 + cIdx), block.Length);
        for (var i = 0; i < block.Length; i++)
        {
            if (block[i] is not 0)
            {
                block[i] = (int)Math.Clamp(((block[i] * m[i] * levelScale) + rounding) >> bdShift, HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax);
            }
        }
    }

    /// <summary>
    /// Predicts a block from its neighbouring samples (clause 8.4.4.2.1 "General intra sample prediction"), into the plane
    /// of its colour component.
    /// </summary>
    /// <remarks>
    /// The scratch is not zeroed: that costs 0.6% of the instructions of a HEIC decode (HeicBenchmarks.DecodeStill420,
    /// 2026-11-11), and every sample is written before it is read.
    /// </remarks>
    [SkipLocalsInit]
    private void PredictIntra(Av1Plane plane, int cIdx, int xTb, int yTb, int xTbY, int yTbY, int nTbS, int predModeIntra)
    {
        // The filtered samples are all written
        var count = (nTbS * 4) + 1;
        Span<ushort> buffer = unsafe(stackalloc ushort[2 * HevcIntraPredictor.MaxNeighbourCount]);
        var p = buffer[..count];
        GetIntraReferences(plane, cIdx, xTb, yTb, xTbY, yTbY, nTbS, p);

        // Step 1: the filtering process of neighbouring samples
        if (IsIntraReferenceFiltered(cIdx, nTbS, predModeIntra))
        {
            var filtered = buffer.Slice(HevcIntraPredictor.MaxNeighbourCount, count);
            FilterIntraReferences(cIdx, nTbS, p, filtered);
            p = filtered;
        }

        // Step 2: the intra sample prediction process of the mode
        var stride = plane.Stride;
        PredictIntraSamples(cIdx, nTbS, predModeIntra, p, plane.Samples[((yTb * stride) + xTb)..], stride);
    }

    // The neighbouring samples of a block (clause 8.4.4.2.1), after the reference sample substitution process
    private void GetIntraReferences(Av1Plane plane, int cIdx, int xTb, int yTb, int xTbY, int yTbY, int nTbS, scoped Span<ushort> p)
    {
        var subWidth = cIdx is 0 ? 1 : _sps.SubWidthC;
        var subHeight = cIdx is 0 ? 1 : _sps.SubHeightC;

        // The availability is the one of the minimum transform block of a neighbouring sample: at least 4 luma samples
        var unitWidth = 4 / subWidth;
        var unitHeight = 4 / subHeight;
        var samples = plane.Samples;
        var stride = plane.Stride;
        var corner = nTbS * 2;
        if (!_pps.ConstrainedIntraPredFlag)
        {
            if (subWidth == subHeight)
            {
                GetIntraReferencesOfSquareBlock(samples, (yTb * stride) + xTb, stride, xTbY, yTbY, nTbS, subWidth, p);
                return;
            }

            GetIntraReferencesByPart(samples, stride, xTb, yTb, xTbY, yTbY, nTbS, subWidth, subHeight, p);
            return;
        }

        // The samples that are not available are substituted before they are read: only the availability starts cleared
        Span<bool> availableBuffer = stackalloc bool[HevcIntraPredictor.MaxNeighbourCount];
        var available = availableBuffer[..p.Length];
        var constrainedIntraPred = _pps.ConstrainedIntraPredFlag;
        var zCurr = GetZScanIndexInCtb(xTbY, yTbY);

        // The left column, p[ -1 ][ y ]
        for (var y = 0; y < nTbS * 2; y += unitHeight)
        {
            if (!IsAvailableForIntra(zCurr, xTbY - 1, yTbY + (y * subHeight), constrainedIntraPred))
                continue;

            for (var k = 0; k < unitHeight; k++)
            {
                p[corner - 1 - y - k] = samples[((yTb + y + k) * stride) + xTb - 1];
            }

            available.Slice(corner - y - unitHeight, unitHeight).Fill(true);
        }

        // The corner, p[ -1 ][ -1 ]
        if (IsAvailableForIntra(zCurr, xTbY - 1, yTbY - 1, constrainedIntraPred))
        {
            p[corner] = samples[((yTb - 1) * stride) + xTb - 1];
            available[corner] = true;
        }

        // The row above, p[ x ][ -1 ]
        for (var x = 0; x < nTbS * 2; x += unitWidth)
        {
            if (!IsAvailableForIntra(zCurr, xTbY + (x * subWidth), yTbY - 1, constrainedIntraPred))
                continue;

            samples.Slice(((yTb - 1) * stride) + xTb + x, unitWidth).CopyTo(p[(corner + 1 + x)..]);
            available.Slice(corner + 1 + x, unitWidth).Fill(true);
        }

        if (HevcIntraPredictor.Substitute(p, available, _bitDepth))
        {
            _tools |= HevcTools.IntraReferenceSubstitution | (constrainedIntraPred ? HevcTools.ConstrainedIntraPred : HevcTools.None);
        }
    }

    // GetIntraReferences without constrained intra prediction, for a block that covers as many luma samples vertically as
    // horizontally: the chroma formats other than 4:2:2. The block is aligned on its size, and so are the blocks of its size
    // around it: each of the five parts is in one of them, which precedes the block in z-scan order or follows it as a
    // whole. A part is only cut by the edge of the picture, at a multiple of 8 luma samples
    private void GetIntraReferencesOfSquareBlock(ReadOnlySpan<ushort> samples, int origin, int stride, int xTbY, int yTbY, int nTbS, int subSampling, scoped Span<ushort> p)
    {
        // The position in the coding tree block and the size in luma samples
        var ctbMask = (1 << _ctbLog2SizeY) - 1;
        var x = xTbY & ctbMask;
        var y = yTbY & ctbMask;
        var size = nTbS * subSampling;
        var leftAvailable = x is not 0 || _leftCtbAvailable;
        var aboveAvailable = y is not 0 || _aboveCtbAvailable;
        var cornerAvailable = x is not 0 ? aboveAvailable : y is not 0 ? leftAvailable : _aboveLeftCtbAvailable;

        // Inside the coding tree block, the order of two blocks is given by the highest bit that differs in their coordinates,
        // y before x. Between x - size and x, this is the lowest bit set of x, and between y and y + size, the lowest bit
        // set of y + size. The block of the left coding tree block precedes the current one; the ones below the coding tree
        // block or on its right do not
        var belowLeft = 0;
        var yBelow = y + size;
        if (yBelow <= ctbMask && (x is 0 ? leftAvailable : (x & -x) > (yBelow & -yBelow)))
        {
            belowLeft = Math.Clamp(_sps.PicHeightInLumaSamples - yTbY - size, 0, size) / subSampling;
        }

        var aboveRight = 0;
        var xRight = x + size;
        if (y is 0 ? (xRight <= ctbMask ? aboveAvailable : _aboveRightCtbAvailable) : (y & -y) >= (xRight & -xRight))
        {
            aboveRight = Math.Clamp(_sps.PicWidthInLumaSamples - xTbY - size, 0, size) / subSampling;
        }

        // The left column, p[ -1 ][ y ], from the bottom to the top in p
        var corner = nTbS * 2;
        var leftCount = leftAvailable ? nTbS + belowLeft : 0;
        if (leftCount > 0)
        {
            CopyColumnReversed(samples.Slice(origin - 1, ((leftCount - 1) * stride) + 1), stride, p.Slice(corner - leftCount, leftCount));
        }

        // The corner, p[ -1 ][ -1 ], and the row above, p[ x ][ -1 ]
        if (cornerAvailable)
        {
            p[corner] = samples[origin - stride - 1];
        }

        if (aboveAvailable)
        {
            CopyUnits(samples.Slice(origin - stride, nTbS + aboveRight), p.Slice(corner + 1, nTbS + aboveRight));
        }
        else if (aboveRight > 0)
        {
            CopyUnits(samples.Slice(origin - stride + nTbS, aboveRight), p.Slice(corner + 1 + nTbS, aboveRight));
        }

        if (belowLeft == nTbS && aboveRight == nTbS && leftAvailable && cornerAvailable && aboveAvailable)
            return;

        // Clause 8.4.4.2.2 "Reference sample substitution process", in the order of p, from p[ -1 ][ nTbS * 2 - 1 ] to
        // p[ nTbS * 2 - 1 ][ -1 ]: the samples before the first available one take its value, and the other ones the value
        // of the sample before them
        _tools |= HevcTools.IntraReferenceSubstitution;
        int first;
        if (leftAvailable)
        {
            first = corner - leftCount;
        }
        else if (cornerAvailable)
        {
            first = corner;
        }
        else if (aboveAvailable)
        {
            first = corner + 1;
        }
        else if (aboveRight > 0)
        {
            first = corner + 1 + nTbS;
        }
        else
        {
            p.Fill((ushort)(1 << (_bitDepth - 1)));
            return;
        }

        var value = p[first];
        FillUnits(p[..Math.Min(first & ~3, corner)], value);
        if (!cornerAvailable)
        {
            p[corner] = leftAvailable ? p[corner - 1] : value;
        }

        if (!aboveAvailable)
        {
            FillUnits(p.Slice(corner + 1, nTbS), p[corner]);
        }

        FillUnits(p[(corner + 1 + nTbS + aboveRight)..], p[corner + nTbS + aboveRight]);
    }

    // Copies a column of samples, a multiple of 4, in the reverse order
    private static void CopyColumnReversed(ReadOnlySpan<ushort> column, int stride, Span<ushort> destination)
    {
        // The last sample read is the last one of column
        Debug.Assert((destination.Length & 3) is 0 && column.Length == ((destination.Length - 1) * stride) + 1);
        ref var source = ref unsafe(MemoryMarshal.GetReference(column));
        ref var target = ref unsafe(MemoryMarshal.GetReference(destination));
        var row = 0;
        for (var i = destination.Length - 4; i >= 0; i -= 4)
        {
            unsafe
            {
                // 4 samples in one value: it is loaded next by vectors, which do not wait for one store instead of 4
                ref var first = ref Unsafe.Add(ref source, row);
                ulong s0 = first;
                ulong s1 = Unsafe.Add(ref first, stride);
                ulong s2 = Unsafe.Add(ref first, stride * 2);
                ulong s3 = Unsafe.Add(ref first, stride * 3);
                row += stride * 4;
                var samples = BitConverter.IsLittleEndian ? s3 | (s2 << 16) | (s1 << 32) | (s0 << 48) : s0 | (s1 << 16) | (s2 << 32) | (s3 << 48);
                Unsafe.WriteUnaligned(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref target, i)), samples);
            }
        }
    }

    // Copies a multiple of 4 samples, 64 at most: a call to Span.CopyTo costs more than the copy of most blocks
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyUnits(ReadOnlySpan<ushort> source, Span<ushort> destination)
    {
        while (source.Length >= 8)
        {
            Vector128.Create(source).CopyTo(destination);
            source = source[8..];
            destination = destination[8..];
        }

        if (source.Length >= 4)
        {
            Vector64.Create(source).CopyTo(destination);
        }
    }

    // Sets a multiple of 4 samples, as CopyUnits
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FillUnits(Span<ushort> destination, ushort value)
    {
        var values = Vector128.Create(value);
        while (destination.Length >= 8)
        {
            values.CopyTo(destination);
            destination = destination[8..];
        }

        if (destination.Length >= 4)
        {
            values.GetLower().CopyTo(destination);
        }
    }

    // GetIntraReferences without constrained intra prediction. The samples of the left column, of the corner and of the row
    // above that are next to the block are each in one coding tree block, and when it is the one of the block, they precede
    // the block in z-scan order: each of these three parts is available as a whole (clause 6.4.1). Only the units of the
    // samples below the left column and right of the row above are checked one by one, and the samples are only substituted
    // when one is missing
    private void GetIntraReferencesByPart(ReadOnlySpan<ushort> samples, int stride, int xTb, int yTb, int xTbY, int yTbY, int nTbS, int subWidth, int subHeight, scoped Span<ushort> p)
    {
        var unitWidth = 4 / subWidth;
        var unitHeight = 4 / subHeight;
        var corner = nTbS * 2;
        var zCurr = GetZScanIndexInCtb(xTbY, yTbY);

        // The bit k of belowLeft and aboveRight is set when the unit k of the part is available: a part has at most 8 units
        var leftAvailable = IsAvailable(zCurr, xTbY - 1, yTbY);
        var cornerAvailable = IsAvailable(zCurr, xTbY - 1, yTbY - 1);
        var aboveAvailable = IsAvailable(zCurr, xTbY, yTbY - 1);
        var belowLeft = 0;
        var aboveRight = 0;
        var units = nTbS / unitHeight;
        for (var k = 0; k < units; k++)
        {
            if (IsAvailable(zCurr, xTbY - 1, yTbY + ((nTbS + (k * unitHeight)) * subHeight)))
            {
                belowLeft |= 1 << k;
            }
        }

        var aboveRightUnits = nTbS / unitWidth;
        for (var k = 0; k < aboveRightUnits; k++)
        {
            if (IsAvailable(zCurr, xTbY + ((nTbS + (k * unitWidth)) * subWidth), yTbY - 1))
            {
                aboveRight |= 1 << k;
            }
        }

        // The left column, p[ -1 ][ y ]: the samples of the available units only. The samples left of the block and above it
        // are not in the plane when they are not available
        var origin = (yTb * stride) + xTb;
        if (leftAvailable)
        {
            for (var y = 0; y < nTbS; y++)
            {
                p[corner - 1 - y] = samples[origin - 1 + (y * stride)];
            }
        }

        for (var k = 0; k < units; k++)
        {
            if ((belowLeft & (1 << k)) is 0)
                continue;

            for (var y = nTbS + (k * unitHeight); y < nTbS + ((k + 1) * unitHeight); y++)
            {
                p[corner - 1 - y] = samples[origin - 1 + (y * stride)];
            }
        }

        // The corner, p[ -1 ][ -1 ], and the row above, p[ x ][ -1 ]: in one copy when they are all available
        var allAboveRight = (1 << aboveRightUnits) - 1;
        if (cornerAvailable && aboveAvailable && aboveRight == allAboveRight)
        {
            samples.Slice(origin - stride - 1, (2 * nTbS) + 1).CopyTo(p[corner..]);
        }
        else
        {
            if (cornerAvailable)
            {
                p[corner] = samples[origin - stride - 1];
            }

            if (aboveAvailable)
            {
                samples.Slice(origin - stride, nTbS).CopyTo(p[(corner + 1)..]);
            }

            for (var k = 0; k < aboveRightUnits; k++)
            {
                if ((aboveRight & (1 << k)) is not 0)
                {
                    samples.Slice(origin - stride + nTbS + (k * unitWidth), unitWidth).CopyTo(p[(corner + 1 + nTbS + (k * unitWidth))..]);
                }
            }
        }

        if (leftAvailable && cornerAvailable && aboveAvailable && belowLeft == (1 << units) - 1 && aboveRight == allAboveRight)
            return;

        // Clause 8.4.4.2.2 "Reference sample substitution process", by runs of samples: the search order is the order of p,
        // from p[ -1 ][ nTbS * 2 - 1 ] to p[ nTbS * 2 - 1 ][ -1 ]. The samples before the first available one take its value,
        // and the samples of a run that is not available after it take the value of the sample before the run
        _tools |= HevcTools.IntraReferenceSubstitution;
        var first = GetFirstAvailableReference(nTbS, unitWidth, unitHeight, leftAvailable, cornerAvailable, aboveAvailable, belowLeft, aboveRight);
        if (first < 0)
        {
            p.Fill((ushort)(1 << (_bitDepth - 1)));
            return;
        }

        p[..first].Fill(p[first]);
        for (var k = units - 1; k >= 0; k--)
        {
            var start = corner - nTbS - ((k + 1) * unitHeight);
            if ((belowLeft & (1 << k)) is 0 && start > first)
            {
                p.Slice(start, unitHeight).Fill(p[start - 1]);
            }
        }

        if (!leftAvailable && corner - nTbS > first)
        {
            p.Slice(corner - nTbS, nTbS).Fill(p[corner - nTbS - 1]);
        }

        if (!cornerAvailable && corner > first)
        {
            p[corner] = p[corner - 1];
        }

        if (!aboveAvailable && corner + 1 > first)
        {
            p.Slice(corner + 1, nTbS).Fill(p[corner]);
        }

        for (var k = 0; k < aboveRightUnits; k++)
        {
            var start = corner + 1 + nTbS + (k * unitWidth);
            if ((aboveRight & (1 << k)) is 0 && start > first)
            {
                p.Slice(start, unitWidth).Fill(p[start - 1]);
            }
        }
    }

    // The index in p of the first available neighbouring sample of GetIntraReferencesByPart, in the search order of the
    // substitution process; -1 when none is available
    private static int GetFirstAvailableReference(int nTbS, int unitWidth, int unitHeight, bool leftAvailable, bool cornerAvailable, bool aboveAvailable, int belowLeft, int aboveRight)
    {
        var corner = nTbS * 2;
        if (belowLeft is not 0)
        {
            // The units below the left column are in p from the bottom: the unit k ends where the unit k - 1 starts
            var k = 31 - BitOperations.LeadingZeroCount((uint)belowLeft);
            return corner - nTbS - ((k + 1) * unitHeight);
        }

        if (leftAvailable)
            return corner - nTbS;

        if (cornerAvailable)
            return corner;

        if (aboveAvailable)
            return corner + 1;

        return aboveRight is 0 ? -1 : corner + 1 + nTbS + (BitOperations.TrailingZeroCount(aboveRight) * unitWidth);
    }

    // Whether the neighbouring samples of a block are filtered for a prediction mode (clause 8.4.4.2.3)
    private bool IsIntraReferenceFiltered(int cIdx, int nTbS, int predModeIntra)
    {
        if (_sps.IntraSmoothingDisabledFlag)
        {
            _tools |= HevcTools.IntraSmoothingDisabled;
            return false;
        }

        return (cIdx is 0 || _chromaArrayType is 3) && HevcIntraPredictor.GetFilterFlag(predModeIntra, nTbS);
    }

    // Clause 8.4.4.2.3 "Filtering process of neighbouring samples", for a mode whose filterFlag is 1
    private void FilterIntraReferences(int cIdx, int nTbS, scoped ReadOnlySpan<ushort> p, scoped Span<ushort> filtered)
    {
        var biIntFlag = HevcIntraPredictor.Filter(p, filtered, nTbS, _sps.StrongIntraSmoothingEnabledFlag && cIdx is 0, _bitDepth);
        _tools |= HevcTools.IntraReferenceFiltering | (biIntFlag ? HevcTools.StrongIntraSmoothing : HevcTools.None);
    }

    // Step 2 of clause 8.4.4.2.1: the intra sample prediction process of the mode, from the neighbouring samples that apply
    // to it
    private void PredictIntraSamples(int cIdx, int nTbS, int predModeIntra, scoped ReadOnlySpan<ushort> p, scoped Span<ushort> destination, int stride)
    {
        switch (predModeIntra)
        {
            case HevcConstants.IntraPlanar:
                HevcIntraPredictor.PredictPlanar(p, destination, stride, nTbS, _bitDepth);
                _tools |= HevcTools.IntraPlanar;
                break;

            case HevcConstants.IntraDc:
                HevcIntraPredictor.PredictDc(p, destination, stride, nTbS, edgeFilter: cIdx is 0 && nTbS < 32);
                _tools |= HevcTools.IntraDc;
                break;

            default:
                // disableIntraBoundaryFilter
                var edgeFilter = cIdx is 0 && nTbS < 32 && !(_sps.ImplicitRdpcmEnabledFlag && _cuTransquantBypassFlag);
                HevcIntraPredictor.PredictAngular(p, destination, stride, nTbS, predModeIntra, edgeFilter, _bitDepth);
                _tools |= HevcTools.IntraAngular;
                break;
        }
    }

    // A neighbouring sample is marked as available for intra prediction when its block is available and, with constrained
    // intra prediction, when its coding unit is coded in intra prediction mode
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool IsAvailableForIntra(int zCurr, int xNbY, int yNbY, bool constrainedIntraPred)
    {
        if (!IsAvailable(zCurr, xNbY, yNbY))
            return false;

        return !constrainedIntraPred || (GetCuFlags(xNbY, yNbY) & HevcPictureState.CuIntra) is not 0;
    }
}
