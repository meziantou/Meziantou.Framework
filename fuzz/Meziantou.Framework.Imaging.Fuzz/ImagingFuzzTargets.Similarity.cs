using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>The alphas that premultiplication treats specially: transparent, opaque, and the roundings around the middle.</summary>
    private static readonly byte[] SimilarityAlphas = [0, 1, 127, 128, 254, 255];

    /// <summary>
    /// The similarity metrics of two frames read from the input: SSIM at 8 and 16 bits, the SSIM difference map, PSNR, the
    /// difference and perceptual hash distances, Butteraugli and SSIMULACRA 2 (from 8×8), whose vectorized kernels must keep
    /// the invariants of the scores. The scores are numbers in their ranges, PSNR and the hash distances are symmetric, and
    /// identical frames get the scores of identical frames: an SSIM of exactly 1, a map of black pixels, an infinite PSNR,
    /// hash distances of 0, a Butteraugli distance of 0 and a SSIMULACRA 2 score of 100. Floating-point frames compared as
    /// fractions may hold samples that are not finite: the comparison fails with
    /// <see cref="UnsupportedImageFeatureException"/> then, and only then. The input is a byte of width and one of height
    /// (1 to 40), a byte of options (bit 0: floating-point frames, bit 1: translucent, bit 2: the second frame is the first
    /// one, bit 3: the second frame is the first one with a few pixels changed), then the bytes of the pixels: the first
    /// frame, then the second one (or its changes), repeated when the input is shorter.
    /// </summary>
    [FuzzTarget("imaging-similarity")]
    [FuzzSeedSource(nameof(GetSimilaritySeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SimilarityTarget(byte widthByte, byte heightByte, byte flags, ReadOnlySpan<byte> data)
    {
        var width = 1 + (widthByte % 40);
        var height = 1 + (heightByte % 40);
        if ((flags & 1) != 0)
        {
            CheckFloatingPointSimilarity(width, height, data);
            return;
        }

        var translucent = (flags & 2) != 0;
        var pixelCount = width * height;
        var expectedPixels = new Rgba32[pixelCount];
        var position = 0;
        for (var i = 0; i < pixelCount; i++)
        {
            expectedPixels[i] = ReadSimilarityPixel(data, ref position, translucent);
        }

        var actualPixels = (Rgba32[])expectedPixels.Clone();
        if ((flags & 4) == 0)
        {
            var related = (flags & 8) != 0;
            for (var i = 0; i < pixelCount; i++)
            {
                // A related frame changes about one pixel out of ten
                if (!related || (ReadSimilarityByte(data, ref position) % 10) == 0)
                {
                    actualPixels[i] = ReadSimilarityPixel(data, ref position, translucent);
                }
            }
        }

        var identical = actualPixels.AsSpan().SequenceEqual(expectedPixels);
        using var expectedImage = Image.ImportPixelData<Rgba32>(expectedPixels, width, height);
        using var actualImage = Image.ImportPixelData<Rgba32>(actualPixels, width, height);
        using var expectedWide = expectedImage.CloneAs<Rgba64>();
        using var actualWide = actualImage.CloneAs<Rgba64>();
        var expected = expectedImage.Frames[0];
        var actual = actualImage.Frames[0];

        var ssim = ImageSimilarity.ComputeSsim(expected, actual);
        var wideSsim = ImageSimilarity.ComputeSsim(expectedWide.Frames[0], actualWide.Frames[0], new ImageSimilarityOptions { Precision = SimilarityPrecision.SixteenBit });
        CheckSimilarityRange("SSIM", ssim, -1, 1);
        CheckSimilarityRange("16-bit SSIM", wideSsim, -1, 1);
        FuzzAssert.True(!identical || (ssim == 1 && wideSsim == 1), $"Identical frames have an SSIM of {ssim} and a 16-bit SSIM of {wideSsim}");

        using (var map = ImageSimilarity.CreateDifferenceMap(expected, actual, new DifferenceMapOptions { Kind = DifferenceMapKind.Ssim }))
        {
            FuzzAssert.True(map.Width == width && map.Height == height, $"The SSIM map is {map.Width}×{map.Height} for frames of {width}×{height}");
            var frame = map.Frames[0];
            for (var y = 0; y < map.Height; y++)
            {
                for (var x = 0; x < map.Width; x++)
                {
                    var pixel = frame[x, y];
                    FuzzAssert.True(pixel.A == byte.MaxValue && pixel.R == pixel.G && pixel.G == pixel.B && (!identical || pixel.R == 0), $"The pixel ({x}, {y}) of the SSIM map is {pixel} (identical frames: {identical})");
                }
            }
        }

        var butteraugli = ImageSimilarity.ComputeButteraugliDistance(expected, actual);
        CheckSimilarityRange("Butteraugli distance", butteraugli.MaxDistance, 0, double.MaxValue);
        CheckSimilarityRange("Butteraugli 3-norm", butteraugli.PNorm3, 0, double.MaxValue);
        FuzzAssert.True(!identical || (butteraugli.MaxDistance == 0 && butteraugli.PNorm3 == 0), $"Identical frames have a Butteraugli distance of {butteraugli.MaxDistance} (3-norm {butteraugli.PNorm3})");

        var psnr = ImageSimilarity.ComputePsnr(expected, actual);
        CheckSimilarityRange("PSNR", psnr, 0, double.PositiveInfinity);
        var reversePsnr = ImageSimilarity.ComputePsnr(actual, expected);
        FuzzAssert.True(psnr == reversePsnr || (double.IsNaN(psnr) && double.IsNaN(reversePsnr)), $"The frames have a PSNR of {psnr}, and of {reversePsnr} in the other order");
        FuzzAssert.True(!identical || double.IsPositiveInfinity(psnr), $"Identical frames have a PSNR of {psnr}");

        foreach (var perceptual in (ReadOnlySpan<bool>)[false, true])
        {
            var distance = perceptual ? ImageSimilarity.ComputePerceptualHashDistance(expected, actual) : ImageSimilarity.ComputeDifferenceHashDistance(expected, actual);
            var reverse = perceptual ? ImageSimilarity.ComputePerceptualHashDistance(actual, expected) : ImageSimilarity.ComputeDifferenceHashDistance(actual, expected);
            FuzzAssert.True(distance is >= 0 and <= 64 && distance == reverse && (!identical || distance == 0), $"The frames have a {(perceptual ? "pHash" : "dHash")} distance of {distance}, and of {reverse} in the other order (identical: {identical})");
        }

        if (width < 8 || height < 8)
            return;

        var ssimulacra2 = ImageSimilarity.ComputeSsimulacra2(expected, actual);
        CheckSimilarityRange("SSIMULACRA 2", ssimulacra2, double.MinValue, 100);
        FuzzAssert.True(!identical || ssimulacra2 == 100, $"Identical frames have a SSIMULACRA 2 score of {ssimulacra2}");
    }

    private static void CheckFloatingPointSimilarity(int width, int height, ReadOnlySpan<byte> data)
    {
        var finite = true;
        var position = 0;
        using var expectedImage = new Image<RgbaFloat>(width, height);
        using var actualImage = new Image<RgbaFloat>(width, height);
        foreach (var image in (ReadOnlySpan<Image<RgbaFloat>>)[expectedImage, actualImage])
        {
            var frame = image.Frames[0];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var pixel = new RgbaFloat(ReadSimilaritySample(data, ref position), ReadSimilaritySample(data, ref position), ReadSimilaritySample(data, ref position), ReadSimilaritySample(data, ref position));
                    finite &= float.IsFinite(pixel.R) && float.IsFinite(pixel.G) && float.IsFinite(pixel.B) && float.IsFinite(pixel.A);
                    frame[x, y] = pixel;
                }
            }
        }

        var expected = expectedImage.Frames[0];
        var actual = actualImage.Frames[0];
        try
        {
            _ = ImageSimilarity.ComputeSsim(expected, actual, new ImageSimilarityOptions { Precision = SimilarityPrecision.FloatingPoint });
            using var map = ImageSimilarity.CreateDifferenceMap(expected, actual, new DifferenceMapOptions { Kind = DifferenceMapKind.Ssim });
        }
        catch (UnsupportedImageFeatureException) when (!finite)
        {
            return;
        }

        FuzzAssert.True(finite, "Frames with samples that are not finite were compared");
    }

    private static void CheckSimilarityRange(string name, double value, double minimum, double maximum)
        => FuzzAssert.True(!double.IsNaN(value) && value >= minimum - 1e-9 && value <= maximum + 1e-9, $"{name} is {value}, outside [{minimum}, {maximum}]");

    /// <summary>Reads the byte at a position of the input, which repeats when it is shorter (0 when it is empty).</summary>
    private static byte ReadSimilarityByte(ReadOnlySpan<byte> data, ref int position) => data.IsEmpty ? (byte)0 : data[position++ % data.Length];

    private static Rgba32 ReadSimilarityPixel(ReadOnlySpan<byte> data, ref int position, bool translucent)
    {
        var r = ReadSimilarityByte(data, ref position);
        var g = ReadSimilarityByte(data, ref position);
        var b = ReadSimilarityByte(data, ref position);
        var a = ReadSimilarityByte(data, ref position);
        return new Rgba32(r, g, b, translucent ? FuzzReader.Pick(SimilarityAlphas, a) : byte.MaxValue);
    }

    /// <summary>A floating-point sample: a 16-bit fraction mostly, sometimes NaN, an infinity, -0 or an integer outside [0, 1].</summary>
    private static float ReadSimilaritySample(ReadOnlySpan<byte> data, ref int position)
    {
        var high = ReadSimilarityByte(data, ref position);
        var low = ReadSimilarityByte(data, ref position);
        return (high % 40) switch
        {
            0 => float.NaN,
            1 => float.PositiveInfinity,
            2 => -0f,
            3 => (sbyte)low * 8,
            _ => ((high << 8) | low) / 65535f,
        };
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSimilaritySeeds()
    {
        // Opaque and translucent frames, identical, with a few changes and unrelated, from 1×1 to the size of SSIMULACRA 2
        byte[] gradient = [.. Enumerable.Range(0, 256).Select(i => (byte)(i * 37))];
        yield return ("identical-16x16", [15, 15, 4, .. gradient]);
        yield return ("related-12x9", [11, 8, 8, .. gradient]);
        yield return ("unrelated-8x8", [7, 7, 0, .. gradient]);
        yield return ("translucent-related-10x10", [9, 9, 10, .. gradient]);
        yield return ("translucent-identical-3x2", [2, 1, 6, 0, 0, 0, 0, 255, 255, 255, 1, 128, 64, 32, 127]);
        yield return ("single-pixel", [0, 0, 0, 10, 20, 30, 255, 30, 20, 10, 255]);
        yield return ("flat-40x40", [39, 39, 4, 128]);
        yield return ("floating-point-finite", [5, 4, 1, 10, 200, 20, 100, 30, 50, 50, 25]);
        yield return ("floating-point-not-finite", [3, 3, 1, 0, 0, 1, 0, 2, 0, 3, 200, 100, 100]);
    }
}
