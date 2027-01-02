using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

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
/// length (the length cost is constant within a prefix). The matches do not depend on the costs: those of the chains are
/// searched once (<see cref="FindChainMatches"/>) for all the parses. A match is extended from the previous pixel instead of
/// searched again, and the chains (<see cref="Vp8LEncoderTools.CostModelChainDepth"/> entries) are not searched while a match of 16
/// pixels or more is known. A match of <see cref="Vp8LEncoderTools.CommitLength"/> pixels or more is taken as it is: the pixels
/// it covers start no reference (visiting them all made the parse of screenshots 3 times slower for 0.1 to 0.5 % of size).
/// </para>
/// <para>
/// Main images: the cheapest start of each match is remembered while the match goes on. Each pixel looks at the references
/// that reach it from there, at any length, and the other starts are only tried when they are about as cheap. That is both
/// faster and smaller than trying the references of every pixel at the ends of the length prefixes.
/// </para>
/// <para>
/// The parse is kept when its statistics are estimated smaller than those of the previous one (main images: by the estimated
/// size of their prefix codes, at least one bit per symbol; the entropy of the symbols kept parses that made photographs
/// larger); a second round uses the statistics of the first at effort 9. The subresolution images are parsed once with it from
/// effort 5: those of a small drawing are a tenth of its size. From effort 5, once the prefix code groups are made,
/// other rounds price each pixel with the group of its tile (<see cref="ParseWithGroupCosts"/>): photographs only have
/// these, as a round with the statistics of the whole image before them made the result larger. Memory: the match of each
/// pixel (4 bytes per pixel), the arrival of each pixel (4 bytes per pixel), into which the tokens are traced; the costs are a ring of 8,192 entries (a reference is at most 4,096 pixels long), fewer for a smaller image.
/// </para>
/// </remarks>
internal sealed partial class Vp8LEncoder
{
    private const int CostRingSize = 8192;
    private const int ShortLengths = 32;
    private const int SkipLength = 16;

    /// <summary>
    /// How many more bits than the cheapest start of a match a later start may cost to be tried: the saving of a shorter length
    /// code. The later starts are left out, as the reference from the cheapest one reaches the same pixels.
    /// </summary>
    private const double LaterStartMargin = 4;

    /// <summary>
    /// Parses the pixels again with the costs of <paramref name="statistics"/>, and keeps the parse when it is estimated smaller.
    /// <paramref name="matches"/> holds the matches of the hash chains (<see cref="FindChainMatches"/>).
    /// </summary>
    /// <returns>The number of tokens of the kept parse.</returns>
    /// <remarks>
    /// When a parse is kept, <paramref name="statistics"/> is replaced by new statistics the caller releases (the ones passed
    /// in stay the caller's); the statistics of the parses that are not kept are released here. When a round fails, the
    /// statistics of the parse kept so far are released and <paramref name="statistics"/> is left as it was.
    /// </remarks>
    private int ParseWithCostModel(ReadOnlySpan<uint> pixels, int width, ReadOnlySpan<uint> matches, Span<uint> tokens, int tokenCount, int rounds, bool seedLiterals, ref Statistics statistics)
    {
        var count = pixels.Length;
        if (count < MinLength)
            return tokenCount;

        using var arrivalBuffer = RentScratch(count + 1L, out var arrivals);
        var kept = statistics;
        try
        {
            var bestBits = Estimate(kept);
            for (var round = 0; round < rounds; round++)
            {
                using (var models = CreateCostModel(pixels, kept, seedLiterals: round == 0 && seedLiterals))
                {
                    FindShortestPath(pixels, width, matches, in models, entropyImage: default, prefixBits: 0, kept.CacheBits, arrivals);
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
    }

    private double Estimate(Statistics value) => _tools.PrefixCodeEstimates ? value.EstimateCodedBits() : value.EstimateBits();

    /// <summary>The costs of the symbols of <paramref name="statistics"/>, or of its all-literal seed (<see cref="SeedLiterals"/>).</summary>
    private CostModels CreateCostModel(ReadOnlySpan<uint> pixels, Statistics statistics, bool seedLiterals)
    {
        if (!seedLiterals)
            return new CostModels(_scope, statistics.Histograms, groupCount: 1, GreenAlphabetSize(statistics.CacheBits), pixels.Length);

        using var seeded = SeedLiterals(pixels, statistics);
        return new CostModels(_scope, seeded.Histograms, groupCount: 1, GreenAlphabetSize(statistics.CacheBits), pixels.Length);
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

    /// <summary>
    /// Parses the pixels again with the costs of the prefix code group of each tile, and keeps the parse, with the groups made
    /// for it, when it is estimated smaller.
    /// </summary>
    /// <returns>The number of tokens of the kept parse.</returns>
    /// <remarks>
    /// The first parses price the symbols with the statistics of the whole image, where the sky and the trees of a
    /// photograph have the same costs. A round ends with the plan of its parse, which starts from the groups of the previous one.
    /// </remarks>
    private int ParseWithGroupCosts(ReadOnlySpan<uint> pixels, int width, int height, ReadOnlySpan<uint> matches, Span<uint> tokens, int tokenCount, int cacheBits, ref EntropyImagePlan plan)
    {
        if (pixels.Length < MinLength)
            return tokenCount;

        var bestBits = plan.EstimatedBits + CountExtraBits(tokens[..tokenCount]);
        for (var round = 0; round < _tools.GroupCostRounds; round++)
        {
            using var candidateBuffer = FindGroupCostParse(pixels, width, matches, cacheBits, plan, out var candidates);
            var candidatePlan = BuildEntropyImagePlan(pixels, width, height, candidates, cacheBits, plan.Bits, plan.Groups);
            if (candidatePlan is null)
                break;

            var bits = candidatePlan.EstimatedBits + CountExtraBits(candidates);
            if (bits >= bestBits)
            {
                candidatePlan.Dispose();
                break;
            }

            plan.Dispose();
            plan = candidatePlan;
            bestBits = bits;
            tokenCount = candidates.Length;
            candidates.CopyTo(tokens);
        }

        return tokenCount;

        // The arrivals are released before the groups are made, and only the tokens (few, for a photograph) are kept
        PooledBuffer FindGroupCostParse(ReadOnlySpan<uint> pixels, int width, ReadOnlySpan<uint> matches, int cacheBits, EntropyImagePlan plan, out Span<uint> result)
        {
            using var arrivalBuffer = RentScratch(pixels.Length + 1L, out var arrivals);
            using (var models = new CostModels(_scope, plan.Histograms, plan.GroupCount, GreenAlphabetSize(cacheBits), pixels.Length))
            {
                FindShortestPath(pixels, width, matches, in models, plan.Groups, plan.Bits, cacheBits, arrivals);
            }

            var traced = TraceArrivals(arrivals);
            var buffer = RentScratch(traced.Length, out result);
            traced.CopyTo(result);
            return buffer;
        }
    }

    /// <summary>The extra bits of the lengths and distances of a parse.</summary>
    private static long CountExtraBits(ReadOnlySpan<uint> tokens)
    {
        long bits = 0;
        foreach (var token in tokens)
        {
            var length = (int)(token >> TokenLengthShift) + 1;
            if (length > 1)
            {
                bits += GetPrefix(length).ExtraBits + GetPrefix((int)(token & TokenValueMask) + 1).ExtraBits;
            }
        }

        return bits;
    }

    /// <summary>
    /// Finds the parse of least cost. <paramref name="entropyImage"/> gives the model of each tile of <c>2^prefixBits</c>
    /// pixels, and is empty for a single model.
    /// </summary>
    private void FindShortestPath(ReadOnlySpan<uint> pixels, int width, ReadOnlySpan<uint> chainMatches, in CostModels models, ReadOnlySpan<int> entropyImage, int prefixBits, int cacheBits, Span<uint> arrivals)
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
        var commitLength = _tools.CommitLength;
        Span<(int Distance, int Length, double Cost, int Code)> matches = stackalloc (int, int, double, int)[3];

        // The match of the left neighbor, of the top neighbor and of the chains, each from its cheapest start
        var trackStarts = _tools.TrackMatchStarts;
        Span<MatchStart> starts = stackalloc MatchStart[3];
        starts.Clear();
        var group = 0;
        var leftLength = 0;
        var topLength = 0;
        var model = models[0];
        var tilesX = entropyImage.IsEmpty ? 0 : Vp8LDecoder.DivRoundUp(width, prefixBits);
        var modelEnd = entropyImage.IsEmpty ? int.MaxValue : 0;
        for (var position = 0; position < count; position++)
        {
            if (position >= modelEnd)
            {
                // The symbols are coded with the group of the tile where they start
                var (y, x) = Math.DivRem(position, width);
                group = entropyImage[((y >> prefixBits) * tilesX) + (x >> prefixBits)];
                model = models[group];
                modelEnd = position - x + Math.Min(width, ((x >> prefixBits) + 1) << prefixBits);
            }

            if ((position & 0xFFFF) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            ref var slot = ref ring[position & (ring.Length - 1)];
            var cost = slot;
            slot = double.PositiveInfinity;

            // The references of the known matches that end here, at lengths that are not relaxed one by one from their start
            foreach (ref readonly var match in starts)
            {
                var length = position - match.Position;
                if (position <= match.End && length > ShortLengths)
                {
                    var reached = match.ReferenceCost + models.GetLengthCost(match.Group, length);
                    if (reached < cost)
                    {
                        cost = reached;
                        arrivals[position] = CreateCopyToken(length, match.Code);
                    }
                }
            }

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
                leftLength = topLength = 0;
                continue;
            }

            leftLength = Extend(pixels, position, 1, leftLength, maxLength);
            topLength = width > 1 ? Extend(pixels, position, width, topLength, maxLength) : 0;
            var chainMatch = chainMatches[position];
            var chainDistance = (int)(chainMatch & TokenValueMask) + 1;
            var chainLength = chainMatch == 0 ? 0 : (int)(chainMatch >> TokenLengthShift) + 1;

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
            foreach (var (distance, length, distanceCost, code) in matches[..matchCount])
            {
                if (length <= covered)
                    continue;

                if (trackStarts)
                {
                    ref var match = ref starts[distance == 1 ? 0 : distance == width ? 1 : 2];
                    var continues = match.Distance == distance && position < match.End && position + length >= match.End;
                    if (continues && cost >= match.Cost + LaterStartMargin)
                    {
                        covered = length;
                        continue;
                    }

                    if (!continues || cost <= match.Cost)
                    {
                        match = new MatchStart { Distance = distance, Position = position, End = position + length, Cost = cost, ReferenceCost = cost + distanceCost, Group = group, Code = code };
                    }
                }

                var start = cost + distanceCost;
                var current = covered + 1;
                if (current <= ShortLengths)
                {
                    var end = Math.Min(length, ShortLengths) + 1;
                    RelaxLengths(ring, arrivals, position, current, end, start, model.Lengths, code);
                    current = end <= ShortLengths ? length + 1 : NextLength(ShortLengths, length);
                }

                for (; current <= length; current = NextLength(current, length))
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

                leftLength = SkipPixels(leftLength, covered - 1);
                topLength = SkipPixels(topLength, covered - 1);
                position += covered - 1;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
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

    /// <summary>The cheapest start of a match that goes on: where it starts and ends, and the cost of a reference without its length.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct MatchStart
    {
        public int Distance;
        public int Position;
        public int End;
        public int Group;
        public int Code;
        public double Cost;
        public double ReferenceCost;
    }

    /// <summary>Relaxes the pixels reached by the lengths <paramref name="from"/> (included) to <paramref name="to"/> (excluded) of a reference.</summary>
    internal static void RelaxLengths(Span<double> ring, Span<uint> arrivals, int position, int from, int to, double start, ReadOnlySpan<float> lengthCosts, int code)
    {
        var length = from;
        if (Vector128.IsHardwareAccelerated)
        {
            // Four lengths at a time, where the ring does not wrap
            for (; length <= to - 4; length += 4)
            {
                var index = (position + length) & (ring.Length - 1);
                if (index > ring.Length - 4)
                    break;

                var slots = ring.Slice(index, 4);
                var targets = arrivals.Slice(position + length, 4);
                var costs = Vector128.Create(lengthCosts.Slice(length, 4));
                var low = Vector128.WidenLower(costs) + Vector128.Create(start);
                var high = Vector128.WidenUpper(costs) + Vector128.Create(start);
                var currentLow = Vector128.Create(slots[..2]);
                var currentHigh = Vector128.Create(slots[2..]);
                var lowIsLess = Vector128.LessThan(low, currentLow);
                var highIsLess = Vector128.LessThan(high, currentHigh);
                var isLess = Vector128.Narrow(lowIsLess.AsUInt64(), highIsLess.AsUInt64());
                if (isLess == Vector128<uint>.Zero)
                    continue;

                Vector128.ConditionalSelect(lowIsLess, low, currentLow).CopyTo(slots[..2]);
                Vector128.ConditionalSelect(highIsLess, high, currentHigh).CopyTo(slots[2..]);
                var tokens = Vector128.Create(CreateCopyToken(length, code)) + Vector128.Create(0u, 1u << TokenLengthShift, 2u << TokenLengthShift, 3u << TokenLengthShift);
                Vector128.ConditionalSelect(isLess, tokens, Vector128.Create(targets)).CopyTo(targets);
            }
        }

        for (; length < to; length++)
        {
            Relax(ring, arrivals, position + length, start + lengthCosts[length], CreateCopyToken(length, code));
        }
    }

    private static void Relax(Span<double> ring, Span<uint> arrivals, int target, double cost, uint arrival)
    {
        ref var slot = ref ring[target & (ring.Length - 1)];
        if (cost < slot)
        {
            slot = cost;
            arrivals[target] = arrival;
        }
    }

    /// <summary>
    /// Finds the matches of the hash chains that the parses with a cost model try, as they do not depend on the costs: for each
    /// pixel, zero, or the length minus 1 in the high 12 bits and the distance minus 1 in the low 20 bits.
    /// <paramref name="links"/> holds the triple links of every position (<see cref="LinkTriples"/>).
    /// </summary>
    internal static void FindChainMatches(ReadOnlySpan<uint> pixels, int width, ReadOnlySpan<uint> links, int chainDepth, int commitLength, Span<uint> matches, CancellationToken cancellationToken)
    {
        var count = pixels.Length;
        var leftLength = 0;
        var topLength = 0;
        var chainDistance = 0;
        var chainLength = 0;
        var nextCheck = 0;
        for (var position = 0; position <= count - MinLength; position++)
        {
            if (position >= nextCheck)
            {
                cancellationToken.ThrowIfCancellationRequested();
                nextCheck = position + 65536;
            }

            var maxLength = Math.Min(MaxLength, count - position);
            leftLength = Extend(pixels, position, 1, leftLength, maxLength);
            topLength = width > 1 ? Extend(pixels, position, width, topLength, maxLength) : 0;
            if (chainLength > SkipLength)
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

            if (chainLength >= MinLength)
            {
                matches[position] = CreateCopyToken(chainLength, chainDistance);
            }

            var longest = Math.Max(Math.Max(leftLength, topLength), chainLength);
            if (longest >= commitLength)
            {
                leftLength = SkipPixels(leftLength, longest - 1);
                topLength = SkipPixels(topLength, longest - 1);
                chainLength = SkipPixels(chainLength, longest - 1);
                position += longest - 1;
            }
        }
    }

    /// <summary>
    /// The length of the match at <paramref name="distance"/>, from the length of the match of the previous pixel at the same
    /// distance (zero when it is not known): one shorter, unless it had the maximum length, which may hide more equal pixels.
    /// </summary>
    private static int Extend(ReadOnlySpan<uint> pixels, int position, int distance, int previousLength, int maxLength)
    {
        if (previousLength is > 0 and < MaxLength)
            return previousLength - 1;

        if (distance > position || distance > MaxDistance)
            return 0;

        var length = Math.Min(Math.Max(previousLength - 1, 0), maxLength);
        if (length < maxLength && pixels[position - distance + length] != pixels[position + length])
            return length;

        return length + pixels.Slice(position - distance + length, maxLength - length).CommonPrefixLength(pixels.Slice(position + length, maxLength - length));
    }

    /// <summary>The length of a match after skipping <paramref name="count"/> pixels, for <see cref="Extend"/>.</summary>
    private static int SkipPixels(int length, int count) => length >= MaxLength ? 0 : Math.Max(0, length - count);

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
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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

    /// <summary>The cost, in bits, of the symbols of each prefix code group under its statistics.</summary>
    /// <remarks>The costs are in one buffer of the scope (the entries read are set here), released by <see cref="Dispose"/>.</remarks>
    private readonly ref struct CostModels
    {
        private readonly PooledBuffer _buffer;
        private readonly Span<float> _costs;
        private readonly int _greenSize;
        private readonly int _stride;

        /// <summary>Initializes the costs of the symbols of <paramref name="histograms"/>, and of the lengths up to <paramref name="pixelCount"/>.</summary>
        public CostModels(AllocationScope scope, ReadOnlySpan<uint> histograms, int groupCount, int greenSize, int pixelCount)
        {
            var size = histograms.Length / groupCount;
            var maxLength = Math.Min(MaxLength, pixelCount);
            _greenSize = greenSize;
            _stride = size + maxLength + 1;
            _buffer = scope.Rent(groupCount * _stride * sizeof(float), AllocationKind.Temporary, clear: false);
            _costs = unsafe(MemoryMarshal.Cast<byte, float>(_buffer.RawBuffer.AsSpan()))[..(groupCount * _stride)];
            for (var group = 0; group < groupCount; group++)
            {
                var costs = _costs.Slice(group * _stride, _stride);
                ComputeGroupCosts(histograms.Slice(group * size, size), costs[..size], greenSize);
                var lengths = costs[size..];
                lengths[0] = 0;
                for (var length = 1; length < lengths.Length; length++)
                {
                    var (prefix, extraBits, _) = GetPrefix(length);
                    lengths[length] = costs[NumLiteralCodes + prefix] + extraBits;
                }
            }
        }

        /// <summary>Gets the bits of a length with the codes of a group.</summary>
        public float GetLengthCost(int group, int length) => _costs[(group * _stride) + _greenSize + (3 * NumLiteralCodes) + NumDistanceCodes + length];

        public CostModel this[int group] => new(_costs.Slice(group * _stride, _stride), _greenSize);

        public void Dispose() => _buffer.Dispose();
    }

    /// <summary>The cost, in bits, of the symbols of a prefix code group, in the layout of <see cref="HistogramSize"/>, then of the lengths.</summary>
    private readonly ref struct CostModel(ReadOnlySpan<float> costs, int greenSize)
    {
        private readonly ReadOnlySpan<float> _red = costs.Slice(greenSize, NumLiteralCodes);
        private readonly ReadOnlySpan<float> _blue = costs.Slice(greenSize + NumLiteralCodes, NumLiteralCodes);
        private readonly ReadOnlySpan<float> _alpha = costs.Slice(greenSize + (2 * NumLiteralCodes), NumLiteralCodes);
        private readonly ReadOnlySpan<float> _distance = costs.Slice(greenSize + (3 * NumLiteralCodes), NumDistanceCodes);

        public ReadOnlySpan<float> Green { get; } = costs[..greenSize];

        /// <summary>Gets the cost of each length (its prefix and extra bits).</summary>
        public ReadOnlySpan<float> Lengths { get; } = costs[(greenSize + (3 * NumLiteralCodes) + NumDistanceCodes)..];

        public double Literal(uint argb) => Green[(int)((argb >> 8) & 0xFF)] + _red[(int)((argb >> 16) & 0xFF)] + _blue[(int)(argb & 0xFF)] + _alpha[(int)(argb >> 24)];

        public double DistanceCost(int code)
        {
            var (prefix, extraBits, _) = GetPrefix(code);
            return _distance[prefix] + extraBits;
        }
    }
}
