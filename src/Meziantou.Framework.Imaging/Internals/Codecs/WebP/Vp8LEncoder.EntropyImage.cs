using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The meta prefix codes of the main image: the image is cut into square tiles, the symbols of each tile are counted, and
/// tiles with similar statistics share a group of prefix codes. The entropy image gives the group of each tile.
/// </summary>
/// <remarks>
/// <para>
/// The tiles are first gathered in bins by the cost per symbol of their green, red and blue symbols. The bins are then merged
/// pairwise, the pair that saves the most bits first, while a merge saves bits (a group costs its prefix codes). Last, every
/// tile moves to the group that codes its symbols in the fewest bits, the groups are recounted, and this is repeated while
/// the estimated size decreases. The plan is kept when its estimate (groups and entropy image) is below the estimate of a
/// single group.
/// </para>
/// <para>
/// Memory, per tile size tried: the symbols of the tiles (<see cref="TileSymbols"/>), about 6 bytes per pixel of a photograph;
/// the histograms and symbol costs of the groups; and a matrix of the merge gains of the bins. A kept plan holds its entropy
/// image and the histograms of its groups.
/// </para>
/// </remarks>
internal sealed partial class Vp8LEncoder
{
    /// <summary>The largest tiles <see cref="Vp8LEncoderTools.LimitEntropyTiles"/> gives.</summary>
    private const int MaxLimitedEntropyImageBits = 7;

    /// <summary>Chooses the meta prefix codes of the main image.</summary>
    /// <returns>The plan, or <see langword="null"/> when a single group is estimated smaller.</returns>
    private EntropyImagePlan? PlanEntropyImage(ReadOnlySpan<uint> pixels, int width, int height, ReadOnlySpan<uint> tokens, int cacheBits, ReadOnlySpan<uint> total)
    {
        var greenSize = GreenAlphabetSize(cacheBits);
        var bestBits = EstimateGroupBits(total, greenSize);
        var candidates = _tools.EntropyImageBits;
        EntropyImagePlan? best = null;
        try
        {
            best = PlanBestEntropyImage(pixels, width, height, tokens, cacheBits, candidates, bestBits, ref best);
            var result = best;
            best = null;
            return result;
        }
        finally
        {
            best?.Dispose();
        }
    }

    /// <summary>Builds the plan of each candidate tile size, keeping the one estimated smallest in <paramref name="best"/>.</summary>
    private EntropyImagePlan? PlanBestEntropyImage(ReadOnlySpan<uint> pixels, int width, int height, ReadOnlySpan<uint> tokens, int cacheBits, int[] candidates, double bestBits, ref EntropyImagePlan? best)
    {
        var previousBits = 0;
        foreach (var candidate in candidates)
        {
            var bits = _tools.LimitEntropyTiles ? LimitTiles(candidate, width, height, HistogramSize(cacheBits)) : candidate;
            if (bits == previousBits || (Vp8LDecoder.DivRoundUp(width, bits) == 1 && Vp8LDecoder.DivRoundUp(height, bits) == 1))
                continue;

            previousBits = bits;
            var plan = BuildEntropyImagePlan(pixels, width, height, tokens, cacheBits, bits);
            if (plan is not null && plan.EstimatedBits < bestBits)
            {
                best?.Dispose();
                best = plan;
                bestBits = plan.EstimatedBits;
            }
            else
            {
                plan?.Dispose();
            }
        }

        return best;

        static int LimitTiles(int bits, int width, int height, int size)
        {
            var budget = Math.Max(1L << 20, 8L * width * height);
            while (bits < MaxLimitedEntropyImageBits && (long)Vp8LDecoder.DivRoundUp(width, bits) * Vp8LDecoder.DivRoundUp(height, bits) * size * sizeof(ushort) > budget)
            {
                bits++;
            }

            return bits;
        }
    }

    /// <summary>
    /// Builds the plan of a tile size, from the groups of <paramref name="initialGroups"/> (the group of each tile of another
    /// parse) or, when it is empty, from bins of similar tiles.
    /// </summary>
    private EntropyImagePlan? BuildEntropyImagePlan(ReadOnlySpan<uint> pixels, int width, int height, ReadOnlySpan<uint> tokens, int cacheBits, int bits, ReadOnlySpan<int> initialGroups = default)
    {
        var size = HistogramSize(cacheBits);
        var greenSize = GreenAlphabetSize(cacheBits);
        var tilesX = Vp8LDecoder.DivRoundUp(width, bits);
        var tilesY = Vp8LDecoder.DivRoundUp(height, bits);
        var tileCount = tilesX * tilesY;

        using var tiles = new TileSymbols(this, pixels, width, height, tokens, cacheBits, bits);
        using var featureBuffer = RentSpan<float>(3L * tileCount, out var features);

        EntropyImagePlan? plan = new(this, bits, tilesX, tilesY);
        try
        {
            var groups = plan.Groups;
            var groupCount = initialGroups.IsEmpty ? AssignInitialGroups(tiles, greenSize, groups, features) : CopyGroups(tiles, initialGroups, groups);
            if (groupCount <= 1)
                return null;

            var workBytes = SpanCarver.Size<uint>((long)groupCount * size) + SpanCarver.Size<double>(groupCount) + SpanCarver.Size<double>((long)groupCount * groupCount)
                + SpanCarver.Size<int>(groupCount) + SpanCarver.Size<float>((long)groupCount * size) + SpanCarver.Size<int>(tileCount) + SpanCarver.Size<float>(size + groupCount)
                + SpanCarver.Size<ulong>((long)groupCount * GroupEstimates.GetGroupMaskLength(greenSize)) + SpanCarver.Size<double>(AlphabetCount * (long)groupCount) + SpanCarver.Size<long>(AlphabetCount * (long)groupCount);
            using var workBuffer = RentSpan<byte>(workBytes, out var work);
            var carver = new SpanCarver(work);
            var histograms = carver.Take<uint>(groupCount * size);
            var mergeCosts = carver.Take<double>(groupCount);
            var gains = carver.Take<double>(groupCount * groupCount);
            var targets = carver.Take<int>(groupCount);
            var symbolCosts = carver.Take<float>(groupCount * size);
            var previousGroups = carver.Take<int>(tileCount);
            var scratch = carver.Take<float>(size + groupCount);
            var estimates = new GroupEstimates(histograms, greenSize, carver.Take<ulong>(groupCount * GroupEstimates.GetGroupMaskLength(greenSize)), carver.Take<double>(AlphabetCount * groupCount), carver.Take<long>(AlphabetCount * groupCount));
            SumGroups(tiles, size, groups, histograms);
            groupCount = MergeGroups(histograms, estimates, groupCount, size, groups, mergeCosts, gains, targets);
            groupCount = RefineGroups(tiles, size, greenSize, groups, histograms, groupCount, symbolCosts, previousGroups, scratch);
            if (groupCount <= 1)
                return null;

            plan.SetHistograms(histograms[..(groupCount * size)], groupCount);

            // Empty tiles (covered by a backward reference started in an earlier tile) take the group of the previous tile
            var groupBits = 0.0;
            for (var group = 0; group < groupCount; group++)
            {
                groupBits += EstimateGroupBits(plan.Histograms.Slice(group * size, size), greenSize);
            }

            var changes = 0;
            for (var tile = 0; tile < tileCount; tile++)
            {
                if (groups[tile] < 0)
                {
                    groups[tile] = tile == 0 ? 0 : groups[tile - 1];
                }

                if (tile > 0 && groups[tile] != groups[tile - 1] && (tile < tilesX || groups[tile] != groups[tile - tilesX]))
                {
                    changes++;
                }

                plan.Image[tile] = 0xFF000000u | ((uint)groups[tile] << 8);
            }

            plan.EstimatedBits = groupBits + 32 + (changes * (Log2Count(groupCount) + 6));
            var result = plan;
            plan = null;
            return result;
        }
        finally
        {
            plan?.Dispose();
        }
    }

    /// <summary>Copies the group of every tile, except for the tiles that became empty (-1).</summary>
    /// <returns>The number of groups (some may have no tile left).</returns>
    private static int CopyGroups(TileSymbols tiles, ReadOnlySpan<int> source, Span<int> groups)
    {
        var count = 0;
        for (var tile = 0; tile < groups.Length; tile++)
        {
            groups[tile] = tiles.GetCount(tile) > 0 ? source[tile] : -1;
            count = Math.Max(count, groups[tile] + 1);
        }

        return count;
    }

    /// <summary>
    /// Gathers the tiles in bins of similar costs per green, red and blue symbol (or one group per tile when they are few).
    /// Empty tiles get the group -1.
    /// </summary>
    /// <returns>The number of groups.</returns>
    private int AssignInitialGroups(TileSymbols tiles, int greenSize, Span<int> groups, Span<float> features)
    {
        var maxGroups = _tools.MaxInitialGroups;

        var tileCount = groups.Length;
        var nonEmpty = 0;
        for (var tile = 0; tile < tileCount; tile++)
        {
            groups[tile] = tiles.GetCount(tile) > 0 ? 0 : -1;
            nonEmpty += groups[tile] + 1;
        }

        if (nonEmpty <= maxGroups)
        {
            var count = 0;
            for (var tile = 0; tile < tileCount; tile++)
            {
                if (groups[tile] == 0)
                {
                    groups[tile] = count++;
                }
            }

            return count;
        }

        // Three features per tile, quantized between their extremes
        var levels = (int)Math.Round(Math.Cbrt(maxGroups), MidpointRounding.AwayFromZero);
        Span<float> minimum = [float.MaxValue, float.MaxValue, float.MaxValue];
        Span<float> maximum = [float.MinValue, float.MinValue, float.MinValue];
        for (var tile = 0; tile < tileCount; tile++)
        {
            if (groups[tile] < 0)
                continue;

            MeasureBitsPerSymbol(tiles, tile, greenSize, features.Slice(tile * 3, 3));
            for (var feature = 0; feature < 3; feature++)
            {
                minimum[feature] = Math.Min(minimum[feature], features[(tile * 3) + feature]);
                maximum[feature] = Math.Max(maximum[feature], features[(tile * 3) + feature]);
            }
        }

        Span<int> bins = stackalloc int[levels * levels * levels];
        bins.Fill(-1);
        var groupCount = 0;
        for (var tile = 0; tile < tileCount; tile++)
        {
            if (groups[tile] < 0)
                continue;

            var bin = 0;
            for (var feature = 0; feature < 3; feature++)
            {
                var range = maximum[feature] - minimum[feature];
                var level = range <= 0 ? 0 : Math.Min(levels - 1, (int)((features[(tile * 3) + feature] - minimum[feature]) / range * levels));
                bin = (bin * levels) + level;
            }

            if (bins[bin] < 0)
            {
                bins[bin] = groupCount++;
            }

            groups[tile] = bins[bin];
        }

        return groupCount;

        // The bits per green, red and blue symbol of a tile: its Shannon information, at least one bit per symbol
        static void MeasureBitsPerSymbol(TileSymbols tiles, int tile, int greenSize, Span<float> result)
        {
            var entries = tiles.Get(tile);
            Span<double> bits = stackalloc double[3];
            Span<int> totals = stackalloc int[3];
            Span<int> used = stackalloc int[3];
            bits.Clear();
            totals.Clear();
            used.Clear();
            for (var i = 0; entries.TryRead(ref i, out var symbol, out var count);)
            {
                var alphabet = GetAlphabet(symbol, greenSize);
                if (alphabet < 3)
                {
                    totals[alphabet] += count;
                    used[alphabet]++;
                }
            }

            for (var i = 0; entries.TryRead(ref i, out var symbol, out var count);)
            {
                var alphabet = GetAlphabet(symbol, greenSize);
                if (alphabet < 3)
                {
                    bits[alphabet] += Math.Max(count * (Log2Count(totals[alphabet]) - Log2Count(count)), count);
                }
            }

            for (var alphabet = 0; alphabet < 3; alphabet++)
            {
                result[alphabet] = used[alphabet] <= 1 ? 0 : (float)(bits[alphabet] / totals[alphabet]);
            }
        }

        static int GetAlphabet(int symbol, int greenSize) => symbol < greenSize ? 0 : 1 + ((symbol - greenSize) / NumLiteralCodes);
    }

    /// <summary>Adds the histogram of every tile to the histogram of its group (cleared first); empty tiles are skipped.</summary>
    private static void SumGroups(TileSymbols tiles, int size, ReadOnlySpan<int> groups, Span<uint> histograms)
    {
        histograms.Clear();
        for (var tile = 0; tile < groups.Length; tile++)
        {
            var group = groups[tile];
            if (group < 0)
                continue;

            var (symbols, counts) = tiles.Get(tile);
            var destination = histograms.Slice(group * size, size);
            for (var i = 0; i < symbols.Length; i++)
            {
                destination[symbols[i]] += counts[i];
            }
        }
    }

    /// <summary>Merges groups pairwise while a merge saves bits, the largest saving first, and renumbers the groups of the tiles.</summary>
    /// <returns>The number of groups.</returns>
    private int MergeGroups(Span<uint> histograms, GroupEstimates estimates, int groupCount, int size, Span<int> groups, Span<double> costs, Span<double> gains, Span<int> targets)
    {
        for (var i = 0; i < groupCount; i++)
        {
            costs[i] = estimates.Measure(i);
            targets[i] = i;
        }

        for (var i = 0; i < groupCount; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            for (var j = i + 1; j < groupCount; j++)
            {
                gains[(i * groupCount) + j] = MergeGain(estimates, costs, i, j);
            }
        }

        while (true)
        {
            var bestGain = 0.0;
            int first = -1, second = -1;
            for (var i = 0; i < groupCount; i++)
            {
                if (targets[i] != i)
                    continue;

                for (var j = i + 1; j < groupCount; j++)
                {
                    if (targets[j] == j && gains[(i * groupCount) + j] > bestGain)
                    {
                        bestGain = gains[(i * groupCount) + j];
                        first = i;
                        second = j;
                    }
                }
            }

            if (first < 0)
                break;

            _cancellationToken.ThrowIfCancellationRequested();
            var target = histograms.Slice(first * size, size);
            var source = histograms.Slice(second * size, size);
            for (var i = 0; i < size; i++)
            {
                target[i] += source[i];
            }

            targets[second] = first;
            costs[first] = estimates.Measure(first);
            for (var k = 0; k < groupCount; k++)
            {
                if (k != first && targets[k] == k)
                {
                    var (i, j) = k < first ? (k, first) : (first, k);
                    gains[(i * groupCount) + j] = MergeGain(estimates, costs, i, j);
                }
            }
        }

        // Renumber the remaining groups in order, moving their histograms down
        var count = 0;
        for (var i = 0; i < groupCount; i++)
        {
            if (targets[i] == i)
            {
                histograms.Slice(i * size, size).CopyTo(histograms.Slice(count * size, size));
                targets[i] = count++;
            }
            else
            {
                targets[i] = ~targets[i];
            }
        }

        for (var i = 0; i < groupCount; i++)
        {
            // A merged group points to the group it was merged into, which may itself have been merged (into a lower index)
            var resolved = i;
            while (targets[resolved] < 0)
            {
                resolved = ~targets[resolved];
            }

            targets[i] = targets[resolved];
        }

        for (var tile = 0; tile < groups.Length; tile++)
        {
            if (groups[tile] >= 0)
            {
                groups[tile] = targets[groups[tile]];
            }
        }

        return count;

        // Only the gains above zero matter: the estimate of a pair stops when it reaches the cost of both groups
        static double MergeGain(GroupEstimates estimates, ReadOnlySpan<double> costs, int i, int j)
            => costs[i] + costs[j] - estimates.EstimateMerged(i, j, costs[i] + costs[j]);
    }

    /// <summary>
    /// Moves every tile to the group that codes its symbols in the fewest bits and recounts the groups, while the estimated size
    /// decreases.
    /// </summary>
    /// <returns>The number of groups (empty groups are removed).</returns>
    private int RefineGroups(TileSymbols tiles, int size, int greenSize, Span<int> groups, Span<uint> histograms, int groupCount, Span<float> costs, Span<int> previous, Span<float> scratch)
    {
        var tileCount = groups.Length;
        var passes = _tools.RefinePasses;

        var currentBits = EstimateAllGroups(histograms, groupCount);
        for (var pass = 0; pass < passes && groupCount > 1; pass++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            for (var group = 0; group < groupCount; group++)
            {
                var histogram = histograms.Slice(group * size, size);
                var cost = scratch[..size];
                ComputeGroupCosts(histogram, cost, greenSize);

                // By symbol, then by group: the costs of a symbol in every group are added together
                for (var symbol = 0; symbol < size; symbol++)
                {
                    costs[(symbol * groupCount) + group] = cost[symbol];
                }
            }

            groups[..tileCount].CopyTo(previous);
            for (var tile = 0; tile < tileCount; tile++)
            {
                if (groups[tile] < 0)
                    continue;

                var sums = scratch[..groupCount];
                SumCosts(tiles, tile, costs, sums);
                var best = groups[tile];
                var bestCost = float.MaxValue;
                for (var group = 0; group < groupCount; group++)
                {
                    if (sums[group] < bestCost)
                    {
                        bestCost = sums[group];
                        best = group;
                    }
                }

                groups[tile] = best;
            }

            // Recount, then drop the groups no tile uses
            SumGroups(tiles, size, groups[..tileCount], histograms[..(groupCount * size)]);
            var newCount = CompactGroups(histograms, groupCount, size, groups[..tileCount]);
            var newBits = EstimateAllGroups(histograms, newCount);
            if (newBits >= currentBits)
            {
                previous.CopyTo(groups);
                SumGroups(tiles, size, groups[..tileCount], histograms[..(groupCount * size)]);
                break;
            }

            currentBits = newBits;
            groupCount = newCount;
        }

        return groupCount;

        double EstimateAllGroups(ReadOnlySpan<uint> all, int count)
        {
            var bits = 0.0;
            for (var group = 0; group < count; group++)
            {
                bits += EstimateGroupBits(all.Slice(group * size, size), greenSize);
            }

            return bits;
        }
    }

    /// <summary>Computes the cost of the symbols of a tile in every group; <paramref name="costs"/> has the costs of a symbol in every group one after the other.</summary>
    private static void SumCosts(TileSymbols tiles, int tile, ReadOnlySpan<float> costs, Span<float> sums)
    {
        sums.Clear();
        var entries = tiles.Get(tile);
        for (var i = 0; entries.TryRead(ref i, out var symbol, out var occurrences);)
        {
            var symbolCosts = costs.Slice(symbol * sums.Length, sums.Length);
            float count = occurrences;
            var group = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                for (; group <= sums.Length - Vector128<float>.Count; group += Vector128<float>.Count)
                {
                    var sum = Vector128.Create(sums.Slice(group, Vector128<float>.Count)) + (Vector128.Create(symbolCosts.Slice(group, Vector128<float>.Count)) * count);
                    sum.CopyTo(sums.Slice(group, Vector128<float>.Count));
                }
            }

            for (; group < sums.Length; group++)
            {
                sums[group] += symbolCosts[group] * count;
            }
        }
    }

    /// <summary>Removes the groups without symbols and renumbers the others in order.</summary>
    private static int CompactGroups(Span<uint> histograms, int groupCount, int size, Span<int> groups)
    {
        Span<int> mapping = stackalloc int[groupCount];
        var count = 0;
        for (var group = 0; group < groupCount; group++)
        {
            var histogram = histograms.Slice(group * size, size);
            if (histogram.ContainsAnyExcept(0u))
            {
                if (count != group)
                {
                    histogram.CopyTo(histograms.Slice(count * size, size));
                }

                mapping[group] = count++;
            }
            else
            {
                mapping[group] = -1;
            }
        }

        if (count != groupCount)
        {
            for (var tile = 0; tile < groups.Length; tile++)
            {
                if (groups[tile] >= 0)
                {
                    groups[tile] = mapping[groups[tile]];
                }
            }
        }

        return count;
    }

    /// <summary>Rents a zeroed buffer of <paramref name="count"/> items that the caller releases.</summary>
    private PooledBuffer RentSpan<T>(long count, out Span<T> items)
        where T : unmanaged
    {
        Debug.Assert(IsNumber<T>());
        var bytes = count * unsafe(sizeof(T));
        if (bytes > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(_scope.Limits);

        var buffer = _scope.Rent((int)Math.Max(bytes, 1), AllocationKind.Temporary, clear: true);
        items = unsafe(MemoryMarshal.Cast<byte, T>(buffer.RawBuffer.AsSpan()))[..(int)count];
        return buffer;
    }

    /// <summary>
    /// Whether the pooled bytes can be viewed as items of <typeparamref name="T"/>: a number of at most 8 bytes, whose every
    /// bit pattern is a value and which has no padding (a struct or a <see langword="bool"/> could read garbage).
    /// </summary>
    private static bool IsNumber<T>()
        => typeof(T) == typeof(byte) || typeof(T) == typeof(ushort) || typeof(T) == typeof(int) || typeof(T) == typeof(uint)
        || typeof(T) == typeof(long) || typeof(T) == typeof(ulong) || typeof(T) == typeof(float) || typeof(T) == typeof(double);

    /// <summary>The symbols that start in each tile (with the color cache of the parse), each with its number of occurrences.</summary>
    /// <remarks>
    /// Only the symbols a tile uses are stored, 3 bytes each: a histogram of thousands of mostly unused entries per tile is
    /// neither kept nor scanned, and small tiles are affordable. A symbol that occurs more than 255 times in a tile has several
    /// entries, one after the other (<see cref="TileEntries.TryRead"/> adds them). The entries are in chunks rented as the rows of tiles are collected: their number is only known at the end (a
    /// pixel starts at most 4 symbols, but the tiles of a photograph use about 2 distinct ones per pixel).
    /// </remarks>
    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct TileSymbols
    {
        private const int EntrySize = sizeof(ushort) + sizeof(byte);

        private readonly int _tilesX;
        private readonly PooledBuffer _index;
        private readonly Span<int> _starts;
        private readonly Span<int> _ends;
        private readonly List<PooledBuffer> _chunks = [];

        // The chunk of each row of tiles
        private readonly PooledBuffer[] _rowChunks;

        public TileSymbols(Vp8LEncoder encoder, ReadOnlySpan<uint> pixels, int width, int height, ReadOnlySpan<uint> tokens, int cacheBits, int bits)
        {
            _tilesX = Vp8LDecoder.DivRoundUp(width, bits);
            var tilesY = Vp8LDecoder.DivRoundUp(height, bits);
            _rowChunks = new PooledBuffer[tilesY];
            _index = encoder.RentSpan<int>(2L * _tilesX * tilesY, out var index);
            _starts = index[..(_tilesX * tilesY)];
            _ends = index[(_tilesX * tilesY)..];
            try
            {
                Collect(encoder, pixels, width, tokens, cacheBits, bits);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public int GetCount(int tile) => _ends[tile] - _starts[tile];

        /// <summary>Gets the symbols of a tile, as indexes in the histogram of a group, and their numbers of occurrences.</summary>
        public TileEntries Get(int tile)
        {
            if (GetCount(tile) == 0)
                return default; // a row of tiles covered by a reference has no chunk

            var (symbols, counts) = GetAreas(_rowChunks[tile / _tilesX]);
            var range = _starts[tile].._ends[tile];
            return new TileEntries(symbols[range], counts[range]);
        }

        public void Dispose()
        {
            _index.Dispose();
            foreach (var chunk in _chunks)
            {
                chunk.Dispose();
            }
        }

        private static (int Capacity, int CountsOffset) GetLayout(PooledBuffer chunk)
        {
            var capacity = chunk.RawBuffer.Length / EntrySize;
            return (capacity, capacity * sizeof(ushort));
        }

        private static ChunkAreas GetAreas(PooledBuffer chunk)
        {
            var bytes = chunk.RawBuffer.AsSpan();
            var (capacity, countsOffset) = GetLayout(chunk);
            return new ChunkAreas(unsafe(MemoryMarshal.Cast<byte, ushort>(bytes[..countsOffset])), bytes.Slice(countsOffset, capacity));
        }

        private void Collect(Vp8LEncoder encoder, ReadOnlySpan<uint> pixels, int width, ReadOnlySpan<uint> tokens, int cacheBits, int bits)
        {
            var greenSize = GreenAlphabetSize(cacheBits);
            var size = HistogramSize(cacheBits);

            // The symbols of one row of tiles, in the order of the parse, then the scratch of the compaction
            var tileCapacity = 4 * (int)Math.Min(1L << (2 * bits), pixels.Length);
            using var rowBuffer = encoder.RentSpan<byte>(SpanCarver.Size<ushort>((long)_tilesX * tileCapacity) + SpanCarver.Size<int>(_tilesX) + SpanCarver.Size<int>(size), out var rowBytes);
            var carver = new SpanCarver(rowBytes);
            var rowSymbols = carver.Take<ushort>(_tilesX * tileCapacity);
            var rowCounts = carver.Take<int>(_tilesX);
            var occurrences = carver.Take<int>(size);
            using var cacheBuffer = encoder.RentColorCache(cacheBits, out var cache);
            var chunkEntries = Math.Max((long)_tilesX * tileCapacity, pixels.Length / 4);
            var chunkUsed = 0;
            var position = 0;
            var x = 0;
            var y = 0;
            var row = 0;
            foreach (var token in tokens)
            {
                var lengthField = (int)(token >> TokenLengthShift);
                var value = (int)(token & TokenValueMask) + 1;
                if (lengthField == 0)
                {
                    foreach (var argb in pixels.Slice(position, value))
                    {
                        if (y >> bits != row)
                        {
                            StoreRow(encoder, row, rowSymbols, rowCounts, tileCapacity, occurrences, chunkEntries, ref chunkUsed);
                            row = y >> bits;
                        }

                        var tile = x >> bits;
                        if (++x == width)
                        {
                            x = 0;
                            y++;
                        }

                        ref var count = ref rowCounts[tile];
                        var symbols = rowSymbols.Slice((tile * tileCapacity) + count, 4);
                        if (cache.Length != 0)
                        {
                            var key = (int)Vp8LDecoder.ColorCacheHash(argb, cacheBits);
                            if (cache[key] == argb)
                            {
                                symbols[0] = (ushort)(NumLiteralCodes + NumLengthCodes + key);
                                count++;
                                continue;
                            }

                            cache[key] = argb;
                        }

                        symbols[0] = (ushort)((argb >> 8) & 0xFF);
                        symbols[1] = (ushort)(greenSize + (int)((argb >> 16) & 0xFF));
                        symbols[2] = (ushort)(greenSize + NumLiteralCodes + (int)(argb & 0xFF));
                        symbols[3] = (ushort)(greenSize + (2 * NumLiteralCodes) + (int)(argb >> 24));
                        count += 4;
                    }

                    position += value;
                    continue;
                }

                if (y >> bits != row)
                {
                    StoreRow(encoder, row, rowSymbols, rowCounts, tileCapacity, occurrences, chunkEntries, ref chunkUsed);
                    row = y >> bits;
                }

                var length = lengthField + 1;
                ref var end = ref rowCounts[x >> bits];
                var copySymbols = rowSymbols.Slice(((x >> bits) * tileCapacity) + end, 2);
                copySymbols[0] = (ushort)(NumLiteralCodes + GetPrefix(length).Prefix);
                copySymbols[1] = (ushort)(greenSize + (3 * NumLiteralCodes) + GetPrefix(value).Prefix);
                end += 2;
                if (cache.Length != 0)
                {
                    foreach (var argb in pixels.Slice(position, length))
                    {
                        cache[(int)Vp8LDecoder.ColorCacheHash(argb, cacheBits)] = argb;
                    }
                }

                position += length;
                x += length;
                if (x >= width)
                {
                    y += x / width;
                    x %= width;
                }
            }

            StoreRow(encoder, row, rowSymbols, rowCounts, tileCapacity, occurrences, chunkEntries, ref chunkUsed);
        }

        // Stores the symbols of a row of tiles with one entry per symbol (more above 255 occurrences): there are never more
        // entries than occurrences. The counts of the row and the table of occurrences are zero on entry, and left zero
        private void StoreRow(Vp8LEncoder encoder, int row, ReadOnlySpan<ushort> rowSymbols, Span<int> rowCounts, int tileCapacity, Span<int> occurrences, long chunkEntries, ref int chunkUsed)
        {
            encoder._cancellationToken.ThrowIfCancellationRequested();
            var total = 0;
            foreach (var count in rowCounts)
            {
                total += count;
            }

            if (_chunks.Count == 0 || GetLayout(_chunks[^1]).Capacity - chunkUsed < total)
            {
                _chunks.Add(encoder.RentSpan<byte>(chunkEntries * EntrySize, out _));
                chunkUsed = 0;
            }

            var chunk = _chunks[^1];
            _rowChunks[row] = chunk;
            var (symbols, counts) = GetAreas(chunk);
            for (var tile = 0; tile < rowCounts.Length; tile++)
            {
                var start = chunkUsed;
                var used = start;
                foreach (var symbol in rowSymbols.Slice(tile * tileCapacity, rowCounts[tile]))
                {
                    if (occurrences[symbol]++ == 0)
                    {
                        symbols[used++] = symbol;
                    }
                }

                rowCounts[tile] = 0;
                if (encoder._tools.LimitEntropyTiles)
                {
                    // The order of the additions changes the rounding of the costs: the alpha planes keep theirs
                    symbols[start..used].Sort();
                }

                chunkUsed = used;
                foreach (var symbol in symbols[start..used])
                {
                    chunkUsed += (occurrences[symbol] - 1) / byte.MaxValue;
                }

                // From the last symbol, as the entries of the repeated symbols move the next ones
                var write = chunkUsed;
                for (var i = used - 1; i >= start; i--)
                {
                    var symbol = symbols[i];
                    for (var count = occurrences[symbol]; count > 0; count -= byte.MaxValue)
                    {
                        symbols[--write] = symbol;
                        counts[write] = (byte)Math.Min(count, byte.MaxValue);
                    }

                    occurrences[symbol] = 0;
                }

                _starts[(row * _tilesX) + tile] = start;
                _ends[(row * _tilesX) + tile] = chunkUsed;
            }
        }

        [StructLayout(LayoutKind.Auto)]
        private readonly ref struct ChunkAreas(Span<ushort> symbols, Span<byte> counts)
        {
            private readonly Span<ushort> _symbols = symbols;
            private readonly Span<byte> _counts = counts;

            public void Deconstruct(out Span<ushort> symbols, out Span<byte> counts)
            {
                symbols = _symbols;
                counts = _counts;
            }
        }
    }

    /// <summary>The symbols of a tile and their numbers of occurrences.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct TileEntries(ReadOnlySpan<ushort> symbols, ReadOnlySpan<byte> counts)
    {
        public ReadOnlySpan<ushort> Symbols { get; } = symbols;

        public ReadOnlySpan<byte> Counts { get; } = counts;

        /// <summary>Reads the symbol at <paramref name="index"/> with the sum of its entries, and moves to the next symbol.</summary>
        public bool TryRead(ref int index, out int symbol, out int count)
        {
            if (index >= Symbols.Length)
            {
                symbol = 0;
                count = 0;
                return false;
            }

            symbol = Symbols[index];
            count = Counts[index++];
            while (index < Symbols.Length && Symbols[index] == symbol)
            {
                count += Counts[index++];
            }

            return true;
        }

        public void Deconstruct(out ReadOnlySpan<ushort> symbols, out ReadOnlySpan<byte> counts)
        {
            symbols = Symbols;
            counts = Counts;
        }
    }

    /// <summary>Cuts spans of several types from one buffer, each aligned on 8 bytes.</summary>
    private ref struct SpanCarver(Span<byte> bytes)
    {
        private readonly Span<byte> _bytes = bytes;
        private int _offset;

        /// <summary>The bytes to reserve for a span of <paramref name="count"/> items, alignment included.</summary>
        public static long Size<T>(long count)
            where T : unmanaged => (count * unsafe(sizeof(T))) + 7;

        public Span<T> Take<T>(int count)
            where T : unmanaged
        {
            Debug.Assert(IsNumber<T>());
            _offset = (_offset + 7) & ~7;
            var length = count * unsafe(sizeof(T));
            var span = unsafe(MemoryMarshal.Cast<byte, T>(_bytes.Slice(_offset, length)));
            _offset += length;
            return span;
        }
    }

    /// <summary>The meta prefix codes chosen for the main image.</summary>
    private sealed class EntropyImagePlan : IDisposable
    {
        private readonly PooledBuffer _buffer;
        private PooledBuffer? _histograms;
        private int _histogramLength;

        public EntropyImagePlan(Vp8LEncoder encoder, int bits, int tilesX, int tilesY)
        {
            Bits = bits;
            TilesX = tilesX;
            TilesY = tilesY;
            _buffer = encoder.RentSpan<uint>(2L * tilesX * tilesY, out _);
            Encoder = encoder;
        }

        private Vp8LEncoder Encoder { get; }

        /// <summary>Gets the tile size bits (2 to 9).</summary>
        public int Bits { get; }

        public int TilesX { get; }

        public int TilesY { get; }

        public int GroupCount { get; private set; }

        public double EstimatedBits { get; set; }

        /// <summary>Gets the entropy image: the group of each tile in the red and green components.</summary>
        public Span<uint> Image => unsafe(MemoryMarshal.Cast<byte, uint>(_buffer.RawBuffer.AsSpan()))[..(TilesX * TilesY)];

        /// <summary>Gets the group of each tile (-1 for an empty tile until the plan is complete).</summary>
        public Span<int> Groups => unsafe(MemoryMarshal.Cast<byte, int>(_buffer.RawBuffer.AsSpan())).Slice(TilesX * TilesY, TilesX * TilesY);

        /// <summary>Gets the histograms of the groups.</summary>
        public ReadOnlySpan<uint> Histograms => _histograms is null ? default : unsafe(MemoryMarshal.Cast<byte, uint>(_histograms.RawBuffer.AsSpan()))[.._histogramLength];

        public void SetHistograms(ReadOnlySpan<uint> histograms, int groupCount)
        {
            _histograms?.Dispose();
            _histograms = Encoder.RentSpan<uint>(histograms.Length, out var copy);
            histograms.CopyTo(copy);
            _histogramLength = histograms.Length;
            GroupCount = groupCount;
        }

        public void Dispose()
        {
            _buffer.Dispose();
            _histograms?.Dispose();
        }
    }
}
