using System.Diagnostics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Chooses the strengths of the constrained directional enhancement filter (AV1 specification, section 7.15) of each
/// 64x64 block of a frame: up to 8 pairs of strengths, one for the luma plane and one for the chroma planes, are in the
/// header, and each block that is not skipped codes the index of its pairs (section 5.11.56).
/// </summary>
/// <remarks>
/// The frame is filtered once with every strength, which gives the squared error of every block for every strength. The
/// pairs are then chosen from these errors alone: the pair that lowers the total error the most is added to the ones that
/// are already chosen, then each pair is chosen again given the other ones. The number of pairs is the one whose error and
/// bits cost the least.
/// </remarks>
internal static class Av1CdefSearch
{
    /// <summary>The number of strengths of a plane: 16 primary strengths and 4 secondary strengths.</summary>
    private const int StrengthCount = 16 * 4;

    private const int MaxPairs = 8;

    // The bits of a pair of strengths in the header, in units of 1/256 bit
    private const long PairRate = 12 << 8;

    private static ReadOnlySpan<byte> SecondaryStrengths => [0, 1, 2, 4];

    /// <summary>Chooses the strengths of <paramref name="frame"/>, which is deblocked and saved in the workspace, and the index of each block.</summary>
    /// <param name="scope">The allocation scope of the operation.</param>
    /// <param name="postFilter">The filters of the decoder.</param>
    /// <param name="frame">The deblocked frame; its header receives the strengths.</param>
    /// <param name="state">The block-level state of the frame, whose <see cref="Av1FrameState.CdefIdx"/> receives the indexes.</param>
    /// <param name="workspace">The source planes, and the saved deblocked planes.</param>
    /// <param name="decisions">The cost of a rate against a distortion.</param>
    /// <param name="cancellationToken">The cancellation token of the operation.</param>
    /// <exception cref="ImageResourceLimitException">The working buffers exceed the live-allocation limit.</exception>
    public static void Run(AllocationScope scope, Av1PostFilter postFilter, Av1FrameBuffer frame, Av1FrameState state, Av1EncoderWorkspace workspace, in Av1EncoderDecisions decisions, CancellationToken cancellationToken)
    {
        var header = frame.Header;
        var indexes = state.CdefIdx;
        using var groupBuffer = Av1PooledArray<int>.Rent(scope, indexes.Length, clear: false);
        var groups = groupBuffer.Span[..indexes.Length];
        var groupCount = GetGroups(header, state, groups);
        header.CdefBits = 0;
        if (groupCount is 0)
        {
            header.CdefYPriStrength[0] = header.CdefUvPriStrength[0] = header.CdefYSecStrength[0] = header.CdefUvSecStrength[0] = 0;
            return;
        }

        // The error of each group of blocks: for each luma strength, then for each chroma strength
        using var errorBuffer = Av1PooledArray<long>.Rent(scope, (long)groupCount * StrengthCount * 2, clear: true);
        var errors = errorBuffer.Span[..(groupCount * StrengthCount * 2)];
        for (var strength = 0; strength < StrengthCount; strength++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            header.CdefYPriStrength[0] = header.CdefUvPriStrength[0] = (byte)(strength >> 2);
            header.CdefYSecStrength[0] = header.CdefUvSecStrength[0] = SecondaryStrengths[strength & 3];
            if (strength is not 0)
                postFilter.Apply(scope, frame, state, Av1InLoopFilters.Cdef, cancellationToken);

            Measure(frame, state, workspace, groups, errors, strength);
            if (strength is not 0)
                Av1FilterSearch.Restore(frame, workspace);
        }

        Span<int> pairs = stackalloc int[MaxPairs];
        Span<int> bestPairs = stackalloc int[MaxPairs];
        using var otherBuffer = Av1PooledArray<long>.Rent(scope, groupCount, clear: false);
        var others = otherBuffer.Span[..groupCount];
        var bestCost = long.MaxValue;
        var bestBits = 0;
        var count = 0;
        for (var bits = 0; bits <= 3; bits++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (; count < (1 << bits); count++)
            {
                GetLowestErrors(errors, pairs[..count], skipped: -1, others);
                pairs[count] = FindPair(errors, others, scope);
            }

            var total = GetTotalError(errors, pairs[..count]);
            for (var pass = 0; pass < 4 && count > 1; pass++)
            {
                for (var i = 0; i < count; i++)
                {
                    GetLowestErrors(errors, pairs[..count], skipped: i, others);
                    pairs[i] = FindPair(errors, others, scope);
                }

                var next = GetTotalError(errors, pairs[..count]);
                if (next >= total)
                    break;

                total = next;
            }

            var cost = decisions.GetCost(total, ((long)groupCount * bits * 256) + (count * PairRate));
            if (cost < bestCost)
            {
                bestCost = cost;
                bestBits = bits;
                pairs[..count].CopyTo(bestPairs);
            }
        }

        header.CdefBits = bestBits;
        for (var i = 0; i < (1 << bestBits); i++)
        {
            var luma = bestPairs[i] / StrengthCount;
            var chroma = bestPairs[i] % StrengthCount;
            header.CdefYPriStrength[i] = (byte)(luma >> 2);
            header.CdefYSecStrength[i] = SecondaryStrengths[luma & 3];
            header.CdefUvPriStrength[i] = (byte)(chroma >> 2);
            header.CdefUvSecStrength[i] = SecondaryStrengths[chroma & 3];
        }

        for (var i = 0; i < indexes.Length; i++)
        {
            if (groups[i] >= 0)
                indexes[i] = (sbyte)GetBestPair(errors.Slice(groups[i] * StrengthCount * 2, StrengthCount * 2), bestPairs[..(1 << bestBits)]);
        }
    }

    // The blocks that share an index: a block of 128 samples codes one index for all its 64x64 blocks. The group of a block
    // without index is -1
    private static int GetGroups(Av1FrameHeader header, Av1FrameState state, Span<int> groups)
    {
        var cols = state.CdefCols;
        var sizes = state.MiSizes;
        var indexes = state.CdefIdx;
        var count = 0;
        for (var i = 0; i < groups.Length; i++)
        {
            if (indexes[i] is -1)
            {
                groups[i] = -1;
                continue;
            }

            var row = i / cols;
            var col = i % cols;
            var size = sizes[((row << 4) * header.MiCols) + (col << 4)];
            var firstRow = Av1Tables.Num4x4BlocksHigh[size] > 16 ? row & ~1 : row;
            var firstCol = Av1Tables.Num4x4BlocksWide[size] > 16 ? col & ~1 : col;
            var first = (firstRow * cols) + firstCol;
            groups[i] = first == i ? count++ : groups[first];
            Debug.Assert(groups[i] >= 0);
        }

        return count;
    }

    private static void Measure(Av1FrameBuffer frame, Av1FrameState state, Av1EncoderWorkspace workspace, ReadOnlySpan<int> groups, Span<long> errors, int strength)
    {
        var cols = state.CdefCols;
        for (var plane = 0; plane < frame.PlaneCount; plane++)
        {
            var reconstructed = frame.GetPlane(plane);
            var source = workspace.GetSource(plane);
            var offset = strength + (plane > 0 ? StrengthCount : 0);
            var shiftX = 6 - (plane > 0 ? frame.Sequence.SubsamplingX : 0);
            var shiftY = 6 - (plane > 0 ? frame.Sequence.SubsamplingY : 0);
            for (var y = 0; y < reconstructed.Height; y++)
            {
                var expected = source.GetRow(y);
                var actual = reconstructed.GetRow(y);
                var rowGroups = groups.Slice((y >> shiftY) * cols, cols);
                for (var x = 0; x < actual.Length; x += 1 << shiftX)
                {
                    var group = rowGroups[x >> shiftX];
                    if (group >= 0)
                    {
                        var width = Math.Min(1 << shiftX, actual.Length - x);
                        errors[(group * StrengthCount * 2) + offset] += Av1EncoderKernels.SumOfSquaredDifferences(expected.Slice(x, width), actual.Slice(x, width));
                    }
                }
            }
        }
    }

    private static long GetPairError(ReadOnlySpan<long> errors, int pair) => errors[pair / StrengthCount] + errors[StrengthCount + (pair % StrengthCount)];

    private static int GetBestPair(ReadOnlySpan<long> errors, ReadOnlySpan<int> pairs)
    {
        var best = 0;
        for (var i = 1; i < pairs.Length; i++)
        {
            if (GetPairError(errors, pairs[i]) < GetPairError(errors, pairs[best]))
                best = i;
        }

        return best;
    }

    private static long GetTotalError(ReadOnlySpan<long> errors, ReadOnlySpan<int> pairs)
    {
        long total = 0;
        for (; !errors.IsEmpty; errors = errors[(StrengthCount * 2)..])
        {
            total += GetPairError(errors, pairs[GetBestPair(errors, pairs)]);
        }

        return total;
    }

    // The error of each group with the best of the pairs, except the skipped one
    private static void GetLowestErrors(ReadOnlySpan<long> errors, ReadOnlySpan<int> pairs, int skipped, Span<long> lowest)
    {
        for (var group = 0; group < lowest.Length; group++)
        {
            var groupErrors = errors.Slice(group * StrengthCount * 2, StrengthCount * 2);
            var value = long.MaxValue;
            for (var i = 0; i < pairs.Length; i++)
            {
                if (i != skipped)
                    value = Math.Min(value, GetPairError(groupErrors, pairs[i]));
            }

            lowest[group] = value;
        }
    }

    // The pair that lowers the total error the most, given the error of each group with the other pairs
    private static int FindPair(ReadOnlySpan<long> errors, ReadOnlySpan<long> others, AllocationScope scope)
    {
        using var buffer = Av1PooledArray<long>.Rent(scope, StrengthCount * StrengthCount, clear: true);
        var totals = buffer.Span[..(StrengthCount * StrengthCount)];
        for (var group = 0; group < others.Length; group++)
        {
            var luma = errors.Slice(group * StrengthCount * 2, StrengthCount);
            var chroma = errors.Slice((group * StrengthCount * 2) + StrengthCount, StrengthCount);
            var other = others[group];
            for (var i = 0; i < StrengthCount; i++)
            {
                var row = totals.Slice(i * StrengthCount, StrengthCount);
                var lumaError = luma[i];
                for (var j = 0; j < row.Length; j++)
                {
                    row[j] += Math.Min(other, lumaError + chroma[j]);
                }
            }
        }

        var best = 0;
        for (var i = 1; i < totals.Length; i++)
        {
            if (totals[i] < totals[best])
                best = i;
        }

        return best;
    }
}
