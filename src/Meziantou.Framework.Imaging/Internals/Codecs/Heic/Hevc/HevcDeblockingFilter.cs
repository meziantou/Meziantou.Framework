using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The deblocking filter process (Rec. ITU-T H.265, clause 8.7.2): the vertical edges of the whole picture are filtered,
/// then its horizontal edges, with the samples that the vertical edges modified as input.
/// </summary>
/// <remarks>
/// The specification filters the edges of a picture one coding unit at a time. The edges of the transform blocks and of
/// the prediction blocks were recorded for each 4x4 luma block when the picture was decoded
/// (<see cref="HevcPictureState.EdgeFlags"/>): the filter visits the segments of 4 samples of the edges that are on the
/// 8x8 luma sample grid. The edges of one direction do not share any sample they modify, so their order does not matter.
/// </remarks>
internal ref struct HevcDeblockingFilter
{
    private readonly HevcPictureState _state;
    private readonly HevcSequenceParameterSet _sps;
    private readonly HevcPictureParameterSet _pps;
    private readonly ReadOnlySpan<byte> _cuFlags;
    private readonly ReadOnlySpan<sbyte> _qpY;
    private readonly ReadOnlySpan<byte> _edgeFlags;
    private readonly ReadOnlySpan<int> _sliceIndex;
    private readonly ReadOnlySpan<int> _ctbAddrRsToTs;
    private readonly ReadOnlySpan<int> _tileId;
    private readonly Span<ushort> _luma;
    private readonly int _lumaStride;
    private readonly Span<ushort> _cb;
    private readonly Span<ushort> _cr;
    private readonly int _chromaStride;
    private readonly int _chromaShiftX;
    private readonly int _chromaShiftY;
    private readonly int _bitDepth;
    private readonly bool _pcmLoopFilterDisabled;
    private HevcTools _tools;

    // The variables beta and tC of the last edges, and what they depend on: qPL, bS and the slice of the side q. The edges of a
    // picture have a few of them in a row
    private HevcSliceSegmentHeader? _thresholdSlice;
    private int _thresholdQp;
    private int _thresholdStrength;
    private int _beta;
    private int _tC;
    private int _tCCb;
    private int _tCCr;

    private HevcDeblockingFilter(HevcPicture picture, HevcPictureLayout layout, HevcPictureState state)
    {
        _state = state;
        _sps = layout.Sps;
        _pps = layout.Pps;
        _cuFlags = state.CuFlags;
        _qpY = state.QpY;
        _edgeFlags = state.EdgeFlags;
        _sliceIndex = state.SliceIndex;
        _ctbAddrRsToTs = layout.CtbAddrRsToTs;
        _tileId = layout.TileId;
        var luma = picture.GetPlane(0);
        _luma = luma.Samples;
        _lumaStride = luma.Stride;
        if (_sps.ChromaArrayType is not 0)
        {
            // Both planes have the same size, and the same stride (HevcPicture.Allocate)
            var cb = picture.GetPlane(1);
            _cb = cb.Samples;
            _cr = picture.GetPlane(2).Samples;
            _chromaStride = cb.Stride;
            _chromaShiftX = _sps.SubWidthC - 1;
            _chromaShiftY = _sps.SubHeightC - 1;
            Debug.Assert(picture.GetPlane(2).Stride == cb.Stride);
        }

        _bitDepth = _sps.BitDepth;
        _pcmLoopFilterDisabled = _sps.PcmEnabledFlag && _sps.PcmLoopFilterDisabledFlag;
        _tools = state.Tools;
    }

    /// <summary>Filters the picture, whose slices are all decoded.</summary>
    /// <param name="picture">The picture.</param>
    /// <param name="layout">The parameter sets of the picture.</param>
    /// <param name="state">The values of the blocks of the picture.</param>
    /// <param name="workers">
    /// The largest number of workers: the edges of each direction are split in bands of rows of 8 luma samples
    /// (<see cref="RowBands.GetBandCount"/>), which are filtered at the same time. The edges of a direction do not share any sample that they read or
    /// modify, so the samples do not depend on the number of bands.
    /// </param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public static void Apply(HevcPicture picture, HevcPictureLayout layout, HevcPictureState state, int workers, CancellationToken cancellationToken)
    {
        var enabled = false;
        foreach (var slice in state.Slices)
        {
            enabled |= !slice.SliceDeblockingFilterDisabledFlag;
        }

        if (!enabled)
            return;

        // The bands are made of pairs of rows of 4x4 luma blocks: the horizontal edges are on the rows of even index
        // A picture decoded for a window holds its first rows only: the edges below them are not filtered
        var height4 = Math.Min(layout.Sps.PicHeightInLumaSamples, picture.DecodedHeight) >> 2;
        var pairs = (height4 + 1) >> 1;
        var bands = RowBands.GetBandCount(pairs, workers);
        if (bands is 1)
        {
            var filter = new HevcDeblockingFilter(picture, layout, state);
            for (var by = 0; by < height4; by++)
            {
                if ((by & 15) is 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                // The horizontal edges of the row by - 1 modify samples of the rows by - 2 and by - 1, whose vertical edges
                // are all filtered: both directions are filtered in one pass over the picture, with the same result
                filter.FilterRow(vertical: true, by);
                if (by > 0)
                {
                    filter.FilterRow(vertical: false, by - 1);
                }
            }

            if (height4 > 0)
            {
                filter.FilterRow(vertical: false, height4 - 1);
            }

            state.Tools = filter._tools;
            return;
        }

        var tools = new HevcTools[bands];
        foreach (var vertical in (ReadOnlySpan<bool>)[true, false])
        {
            RowBands.RunParallelInItemOrder(bands, workers, (band, _) =>
            {
                var filter = new HevcDeblockingFilter(picture, layout, state);
                var start = 2 * RowBands.GetBandStart(pairs, band, bands);
                var end = Math.Min(height4, 2 * RowBands.GetBandStart(pairs, band + 1, bands));
                filter.FilterEdges(vertical, start, end, cancellationToken);
                tools[band] |= filter._tools;
            });
        }

        foreach (var bandTools in tools)
        {
            state.Tools |= bandTools;
        }
    }

    // The edges of a direction on the rows of 4x4 luma blocks start to end (excluded)
    private void FilterEdges(bool vertical, int start, int end, CancellationToken cancellationToken)
    {
        for (var by = start; by < end; by++)
        {
            if ((by & 15) is 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            FilterRow(vertical, by);
        }
    }

    // The edges of a direction on a row of 4x4 luma blocks
    private void FilterRow(bool vertical, int by)
    {
        // Edges that are not on the 8x8 sample grid are not filtered, nor are the edges of the picture
        if (!vertical && ((by & 1) is not 0 || by is 0))
            return;

        var width4 = _sps.PicWidthInLumaSamples >> 2;
        var stride4 = _state.WidthIn4x4;
        var transformMask = vertical ? HevcPictureState.EdgeLeftTransform : HevcPictureState.EdgeTopTransform;

        // The bits of the edges of 8 blocks: those of even index for the vertical edges
        var mask = vertical
            ? (HevcPictureState.EdgeLeftTransform | HevcPictureState.EdgeLeftPrediction) * 0x0001_0001_0001_0001UL
            : (HevcPictureState.EdgeTopTransform | HevcPictureState.EdgeTopPrediction) * 0x0101_0101_0101_0101UL;

        // The blocks of the side p are in the row above for the horizontal edges, and on the left for the vertical ones
        var byP = vertical ? by : by - 1;
        var offsetP = vertical ? 1 : 0;
        var flagsQ = _edgeFlags.Slice(by * stride4, width4);
        var flagsP = _edgeFlags.Slice(byP * stride4, width4);
        var cuShift = _state.MinCbLog2SizeY - 2;
        var widthInMinCbs = _state.WidthInMinCbs;
        var cuFlagsQ = _cuFlags.Slice((by >> cuShift) * widthInMinCbs, widthInMinCbs);
        var cuFlagsP = _cuFlags.Slice((byP >> cuShift) * widthInMinCbs, widthInMinCbs);
        var qpRowQ = _qpY.Slice((by >> cuShift) * widthInMinCbs, widthInMinCbs);
        var qpRowP = _qpY.Slice((byP >> cuShift) * widthInMinCbs, widthInMinCbs);

        // The chroma edges are on the 8x8 grid of the chroma samples
        var chromaMask = _sps.ChromaArrayType is 0 ? -1 : (8 * (vertical ? _sps.SubWidthC : _sps.SubHeightC)) - 1;
        var ctbShift = _sps.CtbLog2SizeY - 2;
        var widthInCtbs = _sps.PicWidthInCtbsY;
        var ctbRow = (by >> ctbShift) * widthInCtbs;
        var isTopOfCtb = !vertical && (by & ((1 << ctbShift) - 1)) is 0;
        var slices = _state.Slices;
        var ctbX = -1;
        HevcSliceSegmentHeader sliceQ = null!;
        for (var start = 0; start < width4; start += 8)
        {
            var edges = mask & (start + 8 <= width4 ? BinaryPrimitives.ReadUInt64LittleEndian(flagsQ[start..]) : ReadLastFlags(flagsQ[start..]));
            while (edges is not 0)
            {
                var index = BitOperations.TrailingZeroCount(edges) >> 3;
                edges &= ~(0xFFUL << (index << 3));
                var bx = start + index;
                if (vertical && bx is 0)
                    continue;

                if (bx >> ctbShift != ctbX)
                {
                    ctbX = bx >> ctbShift;
                    sliceQ = slices[_sliceIndex[ctbRow + ctbX]];
                }

                if (sliceQ.SliceDeblockingFilterDisabledFlag)
                    continue;

                var ctbQ = ctbRow + ctbX;
                var ctbP = ctbQ;
                if (isTopOfCtb || (vertical && (bx & ((1 << ctbShift) - 1)) is 0))
                {
                    // filterLeftCbEdgeFlag and filterTopCbEdgeFlag: the boundaries of the tiles and of the slices are
                    // boundaries of coding tree blocks
                    ctbP = vertical ? ctbQ - 1 : ctbQ - widthInCtbs;
                    if (!_pps.LoopFilterAcrossTilesEnabledFlag && _tileId[_ctbAddrRsToTs[ctbP]] != _tileId[_ctbAddrRsToTs[ctbQ]])
                        continue;

                    if (!sliceQ.SliceLoopFilterAcrossSlicesEnabledFlag && _sliceIndex[ctbP] != _sliceIndex[ctbQ])
                        continue;
                }

                // Clause 8.7.2.4 "Derivation process of boundary filtering strength"
                var bxP = bx - offsetP;
                var cuP = cuFlagsP[bxP >> cuShift];
                var cuQ = cuFlagsQ[bx >> cuShift];
                int bS;
                if (((cuP | cuQ) & HevcPictureState.CuIntra) is not 0)
                {
                    bS = 2;
                }
                else if ((flagsQ[bx] & transformMask) is not 0 && ((flagsQ[bx] | flagsP[bxP]) & HevcPictureState.CodedLuma) is not 0)
                {
                    bS = 1;
                }
                else
                {
                    bS = GetMotionBoundaryStrength((byP * stride4) + bxP, (by * stride4) + bx, ctbP, ctbQ);
                }

                if (bS is 0)
                    continue;

                var qPL = (qpRowQ[bx >> cuShift] + qpRowP[bxP >> cuShift] + 1) >> 1;
                var filterP = !IsUnfiltered(cuP);
                var filterQ = !IsUnfiltered(cuQ);
                FilterLumaEdge(bx << 2, by << 2, vertical, bS, qPL, sliceQ, filterP, filterQ);
                if (bS is 2 && (((vertical ? bx : by) << 2) & chromaMask) is 0)
                {
                    FilterChromaEdges(bx << 2, by << 2, vertical, filterP, filterQ);
                }

                _tools |= HevcTools.Deblocking;
            }
        }
    }

    // The flags of the last blocks of a row, less than 8
    private static ulong ReadLastFlags(ReadOnlySpan<byte> flags)
    {
        var result = 0UL;
        for (var i = 0; i < flags.Length; i++)
        {
            result |= (ulong)flags[i] << (8 * i);
        }

        return result;
    }

    // Clause 8.7.2.4: the prediction blocks of the two sides of an edge refer to different pictures, or have a different
    // number of motion vectors, or motion vectors that differ by a sample or more
    private readonly int GetMotionBoundaryStrength(int indexP, int indexQ, int ctbP, int ctbQ)
    {
        var motion = _state.Motion;
        if (motion.IsEmpty)
            return 0;

        var p = motion[indexP];
        var q = motion[indexQ];
        if (HevcMotion.AreSame(p, q) && _sliceIndex[ctbP] == _sliceIndex[ctbQ])
            return 0;

        var referencesP = _state.SliceReferences[_sliceIndex[ctbP]];
        var referencesQ = _state.SliceReferences[_sliceIndex[ctbQ]];
        if (referencesP is null || referencesQ is null)
            return 1;

        var bothP = p.PredFlags is HevcMotion.Bi;
        var bothQ = q.PredFlags is HevcMotion.Bi;
        if (bothP != bothQ)
            return 1;

        if (!bothP)
        {
            var listP = p.Uses(0) ? 0 : 1;
            var listQ = q.Uses(0) ? 0 : 1;
            if (referencesP.GetPoc(listP, p.GetRefIdx(listP)) != referencesQ.GetPoc(listQ, q.GetRefIdx(listQ)))
                return 1;

            return Differs(p.GetMvX(listP), p.GetMvY(listP), q.GetMvX(listQ), q.GetMvY(listQ)) ? 1 : 0;
        }

        var p0 = referencesP.GetPoc(0, p.RefIdx0);
        var p1 = referencesP.GetPoc(1, p.RefIdx1);
        var q0 = referencesQ.GetPoc(0, q.RefIdx0);
        var q1 = referencesQ.GetPoc(1, q.RefIdx1);
        if (!((p0 == q0 && p1 == q1) || (p0 == q1 && p1 == q0)))
            return 1;

        var same = Differs(p.Mv0X, p.Mv0Y, q.Mv0X, q.Mv0Y) || Differs(p.Mv1X, p.Mv1Y, q.Mv1X, q.Mv1Y);
        var crossed = Differs(p.Mv0X, p.Mv0Y, q.Mv1X, q.Mv1Y) || Differs(p.Mv1X, p.Mv1Y, q.Mv0X, q.Mv0Y);
        if (p0 != p1)
            return (p0 == q0 ? same : crossed) ? 1 : 0;

        // The two motion vectors of each block refer to the same picture
        return same && crossed ? 1 : 0;

        static bool Differs(int x0, int y0, int x1, int y1) => Math.Abs(x0 - x1) >= 4 || Math.Abs(y0 - y1) >= 4;
    }

    // The samples of a coding unit that the in-loop filters leave as they are: nDp and nDq are set to 0 (clause 8.7.2.5.7)
    private readonly bool IsUnfiltered(byte cuFlags)
    {
        return (cuFlags & HevcPictureState.CuTransquantBypass) is not 0 || (_pcmLoopFilterDisabled && (cuFlags & HevcPictureState.CuPcm) is not 0);
    }

    // Clauses 8.7.2.5.3 "Decision process for luma block edges", 8.7.2.5.4 "Filtering process for luma block edges",
    // 8.7.2.5.6 "Decision process for a luma sample" and 8.7.2.5.7 "Filtering process for a luma sample"
    private void FilterLumaEdge(int xQ, int yQ, bool vertical, int bS, int qPL, HevcSliceSegmentHeader slice, bool filterP, bool filterQ)
    {
        var samples = _luma;
        var stride = _lumaStride;

        // The sample i of the line k of the segment is at origin + k * lineStep + i * sampleStep; p is on the negative side
        var origin = (yQ * stride) + xQ;

        if (qPL != _thresholdQp || bS != _thresholdStrength || slice != _thresholdSlice)
        {
            SetThresholds(qPL, bS, slice);
        }

        var beta = _beta;
        var tC = _tC;

        if (HevcSimd.IsSupported && _bitDepth <= MaxSegmentBitDepth)
        {
            if (FilterLumaSegment(samples, origin, vertical, stride, beta, tC, filterP, filterQ, (1 << _bitDepth) - 1))
            {
                _tools |= HevcTools.DeblockingStrongFilter;
            }

            return;
        }

        if (FilterLumaSegmentByLine(samples, origin, vertical, stride, beta, tC, filterP, filterQ, (1 << _bitDepth) - 1))
        {
            _tools |= HevcTools.DeblockingStrongFilter;
        }
    }

    private void SetThresholds(int qPL, int bS, HevcSliceSegmentHeader slice)
    {
        _thresholdQp = qPL;
        _thresholdStrength = bS;
        _thresholdSlice = slice;

        // Equations 8-347 to 8-351
        _beta = HevcQuantizationTables.BetaPrime[Math.Clamp(qPL + (slice.SliceBetaOffsetDiv2 << 1), 0, 51)] * (1 << (_bitDepth - 8));
        _tC = HevcQuantizationTables.TcPrime[Math.Clamp(qPL + (2 * (bS - 1)) + (slice.SliceTcOffsetDiv2 << 1), 0, 53)] * (1 << (_bitDepth - 8));
        if (_sps.ChromaArrayType is not 0)
        {
            _tCCb = GetChromaTc(qPL + _pps.CbQpOffset, slice);
            _tCCr = GetChromaTc(qPL + _pps.CrQpOffset, slice);
        }
    }

    /// <summary>The largest bit depth of <see cref="FilterLumaSegment"/>: its sums, 12 times a sample plus 8 at most, fit 16-bit lanes.</summary>
    internal const int MaxSegmentBitDepth = 11;

    /// <summary>
    /// Filters a luma edge segment: the decisions (clauses 8.7.2.5.3 and 8.7.2.5.6) and the filtering of its 4 lines (clause
    /// 8.7.2.5.7). Each vector has the samples of the 4 lines at one distance of the edge: those of the side p in its lanes 0
    /// to 3, those of the side q in its lanes 4 to 7, as both sides are filtered with the same equations.
    /// </summary>
    /// <param name="samples">The samples of the plane.</param>
    /// <param name="origin">The position of the sample q0 of the line 0.</param>
    /// <param name="vertical">Whether the edge is vertical: the samples of a line are consecutive, otherwise the lines are.</param>
    /// <param name="stride">The number of samples of a row of the plane.</param>
    /// <param name="beta">The value of the variable beta.</param>
    /// <param name="tC">The value of the variable tC.</param>
    /// <param name="filterP">Whether the samples p are modified: nDp is not 0.</param>
    /// <param name="filterQ">Whether the samples q are modified: nDq is not 0.</param>
    /// <param name="maxValue">The largest value of a sample, of <see cref="MaxSegmentBitDepth"/> bits at most.</param>
    /// <returns>Whether the strong filter is selected.</returns>
    internal static bool FilterLumaSegment(Span<ushort> samples, int origin, bool vertical, int stride, int beta, int tC, bool filterP, bool filterQ, int maxValue)
    {
        // The samples of the segment, which the loads and the stores below do not check again: 4 rows of 8 samples for a
        // vertical edge, 8 rows of 4 samples for a horizontal one
        Debug.Assert(stride >= 8);
        var segment = vertical ? samples.Slice(origin - 4, (3 * stride) + 8) : samples.Slice(origin - (4 * stride), (7 * stride) + 4);
        ref var start = ref unsafe(Unsafe.As<ushort, short>(ref MemoryMarshal.GetReference(segment)));
        Vector128<short> x0, x1, x2, x3;
        if (vertical)
        {
            var r0 = unsafe(Vector128.LoadUnsafe(ref start));
            var r1 = unsafe(Vector128.LoadUnsafe(ref start, (nuint)stride));
            var r2 = unsafe(Vector128.LoadUnsafe(ref start, (nuint)(2 * stride)));
            var r3 = unsafe(Vector128.LoadUnsafe(ref start, (nuint)(3 * stride)));
            HevcSimd.TransposeToSides(r0, r1, r2, r3, out x0, out x1, out x2, out x3);
        }
        else
        {
            x3 = unsafe(LoadSides(ref start, 0, 7 * stride));
            x2 = unsafe(LoadSides(ref start, stride, 6 * stride));
            x1 = unsafe(LoadSides(ref start, 2 * stride, 5 * stride));
            x0 = unsafe(LoadSides(ref start, 3 * stride, 4 * stride));
        }

        // Equations 8-352 to 8-361: dp and dq of the 4 lines, of which the lines 0 and 3 are used
        var second = Vector128.Abs(x2 - (x1 + x1) + x0).AsUInt64();
        var secondP = second.ToScalar();
        var secondQ = second.GetElement(1);
        var dp0 = (int)(ushort)secondP;
        var dp3 = (int)(secondP >> 48);
        var dq0 = (int)(ushort)secondQ;
        var dq3 = (int)(secondQ >> 48);
        if (dp0 + dp3 + dq0 + dq3 >= beta)
            return false;

        // y0 and y1 are x0 and x1 of the other side
        var y0 = HevcSimd.SwapHalves(x0);
        if (2 * (dp0 + dq0) < beta >> 2 && 2 * (dp3 + dq3) < beta >> 2)
        {
            // The rest of the decision process for a luma sample: abs( p3 - p0 ) + abs( q0 - q3 ) and abs( p0 - q0 )
            var flat = Vector128.Abs(x3 - x0);
            var sides = (flat + HevcSimd.SwapHalves(flat)).AsUInt64().ToScalar();
            var step = Vector128.Abs(y0 - x0).AsUInt64().ToScalar();
            if ((ushort)sides < beta >> 3 && (int)(sides >> 48) < beta >> 3 && (ushort)step < ((5 * tC) + 1) >> 1 && (int)(step >> 48) < ((5 * tC) + 1) >> 1)
            {
                // Equations 8-389 to 8-394: the strong filtering
                var y1 = HevcSimd.SwapHalves(x1);
                var range = Vector128.Create((short)(2 * tC));
                var sum = x1 + x0 + y0;
                var z0 = ClampAround((x2 + sum + sum + y1 + Vector128.Create((short)4)) >> 3, x0, range);
                var z1 = ClampAround((x2 + sum + Vector128.Create((short)2)) >> 2, x1, range);
                var z2 = ClampAround((x3 + x3 + x2 + x2 + x2 + sum + Vector128.Create((short)4)) >> 3, x2, range);
                if (!(filterP && filterQ))
                {
                    var keep = GetUnfilteredSides(filterP, filterQ);
                    z0 = Vector128.ConditionalSelect(keep, x0, z0);
                    z1 = Vector128.ConditionalSelect(keep, x1, z1);
                    z2 = Vector128.ConditionalSelect(keep, x2, z2);
                }

                if (vertical)
                {
                    HevcSimd.TransposeFromSides(z0, z1, z2, x3, out var r0, out var r1, out var r2, out var r3);
                    unsafe
                    {
                        r0.StoreUnsafe(ref start);
                        r1.StoreUnsafe(ref start, (nuint)stride);
                        r2.StoreUnsafe(ref start, (nuint)(2 * stride));
                        r3.StoreUnsafe(ref start, (nuint)(3 * stride));
                    }
                }
                else
                {
                    unsafe
                    {
                        StoreSides(z2, ref start, stride, 6 * stride);
                        StoreSides(z1, ref start, 2 * stride, 5 * stride);
                        StoreSides(z0, ref start, 3 * stride, 4 * stride);
                    }
                }

                return true;
            }
        }

        // Equations 8-395 to 8-402: the weak filtering of the lines whose delta is below 10 * tC. delta is the one of the side
        // p, then its opposite for the side q; the limits are 0 for the samples that are not modified
        var difference = y0 - x0;
        var difference1 = HevcSimd.SwapHalves(x1) - x1;
        var delta = ((difference << 3) + difference - (difference1 + difference1 + difference1) + Vector128.Create((short)8)) >> 4;
        delta = Vector128.Create(delta.GetLower(), delta.GetLower());
        var filtered = Vector128.LessThan(Vector128.Abs(delta), Vector128.Create((short)(tC * 10)));
        var opposite = Vector128.Create(0, 0, 0, 0, -1, -1, -1, -1);
        delta = Clamp(delta, Vector128.Create((short)tC)) & filtered;
        delta = (delta ^ opposite) - opposite;
        var sideThreshold = (beta + (beta >> 1)) >> 3;
        var limit = filtered & Vector128.Create((dp0 + dp3 < sideThreshold ? 0x0001_0001_0001_0001UL : 0) * (ulong)(tC >> 1), (dq0 + dq3 < sideThreshold ? 0x0001_0001_0001_0001UL : 0) * (ulong)(tC >> 1)).AsInt16();
        if (!(filterP && filterQ))
        {
            var keep = GetUnfilteredSides(filterP, filterQ);
            delta = Vector128.AndNot(delta, keep);
            limit = Vector128.AndNot(limit, keep);
        }

        var max = Vector128.Create((short)maxValue);
        var delta1 = Clamp((((x2 + x0 + Vector128.Create((short)1)) >> 1) - x1 + delta) >> 1, limit);
        var w0 = Vector128.Min(Vector128.Max(x0 + delta, Vector128<short>.Zero), max);
        var w1 = Vector128.Min(Vector128.Max(x1 + delta1, Vector128<short>.Zero), max);
        if (vertical)
        {
            HevcSimd.TransposeFromSides(w0, w1, x2, x3, out var r0, out var r1, out var r2, out var r3);
            unsafe
            {
                r0.StoreUnsafe(ref start);
                r1.StoreUnsafe(ref start, (nuint)stride);
                r2.StoreUnsafe(ref start, (nuint)(2 * stride));
                r3.StoreUnsafe(ref start, (nuint)(3 * stride));
            }
        }
        else
        {
            unsafe
            {
                StoreSides(w1, ref start, 2 * stride, 5 * stride);
                StoreSides(w0, ref start, 3 * stride, 4 * stride);
            }
        }

        return false;

        static Vector128<short> ClampAround(Vector128<short> value, Vector128<short> center, Vector128<short> range) => Vector128.Min(Vector128.Max(value, center - range), center + range);

        static Vector128<short> Clamp(Vector128<short> value, Vector128<short> limit) => Vector128.Min(Vector128.Max(value, -limit), limit);

        // The lanes of the sides that are not modified
        static Vector128<short> GetUnfilteredSides(bool filterP, bool filterQ) => Vector128.Create(filterP ? 0L : -1, filterQ ? 0L : -1).AsInt16();
    }

    // The 4 samples at the position p, then the 4 samples at the position q
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe Vector128<short> LoadSides(ref short start, int p, int q)
    {
        return unsafe(Vector128.Create(Vector64.LoadUnsafe(ref start, (nuint)p), Vector64.LoadUnsafe(ref start, (nuint)q)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void StoreSides(Vector128<short> value, ref short start, int p, int q)
    {
        unsafe
        {
            value.GetLower().StoreUnsafe(ref start, (nuint)p);
            value.GetUpper().StoreUnsafe(ref start, (nuint)q);
        }
    }

    /// <summary>
    /// The decisions and the filtering of <see cref="FilterLumaSegment"/>, with the decisions of one line at a time and the
    /// 32-bit lanes of <see cref="FilterLumaLines"/>: the reference of the vector path, and the path of the larger bit depths.
    /// </summary>
    internal static bool FilterLumaSegmentByLine(Span<ushort> samples, int origin, bool vertical, int stride, int beta, int tC, bool filterP, bool filterQ, int maxValue)
    {
        var sampleStep = vertical ? 1 : stride;
        var lineStep = vertical ? stride : 1;

        // Equations 8-352 to 8-369: the lines 0 and 3 of the segment
        var line0 = origin;
        var line3 = origin + (3 * lineStep);
        var dp0 = Math.Abs(samples[line0 - (3 * sampleStep)] - (2 * samples[line0 - (2 * sampleStep)]) + samples[line0 - sampleStep]);
        var dp3 = Math.Abs(samples[line3 - (3 * sampleStep)] - (2 * samples[line3 - (2 * sampleStep)]) + samples[line3 - sampleStep]);
        var dq0 = Math.Abs(samples[line0 + (2 * sampleStep)] - (2 * samples[line0 + sampleStep]) + samples[line0]);
        var dq3 = Math.Abs(samples[line3 + (2 * sampleStep)] - (2 * samples[line3 + sampleStep]) + samples[line3]);
        var dpq0 = dp0 + dq0;
        var dpq3 = dp3 + dq3;
        var dp = dp0 + dp3;
        var dq = dq0 + dq3;
        var d = dpq0 + dpq3;
        if (d >= beta)
            return false;

        var dSam0 = DecideLumaSample(samples, line0, sampleStep, 2 * dpq0, beta, tC);
        var dSam3 = DecideLumaSample(samples, line3, sampleStep, 2 * dpq3, beta, tC);
        var dE = dSam0 && dSam3 ? 2 : 1;
        var dEp = dp < (beta + (beta >> 1)) >> 3;
        var dEq = dq < (beta + (beta >> 1)) >> 3;
        FilterLumaLines(samples, origin, vertical, stride, dE, dEp, dEq, tC, filterP, filterQ, maxValue);
        return dE is 2;
    }

    /// <summary>
    /// Filters the 4 lines of a luma edge segment (clause 8.7.2.5.7, Equations 8-389 to 8-402) with the decisions of the
    /// segment: the 4 lines at a time, each in a lane, with the 32-bit operations of the scalar path.
    /// </summary>
    /// <param name="samples">The samples of the plane.</param>
    /// <param name="origin">The position of the sample q0 of the line 0.</param>
    /// <param name="vertical">Whether the edge is vertical: the samples of a line are consecutive, otherwise the lines are.</param>
    /// <param name="stride">The number of samples of a row of the plane.</param>
    /// <param name="dE">The decision: 2 for the strong filter, 1 for the weak one.</param>
    /// <param name="dEp">Whether the weak filter modifies the samples p1.</param>
    /// <param name="dEq">Whether the weak filter modifies the samples q1.</param>
    /// <param name="tC">The value of the variable tC.</param>
    /// <param name="filterP">Whether the samples p are modified: nDp is not 0.</param>
    /// <param name="filterQ">Whether the samples q are modified: nDq is not 0.</param>
    /// <param name="maxValue">The largest value of a sample.</param>
    internal static void FilterLumaLines(Span<ushort> samples, int origin, bool vertical, int stride, int dE, bool dEp, bool dEq, int tC, bool filterP, bool filterQ, int maxValue)
    {
        if (!Vector128.IsHardwareAccelerated)
        {
            FilterLumaLinesScalar(samples, origin, vertical, stride, dE, dEp, dEq, tC, filterP, filterQ, maxValue);
            return;
        }

        var sampleStep = vertical ? 1 : stride;
        var p0 = Load(samples, origin - sampleStep, vertical, stride);
        var p1 = Load(samples, origin - (2 * sampleStep), vertical, stride);
        var p2 = Load(samples, origin - (3 * sampleStep), vertical, stride);
        var q0 = Load(samples, origin, vertical, stride);
        var q1 = Load(samples, origin + sampleStep, vertical, stride);
        var q2 = Load(samples, origin + (2 * sampleStep), vertical, stride);
        if (dE is 2)
        {
            // Equations 8-389 to 8-394: the strong filtering
            var p3 = Load(samples, origin - (4 * sampleStep), vertical, stride);
            var q3 = Load(samples, origin + (3 * sampleStep), vertical, stride);
            var range = Vector128.Create(2 * tC);
            var four = Vector128.Create(4);
            var two = Vector128.Create(2);
            if (filterP)
            {
                Store(samples, origin - sampleStep, vertical, stride, ClampAround((p2 + (p1 * 2) + (p0 * 2) + (q0 * 2) + q1 + four) >> 3, p0, range));
                Store(samples, origin - (2 * sampleStep), vertical, stride, ClampAround((p2 + p1 + p0 + q0 + two) >> 2, p1, range));
                Store(samples, origin - (3 * sampleStep), vertical, stride, ClampAround(((p3 * 2) + (p2 * 3) + p1 + p0 + q0 + four) >> 3, p2, range));
            }

            if (filterQ)
            {
                Store(samples, origin, vertical, stride, ClampAround((p1 + (p0 * 2) + (q0 * 2) + (q1 * 2) + q2 + four) >> 3, q0, range));
                Store(samples, origin + sampleStep, vertical, stride, ClampAround((p0 + q0 + q1 + q2 + two) >> 2, q1, range));
                Store(samples, origin + (2 * sampleStep), vertical, stride, ClampAround((p0 + q0 + q1 + (q2 * 3) + (q3 * 2) + four) >> 3, q2, range));
            }

            return;
        }

        // Equations 8-395 to 8-402: the weak filtering of the lines whose delta is below 10 * tC; the other lines are
        // written with their own samples
        var delta = ((((q0 - p0) * 9) - ((q1 - p1) * 3)) + Vector128.Create(8)) >> 4;
        var filtered = Vector128.LessThan(Vector128.Abs(delta), Vector128.Create(tC * 10));
        var tCVector = Vector128.Create(tC);
        delta = Vector128.Min(Vector128.Max(delta, -tCVector), tCVector);
        var max = Vector128.Create(maxValue);
        var halfTc = Vector128.Create(tC >> 1);
        var one = Vector128.Create(1);
        if (filterP)
        {
            Store(samples, origin - sampleStep, vertical, stride, Vector128.ConditionalSelect(filtered, Clip(p0 + delta, max), p0));
            if (dEp)
            {
                var deltaP = Vector128.Min(Vector128.Max(((((p2 + p0 + one) >> 1) - p1) + delta) >> 1, -halfTc), halfTc);
                Store(samples, origin - (2 * sampleStep), vertical, stride, Vector128.ConditionalSelect(filtered, Clip(p1 + deltaP, max), p1));
            }
        }

        if (filterQ)
        {
            Store(samples, origin, vertical, stride, Vector128.ConditionalSelect(filtered, Clip(q0 - delta, max), q0));
            if (dEq)
            {
                var deltaQ = Vector128.Min(Vector128.Max(((((q2 + q0 + one) >> 1) - q1) - delta) >> 1, -halfTc), halfTc);
                Store(samples, origin + sampleStep, vertical, stride, Vector128.ConditionalSelect(filtered, Clip(q1 + deltaQ, max), q1));
            }
        }

        // The sample at position of each of the 4 lines: consecutive samples of a row for a horizontal edge, the samples of
        // 4 rows for a vertical one
        static Vector128<int> Load(ReadOnlySpan<ushort> samples, int position, bool vertical, int stride)
        {
            if (!vertical)
                return Vector128.WidenLower(Vector128.Create(Vector64.Create(samples.Slice(position, 4)), Vector64<ushort>.Zero)).AsInt32();

            return Vector128.Create(samples[position], samples[position + stride], samples[position + (2 * stride)], samples[position + (3 * stride)]);
        }

        static void Store(Span<ushort> samples, int position, bool vertical, int stride, Vector128<int> values)
        {
            if (!vertical)
            {
                Vector128.Narrow(values.AsUInt32(), Vector128<uint>.Zero).GetLower().CopyTo(samples.Slice(position, 4));
                return;
            }

            samples[position] = (ushort)values.GetElement(0);
            samples[position + stride] = (ushort)values.GetElement(1);
            samples[position + (2 * stride)] = (ushort)values.GetElement(2);
            samples[position + (3 * stride)] = (ushort)values.GetElement(3);
        }

        static Vector128<int> ClampAround(Vector128<int> value, Vector128<int> center, Vector128<int> range) => Vector128.Min(Vector128.Max(value, center - range), center + range);

        static Vector128<int> Clip(Vector128<int> value, Vector128<int> max) => Vector128.Min(Vector128.Max(value, Vector128<int>.Zero), max);
    }

    /// <summary>The filtering of <see cref="FilterLumaLines"/>, one line at a time: the reference of the vector path.</summary>
    internal static void FilterLumaLinesScalar(Span<ushort> samples, int origin, bool vertical, int stride, int dE, bool dEp, bool dEq, int tC, bool filterP, bool filterQ, int maxValue)
    {
        var sampleStep = vertical ? 1 : stride;
        var lineStep = vertical ? stride : 1;
        for (var k = 0; k < 4; k++)
        {
            var q = origin + (k * lineStep);
            int p0 = samples[q - sampleStep];
            int p1 = samples[q - (2 * sampleStep)];
            int p2 = samples[q - (3 * sampleStep)];
            int p3 = samples[q - (4 * sampleStep)];
            int q0 = samples[q];
            int q1 = samples[q + sampleStep];
            int q2 = samples[q + (2 * sampleStep)];
            int q3 = samples[q + (3 * sampleStep)];
            if (dE is 2)
            {
                // Equations 8-389 to 8-394: the strong filtering
                if (filterP)
                {
                    samples[q - sampleStep] = (ushort)Math.Clamp((p2 + (2 * p1) + (2 * p0) + (2 * q0) + q1 + 4) >> 3, p0 - (2 * tC), p0 + (2 * tC));
                    samples[q - (2 * sampleStep)] = (ushort)Math.Clamp((p2 + p1 + p0 + q0 + 2) >> 2, p1 - (2 * tC), p1 + (2 * tC));
                    samples[q - (3 * sampleStep)] = (ushort)Math.Clamp(((2 * p3) + (3 * p2) + p1 + p0 + q0 + 4) >> 3, p2 - (2 * tC), p2 + (2 * tC));
                }

                if (filterQ)
                {
                    samples[q] = (ushort)Math.Clamp((p1 + (2 * p0) + (2 * q0) + (2 * q1) + q2 + 4) >> 3, q0 - (2 * tC), q0 + (2 * tC));
                    samples[q + sampleStep] = (ushort)Math.Clamp((p0 + q0 + q1 + q2 + 2) >> 2, q1 - (2 * tC), q1 + (2 * tC));
                    samples[q + (2 * sampleStep)] = (ushort)Math.Clamp((p0 + q0 + q1 + (3 * q2) + (2 * q3) + 4) >> 3, q2 - (2 * tC), q2 + (2 * tC));
                }

                continue;
            }

            // Equations 8-395 to 8-402: the weak filtering
            var delta = ((9 * (q0 - p0)) - (3 * (q1 - p1)) + 8) >> 4;
            if (Math.Abs(delta) >= tC * 10)
                continue;

            delta = Math.Clamp(delta, -tC, tC);
            if (filterP)
            {
                samples[q - sampleStep] = (ushort)Math.Clamp(p0 + delta, 0, maxValue);
                if (dEp)
                {
                    var deltaP = Math.Clamp((((p2 + p0 + 1) >> 1) - p1 + delta) >> 1, -(tC >> 1), tC >> 1);
                    samples[q - (2 * sampleStep)] = (ushort)Math.Clamp(p1 + deltaP, 0, maxValue);
                }
            }

            if (filterQ)
            {
                samples[q] = (ushort)Math.Clamp(q0 - delta, 0, maxValue);
                if (dEq)
                {
                    var deltaQ = Math.Clamp((((q2 + q0 + 1) >> 1) - q1 - delta) >> 1, -(tC >> 1), tC >> 1);
                    samples[q + sampleStep] = (ushort)Math.Clamp(q1 + deltaQ, 0, maxValue);
                }
            }
        }
    }

    // Clause 8.7.2.5.6 "Decision process for a luma sample"
    private static bool DecideLumaSample(ReadOnlySpan<ushort> samples, int q, int sampleStep, int dpq, int beta, int tC)
    {
        int p0 = samples[q - sampleStep];
        int p3 = samples[q - (4 * sampleStep)];
        int q0 = samples[q];
        int q3 = samples[q + (3 * sampleStep)];
        return dpq < beta >> 2 && Math.Abs(p3 - p0) + Math.Abs(q0 - q3) < beta >> 3 && Math.Abs(p0 - q0) < ((5 * tC) + 1) >> 1;
    }

    // Clauses 8.7.2.5.1 and 8.7.2.5.2, the edges of the chroma coding blocks: the chroma samples of a segment of a luma
    // edge whose filtering strength is 2, when the edge is on the 8x8 chroma sample grid
    private readonly void FilterChromaEdges(int xQ, int yQ, bool vertical, bool filterP, bool filterQ)
    {
        // The values that FilterLumaEdge set for the same edge
        var tCCb = _tCCb;
        var tCCr = _tCCr;
        if ((tCCb | tCCr) is 0)
            return;

        // The lines of the chroma planes that the 4 luma lines of the segment cover
        var stride = _chromaStride;
        var origin = ((yQ >> _chromaShiftY) * stride) + (xQ >> _chromaShiftX);
        var lineCount = 4 >> (vertical ? _chromaShiftY : _chromaShiftX);
        var maxValue = (1 << _bitDepth) - 1;
        if (lineCount is 2 && HevcSimd.IsSupported && _bitDepth <= MaxSegmentBitDepth)
        {
            FilterChromaSegments(_cb, _cr, origin, vertical, stride, tCCb, tCCr, filterP, filterQ, maxValue);
            return;
        }

        FilterChromaLines(_cb, origin, vertical, stride, lineCount, tCCb, filterP, filterQ, maxValue);
        FilterChromaLines(_cr, origin, vertical, stride, lineCount, tCCr, filterP, filterQ, maxValue);
    }

    // Clause 8.7.2.5.5 "Filtering process for chroma block edges": Equations 8-382 to 8-384
    private readonly int GetChromaTc(int qPi, HevcSliceSegmentHeader slice)
    {
        var qpC = _sps.ChromaArrayType is 1 ? HevcSliceCoder.MapChromaQp420(qPi) : Math.Min(qPi, 51);
        return HevcQuantizationTables.TcPrime[Math.Clamp(qpC + 2 + (slice.SliceTcOffsetDiv2 << 1), 0, 53)] * (1 << (_bitDepth - 8));
    }

    /// <summary>
    /// Filters the 2 lines of an edge segment of both chroma planes (clause 8.7.2.5.8): the vectors have the samples p1 then
    /// p0, and q0 then q1, of the 2 lines of Cb and the 2 lines of Cr.
    /// </summary>
    /// <param name="cb">The samples of the plane of Cb.</param>
    /// <param name="cr">The samples of the plane of Cr.</param>
    /// <param name="origin">The position of the sample q0 of the line 0 in both planes.</param>
    /// <param name="vertical">Whether the edge is vertical: the samples of a line are consecutive, otherwise the lines are.</param>
    /// <param name="stride">The number of samples of a row of both planes.</param>
    /// <param name="tCCb">The value of the variable tC for Cb.</param>
    /// <param name="tCCr">The value of the variable tC for Cr.</param>
    /// <param name="filterP">Whether the samples p are modified: nDp is not 0.</param>
    /// <param name="filterQ">Whether the samples q are modified: nDq is not 0.</param>
    /// <param name="maxValue">The largest value of a sample, of <see cref="MaxSegmentBitDepth"/> bits at most.</param>
    internal static void FilterChromaSegments(Span<ushort> cb, Span<ushort> cr, int origin, bool vertical, int stride, int tCCb, int tCCr, bool filterP, bool filterQ, int maxValue)
    {
        // The samples of the segment, which the loads and the stores below do not check again: 2 rows of 4 samples for a
        // vertical edge, 4 rows of 2 samples for a horizontal one
        Debug.Assert(stride >= 4);
        var start = vertical ? origin - 2 : origin - (2 * stride);
        var length = vertical ? stride + 4 : (3 * stride) + 2;
        ref var cbStart = ref unsafe(Unsafe.As<ushort, byte>(ref MemoryMarshal.GetReference(cb.Slice(start, length))));
        ref var crStart = ref unsafe(Unsafe.As<ushort, byte>(ref MemoryMarshal.GetReference(cr.Slice(start, length))));
        var row = (nint)stride * sizeof(ushort);
        Vector128<short> p;
        Vector128<short> q;
        if (vertical)
        {
            unsafe
            {
                p = Vector128.Create(Unsafe.ReadUnaligned<ulong>(ref cbStart), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref cbStart, row))).AsInt16();
                q = Vector128.Create(Unsafe.ReadUnaligned<ulong>(ref crStart), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref crStart, row))).AsInt16();
            }

            HevcSimd.Transpose4x4(ref p, ref q);
        }
        else
        {
            unsafe
            {
                p = Vector128.Create(Unsafe.ReadUnaligned<uint>(ref cbStart), Unsafe.ReadUnaligned<uint>(ref crStart), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref cbStart, row)), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref crStart, row))).AsInt16();
                q = Vector128.Create(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref cbStart, 2 * row)), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref crStart, 2 * row)), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref cbStart, 3 * row)), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref crStart, 3 * row))).AsInt16();
            }
        }

        // ( ( q0 - p0 ) << 2 ) + p1 - q1 in both halves, from q1 - p1 in the first one and q0 - p0 in the second one
        var difference = HevcSimd.SwapHalves(q) - p;
        difference = (difference << 2) - HevcSimd.SwapHalves(difference);
        difference = HevcSimd.BroadcastUpperHalf(difference);
        var limit = Vector128.Create((ulong)(((uint)tCCb * 0x0001_0001) | ((ulong)((uint)tCCr * 0x0001_0001) << 32))).AsInt16();
        var delta = Vector128.Min(Vector128.Max((difference + Vector128.Create((short)4)) >> 3, -limit), limit);

        // Only p0, the second half of p, and q0, the first half of q, are modified
        var max = Vector128.Create((short)maxValue);
        p = Vector128.Min(Vector128.Max(p + (delta & Vector128.Create(0L, filterP ? -1 : 0).AsInt16()), Vector128<short>.Zero), max);
        q = Vector128.Min(Vector128.Max(q - (delta & Vector128.Create(filterQ ? -1 : 0, 0L).AsInt16()), Vector128<short>.Zero), max);
        if (vertical)
        {
            HevcSimd.Transpose4x4(ref p, ref q);
            unsafe
            {
                Unsafe.WriteUnaligned(ref cbStart, p.AsUInt64().ToScalar());
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref cbStart, row), p.AsUInt64().GetElement(1));
                Unsafe.WriteUnaligned(ref crStart, q.AsUInt64().ToScalar());
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref crStart, row), q.AsUInt64().GetElement(1));
            }
        }
        else
        {
            unsafe
            {
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref cbStart, row), p.AsUInt32().GetElement(2));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref crStart, row), p.AsUInt32().GetElement(3));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref cbStart, 2 * row), q.AsUInt32().ToScalar());
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref crStart, 2 * row), q.AsUInt32().GetElement(1));
            }
        }
    }

    /// <summary>Filters the lines of an edge segment of a chroma plane (clause 8.7.2.5.8), one line at a time: the reference of <see cref="FilterChromaSegments"/>.</summary>
    internal static void FilterChromaLines(Span<ushort> samples, int origin, bool vertical, int stride, int lineCount, int tC, bool filterP, bool filterQ, int maxValue)
    {
        var sampleStep = vertical ? 1 : stride;
        var lineStep = vertical ? stride : 1;
        for (var k = 0; k < lineCount; k++)
        {
            var q = origin + (k * lineStep);
            int p0 = samples[q - sampleStep];
            int p1 = samples[q - (2 * sampleStep)];
            int q0 = samples[q];
            int q1 = samples[q + sampleStep];
            var delta = Math.Clamp((((q0 - p0) << 2) + p1 - q1 + 4) >> 3, -tC, tC);
            if (filterP)
            {
                samples[q - sampleStep] = (ushort)Math.Clamp(p0 + delta, 0, maxValue);
            }

            if (filterQ)
            {
                samples[q] = (ushort)Math.Clamp(q0 - delta, 0, maxValue);
            }
        }
    }
}
