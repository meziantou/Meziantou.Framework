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
    /// The effort from which the two configurations estimated smallest are both encoded, and the smaller stream kept: the
    /// estimates of the ranking are not exact (for main images).
    /// </summary>
    internal const int TwoEncodingsEffort = 8;

    /// <summary>
    /// The share of its size (a 32nd) the ranking takes off a color table: the parses with a cost model, which the ranking does
    /// not run, gain more on indexes than on colors.
    /// </summary>
    private const int PaletteBonusDivisor = 32;

    /// <summary>
    /// How much larger than another one a candidate must be to be left out: the first predictor candidate, against the pixels
    /// without a predictor, stands for the other predictor candidates (mostly less than 13 % apart on graphics), and the second
    /// best candidate is not encoded from effort 8 (on 51 images, it never was the smallest above 12 %).
    /// </summary>
    private const int RankingMarginPercent = 15;

    /// <summary>
    /// How much smaller subtract green must make the first predictor candidate, or larger, to decide for the other tile sizes,
    /// when two configurations are encoded: the second one is often the same tiles with the other choice.
    /// </summary>
    private const int SubtractGreenMarginPercent = 2;

    /// <summary>Images up to this many pixels are ranked whole; larger ones on a sample of bands of rows.</summary>
    private const int RankingSamplePixels = 1 << 18;

    /// <summary>
    /// <see cref="RankingSamplePixels"/> for the main images below <see cref="TwoEncodingsEffort"/>: the ranking was half of the
    /// time of small photographs, and their size did not change. Half as many pixels made the outputs 0.2 to 2 % larger.
    /// </summary>
    private const int FastRankingSamplePixels = 1 << 16;

    /// <summary>The height of the bands of a ranking sample: the largest tile of the transforms, so that their tiles stay whole.</summary>
    private const int RankingBandHeight = 1 << TransformTileBits;

    /// <summary>Gets the candidate configurations of an image, ranked by their estimated size (smallest first).</summary>
    /// <param name="scope">The scope charged for the working memory: a copy of the pixels and the encoder state of one candidate at a time.</param>
    /// <param name="argb">The pixels (<c>0xAARRGGBB</c>), not modified.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="effort">The effort, 0 to 9.</param>
    /// <param name="cancellationToken">Checked between candidates and rows.</param>
    /// <param name="alphaPlane">Whether the image is the alpha plane of a lossy frame (<see cref="EncodeImageStream"/>).</param>
    /// <returns>At least one configuration. The candidates that cannot be the smallest according to the others are left out.</returns>
    public static Vp8LConfiguration[] RankConfigurations(AllocationScope scope, ReadOnlySpan<uint> argb, int width, int height, int effort, CancellationToken cancellationToken, bool alphaPlane = false)
    {
        // A color table would only repeat the color of a single pixel
        if (argb.Length == 1 && !alphaPlane)
            return [new(Vp8LTransformMode.SubtractGreen, 0, EntropyPredictors: false, Flat: false)];

        var candidates = GetCandidates(effort, CountColors(scope, argb), IsFlat(argb, width), alphaPlane);
        if (candidates.Length == 1)
            return candidates;

        // A large image is ranked on bands of rows spread over its height, about a quarter of it (at least 2^16 or 2^18 pixels)
        var bandCount = Vp8LDecoder.DivRoundUp(height, TransformTileBits);
        var samplePixels = alphaPlane || effort >= TwoEncodingsEffort ? RankingSamplePixels : FastRankingSamplePixels;
        if ((long)width * height > samplePixels)
        {
            var sampleRows = Math.Max(height / 4, samplePixels / width);
            bandCount = Math.Min(bandCount, Math.Max(1, Vp8LDecoder.DivRoundUp(sampleRows, TransformTileBits)));
        }

        var sampleHeight = 0;
        for (var band = 0; band < bandCount; band++)
        {
            sampleHeight += GetBand(band).Rows;
        }

        var sampleLength = (long)width * sampleHeight;
        var sizes = new long[candidates.Length];
        using (var copyBuffer = scope.Rent((int)Math.Min(CheckedSizes.MaxBufferLength, sampleLength * sizeof(uint)), AllocationKind.Temporary, clear: false))
        {
            var copy = unsafe(MemoryMarshal.Cast<byte, uint>(copyBuffer.RawBuffer.AsSpan()))[..(int)sampleLength];
            sizes.AsSpan().Fill(long.MaxValue);
            foreach (var i in GetRankingOrder(candidates))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!alphaPlane && IsRuledOut(candidates, sizes, i, effort >= TwoEncodingsEffort ? SubtractGreenMarginPercent : 0))
                    continue;

                var offset = 0;
                for (var band = 0; band < bandCount; band++)
                {
                    var (start, rows) = GetBand(band);
                    argb.Slice(start * width, rows * width).CopyTo(copy[offset..]);
                    offset += rows * width;
                }

                using var counter = LsbBitWriter.CreateCounter(scope);
                using var encoder = new Vp8LEncoder(scope, counter, Math.Min(effort, alphaPlane ? AlphaPlaneRankingEffort : RankingEffort), candidates[i], alphaPlane, cancellationToken) { Ranking = true };
                encoder.EncodeMainImage(copy, width, sampleHeight, candidates[i]);
                sizes[i] = counter.BitCount;
                if (!alphaPlane && candidates[i].Mode is Vp8LTransformMode.Palette)
                {
                    sizes[i] -= sizes[i] / PaletteBonusDivisor;
                }
            }
        }

        // A stable sort: on a tie, the candidate listed first. The candidates ruled out without a measurement are not returned,
        // nor those of a main image that are too large to become the smallest with the tools of the effort
        var limit = alphaPlane ? long.MaxValue - 1 : AddMargin(sizes.Min());
        return [.. Enumerable.Range(0, candidates.Length).Where(i => sizes[i] <= limit).OrderBy(i => sizes[i]).Select(i => candidates[i])];

        // The bands are evenly spaced; the last one ends with the image
        (int Start, int Rows) GetBand(int band)
        {
            var totalBands = Vp8LDecoder.DivRoundUp(height, TransformTileBits);
            var index = bandCount == totalBands ? band : bandCount == 1 ? totalBands / 2 : (int)((long)band * (totalBands - 1) / (bandCount - 1));
            var start = index * RankingBandHeight;
            return (start, Math.Min(RankingBandHeight, height - start));
        }
    }

    /// <summary>Gets the indexes of the candidates in the order they are measured: the ones without a predictor first (<see cref="IsRuledOut"/>).</summary>
    private static IEnumerable<int> GetRankingOrder(Vp8LConfiguration[] candidates)
    {
        return Enumerable.Range(0, candidates.Length).OrderBy(i => candidates[i].Mode switch
        {
            Vp8LTransformMode.Palette or Vp8LTransformMode.SubtractGreen => 0,
            Vp8LTransformMode.Spatial => 1,
            _ => 2,
        });
    }

    private static long AddMargin(long size) => size + (size * RankingMarginPercent / 100);

    /// <summary>
    /// Whether a candidate of a main image cannot be the smallest according to the candidates measured before
    /// (<paramref name="sizes"/>, <see cref="long.MaxValue"/> for the others). Subtract green is decided by the first predictor
    /// tiles when it makes a difference of more than <paramref name="subtractGreenMargin"/> percent.
    /// </summary>
    internal static bool IsRuledOut(ReadOnlySpan<Vp8LConfiguration> candidates, ReadOnlySpan<long> sizes, int index, int subtractGreenMargin)
    {
        var candidate = candidates[index];
        if (candidate.Mode is Vp8LTransformMode.Palette or Vp8LTransformMode.SubtractGreen)
            return false;

        // The first predictor tiles, with and without subtract green, and the smallest size without a predictor
        long with = long.MaxValue, without = long.MaxValue, plain = long.MaxValue;
        var firstBits = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (candidates[i].Mode is Vp8LTransformMode.Palette or Vp8LTransformMode.SubtractGreen)
            {
                plain = Math.Min(plain, sizes[i]);
            }
            else if (candidates[i].Mode is Vp8LTransformMode.Spatial && (firstBits == 0 || candidates[i].TransformBits == firstBits))
            {
                firstBits = candidates[i].TransformBits;
                if (candidates[i].SubtractGreen is true)
                {
                    with = sizes[i];
                }
                else
                {
                    without = sizes[i];
                }
            }
        }

        // The predictor loses on a screenshot, whatever its tiles
        if (with != long.MaxValue && plain != long.MaxValue && with > AddMargin(plain))
            return true;

        // Subtract green wins or loses with every tile size
        return candidate.Mode is Vp8LTransformMode.Spatial && candidate.TransformBits != firstBits && with != long.MaxValue && without != long.MaxValue
            && candidate.SubtractGreen != (with <= without) && Math.Max(with, without) >= Math.Min(with, without) * (100 + subtractGreenMargin) / 100;
    }

    /// <summary>
    /// The candidate configurations of an effort, for an image of <paramref name="colorCount"/> colors (257 for more than 256)
    /// where <paramref name="flat"/> tells whether at least half the pixels repeat their left or top neighbor.
    /// </summary>
    /// <remarks>
    /// Measured on screenshots, icons, photographs, gradients and synthetic graphics: the pixels as they are (subtract green
    /// only) win on screenshots and flat graphics and lose by half or more on images that are not flat; the bundled color
    /// indexing of 16 colors or fewer wins below effort 7. Main images: the best predictor tiles go from 4 pixels (small
    /// photographs) to 32 (graphics), 3 % apart, and subtract green makes photographs 11 % smaller or 5 % larger: both are
    /// measured, with every tile size from effort 8. Alpha planes keep their earlier candidates (predictor tiles of 16 or 64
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
                < TwoEncodingsEffort => [2, 4],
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
