using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The search of the AV1 encoder: palettes, intra block copy, the weights of the errors, and the refinement of the
/// samples of a still picture with subsampled chroma. The input is five bytes of options, then a page of samples that the frame repeats, with some
/// other samples in each repetition. The decoder reconstructs the planes that the encoder predicts the next blocks from, a
/// lossless frame is the source, and the weights of the errors are in their range.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private const int MaxAv1PageSide = 32;

    [FuzzTarget("imaging-av1-encoder")]
    [FuzzSeedSource(nameof(GetAv1EncoderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Av1EncoderTarget(byte options, byte qualityByte, byte widthByte, byte heightByte, byte pageByte, ReadOnlySpan<byte> data)
    {
        // The options: the effort, the chroma format and the bit depth; the quality; the width; the height; the page and
        // the samples that change

        // Intra block copy is for the frames of 16 superblocks of 64x64 samples: one row of them is the smallest frame, and
        // its search looks for blocks of at least 4 rows. The lossy search of the effort 9 costs about as much for each
        // superblock of a frame whatever its number of rows, since it also tries the blocks that end below the frame: 40 ms
        // for 4:2:2 samples and 12 ms for monochrome ones on arm64, which the instrumentation of the fuzzer multiplies by 20
        // to 50. Its wide frames have 4 to 8 rows and are monochrome when lossy (a 4:2:2 one took more than 30 s), the others
        // have at most 32x16 samples
        var effort = (options & 1) != 0 ? 9 : (options >> 1) & 7;
        var isHighestEffort = effort is 9;
        var isWide = (widthByte & 0x80) != 0;
        var width = isWide ? 961 + (widthByte & 63) : 1 + (widthByte & (isHighestEffort ? 31 : 127));
        var height = (isWide, isHighestEffort) switch
        {
            (true, true) => 4 + (heightByte % 5),
            (true, false) => 1 + (heightByte % 20),
            (false, true) => 1 + (heightByte % 16),
            (false, false) => 1 + (heightByte % 72),
        };
        var isLossless = qualityByte > 100;
        var format = (options >> 4) & 3;
        if (isWide && isHighestEffort && !isLossless)
        {
            format = 0;
        }

        var bitDepth = 8 + (2 * ((options >> 6) % 3));
        var isMonochrome = format is 0;
        var subsamplingX = format is 1 or 2 ? 1 : 0;
        var subsamplingY = format is 1 ? 1 : 0;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(Av1EncoderTarget));
        var settings = new Av1EncoderSettings(width, height, bitDepth, isMonochrome, subsamplingX, subsamplingY, ColorPrimaries: 1, TransferCharacteristics: 13, MatrixCoefficients: isLossless && format is 3 ? 0 : 6, FullRange: true, ChromaSamplePosition: 0, StillPicture: true, isLossless, isLossless ? 100 : qualityByte, effort)
        {
            // The alpha plane of a lossy image is lossless too, with a narrower search
            LossyImageAlpha = isLossless && (heightByte & 0x80) != 0,
        };
        using var encoder = new Av1Encoder(scope, settings);
        var max = (1 << bitDepth) - 1;
        var pageSide = 4 + (pageByte % (MaxAv1PageSide - 3));
        var changePeriod = (pageByte >> 5) * 37;
        for (var plane = 0; plane < (isMonochrome ? 1 : 3); plane++)
        {
            var buffer = encoder.GetSourcePlane(plane);
            var changes = 0;
            for (var y = 0; y < buffer.Height; y++)
            {
                var row = buffer.GetRow(y);
                for (var x = 0; x < row.Length; x++)
                {
                    var index = ((y % pageSide) * pageSide) + (x % pageSide) + plane;
                    if (changePeriod > 0 && ++changes % changePeriod == 0)
                        index += changes;

                    row[x] = (ushort)((data.IsEmpty ? 0 : data[index % data.Length]) * max / 255);
                }
            }
        }

        // The colors of a picture with subsampled chroma, whose samples the refiner chooses
        if (subsamplingX is 1 && !isLossless && (heightByte & 0x80) != 0)
        {
            var pictureSettings = new HeifPictureSettings(width, height, bitDepth, Monochrome: false, subsamplingX, subsamplingY, ColorPrimaries: 1, TransferCharacteristics: 13, MatrixCoefficients: (pageByte & 3) switch { 0 => 8, 1 => 1, 2 => 9, _ => 6 }, FullRange: (pageByte & 4) == 0, StillPicture: true, Lossless: false, qualityByte, effort, KeyFrameInterval: 0, PremultiplyAlpha: (pageByte & 8) != 0);
            using var refiner = new AvifColorRefiner(scope, pictureSettings);
            var pixels = new byte[4 * width];
            for (var y = 0; y < height; y++)
            {
                for (var i = 0; i < pixels.Length; i++)
                {
                    var index = ((y % pageSide) * pageSide) + ((i / 4) % pageSide) + (i & 3);
                    pixels[i] = data.IsEmpty ? (byte)0 : data[index % data.Length];
                }

                refiner.SetSourceRow(y, pixels, PixelFormat.Rgba32);
            }

            refiner.Apply(encoder.GetSourcePlane(0), encoder.GetSourcePlane(1), encoder.GetSourcePlane(2));
            for (var plane = 0; plane < 3; plane++)
            {
                var buffer = encoder.GetSourcePlane(plane);
                for (var y = 0; y < buffer.Height; y++)
                {
                    FuzzAssert.False(buffer.GetRow(y).ContainsAnyExceptInRange((ushort)0, (ushort)max), "A refined sample is out of range");
                }
            }
        }

        var luma = encoder.GetSourcePlane(0);
        var weights = new ushort[((width + 7) / 8) * ((height + 7) / 8)];
        Av1DistortionWeights.Compute(luma, bitDepth, weights);
        FuzzAssert.False(weights.AsSpan().ContainsAnyExceptInRange((ushort)((1 << Av1DistortionWeights.WeightBits) / 4), (ushort)(4 << Av1DistortionWeights.WeightBits)), "A weight is out of range");

        encoder.BeginFrame();
        while (!encoder.Encode(CancellationToken.None))
        {
        }

        var payload = encoder.Payload.ToArray();
        using var decoder = new Av1Decoder(scope);
        decoder.SetInput(payload, 0, payload.Length);
        var frame = decoder.DecodeNextOutputFrame(CancellationToken.None);
        FuzzAssert.True(frame is not null, "The output has no frame");
        try
        {
            for (var plane = 0; plane < frame.PlaneCount; plane++)
            {
                var decoded = frame.GetPlane(plane);
                var expected = isLossless ? encoder.GetSourcePlane(plane) : encoder.Reconstruction.GetPlane(plane);
                for (var y = 0; y < decoded.Height; y++)
                {
                    FuzzAssert.True(expected.GetRow(y).SequenceEqual(decoded.GetRow(y)), $"The row {y} of the plane {plane} is not the row that the encoder reconstructed");
                }
            }
        }
        finally
        {
            frame.Release();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAv1EncoderSeeds()
    {
        // The cases of the unit tests: the pages of a few colors that repeat, with and without other samples, lossy and
        // lossless, in every chroma format, and pages of many shades. The wide lossy frames of the effort 9 are coded
        // monochrome whatever the format of their name
        var page = new byte[MaxAv1PageSide * MaxAv1PageSide];
        var shades = new byte[MaxAv1PageSide * MaxAv1PageSide];
        var state = 12345u;
        for (var i = 0; i < page.Length; i++)
        {
            state = (state * 1103515245) + 12345;
            page[i] = ((state >> 16) % 3) switch
            {
                0 => 31,
                1 => 204,
                _ => 127,
            };
            shades[i] = (byte)(page[i] + ((state >> 20) % 12));
        }

        yield return ("copies-444", [0x31, 60, 0xA8, 15, 28, .. page]);
        yield return ("similar-444", [0x31, 40, 0xA8, 19, 28 | 0x40, .. page]);
        yield return ("similar-420-refined", [0x11, 75, 0xBF, 0x80 | 12, 24 | 0x40, .. page]);
        yield return ("shades-422-refined", [0x61, 60, 60, 0x80 | 33, 25, .. shades]);
        yield return ("similar-422-12-bits", [0xA1, 90, 0x80, 9, 20 | 0x20, .. page]);
        yield return ("similar-gray-10-bits", [0x41, 20, 0x90, 17, 28 | 0x60, .. page]);
        yield return ("copies-lossless", [0x3A, 200, 0xA8, 15, 28, .. page]);
        yield return ("copies-lossless-effort-9", [0x31, 200, 0xA8, 7, 28, .. page]);
        yield return ("similar-lossless", [0x3A, 200, 0xA8, 19, 28 | 0x40, .. page]);
        yield return ("similar-lossless-420-effort-1", [0x12, 200, 0xBF, 15, 24 | 0x40, .. page]);
        yield return ("similar-lossless-gray-10-bits", [0x4A, 200, 0x90, 17, 28 | 0x60, .. page]);
        yield return ("similar-lossless-alpha", [0x0A, 200, 0xA8, 0x80 | 11, 28 | 0x40, .. page]);
        yield return ("shades-lossless", [0x3A, 200, 127, 71, 28, .. shades]);
        yield return ("shades-lossless-wide-effort-7", [0x3E, 200, 0xA8, 19, 28, .. shades]);
        yield return ("shades-lossless-422-12-bits-effort-9", [0xA1, 200, 31, 15, 28, .. shades]);
        yield return ("shades-444", [0x31, 60, 69, 49, 28, .. shades]);
        yield return ("shades-420", [0x11, 85, 39, 23, 28, .. shades]);
        yield return ("shades-effort-4", [0x38, 50, 63, 63, 28, .. shades]);
        yield return ("copies-effort-5", [0x1A, 60, 0xA8, 15, 28, .. page]);
        yield return ("similar-effort-5", [0x3A, 40, 0xBF, 19, 28 | 0x40, .. page]);
        yield return ("similar-effort-6", [0x6C, 75, 0xA8, 19, 24 | 0x20, .. page]);
        yield return ("similar-effort-7", [0x3E, 30, 0xBF, 19, 28 | 0x60, .. page]);
        yield return ("shades-effort-5", [0x1A, 50, 127, 71, 28, .. shades]);
        yield return ("shades-effort-7", [0x3E, 50, 127, 71, 28, .. shades]);
        yield return ("similar-420", [0x11, 35, 31, 15, 20 | 0x40, .. page]);
        yield return ("similar-444-low-quality", [0x31, 5, 31, 15, 11 | 0x20, .. page]);
        yield return ("shades-gray-12-bits", [0x81, 30, 31, 15, 28, .. shades]);
        yield return ("shades-422-10-bits", [0x61, 20, 31, 15, 28 | 0x20, .. shades]);
        yield return ("flat", [0x31, 50, 33, 46, 0, 128]);
    }
}
