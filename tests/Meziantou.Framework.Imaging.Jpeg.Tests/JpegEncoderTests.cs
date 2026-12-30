using System.Buffers.Binary;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.TestHarness.Golden;
using Meziantou.Framework.Imaging.TestHarness.Jpeg;
using Meziantou.Framework.Imaging.TestHarness.Pixels;
using Meziantou.Framework.Imaging.TestHarness.Streams;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Baseline and progressive JPEG encoding through the public save and writer APIs. Output is validated without the library
/// decoder: the harness reader <see cref="ReferenceJpeg"/> checks the marker structure strictly and decodes the entropy-coded
/// data to quantized coefficients, which must equal the independent transcription of the encoder contract
/// (<see cref="JpegEncoderModel"/>: edge replication, JFIF YCbCr, chroma box filter, direct 2-D DCT, Annex K tables scaled
/// by the quality) except within 1e-3 of a rounding boundary; its plain reconstruction (direct IDCT, replicated chroma)
/// measures the quality per setting. Metadata is read with <see cref="EncodedFieldInspector"/>. The library decoder is only
/// a supplementary round trip. FFmpeg decodes the same kinds of outputs in the interoperability tests.
/// </summary>
public sealed class JpegEncoderTests
{
    private static readonly PixelFormat[] AllFormats = [PixelFormat.Rgba32, PixelFormat.Bgra32, PixelFormat.Rgb24, PixelFormat.Rgba64, PixelFormat.Gray8, PixelFormat.Gray16];
    private static readonly JpegChromaSubsampling[] AllSubsamplings = [JpegChromaSubsampling.Auto, JpegChromaSubsampling.Ratio444, JpegChromaSubsampling.Ratio422, JpegChromaSubsampling.Ratio420];
    private static readonly JpegEncodingProcess[] AllProcesses = [JpegEncodingProcess.Baseline, JpegEncodingProcess.Progressive];

    public static TheoryData<PixelFormat, JpegChromaSubsampling> FormatCases()
    {
        var data = new TheoryData<PixelFormat, JpegChromaSubsampling>();
        foreach (var format in AllFormats)
        {
            foreach (var subsampling in AllSubsamplings)
            {
                data.Add(format, subsampling);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FormatCases))]
    public void EveryPixelFormatSamplingAndSizeMatchesTheEncoderModel(PixelFormat format, JpegChromaSubsampling subsampling)
    {
        foreach (var (width, height) in new[] { (1, 1), (7, 5), (8, 8), (16, 16), (17, 9), (33, 31), (2, 40), (40, 3) })
        {
            var pixels = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(width, height, seed: width + height), format, LowBits);
            foreach (var process in AllProcesses)
            {
                var encoder = new JpegEncoder { Quality = 75, ChromaSubsampling = subsampling, Process = process, AllowBitDepthReduction = true };
                var jpeg = Encode(pixels, format, encoder);
                AssertMatchesModel(jpeg, JpegTestPatterns.ToEncodedSamples(pixels, background: null), encoder, $"{format} {width}x{height} {subsampling} {process}");
            }
        }
    }

    [Fact]
    public void ProgressiveScansFollowTheDocumentedProgression()
    {
        // The scans in the cjpeg scan-script notation: components, then Ss Se Ah Al
        string[] color = ["0,1,2: 0 0 0 1", "0: 1 5 0 2", "2: 1 63 0 1", "1: 1 63 0 1", "0: 6 63 0 2", "0: 1 63 2 1", "0,1,2: 0 0 1 0", "2: 1 63 1 0", "1: 1 63 1 0", "0: 1 63 1 0"];
        string[] gray = ["0: 0 0 0 1", "0: 1 5 0 2", "0: 6 63 0 2", "0: 1 63 2 1", "0: 0 0 1 0", "0: 1 63 1 0"];
        var source = JpegTestPatterns.PhotoLike(40, 24, seed: 4);
        foreach (var subsampling in AllSubsamplings)
        {
            using var image = Rgb(source);
            var reference = ReferenceJpeg.Parse(Encode(image, new JpegEncoder { ChromaSubsampling = subsampling, Process = JpegEncodingProcess.Progressive }));
            Assert.True(reference.IsProgressive);
            Assert.Equal(color, reference.Scans.Select(Describe));

            // SOI, JFIF, DQT and SOF2, then each scan after the Huffman tables computed for it; a DC refinement scan has none
            Assert.Equal(["APP0", "DQT", "SOF2", "DHT", "SOS", "DHT", "SOS", "DHT", "SOS", "DHT", "SOS", "DHT", "SOS", "DHT", "SOS", "SOS", "DHT", "SOS", "DHT", "SOS", "DHT", "SOS"], reference.SegmentNames);

            // The luminance uses the tables 0 and the chrominance the tables 1, whatever the scan
            Assert.All(reference.Scans, scan => Assert.All(scan.Components, component =>
            {
                var table = component.Index == 0 ? 0 : 1;
                Assert.Equal((scan.SpectralStart == 0 && scan.SuccessiveHigh == 0 ? table : 0, scan.SpectralStart > 0 ? table : 0), (component.DcTable, component.AcTable));
            }));

            // The first DHT segment defines the two DC tables of the first scan, the others one AC table
            var tables = reference.GetSegments(0xC4).Select(segment => segment.Payload.Span[0]).ToArray();
            Assert.Equal([0x00, 0x10, 0x11, 0x11, 0x10, 0x10, 0x11, 0x11, 0x10], tables);
        }

        using var grayImage = EncoderSources.CreateImage(JpegTestPatterns.ToFormat(source, PixelFormat.Gray8, LowBits), PixelFormat.Gray8);
        var grayReference = ReferenceJpeg.Parse(Encode(grayImage, new JpegEncoder { Process = JpegEncodingProcess.Progressive }));
        Assert.Equal(gray, grayReference.Scans.Select(Describe));
        Assert.Equal(["APP0", "DQT", "SOF2", "DHT", "SOS", "DHT", "SOS", "DHT", "SOS", "DHT", "SOS", "SOS", "DHT", "SOS"], grayReference.SegmentNames);

        // The baseline process is unchanged: one scan and the four typical tables in one segment
        using var baseline = Rgb(source);
        var baselineReference = ReferenceJpeg.Parse(Encode(baseline, new JpegEncoder()));
        Assert.False(baselineReference.IsProgressive);
        Assert.Equal(["0,1,2: 0 63 0 0"], baselineReference.Scans.Select(Describe));
        Assert.Equal(["APP0", "DQT", "SOF0", "DHT", "SOS"], baselineReference.SegmentNames);
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegEncoder { Process = (JpegEncodingProcess)3 });

        static string Describe(ReferenceJpegScan scan)
            => string.Create(CultureInfo.InvariantCulture, $"{string.Join(',', scan.Components.Select(component => component.Index))}: {scan.SpectralStart} {scan.SpectralEnd} {scan.SuccessiveHigh} {scan.SuccessiveLow}");
    }

    [Theory]
    [InlineData(JpegChromaSubsampling.Ratio444, 100)]
    [InlineData(JpegChromaSubsampling.Ratio422, 90)]
    [InlineData(JpegChromaSubsampling.Ratio420, 40)]
    [InlineData(JpegChromaSubsampling.Ratio420, 3)]
    public void ProgressiveOutputCodesTheCoefficientsOfTheBaselineOutput(JpegChromaSubsampling subsampling, int quality)
    {
        // Sizes with partial MCUs: the luminance grid of whole MCUs then has blocks that hold no sample of the image, whose
        // AC coefficients no progressive scan codes
        foreach (var (width, height) in new[] { (1, 1), (9, 9), (17, 8), (24, 40), (70, 51) })
        {
            foreach (var source in new[] { JpegTestPatterns.PhotoLike(width, height, seed: 21), Noise(width, height, seed: 22) })
            {
                using var image = Rgb(source);
                var baseline = ReferenceJpeg.Parse(Encode(image, new JpegEncoder { Quality = quality, ChromaSubsampling = subsampling }));
                var progressive = ReferenceJpeg.Parse(Encode(image, new JpegEncoder { Quality = quality, ChromaSubsampling = subsampling, Process = JpegEncodingProcess.Progressive }));
                var expected = baseline.DecodeCoefficients();
                var actual = progressive.DecodeCoefficients();
                for (var c = 0; c < expected.Count; c++)
                {
                    Assert.Equal((expected[c].BlocksX, expected[c].BlocksY), (actual[c].BlocksX, actual[c].BlocksY));
                    Assert.Equal(((progressive.GetComponentWidth(c) + 7) / 8, (progressive.GetComponentHeight(c) + 7) / 8), (actual[c].AcBlocksX, actual[c].AcBlocksY));
                    for (var by = 0; by < expected[c].BlocksY; by++)
                    {
                        for (var bx = 0; bx < expected[c].BlocksX; bx++)
                        {
                            var coded = bx < actual[c].AcBlocksX && by < actual[c].AcBlocksY;
                            var block = actual[c].GetBlock(bx, by);
                            Assert.Equal(expected[c].GetBlock(bx, by)[0], block[0]);
                            Assert.True(coded ? expected[c].GetBlock(bx, by).SequenceEqual(block) : !block[1..].ContainsAnyExcept(0), $"{width}x{height} component {c} block {bx},{by}");
                        }
                    }
                }

                // Same coefficients for every sample of the image: the same pixels
                Assert.Equal(baseline.DecodePixels().Span, progressive.DecodePixels().Span);
            }
        }
    }

    [Fact]
    public void ProgressiveEndOfBandRunsAreSplitAtTheirLongestCode()
    {
        // A flat image: every block ends each AC band at once, so each AC scan is one run of blocks. A run code counts at
        // most 32767 blocks: this image has 33124
        const int Size = 1456;
        using var image = new Image<Gray8>(Size, Size, new Gray8(77));
        var jpeg = Encode(image, new JpegEncoder { Process = JpegEncodingProcess.Progressive });
        var reference = ReferenceJpeg.Parse(jpeg);
        var blocks = Assert.Single(reference.DecodeCoefficients());
        Assert.Equal((Size / 8, Size / 8), (blocks.BlocksX, blocks.BlocksY));
        var first = blocks.GetBlock(0, 0).ToArray();
        Assert.NotEqual(0, first[0]);
        Assert.DoesNotContain(first.Skip(1), value => value != 0);
        for (var block = 0; block < blocks.BlocksX * blocks.BlocksY; block++)
        {
            Assert.True(blocks.Coefficients.Span.Slice(block * 64, 64).SequenceEqual(first));
        }

        // The two DC scans take one bit per block; each of the four AC scans holds two run codes and nothing else
        Assert.InRange(jpeg.Length, 2 * (blocks.BlocksX * blocks.BlocksY / 8), (2 * (blocks.BlocksX * blocks.BlocksY / 8)) + 1000);
        Assert.Equal(blocks.Coefficients.ToArray(), ReferenceJpeg.Parse(Encode(image, new JpegEncoder())).DecodeCoefficients()[0].Coefficients.ToArray());
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ScanHuffmanTablesAreValidForAnyStatistics()
    {
        var scope = AllocationScope.Create(configuration: null);
        var random = new Random(33);
        var histogram = new uint[256];
        for (var iteration = 0; iteration < 400; iteration++)
        {
            Array.Clear(histogram);
            var used = iteration switch
            {
                0 => 1,
                1 => 2,
                2 => 256,
                _ => random.Next(1, 257),
            };

            // Counts that grow like the Fibonacci numbers give the deepest Huffman trees, and counts of any magnitude deep
            // ones: the lengths must be limited. Counts of the same magnitude give a shallow tree, which is not limited
            var kind = iteration % 3;
            var (a, b) = (1u, 1u);
            for (var i = 0; i < used; i++)
            {
                var symbol = iteration < 3 ? i : random.Next(256);
                histogram[symbol] = kind switch
                {
                    0 => a,
                    1 => (uint)random.Next(1, 1 << random.Next(1, 20)),
                    _ => (uint)random.Next(1000, 2000),
                };
                (a, b) = (b, Math.Min(a + b, uint.MaxValue / 4));
            }

            // The tables of the progressive scans, and those of the procedure of Annex K for the baseline scan
            var costs = new List<long>();
            foreach (var table in new[] { JpegHuffmanCodeBuilder.Build(scope, histogram), JpegHuffmanCodeBuilder.BuildAnnexK(histogram) })
            {
                var codes = new HashSet<(int Length, uint Code)>();
                var space = 0d;
                var cost = 0L;
                for (var symbol = 0; symbol < 256; symbol++)
                {
                    var length = table.GetLength(symbol);
                    Assert.Equal(histogram[symbol] != 0, length != 0);
                    if (length == 0)
                        continue;

                    // At most 16 bits, never made of 1-bits only (T.81 C.2), and no code is the start of another one
                    Assert.InRange(length, 1, 16);
                    Assert.NotEqual((1u << length) - 1, table.GetCode(symbol));
                    Assert.True(codes.Add((length, table.GetCode(symbol))));
                    space += Math.Pow(2, -length);
                    cost += (long)histogram[symbol] * length;
                }

                Assert.All(codes, code => Assert.DoesNotContain(codes, other => other.Length < code.Length && code.Code >> (code.Length - other.Length) == other.Code));
                Assert.True(space < 1);
                Assert.Equal(codes.Count, table.Values.Length);
                costs.Add(cost);

                // A Huffman code: more frequent symbols never have longer codes, unless the lengths had to be limited
                if (kind == 2)
                {
                    for (var x = 0; x < 256; x++)
                    {
                        for (var y = 0; y < 256; y++)
                        {
                            Assert.False(histogram[x] > histogram[y] && histogram[y] != 0 && table.GetLength(x) > table.GetLength(y), $"Iteration {iteration}: {x} and {y}.");
                        }
                    }
                }
            }

            // Without limitation, both are Huffman codes (with the reserved symbol given the longest code): the same size
            if (kind == 2)
            {
                Assert.Equal(costs[0], costs[1]);
            }
        }
    }

    [Fact]
    public void TheTablesOfAnnexKAreSharedByTheDecoders()
    {
        var luminanceAc = JpegHuffmanTable.TryCreate(JpegEncodingTables.LuminanceAcBits, JpegEncodingTables.LuminanceAcValues, out var error, ac: true);
        Assert.Null(error);
        Assert.Same(luminanceAc, JpegHuffmanTable.TryCreate(JpegEncodingTables.LuminanceAcBits, JpegEncodingTables.LuminanceAcValues, out _, ac: true));

        // The same codes for another class of table, or other codes, are a table of their own
        var asDc = JpegHuffmanTable.TryCreate(JpegEncodingTables.LuminanceAcBits, JpegEncodingTables.LuminanceAcValues, out _, ac: false);
        Assert.NotSame(luminanceAc, asDc);
        var values = JpegEncodingTables.LuminanceAcValues.ToArray();
        (values[0], values[1]) = (values[1], values[0]);
        var other = JpegHuffmanTable.TryCreate(JpegEncodingTables.LuminanceAcBits, values, out _, ac: true);
        Assert.NotSame(luminanceAc, other);

        Assert.NotNull(other);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ScanHuffmanTablesListTheSymbolsLikeTheReferenceProcedures()
    {
        var scope = AllocationScope.Create(configuration: null);
        var random = new Random(34);
        var histogram = new uint[256];
        for (var iteration = 0; iteration < 600; iteration++)
        {
            Array.Clear(histogram);
            var used = iteration switch
            {
                0 => 1,
                1 => 2,
                2 => 256,
                _ => random.Next(1, 257),
            };

            var (a, b) = (1u, 1u);
            for (var i = 0; i < used; i++)
            {
                var symbol = iteration < 3 ? i : random.Next(256);
                histogram[symbol] = (iteration % 4) switch
                {
                    0 => a,
                    1 => (uint)random.Next(1, 1 << random.Next(1, 20)),
                    2 => (uint)random.Next(1, 4),
                    _ => (uint)random.Next(1000, 2000),
                };
                (a, b) = (b, Math.Min(a + b, uint.MaxValue / 4));
            }

            var (bits, values) = ReferenceBuild(scope, histogram);
            var table = JpegHuffmanCodeBuilder.Build(scope, histogram);
            Assert.Equal(bits, table.Bits.ToArray());
            Assert.Equal(values, table.Values.ToArray());

            (bits, values) = ReferenceBuildAnnexK(histogram);
            table = JpegHuffmanCodeBuilder.BuildAnnexK(histogram);
            Assert.Equal(bits, table.Bits.ToArray());
            Assert.Equal(values, table.Values.ToArray());
        }

        // The lengths of the canonical builder, with the symbols listed by length then value one length at a time
        static (byte[] Bits, byte[] Values) ReferenceBuild(AllocationScope scope, uint[] histogram)
        {
            var counts = new uint[257];
            histogram.CopyTo(counts, 0);
            counts[256] = 1;
            var lengths = new byte[257];
            CanonicalHuffmanBuilder.BuildLengths(scope, counts, maxLength: 16, lengths);
            var longest = lengths[256];
            var longestSymbol = 256;
            for (var symbol = 0; symbol < 256; symbol++)
            {
                if (lengths[symbol] > longest)
                {
                    longest = lengths[symbol];
                    longestSymbol = symbol;
                }
            }

            (lengths[256], lengths[longestSymbol]) = (lengths[longestSymbol], lengths[256]);
            var bits = new byte[16];
            var values = new List<byte>();
            for (var length = 1; length <= 16; length++)
            {
                for (var symbol = 0; symbol < 256; symbol++)
                {
                    if (lengths[symbol] == length)
                    {
                        bits[length - 1]++;
                        values.Add((byte)symbol);
                    }
                }
            }

            return (bits, [.. values]);
        }

        // Figures K.1 to K.4, with the linear search of the two smallest frequencies (the largest symbol on a tie)
        static (byte[] Bits, byte[] Values) ReferenceBuildAnnexK(uint[] histogram)
        {
            var frequencies = new long[257];
            for (var symbol = 0; symbol < 256; symbol++)
            {
                frequencies[symbol] = histogram[symbol];
            }

            frequencies[256] = 1;
            var codeSizes = new int[257];
            var others = Enumerable.Repeat(-1, 257).ToArray();
            while (true)
            {
                var first = FindSmallest(frequencies, excluded: -1);
                var second = FindSmallest(frequencies, excluded: first);
                if (second < 0)
                    break;

                frequencies[first] += frequencies[second];
                frequencies[second] = 0;
                codeSizes[first]++;
                while (others[first] >= 0)
                {
                    first = others[first];
                    codeSizes[first]++;
                }

                others[first] = second;
                codeSizes[second]++;
                while (others[second] >= 0)
                {
                    second = others[second];
                    codeSizes[second]++;
                }
            }

            var sizes = new int[257];
            foreach (var size in codeSizes)
            {
                if (size > 0)
                {
                    sizes[size]++;
                }
            }

            var length = 256;
            for (; length > 16; length--)
            {
                while (sizes[length] > 0)
                {
                    var prefix = length - 2;
                    while (sizes[prefix] == 0)
                    {
                        prefix--;
                    }

                    sizes[length] -= 2;
                    sizes[length - 1]++;
                    sizes[prefix + 1] += 2;
                    sizes[prefix]--;
                }
            }

            while (sizes[length] == 0)
            {
                length--;
            }

            sizes[length]--;
            var bits = new byte[16];
            for (var size = 1; size <= 16; size++)
            {
                bits[size - 1] = (byte)sizes[size];
            }

            var values = new List<byte>();
            for (var size = 1; size <= 256; size++)
            {
                for (var symbol = 0; symbol < 256; symbol++)
                {
                    if (codeSizes[symbol] == size)
                    {
                        values.Add((byte)symbol);
                    }
                }
            }

            return (bits, [.. values]);
        }

        static int FindSmallest(long[] frequencies, int excluded)
        {
            var found = -1;
            var smallest = long.MaxValue;
            for (var symbol = 0; symbol < frequencies.Length; symbol++)
            {
                if (frequencies[symbol] != 0 && frequencies[symbol] <= smallest && symbol != excluded)
                {
                    smallest = frequencies[symbol];
                    found = symbol;
                }
            }

            return found;
        }
    }

    [Fact]
    public void QualityScalesTheQuantizationTables()
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(16, 16, seed: 1));
        var previousSize = 0;
        for (var quality = 1; quality <= 100; quality++)
        {
            var jpeg = Encode(image, new JpegEncoder { Quality = quality, ChromaSubsampling = JpegChromaSubsampling.Ratio444 });
            var reference = ReferenceJpeg.Parse(jpeg);
            Assert.Equal(JpegEncoderModel.ScaleTable(JpegEncoderModel.LuminanceTable, quality), reference.GetQuantizationTable(0));
            Assert.Equal(JpegEncoderModel.ScaleTable(JpegEncoderModel.ChrominanceTable, quality), reference.GetQuantizationTable(1));
            Assert.Equal(0, reference.Components[0].QuantizationTable);
            Assert.Equal(1, reference.Components[1].QuantizationTable);
            Assert.Equal(1, reference.Components[2].QuantizationTable);
            if (quality % 10 == 0)
            {
                // Finer quantization never makes this image smaller by more than a few bytes of entropy-coding noise
                Assert.True(jpeg.Length + 16 >= previousSize, string.Create(CultureInfo.InvariantCulture, $"Quality {quality}: {jpeg.Length} bytes after {previousSize}."));
                previousSize = jpeg.Length;
            }
        }

        // Quality 50 is the base table itself, 100 is all ones, 1 clamps to 255
        Assert.Equal(JpegEncoderModel.LuminanceTable, ReferenceJpeg.Parse(Encode(image, new JpegEncoder { Quality = 50 })).GetQuantizationTable(0));
        Assert.All(ReferenceJpeg.Parse(Encode(image, new JpegEncoder { Quality = 100 })).GetQuantizationTable(1), value => Assert.Equal(1, value));
        Assert.All(ReferenceJpeg.Parse(Encode(image, new JpegEncoder { Quality = 1 })).GetQuantizationTable(1), value => Assert.Equal(255, value));
        Assert.Equal(5000, JpegEncodingTables.GetQualityScale(1));
        Assert.Equal(102, JpegEncodingTables.GetQualityScale(49));
        Assert.Equal(100, JpegEncodingTables.GetQualityScale(50));
        Assert.Equal(0, JpegEncodingTables.GetQualityScale(100));
    }

    [Fact]
    public void HuffmanTablesAreTheTypicalAnnexKTables()
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(16, 16, seed: 1));
        var reference = ReferenceJpeg.Parse(Encode(image, new JpegEncoder { OptimizeHuffmanTables = false }));
        Assert.Equal(new ReferenceJpegComponent(1, 2, 2, 0, 0, 0), reference.Components[0]);
        Assert.Equal(new ReferenceJpegComponent(2, 1, 1, 1, 1, 1), reference.Components[1]);
        Assert.Equal(new ReferenceJpegComponent(3, 1, 1, 1, 1, 1), reference.Components[2]);

        // Code lengths printed in T.81 tables K.3 to K.6
        var luminanceDc = reference.GetHuffmanCodeLengths(0, 0);
        Assert.Equal([2, 3, 3, 3, 3, 3, 4, 5, 6, 7, 8, 9], luminanceDc.Take(12));
        var chrominanceDc = reference.GetHuffmanCodeLengths(0, 1);
        Assert.Equal([2, 2, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11], chrominanceDc.Take(12));
        var luminanceAc = reference.GetHuffmanCodeLengths(1, 0);
        Assert.Equal(4, luminanceAc[0x00]); // EOB 1010
        Assert.Equal(11, luminanceAc[0xF0]); // ZRL 11111111001
        Assert.Equal(2, luminanceAc[0x01]);
        Assert.Equal(16, luminanceAc[0xFA]);
        var chrominanceAc = reference.GetHuffmanCodeLengths(1, 1);
        Assert.Equal(2, chrominanceAc[0x00]); // EOB 00
        Assert.Equal(10, chrominanceAc[0xF0]); // ZRL 1111111010
        Assert.Equal(16, chrominanceAc[0xFA]);

        // Every baseline symbol has a code: DC categories 0-11; AC EOB, ZRL and every run/size with sizes 1-10
        foreach (var table in new[] { luminanceAc, chrominanceAc })
        {
            Assert.Equal(162, table.Count(length => length > 0));
            for (var run = 0; run < 16; run++)
            {
                for (var size = 1; size <= 10; size++)
                {
                    Assert.InRange(table[(run << 4) | size], 1, 16);
                }
            }
        }

        Assert.Throws<ArgumentException>(() => new JpegHuffmanEncoder([2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [0, 1, 2])); // 3 codes of length <= 2 plus one more: oversubscribed
        Assert.Throws<ArgumentException>(() => new JpegHuffmanEncoder([0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [5, 5]));
        Assert.Throws<ArgumentException>(() => new JpegHuffmanEncoder([0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [5]));
    }

    [Fact]
    public void CodingOptionsHaveDefaultsAndAreValidated()
    {
        var defaults = new JpegEncoder();
        Assert.True(defaults.OptimizeHuffmanTables);
        Assert.Equal(0, defaults.RestartInterval);
        Assert.Equal(65535, new JpegEncoder { RestartInterval = 65535 }.RestartInterval);
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegEncoder { RestartInterval = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegEncoder { RestartInterval = 65536 });

        // The scans of the progressive process always have computed tables: the option changes nothing
        using var image = Rgb(JpegTestPatterns.PhotoLike(40, 24, seed: 4));
        Assert.Equal(Encode(image, new JpegEncoder { Process = JpegEncodingProcess.Progressive }), Encode(image, new JpegEncoder { Process = JpegEncodingProcess.Progressive, OptimizeHuffmanTables = false }));
    }

    [Fact]
    public void OptimizedHuffmanTablesCodeTheSameCoefficientsInFewerBytes()
    {
        // Partial MCUs, every sampling and extreme qualities: the coefficients of the encoder model, in fewer bytes
        foreach (var (width, height) in new[] { (1, 1), (17, 9), (96, 64), (301, 259) })
        {
            foreach (var format in new[] { PixelFormat.Rgb24, PixelFormat.Gray8 })
            {
                var pixels = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(width, height, seed: 13), format, LowBits);
                foreach (var subsampling in format == PixelFormat.Gray8 ? new[] { JpegChromaSubsampling.Auto } : AllSubsamplings[1..])
                {
                    foreach (var quality in (int[])[5, 75, 100])
                    {
                        var context = string.Create(CultureInfo.InvariantCulture, $"{format} {width}x{height} {subsampling} quality {quality}");
                        var typical = Encode(pixels, format, new JpegEncoder { Quality = quality, ChromaSubsampling = subsampling, OptimizeHuffmanTables = false });
                        var encoder = new JpegEncoder { Quality = quality, ChromaSubsampling = subsampling, OptimizeHuffmanTables = true };
                        var optimized = Encode(pixels, format, encoder);
                        AssertMatchesModel(optimized, JpegTestPatterns.ToEncodedSamples(pixels, background: null), encoder, context);
                        var reference = ReferenceJpeg.Parse(optimized);
                        Assert.Equal(["APP0", "DQT", "SOF0", "DHT", "SOS"], reference.SegmentNames);
                        AssertSameCoefficients(ReferenceJpeg.Parse(typical), reference, context);
                        Assert.HasCountLessThan(typical.Length, optimized, context);
                    }
                }
            }
        }
    }

    [Fact]
    public void OptimizedHuffmanTablesAreThoseOfTheProcedureOfAnnexK()
    {
        // jpegtran -optimize (libjpeg-turbo 3.2.1), which builds its tables by the procedure of T.81 section K.2, rewrites
        // the output with the typical tables of this 64x48 image with these tables and the same number of entropy-coded bytes. Images of
        // whole MCUs only: jpegtran writes its own blocks past the edges
        var pixels = JpegTestPatterns.PhotoLike(64, 48, seed: 3);
        var reference = ReferenceJpeg.Parse(Encode(pixels, PixelFormat.Rgb24, new JpegEncoder { Quality = 75, OptimizeHuffmanTables = true }));
        Assert.Equal("000001040301000000000000000000000005020306070004080110000102030507040203000000000000000100020411210305121331415161718191B11422A1F032D206E2F101000300020300000000000000000000000304050206000107110001030205030500000000000000000000010212031104132131410551811422526191", Convert.ToHexString(reference.GetSegments(0xC4).Single().Payload.Span));
        Assert.Equal(499, reference.EntropyCodedLength);
    }

    [Theory]
    [InlineData(JpegEncodingProcess.Baseline, false)]
    [InlineData(JpegEncodingProcess.Baseline, true)]
    [InlineData(JpegEncodingProcess.Progressive, false)]
    public void RestartIntervalsSplitEveryScanWithoutChangingTheCoefficients(JpegEncodingProcess process, bool optimize)
    {
        // Intervals of one MCU, that do not divide the number of MCUs, of one MCU row, and as long as the scan or longer.
        // The harness reader requires each marker in sequence after exactly the MCUs of its interval, the padding of the
        // byte before it, predictions from 0 after it, no end-of-band run across it and no marker anywhere else
        foreach (var (width, height) in new[] { (1, 1), (17, 9), (70, 51) })
        {
            foreach (var format in new[] { PixelFormat.Rgb24, PixelFormat.Gray8 })
            {
                var pixels = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(width, height, seed: 17), format, LowBits);
                foreach (var subsampling in format == PixelFormat.Gray8 ? new[] { JpegChromaSubsampling.Auto } : AllSubsamplings[1..])
                {
                    var plain = Encode(pixels, format, new JpegEncoder { Quality = 85, ChromaSubsampling = subsampling, Process = process, OptimizeHuffmanTables = optimize });
                    var expected = ReferenceJpeg.Parse(plain);
                    Assert.Equal(0, expected.RestartInterval);
                    using var expectedImage = Image.Load(plain);
                    var expectedPixels = ImageSnapshots.CaptureFrame(expectedImage.Frames[0]);
                    var mcus = expected.McusX * expected.McusY;
                    foreach (var interval in new[] { 1, 2, 3, expected.McusX, mcus - 1, mcus, mcus + 1, 65535 }.Where(interval => interval > 0).Distinct())
                    {
                        var context = string.Create(CultureInfo.InvariantCulture, $"{format} {width}x{height} {subsampling} {process} optimized {optimize} interval {interval}");
                        var encoder = new JpegEncoder { Quality = 85, ChromaSubsampling = subsampling, Process = process, OptimizeHuffmanTables = optimize, RestartInterval = interval };
                        var jpeg = Encode(pixels, format, encoder);
                        var reference = ReferenceJpeg.Parse(jpeg);
                        Assert.Equal(interval, reference.RestartInterval);
                        var names = reference.SegmentNames.ToList();
                        Assert.Equal("DRI", names[names.IndexOf(process == JpegEncodingProcess.Progressive ? "SOF2" : "SOF0") + 1]);
                        AssertSameCoefficients(expected, reference, context);

                        // One marker per interval but the last of each scan
                        Assert.Equal(reference.Scans.Sum(scan => (GetScanMcuCount(reference, scan) - 1) / interval), CountRestartMarkers(jpeg), context);

                        using var decoded = Image.Load(jpeg);
                        Assert.True(expectedPixels.Span.SequenceEqual(ImageSnapshots.CaptureFrame(decoded.Frames[0]).Span), context);
                    }
                }
            }
        }

        static int GetScanMcuCount(ReferenceJpeg reference, ReferenceJpegScan scan)
        {
            if (scan.Components.Count > 1)
                return reference.McusX * reference.McusY;

            // A scan of one component: one block per MCU, the blocks of the samples of the component (T.81 A.2.2)
            var component = scan.Components[0].Index;
            return ((reference.GetComponentWidth(component) + 7) / 8) * ((reference.GetComponentHeight(component) + 7) / 8);
        }

        static int CountRestartMarkers(byte[] jpeg)
        {
            // After the first scan header: the entropy-coded data stuffs a zero after 0xFF, and DHT segments hold no 0xFF
            var count = 0;
            for (var i = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]); i < jpeg.Length - 1; i++)
            {
                if (jpeg[i] == 0xFF && jpeg[i + 1] is >= 0xD0 and <= 0xD7)
                {
                    count++;
                }
            }

            return count;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptimizedTablesKeepTheCoefficientsAndStreamTheScan(bool asynchronous)
    {
        // The writer flushes its output buffer many times; restart markers fall anywhere in the buffers
        const int Width = 1200;
        const int Height = 800;
        var source = JpegTestPatterns.PhotoLike(Width, Height, seed: 9);
        using var image = Rgb(source);
        using var stream = new TestOutputStream { ForbidSynchronousWrites = asynchronous, ForbidAsynchronousWrites = !asynchronous };
        var encoder = new JpegEncoder { Quality = 100, ChromaSubsampling = JpegChromaSubsampling.Ratio444, OptimizeHuffmanTables = true, RestartInterval = 7 };
        long peak;
        using (var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(Width, Height) { Encoder = encoder }))
        {
            if (asynchronous)
            {
                await writer.WriteFrameAsync(image.Frames[0], XunitCancellationToken);
                await writer.CompleteAsync(XunitCancellationToken);
            }
            else
            {
                writer.WriteFrame(image.Frames[0]);
                writer.Complete();
            }

            peak = writer.Core.Scope.GetDiagnostics().PeakLiveBytes;
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
        }

        // Two bytes per coefficient of the three components, one MCU row of samples and the output buffer
        var coefficientBytes = (long)Width * Height * 3 * sizeof(short);
        Assert.InRange(peak, coefficientBytes, coefficientBytes + (coefficientBytes / 4));
        Assert.InRange(asynchronous ? stream.AsynchronousWriteCount : stream.SynchronousWriteCount, 4, int.MaxValue);
        var reference = ReferenceJpeg.Parse(stream.ToArray());
        Assert.Equal(7, reference.RestartInterval);
        using var typical = new TestOutputStream();
        image.Save(typical, new JpegEncoder { Quality = 100, ChromaSubsampling = JpegChromaSubsampling.Ratio444, OptimizeHuffmanTables = false });
        Assert.True(stream.BytesWritten < typical.BytesWritten);
        AssertSameCoefficients(ReferenceJpeg.Parse(typical.ToArray()), reference, "1200x800");
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ForwardDctMatchesTheDirectTransform()
    {
        // The separable transform with literal basis constants equals the direct 2-D formula of T.81 A.3.3
        var random = new Random(15);
        Span<float> samples = stackalloc float[64];
        Span<int> coefficients = stackalloc int[64];
        var scratch = new double[64];
        var quantization = new ushort[64];
        quantization.AsSpan().Fill(1);
        var divisors = new double[64];
        JpegForwardDct.CreateDivisors(quantization, divisors);
        var nearTies = 0;
        for (var iteration = 0; iteration < 5000; iteration++)
        {
            for (var i = 0; i < 64; i++)
            {
                samples[i] = iteration % 3 == 0 ? random.Next(256) - 128 : (float)((random.NextDouble() * 255.5) - 128);
            }

            JpegForwardDct.TransformAndQuantize(samples, 8, divisors, scratch, coefficients);
            for (var v = 0; v < 8; v++)
            {
                for (var u = 0; u < 8; u++)
                {
                    var sum = 0d;
                    for (var y = 0; y < 8; y++)
                    {
                        for (var x = 0; x < 8; x++)
                        {
                            sum += samples[(y * 8) + x] * Math.Cos(((2 * x) + 1) * u * Math.PI / 16) * Math.Cos(((2 * y) + 1) * v * Math.PI / 16);
                        }
                    }

                    var exact = sum / 4 * (u == 0 ? 1 / Math.Sqrt(2) : 1) * (v == 0 ? 1 / Math.Sqrt(2) : 1);
                    var actual = coefficients[IndexOfZigZag((v * 8) + u)];

                    // To nearest for DC; towards zero up to 0.6 above an integer for AC
                    var threshold = u + v == 0 ? 0.5 : 0.6;
                    var expected = (int)(exact + Math.CopySign(1 - threshold, exact));
                    if (actual != expected)
                    {
                        Assert.True(Math.Abs(Math.Abs(exact - Math.Truncate(exact)) - threshold) < 1e-9, string.Create(CultureInfo.InvariantCulture, $"({u}, {v}): {actual} instead of {exact}."));
                        nearTies++;
                    }
                }
            }
        }

        // Integer samples make exact ties frequent (for example a DC sum of 8k + 4): either neighbor is accepted there only
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{nearTies} exact tie(s) rounded to the other neighbor."));
    }

    [Fact]
    public void ReconstructionQualityAndSizeFollowTheSettings()
    {
        // Photo-like content: PSNR of the plain reference reconstruction (replicated chroma) against the source
        var source = JpegTestPatterns.PhotoLike(96, 64, seed: 7);
        using var image = Rgb(source);
        var output = TestContext.Current.TestOutputHelper;
        foreach (var (subsampling, quality, minimumPsnr) in QualityThresholds)
        {
            var jpeg = Encode(image, new JpegEncoder { Quality = quality, ChromaSubsampling = subsampling });
            var error = ReconstructionError.Measure(source, ReferenceJpeg.Parse(jpeg).DecodePixels());
            output?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{subsampling} q{quality}: {jpeg.Length} bytes, {error.Describe()}"));
            Assert.True(error.Psnr >= minimumPsnr && (quality < 50 || error.MaxChannelBias < 0.5), string.Create(CultureInfo.InvariantCulture, $"{subsampling} q{quality}: {error.Describe()} (minimum {minimumPsnr} dB)."));
        }

        var gray = JpegTestPatterns.ToGray(source);
        using var grayImage = EncoderSources.CreateImage(gray, PixelFormat.Gray8);
        foreach (var (quality, minimumPsnr) in GrayQualityThresholds)
        {
            var jpeg = Encode(grayImage, new JpegEncoder { Quality = quality });
            var error = ReconstructionError.Measure(gray, ReferenceJpeg.Parse(jpeg).DecodePixels());
            output?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Gray q{quality}: {jpeg.Length} bytes, {error.Describe()}"));
            Assert.True(error.Psnr >= minimumPsnr, string.Create(CultureInfo.InvariantCulture, $"Gray q{quality}: {error.Describe()} (minimum {minimumPsnr} dB)."));
        }
    }

    /// <summary>
    /// Documented per-setting minimum PSNR (dB) of the 96x64 photo-like source through the reference reconstruction (direct
    /// IDCT, chroma replicated), about 1 dB below the values measured when the encoder was written. 4:2:0 and
    /// 4:2:2 are bounded by the chroma resolution of the saturated edges, not by the quantization.
    /// </summary>
    internal static IReadOnlyList<(JpegChromaSubsampling Subsampling, int Quality, double MinimumPsnr)> QualityThresholds { get; } =
    [
        (JpegChromaSubsampling.Ratio444, 1, 20),
        (JpegChromaSubsampling.Ratio444, 10, 25),
        (JpegChromaSubsampling.Ratio444, 25, 28),
        (JpegChromaSubsampling.Ratio444, 50, 30),
        (JpegChromaSubsampling.Ratio444, 75, 32),
        (JpegChromaSubsampling.Ratio444, 90, 36),
        (JpegChromaSubsampling.Ratio444, 95, 39),
        (JpegChromaSubsampling.Ratio444, 100, 49),
        (JpegChromaSubsampling.Ratio422, 10, 25),
        (JpegChromaSubsampling.Ratio422, 50, 29.5),
        (JpegChromaSubsampling.Ratio422, 75, 31),
        (JpegChromaSubsampling.Ratio422, 90, 34.5),
        (JpegChromaSubsampling.Ratio422, 100, 38.5),
        (JpegChromaSubsampling.Ratio420, 1, 20),
        (JpegChromaSubsampling.Ratio420, 10, 24),
        (JpegChromaSubsampling.Ratio420, 50, 28.5),
        (JpegChromaSubsampling.Ratio420, 75, 30),
        (JpegChromaSubsampling.Ratio420, 90, 32.5),
        (JpegChromaSubsampling.Ratio420, 100, 34.5),
        (JpegChromaSubsampling.Auto, 90, 32.5),
    ];

    internal static IReadOnlyList<(int Quality, double MinimumPsnr)> GrayQualityThresholds { get; } = [(1, 23), (10, 28), (50, 32), (75, 34.5), (90, 40), (100, 57)];

    [Theory]
    [InlineData(JpegChromaSubsampling.Ratio444)]
    [InlineData(JpegChromaSubsampling.Ratio422)]
    [InlineData(JpegChromaSubsampling.Ratio420)]
    public void SolidColorsKeepTheirChannelsAndRange(JpegChromaSubsampling subsampling)
    {
        // MCU-aligned solid patches: a channel swap, a limited-range conversion or a chroma offset moves the patch means
        var source = JpegTestPatterns.ColorPatches();
        using var image = Rgb(source);
        var decoded = ReferenceJpeg.Parse(Encode(image, new JpegEncoder { Quality = 95, ChromaSubsampling = subsampling })).DecodePixels();
        for (var patch = 0; patch < JpegTestPatterns.PatchColors.Count; patch++)
        {
            var expected = JpegTestPatterns.PatchColors[patch];
            var x0 = patch % 4 * 16;
            var y0 = patch / 4 * 16;
            for (var c = 0; c < 3; c++)
            {
                double sum = 0;
                for (var y = 0; y < 16; y++)
                {
                    for (var x = 0; x < 16; x++)
                    {
                        sum += decoded.GetSample(x0 + x, y0 + y, c);
                    }
                }

                var mean = sum / 256;
                var target = c switch { 0 => expected.R, 1 => expected.G, _ => expected.B };
                Assert.True(Math.Abs(mean - target) <= 2.5, string.Create(CultureInfo.InvariantCulture, $"Patch {patch} {expected} channel {c}: mean {mean:F2} ({subsampling})."));
            }
        }
    }

    [Fact]
    public void ChromaSubsamplingAveragesExactlyTheDocumentedDirections()
    {
        // Saturated red/blue one-pixel stripes: rows of one color survive 4:2:2 (horizontal halving only) but not 4:2:0;
        // columns of one color are averaged by both; 4:4:4 keeps both
        (byte, byte, byte) red = (230, 20, 30);
        (byte, byte, byte) blue = (20, 40, 230);
        var horizontalStripes = JpegTestPatterns.TwoColors(32, 32, red, blue, (_, y) => y % 2 == 1);
        var verticalStripes = JpegTestPatterns.TwoColors(32, 32, red, blue, (x, _) => x % 2 == 1);
        foreach (var (pattern, subsampling, preserved) in new[]
        {
            (horizontalStripes, JpegChromaSubsampling.Ratio444, true),
            (horizontalStripes, JpegChromaSubsampling.Ratio422, true),
            (horizontalStripes, JpegChromaSubsampling.Ratio420, false),
            (verticalStripes, JpegChromaSubsampling.Ratio444, true),
            (verticalStripes, JpegChromaSubsampling.Ratio422, false),
            (verticalStripes, JpegChromaSubsampling.Ratio420, false),
        })
        {
            using var image = Rgb(pattern);
            var encoder = new JpegEncoder { Quality = 100, ChromaSubsampling = subsampling };
            var jpeg = Encode(image, encoder);
            AssertMatchesModel(jpeg, pattern, encoder, $"stripes {subsampling}");
            var error = ReconstructionError.Measure(pattern, ReferenceJpeg.Parse(jpeg).DecodePixels());
            var context = string.Create(CultureInfo.InvariantCulture, $"{subsampling}, preserved {preserved}: {error.Describe()}");
            Assert.True(preserved ? error.Psnr > 38 : error.Psnr < 20, context);
        }
    }

    [Fact]
    public void ChannelOrderAndPrecisionDoNotChangeTheOutput()
    {
        // The same opaque pixels as RGB, RGBA and BGRA give identical files (RGBA and BGRA rows are read as they are
        // stored, in groups of 16 pixels, then the rest); 16-bit sources whose samples are exact expansions of 8-bit
        // values (v * 257) also do once reduced
        var source = JpegTestPatterns.PhotoLike(29, 19, seed: 3);
        var encoder = new JpegEncoder { Quality = 83, ChromaSubsampling = JpegChromaSubsampling.Ratio422, AllowBitDepthReduction = true };
        foreach (var (width, subsampling) in new[] { (29, JpegChromaSubsampling.Ratio422), (83, JpegChromaSubsampling.Ratio420), (83, JpegChromaSubsampling.Ratio444) })
        {
            var pixels = JpegTestPatterns.PhotoLike(width, 19, seed: 3);
            var options = new JpegEncoder { Quality = 83, ChromaSubsampling = subsampling, AllowBitDepthReduction = true };
            using var rgb = Rgb(pixels);
            var expected = Encode(rgb, options);
            foreach (var format in new[] { PixelFormat.Rgba32, PixelFormat.Bgra32, PixelFormat.Rgba64 })
            {
                Assert.Equal(expected, Encode(JpegTestPatterns.ToFormat(pixels, format), format, options));
            }
        }

        using var gray8 = EncoderSources.CreateImage(JpegTestPatterns.ToFormat(source, PixelFormat.Gray8), PixelFormat.Gray8);
        using var gray16 = EncoderSources.CreateImage(JpegTestPatterns.ToFormat(source, PixelFormat.Gray16), PixelFormat.Gray16);
        Assert.Equal(Encode(gray8, encoder), Encode(gray16, encoder));
    }

    [Theory]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.Gray16)]
    public void SixteenBitInputRequiresExplicitBitDepthReduction(PixelFormat format)
    {
        var source = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(12, 10, seed: 4), format, LowBits);
        using var image = EncoderSources.CreateImage(source, format);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new JpegEncoder()));
        Assert.Equal("Bit depth reduction", exception.Feature);
        Assert.Equal(ImageFormat.Jpeg, exception.Format);
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.CreateWriter<Rgba64>(new ThrowingStream(), new ImageWriterOptions(12, 10) { Encoder = new JpegEncoder() }));

        // Allowed: identical to encoding the explicit nearest reduction (v * 255 + 32767) / 65535
        var encoder = new JpegEncoder { AllowBitDepthReduction = true, Quality = 92 };
        var reduced = JpegTestPatterns.ToEncodedSamples(source, background: null);
        using var explicitReduction = EncoderSources.CreateImage(reduced, format == PixelFormat.Gray16 ? PixelFormat.Gray8 : PixelFormat.Rgb24);
        Assert.Equal(Encode(explicitReduction, encoder), Encode(image, encoder));
        using var cloned = format == PixelFormat.Gray16 ? (Image)image.CloneAs<Gray8>() : image.CloneAs<Rgb24>();
        Assert.Equal(Encode(cloned, encoder), Encode(image, encoder));
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgba64)]
    public void NonOpaquePixelsRequireAnExplicitBackground(PixelFormat format)
    {
        var source = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(20, 12, seed: 5), format);
        var maxAlpha = format == PixelFormat.Rgba64 ? 65535 : 255;

        // Alpha ramp with fully transparent pixels hiding different colors
        for (var x = 0; x < 20; x++)
        {
            source = source.WithSample(x, 3, 3, maxAlpha * x / 19).WithSample(x, 7, 3, 0).WithSample(x, 7, 0, x * 13);
        }

        using var image = EncoderSources.CreateImage(source, format);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new JpegEncoder { AllowBitDepthReduction = true }));
        Assert.Equal("Alpha removal", exception.Feature);

        // A writer rejects the frame before writing anything of it and stays usable
        using (var stream = new TestOutputStream())
        {
            using var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(20, 12) { Encoder = new JpegEncoder() });
            using var rgba = image.CloneAs<Rgba32>();
            Assert.Throws<UnsupportedImageFeatureException>(() => writer.WriteFrame(rgba.Frames[0]));
            Assert.Equal(0, stream.BytesWritten);
            using var opaque = new Image<Rgba32>(20, 12, new Rgba32(10, 200, 30));
            writer.WriteFrame(opaque.Frames[0]); // fully opaque RGBA needs no background
            writer.Complete();
            ReferenceJpeg.Parse(stream.ToArray());
        }

        // With a background: flattened at the source precision in the encoded color space, then reduced to 8 bits
        var background = new Rgba64(0xFFFF, 0x8000, 0x0101);
        var encoder = new JpegEncoder { BackgroundColor = background, AllowBitDepthReduction = true, ChromaSubsampling = JpegChromaSubsampling.Ratio444, Quality = 97 };
        var jpeg = Encode(image, encoder);
        var flattened = JpegTestPatterns.ToEncodedSamples(source, (background.R, background.G, background.B));
        AssertMatchesModel(jpeg, flattened, encoder, $"{format} flattened");
        using var flattenedImage = EncoderSources.CreateImage(flattened, PixelFormat.Rgb24);
        Assert.Equal(Encode(flattenedImage, encoder), jpeg);
    }

    [Fact]
    public void AnimatedImagesAndPostersAreRejectedAndFramesExportExplicitly()
    {
        using var animated = new Image<Rgb24>(8, 8, new Rgb24(1, 2, 3));
        animated.AppendFrame();
        Assert.Equal("Animation", Assert.Throws<UnsupportedImageFeatureException>(() => animated.Save(new ThrowingStream(), new JpegEncoder())).Feature);
        using var still = new Image<Rgb24>(8, 8, new Rgb24(1, 2, 3));
        still.SetPosterFrame(still.Frames[0]);
        Assert.Throws<UnsupportedImageFeatureException>(() => still.Save(new ThrowingStream(), new JpegEncoder()));
        Assert.Throws<ArgumentException>(() => Image.CreateWriter<Rgb24>(new ThrowingStream(), new ImageWriterOptions(8, 8) { Encoder = new JpegEncoder(), ExpectedFrameCount = 2 }));
        Assert.Throws<ArgumentException>(() => Image.CreateWriter<Rgb24>(new ThrowingStream(), new ImageWriterOptions(8, 8) { Encoder = new JpegEncoder(), Animation = new AnimationMetadata() }));

        using var frame = animated.CloneFrame(1);
        var reference = ReferenceJpeg.Parse(Encode(frame, new JpegEncoder()));
        Assert.Equal(8, reference.Width);
    }

    [Fact]
    public void SupportedMetadataIsWrittenBeforeTheTables()
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(24, 16, seed: 6));
        var icc = IccTestBlobs.Create("RGB ", 150_000); // three APP2 chunks
        var exif = CreateExif(orientation: 1, width: 1000, height: 1000);
        var xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray();
        image.Metadata.IccProfile = new IccProfile(new MetadataBlob(icc));
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(exif));
        image.Metadata.Orientation = ExifOrientation.RightTop;
        image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob(xmp));
        image.Metadata.Resolution = new ImageResolution(300, 150);
        image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, "first comment"));
        image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, "café ÿ"));
        var jpeg = Encode(image, new JpegEncoder());

        var reference = ReferenceJpeg.Parse(jpeg);
        Assert.Equal(["APP0", "APP1", "APP1", "APP2", "APP2", "APP2", "COM", "COM", "DQT", "SOF0", "DHT", "SOS"], reference.SegmentNames);
        Assert.True(reference.HasJfifFirst);
        Assert.False(reference.HasAdobeSegment);
        var jfif = reference.Segments[0].Payload.ToArray();
        Assert.Equal([1, 2, 1], jfif[5..8]); // JFIF 1.02, dots per inch
        Assert.Equal(300, BinaryPrimitives.ReadUInt16BigEndian(jfif.AsSpan(8)));
        Assert.Equal(150, BinaryPrimitives.ReadUInt16BigEndian(jfif.AsSpan(10)));
        var chunks = reference.GetSegments(0xE2).Select(segment => segment.Payload.ToArray()).ToList();
        Assert.Equal([1, 2, 3], chunks.Select(chunk => (int)chunk[12]));
        Assert.All(chunks, chunk => Assert.Equal(3, chunk[13]));
        Assert.All(chunks.Take(2), chunk => Assert.HasCount(65_535 - 2, chunk));

        var fields = EncodedFieldInspector.Inspect("jpeg", jpeg);
        Assert.Equal(icc, fields.Icc!.Value.ToArray());
        Assert.Equal(xmp, fields.Xmp!.Value.ToArray());
        Assert.Equal(["Comment: first comment", "Comment: café ÿ"], fields.Text.Select(entry => entry.ToString()));
        Assert.Equal(ResolutionExpectation.Inch, fields.Resolution!.Unit);

        // EXIF: the typed orientation is authoritative and the pixel dimensions are reconciled with the canvas
        var writtenExif = fields.Exif!.Value.ToArray();
        Assert.Equal(6, ReadExifShort(writtenExif, 0x0112));
        Assert.Equal(24, ReadExifShort(writtenExif, 0x0100));
        Assert.Equal(16, ReadExifShort(writtenExif, 0x0101));

        // Supplementary: the library decoder reads everything back
        using var decoded = Image.Load(jpeg);
        Assert.Equal(ExifOrientation.RightTop, decoded.Metadata.Orientation);
        Assert.Equal(icc, decoded.Metadata.IccProfile!.Data.ToArray());
        Assert.Equal(xmp, decoded.Metadata.XmpProfile!.Data.ToArray());
        Assert.Equal(new ImageResolution(300, 150), decoded.Metadata.Resolution);
        Assert.Equal(["first comment", "café ÿ"], decoded.Metadata.TextEntries.Select(entry => entry.Value));
    }

    [Fact]
    public void DensityUsesCentimetersWhenExactAndAspectRatioWithoutResolution()
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(8, 8, seed: 6));
        var plain = ReferenceJpeg.Parse(Encode(image, new JpegEncoder()));
        Assert.Equal(["APP0", "DQT", "SOF0", "DHT", "SOS"], plain.SegmentNames);
        Assert.Equal([0, 0, 1, 0, 1, 0, 0], plain.Segments[0].Payload.ToArray()[7..]); // units 0, 1:1, no thumbnail

        image.Metadata.Resolution = new ImageResolution(118 * 2.54, 59 * 2.54); // decoded from dots per centimeter
        var jfif = ReferenceJpeg.Parse(Encode(image, new JpegEncoder())).Segments[0].Payload.ToArray();
        Assert.Equal(2, jfif[7]);
        Assert.Equal(118, BinaryPrimitives.ReadUInt16BigEndian(jfif.AsSpan(8)));
        Assert.Equal(59, BinaryPrimitives.ReadUInt16BigEndian(jfif.AsSpan(10)));

        // A non-default orientation without EXIF synthesizes a minimal EXIF block
        image.Metadata.Resolution = null;
        image.Metadata.Orientation = ExifOrientation.BottomRight;
        var fields = EncodedFieldInspector.Inspect("jpeg", Encode(image, new JpegEncoder()));
        Assert.Equal(3, ReadExifShort(fields.Exif!.Value.ToArray(), 0x0112));
    }

    public static TheoryData<string> UnsupportedMetadata => ["title", "comment-language", "comment-non-latin1", "comment-too-long", "xmp-too-large", "exif-too-large", "gray-icc-on-rgb", "resolution-out-of-range"];

    [Theory]
    [MemberData(nameof(UnsupportedMetadata))]
    public void UnsupportedMetadataFollowsThePolicy(string item)
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(8, 8, seed: 6));
        switch (item)
        {
            case "title":
                image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "x"));
                break;
            case "comment-language":
                image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, "x", "en", null));
                break;
            case "comment-non-latin1":
                image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, "中文"));
                break;
            case "comment-too-long":
                image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, new string('a', 65_534)));
                break;
            case "xmp-too-large":
                image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob(Enumerable.Repeat((byte)'a', 65_505).ToArray()));
                break;
            case "exif-too-large":
                image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(CreateExif(1, 8, 8, padding: 65_528)));
                break;
            case "gray-icc-on-rgb":
                image.Metadata.IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("GRAY", 132)));
                break;
            default:
                image.Metadata.Resolution = new ImageResolution(70_000, 72);
                break;
        }

        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new JpegEncoder()));
        Assert.StartsWith("Metadata: ", exception.Feature, StringComparison.Ordinal);
        var discarded = ReferenceJpeg.Parse(Encode(image, new JpegEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported }));
        Assert.Equal(["APP0", "DQT", "SOF0", "DHT", "SOS"], discarded.SegmentNames);
        var stripped = ReferenceJpeg.Parse(Encode(image, new JpegEncoder { MetadataHandling = MetadataHandling.Strip }));
        Assert.Equal(["APP0", "DQT", "SOF0", "DHT", "SOS"], stripped.SegmentNames);
    }

    [Fact]
    public void StripWritesOnlyTheJfifSegment()
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(8, 8, seed: 6));
        image.Metadata.IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB ", 132)));
        image.Metadata.Orientation = ExifOrientation.LeftBottom;
        image.Metadata.Resolution = new ImageResolution(96, 96);
        image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, "x"));
        var reference = ReferenceJpeg.Parse(Encode(image, new JpegEncoder { MetadataHandling = MetadataHandling.Strip }));
        Assert.Equal(["APP0", "DQT", "SOF0", "DHT", "SOS"], reference.SegmentNames);
        Assert.Equal(0, reference.Segments[0].Payload.Span[7]); // no density unit

        // Gray profiles label gray output
        using var gray = new Image<Gray8>(8, 8, new Gray8(100));
        var grayIcc = IccTestBlobs.Create("GRAY", 132);
        gray.Metadata.IccProfile = new IccProfile(new MetadataBlob(grayIcc));
        Assert.Equal(grayIcc, EncodedFieldInspector.Inspect("jpeg", Encode(gray, new JpegEncoder())).Icc!.Value.ToArray());
    }

    [Fact]
    public void MalformedPayloadsThrowInvalidContentBeforeAnyOutput()
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(8, 8, seed: 6));
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob([1, 2, 3, 4]));
        Assert.Equal(ImageFormat.Jpeg, Assert.Throws<InvalidImageContentException>(() => image.Save(new ThrowingStream(), new JpegEncoder())).Format);
        Assert.Throws<InvalidImageContentException>(() => image.Save(new ThrowingStream(), new JpegEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported }));
        ReferenceJpeg.Parse(Encode(image, new JpegEncoder { MetadataHandling = MetadataHandling.Strip }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProgressiveImagesKeepOnlyTheirCoefficients(bool asynchronous)
    {
        const int Width = 1200;
        const int Height = 800;
        var source = JpegTestPatterns.PhotoLike(Width, Height, seed: 9);
        using var image = Rgb(source);
        using var stream = new TestOutputStream { ForbidSynchronousWrites = asynchronous, ForbidAsynchronousWrites = !asynchronous };
        var encoder = new JpegEncoder { Quality = 100, ChromaSubsampling = JpegChromaSubsampling.Ratio444, Process = JpegEncodingProcess.Progressive };
        long peak;
        using (var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(Width, Height) { Encoder = encoder }))
        {
            Assert.Equal(0, stream.BytesWritten);
            if (asynchronous)
            {
                await writer.WriteFrameAsync(image.Frames[0], XunitCancellationToken);
                await writer.CompleteAsync(XunitCancellationToken);
            }
            else
            {
                writer.WriteFrame(image.Frames[0]);
                writer.Complete();
            }

            peak = writer.Core.Scope.GetDiagnostics().PeakLiveBytes;
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
        }

        // Two bytes per coefficient of the three components, one MCU row of samples and the output buffer
        var coefficientBytes = (long)Width * Height * 3 * sizeof(short);
        Assert.InRange(peak, coefficientBytes, coefficientBytes + (coefficientBytes / 4));
        Assert.InRange(asynchronous ? stream.AsynchronousWriteCount : stream.SynchronousWriteCount, 4, int.MaxValue);
        var reference = ReferenceJpeg.Parse(stream.ToArray());
        Assert.True(reference.IsProgressive);
        using var baseline = new TestOutputStream();
        image.Save(baseline, new JpegEncoder { Quality = 100, ChromaSubsampling = JpegChromaSubsampling.Ratio444 });
        Assert.InRange(stream.BytesWritten, baseline.BytesWritten / 2, baseline.BytesWritten);
        Assert.Equal(ReferenceJpeg.Parse(baseline.ToArray()).DecodePixels().Span, reference.DecodePixels().Span);
    }

    [Fact]
    public void ProgressiveCoefficientsAreBudgetedBeforeAnyOutput()
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(640, 480, seed: 3));
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 640 * 480 * 3 } };
        using var stream = new TestOutputStream();

        var progressive = new JpegEncoder { ChromaSubsampling = JpegChromaSubsampling.Ratio444, Process = JpegEncodingProcess.Progressive };
        var exception = Assert.Throws<ImageResourceLimitException>(() => Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(640, 480) { Encoder = progressive, Configuration = configuration }));
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
        Assert.Equal(0, stream.BytesWritten);

        // The same budget is enough for the baseline process, which keeps one MCU row: the coefficients that optimized tables
        // need do not fit in half of it, so the typical tables are used
        using var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(640, 480) { Encoder = new JpegEncoder { ChromaSubsampling = JpegChromaSubsampling.Ratio444, OptimizeHuffmanTables = true }, Configuration = configuration });
        writer.WriteFrame(image.Frames[0]);
        writer.Complete();
        Assert.Equal(Encode(image, new JpegEncoder { ChromaSubsampling = JpegChromaSubsampling.Ratio444, OptimizeHuffmanTables = false }), stream.ToArray());
    }

    [Fact]
    public void OptimizedHuffmanTablesNeedTheCoefficientsToFitInHalfOfTheLiveMemory()
    {
        // Two bytes per coefficient of the three components
        using var image = Rgb(JpegTestPatterns.PhotoLike(640, 480, seed: 3));
        const long CoefficientBytes = 640 * 480 * 3 * sizeof(short);
        var encoder = new JpegEncoder { ChromaSubsampling = JpegChromaSubsampling.Ratio444 };
        Assert.Equal(Encode(image, encoder), EncodeWithLimit(2 * CoefficientBytes));
        Assert.Equal(Encode(image, new JpegEncoder { ChromaSubsampling = JpegChromaSubsampling.Ratio444, OptimizeHuffmanTables = false }), EncodeWithLimit((2 * CoefficientBytes) - 2));

        byte[] EncodeWithLimit(long limit)
        {
            using var stream = new TestOutputStream();
            var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } };
            using var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(640, 480) { Encoder = encoder, Configuration = configuration });
            writer.WriteFrame(image.Frames[0]);
            writer.Complete();
            return stream.ToArray();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargeImagesAreStreamedByMcuRowsWithoutBufferingTheImage(bool asynchronous)
    {
        const int Width = 1200;
        const int Height = 800;
        var source = JpegTestPatterns.PhotoLike(Width, Height, seed: 9);
        using var image = Rgb(source);
        using var stream = new TestOutputStream { ForbidSynchronousWrites = asynchronous, ForbidAsynchronousWrites = !asynchronous };
        var encoder = new JpegEncoder { Quality = 100, ChromaSubsampling = JpegChromaSubsampling.Ratio444, OptimizeHuffmanTables = false };
        long peak;
        using (var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(Width, Height) { Encoder = encoder }))
        {
            Assert.Equal(0, stream.BytesWritten);
            if (asynchronous)
            {
                await writer.WriteFrameAsync(image.Frames[0], XunitCancellationToken);
                await writer.CompleteAsync(XunitCancellationToken);
            }
            else
            {
                writer.WriteFrame(image.Frames[0]);
                writer.Complete();
            }

            peak = writer.Core.Scope.GetDiagnostics().PeakLiveBytes;
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
        }

        // One MCU row of float samples per component plus the 64 KiB output buffer, never the image
        var imageBytes = (long)Width * Height * 3;
        Assert.True(peak < imageBytes / 4, $"Peak writer memory {peak} bytes for a {imageBytes}-byte image.");
        Assert.InRange(asynchronous ? stream.AsynchronousWriteCount : stream.SynchronousWriteCount, 4, int.MaxValue);
        var jpeg = stream.ToArray();
        var reference = ReferenceJpeg.Parse(jpeg);
        Assert.Equal((Width, Height), (reference.Width, reference.Height));
        var error = ReconstructionError.Measure(source, reference.DecodePixels());
        Assert.True(error.Psnr > 45, error.Describe());
    }

    [Fact]
    public void WritersAcceptOneFrameWithOrWithoutAnExpectedCount()
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(9, 7, seed: 2));
        foreach (int? count in new int?[] { null, 1 })
        {
            using var stream = new TestOutputStream();
            using var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(9, 7) { Encoder = new JpegEncoder(), ExpectedFrameCount = count });
            Assert.Equal(ImageFormat.Jpeg, writer.Format);
            Assert.Throws<InvalidOperationException>(() => writer.Complete()); // no frame: usable
            Assert.Throws<InvalidOperationException>(() => writer.WritePosterFrame(image.Frames[0]));
            writer.WriteFrame(image.Frames[0]);
            Assert.Throws<InvalidOperationException>(() => writer.WriteFrame(image.Frames[0])); // single frame: still usable
            var beforeComplete = stream.ToArray();
            Assert.NotEqual(0xD9, beforeComplete[^1]);
            writer.Complete();
            writer.Complete();
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
            var jpeg = stream.ToArray();
            Assert.Equal([0xFF, 0xD9], jpeg[^2..]);
            Assert.HasCount(beforeComplete.Length + 2, jpeg);
            ReferenceJpeg.Parse(jpeg);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(25)]
    [InlineData(700)]
    [InlineData(5000)]
    public async Task FailingStreamsFaultTheWriterAndReleaseItsState(long failAt)
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(120, 90, seed: 2));
        image.Metadata.TextEntries.Add(new ImageTextEntry(ImageTextEntry.CommentKeyword, "value"));
        foreach (var (asynchronous, process, optimize, coding) in new[]
        {
            (false, JpegEncodingProcess.Baseline, false, JpegEntropyCoding.Huffman),
            (true, JpegEncodingProcess.Baseline, false, JpegEntropyCoding.Huffman),
            (false, JpegEncodingProcess.Progressive, false, JpegEntropyCoding.Huffman),
            (true, JpegEncodingProcess.Progressive, false, JpegEntropyCoding.Huffman),
            (false, JpegEncodingProcess.Baseline, true, JpegEntropyCoding.Huffman),
            (true, JpegEncodingProcess.Baseline, true, JpegEntropyCoding.Huffman),
            (false, JpegEncodingProcess.Baseline, true, JpegEntropyCoding.Arithmetic),
            (true, JpegEncodingProcess.Progressive, false, JpegEntropyCoding.Arithmetic),
            (false, JpegEncodingProcess.Lossless, false, JpegEntropyCoding.Huffman),
            (true, JpegEncodingProcess.Lossless, false, JpegEntropyCoding.Arithmetic),
        })
        {
            using var stream = new TestOutputStream { FailAtPosition = failAt };
            var encoder = new JpegEncoder { Quality = 100, Process = process, OptimizeHuffmanTables = optimize, RestartInterval = optimize ? 3 : 0, EntropyCoding = coding };
            var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(120, 90) { Encoder = encoder, Metadata = image.Metadata });
            try
            {
                if (asynchronous)
                {
                    await Assert.ThrowsAsync<InjectedIOException>(async () =>
                    {
                        await writer.WriteFrameAsync(image.Frames[0], XunitCancellationToken);
                        await writer.CompleteAsync(XunitCancellationToken);
                    });
                }
                else
                {
                    Assert.Throws<InjectedIOException>(() =>
                    {
                        writer.WriteFrame(image.Frames[0]);
                        writer.Complete();
                    });
                }

                Assert.Equal(0, writer.Core.Scope.LiveBytes);
                Assert.Throws<InvalidOperationException>(() => writer.Complete());
                Assert.True(stream.BytesWritten <= failAt);
            }
            finally
            {
                writer.Dispose();
            }

            Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData(JpegEncodingProcess.Baseline)]
    [InlineData(JpegEncodingProcess.Progressive)]
    public void FilesWrittenByWorkersAreTheFilesOfOneWorker(JpegEncodingProcess process)
    {
        // 301x259 pixels (more than 65,536: several workers transform the MCU rows), whose last MCU row and column are
        // partial; 2, 3 and 16 workers make batches of 8 to 32 MCU rows, coded in the order of one worker
        foreach (var format in new[] { PixelFormat.Rgb24, PixelFormat.Rgba64, PixelFormat.Gray8 })
        {
            var pixels = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(301, 259, seed: 11), format, LowBits);
            foreach (var subsampling in format == PixelFormat.Gray8 ? new[] { JpegChromaSubsampling.Auto } : AllSubsamplings)
            {
                foreach (var (optimize, restartInterval) in new[] { (false, 0), (true, 0), (true, 5) })
                {
                    var encoder = new JpegEncoder { Quality = 85, ChromaSubsampling = subsampling, Process = process, AllowBitDepthReduction = true, OptimizeHuffmanTables = optimize, RestartInterval = restartInterval };
                    var expected = EncodeWithWorkers(pixels, format, encoder, workers: 1);
                    AssertMatchesModel(expected, JpegTestPatterns.ToEncodedSamples(pixels, background: null), encoder, $"{format} {subsampling} optimized {optimize} interval {restartInterval}");
                    foreach (var workers in (int[])[2, 3, 16])
                    {
                        Assert.Equal(expected, EncodeWithWorkers(pixels, format, encoder, workers));
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(JpegEncodingProcess.Baseline)]
    [InlineData(JpegEncodingProcess.Progressive)]
    public void TheBuffersOfTheWorkersAreBudgetedBeforeAnyOutput(JpegEncodingProcess process)
    {
        // Every worker has its rows of samples, and a baseline batch its coefficients: all rented with the writer
        using var image = Rgb(JpegTestPatterns.PhotoLike(640, 480, seed: 3));
        var encoder = new JpegEncoder { ChromaSubsampling = JpegChromaSubsampling.Ratio444, Process = process, OptimizeHuffmanTables = false };
        var one = GetPeak(1, long.MaxValue);
        var four = GetPeak(4, long.MaxValue);
        Assert.True(four > one, $"{four} bytes with 4 workers, {one} with one");
        Assert.Equal(four, GetPeak(4, four));
        foreach (var (workers, limit) in new[] { (4, four - 1), (4, one), (1, one - 1) })
        {
            using var stream = new TestOutputStream();
            var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers, Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } };
            var exception = Assert.Throws<ImageResourceLimitException>(() =>
            {
                using var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(640, 480) { Encoder = encoder, Configuration = configuration });
                writer.WriteFrame(image.Frames[0]);
                writer.Complete();
            });
            Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
        }

        long GetPeak(int workers, long limit)
        {
            using var stream = new TestOutputStream();
            var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers, Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } };
            using var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(640, 480) { Encoder = encoder, Configuration = configuration });
            writer.WriteFrame(image.Frames[0]);
            writer.Complete();
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
            return writer.Core.Scope.GetDiagnostics().PeakLiveBytes;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void TheSymbolCountsOfTheWorkersAreChargedToTheBudget(int workers)
    {
        // Arithmetic coding keeps the same coefficients, and counts no symbol; the buffers are rented with the writer
        const int CountBytes = 2 * 256 * sizeof(uint);
        Assert.Equal(GetLiveBytes(JpegEntropyCoding.Arithmetic) + (workers * CountBytes), GetLiveBytes(JpegEntropyCoding.Huffman));

        long GetLiveBytes(JpegEntropyCoding entropyCoding)
        {
            using var stream = new TestOutputStream();
            var encoder = new JpegEncoder { ChromaSubsampling = JpegChromaSubsampling.Ratio444, EntropyCoding = entropyCoding };
            var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers };
            using var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(640, 480) { Encoder = encoder, Configuration = configuration });
            return writer.Core.Scope.LiveBytes;
        }
    }

    [Theory]
    [InlineData(JpegEncodingProcess.Baseline, 1)]
    [InlineData(JpegEncodingProcess.Progressive, 1)]
    [InlineData(JpegEncodingProcess.Baseline, 4)]
    [InlineData(JpegEncodingProcess.Progressive, 4)]
    [InlineData(JpegEncodingProcess.Lossless, 1)]
    public async Task CancellationDuringEncodingFaultsTheWriter(JpegEncodingProcess process, int workers)
    {
        using var image = Rgb(JpegTestPatterns.PhotoLike(800, 600, seed: 2));
        using var source = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        using var stream = new TestOutputStream { CancellationSource = source, CancelAtPosition = 70_000 };
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers };
        await using var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(800, 600) { Encoder = new JpegEncoder { Quality = 100, ChromaSubsampling = JpegChromaSubsampling.Ratio444, Process = process }, Configuration = configuration });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WriteFrameAsync(image.Frames[0], source.Token).AsTask());
        Assert.InRange(stream.BytesWritten, 70_000, 800 * 600 * 3);
        Assert.Equal(0, writer.Core.Scope.LiveBytes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CompleteAsync(XunitCancellationToken).AsTask());
    }

    [Fact]
    public async Task FailedPathSavesPreserveTheDestinationAndPublishNothing()
    {
        var directory = TestFiles.CreateDirectory();
        try
        {
            var path = directory / "out.jpg";
            await File.WriteAllBytesAsync(path, "previous"u8.ToArray(), XunitCancellationToken);
            using var image = Rgb(JpegTestPatterns.PhotoLike(16, 16, seed: 2));

            // Late failure: the headers were written to the temporary file, then the frame cannot be leased
            image.Frames[0].ProcessPixelRows(_ => Assert.Throws<InvalidOperationException>(() => image.Save(path)));

            // Early failures: transparency without background, 16-bit without reduction, unsupported metadata, cancellation
            using (var transparent = new Image<Rgba32>(4, 4))
            {
                Assert.Throws<UnsupportedImageFeatureException>(() => transparent.Save(path));
            }

            using (var deep = new Image<Gray16>(4, 4))
            {
                Assert.Throws<UnsupportedImageFeatureException>(() => deep.Save(path));
            }

            image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "x"));
            Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(path));
            image.Metadata.TextEntries.Clear();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => image.SaveAsync(path, cancellationToken: new CancellationToken(canceled: true)));
            Assert.Equal("previous"u8.ToArray(), await File.ReadAllBytesAsync(path, XunitCancellationToken));
            Assert.Equal(["out.jpg"], Directory.GetFileSystemEntries(directory).Select(Path.GetFileName));

            // .jpg and .jpeg infer the JPEG encoder
            await image.SaveAsync(path, cancellationToken: XunitCancellationToken);
            image.Save(directory / "out.jpeg");
            Assert.Equal(16, ReferenceJpeg.Parse(await File.ReadAllBytesAsync(path, XunitCancellationToken)).Width);
            Assert.Equal(await File.ReadAllBytesAsync(path, XunitCancellationToken), await File.ReadAllBytesAsync(directory / "out.jpeg", XunitCancellationToken));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void SegmentedStorageIsEncodedRowByRow()
    {
        var data = new byte[70 * 30 * 4];
        new Random(12).NextBytes(data);
        for (var i = 3; i < data.Length; i += 4)
        {
            data[i] = 255;
        }

        using var segmented = Image.ImportPixelBytesCore<Rgba32>(data, 70, 30, 70 * 4, ImageConfiguration.Default, new PixelStorageLayoutOptions { RowAlignment = 16, TargetSlabBytes = 1024 });
        Assert.True(segmented.Frames[0].Storage.SlabCount > 1);
        using var contiguous = Image.ImportPixelBytes<Rgba32>(data, 70, 30);
        Assert.Equal(Encode(contiguous, new JpegEncoder()), Encode(segmented, new JpegEncoder()));
        Assert.Equal(Encode(contiguous, new JpegEncoder { Process = JpegEncodingProcess.Progressive }), Encode(segmented, new JpegEncoder { Process = JpegEncodingProcess.Progressive }));
    }

    [Fact]
    public void LibraryDecoderRoundTripIsSupplementary()
    {
        var source = JpegTestPatterns.PhotoLike(50, 34, seed: 8);
        using var image = Rgb(source);
        foreach (var subsampling in AllSubsamplings)
        {
            var jpeg = Encode(image, new JpegEncoder { ChromaSubsampling = subsampling });
            using var decoded = Image.Load<Rgb24>(jpeg);
            var error = ReconstructionError.Measure(source, ImageSnapshots.CaptureFrame(decoded.Frames[0]));
            Assert.True(error.Psnr > 33, $"{subsampling}: {error.Describe()}");

            // The progressive output has the same coefficients: the decoder gives the same pixels
            using var progressive = Image.Load<Rgb24>(Encode(image, new JpegEncoder { ChromaSubsampling = subsampling, Process = JpegEncodingProcess.Progressive }));
            Assert.Equal(ImageSnapshots.CaptureFrame(decoded.Frames[0]).Span, ImageSnapshots.CaptureFrame(progressive.Frames[0]).Span);
        }
    }

    [Fact]
    public void HarnessDetectsEncoderDefects()
    {
        // Self-test of the independent checks: the model comparison rejects swapped channels, a one-unit range shift, a
        // different quality and transposed sampling; the reader rejects truncation, trailing data and data after the last MCU
        var source = JpegTestPatterns.PhotoLike(32, 16, seed: 2);
        using var image = Rgb(source);
        var encoder = new JpegEncoder { Quality = 90, ChromaSubsampling = JpegChromaSubsampling.Ratio422 };
        var jpeg = Encode(image, encoder);
        var actual = ReferenceJpeg.Parse(jpeg).DecodeCoefficients();
        var luminance = JpegEncoderModel.ScaleTable(JpegEncoderModel.LuminanceTable, 90);
        var chrominance = JpegEncoderModel.ScaleTable(JpegEncoderModel.ChrominanceTable, 90);
        Assert.True(JpegEncoderModel.Compare(JpegEncoderModel.ComputeCoefficients(source, 2, 1, luminance, chrominance), actual).IsMatch);
        Assert.False(JpegEncoderModel.Compare(JpegEncoderModel.ComputeCoefficients(source.SwapChannels(0, 2), 2, 1, luminance, chrominance), actual).IsMatch);
        var shifted = RawPixelBuffer.Create(32, 16, RawPixelLayout.Rgb8, [.. source.Span.ToArray().Select(value => (byte)Math.Min(255, value + 1))]);
        Assert.False(JpegEncoderModel.Compare(JpegEncoderModel.ComputeCoefficients(shifted, 2, 1, luminance, chrominance), actual).IsMatch);
        Assert.False(JpegEncoderModel.Compare(JpegEncoderModel.ComputeCoefficients(source, 2, 1, JpegEncoderModel.ScaleTable(JpegEncoderModel.LuminanceTable, 89), chrominance), actual).IsMatch);
        Assert.False(JpegEncoderModel.Compare(JpegEncoderModel.ComputeCoefficients(source, 1, 2, luminance, chrominance), actual).IsMatch);

        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse(jpeg.AsMemory(0, jpeg.Length - 2)));
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse((byte[])[.. jpeg, 0]));
        var truncatedScan = (byte[])[.. jpeg.AsSpan(0, jpeg.Length - 12), 0xFF, 0xD9];
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse(truncatedScan).DecodeCoefficients());
        var extraByte = (byte[])[.. jpeg.AsSpan(0, jpeg.Length - 2), 0x00, 0xFF, 0xD9]; // entropy-coded data after the last MCU
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse(extraByte).DecodeCoefficients());

        // Restart markers: one removed, out of sequence, without the DRI segment, with another interval in the DRI segment,
        // and the last bit before a marker changed: a padding bit (the reader requires 1-bits) or the last bit of the interval
        var restarts = Encode(image, new JpegEncoder { Quality = 90, ChromaSubsampling = JpegChromaSubsampling.Ratio422, RestartInterval = 1 });
        var model = JpegEncoderModel.ComputeCoefficients(source, 2, 1, luminance, chrominance);
        Assert.True(JpegEncoderModel.Compare(model, ReferenceJpeg.Parse(restarts).DecodeCoefficients()).IsMatch);
        var firstMarker = restarts.AsSpan().IndexOf([(byte)0xFF, (byte)0xD0]);
        var dri = restarts.AsSpan().IndexOf([(byte)0xFF, (byte)0xDD, (byte)0x00, (byte)0x04]);
        Assert.True(firstMarker > 0 && dri > 0);
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse((byte[])[.. restarts.AsSpan(0, firstMarker), .. restarts.AsSpan(firstMarker + 2)]).DecodeCoefficients());
        var renumbered = (byte[])restarts.Clone();
        renumbered[firstMarker + 1] = 0xD1;
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse(renumbered).DecodeCoefficients());
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse((byte[])[.. restarts.AsSpan(0, dri), .. restarts.AsSpan(dri + 6)]));
        var longer = (byte[])restarts.Clone();
        longer[dri + 5] = 2;
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse(longer).DecodeCoefficients());
        var markerCount = 0;
        for (var i = firstMarker; i < restarts.Length - 1; i++)
        {
            if (restarts[i] != 0xFF || restarts[i + 1] is not (>= 0xD0 and <= 0xD7))
                continue;

            markerCount++;
            var changed = (byte[])restarts.Clone();
            changed[i - 1] ^= 1;
            Assert.False(IsReadAsModel(changed), string.Create(CultureInfo.InvariantCulture, $"The bit before the marker at {i}."));
        }

        Assert.Equal(3, markerCount); // 2x2 MCUs

        // Progressive output: the same checks, and the reader follows the progression of every coefficient
        var progressive = Encode(image, new JpegEncoder { Quality = 90, ChromaSubsampling = JpegChromaSubsampling.Ratio422, Process = JpegEncodingProcess.Progressive });
        Assert.True(JpegEncoderModel.Compare(JpegEncoderModel.ComputeCoefficients(source, 2, 1, luminance, chrominance), ReferenceJpeg.Parse(progressive).DecodeCoefficients()).IsMatch);
        Assert.False(JpegEncoderModel.Compare(JpegEncoderModel.ComputeCoefficients(source.SwapChannels(0, 2), 2, 1, luminance, chrominance), ReferenceJpeg.Parse(progressive).DecodeCoefficients()).IsMatch);
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse(progressive.AsMemory(0, progressive.Length - 2)));
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse((byte[])[.. progressive, 0]));
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse((byte[])[.. progressive.AsSpan(0, progressive.Length - 12), 0xFF, 0xD9]).DecodeCoefficients());
        Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse((byte[])[.. progressive.AsSpan(0, progressive.Length - 2), 0x00, 0xFF, 0xD9]).DecodeCoefficients());

        // The scan headers, located by their marker and length (FF DA 00 08 for one component, 00 0C for three)
        var scans = new List<int>();
        for (var i = 0; i < progressive.Length - 3; i++)
        {
            if (progressive[i] == 0xFF && progressive[i + 1] == 0xDA && progressive[i + 2] == 0 && progressive[i + 3] is 8 or 12)
            {
                scans.Add(i);
            }
        }

        Assert.HasCount(10, scans);

        // Without its last scan, the lowest bit of the luminance is missing
        Assert.Contains("bit 0", Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse((byte[])[.. progressive.AsSpan(0, scans[9] - 2 - 2 - ReadLength(progressive, scans[9])), 0xFF, 0xD9])).Message, StringComparison.Ordinal);

        // The second scan (luminance 1-5 at bit 2) declared as a refinement, at another bit, or over the DC coefficient
        foreach (var (offset, value) in new[] { (9, (byte)0x32), (9, (byte)0x01), (7, (byte)0) })
        {
            var patched = (byte[])progressive.Clone();
            patched[scans[1] + offset] = value;
            Assert.Throws<InvalidDataException>(() => ReferenceJpeg.Parse(patched).DecodeCoefficients());
        }

        bool IsReadAsModel(byte[] data)
        {
            try
            {
                return JpegEncoderModel.Compare(model, ReferenceJpeg.Parse(data).DecodeCoefficients()).IsMatch;
            }
            catch (InvalidDataException)
            {
                return false;
            }
        }

        // The DHT segment before the last scan: the length of the segment that ends where the scan header starts
        static int ReadLength(byte[] data, int scanOffset)
        {
            for (var start = scanOffset - 4; start > 0; start--)
            {
                if (data[start] == 0xFF && data[start + 1] == 0xC4 && start + 2 + BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(start + 2)) == scanOffset)
                    return BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(start + 2)) - 2;
            }

            throw new InvalidOperationException("No DHT segment precedes the scan.");
        }
    }

    [Theory]
    [InlineData(75, false, 0)]
    [InlineData(95, true, 0)]
    [InlineData(50, true, 3)]
    public void CmykPixelsAreWrittenAsAdobeInksThatMatchTheEncoderModel(int quality, bool optimizeHuffmanTables, int restartInterval)
    {
        foreach (var (width, height) in new[] { (1, 1), (7, 5), (16, 8), (17, 9), (33, 31) })
        {
            // Four planes of different content: the inks are those of a photo-like image and of its luma
            var photo = JpegTestPatterns.PhotoLike(width, height, seed: width + (3 * height));
            var inks = new Cmyk32[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var (r, g, b) = ((byte)photo.GetSample(x, y, 0), (byte)photo.GetSample(x, y, 1), (byte)photo.GetSample(x, y, 2));
                    inks[(y * width) + x] = new Cmyk32((byte)(255 - r), (byte)(255 - g), (byte)(255 - b), (byte)((r + (2 * g) + b) / 4));
                }
            }

            using var image = Image.ImportPixelData<Cmyk32>(inks, width, height);
            var encoder = new JpegEncoder { Quality = quality, OptimizeHuffmanTables = optimizeHuffmanTables, RestartInterval = restartInterval, ChromaSubsampling = JpegChromaSubsampling.Ratio420 };
            var jpeg = Encode(image, encoder);
            var context = $"{width}x{height} q{quality}";

            // Four components without subsampling and the Adobe transform 0 (no color conversion), baseline
            var reference = ReferenceJpeg.Parse(jpeg);
            Assert.False(reference.IsProgressive);
            Assert.Equal(restartInterval, reference.RestartInterval);
            Assert.HasCount(4, reference.Components);
            Assert.All(reference.Components, component => Assert.Equal((1, 1), (component.H, component.V)));
            var adobe = Assert.Single(reference.Segments, segment => segment.Marker == 0xEE);
            Assert.Equal((byte)'A', adobe.Payload.Span[0]);
            Assert.Equal(0, adobe.Payload.Span[11]);

            // Each component is the complement of its ink, transformed like a gray image with the luminance table
            var table = JpegEncoderModel.ScaleTable(JpegEncoderModel.LuminanceTable, quality);
            var expected = new List<ReferenceJpegModelBlocks>();
            for (var component = 0; component < 4; component++)
            {
                var plane = inks.Select(ink => (byte)(255 - component switch { 0 => ink.C, 1 => ink.M, 2 => ink.Y, _ => ink.K })).ToArray();
                expected.Add(JpegEncoderModel.ComputeCoefficients(RawPixelBuffer.Create(width, height, RawPixelLayout.Gray8, plane), 1, 1, table, table)[0]);
            }

            var comparison = JpegEncoderModel.Compare(expected, reference.DecodeCoefficients());
            Assert.True(comparison.IsMatch, context + ": " + comparison.Describe());

            // The file is read back as CMYK
            Assert.Equal(ImageColorModel.Cmyk, Image.Identify(jpeg).ColorModel);
            using var decoded = Image.Load<Cmyk32>(jpeg);
            Assert.Equal(image.Size, decoded.Size);
        }
    }

    [Fact]
    public void CmykOutputKeepsTheProfileAndRejectsWhatItCannotStore()
    {
        using var image = new Image<Cmyk64>(9, 4);
        image.Metadata.IccProfile = IccTestProfiles.CmykLabLut16();
        Assert.Equal("Bit depth reduction", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegEncoder())).Feature);
        Assert.Equal("Progressive CMYK JPEG", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegEncoder { AllowBitDepthReduction = true, Process = JpegEncodingProcess.Progressive })).Feature);
        Assert.Equal("Lossless CMYK JPEG", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegEncoder { AllowBitDepthReduction = true, Process = JpegEncodingProcess.Lossless })).Feature);
        Assert.Equal("Arithmetic-coded CMYK JPEG", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegEncoder { AllowBitDepthReduction = true, EntropyCoding = JpegEntropyCoding.Arithmetic })).Feature);
        Assert.Equal("12-bit CMYK JPEG", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegEncoder { AllowBitDepthReduction = true, BitDepth = 12 })).Feature);
        using (var gainMap = CreateGrayGradient(4, 2))
        {
            var metadata = new GainMapMetadata(0, 3, [new GainMapChannel(-0.5, 3, gamma: 1, baseOffset: 1.0 / 64, alternateOffset: 1.0 / 64)]);
            Assert.Equal("Gain map with CMYK pixels", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegEncoder { AllowBitDepthReduction = true, GainMap = new GainMap(gainMap, metadata) })).Feature);
        }


        var jpeg = Encode(image, new JpegEncoder { AllowBitDepthReduction = true });
        using var decoded = Image.Load<Cmyk64>(jpeg);
        Assert.Equal(image.Metadata.IccProfile.Data.ToArray(), decoded.Metadata.IccProfile?.Data.ToArray());

        // An RGB profile does not describe inks: it follows the metadata policy
        image.Metadata.IccProfile = IccProfile.Srgb;
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegEncoder { AllowBitDepthReduction = true, MetadataHandling = MetadataHandling.Strict }));
    }

    [Fact]
    public void HarnessReadsProgressiveFilesOfAnotherEncoder()
    {
        // Self-test of the progressive reader on files the library did not write: the cjpeg fixtures of the corpus that have
        // the structure the reader accepts (no restart interval set between scans, a complete progression). Without chroma subsampling, its
        // plain reconstruction is the djpeg reference within the accuracy of the inverse DCT and of the color conversion
        var read = new List<string>();
        var compared = new List<string>();
        foreach (var id in GoldenCorpus.Default.GetIds(format: "jpeg", kind: FixtureKinds.Valid))
        {
            var fixture = GoldenCorpus.Default.Get(id);
            if (!fixture.Entry.HasFeature("jpeg.process=progressive"))
                continue;

            ReferenceJpeg reference;
            try
            {
                reference = ReferenceJpeg.Parse(fixture.ReadInput());
            }
            catch (InvalidDataException)
            {
                continue;
            }

            Assert.True(reference.IsProgressive);
            Assert.True(reference.Scans.Count > 1);
            var coefficients = reference.DecodeCoefficients();
            Assert.Equal(reference.Components.Count, coefficients.Count);
            read.Add(id);
            if (reference.HasAdobeSegment || reference.Components.Any(component => component.H != 1 || component.V != 1))
                continue;

            var expected = fixture.GetFrame(0, reference.Layout);
            var error = ReconstructionError.Measure(expected, reference.DecodePixels());
            Assert.True(error.MaxError <= 2, $"{id}: {error.Describe()}");
            compared.Add(id);
        }

        Assert.Contains("jpeg/progressive-444-detail-refinement", compared);
        Assert.Contains("jpeg/progressive-gray-default", compared);
        Assert.Contains("jpeg/progressive-420-partial-mcu", read);
        Assert.Contains("jpeg/progressive-440-spectral-selection", read);
    }

    public static TheoryData<JpegEncodingProcess, JpegChromaSubsampling, PixelFormat> ArithmeticCases()
    {
        var data = new TheoryData<JpegEncodingProcess, JpegChromaSubsampling, PixelFormat>();
        foreach (var process in AllProcesses)
        {
            foreach (var subsampling in new[] { JpegChromaSubsampling.Ratio444, JpegChromaSubsampling.Ratio422, JpegChromaSubsampling.Ratio420 })
            {
                data.Add(process, subsampling, PixelFormat.Rgb24);
            }

            data.Add(process, JpegChromaSubsampling.Auto, PixelFormat.Gray8);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ArithmeticCases))]
    public void ArithmeticOutputDecodesToThePixelsOfHuffmanOutput(JpegEncodingProcess process, JpegChromaSubsampling subsampling, PixelFormat format)
    {
        // Arithmetic coding codes the coefficients of Huffman coding (with restart intervals too): an SOF9 or SOF10 frame
        // without Huffman or conditioning tables, which decodes to the same pixels
        foreach (var (width, height) in new[] { (1, 1), (37, 23), (64, 48) })
        {
            var pixels = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(width, height, seed: width), format, LowBits);
            var huffman = Encode(pixels, format, new JpegEncoder { Quality = 80, ChromaSubsampling = subsampling, Process = process });
            using var expected = Image.Load(huffman);
            foreach (var restartInterval in new[] { 0, 1, 4 })
            {
                var jpeg = Encode(pixels, format, new JpegEncoder { Quality = 80, ChromaSubsampling = subsampling, Process = process, EntropyCoding = JpegEntropyCoding.Arithmetic, RestartInterval = restartInterval });
                var markers = GetMarkers(jpeg);
                Assert.Contains(process == JpegEncodingProcess.Progressive ? 0xCA : 0xC9, markers);
                Assert.DoesNotContain(0xC4, markers);
                Assert.DoesNotContain(0xCC, markers);
                using var decoded = Image.Load(jpeg);
                Assert.Equal(expected.PixelFormat, decoded.PixelFormat);
                Assert.Equal(GetPixelBytes(expected), GetPixelBytes(decoded));
            }
        }
    }

    [Theory]
    [InlineData(JpegEncodingProcess.Baseline, JpegEntropyCoding.Huffman, 0xC1)]
    [InlineData(JpegEncodingProcess.Progressive, JpegEntropyCoding.Huffman, 0xC2)]
    [InlineData(JpegEncodingProcess.Baseline, JpegEntropyCoding.Arithmetic, 0xC9)]
    [InlineData(JpegEncodingProcess.Progressive, JpegEntropyCoding.Arithmetic, 0xCA)]
    public void TwelveBitOutputKeepsMorePrecisionThanEightBitOutput(JpegEncodingProcess process, JpegEntropyCoding coding, int frameMarker)
    {
        // 16-bit pixels whose low bits matter: 12-bit output is a frame of precision 12 that decodes to 16-bit pixels, the
        // same for every process and entropy coding, much closer to the source than 8-bit output
        foreach (var format in new[] { PixelFormat.Rgba64, PixelFormat.Gray16 })
        {
            var pixels = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(45, 33, seed: 5), format, LowBits);
            using var source = format == PixelFormat.Gray16 ? (Image)Image.ImportPixelBytes<Gray16>(RawImport.ToPixelBytes(pixels, format), 45, 33) : Image.ImportPixelBytes<Rgba64>(RawImport.ToPixelBytes(pixels, format), 45, 33);
            var subsampling = JpegChromaSubsampling.Ratio444;
            var jpeg = Encode(source, new JpegEncoder { Quality = 90, ChromaSubsampling = subsampling, Process = process, EntropyCoding = coding, BitDepth = 12 });
            var frame = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)frameMarker]);
            Assert.True(frame > 0, $"{format}: no frame marker 0x{frameMarker:X2}.");
            Assert.Equal(12, jpeg[frame + 4]);
            using var decoded = Image.Load(jpeg);
            Assert.Equal(format == PixelFormat.Gray16 ? PixelFormat.Gray16 : PixelFormat.Rgb48, decoded.PixelFormat);
            using var sequential = Image.Load(Encode(source, new JpegEncoder { Quality = 90, ChromaSubsampling = subsampling, BitDepth = 12 }));
            Assert.Equal(GetPixelBytes(sequential), GetPixelBytes(decoded));
            using var eightBit = Image.Load(Encode(source, new JpegEncoder { Quality = 90, ChromaSubsampling = subsampling, AllowBitDepthReduction = true }));
            var twelveBitError = GetMeanError(source, decoded);
            var eightBitError = GetMeanError(source, eightBit);
            Assert.True(twelveBitError < eightBitError / 4, $"{format}: mean error {twelveBitError} with 12 bits, {eightBitError} with 8 bits.");
        }
    }

    [Theory]
    [InlineData(JpegEntropyCoding.Huffman)]
    [InlineData(JpegEntropyCoding.Arithmetic)]
    public void ExtendedOutputDoesNotDependOnTheWorkers(JpegEntropyCoding coding)
    {
        // 301x259 pixels: several workers transform the MCU rows of 12-bit and arithmetic-coded output
        foreach (var format in new[] { PixelFormat.Rgb24, PixelFormat.Rgba64, PixelFormat.Gray8 })
        {
            var pixels = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(301, 259, seed: 11), format, LowBits);
            foreach (var (process, bitDepth) in new[] { (JpegEncodingProcess.Baseline, 12), (JpegEncodingProcess.Progressive, 12), (JpegEncodingProcess.Baseline, 8) })
            {
                var encoder = new JpegEncoder { Quality = 85, Process = process, EntropyCoding = coding, BitDepth = bitDepth, RestartInterval = 5 };
                var expected = EncodeWithWorkers(pixels, format, encoder, workers: 1);
                foreach (var workers in (int[])[2, 3, 16])
                {
                    Assert.Equal(expected, EncodeWithWorkers(pixels, format, encoder, workers));
                }
            }
        }
    }

    public static TheoryData<PixelFormat, int?, JpegEntropyCoding> LosslessCases()
    {
        var data = new TheoryData<PixelFormat, int?, JpegEntropyCoding>();
        foreach (var coding in new[] { JpegEntropyCoding.Huffman, JpegEntropyCoding.Arithmetic })
        {
            foreach (var (format, bitDepth) in new (PixelFormat, int?)[] { (PixelFormat.Gray8, null), (PixelFormat.Rgb24, null), (PixelFormat.Rgba32, null), (PixelFormat.Bgra32, null), (PixelFormat.Gray16, null), (PixelFormat.Rgba64, null), (PixelFormat.Gray16, 12), (PixelFormat.Rgba64, 10), (PixelFormat.Gray8, 2), (PixelFormat.Rgb24, 12) })
            {
                data.Add(format, bitDepth, coding);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(LosslessCases))]
    public void LosslessOutputDecodesToTheEncodedSamples(PixelFormat format, int? bitDepth, JpegEntropyCoding coding)
    {
        // Every predictor, with restart intervals of one and two lines: the decoded samples are the samples reduced to the
        // precision (exact by default: 8 bits for 8-bit pixel formats, 16 for the others)
        var precision = bitDepth ?? (format is PixelFormat.Gray16 or PixelFormat.Rgba64 ? 16 : 8);
        var gray = format is PixelFormat.Gray8 or PixelFormat.Gray16;
        foreach (var (width, height) in new[] { (1, 1), (37, 23), (2, 40) })
        {
            int[] expected;
            using (var original = EncoderSources.CreateImage(JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(width, height, seed: height), format, LowBits), format))
            {
                expected = GetSamples(original, precision);
            }

            using var source = EncoderSources.CreateImage(JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(width, height, seed: height), format, LowBits), format);
            for (var predictor = 1; predictor <= 7; predictor++)
            {
                foreach (var restartInterval in new[] { 0, width, 2 * width })
                {
                    var encoder = new JpegEncoder { Process = JpegEncodingProcess.Lossless, BitDepth = bitDepth, LosslessPredictor = predictor, EntropyCoding = coding, RestartInterval = restartInterval };
                    var jpeg = Encode(source, encoder);
                    var markers = GetMarkers(jpeg);
                    Assert.Contains(coding == JpegEntropyCoding.Huffman ? 0xC3 : 0xCB, markers);
                    Assert.DoesNotContain(0xDB, markers);

                    // Color is RGB: an Adobe segment with the transform 0 and no JFIF segment, which would mean YCbCr
                    Assert.Equal(gray, markers.Contains(0xE0));
                    Assert.Equal(!gray, markers.Contains(0xEE));
                    using var decoded = Image.Load(jpeg);
                    Assert.Equal(expected, GetSamples(decoded, precision));
                }
            }
        }
    }

    [Fact]
    public void ExtendedSettingsAreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegEncoder { BitDepth = 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegEncoder { BitDepth = 17 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegEncoder { LosslessPredictor = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegEncoder { LosslessPredictor = 8 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegEncoder { EntropyCoding = (JpegEntropyCoding)2 });
        Assert.Equal(1, new JpegEncoder().LosslessPredictor);
        Assert.Null(new JpegEncoder().BitDepth);

        using var rgb = Rgb(JpegTestPatterns.PhotoLike(37, 23, seed: 1));
        Assert.Throws<ArgumentException>(() => rgb.Save(new ThrowingStream(), new JpegEncoder { BitDepth = 10 }));
        Assert.Throws<ArgumentException>(() => rgb.Save(new ThrowingStream(), new JpegEncoder { Process = JpegEncodingProcess.Progressive, BitDepth = 16 }));

        // A restart interval of a lossless scan is a whole number of lines
        Assert.Throws<ArgumentException>(() => rgb.Save(new ThrowingStream(), new JpegEncoder { Process = JpegEncodingProcess.Lossless, RestartInterval = 5 }));

        // 16-bit pixels: an explicit bit depth is the consent to reduce them; the lossless process keeps 16 bits by default
        var deep = JpegTestPatterns.ToFormat(JpegTestPatterns.PhotoLike(12, 10, seed: 4), PixelFormat.Rgba64, LowBits);
        using var image = EncoderSources.CreateImage(deep, PixelFormat.Rgba64);
        Assert.Equal("Bit depth reduction", Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(new ThrowingStream(), new JpegEncoder { EntropyCoding = JpegEntropyCoding.Arithmetic })).Feature);
        Assert.NotEmpty(Encode(image, new JpegEncoder { BitDepth = 12 }));
        Assert.NotEmpty(Encode(image, new JpegEncoder { BitDepth = 8, Process = JpegEncodingProcess.Lossless }));
        Assert.NotEmpty(Encode(image, new JpegEncoder { Process = JpegEncodingProcess.Lossless }));

        // Alpha is never discarded silently
        using var transparent = Image.ImportPixelBytes<Rgba32>(new byte[4 * 4], 2, 2);
        Assert.Equal("Alpha removal", Assert.Throws<UnsupportedImageFeatureException>(() => transparent.Save(new ThrowingStream(), new JpegEncoder { Process = JpegEncodingProcess.Lossless })).Feature);
    }

    /// <summary>Gets the markers of the segments of a JPEG file before its first scan, and the frame and scan markers.</summary>
    private static List<int> GetMarkers(byte[] jpeg)
    {
        var markers = new List<int>();
        var offset = 2;
        while (offset + 4 <= jpeg.Length && jpeg[offset] == 0xFF)
        {
            var marker = jpeg[offset + 1];
            markers.Add(marker);
            if (marker == 0xDA)
                break;

            offset += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(offset + 2));
        }

        return markers;
    }

    private static byte[] GetPixelBytes(Image image)
    {
        using var typed = image.CloneAs<Rgba64>();
        var pixels = new Rgba64[image.Width * image.Height];
        typed.Frames[0].CopyPixelDataTo(pixels);
        return [.. pixels.SelectMany(pixel => new[] { pixel.R, pixel.G, pixel.B, pixel.A }).SelectMany(BitConverter.GetBytes)];
    }

    /// <summary>Gets the red, green and blue (or gray) samples of an image reduced to a precision, with nearest rounding.</summary>
    private static int[] GetSamples(Image image, int precision)
    {
        using var typed = image.CloneAs<Rgba64>();
        var pixels = new Rgba64[image.Width * image.Height];
        typed.Frames[0].CopyPixelDataTo(pixels);
        var maximum = (1L << precision) - 1;
        var gray = image.PixelFormat is PixelFormat.Gray8 or PixelFormat.Gray16;
        return [.. pixels.SelectMany(pixel => gray ? new[] { pixel.R } : new[] { pixel.R, pixel.G, pixel.B }).Select(sample => (int)(((sample * maximum) + 32767) / 65535))];
    }

    /// <summary>Gets the mean absolute difference of the 16-bit red, green and blue samples of two images.</summary>
    private static double GetMeanError(Image expected, Image actual)
    {
        var a = GetSamples(expected, 16);
        var b = GetSamples(actual, 16);
        return a.Zip(b, (x, y) => Math.Abs(x - y)).Average();
    }

    internal static void AssertMatchesModel(byte[] jpeg, RawPixelBuffer samples, JpegEncoder encoder, string context)
    {
        var reference = ReferenceJpeg.Parse(jpeg);
        Assert.Equal(samples.Width, reference.Width);
        Assert.Equal(samples.Height, reference.Height);
        Assert.True(reference.HasJfifFirst, context);
        Assert.Equal(encoder.Process == JpegEncodingProcess.Progressive, reference.IsProgressive);
        var gray = samples.Layout == RawPixelLayout.Gray8;
        var (h, v) = gray ? (1, 1) : encoder.ChromaSubsampling switch
        {
            JpegChromaSubsampling.Ratio444 => (1, 1),
            JpegChromaSubsampling.Ratio422 => (2, 1),
            _ => (2, 2),
        };

        Assert.Equal(gray ? 1 : 3, reference.Components.Count);
        Assert.Equal((h, v), (reference.Components[0].H, reference.Components[0].V));
        Assert.All(reference.Components.Skip(1), component => Assert.Equal((1, 1), (component.H, component.V)));
        var luminance = JpegEncoderModel.ScaleTable(JpegEncoderModel.LuminanceTable, encoder.Quality);
        var chrominance = JpegEncoderModel.ScaleTable(JpegEncoderModel.ChrominanceTable, encoder.Quality);
        var expected = JpegEncoderModel.ComputeCoefficients(samples, h, v, luminance, chrominance);
        var comparison = JpegEncoderModel.Compare(expected, reference.DecodeCoefficients());
        Assert.True(comparison.IsMatch, context + ": " + comparison.Describe());
    }

    [Fact]
    public void UltraHdrGainMapIsWrittenAndReadBack()
    {
        // The base image and the gain map of a file of libultrahdr 1.4.0, written again: the rendition stays the one that
        // libultrahdr decodes from the original file (ultrahdr_app -m 1, linear light in Display P3), within the tolerance
        // of the original file (UltraHdrRenditionMatchesLibUltraHdr) widened for the rounding of the second encoding, which
        // the gain amplifies (up to 2^5.6). libultrahdr decodes the written file too (checked by hand: within 0.1 of the
        // rendition of the library with 4:4:4 images, as for its own file)
        const string Directory = "tests/Meziantou.Framework.Imaging.Jpeg.Tests/GainMaps/";
        var source = AuxiliaryImageCollection.Load(GainMapTestFiles.Read(Directory + "ultrahdr-multichannel.jpg"));
        var sourceGainMap = Assert.NotNull(source.GainMapImage);
        var metadata = Assert.NotNull(sourceGainMap.GainMapMetadata);
        using var baseImage = Image.Load(GainMapTestFiles.Read(Directory + "ultrahdr-multichannel.jpg"));
        using var gainMap = sourceGainMap.Decode();
        var data = Save(baseImage, new JpegEncoder { Quality = 100, ChromaSubsampling = JpegChromaSubsampling.Ratio444, GainMap = new GainMap(gainMap, metadata) });

        var images = AuxiliaryImageCollection.Load(data);
        var written = Assert.Single(images);
        Assert.Equal(AuxiliaryImageKind.GainMap, written.Kind);
        Assert.Equal(new Size(64, 48), written.Size);
        Assert.Equal(metadata, written.GainMapMetadata);
        using var rendition = images.DecodeHdr(metadata.AlternateHdrHeadroom);
        GainMapTestFiles.AssertClose(rendition, GainMapTestFiles.ReadHalfFloats(Directory + "ultrahdr-multichannel.linear.f16"), channels: 4, tolerance: 0.15, medianTolerance: 0.01, context: "written again");

        // The primary image decodes as the image that was saved, with its ICC profile; the gain map image keeps its own
        using var primary = Image.Load(data);
        Assert.Equal(baseImage.Metadata.IccProfile!.Data, primary.Metadata.IccProfile?.Data);
        using var writtenGainMap = written.Decode();
        Assert.Equal(gainMap.Metadata.IccProfile!.Data, writtenGainMap.Metadata.IccProfile?.Data);
    }

    [Fact]
    public void UltraHdrFileHasTheIndexTheIsoVersionAndTheContainerDirectory()
    {
        using var baseImage = CreateGradient(40, 24);
        using var gainMap = CreateGrayGradient(20, 12);
        var metadata = new GainMapMetadata(0, 3, [new GainMapChannel(-0.5, 3, gamma: 1, baseOffset: 1.0 / 64, alternateOffset: 1.0 / 64)]);
        var data = Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, metadata) });

        // The Multi-Picture Format index: the primary image, then the gain map image, which ends the file
        var header = data.AsSpan().IndexOf("MPF\0"u8) + 4;
        Assert.Equal("MM\0*"u8.ToArray(), data.AsSpan(header, 4).ToArray());
        var entries = header + 50;
        Assert.Equal(0x030000u, BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entries)));
        var primaryLength = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entries + 4));
        var gainMapLength = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entries + 20));
        Assert.Equal(primaryLength, header + (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entries + 24)));
        Assert.Equal(data.Length, primaryLength + gainMapLength);
        Assert.Equal([0xFF, 0xD9], data.AsSpan(primaryLength - 2, 2).ToArray());
        Assert.Equal([0xFF, 0xD8], data.AsSpan(primaryLength, 2).ToArray());

        // The primary image only gives the version of ISO 21496-1 (a reader that finds no parameters there looks for the
        // gain map), and its XMP packet the container directory of Ultra HDR
        var primary = data.AsSpan(0, primaryLength).ToArray();
        var iso = primary.AsSpan().IndexOf("urn:iso:std:iso:ts:21496:-1\0"u8);
        Assert.Equal(2 + 28 + 4, BinaryPrimitives.ReadUInt16BigEndian(primary.AsSpan(iso - 2)));
        var xmp = Assert.NotNull(EncodedFieldInspector.Inspect("jpeg", primary).Xmp).ToArray();
        var text = System.Text.Encoding.UTF8.GetString(xmp);
        Assert.Contains("hdrgm:Version=\"1.0\"", text);
        Assert.Contains("Item:Semantic=\"GainMap\"", text);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"Item:Length=\"{gainMapLength}\""), text);

        // The gain map image has both descriptions of the parameters, which give the same gain map
        var gainMapFile = data.AsSpan(primaryLength).ToArray();
        var gainMapXmp = Assert.NotNull(EncodedFieldInspector.Inspect("jpeg", gainMapFile).Xmp).ToArray();
        Assert.Equal(metadata, GainMapMetadataReader.ReadXmp(gainMapXmp, ImageFormat.Jpeg));
        var written = Assert.Single(AuxiliaryImageCollection.Load(data));
        Assert.Equal(metadata, written.GainMapMetadata);
        Assert.Equal(new Size(20, 12), written.Size);
        using var decodedGainMap = written.Decode();
        Assert.Equal(PixelFormat.Gray8, decodedGainMap.PixelFormat);
    }

    [Fact]
    public void GainMapParametersAreWrittenAsIsoMetadataAndXmp()
    {
        // Three channels, a high dynamic range base rendition (BaseRenditionIsHDR, the headrooms and the offsets swapped in
        // XMP), and the color space of the alternate rendition, which only ISO 21496-1 can express
        GainMapChannel[] channels =
        [
            new(-1, 2.5, gamma: 1, baseOffset: 0.125, alternateOffset: 0.25),
            new(-0.75, 2, gamma: 2, baseOffset: 0.125, alternateOffset: 0.25),
            new(-0.5, 1.5, gamma: 0.5, baseOffset: 0.125, alternateOffset: 0.25),
        ];
        var metadata = new GainMapMetadata(2.5, 0, channels);
        Assert.Equal(metadata, GainMapMetadataReader.ReadIso(GainMapMetadataWriter.WriteIso(metadata, ImageFormat.Jpeg), ImageFormat.Jpeg));
        Assert.Equal(metadata, GainMapMetadataReader.ReadXmp(GainMapMetadataWriter.MergeGainMapXmp([], metadata), ImageFormat.Jpeg));

        var otherSpace = new GainMapMetadata(0, 2.5, channels, useBaseColorSpace: false);
        using var baseImage = CreateGradient(16, 16);
        using var gainMap = CreateGradient(16, 16);
        var data = Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, otherSpace) });
        Assert.Equal(otherSpace, Assert.Single(AuxiliaryImageCollection.Load(data)).GainMapMetadata);
    }

    [Fact]
    public void GainMapWhoseGainOverflowsGivesFiniteComponents()
    {
        // A gain of up to 2^20000 is beyond the range of a float: the components are clamped to it, and a black pixel without
        // offset stays black (0 × ∞ would be NaN)
        using var baseImage = CreateGradient(16, 16);
        using var gainMap = CreateGradient(16, 16);
        var metadata = new GainMapMetadata(0, 4, [new GainMapChannel(0, 20000, 1, 0, 0)]);
        var data = Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, metadata) });
        using var rendition = AuxiliaryImageCollection.Load(data).DecodeHdr(4);
        var pixels = new RgbaFloat[rendition.Width * rendition.Height];
        rendition.Frames[0].CopyPixelDataTo(pixels, 0);
        Assert.All(pixels, pixel => Assert.True(float.IsFinite(pixel.R) && float.IsFinite(pixel.G) && float.IsFinite(pixel.B)));
        Assert.Contains(pixels, pixel => pixel.R == float.MaxValue);
    }

    [Theory]
    [InlineData(0.015625, 1, 64)]
    [InlineData(-0.5, -1, 2)]
    [InlineData(3, 3, 1)]
    [InlineData(0, 0, 1)]
    [InlineData(5.622376441955566, 5895489, 1048576)]
    public void GainMapValuesAreWrittenAsTheClosestFractions(double value, long numerator, uint denominator)
    {
        Assert.Equal((numerator, denominator), GainMapMetadataWriter.ToFraction(value, signed: true, ImageFormat.Jpeg));
    }

    [Fact]
    public void GainMapFractionsApproximateOtherValues()
    {
        foreach (var value in new[] { 0.1, -1.0 / 3, Math.PI, 1e-12, 2147483647.0, -2147483648.0 })
        {
            var (numerator, denominator) = GainMapMetadataWriter.ToFraction(value, signed: true, ImageFormat.Jpeg);
            Assert.True(Math.Abs((numerator / (double)denominator) - value) <= Math.Max(1e-9, Math.Abs(value) * 1e-9), $"{value}: {numerator}/{denominator}");
        }

        Assert.Throws<UnsupportedImageFeatureException>(() => GainMapMetadataWriter.ToFraction(3e9, signed: true, ImageFormat.Jpeg));
        Assert.Equal((3_000_000_000L, 1u), GainMapMetadataWriter.ToFraction(3e9, signed: false, ImageFormat.Jpeg));
    }

    [Fact]
    public void TheXmpPacketsOfTheImagesAreMergedWithTheGainMapProperties()
    {
        // A packet of the image keeps its properties; the properties of a gain map it had (an Ultra HDR file read and written
        // again) are replaced
        const string Packet = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:hdrgm="http://ns.adobe.com/hdr-gain-map/1.0/" dc:format="image/jpeg" hdrgm:Version="0.9"/>
            </rdf:RDF></x:xmpmeta>
            """;
        using var baseImage = CreateGradient(16, 16);
        baseImage.Metadata.XmpProfile = new XmpProfile(new MetadataBlob(System.Text.Encoding.UTF8.GetBytes(Packet)));
        using var gainMap = CreateGrayGradient(8, 8);
        gainMap.Metadata.XmpProfile = baseImage.Metadata.XmpProfile;
        var metadata = new GainMapMetadata(0, 1, [new GainMapChannel(0, 1, 1, 0, 0)]);
        var data = Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, metadata) });

        using var primary = Image.Load(data);
        var text = System.Text.Encoding.UTF8.GetString(primary.Metadata.XmpProfile!.Data.Span);
        Assert.Contains("dc:format=\"image/jpeg\"", text);
        Assert.DoesNotContain("0.9", text);
        Assert.Contains("Item:Semantic=\"GainMap\"", text);
        var written = Assert.Single(AuxiliaryImageCollection.Load(data));
        using var decodedGainMap = written.Decode();
        Assert.Contains("dc:format", System.Text.Encoding.UTF8.GetString(decodedGainMap.Metadata.XmpProfile!.Data.Span));
        Assert.Equal(metadata, GainMapMetadataReader.ReadXmp(decodedGainMap.Metadata.XmpProfile.Data.Span, ImageFormat.Jpeg));

        // A malformed packet cannot be merged
        baseImage.Metadata.XmpProfile = new XmpProfile(new MetadataBlob("<x:xmpmeta"u8));
        Assert.Throws<InvalidImageContentException>(() => Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, metadata) }));
    }

    [Theory]
    [InlineData("""<rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"/>""",
                """<rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">*</rdf:RDF>""")]
    [InlineData("""<RDF a=">" xmlns="http://www.w3.org/1999/02/22-rdf-syntax-ns#" />""",
                """<RDF a=">" xmlns="http://www.w3.org/1999/02/22-rdf-syntax-ns#" >*</RDF>""")]
    // Everything but the properties of the gain map is kept, bytes included
    [InlineData("""
                <?xml version='1.0'?><?xpacket begin='' id='1'?><!-- > --><m><r:RDF xmlns:r="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:g="http://ns.adobe.com/hdr-gain-map/1.0/" g:kept="1">
                <r:Description a = '&#65;'  g:Version="0.9" g:Gamma='>' b="é"><g:GainMapMax><r:Seq><g:a>1</g:a></r:Seq></g:GainMapMax><c><g:kept/></c><g:Gamma/></r:Description><g:kept/>
                </r:RDF ></m> <?xpacket end='w'?>
                """,
                """
                <?xml version='1.0'?><?xpacket begin='' id='1'?><!-- > --><m><r:RDF xmlns:r="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:g="http://ns.adobe.com/hdr-gain-map/1.0/" g:kept="1">
                <r:Description a = '&#65;' b="é"><c><g:kept/></c></r:Description><g:kept/>
                *</r:RDF ></m> <?xpacket end='w'?>
                """)]
    // The texts around a removed element are not joined into ]]>
    [InlineData("""<r:RDF xmlns:r="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:g="http://ns.adobe.com/hdr-gain-map/1.0/"><r:Description>]]<g:a/><g:a/>>]<g:a/>]>]<g:a/>a></r:Description></r:RDF>""",
                """<r:RDF xmlns:r="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:g="http://ns.adobe.com/hdr-gain-map/1.0/"><r:Description>]]&gt;]&#93;>]a></r:Description>*</r:RDF>""")]
    // Only the first RDF element is changed
    [InlineData("""<m xmlns:r="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><RDF/><r:RDF></r:RDF><r:RDF><r:Description g:a="" xmlns:g="http://ns.adobe.com/hdr-gain-map/1.0/"/></r:RDF></m>""",
                """<m xmlns:r="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><RDF/><r:RDF>*</r:RDF><r:RDF><r:Description g:a="" xmlns:g="http://ns.adobe.com/hdr-gain-map/1.0/"/></r:RDF></m>""")]
    public void TheOtherBytesOfAnXmpPacketAreKeptWhenTheGainMapIsMerged(string packet, string expected)
    {
        var metadata = new GainMapMetadata(0, 1, [new GainMapChannel(0, 1, 1, 0, 0)]);
        var merged = System.Text.Encoding.UTF8.GetString(GainMapMetadataWriter.MergeGainMapXmp(System.Text.Encoding.UTF8.GetBytes(packet), metadata));
        var start = merged.IndexOf("<rdf:Description rdf:about=\"\"", StringComparison.Ordinal);
        var end = merged.IndexOf("/>", start, StringComparison.Ordinal) + 2;
        Assert.Contains("hdrgm:Version=\"1.0\"", merged[start..end]);
        Assert.Equal(expected, merged[..start] + "*" + merged[end..]);
    }

    [Theory]
    [InlineData("<rdf:RDF/>")]
    [InlineData("<a/>")]
    [InlineData("<RDF/>")]
    [InlineData("<rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'/><")]
    [InlineData("<RDF xmlns='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><Description>]<b xmlns='http://ns.adobe.com/hdr-gain-map/1.0/'>")]
    [InlineData("<!DOCTYPE a><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'/>")]
    public void AnXmpPacketThatCannotBeMergedIsRejected(string packet)
    {
        Assert.Throws<InvalidImageContentException>(() => GainMapMetadataWriter.MergePrimaryXmp(System.Text.Encoding.UTF8.GetBytes(packet), gainMapLength: 1));
    }

    [Fact]
    public void AnXmpPacketThatIsNotUtf8IsNotMerged()
    {
        byte[] packet = [.. "<rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"u8, 0xE9, .. "</rdf:RDF>"u8];
        Assert.Throws<InvalidImageContentException>(() => GainMapMetadataWriter.MergePrimaryXmp(packet, gainMapLength: 1));
    }

    [Fact]
    public void GainMapPropertiesOfAnXmpPacketAreAttributesOrElements()
    {
        const string Properties = """<d:Description xmlns:d='http://www.w3.org/1999/02/22-rdf-syntax-ns#' xmlns='http://ns.adobe.com/hdr-gain-map/1.0/' xmlns:g='http://ns.adobe.com/hdr-gain-map/1.0/' g:Version=' 1&#46;0 ' GainMapMax='9'><GainMapMax><d:Seq><d:li> 1 </d:li><d:li><![CDATA[2]]></d:li><d:li>3</d:li></d:Seq></GainMapMax><HDRCapacityMax>4</HDRCapacityMax><Gamma/></d:Description>""";
        var expected = new GainMapMetadata(0, 4, [new GainMapChannel(0, 1, 1, 1.0 / 64, 1.0 / 64), new GainMapChannel(0, 2, 1, 1.0 / 64, 1.0 / 64), new GainMapChannel(0, 3, 1, 1.0 / 64, 1.0 / 64)]);
        Assert.Equal(expected, Read(Properties));
        Assert.Equal(expected, Read("\uFEFF" + Properties));

        // The packet can have several root elements, or none
        Assert.Equal(expected, Read("<a/>text" + Properties));
        Assert.Null(Read("text"));
        Assert.Null(Read("<a/>"));

        Assert.Throws<InvalidImageContentException>(() => Read(Properties + "<"));
        Assert.Throws<InvalidImageContentException>(() => Read("<!DOCTYPE a>" + Properties));
        Assert.Throws<InvalidImageContentException>(() => GainMapMetadataReader.ReadXmp([0xFF, .. System.Text.Encoding.UTF8.GetBytes(Properties)], ImageFormat.Jpeg));

        static GainMapMetadata? Read(string packet) => GainMapMetadataReader.ReadXmp(System.Text.Encoding.UTF8.GetBytes(packet), ImageFormat.Jpeg);
    }

    [Theory]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Png)]
    public void AnUltraHdrPhotoSavedWithoutItsGainMapDoesNotAnnounceOne(ImageFormat format)
    {
        // The XMP packet of a file lists its images and their lengths: the gain map is not in the new file
        const string Packet = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" dc:format="image/jpeg"/>
            </rdf:RDF></x:xmpmeta>
            """;
        using var baseImage = CreateGradient(16, 16);
        baseImage.Metadata.XmpProfile = new XmpProfile(new MetadataBlob(System.Text.Encoding.UTF8.GetBytes(Packet)));
        using var gainMap = CreateGrayGradient(8, 8);
        var parameters = new GainMapMetadata(0, 1, [new GainMapChannel(0, 1, 1, 0, 0)]);
        using var photo = Image.Load(Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, parameters) }));
        Assert.Contains("Item:Semantic=\"GainMap\"", System.Text.Encoding.UTF8.GetString(photo.Metadata.XmpProfile!.Data.Span));

        photo.Crop(new Rectangle(0, 0, 8, 8), XunitCancellationToken);
        using var saved = SaveAndLoad(photo);
        var text = System.Text.Encoding.UTF8.GetString(saved.Metadata.XmpProfile!.Data.Span);
        Assert.Contains("dc:format=\"image/jpeg\"", text);
        Assert.DoesNotContain("hdrgm:Version", text);
        Assert.DoesNotContain("Container:Directory", text);
        Assert.DoesNotContain("GainMap", text);

        // The gain map image of the file is no such photo: its parameters describe its own pixels
        using var gainMapImage = Assert.Single(AuxiliaryImageCollection.Load(Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, parameters) }))).Decode();
        using var savedGainMap = SaveAndLoad(gainMapImage);
        Assert.Equal(parameters, GainMapMetadataReader.ReadXmp(savedGainMap.Metadata.XmpProfile!.Data.Span, ImageFormat.Jpeg));

        Image SaveAndLoad(Image image)
        {
            using var stream = new MemoryStream();
            image.Save(stream, ImageEncoder.Create(format));
            return Image.Load(stream.ToArray());
        }
    }

    [Fact]
    public async Task GainMapsAreWrittenByEveryOutput()
    {
        using var baseImage = CreateGradient(24, 16);
        using var gainMap = CreateGrayGradient(12, 8);
        var metadata = new GainMapMetadata(0, 2, [new GainMapChannel(0, 2, 1, 0, 0)]);
        var encoder = new JpegEncoder { GainMap = new GainMap(gainMap, metadata) };
        var expected = Save(baseImage, encoder);

        using var stream = new MemoryStream();
        await baseImage.SaveAsync(stream, encoder, XunitCancellationToken);
        Assert.Equal(expected, stream.ToArray());

        using var written = new MemoryStream();
        using (var writer = Image.CreateWriter<Rgb24>(written, new ImageWriterOptions(24, 16) { Encoder = encoder }))
        {
            using var frame = baseImage.CloneAs<Rgb24>();
            writer.WriteFrame(frame.Frames[0]);
            writer.Complete();
        }

        Assert.Equal(expected, written.ToArray());
    }

    [Fact]
    public void GainMapsNeedStillImages()
    {
        using var baseImage = CreateGradient(8, 8);
        using var animated = CreateGradient(8, 8);
        animated.AppendFrame();
        var metadata = new GainMapMetadata(0, 1, [new GainMapChannel(0, 1, 1, 0, 0)]);
        Assert.Equal("Animated gain map", Assert.Throws<UnsupportedImageFeatureException>(() => Save(baseImage, new JpegEncoder { GainMap = new GainMap(animated, metadata) })).Feature);

        var disposed = CreateGradient(8, 8);
        disposed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => Save(baseImage, new JpegEncoder { GainMap = new GainMap(disposed, metadata) }));
        Assert.Throws<ArgumentNullException>(() => new GainMap(null!, metadata));
        Assert.Throws<ArgumentNullException>(() => new GainMap(baseImage, null!));
    }

    [Fact]
    public void GainMapsNeedEightBitHuffmanOutput()
    {
        using var baseImage = CreateGradient(8, 8);
        using var gainMap = CreateGrayGradient(8, 8);
        var metadata = new GainMapMetadata(0, 1, [new GainMapChannel(0, 1, 1, 0, 0)]);
        Assert.Throws<ArgumentException>(() => Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, metadata), Process = JpegEncodingProcess.Lossless }));
        Assert.Throws<ArgumentException>(() => Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, metadata), EntropyCoding = JpegEntropyCoding.Arithmetic }));
        Assert.Throws<ArgumentException>(() => Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, metadata), BitDepth = 12 }));
        Assert.NotEmpty(Save(baseImage, new JpegEncoder { GainMap = new GainMap(gainMap, metadata), BitDepth = 8, Process = JpegEncodingProcess.Progressive }));
    }

    private static Image<Rgb24> CreateGradient(int width, int height)
    {
        var image = new Image<Rgb24>(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                image.Frames[0][x, y] = new Rgb24((byte)(x * 255 / width), (byte)(y * 255 / height), (byte)((x + y) * 4));
            }
        }

        return image;
    }

    private static Image<Gray8> CreateGrayGradient(int width, int height)
    {
        using var image = CreateGradient(width, height);
        return image.CloneAs<Gray8>();
    }

    private static byte[] Save(Image image, JpegEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static void AssertSameCoefficients(ReferenceJpeg expected, ReferenceJpeg actual, string context)
    {
        var expectedBlocks = expected.DecodeCoefficients();
        var actualBlocks = actual.DecodeCoefficients();
        Assert.Equal(expectedBlocks.Count, actualBlocks.Count);
        for (var c = 0; c < expectedBlocks.Count; c++)
        {
            Assert.Equal((expectedBlocks[c].BlocksX, expectedBlocks[c].BlocksY), (actualBlocks[c].BlocksX, actualBlocks[c].BlocksY));
            Assert.True(expectedBlocks[c].Coefficients.Span.SequenceEqual(actualBlocks[c].Coefficients.Span), $"{context}: the coefficients of the component {c} differ.");
        }
    }

    internal static byte[] Encode(Image image, JpegEncoder encoder)
    {
        using var stream = new TestOutputStream();
        image.Save(stream, encoder);
        Assert.False(stream.IsDisposed);
        return stream.ToArray();
    }

    internal static byte[] Encode(RawPixelBuffer pixels, PixelFormat format, JpegEncoder encoder)
    {
        using var image = EncoderSources.CreateImage(pixels, format);
        return Encode(image, encoder);
    }

    /// <summary>Encodes pixels saved from an image whose configuration allows <paramref name="workers"/> workers.</summary>
    private static byte[] EncodeWithWorkers(RawPixelBuffer pixels, PixelFormat format, JpegEncoder encoder, int workers)
    {
        var bytes = RawImport.ToPixelBytes(pixels, format);
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers };
        using Image image = format switch
        {
            PixelFormat.Rgb24 => Image.ImportPixelBytes<Rgb24>(bytes, pixels.Width, pixels.Height, configuration: configuration),
            PixelFormat.Rgba64 => Image.ImportPixelBytes<Rgba64>(bytes, pixels.Width, pixels.Height, configuration: configuration),
            PixelFormat.Gray8 => Image.ImportPixelBytes<Gray8>(bytes, pixels.Width, pixels.Height, configuration: configuration),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
        };

        return Encode(image, encoder);
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static RawPixelBuffer Noise(int width, int height, int seed)
    {
        var data = new byte[width * height * 3];
        new Random(seed).NextBytes(data);
        return RawPixelBuffer.Create(width, height, RawPixelLayout.Rgb8, data);
    }

    private static int LowBits(int x, int y, int channel) => ((x * 31) + (y * 17) + (channel * 5)) % 401 - 200;

    private static Image<Rgb24> Rgb(RawPixelBuffer pixels) => Image.ImportPixelBytes<Rgb24>(pixels.Span, pixels.Width, pixels.Height);

    private static int IndexOfZigZag(int natural) => JpegIdct.ZigZag.IndexOf((byte)natural);

    /// <summary>Creates a little-endian TIFF/EXIF block with IFD0 entries Orientation, ImageWidth and ImageLength (SHORT), optionally followed by padding.</summary>
    private static byte[] CreateExif(int orientation, int width, int height, int padding = 0)
    {
        var data = new byte[8 + 2 + (3 * 12) + 4 + padding];
        "II"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 3);
        (ushort Tag, int Value)[] entries = [(0x0100, width), (0x0101, height), (0x0112, orientation)];
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = data.AsSpan(10 + (12 * i));
            BinaryPrimitives.WriteUInt16LittleEndian(entry, entries[i].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], 3); // SHORT
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], (ushort)entries[i].Value);
        }

        return data;
    }

    private static int ReadExifShort(byte[] exif, ushort tag)
    {
        var little = exif[0] == (byte)'I';
        int Read16(int offset) => little ? BinaryPrimitives.ReadUInt16LittleEndian(exif.AsSpan(offset)) : BinaryPrimitives.ReadUInt16BigEndian(exif.AsSpan(offset));
        long Read32(int offset) => little ? BinaryPrimitives.ReadUInt32LittleEndian(exif.AsSpan(offset)) : BinaryPrimitives.ReadUInt32BigEndian(exif.AsSpan(offset));
        var ifd = (int)Read32(4);
        var count = Read16(ifd);
        for (var i = 0; i < count; i++)
        {
            var entry = ifd + 2 + (12 * i);
            if (Read16(entry) == tag)
                return Read16(entry + 2) == 4 ? (int)Read32(entry + 8) : Read16(entry + 8);
        }

        return -1;
    }
}
