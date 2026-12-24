using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Color;
using Meziantou.Framework.Imaging.Tests.Codecs;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Lossless JPEG decoding (ITU-T T.81 Annex H, SOF3 and SOF11) on synthetic inputs encoded by the independent test-side
/// encoder (<see cref="JpegLosslessTestImage"/>), with Huffman and arithmetic coding: every predictor at every precision
/// from 2 to 16 bits, the point transform,
/// restart intervals, interleaved and non-interleaved scans with subsampled components, Huffman tables with long codes,
/// compared exactly with the samples given to the encoder (upsampled and converted by the documented contract); plus a
/// datastream written by hand, the differences that need the modulo 2^16, scan and entropy defects, truncation, input
/// variants, readers and limits. The golden corpus compares the same decoder with libjpeg-turbo and FFmpeg. JPEG-LS (ITU-T
/// T.87) is tested the same way with the test-side encoder of <see cref="JpegLsTestImage"/>, and with the conformance
/// streams of T.87 in the interop tests.
/// </summary>
public sealed class JpegLosslessDecoderTests
{
    private static readonly Dictionary<string, (int H, int V)[]> Layouts = new(StringComparer.Ordinal)
    {
        ["gray"] = [(1, 1)],
        ["gray-declared-2x2"] = [(2, 2)],
        ["4:4:4"] = [(1, 1), (1, 1), (1, 1)],
        ["4:2:2"] = [(2, 1), (1, 1), (1, 1)],
        ["4:2:0"] = [(2, 2), (1, 1), (1, 1)],
        ["4:4:0"] = [(1, 2), (1, 1), (1, 1)],
        ["4:1:1"] = [(4, 1), (1, 1), (1, 1)],
        ["luma-upsampled"] = [(1, 1), (2, 2), (2, 2)],
        ["mixed-chroma"] = [(2, 2), (1, 2), (2, 1)],
    };

    public static TheoryData<int, int> PredictorCases
    {
        get
        {
            var data = new TheoryData<int, int>();
            foreach (var precision in new[] { 2, 3, 7, 8, 9, 12, 15, 16 })
            {
                for (var predictor = 1; predictor <= 7; predictor++)
                {
                    data.Add(predictor, precision);
                }
            }

            return data;
        }
    }

    public static TheoryData<string, int, int, int> LayoutCases
    {
        get
        {
            var data = new TheoryData<string, int, int, int>();
            foreach (var layout in Layouts.Keys)
            {
                foreach (var (width, height) in new[] { (1, 1), (2, 3), (9, 7), (17, 9), (37, 21) })
                {
                    foreach (var precision in new[] { 8, 12, 16 })
                    {
                        data.Add(layout, width, height, precision);
                    }
                }
            }

            return data;
        }
    }

    public static TheoryData<InputVariant> Variants => [.. InputVariants.All];

    [Theory]
    [MemberData(nameof(PredictorCases))]
    public void EveryPredictorDecodesToTheSamplesAtEveryPrecision(int predictor, int precision)
    {
        foreach (var (width, height) in new[] { (1, 1), (1, 6), (7, 1), (13, 9) })
        {
            foreach (var color in new[] { false, true })
            {
                // RGB samples: nothing but the scaling to 16 bits stands between the samples and the pixels
                var image = JpegLosslessTestImage.CreateRandom(width, height, color ? Layouts["4:4:4"] : Layouts["gray"], precision, seed: (predictor * 100) + precision + width, rgb: color);
                var expected = image.GetExpectedPixels();
                var encodings = new (string Name, JpegLosslessTestOptions Options)[]
                {
                    ("fixed tables", new JpegLosslessTestOptions { Predictor = predictor }),
                    ("long codes, restart every line", new JpegLosslessTestOptions { Predictor = predictor, Huffman = JpegTestHuffmanStyle.Skewed, RestartRows = 1 }),
                    ("restart every 3 lines, a table per component", new JpegLosslessTestOptions { Predictor = predictor, Huffman = JpegTestHuffmanStyle.Skewed, HuffmanSeed = 9, RestartRows = 3, TablePerComponent = true }),
                    ("arithmetic coding", new JpegLosslessTestOptions { Predictor = predictor, Arithmetic = true }),
                    ("arithmetic coding, conditioning L = 2, U = 5 then L = 1, U = 15, restart every 2 lines, final zeros omitted", new JpegLosslessTestOptions { Predictor = predictor, Arithmetic = true, Conditioning = [(2, 5), (1, 15)], RestartRows = 2, DiscardFinalZeros = true, TablePerComponent = true }),
                    ("arithmetic coding, conditioning L = U = 0", new JpegLosslessTestOptions { Predictor = predictor, Arithmetic = true, Conditioning = [(0, 0), (0, 0)] }),
                };

                foreach (var (name, options) in encodings)
                {
                    var data = image.Encode(options);
                    var info = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
                    Assert.Equal(ImageFormat.Jpeg, info.Format);
                    Assert.Equal(precision, info.BitsPerComponent);
                    Assert.Equal(image.PixelFormat, info.PixelFormat);
                    Assert.Equal(color ? ImageColorModel.Rgb : ImageColorModel.Grayscale, info.ColorModel);
                    using var decoded = Image.Load(data);
                    Assert.Equal(image.PixelFormat, decoded.PixelFormat);
                    Assert.Equal(new Size(width, height), decoded.Size);
                    AssertPixels(expected, decoded, $"predictor {predictor}, {precision} bits, {width}x{height}, {(color ? "RGB" : "gray")}, {name}");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(LayoutCases))]
    public void EveryLayoutDecodesToTheContract(string layout, int width, int height, int precision)
    {
        // The planes are the samples given to the encoder; subsampled components are upsampled and three components are
        // converted from YCbCr like the ones of the other frames. The samples that complete the MCUs are random: a decoder
        // predicts from them and removes them
        var sampling = Layouts[layout];
        var image = JpegLosslessTestImage.CreateRandom(width, height, sampling, precision, seed: (width * 31) + height + layout.Length + precision);
        var expected = image.GetExpectedPixels();
        var all = Enumerable.Range(0, sampling.Length).ToArray();
        var encodings = new (string Name, JpegLosslessTestOptions Options)[]
        {
            ("interleaved, predictor 1", new JpegLosslessTestOptions { PaddingSeed = 1 }),
            ("interleaved, predictor 4, long codes, restart every MCU row", new JpegLosslessTestOptions { Predictor = 4, Huffman = JpegTestHuffmanStyle.Skewed, RestartRows = 1, PaddingSeed = 2 }),
            ("interleaved, predictor 7, restart every 2 MCU rows", new JpegLosslessTestOptions { Predictor = 7, RestartRows = 2, PaddingSeed = 3 }),
            ("one scan per component (reversed), a predictor each", new JpegLosslessTestOptions { Scans = [.. all.Reverse().Select(index => new JpegLosslessTestScan([index], 2 + index))], RestartRows = 2 }),
            ("first component alone then the others interleaved", new JpegLosslessTestOptions { Scans = sampling.Length == 3 ? [new([0], 5), new([1, 2], 6)] : [new([0], 5)], Huffman = JpegTestHuffmanStyle.Skewed, PaddingSeed = 4 }),
            ("arithmetic, interleaved, predictor 6, restart every MCU row", new JpegLosslessTestOptions { Arithmetic = true, Predictor = 6, RestartRows = 1, PaddingSeed = 5, Conditioning = [(1, 3)] }),
            ("arithmetic, one scan per component, a table each", new JpegLosslessTestOptions { Arithmetic = true, Scans = [.. all.Select(index => new JpegLosslessTestScan([index], 7 - index))], TablePerComponent = true, Conditioning = [(0, 2), (3, 4), (1, 1)] }),
        };

        foreach (var (name, options) in encodings)
        {
            using var decoded = Image.Load(image.Encode(options));
            Assert.Equal(image.PixelFormat, decoded.PixelFormat);
            AssertPixels(expected, decoded, $"{layout} {width}x{height}, {precision} bits, {name}");
        }
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(8, true)]
    [InlineData(12, false)]
    [InlineData(16, false)]
    public void ThreeComponentsWithoutColorSegmentAreRgbUnlessTheirSamplingFactorsSayOtherwise(int precision, bool arithmetic)
    {
        // libjpeg-turbo, FFmpeg, Chromium and Firefox read the components of a lossless frame that no segment describes as RGB.
        // FFmpeg writes its YCbCr frames without segment too, with sampling factors other than 1x1
        var image = JpegLosslessTestImage.CreateRandom(11, 7, Layouts["4:4:4"], precision, seed: precision, rgb: true);
        var file = image.Encode(new JpegLosslessTestOptions { Predictor = 4, Arithmetic = arithmetic });
        if (arithmetic)
        {
            // The helper that rewrites the identifiers reads the Huffman-coded frames only
            file = JpegTestVariants.WithoutSegments(file, (marker, _) => marker == 0xEE);
            var frame = FindSegment(file, 0xCB);
            var scan = FindSegment(file, 0xDA);
            for (var c = 0; c < 3; c++)
            {
                file[frame + 10 + (3 * c)] = (byte)(c + 1);
                file[scan + 5 + (2 * c)] = (byte)(c + 1);
            }
        }

        foreach (var identifiers in arithmetic ? [[1, 2, 3]] : (byte[][])[[1, 2, 3], [0, 1, 2], [(byte)'R', (byte)'G', (byte)'B']])
        {
            var data = arithmetic ? file : JpegTestVariants.WithColorSegments(file, identifiers, hasJfif: false, adobeTransform: null);
            Assert.Equal(ImageColorModel.Rgb, Image.Identify(data).ColorModel);
            Assert.Equal(ImageColorModel.Rgb, Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }).ColorModel);
            using var decoded = Image.Load(data);
            AssertPixels(image.GetExpectedPixels(), decoded, $"identifiers {string.Join(", ", identifiers)}");
        }

        if (!arithmetic)
        {
            // What a segment says comes first
            Assert.Equal(ImageColorModel.YCbCr, Image.Identify(JpegTestVariants.WithColorSegments(file, [1, 2, 3], hasJfif: true, adobeTransform: null)).ColorModel);
            Assert.Equal(ImageColorModel.YCbCr, Image.Identify(JpegTestVariants.WithColorSegments(file, [1, 2, 3], hasJfif: false, adobeTransform: 1)).ColorModel);
        }

        foreach (var sampling in new[] { [(1, 2), (1, 2), (1, 2)], Layouts["4:2:0"] })
        {
            var chroma = JpegLosslessTestImage.CreateRandom(12, 8, sampling, precision, seed: precision + 1);
            var data = JpegTestVariants.WithoutSegments(chroma.Encode(new JpegLosslessTestOptions { Arithmetic = arithmetic }), (marker, _) => marker == 0xE0);
            Assert.Equal(ImageColorModel.YCbCr, Image.Identify(data).ColorModel);
            using var decoded = Image.Load(data);
            AssertPixels(chroma.GetExpectedPixels(), decoded, $"sampling {sampling[0]}");
        }
    }

    [Fact]
    public void ADatastreamWrittenByHandDecodesToItsSamples()
    {
        // 3x2 samples of 8 bits, predictor 7. The categories 0, 1 and 2 have the codes 00, 01 and 10, the category 5 the
        // code 110. First line: 2^7 predicts 100 (difference -28: category 5, the low 5 bits of -29), then the sample on
        // the left predicts 101 (+1) and 99 (-2: the low 2 bits of -3). Second line: the sample above predicts 98 (-2), then
        // (Ra + Rb) / 2 = (98 + 101) / 2 = 99 predicts 100 (+1), and (100 + 99) / 2 = 99 predicts 102 (+3)
        var entropy = JpegTestImage.PackBits(
        [
            (0b110, 3), (0b00011, 5),
            (0b01, 2), (0b1, 1),
            (0b10, 2), (0b01, 2),
            (0b10, 2), (0b01, 2),
            (0b01, 2), (0b1, 1),
            (0b10, 2), (0b11, 2),
        ]);
        byte[] data =
        [
            0xFF, 0xD8,
            .. JpegTestImage.Segment(0xC3, [8, 0, 2, 0, 3, 1, 1, 0x11, 0]),
            .. JpegTestImage.Segment(0xC4, [0x00, 0, 3, 1, .. new byte[13], 0, 1, 2, 5]),
            .. JpegTestImage.Segment(0xDA, [1, 1, 0x00, 7, 0, 0]),
            .. entropy,
            0xFF, 0xD9,
        ];

        using var decoded = Image.Load(data);
        Assert.Equal(PixelFormat.Gray8, decoded.PixelFormat);
        Assert.Equal(new Size(3, 2), decoded.Size);
        Assert.Equal(new byte[] { 100, 101, 99, 98, 100, 102 }, GetBytes(decoded));
    }

    [Theory]
    [InlineData(8, 1)]
    [InlineData(8, 7)]
    [InlineData(12, 4)]
    [InlineData(16, 1)]
    [InlineData(16, 15)]
    [InlineData(5, 2)]
    public void ThePointTransformIsUndone(int precision, int pointTransform)
    {
        // The samples are coded divided by 2^Pt and the first prediction is 2^(P - Pt - 1): the output is multiplied back
        foreach (var predictor in new[] { 1, 4, 5, 6, 7 })
        {
            var image = JpegLosslessTestImage.CreateRandom(11, 8, Layouts["4:4:4"], precision, seed: precision + pointTransform + predictor, rgb: true, pointTransform: pointTransform);
            using var decoded = Image.Load(image.Encode(new JpegLosslessTestOptions { Predictor = predictor, PointTransform = pointTransform, RestartRows = 3 }));
            AssertPixels(image.GetExpectedPixels(), decoded, $"{precision} bits, point transform {pointTransform}, predictor {predictor}");
            using var arithmetic = Image.Load(image.Encode(new JpegLosslessTestOptions { Predictor = predictor, PointTransform = pointTransform, RestartRows = 3, Arithmetic = true }));
            AssertPixels(image.GetExpectedPixels(), arithmetic, $"{precision} bits, point transform {pointTransform}, predictor {predictor}, arithmetic coding");
        }

        // Each scan has its own point transform
        var mixed = JpegLosslessTestImage.FromSamples(6, 5, Layouts["4:4:4"], precision, rgb: true, (component, x, y) => component == 1 ? (((x * 3) + y) % (1 << (precision - pointTransform))) << pointTransform : ((x + (y * 2) + component) % (1 << precision)));
        using var separate = Image.Load(mixed.Encode(new JpegLosslessTestOptions { Scans = [new([0], 1), new([1], 4, pointTransform), new([2], 7)] }));
        AssertPixels(mixed.GetExpectedPixels(), separate, $"{precision} bits, point transform {pointTransform} for one component");
    }

    [Fact]
    public void DifferencesAreAddedModuloSixteenBits()
    {
        // The first sample is 0: the difference from the prediction 32,768 is the one value of the category 16, which has
        // no additional bit. From 65,535 to 0 the difference is 1, modulo 2^16, and from 0 to 65,535 it is -1
        ushort[] samples = [0, 65535, 0, 32768, 0, 65535, 65535, 1, 32769, 1, 0, 32768];
        var image = JpegLosslessTestImage.FromSamples(4, 3, Layouts["gray"], 16, rgb: false, (_, x, y) => samples[(y * 4) + x]);
        for (var predictor = 1; predictor <= 7; predictor++)
        {
            var data = image.Encode(new JpegLosslessTestOptions { Predictor = predictor, Huffman = JpegTestHuffmanStyle.Skewed });
            Assert.True(image.WroteLargestDifference);
            using var decoded = Image.Load(data);
            Assert.Equal(PixelFormat.Gray16, decoded.PixelFormat);
            Assert.Equal(samples, unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(decoded).AsSpan())).ToArray());

            // Arithmetic coding: the difference 32,768 is the largest magnitude of the last category
            using var arithmetic = Image.Load(image.Encode(new JpegLosslessTestOptions { Predictor = predictor, Arithmetic = true }));
            Assert.Equal(samples, unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(arithmetic).AsSpan())).ToArray());
        }
    }

    [Fact]
    public void SamplesAreScaledToTheWholeSixteenBitRange()
    {
        // Every sample of every precision: (s * 65535 + max / 2) / max, so that 0 and the largest sample are black and white
        foreach (var precision in new[] { 2, 5, 9, 12, 15 })
        {
            var max = (1 << precision) - 1;
            var width = Math.Min(max + 1, 256);
            var height = (max + 1) / width;
            var image = JpegLosslessTestImage.FromSamples(width, height, Layouts["gray"], precision, rgb: false, (_, x, y) => (y * width) + x);
            using var decoded = Image.Load<Gray16>(image.Encode(new JpegLosslessTestOptions { Predictor = 2 }));
            var pixels = unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(decoded).AsSpan()));
            for (var sample = 0; sample <= max; sample++)
            {
                Assert.Equal((int)((((long)sample * 65535) + (max / 2)) / max), (int)pixels[sample]);
            }

            Assert.Equal(0, (int)pixels[0]);
            Assert.Equal(ushort.MaxValue, pixels[max]);
            Assert.HasCount(max + 1, pixels.ToArray().ToHashSet());
        }
    }

    [Fact]
    public void ScanParametersAreValidated()
    {
        var image = JpegLosslessTestImage.CreateRandom(9, 6, Layouts["4:4:4"], 8, seed: 3, rgb: true);
        var fullScan = new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan };

        // The predictor 0 is for the differential frames of the hierarchical mode; there is no predictor above 7
        foreach (var predictor in new[] { 0, 8, 255 })
        {
            var data = image.Encode(new JpegLosslessTestOptions { Predictor = predictor });
            Assert.Contains("predictor", Assert.Throws<InvalidImageContentException>(() => Image.Load(data)).Message, StringComparison.Ordinal);
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(data, fullScan));

            // The frame header is valid: only the scans are not
            Assert.Equal(8, Image.Identify(data).BitsPerComponent);
        }

        // The point transform leaves at least one bit of the samples
        var shifted = JpegLosslessTestImage.FromSamples(4, 4, Layouts["gray"], 8, rgb: false, static (_, _, _) => 0);
        using (var oneBit = Image.Load(shifted.Encode(new JpegLosslessTestOptions { PointTransform = 7 })))
        {
            Assert.Equal(new byte[16], GetBytes(oneBit));
        }

        foreach (var pointTransform in new[] { 8, 15 })
        {
            var data = shifted.Encode(new JpegLosslessTestOptions { PointTransform = pointTransform });
            Assert.Contains("point transform", Assert.Throws<InvalidImageContentException>(() => Image.Load(data)).Message, StringComparison.Ordinal);
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(data, fullScan));
        }

        // Se and Ah have no meaning in a lossless scan: they are ignored, like the parameters of a sequential scan
        using (var ignored = Image.Load(image.Encode(new JpegLosslessTestOptions { Predictor = 3, UnusedScanParameters = (63, 5) })))
        {
            AssertPixels(image.GetExpectedPixels(), ignored, "Se and Ah");
        }

        // A restart interval is a whole number of MCU rows (T.81 H.1.1)
        var partialRow = image.Encode(new JpegLosslessTestOptions { RestartInterval = 4 });
        Assert.Contains("whole number of MCU rows", Assert.Throws<InvalidImageContentException>(() => Image.Load(partialRow)).Message, StringComparison.Ordinal);
        using (var wholeRows = Image.Load(image.Encode(new JpegLosslessTestOptions { RestartInterval = 18 })))
        {
            AssertPixels(image.GetExpectedPixels(), wholeRows, "restart interval of two lines");
        }

        // A component is coded by one scan, and every component is coded
        var twice = image.Encode(new JpegLosslessTestOptions { Scans = [new([0, 1, 2], 1), new([1], 1)] });
        Assert.Contains("several lossless scans", Assert.Throws<InvalidImageContentException>(() => Image.Load(twice)).Message, StringComparison.Ordinal);
        var missing = image.Encode(new JpegLosslessTestOptions { Scans = [new([0], 1), new([2], 1)] });
        Assert.Contains("no scan for the component", Assert.Throws<InvalidImageContentException>(() => Image.Load(missing)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FramePrecisionsAndCodingsAreValidated()
    {
        var image = JpegLosslessTestImage.CreateRandom(5, 4, Layouts["gray"], 8, seed: 1);
        var data = image.Encode();
        var frame = FindSegment(data, 0xC3);
        foreach (var precision in new[] { 0, 1, 17, 255 })
        {
            var invalid = data.ToArray();
            invalid[frame + 4] = (byte)precision;
            Assert.Contains("between 2 and 16", Assert.Throws<InvalidImageContentException>(() => Image.Identify(invalid)).Message, StringComparison.Ordinal);
            Assert.Throws<InvalidImageContentException>(() => Image.Load(invalid));
        }

        // The lossless process with arithmetic coding (SOF11) has the same precisions
        var arithmetic = image.Encode(new JpegLosslessTestOptions { Arithmetic = true });
        var arithmeticFrame = FindSegment(arithmetic, 0xCB);
        foreach (var precision in new[] { 1, 17 })
        {
            var invalid = arithmetic.ToArray();
            invalid[arithmeticFrame + 4] = (byte)precision;
            Assert.Contains("between 2 and 16", Assert.Throws<InvalidImageContentException>(() => Image.Identify(invalid)).Message, StringComparison.Ordinal);
        }

        Assert.Equal(8, Image.Identify(arithmetic).BitsPerComponent);
        using (var decodedArithmetic = Image.Load(arithmetic))
        {
            AssertPixels(image.GetExpectedPixels(), decodedArithmetic, "arithmetic coding");
        }

        // A lossless frame uses no quantization table: a file without one is decoded, and its selectors are not looked up
        Assert.DoesNotContain((byte)0xDB, GetSegmentMarkers(data));
        using var decoded = Image.Load(data);
        AssertPixels(image.GetExpectedPixels(), decoded, "no quantization table");
    }

    [Fact]
    public void EntropyDefectsAreInvalidContent()
    {
        // A category above 16: the table of a DCT frame may hold one, a lossless scan cannot code it
        byte[] Stream(byte[] table, byte[] entropy, int precision = 8, int width = 2) =>
        [
            0xFF, 0xD8,
            .. JpegTestImage.Segment(0xC3, [(byte)precision, 0, 1, 0, (byte)width, 1, 1, 0x11, 0]),
            .. JpegTestImage.Segment(0xC4, table),
            .. JpegTestImage.Segment(0xDA, [1, 1, 0x00, 1, 0, 0]),
            .. entropy,
            0xFF, 0xD9,
        ];

        // Two codes of 1 bit: 0 for the first symbol, 1 for the second one
        static byte[] Table(byte first, byte second) => [0x00, 2, .. new byte[15], first, second];

        var category17 = Stream(Table(0, 17), JpegTestImage.PackBits([(0, 1), (1, 1)]));
        Assert.Contains("category is greater than 16", Assert.Throws<InvalidImageContentException>(() => Image.Load(category17)).Message, StringComparison.Ordinal);

        // A sample that does not fit in the precision of the frame: 128 + 127 + 127 is 382 for 8-bit samples
        var overflow = Stream(Table(0, 7), JpegTestImage.PackBits([(1, 1), (127, 7), (1, 1), (127, 7)]));
        Assert.Contains("does not fit in 8 bits", Assert.Throws<InvalidImageContentException>(() => Image.Load(overflow)).Message, StringComparison.Ordinal);

        // The same differences are samples of a deeper frame: 2048 + 127 + 127
        using (var deep = Image.Load<Gray16>(Stream(Table(0, 7), JpegTestImage.PackBits([(1, 1), (127, 7), (1, 1), (127, 7)]), precision: 12)))
        {
            var pixels = unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(deep).AsSpan()));
            Assert.Equal(new[] { (2175 * 65535 + 2047) / 4095, (2302 * 65535 + 2047) / 4095 }, pixels.ToArray().Select(value => (int)value).ToArray());
        }

        // And a sample below zero wraps to a large one: 128 - 127 - 127 is 65,410 modulo 2^16
        var underflow = Stream(Table(0, 7), JpegTestImage.PackBits([(1, 1), (0, 7), (1, 1), (0, 7)]));
        Assert.Contains("does not fit in 8 bits", Assert.Throws<InvalidImageContentException>(() => Image.Load(underflow)).Message, StringComparison.Ordinal);

        // The table the scan selects must be defined, and its codes must be valid
        var image = JpegLosslessTestImage.CreateRandom(9, 6, Layouts["4:4:4"], 8, seed: 5, rgb: true);
        var data = image.Encode();
        var undefined = data.ToArray();
        undefined[FindSegment(data, 0xDA) + 6] = 0x30;
        Assert.Contains("undefined DC Huffman table 3", Assert.Throws<InvalidImageContentException>(() => Image.Load(undefined)).Message, StringComparison.Ordinal);
        var selector = data.ToArray();
        selector[FindSegment(data, 0xDA) + 6] = 0x40;
        Assert.Contains("identifier greater than 3", Assert.Throws<InvalidImageContentException>(() => Image.Load(selector)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RestartMarkersAreValidated()
    {
        var image = JpegLosslessTestImage.CreateRandom(12, 7, Layouts["4:2:0"], 8, seed: 9);
        var expected = image.GetExpectedPixels();
        var data = image.Encode(new JpegLosslessTestOptions { Predictor = 4, RestartRows = 1 });
        var restarts = FindRestartMarkers(data);
        Assert.HasCount(3, restarts); // 4 MCU rows

        using (var decoded = Image.Load(data))
        {
            AssertPixels(expected, decoded, "restart every MCU row");
        }

        var renumbered = data.ToArray();
        renumbered[restarts[1] + 1] = 0xD4;
        Assert.Contains("out of sequence", Assert.Throws<InvalidImageContentException>(() => Image.Load(renumbered)).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Remove(data, restarts[0], 2)));
        Assert.Contains("restart marker is missing", Assert.Throws<InvalidImageContentException>(() => Image.Load(Remove(data, restarts[2], 2))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LenientDecodingRepairsRestartNumbersAndAMissingEndOfImageMarker()
    {
        // libjpeg-turbo 3.1 and FFmpeg decode a lossless file whose restart marker is 3 to 5 after the expected one, or that
        // has no EOI marker, to the pixels of the file (Apple ImageIO does not read lossless files reliably)
        var image = JpegLosslessTestImage.CreateRandom(12, 7, Layouts["4:2:0"], 8, seed: 9);
        var expected = image.GetExpectedPixels();
        var data = image.Encode(new JpegLosslessTestOptions { Predictor = 4, RestartRows = 1 });
        var restarts = FindRestartMarkers(data);
        var configuration = new ImageConfiguration { DecodingStrictness = DecodingStrictness.Lenient };
        var lenient = new ImageDecodeOptions { Configuration = configuration };
        var garbled = data.ToArray();
        garbled[restarts[1] + 1] = 0xD5;
        Assert.Contains("out of sequence", Assert.Throws<InvalidImageContentException>(() => Image.Load(garbled)).Message, StringComparison.Ordinal);
        using (var decoded = Image.Load(garbled, lenient))
        {
            AssertPixels(expected, decoded, "RST5 for RST1");
        }

        garbled[restarts[1] + 1] = 0xD3;
        Assert.Contains("out of sequence", Assert.Throws<InvalidImageContentException>(() => Image.Load(garbled, lenient)).Message, StringComparison.Ordinal);

        var cut = data[..^2];
        Assert.StartsWith("The JPEG data is truncated", Assert.Throws<InvalidImageContentException>(() => Image.Load(cut)).Message, StringComparison.Ordinal);
        using (var decoded = Image.Load(cut, lenient))
        {
            AssertPixels(expected, decoded, "without EOI marker");
        }

        Assert.Equal(12, Image.Identify(cut, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan, Configuration = configuration }).Width);
        Assert.Throws<InvalidImageContentException>(() => Image.Load(data.AsSpan(..restarts[^1]), lenient));
    }

    [Fact]
    public void TruncatedInputsAreInvalidAtEveryLength()
    {
        var image = JpegLosslessTestImage.CreateRandom(11, 9, Layouts["4:2:0"], 12, seed: 4);
        var data = image.Encode(new JpegLosslessTestOptions { Predictor = 6, RestartRows = 2, Huffman = JpegTestHuffmanStyle.Skewed });
        var scan = FindSegment(data, 0xDA);
        for (var length = 8; length < data.Length; length++)
        {
            Assert.Throws<InvalidImageContentException>(() => Image.Load(data.AsSpan(0, length)));
            if (length > scan + 14 && length < data.Length - 2)
            {
                // Entropy-coded data cut short but followed by EOI
                byte[] cut = [.. data.AsSpan(0, length), 0xFF, 0xD9];
                Assert.Throws<InvalidImageContentException>(() => Image.Load(cut));
            }
        }
    }

    [Fact]
    public void CorruptedBytesFailOnlyWithImageExceptions()
    {
        var image = JpegLosslessTestImage.CreateRandom(16, 8, Layouts["4:2:2"], 8, seed: 6);
        var data = image.Encode(new JpegLosslessTestOptions { Predictor = 5, RestartRows = 1, Huffman = JpegTestHuffmanStyle.Skewed });
        for (var position = 2; position < data.Length; position++)
        {
            foreach (var mask in new byte[] { 0x01, 0x10, 0x80, 0xFF })
            {
                var corrupt = data.ToArray();
                corrupt[position] ^= mask;
                try
                {
                    using var decoded = Image.Load(corrupt);
                    Assert.Equal(8, decoded.Height);
                }
                catch (ImageException)
                {
                    // Malformed, unsupported or over a limit: explicit
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task LargeImagesStreamThroughEveryInputVariant(InputVariant variant)
    {
        // About 100 KB of entropy-coded data with stuffing, long codes and restart markers: fed piece by piece
        var image = JpegLosslessTestImage.CreateRandom(181, 133, Layouts["4:2:0"], 8, seed: 8);
        var expected = image.GetExpectedPixels();
        var data = image.Encode(new JpegLosslessTestOptions { Predictor = 4, RestartRows = 7, Huffman = JpegTestHuffmanStyle.Skewed, PaddingSeed = 5 });
        using (var decoded = await InputVariants.LoadAsync<Rgb24>(variant, data, ImageFormat.Jpeg, options: null, XunitCancellationToken))
        {
            AssertPixels(expected, decoded, variant.ToString());
        }

        var separate = image.Encode(new JpegLosslessTestOptions { Scans = [new([2], 7), new([0], 1), new([1], 6)] });
        using (var decoded = await InputVariants.LoadAsync<Rgb24>(variant, separate, ImageFormat.Jpeg, options: null, XunitCancellationToken))
        {
            AssertPixels(expected, decoded, variant + " (separate scans)");
        }

        var deep = JpegLosslessTestImage.CreateRandom(150, 120, Layouts["gray"], 16, seed: 18);
        using (var decoded = await InputVariants.LoadAsync<Gray16>(variant, deep.Encode(new JpegLosslessTestOptions { Predictor = 7 }), ImageFormat.Jpeg, options: null, XunitCancellationToken))
        {
            AssertPixels(deep.GetExpectedPixels(), decoded, variant + " (16 bits)");
        }
    }

    [Fact]
    public void DecoderStateIsBoundedAndReleased()
    {
        // An interleaved frame is decoded in a ring of three MCU rows, which are three lines here; a frame coded in several
        // scans keeps its planes
        var image = JpegLosslessTestImage.FromSamples(2048, 256, Layouts["4:4:4"], 8, rgb: true, static (component, x, y) => (x + y + component) & 0xFF);
        using (var decoded = Image.Load<Rgb24>(image.Encode()))
        {
            var scope = decoded.Owner.Scope;
            Assert.Equal(0, scope.GetLiveBytes(AllocationKind.DecoderState));
            var state = scope.GetDiagnostics().PeakLiveBytes - scope.GetLiveBytes(AllocationKind.ImagePixels);
            Assert.True(state < 256 * 1024, $"Peak decoder state {state} bytes: three lines and two lines of differences per component and the entropy buffer are expected.");
        }

        using (var decoded = Image.Load<Rgb24>(image.Encode(new JpegLosslessTestOptions { Scans = [new([0], 1), new([1], 1), new([2], 1)] })))
        {
            var scope = decoded.Owner.Scope;
            Assert.Equal(0, scope.GetLiveBytes(AllocationKind.DecoderState));
            var state = scope.GetDiagnostics().PeakLiveBytes - scope.GetLiveBytes(AllocationKind.ImagePixels);
            Assert.True(state >= 2048 * 256 * 3, $"Peak decoder state {state} bytes: the full component planes are kept until the last scan.");
        }
    }

    [Fact]
    public void TypedLoadsAndReadersDecodeTheFrame()
    {
        var image = JpegLosslessTestImage.CreateRandom(19, 13, Layouts["4:2:2"], 12, seed: 12);
        var data = image.Encode(new JpegLosslessTestOptions { Predictor = 3, RestartRows = 4, SegmentsBeforeFrame = [JpegTestImage.Segment(0xFE, "lossless"u8)] });
        var expected = image.GetExpectedPixels();
        using var deep = Image.Load<Rgba64>(data);
        AssertPixels(expected, deep, "Rgba64");
        Assert.Equal("lossless", Assert.Single(deep.Metadata.TextEntries).Value);
        Assert.Equal(ImageFormat.Jpeg, deep.Metadata.SourceFormat);
        AssertSameAsConverted<Rgb24>(data, deep);
        AssertSameAsConverted<Rgba32>(data, deep);
        AssertSameAsConverted<Gray16>(data, deep);

        using (var reader = Image.OpenReader<Rgba64>(new MemoryStream(data)))
        {
            Assert.Equal(12, reader.Info.BitsPerComponent);
            using var frame = reader.ReadFrame();
            Assert.NotNull(frame);
            AssertPixels(expected, frame, "ReadFrame");
            Assert.Null(reader.ReadFrame());
        }

        using var destination = new Image<Rgba64>(19, 13);
        using (var reader = Image.OpenReader<Rgba64>(new MemoryStream(data)))
        {
            Assert.True(reader.ReadFrameInto(destination));
            Assert.False(reader.ReadFrameInto(destination));
        }

        AssertPixels(expected, destination, "ReadFrameInto");

        static void AssertSameAsConverted<TPixel>(byte[] data, Image source)
            where TPixel : unmanaged
        {
            using var direct = Image.Load<TPixel>(data);
            using var converted = source.CloneAs<TPixel>();
            Assert.Equal(GetBytes(converted), GetBytes(direct));
        }
    }

    [Fact]
    public void ResourceLimitsApplyToDecoding()
    {
        var data = JpegLosslessTestImage.CreateRandom(64, 48, Layouts["4:2:0"], 16, seed: 16).Encode();
        Assert.Equal(ImageResourceLimitKind.FramePixels, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Options(new ImageResourceLimits { MaxFramePixels = (64 * 48) - 1 }))).Kind);
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Options(new ImageResourceLimits { MaxWidth = 63 }))).Kind);
        Assert.Equal(ImageResourceLimitKind.EncodedBytes, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Options(new ImageResourceLimits { MaxEncodedBytes = data.Length - 1 }))).Kind);
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Options(new ImageResourceLimits { MaxLiveAllocationBytes = 16 * 1024 }))).Kind);
        using var atLimit = Image.Load(data, Options(new ImageResourceLimits { MaxFramePixels = 64 * 48, MaxEncodedBytes = data.Length, MaxWidth = 64 }));
        Assert.Equal(64, atLimit.Width);

        static ImageDecodeOptions Options(ImageResourceLimits limits) => new() { Configuration = new ImageConfiguration { Limits = limits } };
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void InksAreOnlyLoadedWithAConversionOfTheirExactAmounts(int precision)
    {
        // Four components are inks, stored as complements like the ones of the other frames: the amounts are scaled to 16
        // bits when they do not have 8, then converted. The expected colors are those of the decimal reference
        var image = JpegLosslessTestImage.CreateRandom(13, 9, [(1, 1), (1, 1), (1, 1), (1, 1)], precision, seed: 21 + precision);
        var data = image.Encode(new JpegLosslessTestOptions { Predictor = 4, RestartRows = 2 });
        Assert.Equal(ImageColorModel.Cmyk, Image.Identify(data).ColorModel);
        Assert.Equal("JPEG CMYK/YCCK", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data)).Feature);

        var reference = ReferenceIccTransform.Create(IccProfile.Cgats001CompatibleCmyk.Data.Span, IccProfile.Srgb.Data.Span, intent: 1, blackPointCompensation: true);
        var stored = image.GetStoredSamples();
        using var decoded = Image.Load(data, new ImageDecodeOptions { CmykConversion = CmykConversionOptions.Default });
        Assert.Equal(IccProfile.Srgb.Data.ToArray(), decoded.Metadata.IccProfile?.Data.ToArray());
        if (precision == 8)
        {
            Assert.Equal(PixelFormat.Rgb24, decoded.PixelFormat);
            Assert.Empty(reference.Compare([.. stored.Select(sample => (byte)(255 - sample))], GetBytes(decoded)));
            return;
        }

        Assert.Equal(PixelFormat.Rgb48, decoded.PixelFormat);
        var pixels = unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(decoded).AsSpan()));
        var colors = new ushort[image.Width * image.Height * 3];
        for (var pixel = 0; pixel < image.Width * image.Height; pixel++)
        {
            pixels.Slice(4 * pixel, 3).CopyTo(colors.AsSpan(3 * pixel));
            Assert.Equal(ushort.MaxValue, pixels[(4 * pixel) + 3]);
        }

        Assert.Empty(reference.Compare([.. stored.Select(sample => image.ScaleToSixteenBits(image.MaxSample - sample))], colors));
    }

    [Fact]
    public void ReconstructionKernelsFollowTheSpecification()
    {
        // The predictors of table H.1 on reconstructed samples, with the arithmetic shifts of the predictors 5 and 6 on
        // negative values and sums that need 17 bits
        ushort[] above = [10, 65535, 3, 40000, 7];
        ushort[] differences = [5, 1, 65535, 2, 3];
        (int Predictor, ushort[] Expected)[] cases =
        [
            (1, [15, 16, 15, 17, 20]),
            (2, [15, 0, 2, 40002, 10]),
            (3, [15, 11, 65534, 5, 40003]),

            // Ra + Rb - Rc: 15 + 65535 - 10 + 1 is 5 modulo 2^16, then 5 + 3 - 65535 - 1, 8 + 40000 - 3 + 2 and 40007 + 7 - 40000 + 3
            (4, [15, 5, 8, 40007, 17]),

            // Ra + ((Rb - Rc) >> 1): 15 + 32762 + 1, then (3 - 65535) >> 1 is -32766, (40000 - 3) >> 1 is 19998 and
            // (7 - 40000) >> 1 is -19997 (rounded down)
            (5, [15, 32778, 11, 20011, 17]),

            // Rb + ((Ra - Rc) >> 1): 65535 + 2 + 1, then (2 - 65535) >> 1 is -32767 (rounded down), (32771 - 3) >> 1 is
            // 16384 and (56386 - 40000) >> 1 is 8193
            (6, [15, 2, 32771, 56386, 8203]),

            // (Ra + Rb) >> 1 on sums of 17 bits: 32775 + 1, then 16389 - 1, 28194 + 2 and 14101 + 3
            (7, [15, 32776, 16388, 28196, 14104]),
        ];

        foreach (var (predictor, expected) in cases)
        {
            var samples = differences.ToArray();
            JpegLosslessScanDecoder.Reconstruct(samples, above, predictor);
            Assert.Equal(expected, samples);
        }

        // The first line: the initial prediction, then the sample on the left
        ushort[] first = [65535, 2, 65534];
        JpegLosslessScanDecoder.ReconstructFirstLine(first, 128);
        Assert.Equal(new ushort[] { 127, 129, 127 }, first);
        Assert.Throws<ArgumentOutOfRangeException>(() => JpegLosslessScanDecoder.Reconstruct(new ushort[2], new ushort[2], 0));
    }

    private static List<int> FindRestartMarkers(byte[] data)
    {
        var start = FindSegment(data, 0xDA);
        var result = new List<int>();
        for (var i = start; i < data.Length - 1; i++)
        {
            if (data[i] == 0xFF && data[i + 1] is >= 0xD0 and <= 0xD7)
            {
                result.Add(i);
            }
        }

        return result;
    }

    /// <summary>The markers of the segments before the first scan.</summary>
    private static List<byte> GetSegmentMarkers(byte[] data)
    {
        var markers = new List<byte>();
        for (var offset = 2; data[offset + 1] != 0xDA; offset += 2 + ((data[offset + 2] << 8) | data[offset + 3]))
        {
            markers.Add(data[offset + 1]);
        }

        return markers;
    }

    private static int FindSegment(byte[] data, byte marker)
    {
        var offset = 2;
        while (data[offset + 1] != marker)
        {
            offset += 2 + ((data[offset + 2] << 8) | data[offset + 3]);
        }

        return offset;
    }

    private static byte[] Remove(byte[] data, int offset, int count) => [.. data.AsSpan(0, offset), .. data.AsSpan(offset + count)];

    private static byte[] GetBytes(Image image)
    {
        // 16-bit color loads as Rgb48; the expected pixels are opaque RGBA
        if (image.PixelFormat == PixelFormat.Rgb48)
        {
            using var wide = image.CloneAs<Rgba64>();
            return GetBytes(wide);
        }

        var bytes = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(image.PixelFormat)];
        image.Frames[0].CopyPixelBytesTo(bytes);
        return bytes;
    }

    public static TheoryData<int, int> JpegLsCases
    {
        get
        {
            var data = new TheoryData<int, int>();
            foreach (var precision in new[] { 2, 5, 8, 12, 16 })
            {
                foreach (var near in new[] { 0, 1, 3 })
                {
                    data.Add(precision, near);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(JpegLsCases))]
    public void JpegLsDecodesToTheReconstructedSamples(int precision, int near)
    {
        // JPEG-LS (T.87): files of the test-side encoder, decoded to the samples the encoder reconstructs (the source
        // samples when NEAR is 0), in every interleave mode, with and without preset parameters and restart intervals
        if (near > ((1 << precision) - 1) / 2)
            return;

        foreach (var (width, height) in new[] { (1, 1), (1, 7), (9, 1), (23, 17) })
        {
            foreach (var layout in new[] { "gray", "4:4:4", "4:2:0", "mixed-chroma" })
            {
                var image = JpegLsTestImage.CreateRandom(width, height, Layouts[layout], precision, seed: (precision * 7) + near + width + layout.Length);
                var interleaves = Layouts[layout].Length == 1 ? new[] { 0 } : layout == "4:4:4" ? new[] { 0, 1, 2 } : new[] { 0, 1 };
                foreach (var interleave in interleaves)
                {
                    var encodings = new (string Name, JpegLsTestOptions Options)[]
                    {
                        ("defaults", new JpegLsTestOptions { Near = near, Interleave = interleave }),
                        ("restart every 2 lines", new JpegLsTestOptions { Near = near, Interleave = interleave, RestartInterval = 2 }),
                        ("preset thresholds and a small reset", new JpegLsTestOptions { Near = near, Interleave = interleave, Preset = (0, near + 1, Math.Min(near + 2, (1 << precision) - 1), Math.Min(near + 3, (1 << precision) - 1), 3) }),
                    };

                    foreach (var (name, options) in encodings)
                    {
                        var data = image.Encode(options);
                        var description = $"{precision} bits, NEAR {near}, {width}x{height} {layout}, ILV {interleave}, {name}";
                        var info = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
                        Assert.Equal(ImageFormat.Jpeg, info.Format);
                        Assert.Equal(precision, info.BitsPerComponent);
                        Assert.Equal(Layouts[layout].Length == 1 ? ImageColorModel.Grayscale : ImageColorModel.Rgb, info.ColorModel);
                        using var decoded = Image.Load(data);
                        Assert.Equal(image.PixelFormat, decoded.PixelFormat);
                        AssertPixels(image.GetExpectedPixels(), decoded, description);
                    }
                }
            }
        }
    }

    [Fact]
    public void JpegLsPresetsAndColorTransformsAreApplied()
    {
        // A MAXVAL below the precision, which bounds the samples and the range of the errors
        var bounded = JpegLsTestImage.CreateRandom(19, 11, Layouts["4:4:4"], 12, seed: 3, maxValue: 1000);
        foreach (var near in new[] { 0, 2 })
        {
            using var decoded = Image.Load(bounded.Encode(new JpegLsTestOptions { Near = near, Interleave = 1, Preset = (1000, 0, 0, 0, 0) }));
            AssertPixels(bounded.GetExpectedPixels(), decoded, $"MAXVAL 1000, NEAR {near}");
        }

        // The HP color transforms of CharLS (APP8 mrfx): the components code differences of the RGB samples, modulo 256
        var color = JpegLsTestImage.CreateRandom(17, 9, Layouts["4:4:4"], 8, seed: 5);
        foreach (var transform in new[] { 1, 2, 3 })
        {
            foreach (var (interleave, near) in new[] { (1, 0), (1, 3), (2, 0), (2, 2) })
            {
                using var decoded = Image.Load(color.Encode(new JpegLsTestOptions { ColorTransform = transform, Interleave = interleave, Near = near }));
                AssertPixels(color.GetExpectedPixels(), decoded, $"HP transform {transform}, ILV {interleave}, NEAR {near}");
            }

            // CharLS and FFmpeg only transform the components of an interleaved scan
            var separate = color.Encode(new JpegLsTestOptions { ColorTransform = transform });
            Assert.Equal("JPEG-LS HP color transform", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(separate)).Feature);
        }
    }

    [Fact]
    public void JpegLsDefectsAreReported()
    {
        var image = JpegLsTestImage.CreateRandom(13, 7, Layouts["4:4:4"], 8, seed: 2);
        var data = image.Encode(new JpegLsTestOptions { Interleave = 1, RestartInterval = 2 });
        var scan = FindSegment(data, 0xDA);
        var parameters = scan + 4 + 1 + (2 * 3);

        // Scan parameters: NEAR above MAXVAL / 2, an interleave mode above 2, components that are not interleaved
        Assert.Contains("NEAR", Load(Patch(data, parameters, 128)).Message, StringComparison.Ordinal);
        Assert.Contains("interleave mode 3", Load(Patch(data, parameters + 1, 3)).Message, StringComparison.Ordinal);
        Assert.Contains("not interleaved", Load(Patch(data, parameters + 1, 0)).Message, StringComparison.Ordinal);

        // Unsupported: a mapping table, a point transform, LSE segments of other types than 1, other HP transforms
        Assert.Equal("JPEG-LS mapping tables", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Patch(data, scan + 6, 1), new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan })).Feature);
        Assert.Equal("JPEG-LS point transform", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Patch(data, parameters + 2, 1))).Feature);
        foreach (var (type, feature) in new[] { (2, "JPEG-LS mapping tables"), (3, "JPEG-LS mapping tables"), (4, "JPEG-LS oversize dimensions"), (5, "JPEG-LS extensions") })
        {
            byte[] extended = [.. data.AsSpan(0, 2), .. JpegTestImage.Segment(0xF8, [(byte)type, 1, 0, 0, 0]), .. data.AsSpan(2)];
            Assert.Equal(feature, Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(extended)).Feature);
        }

        var transformed = image.Encode(new JpegLsTestOptions { ColorTransform = 1, Interleave = 1 });
        var app8 = FindSegment(transformed, 0xE8);
        Assert.Equal("JPEG-LS HP color transform", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Patch(transformed, app8 + 8, 4))).Feature);
        var deep = JpegLsTestImage.CreateRandom(5, 4, Layouts["4:4:4"], 12, seed: 1).Encode();
        byte[] deepTransformed = [.. deep.AsSpan(0, 2), .. JpegTestImage.Segment(0xE8, [.. "mrfx"u8, 1]), .. deep.AsSpan(2)];
        Assert.Equal("JPEG-LS HP color transform", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(deepTransformed)).Feature);

        // Preset parameters out of their ranges
        foreach (var preset in new (int, int, int, int, int)[] { (256, 0, 0, 0, 0), (0, 5, 4, 0, 0), (0, 0, 0, 0, 2), (0, 300, 0, 0, 0) })
        {
            byte[] presetData = [.. data.AsSpan(0, 2), .. JpegTestImage.Segment(0xF8, [1, (byte)(preset.Item1 >> 8), (byte)preset.Item1, 0, (byte)preset.Item2, 0, (byte)preset.Item3, 0, (byte)preset.Item4, 0, (byte)preset.Item5]), .. data.AsSpan(2)];
            Assert.Throws<InvalidImageContentException>(() => Image.Load(presetData));
        }

        // Restart markers: out of sequence, missing
        var restarts = FindRestartMarkers(data);
        Assert.HasCount(3, restarts); // 7 lines, every 2 lines
        using (var decoded = Image.Load(data))
        {
            AssertPixels(image.GetExpectedPixels(), decoded, "restart every 2 lines");
        }

        Assert.Contains("out of sequence", Load(Patch(data, restarts[1] + 1, 0xD5)).Message, StringComparison.Ordinal);
        Assert.Contains("restart marker is missing", Load(Remove(data, restarts[2], 2)).Message, StringComparison.Ordinal);

        // Truncation, with and without the EOI marker
        for (var length = 8; length < data.Length; length++)
        {
            Assert.Throws<InvalidImageContentException>(() => Image.Load(data.AsSpan(0, length)));
            if (length > scan + 16 && length < data.Length - 8)
            {
                byte[] cut = [.. data.AsSpan(0, length), 0xFF, 0xD9];
                Assert.Throws<InvalidImageContentException>(() => Image.Load(cut));
            }
        }

        // Corrupted bytes fail with image exceptions only
        for (var position = 2; position < data.Length; position++)
        {
            foreach (var mask in new byte[] { 0x01, 0x40, 0x80, 0xFF })
            {
                try
                {
                    using var decoded = Image.Load(Patch(data, position, (byte)(data[position] ^ mask)));
                    Assert.NotEqual(0, decoded.Height);
                }
                catch (ImageException)
                {
                    // Malformed, unsupported or over a limit: explicit
                }
            }
        }

        static InvalidImageContentException Load(byte[] data) => Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
    }

    [Theory]
    [InlineData(8, false, false)]
    [InlineData(8, true, false)]
    [InlineData(8, true, true)]
    [InlineData(12, false, true)]
    [InlineData(16, true, false)]
    public void HierarchicalLosslessFramesReconstructTheImage(int precision, bool color, bool arithmetic)
    {
        // A hierarchical image (T.81 Annex J) of a lossless frame and a differential lossless frame: the differences, coded
        // without prediction, are added to the first frame expanded by 2 in the directions of the EXP segment
        var sampling = color ? Layouts["4:4:4"] : Layouts["gray"];
        foreach (var (width, height, horizontal, vertical) in new[] { (13, 9, true, true), (12, 9, true, false), (7, 1, false, false), (1, 5, false, true), (2, 2, true, true) })
        {
            var seed = (precision * 3) + width + (color ? 1 : 0) + (arithmetic ? 2 : 0);
            var low = JpegLosslessTestImage.CreateRandom(horizontal ? (width + 1) / 2 : width, vertical ? (height + 1) / 2 : height, sampling, precision, seed, rgb: color);
            var image = JpegLosslessTestImage.CreateRandom(width, height, sampling, precision, seed + 1, rgb: color);
            var differences = JpegLosslessTestImage.FromSamples(width, height, sampling, precision, color, (c, x, y) => image.Components[c].Samples[(y * width) + x] - Expand(low.Components[c], x, y, horizontal, vertical));
            var data = Hierarchical(
                image,
                low.Encode(new JpegLosslessTestOptions { Predictor = 4, Arithmetic = arithmetic, RestartRows = 2 }),
                ((horizontal ? 1 : 0) << 4) | (vertical ? 1 : 0),
                differences.Encode(new JpegLosslessTestOptions { Predictor = 0, Differential = true, Arithmetic = arithmetic, Huffman = JpegTestHuffmanStyle.Skewed, RestartRows = 3 }));
            var info = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
            Assert.Equal(new Size(width, height), info.Size);
            Assert.Equal(precision, info.BitsPerComponent);
            using var decoded = Image.Load(data);
            AssertPixels(image.GetExpectedPixels(), decoded, $"{precision} bits, {(color ? "RGB" : "gray")}, {(arithmetic ? "arithmetic" : "Huffman")}, {width}x{height}, expanded {horizontal}/{vertical}");
        }
    }

    [Theory]
    [InlineData("gray", 46341, 46341)]
    [InlineData("gray", 65535, 65535)]
    [InlineData("4:4:4", 46341, 46341)]
    [InlineData("4:4:4", 65535, 40000)]
    public void ALosslessFrameOfMoreSamplesThanAnIntCountsIsDecoded(string layout, int width, int height)
    {
        // The header of a tiny file declares more than 2^31 samples, which raised limits allow: with a region, only a few rows
        // are allocated. The scan is far shorter than the frame, so the file is truncated, not complete
        var data = JpegLosslessTestImage.CreateRandom(16, 16, Layouts[layout], 8, seed: 1).Encode(new JpegLosslessTestOptions { Predictor = 1 });
        var frame = FindSegment(data, 0xC3);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(frame + 5), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(frame + 7), (ushort)width);
        var options = new ImageDecodeOptions
        {
            Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 65535, MaxHeight = 65535, MaxFramePixels = 5_000_000_000, MaxTotalPixels = 5_000_000_000 } },
            Region = new Rectangle(0, 0, 64, 3),
        };
        Assert.Contains("truncated", Assert.Throws<InvalidImageContentException>(() => Image.Load(data, options)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 8, 0)]
    [InlineData(true, 8, 1)]
    [InlineData(true, 8, 2)]
    [InlineData(true, 12, 1)]
    public void AJpegLsFrameInAHierarchicalImageIsNotSupported(bool color, int precision, int interleave)
    {
        // T.87 defines no hierarchical image: a DHP segment before the frame header of a valid JPEG-LS file
        var data = JpegLsTestImage.CreateRandom(20, 13, Layouts[color ? "4:4:4" : "gray"], precision, seed: 1).Encode(new JpegLsTestOptions { Interleave = interleave });
        Image.Load(data).Dispose();
        var frame = FindSegment(data, 0xF7);
        var header = data.AsSpan(frame, 2 + ((data[frame + 2] << 8) | data[frame + 3])).ToArray();
        header[1] = 0xDE;
        byte[] hierarchical = [.. data.AsSpan(0, frame), .. header, .. data.AsSpan(frame)];
        Assert.Equal("JPEG-LS hierarchical", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(hierarchical)).Feature);
        Assert.Equal("JPEG-LS hierarchical", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(hierarchical)).Feature);
        Assert.Equal("JPEG-LS hierarchical", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(hierarchical, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan })).Feature);
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(8, true)]
    [InlineData(12, false)]
    public void AJpegLsColorTransformDoesNotChangeAfterTheFirstScan(int precision, bool subsampled)
    {
        // The first component in a scan of its own, then the two other ones in an interleaved scan
        var sampling = Layouts[subsampled ? "4:2:0" : "4:4:4"];
        var first = JpegLsTestImage.CreateRandom(20, 13, sampling, precision, seed: 1).Encode();
        var others = JpegLsTestImage.CreateRandom(subsampled ? 10 : 20, subsampled ? 7 : 13, [(1, 1), (1, 1)], precision, seed: 2).Encode(new JpegLsTestOptions { Interleave = 1 });
        var firstScan = FindSegment(first, 0xDA);
        var secondScan = firstScan + 2 + first.AsSpan(firstScan + 2).IndexOf((ReadOnlySpan<byte>)[0xFF, 0xDA]);
        var interleaved = others.AsSpan(FindSegment(others, 0xDA)).ToArray();
        interleaved[5] = 2;
        interleaved[7] = 3;
        byte[] expected;
        using (var decoded = Image.Load(Create([])))
        {
            expected = GetBytes(decoded);
        }

        // The transform the frame has (none) may be repeated
        using (var decoded = Image.Load(Create(JpegTestImage.Segment(0xE8, [.. "mrfx"u8, 0]))))
        {
            AssertPixels(expected, decoded, "no transform");
        }

        foreach (var transform in new byte[] { 1, 2, 3, 200 })
        {
            var data = Create(JpegTestImage.Segment(0xE8, [.. "mrfx"u8, transform]));
            Assert.Equal("JPEG-LS HP color transform", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data)).Feature);
            Assert.Equal("JPEG-LS HP color transform", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan })).Feature);
        }

        byte[] Create(byte[] segment) => [.. first.AsSpan(0, secondScan), .. segment, .. interleaved];
    }

    [Fact]
    public void TheReferenceOfALargeHierarchicalFrameIsAResourceLimitNotAnOverflow()
    {
        // The limits can be raised above the size of one buffer: a 33000x33000 frame has samples of 1 byte that fit, but
        // its 16-bit reference does not
        var limits = new ImageResourceLimits { MaxLiveAllocationBytes = long.MaxValue / 2 };
        Assert.Equal(2 * 13 * 9, JpegDecoder.GetReferenceLength(13, 9, limits));
        var exception = Assert.Throws<ImageResourceLimitException>(() => JpegDecoder.GetReferenceLength(33000, 33000, limits));
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
        Assert.Throws<ImageResourceLimitException>(() => JpegDecoder.GetReferenceLength(int.MaxValue, int.MaxValue, limits));
    }

    [Fact]
    public void ARegionOfALosslessJpegLsOrHierarchicalImageHasThePixelsOfTheWholeImage()
    {
        // Frames without blocks write the area of the samples they decode, for every precision and sampling
        var images = new List<(string Name, byte[] Data)>();
        foreach (var (precision, layout) in new[] { (8, "4:2:0"), (12, "gray"), (16, "mixed-chroma"), (2, "4:4:4") })
        {
            var lossless = JpegLosslessTestImage.CreateRandom(23, 17, Layouts[layout], precision, seed: precision + layout.Length);
            images.Add(($"lossless {precision} bits {layout}", lossless.Encode(new JpegLosslessTestOptions { Predictor = 4, RestartRows = 2 })));
            images.Add(($"arithmetic lossless {precision} bits {layout}", lossless.Encode(new JpegLosslessTestOptions { Predictor = 1, Arithmetic = true })));
            var jpegLs = JpegLsTestImage.CreateRandom(23, 17, Layouts[layout], precision, seed: precision + 1);
            images.Add(($"JPEG-LS {precision} bits {layout}", jpegLs.Encode(new JpegLsTestOptions { Interleave = Layouts[layout].Length == 1 ? 0 : 1, RestartInterval = 2 })));
        }

        var sampling = Layouts["4:4:4"];
        var low = JpegLosslessTestImage.CreateRandom(7, 9, sampling, 8, seed: 3, rgb: true);
        var image = JpegLosslessTestImage.CreateRandom(13, 17, sampling, 8, seed: 4, rgb: true);
        var differences = JpegLosslessTestImage.FromSamples(13, 17, sampling, 8, true, (c, x, y) => image.Components[c].Samples[(y * 13) + x] - Expand(low.Components[c], x, y, horizontal: true, vertical: true));
        images.Add(("hierarchical", Hierarchical(image, low.Encode(new JpegLosslessTestOptions { Predictor = 4 }), 0x11, differences.Encode(new JpegLosslessTestOptions { Predictor = 0, Differential = true }))));
        foreach (var (name, data) in images)
        {
            using var full = Image.Load(data);
            var bytes = GetBytes(full);
            var pixel = bytes.Length / (full.Width * full.Height);
            foreach (var region in new Rectangle[] { new(0, 0, 1, 1), new(4, 3, 5, 6), new(full.Width - 1, 0, 9, full.Height), new(0, full.Height - 2, full.Width, 2), new(2, 2, 100, 100) })
            {
                var area = Rectangle.Intersect(region, new Rectangle(0, 0, full.Width, full.Height));
                var expected = new byte[area.Width * area.Height * pixel];
                for (var y = 0; y < area.Height; y++)
                {
                    bytes.AsSpan((((area.Y + y) * full.Width) + area.X) * pixel, area.Width * pixel).CopyTo(expected.AsSpan(y * area.Width * pixel));
                }

                using var decoded = Image.Load(data, new ImageDecodeOptions { Region = region });
                Assert.Equal(area.Size, decoded.Size);
                AssertPixels(expected, decoded, $"{name}, region {region}");
            }
        }
    }

    [Fact]
    public void HierarchicalStructureIsValidated()
    {
        var sampling = Layouts["4:4:4"];
        var low = JpegLosslessTestImage.CreateRandom(5, 4, sampling, 8, seed: 1, rgb: true);
        var image = JpegLosslessTestImage.CreateRandom(10, 8, sampling, 8, seed: 2, rgb: true);
        var lowData = low.Encode();
        var differences = JpegLosslessTestImage.FromSamples(10, 8, sampling, 8, rgb: true, (_, x, y) => (x + y) % 3).Encode(new JpegLosslessTestOptions { Predictor = 0, Differential = true });
        using (var decoded = Image.Load(Hierarchical(image, lowData, 0x11, differences)))
        {
            Assert.Equal(new Size(10, 8), decoded.Size);
        }

        static InvalidImageContentException Invalid(byte[] data) => Assert.Throws<InvalidImageContentException>(() => Image.Load(data));

        // A differential frame without DHP segment, and a hierarchical image whose first frame is differential
        Assert.Contains("not in a hierarchical image", Invalid([0xFF, 0xD8, .. differences.AsSpan(2)]).Message, StringComparison.Ordinal);
        Assert.Contains("first frame", Invalid(Hierarchical(image, differences, 0x00, differences)).Message, StringComparison.Ordinal);

        // EXP values other than 0 and 1, a reference that does not have the size of the frame, a last frame smaller than the image
        Assert.Contains("EXP", Invalid(Hierarchical(image, lowData, 0x21, differences)).Message, StringComparison.Ordinal);
        Assert.Contains("does not have the size", Invalid(Hierarchical(image, lowData, 0x10, differences)).Message, StringComparison.Ordinal);
        Assert.Contains("last frame", Invalid([0xFF, 0xD8, .. Dhp(image), .. lowData.AsSpan(2)]).Message, StringComparison.Ordinal);

        // The differences are not predicted: a differential scan selects the predictor 0
        var predicted = JpegLosslessTestImage.FromSamples(10, 8, sampling, 8, rgb: true, (_, _, _) => 0).Encode(new JpegLosslessTestOptions { Predictor = 1, FrameMarker = 0xC7 });
        Assert.Contains("must be 0", Invalid(Hierarchical(image, lowData, 0x11, predicted)).Message, StringComparison.Ordinal);

        // A frame that does not code every component of the image
        var gray = JpegLosslessTestImage.CreateRandom(5, 4, Layouts["gray"], 8, seed: 3).Encode();
        Assert.Equal("JPEG hierarchical partial frames", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Hierarchical(image, gray, 0x11, differences))).Feature);
    }

    /// <summary>Assembles a hierarchical file: the DHP segment of an image, the frames of two files (without their SOI and EOI markers) and an EXP segment between them.</summary>
    private static byte[] Hierarchical(JpegLosslessTestImage image, byte[] first, int expansion, byte[] second)
        => [0xFF, 0xD8, .. Dhp(image), .. first.AsSpan(2, first.Length - 4), .. JpegTestImage.Segment(0xDF, [(byte)expansion]), .. second.AsSpan(2, second.Length - 4), 0xFF, 0xD9];

    private static byte[] Dhp(JpegLosslessTestImage image)
    {
        var header = new List<byte> { (byte)image.Precision, (byte)(image.Height >> 8), (byte)image.Height, (byte)(image.Width >> 8), (byte)image.Width, (byte)image.Components.Length };
        foreach (var component in image.Components)
        {
            header.AddRange([component.Id, (byte)((component.Declared.H << 4) | component.Declared.V), 0]);
        }

        return JpegTestImage.Segment(0xDE, [.. header]);
    }

    /// <summary>
    /// A sample of a reference expanded by 2 (T.81 J.1.1.2): horizontally, then vertically, the new samples being the floored
    /// means of their two neighbors, the last sample repeated.
    /// </summary>
    private static int Expand(JpegLosslessTestImage.Component reference, int x, int y, bool horizontal, bool vertical)
    {
        int Horizontal(int row)
        {
            int At(int column) => reference.Samples[(row * reference.Width) + Math.Min(column, reference.Width - 1)];
            return !horizontal ? At(x) : (x & 1) == 0 ? At(x >> 1) : (At(x >> 1) + At((x >> 1) + 1)) >> 1;
        }

        if (!vertical)
            return Horizontal(y);

        var top = Horizontal(Math.Min(y >> 1, reference.Height - 1));
        return (y & 1) == 0 ? top : (top + Horizontal(Math.Min((y >> 1) + 1, reference.Height - 1))) >> 1;
    }

    private static byte[] Patch(byte[] data, int offset, byte value)
    {
        var result = data.ToArray();
        result[offset] = value;
        return result;
    }

    private static void AssertPixels(byte[] expected, Image image, string context)
    {
        var actual = GetBytes(image);
        if (expected.AsSpan().SequenceEqual(actual))
            return;

        var index = expected.AsSpan().CommonPrefixLength(actual);
        var channels = PixelFormats.GetBytesPerPixel(image.PixelFormat == PixelFormat.Rgb48 ? PixelFormat.Rgba64 : image.PixelFormat);
        var pixel = index / channels;
        Assert.Fail($"{context}: first difference at ({pixel % image.Width}, {pixel / image.Width}) channel {index % channels}: expected {expected[index]}, actual {actual[index]}.");
    }
}
