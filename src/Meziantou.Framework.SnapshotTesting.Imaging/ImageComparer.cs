using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.SnapshotTesting.Imaging;

/// <summary>
/// Compares image snapshots by their pixels, exactly or by similarity when <see cref="ImageComparisonSettings"/> sets a
/// threshold. Every format <c>Meziantou.Framework.Imaging</c> decodes is supported. Every frame is compared: the frames of
/// an animation, the pages of a TIFF file, the images of a PNM file, the representations of an ICO or CUR file and the
/// surfaces of a DDS or KTX 2.0 texture. The timing of an animation is compared too: the duration of its frames and the number
/// of times it plays, unless <see cref="ImageComparisonSettings.IgnoreAnimationTiming"/> is set.
/// </summary>
/// <remarks>
/// The metadata is not compared: orientation, color profile, transfer function, resolution, cursor hotspots, EXIF and XMP
/// profiles, and texts. Two files that store the same pixels with another orientation or another color profile are equal.
/// </remarks>
public sealed class ImageComparer(ImageComparisonSettings? settings = null) : ISnapshotComparer
{
    private const int Ssimulacra2MinimumSize = 8;

    internal static ImageComparer Instance { get; } = new();

    /// <inheritdoc/>
    public bool Equals(SnapshotData expected, SnapshotData actual) => Equals(expected, actual, out _);

    /// <inheritdoc/>
    public bool Equals(SnapshotData expected, SnapshotData actual, out string? mismatchReason)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        mismatchReason = null;

        // Identical bytes decode to identical pixels, so an exact comparison matches, SSIM is 1.0, PSNR is infinite,
        // SSIMULACRA 2 is 100, and the Butteraugli and hash distances are 0 - every configured threshold is satisfied. This is the case for every passing image snapshot test, and it
        // avoids decoding both images.
        if (expected.Data.AsSpan().SequenceEqual(actual.Data))
            return true;

        // The bytes differ and a snapshot that is not a decodable image does not match
        using var expectedImage = TryLoad(expected, "expected", ref mismatchReason);
        if (expectedImage is null)
            return false;

        using var actualImage = TryLoad(actual, "actual", ref mismatchReason);
        if (actualImage is null)
            return false;

        var frameCount = expectedImage.Frames.Count;
        if (frameCount != actualImage.Frames.Count)
        {
            mismatchReason = ImageMismatchReasons.DifferentFrameCounts(frameCount, actualImage.Frames.Count);
            return false;
        }

        if (GetFrameMismatch(expectedImage, actualImage) is { } mismatch)
        {
            mismatchReason = ImageMismatchReasons.InFrame(mismatch.Index, frameCount, mismatch.Reason);
        }

        if (mismatchReason is null && settings is not { IgnoreAnimationTiming: true })
        {
            mismatchReason = GetTimingMismatch(expectedImage, actualImage);
        }

        return mismatchReason is null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The PNG file is only created when <see cref="ImageComparisonSettings.GenerateDiffImage"/> is set. It shows the first frame
    /// that does not match, as <see cref="ImageComparisonSettings.DiffImageOptions"/> describes: by default, the expected image,
    /// faded, with the pixels that differ in red.
    /// </remarks>
    public SnapshotData? CreateDiff(SnapshotData expected, SnapshotData actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        if (settings is not { GenerateDiffImage: true })
            return null;

        try
        {
            using var expectedImage = DecodedSnapshot.Load(expected.Data);
            using var actualImage = DecodedSnapshot.Load(actual.Data);
            if (GetIndexOfFrameToDraw(expectedImage, actualImage) is not { } index)
                return null;

            var options = settings.DiffImageOptions ?? new DifferenceMapOptions();
            using var map = expectedImage.Frames[index].Size == actualImage.Frames[index].Size
                ? ImageSimilarity.CreateDifferenceMap(expectedImage.Frames[index], actualImage.Frames[index], options)
                : CreateDifferenceMapOfDifferentSizes(expectedImage, actualImage, index, options);

            using var stream = new MemoryStream();
            map.Save(stream, new PngEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
            return new SnapshotData("png", stream.ToArray());
        }
        catch (Exception ex) when (ex is ImageException or NotSupportedException)
        {
            // The mismatch is reported without the image: a snapshot cannot be decoded, a sample is not a number, or the map
            // exceeds a limit
            return null;
        }
    }

    /// <summary>Gets the frame that <see cref="Equals(SnapshotData, SnapshotData, out string?)"/> reports, or <see langword="null"/> when the frames match.</summary>
    private int? GetIndexOfFrameToDraw(DecodedSnapshot expected, DecodedSnapshot actual)
    {
        // The snapshots do not match, so there is no need to compute the measures again to find the frame
        if (expected.Frames.Count is 1 && actual.Frames.Count is 1)
            return 0;

        return GetFrameMismatch(expected, actual)?.Index;
    }

    /// <summary>Draws the map of two frames aligned at the top left. The area that only one of them covers is entirely different.</summary>
    private static Image<Rgba32> CreateDifferenceMapOfDifferentSizes(DecodedSnapshot expected, DecodedSnapshot actual, int index, DifferenceMapOptions options)
    {
        var expectedSize = expected.Frames[index].Size;
        var actualSize = actual.Frames[index].Size;
        var width = Math.Max(expectedSize.Width, actualSize.Width);
        var height = Math.Max(expectedSize.Height, actualSize.Height);

        using var expectedCanvas = CreateCanvas(expected, index, width, height);
        using var actualCanvas = CreateCanvas(actual, index, width, height);
        var map = ImageSimilarity.CreateDifferenceMap(expectedCanvas.Frames[0], actualCanvas.Frames[0], options);

        // The other kinds are gray levels, where white is the largest difference and black is none
        var isHighlight = options.Kind is DifferenceMapKind.Highlight;
        var highlight = options.HighlightColor;
        var differentColor = isHighlight ? new Rgba32(highlight.R, highlight.G, highlight.B) : Colors.White;
        var emptyColor = isHighlight ? default : Colors.Black;

        // The pixels of this area can be transparent, as the rest of the canvas is
        map.Frames[0].ProcessPixelRows((Expected: expectedSize, Actual: actualSize, DifferentColor: differentColor, EmptyColor: emptyColor), static (pixels, state) =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                var expectedWidth = y < state.Expected.Height ? state.Expected.Width : 0;
                var actualWidth = y < state.Actual.Height ? state.Actual.Width : 0;
                var row = pixels.GetRowSpan(y);
                row[Math.Min(expectedWidth, actualWidth)..Math.Max(expectedWidth, actualWidth)].Fill(state.DifferentColor);
                row[Math.Max(expectedWidth, actualWidth)..].Fill(state.EmptyColor);
            }
        });

        return map;
    }

    /// <summary>Copies a frame at the top left of a transparent image. The pixels are floating-point numbers to keep the samples of every format.</summary>
    private static Image<RgbaFloat> CreateCanvas(DecodedSnapshot snapshot, int index, int width, int height)
    {
        using var converted = snapshot.ConvertTo<RgbaFloat>();
        var canvas = new Image<RgbaFloat>(width, height);
        try
        {
            ((ImageFrame<RgbaFloat>)converted.Frames[index]).ProcessPixelRows(canvas.Frames[0], static (source, destinationFrame) =>
            {
                destinationFrame.ProcessPixelRows(new RowsSource<RgbaFloat>(source), static (destination, state) =>
                {
                    for (var y = 0; y < state.Source.Height; y++)
                    {
                        state.Source.GetRowSpan(y).CopyTo(destination.GetRowSpan(y));
                    }
                });
            });

            return canvas;
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }

    /// <summary>Compares the size, then the content, of the frames that both snapshots have, and returns the first mismatch.</summary>
    private FrameMismatch? GetFrameMismatch(DecodedSnapshot expected, DecodedSnapshot actual)
    {
        for (var i = 0; i < Math.Min(expected.Frames.Count, actual.Frames.Count); i++)
        {
            var expectedFrame = expected.Frames[i];
            var actualFrame = actual.Frames[i];
            if (expectedFrame.Size != actualFrame.Size)
                return new FrameMismatch(i, ImageMismatchReasons.DifferentSizes(expectedFrame.Width, expectedFrame.Height, actualFrame.Width, actualFrame.Height));
        }

        return settings is null || !settings.HasSimilarityThreshold
            ? GetPixelMismatch(expected, actual, ImageMismatchReasons.DifferentPixels)
            : GetSimilarityMismatch(settings, expected, actual);
    }

    /// <summary>Compares the pixels exactly, and returns the reason of the first mismatch.</summary>
    private static FrameMismatch? GetPixelMismatch(DecodedSnapshot expected, DecodedSnapshot actual, string reason)
    {
        int index;
        if (expected.HasFloatingPointSamples || actual.HasFloatingPointSamples)
        {
            // The samples can be outside [0, 1], which the integer pixels cannot store
            index = IndexOfDifferentFrame<RgbaFloat>(expected, actual);
        }
        else if (expected.HasHighPrecisionSamples || actual.HasHighPrecisionSamples)
        {
            // An 8-bit sample v is the 16-bit sample v × 257, so an 8-bit image equals a 16-bit one only when every 16-bit
            // sample is exactly that
            index = IndexOfDifferentFrame<Rgba64>(expected, actual);
        }
        else
        {
            index = IndexOfDifferentFrame<Rgba32>(expected, actual);
        }

        return index < 0 ? null : new FrameMismatch(index, reason);
    }

    /// <summary>Compares the frames with the thresholds of the settings, and returns the reason of the first mismatch.</summary>
    private static FrameMismatch? GetSimilarityMismatch(ImageComparisonSettings settings, DecodedSnapshot expected, DecodedSnapshot actual)
    {
        for (var i = 0; i < Math.Min(expected.Frames.Count, actual.Frames.Count); i++)
        {
            List<string>? reasons;
            try
            {
                reasons = GetSimilarityMismatches(settings, expected.Frames[i], actual.Frames[i]);
            }
            catch (UnsupportedImageFeatureException)
            {
                // The measures are defined for samples from 0 to 1, which a high dynamic range image exceeds
                return GetPixelMismatch(expected, actual, ImageMismatchReasons.DifferentPixelsWithoutSimilarity);
            }

            if (reasons is not null)
                return new FrameMismatch(i, string.Join(' ', reasons));
        }

        return null;
    }

    /// <summary>Compares the durations of the frames and the number of plays of the animations. The images have the same number of frames.</summary>
    private static string? GetTimingMismatch(DecodedSnapshot expected, DecodedSnapshot actual)
    {
        // Only an animation has several frames in one image: the pages and the representations are separate images
        if (expected.Images is not [{ Frames.Count: > 1 } expectedImage] || actual.Images is not [{ } actualImage])
            return null;

        var frameCount = expectedImage.Frames.Count;
        for (var i = 0; i < frameCount; i++)
        {
            var expectedDuration = expectedImage.Frames[i].Metadata.Duration;
            var actualDuration = actualImage.Frames[i].Metadata.Duration;
            if (expectedDuration != actualDuration)
                return ImageMismatchReasons.InFrame(i, frameCount, ImageMismatchReasons.DifferentDurations(expectedDuration, actualDuration));
        }

        var expectedPlays = expectedImage.Animation?.TotalPlays;
        var actualPlays = actualImage.Animation?.TotalPlays;
        return expectedPlays == actualPlays ? null : ImageMismatchReasons.DifferentPlays(expectedPlays, actualPlays);
    }

    /// <summary>Evaluates every configured check, so the message reports all the ones that failed.</summary>
    private static List<string>? GetSimilarityMismatches(ImageComparisonSettings settings, ImageFrame expected, ImageFrame actual)
    {
        List<string>? reasons = null;
        if (settings.SimilarityThreshold is { } similarityThreshold)
        {
            var ssim = ImageSimilarity.ComputeSsim(expected, actual);
            if (ssim < similarityThreshold)
            {
                (reasons ??= []).Add(ImageMismatchReasons.SimilarityBelowThreshold(ssim, similarityThreshold));
            }
        }

        if (settings.DHashThreshold is { } dHashThreshold)
        {
            var distance = ImageSimilarity.ComputeDifferenceHashDistance(expected, actual);
            if (distance > dHashThreshold)
            {
                (reasons ??= []).Add(ImageMismatchReasons.DHashAboveThreshold(distance, dHashThreshold));
            }
        }

        if (settings.PHashThreshold is { } pHashThreshold)
        {
            var distance = ImageSimilarity.ComputePerceptualHashDistance(expected, actual);
            if (distance > pHashThreshold)
            {
                (reasons ??= []).Add(ImageMismatchReasons.PHashAboveThreshold(distance, pHashThreshold));
            }
        }

        if (settings.PsnrThreshold is { } psnrThreshold)
        {
            var psnr = ImageSimilarity.ComputePsnr(expected, actual);
            if (psnr < psnrThreshold)
            {
                (reasons ??= []).Add(ImageMismatchReasons.PsnrBelowThreshold(psnr, psnrThreshold));
            }
        }

        if (settings.Ssimulacra2Threshold is { } ssimulacra2Threshold)
        {
            if (expected.Width < Ssimulacra2MinimumSize || expected.Height < Ssimulacra2MinimumSize)
            {
                // Too small for the metric: identical premultiplied pixels and alpha are the only match
                if (!double.IsPositiveInfinity(ImageSimilarity.ComputePsnr(expected, actual)))
                {
                    (reasons ??= []).Add(ImageMismatchReasons.Ssimulacra2SmallImagesDiffer);
                }
            }
            else
            {
                var score = ImageSimilarity.ComputeSsimulacra2(expected, actual);
                if (score < ssimulacra2Threshold)
                {
                    (reasons ??= []).Add(ImageMismatchReasons.Ssimulacra2BelowThreshold(score, ssimulacra2Threshold));
                }
            }
        }

        if (settings.ButteraugliThreshold is { } butteraugliThreshold)
        {
            var distance = ImageSimilarity.ComputeButteraugliDistance(expected, actual).MaxDistance;
            if (distance > butteraugliThreshold)
            {
                (reasons ??= []).Add(ImageMismatchReasons.ButteraugliAboveThreshold(distance, butteraugliThreshold));
            }
        }

        return reasons;
    }

    /// <summary>Gets the index of the first frame whose pixels differ, or -1. Fully transparent pixels are equal whatever color they hide.</summary>
    internal static int IndexOfDifferentFrame<TPixel>(DecodedSnapshot expected, DecodedSnapshot actual)
        where TPixel : unmanaged, IEquatable<TPixel>
    {
        using var expectedPixels = expected.ConvertTo<TPixel>();
        using var actualPixels = actual.ConvertTo<TPixel>();
        for (var i = 0; i < Math.Min(expectedPixels.Frames.Count, actualPixels.Frames.Count); i++)
        {
            if (!AreFramesEqual((ImageFrame<TPixel>)expectedPixels.Frames[i], (ImageFrame<TPixel>)actualPixels.Frames[i]))
                return i;
        }

        return -1;
    }

    /// <summary>Compares the pixels of two frames of the same size in place, row by row.</summary>
    private static bool AreFramesEqual<TPixel>(ImageFrame<TPixel> expected, ImageFrame<TPixel> actual)
        where TPixel : unmanaged, IEquatable<TPixel>
    {
        var equal = true;
        expected.ProcessPixelRows(new FrameComparison<TPixel>(actual, ref equal), static (expectedPixels, state) =>
        {
            state.Actual.ProcessPixelRows(new RowsComparison<TPixel>(expectedPixels, ref state.Equal), static (actualPixels, state) =>
            {
                for (var y = 0; y < actualPixels.Height; y++)
                {
                    if (!AreRowsEqual(state.Expected.GetRowSpan(y), actualPixels.GetRowSpan(y)))
                    {
                        state.Equal = false;
                        return;
                    }
                }
            });
        });

        return equal;
    }

    private static bool AreRowsEqual<TPixel>(ReadOnlySpan<TPixel> expected, ReadOnlySpan<TPixel> actual)
        where TPixel : unmanaged, IEquatable<TPixel>
    {
        // Equal pixels are the common case; fully transparent pixels hiding different colors are rare
        if (expected.SequenceEqual(actual))
            return true;

        for (var x = 0; x < expected.Length; x++)
        {
            if (!NormalizeTransparentPixel(expected[x]).Equals(NormalizeTransparentPixel(actual[x])))
                return false;
        }

        return true;
    }

    private static TPixel NormalizeTransparentPixel<TPixel>(TPixel pixel)
        where TPixel : unmanaged
    {
        return pixel switch
        {
            Rgba32 { A: 0 } => default,
            Rgba64 { A: 0 } => default,
            RgbaFloat { A: 0 } => default,
            _ => pixel,
        };
    }

    private static DecodedSnapshot? TryLoad(SnapshotData snapshot, string name, ref string? mismatchReason)
    {
        try
        {
            return DecodedSnapshot.Load(snapshot.Data);
        }
        catch (Exception ex) when (ex is ImageException or NotSupportedException)
        {
            mismatchReason = ImageMismatchReasons.CannotDecode(name, ex);
            return null;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FrameMismatch(int Index, string Reason);

    private readonly ref struct RowsSource<TPixel>(PixelAccessor<TPixel> source)
        where TPixel : unmanaged
    {
        public PixelAccessor<TPixel> Source { get; } = source;
    }

    private readonly ref struct FrameComparison<TPixel>(ImageFrame<TPixel> actual, ref bool equal)
        where TPixel : unmanaged
    {
        public ImageFrame<TPixel> Actual { get; } = actual;

        public readonly ref bool Equal = ref equal;
    }

    private readonly ref struct RowsComparison<TPixel>(PixelAccessor<TPixel> expected, ref bool equal)
        where TPixel : unmanaged
    {
        public PixelAccessor<TPixel> Expected { get; } = expected;

        public readonly ref bool Equal = ref equal;
    }
}
