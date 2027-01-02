using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The choice of transforms. None is always smallest: the color indexing of an image with few colors loses to the predictor
/// on smooth gradients, the predictor loses to plain pixels on screenshots (whose repetitions are exact), and small predictor
/// tiles win on photographs but cost side information on flat images. From effort 3, every candidate is encoded at a low
/// effort into a counting writer (no output is stored), and the candidates are ranked by size.
/// </summary>
internal sealed partial class Vp8LEncoder
{
    /// <summary>
    /// The effort of the encodings that rank the candidates of a main image: a single parse, and no entropy image (encoding
    /// every candidate fully instead gained 0.02 %). The color transform is needed to compare the candidates with and without
    /// subtract green, which it can do better tile by tile.
    /// </summary>
    private const int RankingEffort = 3;

    /// <summary>
    /// The effort of the encodings that rank the candidates of an alpha plane: no color transform and no color cache. Ranking
    /// at effort 3 made the outputs 0.1 % smaller for 15 to 25 % more time.
    /// </summary>
    private const int AlphaPlaneRankingEffort = 2;

    /// <summary>
    /// The effort from which two configurations of a main image are encoded when their estimated sizes are close, and the
    /// smaller stream kept: the best one, and the best one of another <see cref="Vp8LTransformMode"/>
    /// (<see cref="SecondEncodingMarginPercent"/>).
    /// </summary>
    internal const int TwoEncodingsEffort = 8;

    /// <summary>
    /// How much larger than the best configuration the best one of another mode may be estimated to be encoded too. The ranking
    /// has no entropy image and no parse with a cost model, which gain more with one mode than with another. The estimates of
    /// the configurations of the same mode are good enough: encoding two of them took twice the time for no gain.
    /// </summary>
    private const int SecondEncodingMarginPercent = 3;

    /// <summary>
    /// The share of its size (a 32nd) the ranking takes off a color table: the parses with a cost model, which the ranking does
    /// not run, gain more on indexes than on colors.
    /// </summary>
    private const int PaletteBonusDivisor = 32;

    /// <summary>
    /// How much larger than the pixels without a predictor the first predictor candidate must be to leave out the others: they
    /// are mostly closer to each other on graphics.
    /// </summary>
    private const int PredictorMarginPercent = 8;

    /// <summary>The difference under which two candidates are close, from <see cref="TwoEncodingsEffort"/> (<see cref="GetNextCandidate"/>).</summary>
    private const int ClosePercent = 2;

    /// <summary>The tile size of the first predictor candidates.</summary>
    private const int FirstPredictorBits = 3;

    /// <summary>Images up to this many pixels are ranked whole; larger ones on a sample of bands of rows.</summary>
    private const int RankingSamplePixels = 1 << 18;

    /// <summary>
    /// <see cref="RankingSamplePixels"/> for the main images that are not flat below <see cref="TwoEncodingsEffort"/>: the
    /// ranking was half of the time of small photographs, and their size did not change.
    /// </summary>
    private const int FastRankingSamplePixels = 1 << 16;

    /// <summary>
    /// <see cref="RankingSamplePixels"/> for the flat main images: on a smaller sample of a drawing, whose content varies,
    /// the chosen transforms made it up to 18 % larger, and a larger one did not choose better ones.
    /// </summary>
    private const int FlatRankingSamplePixels = 1 << 17;

    /// <summary>The number of hash chain entries the ranking searches on a main image.</summary>
    private const int RankingChainDepth = 4;

    /// <summary>The height of the bands of the ranking sample of an alpha plane: the largest tile of the transforms, so that their tiles stay whole.</summary>
    private const int AlphaPlaneBandBits = TransformTileBits;

    /// <summary>The height of the bands of the ranking sample of a main image, whose largest predictor tiles are 32 pixels high.</summary>
    private const int BandBits = 5;

    /// <summary>Gets the candidate configurations of an image, ranked by their estimated size (smallest first).</summary>
    /// <param name="scope">The scope charged for the working memory: a copy of the pixels and the encoder state of one candidate at a time.</param>
    /// <param name="argb">The pixels (<c>0xAARRGGBB</c>), not modified.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="effort">The effort, 0 to 9.</param>
    /// <param name="cancellationToken">Checked between candidates and rows.</param>
    /// <param name="alphaPlane">Whether the image is the alpha plane of a lossy frame (<see cref="EncodeImageStream"/>).</param>
    /// <returns>
    /// The best configuration, then those that can still be smaller once encoded: for a main image, the best one of another mode
    /// when it is close. The candidates of an alpha plane are all returned.
    /// </returns>
    public static Vp8LConfiguration[] RankConfigurations(AllocationScope scope, ReadOnlySpan<uint> argb, int width, int height, int effort, CancellationToken cancellationToken, bool alphaPlane = false)
    {
        // A color table would only repeat the color of a single pixel
        if (argb.Length == 1 && !alphaPlane)
            return [new(Vp8LTransformMode.SubtractGreen, 0, EntropyPredictors: false, Flat: false)];

        // An image that repeats itself away from the neighbors gets the tools and the candidates of the flat ones
        var flat = IsFlat(argb, width) || (!alphaPlane && effort >= 3 && IsRepeated(argb));
        var candidates = GetCandidates(effort, CountColors(scope, argb), flat, alphaPlane);
        if (candidates.Length == 1)
            return candidates;

        // A large image is ranked on bands of rows spread over its height, about a quarter of it (at least the pixels of a sample)
        var bandBits = alphaPlane ? AlphaPlaneBandBits : BandBits;
        var bandHeight = 1 << bandBits;
        var bandCount = Vp8LDecoder.DivRoundUp(height, bandBits);
        var samplePixels = alphaPlane ? RankingSamplePixels : flat ? FlatRankingSamplePixels : effort >= TwoEncodingsEffort ? RankingSamplePixels : FastRankingSamplePixels;
        if ((long)width * height > samplePixels)
        {
            var sampleRows = Math.Max(height / 4, samplePixels / width);
            bandCount = Math.Min(bandCount, Math.Max(1, Vp8LDecoder.DivRoundUp(sampleRows, bandBits)));
        }

        var sampleHeight = 0;
        for (var band = 0; band < bandCount; band++)
        {
            sampleHeight += GetBand(band).Rows;
        }

        var tools = Vp8LEncoderTools.Create(Math.Min(effort, alphaPlane ? AlphaPlaneRankingEffort : RankingEffort), alphaPlane, flat);
        if (!alphaPlane && flat)
        {
            // The order of the candidates is the same with shorter chains, without the parse of the neighbors
            tools = tools with { MatcherChainDepth = RankingChainDepth, TryNeighborParse = false };
        }

        var sampleLength = (long)width * sampleHeight;
        var sizes = new long[candidates.Length];
        sizes.AsSpan().Fill(long.MaxValue);
        using (var copyBuffer = scope.Rent((int)Math.Min(CheckedSizes.MaxBufferLength, sampleLength * sizeof(uint)), AllocationKind.Temporary, clear: false))
        {
            var sample = unsafe(MemoryMarshal.Cast<byte, uint>(copyBuffer.RawBuffer.AsSpan()))[..(int)sampleLength];
            if (alphaPlane)
            {
                for (var i = 0; i < candidates.Length; i++)
                {
                    sizes[i] = Measure(argb, sample, candidates[i]);
                }
            }
            else
            {
                var closePercent = effort >= TwoEncodingsEffort ? ClosePercent : 0;
                for (var i = GetNextCandidate(candidates, sizes, closePercent); i >= 0; i = GetNextCandidate(candidates, sizes, closePercent))
                {
                    sizes[i] = Measure(argb, sample, candidates[i]);
                }
            }
        }

        // A stable sort: on a tie, the candidate listed first. The candidates that were not measured are not returned
        var ranked = Enumerable.Range(0, candidates.Length).Where(i => sizes[i] != long.MaxValue).OrderBy(i => sizes[i]).ToArray();
        if (alphaPlane)
            return [.. ranked.Select(i => candidates[i])];

        var best = ranked[0];
        var other = ranked.FirstOrDefault(i => candidates[i].Mode != candidates[best].Mode, -1);
        return other >= 0 && sizes[other] <= AddPercent(sizes[best], SecondEncodingMarginPercent) ? [candidates[best], candidates[other]] : [candidates[best]];

        long Measure(ReadOnlySpan<uint> argb, Span<uint> copy, Vp8LConfiguration candidate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var offset = 0;
            for (var band = 0; band < bandCount; band++)
            {
                var (start, rows) = GetBand(band);
                argb.Slice(start * width, rows * width).CopyTo(copy[offset..]);
                offset += rows * width;
            }

            using var counter = LsbBitWriter.CreateCounter(scope);
            using var encoder = new Vp8LEncoder(scope, counter, tools, candidate, cancellationToken) { Ranking = true };
            encoder.EncodeMainImage(copy, width, sampleHeight, candidate);
            var size = counter.BitCount;
            if (alphaPlane)
                return size;

            // What the tools that the ranking does not run gain on average: a parse with a cost model gains more on indexes than
            // on colors, and an entropy image gains less with subtract green and with the smallest predictor tiles
            if (candidate.Mode is Vp8LTransformMode.Palette)
                return size - (size / PaletteBonusDivisor);

            if (candidate.Flat || effort < 5)
                return size;

            if (candidate.SubtractGreen is true)
            {
                size += size / 200;
            }

            if (candidate.TransformBits == 2)
            {
                size += size * 3 / 400;
            }

            return size;
        }

        // The bands are evenly spaced; the last one ends with the image
        (int Start, int Rows) GetBand(int band)
        {
            var totalBands = Vp8LDecoder.DivRoundUp(height, bandBits);
            var index = bandCount == totalBands ? band : bandCount == 1 ? totalBands / 2 : (int)((long)band * (totalBands - 1) / (bandCount - 1));
            var start = index * bandHeight;
            return (start, Math.Min(bandHeight, height - start));
        }
    }

    /// <summary>
    /// Gets the index of the candidate of a main image to measure after those of <paramref name="sizes"/>
    /// (<see cref="long.MaxValue"/> for the ones without a measurement), or -1 when the others cannot be the smallest.
    /// </summary>
    /// <remarks>
    /// The candidates without a predictor come first, then the predictor on tiles of 8 pixels with subtract green, which stands
    /// for the others against the former. Subtract green is decided on these tiles, and the size of the tiles by going from
    /// them to larger ones while the output is smaller, or to smaller ones. Two sizes less than <paramref name="closePercent"/>
    /// percent apart do not decide: the other choice of subtract green is measured on the best tiles too, and the largest tiles
    /// are measured even when the larger ones are not smaller.
    /// </remarks>
    internal static int GetNextCandidate(ReadOnlySpan<Vp8LConfiguration> candidates, ReadOnlySpan<long> sizes, int closePercent)
    {
        var plain = long.MaxValue;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (candidates[i].Mode is Vp8LTransformMode.Palette or Vp8LTransformMode.SubtractGreen)
            {
                if (sizes[i] == long.MaxValue)
                    return i;

                plain = Math.Min(plain, sizes[i]);
            }
        }

        // The predictor loses on a screenshot, whatever its tiles
        var with = Find(candidates, FirstPredictorBits, subtractGreen: true);
        if (sizes[with] == long.MaxValue)
            return with;

        if (plain != long.MaxValue && sizes[with] > AddPercent(plain, PredictorMarginPercent))
            return -1;

        for (var i = 0; i < candidates.Length; i++)
        {
            if (candidates[i].Mode is Vp8LTransformMode.PredictedPalette && sizes[i] == long.MaxValue)
                return i;
        }

        var without = Find(candidates, FirstPredictorBits, subtractGreen: false);
        if (sizes[without] == long.MaxValue)
            return without;

        var subtractGreen = sizes[with] <= sizes[without];
        var best = subtractGreen ? with : without;
        var larger = Find(candidates, FirstPredictorBits + 1, subtractGreen);
        if (larger < 0)
            return -1;

        if (sizes[larger] == long.MaxValue)
            return larger;

        var largest = Find(candidates, FirstPredictorBits + 2, subtractGreen);
        if (sizes[larger] < AddPercent(sizes[best], closePercent) && sizes[largest] == long.MaxValue)
            return largest;

        var smaller = Find(candidates, FirstPredictorBits - 1, subtractGreen);
        if (sizes[larger] >= sizes[best] && sizes[smaller] == long.MaxValue)
            return smaller;

        if (Math.Max(sizes[with], sizes[without]) < AddPercent(Math.Min(sizes[with], sizes[without]), closePercent))
        {
            foreach (var index in (ReadOnlySpan<int>)[larger, largest, smaller])
            {
                best = sizes[index] < sizes[best] ? index : best;
            }

            var other = Find(candidates, candidates[best].TransformBits, !subtractGreen);
            if (sizes[other] == long.MaxValue)
                return other;
        }

        return -1;

        static int Find(ReadOnlySpan<Vp8LConfiguration> candidates, int bits, bool subtractGreen)
        {
            for (var i = 0; i < candidates.Length; i++)
            {
                if (candidates[i].Mode is Vp8LTransformMode.Spatial && candidates[i].TransformBits == bits && candidates[i].SubtractGreen == subtractGreen)
                    return i;
            }

            return -1;
        }
    }

    private static long AddPercent(long size, int percent) => size + (size * percent / 100);

    /// <summary>
    /// The candidate configurations of an effort, for an image of <paramref name="colorCount"/> colors (257 for more than 256)
    /// where <paramref name="flat"/> tells whether at least half the pixels repeat their left or top neighbor.
    /// </summary>
    /// <remarks>
    /// Measured on screenshots, icons, photographs, gradients and synthetic graphics: the pixels as they are (subtract green
    /// only) win on screenshots and flat graphics and lose by half or more on images that are not flat; the bundled color
    /// indexing of 16 colors or fewer wins below effort 7. Main images: the best predictor tiles go from 4 pixels (small
    /// photographs) to 32 (graphics), 3 % apart, and subtract green makes photographs 11 % smaller or 5 % larger: both are
    /// measured (<see cref="GetNextCandidate"/>), with every tile size from effort 5. Alpha planes keep their earlier candidates (predictor tiles of 16 or 64
    /// pixels differ by 2 % at most).
    /// </remarks>
    internal static Vp8LConfiguration[] GetCandidates(int effort, int colorCount, bool flat, bool alphaPlane = false)
    {
        var entropy = alphaPlane && effort >= 6;
        var hasPalette = colorCount <= 256;
        if (effort < 3 || (colorCount <= 16 && effort < 7))
        {
            var smallEffortBits = alphaPlane ? (effort < 3 ? TransformTileBits : 5) : effort switch
            {
                0 => TransformTileBits,
                1 => 5,
                2 => 4,
                _ => 3,
            };

            return [hasPalette ? new(Vp8LTransformMode.Palette, 0, entropy, flat) : new(Vp8LTransformMode.Spatial, smallEffortBits, entropy, flat)];
        }

        var candidates = new List<Vp8LConfiguration>();
        if (hasPalette)
        {
            candidates.Add(new(Vp8LTransformMode.Palette, 0, entropy, flat));
            if (colorCount > 16 && effort >= 5)
            {
                candidates.Add(new(Vp8LTransformMode.PredictedPalette, 5, entropy, flat));
            }
        }

        int[] bits = alphaPlane
            ? effort switch
            {
                < 7 => [5],
                < 9 => [4, 6],
                _ => [3, 4, 5, 6],
            }
            : effort switch
            {
                < 5 => [3],
                _ => [2, 3, 4, 5],
            };

        foreach (var value in bits)
        {
            if (!alphaPlane)
            {
                candidates.Add(new(Vp8LTransformMode.Spatial, value, entropy, flat, SubtractGreen: true));
                candidates.Add(new(Vp8LTransformMode.Spatial, value, entropy, flat, SubtractGreen: false));
                continue;
            }

            candidates.Add(new(Vp8LTransformMode.Spatial, value, entropy, flat));
            if (effort >= 9)
            {
                candidates.Add(new(Vp8LTransformMode.Spatial, value, !entropy, flat));
            }
        }

        if (flat)
        {
            candidates.Add(new(Vp8LTransformMode.SubtractGreen, 0, entropy, flat));
        }

        return [.. candidates];
    }

    /// <summary>The number of distinct colors, up to 257 (257 means more than 256).</summary>
    private static int CountColors(AllocationScope scope, ReadOnlySpan<uint> argb)
    {
        using var tableBuffer = ColorTable.Rent(scope);
        return AddColors(new ColorTable(tableBuffer), argb);
    }

    /// <summary>
    /// Whether at least 40 % of the pixels start three pixels found before, in a small table of the latest ones: an image of
    /// repeated tiles or icons, which may have few pixels equal to their neighbors.
    /// </summary>
    internal static bool IsRepeated(ReadOnlySpan<uint> argb)
    {
        Span<uint> table = stackalloc uint[4096];
        table.Clear();
        var repeated = 0;
        for (var i = 0; i + 2 < argb.Length; i++)
        {
            var hash = (argb[i] * 0x9E3779B1u) ^ (argb[i + 1] * 0x85EBCA77u) ^ (argb[i + 2] * 0xC2B2AE3Du);
            ref var slot = ref table[(int)(hash >> 20)];
            if (slot == hash)
            {
                repeated++;
            }

            slot = hash;
        }

        return repeated * 5L >= argb.Length * 2L;
    }

    /// <summary>Whether at least half the pixels are equal to their left or top neighbor.</summary>
    private static bool IsFlat(ReadOnlySpan<uint> argb, int width)
    {
        var repeated = 0;
        for (var i = 1; i < argb.Length; i++)
        {
            if (argb[i] == argb[i - 1] || (i >= width && argb[i] == argb[i - width]))
            {
                repeated++;
            }
        }

        return repeated * 2L >= argb.Length;
    }
}
