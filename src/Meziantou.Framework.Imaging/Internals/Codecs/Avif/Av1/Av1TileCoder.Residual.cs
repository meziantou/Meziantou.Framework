using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>The residual of a block (AV1 specification, sections 5.11.34 to 5.11.41, 5.11.47 and 5.11.48).</content>
internal ref partial struct Av1TileCoder
{
    private const int TxClass2D = Av1Constants.TxClass2d;

    private enum ResidualOperation
    {
        Decode,
        Search,
        Estimate,
        Replay,
    }

    // Section 5.11.34 "Residual syntax"
    private void Residual() => Residual(ResidualOperation.Decode, planeMask: 0b111);

    // The transform blocks of the planes of planeMask, in the order of the residual syntax. The decoder reads and
    // reconstructs them; the encoder searches their coefficients, or writes the ones it recorded
    private void Residual(ResidualOperation operation, int planeMask)
    {
        var qIndex = _header.GetQIndex(_segmentId, _currentQIndex);
        if (qIndex != _qIndex)
        {
            _qIndex = qIndex;
            ComputeQuantizers();
        }

        var widthChunks = Math.Max(1, BlockWidth(_miSize) >> 6);
        var heightChunks = Math.Max(1, BlockHeight(_miSize) >> 6);
        var miSizeChunk = widthChunks > 1 || heightChunks > 1 ? Av1Constants.Block64x64 : _miSize;
        for (var chunkY = 0; chunkY < heightChunks; chunkY++)
        {
            for (var chunkX = 0; chunkX < widthChunks; chunkX++)
            {
                for (var plane = 0; plane < 1 + (_hasChroma ? 2 : 0); plane++)
                {
                    if (((planeMask >> plane) & 1) is 0)
                        continue;

                    var txSz = _lossless ? Av1Constants.Tx4x4 : GetTxSize(plane, _txSize);
                    var stepX = Av1Tables.TxWidth[txSz] >> 2;
                    var stepY = Av1Tables.TxHeight[txSz] >> 2;
                    var planeSz = GetPlaneResidualSize(miSizeChunk, plane);
                    var num4x4W = Av1Tables.Num4x4BlocksWide[planeSz];
                    var num4x4H = Av1Tables.Num4x4BlocksHigh[planeSz];
                    var subX = plane > 0 ? _subX : 0;
                    var subY = plane > 0 ? _subY : 0;
                    if (_isInter && !_lossless && plane is 0)
                    {
                        var miRowChunk = _miRow + (chunkY << 4);
                        var miColChunk = _miCol + (chunkX << 4);
                        TransformTree(operation, miColChunk * Av1Constants.MiSize, miRowChunk * Av1Constants.MiSize, num4x4W * 4, num4x4H * 4);
                        continue;
                    }

                    var baseXBlock = (_miCol >> subX) * Av1Constants.MiSize;
                    var baseYBlock = (_miRow >> subY) * Av1Constants.MiSize;
                    for (var y = 0; y < num4x4H; y += stepY)
                    {
                        for (var x = 0; x < num4x4W; x += stepX)
                        {
                            var blockX = x + ((chunkX << 4) >> subX);
                            var blockY = y + ((chunkY << 4) >> subY);
                            switch (operation)
                            {
                                case ResidualOperation.Decode:
                                    TransformBlock(plane, baseXBlock, baseYBlock, txSz, blockX, blockY);
                                    break;
                                case ResidualOperation.Search:
                                    SearchTransformBlock(plane, baseXBlock, baseYBlock, txSz, blockX, blockY);
                                    break;
                                case ResidualOperation.Estimate:
                                    EstimateTransformBlock(plane, baseXBlock, baseYBlock, txSz, blockX, blockY);
                                    break;
                                default:
                                    ReplayTransformBlock(plane, baseXBlock, baseYBlock, txSz, blockX, blockY);
                                    break;
                            }
                        }
                    }
                }
            }
        }
    }

    // Section 5.11.37 "Get TX size function"
    private readonly int GetTxSize(int plane, int txSz)
    {
        if (plane is 0)
            return txSz;

        var uvTx = Av1Tables.MaxTxSizeRect[GetPlaneResidualSize(_miSize, plane)];
        if (Av1Tables.TxWidth[uvTx] is 64 || Av1Tables.TxHeight[uvTx] is 64)
        {
            if (Av1Tables.TxWidth[uvTx] is 16)
                return Av1Constants.Tx16x32;

            if (Av1Tables.TxHeight[uvTx] is 16)
                return Av1Constants.Tx32x16;

            return Av1Constants.Tx32x32;
        }

        return uvTx;
    }

    // Section 5.11.35 "Transform block syntax"
    private void TransformBlock(int plane, int baseX, int baseY, int txSz, int x, int y)
    {
        var startX = baseX + (4 * x);
        var startY = baseY + (4 * y);
        if (!IsTransformBlockInFrame(plane, startX, startY))
            return;

        PredictTransformBlock(plane, txSz, startX, startY, x, y);
        if (!_skip)
        {
            var eob = Coeffs(plane, startX, startY, txSz, out var coefficientCount, out var rows, out var columns, out var magnitudes);
            if (eob > 0)
            {
                ref readonly var arrays = ref GetPlaneArrays(plane);
                var dequant = _scratch.Dequant;
                Av1Reconstruction.ReconstructDequantized(arrays.Samples, arrays.Stride, startX, startY, dequant, eob, _scratch.Transform, txSz, _planeTxType, _lossless, _bitDepth, rows, columns, magnitudes);

                // Dequant is zero between the blocks
                foreach (var entry in _scratch.CoefficientList[..coefficientCount])
                {
                    dequant[entry & 0xFFFF] = 0;
                }
            }
        }

        FinishTransformBlock(plane, txSz, startX, startY);
    }

    // The transform blocks that start outside the frame are not coded
    private readonly bool IsTransformBlockInFrame(int plane, int startX, int startY)
    {
        ref readonly var arrays = ref GetPlaneArrays(plane);
        return startX < arrays.MaxX && startY < arrays.MaxY;
    }

    // The prediction of a transform block of a block that is not inter (section 5.11.35): the palette, or the intra
    // prediction and the chroma from luma prediction
    private void PredictTransformBlock(int plane, int txSz, int startX, int startY, int x, int y)
    {
        ref readonly var arrays = ref GetPlaneArrays(plane);
        var subX = arrays.SubsamplingX;
        var subY = arrays.SubsamplingY;
        var row = (startY << subY) >> Av1Constants.MiSizeLog2;
        var col = (startX << subX) >> Av1Constants.MiSizeLog2;
        var subBlockMiRow = row & _sbMask;
        var subBlockMiCol = col & _sbMask;
        var stepX = Av1Tables.TxWidth[txSz] >> Av1Constants.MiSizeLog2;
        var stepY = Av1Tables.TxHeight[txSz] >> Av1Constants.MiSizeLog2;
        var samples = arrays.Samples;
        var stride = arrays.Stride;
        var blockDecoded = arrays.BlockDecoded;
        if (!_isInter)
        {
            if ((plane is 0 && _paletteSizeY is not 0) || (plane is not 0 && _paletteSizeUv is not 0))
            {
                PredictPalette(samples, stride, plane, startX, startY, x, y, txSz);
            }
            else
            {
                var isCfl = plane > 0 && _uvMode is Av1Constants.UvCflPred;
                int mode;
                if (plane is 0)
                {
                    mode = _yMode;
                }
                else
                {
                    mode = isCfl ? Av1Constants.DcPred : _uvMode;
                }

                var log2W = Av1Tables.TxWidthLog2[txSz];
                var log2H = Av1Tables.TxHeightLog2[txSz];
                var haveLeft = (plane is 0 ? _availL : _availLChroma) || x > 0;
                var haveAbove = (plane is 0 ? _availU : _availUChroma) || y > 0;
                var haveAboveRight = blockDecoded[BlockDecodedIndex((subBlockMiRow >> subY) - 1, (subBlockMiCol >> subX) + stepX)] is not 0;
                var haveBelowLeft = blockDecoded[BlockDecodedIndex((subBlockMiRow >> subY) + stepY, (subBlockMiCol >> subX) - 1)] is not 0;
                var parameters = new Av1IntraPredictor.Parameters(
                    _bitDepth,
                    mode,
                    plane is 0 ? _angleDeltaY : _angleDeltaUv,
                    plane is 0 && _useFilterIntra ? _filterIntraMode : -1,
                    _sequence.EnableIntraEdgeFilter,
                    _sequence.EnableIntraEdgeFilter && IsDirectionalMode(mode) && GetFilterType(plane));
                Av1IntraPredictor.Predict(samples, stride, startX, startY, haveLeft, haveAbove, haveAboveRight, haveBelowLeft, log2W, log2H, arrays.MaxX - 1, arrays.MaxY - 1, parameters);
                if (isCfl)
                {
                    Av1Reconstruction.PredictChromaFromLuma(_plane0.Samples, _plane0.Stride, samples, stride, startX, startY, txSz, plane is 1 ? _cflAlphaU : _cflAlphaV, _subX, _subY, _maxLumaW, _maxLumaH, _bitDepth, _scratch.Cfl);
                }
            }

            if (plane is 0)
            {
                _maxLumaW = startX + (stepX * 4);
                _maxLumaH = startY + (stepY * 4);
            }
        }
    }

    // The end of the transform block syntax: the transform size that the loop filter reads, and the blocks that the intra
    // prediction of the following blocks may read
    private readonly void FinishTransformBlock(int plane, int txSz, int startX, int startY)
    {
        ref readonly var arrays = ref GetPlaneArrays(plane);
        var subX = arrays.SubsamplingX;
        var subY = arrays.SubsamplingY;
        var row = (startY << subY) >> Av1Constants.MiSizeLog2;
        var col = (startX << subX) >> Av1Constants.MiSizeLog2;
        var subBlockMiRow = row & _sbMask;
        var subBlockMiCol = col & _sbMask;
        var stepX = Av1Tables.TxWidth[txSz] >> Av1Constants.MiSizeLog2;
        var stepY = Av1Tables.TxHeight[txSz] >> Av1Constants.MiSizeLog2;
        var blockDecoded = arrays.BlockDecoded;
        var loopFilterTxSizes = arrays.LoopFilterTxSizes;
        var planeMiCols = _miCols >> subX;
        var planeMiRows = _miRows >> subY;
        var planeCol = col >> subX;
        var planeRow = row >> subY;
        FillBlock(loopFilterTxSizes, (planeRow * _miCols) + planeCol, _miCols, Math.Min(planeMiCols - planeCol, stepX), Math.Min(planeMiRows - planeRow, stepY), (byte)txSz);
        FillBlock(blockDecoded, BlockDecodedIndex(subBlockMiRow >> subY, subBlockMiCol >> subX), Av1TileScratch.BlockDecodedStride, stepX, stepY, 1);
    }

    // Section 7.11.2.8 "Intra filter type process"
    private readonly bool GetFilterType(int plane)
    {
        var aboveSmooth = false;
        var leftSmooth = false;
        if (plane is 0 ? _availU : _availUChroma)
        {
            var r = _miRow - 1;
            var c = _miCol;
            if (plane > 0)
            {
                if (_subX is 1 && (_miCol & 1) is 0)
                    c++;

                if (_subY is 1 && (_miRow & 1) is not 0)
                    r--;
            }

            aboveSmooth = IsSmooth(r, c, plane);
        }

        if (plane is 0 ? _availL : _availLChroma)
        {
            var r = _miRow;
            var c = _miCol - 1;
            if (plane > 0)
            {
                if (_subX is 1 && (_miCol & 1) is not 0)
                    c--;

                if (_subY is 1 && (_miRow & 1) is 0)
                    r++;
            }

            leftSmooth = IsSmooth(r, c, plane);
        }

        return aboveSmooth || leftSmooth;
    }

    private readonly bool IsSmooth(int row, int col, int plane)
    {
        // The block that holds the chroma samples of a sub-8x8 luma block may be outside the frame
        if (row >= _miRows || col >= _miCols)
            return false;

        var index = MiIndex(row, col);
        int mode;
        if (plane is 0)
        {
            mode = _yModes[index];
        }
        else
        {
            if ((_flags[index] & Av1FrameState.IsInterFlag) is not 0)
                return false;

            mode = _uvModes[index];
        }

        return mode is Av1Constants.SmoothPred or Av1Constants.SmoothVPred or Av1Constants.SmoothHPred;
    }

    // get_dc_quant( plane ) and get_ac_quant( plane ) for the block (section 7.12.2)
    private readonly void GetQuantizers(int plane, out int dcQuantizer, out int acQuantizer)
    {
        dcQuantizer = _quantizers[2 * plane];
        acQuantizer = _quantizers[(2 * plane) + 1];
    }

    // The quantizers of the planes for _qIndex, which most of the blocks of a frame share
    private void ComputeQuantizers()
    {
        _quantizers[0] = Av1Reconstruction.GetDcQuantizer(_qIndex + _header.DeltaQYDc, _bitDepth);
        _quantizers[1] = Av1Reconstruction.GetAcQuantizer(_qIndex, _bitDepth);
        _quantizers[2] = Av1Reconstruction.GetDcQuantizer(_qIndex + _header.DeltaQUDc, _bitDepth);
        _quantizers[3] = Av1Reconstruction.GetAcQuantizer(_qIndex + _header.DeltaQUAc, _bitDepth);
        _quantizers[4] = Av1Reconstruction.GetDcQuantizer(_qIndex + _header.DeltaQVDc, _bitDepth);
        _quantizers[5] = Av1Reconstruction.GetAcQuantizer(_qIndex + _header.DeltaQVAc, _bitDepth);
    }

    // The quantizer matrix of the transform size for the plane, or an empty span when no matrix applies
    private readonly ReadOnlySpan<byte> GetQuantizerMatrix(int plane, int txSz)
    {
        if (!_header.UsingQmatrix || _lossless)
            return [];

        var level = plane switch
        {
            0 => _header.QmY,
            1 => _header.QmU,
            _ => _header.QmV,
        };

        return level < 15 ? Av1Tables.QuantizerMatrix[((((level * 2) + (plane > 0 ? 1 : 0)) * Av1Constants.QmTotalSize) + Av1Tables.QmOffset[txSz])..] : [];
    }

    // Quant holds the coefficients of the eob first positions of the scan order of the transform block; the other entries
    // are not read
    private readonly void Reconstruct(Span<ushort> samples, int stride, int plane, int startX, int startY, int txSz, int eob)
    {
        GetQuantizers(plane, out var dcQuantizer, out var acQuantizer);
        var quantizerMatrix = GetQuantizerMatrix(plane, txSz);
        Av1Reconstruction.Reconstruct(samples, stride, startX, startY, _scratch.Quant, GetScan(txSz, _planeTxType), eob, _scratch.Transform, txSz, _planeTxType, _lossless, _bitDepth, dcQuantizer, acQuantizer, quantizerMatrix);
    }

    // Section 5.11.39 "Coefficients syntax". The levels are read with the contexts of a level map that packs each level
    // with its value clamped to 3 (PackedLevels), the coefficients whose level is not zero are listed in CoefficientList, and
    // the signs and the Golomb parts are read with their dequantization (section 7.12.3) into Dequant: rows and columns are
    // bounds of the rows and columns of the coefficients that are not zero, and magnitudes one of the sum of their magnitudes
    private int Coeffs(int plane, int startX, int startY, int txSz, out int coefficientCount, out int rows, out int columns, out int magnitudes)
    {
        var x4 = startX >> 2;
        var y4 = startY >> 2;
        var w4 = Av1Tables.TxWidth[txSz] >> 2;
        var h4 = Av1Tables.TxHeight[txSz] >> 2;
        var txSzCtx = (Av1Tables.TxSizeSqr[txSz] + Av1Tables.TxSizeSqrUp[txSz] + 1) >> 1;
        var ptype = plane > 0 ? 1 : 0;

        ref readonly var arrays = ref GetPlaneArrays(plane);
        var maxX4 = arrays.MaxX >> 2;
        var maxY4 = arrays.MaxY >> 2;

        var eob = 0;
        var culLevel = 0;
        var dcCategory = 0;
        coefficientCount = 0;
        rows = 0;
        columns = 0;
        magnitudes = 0;
        var allZero = ReadSymbol(Av1CdfLayout.TxbSkip + (((txSzCtx * Av1Constants.TxbSkipContexts) + GetAllZeroContext(plane, x4, y4, w4, h4, maxX4, maxY4)) * Av1CdfLayout.TxbSkipSize), Av1CdfLayout.TxbSkipSize) is not 0;
        if (allZero)
        {
            if (plane is 0)
                SetTxTypes(x4, y4, w4, h4, Av1Constants.DctDct);
        }
        else
        {
            if (plane is 0)
                TransformType(x4, y4, txSz);

            _planeTxType = ComputeTxType(plane, txSz, x4, y4);
            if (_planeTxType is Av1Constants.Idtx)
                _scratch.Tools |= Av1Tools.IdentityTransform;

            if (Av1Tables.TxSizeSqrUp[txSz] is Av1Constants.Tx64x64)
                _scratch.Tools |= Av1Tools.Transform64;

            var scan = GetScan(txSz, _planeTxType);
            var txClass = GetTxClass(_planeTxType);
            var eobMultisize = Math.Min((int)Av1Tables.TxWidthLog2[txSz], 5) + Math.Min((int)Av1Tables.TxHeightLog2[txSz], 5) - 4;
            var eobCtx = txClass is TxClass2D ? 0 : 1;
            var (eobPtOffset, eobPtSize) = eobMultisize switch
            {
                0 => (Av1CdfLayout.EobPt16 + (((ptype * 2) + eobCtx) * Av1CdfLayout.EobPt16Size), Av1CdfLayout.EobPt16Size),
                1 => (Av1CdfLayout.EobPt32 + (((ptype * 2) + eobCtx) * Av1CdfLayout.EobPt32Size), Av1CdfLayout.EobPt32Size),
                2 => (Av1CdfLayout.EobPt64 + (((ptype * 2) + eobCtx) * Av1CdfLayout.EobPt64Size), Av1CdfLayout.EobPt64Size),
                3 => (Av1CdfLayout.EobPt128 + (((ptype * 2) + eobCtx) * Av1CdfLayout.EobPt128Size), Av1CdfLayout.EobPt128Size),
                4 => (Av1CdfLayout.EobPt256 + (((ptype * 2) + eobCtx) * Av1CdfLayout.EobPt256Size), Av1CdfLayout.EobPt256Size),
                5 => (Av1CdfLayout.EobPt512 + (ptype * Av1CdfLayout.EobPt512Size), Av1CdfLayout.EobPt512Size),
                _ => (Av1CdfLayout.EobPt1024 + (ptype * Av1CdfLayout.EobPt1024Size), Av1CdfLayout.EobPt1024Size),
            };

            var eobPt = 1 + ReadSymbol(eobPtOffset, eobPtSize);

            eob = eobPt < 2 ? eobPt : (1 << (eobPt - 2)) + 1;
            var eobShift = Math.Max(-1, eobPt - 3);
            if (eobShift >= 0)
            {
                var eobExtra = ReadSymbol(Av1CdfLayout.EobExtra + (((((txSzCtx * Av1Constants.PlaneTypes) + ptype) * Av1Constants.EobCoefContexts) + (eobPt - 3)) * Av1CdfLayout.EobExtraSize), Av1CdfLayout.EobExtraSize);
                if (eobExtra is not 0)
                    eob += 1 << eobShift;

                // The eobShift bits below it, the most significant first
                if (eobShift > 0)
                    eob += ReadLiteral(eobShift);
            }

            var adjTxSz = Av1Tables.AdjustedTxSize[txSz];
            var bwl = Av1Tables.TxWidthLog2[adjTxSz];
            var width = 1 << bwl;
            var height = Av1Tables.TxHeight[adjTxSz];
            var coeffBaseOffset = Av1CdfLayout.CoeffBase + ((((txSzCtx * Av1Constants.PlaneTypes) + ptype) * Av1Constants.SigCoefContexts) * Av1CdfLayout.CoeffBaseSize);
            var coeffBaseEobOffset = Av1CdfLayout.CoeffBaseEob + ((((txSzCtx * Av1Constants.PlaneTypes) + ptype) * Av1Constants.SigCoefContextsEob) * Av1CdfLayout.CoeffBaseEobSize);
            var coeffBrOffset = Av1CdfLayout.CoeffBr + ((((Math.Min(txSzCtx, Av1Constants.Tx32x32) * Av1Constants.PlaneTypes) + ptype) * Av1Constants.LevelContexts) * Av1CdfLayout.CoeffBrSize);
            // The rows of the map have the stride of the widest blocks, so the neighbors of a position are at constant offsets
            var levelStride = Av1CoefficientContexts.LevelStride;
            var levels = _scratch.LevelMap[..((height + Av1TileScratch.LevelMapPadding) * levelStride)];
            levels.Clear();
            var lastPos = scan[eob - 1];
            var lastRow = lastPos >> bwl;
            var lastCol = lastPos & (width - 1);
            var lastLevel = ReadSymbol(coeffBaseEobOffset + (GetCoeffBaseEobContext(eob - 1, width, height) * Av1CdfLayout.CoeffBaseEobSize), Av1CdfLayout.CoeffBaseEobSize) + 1;
            if (lastLevel > Av1Constants.NumBaseLevels)
            {
                // The map is empty: the neighbors read as zero in either form
                var ctx = GetCoeffBrContext(levels, txClass, levelStride, lastRow, lastCol);
                for (var idx = 0; idx < Av1Constants.CoeffBaseRange / (Av1Constants.BrCdfSize - 1); idx++)
                {
                    var coeffBr = ReadSymbol(coeffBrOffset + (ctx * Av1CdfLayout.CoeffBrSize), Av1CdfLayout.CoeffBrSize);
                    lastLevel += coeffBr;
                    if (coeffBr < Av1Constants.BrCdfSize - 1)
                        break;
                }
            }

            levels[(lastRow * levelStride) + lastCol] = txClass is TxClass2D ? (byte)(lastLevel | (Math.Min(lastLevel, 3) << 6)) : PackedLevels[lastLevel];
            var list = _scratch.CoefficientList;
            list[0] = lastPos | (lastLevel << 16);
            coefficientCount = 1;
            if (eob > 1)
            {
                if (txClass is not TxClass2D)
                {
                    coefficientCount = ReadLevels(_symbols, _cdf, scan, eob - 1, levels, list, txSz, txClass, bwl, coeffBaseOffset, coeffBrOffset);
                }
                else
                {
                    coefficientCount = ReadLevels2D(_symbols, _cdf, Av1CoefficientContexts.GetScanEntries(txSz), eob - 1, _scratch.LevelMap, list, coeffBaseOffset, coeffBrOffset);
                }
            }

            culLevel = Math.Min(63, ReadSignsAndDequantize(plane, txSz, list[..coefficientCount], arrays.AboveDc, arrays.LeftDc, x4, y4, w4, h4, maxX4, maxY4, out dcCategory, out var positions, out magnitudes));
            rows = (positions >> bwl) + 1;
            columns = (positions & (width - 1)) + 1;
        }

        SetCoefficientContexts(arrays.AboveLevels, arrays.AboveDc, arrays.LeftLevels, arrays.LeftDc, x4, y4, w4, h4, culLevel, dcCategory);
        return eob;
    }

    // The signs and the Golomb parts of the coefficients of the list, from the first to the last in the scan order, and their
    // dequantization into Dequant. Returns the sum of the levels (culLevel before its clamp), the DC category, and the OR of
    // the positions: its row and column bits bound those of every coefficient, and a bound of the sum of the magnitudes of the
    // dequantized coefficients
    private readonly int ReadSignsAndDequantize(int plane, int txSz, ReadOnlySpan<int> list, ReadOnlySpan<byte> aboveDc, ReadOnlySpan<byte> leftDc, int x4, int y4, int w4, int h4, int maxX4, int maxY4, out int dcCategory, out int positions, out int magnitudes)
    {
        GetQuantizers(plane, out var dcQuantizer, out var acQuantizer);
        var quantizerMatrix = GetQuantizerMatrix(plane, txSz);
        var useMatrix = !quantizerMatrix.IsEmpty && _planeTxType < Av1Constants.Idtx;
        var dqShift = BitOperations.Log2((uint)Av1Reconstruction.GetDequantizationDenominator(txSz));
        var min = -(1 << (7 + _bitDepth));
        var max = (1 << (7 + _bitDepth)) - 1;
        var dequant = _scratch.Dequant;
        var culLevel = 0;
        dcCategory = 0;
        magnitudes = 0;
        var k = list.Length - 1;
        if ((list[k] & 0xFFFF) is 0)
        {
            // The DC coefficient, first in the scan order, has a context for its sign
            var ctx = GetDcSignContext(aboveDc, leftDc, x4, y4, w4, h4, maxX4, maxY4);
            var sign = ReadSymbol(Av1CdfLayout.DcSign + (((plane > 0 ? Av1Constants.DcSignContexts : 0) + ctx) * Av1CdfLayout.DcSignSize), Av1CdfLayout.DcSignSize);
            var value = list[k] >> 16;
            if (value > Av1Constants.NumBaseLevels + Av1Constants.CoeffBaseRange)
                value = ReadGolomb(_symbols);

            if (value > 0)
                dcCategory = sign is not 0 ? 1 : 2;

            value &= 0xFFFFF;
            culLevel = value;
            long q = dcQuantizer;
            if (useMatrix)
                q = ((q * quantizerMatrix[0]) + 16) >> 5;

            var magnitude = (int)(((value * q) & 0xFFFFFF) >> dqShift);
            dequant[0] = Math.Clamp(sign is not 0 ? -magnitude : magnitude, min, max);
            magnitudes = magnitude;
            k--;
        }

        positions = 0;
        if (k >= 0)
        {
            var sum = ReadSigns(_symbols, list[..(k + 1)], dequant, useMatrix ? quantizerMatrix : [], acQuantizer, dqShift, max, out positions);
            culLevel += sum;

            // A magnitude is at most level * quantizer >> dqShift, and a quantizer matrix multiplies the quantizer by less than 8.
            // A sum of levels is below 2^30, and a quantizer below 2^15
            magnitudes = (int)Math.Min(magnitudes + (((long)sum * acQuantizer * (useMatrix ? 8 : 1)) >> dqShift), int.MaxValue);
        }

        return culLevel;
    }

    // ReadSignsAndDequantize for the AC coefficients. A method of its own, so that the few values of its loop stay in registers
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ReadSigns(Av1SymbolDecoder symbols, ReadOnlySpan<int> list, Span<int> dequant, ReadOnlySpan<byte> quantizerMatrix, long quantizer, int dqShift, int max, out int positions)
    {
        var culLevel = 0;
        var or = 0;
        var state = symbols.Save();
        for (var k = list.Length - 1; k >= 0; k--)
        {
            var entry = list[k];
            var pos = entry & 0xFFFF;
            var value = entry >> 16;
            var sign = symbols.ReadBoolBranchless(ref state);
            if (value > Av1Constants.NumBaseLevels + Av1Constants.CoeffBaseRange)
            {
                symbols.Restore(state);
                value = ReadGolomb(symbols) & 0xFFFFF;
                state = symbols.Save();
            }

            culLevel += value;
            var q = quantizer;
            if (!quantizerMatrix.IsEmpty)
                q = ((q * quantizerMatrix[pos]) + 16) >> 5;

            // The bounds of a coefficient are -max - 1 and max
            var magnitude = Math.Min((int)(((value * q) & 0xFFFFFF) >> dqShift), max + sign);
            dequant[pos] = (magnitude ^ -sign) + sign;
            or |= pos;
        }

        symbols.Restore(state);
        positions = or;
        return culLevel;
    }

    // The Golomb part of a coefficient whose level is above NUM_BASE_LEVELS + COEFF_BASE_RANGE: the coefficient
    private static int ReadGolomb(Av1SymbolDecoder symbols)
    {
        // The bits are read on a copy of the state of the symbol decoder, which stays in registers
        var state = symbols.Save();
        var length = 0;
        int golombLengthBit;
        do
        {
            length++;
            golombLengthBit = symbols.ReadBoolBranchless(ref state);
        }
        while (golombLengthBit is 0 && length < 32);

        if (golombLengthBit is 0)
            throw Av1Errors.Invalid("a coefficient is too large.");

        var x = 1;
        for (var i = length - 2; i >= 0; i--)
        {
            x = (x << 1) | symbols.ReadBoolBranchless(ref state);
        }

        symbols.Restore(state);
        return x + Av1Constants.CoeffBaseRange + Av1Constants.NumBaseLevels;
    }

    // The levels of the coefficients before the last one of a transform block of the 2D class, from the last to the first in
    // the scan order (the coeff_base and coeff_br symbols of the coefficients syntax), read on a copy of the state of the symbol
    // decoder: a method of its own, whose few live values let the state stay in registers. The context offsets of the
    // positions come from a table in the scan order with their index in the map, and the symbols are read without branches on
    // their values. Not inlined: in Coeffs, the dynamic PGO of the JIT would inline it and spill its values. Returns the
    // length of the list.
    // A level of the map is level | ( Min( level, 3 ) << 6 ) (GetLevelSums): the sum of 5 neighbors gives the context of
    // coeff_base, and the low bits of the sum of 3 neighbors the one of coeff_br
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ReadLevels2D(Av1SymbolDecoder symbols, Span<ushort> cdf, ReadOnlySpan<uint> scanEntries, int count, Span<byte> levels, Span<int> list, int coeffBaseOffset, int coeffBrOffset)
    {
        const int Stride = Av1CoefficientContexts.LevelStride;

        // The checks of the references below. An entry holds the index of a position of a block of at most 32x32 coefficients
        // in the map, whose rows and columns of padding hold the 5 neighbors; the offset of a distribution of coeff_base is at
        // most 255 * 5 / 5 from the entry and 4 * 5 from the neighbors, of the 42 * 5 values of the slice (the offsets of the
        // specification are at most 21); the one of coeff_br is at most 20 * 5, of 21 * 5 values; an iteration adds at most one
        // coefficient to the list, which holds one before the loop
        ArgumentOutOfRangeException.ThrowIfLessThan(levels.Length, Av1TileScratch.LevelMapLength);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(list.Length, count);
        ref var entry0 = ref unsafe(MemoryMarshal.GetReference(scanEntries[..count]));
        ref var map = ref unsafe(MemoryMarshal.GetReference(levels));
        ref var coefficients = ref unsafe(MemoryMarshal.GetReference(list));
        ref var baseCdf = ref unsafe(MemoryMarshal.GetReference(cdf.Slice(coeffBaseOffset, Av1Constants.SigCoefContexts * Av1CdfLayout.CoeffBaseSize)));
        ref var rangeCdf = ref unsafe(MemoryMarshal.GetReference(cdf.Slice(coeffBrOffset, Av1Constants.LevelContexts * Av1CdfLayout.CoeffBrSize)));

        ref var sumOffsets = ref unsafe(MemoryMarshal.GetReference(BaseSumOffsets));

        var adapts = symbols.AdaptsDistributions;
        var state = symbols.Save();
        nint listCount = 1;
        unsafe
        {
            for (nint c = count - 1; c >= 0; c--)
            {
                var entry = Unsafe.Add(ref entry0, c);
                ref var neighbors = ref Unsafe.Add(ref map, (nint)(entry >> Av1CoefficientContexts.EntryIndexShift));
                var rangeSum = (uint)Unsafe.Add(ref neighbors, 1) + Unsafe.Add(ref neighbors, Stride) + Unsafe.Add(ref neighbors, Stride + 1);
                var baseSum = rangeSum + Unsafe.Add(ref neighbors, 2) + Unsafe.Add(ref neighbors, 2 * Stride);

                // Min( ( mag + 1 ) >> 1, 4 ), where mag is the number of 64 in the sum: the low bits carry into it only when
                // the 5 levels are above 3, whose context is 4 in either case. The context of the DC coefficient is 0
                var context = Unsafe.Add(ref sumOffsets, (nint)((baseSum + 64) >> 7)) + ((entry >> Av1CoefficientContexts.EntryBaseShift) & Av1CoefficientContexts.EntryBaseMask);
                if (c == 0)
                    context = 0;

                var level = (uint)symbols.ReadSymbol4(ref state, ref Unsafe.Add(ref baseCdf, context), adapts);
                var packed = level | (level << 6);
                if (level > Av1Constants.NumBaseLevels)
                {
                    var rangeContext = Math.Min(((rangeSum & 63) + 1) >> 1, 6);
                    if (c != 0)
                        rangeContext += 7 + (((entry >> Av1CoefficientContexts.EntryIsOuterShift) & 1) * 7);

                    ref var range = ref Unsafe.Add(ref rangeCdf, rangeContext * Av1CdfLayout.CoeffBrSize);
                    for (var i = 0; i < Av1Constants.CoeffBaseRange / (Av1Constants.BrCdfSize - 1); i++)
                    {
                        var coeffBr = (uint)symbols.ReadSymbol4(ref state, ref range, adapts);
                        level += coeffBr;
                        if (coeffBr < Av1Constants.BrCdfSize - 1)
                            break;
                    }

                    packed = level | (3 << 6);
                }

                neighbors = (byte)packed;
                Unsafe.Add(ref coefficients, listCount) = (int)((entry & ((1 << Av1CoefficientContexts.EntryPositionBits) - 1)) | (level << 16));
                listCount += level is not 0 ? 1 : 0;
            }
        }

        symbols.Restore(state);
        return (int)listCount;
    }

    // The levels of ReadLevels2D for the horizontal and vertical classes
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ReadLevels(Av1SymbolDecoder symbols, Span<ushort> cdf, Av1Scan scan, int count, Span<byte> levels, Span<int> list, int txSz, int txClass, int bwl, int coeffBaseOffset, int coeffBrOffset)
    {
        var state = symbols.Save();
        var listCount = 1;
        for (var c = count - 1; c >= 0; c--)
        {
            listCount = ReadLevel(symbols, ref state, cdf, scan[c], levels, list, listCount, txSz, txClass, bwl, coeffBaseOffset, coeffBrOffset);
        }

        symbols.Restore(state);
        return listCount;
    }

    // The level of the coefficient at pos, with the contexts of any class
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadLevel(Av1SymbolDecoder symbols, ref Av1SymbolDecoder.State state, Span<ushort> cdf, int pos, Span<byte> levels, Span<int> list, int listCount, int txSz, int txClass, int bwl, int coeffBaseOffset, int coeffBrOffset)
    {
        var stride = Av1CoefficientContexts.LevelStride;
        var row = pos >> bwl;
        var col = pos & ((1 << bwl) - 1);
        var level = symbols.ReadSymbol4Branchless(ref state, cdf.Slice(coeffBaseOffset + (GetPackedCoeffBaseContext(levels, txSz, txClass, stride, row, col) * Av1CdfLayout.CoeffBaseSize), Av1CdfLayout.CoeffBaseSize));
        if (level > Av1Constants.NumBaseLevels)
            level += ReadBaseRange(symbols, ref state, cdf.Slice(coeffBrOffset + (GetPackedCoeffBrContext(levels, txClass, stride, row, col) * Av1CdfLayout.CoeffBrSize), Av1CdfLayout.CoeffBrSize));

        levels[(row * stride) + col] = PackedLevels[level];
        list[listCount] = pos | (level << 16);
        return listCount + (level is not 0 ? 1 : 0);
    }

    // The coeff_br symbols of a coefficient: what they add to its level
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadBaseRange(Av1SymbolDecoder symbols, ref Av1SymbolDecoder.State state, Span<ushort> cdf)
    {
        var sum = 0;
        for (var idx = 0; idx < Av1Constants.CoeffBaseRange / (Av1Constants.BrCdfSize - 1); idx++)
        {
            var coeffBr = symbols.ReadSymbol4Branchless(ref state, cdf);
            sum += coeffBr;
            if (coeffBr < Av1Constants.BrCdfSize - 1)
                break;
        }

        return sum;
    }

    // GetCoeffBaseContext on a map of packed levels, whose two low bits are the level clamped to 3
    private static int GetPackedCoeffBaseContext(ReadOnlySpan<byte> levels, int txSz, int txClass, int stride, int row, int col)
    {
        var neighbors = levels[((row * stride) + col)..];
        if (txClass is TxClass2D)
        {
            if ((row | col) is 0)
                return 0;

            var mag = (neighbors[1] & 3) + (neighbors[stride] & 3) + (neighbors[stride + 1] & 3) + (neighbors[2] & 3) + (neighbors[2 * stride] & 3);
            return BaseMagnitudeContexts[mag] + Av1Tables.CoeffBaseCtxOffset[(((txSz * 5) + Math.Min(row, 4)) * 5) + Math.Min(col, 4)];
        }

        if (txClass is Av1Constants.TxClassHoriz)
        {
            var mag = (neighbors[1] & 3) + (neighbors[stride] & 3) + (neighbors[2] & 3) + (neighbors[3] & 3) + (neighbors[4] & 3);
            return BaseMagnitudeContexts[mag] + Av1Tables.CoeffBasePosCtxOffset[Math.Min(col, 2)];
        }
        else
        {
            var mag = (neighbors[1] & 3) + (neighbors[stride] & 3) + (neighbors[2 * stride] & 3) + (neighbors[3 * stride] & 3) + (neighbors[4 * stride] & 3);
            return BaseMagnitudeContexts[mag] + Av1Tables.CoeffBasePosCtxOffset[Math.Min(row, 2)];
        }
    }

    // GetCoeffBrContext on a map of packed levels, whose bits from the third one are the level
    private static int GetPackedCoeffBrContext(ReadOnlySpan<byte> levels, int txClass, int stride, int row, int col)
    {
        var neighbors = levels[((row * stride) + col)..];
        var mag = (neighbors[1] >> 2) + (neighbors[stride] >> 2) + txClass switch
        {
            TxClass2D => neighbors[stride + 1] >> 2,
            Av1Constants.TxClassHoriz => neighbors[2] >> 2,
            _ => neighbors[2 * stride] >> 2,
        };

        mag = BrMagnitudeContexts[mag];
        if ((row | col) is 0)
            return mag;

        return txClass switch
        {
            TxClass2D => row < 2 && col < 2 ? mag + 7 : mag + 14,
            Av1Constants.TxClassHoriz => col is 0 ? mag + 7 : mag + 14,
            _ => row is 0 ? mag + 7 : mag + 14,
        };
    }

    // The level of a coefficient (0 to 15) and the level clamped to 3, in one byte: Min( level, 3 ) | ( level << 2 )
    private static ReadOnlySpan<byte> PackedLevels => [0, 5, 10, 15, 19, 23, 27, 31, 35, 39, 43, 47, 51, 55, 59, 63];

    // Min( ( mag + 1 ) >> 1, 4 ) * CoeffBaseSize for ( mag + 1 ) >> 1, at most 8
    private static ReadOnlySpan<byte> BaseSumOffsets => [0, 5, 10, 15, 20, 20, 20, 20, 20];

    // Min( ( mag + 1 ) >> 1, 4 ) for the sum of 5 levels clamped to 3
    private static ReadOnlySpan<byte> BaseMagnitudeContexts => [0, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4];

    // Min( ( mag + 1 ) >> 1, 6 ) for the sum of 3 levels (at most 45)
    private static ReadOnlySpan<byte> BrMagnitudeContexts =>
    [
        0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 6, 6, 6,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
    ];

    // The CDF selection of all_zero (section 8.3.2)
    private readonly int GetAllZeroContext(int plane, int x4, int y4, int w4, int h4, int maxX4, int maxY4)
    {
        var bsize = GetPlaneResidualSize(_miSize, plane);
        var bw4 = Av1Tables.Num4x4BlocksWide[bsize];
        var bh4 = Av1Tables.Num4x4BlocksHigh[bsize];
        if (plane is 0 && bw4 == w4 && bh4 == h4)
            return 0;

        // The contexts of the blocks inside the frame. The position of a transform block in its superblock is a multiple of its size
        ref readonly var arrays = ref GetPlaneArrays(plane);
        var aboveLevel = arrays.AboveLevels.Slice(x4, Math.Clamp(maxX4 - x4, 0, w4));
        var leftLevel = arrays.LeftLevels.Slice(y4 & 31, Math.Clamp(maxY4 - y4, 0, h4));
        if (plane is 0)
        {
            int top = 0;
            int left = 0;
            foreach (var level in aboveLevel)
            {
                top = Math.Max(top, level);
            }

            foreach (var level in leftLevel)
            {
                left = Math.Max(left, level);
            }

            if (top is 0 && left is 0)
                return 1;

            if (top is 0 || left is 0)
                return 2 + (Math.Max(top, left) > 3 ? 1 : 0);

            if (Math.Max(top, left) <= 3)
                return 4;

            return Math.Min(top, left) <= 3 ? 5 : 6;
        }

        var aboveDc = arrays.AboveDc.Slice(x4, aboveLevel.Length);
        var leftDc = arrays.LeftDc.Slice(y4 & 31, leftLevel.Length);
        var above = 0;
        var leftAny = 0;
        for (var i = 0; i < aboveLevel.Length; i++)
        {
            above |= aboveLevel[i] | aboveDc[i];
        }

        for (var i = 0; i < leftLevel.Length; i++)
        {
            leftAny |= leftLevel[i] | leftDc[i];
        }

        var ctx = (above is not 0 ? 1 : 0) + (leftAny is not 0 ? 1 : 0) + 7;
        if (bw4 * bh4 > w4 * h4)
            ctx += 3;

        return ctx;
    }

    // The CDF selection of coeff_base_eob: get_coeff_base_ctx with isEob equal to 1, minus SIG_COEF_CONTEXTS - SIG_COEF_CONTEXTS_EOB
    private static int GetCoeffBaseEobContext(int c, int width, int height)
    {
        if (c is 0)
            return 0;

        if (c <= (height * width) / 8)
            return 1;

        return c <= (height * width) / 4 ? 2 : 3;
    }

    // The CDF selection of coeff_base: get_coeff_base_ctx with isEob equal to 0. The levels coded so far are in the level
    // map, whose padding makes the neighbors outside the block read as zero
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCoeffBaseContext(ReadOnlySpan<byte> levels, int txSz, int txClass, int stride, int row, int col)
    {
        var neighbors = levels[((row * stride) + col)..];
        if (txClass is TxClass2D)
        {
            if ((row | col) is 0)
                return 0;

            var mag = Math.Min((int)neighbors[1], 3) + Math.Min((int)neighbors[stride], 3) + Math.Min((int)neighbors[stride + 1], 3) + Math.Min((int)neighbors[2], 3) + Math.Min((int)neighbors[2 * stride], 3);
            return GetBaseSumContext(mag) + GetCoeffBaseContextOffset(txSz, txClass, row, col);
        }

        if (txClass is Av1Constants.TxClassHoriz)
        {
            var mag = Math.Min((int)neighbors[1], 3) + Math.Min((int)neighbors[stride], 3) + Math.Min((int)neighbors[2], 3) + Math.Min((int)neighbors[3], 3) + Math.Min((int)neighbors[4], 3);
            return GetBaseSumContext(mag) + GetCoeffBaseContextOffset(txSz, txClass, row, col);
        }
        else
        {
            var mag = Math.Min((int)neighbors[1], 3) + Math.Min((int)neighbors[stride], 3) + Math.Min((int)neighbors[2 * stride], 3) + Math.Min((int)neighbors[3 * stride], 3) + Math.Min((int)neighbors[4 * stride], 3);
            return GetBaseSumContext(mag) + GetCoeffBaseContextOffset(txSz, txClass, row, col);
        }
    }

    // The CDF selection of coeff_br. The levels of the map are at most NUM_BASE_LEVELS + COEFF_BASE_RANGE + 1
    private static int GetCoeffBrContext(ReadOnlySpan<byte> levels, int txClass, int stride, int row, int col)
    {
        var neighbors = levels[((row * stride) + col)..];
        var mag = neighbors[1] + neighbors[stride] + txClass switch
        {
            TxClass2D => neighbors[stride + 1],
            Av1Constants.TxClassHoriz => neighbors[2],
            _ => neighbors[2 * stride],
        };

        return GetRangeSumContext(mag) + GetCoeffBrContextOffset(txClass, row, col);
    }

    // The part of the context of coeff_base that follows from the sum of the neighbors, each one at most 3
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetBaseSumContext(int sum) => Math.Min((sum + 1) >> 1, 4);

    // The part of the context of coeff_base that follows from the position (the one of the DC coefficient of a
    // two-dimensional transform is not used: its context is 0)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCoeffBaseContextOffset(int txSz, int txClass, int row, int col) => txClass switch
    {
        TxClass2D => Av1Tables.CoeffBaseCtxOffset[(((txSz * 5) + Math.Min(row, 4)) * 5) + Math.Min(col, 4)],
        Av1Constants.TxClassHoriz => Av1Tables.CoeffBasePosCtxOffset[Math.Min(col, 2)],
        _ => Av1Tables.CoeffBasePosCtxOffset[Math.Min(row, 2)],
    };

    // The part of the context of coeff_br that follows from the sum of the neighbors
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetRangeSumContext(int sum) => Math.Min((sum + 1) >> 1, 6);

    // The part of the context of coeff_br that follows from the position
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCoeffBrContextOffset(int txClass, int row, int col)
    {
        if ((row | col) is 0)
            return 0;

        return txClass switch
        {
            TxClass2D => row < 2 && col < 2 ? 7 : 14,
            Av1Constants.TxClassHoriz => col is 0 ? 7 : 14,
            _ => row is 0 ? 7 : 14,
        };
    }

    // The CDF selection of dc_sign
    private static int GetDcSignContext(ReadOnlySpan<byte> aboveDc, ReadOnlySpan<byte> leftDc, int x4, int y4, int w4, int h4, int maxX4, int maxY4)
    {
        // The categories 1 and 2 are the ones of a negative and of a positive coefficient
        var dcSign = 0;
        foreach (var category in aboveDc.Slice(x4, Math.Clamp(maxX4 - x4, 0, w4)))
        {
            dcSign += (category >> 1) - (category & 1);
        }

        foreach (var category in leftDc.Slice(y4 & 31, Math.Clamp(maxY4 - y4, 0, h4)))
        {
            dcSign += (category >> 1) - (category & 1);
        }

        if (dcSign < 0)
            return 1;

        return dcSign > 0 ? 2 : 0;
    }

    private static int GetTxClass(int txType) => txType switch
    {
        Av1Constants.VDct or Av1Constants.VAdst or Av1Constants.VFlipadst => Av1Constants.TxClassVert,
        Av1Constants.HDct or Av1Constants.HAdst or Av1Constants.HFlipadst => Av1Constants.TxClassHoriz,
        _ => TxClass2D,
    };

    private readonly void SetTxTypes(int x4, int y4, int w4, int h4, int txType)
    {
        // The position of a transform block in its superblock is a multiple of its size
        FillBlock(_scratch.TxTypes, ((y4 & 31) * Av1TileScratch.SuperblockSize4) + (x4 & 31), Av1TileScratch.SuperblockSize4, w4, h4, (byte)txType);
    }

    // Section 5.11.47 "Transform type syntax"
    private readonly void TransformType(int x4, int y4, int txSz)
    {
        var set = GetTxSet(txSz);
        var txType = Av1Constants.DctDct;
        var qIndex = _header.SegmentationEnabled ? _header.GetQIndex(_segmentId, currentQIndex: -1) : _header.BaseQIdx;
        if (set > 0 && qIndex > 0)
        {
            var txSzSqr = Av1Tables.TxSizeSqr[txSz];
            if (_isInter)
            {
                if (set is Av1Constants.TxSetInter1)
                {
                    txType = Av1Tables.TxTypeInterInvSet1[ReadSymbol(Av1CdfLayout.InterTxTypeSet1 + (txSzSqr * Av1CdfLayout.InterTxTypeSet1Size), Av1CdfLayout.InterTxTypeSet1Size)];
                }
                else if (set is Av1Constants.TxSetInter2)
                {
                    txType = Av1Tables.TxTypeInterInvSet2[ReadSymbol(Av1CdfLayout.InterTxTypeSet2, Av1CdfLayout.InterTxTypeSet2Size)];
                }
                else
                {
                    txType = Av1Tables.TxTypeInterInvSet3[ReadSymbol(Av1CdfLayout.InterTxTypeSet3 + (txSzSqr * Av1CdfLayout.InterTxTypeSet3Size), Av1CdfLayout.InterTxTypeSet3Size)];
                }
            }
            else
            {
                var intraDir = _useFilterIntra ? Av1Tables.FilterIntraModeToIntraDir[_filterIntraMode] : _yMode;
                if (set is Av1Constants.TxSetIntra1)
                {
                    txType = Av1Tables.TxTypeIntraInvSet1[ReadSymbol(Av1CdfLayout.IntraTxTypeSet1 + (((txSzSqr * Av1Constants.IntraModes) + intraDir) * Av1CdfLayout.IntraTxTypeSet1Size), Av1CdfLayout.IntraTxTypeSet1Size)];
                }
                else
                {
                    txType = Av1Tables.TxTypeIntraInvSet2[ReadSymbol(Av1CdfLayout.IntraTxTypeSet2 + (((txSzSqr * Av1Constants.IntraModes) + intraDir) * Av1CdfLayout.IntraTxTypeSet2Size), Av1CdfLayout.IntraTxTypeSet2Size)];
                }
            }
        }

        SetTxTypes(x4, y4, Av1Tables.TxWidth[txSz] >> 2, Av1Tables.TxHeight[txSz] >> 2, txType);
    }

    // Section 5.11.48 "Get transform set function"
    private readonly int GetTxSet(int txSz)
    {
        var txSzSqr = Av1Tables.TxSizeSqr[txSz];
        var txSzSqrUp = Av1Tables.TxSizeSqrUp[txSz];
        if (txSzSqrUp > Av1Constants.Tx32x32)
            return Av1Constants.TxSetDctonly;

        if (_isInter)
        {
            if (_header.ReducedTxSet || txSzSqrUp is Av1Constants.Tx32x32)
                return Av1Constants.TxSetInter3;

            return txSzSqr is Av1Constants.Tx16x16 ? Av1Constants.TxSetInter2 : Av1Constants.TxSetInter1;
        }

        if (txSzSqrUp is Av1Constants.Tx32x32)
            return Av1Constants.TxSetDctonly;

        if (_header.ReducedTxSet || txSzSqr is Av1Constants.Tx16x16)
            return Av1Constants.TxSetIntra2;

        return Av1Constants.TxSetIntra1;
    }

    // Section 5.11.40 "Compute transform type function"
    private readonly int ComputeTxType(int plane, int txSz, int blockX, int blockY)
    {
        var txSzSqrUp = Av1Tables.TxSizeSqrUp[txSz];
        if (_lossless || txSzSqrUp > Av1Constants.Tx32x32)
            return Av1Constants.DctDct;

        var txSet = GetTxSet(txSz);
        var txTypes = _scratch.TxTypes;
        if (plane is 0)
            return txTypes[((blockY & 31) * Av1TileScratch.SuperblockSize4) + (blockX & 31)];

        int txType;
        if (_isInter)
        {
            var x4 = Math.Max(_miCol, blockX << _subX);
            var y4 = Math.Max(_miRow, blockY << _subY);
            txType = txTypes[((y4 & 31) * Av1TileScratch.SuperblockSize4) + (x4 & 31)];
        }
        else
        {
            txType = Av1Tables.ModeToTxfm[_uvMode];
        }

        var inSet = _isInter
            ? Av1Tables.TxTypeInSetInter[(txSet * Av1Constants.TxTypes) + txType]
            : Av1Tables.TxTypeInSetIntra[(txSet * Av1Constants.TxTypes) + txType];
        return inSet is not 0 ? txType : Av1Constants.DctDct;
    }

    // Section 5.11.41 "Get scan function"
    internal static Av1Scan GetScan(int txSz, int planeTxType)
    {
        if (txSz is Av1Constants.Tx16x64)
            return new Av1Scan(Av1Tables.DefaultScan16x32);

        if (txSz is Av1Constants.Tx64x16)
            return new Av1Scan(Av1Tables.DefaultScan32x16);

        if (Av1Tables.TxSizeSqrUp[txSz] is Av1Constants.Tx64x64)
            return new Av1Scan(Av1Tables.DefaultScan32x32);

        if (planeTxType is Av1Constants.Idtx)
            return GetDefaultScan(txSz);

        var preferRow = planeTxType is Av1Constants.VDct or Av1Constants.VAdst or Av1Constants.VFlipadst;
        var preferCol = planeTxType is Av1Constants.HDct or Av1Constants.HAdst or Av1Constants.HFlipadst;
        if (preferRow)
        {
            return new Av1Scan(txSz switch
            {
                Av1Constants.Tx4x4 => Av1Tables.MrowScan4x4,
                Av1Constants.Tx4x8 => Av1Tables.MrowScan4x8,
                Av1Constants.Tx8x4 => Av1Tables.MrowScan8x4,
                Av1Constants.Tx8x8 => Av1Tables.MrowScan8x8,
                Av1Constants.Tx8x16 => Av1Tables.MrowScan8x16,
                Av1Constants.Tx16x8 => Av1Tables.MrowScan16x8,
                Av1Constants.Tx16x16 => Av1Tables.MrowScan16x16,
                Av1Constants.Tx4x16 => Av1Tables.MrowScan4x16,
                _ => Av1Tables.MrowScan16x4,
            });
        }

        if (preferCol)
        {
            return new Av1Scan(txSz switch
            {
                Av1Constants.Tx4x4 => Av1Tables.McolScan4x4,
                Av1Constants.Tx4x8 => Av1Tables.McolScan4x8,
                Av1Constants.Tx8x4 => Av1Tables.McolScan8x4,
                Av1Constants.Tx8x8 => Av1Tables.McolScan8x8,
                Av1Constants.Tx8x16 => Av1Tables.McolScan8x16,
                Av1Constants.Tx16x8 => Av1Tables.McolScan16x8,
                Av1Constants.Tx16x16 => Av1Tables.McolScan16x16,
                Av1Constants.Tx4x16 => Av1Tables.McolScan4x16,
                _ => Av1Tables.McolScan16x4,
            });
        }

        return GetDefaultScan(txSz);
    }

    private static Av1Scan GetDefaultScan(int txSz) => txSz switch
    {
        Av1Constants.Tx4x4 => new Av1Scan(Av1Tables.DefaultScan4x4),
        Av1Constants.Tx4x8 => new Av1Scan(Av1Tables.DefaultScan4x8),
        Av1Constants.Tx8x4 => new Av1Scan(Av1Tables.DefaultScan8x4),
        Av1Constants.Tx8x8 => new Av1Scan(Av1Tables.DefaultScan8x8),
        Av1Constants.Tx8x16 => new Av1Scan(Av1Tables.DefaultScan8x16),
        Av1Constants.Tx16x8 => new Av1Scan(Av1Tables.DefaultScan16x8),
        Av1Constants.Tx16x16 => new Av1Scan(Av1Tables.DefaultScan16x16),
        Av1Constants.Tx16x32 => new Av1Scan(Av1Tables.DefaultScan16x32),
        Av1Constants.Tx32x16 => new Av1Scan(Av1Tables.DefaultScan32x16),
        Av1Constants.Tx4x16 => new Av1Scan(Av1Tables.DefaultScan4x16),
        Av1Constants.Tx16x4 => new Av1Scan(Av1Tables.DefaultScan16x4),
        Av1Constants.Tx8x32 => new Av1Scan(Av1Tables.DefaultScan8x32),
        Av1Constants.Tx32x8 => new Av1Scan(Av1Tables.DefaultScan32x8),
        _ => new Av1Scan(Av1Tables.DefaultScan32x32),
    };
}
