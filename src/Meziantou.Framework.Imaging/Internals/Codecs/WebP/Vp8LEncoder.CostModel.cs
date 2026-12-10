using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The parse of the main image that minimizes its estimated size: a shortest path over the pixels, where coding a pixel as a
/// literal (or a color cache index) or starting a backward reference of a given length and distance costs the bits of its
/// symbols under the statistics of the previous parse.
/// </summary>
/// <remarks>
/// <para>
/// The decoder inserts every pixel in the color cache, literal or copied, so whether a pixel is in the cache does not depend
/// on the parse: the cost of a literal is exact for the statistics. At each pixel the candidate references are the left and
/// top neighbors and the longest match of the hash chains of the first parse; a candidate covers the lengths that no cheaper
/// distance covers. Lengths up to 32 are tried one by one, longer ones only at the end of each length prefix and at the full
/// length (the length cost is constant within a prefix). A match is extended from the previous pixel instead of searched
/// again, and the chains (<see cref="Vp8LEncoderTools.CostModelChainDepth"/> entries) are not searched while a match of 16
/// pixels or more is known. Below effort 9, a match of 128 pixels or more is taken as it is: the pixels it covers start no
/// reference (visiting them made the parse of flat images several times slower for 0.2 % of size).
/// </para>
/// <para>
/// The parse is kept when its statistics are estimated smaller than those of the previous one (main images: by the estimated
/// size of their prefix codes, at least one bit per symbol; the entropy of the symbols kept parses that made photographs
/// larger); a second round uses the statistics of the first at effort 9. Memory: the arrival of each pixel (4 bytes per pixel), into which the tokens are
/// traced; the costs are a ring of 8,192 entries (a reference is at most 4,096 pixels long), fewer for a smaller image.
/// </para>
/// </remarks>
internal sealed partial class Vp8LEncoder
{
    private const int CostRingSize = 8192;
    private const int ShortLengths = 32;
    private const int CommitLength = 128;
    private const int SkipLength = 16;

    /// <summary>
    /// Parses the pixels again with the costs of <paramref name="statistics"/>, and keeps the parse when it is estimated smaller.
    /// <paramref name="links"/> holds the triple links of every position (<see cref="LinkTriples"/>).
    /// </summary>
    /// <returns>The number of tokens of the kept parse.</returns>
    /// <remarks>
    /// When a parse is kept, <paramref name="statistics"/> is replaced by new statistics the caller releases (the ones passed
    /// in stay the caller's); the statistics of the parses that are not kept are released here. When a round fails, the
    /// statistics of the parse kept so far are released and <paramref name="statistics"/> is left as it was.
    /// </remarks>
    private int ParseWithCostModel(ReadOnlySpan<uint> pixels, int width, ReadOnlySpan<uint> links, Span<uint> tokens, int tokenCount, ref Statistics statistics)
    {
        var count = pixels.Length;
        if (count < MinLength)
            return tokenCount;

        using var arrivalBuffer = RentScratch(count + 1L, out var arrivals);
        var kept = statistics;
        try
        {
            var bestBits = Estimate(kept);
            for (var round = 0; round < _tools.CostModelRounds; round++)
            {
                using (var model = CreateCostModel(pixels, kept, seedLiterals: round == 0 && _tools.SeedLiterals))
                {
                    FindShortestPath(pixels, width, links, in model, kept.CacheBits, arrivals);
                }

                var candidates = TraceArrivals(arrivals);
                var candidateCount = candidates.Length;
                var candidateStatistics = new Statistics(_scope, kept.CacheBits);
                double bits;
                try
                {
                    var sink = new StatisticsSink([candidateStatistics]);
                    Replay(pixels, candidates, candidateCount, ref sink);
                    bits = Estimate(candidateStatistics);
                }
                catch
                {
                    candidateStatistics.Dispose();
                    throw;
                }

                if (bits >= bestBits)
                {
                    candidateStatistics.Dispose();
                    break;
                }

                candidates[..candidateCount].CopyTo(tokens);
                tokenCount = candidateCount;
                if (kept != statistics)
                {
                    kept.Dispose();
                }

                kept = candidateStatistics;
                bestBits = bits;
            }
        }
        catch
        {
            if (kept != statistics)
            {
                kept.Dispose();
            }

            throw;
        }

        statistics = kept;
        return tokenCount;

        double Estimate(Statistics value) => _tools.PrefixCodeEstimates ? value.EstimateCodedBits() : value.EstimateBits();
    }

    /// <summary>The costs of the symbols of <paramref name="statistics"/>, or of its all-literal seed (<see cref="SeedLiterals"/>).</summary>
    private CostModel CreateCostModel(ReadOnlySpan<uint> pixels, Statistics statistics, bool seedLiterals)
    {
        if (!seedLiterals)
            return new CostModel(_scope, statistics, pixels.Length);

        using var seeded = SeedLiterals(pixels, statistics);
        return new CostModel(_scope, seeded, pixels.Length);
    }

    /// <summary>
    /// The statistics of an all-literal parse (with the color cache), and the length and distance statistics of
    /// <paramref name="statistics"/>.
    /// </summary>
    /// <remarks>
    /// A greedy parse takes the short matches of a photograph, so few pixels are literals: its literal prices are too high,
    /// and the parse with its costs keeps references that cost more than the literals.
    /// </remarks>
    private Statistics SeedLiterals(ReadOnlySpan<uint> pixels, Statistics statistics)
    {
        var seeded = new Statistics(_scope, statistics.CacheBits);
        statistics.Green.Slice(NumLiteralCodes, NumLengthCodes).CopyTo(seeded.Green[NumLiteralCodes..]);
        statistics.Distance.CopyTo(seeded.Distance);
        foreach (var pixel in pixels)
        {
            seeded.Literal(pixel);
        }

        return seeded;
    }

    private void FindShortestPath(ReadOnlySpan<uint> pixels, int width, ReadOnlySpan<uint> links, in CostModel model, int cacheBits, Span<uint> arrivals)
    {
        var count = pixels.Length;

        // The positions are 0 to count: a ring of at least count + 1 entries holds each at its own index, as the full ring
        var ringSize = Math.Min(CostRingSize, (int)BitOperations.RoundUpToPowerOf2((uint)count + 1));
        using var ringBuffer = _scope.Rent(ringSize * sizeof(double), AllocationKind.Temporary, clear: false);
        var ring = unsafe(MemoryMarshal.Cast<byte, double>(ringBuffer.RawBuffer.AsSpan()))[..ringSize];
        ring.Fill(double.PositiveInfinity);
        ring[0] = 0;
        using var cacheBuffer = RentColorCache(cacheBits, out var cache);
        var neighborCodes = NeighborCodes;
        var chainDepth = _tools.CostModelChainDepth;

        var commitLength = _tools.CommitLongMatches ? CommitLength : int.MaxValue;
        Span<(int Distance, int Length, double Cost, int Code)> matches = stackalloc (int, int, double, int)[3];
        var leftLength = 0;
        var topLength = 0;
        var chainDistance = 0;
        var chainLength = 0;
        for (var position = 0; position < count; position++)
        {
            if ((position & 0xFFFF) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            ref var slot = ref ring[position & (ring.Length - 1)];
            var cost = slot;
            slot = double.PositiveInfinity;

            // A literal, or the color cache index when the cache holds the pixel
            var argb = pixels[position];
            double literal;
            if (cache.Length != 0)
            {
                var key = (int)Vp8LDecoder.ColorCacheHash(argb, cacheBits);
                literal = cache[key] == argb ? model.Green[NumLiteralCodes + NumLengthCodes + key] : model.Literal(argb);
                cache[key] = argb;
            }
            else
            {
                literal = model.Literal(argb);
            }

            Relax(ring, arrivals, position + 1, cost + literal, 0);

            var maxLength = Math.Min(MaxLength, count - position);
            if (maxLength < MinLength)
            {
                leftLength = topLength = chainLength = 0;
                continue;
            }

            leftLength = Extend(pixels, position, 1, leftLength, maxLength);
            topLength = width > 1 ? Extend(pixels, position, width, topLength, maxLength) : 0;
            if (chainLength > 1 && chainLength - 1 >= SkipLength)
            {
                chainLength = Extend(pixels, position, chainDistance, chainLength, maxLength);
            }
            else if (Math.Max(leftLength, topLength) >= SkipLength)
            {
                chainLength = 0;
            }
            else
            {
                (chainDistance, chainLength) = SearchChain(pixels, links, position, width, maxLength, chainDepth, Math.Max(leftLength, topLength));
            }

            // The candidates by increasing distance cost; each covers the lengths beyond those of the cheaper ones
            var matchCount = 0;
            AddMatch(matches, ref matchCount, 1, leftLength, width, model, neighborCodes);
            AddMatch(matches, ref matchCount, width, topLength, width, model, neighborCodes);
            AddMatch(matches, ref matchCount, chainDistance, chainLength, width, model, neighborCodes);
            for (var i = 1; i < matchCount; i++)
            {
                for (var j = i; j > 0 && matches[j].Cost < matches[j - 1].Cost; j--)
                {
                    (matches[j], matches[j - 1]) = (matches[j - 1], matches[j]);
                }
            }

            var covered = MinLength - 1;
            foreach (var (_, length, distanceCost, code) in matches[..matchCount])
            {
                if (length <= covered)
                    continue;

                var start = cost + distanceCost;
                for (var current = covered + 1; current <= length; current = NextLength(current, length))
                {
                    Relax(ring, arrivals, position + current, start + model.Lengths[current], CreateCopyToken(current, code));
                }

                covered = length;
            }

            // A long match is taken as it is: the pixels it covers do not start other references (they still enter the
            // color cache, and their costs are reset for the ring)
            if (covered >= commitLength)
            {
                for (var skipped = position + 1; skipped < position + covered; skipped++)
                {
                    ring[skipped & (ring.Length - 1)] = double.PositiveInfinity;
                    if (cache.Length != 0)
                    {
                        var value = pixels[skipped];
                        cache[(int)Vp8LDecoder.ColorCacheHash(value, cacheBits)] = value;
                    }
                }

                leftLength = Math.Max(0, leftLength - (covered - 1));
                topLength = Math.Max(0, topLength - (covered - 1));
                chainLength = Math.Max(0, chainLength - (covered - 1));
                position += covered - 1;
            }
        }

        static void Relax(Span<double> ring, Span<uint> arrivals, int target, double cost, uint arrival)
        {
            ref var slot = ref ring[target & (ring.Length - 1)];
            if (cost < slot)
            {
                slot = cost;
                arrivals[target] = arrival;
            }
        }

        static void AddMatch(Span<(int, int, double, int)> matches, ref int matchCount, int distance, int length, int width, in CostModel model, ReadOnlySpan<byte> neighborCodes)
        {
            if (length < MinLength)
                return;

            for (var i = 0; i < matchCount; i++)
            {
                if (matches[i].Item1 == distance)
                    return;
            }

            var code = GetDistanceCode(distance, width, neighborCodes);
            matches[matchCount++] = (distance, length, model.DistanceCost(code), code);
        }
    }

    /// <summary>
    /// The length of the match at <paramref name="distance"/>, from the length of the match of the previous pixel at the same
    /// distance (one shorter, then extended).
    /// </summary>
    private static int Extend(ReadOnlySpan<uint> pixels, int position, int distance, int previousLength, int maxLength)
    {
        if (distance > position || distance > MaxDistance)
            return 0;

        var length = Math.Min(Math.Max(previousLength - 1, 0), maxLength);
        if (length < maxLength)
        {
            length += pixels.Slice(position - distance + length, maxLength - length).CommonPrefixLength(pixels.Slice(position + length, maxLength - length));
        }

        return length;
    }

    /// <summary>
    /// The longest match of the first <paramref name="depth"/> entries of the hash chain of a position that is longer than
    /// <paramref name="minimum"/> and at least 3 pixels long, or (0, 0); <paramref name="links"/> holds the triple links
    /// (<see cref="LinkTriples"/>).
    /// </summary>
    internal static (int Distance, int Length) SearchChain(ReadOnlySpan<uint> pixels, ReadOnlySpan<uint> links, int position, int width, int maxLength, int depth, int minimum)
    {
        var bestLength = minimum;
        var bestDistance = 0;
        var link = links[position];
        var entries = 0;
        var distance = 0;
        while (link != 0 && bestLength < maxLength)
        {
            entries += (int)(link >> TripleLinkDistanceBits);
            distance += (int)(link & TripleLinkDistanceMask);
            if (entries > depth || distance > MaxDistance)
                break;

            var candidate = position - distance;
            if (distance != 1 && distance != width && pixels[candidate + bestLength] == pixels[position + bestLength])
            {
                var length = pixels.Slice(candidate, maxLength).CommonPrefixLength(pixels.Slice(position, maxLength));
                if (length > bestLength)
                {
                    bestLength = length;
                    bestDistance = distance;
                }
            }

            link = links[candidate];
        }

        return bestDistance == 0 ? (0, 0) : (bestDistance, bestLength);
    }

    /// <summary>
    /// The next length to try after <paramref name="current"/>: the next one up to <see cref="ShortLengths"/>, then the last
    /// length of the next prefix (5-6, 7-8, 9-12, ... share a prefix: the last ones are the powers of two and their multiples
    /// by 1.5), and <paramref name="length"/> itself last.
    /// </summary>
    private static int NextLength(int current, int length)
    {
        if (current < ShortLengths || current >= length)
            return current + 1;

        var power = 1 << BitOperations.Log2((uint)current);
        var next = current < power + (power >> 1) ? power + (power >> 1) : power << 1;
        return Math.Min(next, length);
    }

    /// <summary>Converts the arrivals of the shortest path to tokens, merging the literals into runs, in place.</summary>
    /// <returns>The tokens, at the end of <paramref name="arrivals"/>.</returns>
    /// <remarks>
    /// Traced from the end, the tokens are written from the end of the buffer backward. Every token covers at least one pixel
    /// whose arrival was read before the token is written, so there are never more tokens written than arrivals read, and the
    /// write position stays above the next arrival to read.
    /// </remarks>
    private static ReadOnlySpan<uint> TraceArrivals(Span<uint> arrivals)
    {
        var tokens = arrivals;
        var write = tokens.Length;
        var literals = 0;
        for (var position = arrivals.Length - 1; position > 0;)
        {
            var arrival = arrivals[position];
            if (arrival == 0)
            {
                position--;
                if (++literals == MaxLiteralRun)
                {
                    tokens[--write] = CreateLiteralRunToken(literals);
                    literals = 0;
                }

                continue;
            }

            if (literals > 0)
            {
                tokens[--write] = CreateLiteralRunToken(literals);
                literals = 0;
            }

            tokens[--write] = arrival;
            position -= (int)(arrival >> TokenLengthShift) + 1;
        }

        if (literals > 0)
        {
            tokens[--write] = CreateLiteralRunToken(literals);
        }

        return tokens[write..];
    }

    /// <summary>The cost, in bits, of the symbols under the statistics of a parse.</summary>
    /// <remarks>The costs are in one buffer of the scope (the entries read are set here), released by <see cref="Dispose"/>.</remarks>
    private readonly ref struct CostModel
    {
        private readonly PooledBuffer _buffer;
        private readonly Span<float> _red;
        private readonly Span<float> _blue;
        private readonly Span<float> _alpha;
        private readonly Span<float> _distance;

        /// <summary>Initializes the costs of the symbols of <paramref name="statistics"/>, and of the lengths up to <paramref name="pixelCount"/>.</summary>
        public CostModel(AllocationScope scope, Statistics statistics, int pixelCount)
        {
            var green = statistics.Green;
            var maxLength = Math.Min(MaxLength, pixelCount);
            var costCount = green.Length + maxLength + 1 + (3 * NumLiteralCodes) + NumDistanceCodes;
            _buffer = scope.Rent(costCount * sizeof(float), AllocationKind.Temporary, clear: false);
            var costs = unsafe(MemoryMarshal.Cast<byte, float>(_buffer.RawBuffer.AsSpan()))[..costCount];
            Green = costs[..green.Length];
            costs = costs[green.Length..];
            Lengths = costs[..(maxLength + 1)];
            costs = costs[(maxLength + 1)..];
            _red = costs[..NumLiteralCodes];
            _blue = costs.Slice(NumLiteralCodes, NumLiteralCodes);
            _alpha = costs.Slice(2 * NumLiteralCodes, NumLiteralCodes);
            _distance = costs.Slice(3 * NumLiteralCodes, NumDistanceCodes);
            ComputeSymbolCosts(green, Green);
            ComputeSymbolCosts(statistics.Red, _red);
            ComputeSymbolCosts(statistics.Blue, _blue);
            ComputeSymbolCosts(statistics.Alpha, _alpha);
            ComputeSymbolCosts(statistics.Distance, _distance);
            Lengths[0] = 0;
            for (var length = 1; length <= maxLength; length++)
            {
                var (prefix, extraBits, _) = GetPrefix(length);
                Lengths[length] = Green[NumLiteralCodes + prefix] + extraBits;
            }
        }

        public Span<float> Green { get; }

        /// <summary>Gets the cost of each length (its prefix and extra bits).</summary>
        public Span<float> Lengths { get; }

        public double Literal(uint argb) => Green[(int)((argb >> 8) & 0xFF)] + _red[(int)((argb >> 16) & 0xFF)] + _blue[(int)(argb & 0xFF)] + _alpha[(int)(argb >> 24)];

        public double DistanceCost(int code)
        {
            var (prefix, extraBits, _) = GetPrefix(code);
            return _distance[prefix] + extraBits;
        }

        public void Dispose() => _buffer.Dispose();
    }
}
