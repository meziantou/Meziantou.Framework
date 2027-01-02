using System.Diagnostics;
using System.Numerics;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>
/// The search of intra block copy (<c>use_intrabc</c>, AV1 specification, sections 5.11.7 and 7.11.3.2): a block of an
/// intra frame that is predicted from a part of the frame that is already coded, at a whole number of samples.
/// </content>
/// <remarks>
/// <para>
/// The blocks of 8x8 luma samples (4x4 in a lossless still picture) that a block may copy are in a table of the workspace,
/// by the hash of their samples: every position of the superblocks that are at least five superblocks of 64x64 samples behind the one being coded, in
/// the order of the tile, which is the delay that <see cref="IsMvValid"/> requires. Flat blocks are left out: an intra
/// mode predicts them, and they would make long lists.
/// </para>
/// <para>
/// A block looks up its first cell that is not flat, and keeps the positions at which the whole block is the same in
/// every plane, among the ones a decoder accepts. The one whose motion vector is the closest to the predicted one is
/// encoded like an inter block, and compared with the intra modes.
/// </para>
/// <para>
/// The search compares samples of the source, which are the coded samples of a lossless frame. A block that has no identical
/// block is also searched as a copy of the most similar one that shares a cell with it, and codes the difference, in a
/// lossy frame and in a lossless still picture. The blocks that are smaller than 8x8 samples have a second table in a lossy
/// frame, of the blocks of 4x4 samples. A lossless still picture has a single table, of these blocks, for every block.
/// </para>
/// <para>
/// The table is filled and looked up before the first block of a tile begins, which is what sets <c>_lossless</c>: the
/// search reads the header, whose value is the one of every block that the encoder writes.
/// </para>
/// </remarks>
internal ref partial struct Av1TileCoder
{
    private const int BlockCopyCell = 8;
    private const int SmallBlockCopyCell = 4;

    // The positions that are examined for a block of a lossless frame, and the matches among which the cheapest one is kept
    private const int MaxBlockCopyProbes = 256;
    private const int MaxBlockCopyMatches = 8;

    // The matches of a block of a lossy frame, whose positions are limited by Av1EncoderDecisions.BlockCopyProbes
    private const int MaxLossyBlockCopyMatches = 64;

    // The largest block of a lossless frame that may be a copy of a similar one: what differs in a larger one costs more than
    // the vectors of its parts
    private const int MaxLosslessSimilarSamples = 16 * 16;

    // Adds the blocks of the superblocks that the superblock at (r, c) may copy and that are not in the table yet
    private readonly void AddBlockCopySources(int r, int c)
    {
        var workspace = _workspace!;
        var perRow = ((_miColEnd - _miColStart - 1) >> 4) + 1;
        // A superblock of 128x128 samples is two columns of 64 samples, which the delay is counted with: the blocks of its
        // right half could copy one more column than the ones of its left half, which the table leaves out
        var sbHeightLog2 = _sequence.Use128x128Superblock ? 7 : 6;
        var active = (((r - _miRowStart) >> (sbHeightLog2 - Av1Constants.MiSizeLog2)) * perRow) + ((c - _miColStart) >> 4);
        var limit = active - Av1Constants.IntrabcDelaySb64;
        var plane = workspace.GetSource(0);
        var tileLeft = _miColStart * Av1Constants.MiSize;
        var tileTop = _miRowStart * Av1Constants.MiSize;
        var tileRight = Math.Min(_miColEnd * Av1Constants.MiSize, plane.Width);
        var tileBottom = Math.Min(_miRowEnd * Av1Constants.MiSize, plane.Height);
        for (var superblock = workspace.BlockCopySuperblocks; superblock < limit; superblock++)
        {
            var left = tileLeft + ((superblock % perRow) << 6);
            var top = tileTop + ((superblock / perRow) << sbHeightLog2);
            var right = Math.Min(left + 64, tileRight);
            var bottom = Math.Min(top + (1 << sbHeightLog2), tileBottom);
            AddCells(plane, _decisions.BlockCopyCell, tileLeft, tileTop, left, top, right, bottom, workspace.BlockCopyHeads, workspace.BlockCopyNext);
            if (!_header.CodedLossless)
                AddCells(plane, SmallBlockCopyCell, tileLeft, tileTop, left, top, right, bottom, workspace.SmallBlockCopyHeads, workspace.SmallBlockCopyNext);
        }

        workspace.BlockCopySuperblocks = Math.Max(workspace.BlockCopySuperblocks, limit);
    }

    // Adds the cells whose last sample is in an area of the tile: the ones that are whole when the area is coded
    private static void AddCells(Av1Plane plane, int cell, int tileLeft, int tileTop, int left, int top, int right, int bottom, Span<int> heads, Span<int> next)
    {
        var samples = plane.Samples;
        var stride = plane.Stride;
        for (var y = Math.Max(tileTop, top - (cell - 1)); y <= bottom - cell; y++)
        {
            var x = Math.Max(tileLeft, left - (cell - 1));
            if (Vector128.IsHardwareAccelerated)
            {
                // The hashes of eight positions at once: the ones of TryGetBlockCopyHash
                for (; x + cell + 7 <= right; x += 8)
                {
                    GetBlockCopyHashes(samples[((y * stride) + x)..], stride, cell, out var hashes1, out var hashes2, out var flat);
                    for (var i = 0; i < 8; i++)
                    {
                        if (flat.GetElement(i) is not 0)
                            continue;

                        var hash = (int)(i < 4 ? hashes1.GetElement(i) : hashes2.GetElement(i - 4));
                        var position = (y * plane.Width) + x + i;
                        next[position] = heads[hash];
                        heads[hash] = position;
                    }
                }
            }

            for (; x <= right - cell; x++)
            {
                if (!TryGetBlockCopyHash(samples, stride, x, y, cell, out var hash))
                    continue;

                var position = (y * plane.Width) + x;
                next[position] = heads[hash];
                heads[hash] = position;
            }
        }
    }

    // The hashes of the cells at eight positions of a row, and whether each cell has one value
    internal static void GetBlockCopyHashes(ReadOnlySpan<ushort> samples, int stride, int cell, out Vector128<uint> hashes1, out Vector128<uint> hashes2, out Vector128<ushort> flat)
    {
        var first = Vector128.Create(samples);
        var different = Vector128<ushort>.Zero;
        var value1 = Vector128.Create(2166136261u);
        var value2 = value1;
        var prime = Vector128.Create(16777619u);
        for (var i = 0; i < cell; i++)
        {
            var row = samples.Slice(i * stride, cell + 7);
            for (var j = 0; j < cell; j++)
            {
                var values = Vector128.Create(row.Slice(j, Vector128<ushort>.Count));
                different |= values ^ first;
                var (lower, upper) = Vector128.Widen(values);
                value1 = (value1 ^ lower) * prime;
                value2 = (value2 ^ upper) * prime;
            }
        }

        var mask = Vector128.Create((uint)(Av1EncoderWorkspace.BlockCopyBuckets - 1));
        hashes1 = (value1 ^ (value1 >>> 16)) & mask;
        hashes2 = (value2 ^ (value2 >>> 16)) & mask;
        flat = Vector128.Equals(different, Vector128<ushort>.Zero);
    }

    // The hash of a square cell of luma samples; false for a cell of one value
    internal static bool TryGetBlockCopyHash(ReadOnlySpan<ushort> samples, int stride, int x, int y, int cell, out int hash)
    {
        var first = samples[(y * stride) + x];
        var isFlat = true;
        var value = 2166136261u;
        for (var i = 0; i < cell; i++)
        {
            foreach (var sample in samples.Slice(((y + i) * stride) + x, cell))
            {
                isFlat &= sample == first;
                value = (value ^ sample) * 16777619u;
            }
        }

        hash = (int)((value ^ (value >> 16)) & (Av1EncoderWorkspace.BlockCopyBuckets - 1));
        return !isFlat;
    }

    // The search of the block as a copy of a part of the frame: the block is encoded with the best motion vector, if any
    private void SearchBlockCopy(ref InterSearch search)
    {
        var bw = search.Bw4 * Av1Constants.MiSize;
        var bh = search.Bh4 * Av1Constants.MiSize;
        var cell = bw < BlockCopyCell || bh < BlockCopyCell ? SmallBlockCopyCell : _decisions.BlockCopyCell;
        if (_header.CodedLossless && cell < _decisions.BlockCopyCell)
            return;

        // The motion vector that the stack of the block predicts: the cheapest one to code
        SetCopyBlockDefaults();
        FindMvStack(isCompound: false);
        SetIntrabcPredMv();
        var mvRow = 0;
        var mvCol = 0;
        var isFound = cell == _decisions.BlockCopyCell && FindBlockCopy(bw, bh, _predMv[0], _predMv[1], out mvRow, out mvCol);
        var searchesSimilarBlocks = !_header.CodedLossless || (_decisions.WidensLosslessSearch && bw * bh <= MaxLosslessSimilarSamples);
        if (!isFound && (!searchesSimilarBlocks || !FindSimilarBlock(bw, bh, _predMv[0], _predMv[1], cell, out mvRow, out mvCol)))
            return;

        var triedCount = 0;
        TryInterMode(ref search, Av1Constants.DcPred, refMvIdx: 0, mvRow, mvCol, tried: default, ref triedCount);
    }

    // Looks for the part of the frame that a decoder lets the block copy, that shares a cell with the block, and whose
    // samples are the closest to the ones of the block, once the bits of the motion vector are counted as an error
    private bool FindSimilarBlock(int bw, int bh, int predRow, int predCol, int cell, out int mvRow, out int mvCol)
    {
        mvRow = 0;
        mvCol = 0;
        var workspace = _workspace!;
        var plane = workspace.GetSource(0);
        var x0 = _miCol * Av1Constants.MiSize;
        var y0 = _miRow * Av1Constants.MiSize;
        if (x0 + bw > plane.Width || y0 + bh > plane.Height)
            return false;

        var bestError = long.MaxValue;
        var bestDistance = int.MaxValue;
        if (TrySetPredictedCopy(bw, bh, predRow, predCol, out var predX, out var predY))
        {
            bestError = GetCopyError(x0, y0, predX, predY, bw, bh, limit: long.MaxValue) + GetCopyVectorCost(0, 0);
            bestDistance = 0;
            (mvRow, mvCol) = (predRow, predCol);
        }

        var heads = cell == _decisions.BlockCopyCell ? workspace.BlockCopyHeads : workspace.SmallBlockCopyHeads;
        var next = cell == _decisions.BlockCopyCell ? workspace.BlockCopyNext : workspace.SmallBlockCopyNext;
        for (var cellY = 0; cellY < bh; cellY += cell)
        {
            for (var cellX = 0; cellX < bw; cellX += cell)
            {
                if (!TryGetBlockCopyHash(plane.Samples, plane.Stride, x0 + cellX, y0 + cellY, cell, out var hash))
                    continue;

                var probes = 0;
                for (var position = heads[hash]; position >= 0 && probes < _decisions.BlockCopyProbes; position = next[position])
                {
                    probes++;
                    var sourceX = (position % plane.Width) - cellX;
                    var sourceY = (position / plane.Width) - cellY;
                    if (!TrySetCopy(x0, y0, sourceX, sourceY, bw, bh))
                        continue;

                    var vectorCost = GetCopyVectorCost(_mv[0] - predRow, _mv[1] - predCol);
                    if (vectorCost >= bestError)
                        continue;

                    var error = GetCopyError(x0, y0, sourceX, sourceY, bw, bh, bestError - vectorCost) + vectorCost;
                    var distance = Math.Abs(_mv[0] - predRow) + Math.Abs(_mv[1] - predCol);
                    if (error < bestError || (error == bestError && distance < bestDistance))
                        (bestError, bestDistance, mvRow, mvCol) = (error, distance, _mv[0], _mv[1]);
                }
            }
        }

        return bestError < long.MaxValue;
    }

    // The squared error that the bits of a motion vector are worth, from its difference with the predicted one in units of 1/8
    // of a sample: a bit for the joint type, then the class of each component and the bits of its position in the class
    private readonly long GetCopyVectorCost(int rowDifference, int columnDifference)
    {
        var bits = 1 + GetComponentBits(rowDifference) + GetComponentBits(columnDifference);
        return (bits * _decisions.Lambda) >> 10;

        static int GetComponentBits(int difference)
        {
            var samples = Math.Abs(difference) >> 3;
            return samples is 0 ? 0 : 2 + (2 * BitOperations.Log2((uint)samples));
        }
    }

    // Sets the motion vector that copies a part of the frame to the block; false when a decoder does not accept it
    private bool TrySetCopy(int x0, int y0, int sourceX, int sourceY, int bw, int bh)
    {
        var plane = _workspace!.GetSource(0);
        if (sourceX < 0 || sourceY < 0 || sourceX + bw > plane.Width || sourceY + bh > plane.Height)
            return false;

        _mv[0] = (sourceY - y0) * 8;
        _mv[1] = (sourceX - x0) * 8;
        return IsMvValid(isCompound: false);
    }

    // Sets the predicted motion vector, which costs the least, when it is the one of a copy
    private bool TrySetPredictedCopy(int bw, int bh, int predRow, int predCol, out int sourceX, out int sourceY)
    {
        var x0 = _miCol * Av1Constants.MiSize;
        var y0 = _miRow * Av1Constants.MiSize;
        sourceX = x0 + (predCol >> 3);
        sourceY = y0 + (predRow >> 3);
        return (predRow | predCol) is not 0 && ((predRow | predCol) & 7) is 0 && TrySetCopy(x0, y0, sourceX, sourceY, bw, bh);
    }

    // The squared error of a copy of the samples of the frame to encode, in every plane. An error above the limit is not
    // computed to its end. The chroma samples of a subsampled plane are the ones of the nearest whole sample
    private readonly long GetCopyError(int x0, int y0, int sourceX, int sourceY, int bw, int bh, long limit)
    {
        long error = 0;
        for (var plane = 0; plane < 1 + (_hasChroma ? 2 : 0) && error <= limit; plane++)
        {
            var subX = plane > 0 ? _subX : 0;
            var subY = plane > 0 ? _subY : 0;
            var buffer = _workspace!.GetSource(plane);
            var samples = buffer.Samples;
            var stride = buffer.Stride;
            var width = bw >> subX;
            for (var y = 0; y < bh >> subY && error <= limit; y++)
            {
                var block = samples.Slice((((y0 >> subY) + y) * stride) + (x0 >> subX), width);
                var source = samples.Slice((((sourceY >> subY) + y) * stride) + (sourceX >> subX), width);
                error += Av1EncoderKernels.SumOfSquaredDifferences(block, source);
            }
        }

        return error;
    }

    // What the cells of a block are: none of them is a copy, some are, most are (three quarters of the ones that are not
    // flat), or the block as a whole is a copy
    private enum BlockCopyState
    {
        None,
        Some,
        Most,
        Whole,
    }

    // Looks up each cell of 8x8 samples of the superblock at (r, c): the search of a partition then knows which blocks
    // are worth splitting down to the cells that are copies
    private void FindBlockCopyCells(int r, int c, int sbSize4)
    {
        var cells = _workspace!.BlockCopyCells;
        cells.Clear();
        var plane = _workspace.GetSource(0);
        var (miRow, miCol, miSize, hasChroma, mv) = (_miRow, _miCol, _miSize, _hasChroma, _mv);
        var useIntrabc = _useIntrabc;
        _miSize = Av1Constants.Block8x8;
        _hasChroma = _sequence.PlaneCount > 1;
        _useIntrabc = true;
        for (var row = 0; row < sbSize4; row += 2)
        {
            for (var col = 0; col < sbSize4; col += 2)
            {
                _miRow = r + row;
                _miCol = c + col;
                var x = _miCol * Av1Constants.MiSize;
                var y = _miRow * Av1Constants.MiSize;
                if (x + BlockCopyCell > plane.Width || y + BlockCopyCell > plane.Height || !TryGetBlockCopyHash(plane.Samples, plane.Stride, x, y, BlockCopyCell, out _))
                    continue;

                cells[((row >> 1) * 16) + (col >> 1)] = (byte)(FindBlockCopy(BlockCopyCell, BlockCopyCell, predRow: 0, predCol: 0, out _, out _) ? 2 : 1);
            }
        }

        (_miRow, _miCol, _miSize, _hasChroma, _mv) = (miRow, miCol, miSize, hasChroma, mv);
        _useIntrabc = useIntrabc;
    }

    // What the cells of the block of bSize at (r, c) are, from the cells of its superblock
    private BlockCopyState GetBlockCopyState(int r, int c, int bSize)
    {
        var cells = _workspace!.BlockCopyCells;
        var bw4 = Av1Tables.Num4x4BlocksWide[bSize];
        var bh4 = Av1Tables.Num4x4BlocksHigh[bSize];
        var count = 0;
        var copies = 0;
        for (var row = (r & _sbMask) >> 1; row < ((r & _sbMask) + bh4) >> 1; row++)
        {
            foreach (var cell in cells.Slice((row * 16) + ((c & _sbMask) >> 1), bw4 >> 1))
            {
                count += cell is 0 ? 0 : 1;
                copies += cell is 2 ? 1 : 0;
            }
        }

        if (copies is 0)
            return BlockCopyState.None;

        if (copies < count)
            return copies * 4 >= count * 3 ? BlockCopyState.Most : BlockCopyState.Some;

        // Every cell is a copy: the block is one when the same part of the frame has them all
        var (miRow, miCol, miSize, hasChroma, mv) = (_miRow, _miCol, _miSize, _hasChroma, _mv);
        var useIntrabc = _useIntrabc;
        (_miRow, _miCol, _miSize) = (r, c, bSize);
        _hasChroma = _sequence.PlaneCount > 1;
        _useIntrabc = true;
        var isWhole = FindBlockCopy(bw4 * Av1Constants.MiSize, bh4 * Av1Constants.MiSize, predRow: 0, predCol: 0, out _, out _);
        (_miRow, _miCol, _miSize, _hasChroma, _mv) = (miRow, miCol, miSize, hasChroma, mv);
        _useIntrabc = useIntrabc;
        return isWhole ? BlockCopyState.Whole : BlockCopyState.Most;
    }

    // Looks for a part of the frame that a decoder lets the block copy and that is the block, in every plane
    private bool FindBlockCopy(int bw, int bh, int predRow, int predCol, out int mvRow, out int mvCol)
    {
        mvRow = 0;
        mvCol = 0;
        var workspace = _workspace!;
        var plane = workspace.GetSource(0);
        var x0 = _miCol * Av1Constants.MiSize;
        var y0 = _miRow * Av1Constants.MiSize;
        if (x0 + bw > plane.Width || y0 + bh > plane.Height)
            return false;

        // The first cell of the block that is in the table
        var samples = plane.Samples;
        var stride = plane.Stride;
        var cell = _decisions.BlockCopyCell;
        var hash = 0;
        var cellX = -1;
        var cellY = 0;
        for (var y = 0; y < bh && cellX < 0; y += cell)
        {
            for (var x = 0; x < bw; x += cell)
            {
                if (TryGetBlockCopyHash(samples, stride, x0 + x, y0 + y, cell, out hash))
                {
                    (cellX, cellY) = (x, y);
                    break;
                }
            }
        }

        if (cellX < 0)
            return false;

        if (!_header.CodedLossless && TrySetPredictedCopy(bw, bh, predRow, predCol, out var predX, out var predY) && IsSameBlock(x0, y0, predX, predY, bw, bh))
        {
            (mvRow, mvCol) = (predRow, predCol);
            return true;
        }

        var next = workspace.BlockCopyNext;
        var best = long.MaxValue;
        var matches = 0;
        var maxMatches = _header.CodedLossless ? MaxBlockCopyMatches : MaxLossyBlockCopyMatches;
        var maxProbes = _header.CodedLossless ? MaxBlockCopyProbes : 4 * _decisions.BlockCopyProbes;
        var probes = 0;
        for (var position = workspace.BlockCopyHeads[hash]; position >= 0 && probes < maxProbes && matches < maxMatches; position = next[position])
        {
            probes++;
            var sourceX = (position % plane.Width) - cellX;
            var sourceY = (position / plane.Width) - cellY;
            if (!TrySetCopy(x0, y0, sourceX, sourceY, bw, bh) || !IsSameBlock(x0, y0, sourceX, sourceY, bw, bh))
                continue;

            matches++;
            var distance = (long)Math.Abs(_mv[0] - predRow) + Math.Abs(_mv[1] - predCol);
            if (distance < best)
                (best, mvRow, mvCol) = (distance, _mv[0], _mv[1]);
        }

        return matches > 0;
    }

    // Whether the samples of two blocks of the frame to encode are the same in every plane. The chroma samples of a
    // subsampled plane are only copied at whole samples when the luma samples move by an even number of them
    private readonly bool IsSameBlock(int x0, int y0, int sourceX, int sourceY, int bw, int bh)
    {
        var workspace = _workspace!;
        for (var plane = 0; plane < 1 + (_hasChroma ? 2 : 0); plane++)
        {
            var subX = plane > 0 ? _subX : 0;
            var subY = plane > 0 ? _subY : 0;
            if ((((sourceX - x0) & subX) | ((sourceY - y0) & subY)) is not 0)
                return false;

            var buffer = workspace.GetSource(plane);
            var samples = buffer.Samples;
            var stride = buffer.Stride;
            var width = bw >> subX;
            for (var y = 0; y < bh >> subY; y++)
            {
                var block = samples.Slice((((y0 >> subY) + y) * stride) + (x0 >> subX), width);
                var source = samples.Slice((((sourceY >> subY) + y) * stride) + (sourceX >> subX), width);
                if (!block.SequenceEqual(source))
                    return false;
            }
        }

        return true;
    }
}
