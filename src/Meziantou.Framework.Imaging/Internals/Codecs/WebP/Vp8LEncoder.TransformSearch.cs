using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The choices of the transforms of a main image by the cost of their output: subtract green when it makes the residuals
/// cheaper, the predictor mode and the color transform multipliers of each tile by the cost of their residuals under the
/// statistics of the tiles chosen before (<see cref="Vp8LPredictorSearch.AllModesByCost"/>, <see cref="Vp8LColorSearch.Cost"/>).
/// </summary>
/// <remarks>
/// The statistics of the tiles chosen before are what the prefix codes will see: a tile prefers the residuals that are
/// already frequent, which a sum of magnitudes or the entropy of the tile alone ignores. The statistics start from a prior
/// peaked at zero (a two-sided geometric distribution of about 250 samples) and the bit costs, in fixed point, are refreshed
/// once per row of tiles. Measured on photographs with tiles of 8 pixels: the predictor modes are 0.2 to 1.9 % smaller than
/// by the sum of magnitudes, and the color transform is 0.1 to 0.3 % smaller and several times faster than a search of each
/// multiplier by the entropy of the tile.
/// </remarks>
internal sealed partial class Vp8LEncoder
{
    /// <summary>The fixed-point scale of the bit costs: integer sums do not depend on the order of the additions.</summary>
    private const int CostScale = 1 << 10;

    /// <summary>The number of predictor modes.</summary>
    private const int PredictorModes = 14;

    /// <summary>The pixels whose cost is added before it is compared with the best cost of the tile.</summary>
    private const int CostBlock = 32;

    /// <summary>The bits (scaled) of a color transform multiplier that differs from those of the left and top tiles, in the multiplier image.</summary>
    private const long MultiplierCost = 8 * CostScale;

    /// <summary>
    /// Whether subtracting green makes the red and blue residuals cheaper: the entropy of the residuals of the gradient
    /// predictor (L + T - TL) with and without it, on rows sampled to about 65,536 pixels.
    /// </summary>
    internal static bool IsSubtractGreenCheaper(ReadOnlySpan<uint> argb, int width)
    {
        var height = argb.Length / width;
        Span<int> histograms = stackalloc int[4 * 256];
        histograms.Clear();
        var red = histograms[..256];
        var blue = histograms.Slice(256, 256);
        var redMinusGreen = histograms.Slice(512, 256);
        var blueMinusGreen = histograms.Slice(768, 256);
        var step = (int)((long)argb.Length / 65536 / width) + 1;
        var count = 0;
        for (var y = 1; y < height; y += step)
        {
            var row = argb.Slice(y * width, width);
            var above = argb.Slice((y - 1) * width, width);
            for (var x = 1; x < width; x++)
            {
                uint current = row[x], left = row[x - 1], top = above[x], topLeft = above[x - 1];
                var r = (int)(((current >> 16) - (left >> 16) - (top >> 16) + (topLeft >> 16)) & 0xFF);
                var g = (int)(((current >> 8) - (left >> 8) - (top >> 8) + (topLeft >> 8)) & 0xFF);
                var b = (int)((current - left - top + topLeft) & 0xFF);
                red[r]++;
                blue[b]++;
                redMinusGreen[(r - g) & 0xFF]++;
                blueMinusGreen[(b - g) & 0xFF]++;
            }

            count += width - 1;
        }

        return count == 0 || Entropy(redMinusGreen, count) + Entropy(blueMinusGreen, count) < Entropy(red, count) + Entropy(blue, count);
    }

    /// <summary>Chooses the mode of each tile by the cost of its residuals under the statistics of the tiles chosen before.</summary>
    private void ChoosePredictorsByCost(ReadOnlySpan<uint> argb, int width, int height, int bits, int tilesX, int tilesY, Span<uint> modes)
    {
        using var statistics = new ResidualStatistics(_scope, channels: 4);

        // A tile holds at most 2^bits x 2^bits pixels, fewer in a smaller image
        var tilePixels = Math.Min(1 << bits, width) * Math.Min(1 << bits, height);
        using var tileBuffer = RentScratch(2L * tilePixels, out var tileArea);
        var candidate = tileArea[..tilePixels];
        var best = tileArea[tilePixels..];

        // The cost of a mode in the mode image: the tiles so far that took the mode of their left tile, of their top tile, or
        // another one
        var leftCount = 4;
        var topCount = 2;
        var otherCount = 2;
        Span<int> modeCounts = stackalloc int[PredictorModes];
        Span<int> modeCosts = stackalloc int[PredictorModes];
        Span<int> order = stackalloc int[PredictorModes];
        modeCounts.Fill(1);
        for (var ty = 0; ty < tilesY; ty++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            statistics.Refresh();
            var lowestPixelCost = statistics.GetLowestPixelCost();
            var log2Tiles = Log2Count(leftCount + topCount + otherCount);
            var leftCost = (int)((log2Tiles - Log2Count(leftCount)) * CostScale);
            var topCost = (int)((log2Tiles - Log2Count(topCount)) * CostScale);
            var otherBits = log2Tiles - Log2Count(otherCount) + Log2Count(otherCount - 2 + PredictorModes);
            for (var mode = 0; mode < PredictorModes; mode++)
            {
                modeCosts[mode] = (int)((otherBits - Log2Count(modeCounts[mode])) * CostScale);
            }

            var y0 = ty << bits;
            var y1 = Math.Min(height, y0 + (1 << bits));
            for (var tx = 0; tx < tilesX; tx++)
            {
                var x0 = tx << bits;
                var x1 = Math.Min(width, x0 + (1 << bits));
                var tileWidth = x1 - x0;
                var count = tileWidth * (y1 - y0);
                var leftMode = tx > 0 ? (int)((modes[(ty * tilesX) + tx - 1] >> 8) & 0xF) : -1;
                var bestMode = 0;
                var bestCost = long.MaxValue;
                var lowestCost = lowestPixelCost * count;
                var topMode = ty > 0 ? (int)((modes[((ty - 1) * tilesX) + tx] >> 8) & 0xF) : -1;

                // The cheapest modes to code first: no mode is cheaper than the lowest cost of the pixels, which most modes reach
                // on a flat tile
                var modeCount = 0;
                if (leftMode >= 0)
                {
                    order[modeCount++] = leftMode;
                }

                if (topMode >= 0 && topMode != leftMode)
                {
                    order[modeCount++] = topMode;
                }

                for (var mode = 0; mode < PredictorModes; mode++)
                {
                    if (mode != leftMode && mode != topMode)
                    {
                        order[modeCount++] = mode;
                    }
                }

                foreach (var mode in order)
                {
                    var modeCost = mode == leftMode ? leftCost : mode == topMode ? topCost : modeCosts[mode];
                    if (lowestCost + modeCost >= bestCost)
                        continue;

                    // The cost only grows: a mode is left out as soon as it costs more than the best one
                    long cost = modeCost;
                    for (var y = y0; y < y1 && cost < bestCost; y++)
                    {
                        var residuals = candidate.Slice((y - y0) * tileWidth, tileWidth);
                        PredictionResiduals(argb, width, y, x0, x1, mode, residuals);
                        cost += statistics.Cost(residuals);
                    }

                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestMode = mode;
                        var swap = candidate;
                        candidate = best;
                        best = swap;
                    }
                }

                statistics.Add(best[..count]);
                if (bestMode == leftMode)
                {
                    leftCount++;
                }
                else if (bestMode == topMode)
                {
                    topCount++;
                }
                else
                {
                    otherCount++;
                    modeCounts[bestMode]++;
                }

                modes[(ty * tilesX) + tx] = 0xFF000000u | ((uint)bestMode << 8);
            }
        }
    }

    /// <summary>
    /// Applies the color transform with the multipliers of each tile chosen by the cost of the transformed red and blue under
    /// the statistics of the tiles chosen before, among their least-squares estimates (and their neighbors), zero and the
    /// multipliers of the left and top tiles.
    /// </summary>
    private void ApplyColorTransformByCost(Span<uint> argb, int width, int height, int bits)
    {
        var tilesX = Vp8LDecoder.DivRoundUp(width, bits);
        var tilesY = Vp8LDecoder.DivRoundUp(height, bits);
        var elements = RentPixels((long)tilesX * tilesY);
        using var statistics = new ResidualStatistics(_scope, channels: 2);
        using var tileBuffer = RentScratch(((long)Math.Min(1 << bits, width) * Math.Min(1 << bits, height)) + 1, out var tileArea);
        Span<int> greenToRedCandidates = stackalloc int[6];
        Span<(int GreenToBlue, int RedToBlue)> blueCandidates = stackalloc (int, int)[9];
        for (var ty = 0; ty < tilesY; ty++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            statistics.Refresh();
            var y0 = ty << bits;
            var y1 = Math.Min(height, y0 + (1 << bits));
            for (var tx = 0; tx < tilesX; tx++)
            {
                var x0 = tx << bits;
                var x1 = Math.Min(width, x0 + (1 << bits));
                var left = tx > 0 ? elements[(ty * tilesX) + tx - 1] : 0xFF000000u;
                var top = ty > 0 ? elements[((ty - 1) * tilesX) + tx] : 0xFF000000u;

                // The pixels without green and red cost the same whatever the multipliers: they are left out of the search
                var tile = tileArea;
                var tileCount = 0;
                for (var y = y0; y < y1; y++)
                {
                    foreach (var pixel in argb.Slice((y * width) + x0, x1 - x0))
                    {
                        tile[tileCount] = pixel;
                        tileCount += (pixel & 0x00FFFF00) != 0 ? 1 : 0;
                    }
                }

                tile = tile[..tileCount];

                // Least squares: red ~ greenToRed * green / 32, blue ~ (greenToBlue * green + redToBlue * red) / 32
                double gg = 0, gr = 0, rr = 0, gb = 0, rb = 0;
                foreach (var pixel in tile)
                {
                    int g = (sbyte)(pixel >> 8), r = (sbyte)(pixel >> 16), b = (sbyte)pixel;
                    gg += g * g;
                    gr += g * r;
                    rr += r * r;
                    gb += g * b;
                    rb += r * b;
                }

                var estimate = gg > 0 ? ToMultiplier(32 * gr / gg) : 0;
                var redCount = 0;
                AddMultiplier(greenToRedCandidates, ref redCount, estimate);
                AddMultiplier(greenToRedCandidates, ref redCount, estimate - 1);
                AddMultiplier(greenToRedCandidates, ref redCount, estimate + 1);
                AddMultiplier(greenToRedCandidates, ref redCount, 0);
                AddMultiplier(greenToRedCandidates, ref redCount, (sbyte)left);
                AddMultiplier(greenToRedCandidates, ref redCount, (sbyte)top);
                var greenToRed = 0;
                var bestCost = long.MaxValue;
                foreach (var multiplier in greenToRedCandidates[..redCount])
                {
                    long cost = multiplier == (sbyte)left || multiplier == (sbyte)top ? 0 : MultiplierCost;
                    for (var start = 0; start < tile.Length && cost < bestCost; start += CostBlock)
                    {
                        foreach (var pixel in tile[start..Math.Min(tile.Length, start + CostBlock)])
                        {
                            cost += statistics.Bits(0, (int)(pixel >> 16) - Vp8LTransforms.ColorTransformDelta((sbyte)multiplier, (sbyte)(pixel >> 8)));
                        }
                    }

                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        greenToRed = multiplier;
                    }
                }

                var determinant = (gg * rr) - (gr * gr);
                int greenToBlueEstimate = 0, redToBlueEstimate = 0;
                if (Math.Abs(determinant) > 1e-9)
                {
                    greenToBlueEstimate = ToMultiplier(32 * ((gb * rr) - (rb * gr)) / determinant);
                    redToBlueEstimate = ToMultiplier(32 * ((rb * gg) - (gb * gr)) / determinant);
                }
                else if (gg > 0)
                {
                    greenToBlueEstimate = ToMultiplier(32 * gb / gg);
                }

                var blueCount = 0;
                blueCandidates[blueCount++] = (greenToBlueEstimate, redToBlueEstimate);
                blueCandidates[blueCount++] = (greenToBlueEstimate - 1, redToBlueEstimate);
                blueCandidates[blueCount++] = (greenToBlueEstimate + 1, redToBlueEstimate);
                blueCandidates[blueCount++] = (greenToBlueEstimate, redToBlueEstimate - 1);
                blueCandidates[blueCount++] = (greenToBlueEstimate, redToBlueEstimate + 1);
                blueCandidates[blueCount++] = (gg > 0 ? ToMultiplier(32 * gb / gg) : 0, 0);
                blueCandidates[blueCount++] = (0, 0);
                blueCandidates[blueCount++] = ((sbyte)(left >> 8), (sbyte)(left >> 16));
                blueCandidates[blueCount++] = ((sbyte)(top >> 8), (sbyte)(top >> 16));
                int greenToBlue = 0, redToBlue = 0;
                bestCost = long.MaxValue;
                foreach (var (greenCandidate, redCandidate) in blueCandidates[..blueCount])
                {
                    var greenMultiplier = (sbyte)Math.Clamp(greenCandidate, -128, 127);
                    var redMultiplier = (sbyte)Math.Clamp(redCandidate, -128, 127);
                    var isLeft = greenMultiplier == (sbyte)(left >> 8) && redMultiplier == (sbyte)(left >> 16);
                    var isTop = greenMultiplier == (sbyte)(top >> 8) && redMultiplier == (sbyte)(top >> 16);
                    var cost = isLeft || isTop ? 0 : 2 * MultiplierCost;
                    for (var start = 0; start < tile.Length && cost < bestCost; start += CostBlock)
                    {
                        foreach (var pixel in tile[start..Math.Min(tile.Length, start + CostBlock)])
                        {
                            cost += statistics.Bits(1, (int)pixel - Vp8LTransforms.ColorTransformDelta(greenMultiplier, (sbyte)(pixel >> 8)) - Vp8LTransforms.ColorTransformDelta(redMultiplier, (sbyte)(pixel >> 16)));
                        }
                    }

                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        greenToBlue = greenMultiplier;
                        redToBlue = redMultiplier;
                    }
                }

                elements[(ty * tilesX) + tx] = 0xFF000000u | ((uint)(byte)redToBlue << 16) | ((uint)(byte)greenToBlue << 8) | (byte)greenToRed;
                for (var y = y0; y < y1; y++)
                {
                    var row = argb.Slice((y * width) + x0, x1 - x0);
                    for (var i = 0; i < row.Length; i++)
                    {
                        var transformed = Vp8LTransforms.ForwardColorTransform(row[i], (sbyte)greenToRed, (sbyte)greenToBlue, (sbyte)redToBlue);
                        row[i] = transformed;
                        statistics.Add(0, (int)(transformed >> 16));
                        statistics.Add(1, (int)transformed);
                    }
                }
            }
        }

        _writer.WriteBits(1, 1);
        _writer.WriteBits(1, 2);
        _writer.WriteBits((uint)(bits - 2), 3);
        EncodeSpatialImage(elements, tilesX, tilesY, isMainImage: false);

        static int ToMultiplier(double value) => (int)Math.Clamp(Math.Round(value, MidpointRounding.ToEven), -128, 127);

        static void AddMultiplier(Span<int> candidates, ref int count, int value)
        {
            value = Math.Clamp(value, -128, 127);
            if (!candidates[..count].Contains(value))
            {
                candidates[count++] = value;
            }
        }
    }

    /// <summary>
    /// The counts of the byte values of the channels of the residuals chosen so far, and the bit cost of each value
    /// (<c>log2(total / count)</c> scaled by <see cref="CostScale"/>, as of the last <see cref="Refresh"/>).
    /// </summary>
    /// <remarks>The counts and costs are in one buffer of the scope (every entry is set here), released by <see cref="Dispose"/>.</remarks>
    private readonly ref struct ResidualStatistics
    {
        // The initial count of each residual value: small magnitudes are likely
        private static readonly int[] Priors = CreatePriors();
        private static readonly long PriorTotal = Priors.Sum(prior => (long)prior);

        private readonly PooledBuffer _buffer;
        private readonly Span<int> _counts;
        private readonly Span<long> _totals;
        private readonly Span<int> _bits;
        private readonly int _channels;

        public ResidualStatistics(AllocationScope scope, int channels)
        {
            _channels = channels;

            // The totals first, so that they are aligned
            _buffer = scope.Rent(channels * (sizeof(long) + (2 * 256 * sizeof(int))), AllocationKind.Temporary, clear: false);
            var bytes = _buffer.RawBuffer.AsSpan();
            _totals = unsafe(MemoryMarshal.Cast<byte, long>(bytes))[..channels];
            var tables = unsafe(MemoryMarshal.Cast<byte, int>(bytes[(channels * sizeof(long))..]));
            _counts = tables[..(channels * 256)];
            _bits = tables.Slice(channels * 256, channels * 256);
            for (var channel = 0; channel < channels; channel++)
            {
                Priors.AsSpan().CopyTo(_counts[(channel * 256)..]);
                _totals[channel] = PriorTotal;
            }

            Refresh();
        }

        private static int[] CreatePriors()
        {
            var priors = new int[256];
            for (var value = 0; value < 256; value++)
            {
                var magnitude = Math.Min(value, 256 - value);
                priors[value] = Math.Max(1, (int)(64 * Math.Pow(0.75, magnitude)));
            }

            return priors;
        }

        /// <summary>Recomputes the bit costs from the counts.</summary>
        public void Refresh()
        {
            for (var channel = 0; channel < _channels; channel++)
            {
                var log2Total = Log2Count(_totals[channel]);
                for (var value = 0; value < 256; value++)
                {
                    _bits[(channel * 256) + value] = (int)Math.Round((log2Total - Log2Count(_counts[(channel * 256) + value])) * CostScale, MidpointRounding.ToEven);
                }
            }
        }

        /// <summary>Computes the sum of the lowest bit costs of the channels (as of the last <see cref="Refresh"/>): no residual pixel costs less.</summary>
        public long GetLowestPixelCost()
        {
            long cost = 0;
            for (var channel = 0; channel < _channels; channel++)
            {
                var lowest = int.MaxValue;
                foreach (var bits in _bits.Slice(channel * 256, 256))
                {
                    lowest = Math.Min(lowest, bits);
                }

                cost += lowest;
            }

            return cost;
        }

        /// <summary>Gets the bit cost (scaled) of the low byte of <paramref name="value"/> in a channel.</summary>
        public int Bits(int channel, int value) => _bits[(channel * 256) + (value & 0xFF)];

        public void Add(int channel, int value)
        {
            _counts[(channel * 256) + (value & 0xFF)]++;
            _totals[channel]++;
        }

        /// <summary>Gets the bit cost (scaled) of residual pixels (4 channels: blue, green, red, alpha).</summary>
        public long Cost(ReadOnlySpan<uint> residuals)
        {
            var bits = _bits[..(4 * 256)];
            long cost = 0;
            foreach (var residual in residuals)
            {
                cost += bits[(int)(residual & 0xFF)] + bits[256 + (int)((residual >> 8) & 0xFF)] + bits[512 + (int)((residual >> 16) & 0xFF)] + bits[768 + (int)(residual >> 24)];
            }

            return cost;
        }

        /// <summary>Adds residual pixels (4 channels).</summary>
        public void Add(ReadOnlySpan<uint> residuals)
        {
            var counts = _counts[..(4 * 256)];
            foreach (var residual in residuals)
            {
                counts[(int)(residual & 0xFF)]++;
                counts[256 + (int)((residual >> 8) & 0xFF)]++;
                counts[512 + (int)((residual >> 16) & 0xFF)]++;
                counts[768 + (int)(residual >> 24)]++;
            }

            for (var channel = 0; channel < 4; channel++)
            {
                _totals[channel] += residuals.Length;
            }
        }

        public void Dispose() => _buffer.Dispose();
    }
}
