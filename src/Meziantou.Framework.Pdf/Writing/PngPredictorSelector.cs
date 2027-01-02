using System.IO.Compression;
using System.Numerics;
using System.Runtime.Intrinsics;
using Meziantou.Framework.Pdf.Filters;

namespace Meziantou.Framework.Pdf.Writing;

/// <summary>
/// Tells how to compress the samples of an image, from bands of its rows: with the PNG predictors or without them, and with
/// the Huffman codes only. Compressing the whole image both ways doubles the time of a save, most of which is the
/// compression of the images.
/// </summary>
internal static class PngPredictorSelector
{
    // A smaller image is compressed both ways: its bands would be a large part of it, and too short to tell
    private const int MinLength = 64 * 1024;

    // The bands are spread over the image, and long enough for the matches of the compression. They are an eighth of an image,
    // and at most 1 MB of a large one (bands of 64 KB: twice the window of the compression)
    private const int LargeLength = 4 * 1024 * 1024;
    private const int LargeBandCount = 16;
    private const int LargeBandLength = 64 * 1024;
    private const int BandCount = 8;
    private const int SampledPart = 8;
    private const int MinSampledLength = 16 * 1024;

    // The bands only decide when they tell the two ways apart, by more than what the rest of the image can change: a
    // drawing or a screenshot, whose few details make most of the compressed data, compresses well (and fast) both ways.
    // The shorter bands of the smaller images miss more of these details
    private const double MaxSizeRatio = 0.9;
    private const double MinCompressedRatio = 0.1;
    private const double LargeMinCompressedRatio = 0.05;

    // A drawing whose bytes are mostly the ones of the pixel on the left, or above, compresses very well: the count is much
    // faster than the compression of the bands, which would only tell that
    private const double MinFlatRatio = 0.85;

    // Such a difference tells them apart even when the bands compress very well (a gradient, a soft mask)
    private const double ClearSizeRatio = 0.5;

    // The short matches of a noisy photo cost more than the bytes they replace: without them, the data is up to 15% smaller
    // and takes a third of the time
    private const double MaxHuffmanOnlyRatio = 0.98;

    /// <summary>Gets the ways to compress samples, among which the smallest output is kept.</summary>
    /// <param name="samples">The samples.</param>
    /// <param name="rowLength">The number of bytes of a row.</param>
    /// <param name="bytesPerPixel">The number of bytes of a pixel.</param>
    public static PngPredictorChoice Choose(ReadOnlySpan<byte> samples, int rowLength, int bytesPerPixel)
    {
        var rows = samples.Length / rowLength;
        var isLarge = samples.Length >= LargeLength;
        var bandCount = isLarge ? LargeBandCount : BandCount;
        var bandLength = isLarge ? LargeBandLength : Math.Max(MinSampledLength, samples.Length / SampledPart) / BandCount;
        var bandRows = ((bandLength - 1) / rowLength) + 1;
        if (samples.Length < MinLength || rows / bandCount < bandRows * 2)
            return PngPredictorChoice.Undecided;

        var bands = new PngPredictorBands(rows, bandCount, bandRows);
        if (!isLarge && (IsFlat(samples, bands, rowLength, bytesPerPixel) || IsFlat(samples, bands, rowLength, rowLength)))
            return PngPredictorChoice.Undecided;

        var unfiltered = new LengthStream();
        using (var zlib = new ZLibStream(unfiltered, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var band = 0; band < bandCount; band++)
            {
                zlib.Write(samples.Slice(bands.GetFirstRow(band) * rowLength, bandRows * rowLength));
            }
        }

        // Samples that compress very well are compressed fast both ways: the rest of the sample would cost more than it saves
        var minDetailedLength = (long)bandCount * bandRows * rowLength * (isLarge ? LargeMinCompressedRatio : MinCompressedRatio);
        if (unfiltered.Length < minDetailedLength)
            return PngPredictorChoice.Undecided;

        var predicted = GetPredictedLength(samples, bands, rowLength, bytesPerPixel, ZLibCompressionStrategy.Default);
        var (smallest, largest) = (Math.Min(unfiltered.Length, predicted), Math.Max(unfiltered.Length, predicted));
        var isDetailed = smallest >= minDetailedLength;
        var isDecided = isDetailed ? smallest <= largest * MaxSizeRatio : !isLarge && smallest <= largest * ClearSizeRatio;
        if (!isDecided)
            return PngPredictorChoice.Undecided;

        if (predicted > unfiltered.Length)
            return new PngPredictorChoice(PngPredictorCandidates.Unfiltered, ZLibCompressionStrategy.Default, bands, unfiltered.Length);

        if (isDetailed)
        {
            var huffmanOnly = GetPredictedLength(samples, bands, rowLength, bytesPerPixel, ZLibCompressionStrategy.HuffmanOnly);
            if (huffmanOnly <= predicted * MaxHuffmanOnlyRatio)
                return new PngPredictorChoice(PngPredictorCandidates.Png, ZLibCompressionStrategy.HuffmanOnly, bands, huffmanOnly);
        }

        return new PngPredictorChoice(PngPredictorCandidates.Png, ZLibCompressionStrategy.Default, bands, predicted);
    }

    /// <summary>Gets the options of the compression of the samples after the PNG predictors: the level is the one of <see cref="CompressionLevel.Optimal"/>.</summary>
    public static ZLibCompressionOptions GetCompressionOptions(ZLibCompressionStrategy strategy) => new() { CompressionLevel = 6, CompressionStrategy = strategy };

    /// <summary>Tells whether most bytes of the bands are the ones at a distance before them: a pixel, or a row.</summary>
    private static bool IsFlat(ReadOnlySpan<byte> samples, PngPredictorBands bands, int rowLength, int distance)
    {
        var bandLength = bands.RowCount * rowLength;
        var count = 0L;
        for (var band = 0; band < bands.Count; band++)
        {
            var bytes = samples.Slice(bands.GetFirstRow(band) * rowLength, bandLength);
            count += CountEqual(bytes[distance..], bytes[..^distance]);
        }

        return count >= (long)bands.Count * (bandLength - distance) * MinFlatRatio;
    }

    /// <summary>Counts the bytes that are the same at the same position of two spans of the same length.</summary>
    internal static int CountEqual(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        var count = 0;
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= left.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
            {
                var equal = Vector128.Equals(Vector128.Create(left.Slice(i, Vector128<byte>.Count)), Vector128.Create(right.Slice(i, Vector128<byte>.Count)));
                count += BitOperations.PopCount(equal.ExtractMostSignificantBits());
            }
        }

        for (; i < left.Length; i++)
        {
            if (left[i] == right[i])
            {
                count++;
            }
        }

        return count;
    }

    private static long GetPredictedLength(ReadOnlySpan<byte> samples, PngPredictorBands bands, int rowLength, int bytesPerPixel, ZLibCompressionStrategy strategy)
    {
        var length = new LengthStream();
        using (var zlib = new ZLibStream(length, GetCompressionOptions(strategy), leaveOpen: true))
        {
            for (var band = 0; band < bands.Count; band++)
            {
                Predictor.EncodePng(samples, bands.GetFirstRow(band), bands.RowCount, rowLength, bytesPerPixel, zlib);
            }
        }

        return length.Length;
    }
}
