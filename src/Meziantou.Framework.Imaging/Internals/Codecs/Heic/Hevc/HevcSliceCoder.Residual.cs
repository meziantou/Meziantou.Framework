using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

// The transform coefficient levels of a transform block
internal ref partial struct HevcSliceCoder
{
    // sigCtx of sig_coeff_flag (GetSigCtx) for each scan position n of a sub-block, 16 values per block size, colour
    // component, scan order, sub-block (the first one or another one) and prevCsbf: see GetSigCtxIndex
    private static readonly byte[] SigCtxTable = CreateSigCtxTable();

    // sigCtx of every scan position of the blocks that use the context of transform_skip_context_enabled_flag, which is
    // in the ctxIdx of the decoding
    private static ReadOnlySpan<byte> SingleSigCtx => new byte[SigCtxsPerBlock];

    // The number of values of sigCtx of a block: 16 for the first sub-block or another one and each prevCsbf
    private const int SigCtxsPerBlock = 2 * 4 * 16;

    /// <summary>
    /// Reads the transform coefficient levels of a transform block (clause 7.3.8.11 "Residual coding syntax" and clause
    /// 7.4.9.11 "Residual coding semantics") of a coding unit coded in intra prediction mode.
    /// </summary>
    /// <param name="log2TrafoSize">The base 2 logarithm of the size of the block.</param>
    /// <param name="cIdx">The colour component of the block.</param>
    /// <param name="predModeIntra">The intra prediction mode of the block.</param>
    /// <param name="coefficients">
    /// The rows of the block: <c>TransCoeffLevel</c> for a coding unit that bypasses the scaling and the transform, otherwise
    /// the scaled transform coefficients <c>d</c> (clause 8.6.3), which the scaling process gives for each level as it is
    /// read.
    /// </param>
    /// <param name="rows">The number of rows that can have values that are not zero, a multiple of 4: the others are not cleared.</param>
    /// <param name="columns">The number of columns that can have values that are not zero, a multiple of 4: the others are cleared up to the next multiple of 16 in the first <paramref name="rows"/> rows.</param>
    /// <param name="onlyDc">Whether the first coefficient is the only one that can be different from zero.</param>
    /// <returns><c>transform_skip_flag</c>.</returns>
    private bool ResidualCoding(int log2TrafoSize, int cIdx, int predModeIntra, Span<short> coefficients, out int rows, out int columns, out bool onlyDc)
    {
        var nTbS = 1 << log2TrafoSize;
        var transformSkipFlag = false;
        if (_pps.TransformSkipEnabledFlag && !_cuTransquantBypassFlag && log2TrafoSize <= _pps.Log2MaxTransformSkipSize)
        {
            transformSkipFlag = _cabac.DecodeDecision(HevcContextLayout.TransformSkipFlag + (cIdx is 0 ? 0 : 1)) is not 0;
            if (transformSkipFlag)
            {
                _tools |= HevcTools.TransformSkip | (log2TrafoSize > 2 ? HevcTools.LargeTransformSkip : HevcTools.None);
            }
        }

        // explicit_rdpcm_flag and explicit_rdpcm_dir_flag are those of a coding unit coded in inter prediction mode
        _explicitRdpcmFlag = false;
        _explicitRdpcmDirFlag = false;
        if (!_isIntra && _sps.ExplicitRdpcmEnabledFlag && (transformSkipFlag || _cuTransquantBypassFlag))
        {
            _explicitRdpcmFlag = _cabac.DecodeDecision(HevcContextLayout.ExplicitRdpcmFlag + (cIdx is 0 ? 0 : 1)) is not 0;
            if (_explicitRdpcmFlag)
            {
                _explicitRdpcmDirFlag = _cabac.DecodeDecision(HevcContextLayout.ExplicitRdpcmDirFlag + (cIdx is 0 ? 0 : 1)) is not 0;
                _tools |= HevcTools.ExplicitRdpcm;
            }
        }

        // last_sig_coeff_x_prefix, last_sig_coeff_y_prefix (clause 9.3.4.2.3), then the suffixes
        var (lastSignificantCoeffX, lastSignificantCoeffY) = ReadLastSignificantCoeff(_cabac, log2TrafoSize, cIdx);

        // scanIdx: the scan order of a small block follows its intra prediction mode
        var scanIdx = GetScanIdx(log2TrafoSize, cIdx, predModeIntra);
        _tools |= scanIdx switch
        {
            HevcScanOrder.Vertical => HevcTools.VerticalScan,
            HevcScanOrder.Horizontal => HevcTools.HorizontalScan,
            _ => HevcTools.None,
        };

        if (scanIdx is HevcScanOrder.Vertical)
        {
            // Equation 7-78
            (lastSignificantCoeffX, lastSignificantCoeffY) = (lastSignificantCoeffY, lastSignificantCoeffX);
        }

        // The sub-block and the position in it of the last significant coefficient, which the syntax searches backwards
        var log2Sbs = log2TrafoSize - 2;
        var subBlockScan = HevcScanOrder.Get(log2Sbs, scanIdx);
        var positionScan = HevcScanOrder.Get(2, scanIdx);
        var xS = lastSignificantCoeffX >> 2;
        var yS = lastSignificantCoeffY >> 2;
        var lastSubBlock = HevcScanOrder.GetIndex(log2Sbs, scanIdx, xS, yS);
        var lastScanPos = HevcScanOrder.GetIndex(2, scanIdx, lastSignificantCoeffX & 3, lastSignificantCoeffY & 3);
        onlyDc = (lastSubBlock | lastScanPos) is 0;

        // The transform only reads the rows and the columns of the sub-blocks up to the last one: only they are cleared
        if (scanIdx is HevcScanOrder.Diagonal)
        {
            // The sub-blocks of the diagonals before the last one, and those of the last diagonal from its lowest one
            var last = (1 << log2Sbs) - 1;
            var diagonal = xS + yS;
            rows = (Math.Min(diagonal, last) + 1) << 2;
            columns = (Math.Max(xS, Math.Min(diagonal - 1, last)) + 1) << 2;
        }
        else
        {
            // The blocks of 4x4 and 8x8 coefficients: the last one of the two sub-blocks of a side makes it whole
            rows = scanIdx is HevcScanOrder.Horizontal ? (yS + 1) << 2 : lastSubBlock > 0 ? 8 : 4;
            columns = scanIdx is HevcScanOrder.Vertical ? (xS + 1) << 2 : lastSubBlock > 0 ? 8 : 4;
        }

        if (log2TrafoSize <= 3)
        {
            coefficients[..(nTbS * nTbS)].Clear();
        }
        else
        {
            var cleared = (columns + 15) & ~15;
            for (var y = 0; y < rows; y++)
            {
                coefficients.Slice(y << log2TrafoSize, cleared).Clear();
            }
        }

        // Clause 8.6.3 "Scaling process for transform coefficients", for each level as it is read: m[ x ][ y ] is 16 without
        // scaling list and for a block larger than 4x4 that skips the transform. Equation 8-308: matrixId is cIdx for a
        // coding unit coded in intra prediction mode, 3 + cIdx otherwise (Table 7-4)
        var scaled = !_cuTransquantBypassFlag;
        var bdShift = _bitDepth + log2TrafoSize + 10 - 15;
        var levelScale = 0L;
        ReadOnlySpan<byte> m = default;
        if (scaled)
        {
            var qP = cIdx is 0 ? _qpY + _sps.QpBdOffset : GetChromaQp(cIdx);
            levelScale = HevcQuantizationTables.LevelScale[qP % 6] << (qP / 6);
            var scalingFactors = _layout.ScalingFactors;
            if (scalingFactors.IsEmpty || (transformSkipFlag && nTbS > 4))
            {
                levelScale *= 16;
            }
            else
            {
                m = scalingFactors.Slice(HevcScalingList.GetScalingFactorOffset(log2TrafoSize - 2, _isIntra ? cIdx : 3 + cIdx), nTbS * nTbS);
            }
        }

        Span<byte> significant = stackalloc byte[16];
        Span<int> remaining = stackalloc int[16];
        var transformSkipContext = _sps.TransformSkipContextEnabledFlag && (transformSkipFlag || _cuTransquantBypassFlag);
        var implicitRdpcm = _sps.ImplicitRdpcmEnabledFlag && transformSkipFlag && predModeIntra is HevcConstants.IntraAngular10 or HevcConstants.IntraAngular26;
        var block = new HevcResidualBlock
        {
            Cabac = _cabac,
            SubBlock = lastSubBlock,
            LastSubBlock = lastSubBlock,
            LastScanPos = lastScanPos,
            SubBlockScan = subBlockScan,
            SigCtxs = transformSkipContext ? SingleSigCtx : SigCtxTable.AsSpan(GetSigCtxIndex(log2TrafoSize, cIdx, scanIdx, isNotFirstSubBlock: false, prevCsbf: 0), SigCtxsPerBlock),
            CodedSubBlockContext = HevcContextLayout.CodedSubBlockFlag + (cIdx is 0 ? 0 : 2),

            // sigCtx follows the 27 contexts of the luma for the chroma. The blocks that use the context of
            // transform_skip_context_enabled_flag have a single sigCtx: 42 for the luma and 16 for the chroma
            SigCoeffContext = HevcContextLayout.SigCoeffFlag + (cIdx is 0 ? 0 : 27) + (transformSkipContext ? (cIdx is 0 ? 42 : 16) : 0),
            Greater1Context = HevcContextLayout.CoeffAbsLevelGreater1Flag + (cIdx is 0 ? 0 : 16),
            Greater2Context = HevcContextLayout.CoeffAbsLevelGreater2Flag + (cIdx is 0 ? 0 : 4),
            IsLuma = cIdx is 0,
            Significant = significant,
            Coefficients = coefficients,
            PositionScan = positionScan,
            ScalingFactors = m,
            Remaining = remaining,
            LevelScale = levelScale,
            Rounding = 1L << (bdShift - 1),
            BdShift = bdShift,
            Log2TrafoSize = log2TrafoSize,
            Scaled = scaled,
            SignHidingAllowed = _pps.SignDataHidingEnabledFlag && !_cuTransquantBypassFlag && !implicitRdpcm && !_explicitRdpcmFlag,
            PersistentRice = _sps.PersistentRiceAdaptationEnabledFlag,
            SbType = (cIdx is 0 ? 2 : 0) + (transformSkipFlag || _cuTransquantBypassFlag ? 1 : 0),
            StatCoeff = _statCoeff,
        };
        if (transformSkipContext)
        {
            _tools |= HevcTools.TransformSkipContext;
        }

        do
        {
            var numSig = ReadSubBlockFlags(ref block);
            if (numSig > 0)
            {
                ReadCoefficientBins(ref block, numSig);
                StoreCoefficients(ref block, numSig);
            }
        }
        while (block.SubBlock >= 0);

        _statCoeff = block.StatCoeff;
        _tools |= block.Tools;
        return transformSkipFlag;
    }

    // LastSignificantCoeffX and LastSignificantCoeffY before the swap of the vertical scan (Equations 7-74 to 7-77), from
    // last_sig_coeff_x_prefix, last_sig_coeff_y_prefix (clause 9.3.4.2.3) and their suffixes. Not inlined, like
    // ReadSubBlockFlags
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int X, int Y) ReadLastSignificantCoeff(HevcCabacDecoder cabac, int log2TrafoSize, int cIdx)
    {
        GetLastSigCoeffPrefixContext(log2TrafoSize, cIdx, out var ctxOffset, out var ctxShift);
        ref var data = ref cabac.BeginReadAhead();
        ref var transitions = ref HevcCabacTables.TransitionsReference;
        ref var contexts = ref unsafe(MemoryMarshal.GetReference(cabac.Contexts));
        var engine = cabac.Engine;

        // The contexts of a prefix are the 18 contexts from LastSigCoeffXPrefix or LastSigCoeffYPrefix: ctxOffset is at most
        // 15 and the prefix at most 9, shifted by ctxShift for the blocks larger than 4x4
        var cMax = (log2TrafoSize << 1) - 1;
        var lastSigCoeffXPrefix = 0;
        while (lastSigCoeffXPrefix < cMax)
        {
            var bin = engine.DecodeDecision(ref unsafe(Unsafe.Add(ref contexts, HevcContextLayout.LastSigCoeffXPrefix + (lastSigCoeffXPrefix >> ctxShift) + ctxOffset)), ref transitions);
            engine.RefillUnchecked(ref data);
            if (bin is 0)
                break;

            lastSigCoeffXPrefix++;
        }

        var lastSigCoeffYPrefix = 0;
        while (lastSigCoeffYPrefix < cMax)
        {
            var bin = engine.DecodeDecision(ref unsafe(Unsafe.Add(ref contexts, HevcContextLayout.LastSigCoeffYPrefix + (lastSigCoeffYPrefix >> ctxShift) + ctxOffset)), ref transitions);
            engine.RefillUnchecked(ref data);
            if (bin is 0)
                break;

            lastSigCoeffYPrefix++;
        }

        cabac.EndReadAhead(engine);
        var lastSignificantCoeffX = lastSigCoeffXPrefix;
        if (lastSigCoeffXPrefix > 3)
        {
            var length = (lastSigCoeffXPrefix >> 1) - 1;
            lastSignificantCoeffX = ((1 << length) * (2 + (lastSigCoeffXPrefix & 1))) + cabac.DecodeBypassBits(length);
        }

        var lastSignificantCoeffY = lastSigCoeffYPrefix;
        if (lastSigCoeffYPrefix > 3)
        {
            var length = (lastSigCoeffYPrefix >> 1) - 1;
            lastSignificantCoeffY = ((1 << length) * (2 + (lastSigCoeffYPrefix & 1))) + cabac.DecodeBypassBits(length);
        }

        return (lastSignificantCoeffX, lastSignificantCoeffY);
    }

    // last_sig_coeff_x_prefix and last_sig_coeff_y_prefix (clause 9.3.4.2.3): ctxOffset and ctxShift
    private static void GetLastSigCoeffPrefixContext(int log2TrafoSize, int cIdx, out int ctxOffset, out int ctxShift)
    {
        if (cIdx is 0)
        {
            ctxOffset = (3 * (log2TrafoSize - 2)) + ((log2TrafoSize - 1) >> 2);
            ctxShift = (log2TrafoSize + 1) >> 2;
        }
        else
        {
            ctxOffset = 15;
            ctxShift = log2TrafoSize - 2;
        }
    }

    // scanIdx (clause 7.4.9.11): the scan order of a small block follows its intra prediction mode
    private readonly int GetScanIdx(int log2TrafoSize, int cIdx, int predModeIntra)
    {
        if (log2TrafoSize is 2 || (log2TrafoSize is 3 && (cIdx is 0 || _chromaArrayType is 3)))
        {
            if (predModeIntra is >= 6 and <= 14)
                return HevcScanOrder.Vertical;

            if (predModeIntra is >= 22 and <= 30)
                return HevcScanOrder.Horizontal;
        }

        return HevcScanOrder.Diagonal;
    }

    // The index in SigCtxTable of the 16 values of sigCtx of a sub-block
    private static int GetSigCtxIndex(int log2TrafoSize, int cIdx, int scanIdx, bool isNotFirstSubBlock, int prevCsbf)
        => (((((((((log2TrafoSize - 2) * 2) + (cIdx is 0 ? 0 : 1)) * 3) + scanIdx) * 2) + (isNotFirstSubBlock ? 1 : 0)) * 4) + prevCsbf) * 16;

    private static byte[] CreateSigCtxTable()
    {
        var table = new byte[GetSigCtxIndex(6, 0, 0, isNotFirstSubBlock: false, 0)];
        for (var log2TrafoSize = 2; log2TrafoSize <= 5; log2TrafoSize++)
        {
            for (var cIdx = 0; cIdx < 2; cIdx++)
            {
                for (var scanIdx = 0; scanIdx < 3; scanIdx++)
                {
                    var positionScan = HevcScanOrder.Get(2, scanIdx);
                    for (var subBlock = 0; subBlock < 2; subBlock++)
                    {
                        for (var prevCsbf = 0; prevCsbf < 4; prevCsbf++)
                        {
                            var index = GetSigCtxIndex(log2TrafoSize, cIdx, scanIdx, subBlock is not 0, prevCsbf);
                            for (var n = 0; n < 16; n++)
                            {
                                // GetSigCtx only depends on whether xS and yS are both zero. The last position of a 4x4 block
                                // is never read: it is the last significant coefficient when it is significant
                                var xP = HevcScanOrder.X(positionScan[n]);
                                var yP = HevcScanOrder.Y(positionScan[n]);
                                if (log2TrafoSize is 2 && (yP << 2) + xP >= HevcCabacTables.CtxIdxMap.Length)
                                    continue;

                                table[index + n] = (byte)GetSigCtx(log2TrafoSize, cIdx, scanIdx, subBlock, 0, xP, yP, prevCsbf);
                            }
                        }
                    }
                }
            }
        }

        return table;
    }

    // sigCtx of sig_coeff_flag (clause 9.3.4.2.5) for a block without the context of the blocks that have no transform
    private static int GetSigCtx(int log2TrafoSize, int cIdx, int scanIdx, int xS, int yS, int xP, int yP, int prevCsbf)
    {
        if (log2TrafoSize is 2)
            return HevcCabacTables.CtxIdxMap[(yP << 2) + xP];

        if ((xS | yS | xP | yP) is 0)
            return 0;

        // Equations 9-45 to 9-53
        var sigCtx = prevCsbf switch
        {
            0 => xP + yP is 0 ? 2 : xP + yP < 3 ? 1 : 0,
            1 => yP is 0 ? 2 : yP is 1 ? 1 : 0,
            2 => xP is 0 ? 2 : xP is 1 ? 1 : 0,
            _ => 2,
        };
        if (cIdx is 0)
        {
            if ((xS | yS) is not 0)
            {
                sigCtx += 3;
            }

            sigCtx += log2TrafoSize is 3 ? (scanIdx is HevcScanOrder.Diagonal ? 9 : 15) : 21;
        }
        else
        {
            sigCtx += log2TrafoSize is 3 ? 9 : 12;
        }

        return sigCtx;
    }

    // The context-coded bins of the next sub-block that has significant coefficients, in decoding order (clause 7.3.8.11):
    // coded_sub_block_flag of the sub-blocks before it, its sig_coeff_flag, coeff_abs_level_greater1_flag and
    // coeff_abs_level_greater2_flag. Returns the number of its significant coefficients, whose scan positions are in
    // Significant, the last one first; 0 after the last sub-block. The bins are decoded in a method that calls nothing
    // while it decodes, so that the registers of the arithmetic decoder stay in registers (HevcCabacEngine)
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ReadSubBlockFlags(scoped ref HevcResidualBlock block)
    {
        var i = block.SubBlock;
        ref var data = ref block.Cabac.BeginReadAhead();
        ref var transitions = ref HevcCabacTables.TransitionsReference;
        ref var contexts = ref unsafe(MemoryMarshal.GetReference(block.Cabac.Contexts));

        // 16 items, written at numSig, which is at most the number of scan positions read before
        ref var significant = ref unsafe(MemoryMarshal.GetReference(block.Significant));
        var engine = block.Cabac.Engine;
        var codedSubBlocks = block.CodedSubBlocks;
        var numSig = 0;
        int position;
        do
        {
            // The sub-block ( xS, yS ) is the bit yS * 8 + xS of codedSubBlocks: csbfCtx (clause 9.3.4.2.4) has the flags of
            // the sub-blocks on its right and below it, which are 0 outside the block
            position = block.SubBlockScan[i];
            var bit = ((position >> 1) & 0x38) | (position & 7);
            var prevCsbf = (int)((((codedSubBlocks >> 1) & 0x7F7F7F7F7F7F7F7F) >> bit) & 1) | (int)((((codedSubBlocks >> 8) >> bit) & 1) << 1);
            var first = 0;
            var n = 15;
            if (i == block.LastSubBlock)
            {
                n = block.LastScanPos;
                significant = (byte)n;
                first = 1;
                n--;
            }
            else if (i > 0)
            {
                var csbf = engine.DecodeDecision(ref unsafe(Unsafe.Add(ref contexts, block.CodedSubBlockContext + (prevCsbf is 0 ? 0 : 1))), ref transitions);
                engine.RefillUnchecked(ref data);
                if (csbf is 0)
                    continue;
            }

            codedSubBlocks |= 1UL << bit;

            // sig_coeff_flag (clause 9.3.4.2.5): SigCtxs has the 16 values of sigCtx of the 2 * 4 cases of a sub-block
            ref var sigCtxs = ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(block.SigCtxs), ((position is 0 ? 0 : 4) + prevCsbf) * 16));
            ref var sigContexts = ref unsafe(Unsafe.Add(ref contexts, block.SigCoeffContext));
            numSig = first;

            // The position is written in any case and kept when the flag is 1: the flags are hard to predict
            if (block.Log2TrafoSize is 2)
            {
                // Successive coefficients of a 4x4 block have different contexts (Table 9-50)
                for (; n > 0; n--)
                {
                    unsafe { Unsafe.Add(ref significant, numSig) = (byte)n; }
                    numSig += engine.DecodeDecision(ref unsafe(Unsafe.Add(ref sigContexts, (uint)Unsafe.Add(ref sigCtxs, n))), ref transitions);
                    engine.RefillUnchecked(ref data);
                }
            }
            else if (n > 0)
            {
                // A sub-block of a larger block has runs of coefficients of the same context
                uint sigCtx = unsafe(Unsafe.Add(ref sigCtxs, n));
                var transition = unsafe(Unsafe.Add(ref transitions, (uint)Unsafe.Add(ref sigContexts, sigCtx)));
                while (true)
                {
                    unsafe { Unsafe.Add(ref significant, numSig) = (byte)n; }
                    numSig += engine.DecodeDecision(ref transition, ref transitions);
                    engine.RefillUnchecked(ref data);
                    if (--n is 0)
                        break;

                    uint nextSigCtx = unsafe(Unsafe.Add(ref sigCtxs, n));
                    if (nextSigCtx != sigCtx)
                    {
                        unsafe { Unsafe.Add(ref sigContexts, sigCtx) = HevcCabacEngine.GetContext(transition); }
                        sigCtx = nextSigCtx;
                        transition = unsafe(Unsafe.Add(ref transitions, (uint)Unsafe.Add(ref sigContexts, sigCtx)));
                    }
                }

                unsafe { Unsafe.Add(ref sigContexts, sigCtx) = HevcCabacEngine.GetContext(transition); }
            }

            if (n is 0)
            {
                unsafe { Unsafe.Add(ref significant, numSig) = 0; }
                if (i > 0 && numSig is 0)
                {
                    // The sub-block is coded and none of its other coefficients is significant: sig_coeff_flag is inferred
                    numSig = 1;
                }
                else
                {
                    numSig += engine.DecodeDecision(ref unsafe(Unsafe.Add(ref sigContexts, (uint)sigCtxs)), ref transitions);
                    engine.RefillUnchecked(ref data);
                }
            }
        }
        while (numSig is 0 && --i >= 0);

        block.CodedSubBlocks = codedSubBlocks;
        block.SubBlock = i - 1;
        if (numSig is 0)
        {
            block.Cabac.EndReadAhead(engine);
            return 0;
        }

        // ctxSet of coeff_abs_level_greater1_flag (clause 9.3.4.2.6): one more when the last flag of the previous sub-block
        // that has some left greater1Ctx at 0
        var ctxSet = (i > 0 && block.IsLuma ? 2 : 0) + (block.HasGreater1 ? 1 : 0);
        ref var greater1Contexts = ref unsafe(Unsafe.Add(ref contexts, block.Greater1Context + (ctxSet * 4)));

        // The bit k of flags is coeff_abs_level_greater1_flag of the coefficient k, of the first 8 ones. greater1Ctx is 1, 2,
        // then 3 up to the first flag equal to 1, and 0 after it: two loops, so that the context of a bin does not depend on
        // the bin before it
        var count = Math.Min(numSig, 8);
        int flags;
        var k = 0;
        var greater1Ctx = 1;
        do
        {
            var flag = engine.DecodeDecision(ref unsafe(Unsafe.Add(ref greater1Contexts, greater1Ctx)), ref transitions);
            engine.RefillUnchecked(ref data);
            flags = flag << k;
            k++;
            greater1Ctx += greater1Ctx < 3 ? 1 : 0;
        }
        while (k < count && flags is 0);

        block.HasGreater1 = flags is not 0;
        var greater2Flag = 0;
        if (flags is not 0)
        {
            if (k < count)
            {
                var transition = unsafe(Unsafe.Add(ref transitions, (uint)greater1Contexts));
                do
                {
                    flags |= engine.DecodeDecision(ref transition, ref transitions) << k;
                    engine.RefillUnchecked(ref data);
                    k++;
                }
                while (k < count);

                greater1Contexts = HevcCabacEngine.GetContext(transition);
            }

            // coeff_abs_level_greater2_flag (clause 9.3.4.2.7): the first coefficient that is greater than 1
            greater2Flag = engine.DecodeDecision(ref unsafe(Unsafe.Add(ref contexts, block.Greater2Context + ctxSet)), ref transitions);
            engine.RefillUnchecked(ref data);
        }

        block.Greater1Flags = flags;
        block.Greater2Flag = greater2Flag;

        // The first coefficient of the sub-block
        block.SubBlockOffset = ((position >> 4) << (block.Log2TrafoSize + 2)) + ((position & 15) << 2);
        block.Cabac.EndReadAhead(engine);
        return numSig;
    }

    // The number of bypass bins that ReadCoefficientBins reads at once
    private const int BinCount = 40;

    // The bypass bins of the significant coefficients of a sub-block (clause 7.3.8.11): coeff_sign_flag and
    // coeff_abs_level_remaining. The bins are the binary digits of ivlOffset / ivlCurrRange (HevcCabacDecoder.DecodeBypassBits):
    // they are computed by groups of BinCount, from which the syntax elements are read, and the arithmetic decoder moves by
    // the number of bins that they have. Apart from StoreCoefficients, so that the values of the loop stay in registers
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReadCoefficientBins(scoped ref HevcResidualBlock block, int numSig)
    {
        ref var data = ref block.Cabac.BeginReadAhead();
        var engine = block.Cabac.Engine;
        engine.FillUnchecked(ref data);
        var quotient = (engine.Offset >> (HevcCabacEngine.Scale - BinCount)) / (engine.Range >> HevcCabacEngine.Scale);
        var bins = quotient << (64 - BinCount);

        // coeff_sign_flag: the sign of the last coefficient of the sub-block in decoding order is hidden in the parity of the
        // sum of the levels when the first and the last one are more than 3 scan positions apart
        var signHidden = block.SignHidingAllowed && block.Significant[0] - block.Significant[numSig - 1] > 3;
        var used = signHidden ? numSig - 1 : numSig;
        var signs = bins & ~(ulong.MaxValue >> used);
        bins <<= used;

        // coeff_abs_level_remaining (clause 9.3.3.11), in the order of the coefficients, of those whose baseLevel is the
        // largest that the flags give: the first 8 coefficients greater than 1 but the first one, which has it when it is
        // greater than 2, and the coefficients after the first 8 ones. The bit k of escapes is set for the coefficient k
        var flags = block.Greater1Flags;
        var firstGreater1 = flags & -flags;
        var escapes = ((flags & ~firstGreater1) | (firstGreater1 * block.Greater2Flag) | ~0xFF) & ((1 << numSig) - 1);

        // baseLevel of each coefficient k in the bits 2k and 2k + 1 (Equation 7-80 without coeff_abs_level_remaining): 1, plus
        // its coeff_abs_level_greater1_flag, plus coeff_abs_level_greater2_flag for the first coefficient greater than 1. The
        // bits k of flags move to the bits 2k, and the square of 1 << k is 1 << 2k
        var baseLevels = (flags | (flags << 4)) & 0x0F0F;
        baseLevels = (baseLevels | (baseLevels << 2)) & 0x3333;
        baseLevels = (baseLevels | (baseLevels << 1)) & 0x5555;
        baseLevels += 0x5555_5555 + (firstGreater1 * firstGreater1 * block.Greater2Flag);
        block.BaseLevels = baseLevels;

        // The value of the coefficient k of the 16 ones: k is the index of a bit of escapes
        Debug.Assert(block.Remaining.Length is 16 && numSig <= 16);
        ref var remaining = ref unsafe(MemoryMarshal.GetReference(block.Remaining));
        unsafe
        {
            Vector128<int>.Zero.StoreUnsafe(ref remaining);
            Vector128<int>.Zero.StoreUnsafe(ref remaining, 4);
            Vector128<int>.Zero.StoreUnsafe(ref remaining, 8);
            Vector128<int>.Zero.StoreUnsafe(ref remaining, 12);
        }

        // cRiceParam of a coeff_abs_level_remaining that is out of range: it is reported after the loop, which calls nothing
        var invalidRiceParam = -1;
        var sum = 0;
        if (escapes is not 0)
        {
            block.Tools |= HevcTools.EscapeCoefficients;
            var cLastAbsLevel = 0;
            var cLastRiceParam = 0;
            var maxRiceParam = 4;
            if (block.PersistentRice)
            {
                // Equation 9-22
                cLastRiceParam = (int)((block.StatCoeff >> (block.SbType * 8)) & 0xFF) / 4;
                maxRiceParam = int.MaxValue;
            }

            var pending = escapes;
            do
            {
                // Equations 9-24 and 9-25
                var cRiceParam = Math.Min(cLastRiceParam + (cLastAbsLevel > 3 * (1 << cLastRiceParam) ? 1 : 0), maxRiceParam);

                // The prefix is a unary code, ended by a 0, and the suffix has cRiceParam bins, and one more for each bin of
                // the prefix after the third one
                var prefix = BitOperations.LeadingZeroCount(~bins);
                var suffixLength = cRiceParam + (prefix > 3 ? prefix - 3 : 0);
                var length = prefix + 1 + suffixLength;
                if (length > BinCount - used)
                {
                    // The bins of the next group start with this syntax element
                    engine.Offset = (engine.Offset << used) - ((quotient >> (BinCount - used)) * engine.Range);
                    engine.ExtraBits -= used;

                    // A code longer than a group has a value that is out of range
                    if (used is 0)
                    {
                        invalidRiceParam = cRiceParam;
                        break;
                    }

                    used = 0;
                    engine.FillUnchecked(ref data);
                    quotient = (engine.Offset >> (HevcCabacEngine.Scale - BinCount)) / (engine.Range >> HevcCabacEngine.Scale);
                    bins = quotient << (64 - BinCount);
                    continue;
                }

                var suffix = (long)((((bins << prefix) << 1) >> 1) >> (63 - suffixLength));
                var value = ((prefix <= 3 ? prefix : (1L << (prefix - 3)) + 2) << cRiceParam) + suffix;
                if (value > HevcCabacDecoder.MaxCoeffAbsLevelRemaining)
                {
                    invalidRiceParam = cRiceParam;
                    break;
                }

                bins <<= length;
                used += length;
                var k = BitOperations.TrailingZeroCount(pending);
                unsafe { Unsafe.Add(ref remaining, k) = (int)value; }
                pending &= pending - 1;
                sum += (int)value;
                cLastAbsLevel = ((baseLevels >> (2 * k)) & 3) + (int)value;
                cLastRiceParam = cRiceParam;
            }
            while (pending is not 0);
        }

        if (signHidden)
        {
            // The parity of the sum of the levels: the one of the sum of their baseLevel is the one of the number of odd ones
            block.Tools |= HevcTools.SignDataHiding;
            sum += BitOperations.PopCount((uint)baseLevels & (0x5555_5555u >> (32 - (2 * numSig))));
            signs |= (ulong)(sum & 1) << (64 - numSig);
        }

        block.Signs = signs;
        engine.Offset = (engine.Offset << used) - ((quotient >> (BinCount - used)) * engine.Range);
        engine.ExtraBits -= used;
        block.Cabac.EndReadAhead(engine);
        if (invalidRiceParam >= 0)
            ThrowInvalidRemaining(block.Cabac, invalidRiceParam);

        if (block.PersistentRice && escapes is not 0)
        {
            UpdateStatCoeff(ref block, block.Remaining[BitOperations.TrailingZeroCount(escapes)]);
        }
    }

    // The transform coefficient levels of a sub-block, from the bins that ReadCoefficientBins read, scaled (clause 8.6.3) when
    // the coding unit does not bypass the scaling
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StoreCoefficients(scoped ref HevcResidualBlock block, int numSig)
    {
        var significant = block.Significant[..numSig];
        ReadOnlySpan<int> remaining = block.Remaining[..numSig];
        var coefficients = block.Coefficients;
        var positionScan = block.PositionScan;
        var m = block.ScalingFactors;
        var log2TrafoSize = block.Log2TrafoSize;
        var subBlockOffset = block.SubBlockOffset;
        var baseLevels = block.BaseLevels;
        var signs = block.Signs;
        var levelScale = block.LevelScale;
        var rounding = block.Rounding;
        var bdShift = block.BdShift;
        var uniform = block.Scaled && m.IsEmpty;
        for (var k = 0; k < significant.Length; k++)
        {
            // The signs are hard to predict: -1 when the level is negative
            var absLevel = (baseLevels & 3) + remaining[k];
            baseLevels >>= 2;
            var negative = (int)((long)signs >> 63);
            signs <<= 1;

            // Clause 7.4.9.11: a transform coefficient level is in the range of CoeffMinY to CoeffMaxY
            var level = (absLevel ^ negative) - negative;
            if (level != (short)level)
                throw HevcErrors.Invalid("a transform coefficient level is out of range.");

            var position = positionScan[significant[k]];
            var index = subBlockOffset + (HevcScanOrder.Y(position) << log2TrafoSize) + HevcScanOrder.X(position);
            if (uniform)
            {
                coefficients[index] = (short)Math.Clamp(((level * levelScale) + rounding) >> bdShift, HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax);
            }
            else
            {
                coefficients[index] = block.Scaled
                    ? (short)Math.Clamp(((level * m[index] * levelScale) + rounding) >> bdShift, HevcInverseTransform.CoeffMin, HevcInverseTransform.CoeffMax)
                    : (short)level;
            }
        }
    }

    // Reports the error of a coeff_abs_level_remaining that starts at the next bin and that is out of range, or whose bins are
    // past the end of the data
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidRemaining(HevcCabacDecoder cabac, int cRiceParam)
    {
        cabac.DecodeCoeffAbsLevelRemaining(cRiceParam);
        throw HevcErrors.Invalid("a transform coefficient level is out of range.");
    }

    // Equation 9-23
    private static void UpdateStatCoeff(scoped ref HevcResidualBlock levels, int coeffAbsLevelRemaining)
    {
        var shift = levels.SbType * 8;
        var statCoeff = (int)((levels.StatCoeff >> shift) & 0xFF);
        if (coeffAbsLevelRemaining >= 3 << (statCoeff / 4))
        {
            statCoeff++;
        }
        else if (2 * coeffAbsLevelRemaining < 1 << (statCoeff / 4) && statCoeff > 0)
        {
            statCoeff--;
        }

        levels.StatCoeff = (levels.StatCoeff & ~(0xFFu << shift)) | ((uint)statCoeff << shift);
        levels.Tools |= HevcTools.PersistentRiceAdaptation;
    }

    // The state of the parsing of a transform block: what its sub-blocks have in common, and the sub-block being read
    [StructLayout(LayoutKind.Auto)]
    private ref struct HevcResidualBlock
    {
        public HevcCabacDecoder Cabac;

        // The next sub-block to read and the last one that has a significant coefficient, in scan order, and its last scan
        // position
        public int SubBlock;
        public int LastSubBlock;
        public int LastScanPos;
        public ReadOnlySpan<byte> SubBlockScan;

        // coded_sub_block_flag of the sub-block ( xS, yS ): the bit yS * 8 + xS
        public ulong CodedSubBlocks;

        // sigCtx of the 16 scan positions of a sub-block, for the first sub-block or another one and each prevCsbf
        // (GetSigCtxIndex)
        public ReadOnlySpan<byte> SigCtxs;

        // ctxIdx of the first context of each syntax element for the colour component
        public int CodedSubBlockContext;
        public int SigCoeffContext;
        public int Greater1Context;
        public int Greater2Context;
        public bool IsLuma;

        // Whether the last sub-block read has a coeff_abs_level_greater1_flag equal to 1
        public bool HasGreater1;

        // The sub-block: the scan positions of its significant coefficients in decoding order, their flags, and the index in
        // the block of its first coefficient
        public Span<byte> Significant;
        public int Greater1Flags;
        public int Greater2Flag;
        public int SubBlockOffset;

        // baseLevel of its coefficient k in the bits 2k and 2k + 1, and its sign in the bit 63 - k
        public int BaseLevels;
        public ulong Signs;

        // The rows of the block: TransCoeffLevel, or the scaled transform coefficients d (ResidualCoding)
        public Span<short> Coefficients;

        // The positions of a sub-block in scan order
        public ReadOnlySpan<byte> PositionScan;

        // m[ x ][ y ] of the scaling list, empty when it is 16 for every coefficient (LevelScale is then multiplied by 16)
        public ReadOnlySpan<byte> ScalingFactors;

        // coeff_abs_level_remaining of the 16 coefficients of a sub-block: 0 for those that do not have it
        public Span<int> Remaining;

        public long LevelScale;
        public long Rounding;
        public int BdShift;
        public int Log2TrafoSize;

        // false for a coding unit that bypasses the scaling and the transform
        public bool Scaled;
        public bool SignHidingAllowed;
        public bool PersistentRice;
        public int SbType;

        // StatCoeff of the four sbType (Equation 9-23), and the coding tools that the levels use
        public uint StatCoeff;
        public HevcTools Tools;
    }
}
