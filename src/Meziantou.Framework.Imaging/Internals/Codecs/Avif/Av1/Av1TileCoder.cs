using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes the blocks of one tile of an AV1 frame (AV1 specification, sections 5.11.2 to 5.11.58): reads the syntax elements
/// of each block with the symbol decoder, predicts it and reconstructs its residual into the planes of the frame. The methods
/// follow the syntax tables of the specification and keep their names; the variables of the specification that describe the
/// block being decoded are the fields of this type.
/// </summary>
internal ref partial struct Av1TileCoder
{
    private readonly Av1SequenceHeader _sequence;
    private readonly Av1FrameHeader _header;
    private readonly Av1FrameState _state;
    private readonly Av1FrameBuffer _frame;
    private readonly Av1SymbolDecoder _symbols;
    private readonly Av1TileScratch _scratch;
    private readonly Span<ushort> _cdf;
    private readonly Av1ReferenceFrames _references;
    private readonly Av1InterScratch? _interScratch;
    private readonly Span<short> _motionFieldMvs;
    private readonly CancellationToken _cancellationToken;
    private readonly int _miCols;
    private readonly int _miRows;
    private readonly int _subX;
    private readonly int _subY;
    private readonly int _planeCount;
    private readonly int _bitDepth;
    private readonly int _sbMask;

    // The frame arrays that are indexed by the position of a 4x4 luma block
    private readonly Span<byte> _miSizes;
    private readonly Span<byte> _yModes;
    private readonly Span<byte> _uvModes;
    private readonly Span<byte> _flags;
    private readonly Span<byte> _paletteSizes;
    private readonly Span<byte> _segmentIds;
    private readonly Span<byte> _interTxSizes;
    private readonly Span<sbyte> _cdefIdx;
    private readonly Span<sbyte> _refFrames;
    private readonly Span<short> _mvs;
    private readonly Span<byte> _interInfo;
    private readonly ReadOnlySpan<byte> _prevSegmentIds;

    // The arrays of each plane that every transform block reads or writes
    private readonly PlaneArrays _plane0;
    private readonly PlaneArrays _plane1;
    private readonly PlaneArrays _plane2;

    // The tile being decoded
    private int _miRowStart;
    private int _miRowEnd;
    private int _miColStart;
    private int _miColEnd;
    private int _currentQIndex;
    private bool _readDeltas;
    private InlineArray4<int> _deltaLf;
    private InlineArray3<InlineArray2<int>> _refSgrXqd;
    private InlineArray3<InlineArray2<InlineArray3<int>>> _refLrWiener;

    // The block being decoded
    private int _miRow;
    private int _miCol;
    private int _miSize;
    private bool _hasChroma;
    private bool _availU;
    private bool _availL;
    private bool _availUChroma;
    private bool _availLChroma;
    private bool _skip;
    private bool _skipMode;
    private bool _isInter;
    private bool _useIntrabc;
    private int _segmentId;
    private bool _lossless;
    private int _yMode;
    private int _uvMode;
    private int _angleDeltaY;
    private int _angleDeltaUv;
    private bool _useFilterIntra;
    private int _filterIntraMode;
    private int _cflAlphaU;
    private int _cflAlphaV;
    private int _paletteSizeY;
    private int _paletteSizeUv;
    private int _txSize;
    private int _maxLumaW;
    private int _maxLumaH;
    private int _planeTxType;
    private int _qIndex;

    // dcQuantizer then acQuantizer of each plane for _qIndex
    private QuantizerValues _quantizers;

    // The block being decoded: RefFrame, Mv, PredMv and the syntax elements of an inter block. A motion vector is stored as
    // its row then its column, the vector of the second reference list after the one of the first
    private int _refFrame0;
    private int _refFrame1;
    private InlineArray4<int> _mv;
    private InlineArray4<int> _predMv;
    private int _leftRefFrame0;
    private int _leftRefFrame1;
    private int _aboveRefFrame0;
    private int _aboveRefFrame1;
    private bool _leftIntra;
    private bool _aboveIntra;
    private bool _leftSingle;
    private bool _aboveSingle;
    private int _refMvIdx;
    private int _motionMode;
    private bool _interintra;
    private int _interintraMode;
    private bool _wedgeInterintra;
    private int _wedgeIndex;
    private int _wedgeSign;
    private int _maskType;
    private int _compoundType;
    private int _compGroupIdx;
    private int _compoundIdx;
    private int _interpFilter0;
    private int _interpFilter1;

    // The outputs of the find MV stack process. A motion vector is stored as its row then its column, the vector of the
    // second reference list after the one of the first
    private int _numMvFound;
    private int _newMvCount;
    private bool _foundMatch;
    private int _closeMatches;
    private int _totalMatches;
    private int _newMvContext;
    private int _refMvContext;
    private int _zeroMvContext;
    private InlineArray4<int> _globalMvs;
    private InlineArray8<InlineArray4<int>> _refStackMv;
    private InlineArray8<int> _weightStack;
    private InlineArray8<int> _drlCtxStack;

    // The outputs of the find warp samples process
    private int _numSamples;
    private int _numSamplesScanned;
    private InlineArray8<InlineArray4<int>> _candList;

    // The warp model of the block being decoded (LocalValid, LocalWarpParams and the shears derived from them)
    private bool _localValid;
    private InlineArray6<int> _localWarpParams;
    private InlineArray4<int> _localShear;

    // The encoder: the buffers of its search, the symbol encoder and the sink of the syntax elements being written, the
    // limits of the search, and the positions in the records of the superblock
    private readonly Av1EncoderWorkspace? _workspace;
    private readonly Av1SymbolEncoder? _encoder;
    private SymbolSink _sink;
    private long _rate;
    private Av1EncoderDecisions _decisions;
    private int _recordPosition;
    private InlineArray3<int> _transformBlockCursor;
    private bool _estimating;
    private long _estimate;

    // The candidates that EstimateCandidates estimates in one pass (see PackCandidate), and their estimates
    private InlineArray16<int> _estimateCandidates;
    private InlineArray16<long> _estimates;
    private int _estimateCount;

    // The capture of the estimate of a chroma plane with the chroma from luma prediction (see SearchCflAlphas): the number
    // of samples captured, or -1 when the estimate cannot be captured
    private bool _capturesCfl;
    private int _cflCaptured;
    private long _distortion;
    private bool _hasCoefficients;
    private bool _isPredictedExactly;
    private long _transformSizeRate;
    private bool _searchesTransformTypes;

    // Whether the block is searched without coefficient
    private bool _dropsCoefficients;

    // Whether the blocks that the search of a superblock kept are coded again (RefineSuperblock), with the limits of this
    // second search, and the position of the record of the next block that the first search kept
    private bool _refines;
    private Av1EncoderDecisions _refinedDecisions;
    private int _refinedPosition;

    // The limits of the survey of a superblock, which stores the costs of its partitions, and whether the block being searched
    // has few enough colors for a palette
    private bool _surveys;
    private Av1EncoderDecisions _surveyDecisions;
    private bool _hasPaletteColors;

    // The cost from which the search of the transform blocks of a block gives up: the candidate is not the best one
    private long _costLimit = MaxCost;
    private bool _defersSymbols;

    public Av1TileCoder(Av1FrameBuffer frame, Av1FrameState state, Av1SymbolDecoder symbols, Av1TileScratch scratch, Av1ReferenceFrames references, Av1InterScratch? interScratch, Span<ushort> cdf, CancellationToken cancellationToken)
    {
        _frame = frame;
        _references = references;
        _interScratch = interScratch;
        _sequence = frame.Sequence;
        _header = frame.Header;
        _state = state;
        _symbols = symbols;
        _scratch = scratch;
        _cdf = cdf;
        _cancellationToken = cancellationToken;
        _miCols = _header.MiCols;
        _miRows = _header.MiRows;
        _subX = _sequence.SubsamplingX;
        _subY = _sequence.SubsamplingY;
        _planeCount = _sequence.PlaneCount;
        _bitDepth = _sequence.BitDepth;
        _sbMask = _sequence.Use128x128Superblock ? 31 : 15;
        _miSizes = state.MiSizes;
        _yModes = state.YModes;
        _uvModes = state.UvModes;
        _flags = state.Flags;
        _paletteSizes = state.PaletteSizes;
        _segmentIds = state.SegmentIds;
        _interTxSizes = state.InterTxSizes;
        _cdefIdx = state.CdefIdx;
        if (!_header.FrameIsIntra || _header.AllowIntrabc)
        {
            _refFrames = state.RefFrames;
            _mvs = state.Mvs;
            _interInfo = state.InterInfo;
        }

        _prevSegmentIds = state.PrevSegmentIds;
        _motionFieldMvs = _header.UseRefFrameMvs ? state.MotionFieldMvs : default;
        _plane0 = new PlaneArrays(this, 0);
        if (_planeCount > 1)
        {
            _plane1 = new PlaneArrays(this, 1);
            _plane2 = new PlaneArrays(this, 2);
        }

        ComputeQuantizers();
    }

    /// <summary>
    /// Decodes the tile whose data the symbol decoder was initialized with (<c>decode_tile</c>, section 5.11.2).
    /// </summary>
    /// <param name="tileRow">The row of the tile.</param>
    /// <param name="tileCol">The column of the tile.</param>
    /// <param name="miRowLimit">
    /// The row of 4x4 blocks where the decoding stops, a multiple of the superblock size (<see cref="Av1FrameBuffer.DecodedMiRows"/>):
    /// the superblocks below it are not decoded nor validated.
    /// </param>
    public void DecodeTile(int tileRow, int tileCol, int miRowLimit = int.MaxValue)
    {
        _miRowStart = _header.MiRowStarts[tileRow];
        _miRowEnd = _header.MiRowStarts[tileRow + 1];
        _miColStart = _header.MiColStarts[tileCol];
        _miColEnd = _header.MiColStarts[tileCol + 1];
        _currentQIndex = _header.BaseQIdx;

        ClearAboveContext();
        _scratch.ClearDequant();
        _deltaLf = default;
        ResetLoopRestorationReferences();

        var sbSize = _sequence.Use128x128Superblock ? Av1Constants.Block128x128 : Av1Constants.Block64x64;
        var sbSize4 = Av1Tables.Num4x4BlocksWide[sbSize];
        var rowEnd = Math.Min(_miRowEnd, miRowLimit);
        for (var r = _miRowStart; r < rowEnd; r += sbSize4)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            ClearLeftContext();
            for (var c = _miColStart; c < _miColEnd; c += sbSize4)
            {
                _readDeltas = _header.DeltaQPresent;
                ClearCdef(r, c);
                ClearBlockDecodedFlags(r, c, sbSize4);
                ReadLr(r, c, sbSize);
                DecodePartition(r, c, sbSize);
            }

            // SymbolMaxBits only decreases: a tile that read past its data cannot recover
            _symbols.EnsureNotOverrun();
        }
    }

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly ref readonly PlaneArrays GetPlaneArrays(int plane)
    {
        if (plane is 0)
            return ref _plane0;

        return ref plane is 1 ? ref _plane1 : ref _plane2;
    }

    private readonly int MiIndex(int row, int col) => (row * _miCols) + col;

    private readonly bool IsInside(int candidateR, int candidateC) => candidateC >= _miColStart && candidateC < _miColEnd && candidateR >= _miRowStart && candidateR < _miRowEnd;

    private readonly int ReadSymbol(int offset, int size) => _symbols.ReadSymbol(_cdf.Slice(offset, size));

    private readonly int ReadLiteral(int count) => _symbols.ReadLiteral(count);

    private readonly void ClearAboveContext()
    {
        for (var plane = 0; plane < _planeCount; plane++)
        {
            var subX = plane > 0 ? _subX : 0;
            var start = _miColStart >> subX;
            var length = ((_miColEnd - _miColStart) >> subX) + Av1TileScratch.AboveContextMargin;
            length = Math.Min(length, _scratch.GetAboveLevelContext(plane).Length - start);
            _scratch.GetAboveLevelContext(plane).Slice(start, length).Clear();
            _scratch.GetAboveDcContext(plane).Slice(start, length).Clear();
        }

        _scratch.AboveSegPredContext[_miColStart..].Clear();
    }

    private readonly void ClearLeftContext()
    {
        for (var plane = 0; plane < 3; plane++)
        {
            _scratch.GetLeftLevelContext(plane).Clear();
            _scratch.GetLeftDcContext(plane).Clear();
        }

        _scratch.LeftSegPredContext.Clear();
    }

    // Section 5.11.55 "Clear CDEF function"
    private readonly void ClearCdef(int r, int c)
    {
        var size = _sequence.Use128x128Superblock ? 2 : 1;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var row = (r >> 4) + y;
                var col = (c >> 4) + x;
                if (row < ((_miRows + 15) >> 4) && col < _state.CdefCols)
                    _cdefIdx[(row * _state.CdefCols) + col] = -1;
            }
        }
    }

    // Section 5.11.3 "Clear block decoded flags function"
    private readonly void ClearBlockDecodedFlags(int r, int c, int sbSize4)
    {
        for (var plane = 0; plane < _planeCount; plane++)
        {
            var subX = plane > 0 ? _subX : 0;
            var subY = plane > 0 ? _subY : 0;
            var sbWidth4 = (_miColEnd - c) >> subX;
            var sbHeight4 = (_miRowEnd - r) >> subY;
            var flags = _scratch.GetBlockDecoded(plane);

            // Columns -1 to sbSize4 >> subX: in the row above, the columns before sbWidth4 are decoded; in the other rows,
            // the column to the left of the rows before sbHeight4
            var width = (sbSize4 >> subX) + 2;
            var top = flags.Slice(BlockDecodedIndex(-1, -1), width);
            var decoded = Math.Clamp(sbWidth4 + 1, 0, width);
            top[..decoded].Fill(1);
            top[decoded..].Clear();
            for (var y = 0; y <= (sbSize4 >> subY); y++)
            {
                var row = flags.Slice(BlockDecodedIndex(y, -1), width);
                row[0] = (byte)(y < sbHeight4 ? 1 : 0);
                row[1..].Clear();
            }

            flags[BlockDecodedIndex(sbSize4 >> subY, -1)] = 0;
        }
    }

    // The rows of StoreBlock for a width of the size of T, a value with the same byte in all its bytes
    private readonly void StoreRows<T>(int height, byte flagsValue, byte paletteSizesValue)
    {
        // The last row of each slice ends with it: the rows are inside them
        var start = MiIndex(_miRow, _miCol);
        var stride = _miCols;
        var length = ((height - 1) * stride) + Unsafe.SizeOf<T>();
        ref var yModes = ref unsafe(MemoryMarshal.GetReference(_yModes.Slice(start, length)));
        ref var flags = ref unsafe(MemoryMarshal.GetReference(_flags.Slice(start, length)));
        ref var miSizes = ref unsafe(MemoryMarshal.GetReference(_miSizes.Slice(start, length)));
        ref var segmentIds = ref unsafe(MemoryMarshal.GetReference(_segmentIds.Slice(start, length)));
        ref var paletteSizes = ref unsafe(MemoryMarshal.GetReference(_paletteSizes.Slice(start, length)));
        var yMode = Repeat<T>((byte)_yMode);
        var flagsRow = Repeat<T>(flagsValue);
        var miSize = Repeat<T>((byte)_miSize);
        var segmentId = Repeat<T>((byte)_segmentId);
        var paletteSizesRow = Repeat<T>(paletteSizesValue);
        for (var y = 0; y < height; y++)
        {
            var offset = y * stride;
            unsafe
            {
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref yModes, offset), yMode);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref flags, offset), flagsRow);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref miSizes, offset), miSize);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref segmentIds, offset), segmentId);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref paletteSizes, offset), paletteSizesRow);
            }
        }

        if (!_isInter && _hasChroma)
            FillRows(ref unsafe(MemoryMarshal.GetReference(_uvModes.Slice(start, length))), stride, height, Repeat<T>((byte)_uvMode));
    }

    // A value with value in all its bytes
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Repeat<T>(byte value)
    {
        if (typeof(T) == typeof(byte))
            return (T)(object)value;

        if (typeof(T) == typeof(ushort))
            return (T)(object)(ushort)(value * 0x0101);

        if (typeof(T) == typeof(uint))
            return (T)(object)(value * 0x0101_0101U);

        if (typeof(T) == typeof(ulong))
            return (T)(object)(value * 0x0101_0101_0101_0101UL);

        return (T)(object)Vector128.Create(value);
    }

    // Fills the rows of a block in an array of stride entries per row: the width of most blocks is a power of two, whose rows
    // are one store each
    private static void FillBlock(Span<byte> entries, int start, int stride, int width, int height, byte value)
    {
        if (width <= 0 || height <= 0)
            return;

        // The last row ends with the slice, and the stride is not negative: every row is inside it
        ref var first = ref unsafe(MemoryMarshal.GetReference(entries.Slice(start, ((height - 1) * stride) + width)));
        switch (width)
        {
            case 1:
                FillRows(ref first, stride, height, value);
                break;
            case 2:
                FillRows(ref first, stride, height, Repeat<ushort>(value));
                break;
            case 4:
                FillRows(ref first, stride, height, Repeat<uint>(value));
                break;
            case 8:
                FillRows(ref first, stride, height, Repeat<ulong>(value));
                break;
            case 16:
                FillRows(ref first, stride, height, Vector128.Create(value));
                break;
            default:
                for (var y = 0; y < height; y++)
                {
                    entries.Slice(start + (y * stride), width).Fill(value);
                }

                break;
        }
    }

    // The caller proves that the rows are in the array
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FillRows<T>(ref byte first, int stride, int height, T value)
    {
        for (var y = 0; y < height; y++)
        {
            unsafe
            {
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref first, y * stride), value);
            }
        }
    }

    // Fills count entries of the level context and of the DC context of a side of a transform block: a power of two, up to 16
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FillContexts(Span<byte> levels, Span<byte> categories, int start, int count, byte level, byte category)
    {
        levels = levels.Slice(start, count);
        categories = categories.Slice(start, count);
        switch (count)
        {
            case 1:
                levels[0] = level;
                categories[0] = category;
                break;
            case 2:
                unsafe
                {
                    MemoryMarshal.Write(levels, Repeat<ushort>(level));
                    MemoryMarshal.Write(categories, Repeat<ushort>(category));
                }

                break;
            case 4:
                unsafe
                {
                    MemoryMarshal.Write(levels, Repeat<uint>(level));
                    MemoryMarshal.Write(categories, Repeat<uint>(category));
                }

                break;
            case 8:
                unsafe
                {
                    MemoryMarshal.Write(levels, Repeat<ulong>(level));
                    MemoryMarshal.Write(categories, Repeat<ulong>(category));
                }

                break;
            default:
                levels.Fill(level);
                categories.Fill(category);
                break;
        }
    }

    private static int BlockDecodedIndex(int y, int x) => ((y + 1) * Av1TileScratch.BlockDecodedStride) + x + 1;

    // Section 5.11.4 "Decode partition syntax"
    private void DecodePartition(int r, int c, int bSize)
    {
        if (r >= _miRows || c >= _miCols)
            return;

        var availU = IsInside(r - 1, c);
        var availL = IsInside(r, c - 1);
        var num4x4 = Av1Tables.Num4x4BlocksWide[bSize];
        var halfBlock4x4 = num4x4 >> 1;
        var quarterBlock4x4 = halfBlock4x4 >> 1;
        var hasRows = (r + halfBlock4x4) < _miRows;
        var hasCols = (c + halfBlock4x4) < _miCols;
        int partition;
        if (bSize < Av1Constants.Block8x8)
        {
            partition = Av1Constants.PartitionNone;
        }
        else if (hasRows && hasCols)
        {
            GetPartitionCdf(r, c, bSize, availU, availL, out var offset, out var size);
            partition = ReadSymbol(offset, size);
        }
        else if (hasCols)
        {
            partition = ReadSplitOr(r, c, bSize, availU, availL, isHorizontal: true) ? Av1Constants.PartitionSplit : Av1Constants.PartitionHorz;
        }
        else if (hasRows)
        {
            partition = ReadSplitOr(r, c, bSize, availU, availL, isHorizontal: false) ? Av1Constants.PartitionSplit : Av1Constants.PartitionVert;
        }
        else
        {
            partition = Av1Constants.PartitionSplit;
        }

        var subSize = Av1Tables.PartitionSubsize[(partition * Av1Constants.BlockSizes) + bSize];
        var splitSize = Av1Tables.PartitionSubsize[(Av1Constants.PartitionSplit * Av1Constants.BlockSizes) + bSize];
        if (subSize is Av1Constants.BlockInvalid || (_planeCount > 1 && GetPlaneResidualSize(subSize, 1) is Av1Constants.BlockInvalid))
            throw Av1Errors.Invalid("a block is partitioned into a size that is not allowed.");

        switch (partition)
        {
            case Av1Constants.PartitionNone:
                DecodeBlock(r, c, subSize);
                break;
            case Av1Constants.PartitionHorz:
                DecodeBlock(r, c, subSize);
                if (hasRows)
                    DecodeBlock(r + halfBlock4x4, c, subSize);

                break;
            case Av1Constants.PartitionVert:
                DecodeBlock(r, c, subSize);
                if (hasCols)
                    DecodeBlock(r, c + halfBlock4x4, subSize);

                break;
            case Av1Constants.PartitionSplit:
                DecodePartition(r, c, subSize);
                DecodePartition(r, c + halfBlock4x4, subSize);
                DecodePartition(r + halfBlock4x4, c, subSize);
                DecodePartition(r + halfBlock4x4, c + halfBlock4x4, subSize);
                break;
            case Av1Constants.PartitionHorzA:
                DecodeBlock(r, c, splitSize);
                DecodeBlock(r, c + halfBlock4x4, splitSize);
                DecodeBlock(r + halfBlock4x4, c, subSize);
                break;
            case Av1Constants.PartitionHorzB:
                DecodeBlock(r, c, subSize);
                DecodeBlock(r + halfBlock4x4, c, splitSize);
                DecodeBlock(r + halfBlock4x4, c + halfBlock4x4, splitSize);
                break;
            case Av1Constants.PartitionVertA:
                DecodeBlock(r, c, splitSize);
                DecodeBlock(r + halfBlock4x4, c, splitSize);
                DecodeBlock(r, c + halfBlock4x4, subSize);
                break;
            case Av1Constants.PartitionVertB:
                DecodeBlock(r, c, subSize);
                DecodeBlock(r, c + halfBlock4x4, splitSize);
                DecodeBlock(r + halfBlock4x4, c + halfBlock4x4, splitSize);
                break;
            case Av1Constants.PartitionHorz4:
                DecodeBlock(r, c, subSize);
                DecodeBlock(r + quarterBlock4x4, c, subSize);
                DecodeBlock(r + (quarterBlock4x4 * 2), c, subSize);
                if (r + (quarterBlock4x4 * 3) < _miRows)
                    DecodeBlock(r + (quarterBlock4x4 * 3), c, subSize);

                break;
            default:
                DecodeBlock(r, c, subSize);
                DecodeBlock(r, c + quarterBlock4x4, subSize);
                DecodeBlock(r, c + (quarterBlock4x4 * 2), subSize);
                if (c + (quarterBlock4x4 * 3) < _miCols)
                    DecodeBlock(r, c + (quarterBlock4x4 * 3), subSize);

                break;
        }
    }

    // The CDF selection of the partition syntax element (section 8.3.2)
    private readonly void GetPartitionCdf(int r, int c, int bSize, bool availU, bool availL, out int offset, out int size)
    {
        var bsl = Av1Tables.MiWidthLog2[bSize];
        var above = availU && Av1Tables.MiWidthLog2[_miSizes[MiIndex(r - 1, c)]] < bsl;
        var left = availL && Av1Tables.MiHeightLog2[_miSizes[MiIndex(r, c - 1)]] < bsl;
        var ctx = ((left ? 1 : 0) * 2) + (above ? 1 : 0);
        (offset, size) = bsl switch
        {
            1 => (Av1CdfLayout.PartitionW8, Av1CdfLayout.PartitionW8Size),
            2 => (Av1CdfLayout.PartitionW16, Av1CdfLayout.PartitionW16Size),
            3 => (Av1CdfLayout.PartitionW32, Av1CdfLayout.PartitionW32Size),
            4 => (Av1CdfLayout.PartitionW64, Av1CdfLayout.PartitionW64Size),
            _ => (Av1CdfLayout.PartitionW128, Av1CdfLayout.PartitionW128Size),
        };

        offset += ctx * size;
    }

    // The split_or_horz and split_or_vert syntax elements: a two-symbol distribution derived from the partition distribution,
    // which is not adapted
    private readonly bool ReadSplitOr(int r, int c, int bSize, bool availU, bool availL, bool isHorizontal)
    {
        Span<ushort> cdf = [GetSplitOrCdf(r, c, bSize, availU, availL, isHorizontal), 1 << 15, 0];
        return _symbols.ReadSymbol(cdf) is not 0;
    }

    // The first value of the distribution of split_or_horz and split_or_vert: 32768 minus the probability of the partitions
    // that split the block in the direction that is not coded
    private readonly ushort GetSplitOrCdf(int r, int c, int bSize, bool availU, bool availL, bool isHorizontal)
    {
        GetPartitionCdf(r, c, bSize, availU, availL, out var offset, out var size);
        var partitionCdf = _cdf.Slice(offset, size);
        var psum = 0;
        if (isHorizontal)
        {
            psum += Probability(partitionCdf, Av1Constants.PartitionVert);
            psum += Probability(partitionCdf, Av1Constants.PartitionSplit);
            psum += Probability(partitionCdf, Av1Constants.PartitionHorzA);
            psum += Probability(partitionCdf, Av1Constants.PartitionVertA);
            psum += Probability(partitionCdf, Av1Constants.PartitionVertB);
            if (bSize is not Av1Constants.Block128x128)
                psum += Probability(partitionCdf, Av1Constants.PartitionVert4);
        }
        else
        {
            psum += Probability(partitionCdf, Av1Constants.PartitionHorz);
            psum += Probability(partitionCdf, Av1Constants.PartitionSplit);
            psum += Probability(partitionCdf, Av1Constants.PartitionHorzA);
            psum += Probability(partitionCdf, Av1Constants.PartitionHorzB);
            psum += Probability(partitionCdf, Av1Constants.PartitionVertA);
            if (bSize is not Av1Constants.Block128x128)
                psum += Probability(partitionCdf, Av1Constants.PartitionHorz4);
        }

        return (ushort)((1 << 15) - psum);

        static int Probability(ReadOnlySpan<ushort> cdf, int symbol) => cdf[symbol] - cdf[symbol - 1];
    }

    private readonly int GetPlaneResidualSize(int subSize, int plane)
    {
        var subX = plane > 0 ? _subX : 0;
        var subY = plane > 0 ? _subY : 0;
        return Av1Tables.SubsampledSize[(((subSize * 2) + subX) * 2) + subY];
    }

    // Section 5.11.5 "Decode block syntax"
    private void DecodeBlock(int r, int c, int subSize)
    {
        BeginBlock(r, c, subSize);
        var bw4 = Av1Tables.Num4x4BlocksWide[subSize];
        var bh4 = Av1Tables.Num4x4BlocksHigh[subSize];
        ModeInfo();
        PaletteTokens();
        ReadBlockTxSize();
        if (_skip)
            ResetBlockContext(bw4, bh4);

        StoreBlock(bw4, bh4);
        _scratch.Tools |= GetBlockTools();
        ComputePrediction();
        Residual();
    }

    // The variables of decode_block that only depend on the position and the size of the block
    private void BeginBlock(int r, int c, int subSize)
    {
        _miRow = r;
        _miCol = c;
        _miSize = subSize;
        var bw4 = Av1Tables.Num4x4BlocksWide[subSize];
        var bh4 = Av1Tables.Num4x4BlocksHigh[subSize];
        if (bh4 is 1 && _subY is 1 && (r & 1) is 0)
        {
            _hasChroma = false;
        }
        else if (bw4 is 1 && _subX is 1 && (c & 1) is 0)
        {
            _hasChroma = false;
        }
        else
        {
            _hasChroma = _planeCount > 1;
        }

        _availU = IsInside(r - 1, c);
        _availL = IsInside(r, c - 1);
        _availUChroma = _availU;
        _availLChroma = _availL;
        if (_hasChroma)
        {
            if (_subY is 1 && bh4 is 1)
                _availUChroma = IsInside(r - 2, c);

            if (_subX is 1 && bw4 is 1)
                _availLChroma = IsInside(r, c - 2);
        }
        else
        {
            _availUChroma = false;
            _availLChroma = false;
        }
    }

    // The coding tools of the block being decoded that its mode info tells
    private readonly Av1Tools GetBlockTools()
    {
        var tools = Av1Tools.None;
        if (_lossless)
            tools |= Av1Tools.LosslessBlock;

        if (!_isInter)
        {
            if (!_header.FrameIsIntra)
                tools |= Av1Tools.IntraBlockInInterFrame;

            if (_paletteSizeY is not 0 || _paletteSizeUv is not 0)
                tools |= Av1Tools.Palette;

            if (_useFilterIntra)
                tools |= Av1Tools.FilterIntra;

            if (_hasChroma && _uvMode is Av1Constants.UvCflPred)
                tools |= Av1Tools.ChromaFromLuma;

            if (IsDirectionalMode(_yMode))
                tools |= Av1Tools.DirectionalIntra;

            return tools;
        }

        if (_useIntrabc)
            return tools | Av1Tools.IntraBlockCopy;

        tools |= Av1Tools.InterBlock;
        if (_skipMode)
            tools |= Av1Tools.SkipMode;

        if (_refFrame1 > Av1Constants.IntraFrame)
        {
            tools |= Av1Tools.CompoundReference;
            if ((_refFrame0 >= Av1Constants.BwdrefFrame) == (_refFrame1 >= Av1Constants.BwdrefFrame))
                tools |= Av1Tools.UnidirectionalCompound;

            tools |= _compoundType switch
            {
                Av1Constants.CompoundWedge => Av1Tools.WedgeCompound,
                Av1Constants.CompoundDiffwtd => Av1Tools.DifferenceWeightedCompound,
                Av1Constants.CompoundDistance => Av1Tools.DistanceWeightedCompound,
                _ => Av1Tools.None,
            };
        }

        if (_interintra)
            tools |= _wedgeInterintra ? Av1Tools.InterIntra | Av1Tools.WedgeInterIntra : Av1Tools.InterIntra;

        if (_yMode is Av1Constants.Globalmv or Av1Constants.GlobalGlobalmv)
            tools |= Av1Tools.GlobalMotionVector;

        if (HasNewmv(_yMode))
            tools |= Av1Tools.NewMotionVector;

        if (_motionMode is Av1Constants.Obmc)
            tools |= Av1Tools.OverlappedMotionCompensation;

        if (_interpFilter0 != _interpFilter1)
            tools |= Av1Tools.DualInterpolationFilter;

        if (_interpFilter0 is Av1Constants.Bilinear)
            tools |= Av1Tools.BilinearInterpolationFilter;

        if (_references.IsScaled(_refFrame0))
            tools |= Av1Tools.ScaledReference;

        if (IsSegmentationFeatureActive(Av1Constants.SegLvlRefFrame))
            tools |= Av1Tools.SegmentReferenceFrame;

        return tools;
    }

    private readonly void ResetBlockContext(int bw4, int bh4)
    {
        for (var plane = 0; plane < 1 + (_hasChroma ? 2 : 0); plane++)
        {
            var subX = plane > 0 ? _subX : 0;
            var subY = plane > 0 ? _subY : 0;
            var start = _miCol >> subX;
            var length = ((_miCol + bw4) >> subX) - start;
            _scratch.GetAboveLevelContext(plane).Slice(start, length).Clear();
            _scratch.GetAboveDcContext(plane).Slice(start, length).Clear();
            for (var i = _miRow >> subY; i < ((_miRow + bh4) >> subY); i++)
            {
                _scratch.GetLeftLevelContext(plane)[i & 31] = 0;
                _scratch.GetLeftDcContext(plane)[i & 31] = 0;
            }
        }
    }

    // The assignments of decode_block to the arrays indexed by the position of a 4x4 block: none of them is read by the
    // residual of the block itself, so they are all made before it
    private readonly void StoreBlock(int bw4, int bh4)
    {
        var width = Math.Min(bw4, _miCols - _miCol);
        var height = Math.Min(bh4, _miRows - _miRow);
        var flags = (byte)((_skip ? Av1FrameState.SkipFlag : 0) | (_isInter ? Av1FrameState.IsInterFlag : 0) | (_skipMode ? Av1FrameState.SkipModeFlag : 0));
        var paletteSizes = (byte)(_paletteSizeY | (_paletteSizeUv << 4));
        switch (width)
        {
            case 1:
                StoreRows<byte>(height, flags, paletteSizes);
                break;
            case 2:
                StoreRows<ushort>(height, flags, paletteSizes);
                break;
            case 4:
                StoreRows<uint>(height, flags, paletteSizes);
                break;
            case 8:
                StoreRows<ulong>(height, flags, paletteSizes);
                break;
            case 16:
                StoreRows<Vector128<byte>>(height, flags, paletteSizes);
                break;
            default:
                for (var y = 0; y < height; y++)
                {
                    var start = MiIndex(_miRow + y, _miCol);
                    _yModes.Slice(start, width).Fill((byte)_yMode);
                    if (!_isInter && _hasChroma)
                        _uvModes.Slice(start, width).Fill((byte)_uvMode);

                    _flags.Slice(start, width).Fill(flags);
                    _miSizes.Slice(start, width).Fill((byte)_miSize);
                    _segmentIds.Slice(start, width).Fill((byte)_segmentId);
                    _paletteSizes.Slice(start, width).Fill(paletteSizes);
                }

                break;
        }

        if (!_refFrames.IsEmpty)
        {
            var interInfo = (byte)(_interpFilter0 | (_interpFilter1 << 2) | (_compGroupIdx << Av1FrameState.CompGroupIdxShift) | (_compoundIdx << Av1FrameState.CompoundIdxShift));
            for (var y = 0; y < height; y++)
            {
                var start = MiIndex(_miRow + y, _miCol);
                _interInfo.Slice(start, width).Fill(interInfo);
                for (var x = 0; x < width; x++)
                {
                    _refFrames[(start + x) * 2] = (sbyte)_refFrame0;
                    _refFrames[((start + x) * 2) + 1] = (sbyte)_refFrame1;
                    _mvs[(start + x) * 4] = (short)_mv[0];
                    _mvs[((start + x) * 4) + 1] = (short)_mv[1];
                    _mvs[((start + x) * 4) + 2] = (short)_mv[2];
                    _mvs[((start + x) * 4) + 3] = (short)_mv[3];
                }
            }
        }

        if (_header.DeltaLfPresent)
        {
            var deltaLfs = _state.DeltaLfs;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var index = MiIndex(_miRow + y, _miCol + x) * Av1Constants.FrameLfCount;
                    for (var i = 0; i < Av1Constants.FrameLfCount; i++)
                    {
                        deltaLfs[index + i] = (sbyte)_deltaLf[i];
                    }
                }
            }
        }

        // The palettes are only read from the block above and the block to the left
        for (var plane = 0; plane < 2; plane++)
        {
            var size = plane is 0 ? _paletteSizeY : _paletteSizeUv;
            if (size is 0)
                continue;

            var colors = _scratch.GetPaletteColors(plane)[..size];
            var above = _scratch.AbovePaletteColors[(plane * Av1Constants.PaletteColors * (_miCols + Av1TileScratch.AboveContextMargin))..];
            for (var x = 0; x < width; x++)
            {
                colors.CopyTo(above[((_miCol + x) * Av1Constants.PaletteColors)..]);
            }

            var left = _scratch.GetLeftPaletteColors(plane);
            for (var y = 0; y < bh4; y++)
            {
                colors.CopyTo(left[(((_miRow + y) & 31) * Av1Constants.PaletteColors)..]);
            }
        }
    }

    // Section 5.11.6 "Mode info syntax"
    private void ModeInfo()
    {
        if (_header.FrameIsIntra)
        {
            IntraFrameModeInfo();
        }
        else
        {
            InterFrameModeInfo();
        }
    }

    // The samples of a plane, its context arrays, its subsampling and its size (the one of the 4x4 luma blocks of the frame)
    private readonly ref struct PlaneArrays
    {
        public readonly Span<ushort> Samples;
        public readonly Span<byte> BlockDecoded;
        public readonly Span<byte> LoopFilterTxSizes;
        public readonly Span<byte> AboveLevels;
        public readonly Span<byte> AboveDc;
        public readonly Span<byte> LeftLevels;
        public readonly Span<byte> LeftDc;
        public readonly int Stride;
        public readonly int SubsamplingX;
        public readonly int SubsamplingY;
        public readonly int MaxX;
        public readonly int MaxY;

        public PlaneArrays(scoped in Av1TileCoder coder, int plane)
        {
            var buffer = coder._frame.GetPlane(plane);
            Samples = buffer.Samples;
            Stride = buffer.Stride;
            BlockDecoded = coder._scratch.GetBlockDecoded(plane);
            LoopFilterTxSizes = coder._state.GetLoopFilterTxSizes(plane);
            AboveLevels = coder._scratch.GetAboveLevelContext(plane);
            AboveDc = coder._scratch.GetAboveDcContext(plane);
            LeftLevels = coder._scratch.GetLeftLevelContext(plane);
            LeftDc = coder._scratch.GetLeftDcContext(plane);
            SubsamplingX = plane > 0 ? coder._subX : 0;
            SubsamplingY = plane > 0 ? coder._subY : 0;
            MaxX = (coder._miCols * Av1Constants.MiSize) >> SubsamplingX;
            MaxY = (coder._miRows * Av1Constants.MiSize) >> SubsamplingY;
        }
    }

    [InlineArray(6)]
    private struct QuantizerValues
    {
        private int _element0;
    }
}
