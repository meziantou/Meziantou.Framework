using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The loop filter process of AV1 (AV1 specification, section 7.14): the deblocking of the edges of the transform blocks,
/// applied in place to a reconstructed frame, on all vertical edges of a plane then on all its horizontal edges.
/// </summary>
internal ref struct Av1LoopFilter
{
    // The number of filter levels of a frame without deltas per block: one per level index, segment, reference frame and mode type
    private const int LevelCount = Av1Constants.FrameLfCount * Av1Constants.MaxSegments * Av1Constants.TotalRefsPerFrame * 2;

    private readonly Av1SequenceHeader _sequence;
    private readonly Av1FrameHeader _header;
    private readonly ReadOnlySpan<byte> _miSizes;
    private readonly ReadOnlySpan<byte> _yModes;
    private readonly ReadOnlySpan<byte> _flags;
    private readonly ReadOnlySpan<byte> _segmentIds;
    private readonly ReadOnlySpan<sbyte> _refFrames;
    private readonly ReadOnlySpan<sbyte> _deltaLfs;
    private readonly int _miCols;
    private readonly int _decodedMiRows;
    private readonly int _bitDepth;

    // The filter levels of the blocks when they do not depend on a delta of the block (DeltaLfPresent is 0), indexed by
    // GetLevelIndex; empty otherwise
    private readonly Span<byte> _levels;
    private Span<ushort> _samples;
    private int _stride;
    private ReadOnlySpan<byte> _txSizes;
    private int _lvl;
    private int _limit;
    private int _blimit;
    private int _thresh;
    private int _subX;
    private int _subY;
    private int _frameWidth;
    private int _frameHeight;

    private Av1LoopFilter(Av1FrameBuffer frame, Av1FrameState state, Span<byte> levels)
    {
        _sequence = frame.Sequence;
        _header = frame.Header;
        _miSizes = state.MiSizes;
        _yModes = state.YModes;
        _flags = state.Flags;
        _segmentIds = state.SegmentIds;
        _refFrames = _header.FrameIsIntra ? default : state.RefFrames;
        _deltaLfs = _header.DeltaLfPresent ? state.DeltaLfs : default;
        _miCols = _header.MiCols;
        _decodedMiRows = frame.DecodedMiRows;
        _bitDepth = _sequence.BitDepth;
        if (!_header.DeltaLfPresent)
        {
            _levels = levels;
            for (var i = 0; i < Av1Constants.FrameLfCount; i++)
            {
                for (var segment = 0; segment < Av1Constants.MaxSegments; segment++)
                {
                    for (var reference = 0; reference < Av1Constants.TotalRefsPerFrame; reference++)
                    {
                        for (var modeType = 0; modeType < 2; modeType++)
                        {
                            _levels[GetLevelIndex(i, segment, reference, modeType)] = (byte)ComputeLevel(i, segment, reference, modeType, deltaLf: 0);
                        }
                    }
                }
            }
        }
    }

    /// <summary>Filters the planes of <paramref name="frame"/> (section 7.14.1).</summary>
    /// <param name="frame">The reconstructed frame.</param>
    /// <param name="state">The block-level state of the frame.</param>
    /// <param name="workers">
    /// The number of workers: the rows of blocks are split into <see cref="Av1PostFilter.GetBandRow"/> bands, filtered
    /// concurrently, all the vertical edges of a plane before its horizontal edges.
    /// </param>
    /// <param name="cancellationToken">The cancellation token of the operation.</param>
    /// <remarks>
    /// An edge reads at most half the size of the transform blocks on each side of it (7 samples of a filter of size 16, 4
    /// of size 8 and 2 of size 4), so the edges of different rows of blocks of a pass never touch the same sample: the
    /// samples do not depend on the order of the rows, nor on the number of workers.
    /// </remarks>
    public static void Apply(Av1FrameBuffer frame, Av1FrameState state, int workers, CancellationToken cancellationToken)
    {
        var header = frame.Header;
        for (var plane = 0; plane < frame.Sequence.PlaneCount; plane++)
        {
            if (plane is not 0 && header.LoopFilterLevel[1 + plane] is 0)
                continue;

            for (var pass = 0; pass < 2; pass++)
            {
                if (workers is 1)
                {
                    FilterRows(frame, state, plane, pass, 0, frame.DecodedMiRows, cancellationToken);
                    continue;
                }

                RowBands.RunParallel(workers, band => FilterRows(frame, state, plane, pass, Av1PostFilter.GetBandRow(frame.DecodedMiRows, band, workers), Av1PostFilter.GetBandRow(frame.DecodedMiRows, band + 1, workers), cancellationToken));
            }
        }
    }

    // The edges of a pass of a plane on the rows of blocks from rowStart to rowEnd, two multiples of 4. The edges are filtered
    // by pairs of consecutive edges along their lines: the vertical edges of two rows of blocks, or the horizontal edges of
    // two columns. The lines of the edges of a pair are distinct and the edges that cross a line are still filtered in order,
    // so the samples are those of the order of section 7.14.1
    private static void FilterRows(Av1FrameBuffer frame, Av1FrameState state, int plane, int pass, int rowStart, int rowEnd, CancellationToken cancellationToken)
    {
        Span<byte> levels = stackalloc byte[LevelCount];
        var filter = new Av1LoopFilter(frame, state, levels);
        var sequence = frame.Sequence;
        var planeBuffer = frame.GetPlane(plane);
        filter._samples = planeBuffer.Samples;
        filter._stride = planeBuffer.Stride;
        filter._txSizes = state.GetLoopFilterTxSizes(plane);
        filter._subX = plane is 0 ? 0 : sequence.SubsamplingX;
        filter._subY = plane is 0 ? 0 : sequence.SubsamplingY;
        filter._frameWidth = frame.Header.FrameWidth;
        // A frame decoded for a window ends with its decoded rows
        filter._frameHeight = frame.DecodedHeight;
        var rowStep = plane is 0 ? 1 : 1 << sequence.SubsamplingY;
        var colStep = plane is 0 ? 1 : 1 << sequence.SubsamplingX;
        var miCols = frame.Header.MiCols;
        var miRows = frame.DecodedMiRows;
        var subX = plane is 0 ? 0 : sequence.SubsamplingX;
        var subY = plane is 0 ? 0 : sequence.SubsamplingY;
        var txSizes = filter._txSizes;
        if (filter.TrySetFrameLevel(plane, pass))
        {
            // Without a filter level, no edge of the pass is filtered
            if (filter._lvl is not 0)
                filter.FilterRowsWithFrameLevel(plane, pass, rowStart, rowEnd, rowStep, cancellationToken);

            return;
        }

        for (var row = rowStart; row < rowEnd; row += pass is 0 ? 2 * rowStep : rowStep)
        {
            if ((row & 15) is 0)
                cancellationToken.ThrowIfCancellationRequested();

            // Most of the positions are inside a transform block, where TryGetEdge rejects both edges of a pair
            if (pass is 0)
            {
                // The vertical edges are the left columns of the transform blocks: from a column, the next one of a row is at the
                // end of its transform block
                var row2 = row + rowStep;
                var hasRow2 = row2 < miRows;
                var first = (row >> subY) * miCols;
                var second = (row2 >> subY) * miCols;
                for (var col = 0; col < miCols;)
                {
                    var x = (col * Av1Constants.MiSize) >> subX;
                    var width = Av1Tables.TxWidth[txSizes[first + (col >> subX)]] - 1;
                    var isEdge = (x & width) is 0;
                    var next = (x | width) + 1;
                    if (hasRow2)
                    {
                        var width2 = Av1Tables.TxWidth[txSizes[second + (col >> subX)]] - 1;
                        isEdge |= (x & width2) is 0;
                        next = Math.Min(next, (x | width2) + 1);
                    }

                    if (isEdge)
                        filter.FilterEdgePair(plane, pass: 0, row, col, row2, col);

                    col = (next << subX) >> Av1Constants.MiSizeLog2;
                }
            }
            else
            {
                // A transform block has a horizontal edge on the row in all its columns or in none: after a pair without an
                // edge, the next pair that may have one starts in the next transform block of its second column
                var rowSizes = (row >> subY) * miCols;
                var y = (row * Av1Constants.MiSize) >> subY;
                for (var col = 0; col < miCols;)
                {
                    var col2 = col + colStep;
                    var isEdge = (y & (Av1Tables.TxHeight[txSizes[rowSizes + (col >> subX)]] - 1)) is 0;
                    if (col2 < miCols)
                    {
                        var txSz2 = txSizes[rowSizes + (col2 >> subX)];
                        if (!isEdge && (y & (Av1Tables.TxHeight[txSz2] - 1)) is not 0)
                        {
                            var next = ((((col2 * Av1Constants.MiSize) >> subX) | (Av1Tables.TxWidth[txSz2] - 1)) + 1) << subX >> Av1Constants.MiSizeLog2;
                            col = next & ~((2 * colStep) - 1);
                            continue;
                        }

                        isEdge = true;
                    }

                    if (isEdge)
                        filter.FilterEdgePair(plane, pass: 1, row, col, row, col2);

                    col += 2 * colStep;
                }
            }
        }
    }

    // Sets the levels of the edges of a pass of a plane when they are the same for the whole frame: an intra frame without
    // segments and without deltas per block, whose levels only depend on the header (ComputeFilterStrength)
    private bool TrySetFrameLevel(int plane, int pass)
    {
        if (!_header.FrameIsIntra || _header.SegmentationEnabled || _header.DeltaLfPresent)
            return false;

        SetFilterStrength(ComputeLevel(plane is 0 ? pass : plane + 1, segment: 0, Av1Constants.IntraFrame, modeType: 0, deltaLf: 0));
        return true;
    }

    // FilterRows with the levels of TrySetFrameLevel: the edges are the ones of TryGetEdge, which only depend on the
    // transform sizes in an intra frame. The positions are in units of 4 samples of the plane
    private readonly void FilterRowsWithFrameLevel(int plane, int pass, int rowStart, int rowEnd, int rowStep, CancellationToken cancellationToken)
    {
        var maxSize = plane is 0 ? 16 : 8;

        // The edges whose first luma sample is in the frame. The sizes of a row are at the start of a row of blocks
        var unitWidth = Av1Constants.MiSize << _subX;
        var unitHeight = Av1Constants.MiSize << _subY;
        var columns = Math.Min((_miCols + _subX) >> _subX, (_frameWidth + unitWidth - 1) / unitWidth);
        var rows = Math.Min((_decodedMiRows + _subY) >> _subY, (_frameHeight + unitHeight - 1) / unitHeight);
        var end = Math.Min((rowEnd + _subY) >> _subY, rows);
        var rowCount = pass is 0 ? 2 : 1;
        var count = 0;
        for (var row = rowStart / rowStep; row < end; row += rowCount)
        {
            if ((count++ & 15) is 0)
                cancellationToken.ThrowIfCancellationRequested();

            var sizes = _txSizes.Slice(row * _miCols, columns);
            var position = row * Av1Constants.MiSize * _stride;
            if (pass is 0)
            {
                var hasRow2 = row + 1 < rows;
                var sizes2 = hasRow2 ? _txSizes.Slice((row + 1) * _miCols, columns) : sizes;
                var previous = 0;
                var previous2 = 0;
                for (var column = 0; column < columns;)
                {
                    // The vertical edges are the left columns of the transform blocks: the next one of a row is at the end of
                    // its transform block
                    int width = Av1Tables.TxWidth[sizes[column]];
                    int width2 = Av1Tables.TxWidth[sizes2[column]];
                    var x = column * Av1Constants.MiSize;
                    if (column > 0)
                    {
                        var size = (x & (width - 1)) is 0 ? Math.Min(maxSize, Math.Min(width, previous)) : 0;
                        var size2 = hasRow2 && (x & (width2 - 1)) is 0 ? Math.Min(maxSize, Math.Min(width2, previous2)) : 0;
                        FilterEdgePair(plane, pass, position + x, size, size2);
                    }

                    previous = width;
                    previous2 = width2;
                    column = Math.Min((x | (width - 1)) + 1, (x | (width2 - 1)) + 1) >> Av1Constants.MiSizeLog2;
                }
            }
            else if (row > 0)
            {
                var above = _txSizes.Slice((row - 1) * _miCols, columns);
                var y = row * Av1Constants.MiSize;
                for (var column = 0; column < columns; column += 2)
                {
                    var size = GetHorizontalEdgeSize(sizes, above, column, y, maxSize);
                    var size2 = column + 1 < columns ? GetHorizontalEdgeSize(sizes, above, column + 1, y, maxSize) : 0;
                    if ((size | size2) is not 0)
                    {
                        FilterEdgePair(plane, pass, position + (column * Av1Constants.MiSize), size, size2);
                    }
                    else if (column + 1 < columns)
                    {
                        // A transform block has an edge on the row in all its columns or in none: the next pair that may have
                        // one has a column after the transform block of the second column
                        var last = (((column + 1) * Av1Constants.MiSize) | (Av1Tables.TxWidth[sizes[column + 1]] - 1)) >> Av1Constants.MiSizeLog2;
                        column = ((last + 1) & ~1) - 2;
                    }
                }
            }
        }

        static int GetHorizontalEdgeSize(ReadOnlySpan<byte> sizes, ReadOnlySpan<byte> above, int column, int y, int maxSize)
        {
            int height = Av1Tables.TxHeight[sizes[column]];
            return (y & (height - 1)) is 0 ? Math.Min(maxSize, Math.Min(height, (int)Av1Tables.TxHeight[above[column]])) : 0;
        }
    }

    // Filters the edge at a position and the next one along its lines, with the levels of the frame and their filter sizes, 0
    // for the positions without an edge
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly void FilterEdgePair(int plane, int pass, int position, int filterSize, int filterSize2)
    {
        var (step, lineStep) = pass is 0 ? (1, _stride) : (_stride, 1);
        if (filterSize == filterSize2)
        {
            if (filterSize is not 0)
                FilterLinePairs(_samples, position, step, lineStep, plane, filterSize, _bitDepth, _limit, _blimit, _thresh, _limit, _blimit, _thresh);

            return;
        }

        if (filterSize is not 0)
            FilterLines(_samples, position, step, lineStep, plane, filterSize, _bitDepth, _limit, _blimit, _thresh);

        if (filterSize2 is not 0)
            FilterLines(_samples, position + (Av1Constants.MiSize * lineStep), step, lineStep, plane, filterSize2, _bitDepth, _limit, _blimit, _thresh);
    }

    // Filters the edge (row, col) and the next one along its lines (row2, col2), outside the frame for the last edge of an odd
    // number: two edges of the same size are filtered together, 8 lines per vector
    private void FilterEdgePair(int plane, int pass, int row, int col, int row2, int col2)
    {
        var hasFirst = TryGetEdge(plane, pass, row, col, out var position, out var filterSize);
        var (limit, blimit, thresh) = (_limit, _blimit, _thresh);
        var position2 = 0;
        var filterSize2 = 0;
        var hasSecond = row2 < _decodedMiRows && col2 < _miCols && TryGetEdge(plane, pass, row2, col2, out position2, out filterSize2);
        var step = pass is 0 ? 1 : _stride;
        var lineStep = pass is 0 ? _stride : 1;
        if (hasFirst && hasSecond && filterSize == filterSize2)
        {
            FilterLinePairs(_samples, position, step, lineStep, plane, filterSize, _bitDepth, limit, blimit, thresh, _limit, _blimit, _thresh);
            return;
        }

        if (hasFirst)
            FilterLines(_samples, position, step, lineStep, plane, filterSize, _bitDepth, limit, blimit, thresh);

        if (hasSecond)
            FilterLines(_samples, position2, step, lineStep, plane, filterSize2, _bitDepth, _limit, _blimit, _thresh);
    }

    // Section 7.14.2 "Edge loop filter process": whether the edge is filtered, the position of its first line, its filter
    // size, and its levels in _limit, _blimit and _thresh
    private bool TryGetEdge(int plane, int pass, int row, int col, out int position, out int filterSize)
    {
        position = 0;
        filterSize = 0;
        var subX = _subX;
        var subY = _subY;
        var dx = pass is 0 ? 1 : 0;
        var dy = 1 - dx;
        var x = col * Av1Constants.MiSize;
        var y = row * Av1Constants.MiSize;
        row |= subY;
        col |= subX;
        if (x >= _frameWidth || y >= _frameHeight || (pass is 0 && x is 0) || (pass is 1 && y is 0))
            return false;

        var xP = x >> subX;
        var yP = y >> subY;
        var txSizes = _txSizes;
        var txSz = txSizes[((row >> subY) * _miCols) + (col >> subX)];

        // Most of the positions are inside a transform block: they are rejected before the state of the block is read
        var isTxEdge = pass is 0 ? (xP & (Av1Tables.TxWidth[txSz] - 1)) is 0 : (yP & (Av1Tables.TxHeight[txSz] - 1)) is 0;
        if (!isTxEdge)
            return false;

        var prevRow = row - (dy << subY);
        var prevCol = col - (dx << subX);
        var index = (row * _miCols) + col;
        var prevTxSz = txSizes[((prevRow >> subY) * _miCols) + (prevCol >> subX)];
        var baseSize = pass is 0
            ? Math.Min(Av1Tables.TxWidth[prevTxSz], Av1Tables.TxWidth[txSz])
            : Math.Min(Av1Tables.TxHeight[prevTxSz], Av1Tables.TxHeight[txSz]);

        // The edges of intra blocks are filtered: the block edge and the skip flag only matter for the others
        var isIntra = _refFrames.IsEmpty || _refFrames[index * 2] <= Av1Constants.IntraFrame;
        if (!isIntra)
        {
            var miSize = _miSizes[index];
            var planeSize = Av1Tables.SubsampledSize[(((miSize * 2) + subX) * 2) + subY];
            var skip = (_flags[index] & Av1FrameState.SkipFlag) is not 0;

            // The block and transform sizes are powers of two, and xP is not negative
            var isBlockEdge = pass is 0
                ? (xP & ((4 * Av1Tables.Num4x4BlocksWide[planeSize]) - 1)) is 0
                : (yP & ((4 * Av1Tables.Num4x4BlocksHigh[planeSize]) - 1)) is 0;
            if (!isBlockEdge && skip)
                return false;
        }

        // Section 7.14.3 "Filter size process"
        filterSize = Math.Min(plane is 0 ? 16 : 8, baseSize);
        ComputeFilterStrength(row, col, plane, pass);
        if (_lvl is 0)
            ComputeFilterStrength(prevRow, prevCol, plane, pass);

        // The 4 lines of the edge start at the position: rows for a vertical edge, columns for a horizontal one
        position = (yP * _stride) + xP;
        return _lvl is not 0;
    }

    /// <summary>
    /// Filters the 4 lines of an edge (section 7.14.6 for each line): the line i crosses the edge at
    /// <paramref name="position"/> + i * <paramref name="lineStep"/>, and its samples are <paramref name="step"/> apart.
    /// </summary>
    /// <remarks>
    /// With 128-bit hardware vectors, the 4 lines are the lanes of the vectors: each line only reads and writes its own
    /// samples, and every lane computes the masks and the filters of its line with the integer arithmetic of
    /// <see cref="FilterSamples"/>, then takes the result that its masks select.
    /// </remarks>
    internal static void FilterLines(Span<ushort> samples, int position, int step, int lineStep, int plane, int filterSize, int bitDepth, int limit, int blimit, int thresh)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            FilterLinesVector(samples, position, step, lineStep, plane, filterSize, bitDepth, limit, blimit, thresh);
        }
        else
        {
            FilterLinesScalar(samples, position, step, lineStep, plane, filterSize, bitDepth, limit, blimit, thresh);
        }
    }

    /// <summary>The scalar reference of <see cref="FilterLines"/>.</summary>
    internal static void FilterLinesScalar(Span<ushort> samples, int position, int step, int lineStep, int plane, int filterSize, int bitDepth, int limit, int blimit, int thresh)
    {
        for (var i = 0; i < Av1Constants.MiSize; i++)
        {
            FilterSamples(samples, position + (i * lineStep), step, plane, filterSize, bitDepth, limit, blimit, thresh);
        }
    }

    /// <summary>
    /// Filters the 8 lines of two consecutive edges of the same filter size: the lines of the edge at
    /// <paramref name="position"/>, with the levels <paramref name="limit0"/>, <paramref name="blimit0"/> and
    /// <paramref name="thresh0"/>, then the lines of the next edge, 4 lines further, with the levels <paramref name="limit1"/>,
    /// <paramref name="blimit1"/> and <paramref name="thresh1"/>.
    /// </summary>
    /// <remarks>
    /// With the <see cref="Av1Simd"/> operations, the 8 lines are the 16-bit lanes of the vectors, the lanes of each edge
    /// with its levels: the differences of samples have 13 bits with their sign, the narrow filter stays within 15 bits
    /// (3 * 4095 + 2048), and the sums of the wide filters, at most 16 * 4095 + 8, are computed modulo 2^16 as unsigned
    /// values, which they fit.
    /// </remarks>
    internal static void FilterLinePairs(Span<ushort> samples, int position, int step, int lineStep, int plane, int filterSize, int bitDepth, int limit0, int blimit0, int thresh0, int limit1, int blimit1, int thresh1)
    {
        if (Av1Simd.IsSupported && (step is 1 || lineStep is 1))
        {
            if (filterSize is 4)
            {
                FilterLinePairsVector<Length4>(samples, position, step, lineStep, bitDepth, limit0, blimit0, thresh0, limit1, blimit1, thresh1);
            }
            else if (plane is not 0)
            {
                FilterLinePairsVector<Length6>(samples, position, step, lineStep, bitDepth, limit0, blimit0, thresh0, limit1, blimit1, thresh1);
            }
            else if (filterSize is 8)
            {
                FilterLinePairsVector<Length8>(samples, position, step, lineStep, bitDepth, limit0, blimit0, thresh0, limit1, blimit1, thresh1);
            }
            else
            {
                FilterLinePairsVector<Length16>(samples, position, step, lineStep, bitDepth, limit0, blimit0, thresh0, limit1, blimit1, thresh1);
            }
        }
        else
        {
            FilterLinesScalar(samples, position, step, lineStep, plane, filterSize, bitDepth, limit0, blimit0, thresh0);
            FilterLinesScalar(samples, position + (Av1Constants.MiSize * lineStep), step, lineStep, plane, filterSize, bitDepth, limit1, blimit1, thresh1);
        }
    }

    // FilterLinesVector for the 8 lines of two edges in 16-bit lanes, for a length of the filter (filterLen in section
    // 7.14.6.2): a type argument, so that each length is compiled with its samples in registers. The samples p6 to q6 are the
    // ones at the offsets -7 to 6 from the edge
    private static void FilterLinePairsVector<TLength>(Span<ushort> samples, int position, int step, int lineStep, int bitDepth, int limit0, int blimit0, int thresh0, int limit1, int blimit1, int thresh1)
    {
        // The samples of the lines that are read and written: 2, 4 or 8 on each side of a vertical edge, in 8 rows, or the
        // ones of the filter on each side of a horizontal edge, in 8 columns. The slice checks their first and last ones, the
        // others are between them
        var isVertical = step is 1;
        int reach;
        if (isVertical)
        {
            reach = typeof(TLength) == typeof(Length4) ? 2 : typeof(TLength) == typeof(Length16) ? 8 : 4;
        }
        else
        {
            reach = typeof(TLength) == typeof(Length4) ? 2 : typeof(TLength) == typeof(Length6) ? 3 : typeof(TLength) == typeof(Length8) ? 4 : 7;
        }

        var first = position - (reach * step);
        ref var origin = ref unsafe(MemoryMarshal.GetReference(samples[first..(isVertical ? position + (7 * lineStep) + reach : position + ((reach - 1) * step) + 8)]));
        ref var edge = ref unsafe(Unsafe.Add(ref origin, reach * step));
        var p6 = Vector128<short>.Zero;
        var p5 = Vector128<short>.Zero;
        var p4 = Vector128<short>.Zero;
        var p3 = Vector128<short>.Zero;
        var p2 = Vector128<short>.Zero;
        Vector128<short> p1;
        Vector128<short> p0;
        Vector128<short> q0;
        Vector128<short> q1;
        var q2 = Vector128<short>.Zero;
        var q3 = Vector128<short>.Zero;
        var q4 = Vector128<short>.Zero;
        var q5 = Vector128<short>.Zero;
        var q6 = Vector128<short>.Zero;

        // The outermost columns that the rows of 16 samples of a vertical edge hold, which the filter does not read
        var p7 = Vector128<short>.Zero;
        var q7 = Vector128<short>.Zero;
        if (isVertical)
        {
            if (typeof(TLength) == typeof(Length4))
            {
                Av1Simd.TransposeRows4(LoadHalf(ref origin, 0), LoadHalf(ref origin, lineStep), LoadHalf(ref origin, 2 * lineStep), LoadHalf(ref origin, 3 * lineStep), LoadHalf(ref origin, 4 * lineStep), LoadHalf(ref origin, 5 * lineStep), LoadHalf(ref origin, 6 * lineStep), LoadHalf(ref origin, 7 * lineStep), out p1, out p0, out q0, out q1);
            }
            else if (typeof(TLength) == typeof(Length16))
            {
                LoadTransposed(ref origin, lineStep, out p7, out p6, out p5, out p4, out p3, out p2, out p1, out p0);
                LoadTransposed(ref edge, lineStep, out q0, out q1, out q2, out q3, out q4, out q5, out q6, out q7);
            }
            else
            {
                LoadTransposed(ref origin, lineStep, out p3, out p2, out p1, out p0, out q0, out q1, out q2, out q3);
            }
        }
        else
        {
            p1 = Load(ref edge, -2 * step);
            p0 = Load(ref edge, -step);
            q0 = Load(ref edge, 0);
            q1 = Load(ref edge, step);
            if (typeof(TLength) != typeof(Length4))
            {
                p2 = Load(ref edge, -3 * step);
                q2 = Load(ref edge, 2 * step);
            }

            if (typeof(TLength) == typeof(Length8) || typeof(TLength) == typeof(Length16))
            {
                p3 = Load(ref edge, -4 * step);
                q3 = Load(ref edge, 3 * step);
            }

            if (typeof(TLength) == typeof(Length16))
            {
                p6 = Load(ref edge, -7 * step);
                p5 = Load(ref edge, -6 * step);
                p4 = Load(ref edge, -5 * step);
                q4 = Load(ref edge, 4 * step);
                q5 = Load(ref edge, 5 * step);
                q6 = Load(ref edge, 6 * step);
            }
        }

        // The filter mask process: a line is filtered when none of the differences is above its limit
        var shift = bitDepth - 8;
        var inner = Vector128.Max(Av1Simd.AbsoluteDifference(p1, p0), Av1Simd.AbsoluteDifference(q1, q0));
        var steps = inner;
        if (typeof(TLength) != typeof(Length4))
            steps = Vector128.Max(steps, Vector128.Max(Av1Simd.AbsoluteDifference(p2, p1), Av1Simd.AbsoluteDifference(q2, q1)));

        if (typeof(TLength) == typeof(Length8) || typeof(TLength) == typeof(Length16))
            steps = Vector128.Max(steps, Vector128.Max(Av1Simd.AbsoluteDifference(p3, p2), Av1Simd.AbsoluteDifference(q3, q2)));

        var across = Av1Simd.AbsoluteDifference(p0, q0);
        var masked = Vector128.GreaterThan(steps, Halves(limit0 << shift, limit1 << shift))
            | Vector128.GreaterThan(across + across + (Av1Simd.AbsoluteDifference(p1, q1) >> 1), Halves(blimit0 << shift, blimit1 << shift));
        if (masked == Vector128<short>.AllBitsSet)
            return;

        // The lines that the narrow filter, the filter of 8 (6 for the chroma) samples and the one of 16 samples apply to
        var useNarrow = ~masked;
        var useWide = Vector128<short>.Zero;
        var useWide16 = Vector128<short>.Zero;
        var hasWide = false;
        var hasWide16 = false;
        if (typeof(TLength) != typeof(Length4))
        {
            var flat = Vector128.Max(inner, Vector128.Max(Av1Simd.AbsoluteDifference(p2, p0), Av1Simd.AbsoluteDifference(q2, q0)));
            if (typeof(TLength) == typeof(Length8) || typeof(TLength) == typeof(Length16))
                flat = Vector128.Max(flat, Vector128.Max(Av1Simd.AbsoluteDifference(p3, p0), Av1Simd.AbsoluteDifference(q3, q0)));

            var thresholdBd = Vector128.Create((short)(1 << shift));
            var isSteep = Vector128.GreaterThan(flat, thresholdBd);
            useWide = Vector128.AndNot(useNarrow, isSteep);
            useNarrow &= isSteep;
            hasWide = useWide != Vector128<short>.Zero;
            if (typeof(TLength) == typeof(Length16) && hasWide)
            {
                var flat2 = Vector128.Max(
                    Vector128.Max(Vector128.Max(Av1Simd.AbsoluteDifference(p4, p0), Av1Simd.AbsoluteDifference(q4, q0)), Vector128.Max(Av1Simd.AbsoluteDifference(p5, p0), Av1Simd.AbsoluteDifference(q5, q0))),
                    Vector128.Max(Av1Simd.AbsoluteDifference(p6, p0), Av1Simd.AbsoluteDifference(q6, q0)));
                var isSteep2 = Vector128.GreaterThan(flat2, thresholdBd);
                useWide16 = Vector128.AndNot(useWide, isSteep2);
                useWide &= isSteep2;
                hasWide16 = useWide16 != Vector128<short>.Zero;
            }
        }

        var (o1, o0, r0, r1) = (p1, p0, q0, q1);
        if (useNarrow != Vector128<short>.Zero)
        {
            var isHev = Vector128.GreaterThan(inner, Halves(thresh0 << shift, thresh1 << shift));
            NarrowFilterPairs(ref o1, ref o0, ref r0, ref r1, isHev, useNarrow, bitDepth);
        }

        if (typeof(TLength) == typeof(Length4) || !hasWide)
        {
            // The narrow filter changes 2 samples on each side
            if (isVertical)
            {
                StoreTransposed4(ref unsafe(Unsafe.Add(ref edge, -2)), lineStep, o1, o0, r0, r1);
            }
            else
            {
                Store(ref edge, -2 * step, o1);
                Store(ref edge, -step, o0);
                Store(ref edge, 0, r0);
                Store(ref edge, step, r1);
            }

            return;
        }

        if (typeof(TLength) == typeof(Length6))
        {
            WideFilter6Pairs(p2, p1, p0, q0, q1, q2, ref o1, ref o0, ref r0, ref r1, useWide);
            if (isVertical)
            {
                StoreTransposed4(ref unsafe(Unsafe.Add(ref edge, -2)), lineStep, o1, o0, r0, r1);
            }
            else
            {
                Store(ref edge, -2 * step, o1);
                Store(ref edge, -step, o0);
                Store(ref edge, 0, r0);
                Store(ref edge, step, r1);
            }

            return;
        }

        // The filter of 8 samples changes 3 samples on each side
        var o2 = p2;
        var r2 = q2;
        if (typeof(TLength) == typeof(Length8) || useWide != Vector128<short>.Zero)
            WideFilter8Pairs(p3, p2, p1, p0, q0, q1, q2, q3, ref o2, ref o1, ref o0, ref r0, ref r1, ref r2, useWide);

        if (typeof(TLength) == typeof(Length8) || !hasWide16)
        {
            if (isVertical)
            {
                StoreTransposed(ref unsafe(Unsafe.Add(ref edge, -4)), lineStep, p3, o2, o1, o0, r0, r1, r2, q3);
            }
            else
            {
                Store(ref edge, -3 * step, o2);
                Store(ref edge, -2 * step, o1);
                Store(ref edge, -step, o0);
                Store(ref edge, 0, r0);
                Store(ref edge, step, r1);
                Store(ref edge, 2 * step, r2);
            }

            return;
        }

        // The filter of 16 samples changes 6 samples on each side. The sums are unsigned and wrap, their final values fit 16
        // bits: each output adds the 13 samples around it and the 3 nearest ones, p6 and q6 for the ones beyond them
        var wide = (p6 * 6) + p5 + p4 + p3 + p2 + p1 + p0 + q0;
        var narrow = p6 + p5 + p4 + Vector128.Create((short)8);
        var o5 = Select(useWide16, wide + narrow, p5);
        wide += q1 - p6;
        narrow += p3 - p6;
        var o4 = Select(useWide16, wide + narrow, p4);
        wide += q2 - p6;
        narrow += p2 - p5;
        var o3 = Select(useWide16, wide + narrow, p3);
        wide += q3 - p6;
        narrow += p1 - p4;
        o2 = Select(useWide16, wide + narrow, o2);
        wide += q4 - p6;
        narrow += p0 - p3;
        o1 = Select(useWide16, wide + narrow, o1);
        wide += q5 - p6;
        narrow += q0 - p2;
        o0 = Select(useWide16, wide + narrow, o0);
        wide += q6 - p6;
        narrow += q1 - p1;
        r0 = Select(useWide16, wide + narrow, r0);
        wide += q6 - p5;
        narrow += q2 - p0;
        r1 = Select(useWide16, wide + narrow, r1);
        wide += q6 - p4;
        narrow += q3 - q0;
        r2 = Select(useWide16, wide + narrow, r2);
        wide += q6 - p3;
        narrow += q4 - q1;
        var r3 = Select(useWide16, wide + narrow, q3);
        wide += q6 - p2;
        narrow += q5 - q2;
        var r4 = Select(useWide16, wide + narrow, q4);
        wide += q6 - p1;
        narrow += q6 - q3;
        var r5 = Select(useWide16, wide + narrow, q5);
        if (isVertical)
        {
            StoreTransposed(ref origin, lineStep, p7, p6, o5, o4, o3, o2, o1, o0);
            StoreTransposed(ref edge, lineStep, r0, r1, r2, r3, r4, r5, q6, q7);
        }
        else
        {
            Store(ref edge, -6 * step, o5);
            Store(ref edge, -5 * step, o4);
            Store(ref edge, -4 * step, o3);
            Store(ref edge, -3 * step, o2);
            Store(ref edge, -2 * step, o1);
            Store(ref edge, -step, o0);
            Store(ref edge, 0, r0);
            Store(ref edge, step, r1);
            Store(ref edge, 2 * step, r2);
            Store(ref edge, 3 * step, r3);
            Store(ref edge, 4 * step, r4);
            Store(ref edge, 5 * step, r5);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> Halves(int first, int second) => Vector128.Create(Vector64.Create((short)first), Vector64.Create((short)second));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> Select(Vector128<short> selected, Vector128<short> sum, Vector128<short> other) => Vector128.ConditionalSelect(selected, sum >>> 4, other);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Load(ref ushort edge, int offset) => unsafe(Vector128.LoadUnsafe(ref Unsafe.Add(ref edge, offset))).AsInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> LoadHalf(ref ushort edge, int offset) => unsafe(Vector64.LoadUnsafe(ref Unsafe.Add(ref edge, offset))).ToVector128().AsInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(ref ushort edge, int offset, Vector128<short> values)
    {
        unsafe
        {
            values.AsUInt16().StoreUnsafe(ref Unsafe.Add(ref edge, offset));
        }
    }

    // The columns of 8 rows of 8 samples
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadTransposed(ref ushort first, int lineStep, out Vector128<short> c0, out Vector128<short> c1, out Vector128<short> c2, out Vector128<short> c3, out Vector128<short> c4, out Vector128<short> c5, out Vector128<short> c6, out Vector128<short> c7)
        => Av1Simd.Transpose(Load(ref first, 0), Load(ref first, lineStep), Load(ref first, 2 * lineStep), Load(ref first, 3 * lineStep), Load(ref first, 4 * lineStep), Load(ref first, 5 * lineStep), Load(ref first, 6 * lineStep), Load(ref first, 7 * lineStep), out c0, out c1, out c2, out c3, out c4, out c5, out c6, out c7);

    // Writes 8 columns to 8 rows of 8 samples
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreTransposed(ref ushort first, int lineStep, Vector128<short> c0, Vector128<short> c1, Vector128<short> c2, Vector128<short> c3, Vector128<short> c4, Vector128<short> c5, Vector128<short> c6, Vector128<short> c7)
    {
        Av1Simd.Transpose(c0, c1, c2, c3, c4, c5, c6, c7, out var row0, out var row1, out var row2, out var row3, out var row4, out var row5, out var row6, out var row7);
        Store(ref first, 0, row0);
        Store(ref first, lineStep, row1);
        Store(ref first, 2 * lineStep, row2);
        Store(ref first, 3 * lineStep, row3);
        Store(ref first, 4 * lineStep, row4);
        Store(ref first, 5 * lineStep, row5);
        Store(ref first, 6 * lineStep, row6);
        Store(ref first, 7 * lineStep, row7);
    }

    // Writes 4 columns to 8 rows of 4 samples
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreTransposed4(ref ushort first, int lineStep, Vector128<short> c0, Vector128<short> c1, Vector128<short> c2, Vector128<short> c3)
    {
        Av1Simd.TransposeColumns4(c0, c1, c2, c3, out var rows01, out var rows23, out var rows45, out var rows67);
        unsafe
        {
            rows01.AsUInt16().GetLower().StoreUnsafe(ref first);
            rows01.AsUInt16().GetUpper().StoreUnsafe(ref Unsafe.Add(ref first, lineStep));
            rows23.AsUInt16().GetLower().StoreUnsafe(ref Unsafe.Add(ref first, 2 * lineStep));
            rows23.AsUInt16().GetUpper().StoreUnsafe(ref Unsafe.Add(ref first, 3 * lineStep));
            rows45.AsUInt16().GetLower().StoreUnsafe(ref Unsafe.Add(ref first, 4 * lineStep));
            rows45.AsUInt16().GetUpper().StoreUnsafe(ref Unsafe.Add(ref first, 5 * lineStep));
            rows67.AsUInt16().GetLower().StoreUnsafe(ref Unsafe.Add(ref first, 6 * lineStep));
            rows67.AsUInt16().GetUpper().StoreUnsafe(ref Unsafe.Add(ref first, 7 * lineStep));
        }
    }

    // NarrowFilterVector in 16-bit lanes: p1 to q1 hold the samples, and receive the filtered ones on the lanes of selected
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void NarrowFilterPairs(ref Vector128<short> p1, ref Vector128<short> p0, ref Vector128<short> q0, ref Vector128<short> q1, Vector128<short> hevMask, Vector128<short> selected, int bitDepth)
    {
        var offset = Vector128.Create((short)(0x80 << (bitDepth - 8)));
        var min = -offset;
        var max = offset - Vector128<short>.One;
        var ps1 = p1 - offset;
        var ps0 = p0 - offset;
        var qs0 = q0 - offset;
        var qs1 = q1 - offset;

        // The filters are zero on the lanes that are not selected, whose samples stay the same
        var filter = hevMask & Clamp(ps1 - qs1, min, max);
        var difference = qs0 - ps0;
        filter = Clamp(filter + difference + difference + difference, min, max) & selected;
        var filter1 = Vector128.Min(filter + Vector128.Create((short)4), max) >> 3;
        var filter2 = Vector128.Min(filter + Vector128.Create((short)3), max) >> 3;
        q0 = Clamp(qs0 - filter1, min, max) + offset;
        p0 = Clamp(ps0 + filter2, min, max) + offset;
        filter = Vector128.AndNot((filter1 + Vector128<short>.One) >> 1, hevMask) & selected;
        q1 = Clamp(qs1 - filter, min, max) + offset;
        p1 = Clamp(ps1 + filter, min, max) + offset;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> Clamp(Vector128<short> value, Vector128<short> min, Vector128<short> max) => Vector128.Min(Vector128.Max(value, min), max);
    }

    // WideFilterVector in 16-bit lanes for the filter of 8 luma samples (n = 3): o2 to r2 receive the filtered samples on the
    // lanes of selected
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WideFilter8Pairs(Vector128<short> p3, Vector128<short> p2, Vector128<short> p1, Vector128<short> p0, Vector128<short> q0, Vector128<short> q1, Vector128<short> q2, Vector128<short> q3, ref Vector128<short> o2, ref Vector128<short> o1, ref Vector128<short> o0, ref Vector128<short> r0, ref Vector128<short> r1, ref Vector128<short> r2, Vector128<short> selected)
    {
        // The sum of the 7 samples around an output, p3 and q3 for the ones beyond them, plus the output and the rounding
        var wide = p3 + p3 + p3 + p2 + p1 + p0 + q0 + Vector128.Create((short)4);
        o2 = Vector128.ConditionalSelect(selected, (wide + p2) >>> 3, o2);
        wide += q1 - p3;
        o1 = Vector128.ConditionalSelect(selected, (wide + p1) >>> 3, o1);
        wide += q2 - p3;
        o0 = Vector128.ConditionalSelect(selected, (wide + p0) >>> 3, o0);
        wide += q3 - p3;
        r0 = Vector128.ConditionalSelect(selected, (wide + q0) >>> 3, r0);
        wide += q3 - p2;
        r1 = Vector128.ConditionalSelect(selected, (wide + q1) >>> 3, r1);
        wide += q3 - p1;
        r2 = Vector128.ConditionalSelect(selected, (wide + q2) >>> 3, r2);
    }

    // WideFilter8Pairs for the filter of 6 chroma samples (n = 2)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WideFilter6Pairs(Vector128<short> p2, Vector128<short> p1, Vector128<short> p0, Vector128<short> q0, Vector128<short> q1, Vector128<short> q2, ref Vector128<short> o1, ref Vector128<short> o0, ref Vector128<short> r0, ref Vector128<short> r1, Vector128<short> selected)
    {
        // The sum of the 5 samples around an output and the one of the 3 nearest, p2 and q2 for the ones beyond them
        var sum = p2 + p2 + p2 + p1 + p1 + p0 + p0 + q0 + Vector128.Create((short)4);
        o1 = Vector128.ConditionalSelect(selected, sum >>> 3, o1);
        sum += q1 + q0 - p2 - p2;
        o0 = Vector128.ConditionalSelect(selected, sum >>> 3, o0);
        sum += q2 + q1 - p2 - p1;
        r0 = Vector128.ConditionalSelect(selected, sum >>> 3, r0);
        sum += q2 + q2 - p1 - p0;
        r1 = Vector128.ConditionalSelect(selected, sum >>> 3, r1);
    }

    // The entries of the vectors of the samples are written before they are read: the masks and the filters read the
    // offsets -reach to reach - 1, which are loaded, and the outputs are copied from them
    [SkipLocalsInit]
    private static void FilterLinesVector(Span<ushort> samples, int position, int step, int lineStep, int plane, int filterSize, int bitDepth, int limit, int blimit, int thresh)
    {
        var shift = bitDepth - 8;
        int filterLen;
        if (filterSize is 4)
        {
            filterLen = 4;
        }
        else if (plane is not 0)
        {
            filterLen = 6;
        }
        else
        {
            filterLen = filterSize is 8 ? 8 : 16;
        }

        // The samples of the lines at the offsets -8 to 7 from the edge, index 8 + offset: the ones that the masks and the
        // filter of the edge read
        var reach = filterSize >= 16 ? 7 : filterLen >= 8 ? 4 : filterLen >= 6 ? 3 : 2;
        Span<Vector128<int>> v = unsafe(stackalloc Vector128<int>[16]);
        var transposed = step is 1 && Av1Simd.IsSupported;
        if (transposed)
        {
            // A vertical edge: the samples of a line are consecutive samples of a row, 8 on each side of the edge for the
            // widest filter and 4 otherwise, transposed into the lanes (the edge has at least as many samples on each side)
            var half = reach > 4 ? 8 : 4;
            for (var start = -half; start < half; start += 8)
            {
                var first = position + start;
                Av1Simd.LoadTransposed(samples, first, lineStep, v.Slice(8 + start, 8));
            }
        }
        else
        {
            for (var k = -reach; k < reach; k++)
            {
                v[8 + k] = Load(samples, position + (k * step), lineStep);
            }
        }

        var p0 = v[7];
        var p1 = v[6];
        var q0 = v[8];
        var q1 = v[9];
        var limitBd = Vector128.Create(limit << shift);
        var hevMask = Vector128.GreaterThan(Vector128.Abs(p1 - p0), Vector128.Create(thresh << shift)) | Vector128.GreaterThan(Vector128.Abs(q1 - q0), Vector128.Create(thresh << shift));
        var masked = Vector128.GreaterThan(Vector128.Abs(p1 - p0), limitBd)
            | Vector128.GreaterThan(Vector128.Abs(q1 - q0), limitBd)
            | Vector128.GreaterThan((Vector128.Abs(p0 - q0) * 2) + (Vector128.Abs(p1 - q1) >> 1), Vector128.Create(blimit << shift));
        if (filterLen >= 6)
            masked |= Vector128.GreaterThan(Vector128.Abs(v[5] - p1), limitBd) | Vector128.GreaterThan(Vector128.Abs(v[10] - q1), limitBd);

        if (filterLen >= 8)
            masked |= Vector128.GreaterThan(Vector128.Abs(v[4] - v[5]), limitBd) | Vector128.GreaterThan(Vector128.Abs(v[11] - v[10]), limitBd);

        if (masked == Vector128<int>.AllBitsSet)
            return;

        var thresholdBd = Vector128.Create(1 << shift);
        var flatMask = Vector128<int>.Zero;
        if (filterSize >= 8)
        {
            flatMask = Vector128.LessThanOrEqual(Vector128.Abs(p1 - p0), thresholdBd) & Vector128.LessThanOrEqual(Vector128.Abs(q1 - q0), thresholdBd)
                & Vector128.LessThanOrEqual(Vector128.Abs(v[5] - p0), thresholdBd) & Vector128.LessThanOrEqual(Vector128.Abs(v[10] - q0), thresholdBd);
            if (filterLen >= 8)
                flatMask &= Vector128.LessThanOrEqual(Vector128.Abs(v[4] - p0), thresholdBd) & Vector128.LessThanOrEqual(Vector128.Abs(v[11] - q0), thresholdBd);
        }

        var flatMask2 = Vector128<int>.Zero;
        if (filterSize >= 16)
        {
            flatMask2 = Vector128<int>.AllBitsSet;
            for (var k = 4; k <= 6; k++)
            {
                flatMask2 &= Vector128.LessThanOrEqual(Vector128.Abs(v[7 - k] - p0), thresholdBd) & Vector128.LessThanOrEqual(Vector128.Abs(v[8 + k] - q0), thresholdBd);
            }
        }

        // The lines that each filter applies to
        var unmasked = ~masked;
        var useNarrow = filterSize is 4 ? unmasked : unmasked & ~flatMask;
        var useWide8 = filterSize is 4 ? Vector128<int>.Zero : filterSize is 8 ? unmasked & flatMask : unmasked & flatMask & ~flatMask2;
        var useWide16 = filterSize >= 16 ? unmasked & flatMask & flatMask2 : Vector128<int>.Zero;
        Span<Vector128<int>> output = unsafe(stackalloc Vector128<int>[16]);
        var loaded = transposed ? (reach > 4 ? 8 : 4) : reach;
        v.Slice(8 - loaded, 2 * loaded).CopyTo(output[(8 - loaded)..]);
        if (useNarrow != Vector128<int>.Zero)
            NarrowFilterVector(v, output, hevMask, useNarrow, bitDepth);

        if (useWide8 != Vector128<int>.Zero)
            WideFilterVector(v, output, useWide8, plane is 0 ? 3 : 2, plane is 0 ? 0 : 1, log2Size: 3);

        if (useWide16 != Vector128<int>.Zero)
            WideFilterVector(v, output, useWide16, 6, 1, log2Size: 4);

        // The filters write the offsets -6 to 5 at most
        if (transposed)
        {
            // The rows are written back whole: the samples that no filter changed are written with their value
            for (var start = -loaded; start < loaded; start += 8)
            {
                Av1Simd.StoreTransposed(samples, position + start, lineStep, output.Slice(8 + start, 8));
            }

            return;
        }

        var written = Math.Min(reach, 6);
        for (var k = -written; k < written; k++)
        {
            Store(samples, position + (k * step), lineStep, output[8 + k]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<int> Load(Span<ushort> samples, int position, int lineStep)
        {
            if (lineStep is 1)
                return Vector128.WidenLower(Vector64.Create(samples.Slice(position, 4)).ToVector128()).AsInt32();

            return Vector128.Create(samples[position], samples[position + lineStep], samples[position + (2 * lineStep)], samples[position + (3 * lineStep)]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Store(Span<ushort> samples, int position, int lineStep, Vector128<int> values)
        {
            if (lineStep is 1)
            {
                Vector128.Narrow(values.AsUInt32(), values.AsUInt32()).GetLower().CopyTo(samples.Slice(position, 4));
                return;
            }

            samples[position] = (ushort)values.GetElement(0);
            samples[position + lineStep] = (ushort)values.GetElement(1);
            samples[position + (2 * lineStep)] = (ushort)values.GetElement(2);
            samples[position + (3 * lineStep)] = (ushort)values.GetElement(3);
        }
    }

    // NarrowFilter on the lanes of selected: the samples p1 to q1 of the output
    private static void NarrowFilterVector(ReadOnlySpan<Vector128<int>> v, Span<Vector128<int>> output, Vector128<int> hevMask, Vector128<int> selected, int bitDepth)
    {
        var offset = Vector128.Create(0x80 << (bitDepth - 8));
        var min = Vector128.Create(-(1 << (bitDepth - 1)));
        var max = Vector128.Create((1 << (bitDepth - 1)) - 1);
        var ps1 = v[6] - offset;
        var ps0 = v[7] - offset;
        var qs0 = v[8] - offset;
        var qs1 = v[9] - offset;
        var filter = Vector128.ConditionalSelect(hevMask, Clamp(ps1 - qs1, min, max), Vector128<int>.Zero);
        filter = Clamp(filter + ((qs0 - ps0) * 3), min, max);
        var filter1 = Clamp(filter + Vector128.Create(4), min, max) >> 3;
        var filter2 = Clamp(filter + Vector128.Create(3), min, max) >> 3;
        output[8] = Vector128.ConditionalSelect(selected, Clamp(qs0 - filter1, min, max) + offset, output[8]);
        output[7] = Vector128.ConditionalSelect(selected, Clamp(ps0 + filter2, min, max) + offset, output[7]);
        var outer = selected & ~hevMask;
        filter = (filter1 + Vector128<int>.One) >> 1;
        output[9] = Vector128.ConditionalSelect(outer, Clamp(qs1 - filter, min, max) + offset, output[9]);
        output[6] = Vector128.ConditionalSelect(outer, Clamp(ps1 + filter, min, max) + offset, output[6]);

        static Vector128<int> Clamp(Vector128<int> value, Vector128<int> min, Vector128<int> max) => Vector128.Min(Vector128.Max(value, min), max);
    }

    // WideFilter on the lanes of selected: the outputs at the offsets -n to n - 1, with the sliding sums of the scalar code
    private static void WideFilterVector(ReadOnlySpan<Vector128<int>> v, Span<Vector128<int>> output, Vector128<int> selected, int n, int n2, int log2Size)
    {
        var wide = Vector128<int>.Zero;
        for (var j = -n; j <= n; j++)
        {
            wide += Tap(v, -n + j, n);
        }

        var narrow = Vector128<int>.Zero;
        for (var j = -n2; j <= n2; j++)
        {
            narrow += Tap(v, -n + j, n);
        }

        var round = Vector128.Create(1 << (log2Size - 1));
        for (var i = -n; i < n; i++)
        {
            output[8 + i] = Vector128.ConditionalSelect(selected, (wide + narrow + round) >> log2Size, output[8 + i]);
            wide += Tap(v, i + n + 1, n) - Tap(v, i - n, n);
            narrow += Tap(v, i + n2 + 1, n) - Tap(v, i - n2, n);
        }

        static Vector128<int> Tap(ReadOnlySpan<Vector128<int>> v, int p, int n) => v[8 + Math.Clamp(p, -(n + 1), n)];
    }

    // Sections 7.14.4 "Adaptive filter strength process" and 7.14.5 "Adaptive filter strength selection process"
    private void ComputeFilterStrength(int row, int col, int plane, int pass)
    {
        var index = (row * _miCols) + col;
        int segment = _segmentIds[index];
        var reference = _refFrames.IsEmpty ? Av1Constants.IntraFrame : _refFrames[index * 2];
        int mode = _yModes[index];
        var modeType = mode >= Av1Constants.Nearestmv && mode is not Av1Constants.Globalmv and not Av1Constants.GlobalGlobalmv ? 1 : 0;
        var i = plane is 0 ? pass : plane + 1;
        int lvlSeg;
        if (!_levels.IsEmpty && (uint)segment < Av1Constants.MaxSegments && (uint)reference < Av1Constants.TotalRefsPerFrame)
        {
            lvlSeg = _levels[GetLevelIndex(i, segment, reference, modeType)];
        }
        else
        {
            var deltaLf = 0;
            if (!_deltaLfs.IsEmpty)
                deltaLf = _deltaLfs[(index * Av1Constants.FrameLfCount) + (_header.DeltaLfMulti ? i : 0)];

            lvlSeg = ComputeLevel(i, segment, reference, modeType, deltaLf);
        }

        SetFilterStrength(lvlSeg);
    }

    // The levels of section 7.14.4 from the filter level
    private void SetFilterStrength(int lvlSeg)
    {
        _lvl = lvlSeg;
        var sharpness = _header.LoopFilterSharpness;
        var shift = sharpness > 4 ? 2 : sharpness > 0 ? 1 : 0;
        _limit = sharpness > 0 ? Math.Clamp(lvlSeg >> shift, 1, 9 - sharpness) : Math.Max(1, lvlSeg >> shift);
        _blimit = (2 * (lvlSeg + 2)) + _limit;
        _thresh = lvlSeg >> 4;
    }

    // The filter level of section 7.14.4 (lvlSeg) of a block, from the index i of the level (the pass for the luma, 1 + the
    // plane for the chroma), its segment, its first reference frame and its mode type
    private readonly int ComputeLevel(int i, int segment, int reference, int modeType, int deltaLf)
    {
        var lvlSeg = Math.Clamp(deltaLf + _header.LoopFilterLevel[i], 0, Av1Constants.MaxLoopFilter);
        var feature = Av1Constants.SegLvlAltLfYV + i;
        if (_header.IsSegmentationFeatureActive(segment, feature))
            lvlSeg = Math.Clamp(_header.Segmentation.GetData(segment, feature) + lvlSeg, 0, Av1Constants.MaxLoopFilter);

        if (_header.LoopFilterDeltaEnabled)
        {
            var nShift = lvlSeg >> 5;
            if (reference is Av1Constants.IntraFrame)
            {
                lvlSeg += _header.LoopFilterDeltas.RefDeltas[Av1Constants.IntraFrame] << nShift;
            }
            else
            {
                lvlSeg += (_header.LoopFilterDeltas.RefDeltas[reference] << nShift) + (_header.LoopFilterDeltas.ModeDeltas[modeType] << nShift);
            }

            lvlSeg = Math.Clamp(lvlSeg, 0, Av1Constants.MaxLoopFilter);
        }

        return lvlSeg;
    }

    private static int GetLevelIndex(int i, int segment, int reference, int modeType)
        => (((((i * Av1Constants.MaxSegments) + segment) * Av1Constants.TotalRefsPerFrame) + reference) * 2) + modeType;

    // Section 7.14.6 "Sample filtering process"
    private static void FilterSamples(Span<ushort> samples, int position, int step, int plane, int filterSize, int bitDepth, int limit, int blimit, int thresh)
    {
        int q0 = samples[position];
        int q1 = samples[position + step];
        int p0 = samples[position - step];
        int p1 = samples[position - (2 * step)];

        // Section 7.14.6.2 "Filter mask process"
        var shift = bitDepth - 8;
        var hevMask = Math.Abs(p1 - p0) > (thresh << shift) || Math.Abs(q1 - q0) > (thresh << shift);
        int filterLen;
        if (filterSize is 4)
        {
            filterLen = 4;
        }
        else if (plane is not 0)
        {
            filterLen = 6;
        }
        else
        {
            filterLen = filterSize is 8 ? 8 : 16;
        }

        var limitBd = limit << shift;
        var blimitBd = blimit << shift;
        var masked = Math.Abs(p1 - p0) > limitBd || Math.Abs(q1 - q0) > limitBd || (Math.Abs(p0 - q0) * 2) + (Math.Abs(p1 - q1) / 2) > blimitBd;
        int q2 = 0;
        int p2 = 0;
        int q3 = 0;
        int p3 = 0;
        if (filterLen >= 6)
        {
            q2 = samples[position + (2 * step)];
            p2 = samples[position - (3 * step)];
            masked |= Math.Abs(p2 - p1) > limitBd || Math.Abs(q2 - q1) > limitBd;
        }

        if (filterLen >= 8)
        {
            q3 = samples[position + (3 * step)];
            p3 = samples[position - (4 * step)];
            masked |= Math.Abs(p3 - p2) > limitBd || Math.Abs(q3 - q2) > limitBd;
        }

        if (masked)
            return;

        var thresholdBd = 1 << shift;
        var flatMask = false;
        if (filterSize >= 8)
        {
            flatMask = Math.Abs(p1 - p0) <= thresholdBd && Math.Abs(q1 - q0) <= thresholdBd && Math.Abs(p2 - p0) <= thresholdBd && Math.Abs(q2 - q0) <= thresholdBd;
            if (filterLen >= 8)
                flatMask &= Math.Abs(p3 - p0) <= thresholdBd && Math.Abs(q3 - q0) <= thresholdBd;
        }

        var flatMask2 = false;
        if (filterSize >= 16)
        {
            flatMask2 = true;
            for (var k = 4; k <= 6; k++)
            {
                int q = samples[position + (k * step)];
                int p = samples[position - ((k + 1) * step)];
                flatMask2 &= Math.Abs(p - p0) <= thresholdBd && Math.Abs(q - q0) <= thresholdBd;
            }
        }

        if (filterSize is 4 || !flatMask)
        {
            NarrowFilter(samples, position, step, hevMask, bitDepth);
        }
        else if (filterSize is 8 || !flatMask2)
        {
            WideFilter(samples, position, step, plane, log2Size: 3);
        }
        else
        {
            WideFilter(samples, position, step, plane, log2Size: 4);
        }
    }

    // Section 7.14.6.3 "Narrow filter process"
    private static void NarrowFilter(Span<ushort> samples, int position, int step, bool hevMask, int bitDepth)
    {
        var offset = 0x80 << (bitDepth - 8);
        var min = -(1 << (bitDepth - 1));
        var max = (1 << (bitDepth - 1)) - 1;
        var ps1 = samples[position - (2 * step)] - offset;
        var ps0 = samples[position - step] - offset;
        var qs0 = samples[position] - offset;
        var qs1 = samples[position + step] - offset;
        var filter = hevMask ? Math.Clamp(ps1 - qs1, min, max) : 0;
        filter = Math.Clamp(filter + (3 * (qs0 - ps0)), min, max);
        var filter1 = Math.Clamp(filter + 4, min, max) >> 3;
        var filter2 = Math.Clamp(filter + 3, min, max) >> 3;
        samples[position] = (ushort)(Math.Clamp(qs0 - filter1, min, max) + offset);
        samples[position - step] = (ushort)(Math.Clamp(ps0 + filter2, min, max) + offset);
        if (!hevMask)
        {
            filter = (filter1 + 1) >> 1;
            samples[position + step] = (ushort)(Math.Clamp(qs1 - filter, min, max) + offset);
            samples[position - (2 * step)] = (ushort)(Math.Clamp(ps1 + filter, min, max) + offset);
        }
    }

    // Section 7.14.6.4 "Wide filter process"
    private static void WideFilter(Span<ushort> samples, int position, int step, int plane, int log2Size)
    {
        int n;
        if (log2Size is 4)
        {
            n = 6;
        }
        else
        {
            n = plane is 0 ? 3 : 2;
        }

        var n2 = log2Size is 3 && plane is 0 ? 0 : 1;

        // The taps of output i are the samples i + j for j from -n to n, with a weight of 2 for |j| <= n2 and 1 otherwise,
        // their positions clamped to -(n + 1) to n: the sum of a window of 2n + 1 samples plus a window of 2n2 + 1 samples,
        // both sliding by one sample from one output to the next. The samples are read before any of them is written.
        Span<int> values = stackalloc int[14];
        values = values[..((2 * n) + 2)];
        for (var k = 0; k < values.Length; k++)
        {
            values[k] = samples[position + ((k - n - 1) * step)];
        }

        var wide = 0;
        for (var j = -n; j <= n; j++)
        {
            wide += Tap(values, -n + j, n);
        }

        var narrow = 0;
        for (var j = -n2; j <= n2; j++)
        {
            narrow += Tap(values, -n + j, n);
        }

        var round = 1 << (log2Size - 1);
        for (var i = -n; i < n; i++)
        {
            samples[position + (i * step)] = (ushort)((wide + narrow + round) >> log2Size);
            wide += Tap(values, i + n + 1, n) - Tap(values, i - n, n);
            narrow += Tap(values, i + n2 + 1, n) - Tap(values, i - n2, n);
        }

        static int Tap(ReadOnlySpan<int> values, int p, int n) => values[Math.Clamp(p, -(n + 1), n) + n + 1];
    }

    // The lengths of the filters of FilterLinePairsVector
    private readonly struct Length4;

    private readonly struct Length6;

    private readonly struct Length8;

    private readonly struct Length16;
}
