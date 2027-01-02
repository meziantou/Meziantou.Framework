using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>
/// The search of the encoder: the choice of the partition of a superblock and of the modes of its blocks, and the writing
/// of the choices that were kept. See <see cref="Av1EncoderWorkspace"/> for the records and the saved state it relies on.
/// </content>
/// <remarks>
/// <para>
/// A candidate is evaluated by encoding it for real: its blocks are predicted from the reconstructed samples of the frame,
/// their residual is transformed and quantized, their coefficients are costed with the contexts a decoder would have, and
/// the blocks are reconstructed with the reconstruction process of the decoder (a lossless transform block is reconstructed
/// as its source, which is copied instead). The state of the frame after a candidate is therefore the state after the same
/// blocks in a decoder.
/// </para>
/// <para>
/// The distributions are not adapted during the search of a superblock: every candidate is costed with the distributions
/// the superblock starts with. Once the search is over, the contexts are put back as they were at the start of the
/// superblock and the records are replayed to the symbol encoder, which adapts the distributions like a decoder.
/// </para>
/// </remarks>
internal ref partial struct Av1TileCoder
{
    // A block record: the header, then the records of the transform blocks of each plane, then the palettes of the block.
    // A transform block record is its luma transform type, its end of block and as many levels in scan order
    private const int RecordLength = 0;
    private const int RecordLumaOffset = 1;
    private const int RecordUOffset = 2;
    private const int RecordVOffset = 3;
    private const int RecordFlags = 4;
    private const int RecordYMode = 5;
    private const int RecordUvMode = 6;
    private const int RecordAngleDeltaY = 7;
    private const int RecordAngleDeltaUv = 8;
    private const int RecordFilterIntraMode = 9;
    private const int RecordCflAlphaU = 10;
    private const int RecordCflAlphaV = 11;
    private const int RecordTxSize = 12;
    private const int RecordRefMvIdx = 13;
    private const int RecordMvRow = 14;
    private const int RecordMvCol = 15;
    private const int RecordPaletteSizeY = 16;
    private const int RecordPaletteSizeUv = 17;
    private const int RecordPaletteOffset = 18;
    private const int RecordHeaderLength = 19;
    private const int RecordSkipFlag = 1;
    private const int RecordFilterIntraFlag = 2;
    private const int RecordInterFlag = 4;

    private const int IntraModeCount = Av1Constants.PaethPred + 1;

    // The modes of a plane type, the angle deltas of its directional modes, and the palettes and the prediction from luma
    // (the recursive filters are fewer)
    private const int MaxIntraCandidates = IntraModeCount + (8 * 2 * Av1Constants.MaxAngleDelta) + (2 * (Av1Constants.PaletteColors - 1)) + 1;

    // The largest RefMvIdx of the NEARMV mode
    private const int MaxNearMvIndex = 3;

    // The largest difference that the MV syntax codes, in eighths of a sample
    private const int MaxMvDifference = Av1Constants.Class0Size << (Av1Constants.MvClasses + 2);

    // The limits of the motion search: the samples beyond an edge of the reference frame that a prediction may start at,
    // the largest motion vector, and the number of moves at a step
    private const int MotionMargin = 8;
    private const int MaxMotionSamples = 1023;
    private const int MaxMotionIterations = 8;
    private const long MaxCost = long.MaxValue / 4;

    /// <summary>
    /// Sets the limits of the search, the ones of the second search of the blocks that the first one keeps, and the ones of the
    /// survey that comes before the search.
    /// </summary>
    public void SetDecisions(in Av1EncoderDecisions decisions, in Av1EncoderDecisions refinedDecisions, in Av1EncoderDecisions surveyDecisions)
    {
        _surveyDecisions = surveyDecisions;
        _decisions = decisions;
        _refinedDecisions = refinedDecisions;
    }

    /// <summary>
    /// Encodes the row of superblocks that starts at the row <paramref name="r"/> of 4x4 blocks of a tile: the counterpart of
    /// an iteration of <c>decode_tile</c> (section 5.11.2). The rows of a tile are encoded in order, with the same
    /// symbol encoder and the same distributions.
    /// </summary>
    public void EncodeSuperblockRow(int tileRow, int tileCol, int r)
    {
        var workspace = _workspace!;
        _miRowStart = _header.MiRowStarts[tileRow];
        _miRowEnd = _header.MiRowStarts[tileRow + 1];
        _miColStart = _header.MiColStarts[tileCol];
        _miColEnd = _header.MiColStarts[tileCol + 1];
        if (r == _miRowStart)
        {
            workspace.CurrentQIndex = _header.BaseQIdx;
            ClearAboveContext();
            if (_header.AllowIntrabc)
            {
                var luma = workspace.GetSource(0);
                workspace.ResetBlockCopy(luma.Width, luma.Height, hasSmallBlocks: !_header.CodedLossless);
            }
        }

        _currentQIndex = workspace.CurrentQIndex;
        _deltaLf = default;
        var sbSize = _sequence.Use128x128Superblock ? Av1Constants.Block128x128 : Av1Constants.Block64x64;
        var sbSize4 = Av1Tables.Num4x4BlocksWide[sbSize];
        ClearLeftContext();
        for (var c = _miColStart; c < _miColEnd; c += sbSize4)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _readDeltas = _header.DeltaQPresent;
            ClearCdef(r, c);
            ClearBlockDecodedFlags(r, c, sbSize4);
            EncodeSuperblock(r, c, sbSize, sbSize4);
        }

        workspace.CurrentQIndex = _currentQIndex;
    }

    private void EncodeSuperblock(int r, int c, int sbSize, int sbSize4)
    {
        var workspace = _workspace!;
        if (_header.AllowIntrabc)
        {
            AddBlockCopySources(r, c);
            FindBlockCopyCells(r, c, sbSize4);
        }

        CopyContexts(workspace.SuperblockContexts, r, c, sbSize4, sbSize4, save: true);
        _recordPosition = 0;
        _sink = SymbolSink.Cost;
        workspace.CoefficientCosts.Invalidate();
        if (_decisions.SurveyMargin > 0 && !_header.CodedLossless)
            SurveySuperblock(r, c, sbSize, sbSize4);

        SearchPartition(r, c, sbSize, MaxCost);
        if (_decisions.RefinesBlocks && _header.FrameIsIntra && !_header.CodedLossless)
            RefineSuperblock(r, c, sbSize, sbSize4);

        // The stream: the same blocks, coded from the contexts that the superblock started with. The tape gets them
        // instead when the frame writes its tiles last, with the position of the superblock before its blocks
        CopyContexts(workspace.SuperblockContexts, r, c, sbSize4, sbSize4, save: false);
        _recordPosition = 0;
        if (_defersSymbols)
        {
            workspace.Tape.AppendSuperblock(r, c);
            _sink = SymbolSink.Tape;
        }
        else
        {
            _sink = SymbolSink.Range;
        }

        ReplayPartition(r, c, sbSize);
    }

    // Searches the superblock with few candidates, for the costs of its partitions: the search that follows leaves out the ones
    // that cost much more than another one. The choices of the survey are dropped
    private void SurveySuperblock(int r, int c, int sbSize, int sbSize4)
    {
        var decisions = _decisions;
        _decisions = _surveyDecisions;
        _surveys = true;
        SearchPartition(r, c, sbSize, MaxCost);
        _surveys = false;
        _decisions = decisions;
        CopyContexts(_workspace!.SuperblockContexts, r, c, sbSize4, sbSize4, save: false);
        _recordPosition = 0;
    }

    // Searches the blocks of the partitions that the search of a superblock kept again, with more modes and transforms: the
    // first search compares many blocks, most of which are dropped, with the candidates that are enough to choose between
    // them. The records of the blocks are replaced
    private void RefineSuperblock(int r, int c, int sbSize, int sbSize4)
    {
        CopyContexts(_workspace!.SuperblockContexts, r, c, sbSize4, sbSize4, save: false);
        var decisions = _decisions;
        var start = _recordPosition;
        _decisions = _refinedDecisions;
        _refines = true;
        _refinedPosition = 0;
        ReplayPartition(r, c, sbSize);
        Debug.Assert(_refinedPosition == start);
        _refines = false;
        _decisions = decisions;
        _workspace.Records[start.._recordPosition].CopyTo(_workspace.Records);
    }

    // Searches the next block that the first search kept again. A copy of another part of the frame stays as it is: it does not
    // depend on the blocks next to it, and its samples are still in the frame
    private void RefineBlock(int r, int c, int subSize, int level)
    {
        var workspace = _workspace!;
        var record = workspace.Records.Slice(_refinedPosition, RecordHeaderLength);
        var length = record[RecordLength];
        if ((record[RecordFlags] & RecordInterFlag) is not 0)
        {
            var start = _recordPosition;
            workspace.EnsureRecords(start, length);
            workspace.Records.Slice(_refinedPosition, length).CopyTo(workspace.Records[start..]);
            ReplayBlock(r, c, subSize);
        }
        else
        {
            SearchCodedOrSkippedIntraBlock(r, c, subSize, level, MaxCost);
        }

        _refinedPosition += length;
    }

    // The search of section 5.11.4 "Decode partition syntax": the partition of the block at (r, c), and what it holds. On
    // return the frame holds the blocks of the best partition, whose records end at _recordPosition. A cost of limit or
    // more means that every partition costs that much: the search gave up, and the caller drops the block
    private long SearchPartition(int r, int c, int bSize, long limit)
    {
        if (r >= _miRows || c >= _miCols || limit <= 0)
            return 0;

        var workspace = _workspace!;
        var level = Av1Tables.MiWidthLog2[bSize];
        var num4x4 = Av1Tables.Num4x4BlocksWide[bSize];
        var halfBlock4x4 = num4x4 >> 1;
        var hasRows = (r + halfBlock4x4) < _miRows;
        var hasCols = (c + halfBlock4x4) < _miCols;

        // The partitions that the position of the block allows, then the ones that the search considers
        Span<int> candidates = stackalloc int[Av1Constants.PartitionVert4 + 1];
        var count = 0;
        if (bSize < Av1Constants.Block8x8)
        {
            candidates[count++] = Av1Constants.PartitionNone;
        }
        else if (hasRows && hasCols)
        {
            // A block of a frame with intra block copy whose cells are copies of parts of the frame: the block as a
            // whole is one, or it is split in four down to the blocks that are, without trying the other partitions.
            // A large block that is mostly made of copies is not even tried as a whole
            var copies = _header.AllowIntrabc ? GetBlockCopyState(r, c, bSize) : BlockCopyState.None;
            if (!_header.CodedLossless && copies is not BlockCopyState.Whole)
                copies = BlockCopyState.None;
            var canSplit = level > _decisions.MinBlockLevel;
            if (level <= _decisions.MaxBlockLevel && !(copies is BlockCopyState.Most && canSplit && level >= 3))
                candidates[count++] = Av1Constants.PartitionNone;

            if ((canSplit && copies is not BlockCopyState.Whole) || count is 0)
            {
                candidates[count++] = Av1Constants.PartitionSplit;
                if (_decisions.RectangularPartitions && level <= _decisions.MaxBlockLevel && copies is BlockCopyState.None)
                {
                    candidates[count++] = Av1Constants.PartitionHorz;
                    candidates[count++] = Av1Constants.PartitionVert;
                }

                // The tools of a lossless still picture copy the parts of these partitions too, whatever their shape
                var allowsExtendedPartitions = bSize > Av1Constants.Block8x8 && (copies is BlockCopyState.None || _decisions.WidensLosslessSearch);
                if (_decisions.ExtendedPartitions && level <= _decisions.MaxBlockLevel && allowsExtendedPartitions)
                {
                    // A half and two quarters, and four strips: a block of 8x8 samples has neither, and the block sizes
                    // that have no strips are filtered below
                    candidates[count++] = Av1Constants.PartitionHorzA;
                    candidates[count++] = Av1Constants.PartitionHorzB;
                    candidates[count++] = Av1Constants.PartitionVertA;
                    candidates[count++] = Av1Constants.PartitionVertB;
                    candidates[count++] = Av1Constants.PartitionHorz4;
                    candidates[count++] = Av1Constants.PartitionVert4;
                }
                else if (level <= _decisions.MaxStripLevel && _header.AllowScreenContentTools && allowsExtendedPartitions)
                {
                    candidates[count++] = Av1Constants.PartitionHorz4;
                    candidates[count++] = Av1Constants.PartitionVert4;
                }
            }
        }
        else if (hasCols)
        {
            candidates[count++] = Av1Constants.PartitionSplit;
            if (level <= _decisions.MaxBlockLevel)
                candidates[count++] = Av1Constants.PartitionHorz;
        }
        else if (hasRows)
        {
            candidates[count++] = Av1Constants.PartitionSplit;
            if (level <= _decisions.MaxBlockLevel)
                candidates[count++] = Av1Constants.PartitionVert;
        }
        else
        {
            candidates[count++] = Av1Constants.PartitionSplit;
        }

        var valid = 0;
        for (var i = 0; i < count; i++)
        {
            if (IsPartitionAllowed(bSize, candidates[i]))
                candidates[valid++] = candidates[i];
        }

        var surveyedCosts = _surveys || _decisions.SurveyMargin > 0 ? workspace.GetSurveyedCosts(level, r, c) : default;
        if (_surveys)
        {
            surveyedCosts.Fill(MaxCost);
        }
        else if (!surveyedCosts.IsEmpty)
        {
            var lowest = MaxCost;
            foreach (var cost in surveyedCosts)
            {
                lowest = Math.Min(lowest, cost);
            }

            var highest = AddMargin(lowest, _decisions.SurveyMargin);
            count = valid;
            valid = 0;
            foreach (var partition in candidates[..count])
            {
                if (partition >= surveyedCosts.Length || surveyedCosts[partition] <= highest)
                    candidates[valid++] = partition;
            }
        }

        Debug.Assert(valid > 0);
        count = valid;

        var start = _recordPosition;
        var contexts = workspace.GetContextSnapshot(level, block: false);
        var pixels = workspace.GetPixelSnapshot(level, block: false);
        if (count > 1)
            CopyContexts(contexts, r, c, num4x4, num4x4, save: true);

        var best = MaxCost;
        var bestLength = 0;
        var lastIsBest = false;
        var noneCost = MaxCost;
        var splitCost = MaxCost;
        var horzCost = MaxCost;
        var vertCost = MaxCost;
        for (var i = 0; i < count; i++)
        {
            var partition = candidates[i];
            if (partition is Av1Constants.PartitionHorz or Av1Constants.PartitionVert && !_decisions.ExhaustiveSearch && noneCost is not MaxCost && splitCost is not MaxCost)
            {
                // Two rectangles are between the block as a whole and the block split in four: they are tried when
                // these two cost about the same
                if (Math.Min(noneCost, splitCost) * 16 < Math.Max(noneCost, splitCost) * _decisions.RectangularPartitionThreshold)
                    continue;
            }

            if (_decisions.PartitionPruningMargin > 0 && partition >= Av1Constants.PartitionHorzA)
            {
                // The partitions into three and four parts refine the two halves of the same direction: they are tried when
                // these halves cost about as much as the best partition so far
                var halvesCost = partition is Av1Constants.PartitionHorzA or Av1Constants.PartitionHorzB or Av1Constants.PartitionHorz4 ? horzCost : vertCost;
                if (halvesCost > AddMargin(best, _decisions.PartitionPruningMargin))
                    continue;
            }

            if (i > 0)
                CopyContexts(contexts, r, c, num4x4, num4x4, save: false);

            var candidateStart = start + bestLength;
            _recordPosition = candidateStart;
            workspace.EnsureRecords(_recordPosition, 1);
            workspace.Records[_recordPosition++] = partition;
            _rate = 0;
            WritePartition(r, c, bSize, partition);
            _isPredictedExactly = false;

            // The blocks of a partition are given up once they cost more than another partition. The search of a block is given
            // up later, when the cost of the partition does not matter to the ones that follow either
            var partitionCost = _decisions.GetCost(0, _rate);
            var visitLimit = MaxCost;
            long margin = 0;
            if (_decisions.PartitionPruningMargin > 0)
            {
                visitLimit = Math.Min(best, limit) - partitionCost;
                margin = best is MaxCost ? 0 : AddMargin(best, _decisions.PartitionPruningMargin) - best;
            }
            else if (_decisions.WidensLosslessSearch)
            {
                visitLimit = Math.Min(best, limit);

                // The partitions into two rectangles compare the costs of these two: a cost that is given up is high enough
                // for them to be left out
                if (!_decisions.ExhaustiveSearch && partition is Av1Constants.PartitionNone or Av1Constants.PartitionSplit)
                    visitLimit = Math.Min(MaxCost, ((visitLimit / _decisions.RectangularPartitionThreshold) + 1) * 16);

                visitLimit -= partitionCost;
            }

            var cost = partitionCost + VisitPartition(r, c, bSize, partition, search: true, visitLimit, margin);

            // A block that is predicted without residual is not split: its parts would be predicted the same
            var isFinal = partition is Av1Constants.PartitionNone && _isPredictedExactly;
            _isPredictedExactly = false;
            if (_surveys)
                surveyedCosts[partition] = cost;

            if (partition is Av1Constants.PartitionNone)
            {
                noneCost = cost;
            }
            else if (partition is Av1Constants.PartitionSplit)
            {
                splitCost = cost;
            }
            else if (partition is Av1Constants.PartitionHorz)
            {
                horzCost = cost;
            }
            else if (partition is Av1Constants.PartitionVert)
            {
                vertCost = cost;
            }

            if (cost < best && cost < limit)
            {
                best = cost;
                bestLength = _recordPosition - candidateStart;
                if (candidateStart != start)
                    workspace.Records.Slice(candidateStart, bestLength).CopyTo(workspace.Records[start..]);

                lastIsBest = true;
                if (i < count - 1 && !isFinal)
                    CopyPixels(pixels, r, c, num4x4, num4x4, planeMask: 0b111, save: true);
            }
            else
            {
                lastIsBest = false;
            }

            if (isFinal)
                break;
        }

        // Every partition costs more than the limit: the caller gives up the block
        if (best is MaxCost)
            return limit;

        if (!lastIsBest)
        {
            // The frame holds the last candidate: put the best one back
            CopyContexts(contexts, r, c, num4x4, num4x4, save: false);
            var sink = _sink;
            _sink = SymbolSink.None;
            _recordPosition = start;
            ReplayPartition(r, c, bSize);
            _sink = sink;
            CopyPixels(pixels, r, c, num4x4, num4x4, planeMask: 0b111, save: false);
        }

        _recordPosition = start + bestLength;
        return best;
    }

    // A cost plus a percentage of it
    private static long AddMargin(long cost, int percentage) => cost + (cost * percentage / 100);

    private readonly bool IsPartitionAllowed(int bSize, int partition)
    {
        var subSize = Av1Tables.PartitionSubsize[(partition * Av1Constants.BlockSizes) + bSize];
        return subSize is not Av1Constants.BlockInvalid && (_planeCount is 1 || GetPlaneResidualSize(subSize, 1) is not Av1Constants.BlockInvalid);
    }

    // Writes the recorded partition of the block at (r, c) and what it holds, or records it again while its blocks are refined
    private void ReplayPartition(int r, int c, int bSize)
    {
        if (r >= _miRows || c >= _miCols)
            return;

        var workspace = _workspace!;
        int partition;
        if (_refines)
        {
            partition = workspace.Records[_refinedPosition++];
            workspace.EnsureRecords(_recordPosition, 1);
            workspace.Records[_recordPosition++] = partition;
        }
        else
        {
            partition = workspace.Records[_recordPosition++];
        }

        WritePartition(r, c, bSize, partition);
        VisitPartition(r, c, bSize, partition, search: false);
    }

    // The blocks of a partition, in the order of section 5.11.4 "Decode partition syntax": searched, or replayed. The
    // search skips the blocks that are left once the others cost the limit, and gives up a block that costs margin more
    private long VisitPartition(int r, int c, int bSize, int partition, bool search, long limit = MaxCost, long margin = 0)
    {
        var num4x4 = Av1Tables.Num4x4BlocksWide[bSize];
        var halfBlock4x4 = num4x4 >> 1;
        var quarterBlock4x4 = halfBlock4x4 >> 1;
        var hasRows = (r + halfBlock4x4) < _miRows;
        var hasCols = (c + halfBlock4x4) < _miCols;
        var subSize = Av1Tables.PartitionSubsize[(partition * Av1Constants.BlockSizes) + bSize];
        var splitSize = Av1Tables.PartitionSubsize[(Av1Constants.PartitionSplit * Av1Constants.BlockSizes) + bSize];
        var level = Av1Tables.MiWidthLog2[bSize];
        long cost = 0;
        switch (partition)
        {
            case Av1Constants.PartitionNone:
                cost += VisitBlock(r, c, subSize, level, search, limit - cost, margin);
                break;
            case Av1Constants.PartitionHorz:
                cost += VisitBlock(r, c, subSize, level, search, limit - cost, margin);
                if (hasRows)
                    cost += VisitBlock(r + halfBlock4x4, c, subSize, level, search, limit - cost, margin);

                break;
            case Av1Constants.PartitionVert:
                cost += VisitBlock(r, c, subSize, level, search, limit - cost, margin);
                if (hasCols)
                    cost += VisitBlock(r, c + halfBlock4x4, subSize, level, search, limit - cost, margin);

                break;
            case Av1Constants.PartitionSplit:
                if (search)
                {
                    cost += SearchPartition(r, c, subSize, limit - cost);
                    cost += SearchPartition(r, c + halfBlock4x4, subSize, limit - cost);
                    cost += SearchPartition(r + halfBlock4x4, c, subSize, limit - cost);
                    cost += SearchPartition(r + halfBlock4x4, c + halfBlock4x4, subSize, limit - cost);
                }
                else
                {
                    ReplayPartition(r, c, subSize);
                    ReplayPartition(r, c + halfBlock4x4, subSize);
                    ReplayPartition(r + halfBlock4x4, c, subSize);
                    ReplayPartition(r + halfBlock4x4, c + halfBlock4x4, subSize);
                }

                break;
            case Av1Constants.PartitionHorzA:
                cost += VisitBlock(r, c, splitSize, level, search, limit - cost, margin);
                cost += VisitBlock(r, c + halfBlock4x4, splitSize, level, search, limit - cost, margin);
                cost += VisitBlock(r + halfBlock4x4, c, subSize, level, search, limit - cost, margin);
                break;
            case Av1Constants.PartitionHorzB:
                cost += VisitBlock(r, c, subSize, level, search, limit - cost, margin);
                cost += VisitBlock(r + halfBlock4x4, c, splitSize, level, search, limit - cost, margin);
                cost += VisitBlock(r + halfBlock4x4, c + halfBlock4x4, splitSize, level, search, limit - cost, margin);
                break;
            case Av1Constants.PartitionVertA:
                cost += VisitBlock(r, c, splitSize, level, search, limit - cost, margin);
                cost += VisitBlock(r + halfBlock4x4, c, splitSize, level, search, limit - cost, margin);
                cost += VisitBlock(r, c + halfBlock4x4, subSize, level, search, limit - cost, margin);
                break;
            case Av1Constants.PartitionVertB:
                cost += VisitBlock(r, c, subSize, level, search, limit - cost, margin);
                cost += VisitBlock(r, c + halfBlock4x4, splitSize, level, search, limit - cost, margin);
                cost += VisitBlock(r + halfBlock4x4, c + halfBlock4x4, splitSize, level, search, limit - cost, margin);
                break;
            case Av1Constants.PartitionHorz4:
                cost += VisitBlock(r, c, subSize, level, search, limit - cost, margin);
                cost += VisitBlock(r + quarterBlock4x4, c, subSize, level, search, limit - cost, margin);
                cost += VisitBlock(r + (quarterBlock4x4 * 2), c, subSize, level, search, limit - cost, margin);
                if (r + (quarterBlock4x4 * 3) < _miRows)
                    cost += VisitBlock(r + (quarterBlock4x4 * 3), c, subSize, level, search, limit - cost, margin);

                break;
            default:
                cost += VisitBlock(r, c, subSize, level, search, limit - cost, margin);
                cost += VisitBlock(r, c + quarterBlock4x4, subSize, level, search, limit - cost, margin);
                cost += VisitBlock(r, c + (quarterBlock4x4 * 2), subSize, level, search, limit - cost, margin);
                if (c + (quarterBlock4x4 * 3) < _miCols)
                    cost += VisitBlock(r, c + (quarterBlock4x4 * 3), subSize, level, search, limit - cost, margin);

                break;
        }

        return cost;
    }

    private long VisitBlock(int r, int c, int subSize, int level, bool search, long limit, long margin)
    {
        // The blocks before this one already cost more than another partition
        if (limit <= 0)
            return 0;

        if (search)
            return SearchBlock(r, c, subSize, level, _decisions.PartitionPruningMargin > 0 || _decisions.WidensLosslessSearch ? limit + margin : MaxCost);

        if (_refines)
        {
            RefineBlock(r, c, subSize, level);
        }
        else
        {
            ReplayBlock(r, c, subSize);
        }

        return 0;
    }

    // The search of section 5.11.5 "Decode block syntax". On return the frame holds the block, whose record ends at
    // _recordPosition. A block of an inter frame is predicted from the previous frame, unless the intra prediction costs less
    private long SearchBlock(int r, int c, int subSize, int level, long limit)
    {
        if (_header.FrameIsIntra && !_header.AllowIntrabc)
            return SearchCodedOrSkippedIntraBlock(r, c, subSize, level, limit);

        var workspace = _workspace!;
        var bw4 = Av1Tables.Num4x4BlocksWide[subSize];
        var bh4 = Av1Tables.Num4x4BlocksHigh[subSize];
        var start = _recordPosition;
        var contexts = workspace.GetContextSnapshot(level, block: true);
        BeginBlock(r, c, subSize);
        CopyContexts(contexts, r, c, bw4, bh4, save: true);
        var search = new InterSearch { R = r, C = c, SubSize = subSize, Bw4 = bw4, Bh4 = bh4, Level = level, Start = start, BestCost = MaxCost };
        if (_header.FrameIsIntra)
            SearchBlockCopy(ref search);
        else
            SearchInterModes(ref search);

        _isPredictedExactly = search.BestHasNoResidual;

        // A block that the previous frame, or another part of the frame, predicts without coefficient is not compared
        // with the intra prediction
        if (_decisions.LossyBlockCopy && _header.FrameIsIntra ? !search.BestHasNoResidual : !search.BestIsSkipped)
        {
            CopyContexts(contexts, r, c, bw4, bh4, save: false);
            var intraStart = start + search.BestLength;
            _recordPosition = intraStart;

            // Without pruning, a search that is not given up also tells whether the samples are worth splitting
            var intraLimit = _decisions.PartitionPruningMargin > 0 || _decisions.WidensLosslessSearch ? Math.Min(limit, search.BestCost) : MaxCost;
            var intraCost = SearchCodedOrSkippedIntraBlock(r, c, subSize, level, intraLimit);
            if (intraCost >= limit && limit <= search.BestCost)
                return intraCost;

            if (intraCost < search.BestCost)
            {
                var length = _recordPosition - intraStart;
                workspace.Records.Slice(intraStart, length).CopyTo(workspace.Records[start..]);
                _recordPosition = start + length;

                // A block that a palette predicts exactly is not split, unless parts of it are copies of the frame,
                // which cost less than the colors of their samples
                if (_isPredictedExactly && _header.FrameIsIntra && subSize > Av1Constants.Block8x8 && GetBlockCopyState(r, c, subSize) is not BlockCopyState.None)
                    _isPredictedExactly = false;

                return intraCost;
            }

            _isPredictedExactly = false;
            search.LastIsBest = false;
        }

        if (!search.LastIsBest)
        {
            // The frame holds another candidate: put the best one back
            CopyContexts(contexts, r, c, bw4, bh4, save: false);
            var sink = _sink;
            _sink = SymbolSink.None;
            _recordPosition = start;
            ReplayBlock(r, c, subSize);
            _sink = sink;
            CopyPixels(workspace.GetCandidatePixels(level), r, c, bw4, bh4, planeMask: 0b111, save: false);
        }

        _recordPosition = start + search.BestLength;
        return search.BestCost;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct InterSearch
    {
        public int R;
        public int C;
        public int SubSize;
        public int Bw4;
        public int Bh4;
        public int Level;
        public int Start;
        public long BestCost;
        public int BestLength;
        public bool BestIsSkipped;
        public bool BestHasNoResidual;
        public bool LastIsBest;
        public int BestMode;
        public int BestRefMvIdx;
        public int BestMvRow;
        public int BestMvCol;
    }

    // The search of the inter modes of a block: the motion vectors of the stack that a decoder builds for the block, then
    // the motion vector of a motion search. The contexts of the start of the block are in the block snapshot of the level
    private void SearchInterModes(ref InterSearch search)
    {
        SetInterBlockDefaults();
        FindMvStack(isCompound: false);
        var numMvFound = _numMvFound;
        Span<int> stack = stackalloc int[2 * (MaxNearMvIndex + 1)];
        for (var i = 0; i <= MaxNearMvIndex; i++)
        {
            stack[2 * i] = _refStackMv[i][0];
            stack[(2 * i) + 1] = _refStackMv[i][1];
        }

        // A motion vector is encoded once, with the first mode that has it: GLOBALMV, NEARESTMV, NEARMV with each
        // RefMvIdx, then NEWMV. The search stops at a motion vector whose prediction leaves no residual: no other one
        // predicts the block better
        Span<int> tried = stackalloc int[2 * (MaxNearMvIndex + 3)];
        var triedCount = 0;
        TryInterMode(ref search, Av1Constants.Globalmv, refMvIdx: 0, _globalMvs[0], _globalMvs[1], tried, ref triedCount);
        if (!search.BestHasNoResidual)
            TryInterMode(ref search, Av1Constants.Nearestmv, refMvIdx: 0, stack[0], stack[1], tried, ref triedCount);

        for (var idx = 1; idx <= Math.Min(_decisions.NearMvCandidates, MaxNearMvIndex) && !search.BestHasNoResidual; idx++)
        {
            // RefMvIdx is 1 unless the stack has more motion vectors
            if (idx > 1 && numMvFound <= idx)
                break;

            TryInterMode(ref search, Av1Constants.Nearmv, idx, stack[2 * idx], stack[(2 * idx) + 1], tried, ref triedCount);
        }

        if (_decisions.MotionStep is 0 || search.BestHasNoResidual)
        {
            RefineInterMode(ref search);
            return;
        }

        // The motion search predicts the block with motion vectors that are not the ones of the best candidate
        SearchMotion(search.Bw4, search.Bh4, stack, tried[..(2 * triedCount)], out var mvRow, out var mvCol);
        search.LastIsBest = false;

        // NEWMV codes the difference with the motion vector of the stack that RefMvIdx selects: the nearest one
        var refMvIdx = -1;
        var smallest = int.MaxValue;
        for (var idx = 0; idx < 3; idx++)
        {
            if (idx > 0 && numMvFound <= idx)
                break;

            var diffRow = Math.Abs(mvRow - stack[2 * idx]);
            var diffCol = Math.Abs(mvCol - stack[(2 * idx) + 1]);
            if (Math.Max(diffRow, diffCol) > MaxMvDifference || diffRow + diffCol >= smallest)
                continue;

            smallest = diffRow + diffCol;
            refMvIdx = idx;
        }

        if (refMvIdx >= 0)
            TryInterMode(ref search, Av1Constants.Newmv, refMvIdx, mvRow, mvCol, tried, ref triedCount);

        RefineInterMode(ref search);
    }

    // The transform types of the transform blocks of the best inter mode, when it has coefficients
    private void RefineInterMode(ref InterSearch search)
    {
        if (_decisions.TransformTypeCandidates <= 1 || _lossless || search.BestIsSkipped || search.BestCost is MaxCost)
            return;

        var triedCount = 0;
        _searchesTransformTypes = true;
        TryInterMode(ref search, search.BestMode, search.BestRefMvIdx, search.BestMvRow, search.BestMvCol, tried: default, ref triedCount);
        _searchesTransformTypes = false;
    }

    // Encodes the block with an inter mode, and keeps its record and its samples when it is the best candidate so far
    private void TryInterMode(ref InterSearch search, int mode, int refMvIdx, int mvRow, int mvCol, scoped Span<int> tried, ref int triedCount)
    {
        if (!tried.IsEmpty)
        {
            for (var i = 0; i < triedCount; i++)
            {
                if (tried[2 * i] == mvRow && tried[(2 * i) + 1] == mvCol)
                    return;
            }

            tried[2 * triedCount] = mvRow;
            tried[(2 * triedCount) + 1] = mvCol;
            triedCount++;
        }

        var workspace = _workspace!;
        var (r, c, bw4, bh4) = (search.R, search.C, search.Bw4, search.Bh4);
        var contexts = workspace.GetContextSnapshot(search.Level, block: true);
        var candidateStart = search.Start + search.BestLength;
        workspace.EnsureRecords(candidateStart, RecordHeaderLength);
        CopyContexts(contexts, r, c, bw4, bh4, save: false);
        if (_header.FrameIsIntra)
            SetCopyBlockDefaults();
        else
            SetInterBlockDefaults();

        _yMode = mode;
        _refMvIdx = refMvIdx;
        _mv[0] = mvRow;
        _mv[1] = mvCol;
        Debug.Assert(IsMvValid(isCompound: false));
        _recordPosition = candidateStart + RecordHeaderLength;
        WriteBlockTxSize();
        StoreBlock(bw4, bh4);
        ComputePrediction();
        var predictionError = _lossless ? 0 : GetBlockError();
        _rate = 0;
        _distortion = 0;
        _hasCoefficients = false;
        Residual(ResidualOperation.Search, planeMask: 0b001);
        var uOffset = _recordPosition - candidateStart;
        Residual(ResidualOperation.Search, planeMask: 0b010);
        var vOffset = _recordPosition - candidateStart;
        Residual(ResidualOperation.Search, planeMask: 0b100);
        var coefficientRate = _rate;
        var distortion = _distortion;
        var isSkipped = !_hasCoefficients;
        var hasNoResidual = isSkipped;

        // A block without coefficient is a skipped block, which codes no transform block
        var length = isSkipped ? RecordHeaderLength : _recordPosition - candidateStart;
        var record = workspace.Records.Slice(candidateStart, RecordHeaderLength);
        record.Clear();
        record[RecordLength] = length;
        record[RecordLumaOffset] = RecordHeaderLength;
        record[RecordUOffset] = uOffset;
        record[RecordVOffset] = vOffset;
        record[RecordFlags] = RecordInterFlag | (isSkipped ? RecordSkipFlag : 0);
        record[RecordYMode] = mode;
        record[RecordTxSize] = _txSize;
        record[RecordRefMvIdx] = refMvIdx;
        record[RecordMvRow] = mvRow;
        record[RecordMvCol] = mvCol;

        // The cost of the block, and the state that a decoder has after it
        CopyContexts(contexts, r, c, bw4, bh4, save: false);
        _recordPosition = candidateStart;
        var sink = _sink;
        _sink = SymbolSink.Cost;
        _rate = 0;
        ReplayBlock(r, c, search.SubSize, coefficientRate);
        var cost = _decisions.GetCost(distortion, _rate);
        if (!isSkipped && !_lossless)
        {
            // The same block without its coefficients: the syntax elements of its mode info are the same, apart from skip,
            // and it does not code the size of its transform blocks
            var skipCdf = _cdf.Slice(Av1CdfLayout.Skip + (GetSkipContext() * Av1CdfLayout.SkipSize), Av1CdfLayout.SkipSize);
            var skipRate = _rate - coefficientRate - _transformSizeRate - Av1Cost.GetSymbolCost(skipCdf, 0) + Av1Cost.GetSymbolCost(skipCdf, 1);
            var skipCost = _decisions.GetCost(predictionError, skipRate);
            if (skipCost < cost)
            {
                isSkipped = true;
                cost = skipCost;
                length = RecordHeaderLength;
                record[RecordLength] = length;
                record[RecordFlags] = RecordInterFlag | RecordSkipFlag;
                CopyContexts(contexts, r, c, bw4, bh4, save: false);
                _recordPosition = candidateStart;
                _sink = SymbolSink.None;
                ReplayBlock(r, c, search.SubSize);
                ComputePrediction();
            }
        }

        _sink = sink;
        if (cost >= search.BestCost)
        {
            search.LastIsBest = false;
            return;
        }

        search.BestCost = cost;
        search.BestLength = length;
        search.BestIsSkipped = isSkipped;
        search.BestHasNoResidual = hasNoResidual;
        search.LastIsBest = true;
        search.BestMode = mode;
        search.BestRefMvIdx = refMvIdx;
        search.BestMvRow = mvRow;
        search.BestMvCol = mvCol;
        if (candidateStart != search.Start)
            workspace.Records.Slice(candidateStart, length).CopyTo(workspace.Records[search.Start..]);

        CopyPixels(workspace.GetCandidatePixels(search.Level), r, c, bw4, bh4, planeMask: 0b111, save: true);
    }

    // The squared error of the samples of the block that are part of the frame, for the planes that the block codes
    private readonly long GetBlockError()
    {
        var workspace = _workspace!;
        long error = 0;
        for (var plane = 0; plane < 1 + (_hasChroma ? 2 : 0); plane++)
        {
            var subX = plane > 0 ? _subX : 0;
            var subY = plane > 0 ? _subY : 0;
            var planeSz = GetPlaneResidualSize(_miSize, plane);
            var planeBuffer = _frame.GetPlane(plane);
            var samples = planeBuffer.Samples;
            var stride = planeBuffer.Stride;
            var sourcePlane = workspace.GetSource(plane);
            var source = sourcePlane.Samples;
            var sourceStride = sourcePlane.Stride;
            var x0 = (_miCol >> subX) * Av1Constants.MiSize;
            var y0 = (_miRow >> subY) * Av1Constants.MiSize;
            var width = Math.Max(0, Math.Min(Av1Tables.Num4x4BlocksWide[planeSz] * Av1Constants.MiSize, planeBuffer.Width - x0));
            var height = Math.Max(0, Math.Min(Av1Tables.Num4x4BlocksHigh[planeSz] * Av1Constants.MiSize, planeBuffer.Height - y0));
            long planeError = 0;
            for (var i = 0; i < height; i++)
            {
                var predicted = samples.Slice(((y0 + i) * stride) + x0, width);
                var original = source.Slice(((y0 + i) * sourceStride) + x0, width);
                planeError += Av1EncoderKernels.SumOfSquaredDifferences(original, predicted);
            }

            error += Weigh(GetWeight(plane, x0, y0, width, height), planeError);
        }

        return error;
    }

    private long SearchCodedOrSkippedIntraBlock(int r, int c, int subSize, int level, long limit)
    {
        var start = _recordPosition;
        var cost = SearchIntraBlock(r, c, subSize, level, limit);
        return _decisions.SkippedIntraBlocks && !_skip && !_lossless ? SearchSkippedIntraBlock(r, c, subSize, level, start, cost, limit) : cost;
    }

    // The search of the same block without any coefficient, once the block is searched with them: the modes are the ones
    // whose prediction alone costs the least, and the block codes neither the transform blocks nor that they are empty
    private long SearchSkippedIntraBlock(int r, int c, int subSize, int level, int start, long codedCost, long limit)
    {
        var workspace = _workspace!;
        var bw4 = Av1Tables.Num4x4BlocksWide[subSize];
        var bh4 = Av1Tables.Num4x4BlocksHigh[subSize];
        var contexts = workspace.GetContextSnapshot(level, block: true);
        var skippedStart = _recordPosition;
        CopyPixels(workspace.GetCodedPixels(level), r, c, bw4, bh4, planeMask: 0b111, save: true);
        CopyContexts(contexts, r, c, bw4, bh4, save: false);
        _dropsCoefficients = true;
        var cost = SearchIntraBlock(r, c, subSize, level, Math.Min(limit, codedCost));
        _dropsCoefficients = false;
        _isPredictedExactly = false;
        if (cost < codedCost)
        {
            var length = _recordPosition - skippedStart;
            workspace.Records.Slice(skippedStart, length).CopyTo(workspace.Records[start..]);
            _recordPosition = start + length;
            return cost;
        }

        if (codedCost >= limit)
            return codedCost;

        // The block with its coefficients returns
        CopyContexts(contexts, r, c, bw4, bh4, save: false);
        var sink = _sink;
        _sink = SymbolSink.None;
        _recordPosition = start;
        ReplayBlock(r, c, subSize);
        _sink = sink;
        CopyPixels(workspace.GetCodedPixels(level), r, c, bw4, bh4, planeMask: 0b111, save: false);
        return codedCost;
    }

    // Whether at least half of a block of bw4 x bh4 4x4 blocks at (r, c) is inside a frame of miRows x miCols 4x4 blocks
    internal static bool IsMostlyInFrame(int r, int c, int bw4, int bh4, int miRows, int miCols)
        => Math.Min(bw4, miCols - c) * Math.Min(bh4, miRows - r) * 2 >= bw4 * bh4;

    // The search of section 5.11.5 "Decode block syntax" for a block that is not inter: its luma mode, then its chroma
    // mode. On return the frame holds the block, whose record ends at _recordPosition
    private long SearchIntraBlock(int r, int c, int subSize, int level, long limit)
    {
        var workspace = _workspace!;
        BeginBlock(r, c, subSize);
        SetIntraBlockDefaults();
        _txSize = _lossless ? Av1Constants.Tx4x4 : Av1Tables.MaxTxSizeRect[subSize];
        var bw4 = Av1Tables.Num4x4BlocksWide[subSize];
        var bh4 = Av1Tables.Num4x4BlocksHigh[subSize];

        // A block that is mostly outside the frame is searched with the palette of the most colors only: its samples outside
        // the frame repeat the last row or column, and the partitions of the edge search the smaller blocks inside it as well
        var searchesPaletteSizes = _decisions.PaletteSizes && IsMostlyInFrame(r, c, bw4, bh4, _miRows, _miCols);

        // A block that the first search coded with a palette keeps one in most cases, and a block coded without seldom gets
        // one: the second search is narrower for what was not kept
        var lumaModeCandidates = _decisions.LumaModeCandidates;
        var refinesPalette = _refines && workspace.Records[_refinedPosition + RecordPaletteSizeY] > 0;
        if (refinesPalette)
        {
            lumaModeCandidates = 1;
        }
        else if (_refines)
        {
            searchesPaletteSizes = false;
        }

        var start = _recordPosition;
        workspace.EnsureRecords(start, RecordHeaderLength);
        var contexts = workspace.GetContextSnapshot(level, block: true);
        var pixels = workspace.GetPixelSnapshot(level, block: true);
        CopyContexts(contexts, r, c, bw4, bh4, save: true);

        // The palette of a block of few colors predicts it exactly
        var paletteSize = IsPaletteAllowed() ? FindLumaPalette() : 0;
        _hasPaletteColors = paletteSize > 0;

        // Luma: every mode is ranked by its prediction error, the best ones are encoded
        Span<long> estimates = stackalloc long[IntraModeCount];
        Span<int> modes = stackalloc int[IntraModeCount];
        var lumaStart = start + RecordHeaderLength;
        var lumaCount = RankIntraModes(contexts, r, c, bw4, bh4, planeMask: 0b001, estimates, modes, lumaModeCandidates);
        var maxTxSize = _txSize;
        var luma = new LumaSearch { R = r, C = c, Bw4 = bw4, Bh4 = bh4, Level = level, Start = lumaStart, BestCost = MaxCost, BestMode = Av1Constants.DcPred, BestFilterIntra = -1, BestTxSize = maxTxSize };
        Span<long> candidateCosts = stackalloc long[MaxIntraCandidates];
        Span<int> candidates = stackalloc int[MaxIntraCandidates];
        var lumaCandidateCount = 0;
        for (var i = 0; i < lumaCount; i++)
        {
            candidates[lumaCandidateCount] = PackCandidate(modes[i], angleDelta: 0, filterIntraMode: -1);
            candidateCosts[lumaCandidateCount++] = TryLumaMode(ref luma, modes[i], angleDelta: 0, filterIntraMode: -1, maxTxSize);
        }

        if (_decisions.LumaAngleModes > 0 && !refinesPalette && subSize >= Av1Constants.Block8x8)
        {
            Span<bool> isRefined = stackalloc bool[MaxIntraCandidates];
            for (var k = 0; k < _decisions.LumaAngleModes; k++)
            {
                var next = FindLowestDirectionalMode(candidates[..lumaCount], candidateCosts, isRefined);
                if (next < 0)
                    break;

                isRefined[next] = true;
                var mode = UnpackMode(candidates[next]);
                for (var delta = 1; delta <= Av1Constants.MaxAngleDelta; delta++)
                {
                    candidates[lumaCandidateCount] = PackCandidate(mode, delta, filterIntraMode: -1);
                    candidateCosts[lumaCandidateCount++] = TryLumaMode(ref luma, mode, delta, filterIntraMode: -1, maxTxSize);
                    candidates[lumaCandidateCount] = PackCandidate(mode, -delta, filterIntraMode: -1);
                    candidateCosts[lumaCandidateCount++] = TryLumaMode(ref luma, mode, -delta, filterIntraMode: -1, maxTxSize);
                }
            }
        }

        if (paletteSize > 0)
        {
            TryLumaMode(ref luma, Av1Constants.DcPred, angleDelta: 0, filterIntraMode: -1, maxTxSize, paletteSize);
            if (searchesPaletteSizes)
            {
                // A map of colors that costs less, then fewer colors, which cost less too: both leave a residual
                var heldPalette = paletteSize;
                for (var size = paletteSize; size >= 2; size--)
                {
                    var previousCost = luma.BestCost;
                    if (size < paletteSize && !_decisions.SmoothsSmallPalettes)
                    {
                        FindLumaPalette(size);
                        TryLumaMode(ref luma, Av1Constants.DcPred, angleDelta: 0, filterIntraMode: -1, maxTxSize, size);
                    }

                    heldPalette = size | SmoothedPalette;
                    FindLumaPalette(heldPalette);
                    TryLumaMode(ref luma, Av1Constants.DcPred, angleDelta: 0, filterIntraMode: -1, maxTxSize, heldPalette);

                    // Fewer colors cost less and less, or the narrow searches stop there
                    if (_decisions.StopsPaletteSizes && size < paletteSize && luma.BestCost == previousCost)
                        break;
                }

                if (luma.BestPalette > 0 && luma.BestPalette != heldPalette)
                    FindLumaPalette(luma.BestPalette);
            }
        }

        if (_decisions.LumaAngleModes is 0 && _decisions.AngleDeltas && !refinesPalette && subSize >= Av1Constants.Block8x8 && IsDirectionalMode(luma.BestMode))
        {
            var mode = luma.BestMode;
            if (_decisions.ExhaustiveSearch)
            {
                for (var delta = 1; delta <= Av1Constants.MaxAngleDelta; delta++)
                {
                    TryLumaMode(ref luma, mode, delta, filterIntraMode: -1, maxTxSize);
                    TryLumaMode(ref luma, mode, -delta, filterIntraMode: -1, maxTxSize);
                }
            }
            else
            {
                // The angle delta whose prediction is the closest to the block, when it is closer than the one of the mode
                var count = 0;
                _estimateCandidates[count++] = PackCandidate(mode, angleDelta: 0, filterIntraMode: -1);
                for (var delta = -Av1Constants.MaxAngleDelta; delta <= Av1Constants.MaxAngleDelta; delta++)
                {
                    if (delta is not 0)
                        _estimateCandidates[count++] = PackCandidate(mode, delta, filterIntraMode: -1);
                }

                EstimateLumaCandidates(contexts, r, c, bw4, bh4, count);
                var bestDelta = 0;
                var bestError = _estimates[0];
                for (var i = 1; i < count; i++)
                {
                    if (_estimates[i] < bestError)
                        (bestError, bestDelta) = (_estimates[i], UnpackAngleDelta(_estimateCandidates[i]));
                }

                // The estimates predicted the block: the frame does not hold the best mode any more
                luma.LastIsBest = false;
                if (bestDelta is not 0)
                {
                    candidates[lumaCandidateCount] = PackCandidate(mode, bestDelta, filterIntraMode: -1);
                    candidateCosts[lumaCandidateCount++] = TryLumaMode(ref luma, mode, bestDelta, filterIntraMode: -1, maxTxSize);
                }
            }
        }

        // A lossless block seldom gets a recursive filter when a palette is its best candidate
        if (_decisions.FilterIntra && !refinesPalette && !(_decisions.WidensLosslessSearch && luma.BestPalette > 0))
        {
            _yMode = Av1Constants.DcPred;
            if (IsFilterIntraAllowed())
            {
                if (_decisions.ExhaustiveSearch)
                {
                    for (var mode = 0; mode < Av1Constants.IntraFilterModes; mode++)
                    {
                        candidates[lumaCandidateCount] = PackCandidate(Av1Constants.DcPred, angleDelta: 0, mode);
                        candidateCosts[lumaCandidateCount++] = TryLumaMode(ref luma, Av1Constants.DcPred, angleDelta: 0, mode, maxTxSize);
                    }
                }
                else
                {
                    // The recursive filter whose prediction is the closest to the block
                    for (var mode = 0; mode < Av1Constants.IntraFilterModes; mode++)
                    {
                        _estimateCandidates[mode] = PackCandidate(Av1Constants.DcPred, angleDelta: 0, mode);
                    }

                    EstimateLumaCandidates(contexts, r, c, bw4, bh4, Av1Constants.IntraFilterModes);
                    var bestFilter = 0;
                    var bestError = long.MaxValue;
                    for (var mode = 0; mode < Av1Constants.IntraFilterModes; mode++)
                    {
                        if (_estimates[mode] < bestError)
                            (bestError, bestFilter) = (_estimates[mode], mode);
                    }

                    candidates[lumaCandidateCount] = PackCandidate(Av1Constants.DcPred, angleDelta: 0, bestFilter);
                    candidateCosts[lumaCandidateCount++] = TryLumaMode(ref luma, Av1Constants.DcPred, angleDelta: 0, bestFilter, maxTxSize);
                }
            }
        }

        if (_decisions.TransformSearchModes > 0 && !_lossless && !_dropsCoefficients && luma.BestPalette is 0)
        {
            // The modes that cost the least, each one with every size of transform blocks and their types
            var maxDepth = _header.TxMode is Av1Constants.TxModeSelect ? Math.Min(_decisions.TransformSizeDepth, Math.Min(MaxCodedTxDepth, (int)Av1Tables.MaxTxDepth[subSize])) : 0;
            _searchesTransformTypes = true;
            long firstCost = 0;
            for (var k = 0; k < Math.Min(_decisions.TransformSearchModes, lumaCandidateCount); k++)
            {
                var next = 0;
                for (var i = 1; i < lumaCandidateCount; i++)
                {
                    if (candidateCosts[i] < candidateCosts[next])
                        next = i;
                }

                if (k is 0)
                {
                    firstCost = candidateCosts[next];
                }
                else if (_decisions.TransformSearchMargin > 0 && candidateCosts[next] > AddMargin(firstCost, _decisions.TransformSearchMargin))
                {
                    break;
                }

                candidateCosts[next] = long.MaxValue;
                var candidate = candidates[next];
                var txSize = maxTxSize;
                var previous = MaxCost;
                for (var depth = 0; depth <= maxDepth; depth++)
                {
                    // The sizes of a mode cost less and less, or the search of the mode ends: so does it far from the best mode
                    previous = Math.Min(previous, AddMargin(luma.BestCost, _decisions.TransformSizeMargin));
                    var cost = TryLumaMode(ref luma, UnpackMode(candidate), UnpackAngleDelta(candidate), UnpackFilterIntraMode(candidate), txSize, limit: previous);
                    if (cost >= previous)
                        break;

                    previous = cost;
                    txSize = Av1Tables.SplitTxSize[txSize];
                }
            }

            _searchesTransformTypes = false;
        }
        else if (_header.TxMode is Av1Constants.TxModeSelect && !_lossless)
        {
            // The best mode with smaller transform blocks, as long as they cost less: each one is predicted from the
            // samples of the ones before it
            var (mode, angleDelta, filterIntraMode, palette) = (luma.BestMode, luma.BestAngle, luma.BestFilterIntra, luma.BestPalette);
            var maxDepth = Math.Min(_decisions.TransformSizeDepth, Math.Min(MaxCodedTxDepth, (int)Av1Tables.MaxTxDepth[subSize]));
            var txSize = maxTxSize;
            for (var depth = 1; depth <= maxDepth; depth++)
            {
                txSize = Av1Tables.SplitTxSize[txSize];
                TryLumaMode(ref luma, mode, angleDelta, filterIntraMode, txSize, palette);
                if (!luma.LastIsBest)
                    break;
            }
        }

        if ((_decisions.TransformSearchModes is 0 || luma.BestPalette > 0) && !_dropsCoefficients && _decisions.TransformTypeCandidates > 1 && !_lossless)
        {
            // The transform types of the transform blocks of the best mode
            _searchesTransformTypes = true;
            TryLumaMode(ref luma, luma.BestMode, luma.BestAngle, luma.BestFilterIntra, luma.BestTxSize, luma.BestPalette);
            _searchesTransformTypes = false;
        }

        // A lossless block without any coefficient is skipped: it does not pay for the flags of its empty transform blocks,
        // which are in this cost
        if (luma.BestCost >= limit && (luma.BestHasCoefficients || !_decisions.WidensLosslessSearch))
        {
            _skip = false;
            _isPredictedExactly = false;
            return luma.BestCost;
        }

        _yMode = luma.BestMode;
        _angleDeltaY = luma.BestAngle;
        _useFilterIntra = luma.BestFilterIntra >= 0;
        _filterIntraMode = Math.Max(luma.BestFilterIntra, 0);
        _txSize = luma.BestTxSize;
        _paletteSizeY = luma.BestPalette & PaletteSizeMask;

        // The end of the luma samples that the chroma from luma prediction reads depends on the size of the transform blocks
        // when the block crosses an edge of the frame
        _maxLumaW = luma.BestMaxLumaW;
        _maxLumaH = luma.BestMaxLumaH;
        var hasCoefficients = luma.BestHasCoefficients;
        if (!luma.LastIsBest)
            CopyPixels(pixels, r, c, bw4, bh4, planeMask: 0b001, save: false);

        var bestLength = luma.BestLength;
        var distortion = luma.BestDistortion;
        var coefficientRate = luma.BestCoefficientRate;
        long bestCost;
        bool bestHasCoefficients;
        bool lastIsBest;
        var chromaStart = lumaStart + bestLength;
        var uLength = 0;
        var chromaLength = 0;
        if (_hasChroma)
        {
            // The luma contexts are stale from here on: the replay of the record that ends the search rebuilds them
            var chromaCount = RankIntraModes(contexts, r, c, bw4, bh4, planeMask: 0b110, estimates, modes, _decisions.ChromaModeCandidates);
            bestCost = MaxCost;
            var bestUvMode = Av1Constants.DcPred;
            var bestAlphaU = 0;
            var bestAlphaV = 0;
            var bestPalette = 0;
            long bestDistortion = 0;
            long bestCoefficientRate = 0;
            bestHasCoefficients = false;
            lastIsBest = false;
            _uvMode = Av1Constants.DcPred;

            // More modes: the palettes of a block of few colors, and the prediction from the luma samples of the block,
            // which are the ones of its best luma mode
            var chromaPaletteSize = IsPaletteAllowed() ? FindChromaPalette() : 0;
            var bestAngleUv = 0;
            var heldPalette = chromaPaletteSize;
            var paletteCount = chromaPaletteSize is 0 ? 0 : searchesPaletteSizes ? 2 * (chromaPaletteSize - 1) : 1;
            var palette = 0;
            var candidateCount = chromaCount + paletteCount + (_decisions.ChromaFromLuma && IsCflAllowed() ? 1 : 0);
            candidates.Clear();
            candidateCosts.Fill(MaxCost);
            for (var i = 0; i < chromaCount; i++)
            {
                candidates[i] = PackCandidate(modes[i], angleDelta: 0, filterIntraMode: -1);
            }

            // The angle deltas of the directional modes that cost the least come after the other candidates
            var chromaFirstAngle = candidateCount;
            var refinedModes = subSize >= Av1Constants.Block8x8 ? _decisions.ChromaAngleModes : 0;
            Span<bool> isChromaRefined = stackalloc bool[IntraModeCount];
            for (var i = 0; i < candidateCount || refinedModes > 0; i++)
            {
                if (i == candidateCount)
                {
                    refinedModes--;
                    var next = FindLowestDirectionalMode(candidates[..chromaCount], candidateCosts, isChromaRefined);
                    if (next < 0)
                        break;

                    isChromaRefined[next] = true;
                    for (var delta = -Av1Constants.MaxAngleDelta; delta <= Av1Constants.MaxAngleDelta; delta++)
                    {
                        if (delta is not 0)
                            candidates[candidateCount++] = PackCandidate(UnpackMode(candidates[next]), delta, filterIntraMode: -1);
                    }
                }

                palette = 0;
                _paletteSizeUv = 0;
                _angleDeltaUv = 0;
                if (i < chromaCount || i >= chromaFirstAngle)
                {
                    _uvMode = UnpackMode(candidates[i]);
                    _angleDeltaUv = UnpackAngleDelta(candidates[i]);
                    _cflAlphaU = 0;
                    _cflAlphaV = 0;
                }
                else if (i < chromaCount + paletteCount)
                {
                    _uvMode = Av1Constants.DcPred;
                    _cflAlphaU = 0;
                    _cflAlphaV = 0;

                    // The palette with the most colors, then the ones with fewer colors: each one with the closest color of
                    // every sample, then with a map of colors that costs less
                    var index = i - chromaCount;
                    _paletteSizeUv = chromaPaletteSize - (index / 2);
                    palette = (index & 1) is 0 ? _paletteSizeUv : _paletteSizeUv | SmoothedPalette;
                    if (palette != heldPalette)
                    {
                        FindChromaPalette(palette);
                        heldPalette = palette;
                    }
                }
                else if (!SearchCflAlphas(contexts, r, c, bw4, bh4))
                {
                    // The search of the alphas predicted the chroma samples of the block: the frame does not hold the
                    // best mode any more
                    lastIsBest = false;
                    continue;
                }

                // A candidate that costs more than the best one is given up, unless its cost still orders the directional modes
                var limitOfChroma = bestCost;
                if (refinedModes > 0 && i < chromaCount)
                {
                    var lowest = FindLowestDirectionalMode(candidates[..i], candidateCosts, isChromaRefined);
                    limitOfChroma = lowest < 0 ? MaxCost : Math.Max(bestCost, candidateCosts[lowest]);
                }

                CopyContexts(contexts, r, c, bw4, bh4, save: false);
                var candidateStart = chromaStart + chromaLength;
                _recordPosition = candidateStart;
                _rate = 0;
                _distortion = 0;
                _hasCoefficients = false;
                WriteUvModeInfo();
                if (IsPaletteAllowed())
                {
                    WritePaletteModeInfoUv();
                    WritePaletteTokens(ChromaPalette);
                }

                var rate = _rate;
                _costLimit = limitOfChroma;
                Residual(ResidualOperation.Search, planeMask: 0b010);
                var candidateULength = _recordPosition - candidateStart;
                Residual(ResidualOperation.Search, planeMask: 0b100);
                _costLimit = MaxCost;
                var cost = _decisions.GetCost(_distortion, _rate);
                candidateCosts[i] = cost;
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestUvMode = _uvMode;
                    bestAngleUv = _angleDeltaUv;
                    bestAlphaU = _cflAlphaU;
                    bestAlphaV = _cflAlphaV;
                    bestPalette = palette;
                    bestDistortion = _distortion;
                    bestCoefficientRate = _rate - rate;
                    bestHasCoefficients = _hasCoefficients;
                    uLength = candidateULength;
                    chromaLength = _recordPosition - candidateStart;
                    if (candidateStart != chromaStart)
                        workspace.Records.Slice(candidateStart, chromaLength).CopyTo(workspace.Records[chromaStart..]);

                    lastIsBest = true;
                    if (i < candidateCount - 1 || refinedModes > 0)
                        CopyPixels(pixels, r, c, bw4, bh4, planeMask: 0b110, save: true);
                }
                else
                {
                    lastIsBest = false;
                }
            }

            _uvMode = bestUvMode;
            _angleDeltaUv = bestAngleUv;
            _cflAlphaU = bestAlphaU;
            _cflAlphaV = bestAlphaV;
            _paletteSizeUv = bestPalette & PaletteSizeMask;
            if (bestPalette > 0 && bestPalette != heldPalette)
                FindChromaPalette(bestPalette);

            distortion += bestDistortion;
            coefficientRate += bestCoefficientRate;
            hasCoefficients |= bestHasCoefficients;
            if (!lastIsBest)
                CopyPixels(pixels, r, c, bw4, bh4, planeMask: 0b110, save: false);
        }

        // A block without coefficient is a skipped block, which codes no transform block
        _skip = !hasCoefficients;
        var paletteStart = chromaStart + chromaLength;
        var end = paletteStart + RecordPalettes(paletteStart);
        var record = workspace.Records.Slice(start, RecordHeaderLength);
        record[RecordLength] = end - start;
        record[RecordPaletteSizeY] = _paletteSizeY;
        record[RecordPaletteSizeUv] = _paletteSizeUv;
        record[RecordPaletteOffset] = paletteStart - start;
        record[RecordLumaOffset] = RecordHeaderLength;
        record[RecordUOffset] = chromaStart - start;
        record[RecordVOffset] = chromaStart + uLength - start;
        record[RecordFlags] = (_skip ? RecordSkipFlag : 0) | (_useFilterIntra ? RecordFilterIntraFlag : 0);
        record[RecordYMode] = _yMode;
        record[RecordUvMode] = _uvMode;
        record[RecordAngleDeltaY] = _angleDeltaY;
        record[RecordAngleDeltaUv] = _angleDeltaUv;
        record[RecordFilterIntraMode] = _filterIntraMode;
        record[RecordCflAlphaU] = _cflAlphaU;
        record[RecordCflAlphaV] = _cflAlphaV;
        record[RecordTxSize] = _txSize;
        record[RecordRefMvIdx] = 0;
        record[RecordMvRow] = 0;
        record[RecordMvCol] = 0;

        // The cost of the block, and the state that a decoder has after it
        CopyContexts(contexts, r, c, bw4, bh4, save: false);
        _recordPosition = start;
        var sink = _sink;
        _sink = SymbolSink.Cost;
        _rate = 0;
        ReplayBlock(r, c, subSize, coefficientRate);
        _sink = sink;
        Debug.Assert(_recordPosition == end);

        // The prediction of a block without coefficient is the block, exactly for a lossless frame: splitting it is
        // only tried by the exhaustive search of a lossy frame, by its survey, and by the search of a lossless still picture
        // for a block with palettes, whose parts may have fewer colors
        var mayHaveFewerColors = _decisions.WidensLosslessSearch && (_paletteSizeY > 0 || _paletteSizeUv > 0);
        _isPredictedExactly = _skip && !mayHaveFewerColors && (_lossless || (!_decisions.ExhaustiveSearch && !_surveys));
        return _decisions.GetCost(distortion, _rate);
    }

    [StructLayout(LayoutKind.Auto)]
    private struct LumaSearch
    {
        public int R;
        public int C;
        public int Bw4;
        public int Bh4;
        public int Level;
        public int Start;
        public long BestCost;
        public int BestMode;
        public int BestAngle;
        public int BestFilterIntra;
        public int BestTxSize;
        public int BestPalette;
        public int BestLength;
        public long BestDistortion;
        public long BestCoefficientRate;
        public bool BestHasCoefficients;
        public int BestMaxLumaW;
        public int BestMaxLumaH;
        public bool LastIsBest;
    }

    // Encodes the luma transform blocks of the block with a mode, and keeps their records and their samples when the mode
    // is the best one so far. A cost of limit or more means that the candidate costs that much: the search gave it up
    private long TryLumaMode(ref LumaSearch search, int mode, int angleDelta, int filterIntraMode, int txSize, int palette = 0, long limit = MaxCost)
    {
        var workspace = _workspace!;
        CopyContexts(workspace.GetContextSnapshot(search.Level, block: true), search.R, search.C, search.Bw4, search.Bh4, save: false);
        var candidateStart = search.Start + search.BestLength;
        _recordPosition = candidateStart;
        _yMode = mode;
        _angleDeltaY = angleDelta;
        _useFilterIntra = filterIntraMode >= 0;
        _filterIntraMode = Math.Max(filterIntraMode, 0);
        _txSize = txSize;
        _paletteSizeY = palette & PaletteSizeMask;
        _rate = 0;
        _distortion = 0;
        _hasCoefficients = false;
        WriteYMode();
        WriteIntraAngleInfoY();
        if (IsPaletteAllowed())
        {
            WritePaletteModeInfoY();
            WritePaletteTokens(LumaPalette);
        }

        WriteFilterIntraModeInfo();
        WriteBlockTxSize();
        var rate = _rate;

        // Nothing compares the cost of a palette that is not the best candidate, nor the one of a mode of a lossless still
        // picture. The map of colors of a palette may cost too much already
        if (palette > 0 || _decisions.WidensLosslessSearch)
            limit = search.BestCost;

        if (limit is not MaxCost && _decisions.GetCost(distortion: 0, rate) >= limit)
        {
            search.LastIsBest = false;
            return limit;
        }

        _costLimit = limit;
        Residual(ResidualOperation.Search, planeMask: 0b001);
        _costLimit = MaxCost;
        var cost = _decisions.GetCost(_distortion, _rate);
        if (cost >= search.BestCost)
        {
            search.LastIsBest = false;
            return cost;
        }

        search.BestCost = cost;
        search.BestMode = mode;
        search.BestAngle = angleDelta;
        search.BestDistortion = _distortion;
        search.BestCoefficientRate = _rate - rate;
        search.BestFilterIntra = filterIntraMode;
        search.BestTxSize = txSize;
        search.BestPalette = palette;
        search.BestHasCoefficients = _hasCoefficients;
        search.BestMaxLumaW = _maxLumaW;
        search.BestMaxLumaH = _maxLumaH;
        search.BestLength = _recordPosition - candidateStart;
        if (candidateStart != search.Start)
            workspace.Records.Slice(candidateStart, search.BestLength).CopyTo(workspace.Records[search.Start..]);

        search.LastIsBest = true;
        CopyPixels(workspace.GetPixelSnapshot(search.Level, block: true), search.R, search.C, search.Bw4, search.Bh4, planeMask: 0b001, save: true);
        return cost;
    }

    // The directional mode of the lowest cost among the candidates that are not refined yet, or -1
    private static int FindLowestDirectionalMode(scoped ReadOnlySpan<int> candidates, scoped ReadOnlySpan<long> costs, scoped ReadOnlySpan<bool> isRefined)
    {
        var lowest = -1;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (!isRefined[i] && IsDirectionalMode(UnpackMode(candidates[i])) && (lowest < 0 || costs[i] < costs[lowest]))
                lowest = i;
        }

        return lowest;
    }

    // The search of the alphas of the chroma from luma prediction (UV_CFL_PRED): for each chroma plane, the alpha whose
    // prediction is the closest to the samples of the block, found by halving a step from 0. Returns whether an alpha is
    // not zero: the prediction is DC_PRED otherwise
    private bool SearchCflAlphas(Span<byte> contexts, int r, int c, int bw4, int bh4)
    {
        const int MaxAlpha = 16;
        _uvMode = Av1Constants.UvCflPred;
        _cflAlphaU = 0;
        _cflAlphaV = 0;
        _estimating = true;
        for (var plane = 1; plane <= 2; plane++)
        {
            // The estimate with an alpha of 0 captures the samples of the plane: the DC prediction of a transform block
            // reads the source samples that the estimate leaves in the blocks before it, and the luma samples do not
            // change, so the predictions with another alpha differ only by alpha times the alternating luma
            _capturesCfl = true;
            _cflCaptured = 0;
            var best = 0;
            var bestError = Estimate(contexts, r, c, bw4, bh4, plane, alpha: 0);
            _capturesCfl = false;
            for (var step = MaxAlpha / 2; step >= 1; step >>= 1)
            {
                var center = best;
                for (var sign = -1; sign <= 1; sign += 2)
                {
                    var alpha = center + (sign * step);
                    if (Math.Abs(alpha) > MaxAlpha)
                        continue;

                    var error = _cflCaptured >= 0 ? EstimateCaptured(alpha) : Estimate(contexts, r, c, bw4, bh4, plane, alpha);
                    if (error < bestError)
                        (bestError, best) = (error, alpha);
                }
            }

            if (plane is 1)
            {
                _cflAlphaU = best;
            }
            else
            {
                _cflAlphaV = best;
            }
        }

        _estimating = false;
        return _cflAlphaU is not 0 || _cflAlphaV is not 0;
    }

    // The error of the chroma from luma prediction of the samples captured by the estimate with an alpha of 0 (the source,
    // the DC prediction and the alternating luma of each sample), with another alpha: the error that Estimate gives
    private readonly long EstimateCaptured(int alpha)
    {
        var workspace = _workspace!;
        var samples = workspace.Residual[.._cflCaptured];
        var luma = workspace.Coefficients[.._cflCaptured];
        return Av1EncoderKernels.GetChromaFromLumaError(samples, luma, alpha, (1 << _bitDepth) - 1);
    }

    // Captures the samples of a chroma transform block predicted from the luma samples with an alpha of 0: the source and
    // the prediction, packed, and the luma samples minus their average, as PredictChromaFromLuma computes them
    private void CaptureCfl(int plane, int txSz, int startX, int startY)
    {
        var w = Av1Tables.TxWidth[txSz];
        var h = Av1Tables.TxHeight[txSz];
        var workspace = _workspace!;
        if (_cflCaptured < 0 || plane is 0 || _isInter || _paletteSizeUv is not 0 || _uvMode is not Av1Constants.UvCflPred || _cflCaptured + (w * h) > workspace.Residual.Length)
        {
            _cflCaptured = -1;
            return;
        }

        var values = _scratch.Cfl[..(w * h)];
        var sum = 0;
        foreach (var value in values)
        {
            sum += value;
        }

        var shift = Av1Tables.TxWidthLog2[txSz] + Av1Tables.TxHeightLog2[txSz];
        var average = (sum + (1 << (shift - 1))) >> shift;
        var planeBuffer = _frame.GetPlane(plane);
        var sourcePlane = workspace.GetSource(plane);
        var samples = workspace.Residual.Slice(_cflCaptured, w * h);
        var luma = workspace.Coefficients.Slice(_cflCaptured, w * h);
        for (var i = 0; i < h; i++)
        {
            var predicted = planeBuffer.Samples.Slice(((startY + i) * planeBuffer.Stride) + startX, w);
            var original = sourcePlane.Samples.Slice(((startY + i) * sourcePlane.Stride) + startX, w);
            for (var j = 0; j < w; j++)
            {
                samples[(i * w) + j] = original[j] | (predicted[j] << 16);
                luma[(i * w) + j] = values[(i * w) + j] - average;
            }
        }

        _cflCaptured += w * h;
    }

    // The error of the prediction of a chroma plane from the luma samples with an alpha
    private long Estimate(Span<byte> contexts, int r, int c, int bw4, int bh4, int plane, int alpha)
    {
        CopyContexts(contexts, r, c, bw4, bh4, save: false);
        if (plane is 1)
        {
            _cflAlphaU = alpha;
        }
        else
        {
            _cflAlphaV = alpha;
        }

        _estimate = 0;
        Residual(ResidualOperation.Search, planeMask: 1 << plane);
        return _estimate;
    }

    // The errors of the predictions of the luma samples of the block with the count first candidates of
    // _estimateCandidates, in _estimates: see RankIntraModes. The mode of the block is the last candidate on return
    private void EstimateLumaCandidates(Span<byte> contexts, int r, int c, int bw4, int bh4, int count)
    {
        _paletteSizeY = 0;
        EstimateCandidates(contexts, r, c, bw4, bh4, planeMask: 0b001, count);
    }

    // The errors of the predictions of the blocks of the planes of planeMask with the count first candidates of
    // _estimateCandidates, in _estimates, from one pass over the transform blocks: the estimate of a transform block replaces
    // its samples by the ones of the source, which the transform blocks that follow are predicted from, so the transform
    // blocks of a candidate are predicted as in a pass of its own. The mode of the block is the last candidate on return
    private void EstimateCandidates(Span<byte> contexts, int r, int c, int bw4, int bh4, int planeMask, int count)
    {
        Debug.Assert(count is > 0 and <= 16);
        CopyContexts(contexts, r, c, bw4, bh4, save: false);
        _estimateCount = count;
        for (var i = 0; i < count; i++)
        {
            _estimates[i] = 0;
        }

        Residual(ResidualOperation.Estimate, planeMask);
        SetCandidate(planeMask is 0b001 ? 0 : 1, _estimateCandidates[count - 1]);
    }

    // A candidate of EstimateCandidates: an intra mode, its angle delta and its recursive filter (-1 for none)
    private static int PackCandidate(int mode, int angleDelta, int filterIntraMode) => mode | ((angleDelta + Av1Constants.MaxAngleDelta) << 8) | ((filterIntraMode + 1) << 16);

    private static int UnpackMode(int candidate) => candidate & 0xFF;

    private static int UnpackFilterIntraMode(int candidate) => (candidate >> 16) - 1;

    private static int UnpackAngleDelta(int candidate) => ((candidate >> 8) & 0xFF) - Av1Constants.MaxAngleDelta;

    // Sets the mode of the luma samples of the block (plane 0) or of its chroma samples to a candidate
    private void SetCandidate(int plane, int candidate)
    {
        if (plane is 0)
        {
            _yMode = candidate & 0xFF;
            _angleDeltaY = UnpackAngleDelta(candidate);
            var filterIntraMode = (candidate >> 16) - 1;
            _useFilterIntra = filterIntraMode >= 0;
            _filterIntraMode = Math.Max(filterIntraMode, 0);
        }
        else
        {
            _uvMode = candidate & 0xFF;
        }
    }

    // The counterpart of SearchTransformBlock for EstimateCandidates: predicts the transform block with every candidate and
    // adds the sum of the absolute differences of each prediction from the source to the estimate of the candidate, then
    // replaces the samples by the ones of the source. The candidates are intra modes without palette nor chroma from luma
    // prediction: the edges of the transform block are the ones of PredictTransformBlock, and are written once
    [SkipLocalsInit]
    private void EstimateTransformBlock(int plane, int baseX, int baseY, int txSz, int x, int y)
    {
        var startX = baseX + (4 * x);
        var startY = baseY + (4 * y);
        if (!IsTransformBlockInFrame(plane, startX, startY))
            return;

        Debug.Assert(!_isInter && (plane is 0 ? _paletteSizeY : _paletteSizeUv) is 0);
        var subX = plane > 0 ? _subX : 0;
        var subY = plane > 0 ? _subY : 0;
        var subBlockMiRow = ((startY << subY) >> Av1Constants.MiSizeLog2) & _sbMask;
        var subBlockMiCol = ((startX << subX) >> Av1Constants.MiSizeLog2) & _sbMask;
        var stepX = Av1Tables.TxWidth[txSz] >> Av1Constants.MiSizeLog2;
        var stepY = Av1Tables.TxHeight[txSz] >> Av1Constants.MiSizeLog2;
        var maxX = ((_miCols * Av1Constants.MiSize) >> subX) - 1;
        var maxY = ((_miRows * Av1Constants.MiSize) >> subY) - 1;
        var blockDecoded = _scratch.GetBlockDecoded(plane);
        var log2W = Av1Tables.TxWidthLog2[txSz];
        var log2H = Av1Tables.TxHeightLog2[txSz];
        var haveLeft = (plane is 0 ? _availL : _availLChroma) || x > 0;
        var haveAbove = (plane is 0 ? _availU : _availUChroma) || y > 0;
        var haveAboveRight = blockDecoded[BlockDecodedIndex((subBlockMiRow >> subY) - 1, (subBlockMiCol >> subX) + stepX)] is not 0;
        var haveBelowLeft = blockDecoded[BlockDecodedIndex((subBlockMiRow >> subY) + stepY, (subBlockMiCol >> subX) - 1)] is not 0;
        var smoothNeighbor = _sequence.EnableIntraEdgeFilter && GetFilterType(plane);

        var planeBuffer = _frame.GetPlane(plane);
        var stride = planeBuffer.Stride;
        var edgeLength = Av1IntraPredictor.GetEdgeStorageLength(log2W, log2H);
        Span<int> edges = unsafe(stackalloc int[4 * edgeLength]);
        var above = edges[..edgeLength];
        var left = edges.Slice(edgeLength, edgeLength);
        var filteredAbove = edges.Slice(2 * edgeLength, edgeLength);
        var filteredLeft = edges.Slice(3 * edgeLength, edgeLength);
        Av1IntraPredictor.PrepareEdges(planeBuffer.Samples, stride, startX, startY, haveLeft, haveAbove, haveAboveRight, haveBelowLeft, log2W, log2H, maxX, maxY, _bitDepth, above, left);

        var samples = planeBuffer.Samples[((startY * stride) + startX)..];
        var sourcePlane = _workspace!.GetSource(plane);
        var source = sourcePlane.Samples[((startY * sourcePlane.Stride) + startX)..];
        var w = Av1Tables.TxWidth[txSz];
        var h = Av1Tables.TxHeight[txSz];
        for (var i = 0; i < _estimateCount; i++)
        {
            SetCandidate(plane, _estimateCandidates[i]);
            var mode = plane is 0 ? _yMode : _uvMode;
            var filterIntraMode = plane is 0 && _useFilterIntra ? _filterIntraMode : -1;
            var parameters = new Av1IntraPredictor.Parameters(
                _bitDepth,
                mode,
                plane is 0 ? _angleDeltaY : _angleDeltaUv,
                filterIntraMode,
                _sequence.EnableIntraEdgeFilter,
                smoothNeighbor && IsDirectionalMode(mode));
            if (filterIntraMode < 0 && IsDirectionalMode(mode))
            {
                // A directional mode filters the edges
                var origin = Av1IntraPredictor.EdgeOrigin - 1;
                above.Slice(origin, w + h + 1).CopyTo(filteredAbove[origin..]);
                left.Slice(origin, w + h + 1).CopyTo(filteredLeft[origin..]);
                Av1IntraPredictor.PredictFromEdges(planeBuffer.Samples, stride, startX, startY, haveLeft, haveAbove, log2W, log2H, maxX, maxY, parameters, filteredAbove, filteredLeft);
            }
            else
            {
                Av1IntraPredictor.PredictFromEdges(planeBuffer.Samples, stride, startX, startY, haveLeft, haveAbove, log2W, log2H, maxX, maxY, parameters, above, left);
            }

            _estimates[i] += Av1EncoderKernels.SumOfAbsoluteDifferences(source, sourcePlane.Stride, samples, stride, w, h);
        }

        for (var i = 0; i < h; i++)
        {
            source.Slice(i * sourcePlane.Stride, w).CopyTo(samples.Slice(i * stride, w));
        }

        if (plane is 0)
        {
            _maxLumaW = startX + (stepX * 4);
            _maxLumaH = startY + (stepY * 4);
        }

        FinishTransformBlock(plane, txSz, startX, startY);
    }

    // Orders the intra modes of the planes of planeMask by the error of their prediction, and returns the number of modes
    // to encode. The error is measured against the samples of the frame to encode, which also stand for the reconstructed
    // samples of the transform blocks that precede a transform block
    private int RankIntraModes(Span<byte> contexts, int r, int c, int bw4, int bh4, int planeMask, scoped Span<long> estimates, scoped Span<int> modes, int count)
    {
        for (var mode = 0; mode < IntraModeCount; mode++)
        {
            modes[mode] = mode;
        }

        if (count >= IntraModeCount)
            return IntraModeCount;

        // The luma modes are estimated without angle delta nor recursive filter, which the block has when its search starts
        Debug.Assert(planeMask is not 0b001 || (_angleDeltaY is 0 && !_useFilterIntra && _filterIntraMode is 0));
        var (yMode, uvMode) = (_yMode, _uvMode);
        for (var mode = 0; mode < IntraModeCount; mode++)
        {
            _estimateCandidates[mode] = PackCandidate(mode, angleDelta: 0, filterIntraMode: -1);
        }

        EstimateCandidates(contexts, r, c, bw4, bh4, planeMask, IntraModeCount);
        for (var mode = 0; mode < IntraModeCount; mode++)
        {
            estimates[mode] = _estimates[mode];
        }

        (_yMode, _uvMode) = (yMode, uvMode);

        // An insertion sort keeps the order of the modes that have the same error, so the result does not depend on the
        // implementation of a sort
        for (var i = 1; i < IntraModeCount; i++)
        {
            var mode = modes[i];
            var j = i;
            while (j > 0 && estimates[modes[j - 1]] > estimates[mode])
            {
                modes[j] = modes[j - 1];
                j--;
            }

            modes[j] = mode;
        }

        return count;
    }

    // Writes the recorded block at (r, c): section 5.11.5 "Decode block syntax" from the variables of the record. The
    // prediction and the reconstruction are not done again. When the rate of the coefficients is known (the search of the
    // block costed them with the same contexts), it is added instead of costing them again
    private void ReplayBlock(int r, int c, int subSize, long coefficientRate = -1)
    {
        var start = _recordPosition;
        var record = _workspace!.Records.Slice(start, RecordHeaderLength);
        BeginBlock(r, c, subSize);
        var flags = record[RecordFlags];
        if ((flags & RecordInterFlag) is not 0)
        {
            // An inter block of an intra frame is a copy of a part of the frame
            if (_header.FrameIsIntra)
                SetCopyBlockDefaults();
            else
                SetInterBlockDefaults();

            _refMvIdx = record[RecordRefMvIdx];
            _mv[0] = record[RecordMvRow];
            _mv[1] = record[RecordMvCol];
        }
        else
        {
            SetIntraBlockDefaults();
        }

        _skip = (flags & RecordSkipFlag) is not 0;
        _useFilterIntra = (flags & RecordFilterIntraFlag) is not 0;
        _yMode = record[RecordYMode];
        _uvMode = record[RecordUvMode];
        _angleDeltaY = record[RecordAngleDeltaY];
        _angleDeltaUv = record[RecordAngleDeltaUv];
        _filterIntraMode = record[RecordFilterIntraMode];
        _cflAlphaU = record[RecordCflAlphaU];
        _cflAlphaV = record[RecordCflAlphaV];
        _txSize = record[RecordTxSize];
        _paletteSizeY = record[RecordPaletteSizeY];
        _paletteSizeUv = record[RecordPaletteSizeUv];
        if (_paletteSizeY is not 0 || _paletteSizeUv is not 0)
            LoadPalettes(start + record[RecordPaletteOffset]);

        _transformBlockCursor[0] = start + record[RecordLumaOffset];
        _transformBlockCursor[1] = start + record[RecordUOffset];
        _transformBlockCursor[2] = start + record[RecordVOffset];
        var length = record[RecordLength];

        var bw4 = Av1Tables.Num4x4BlocksWide[subSize];
        var bh4 = Av1Tables.Num4x4BlocksHigh[subSize];
        WriteModeInfo();
        WritePaletteTokens(LumaPalette | ChromaPalette);
        var rate = _rate;
        WriteBlockTxSize();
        _transformSizeRate = _rate - rate;
        if (_skip)
            ResetBlockContext(bw4, bh4);

        StoreBlock(bw4, bh4);
        if (coefficientRate >= 0)
        {
            var sink = _sink;
            _sink = SymbolSink.None;
            Residual(ResidualOperation.Replay, planeMask: 0b111);
            _sink = sink;
            if (!_skip)
                _rate += coefficientRate;
        }
        else
        {
            Residual(ResidualOperation.Replay, planeMask: 0b111);
        }

        _recordPosition = start + length;
    }

    // The motion search of the block: the motion vector, in eighths of a sample, whose prediction from LAST_FRAME is the
    // closest to the luma samples of the block, with a penalty for the bits of its difference with the first motion vector
    // of the stack. The search starts from the best motion vector of the stack and of the modes that are already encoded
    private void SearchMotion(int bw4, int bh4, scoped ReadOnlySpan<int> stack, scoped ReadOnlySpan<int> seeds, out int mvRow, out int mvCol)
    {
        var workspace = _workspace!;
        var sourcePlane = workspace.GetSource(0);
        var referenceFrame = _references.Get(Av1Constants.LastFrame);
        var reference = referenceFrame.GetPlane(0);
        var x0 = _miCol * Av1Constants.MiSize;
        var y0 = _miRow * Av1Constants.MiSize;
        var motion = new MotionSearch
        {
            Source = sourcePlane.Samples,
            SourceStride = sourcePlane.Stride,
            Reference = reference.Samples,
            ReferenceStride = reference.Stride,
            LastX = referenceFrame.Header.UpscaledWidth - 1,
            LastY = referenceFrame.Header.FrameHeight - 1,
            X = x0,
            Y = y0,

            // The samples of the block that are part of the frame: none for a block that only holds the samples that
            // round the size of the frame up to 8
            Width = Math.Max(0, Math.Min(bw4 * Av1Constants.MiSize, sourcePlane.Width - x0)),
            Height = Math.Max(0, Math.Min(bh4 * Av1Constants.MiSize, sourcePlane.Height - y0)),
            PredictedRow = stack[0],
            PredictedCol = stack[1],
            Lambda = _decisions.MotionLambda,
        };

        // Whole samples first. A prediction that is entirely beyond an edge of the reference frame repeats the edge
        var minX = Math.Max(-MaxMotionSamples, -(x0 + motion.Width + MotionMargin));
        var maxX = Math.Min(MaxMotionSamples, motion.LastX + MotionMargin - x0);
        var minY = Math.Max(-MaxMotionSamples, -(y0 + motion.Height + MotionMargin));
        var maxY = Math.Min(MaxMotionSamples, motion.LastY + MotionMargin - y0);
        var bestX = 0;
        var bestY = 0;
        var best = motion.GetCost(0, 0, MaxCost);
        for (var i = 0; i < seeds.Length; i += 2)
        {
            var seedY = Math.Clamp(RoundToSample(seeds[i]), minY, maxY);
            var seedX = Math.Clamp(RoundToSample(seeds[i + 1]), minX, maxX);
            var cost = motion.GetCost(seedX, seedY, best);
            if (cost < best)
                (best, bestX, bestY) = (cost, seedX, seedY);
        }

        ReadOnlySpan<sbyte> pattern = [0, -1, -1, 0, 1, 0, 0, 1, -1, -1, 1, -1, -1, 1, 1, 1];
        for (var step = _decisions.MotionStep; step >= 1; step >>= 1)
        {
            for (var iteration = 0; iteration < MaxMotionIterations; iteration++)
            {
                var (centerX, centerY) = (bestX, bestY);
                for (var i = 0; i < pattern.Length; i += 2)
                {
                    var x = centerX + (pattern[i] * step);
                    var y = centerY + (pattern[i + 1] * step);
                    if (x < minX || x > maxX || y < minY || y > maxY)
                        continue;

                    var cost = motion.GetCost(x, y, best);
                    if (cost < best)
                        (best, bestX, bestY) = (cost, x, y);
                }

                if (bestX == centerX && bestY == centerY)
                    break;
            }
        }

        mvRow = bestY * 8;
        mvCol = bestX * 8;
        if (!_decisions.SubpelMotion || _lossless)
            return;

        // Then half samples and quarter samples, with the prediction process of the decoder
        var candIndex = MiIndex(_miRow, _miCol);
        var planeBuffer = _frame.GetPlane(0);
        _refFrames[candIndex * 2] = Av1Constants.LastFrame;
        _refFrames[(candIndex * 2) + 1] = NoReference;
        _interInfo[candIndex] = (byte)(_interpFilter0 | (_interpFilter1 << 2));
        _yMode = Av1Constants.Newmv;
        var bw = bw4 * Av1Constants.MiSize;
        var bh = bh4 * Av1Constants.MiSize;
        for (var step = 4; step >= 2; step >>= 1)
        {
            var (centerRow, centerCol) = (mvRow, mvCol);
            for (var i = 0; i < pattern.Length; i += 2)
            {
                var row = centerRow + (pattern[i + 1] * step);
                var col = centerCol + (pattern[i] * step);
                _mvs[candIndex * 4] = (short)row;
                _mvs[(candIndex * 4) + 1] = (short)col;
                PredictInter(plane: 0, x0, y0, bw, bh, _miRow, _miCol);
                var cost = (MotionSearch.GetDifference(motion.Source, motion.SourceStride, planeBuffer.Samples, planeBuffer.Stride, x0, y0, motion.Width, motion.Height) << 8) + motion.GetRate(row, col);
                if (cost < best)
                    (best, mvRow, mvCol) = (cost, row, col);
            }
        }

        // The block is not written yet
        _refFrames[candIndex * 2] = Av1FrameState.RefFrameNotWritten;

        static int RoundToSample(int value) => value >= 0 ? (value + 4) >> 3 : -((-value + 4) >> 3);
    }

    // The state of the motion search of a block: the luma samples to predict and the reference plane
    [StructLayout(LayoutKind.Auto)]
    private ref struct MotionSearch
    {
        public ReadOnlySpan<ushort> Source;
        public int SourceStride;
        public ReadOnlySpan<ushort> Reference;
        public int ReferenceStride;
        public int LastX;
        public int LastY;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int PredictedRow;
        public int PredictedCol;
        public long Lambda;

        // The cost of a motion vector of whole samples: the sum of the absolute differences of the samples, with 8
        // fractional bits, plus the cost of its bits; a value that is not less than limit when the cost reaches limit
        public readonly long GetCost(int mvX, int mvY, long limit)
        {
            var cost = GetRate(mvY * 8, mvX * 8);
            if (cost >= limit)
                return cost;

            var refX = X + mvX;
            var refY = Y + mvY;
            long difference = 0;
            var inside = refX >= 0 && refY >= 0 && refX + Width - 1 <= LastX && refY + Height - 1 <= LastY;
            for (var i = 0; i < Height; i++)
            {
                var original = Source.Slice(((Y + i) * SourceStride) + X, Width);
                if (inside)
                {
                    var predicted = Reference.Slice(((refY + i) * ReferenceStride) + refX, Width);
                    difference += Av1EncoderKernels.SumOfAbsoluteDifferences(original, predicted);
                }
                else
                {
                    // The samples beyond the edges of the reference frame are the ones of its edges
                    var row = Reference.Slice(Math.Clamp(refY + i, 0, LastY) * ReferenceStride, LastX + 1);
                    for (var j = 0; j < original.Length; j++)
                    {
                        difference += Math.Abs(original[j] - row[Math.Clamp(refX + j, 0, LastX)]);
                    }
                }

                if (cost + (difference << 8) >= limit)
                    break;
            }

            return cost + (difference << 8);
        }

        // An estimate of the cost of the bits of a motion vector: two bits for each doubling of its difference with the
        // predicted motion vector
        public readonly long GetRate(int mvRow, int mvCol)
        {
            return Lambda * (GetBits(mvRow - PredictedRow) + GetBits(mvCol - PredictedCol));

            static int GetBits(int difference) => difference is 0 ? 1 : (2 * BitOperations.Log2((uint)Math.Abs(difference))) + 3;
        }

        public static long GetDifference(ReadOnlySpan<ushort> source, int sourceStride, ReadOnlySpan<ushort> predicted, int predictedStride, int x, int y, int width, int height)
        {
            long difference = 0;
            for (var i = 0; i < height; i++)
            {
                var original = source.Slice(((y + i) * sourceStride) + x, width);
                var prediction = predicted.Slice(((y + i) * predictedStride) + x, width);
                difference += Av1EncoderKernels.SumOfAbsoluteDifferences(original, prediction);
            }

            return difference;
        }
    }

    // The counterpart of section 5.11.35 "Transform block syntax" in the search: predicts the transform block, transforms
    // and quantizes its residual, records and costs its coefficients, and reconstructs it
    private void SearchTransformBlock(int plane, int baseX, int baseY, int txSz, int x, int y)
    {
        var startX = baseX + (4 * x);
        var startY = baseY + (4 * y);
        if (!IsTransformBlockInFrame(plane, startX, startY))
            return;

        // The block already costs too much: what is left of it does not matter
        if (!_estimating && _costLimit is not MaxCost && _decisions.GetCost(_distortion, _rate) >= _costLimit)
        {
            // The chroma from luma prediction reads the extent of the luma transform blocks, which every candidate sets
            if (plane is 0)
            {
                _maxLumaW = startX + Av1Tables.TxWidth[txSz];
                _maxLumaH = startY + Av1Tables.TxHeight[txSz];
            }

            return;
        }

        PredictTransformBlock(plane, txSz, startX, startY, x, y);
        var workspace = _workspace!;
        var planeBuffer = _frame.GetPlane(plane);
        var samples = planeBuffer.Samples;
        var stride = planeBuffer.Stride;
        var sourcePlane = workspace.GetSource(plane);
        var source = sourcePlane.Samples;
        var sourceStride = sourcePlane.Stride;
        var w = Av1Tables.TxWidth[txSz];
        var h = Av1Tables.TxHeight[txSz];
        if (_estimating)
        {
            if (_capturesCfl)
                CaptureCfl(plane, txSz, startX, startY);

            _estimate += Av1EncoderKernels.SumOfAbsoluteDifferencesAndCopy(source[((startY * sourceStride) + startX)..], sourceStride, samples[((startY * stride) + startX)..], stride, w, h);
            FinishTransformBlock(plane, txSz, startX, startY);
            return;
        }

        if (_dropsCoefficients)
        {
            workspace.EnsureRecords(_recordPosition, 2);
            workspace.Records.Slice(_recordPosition, 2).Clear();
            _recordPosition += 2;
            MeasureTransformBlock(plane, txSz, startX, startY);
            FinishTransformBlock(plane, txSz, startX, startY);
            return;
        }

        var residual = workspace.Residual[..(w * h)];
        Av1EncoderKernels.Subtract(source[((startY * sourceStride) + startX)..], sourceStride, samples[((startY * stride) + startX)..], stride, w, h, residual);

        // The transform type of a luma block is searched; the type of a chroma block follows from its mode, or from the
        // type of the luma block for an inter block
        var count = txSz is Av1Constants.Tx16x64 or Av1Constants.Tx64x16 ? 512 : Math.Min(1024, w * h);
        var coefficients = workspace.Coefficients[..count];
        var lumaTxType = plane is 0 ? SearchTransformType(residual, coefficients, txSz, startX, startY) : Av1Constants.DctDct;

        var knownRate = -1L;
        var planeTxType = plane is 0 ? GetLumaPlaneTxType(txSz, lumaTxType) : ComputeTxType(plane, txSz, startX >> 2, startY >> 2);
        if (_lossless)
        {
            Av1ForwardTransform.ForwardWalshHadamard4x4(residual, coefficients);
        }
        else
        {
            GetQuantizers(plane, out var dcQuantizer, out var acQuantizer);
            var denominator = Av1Reconstruction.GetDequantizationDenominator(txSz);
            Av1ForwardTransform.Forward(residual, coefficients, txSz, planeTxType);

            // The second search of a block compares its luma modes without the optimization, which takes longer than the rest
            // of a candidate: the levels are optimized with the transform types of the best modes. So does the highest effort
            var comparesModes = (_refines || (_decisions.ComparesRoundedLevels && !_isInter && !_hasPaletteColors)) && plane is 0 && !_searchesTransformTypes;
            if (_decisions.OptimizeLevels && !comparesModes)
            {
                // The residual is no longer needed: it holds the levels, which the optimization compares with the coefficients
                var levels = residual[..count];
                Av1Quantizer.Quantize(coefficients, levels, dcQuantizer, acQuantizer, denominator, _bitDepth, _decisions.QuantizerRounding);
                var end = OptimizeLevels(plane, startX, startY, txSz, lumaTxType, planeTxType, coefficients, levels, dcQuantizer, acQuantizer, denominator, out var levelsRate);
                if (_decisions.ThoroughLevelOptimization && end > 0 && ShouldDropCoefficients(plane, startX, startY, txSz, lumaTxType, levelsRate, coefficients, levels, dcQuantizer, acQuantizer, denominator))
                {
                    levels.Clear();
                }
                else if (end > 0)
                {
                    knownRate = levelsRate + GetCoefficientsHeaderRate(plane, startX, startY, txSz, lumaTxType);
                }

                levels.CopyTo(coefficients);
            }
            else
            {
                Av1Quantizer.Quantize(coefficients, coefficients, dcQuantizer, acQuantizer, denominator, _bitDepth, comparesModes ? Av1EncoderDecisions.DefaultQuantizerRounding : _decisions.QuantizerRounding);
            }
        }

        // The record: the levels in scan order, up to the last one that is not zero
        var scan = GetScan(txSz, planeTxType);
        workspace.EnsureRecords(_recordPosition, 2 + count);
        var record = workspace.Records.Slice(_recordPosition, 2 + count);

        // The last level that is not zero, from the end of the scan order (most blocks have no level or a few at its start),
        // then the levels up to it
        var eob = 0;
        if (coefficients.ContainsAnyExcept(0))
        {
            eob = count;
            while (coefficients[scan[eob - 1]] is 0)
            {
                eob--;
            }

            for (var i = 0; i < eob; i++)
            {
                record[2 + i] = coefficients[scan[i]];
            }
        }

        record[0] = lumaTxType;
        record[1] = eob;
        _recordPosition += 2 + eob;
        WriteCoeffs(plane, startX, startY, txSz, lumaTxType, record.Slice(2, eob), eob, knownRate);
        if (eob > 0)
        {
            _hasCoefficients = true;
            if (_lossless)
            {
                // The reconstruction of a lossless transform block is its source: the inverse Walsh-Hadamard transform undoes
                // the forward one exactly, and the coefficients of samples of any bit depth are in the range that the
                // dequantization and the inverse transform do not clamp
                Av1EncoderKernels.Copy4x4(source[((startY * sourceStride) + startX)..], sourceStride, samples[((startY * stride) + startX)..], stride);
            }
            else
            {
                Reconstruct(samples, stride, plane, startX, startY, txSz, eob);
            }
        }

        if (!_lossless)
            MeasureTransformBlock(plane, txSz, startX, startY);

        FinishTransformBlock(plane, txSz, startX, startY);
    }

    // Adds the squared error of the samples of a transform block that are part of the frame
    private void MeasureTransformBlock(int plane, int txSz, int startX, int startY)
    {
        var planeBuffer = _frame.GetPlane(plane);
        var sourcePlane = _workspace!.GetSource(plane);
        var visibleWidth = Math.Max(0, Math.Min(Av1Tables.TxWidth[txSz], planeBuffer.Width - startX));
        var visibleHeight = Math.Max(0, Math.Min(Av1Tables.TxHeight[txSz], planeBuffer.Height - startY));
        if (visibleWidth > 0 && visibleHeight > 0)
            _distortion += Weigh(GetWeight(plane, startX, startY, visibleWidth, visibleHeight), Av1EncoderKernels.SumOfSquaredDifferences(sourcePlane.Samples[((startY * sourcePlane.Stride) + startX)..], sourcePlane.Stride, planeBuffer.Samples[((startY * planeBuffer.Stride) + startX)..], planeBuffer.Stride, visibleWidth, visibleHeight));
    }

    // A squared error with the weight of its samples
    private static long Weigh(int weight, long error) => ((error * weight) + (1 << (Av1DistortionWeights.WeightBits - 1))) >> Av1DistortionWeights.WeightBits;

    // The multiplier of the rate of the levels of a transform block, whose errors are not weighted. An error of a chroma
    // sample weighs more in the RGB pixels than in the squared error of the planes: the chroma levels are lowered with half
    // the multiplier
    private readonly long GetLevelLambda(int plane, int startX, int startY, int txSz)
    {
        var lambda = plane is 0 ? _decisions.Lambda : _decisions.Lambda / 2;
        return (lambda << Av1DistortionWeights.WeightBits) / GetWeight(plane, startX, startY, Av1Tables.TxWidth[txSz], Av1Tables.TxHeight[txSz]);
    }

    // The mean weight of the errors of an area of a plane
    private readonly int GetWeight(int plane, int x, int y, int width, int height)
    {
        var weights = _workspace!.DistortionWeights;
        if (weights.IsEmpty)
            return 1 << Av1DistortionWeights.WeightBits;

        var subX = plane > 0 ? _subX : 0;
        var subY = plane > 0 ? _subY : 0;
        var stride = _workspace.DistortionWeightStride;
        var left = x << subX >> 3;
        var top = y << subY >> 3;
        var right = Math.Min(stride - 1, (((x + width) << subX) - 1) >> 3);
        var bottom = Math.Min((weights.Length / stride) - 1, (((y + height) << subY) - 1) >> 3);
        long sum = 0;
        for (var row = top; row <= bottom; row++)
        {
            foreach (var weight in weights.Slice((row * stride) + left, right - left + 1))
            {
                sum += weight;
            }
        }

        var count = (right - left + 1) * (bottom - top + 1);
        return (int)((sum + (count / 2)) / count);
    }

    // Whether a transform block costs less without any coefficient: the error of its coefficients against their rate
    private bool ShouldDropCoefficients(int plane, int startX, int startY, int txSz, int lumaTxType, long levelsRate, scoped ReadOnlySpan<int> coefficients, scoped ReadOnlySpan<int> levels, int dcQuantizer, int acQuantizer, int denominator)
    {
        var codedRate = levelsRate + GetCoefficientsHeaderRate(plane, startX, startY, txSz, lumaTxType);
        var zeroRate = GetAllZeroRate(plane, startX, startY, txSz, allZero: 1);
        var gain = Av1ForwardTransform.GetSquaredGain(txSz);
        var codedError = Av1Quantizer.GetQuantizationError(coefficients, levels, dcQuantizer, acQuantizer, denominator, _bitDepth);
        long zeroError = 0;
        foreach (var value in coefficients)
            zeroError += (long)value * value;

        var lambda = GetLevelLambda(plane, startX, startY, txSz);
        return ((zeroError - codedError) << 8) / gain << 8 <= ((codedRate - zeroRate) * lambda) >> 10;
    }

    // The transform types in the order they are tried: the search of a block tries the first ones that its transform set
    // holds
    private static ReadOnlySpan<byte> TransformTypeOrder =>
    [
        Av1Constants.DctDct, Av1Constants.AdstAdst, Av1Constants.AdstDct, Av1Constants.DctAdst, Av1Constants.Idtx, Av1Constants.VDct, Av1Constants.HDct,
        Av1Constants.FlipadstDct, Av1Constants.DctFlipadst, Av1Constants.FlipadstFlipadst, Av1Constants.AdstFlipadst, Av1Constants.FlipadstAdst,
        Av1Constants.VAdst, Av1Constants.HAdst, Av1Constants.VFlipadst, Av1Constants.HFlipadst,
    ];

    // The search of the transform type of a luma transform block (the value of intra_tx_type or inter_tx_type): each type
    // is costed with its coefficients and with the error of their quantization, which is measured on the coefficients
    // rather than on the samples that they are transformed back to. The contexts are left as they are found. The modes of
    // a block are compared with a DCT in both directions: the types are only searched for the mode that is kept
    private int SearchTransformType(scoped ReadOnlySpan<int> residual, scoped Span<int> coefficients, int txSz, int startX, int startY)
    {
        var set = GetTxSet(txSz);
        if (!_searchesTransformTypes || _lossless || set is Av1Constants.TxSetDctonly)
            return Av1Constants.DctDct;

        var workspace = _workspace!;
        var x4 = startX >> 2;
        var y4 = startY >> 2;
        var w4 = Av1Tables.TxWidth[txSz] >> 2;
        var h4 = Av1Tables.TxHeight[txSz] >> 2;
        var dcSignContext = GetDcSignContext(_scratch.GetAboveDcContext(0), _scratch.GetLeftDcContext(0), x4, y4, w4, h4, _miCols, _miRows);
        long codedRate = GetAllZeroRate(plane: 0, startX, startY, txSz, allZero: 0);
        long zeroRate = GetAllZeroRate(plane: 0, startX, startY, txSz, allZero: 1);
        GetQuantizers(plane: 0, out var dcQuantizer, out var acQuantizer);
        var denominator = Av1Reconstruction.GetDequantizationDenominator(txSz);
        var gain = Av1ForwardTransform.GetSquaredGain(txSz);
        var inSet = _isInter ? Av1Tables.TxTypeInSetInter : Av1Tables.TxTypeInSetIntra;
        var count = coefficients.Length;

        // The levels of a candidate, in the order of the coefficients then in scan order, after the records of the block
        workspace.EnsureRecords(_recordPosition, 2 * count);
        var best = Av1Constants.DctDct;
        var bestCost = MaxCost;
        var weight = GetWeight(plane: 0, startX, startY, Av1Tables.TxWidth[txSz], Av1Tables.TxHeight[txSz]);
        var tried = 0;
        foreach (var txType in TransformTypeOrder)
        {
            if (inSet[(set * Av1Constants.TxTypes) + txType] is 0)
                continue;

            var levels = workspace.Records.Slice(_recordPosition, count);
            var ordered = workspace.Records.Slice(_recordPosition + count, count);
            Av1ForwardTransform.Forward(residual, coefficients, txSz, txType);
            Av1Quantizer.Quantize(coefficients, levels, dcQuantizer, acQuantizer, denominator, _bitDepth, _decisions.QuantizerRounding);
            var error = Av1Quantizer.GetQuantizationError(coefficients, levels, dcQuantizer, acQuantizer, denominator, _bitDepth);

            // The error alone costs more than another type: the rate does not matter
            var errorCost = Weigh(weight, (error << 8) / gain);
            if (_decisions.GetCost(errorCost, 0) >= bestCost && levels.ContainsAnyExcept(0))
            {
                if (++tried == _decisions.TransformTypeCandidates)
                    break;

                continue;
            }

            var scan = GetScan(txSz, txType);

            // The end of block, from the end of the scan order
            var hasCoefficients = levels.ContainsAnyExcept(0);
            var eob = 0;
            long cost;
            if (hasCoefficients)
            {
                eob = count;
                while (levels[scan[eob - 1]] is 0)
                {
                    eob--;
                }

                for (var i = 0; i < eob; i++)
                {
                    ordered[i] = levels[scan[i]];
                }

                // The largest rate that costs less than the best type, rounded up
                var limit = bestCost is MaxCost ? long.MaxValue : (((bestCost - (errorCost << 8)) << 10) / _decisions.Lambda) + 1;
                cost = _decisions.GetCost(errorCost, codedRate + GetLumaCoefficientsRate(startX, startY, txSz, txType, dcSignContext, scan, ordered[..eob], limit - codedRate));
            }
            else
            {
                cost = _decisions.GetCost(errorCost, zeroRate);
            }

            if (cost < bestCost)
            {
                bestCost = cost;
                best = txType;
            }

            // A block whose coefficients are all quantized to zero by the first type has nothing to gain from another one
            if (eob is 0 || ++tried == _decisions.TransformTypeCandidates)
                break;
        }

        return best;
    }

    // Saves or restores the level and DC contexts above and to the left of a transform block: 4 lines of 16 contexts at most
    private readonly void CopyTransformBlockContexts(Span<byte> snapshot, int plane, int x4, int y4, int w4, int h4, bool save)
    {
        var aboveLevel = _scratch.GetAboveLevelContext(plane).Slice(x4, w4);
        var aboveDc = _scratch.GetAboveDcContext(plane).Slice(x4, w4);
        var leftLevel = _scratch.GetLeftLevelContext(plane);
        var leftDc = _scratch.GetLeftDcContext(plane);
        if (save)
        {
            aboveLevel.CopyTo(snapshot);
            aboveDc.CopyTo(snapshot[16..]);
        }
        else
        {
            snapshot[..w4].CopyTo(aboveLevel);
            snapshot.Slice(16, w4).CopyTo(aboveDc);
        }

        for (var i = 0; i < h4; i++)
        {
            var index = (y4 + i) & 31;
            if (save)
            {
                snapshot[32 + i] = leftLevel[index];
                snapshot[48 + i] = leftDc[index];
            }
            else
            {
                leftLevel[index] = snapshot[32 + i];
                leftDc[index] = snapshot[48 + i];
            }
        }
    }

    // The counterpart of section 5.11.35 "Transform block syntax" for a recorded block: writes the coefficients
    private void ReplayTransformBlock(int plane, int baseX, int baseY, int txSz, int x, int y)
    {
        var startX = baseX + (4 * x);
        var startY = baseY + (4 * y);
        if (!IsTransformBlockInFrame(plane, startX, startY))
            return;

        if (!_skip)
        {
            var records = _workspace!.Records;
            var position = _transformBlockCursor[plane];
            var eob = records[position + 1];
            WriteCoeffs(plane, startX, startY, txSz, records[position], records.Slice(position + 2, eob), eob);
            _transformBlockCursor[plane] = position + 2 + eob;
        }

        FinishTransformBlock(plane, txSz, startX, startY);
    }

    // Saves or restores the contexts that the blocks of a region overwrite: the level and DC contexts above and to the left
    // of the transform blocks, and the flags of the blocks that the intra prediction may read. The region is bw4 x bh4
    // blocks of 4x4 luma samples at (r, c); the chroma blocks that share a 4x4 chroma block with it are included. The
    // reference frames of the blocks of the region are not saved: no block of the region is written when its search starts.
    // A frame that may have palettes also saves the palettes above and to the left of the region
    private readonly void CopyContexts(Span<byte> snapshot, int r, int c, int bw4, int bh4, bool save)
    {
        if (!save && !_refFrames.IsEmpty)
        {
            // A decoder builds the motion vector stack of a block from the blocks that are decoded before it: the blocks of
            // the region are not written any more
            var width = Math.Min(bw4, _miCols - c);
            var height = Math.Min(bh4, _miRows - r);
            for (var y = 0; y < height; y++)
            {
                _refFrames.Slice(MiIndex(r + y, c) * 2, width * 2).Fill(Av1FrameState.RefFrameNotWritten);
            }
        }

        var position = 0;
        for (var plane = 0; plane < _planeCount; plane++)
        {
            var subX = plane > 0 ? _subX : 0;
            var subY = plane > 0 ? _subY : 0;
            var x0 = c >> subX;
            var nx = ((c + bw4 + subX) >> subX) - x0;
            var y0 = r >> subY;
            var ny = ((r + bh4 + subY) >> subY) - y0;
            Copy(_scratch.GetAboveLevelContext(plane).Slice(x0, nx), snapshot.Slice(position, nx), save);
            position += nx;
            Copy(_scratch.GetAboveDcContext(plane).Slice(x0, nx), snapshot.Slice(position, nx), save);
            position += nx;
            var leftLevel = _scratch.GetLeftLevelContext(plane);
            var leftDc = _scratch.GetLeftDcContext(plane);
            var blockDecoded = _scratch.GetBlockDecoded(plane);
            var flagRow = (r & _sbMask) >> subY;
            var flagColumn = (c & _sbMask) >> subX;
            for (var i = 0; i < ny; i++)
            {
                var index = (y0 + i) & 31;
                if (save)
                {
                    snapshot[position] = leftLevel[index];
                    snapshot[position + 1] = leftDc[index];
                }
                else
                {
                    leftLevel[index] = snapshot[position];
                    leftDc[index] = snapshot[position + 1];
                }

                position += 2;
                Copy(blockDecoded.Slice(BlockDecodedIndex(flagRow + i, flagColumn), nx), snapshot.Slice(position, nx), save);
                position += nx;
            }
        }

        if (_header.AllowScreenContentTools)
        {
            // The palettes of the blocks above and to the left, which predict the colors of the palette of a block
            var width = Math.Min(bw4, _miCols - c) * Av1Constants.PaletteColors;
            var height = bh4 * Av1Constants.PaletteColors;
            var abovePlaneLength = Av1Constants.PaletteColors * (_miCols + Av1TileScratch.AboveContextMargin);
            for (var plane = 0; plane < 2; plane++)
            {
                CopyColors(_scratch.AbovePaletteColors.Slice((plane * abovePlaneLength) + (c * Av1Constants.PaletteColors), width), snapshot.Slice(position, width * sizeof(ushort)), save);
                position += width * sizeof(ushort);
                CopyColors(_scratch.GetLeftPaletteColors(plane).Slice((r & 31) * Av1Constants.PaletteColors, height), snapshot.Slice(position, height * sizeof(ushort)), save);
                position += height * sizeof(ushort);
            }
        }

        static void CopyColors(Span<ushort> state, Span<byte> saved, bool save)
        {
            for (var i = 0; i < state.Length; i++)
            {
                if (save)
                {
                    saved[2 * i] = (byte)state[i];
                    saved[(2 * i) + 1] = (byte)(state[i] >> 8);
                }
                else
                {
                    state[i] = (ushort)(saved[2 * i] | (saved[(2 * i) + 1] << 8));
                }
            }
        }

        static void Copy(Span<byte> state, Span<byte> saved, bool save)
        {
            if (save)
            {
                state.CopyTo(saved);
            }
            else
            {
                saved.CopyTo(state);
            }
        }
    }

    // Saves or restores the reconstructed samples of a region, for the planes of planeMask: each plane has a third of the
    // snapshot
    private readonly void CopyPixels(Span<ushort> snapshot, int r, int c, int bw4, int bh4, int planeMask, bool save)
    {
        var planeLength = snapshot.Length / 3;
        for (var plane = 0; plane < _planeCount; plane++)
        {
            if (((planeMask >> plane) & 1) is 0)
                continue;

            var subX = plane > 0 ? _subX : 0;
            var subY = plane > 0 ? _subY : 0;
            var x0 = (c >> subX) * Av1Constants.MiSize;
            var width = (((c + bw4 + subX) >> subX) * Av1Constants.MiSize) - x0;
            var y0 = (r >> subY) * Av1Constants.MiSize;
            var height = (((r + bh4 + subY) >> subY) * Av1Constants.MiSize) - y0;
            var planeBuffer = _frame.GetPlane(plane);
            var samples = planeBuffer.Samples;
            var stride = planeBuffer.Stride;
            var saved = snapshot.Slice(plane * planeLength, planeLength);
            for (var i = 0; i < height; i++)
            {
                var row = samples.Slice(((y0 + i) * stride) + x0, width);
                var savedRow = saved.Slice(i * width, width);
                if (save)
                {
                    row.CopyTo(savedRow);
                }
                else
                {
                    savedRow.CopyTo(row);
                }
            }
        }
    }
}
