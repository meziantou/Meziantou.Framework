using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

// The rate of the residual of a transform block: what WriteResidualCoding gives to a sink that measures it, without the
// sink. Most of the time of the search goes there.
internal ref partial struct HevcSliceCoder
{
    /// <summary>
    /// Returns the number of bits of the residual coding syntax of a transform block (clause 7.3.8.11), in units of
    /// 1 / <see cref="HevcCost.Scale"/> of a bit, and updates the context variables as its encoding does: the rate that
    /// <see cref="WriteResidualCoding(HevcBinSink, Span{byte}, ReadOnlySpan{int}, int, int, int, int, bool)"/> adds to a
    /// sink in the mode <see cref="HevcBinSinkMode.Cost"/>.
    /// </summary>
    internal static int MeasureResidualCoding(Span<byte> contexts, ReadOnlySpan<int> levels, int log2TrafoSize, int cIdx, int scanIdx, int transformSkipFlag, bool signHidingAllowed)
    {
        ReadOnlySpan<uint> transitions = HevcCost.BinTransitions;
        var rate = 0;
        if (transformSkipFlag >= 0)
        {
            MeasureBin(transitions, ref contexts[HevcContextLayout.TransformSkipFlag + (cIdx is 0 ? 0 : 1)], transformSkipFlag, ref rate);
        }

        // The sub-blocks that have levels, and the last one of them in the order of the scan
        var subBlockScan = HevcScanOrder.Get(log2TrafoSize - 2, scanIdx);
        var rasterPositions = HevcScanOrder.GetSubBlockRasterPositions(scanIdx);
        var shuffle = Vector128.Create(rasterPositions);
        var lastSubBlock = subBlockScan.Length - 1;
        var mask = 0u;
        for (; lastSubBlock >= 0; lastSubBlock--)
        {
            mask = GetSignificanceMask(levels, GetSubBlockOrigin(subBlockScan[lastSubBlock], log2TrafoSize), log2TrafoSize, shuffle);
            if (mask is not 0)
                break;
        }

        var lastScanPos = 31 - BitOperations.LeadingZeroCount(mask);
        var lastRaster = rasterPositions[lastScanPos];
        var lastX = (HevcScanOrder.X(subBlockScan[lastSubBlock]) << 2) + (lastRaster & 3);
        var lastY = (HevcScanOrder.Y(subBlockScan[lastSubBlock]) << 2) + (lastRaster >> 2);
        if (scanIdx is HevcScanOrder.Vertical)
        {
            // Equation 7-78
            (lastX, lastY) = (lastY, lastX);
        }

        GetLastSigCoeffPrefixContext(log2TrafoSize, cIdx, out var ctxOffset, out var ctxShift);
        var cMax = (log2TrafoSize << 1) - 1;
        MeasureLastPosition(transitions, contexts.Slice(HevcContextLayout.LastSigCoeffXPrefix + ctxOffset), lastX, cMax, ctxShift, ref rate);
        MeasureLastPosition(transitions, contexts.Slice(HevcContextLayout.LastSigCoeffYPrefix + ctxOffset), lastY, cMax, ctxShift, ref rate);

        var subBlocksPerSide = 1 << (log2TrafoSize - 2);
        var sigContexts = contexts.Slice(HevcContextLayout.SigCoeffFlag + (cIdx is 0 ? 0 : 27), 27);
        var greater1Contexts = contexts.Slice(HevcContextLayout.CoeffAbsLevelGreater1Flag + (cIdx is 0 ? 0 : 16), cIdx is 0 ? 16 : 8);

        // A bit for each sub-block that is coded: bit xS + 8 * yS
        var coded = 0UL;
        var greater1Ctx = 1;
        for (var i = lastSubBlock; i >= 0; i--)
        {
            var xS = HevcScanOrder.X(subBlockScan[i]);
            var yS = HevcScanOrder.Y(subBlockScan[i]);
            var rightCsbf = xS < subBlocksPerSide - 1 ? (int)(coded >> ((yS * 8) + xS + 1)) & 1 : 0;
            var belowCsbf = yS < subBlocksPerSide - 1 ? (int)(coded >> ((yS * 8) + xS + 8)) & 1 : 0;
            var origin = GetSubBlockOrigin(subBlockScan[i], log2TrafoSize);
            var end = 0;
            var first = 15;
            if (i == lastSubBlock)
            {
                first = lastScanPos - 1;
            }
            else
            {
                mask = GetSignificanceMask(levels, origin, log2TrafoSize, shuffle);
                if (i > 0)
                {
                    MeasureBin(transitions, ref contexts[HevcContextLayout.CodedSubBlockFlag + (rightCsbf | belowCsbf) + (cIdx is 0 ? 0 : 2)], mask is 0 ? 0 : 1, ref rate);
                    if (mask is 0)
                        continue;

                    // The first coefficient is inferred to be significant when it is the only one
                    end = mask is 1 ? 1 : 0;
                }
            }

            coded |= 1UL << ((yS * 8) + xS);
            ReadOnlySpan<byte> sigCtxs = SigCtxTable.AsSpan(GetSigCtxIndex(log2TrafoSize, cIdx, scanIdx, (xS | yS) is not 0, rightCsbf + (belowCsbf << 1)), 16);
            for (var n = first; n >= end; n--)
            {
                MeasureBin(transitions, ref sigContexts[sigCtxs[n]], (int)(mask >> n) & 1, ref rate);
            }

            if (mask is 0)
                continue;

            var ctxSet = i is 0 || cIdx > 0 ? 0 : 2;
            if (greater1Ctx is 0)
            {
                ctxSet++;
            }

            greater1Ctx = 1;
            var numSig = BitOperations.PopCount(mask);
            var signHidden = signHidingAllowed && (31 - BitOperations.LeadingZeroCount(mask)) - BitOperations.TrailingZeroCount(mask) > 3;
            rate += HevcCost.GetBypassCost(signHidden ? numSig - 1 : numSig);

            // coeff_abs_level_greater1_flag of the first 8 levels, coeff_abs_level_greater2_flag of the first of them that is
            // greater than 1, and the bits of coeff_abs_level_remaining, which are coded in bypass mode
            var cRiceParam = 0;
            var hasGreater1 = false;
            var remaining = mask;
            for (var k = 0; k < numSig; k++)
            {
                var n = 31 - BitOperations.LeadingZeroCount(remaining);
                remaining ^= 1u << n;
                int raster = rasterPositions[n];
                var absLevel = Math.Abs(levels[origin + ((raster >> 2) << log2TrafoSize) + (raster & 3)]);
                var baseLevel = 1;
                if (k < 8)
                {
                    baseLevel = 2;
                    var greater1 = absLevel > 1 ? 1 : 0;
                    MeasureBin(transitions, ref greater1Contexts[(ctxSet * 4) + greater1Ctx], greater1, ref rate);
                    if (greater1 is not 0)
                    {
                        greater1Ctx = 0;
                        if (!hasGreater1)
                        {
                            hasGreater1 = true;
                            baseLevel = 3;
                            MeasureBin(transitions, ref contexts[HevcContextLayout.CoeffAbsLevelGreater2Flag + ctxSet + (cIdx is 0 ? 0 : 4)], absLevel > 2 ? 1 : 0, ref rate);
                        }
                    }
                    else if (greater1Ctx is 1 or 2)
                    {
                        greater1Ctx++;
                    }
                }

                if (absLevel >= baseLevel)
                {
                    rate += HevcCost.GetBypassCost(GetCoeffAbsLevelRemainingLength(absLevel - baseLevel, cRiceParam));

                    // Equations 9-24 and 9-25
                    if (absLevel > 3 * (1 << cRiceParam) && cRiceParam < 4)
                    {
                        cRiceParam++;
                    }
                }
            }
        }

        return rate;
    }

    /// <summary>
    /// Chooses the levels of a transform block by what they cost: the squared error that they leave, and the bits that their
    /// syntax elements take with the context variables at the start of the block. From the last level to the first one, in
    /// the order of the syntax, a level is the nearest one or the one below it; then a sub-block is zero when its levels
    /// cost more than they repair, and so are the levels at the end of the scan.
    /// </summary>
    /// <param name="contexts">The context variables, which the method does not change.</param>
    /// <param name="coefficients">The scaled transform coefficients.</param>
    /// <param name="levels">The levels.</param>
    /// <param name="log2TrafoSize">The base 2 logarithm of the size of the block.</param>
    /// <param name="cIdx">The colour component of the block.</param>
    /// <param name="scanIdx">The scan order of the block.</param>
    /// <param name="qP">The quantization parameter of the block.</param>
    /// <param name="bitDepth">The bit depth of the samples.</param>
    /// <param name="lambda">The Lagrange multiplier of the squared error of the samples (<see cref="HevcEncoderDecisions.Lambda"/>).</param>
    /// <param name="scratch">A working buffer of two values for each coefficient.</param>
    /// <returns>Whether a level is not zero.</returns>
    internal static bool ChooseLevels(ReadOnlySpan<byte> contexts, ReadOnlySpan<int> coefficients, Span<int> levels, int log2TrafoSize, int cIdx, int scanIdx, int qP, int bitDepth, long lambda, Span<long> scratch)
    {
        if (HevcQuantizer.Quantize(coefficients, levels, log2TrafoSize, qP, bitDepth, scalingFactors: default, HevcQuantizer.RoundingScale / 2) is 0)
            return false;

        // The costs are differences with a block without levels, in units of 1/256 of the squared error of a coefficient: the
        // squared error of the samples is the one of the coefficients divided by the gain of the transform
        ReadOnlySpan<uint> transitions = HevcCost.BinTransitions;
        var gain = HevcForwardTransform.GetLog2SquaredGain(log2TrafoSize, bitDepth);
        lambda = Math.Max(1, gain >= 0 ? lambda << gain : lambda >> -gain);
        var bdShift = HevcQuantizer.GetBdShift(log2TrafoSize, bitDepth);
        var factor = 16 * HevcQuantizer.GetLevelScale(qP);
        var half = (1L << bdShift) >> 1;
        var subBlockScan = HevcScanOrder.Get(log2TrafoSize - 2, scanIdx);
        var rasterPositions = HevcScanOrder.GetSubBlockRasterPositions(scanIdx);
        var shuffle = Vector128.Create(rasterPositions);
        var subBlocksPerSide = 1 << (log2TrafoSize - 2);
        var sigContexts = contexts.Slice(HevcContextLayout.SigCoeffFlag + (cIdx is 0 ? 0 : 27), 27);
        var greater1Contexts = contexts.Slice(HevcContextLayout.CoeffAbsLevelGreater1Flag + (cIdx is 0 ? 0 : 16), cIdx is 0 ? 16 : 8);
        var greater2Contexts = contexts.Slice(HevcContextLayout.CoeffAbsLevelGreater2Flag + (cIdx is 0 ? 0 : 4), cIdx is 0 ? 4 : 2);
        var codedSubBlockContexts = contexts.Slice(HevcContextLayout.CodedSubBlockFlag + (cIdx is 0 ? 0 : 2), 2);

        var coded = 0UL;
        var greater1Ctx = 1;
        var total = 0L;
        var found = false;
        var candidates = 0;
        var candidatesClosed = false;
        for (var i = subBlockScan.Length - 1; i >= 0; i--)
        {
            var origin = GetSubBlockOrigin(subBlockScan[i], log2TrafoSize);
            var mask = GetSignificanceMask(levels, origin, log2TrafoSize, shuffle);
            if (mask is 0 && !found)
                continue;

            var xS = HevcScanOrder.X(subBlockScan[i]);
            var yS = HevcScanOrder.Y(subBlockScan[i]);
            var rightCsbf = xS < subBlocksPerSide - 1 ? (int)(coded >> ((yS * 8) + xS + 1)) & 1 : 0;
            var belowCsbf = yS < subBlocksPerSide - 1 ? (int)(coded >> ((yS * 8) + xS + 8)) & 1 : 0;
            int codedSubBlockContext = codedSubBlockContexts[rightCsbf | belowCsbf];
            var zeroSubBlockCost = i is 0 ? 0 : GetCost(transitions, codedSubBlockContext, 0, lambda);
            var codedSubBlockCost = i is 0 ? 0 : GetCost(transitions, codedSubBlockContext, 1, lambda);
            if (mask is 0 && i > 0)
            {
                total += zeroSubBlockCost;
                continue;
            }

            ReadOnlySpan<byte> sigCtxs = SigCtxTable.AsSpan(GetSigCtxIndex(log2TrafoSize, cIdx, scanIdx, (xS | yS) is not 0, rightCsbf + (belowCsbf << 1)), 16);
            var ctxSet = (i is 0 || cIdx > 0 ? 0 : 2) + (greater1Ctx is 0 ? 1 : 0);
            var subBlockGreater1Ctx = 1;
            var count = 0;
            var cRiceParam = 0;
            var hasGreater1 = false;
            var foundBefore = found;
            var subBlockCost = 0L;
            var subBlockCandidates = candidates;
            var closedBefore = candidatesClosed;
            var remainingMask = 0u;
            var first = found ? 15 : 31 - BitOperations.LeadingZeroCount(mask);
            var dcSigCost = 0L;
            for (var n = first; n >= 0; n--)
            {
                int sigContext = sigContexts[sigCtxs[n]];
                var zeroCost = found ? GetCost(transitions, sigContext, 0, lambda) : 0;
                if (((mask >> n) & 1) is 0)
                {
                    subBlockCost += zeroCost;
                    continue;
                }

                int raster = rasterPositions[n];
                var position = origin + ((raster >> 2) << log2TrafoSize) + (raster & 3);
                long coefficient = Math.Abs(coefficients[position]);
                var magnitude = Math.Abs(levels[position]);
                var sigCost = GetCost(transitions, sigContext, 1, lambda);
                var bestCost = long.MaxValue;
                var bestLevel = 0;
                for (var level = magnitude; level >= Math.Max(1, magnitude - 1); level--)
                {
                    // The bits of the level, without sig_coeff_flag
                    var rate = HevcCost.Scale;
                    var baseLevel = 1;
                    if (count < 8)
                    {
                        baseLevel = 2;
                        rate += GetRate(transitions, greater1Contexts[(ctxSet * 4) + subBlockGreater1Ctx], level > 1 ? 1 : 0);
                        if (level > 1 && !hasGreater1)
                        {
                            baseLevel = 3;
                            rate += GetRate(transitions, greater2Contexts[ctxSet], level > 2 ? 1 : 0);
                        }
                    }

                    if (level >= baseLevel)
                    {
                        rate += HevcCost.GetBypassCost(GetCoeffAbsLevelRemainingLength(level - baseLevel, cRiceParam));
                    }

                    // What the level repairs: coefficient^2 - error^2
                    var error = coefficient - (((level * factor) + half) >> bdShift);
                    var cost = (((error * error) - (coefficient * coefficient)) << 8) + ((rate * lambda) >> 8);
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestLevel = level;
                    }
                }

                // A level of at most 2 may be zero. The last level of the block has no sig_coeff_flag: it is chosen below
                if (magnitude <= 2 && found && bestCost + sigCost >= zeroCost)
                {
                    levels[position] = 0;
                    subBlockCost += zeroCost;
                    continue;
                }

                if (bestLevel != magnitude)
                {
                    levels[position] = levels[position] < 0 ? -bestLevel : bestLevel;
                }

                remainingMask |= 1u << n;
                if (!candidatesClosed)
                {
                    // The level may be the last one of the block, until a level is too large to be dropped. The block then costs
                    // neither what was counted before the level, nor the flags that say that the level and its sub-block
                    // are not zero
                    scratch[candidates * 2] = -(total + subBlockCost + (found ? sigCost : 0) + (foundBefore ? codedSubBlockCost : 0));
                    scratch[(candidates * 2) + 1] = position;
                    candidates++;
                    candidatesClosed = bestLevel > 2;
                }

                if (found)
                {
                    bestCost += sigCost;
                    dcSigCost = sigCost;
                }

                found = true;
                subBlockCost += bestCost;
                if (count < 8)
                {
                    if (bestLevel > 1)
                    {
                        subBlockGreater1Ctx = 0;
                    }
                    else if (subBlockGreater1Ctx is 1 or 2)
                    {
                        subBlockGreater1Ctx++;
                    }
                }

                var chosenBase = count < 8 ? (bestLevel > 1 && !hasGreater1 ? 3 : 2) : 1;
                hasGreater1 |= count < 8 && bestLevel > 1;
                if (bestLevel >= chosenBase && bestLevel > 3 * (1 << cRiceParam) && cRiceParam < 4)
                {
                    cRiceParam++;
                }

                count++;
            }

            if (foundBefore && i > 0)
            {
                if (remainingMask is 1)
                {
                    // sig_coeff_flag of the first coefficient is inferred when it is the only one of the sub-block
                    subBlockCost -= dcSigCost;
                }

                if (remainingMask is 0 || subBlockCost + codedSubBlockCost >= zeroSubBlockCost)
                {
                    // The sub-block is zero
                    for (; remainingMask is not 0; remainingMask &= remainingMask - 1)
                    {
                        int raster = rasterPositions[BitOperations.TrailingZeroCount(remainingMask)];
                        levels[origin + ((raster >> 2) << log2TrafoSize) + (raster & 3)] = 0;
                    }

                    candidates = subBlockCandidates;
                    candidatesClosed = closedBefore;
                    total += zeroSubBlockCost;
                    continue;
                }

                subBlockCost += codedSubBlockCost;
            }

            if (remainingMask is not 0)
            {
                coded |= 1UL << ((yS * 8) + xS);
                greater1Ctx = subBlockGreater1Ctx;
            }

            total += subBlockCost;
        }

        // The last level: scratch has what each candidate saves, apart from the syntax of its position
        Span<int> rateX = stackalloc int[10];
        Span<int> rateY = stackalloc int[10];
        GetLastSigCoeffPrefixContext(log2TrafoSize, cIdx, out var ctxOffset, out var ctxShift);
        GetLastPrefixRates(transitions, contexts.Slice(HevcContextLayout.LastSigCoeffXPrefix + ctxOffset), log2TrafoSize, ctxShift, rateX);
        GetLastPrefixRates(transitions, contexts.Slice(HevcContextLayout.LastSigCoeffYPrefix + ctxOffset), log2TrafoSize, ctxShift, rateY);
        var best = long.MaxValue;
        var bestCandidate = -1;
        for (var k = 0; k < candidates; k++)
        {
            var position = (int)scratch[(k * 2) + 1];
            var x = position & ((1 << log2TrafoSize) - 1);
            var y = position >> log2TrafoSize;
            if (scanIdx is HevcScanOrder.Vertical)
            {
                (x, y) = (y, x);
            }

            GetLastSigCoeffSyntax(x, out var prefixX, out _, out var lengthX);
            GetLastSigCoeffSyntax(y, out var prefixY, out _, out var lengthY);
            long rate = rateX[prefixX] + rateY[prefixY] + HevcCost.GetBypassCost(lengthX + lengthY);

            var cost = scratch[k * 2] + ((rate * lambda) >> 8);
            if (cost < best)
            {
                best = cost;
                bestCandidate = k;
            }
        }

        // The levels after the last one are dropped
        for (var k = 0; k < bestCandidate; k++)
        {
            levels[(int)scratch[(k * 2) + 1]] = 0;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetRate(ReadOnlySpan<uint> transitions, int context, int binVal) => (int)(transitions[(context << 1) | binVal] >> 8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long GetCost(ReadOnlySpan<uint> transitions, int context, int binVal, long lambda) => (GetRate(transitions, context, binVal) * lambda) >> 8;

    // The rate of each value of last_sig_coeff_x_prefix or last_sig_coeff_y_prefix
    private static void GetLastPrefixRates(ReadOnlySpan<uint> transitions, ReadOnlySpan<byte> contexts, int log2TrafoSize, int ctxShift, Span<int> rates)
    {
        var cMax = (log2TrafoSize << 1) - 1;
        var ones = 0;
        for (var prefix = 0; prefix <= cMax; prefix++)
        {
            var context = contexts[Math.Min(prefix, cMax - 1) >> ctxShift];
            rates[prefix] = ones + (prefix < cMax ? GetRate(transitions, context, 0) : 0);
            ones += GetRate(transitions, context, 1);
        }
    }

    /// <summary>Returns the number of bins of <c>coeff_abs_level_remaining</c> (clause 9.3.3.11).</summary>
    private static int GetCoeffAbsLevelRemainingLength(int value, int cRiceParam)
    {
        var prefix = value >> cRiceParam;
        if (prefix <= 3)
            return prefix + 1 + cRiceParam;

        // The prefix has p bins equal to 1 with 2^( p - 3 ) + 2 <= prefix < 2^( p - 2 ) + 2, and the suffix p - 3 + cRiceParam
        var length = 34 - BitOperations.LeadingZeroCount((uint)(prefix - 2));
        return (2 * length) - 2 + cRiceParam;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MeasureBin(ReadOnlySpan<uint> transitions, ref byte context, int binVal, ref int rate)
    {
        var transition = transitions[(context << 1) | binVal];
        context = (byte)transition;
        rate += (int)(transition >> 8);
    }

    // last_sig_coeff_x_prefix or last_sig_coeff_y_prefix, and its suffix
    private static void MeasureLastPosition(ReadOnlySpan<uint> transitions, Span<byte> contexts, int position, int cMax, int ctxShift, ref int rate)
    {
        GetLastSigCoeffSyntax(position, out var prefix, out _, out var length);
        for (var k = 0; k < prefix; k++)
        {
            MeasureBin(transitions, ref contexts[k >> ctxShift], 1, ref rate);
        }

        if (prefix < cMax)
        {
            MeasureBin(transitions, ref contexts[prefix >> ctxShift], 0, ref rate);
        }

        rate += HevcCost.GetBypassCost(length);
    }

    // The index of the first coefficient of a sub-block in the rows of its block
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetSubBlockOrigin(byte subBlock, int log2TrafoSize) => (HevcScanOrder.Y(subBlock) << (2 + log2TrafoSize)) + (HevcScanOrder.X(subBlock) << 2);

    // The bit n is set when the level of the scan position n of a sub-block is not zero
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetSignificanceMask(ReadOnlySpan<int> levels, int origin, int log2TrafoSize, Vector128<byte> shuffle)
    {
        var row0 = Vector128.Create(levels.Slice(origin, 4));
        var row1 = Vector128.Create(levels.Slice(origin + (1 << log2TrafoSize), 4));
        var row2 = Vector128.Create(levels.Slice(origin + (2 << log2TrafoSize), 4));
        var row3 = Vector128.Create(levels.Slice(origin + (3 << log2TrafoSize), 4));
        if ((row0 | row1 | row2 | row3) == Vector128<int>.Zero)
            return 0;

        var low = Vector128.Narrow(Vector128.Equals(row0, Vector128<int>.Zero), Vector128.Equals(row1, Vector128<int>.Zero));
        var high = Vector128.Narrow(Vector128.Equals(row2, Vector128<int>.Zero), Vector128.Equals(row3, Vector128<int>.Zero));
        return ~Vector128.ExtractMostSignificantBits(Vector128.Shuffle(Vector128.Narrow(low, high).AsByte(), shuffle)) & 0xFFFF;
    }
}
