using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>The integer formats, whose 8-bit and 16-bit conversions the output is compared with.</summary>
    private static readonly PixelFormat[] WebPExactFormats =
    [
        PixelFormat.Rgba32, PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.Rgba64, PixelFormat.La16,
        PixelFormat.Bgr565, PixelFormat.A8, PixelFormat.Bgra32, PixelFormat.Rgb48,
    ];

    /// <summary>
    /// The WebP encoder options of the bit-depth reduction (<see cref="WebPEncoder.DitherBitDepthReduction"/>), of the lossy
    /// color conversion (<see cref="WebPEncoder.SharpYuv"/>) and of the output held for non-seekable streams. The input is an
    /// option byte (bit 0: lossy, bit 1: sharp YUV, bit 2: dithering, bits 4-7: quality), a byte of effort, then an image
    /// (see <see cref="CreateImage"/>). The output is the same on a seekable and a non-seekable stream, and the same when
    /// encoded twice; it has the frames and the size of the image, and its alpha is the nearest 8-bit alpha. Lossless output
    /// is the nearest 8-bit image without dithering; with dithering, every visible color component is within one 8-bit step
    /// of its 16-bit value, gray stays gray, and fully transparent pixels keep their nearest colors.
    /// </summary>
    [FuzzTarget("imaging-webp-encoder")]
    [FuzzSeedSource(nameof(GetWebPEncoderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void WebPEncoderTarget(byte options, byte effortByte, ReadOnlySpan<byte> data)
    {
        var effort = effortByte % 10;
        var lossy = (options & 1) != 0;
        var encoder = new WebPEncoder
        {
            Compression = lossy ? WebPCompression.Lossy : WebPCompression.Lossless,
            SharpYuv = (options & 2) != 0,
            DitherBitDepthReduction = (options & 4) != 0,
            AllowBitDepthReduction = true,
            Quality = (options >> 4) * 100 / 15,
            Effort = effort,
            MetadataHandling = MetadataHandling.Strip,
            FloatingPointConversion = new PixelConversionOptions { OutOfRangeSamples = OutOfRangeSampleHandling.Clip },
        };

        using var image = CreateImage(ref data, maxSide: 24);
        if (image.PosterFrame is not null)
        {
            // WebP has no poster frame
            FuzzAssert.True(Catch(() => Save(image, encoder)).Exception is UnsupportedImageFeatureException or ArgumentException, "A poster frame is rejected");
            return;
        }

        byte[]? output = null;
        var result = Catch(() => output = Save(image, encoder));
        if (output is null)
        {
            // Floating-point samples that are not numbers have no 16-bit value: documented, and the same for every destination
            FuzzAssert.True(result.Exception is UnsupportedImageFeatureException, $"Unexpected {result.Exception?.GetType()}");
            using var stream = new NonSeekableStream();
            FuzzAssert.Equal(result.Exception?.GetType(), Catch(() => image.Save(stream, encoder)).Exception?.GetType(), "The non-seekable output fails differently");
            return;
        }

        var seekable = output;
        FuzzAssert.True(Save(image, encoder).AsSpan().SequenceEqual(seekable), "The encoding is not deterministic");
        using (var stream = new NonSeekableStream())
        {
            image.Save(stream, encoder);
            FuzzAssert.True(stream.Written.ToArray().AsSpan().SequenceEqual(seekable), "The output differs on a non-seekable stream");
        }

        using var decoded = Image.Load<Rgba32>(seekable);
        FuzzAssert.Equal(image.Frames.Count, decoded.Frames.Count, "The number of frames");
        FuzzAssert.Equal((image.Width, image.Height), (decoded.Width, decoded.Height), "The size");
        if (!WebPExactFormats.Contains(image.PixelFormat))
            return;

        using var nearest = image.CloneAs<Rgba32>();
        using var wide = image.CloneAs<Rgba64>();
        var gray = image.PixelFormat is PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.La16 or PixelFormat.A8;
        var dithered = encoder.DitherBitDepthReduction && PixelFormats.GetBitsPerComponent(image.PixelFormat) > 8;
        for (var i = 0; i < decoded.Frames.Count; i++)
        {
            var expected = GetRgbaBytes(nearest.Frames[i]);
            var actual = GetRgbaBytes(decoded.Frames[i]);
            var wideBytes = new byte[wide.Width * wide.Height * 8];
            wide.Frames[i].CopyPixelBytesTo(wideBytes);
            var samples = new ushort[wideBytes.Length / 2];
            for (var s = 0; s < samples.Length; s++)
            {
                samples[s] = BitConverter.ToUInt16(wideBytes, s * 2);
            }

            for (var p = 0; p < expected.Length; p += 4)
            {
                FuzzAssert.Equal(expected[p + 3], actual[p + 3], $"The alpha of pixel {p / 4} of frame {i}");
                if (gray && !lossy)
                {
                    FuzzAssert.True(actual[p] == actual[p + 1] && actual[p] == actual[p + 2], $"Pixel {p / 4} of frame {i} is not gray");
                }

                if (lossy)
                    continue;

                for (var c = 0; c < 3; c++)
                {
                    if (!dithered || expected[p + 3] == 0)
                    {
                        FuzzAssert.Equal(expected[p + c], actual[p + c], $"Component {c} of pixel {p / 4} of frame {i}");
                    }
                    else
                    {
                        var error = Math.Abs((actual[p + c] * 257) - samples[p + c]);
                        FuzzAssert.True(error <= 257, $"Component {c} of pixel {p / 4} of frame {i} is {actual[p + c]}, more than one step from {samples[p + c]}");
                    }
                }
            }
        }
    }

    /// <summary>
    /// The backward references and the size estimates of the lossless WebP encoder, on images larger than those of
    /// <see cref="WebPEncoderTarget"/>. The input is a byte of effort, a byte of width, then commands of 3 bytes: a run of
    /// pixels that copies the ones at a distance, or a run of one color, so that a few bytes make matches longer than the
    /// longest reference. Every match found is the longest at its distance, a merged estimate stops at its limit only, the smoothed
    /// counts keep the used symbols, and the output decodes to the same pixels.
    /// </summary>
    [FuzzTarget("imaging-webp-lossless-parse")]
    [FuzzSeedSource(nameof(GetWebPLosslessParseSeeds))]
    internal static void WebPLosslessParseTarget(byte effortByte, byte widthByte, ReadOnlySpan<byte> data)
    {
        const int MaxPixels = 12_000;
        const int HashBits = 10;
        var pixels = new List<uint>();
        for (; data.Length >= 3 && pixels.Count < MaxPixels; data = data[3..])
        {
            var length = (data[0] & 0x7F) < 0x70 ? (data[0] & 0x7F) + 1 : ((data[0] & 0x0F) + 1) * 400;
            var distance = data[1] + 1 + ((data[2] & 0x0F) * 256);
            var copy = (data[0] & 0x80) != 0 && distance <= pixels.Count;
            var color = 0xFF000000u | (data[1] * 0x010301u) ^ ((uint)data[2] << 24);
            for (var i = 0; i < length && pixels.Count < MaxPixels; i++)
            {
                pixels.Add(copy ? pixels[^distance] : color);
            }
        }

        var width = widthByte + 1;
        var height = pixels.Count / width;
        if (height == 0)
            return;

        var argb = pixels.Take(width * height).ToArray();
        var effort = effortByte % 10;
        var depth = 1 << (effortByte % 8);
        var links = new uint[argb.Length];
        var matches = new uint[argb.Length];
        Vp8LEncoder.LinkTriples(argb, HashBits, new uint[1 << HashBits], links, depth);
        Vp8LEncoder.FindChainMatches(argb, width, links, depth, commitLength: effort < 9 ? 128 : 2048, matches, CancellationToken.None);
        for (var position = 0; position < matches.Length; position++)
        {
            if (matches[position] == 0)
                continue;

            var length = (int)(matches[position] >> 20) + 1;
            var distance = (int)(matches[position] & 0xFFFFF) + 1;
            FuzzAssert.True(distance <= position, $"The match of pixel {position} starts before the image");
            var maxLength = Math.Min(4096, argb.Length - position);
            FuzzAssert.Equal(argb.AsSpan(position - distance, maxLength).CommonPrefixLength(argb.AsSpan(position, maxLength)), length, $"The length of the match of pixel {position}");
        }

        // Two histograms of the image: the green and the red components
        var first = new uint[256];
        var second = new uint[256];
        foreach (var pixel in argb)
        {
            first[(pixel >> 8) & 0xFF]++;
            second[(pixel >> 16) & 0xFF]++;
        }

        var firstMasks = new ulong[Vp8LEncoder.GetMaskLength(256)];
        var secondMasks = new ulong[firstMasks.Length];
        var total = Vp8LEncoder.MeasureAlphabet(first, firstMasks) + Vp8LEncoder.MeasureAlphabet(second, secondMasks);
        var merged = Vp8LEncoder.EstimateAlphabetBits([.. first.Zip(second, (a, b) => a + b)]);
        FuzzAssert.Equal(merged, Vp8LEncoder.EstimateMeasuredAlphabetBits(first, second, firstMasks, secondMasks, total, double.PositiveInfinity), "The merged estimate");
        var limited = Vp8LEncoder.EstimateMeasuredAlphabetBits(first, second, firstMasks, secondMasks, total, merged / 2);
        FuzzAssert.True(limited >= merged / 2 && limited <= merged, "The limited estimate");

        // A symbol of the image needs a code: the smoothed counts keep it
        var smoothed = first.ToArray();
        Vp8LEncoder.SmoothCounts(smoothed);
        for (var i = 0; i < first.Length; i++)
        {
            FuzzAssert.True(first[i] == 0 || smoothed[i] != 0, $"The smoothed count of {i} is zero");
        }


        var bytes = new byte[argb.Length * 4];
        for (var i = 0; i < argb.Length; i++)
        {
            (bytes[i * 4], bytes[(i * 4) + 1], bytes[(i * 4) + 2], bytes[(i * 4) + 3]) = ((byte)(argb[i] >> 16), (byte)(argb[i] >> 8), (byte)argb[i], (byte)(argb[i] >> 24));
        }

        using var image = Image.ImportPixelBytes<Rgba32>(bytes, width, height);
        using var decoded = Image.Load<Rgba32>(Save(image, new WebPEncoder { Effort = effort }));
        FuzzAssert.True(GetRgbaBytes(decoded.Frames[0]).AsSpan().SequenceEqual(bytes), "The pixels changed");
    }

    internal static IEnumerable<byte[]> GetWebPLosslessParseSeeds()
    {
        // Noise and its copy, runs longer than the longest reference, a single pixel, and repeated rows
        var noise = Enumerable.Range(0, 40).SelectMany(i => new byte[] { (byte)(i % 3), (byte)(i * 37), (byte)(i % 5 * 16) }).ToArray();
        foreach (var effort in (byte[])[0, 3, 5, 9])
        {
            yield return [effort, 39, .. noise, 0xFF, 39, 0];
            yield return [effort, 99, 0x7F, 10, 0, 1, 20, 0, 0x7F, 30, 0, 0xFF, 0, 1];
            yield return [effort, 0, 0, 10, 0];
            yield return [effort, 19, .. noise, 0xA0, 19, 0, 2, 7, 0, 0xFC, 19, 1];
        }
    }

    /// <summary>
    /// The trellis quantization of the lossy WebP encoder. The input is a byte of options (first position, token type, context),
    /// a quantizer index, a byte of weight of the rate, a byte that changes the token probabilities, then the 16 coefficients
    /// (two bytes each). The levels keep the signs (a zero
    /// coefficient can take a level that is cheaper than a zero), their cost is not above the one of the plain quantization, and the
    /// positions before the first one are zero.
    /// </summary>
    [FuzzTarget("imaging-webp-trellis")]
    [FuzzSeedSource(nameof(GetWebPTrellisSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void WebPTrellisTarget(byte options, ReadOnlySpan<byte> data)
    {
        var first = options & 1;
        var type = (options >> 1) & 3;
        var context = (options >> 3) % 3;
        var index = FuzzReader.ReadByte(ref data) % 128;
        int dcStep = Vp8Tables.DcQuantizer[index];
        int acStep = Vp8Tables.AcQuantizer[index];
        var lambda = FuzzReader.ReadByte(ref data) / 256.0 * acStep * acStep / 256;
        var change = FuzzReader.ReadByte(ref data);
        var probabilities = Vp8Tables.DefaultTokenProbabilities.ToArray();
        for (var i = 0; i < probabilities.Length; i++)
        {
            probabilities[i] = (byte)Math.Max(1, probabilities[i] ^ (change * (i + 1)));
        }

        var coefficients = new int[16];
        for (var i = 0; i < coefficients.Length; i++)
        {
            // The range of the transforms of 8-bit residuals
            coefficients[i] = (short)(FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8)) % 16_384;
        }

        var costs = new ushort[Vp8Encoder.LevelCostCount];
        Vp8Encoder.ComputeLevelCosts(probabilities, costs);
        var plain = new short[16];
        Vp8Encoder.QuantizeReference(coefficients, plain, dcStep, acStep, first);
        var levels = new short[16];
        levels.AsSpan().Fill(7);
        Vp8Encoder.QuantizeTrellis(costs, coefficients, levels, dcStep, acStep, first, type, context, lambda);
        FuzzAssert.True(first == 0 || levels[0] == 0, "The level before the first position is not zero");
        for (var i = 0; i < 16; i++)
        {
            FuzzAssert.True(levels[i] == 0 || coefficients[i] == 0 || Math.Sign(levels[i]) == Math.Sign(coefficients[i]), $"Level {i} is {levels[i]} for {coefficients[i]}");
        }

        // The search is in single precision
        var expected = Cost(plain);
        var actual = Cost(levels);
        FuzzAssert.True(actual <= expected + (1e-4 * (Math.Abs(expected) + SumOfSquares(coefficients))) + 1, $"The trellis costs {actual}, the plain quantization {expected}");

        double Cost(short[] values)
        {
            var distortion = 0.0;
            for (var i = first; i < 16; i++)
            {
                var error = (double)Math.Abs(coefficients[i]) - (Math.Abs((int)values[i]) * (i == 0 ? dcStep : acStep));
                distortion += error * error;
            }

            return distortion + (lambda * Vp8Encoder.GetTokenCost(costs, values, first, type, context));
        }

        static double SumOfSquares(int[] values) => values.Sum(value => (double)value * value);
    }

    /// <summary>
    /// The entropy coder of the lossy WebP images. The input is the number of bytes to remove from the end of the partition,
    /// then a probability and a value (low bit) for each boolean. The complete partition gives the booleans back and is not
    /// taken for a truncated one; a truncated one gives the same booleans as long as no byte past its end is counted,
    /// and is not taken for a complete one when it gives other booleans.
    /// </summary>
    [FuzzTarget("imaging-webp-booleans")]
    [FuzzSeedSource(nameof(GetWebPBooleansSeeds))]
    internal static void WebPBooleansTarget(byte removed, ReadOnlySpan<byte> data)
    {
        using var encoder = new Vp8BoolEncoder(AllocationScope.Create(ImageConfiguration.Default, nameof(WebPBooleansTarget)));
        var count = data.Length / 2;
        for (var i = 0; i < count; i++)
        {
            encoder.WriteBool(Math.Max((byte)1, data[2 * i]), (data[(2 * i) + 1] & 1) != 0);
        }

        encoder.Flush();
        var partition = encoder.WrittenMemory.ToArray();
        var decoder = new Vp8BoolDecoder(partition, 0, partition.Length);
        for (var i = 0; i < count; i++)
        {
            FuzzAssert.Equal((data[(2 * i) + 1] & 1) != 0, decoder.ReadBool(Math.Max((byte)1, data[2 * i])), $"The boolean {i} differs");
        }

        FuzzAssert.True(decoder.IsComplete, $"The complete partition is taken for a truncated one: {decoder.OverrunBytes} bytes past its end");

        // What follows the partition in the buffer is not read
        partition.AsSpan(Math.Max(0, partition.Length - removed)).Fill(0xFF);
        var truncated = new Vp8BoolDecoder(partition, 0, Math.Max(0, partition.Length - removed));
        for (var i = 0; i < count && truncated.OverrunBytes == 0; i++)
        {
            FuzzAssert.Equal((data[(2 * i) + 1] & 1) != 0, truncated.ReadBool(Math.Max((byte)1, data[2 * i])), $"The boolean {i} of the truncated partition differs");
        }

        // A truncated partition that is taken for a complete one gives all the booleans back
        truncated = new Vp8BoolDecoder(partition, 0, Math.Max(0, partition.Length - removed));
        var differs = false;
        for (var i = 0; i < count; i++)
        {
            differs |= truncated.ReadBool(Math.Max((byte)1, data[2 * i])) != ((data[(2 * i) + 1] & 1) != 0);
        }

        FuzzAssert.True(!differs || !truncated.IsComplete, "The truncated partition gives other booleans and is taken for a complete one");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWebPBooleansSeeds()
    {
        yield return ("empty", [0]);
        yield return ("complete", [0, .. Enumerable.Range(0, 80).SelectMany(i => new[] { (byte)(i * 37), (byte)(i * i % 5) })]);
        yield return ("one-byte-less", [1, .. Enumerable.Range(0, 80).SelectMany(i => new[] { (byte)(i * 37), (byte)(i * i % 5) })]);
        yield return ("unlikely-values", [2, .. Enumerable.Range(0, 60).SelectMany(i => new byte[] { 255, 1, 1, 0 })]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWebPTrellisSeeds()
    {
        yield return ("empty", []);
        yield return ("small-levels", [0x06, 40, 20, 0, 100, 0, 40, 0, 30, 0, 0xE0, 0xFF, 25, 0, 0, 0, 12, 0, 45, 0]);
        yield return ("without-dc", [0x09, 60, 20, 0, 100, 0, 90, 0, 0x80, 0xFF, 80, 0, 25, 0, 0, 0, 12, 0, 45, 0]);
        yield return ("large-levels", [0x10, 0, 255, 3, 0xFF, 0x3F, 0x00, 0xC0, 0x34, 0x12, 0xFF, 0x7F]);
        yield return ("level-cheaper-than-zero", [0xEE, 0x1D, 0xF3, 0xAD, 0x56, 0x74, 0xAE, 0x81, 0x02, 0x24, 0x5D, 0xB5, 0x7E]);
        yield return ("last-position", [0x02, 20, 5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 100, 0]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWebPEncoderSeeds()
    {
        // The cases of the unit tests: a 16-bit ramp dithered losslessly, 16-bit gray, colored stripes with sharp YUV,
        // an animation for the non-seekable output, and 8-bit pixels that dithering leaves unchanged
        yield return ("dithered-ramp", [0x04, 5, 4, 23, 7, 0, 0x30, 0x75, 0x34, 0x77, 0xCF, 0x8A, 0xFF, 0xFF, 0x38, 0x75, 0x3C, 0x77, 0xC7, 0x8A, 0xFF, 0xFF]);
        yield return ("dithered-gray", [0x04, 5, 3, 15, 3, 0, 0xE8, 0x03, 0x00, 0x00, 0xCD, 0x07, 0x41, 0x9C, 0xB2, 0x0B, 0x42, 0x9C]);
        yield return ("sharp-yuv-stripes", [0xE3, 5, 0, 20, 15, 0, 255, 0, 0, 255, 0, 0, 255, 255, 0, 255, 0, 255, 255, 255, 0, 255]);
        yield return ("lossy-dithered-sharp", [0x77, 3, 4, 17, 11, 0, 0x00, 0x10, 0x00, 0x80, 0xFF, 0xFF, 0x7F, 0x7F, 0x12, 0x34, 0x56, 0x78]);
        yield return ("animation", [0x00, 4, 0, 6, 5, 2, 10, 20, 30, 255, 40, 50, 60, 0, 70, 80, 90, 128]);

        // Lossless images of several tiles, at the efforts that make prefix code groups and parse with their costs
        yield return ("lossless-groups", [0x00, 5, 0, 23, 23, 0, 10, 20, 30, 255, 10, 20, 30, 255, 200, 7, 91, 255, 33, 180, 5, 255, 10, 20, 30, 255]);
        yield return ("lossless-smallest", [0x00, 9, 0, 23, 22, 0, 1, 2, 3, 255, 90, 14, 203, 128, 7, 77, 177, 0, 1, 2, 3, 255, 4, 4, 4, 255, 250, 3, 99, 255]);
        yield return ("eight-bit-dithering", [0x04, 5, 0, 12, 9, 0, 1, 2, 3, 4, 250, 128, 64, 32]);
    }

    /// <summary>A write-only stream that cannot seek, like a network stream.</summary>
    private sealed class NonSeekableStream : Stream
    {
        public MemoryStream Written { get; } = new();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => Written.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => Written.Write(buffer);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Written.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
