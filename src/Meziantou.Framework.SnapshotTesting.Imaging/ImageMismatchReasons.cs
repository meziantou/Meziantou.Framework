using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.SnapshotTesting.Imaging;

/// <summary>The descriptions of image mismatches, shown under the changed file in the assertion message.</summary>
internal static class ImageMismatchReasons
{
    public const string DifferentPixels = "The images have different pixels.";

    public const string DifferentPixelsWithoutSimilarity = "The images have different pixels, and samples outside the 0 to 1 range that the similarity measures support.";

    /// <param name="snapshot"><c>expected</c> or <c>actual</c>.</param>
    public static string CannotDecode(string snapshot, Exception error)
    {
        return $"The {snapshot} snapshot cannot be decoded as an image: {error.Message}";
    }

    public static string DifferentFrameCounts(int expectedCount, int actualCount)
    {
        return string.Create(CultureInfo.InvariantCulture, $"The images have a different number of frames: expected {expectedCount}, actual {actualCount}.");
    }

    public static string DifferentSizes(int expectedWidth, int expectedHeight, int actualWidth, int actualHeight)
    {
        return string.Create(CultureInfo.InvariantCulture, $"The images have different sizes: expected {expectedWidth}x{expectedHeight}, actual {actualWidth}x{actualHeight}.");
    }

    public static string DifferentDurations(FrameDuration expected, FrameDuration actual)
    {
        return string.Create(CultureInfo.InvariantCulture, $"The frames have different durations: expected {expected.TotalMilliseconds:0.###} ms, actual {actual.TotalMilliseconds:0.###} ms.");
    }

    /// <param name="expected">The number of times the animation plays, or <see langword="null"/> when it never stops.</param>
    /// <param name="actual">The number of times the animation plays, or <see langword="null"/> when it never stops.</param>
    public static string DifferentPlays(int? expected, int? actual)
    {
        return $"The animations do not play the same number of times: expected {Format(expected)}, actual {Format(actual)}.";

        static string Format(int? plays) => plays is { } count ? count.ToString(CultureInfo.InvariantCulture) : "infinite";
    }

    public static string SimilarityBelowThreshold(double score, float threshold)
    {
        // Rounded down, so a score just below the threshold is never displayed as equal to it
        var displayedScore = Math.Floor(score * 1_000_000) / 1_000_000;
        return string.Create(CultureInfo.InvariantCulture, $"The SSIM score {displayedScore:0.######} is below the threshold {threshold}.");
    }

    public static string DHashAboveThreshold(int distance, int threshold)
    {
        return string.Create(CultureInfo.InvariantCulture, $"The dHash distance {distance} is above the threshold {threshold}.");
    }

    public static string PHashAboveThreshold(int distance, int threshold)
    {
        return string.Create(CultureInfo.InvariantCulture, $"The pHash distance {distance} is above the threshold {threshold}.");
    }

    public static string PsnrBelowThreshold(double psnr, double threshold)
    {
        // Rounded down, so a ratio just below the threshold is never displayed as equal to it
        var displayedPsnr = Math.Floor(psnr * 1_000) / 1_000;
        return string.Create(CultureInfo.InvariantCulture, $"The PSNR {displayedPsnr:0.###} dB is below the threshold {threshold} dB.");
    }

    public static string Ssimulacra2BelowThreshold(double score, double threshold)
    {
        var displayedScore = Math.Floor(score * 1_000) / 1_000;
        return string.Create(CultureInfo.InvariantCulture, $"The SSIMULACRA 2 score {displayedScore:0.###} is below the threshold {threshold}.");
    }

    public const string Ssimulacra2SmallImagesDiffer = "The images are smaller than 8x8 pixels, too small for SSIMULACRA 2, and their pixels differ.";

    public static string ButteraugliAboveThreshold(double distance, double threshold)
    {
        // Rounded up, so a distance just above the threshold is never displayed as equal to it
        var displayedDistance = Math.Ceiling(distance * 1_000_000) / 1_000_000;
        return string.Create(CultureInfo.InvariantCulture, $"The Butteraugli distance {displayedDistance:0.######} is above the threshold {threshold}.");
    }

    /// <summary>Prefixes the reason of a mismatch with the frame it was found in, when the images have several frames.</summary>
    public static string InFrame(int index, int count, string reason)
    {
        return count is 1 ? reason : string.Create(CultureInfo.InvariantCulture, $"Frame {index + 1} of {count}: {reason}");
    }
}
