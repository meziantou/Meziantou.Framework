using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Hashing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Internals.Deflate;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.TestHarness.Pixels;
using Meziantou.Framework.Imaging.TestHarness.Png;
using Meziantou.Framework.Imaging.TestHarness.Streams;
using Meziantou.Framework.Imaging.Tests.Codecs;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Static PNG encoding through the public save and writer APIs. Output is validated with the independent
/// harness reader (<see cref="ReferencePng"/>: strict chunk structure, bitwise CRCs, its own unfiltering and Adam7) and the
/// independent container walker (<see cref="EncodedFieldInspector"/>) for metadata; decoding with the library decoder is a
/// supplementary round trip only. FFmpeg decodes the same outputs in the interoperability tests.
/// </summary>
public sealed class PngEncoderTests
{
    private static readonly PixelFormat[] AllFormats = [PixelFormat.Rgba32, PixelFormat.Bgra32, PixelFormat.Rgb24, PixelFormat.Rgba64, PixelFormat.Gray8, PixelFormat.Gray16];

    private static readonly (string Content, PixelFormat Format, int ColorType, int BitDepth, bool ColorKey)[] MinimumSizeLayouts =
    [
        // Content, pixel format, expected color type, expected bit depth, expected tRNS color key
        ("random", PixelFormat.Rgba32, 6, 8, false),
        ("random", PixelFormat.Bgra32, 6, 8, false),
        ("random", PixelFormat.Rgb24, 2, 8, false),
        ("random", PixelFormat.Rgba64, 6, 16, false),
        ("opaque", PixelFormat.Rgba32, 2, 8, false),
        ("opaque", PixelFormat.Bgra32, 2, 8, false),
        ("opaque", PixelFormat.Rgba64, 2, 16, false),
        ("eight-bit", PixelFormat.Rgba64, 6, 8, false),
        ("gray", PixelFormat.Rgba64, 0, 16, false),
        ("gray-alpha", PixelFormat.Rgba32, 4, 8, false),
        ("gray-alpha", PixelFormat.Rgba64, 4, 16, false),
        ("key", PixelFormat.Rgba32, 2, 8, true),
        ("key", PixelFormat.Rgba64, 2, 16, true),
        ("gray-key", PixelFormat.Rgba32, 0, 8, true),
        ("transparent-colors", PixelFormat.Rgba32, 6, 8, false),
        ("levels-1", PixelFormat.Gray8, 0, 1, false),
        ("levels-2", PixelFormat.Gray8, 0, 2, false),
        ("levels-4", PixelFormat.Gray8, 0, 4, false),
        ("levels-1", PixelFormat.Gray16, 0, 1, false),
        ("levels-4", PixelFormat.Gray16, 0, 4, false),
        ("levels-4", PixelFormat.Rgb24, 0, 4, false),
        ("colors-12", PixelFormat.Rgba32, 3, 4, false),
        ("colors-12", PixelFormat.Rgba64, 3, 4, false),
    ];

    private static readonly (string Content, PixelFormat Format, int ColorType, int BitDepth)[] NarrowestLayoutLayouts =
    [
        // Content, pixel format, expected color type, expected bit depth
        ("random", PixelFormat.Rgba32, 6, 8),
        ("random", PixelFormat.Bgra32, 6, 8),
        ("random", PixelFormat.Rgb24, 2, 8),
        ("random", PixelFormat.Rgba64, 6, 16),
        ("opaque", PixelFormat.Rgba32, 2, 8),
        ("opaque", PixelFormat.Bgra32, 2, 8),
        ("opaque", PixelFormat.Rgba64, 2, 16),
        ("eight-bit", PixelFormat.Rgba64, 6, 8),
        ("gray", PixelFormat.Rgba64, 0, 16),
        ("gray", PixelFormat.Rgba32, 0, 8),
        ("gray", PixelFormat.Gray16, 0, 16),
        ("gray-alpha", PixelFormat.Rgba32, 4, 8),
        ("gray-alpha", PixelFormat.Rgba64, 4, 16),
        ("key", PixelFormat.Rgba32, 6, 8),
        ("key", PixelFormat.Rgba64, 6, 16),
        ("gray-key", PixelFormat.Rgba32, 3, 8),
        ("transparent-colors", PixelFormat.Rgba32, 6, 8),
        ("levels-1", PixelFormat.Gray8, 0, 1),
        ("levels-2", PixelFormat.Gray8, 0, 2),
        ("levels-4", PixelFormat.Gray8, 0, 4),
        ("levels-1", PixelFormat.Gray16, 0, 1),
        ("levels-4", PixelFormat.Gray16, 0, 4),
        ("levels-4", PixelFormat.Rgb24, 0, 4),
        ("levels-4", PixelFormat.Rgba64, 0, 4),
        ("colors-2", PixelFormat.Rgb24, 3, 1),
        ("colors-12", PixelFormat.Rgba32, 3, 4),
        ("colors-12", PixelFormat.Bgra32, 3, 4),
        ("colors-12", PixelFormat.Rgba64, 3, 4),
        ("colors-200", PixelFormat.Rgb24, 3, 8),
        ("colors-256", PixelFormat.Rgba32, 3, 8),
        ("colors-257", PixelFormat.Rgba32, 6, 8),
        ("colors-200", PixelFormat.Gray8, 0, 8),
    ];

    public static TheoryData<PixelFormat, PngFilter, bool> FilterCases()
    {
        var data = new TheoryData<PixelFormat, PngFilter, bool>();
        foreach (var format in AllFormats)
        {
            foreach (var filter in Enum.GetValues<PngFilter>())
            {
                data.Add(format, filter, false);
                data.Add(format, filter, true);
            }
        }

        return data;
    }

    public static TheoryData<PixelFormat, int, bool> EffortCases()
    {
        var data = new TheoryData<PixelFormat, int, bool>();
        foreach (var format in AllFormats)
        {
            for (var effort = 0; effort <= 8; effort++)
            {
                data.Add(format, effort, false);
                data.Add(format, effort, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FilterCases))]
    public void EveryStorageTypeAndFilterDecodesIndependently(PixelFormat format, PngFilter filter, bool interlaced)
    {
        using var image = CreateRandom(format, 13, 11, seed: (int)format * 31 + (int)filter);
        var encoder = new PngEncoder { Filter = filter, Interlaced = interlaced };
        var png = Encode(image, encoder);
        var reference = AssertDecodesIndependently(png, image, interlaced);
        var types = reference.GetFilterTypes();
        Assert.Equal(interlaced ? CountAdam7Scanlines(13, 11) : 11, types.Count);
        if (filter != PngFilter.Adaptive)
        {
            Assert.All(types, type => Assert.Equal((int)filter - 1, type));
        }

        AssertRoundTripsThroughLibraryDecoder(png, image);
    }

    [Theory]
    [MemberData(nameof(EffortCases))]
    public void EveryEffortDecodesIndependently(PixelFormat format, int effort, bool interlaced)
    {
        using var image = CreateRandom(format, 17, 9, seed: (int)format * 7 + effort);
        var png = Encode(image, new PngEncoder { Effort = effort, Interlaced = interlaced });
        AssertDecodesIndependently(png, image, interlaced);
        if (effort == 0)
        {
            // Stored deflate blocks: the zlib datastream is larger than the raw scanlines
            var reference = ReferencePng.Parse(png);
            Assert.True(reference.GetChunks("IDAT").Sum(chunk => chunk.Data.Length) > 9 * ((17 * PixelFormats.GetBytesPerPixel(format)) + 1));
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(5, 6)]
    [InlineData(7, 8)]
    [InlineData(8, 9)]
    [InlineData(9, 9)]
    public void EffortSelectsTheZlibLevel(int effort, int level) => Assert.Equal(level, PngZlib.GetLevel(effort));

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(2, ZLibCompressionStrategy.HuffmanOnly)]
    [InlineData(6, ZLibCompressionStrategy.HuffmanOnly)]
    [InlineData(6, ZLibCompressionStrategy.RunLengthEncoding)]
    [InlineData(9, ZLibCompressionStrategy.RunLengthEncoding)]
    [InlineData(7, ZLibCompressionStrategy.Filtered)]
    [InlineData(8, ZLibCompressionStrategy.Filtered)]
    public void ZlibDatastreamIsTheOneOfZLibStream(int level, ZLibCompressionStrategy strategy = ZLibCompressionStrategy.Default)
    {
        // The encoder writes the header and computes the Adler-32 trailer itself, around a raw deflate datastream
        var data = new byte[70_000];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = i < 20_000 ? (byte)((uint)i * 2654435761u >> 24) : (byte)(i % 251 / 3);
        }

        // zlib-ng's output depends on how the data is split into writes: both streams get the same writes
        Assert.Equal(CompressWithZLibStream(level, strategy, data), CompressWithPngZlib(level, strategy, data));

        // Like ZLibStream, a stream without data writes what zlib-ng gives for no data (nothing on .NET 10)
        Assert.Equal(CompressWithZLibStream(level, strategy, []), CompressWithPngZlib(level, strategy, []));

        static byte[] CompressWithZLibStream(int level, ZLibCompressionStrategy strategy, byte[] data)
        {
            using var output = new MemoryStream();
            using (var zlib = new ZLibStream(output, new ZLibCompressionOptions { CompressionLevel = level, CompressionStrategy = strategy }, leaveOpen: true))
            {
                WritePieces(zlib, data);
            }

            return output.ToArray();
        }

        static byte[] CompressWithPngZlib(int level, ZLibCompressionStrategy strategy, byte[] data)
        {
            using var output = new MemoryStream();
            using (var zlib = new PngZlibStream(output, level, leaveOpen: true, strategy))
            {
                WritePieces(zlib, data);
            }

            return output.ToArray();
        }

        static void WritePieces(Stream stream, byte[] data)
        {
            if (data.Length == 0)
                return;

            stream.Write(data.AsSpan(0, 1));
            stream.Write(data.AsSpan(1, 30_000));
            stream.Write(data.AsSpan(30_001));
        }
    }

    [Fact]
    public void FastestCompressionWritesDynamicHuffmanCodes()
    {
        // zlib level 1 writes fixed Huffman codes, which compress filtered photographs poorly: Fastest uses level 2
        const int Width = 256;
        const int Height = 64;
        var data = new byte[Width * Height * 3];
        var noise = new byte[data.Length];
        FillRandom(noise, seed: 42);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var offset = ((y * Width) + x) * 3;
                data[offset] = (byte)(x + (noise[offset] & 3));
                data[offset + 1] = (byte)((y * 4) + (noise[offset + 1] & 3));
                data[offset + 2] = (byte)((x + y) / 2);
            }
        }

        using var image = Image.ImportPixelBytes<Rgb24>(data, Width, Height);
        var png = Encode(image, new PngEncoder { Effort = 1, Filter = PngFilter.Sub }); // A fixed filter keeps the strategy of the level
        var reference = AssertDecodesIndependently(png, image, interlaced: false);
        var zlib = reference.GetChunks("IDAT").First().Data.Span;
        Assert.Equal(1, zlib[1] >> 6); // FLEVEL 1: zlib levels 2 to 5
        Assert.Equal(2, (zlib[2] >> 1) & 3); // BTYPE 2: dynamic Huffman codes
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24, 1, false)]
    [InlineData(PixelFormat.Rgb24, 5, false)]
    [InlineData(PixelFormat.Rgb24, 5, true)]
    [InlineData(PixelFormat.Rgb24, 8, false)]
    [InlineData(PixelFormat.Rgb24, 9, false)]
    [InlineData(PixelFormat.Rgb24, 9, true)]
    [InlineData(PixelFormat.Gray8, 5, false)]
    [InlineData(PixelFormat.Rgba32, 5, false)]
    [InlineData(PixelFormat.Rgba32, 9, false)]
    [InlineData(PixelFormat.Rgba64, 5, false)]
    [InlineData(PixelFormat.Rgba64, 9, true)]
    public void NoisyPhotographsAreSmallerThanWithASearchForMatches(PixelFormat format, int effort, bool interlaced)
    {
        using var image = CreatePhotograph(format, 320, 240, noise: 12);
        var png = Encode(image, new PngEncoder { Effort = effort, Interlaced = interlaced });
        var reference = AssertDecodesIndependently(png, image, interlaced);
        AssertRoundTripsThroughLibraryDecoder(png, image);

        // The same scanlines, compressed at the zlib level of the effort
        var datastream = reference.GetChunks("IDAT").SelectMany(chunk => chunk.Data.ToArray()).ToArray();
        using var scanlines = new MemoryStream();
        using (var inflater = new ZLibStream(new MemoryStream(datastream), CompressionMode.Decompress))
        {
            inflater.CopyTo(scanlines);
        }

        using var searched = new MemoryStream();
        using (var zlib = new ZLibStream(searched, new ZLibCompressionOptions { CompressionLevel = PngZlib.GetLevel(effort) }, leaveOpen: true))
        {
            zlib.Write(scanlines.ToArray());
        }

        Assert.True(datastream.Length < searched.Length, $"{datastream.Length} bytes instead of {searched.Length}");
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    public void DrawingsKeepTheSearchForMatches(PixelFormat format)
    {
        // Noise on a third of the image, and flat areas on the rest: the literals would be larger
        using var image = CreatePhotograph(format, 320, 240, noise: 12, noisyWidth: 100);
        var png = Encode(image, new PngEncoder());
        var reference = AssertDecodesIndependently(png, image, interlaced: false);
        Assert.Equal(2, reference.GetChunks("IDAT").First().Data.Span[1] >> 6); // FLEVEL 2: zlib level 6
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(12)]
    [InlineData(200)]
    public void HighestEffortIsNeverLargerForPhotographs(int noise)
    {
        using var image = CreatePhotograph(PixelFormat.Rgb24, 300, 200, noise);
        var smallest = Encode(image, new PngEncoder { Effort = 9 });
        AssertDecodesIndependently(smallest, image, interlaced: false);
        Assert.HasCountLessThanOrEqual(Encode(image, new PngEncoder()).Length, smallest);
        foreach (var filter in new[] { PngFilter.Sub, PngFilter.Average, PngFilter.Paeth })
        {
            Assert.HasCountLessThanOrEqual(Encode(image, new PngEncoder { Filter = filter }).Length, smallest);
        }
    }

    [Theory]
    [InlineData(30_000, 1)]
    [InlineData(20_000, 4)]
    [InlineData(1, 30_000)]
    [InlineData(3, 15_000)]
    public void StrategyIsChosenForEveryGeometry(int width, int height)
    {
        using var image = CreatePhotograph(PixelFormat.Rgb24, width, height, noise: 12);
        foreach (var interlaced in new[] { false, true })
        {
            AssertDecodesIndependently(Encode(image, new PngEncoder { Interlaced = interlaced }), image, interlaced);
        }
    }

    [Fact]
    public void RowEntropyMatchesItsDefinition()
    {
        foreach (var value in new[] { 1, 2, 3, 255, 4095, 4096, 4097, 123_456_789, int.MaxValue })
        {
            Assert.Equal(Math.Log2(value), PngRowEntropy.Log2(value) / 4096.0, tolerance: 0.001);
        }

        Assert.Equal(0, PngRowEntropy.Log2(0));
        foreach (var length in new[] { 0, 1, 3, 4, 7, 1000, 70_001 })
        {
            var data = new byte[length];
            FillRandom(data, seed: length);
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(data[i] * data[i] >> 10);
            }

            var counts = new int[256];
            foreach (var value in data)
            {
                counts[value]++;
            }

            var redundancy = counts.Where(count => count > 0).Sum(count => count * Math.Log2(count));
            Assert.Equal(redundancy, PngRowEntropy.GetRedundancy(data) / 4096.0, tolerance: 1 + (length * 0.001));
            Assert.Equal(PngRowEntropy.GetRedundancy(data), PngRowEntropy.GetRedundancy(counts));
            Assert.Equal(length == 0 ? 0 : (length * Math.Log2(length)) - redundancy, PngRowEntropy.GetBits(counts, length), tolerance: 2 + (length * 0.001));
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Gray16)]
    public void EveryAdam7GeometryIncludingEmptyPassesDecodesIndependently(PixelFormat format)
    {
        for (var width = 1; width <= 10; width++)
        {
            for (var height = 1; height <= 10; height++)
            {
                using var image = CreateRandom(format, width, height, seed: (width * 100) + height);
                var png = Encode(image, new PngEncoder { Interlaced = true, Filter = (PngFilter)((width + height) % 6) });
                var reference = AssertDecodesIndependently(png, image, interlaced: true);
                Assert.Equal(CountAdam7Scanlines(width, height), reference.GetFilterTypes().Count);
            }
        }
    }

    [Fact]
    public void SixteenBitOutputKeepsLowBitDifferences()
    {
        // Samples differ only in their low byte (an 8-bit bottleneck would merge them)
        using var color = new Image<Rgba64>(4, 1);
        color.Frames[0].ProcessPixelRows(pixels =>
        {
            var row = pixels.GetRowSpan(0);
            row[0] = new Rgba64(0x1200, 0x3401, 0x56FE, 0xFFFF);
            row[1] = new Rgba64(0x1201, 0x3400, 0x56FF, 0xFFFE);
            row[2] = new Rgba64(0x0001, 0x0002, 0x0003, 0x0004);
            row[3] = new Rgba64(0xFFFF, 0xFFFE, 0xFFFD, 0x8001);
        });

        var png = Encode(color, new PngEncoder());
        var reference = ReferencePng.Parse(png);
        Assert.Equal((byte)16, reference.BitDepth);
        Assert.Equal((byte)6, reference.ColorType);
        var pixels = reference.DecodePixels();
        Assert.Equal(0x3401, pixels.GetSample(0, 0, 1));
        Assert.Equal(0x56FF, pixels.GetSample(1, 0, 2));
        Assert.Equal(0xFFFE, pixels.GetSample(1, 0, 3));
        Assert.Equal(0x0004, pixels.GetSample(2, 0, 3));
        Assert.Equal(0x8001, pixels.GetSample(3, 0, 3));
        AssertDecodesIndependently(png, color, interlaced: false);

        using var gray = new Image<Gray16>(3, 1);
        gray.Frames[0].ProcessPixelRows(pixels =>
        {
            var row = pixels.GetRowSpan(0);
            row[0] = new Gray16(0x0100);
            row[1] = new Gray16(0x0101);
            row[2] = new Gray16(0x00FF);
        });

        png = Encode(gray, new PngEncoder { Interlaced = true });
        reference = ReferencePng.Parse(png);
        Assert.Equal((byte)16, reference.BitDepth);
        Assert.Equal((byte)0, reference.ColorType);
        Assert.Equal([0x0100, 0x0101, 0x00FF], Enumerable.Range(0, 3).Select(x => reference.DecodePixels().GetSample(x, 0, 0)));

        // Supplementary: the library decoder keeps all 16 bits too
        using var decoded = Image.Load<Gray16>(png);
        Assert.Equal(0x0101, decoded.Frames[0][1, 0].Value);
    }

    [Theory]
    [InlineData(PixelFormat.Gray8, 0, 8)]
    [InlineData(PixelFormat.Gray16, 0, 16)]
    [InlineData(PixelFormat.Rgb24, 2, 8)]
    [InlineData(PixelFormat.Rgba32, 6, 8)]
    [InlineData(PixelFormat.Bgra32, 6, 8)]
    [InlineData(PixelFormat.Rgba64, 6, 16)]
    public void ColorTypeAndBitDepthFollowThePixelFormat(PixelFormat format, byte colorType, byte bitDepth)
    {
        using var image = CreateRandom(format, 2, 2, seed: 1);
        var reference = ReferencePng.Parse(Encode(image, new PngEncoder()));
        Assert.Equal(colorType, reference.ColorType);
        Assert.Equal(bitDepth, reference.BitDepth);
        Assert.Equal((byte)0, reference.InterlaceMethod);
        Assert.Equal(["IHDR", "IDAT", "IEND"], reference.ChunkTypes);
    }

    public static TheoryData<PixelFormat, int, int, bool> IndexedCases()
    {
        // The number of colors and the smallest bit depth whose indexes address them
        (int Colors, int BitDepth)[] palettes = [(1, 1), (2, 1), (3, 2), (4, 2), (5, 4), (16, 4), (17, 8), (255, 8), (256, 8)];
        var data = new TheoryData<PixelFormat, int, int, bool>();
        foreach (var format in AllFormats)
        {
            foreach (var (colors, bitDepth) in palettes)
            {
                data.Add(format, colors, bitDepth, false);
                data.Add(format, colors, bitDepth, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(IndexedCases))]
    public void IndexedLayoutStoresTheColorsExactlyAtTheSmallestBitDepth(PixelFormat format, int colors, int bitDepth, bool interlaced)
    {
        // 19 columns: the last byte of the packed scanlines has unused bits at every bit depth below 8
        using var image = CreateWithColors(format, 19, 14, colors, seed: ((int)format * 1000) + colors);
        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, Interlaced = interlaced });
        var expectation = IndexedPngExpectation.Create(ImageSnapshots.CaptureFrame(image.Frames[0]));
        Assert.Equal(colors, expectation.ColorCount);
        var reference = AssertIndexedDecodesIndependently(png, image, expectation);
        Assert.Equal(bitDepth, reference.BitDepth);
        Assert.Equal(interlaced ? 1 : 0, reference.InterlaceMethod);

        // Differences between indexes say nothing about colors: the adaptive strategy never filters indexed rows
        Assert.All(reference.GetFilterTypes(), type => Assert.Equal(0, type));

        // Supplementary: the library identifies the layout and decodes the same pixels
        var info = Image.Identify(png);
        Assert.Equal(ImageColorModel.Indexed, info.ColorModel);
        Assert.Equal(bitDepth, info.BitsPerComponent);
        using var decoded = Image.Load<Rgba32>(png);
        var result = PixelBufferComparer.Compare(IndexedPngExpectation.ToRgba8(ImageSnapshots.CaptureFrame(image.Frames[0])), ImageSnapshots.CaptureFrame(decoded.Frames[0]), ComparisonPolicy.Exact, "library decoder round trip");
        Assert.True(result.IsMatch, result.Describe());
    }

    [Fact]
    public void IndexedScanlinesPackTheIndexesFromTheHighOrderBits()
    {
        var indexed = new PngEncoder { PixelLayout = PngPixelLayout.Indexed };

        // 1 bit: black is entry 0 and white entry 1; nine pixels need two bytes, the last seven bits are padding
        using (var image = Image.ImportPixelBytes<Gray8>([255, 0, 255, 255, 0, 0, 255, 0, 255], 9, 1))
        {
            var reference = ReferencePng.Parse(Encode(image, indexed));
            Assert.Equal((3, 1), (reference.ColorType, reference.BitDepth));
            Assert.Equal(["IHDR", "PLTE", "IDAT", "IEND"], reference.ChunkTypes);
            Assert.Equal([0, 0, 0, 255, 255, 255], reference.Palette.ToArray());
            Assert.Equal([0, 0b1011_0010, 0b1000_0000], InflateImageData(reference));
        }

        // 2 bits: the entries are sorted by alpha first, so the two that are not opaque come first and tRNS has two values
        using (var image = new Image<Rgba32>(3, 2))
        {
            var red = new Rgba32(255, 0, 0, 255);
            var blue = new Rgba32(0, 0, 255, 128);
            var clear = new Rgba32(0, 0, 0, 0);
            image.Frames[0].ProcessPixelRows(pixels =>
            {
                Rgba32[] first = [red, blue, clear];
                Rgba32[] second = [clear, clear, red];
                first.CopyTo(pixels.GetRowSpan(0));
                second.CopyTo(pixels.GetRowSpan(1));
            });

            var reference = ReferencePng.Parse(Encode(image, indexed));
            Assert.Equal((3, 2), (reference.ColorType, reference.BitDepth));
            Assert.Equal(["IHDR", "PLTE", "tRNS", "IDAT", "IEND"], reference.ChunkTypes);
            Assert.Equal([0, 0, 0, 0, 0, 255, 255, 0, 0], reference.Palette.ToArray());
            Assert.Equal([0, 128], reference.Transparency.ToArray());
            Assert.Equal([0, 0b10_01_00_00, 0, 0b00_00_10_00], InflateImageData(reference));
        }

        // 4 bits: five colors sorted by red, green, blue when their alpha is equal
        using (var image = Image.ImportPixelBytes<Rgb24>([50, 0, 0, 10, 0, 0, 40, 0, 0, 20, 9, 0, 20, 0, 7], 5, 1))
        {
            var reference = ReferencePng.Parse(Encode(image, indexed));
            Assert.Equal((3, 4), (reference.ColorType, reference.BitDepth));
            Assert.Equal([10, 0, 0, 20, 0, 7, 20, 9, 0, 40, 0, 0, 50, 0, 0], reference.Palette.ToArray());
            Assert.Equal([0, 0x40, 0x32, 0x10], InflateImageData(reference));
        }

        // 8 bits: one byte per index
        using (var image = Image.ImportPixelBytes<Gray8>([.. Enumerable.Range(0, 17).Select(i => (byte)(200 - (i * 10)))], 17, 1))
        {
            var reference = ReferencePng.Parse(Encode(image, indexed));
            Assert.Equal((3, 8), (reference.ColorType, reference.BitDepth));
            Assert.Equal([0, .. Enumerable.Range(0, 17).Select(i => (byte)(16 - i))], InflateImageData(reference));
        }

        // The default layout never writes a palette, however few colors the image has
        using (var image = new Image<Rgba32>(4, 4, new Rgba32(1, 2, 3, 255)))
        {
            var reference = ReferencePng.Parse(Encode(image, new PngEncoder()));
            Assert.Equal((6, 8), (reference.ColorType, reference.BitDepth));
            Assert.Equal(["IHDR", "IDAT", "IEND"], reference.ChunkTypes);
        }
    }

    public static TheoryData<PngFilter, int, bool> IndexedFilterCases()
    {
        var data = new TheoryData<PngFilter, int, bool>();
        foreach (var filter in Enum.GetValues<PngFilter>())
        {
            foreach (var colors in (int[])[2, 4, 16, 200])
            {
                data.Add(filter, colors, false);
                data.Add(filter, colors, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(IndexedFilterCases))]
    public void IndexedLayoutFiltersThePackedBytesWithAFixedFilter(PngFilter filter, int colors, bool interlaced)
    {
        using var image = CreateWithColors(PixelFormat.Rgba32, 21, 13, colors, seed: ((int)filter * 100) + colors);
        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, Filter = filter, Interlaced = interlaced });
        var reference = AssertIndexedDecodesIndependently(png, image, IndexedPngExpectation.Create(ImageSnapshots.CaptureFrame(image.Frames[0])));
        var types = reference.GetFilterTypes();
        Assert.Equal(interlaced ? CountAdam7Scanlines(21, 13) : 13, types.Count);
        var expectedType = filter == PngFilter.Adaptive ? 0 : (int)filter - 1;
        Assert.All(types, type => Assert.Equal(expectedType, type));
    }

    [Fact]
    public void IndexedLayoutEncodesEverySmallAdam7Geometry()
    {
        // Empty passes, one-pixel passes and every count of padding bits, at each bit depth
        foreach (var colors in (int[])[2, 3, 9, 20])
        {
            for (var width = 1; width <= 9; width++)
            {
                for (var height = 1; height <= 9; height++)
                {
                    using var image = CreateWithColors(PixelFormat.Rgba32, width, height, Math.Min(colors, width * height), seed: (colors * 100) + (width * 10) + height);
                    var expectation = IndexedPngExpectation.Create(ImageSnapshots.CaptureFrame(image.Frames[0]));
                    foreach (var interlaced in (bool[])[false, true])
                    {
                        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, Interlaced = interlaced });
                        var reference = AssertIndexedDecodesIndependently(png, image, expectation);
                        Assert.Equal(interlaced ? CountAdam7Scanlines(width, height) : height, reference.GetFilterTypes().Count);
                    }
                }
            }
        }
    }

    [Fact]
    public void IndexedLayoutNeverReducesColors()
    {
        // 256 colors fit; one more is rejected before the first byte, whatever distinguishes the colors
        using var fits = CreateWithColors(PixelFormat.Rgba32, 20, 13, colors: 256, seed: 1);
        Assert.Equal((byte)8, ReferencePng.Parse(Encode(fits, new PngEncoder { PixelLayout = PngPixelLayout.Indexed })).BitDepth);

        using var tooMany = CreateWithColors(PixelFormat.Rgba32, 20, 13, colors: 257, seed: 1);
        AssertRejected(tooMany, "Color reduction");

        // Fully transparent pixels keep their color, so 257 of them are 257 entries
        var hidden = new byte[257 * 4];
        for (var i = 0; i < 257; i++)
        {
            hidden[i * 4] = (byte)i;
            hidden[(i * 4) + 1] = (byte)(i >> 8);
        }

        using var transparent = Image.ImportPixelBytes<Rgba32>(hidden, 257, 1);
        AssertRejected(transparent, "Color reduction");

        // The same color at two alpha values is two entries
        using var alpha = Image.ImportPixelBytes<Rgba32>([9, 9, 9, 255, 9, 9, 9, 254], 2, 1);
        var reference = ReferencePng.Parse(Encode(alpha, new PngEncoder { PixelLayout = PngPixelLayout.Indexed }));
        Assert.Equal([9, 9, 9, 9, 9, 9], reference.Palette.ToArray());
        Assert.Equal([254], reference.Transparency.ToArray());
        Assert.Equal([0, 0b1000_0000], InflateImageData(reference));
    }

    [Fact]
    public void IndexedLayoutNeverReducesPrecision()
    {
        // A palette stores 8-bit samples: 16-bit samples are only accepted when they are multiples of 257
        using var color = new Image<Rgba64>(2, 1);
        color.Frames[0].ProcessPixelRows(pixels =>
        {
            pixels.GetRowSpan(0)[0] = new Rgba64(0x1212, 0x3434, 0x5656, 0xFFFF);
            pixels.GetRowSpan(0)[1] = new Rgba64(0x0000, 0xFFFF, 0x8080, 0x7F7F);
        });

        var reference = ReferencePng.Parse(Encode(color, new PngEncoder { PixelLayout = PngPixelLayout.Indexed }));
        Assert.Equal([0x00, 0xFF, 0x80, 0x12, 0x34, 0x56], reference.Palette.ToArray());
        Assert.Equal([0x7F], reference.Transparency.ToArray());

        foreach (var channel in Enumerable.Range(0, 4))
        {
            using var inexact = color.Clone();
            inexact.Frames[0].ProcessPixelRows(pixels =>
            {
                ref var pixel = ref pixels.GetRowSpan(0)[1];
                pixel = channel switch
                {
                    0 => pixel with { R = 0x0001 },
                    1 => pixel with { G = 0xFFFE },
                    2 => pixel with { B = 0x8081 },
                    _ => pixel with { A = 0x7F80 },
                };
            });

            AssertRejected(inexact, "Bit depth reduction");
        }

        using var gray = new Image<Gray16>(3, 1);
        gray.Frames[0].ProcessPixelRows(pixels =>
        {
            pixels.GetRowSpan(0)[0] = new Gray16(0x0101);
            pixels.GetRowSpan(0)[1] = new Gray16(0xFFFF);
            pixels.GetRowSpan(0)[2] = new Gray16(0x0100);
        });

        AssertRejected(gray, "Bit depth reduction");
        gray.Frames[0].ProcessPixelRows(pixels => pixels.GetRowSpan(0)[2] = new Gray16(0x0000));
        Assert.Equal([0, 0, 0, 1, 1, 1, 255, 255, 255], ReferencePng.Parse(Encode(gray, new PngEncoder { PixelLayout = PngPixelLayout.Indexed })).Palette.ToArray());
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32, false)]
    [InlineData(PixelFormat.Rgb24, false)]
    [InlineData(PixelFormat.Gray8, false)]
    [InlineData(PixelFormat.Rgba64, false)]
    [InlineData(PixelFormat.Gray16, false)]
    [InlineData(PixelFormat.Rgba32, true)]
    public void IndexedColorReductionStoresImagesThatFitExactly(PixelFormat format, bool minimumSize)
    {
        // An image whose colors fit is written as without AllowColorReduction, transparent colors included
        using var image = CreateWithColors(format, 20, 13, colors: 200, seed: 3);
        var effort = minimumSize ? 9 : 5;
        var exact = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, Effort = effort });
        var reduced = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, Effort = effort, AllowColorReduction = true, Quantization = new QuantizeOptions { Dithering = DitheringMode.Bayer4x4 } });

        Assert.Equal(exact, reduced);
    }

    [Theory]
    [InlineData(256, DitheringMode.None, false, 8)]
    [InlineData(16, DitheringMode.FloydSteinberg, false, 4)]
    [InlineData(16, DitheringMode.FloydSteinberg, true, 4)]
    [InlineData(4, DitheringMode.Bayer8x8, false, 2)]
    public void IndexedColorReductionWritesTheImageThatQuantizeGives(int maxColors, DitheringMode dithering, bool interlaced, int bitDepth)
    {
        using var image = CreateWithColors(PixelFormat.Rgba32, 40, 30, colors: 1000, seed: 5);
        var quantization = new QuantizeOptions { MaxColors = maxColors, Dithering = dithering };
        AssertRejected(image, "Color reduction");

        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, AllowColorReduction = true, Quantization = quantization, Interlaced = interlaced });

        // The same file as the exact layout of the image reduced first; the image itself is unchanged
        using var quantized = image.Clone();
        quantized.Quantize(quantization, TestContext.Current.CancellationToken);
        Assert.Equal(Encode(quantized, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, Interlaced = interlaced }), png);
        Assert.NotEqual(ImageSnapshots.CaptureFrame(quantized.Frames[0]).Span.ToArray(), ImageSnapshots.CaptureFrame(image.Frames[0]).Span.ToArray());
        var reference = AssertIndexedDecodesIndependently(png, quantized, IndexedPngExpectation.Create(ImageSnapshots.CaptureFrame(quantized.Frames[0])));
        Assert.Equal(bitDepth, reference.BitDepth);
        Assert.InRange(reference.Palette.Length / 3, 2, maxColors);
    }

    [Theory]
    [InlineData(100, 16, 5, 4)]
    [InlineData(100, 16, 9, 8)]
    [InlineData(256, 255, 5, 8)]
    [InlineData(17, 16, 5, 4)]
    [InlineData(16, 16, 5, 4)]
    [InlineData(5, 2, 5, 1)]
    public void IndexedColorReductionObeysMaxColorsWhenTheColorsFitAPalette(int colors, int maxColors, int effort, int bitDepth)
    {
        using var image = CreateWithColors(PixelFormat.Rgba32, 40, 30, colors, seed: colors);
        var quantization = new QuantizeOptions { MaxColors = maxColors };
        var encoder = new PngEncoder { PixelLayout = PngPixelLayout.Indexed, AllowColorReduction = true, Effort = effort, Quantization = quantization };
        var png = Encode(image, encoder);
        var reference = ReferencePng.Parse(png);
        Assert.Equal((byte)bitDepth, reference.BitDepth); // the effort 9 keeps the 8-bit indexes when they compress better
        Assert.InRange(reference.Palette.Length / 3, 2, maxColors);

        using var expected = image.Clone();
        if (colors > maxColors)
        {
            expected.Quantize(quantization);
        }

        using var decoded = Image.Load<Rgba32>(png);
        Assert.Equal(ImageSnapshots.CaptureFrame(expected.Frames[0]).ToArray(), ImageSnapshots.CaptureFrame(decoded.Frames[0]).ToArray());

        // A sequential writer chooses the palette from its first image
        using var stream = new MemoryStream();
        using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(40, 30) { Encoder = encoder, ExpectedFrameCount = 1 }))
        {
            writer.WriteFrame(((Image<Rgba32>)image).Frames[0]);
            writer.Complete();
        }

        Assert.InRange(ReferencePng.Parse(stream.ToArray()).Palette.Length / 3, 2, maxColors);
    }

    [Theory]
    [InlineData(16, 16)]
    [InlineData(17, 17)]
    [InlineData(256, 17)]
    public void OptimizedAnimationsObeyMaxColors(int maxColors, int paletteColors)
    {
        // The frames differ in one pixel: the transparent entry that their unchanged pixels could use counts as a color
        using var image = CreateWithColors<Rgb24>(40, 30, colors: 16, seed: 3);
        var palette = Enumerable.Range(0, 16).Select(x => image.Frames[0][x, 0]).ToArray();
        for (var i = 1; i < 4; i++)
        {
            image.InsertFrame(i, image.Frames[0])[i * 10, i * 9] = palette[i];
        }

        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, AllowColorReduction = true, Effort = 9, Quantization = new QuantizeOptions { MaxColors = maxColors } });
        Assert.Equal(paletteColors, ReferencePng.Parse(png).Palette.Length / 3);
        using var decoded = Image.Load<Rgb24>(png);
        Assert.Equal(4, decoded.Frames.Count);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(ImageSnapshots.CaptureFrame(image.Frames[i]).ToArray(), ImageSnapshots.CaptureFrame(decoded.Frames[i]).ToArray());
        }
    }

    [Fact]
    public void IndexedColorReductionRoundsSixteenBitSamples()
    {
        using var image = new Image<Rgba64>(2, 1);
        image.Frames[0].ProcessPixelRows(pixels =>
        {
            pixels.GetRowSpan(0)[0] = new Rgba64(0x1213, 0x3434, 0x5656, 0xFFFF);
            pixels.GetRowSpan(0)[1] = new Rgba64(0x0001, 0xFFFE, 0x8080, 0x7F80);
        });
        AssertRejected(image, "Bit depth reduction");

        var reference = ReferencePng.Parse(Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, AllowColorReduction = true }));

        Assert.Equal([0x00, 0xFF, 0x80, 0x12, 0x34, 0x56], reference.Palette.ToArray());
        Assert.Equal([0x7F], reference.Transparency.ToArray());
    }

    [Fact]
    public void IndexedColorReductionUsesTheFixedPalette()
    {
        var palette = new ImagePalette([new Rgba32(0, 0, 0), new Rgba32(255, 255, 255), new Rgba32(200, 30, 30), new Rgba32(0, 0, 255, 128), default]);
        using var image = CreateWithColors(PixelFormat.Rgba32, 40, 30, colors: 500, seed: 9);
        var encoder = new PngEncoder { PixelLayout = PngPixelLayout.Indexed, AllowColorReduction = true, Quantization = new QuantizeOptions { Palette = palette, Dithering = DitheringMode.Atkinson } };

        using var decoded = Image.Load<Rgba32>(Encode(image, encoder));

        var colors = palette.Colors.ToArray();
        decoded.Frames[0].ProcessPixelRows(pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                foreach (var pixel in pixels.GetRowSpan(y))
                {
                    Assert.Contains(pixel, colors);
                }
            }
        });

        // Without AllowColorReduction the fixed palette is not used: the layout stays exact
        AssertRejected(image, "Color reduction");
    }

    [Fact]
    public void IndexedColorReductionKeepsOpaquePixelsOpaque()
    {
        // Opaque pixels and translucent ones, more colors than the palette holds
        using var image = new Image<Rgba32>(64, 32);
        image.Frames[0].ProcessPixelRows(pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                var row = pixels.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = new Rgba32((byte)(x * 4), (byte)(y * 8), 90, y < 16 ? (byte)255 : (byte)(x * 4));
                }
            }
        });

        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, AllowColorReduction = true, Effort = 9, Quantization = new QuantizeOptions { MaxColors = 64 } });

        Assert.Contains("tRNS", ReferencePng.Parse(png).ChunkTypes);
        using var decoded = Image.Load<Rgba32>(png);
        decoded.Frames[0].ProcessPixelRows(pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                var row = pixels.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    // Translucent pixels may get an opaque entry, never the other way around
                    if (y < 16)
                    {
                        Assert.Equal(byte.MaxValue, row[x].A);
                    }
                    else if (x == 0)
                    {
                        Assert.Equal(0, row[x].A);
                    }
                    else
                    {
                        Assert.InRange(row[x].A, (x * 4) - 40, (x * 4) + 40);
                    }
                }
            }
        });
    }

    [Fact]
    public void IndexedColorReductionWritesAPaletteForAPhotograph()
    {
        // A photograph-like gradient with 65,536 colors, too many for a palette
        using var photo = new Image<Rgba32>(256, 256);
        photo.Frames[0].ProcessPixelRows(pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                var row = pixels.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = new Rgba32((byte)x, (byte)y, (byte)(255 - x));
                }
            }
        });

        // An 8-bit palette PNG of at most 64 colors, dithered; without AllowColorReduction the save would fail
        using var stream = new MemoryStream();
        photo.Save(stream, new PngEncoder
        {
            PixelLayout = PngPixelLayout.Indexed,
            AllowColorReduction = true,
            Quantization = new QuantizeOptions { MaxColors = 64, Dithering = DitheringMode.Atkinson },
        });

        stream.Position = 0;
        Assert.Equal(ImageColorModel.Indexed, Image.Identify(stream).ColorModel);
    }

    [Fact]
    public void ARejectedIndexedFrameKeepsTheWriterUsableAndLeavesNoColorInThePalette()
    {
        using var tooMany = CreateWithColors<Rgba32>(20, 13, colors: 257, seed: 3);
        using var image = CreateWithColors<Rgba32>(20, 13, colors: 3, seed: 4);
        using var stream = new TestOutputStream();
        using var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(20, 13) { Encoder = new PngEncoder { PixelLayout = PngPixelLayout.Indexed }, ExpectedFrameCount = 1 });
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => writer.WriteFrame(tooMany.Frames[0]));
        Assert.Equal("Color reduction", exception.Feature);
        Assert.Equal(0, stream.BytesWritten);
        Assert.Equal(0, writer.FramesWritten);

        writer.WriteFrame(image.Frames[0]);
        writer.Complete();

        // The 256 colors collected from the rejected frame are gone: the palette is the one of the written frame
        var reference = AssertIndexedDecodesIndependently(stream.ToArray(), image, IndexedPngExpectation.Create(ImageSnapshots.CaptureFrame(image.Frames[0])));
        Assert.Equal((byte)2, reference.BitDepth);
    }

    [Fact]
    public void IndexedLayoutWritesThePaletteAfterTheMetadata()
    {
        // iCCP must precede PLTE, and PLTE and tRNS the image data
        using var image = CreateWithColors(PixelFormat.Rgba32, 6, 5, colors: 7, seed: 9);
        image.Metadata.IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB ")));
        image.Metadata.Resolution = new ImageResolution(300, 72);
        image.Metadata.Orientation = ExifOrientation.RightTop;
        image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "Indexed"));
        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed });
        var expectation = IndexedPngExpectation.Create(ImageSnapshots.CaptureFrame(image.Frames[0]));
        Assert.False(expectation.Transparency.IsEmpty);
        var reference = ReferencePng.Parse(png);
        Assert.Equal(["IHDR", "iCCP", "pHYs", "eXIf", "tEXt", "PLTE", "tRNS", "IDAT", "IEND"], reference.ChunkTypes);
        Assert.Equal(image.Metadata.IccProfile.Data.ToArray(), EncodedFieldInspector.Inspect("png", png).Icc!.Value.ToArray());
    }

    [Fact]
    public void UnknownAncillaryChunksAreReadWithTheirPosition()
    {
        var palette = new byte[] { 255, 0, 0, 0, 0, 255 };
        var data = new SyntheticImages.PngBuilder().Header(2, 2)
            .Chunk("prVw", [1, 2])
            .Chunk("gAMA", [0, 0, 0xB1, 0x8F])
            .Chunk("PLTE", palette)
            .Chunk("abCd", [3])
            .Chunk("pHYs", [0, 0, 0, 1, 0, 0, 0, 1, 0])
            .Chunk("pHYs", [0, 0, 0, 2, 0, 0, 0, 2, 0])
            .Chunk("xxxx", [9])
            .ImageData(2, 2)
            .Chunk("tIME", [7, 234, 1, 2, 3, 4, 5])
            .End().ToArray();
        PngChunk[] expected =
        [
            new("prVw", new MetadataBlob([1, 2]), PngChunkPosition.BeforePalette),
            new("gAMA", new MetadataBlob([0, 0, 0xB1, 0x8F]), PngChunkPosition.BeforePalette),
            new("abCd", new MetadataBlob([3]), PngChunkPosition.BeforeImageData),
            new("tIME", new MetadataBlob([7, 234, 1, 2, 3, 4, 5]), PngChunkPosition.AfterImageData),
        ];

        // Without palette, the chunks before the image data are read as such
        var withoutPalette = new SyntheticImages.PngBuilder().Header(2, 2).Chunk("prVw", [1, 2]).ImageData(2, 2).End().ToArray();
        Assert.Equal([new PngChunk("prVw", new MetadataBlob([1, 2]))], Image.Identify(withoutPalette).Metadata.PngChunks);

        // A duplicate pHYs is skipped as before, and a chunk with the reserved bit set does not conform: neither is kept
        using var image = Image.Load<Rgba32>(data);
        Assert.Equal(expected, image.Metadata.PngChunks);
        Assert.Equal(expected, Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }).Metadata.PngChunks);
        Assert.Equal(expected[..3], Image.Identify(data).Metadata.PngChunks);
        Assert.True(expected[0].IsSafeToCopy);
        Assert.True(expected[0].IsPrivate);
        Assert.False(expected[1].IsSafeToCopy);
        Assert.False(expected[1].IsPrivate);

        // The chunks are buffered metadata
        var limits = new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxMetadataBytes = 6 } } };
        Assert.Equal(ImageResourceLimitKind.MetadataBytes, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, limits)).Kind);
    }

    [Theory]
    [InlineData(5, PngPixelLayout.Auto)]
    [InlineData(5, PngPixelLayout.Indexed)]
    [InlineData(9, PngPixelLayout.Indexed)]
    public void SafeToCopyChunksAreWrittenAtTheirPosition(int effort, PngPixelLayout layout)
    {
        using var image = CreateWithColors(PixelFormat.Rgba32, 6, 5, colors: 7, seed: 9);
        image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "Chunks"));
        image.Metadata.PngChunks.Add(new PngChunk("prVw", new MetadataBlob([1, 2]), PngChunkPosition.BeforePalette));
        image.Metadata.PngChunks.Add(new PngChunk("gAMA", new MetadataBlob([0, 0, 0xB1, 0x8F]), PngChunkPosition.BeforePalette));
        image.Metadata.PngChunks.Add(new PngChunk("abCd", new MetadataBlob([3])));
        image.Metadata.PngChunks.Add(new PngChunk("loGo", new MetadataBlob([4, 5]), PngChunkPosition.AfterImageData));
        image.Metadata.PngChunks.Add(new PngChunk("tIME", new MetadataBlob([7, 234, 1, 2, 3, 4, 5]), PngChunkPosition.AfterImageData));

        // The chunks that depend on the image data are not copied unless the caller says they still describe it
        var png = Encode(image, new PngEncoder { Effort = effort, PixelLayout = layout });
        string[] palette = layout == PngPixelLayout.Indexed ? ["PLTE", "tRNS"] : [];
        Assert.Equal(["IHDR", "tEXt", "prVw", .. palette, "abCd", "IDAT", "loGo", "IEND"], ReferencePng.Parse(png).ChunkTypes.Distinct());
        using (var decoded = Image.Load(png))
        {
            Assert.Equal([Read(image.Metadata.PngChunks[0]), image.Metadata.PngChunks[2], image.Metadata.PngChunks[3]], decoded.Metadata.PngChunks);
        }

        png = Encode(image, new PngEncoder { Effort = effort, PixelLayout = layout, WriteUnsafeToCopyChunks = true });
        Assert.Equal(["IHDR", "tEXt", "prVw", "gAMA", .. palette, "abCd", "IDAT", "loGo", "tIME", "IEND"], ReferencePng.Parse(png).ChunkTypes.Distinct());
        using (var decoded = Image.Load(png))
        {
            Assert.Equal(image.Metadata.PngChunks.Select(Read), decoded.Metadata.PngChunks);
        }

        // Strip writes none, and the other formats have no raw chunks
        Assert.DoesNotContain("abCd", ReferencePng.Parse(Encode(image, new PngEncoder { MetadataHandling = MetadataHandling.Strip })).ChunkTypes);
        image.Metadata.TextEntries.Clear();
        using var stream = new MemoryStream();
        image.Save(stream, new WebPEncoder());

        // A file without palette has nothing to place a chunk before: its chunks are read before the image data
        PngChunk Read(PngChunk chunk) => layout == PngPixelLayout.Indexed || chunk.Position != PngChunkPosition.BeforePalette ? chunk : new PngChunk(chunk.Type, chunk.Data, PngChunkPosition.BeforeImageData);
    }

    [Fact]
    public void ChunksAfterTheImageDataFollowTheLastFrameOfAnAnimation()
    {
        using var image = CreateWithColors(PixelFormat.Rgba32, 4, 3, colors: 5, seed: 2);
        image.AppendFrame();
        image.Metadata.PngChunks.Add(new PngChunk("abCd", new MetadataBlob([1])));
        image.Metadata.PngChunks.Add(new PngChunk("loGo", new MetadataBlob([2]), PngChunkPosition.AfterImageData));
        var png = Encode(image, new PngEncoder());
        var types = ReferencePng.Parse(png).ChunkTypes;
        Assert.Equal(["IHDR", "acTL", "abCd", "fcTL", "IDAT", "fcTL", "fdAT", "loGo", "IEND"], types);
        using var decoded = Image.Load(png);
        Assert.Equal(image.Metadata.PngChunks, decoded.Metadata.PngChunks);
    }

    [Fact]
    public void PrivateChunksAreReadBackWithTheirPosition()
    {
        using var image = new Image<Rgba32>(4, 4);

        // A private chunk of an application (lowercase second letter) that is safe to copy (lowercase fourth letter): the
        // PNG encoder writes it before the image data, and the decoder reads it back with its position
        image.Metadata.PngChunks.Add(new PngChunk("myAp", new MetadataBlob("settings"u8)));
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder());

        using var loaded = Image.Load(stream.ToArray());
        var chunk = Assert.Single(loaded.Metadata.PngChunks);
        Assert.Equal("myAp", chunk.Type);
        Assert.True(chunk.IsSafeToCopy);
        Assert.Equal(PngChunkPosition.BeforeImageData, chunk.Position);
    }

    [Fact]
    public void ChunkTypesAreValidated()
    {
        var data = new MetadataBlob([]);
        Assert.Throws<ArgumentException>(() => new PngChunk("abc", data));
        Assert.Throws<ArgumentException>(() => new PngChunk("ab1d", data));
        Assert.Throws<ArgumentException>(() => new PngChunk("Abcd", data));
        Assert.Throws<ArgumentException>(() => new PngChunk("abcd", data));
        Assert.Throws<ArgumentException>(() => new PngChunk("iCCP", data));
        Assert.Throws<ArgumentException>(() => new PngChunk("tEXt", data));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PngChunk("abCd", data, (PngChunkPosition)3));
        Assert.Throws<ArgumentNullException>(() => new PngChunk(null!, data));
        Assert.Throws<ArgumentNullException>(() => new PngChunk("abCd", null!));

        var metadata = new ImageMetadata();
        metadata.PngChunks.Add(new PngChunk("abCd", data));
        Assert.Throws<ArgumentNullException>(() => metadata.PngChunks.Add(null!));
        Assert.Equal(metadata.PngChunks, metadata.Clone().PngChunks);
    }

    [Fact]
    public void ColorDescriptionsAndLightLevelsAreWrittenWithoutProfile()
    {
        // cICP takes precedence over iCCP: it is written when no profile is, with matrix 0 and full range (the samples are
        // RGB and full range, whatever the file they came from), then mDCV (which needs it) and cLLI (0.0001 cd/m2)
        using var image = CreateWithColors(PixelFormat.Rgba64, 3, 2, colors: 4, seed: 5);
        image.Metadata.Cicp = new CicpColorDescription(9, 16, 9, fullRange: false);
        image.Metadata.MasteringDisplay = new MasteringDisplayColorVolume(35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450, 10_000_000, 50);
        image.Metadata.ContentLightLevel = new ContentLightLevel(1000, 400);
        var png = Encode(image, new PngEncoder());
        var reference = ReferencePng.Parse(png);
        Assert.Equal(["IHDR", "cICP", "mDCV", "cLLI", "IDAT", "IEND"], reference.ChunkTypes);
        Assert.Equal([9, 16, 0, 1], reference.GetChunks("cICP").Single().Data.ToArray());
        Assert.Equal([0x8A, 0x48, 0x39, 0x08, 0x21, 0x34, 0x9B, 0xAA, 0x19, 0x96, 0x08, 0xFC, 0x3D, 0x13, 0x40, 0x42, 0x00, 0x98, 0x96, 0x80, 0x00, 0x00, 0x00, 0x32], reference.GetChunks("mDCV").Single().Data.ToArray());
        Assert.Equal([0x00, 0x98, 0x96, 0x80, 0x00, 0x3D, 0x09, 0x00], reference.GetChunks("cLLI").Single().Data.ToArray());
        using (var reloaded = Image.Load(png))
        {
            Assert.Equal(new CicpColorDescription(9, 16, 0, fullRange: true), reloaded.Metadata.Cicp);
            Assert.Equal(image.Metadata.MasteringDisplay, reloaded.Metadata.MasteringDisplay);
            Assert.Equal(image.Metadata.ContentLightLevel, reloaded.Metadata.ContentLightLevel);
        }

        // With a profile, the profile describes the colors: no cICP chunk, so no mDCV chunk
        image.Metadata.IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB ")));
        Assert.Equal("Metadata: mastering display color volume", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new PngEncoder())).Feature);
        var discarded = Encode(image, new PngEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
        Assert.Equal(["IHDR", "cLLI", "iCCP", "IDAT", "IEND"], ReferencePng.Parse(discarded).ChunkTypes);
    }

    [Fact]
    public void IndexedLayoutLabelsItsRgbPaletteWhateverThePixelFormat()
    {
        // A palette holds RGB colors: a grayscale profile cannot describe an indexed file, an RGB profile can
        var gray = new IccProfile(new MetadataBlob(IccTestBlobs.Create("GRAY")));
        var rgb = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB ")));
        var indexed = new PngEncoder { PixelLayout = PngPixelLayout.Indexed };
        using var image = CreateWithColors(PixelFormat.Gray8, 5, 4, colors: 6, seed: 2);
        image.Metadata.IccProfile = rgb;
        Assert.Equal(rgb.Data.ToArray(), EncodedFieldInspector.Inspect("png", Encode(image, indexed)).Icc!.Value.ToArray());

        image.Metadata.IccProfile = gray;
        using var stream = new TestOutputStream();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, indexed));
        Assert.StartsWith("Metadata: ICC color profile", exception.Feature);
        Assert.Equal(0, stream.BytesWritten);

        var discarded = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Indexed, MetadataHandling = MetadataHandling.DiscardUnsupported });
        Assert.Null(EncodedFieldInspector.Inspect("png", discarded).Icc);
        Assert.Equal(["IHDR", "PLTE", "IDAT", "IEND"], ReferencePng.Parse(discarded).ChunkTypes);
    }

    [Fact]
    public void IndexedLayoutStreamsLargeImagesWithBoundedMemory()
    {
        // The palette pass and the image data read the frame row by row: no index plane, whatever the image size
        const int SourceWidth = 1500;
        const int SourceHeight = 1100;
        using var image = CreateWithColors<Rgba32>(SourceWidth, SourceHeight, colors: 200, seed: 6);
        using var stream = new TestOutputStream();
        var options = new ImageWriterOptions(SourceWidth, SourceHeight) { Encoder = new PngEncoder { PixelLayout = PngPixelLayout.Indexed, Effort = 0, Interlaced = true }, ExpectedFrameCount = 1 };
        long peak;
        using (var writer = Image.CreateWriter<Rgba32>(stream, options))
        {
            writer.WriteFrame(image.Frames[0]);
            writer.Complete();
            peak = writer.Core.Scope.GetDiagnostics().PeakLiveBytes;
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
        }

        Assert.True(peak < (long)SourceWidth * SourceHeight / 4, $"Peak writer memory {peak} bytes for {SourceWidth * SourceHeight} pixels.");
        var png = stream.ToArray();
        var chunks = ReferencePng.Parse(png).GetChunks("IDAT").ToList();
        Assert.HasCountGreaterThan(40, chunks);
        AssertIndexedDecodesIndependently(png, image, IndexedPngExpectation.Create(ImageSnapshots.CaptureFrame(image.Frames[0])));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ExactPaletteCollectorKeepsTheSetOfKeysAndSortsThemOnce()
    {
        // The working memory is one small rental charged to the scope, whatever is collected
        var scope = new AllocationScope(new ImageResourceLimits());
        using var palette = new ExactPaletteCollector(scope);
        Assert.InRange(scope.LiveBytes, 3072, 4096);
        Assert.Equal(1, scope.GetDiagnostics().TotalAllocations);

        // Keys that collide in every hash that looks at a few bits only, added several times in a scattered order
        var random = new Random(4);
        var keys = Enumerable.Range(0, ExactPaletteCollector.MaxColors).Select(i => (uint)(i << 24) | (uint)random.Next(4)).Distinct().ToArray();
        Assert.HasCount(ExactPaletteCollector.MaxColors, keys);
        var shuffled = keys.OrderBy(_ => random.Next()).ToArray();
        foreach (var key in shuffled.Concat(shuffled))
        {
            Assert.True(palette.TryAdd(key));
        }

        Assert.Equal(shuffled, palette.Colors.ToArray());
        Assert.True(palette.TryAdd(shuffled[17])); // a known key is accepted when the set is full
        Assert.False(palette.TryAdd(0x1234_5678));
        Assert.False(palette.TryGetIndex(0x1234_5678, out _));
        Assert.Equal(ExactPaletteCollector.MaxColors, palette.Count);

        // A rollback forgets exactly the keys added since the mark
        palette.Rollback(100);
        Assert.Equal(shuffled[..100], palette.Colors.ToArray());
        Assert.All(shuffled[100..], key => Assert.False(palette.TryGetIndex(key, out _)));
        Assert.True(palette.TryAdd(0x1234_5678));
        Assert.True(palette.TryGetIndex(0x1234_5678, out var index));
        Assert.Equal(100, index);
        palette.Rollback(100);
        Assert.Throws<ArgumentOutOfRangeException>(() => palette.Rollback(101));

        // Freezing sorts the keys: the index of a key is its rank
        palette.Freeze();
        Assert.True(palette.IsFrozen);
        var sorted = shuffled[..100].Order().ToArray();
        Assert.Equal(sorted, palette.Colors.ToArray());
        for (var i = 0; i < sorted.Length; i++)
        {
            Assert.True(palette.TryGetIndex(sorted[i], out index));
            Assert.Equal(i, index);
        }

        Assert.Throws<InvalidOperationException>(() => palette.TryAdd(1));
        palette.Rollback(100); // nothing to remove
        Assert.Throws<InvalidOperationException>(() => palette.Rollback(99));

        palette.Dispose();
        Assert.Equal(0, scope.LiveBytes);
        Assert.Throws<ObjectDisposedException>(() => { _ = palette.TryGetIndex(1, out _); });
    }

    [Fact]
    public void BgraPixelsAreWrittenInRgbaOrder()
    {
        using var image = new Image<Bgra32>(1, 1, new Bgra32(10, 20, 30, 40));
        var pixels = ReferencePng.Parse(Encode(image, new PngEncoder())).DecodePixels();
        Assert.Equal([10, 20, 30, 40], Enumerable.Range(0, 4).Select(channel => pixels.GetSample(0, 0, channel)));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void AdaptiveFilteringPicksTheSmallestSumOfAbsoluteDifferences()
    {
        // Identical rows favor Up, horizontal ramps with large row offsets favor Sub
        const int SourceWidth = 32;
        const int SourceHeight = 12;
        var random = new Random(5);
        var noise = new byte[SourceWidth];
        random.NextBytes(noise);
        var data = new byte[SourceWidth * SourceHeight];
        for (var y = 0; y < SourceHeight; y++)
        {
            for (var x = 0; x < SourceWidth; x++)
            {
                data[(y * SourceWidth) + x] = y < SourceHeight / 2 ? noise[x] : (byte)((y * 100) + x);
            }
        }

        using var image = Image.ImportPixelBytes<Gray8>(data, SourceWidth, SourceHeight);
        var types = ReferencePng.Parse(Encode(image, new PngEncoder())).GetFilterTypes();
        var previous = new byte[SourceWidth];
        for (var y = 0; y < SourceHeight; y++)
        {
            var row = data.AsSpan(y * SourceWidth, SourceWidth).ToArray();
            Assert.Equal(SelectAdaptiveFilter(row, previous, bytesPerPixel: 1), types[y]);
            previous = row;
        }

        Assert.Contains((byte)2, types);
        Assert.Contains((byte)1, types);
    }

    [Theory]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Rgba64)]
    public void AdaptiveFilteringOfRepeatedRowsPicksTheLowestFilterThatGivesZeros(PixelFormat format)
    {
        // Rows of zeros (first and later ones), rows equal to the previous one, a row of zeros but its last byte, and one
        // that starts with a pixel of zeros. The noise keeps the layout of the pixels in the file the one of the format.
        const int Columns = 21;
        int[] kinds = [0, 0, 1, 1, 1, 0, 0, 2, 2, 0, 3, 3, 1, 1];
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        var random = new byte[Columns * bytesPerPixel];
        FillRandom(random, seed: 11);
        var rows = kinds.Select(kind =>
        {
            var row = new byte[Columns * bytesPerPixel];
            if (kind is 1 or 3)
            {
                random.CopyTo(row, 0);
            }

            if (kind is 2)
            {
                row[^1] = 1;
            }

            if (kind is 3)
            {
                row.AsSpan(0, bytesPerPixel).Clear();
            }

            return row;
        }).ToArray();

        byte[] data = [.. rows.SelectMany(row => row)];
        using var image = format switch
        {
            PixelFormat.Gray8 => (Image)Image.ImportPixelBytes<Gray8>(data, Columns, rows.Length),
            PixelFormat.Rgb24 => Image.ImportPixelBytes<Rgb24>(data, Columns, rows.Length),
            _ => Image.ImportPixelBytes<Rgba64>(data, Columns, rows.Length),
        };
        var png = Encode(image, new PngEncoder());
        var reference = AssertDecodesIndependently(png, image, interlaced: false);

        // The rows as the file has them: big-endian samples
        var inflated = InflateImageData(reference);
        Assert.HasCount(rows.Length * ((Columns * bytesPerPixel) + 1), inflated);
        var types = reference.GetFilterTypes();
        var previous = new byte[Columns * bytesPerPixel];
        for (var y = 0; y < rows.Length; y++)
        {
            var row = rows[y];
            if (format is PixelFormat.Rgba64)
            {
                for (var i = 0; i < row.Length; i += 2)
                {
                    (row[i], row[i + 1]) = (row[i + 1], row[i]);
                }
            }

            Assert.Equal(SelectAdaptiveFilter(row, previous, bytesPerPixel), types[y]);
            if (row.AsSpan().SequenceEqual(previous))
            {
                Assert.Equal(row.AsSpan().ContainsAnyExcept((byte)0) ? 2 : 0, types[y]);
                Assert.False(inflated.AsSpan((y * (row.Length + 1)) + 1, row.Length).ContainsAnyExcept((byte)0));
            }

            previous = row;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargeImagesAreStreamedInBoundedChunksWithoutBufferingTheImage(bool asynchronous)
    {
        // 1.6 MB of incompressible 16-bit samples, stored without compression: many IDAT chunks and many writes
        const int SourceWidth = 512;
        const int SourceHeight = 400;
        using var image = CreateRandom<Rgba64>(SourceWidth, SourceHeight, seed: 3);
        using var stream = new TestOutputStream { ForbidSynchronousWrites = asynchronous, ForbidAsynchronousWrites = !asynchronous };
        var options = new ImageWriterOptions(SourceWidth, SourceHeight) { Encoder = new PngEncoder { Effort = 0 }, ExpectedFrameCount = 1 };
        long peak;
        using (var writer = Image.CreateWriter<Rgba64>(stream, options))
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
            Assert.Equal(0, writer.Core.Scope.LiveBytes); // session buffers released by Complete
        }

        var imageBytes = (long)SourceWidth * SourceHeight * 8;
        Assert.True(peak < imageBytes / 4, $"Peak writer memory {peak} bytes for a {imageBytes}-byte image.");
        Assert.InRange(asynchronous ? stream.AsynchronousWriteCount : stream.SynchronousWriteCount, 11, int.MaxValue);
        var png = stream.ToArray();
        var reference = ReferencePng.Parse(png);
        var chunks = reference.GetChunks("IDAT").ToList();
        Assert.HasCountGreaterThan(40, chunks);
        Assert.All(chunks, chunk => Assert.InRange(chunk.Data.Length, 1, PngImageDataEncoder.ChunkCapacity));
        AssertDecodesIndependently(png, image, interlaced: false);
    }

    [Fact]
    public void SupportedMetadataIsWrittenBeforeTheImageData()
    {
        var icc = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB ")));
        var xmp = new XmpProfile(new MetadataBlob("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray()));
        var exif = new ExifProfile(MetadataBlob.FromOwnedArray(new TiffBuilder(bigEndian: true)
            .Ifd0(TiffBuilder.Short(ExifTiff.OrientationTag, 1), TiffBuilder.Short(ExifTiff.ImageWidthTag, 99), TiffBuilder.Short(ExifTiff.ImageLengthTag, 99))
            .ExifIfd(TiffBuilder.Short(ExifTiff.PixelXDimensionTag, 99), TiffBuilder.Long(ExifTiff.PixelYDimensionTag, 99))
            .Build()));
        var longLatin1 = string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet. ", 80));
        var longUnicode = string.Concat(Enumerable.Repeat("Été 中文 ", 300));
        using var image = CreateRandom<Rgba32>(6, 5, seed: 9);
        image.Metadata.IccProfile = icc;
        image.Metadata.XmpProfile = xmp;
        image.Metadata.ExifProfile = exif;
        image.Metadata.Orientation = ExifOrientation.RightTop;
        image.Metadata.Resolution = new ImageResolution(300, 72);
        image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "Café ©"));
        image.Metadata.TextEntries.Add(new ImageTextEntry("Author", "中文"));
        image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "Un titre", "fr-CA", "Titre"));
        image.Metadata.TextEntries.Add(new ImageTextEntry("Comment", longLatin1));
        image.Metadata.TextEntries.Add(new ImageTextEntry("Description", longUnicode));
        var png = Encode(image, new PngEncoder());

        var reference = ReferencePng.Parse(png);
        Assert.Equal(["IHDR", "iCCP", "pHYs", "eXIf", "iTXt", "tEXt", "iTXt", "iTXt", "zTXt", "iTXt", "IDAT", "IEND"], reference.ChunkTypes);
        Assert.Equal(1, reference.GetChunks("iTXt").Skip(3).Single().Data.Span[12]); // long Unicode text: compressed iTXt
        var fields = EncodedFieldInspector.Inspect("png", png);
        Assert.Equal(icc.Data.ToArray(), fields.Icc!.Value.ToArray());
        Assert.Equal(xmp.Data.ToArray(), fields.Xmp!.Value.ToArray());
        Assert.Equal(ResolutionExpectation.Meter, fields.Resolution!.Unit);
        Assert.Equal(11811, fields.Resolution.X); // round(300 / 0.0254)
        Assert.Equal(2835, fields.Resolution.Y);
        Assert.Equal(["Title: Café ©", "Author: 中文", "Title[fr-CA]: Un titre", "Comment: " + longLatin1, "Description: " + longUnicode], fields.Text.Select(entry => entry.ToString()));
        Assert.Equal("Titre", fields.Text[2].TranslatedKeyword);

        // The typed orientation and the canvas size are reconciled into the EXIF payload
        var writtenExif = fields.Exif!.Value.ToArray();
        Assert.Equal(ExifOrientation.RightTop, ExifTiff.ReadOrientation(writtenExif));
        Assert.Equal((6u, 5u), ExifTiff.ReadPixelDimensions(writtenExif));
        Assert.True(ExifTiff.ExifStructure.TryParse(writtenExif, out var structure, out _));
        Assert.True(structure.TryReadUnsigned(writtenExif, ExifTiff.ExifStructure.Find(structure.Ifd0, ExifTiff.ImageWidthTag)!.Value, out var ifd0Width));
        Assert.Equal(6u, ifd0Width);

        // Supplementary round trip through the library decoder
        using var decoded = Image.Load(png);
        Assert.Equal(ExifOrientation.RightTop, decoded.Metadata.Orientation);
        Assert.Equal(icc.Data.ToArray(), decoded.Metadata.IccProfile!.Data.ToArray());
        Assert.Equal(xmp.Data.ToArray(), decoded.Metadata.XmpProfile!.Data.ToArray());
        Assert.Equal(image.Metadata.TextEntries, decoded.Metadata.TextEntries);
        Assert.Equal(300, decoded.Metadata.Resolution!.HorizontalDpi, 0.01);
        Assert.Equal(72, decoded.Metadata.Resolution.VerticalDpi, 0.01);
    }

    [Fact]
    public void OrientationWithoutExifSynthesizesAMinimalExifChunk()
    {
        using var image = CreateRandom<Gray8>(3, 2, seed: 4);
        image.Metadata.Orientation = ExifOrientation.BottomRight;
        var png = Encode(image, new PngEncoder());
        var fields = EncodedFieldInspector.Inspect("png", png);
        Assert.Equal(ExifOrientation.BottomRight, ExifTiff.ReadOrientation(fields.Exif!.Value.Span));
        Assert.Equal(["IHDR", "eXIf", "IDAT", "IEND"], ReferencePng.Parse(png).ChunkTypes);
    }

    [Fact]
    public void GrayImagesStoreGrayProfilesAndRejectIncompatibleProfiles()
    {
        var gray = new IccProfile(new MetadataBlob(IccTestBlobs.Create("GRAY")));
        var rgb = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB ")));
        using var image = CreateRandom<Gray16>(3, 2, seed: 4);
        image.Metadata.IccProfile = gray;
        Assert.Equal(gray.Data.ToArray(), EncodedFieldInspector.Inspect("png", Encode(image, new PngEncoder())).Icc!.Value.ToArray());

        image.Metadata.IccProfile = rgb;
        using var stream = new TestOutputStream();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new PngEncoder()));
        Assert.StartsWith("Metadata: ICC color profile", exception.Feature, StringComparison.Ordinal);
        Assert.Equal(0, stream.BytesWritten);

        var discarded = Encode(image, new PngEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
        Assert.Equal(["IHDR", "IDAT", "IEND"], ReferencePng.Parse(discarded).ChunkTypes);

        using var color = CreateRandom<Rgb24>(3, 2, seed: 4);
        color.Metadata.IccProfile = gray;
        Assert.Throws<UnsupportedImageFeatureException>(() => color.Save(new TestOutputStream(), new PngEncoder()));
    }

    public static TheoryData<string, string, string?, string?> UnsupportedTextEntries => new()
    {
        { "Bad  keyword", "value", null, null },
        { " Leading", "value", null, null },
        { new string('k', 80), "value", null, null },
        { "Tab\tKeyword", "value", null, null },
        { "KeywordĀ", "value", null, null },
        { "XML:com.adobe.xmp", "<x/>", null, null },
        { "Title", "null\0char", null, null },
        { "Title", "lone \ud800 surrogate", null, null },
        { "Title", "value", "fr_FR", null },
        { "Title", "value", "en--US", null },
        { "Title", "value", "-en", null },
        { "Title", "value", "en-", null },
        { "Title", "value", "abcdefghi", null },
        { "Title", "value", "en-abcdefghi", null },
        { "Title", "value", "e", null },
        { "Title", "value", "fr", "bad\0translation" },
    };

    [Theory]
    [MemberData(nameof(UnsupportedTextEntries))]
    public void UnsupportedTextEntriesFollowTheMetadataPolicy(string keyword, string value, string? language, string? translated)
    {
        using var image = CreateRandom<Rgb24>(3, 2, seed: 4);
        image.Metadata.TextEntries.Add(new ImageTextEntry("Kept", "kept"));
        image.Metadata.TextEntries.Add(new ImageTextEntry(keyword, value, language, translated));
        using var stream = new TestOutputStream();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new PngEncoder()));
        Assert.Equal(ImageFormat.Png, exception.Format);
        Assert.StartsWith("Metadata: text entry", exception.Feature, StringComparison.Ordinal);
        Assert.Equal(0, stream.BytesWritten);

        var png = Encode(image, new PngEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
        Assert.Equal(["Kept: kept"], EncodedFieldInspector.Inspect("png", png).Text.Select(entry => entry.ToString()));
    }

    public static TheoryData<uint, uint, uint, uint> PixelAspectRatioDensities => new()
    {
        // X and Y densities, then the width and the height of a pixel, which are inversely proportional to them
        { 1000, 2000, 2000, 1000 },
        { 2, 1, 1, 2 },
        { 1, 1, 1, 1 },
        { 72, 72, 72, 72 },
        { int.MaxValue, 1, 1, int.MaxValue },
    };

    [Theory]
    [MemberData(nameof(PixelAspectRatioDensities))]
    public void DensitiesWithoutUnitAreThePixelAspectRatio(uint x, uint y, uint horizontal, uint vertical)
    {
        var phys = CreatePhys(x, y, unit: 0);
        var data = new SyntheticImages.PngBuilder().Header(2, 2).Chunk("pHYs", phys).ImageData(2, 2).End().ToArray();
        var expected = new PixelAspectRatio(horizontal, vertical);
        foreach (var mode in Enum.GetValues<ImageIdentifyMode>())
        {
            var metadata = Image.Identify(data, new ImageIdentifyOptions { Mode = mode }).Metadata;
            Assert.Equal(expected, metadata.PixelAspectRatio);
            Assert.Null(metadata.Resolution);
        }

        using var image = Image.Load(data);
        Assert.Equal(expected, image.Metadata.PixelAspectRatio);
        Assert.Null(image.Metadata.Resolution);
        Assert.Equal(phys, ReferencePng.Parse(Encode(image, new PngEncoder())).GetChunks("pHYs").Single().Data.ToArray());
        Assert.DoesNotContain("pHYs", ReferencePng.Parse(Encode(image, new PngEncoder { MetadataHandling = MetadataHandling.Strip })).ChunkTypes);
    }

    [Theory]
    [InlineData(0u, 1u, 0)]
    [InlineData(1u, 0u, 0)]
    [InlineData(0u, 0u, 0)]
    [InlineData(2u, 1u, 2)]
    public void DensitiesThatGiveNoRatioAreIgnored(uint x, uint y, byte unit)
    {
        var data = new SyntheticImages.PngBuilder().Header(2, 2).Chunk("pHYs", CreatePhys(x, y, unit)).ImageData(2, 2).End().ToArray();
        var metadata = Image.Identify(data).Metadata;
        Assert.Null(metadata.PixelAspectRatio);
        Assert.Null(metadata.Resolution);
    }

    [Fact]
    public void TheResolutionAndThePixelAspectRatioShareTheChunk()
    {
        using var image = CreateRandom<Rgb24>(3, 2, seed: 4);

        // A resolution says the ratio by itself: 1000 x 2000 pixels per meter are pixels twice as wide as they are high
        image.Metadata.Resolution = new ImageResolution(1000 * 0.0254, 2000 * 0.0254);
        Assert.Equal(CreatePhys(1000, 2000, 1), GetPhys(new PngEncoder()));
        image.Metadata.PixelAspectRatio = new PixelAspectRatio(6, 3);
        Assert.Equal(CreatePhys(1000, 2000, 1), GetPhys(new PngEncoder()));

        // Another ratio has no place to be written
        foreach (var (horizontal, vertical) in new (uint, uint)[] { (1, 2), (1, 1), (2001, 1000) })
        {
            image.Metadata.PixelAspectRatio = new PixelAspectRatio(horizontal, vertical);
            AssertRatioRejected();
            Assert.Equal(CreatePhys(1000, 2000, 1), GetPhys(new PngEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported }));
        }

        // The terms that exceed the 31 bits of the fields are written in lowest terms, when they fit
        image.Metadata.Resolution = null;
        image.Metadata.PixelAspectRatio = new PixelAspectRatio(0x8000_0000, 0x4000_0000);
        Assert.Equal(CreatePhys(1, 2, 0), GetPhys(new PngEncoder()));
        image.Metadata.PixelAspectRatio = new PixelAspectRatio(uint.MaxValue, 1);
        AssertRatioRejected();
        Assert.DoesNotContain("pHYs", ReferencePng.Parse(Encode(image, new PngEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported })).ChunkTypes);

        void AssertRatioRejected()
        {
            using var stream = new TestOutputStream();
            Assert.StartsWith("Metadata: pixel aspect ratio", Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new PngEncoder())).Feature, StringComparison.Ordinal);
            Assert.Equal(0, stream.BytesWritten);
        }

        byte[] GetPhys(PngEncoder encoder) => ReferencePng.Parse(Encode(image, encoder)).GetChunks("pHYs").Single().Data.ToArray();
    }

    private static byte[] CreatePhys(uint x, uint y, byte unit)
    {
        var data = new byte[9];
        BinaryPrimitives.WriteUInt32BigEndian(data, x);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), y);
        data[8] = unit;
        return data;
    }

    [Fact]
    public void TextThatAPngFileCannotStoreIsRepairedWhenItIsRead()
    {
        // Every text chunk that is read can be written again: a text ends at its first NUL, the keywords have no character that
        // is not printable and no leading, trailing or consecutive space, and the language tags are well-formed
        var data = new SyntheticImages.PngBuilder()
            .Header(2, 2)
            .Text("Software", "Adobe ImageReady\0")
            .Text("Comment", "first\0second")
            .Text(" Leading  and   double ", "spaces")
            .Text("Tab\tand\u00A0space", "a")
            .Text("  ", "no keyword")
            .Text("\t\u007F", "no printable character")
            .Text("XML:com.adobe.xmp", "not a packet")
            .CompressedText(" Compressed", "text\0"u8)
            .Chunk("iTXt", [.. "Title"u8, 0, 0, 0, .. "not a tag!"u8, 0, 0, .. "bad language"u8])
            .Chunk("iTXt", [.. "Title "u8, 0, 1, 0, .. "en-US"u8, 0, .. "Name"u8, 0, .. SyntheticImages.Zlib("value\0"u8)])
            .ImageData(2, 2)
            .End()
            .ToArray();
        ImageTextEntry[] expected =
        [
            new("Software", "Adobe ImageReady"),
            new("Comment", "first"),
            new("Leading and double", "spaces"),
            new("Tab and space", "a"),
            new("Compressed", "text"),
            new("Title", "bad language"),
            new("Title", "value", "en-US", "Name"),
        ];

        using var image = Image.Load(data);
        Assert.Equal(expected, image.Metadata.TextEntries);
        Assert.Null(image.Metadata.XmpProfile);
        using var saved = Image.Load(Encode(image, new PngEncoder { MetadataHandling = MetadataHandling.Strict }));
        Assert.Equal(expected, saved.Metadata.TextEntries);
    }

    [Fact]
    public void EmptyLanguageTagsAndTranslatedKeywordsRoundTrip()
    {
        // PNG 3, section 11.3.3.4: the language is unspecified if the tag is empty
        using var image = CreateRandom<Rgb24>(3, 2, seed: 4);
        image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "hello", "", ""));
        image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "hello", "en", ""));
        image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "hello", "", "Titre"));
        using var decoded = Image.Load(Encode(image, new PngEncoder()));
        Assert.Equal(image.Metadata.TextEntries, decoded.Metadata.TextEntries);
        Assert.Equal([null, "en", null], decoded.Metadata.TextEntries.Select(entry => entry.LanguageTag));
        Assert.Equal([null, null, "Titre"], decoded.Metadata.TextEntries.Select(entry => entry.TranslatedKeyword));
    }

    [Fact]
    public void TheLanguageTagAndTheTranslatedKeywordOfAnXmpChunkAreNotPartOfThePacket()
    {
        // The XMP specification (part 3, the table of the iTXt chunk) gives these fields 0 bytes: "Not used for XMP metadata".
        // The packet of a file that has them is read, and written as the specification says
        var packet = "<x:xmpmeta xmlns:x='adobe:ns:meta/'/>"u8.ToArray();
        var data = new SyntheticImages.PngBuilder().Header(2, 2)
            .Chunk("iTXt", [.. "XML:com.adobe.xmp"u8, 0, 0, 0, .. "en"u8, 0, .. "label"u8, 0, .. packet])
            .ImageData(2, 2).End().ToArray();
        using var image = Image.Load(data);
        Assert.Equal(packet, image.Metadata.XmpProfile?.Data.ToArray());
        Assert.Empty(image.Metadata.TextEntries);
        byte[] expected = [.. "XML:com.adobe.xmp"u8, 0, 0, 0, 0, 0, .. packet];
        Assert.Equal(expected, ReferencePng.Parse(Encode(image, new PngEncoder())).GetChunks("iTXt").Single().Data.ToArray());
    }

    [Fact]
    public void StripWritesNoOptionalMetadata()
    {
        using var image = CreateRandom<Rgba32>(3, 2, seed: 4);
        image.Metadata.Orientation = ExifOrientation.LeftBottom;
        image.Metadata.Resolution = new ImageResolution(96, 96);
        image.Metadata.IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("CMYK")));
        image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob([0xFF, 0xFE])); // malformed: not validated when stripped
        image.Metadata.TextEntries.Add(new ImageTextEntry("Bad  keyword", "x"));
        var png = Encode(image, new PngEncoder { MetadataHandling = MetadataHandling.Strip });
        Assert.Equal(["IHDR", "IDAT", "IEND"], ReferencePng.Parse(png).ChunkTypes);
        AssertDecodesIndependently(png, image, interlaced: false);
    }

    [Fact]
    public void MalformedPayloadsThrowInvalidContentBeforeAnyOutput()
    {
        using var image = CreateRandom<Rgba32>(3, 2, seed: 4);
        foreach (var handling in new[] { MetadataHandling.Strict, MetadataHandling.DiscardUnsupported })
        {
            image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob([1, 2, 3, 4]));
            using var stream = new TestOutputStream();
            Assert.Equal(ImageFormat.Png, Assert.Throws<InvalidImageContentException>(() => image.Save(stream, new PngEncoder { MetadataHandling = handling })).Format);
            image.Metadata.ExifProfile = null;
            image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob([0xFF, 0xFE]));
            Assert.Throws<InvalidImageContentException>(() => image.Save(stream, new PngEncoder { MetadataHandling = handling }));
            image.Metadata.XmpProfile = null;
            Assert.Equal(0, stream.BytesWritten);
        }
    }

    [Fact]
    public void StaticModeRejectsAnimatedImagesInsteadOfDroppingFrames()
    {
        using var twoFrames = CreateRandom<Rgba32>(3, 2, seed: 1);
        twoFrames.AppendFrame();
        using var poster = CreateRandom<Rgba32>(3, 2, seed: 1);
        using (var posterSource = CreateRandom<Rgba32>(3, 2, seed: 2))
        {
            poster.SetPosterFrame(posterSource.Frames[0]);
        }

        using var singleFrameAnimation = CreateRandom<Rgba32>(3, 2, seed: 1);
        singleFrameAnimation.Animation = new AnimationMetadata { TotalPlays = 2 };
        foreach (var image in new[] { twoFrames, poster, singleFrameAnimation })
        {
            using var stream = new TestOutputStream();
            Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new PngEncoder { AnimationMode = PngAnimationMode.Static }));
            Assert.Equal(0, stream.BytesWritten);

            // Automatic and animated modes select APNG output (ApngEncoderTests), never a silently truncated static PNG
            image.Save(stream, new PngEncoder());
            Assert.NotNull(ReferencePng.Parse(stream.ToArray()).Animation);
        }

        using var still = CreateRandom<Rgba32>(3, 2, seed: 1);
        Assert.NotNull(ReferencePng.Parse(Encode(still, new PngEncoder { AnimationMode = PngAnimationMode.Animated })).Animation);
        Assert.Null(ReferencePng.Parse(Encode(still, new PngEncoder())).Animation);
        AssertDecodesIndependently(Encode(still, new PngEncoder { AnimationMode = PngAnimationMode.Auto }), still, interlaced: false);
        AssertDecodesIndependently(Encode(still, new PngEncoder { AnimationMode = PngAnimationMode.Static }), still, interlaced: false);
    }

    [Fact]
    public void PathSavesInferTheModeFromTheExtensionAndExplicitEncodersOverrideIt()
    {
        var directory = TestFiles.CreateDirectory();
        try
        {
            using var image = CreateRandom<Rgb24>(4, 3, seed: 8);
            var png = directory / "still.png";
            image.Save(png);
            AssertDecodesIndependently(File.ReadAllBytes(png), image, interlaced: false);

            var apng = directory / "still.apng";
            image.Save(apng);
            Assert.Equal(1, ReferencePng.Parse(File.ReadAllBytes(apng)).Animation!.NumFrames); // .apng: always animated
            var misleading = directory / "really-a-png.gif";
            image.Save(misleading, new PngEncoder { Interlaced = true });
            AssertDecodesIndependently(File.ReadAllBytes(misleading), image, interlaced: true);
            Assert.Equal(["really-a-png.gif", "still.apng", "still.png"], Directory.GetFileSystemEntries(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));

            Assert.Throws<ArgumentNullException>(() => image.Save(new TestOutputStream(), encoder: null!));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WritersRequireAnExpectedCountOfOneEvenForNonSeekableOutput()
    {
        using var image = CreateRandom<Rgba32>(3, 2, seed: 1);
        var encoder = new PngEncoder { AnimationMode = PngAnimationMode.Static };
        using var stream = new TestOutputStream();
        Assert.Throws<ArgumentException>(() => Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(3, 2) { Encoder = encoder }));
        Assert.Throws<ArgumentException>(() => Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(3, 2) { Encoder = encoder, ExpectedFrameCount = 2 }));
        Assert.Throws<ArgumentException>(() => Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(3, 2) { Encoder = encoder, ExpectedFrameCount = 1, Animation = new AnimationMetadata() }));
        Assert.Throws<ArgumentException>(() => Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(3, 2) { Encoder = new PngEncoder() })); // Auto: still needs a count
        Assert.Equal(0, stream.BytesWritten);

        using var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(3, 2) { Encoder = new PngEncoder(), ExpectedFrameCount = 1 });
        Assert.Equal(0, stream.BytesWritten); // nothing before the first frame
        Assert.Throws<InvalidOperationException>(() => writer.Complete()); // no frame: usable
        Assert.Throws<InvalidOperationException>(() => writer.WritePosterFrame(image.Frames[0]));
        using var other = new Image<Rgba32>(4, 2);
        Assert.Throws<ArgumentException>(() => writer.WriteFrame(other.Frames[0]));
        writer.WriteFrame(image.Frames[0]);
        Assert.Throws<InvalidOperationException>(() => writer.WriteFrame(image.Frames[0])); // count reached: still usable
        writer.Complete();
        writer.Complete(); // repeated completion is harmless
        Assert.Equal(0, writer.Core.Scope.LiveBytes);
        AssertDecodesIndependently(stream.ToArray(), image, interlaced: false);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(20)]
    [InlineData(33)]
    [InlineData(60)]
    [InlineData(5000)]
    public async Task FailingStreamsFaultTheWriterAndReleaseItsState(long failAt)
    {
        using var image = CreateRandom<Rgba32>(64, 64, seed: 2);
        image.Metadata.TextEntries.Add(new ImageTextEntry("Title", "value"));
        foreach (var asynchronous in new[] { false, true })
        {
            using var stream = new TestOutputStream { FailAtPosition = failAt };
            var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(64, 64) { Encoder = new PngEncoder { Effort = 0 }, ExpectedFrameCount = 1, Metadata = image.Metadata });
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
                Assert.Throws<InvalidOperationException>(() => writer.Complete()); // faulted
                Assert.True(stream.BytesWritten <= failAt);
            }
            finally
            {
                writer.Dispose();
            }

            Assert.False(stream.IsDisposed); // caller stream left open
        }
    }

    [Fact]
    public async Task CancellationDuringEncodingFaultsTheWriter()
    {
        using var image = CreateRandom<Rgba64>(300, 200, seed: 2);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        using var stream = new TestOutputStream { CancellationSource = source, CancelAtPosition = 70_000 };
        await using var writer = Image.CreateWriter<Rgba64>(stream, new ImageWriterOptions(300, 200) { Encoder = new PngEncoder { Effort = 0 }, ExpectedFrameCount = 1 });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WriteFrameAsync(image.Frames[0], source.Token).AsTask());
        Assert.InRange(stream.BytesWritten, 70_000, 300 * 200 * 8);
        Assert.Equal(0, writer.Core.Scope.LiveBytes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CompleteAsync(XunitCancellationToken).AsTask());
    }

    [Fact]
    public async Task FailedPathSavesPreserveTheDestinationAndPublishNothing()
    {
        var directory = TestFiles.CreateDirectory();
        try
        {
            var path = directory / "out.png";
            await File.WriteAllBytesAsync(path, "previous"u8.ToArray(), XunitCancellationToken);
            using var image = CreateRandom<Rgba32>(8, 8, seed: 2);

            // Late failure: the header was written to the temporary file, then the frame cannot be leased
            image.Frames[0].ProcessPixelRows(_ => Assert.Throws<InvalidOperationException>(() => image.Save(path)));
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                Task? save = null;
                image.Frames[0].ProcessPixelRows(_ => save = image.SaveAsync(path, cancellationToken: XunitCancellationToken));
                await save!;
            });

            // Early failures: unsupported metadata, pre-canceled token, allocation limit
            image.Metadata.TextEntries.Add(new ImageTextEntry("Bad  keyword", "x"));
            Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(path));
            image.Metadata.TextEntries.Clear();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => image.SaveAsync(path, cancellationToken: new CancellationToken(canceled: true)));
            var tight = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 1024 } };
            Assert.Throws<ImageResourceLimitException>(() => Image.CreateWriter<Rgba32>(path, new ImageWriterOptions(8, 8) { ExpectedFrameCount = 1, Configuration = tight }));

            Assert.Equal("previous"u8.ToArray(), await File.ReadAllBytesAsync(path, XunitCancellationToken));
            Assert.Equal(["out.png"], Directory.GetFileSystemEntries(directory).Select(Path.GetFileName));

            // An uncompleted writer publishes nothing either
            using (var writer = Image.CreateWriter<Rgba32>(path, new ImageWriterOptions(8, 8) { ExpectedFrameCount = 1 }))
            {
                writer.WriteFrame(image.Frames[0]);
            }

            Assert.Equal("previous"u8.ToArray(), await File.ReadAllBytesAsync(path, XunitCancellationToken));
            Assert.Equal(["out.png"], Directory.GetFileSystemEntries(directory).Select(Path.GetFileName));

            await image.SaveAsync(path, cancellationToken: XunitCancellationToken);
            AssertDecodesIndependently(await File.ReadAllBytesAsync(path, XunitCancellationToken), image, interlaced: false);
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
        // Small slabs and padded rows: the frame spans several storage segments
        var data = new byte[70 * 30 * 4];
        new Random(12).NextBytes(data);
        using var image = Image.ImportPixelBytesCore<Rgba32>(data, 70, 30, 0, ImageConfiguration.Default, new PixelStorageLayoutOptions { RowAlignment = 16, TargetSlabBytes = 1024 });
        Assert.True(image.Frames[0].Storage.SlabCount > 1);
        Assert.True(image.Frames[0].Storage.Layout.Stride > image.Frames[0].Storage.RowLength);
        AssertDecodesIndependently(Encode(image, new PngEncoder { Interlaced = true }), image, interlaced: true);
        AssertDecodesIndependently(Encode(image, new PngEncoder()), image, interlaced: false);
    }

    public static TheoryData<string, PixelFormat, int, int, bool, bool> MinimumSizeLayoutCases()
    {
        var data = new TheoryData<string, PixelFormat, int, int, bool, bool>();
        foreach (var (content, format, colorType, bitDepth, colorKey) in MinimumSizeLayouts)
        {
            data.Add(content, format, colorType, bitDepth, colorKey, false);
            data.Add(content, format, colorType, bitDepth, colorKey, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(MinimumSizeLayoutCases))]
    public void MinimumSizeStoresThePixelsExactlyInTheLayoutTheyNeed(string content, PixelFormat format, int colorType, int bitDepth, bool colorKey, bool interlaced)
    {
        using var image = CreateMinimumSizeContent(content, format, 37, 23, seed: content.Length + (int)format);
        var png = Encode(image, new PngEncoder { Effort = 9, Interlaced = interlaced });
        var reference = OptimizedPngOutputVerifier.VerifyStill(png, image, $"{content} {format} interlaced={interlaced}");
        Assert.Equal((byte)colorType, reference.ColorType);

        // Packed samples sometimes compress worse than bytes: 8 bits is a candidate too, the smallest output wins
        Assert.True(reference.BitDepth == bitDepth || (bitDepth < 8 && reference.BitDepth == 8), $"bit depth {reference.BitDepth}, {bitDepth} expected");
        Assert.Equal(interlaced ? (byte)1 : (byte)0, reference.InterlaceMethod);
        Assert.Equal(colorKey, reference.ChunkTypes.Contains("tRNS") && colorType != 3);
        if (colorType == 3)
        {
            Assert.True(reference.ArePaddingBitsZero());
        }

        // Supplementary: the library decodes the same pixels
        using var decoded = Image.Load<Rgba64>(png);
        using var expected = image.CloneAs<Rgba64>();
        var result = PixelBufferComparer.Compare(ImageSnapshots.CaptureFrame(expected.Frames[0]), ImageSnapshots.CaptureFrame(decoded.Frames[0]), ComparisonPolicy.Exact, "library decoder round trip");
        Assert.True(result.IsMatch, result.Describe());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(70_000)]
    [InlineData(600_000)]
    public void OptimalZlibDatastreamRoundTrips(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = i % 100_000 < 20_000 ? (byte)((uint)i * 2654435761u >> 29) : (byte)(i % 251 / 3);
        }

        using var output = new MemoryStream();
        using (var zlib = new PngZlibStream(output, PngZlib.OptimalSettings, leaveOpen: true))
        {
            Assert.True(zlib.CanWrite);
            foreach (var piece in data.Chunk(7001))
            {
                zlib.Write(piece);
            }
        }

        var datastream = output.ToArray();
        Assert.Equal([0x78, 0xDA], datastream.AsSpan(0, 2).ToArray());
        using var decompressed = new MemoryStream();
        using (var zlib = new ZLibStream(new MemoryStream(datastream), CompressionMode.Decompress))
        {
            zlib.CopyTo(decompressed);
        }

        Assert.Equal(data, decompressed.ToArray());
        Assert.Equal(Adler32.Compute(data), BinaryPrimitives.ReadUInt32BigEndian(datastream.AsSpan(datastream.Length - 4)));
    }

    [Fact]
    public void LogarithmsOfTheOptimalEncoderAreTheSameOnEveryPlatform()
    {
        var hash = 14695981039346656037UL;
        for (var value = 1; value <= 300_000; value++)
        {
            var log = DeflateMath.Log2(value);
            Assert.Equal(Math.Log2(value), log, tolerance: 1e-13);
            hash = unchecked((hash ^ BitConverter.DoubleToUInt64Bits(log)) * 1099511628211UL);
            if (BitOperations.IsPow2(value))
            {
                Assert.Equal((double)BitOperations.Log2((uint)value), log);
            }
        }

        Assert.Equal(7266662087310866668UL, hash);
    }

    [Fact]
    public void AbandonedOptimalZlibDatastreamIsNotCompressed()
    {
        using var output = new MemoryStream();
        using var zlib = new PngZlibStream(output, PngZlib.OptimalSettings, leaveOpen: true);
        zlib.Write(new byte[100_000]);
        zlib.Abandon();
        Assert.Equal(0, output.Length);
        Assert.False(zlib.CanWrite);
        Assert.Throws<ObjectDisposedException>(() => zlib.Write(new byte[1]));
    }

    [Fact]
    public void OptimalDatastreamIsKeptWhenItFits()
    {
        var encoderBytes = OptimalDeflateEncoder.GetMaxMemory(1000);
        var scope = new AllocationScope(new ImageResourceLimits { MaxLiveAllocationBytes = encoderBytes + 8192 });
        using (var data = PngOptimalData.TryCreate(scope, unfilteredLength: 1000, maxLength: 100)!)
        {
            data.Append([1, 2, 3]);
            data.Append([4]);
            data.Complete();
            Assert.Equal([1, 2, 3, 4], data.Datastream.ToArray());
            Assert.InRange(scope.LiveBytes, 1, 8192);
        }

        Assert.Equal(0, scope.LiveBytes);

        // Longer than expected: it is compressed again when it is written, with the memory of the encoder
        using (var data = PngOptimalData.TryCreate(scope, unfilteredLength: 1000, maxLength: 100)!)
        {
            data.Append(new byte[5000]);
            data.Complete();
            Assert.True(data.Datastream.IsEmpty);
            Assert.InRange(scope.LiveBytes, encoderBytes, long.MaxValue);
        }

        // The datastream does not fit in the limit, then is longer than what is kept, then the encoder does not fit either
        using (var data = PngOptimalData.TryCreate(scope, unfilteredLength: 1000, maxLength: 100_000)!)
        {
            data.Append([1]);
            Assert.True(data.Datastream.IsEmpty);
        }

        using (var data = PngOptimalData.TryCreate(new AllocationScope(ImageResourceLimits.Default), unfilteredLength: 1000, maxLength: PngOptimalData.MaxLength + 1)!)
        {
            data.Append([1]);
            Assert.True(data.Datastream.IsEmpty);
        }

        using var charge = scope.Charge(10_000, AllocationKind.Temporary);
        Assert.Null(PngOptimalData.TryCreate(scope, unfilteredLength: 1000, maxLength: 100));
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24, 0, false)]
    [InlineData(PixelFormat.Rgb24, 12, false)]
    [InlineData(PixelFormat.Rgba32, 12, true)]
    [InlineData(PixelFormat.Gray8, 3, false)]
    public void HighestEffortIsSmallerThanEveryZlibSetting(PixelFormat format, int noise, bool interlaced)
    {
        using var image = CreatePhotograph(format, 320, 240, noise);
        var png = Encode(image, new PngEncoder { Effort = 9, Interlaced = interlaced });
        var reference = AssertDecodesIndependently(png, image, interlaced);
        AssertRoundTripsThroughLibraryDecoder(png, image);
        var datastream = reference.GetChunks("IDAT").SelectMany(chunk => chunk.Data.ToArray()).ToArray();
        using var scanlines = new MemoryStream();
        using (var inflater = new ZLibStream(new MemoryStream(datastream), CompressionMode.Decompress))
        {
            inflater.CopyTo(scanlines);
        }

        foreach (var strategy in Enum.GetValues<ZLibCompressionStrategy>())
        {
            foreach (var level in new[] { 2, 6, 9 })
            {
                using var other = new MemoryStream();
                using (var zlib = new PngZlibStream(other, level, leaveOpen: true, strategy))
                {
                    zlib.Write(scanlines.ToArray());
                }

                Assert.HasCountLessThan((int)other.Length, datastream, $"{strategy}, level {level}");
            }
        }
    }

    [Fact]
    public void MinimumSizeDoesNotNeedTheMemoryOfTheOptimalEncoder()
    {
        using var image = (Image<Rgb24>)CreatePhotograph(PixelFormat.Rgb24, 320, 240, noise: 3);
        var (optimal, _) = Save(ImageResourceLimits.Default.MaxLiveAllocationBytes);
        var (zlib, peak) = Save(8 * 1024 * 1024);
        Assert.InRange(peak, 1, 8 * 1024 * 1024);
        AssertDecodesIndependently(zlib, image, interlaced: false);
        Assert.HasCountLessThan(zlib.Length, optimal);

        (byte[] Png, long Peak) Save(long limit)
        {
            using var stream = new TestOutputStream();
            var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } };
            using var writer = Image.CreateWriter<Rgb24>(stream, new ImageWriterOptions(320, 240) { Encoder = new PngEncoder { Effort = 9 }, ExpectedFrameCount = 1, Configuration = configuration });
            writer.WriteFrame(image.Frames[0]);
            writer.Complete();
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
            return (stream.ToArray(), writer.Core.Scope.GetDiagnostics().PeakLiveBytes);
        }
    }

    [Theory]
    [InlineData("photo", PixelFormat.Rgb24)]
    [InlineData("photo", PixelFormat.Rgba32)]
    [InlineData("photo", PixelFormat.Rgba64)]
    [InlineData("photo", PixelFormat.Gray8)]
    [InlineData("colors-12", PixelFormat.Rgba32)]
    [InlineData("colors-200", PixelFormat.Rgb24)]
    [InlineData("levels-2", PixelFormat.Gray16)]
    [InlineData("key", PixelFormat.Rgba32)]
    [InlineData("random", PixelFormat.Rgb24)]
    public void MinimumSizeIsNoLargerThanTheOtherSettings(string content, PixelFormat format)
    {
        using var image = CreateMinimumSizeContent(content, format, 61, 47, seed: 5);
        var optimized = Encode(image, new PngEncoder { Effort = 9 });
        OptimizedPngOutputVerifier.VerifyStill(optimized, image, $"{content} {format}");
        foreach (var layout in Enum.GetValues<PngPixelLayout>())
        {
            foreach (var filter in Enum.GetValues<PngFilter>())
            {
                // The zlib levels that effort 9 tries, and no compression: another level can be a few bytes smaller
                foreach (var effort in new[] { 0, 1, 5, 8 })
                {
                    byte[] other;
                    try
                    {
                        other = Encode(image, new PngEncoder { PixelLayout = layout, Filter = filter, Effort = effort });
                    }
                    catch (UnsupportedImageFeatureException)
                    {
                        // More than 256 colors for the indexed layout
                        continue;
                    }

                    Assert.HasCountLessThanOrEqual(other.Length, optimized, $"Effort 9 wrote {optimized.Length} bytes; {layout}, {filter} and effort {effort} wrote {other.Length}.");
                }
            }
        }
    }

    [Fact]
    public void MinimumSizeWithAFixedFilterUsesItForEveryScanline()
    {
        using var image = CreateMinimumSizeContent("photo", PixelFormat.Rgb24, 31, 17, seed: 3);
        foreach (var filter in new[] { PngFilter.None, PngFilter.Sub, PngFilter.Up, PngFilter.Average, PngFilter.Paeth })
        {
            var png = Encode(image, new PngEncoder { Effort = 9, Filter = filter });
            var reference = OptimizedPngOutputVerifier.VerifyStill(png, image, filter.ToString());
            Assert.All(reference.GetFilterTypes(), type => Assert.Equal((byte)(filter - PngFilter.None), type));
        }
    }

    [Fact]
    public void MinimumSizeWithTheIndexedLayoutOnlyWritesPalettes()
    {
        using var gray = CreateMinimumSizeContent("levels-2", PixelFormat.Gray8, 23, 9, seed: 1);
        var png = Encode(gray, new PngEncoder { Effort = 9, PixelLayout = PngPixelLayout.Indexed });
        var reference = OptimizedPngOutputVerifier.VerifyStill(png, gray);
        Assert.Equal((byte)3, reference.ColorType);
        Assert.Equal((byte)2, reference.BitDepth);

        using var many = CreateMinimumSizeContent("random", PixelFormat.Rgb24, 23, 19, seed: 1);
        using var stream = new TestOutputStream();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => many.Save(stream, new PngEncoder { Effort = 9, PixelLayout = PngPixelLayout.Indexed }));
        Assert.Equal("Color reduction", exception.Feature);
        Assert.Equal(0, stream.BytesWritten);
    }

    [Fact]
    public void MinimumSizeKeepsTheColorSpaceOfTheProfile()
    {
        // A gray image labeled with an RGB profile stays RGB: an iCCP profile must describe the color type of the file
        using var image = CreateMinimumSizeContent("levels-4", PixelFormat.Rgb24, 19, 11, seed: 4);
        var rgb = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB ")));
        image.Metadata.IccProfile = rgb;
        var png = Encode(image, new PngEncoder { Effort = 9 });
        var reference = OptimizedPngOutputVerifier.VerifyStill(png, image);
        Assert.True(reference.ColorType is 2 or 3, $"color type {reference.ColorType}");
        Assert.Equal(rgb.Data.ToArray(), EncodedFieldInspector.Inspect("png", png).Icc!.Value.ToArray());

        using var gray = CreateMinimumSizeContent("levels-4", PixelFormat.Gray8, 19, 11, seed: 4);
        gray.Metadata.IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("GRAY")));
        reference = OptimizedPngOutputVerifier.VerifyStill(Encode(gray, new PngEncoder { Effort = 9 }), gray);
        Assert.Equal((byte)0, reference.ColorType);
    }

    [Fact]
    public void MinimumSizeWritesThroughASequentialWriter()
    {
        using var image = (Image<Rgba32>)CreateMinimumSizeContent("key", PixelFormat.Rgba32, 40, 30, seed: 8);
        using var stream = new TestOutputStream();
        using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(40, 30) { Encoder = new PngEncoder { Effort = 9 }, ExpectedFrameCount = 1 }))
        {
            writer.WriteFrame(image.Frames[0]);
            writer.Complete();
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
        }

        var reference = OptimizedPngOutputVerifier.VerifyStill(stream.ToArray(), image);
        Assert.Equal((byte)2, reference.ColorType);
        Assert.Equal(Encode(image, new PngEncoder { Effort = 9 }), stream.ToArray());
    }

    [Fact]
    public void MinimumSizeStreamsLargeImagesWithBoundedMemory()
    {
        // The candidates are compressed from the frame, row by row: no copy of the image, whatever its size
        const int SourceWidth = 1500;
        const int SourceHeight = 1100;
        using var image = CreateWithColors<Rgba32>(SourceWidth, SourceHeight, colors: 200, seed: 6);
        using var stream = new TestOutputStream();
        var options = new ImageWriterOptions(SourceWidth, SourceHeight) { Encoder = new PngEncoder { Effort = 9, Filter = PngFilter.None }, ExpectedFrameCount = 1 };
        long peak;
        using (var writer = Image.CreateWriter<Rgba32>(stream, options))
        {
            writer.WriteFrame(image.Frames[0]);
            peak = writer.Core.Scope.GetDiagnostics().PeakLiveBytes;
            writer.Complete();
        }

        // The analysis (palette and the 2 MiB set of opaque colors), a few rows, the segment of the optimal encoder, whose size
        // does not depend on the one of the image, and the compressed data
        var encoderBytes = OptimalDeflateEncoder.GetMaxMemory(long.MaxValue);
        Assert.InRange(encoderBytes, 1, 17 * 1024 * 1024);
        Assert.InRange(peak, 1, (4 * 1024 * 1024) + encoderBytes + (2 * stream.ToArray().Length));
        OptimizedPngOutputVerifier.VerifyStill(stream.ToArray(), image);
    }

    [Theory]
    [InlineData("photo", PixelFormat.Rgba32)]
    [InlineData("photo", PixelFormat.Rgb24)]
    [InlineData("photo", PixelFormat.Gray8)]
    [InlineData("random", PixelFormat.Rgba32)]
    [InlineData("opaque", PixelFormat.Rgba32)]
    [InlineData("gray", PixelFormat.Rgba32)]
    [InlineData("levels-2", PixelFormat.Rgba32)]
    [InlineData("colors-12", PixelFormat.Rgba32)]
    [InlineData("colors-200", PixelFormat.Rgba32)]
    [InlineData("gray-key", PixelFormat.Rgba32)]
    public void ScreenContentStoresThePixelsExactly(string content, PixelFormat format)
    {
        foreach (var (width, height) in new[] { (1, 1), (1, 41), (41, 1), (8, 2), (61, 47), (9, 400), (5, 1700) })
        {
            if (content.StartsWith("colors-", StringComparison.Ordinal) && width * height < int.Parse(content["colors-".Length..], CultureInfo.InvariantCulture))
                continue;

            using var image = CreateMinimumSizeContent(content, format, width, height, seed: width + height);
            foreach (var interlaced in new[] { false, true })
            {
                var png = Encode(image, new PngEncoder { ScreenContent = true, Interlaced = interlaced });
                _ = OptimizedPngOutputVerifier.VerifyStill(png, image, $"{content} {format} {width}x{height} interlaced={interlaced}");
            }
        }
    }

    [Theory]
    [InlineData("blank", 0, 1)]
    [InlineData("gray-text", 0, 8)]
    [InlineData("text-16-colors", 3, 4)]
    [InlineData("text", 2, 8)]
    [InlineData("colored-text", 6, 8)]
    [InlineData("gradient", 2, 8)]
    [InlineData("photo", 2, 8)]
    [InlineData("transparent-text", 6, 8)]
    public void ScreenContentFollowsThePixels(string content, int colorType, int bitDepth)
    {
        using var image = CreatePage(content);
        var png = Encode(image, new PngEncoder { ScreenContent = true });
        var reference = OptimizedPngOutputVerifier.VerifyStill(png, image, content);
        Assert.Equal(((byte)colorType, (byte)bitDepth), (reference.ColorType, reference.BitDepth));
        Assert.HasCountLessThan(Encode(image, new PngEncoder { Effort = 1 }).Length, png, content);

        // Text and flat areas have no filter, except the repeated rows, written as zeros
        if (bitDepth < 8 || content == "transparent-text")
            return;

        var filters = reference.GetFilterTypes();
        if (content is "gradient" or "photo")
        {
            Assert.Contains(filters, type => type is not (0 or 2));
        }
        else
        {
            Assert.All(filters, type => Assert.True(type is 0 or 2, $"The filter type {type} is not the one of a text"));
            Assert.Contains((byte)2, filters);
        }
    }

    [Fact]
    public void ScreenContentOnlyAppliesToStillImagesWith8BitSamples()
    {
        using var deep = CreateMinimumSizeContent("photo", PixelFormat.Rgba64, 31, 17, seed: 3);
        Assert.Equal(Encode(deep, new PngEncoder()), Encode(deep, new PngEncoder { ScreenContent = true }));

        using var animation = CreateMinimumSizeContent("photo", PixelFormat.Rgba32, 31, 17, seed: 3);
        Assert.Equal(Encode(animation, new PngEncoder { AnimationMode = PngAnimationMode.Animated }), Encode(animation, new PngEncoder { AnimationMode = PngAnimationMode.Animated, ScreenContent = true }));
    }

    /// <summary>Creates an image that looks like a rendered page: lines of small antialiased shapes on a flat background, a gradient, or a photograph.</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static Image<Rgba32> CreatePage(string content)
    {
        const int Width = 320;
        const int Height = 600;
        var random = new Random(11);
        var pixels = new byte[Width * Height * 4];

        // The glyphs of the colored text hardly come back, as with fractional positions, but their colors do
        var glyphs = new byte[content == "colored-text" ? 2000 : 40][];
        for (var i = 0; i < glyphs.Length; i++)
        {
            glyphs[i] = new byte[8 * 10];
            for (var j = 0; j < glyphs[i].Length; j++)
            {
                glyphs[i][j] = random.Next(3) switch { 0 => 255, 1 => 0, _ => (byte)random.Next(256) };
            }
        }

        // A glyph per cell of 8x20 pixels, 10 rows high; the other rows are blank
        var text = new int[(Width / 8) * (Height / 20)];
        for (var i = 0; i < text.Length; i++)
        {
            text[i] = random.Next(5) == 0 ? -1 : random.Next(glyphs.Length);
        }

        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var cell = ((y / 20) * (Width / 8)) + (x / 8);
                var coverage = y % 20 < 10 && text[cell] >= 0 ? glyphs[text[cell]][((y % 20) * 8) + (x % 8)] : 0;
                var (r, g, b, a) = content switch
                {
                    "blank" => (255, 255, 255, 255),
                    "gray-text" => (255 - coverage, 255 - coverage, 255 - coverage, 255),
                    "text-16-colors" => (255, 255 - (coverage / 17 * 17), 255 - (coverage / 17 * 17), 255),
                    "text" => cell % 3 == 0 ? (255 - coverage, 255 - (coverage / 2), 255, 255) : (255 - coverage, 255 - coverage, 255 - coverage, 255),
                    "colored-text" => (255 - (coverage / 8 * (cell % 5) * 2), 255 - (coverage / 8 * (cell % 7)), 255 - (coverage / 8 * 8), 255),
                    "gradient" => (x * 200 / Width, y * 200 / Height, (x + y) * 200 / (Width + Height), 255),
                    "photo" => ((x * 200 / Width) + random.Next(8), (y * 200 / Height) + random.Next(8), ((x + y) * 200 / (Width + Height)) + random.Next(8), 255),
                    "transparent-text" => (0, 0, cell % 3 == 0 ? coverage : 0, coverage),
                    _ => throw new ArgumentOutOfRangeException(nameof(content)),
                };
                var offset = ((y * Width) + x) * 4;
                (pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]) = ((byte)r, (byte)g, (byte)b, (byte)a);
            }
        }

        return Image.ImportPixelBytes<Rgba32>(pixels, Width, Height);
    }

    public static TheoryData<string, PixelFormat, int, int, bool> NarrowestLayoutCases()
    {
        var data = new TheoryData<string, PixelFormat, int, int, bool>();
        foreach (var (content, format, colorType, bitDepth) in NarrowestLayoutLayouts)
        {
            data.Add(content, format, colorType, bitDepth, false);
            data.Add(content, format, colorType, bitDepth, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(NarrowestLayoutCases))]
    public void NarrowestLayoutStoresThePixelsExactlyInTheNarrowestLayout(string content, PixelFormat format, int colorType, int bitDepth, bool interlaced)
    {
        using var image = CreateMinimumSizeContent(content, format, 37, 23, seed: content.Length + (int)format);
        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest, Interlaced = interlaced });
        var context = $"{content} {format} interlaced={interlaced}";
        var reference = OptimizedPngOutputVerifier.VerifyStill(png, image, context);
        Assert.Equal((byte)colorType, reference.ColorType);
        Assert.Equal((byte)bitDepth, reference.BitDepth);
        Assert.Equal(interlaced ? (byte)1 : (byte)0, reference.InterlaceMethod);

        // A palette has tRNS exactly when one of its entries is not opaque; the other layouts never write a color key
        Assert.Equal(colorType == 3 && HasTranslucentPixel(image), reference.ChunkTypes.Contains("tRNS"));
        if (colorType == 3)
        {
            Assert.True(reference.ArePaddingBitsZero());
        }

        // The layout analysis never writes a larger layout than the one of the pixel format, and effort 9, which
        // also compresses the candidates, is never larger than it
        var unoptimized = Encode(image, new PngEncoder { Interlaced = interlaced });
        var minimumSize = Encode(image, new PngEncoder { Effort = 9, Interlaced = interlaced });
        Assert.HasCountLessThanOrEqual(png.Length, minimumSize, context);
        if (reference.ColorType == ReferencePng.Parse(unoptimized).ColorType && reference.BitDepth == ReferencePng.Parse(unoptimized).BitDepth)
        {
            Assert.Equal(unoptimized, png);
        }

        // Supplementary: the library decodes the same pixels
        using var decoded = Image.Load<Rgba64>(png);
        using var expected = image.CloneAs<Rgba64>();
        var result = PixelBufferComparer.Compare(ImageSnapshots.CaptureFrame(expected.Frames[0]), ImageSnapshots.CaptureFrame(decoded.Frames[0]), ComparisonPolicy.Exact, "library decoder round trip");
        Assert.True(result.IsMatch, result.Describe());
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32, 6, 8)]
    [InlineData(PixelFormat.Rgba64, 6, 16)]
    [InlineData(PixelFormat.Rgb48, 2, 16)]
    public void ColorsAfterManyGrayPixelsAreKept(PixelFormat format, int colorType, int bitDepth)
    {
        // The first rows have more than 256 gray colors, which no palette stores and which need every bit of the samples, and
        // only the last pixel has a color: an icon with a gray shadow above its content
        const int Width = 300;
        const int Height = 12;
        var samples = new ushort[Width * Height * 4];
        for (var i = 0; i < Width * Height; i++)
        {
            var gray = (ushort)(format == PixelFormat.Rgba32 ? i % 256 * 257 : i * 18);
            var alpha = (ushort)(format == PixelFormat.Rgb48 ? ushort.MaxValue : i / 256 * 10 * 257);
            samples.AsSpan(i * 4, 4).Fill(gray);
            samples[(i * 4) + 3] = alpha;
        }

        samples[^4] ^= 0x4040;
        using var wide = Image.ImportPixelBytes<Rgba64>(unsafe(MemoryMarshal.AsBytes(samples.AsSpan())), Width, Height);
        using Image image = format switch
        {
            PixelFormat.Rgba32 => wide.CloneAs<Rgba32>(),
            PixelFormat.Rgb48 => wide.CloneAs<Rgb48>(),
            _ => wide.CloneAs<Rgba64>(),
        };
        PngEncoder[] encoders = [new() { PixelLayout = PngPixelLayout.Narrowest }, new() { PixelLayout = PngPixelLayout.Narrowest, Interlaced = true }, new() { Effort = 9 }, new() { ScreenContent = true }];
        foreach (var encoder in encoders)
        {
            var png = Encode(image, encoder);
            var reference = OptimizedPngOutputVerifier.VerifyStill(png, image);
            Assert.Equal((byte)colorType, reference.ColorType);
            Assert.Equal((byte)bitDepth, reference.BitDepth);
        }
    }

    [Fact]
    public void NarrowestLayoutKeepsNearGrayColors()
    {
        // One pixel whose green sample is one level above its red and blue ones makes the image a color image
        using var image = (Image<Rgb24>)CreateMinimumSizeContent("levels-4", PixelFormat.Rgb24, 29, 13, seed: 2);
        image.Frames[0].ProcessPixelRows(pixels =>
        {
            ref var pixel = ref pixels.GetRowSpan(12)[28];
            pixel = new Rgb24(pixel.R, (byte)(pixel.G + 1), pixel.B);
        });

        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest });
        var reference = OptimizedPngOutputVerifier.VerifyStill(png, image);
        Assert.Equal((byte)3, reference.ColorType);
        Assert.Equal((byte)8, reference.BitDepth);

        // Without the change, the 16 gray levels are a 4-bit grayscale image
        using var gray = CreateMinimumSizeContent("levels-4", PixelFormat.Rgb24, 29, 13, seed: 2);
        Assert.Equal((byte)0, OptimizedPngOutputVerifier.VerifyStill(Encode(gray, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest }), gray).ColorType);
    }

    [Theory]
    [InlineData("photo", PixelFormat.Rgba32)]
    [InlineData("photo", PixelFormat.Rgba64)]
    [InlineData("photo", PixelFormat.Gray8)]
    [InlineData("opaque", PixelFormat.Rgba32)]
    [InlineData("gray", PixelFormat.Rgba32)]
    [InlineData("levels-2", PixelFormat.Gray16)]
    [InlineData("colors-12", PixelFormat.Rgba32)]
    [InlineData("colors-200", PixelFormat.Rgb24)]
    [InlineData("gray-key", PixelFormat.Rgba32)]
    public void NarrowestLayoutIsSmallerThanTheLayoutOfThePixelFormat(string content, PixelFormat format)
    {
        using var image = CreateMinimumSizeContent(content, format, 61, 47, seed: 5);
        var optimized = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest });
        OptimizedPngOutputVerifier.VerifyStill(optimized, image, $"{content} {format}");
        var unoptimized = Encode(image, new PngEncoder());
        if (ReferencePng.Parse(optimized).ColorType == ReferencePng.Parse(unoptimized).ColorType && ReferencePng.Parse(optimized).BitDepth == ReferencePng.Parse(unoptimized).BitDepth)
        {
            // The photos of the pixel formats without a narrower layout
            Assert.Equal(unoptimized, optimized);
            return;
        }

        Assert.HasCountLessThan(unoptimized.Length, optimized, $"Narrowest wrote {optimized.Length} bytes, Auto {unoptimized.Length}.");
    }

    [Fact]
    public void NarrowestLayoutFollowsTheFilterAndTheLevelOfTheEncoder()
    {
        using var image = CreateMinimumSizeContent("opaque", PixelFormat.Rgba32, 31, 17, seed: 3);
        foreach (var filter in new[] { PngFilter.None, PngFilter.Sub, PngFilter.Up, PngFilter.Average, PngFilter.Paeth })
        {
            var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest, Filter = filter });
            var reference = OptimizedPngOutputVerifier.VerifyStill(png, image, filter.ToString());
            Assert.Equal((byte)2, reference.ColorType);
            Assert.All(reference.GetFilterTypes(), type => Assert.Equal((byte)(filter - PngFilter.None), type));
        }

        // The same pixels in the RGB pixel format are written by the default session with the same settings
        using var rgb = image.CloneAs<Rgb24>();
        for (var effort = 0; effort <= 8; effort++)
        {
            Assert.Equal(Encode(rgb, new PngEncoder { Effort = effort }), Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest, Effort = effort }));
        }

        // A palette is not filtered, as with PngPixelLayout.Indexed
        using var colors = CreateMinimumSizeContent("colors-12", PixelFormat.Rgba32, 31, 17, seed: 3);
        var indexed = OptimizedPngOutputVerifier.VerifyStill(Encode(colors, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest }), colors);
        Assert.Equal((byte)3, indexed.ColorType);
        Assert.All(indexed.GetFilterTypes(), type => Assert.Equal((byte)0, type));
    }

    [Theory]
    [InlineData("opaque", PixelFormat.Rgba32)]
    [InlineData("levels-2", PixelFormat.Gray8)]
    [InlineData("colors-12", PixelFormat.Rgba64)]
    public void NarrowestLayoutAtTheHighestEffortWritesTheSmallestFile(string content, PixelFormat format)
    {
        using var image = CreateMinimumSizeContent(content, format, 23, 9, seed: 1);
        Assert.Equal(Encode(image, new PngEncoder { Effort = 9 }), Encode(image, new PngEncoder { Effort = 9, PixelLayout = PngPixelLayout.Narrowest }));
    }

    [Fact]
    public void NarrowestLayoutKeepsTheColorSpaceOfTheProfile()
    {
        // A gray image labeled with an RGB profile stays RGB (or a palette): an iCCP profile describes the color type
        using var image = CreateMinimumSizeContent("levels-4", PixelFormat.Rgb24, 19, 11, seed: 4);
        var rgb = new IccProfile(new MetadataBlob(IccTestBlobs.Create("RGB ")));
        image.Metadata.IccProfile = rgb;
        var png = Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest });
        var reference = OptimizedPngOutputVerifier.VerifyStill(png, image);
        Assert.True(reference.ColorType is 2 or 3, $"color type {reference.ColorType}");
        Assert.Equal(rgb.Data.ToArray(), EncodedFieldInspector.Inspect("png", png).Icc!.Value.ToArray());

        // A gray profile keeps a few gray levels out of a palette
        using var gray = CreateMinimumSizeContent("levels-4", PixelFormat.Gray8, 19, 11, seed: 4);
        gray.Metadata.IccProfile = new IccProfile(new MetadataBlob(IccTestBlobs.Create("GRAY")));
        reference = OptimizedPngOutputVerifier.VerifyStill(Encode(gray, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest }), gray);
        Assert.Equal((byte)0, reference.ColorType);
        Assert.Equal((byte)4, reference.BitDepth);
    }

    [Fact]
    public void NarrowestLayoutWritesThroughASequentialWriter()
    {
        using var image = (Image<Rgba32>)CreateMinimumSizeContent("gray-key", PixelFormat.Rgba32, 40, 30, seed: 8);
        using var stream = new TestOutputStream();
        using (var writer = Image.CreateWriter<Rgba32>(stream, new ImageWriterOptions(40, 30) { Encoder = new PngEncoder { PixelLayout = PngPixelLayout.Narrowest }, ExpectedFrameCount = 1 }))
        {
            writer.WriteFrame(image.Frames[0]);
            writer.Complete();
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
        }

        var reference = OptimizedPngOutputVerifier.VerifyStill(stream.ToArray(), image);
        Assert.Equal((byte)3, reference.ColorType);
        Assert.Equal(Encode(image, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest }), stream.ToArray());
    }

    [Fact]
    public void NarrowestLayoutStreamsLargeImagesWithBoundedMemory()
    {
        // No set of opaque colors (no color key) and no copy of the image: the palette and a few rows
        const int SourceWidth = 1500;
        const int SourceHeight = 1100;
        using var image = CreateWithColors<Rgba32>(SourceWidth, SourceHeight, colors: 200, seed: 6);
        using var stream = new TestOutputStream();
        var options = new ImageWriterOptions(SourceWidth, SourceHeight) { Encoder = new PngEncoder { PixelLayout = PngPixelLayout.Narrowest }, ExpectedFrameCount = 1 };
        long peak;
        using (var writer = Image.CreateWriter<Rgba32>(stream, options))
        {
            writer.WriteFrame(image.Frames[0]);
            peak = writer.Core.Scope.GetDiagnostics().PeakLiveBytes;
            writer.Complete();
        }

        Assert.InRange(peak, 1, 512 * 1024);
        Assert.Equal((byte)3, OptimizedPngOutputVerifier.VerifyStill(stream.ToArray(), image).ColorType);
    }

    [Fact]
    public void NarrowestLayoutWritesAnimationsAsWithoutOptimization()
    {
        // The layout of a sequential APNG writer would have to hold the frames after the header
        using var still = CreateMinimumSizeContent("levels-2", PixelFormat.Rgba32, 23, 9, seed: 1);
        var animated = Encode(still, new PngEncoder { AnimationMode = PngAnimationMode.Animated, PixelLayout = PngPixelLayout.Narrowest });
        Assert.Equal(Encode(still, new PngEncoder { AnimationMode = PngAnimationMode.Animated }), animated);
        Assert.Equal((byte)6, ReferencePng.Parse(animated).ColorType);
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24, 1)]
    [InlineData(PixelFormat.Rgba32, 23)]
    [InlineData(PixelFormat.Rgba64, 23)]
    [InlineData(PixelFormat.Gray16, 1)]
    public void LayoutAnalysisStopsOnceNothingCanChange(PixelFormat format, int expectedRows)
    {
        // More than 256 colors in the first row: an opaque pixel format is settled after it; a pixel format with alpha is read
        // to its last row to know that every pixel is opaque
        using var image = CreateMinimumSizeContent("opaque", format, 300, 23, seed: 1);
        var isWide16 = PixelFormats.GetBitsPerComponent(format) == 16;
        var scope = new AllocationScope(ImageResourceLimits.Default);
        using var analysis = new PngLayoutAnalysis(scope, isWide16, image.Width, trackOpaqueColors: false, PixelFormats.HasAlpha(format), !PixelFormats.IsGrayscale(format));
        using var frameRows = new PngFrameRows(scope, isWide16 ? PixelFormat.Rgba64 : PixelFormat.Rgba32, image.Width);
        frameRows.SetFrame(image.Frames[0]);
        var rows = new CountingRows(frameRows);
        Assert.Equal(PngIndexedRowStatus.Ok, analysis.Add(rows, paletteRequired: false, out _, out _));
        Assert.Equal(expectedRows, rows.Count);
        frameRows.SetFrame(null);

        // A translucent pixel settles the analysis of a pixel format with alpha
        using var translucent = CreateMinimumSizeContent("random", PixelFormat.Rgba32, 300, 23, seed: 1);
        using var translucentAnalysis = new PngLayoutAnalysis(scope, isWide16: false, translucent.Width, trackOpaqueColors: false, hasAlpha: true, hasColor: true);
        using var translucentRows = new PngFrameRows(scope, PixelFormat.Rgba32, translucent.Width);
        translucentRows.SetFrame(translucent.Frames[0]);
        rows = new CountingRows(translucentRows);
        Assert.Equal(PngIndexedRowStatus.Ok, translucentAnalysis.Add(rows, paletteRequired: false, out _, out _));
        Assert.Equal(1, rows.Count);
        translucentRows.SetFrame(null);
    }

    private static bool HasTranslucentPixel(Image image)
    {
        using var rgba = image.CloneAs<Rgba64>();
        var translucent = false;
        rgba.Frames[0].ProcessPixelRows(pixels =>
        {
            for (var y = 0; y < pixels.Height && !translucent; y++)
            {
                foreach (var pixel in pixels.GetRowSpan(y))
                {
                    if (pixel.A != ushort.MaxValue)
                    {
                        translucent = true;
                        break;
                    }
                }
            }
        });

        return translucent;
    }

    private sealed class CountingRows(PngWideRows rows) : PngWideRows
    {
        public int Count { get; private set; }

        public override int Width => rows.Width;

        public override int Height => rows.Height;

        public override ReadOnlySpan<byte> GetRow(int y)
        {
            Count++;
            return rows.GetRow(y);
        }
    }

    [Fact]
    public async Task CancellationDuringTheSearchFaultsTheWriter()
    {
        using var image = (Image<Rgba64>)CreateMinimumSizeContent("photo", PixelFormat.Rgba64, 600, 400, seed: 2);
        for (var attempt = 1; ; attempt++)
        {
            using var source = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
            using var stream = new TestOutputStream();
            await using var writer = Image.CreateWriter<Rgba64>(stream, new ImageWriterOptions(600, 400) { Encoder = new PngEncoder { Effort = 9 }, ExpectedFrameCount = 1 });
            source.CancelAfter(TimeSpan.FromMilliseconds(50));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WriteFrameAsync(image.Frames[0], source.Token).AsTask());

            // A runner that stalls for the whole delay before the write starts cancels it before the encoding, which leaves
            // the writer usable: the search was not reached, try again
            if (!writer.Core.IsFaulted && attempt < 10)
                continue;

            Assert.True(writer.Core.IsFaulted);
            Assert.Equal(0, writer.Core.Scope.LiveBytes);
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CompleteAsync(XunitCancellationToken).AsTask());
            return;
        }
    }

    /// <summary>
    /// Creates seeded content whose smallest exact PNG layout is known: <c>random</c> samples; <c>opaque</c> random colors;
    /// <c>eight-bit</c> random 16-bit samples that are 8-bit values; <c>gray</c> random 16-bit gray levels; <c>gray-alpha</c>
    /// random gray levels and alpha values; <c>key</c> random opaque colors with fully transparent pixels of one color
    /// (<c>gray-key</c>: gray levels); <c>transparent-colors</c> the same with two transparent colors; <c>levels-N</c> random
    /// gray levels of N bits; <c>colors-N</c> N distinct colors; <c>photo</c> smooth gradients with noise.
    /// </summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    internal static Image CreateMinimumSizeContent(string content, PixelFormat format, int width, int height, int seed)
    {
        if (content.StartsWith("colors-", StringComparison.Ordinal))
            return CreateWithColors(format, width, height, int.Parse(content["colors-".Length..], CultureInfo.InvariantCulture), seed);

        var random = new Random(seed);
        var levels = content.StartsWith("levels-", StringComparison.Ordinal) ? (1 << int.Parse(content["levels-".Length..], CultureInfo.InvariantCulture)) - 1 : 0;
        var samples = new ushort[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pixel = samples.AsSpan(((y * width) + x) * 4, 4);
                int Random16() => random.Next(65536);
                int Random8() => random.Next(256) * 257;
                switch (content)
                {
                    case "random":
                        (pixel[0], pixel[1], pixel[2], pixel[3]) = ((ushort)Random16(), (ushort)Random16(), (ushort)Random16(), (ushort)Random16());
                        break;
                    case "opaque":
                        (pixel[0], pixel[1], pixel[2], pixel[3]) = ((ushort)Random16(), (ushort)Random16(), (ushort)Random16(), ushort.MaxValue);
                        break;
                    case "eight-bit":
                        (pixel[0], pixel[1], pixel[2], pixel[3]) = ((ushort)Random8(), (ushort)Random8(), (ushort)Random8(), (ushort)Random8());
                        break;
                    case "gray":
                        pixel[0] = pixel[1] = pixel[2] = (ushort)Random16();
                        pixel[3] = ushort.MaxValue;
                        break;
                    case "gray-alpha":
                        pixel[0] = pixel[1] = pixel[2] = (ushort)Random16();
                        pixel[3] = (ushort)Random16();
                        break;
                    case "key" or "gray-key" or "transparent-colors":
                        if (random.Next(5) == 0)
                        {
                            var second = content == "transparent-colors" && random.Next(2) == 0;
                            (pixel[0], pixel[1], pixel[2], pixel[3]) = second ? ((ushort)0, (ushort)0, (ushort)0, (ushort)0) : ((ushort)(7 * 257), (ushort)(7 * 257), (ushort)(7 * 257), (ushort)0);
                        }
                        else if (content == "gray-key")
                        {
                            pixel[0] = pixel[1] = pixel[2] = (ushort)(random.Next(8, 256) * 257);
                            pixel[3] = ushort.MaxValue;
                        }
                        else
                        {
                            (pixel[0], pixel[1], pixel[2], pixel[3]) = ((ushort)Random16(), (ushort)Random16(), (ushort)(Random16() | 0x0100), ushort.MaxValue);
                        }

                        break;
                    case "photo":
                        var noise = random.Next(-6, 7);
                        (pixel[0], pixel[1], pixel[2]) = ((ushort)Math.Clamp(((x * 255 / width) + noise) * 257, 0, 65535), (ushort)Math.Clamp(((y * 255 / height) + noise) * 257, 0, 65535), (ushort)Math.Clamp((((x + y) * 127 / (width + height)) + 64 + noise) * 257, 0, 65535));
                        pixel[3] = ushort.MaxValue;
                        break;
                    default:
                        pixel[0] = pixel[1] = pixel[2] = (ushort)(random.Next(levels + 1) * (65535 / levels));
                        pixel[3] = ushort.MaxValue;
                        break;
                }
            }
        }

        // The samples of the 8-bit pixel formats are the high bytes, those of the pixel formats without alpha are opaque and
        // those of the grayscale ones are the red samples: the content is made exact for the pixel format first
        var eightBit = PixelFormats.GetBitsPerComponent(format) == 8;
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        var data = new byte[width * height * bytesPerPixel];
        for (var i = 0; i < width * height; i++)
        {
            var pixel = samples.AsSpan(i * 4, 4);
            if (eightBit)
            {
                for (var c = 0; c < 4; c++)
                {
                    pixel[c] = (ushort)(pixel[c] / 257 * 257);
                }
            }

            var target = data.AsSpan(i * bytesPerPixel, bytesPerPixel);
            switch (format)
            {
                case PixelFormat.Rgba32:
                    (target[0], target[1], target[2], target[3]) = ((byte)(pixel[0] >> 8), (byte)(pixel[1] >> 8), (byte)(pixel[2] >> 8), (byte)(pixel[3] >> 8));
                    break;
                case PixelFormat.Bgra32:
                    (target[0], target[1], target[2], target[3]) = ((byte)(pixel[2] >> 8), (byte)(pixel[1] >> 8), (byte)(pixel[0] >> 8), (byte)(pixel[3] >> 8));
                    break;
                case PixelFormat.Rgb24:
                    (target[0], target[1], target[2]) = ((byte)(pixel[0] >> 8), (byte)(pixel[1] >> 8), (byte)(pixel[2] >> 8));
                    break;
                case PixelFormat.Gray8:
                    target[0] = (byte)(pixel[0] >> 8);
                    break;
                case PixelFormat.Gray16:
                    BitConverter.TryWriteBytes(target, pixel[0]);
                    break;
                default:
                    for (var c = 0; c < 4; c++)
                    {
                        BitConverter.TryWriteBytes(target[(c * 2)..], pixel[c]);
                    }

                    break;
            }
        }

        return format switch
        {
            PixelFormat.Rgba32 => Image.ImportPixelBytes<Rgba32>(data, width, height),
            PixelFormat.Bgra32 => Image.ImportPixelBytes<Bgra32>(data, width, height),
            PixelFormat.Rgb24 => Image.ImportPixelBytes<Rgb24>(data, width, height),
            PixelFormat.Rgba64 => Image.ImportPixelBytes<Rgba64>(data, width, height),
            PixelFormat.Gray8 => Image.ImportPixelBytes<Gray8>(data, width, height),
            _ => Image.ImportPixelBytes<Gray16>(data, width, height),
        };
    }

    internal static Image CreateRandom(PixelFormat format, int width, int height, int seed)
    {
        var data = new byte[width * height * PixelFormats.GetBytesPerPixel(format)];
        FillRandom(data, seed);
        return format switch
        {
            PixelFormat.Rgba32 => Image.ImportPixelBytes<Rgba32>(data, width, height),
            PixelFormat.Bgra32 => Image.ImportPixelBytes<Bgra32>(data, width, height),
            PixelFormat.Rgb24 => Image.ImportPixelBytes<Rgb24>(data, width, height),
            PixelFormat.Rgba64 => Image.ImportPixelBytes<Rgba64>(data, width, height),
            PixelFormat.Gray8 => Image.ImportPixelBytes<Gray8>(data, width, height),
            _ => Image.ImportPixelBytes<Gray16>(data, width, height),
        };
    }

    internal static Image<TPixel> CreateRandom<TPixel>(int width, int height, int seed)
        where TPixel : unmanaged
    {
        var data = new byte[width * height * PixelFormats.GetBytesPerPixel(PixelFormats.GetPixelFormat<TPixel>())];
        FillRandom(data, seed);
        return Image.ImportPixelBytes<TPixel>(data, width, height);
    }

    /// <summary>Creates smooth shapes with noise, as the sensor of a camera adds, on the first columns and a flat color on the others.</summary>
    private static Image CreatePhotograph(PixelFormat format, int width, int height, int noise, int noisyWidth = int.MaxValue)
    {
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        var bytesPerSample = PixelFormats.GetBitsPerComponent(format) / 8;
        var data = new byte[width * height * bytesPerPixel];
        FillRandom(data, seed: noise);
        for (var i = 0; i < data.Length; i += bytesPerSample)
        {
            var (x, y) = (i / bytesPerPixel % width, i / bytesPerPixel / width);
            var channel = i % bytesPerPixel / bytesPerSample;

            // The mean of four random values: small deviations are more likely than large ones
            var random = (data[i] & 15) + (data[i] >> 4) + (data[(i * 7 + 1) % data.Length] & 15) + (data[(i * 5 + 2) % data.Length] & 15) - 30;
            var value = x >= noisyWidth ? 200 : 128 + (((x / 5 * (channel + 1)) + (y / 3)) % 90) - 45 + (random * noise / 30);
            var alpha = (byte)(x < 8 ? 128 : byte.MaxValue); // Keeps the alpha channel at the effort 9
            data[i + bytesPerSample - 1] = channel == 3 ? alpha : (byte)Math.Clamp(value, 0, 255);
            if (bytesPerSample == 2)
            {
                data[i] = channel == 3 ? alpha : x >= noisyWidth ? (byte)0 : (byte)(data[i] & 15);
            }
        }

        return format switch
        {
            PixelFormat.Rgb24 => Image.ImportPixelBytes<Rgb24>(data, width, height),
            PixelFormat.Gray8 => Image.ImportPixelBytes<Gray8>(data, width, height),
            PixelFormat.Rgba32 => Image.ImportPixelBytes<Rgba32>(data, width, height),
            _ => Image.ImportPixelBytes<Rgba64>(data, width, height),
        };
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static void FillRandom(byte[] data, int seed) => new Random(seed).NextBytes(data);

    private static byte[] Encode(Image image, PngEncoder encoder)
    {
        using var stream = new TestOutputStream();
        image.Save(stream, encoder);
        Assert.False(stream.IsDisposed);
        return stream.ToArray();
    }

    private static ReferencePng AssertDecodesIndependently(byte[] png, Image image, bool interlaced)
    {
        var reference = ReferencePng.Parse(png);
        Assert.Equal(image.Width, reference.Width);
        Assert.Equal(image.Height, reference.Height);
        Assert.Equal(interlaced ? (byte)1 : (byte)0, reference.InterlaceMethod);
        var expected = ImageSnapshots.CaptureFrame(image.Frames[0]);
        var result = PixelBufferComparer.Compare(expected, reference.DecodePixels(), ComparisonPolicy.Exact, $"{image.PixelFormat} PNG decoded by the reference reader");
        Assert.True(result.IsMatch, result.Describe());
        return reference;
    }

    private static void AssertRoundTripsThroughLibraryDecoder(byte[] png, Image image)
    {
        using var decoded = Image.Load(png);
        var result = PixelBufferComparer.Compare(ImageSnapshots.CaptureFrame(image.Frames[0]), ImageSnapshots.CaptureFrame(decoded.Frames[0]), ComparisonPolicy.Exact, "library decoder round trip");
        Assert.True(result.IsMatch, result.Describe());
    }

    internal static Image<TPixel> CreateWithColors<TPixel>(int width, int height, int colors, int seed)
        where TPixel : unmanaged
        => (Image<TPixel>)CreateWithColors(PixelFormats.GetPixelFormat<TPixel>(), width, height, colors, seed);

    /// <summary>
    /// Creates an image of seeded pixels that has exactly <paramref name="colors"/> distinct colors: distinct combinations of
    /// color and alpha for the pixel formats with alpha (fully transparent, partially transparent and opaque entries), gray
    /// levels for the grayscale ones. The samples of the 16-bit pixel formats are multiples of 257.
    /// </summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    internal static Image CreateWithColors(PixelFormat format, int width, int height, int colors, int seed)
    {
        Assert.True(colors <= width * height, "The image is too small for its colors.");
        var random = new Random(seed);
        var palette = new HashSet<(byte R, byte G, byte B, byte A)>();
        while (palette.Count < colors)
        {
            var gray = (byte)random.Next(256);
            var alpha = random.Next(4) switch
            {
                0 => (byte)0,
                1 => (byte)random.Next(1, 255),
                _ => (byte)255,
            };

            palette.Add(format switch
            {
                PixelFormat.Gray8 or PixelFormat.Gray16 => (gray, gray, gray, 255),
                PixelFormat.Rgb24 => ((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 255),
                _ => ((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), alpha),
            });
        }

        // Every color appears at least once, then in runs of random lengths
        var entries = palette.ToArray();
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        var data = new byte[width * height * bytesPerPixel];
        var current = entries[0];
        for (var i = 0; i < width * height; i++)
        {
            if (i < colors)
            {
                current = entries[i];
            }
            else if (random.Next(3) == 0)
            {
                current = entries[random.Next(colors)];
            }

            var pixel = data.AsSpan(i * bytesPerPixel, bytesPerPixel);
            switch (format)
            {
                case PixelFormat.Gray8:
                    pixel[0] = current.R;
                    break;
                case PixelFormat.Gray16:
                    BitConverter.TryWriteBytes(pixel, (ushort)(current.R * 257));
                    break;
                case PixelFormat.Rgb24:
                    (pixel[0], pixel[1], pixel[2]) = (current.R, current.G, current.B);
                    break;
                case PixelFormat.Rgba32:
                    (pixel[0], pixel[1], pixel[2], pixel[3]) = (current.R, current.G, current.B, current.A);
                    break;
                case PixelFormat.Bgra32:
                    (pixel[0], pixel[1], pixel[2], pixel[3]) = (current.B, current.G, current.R, current.A);
                    break;
                default:
                    BitConverter.TryWriteBytes(pixel, (ushort)(current.R * 257));
                    BitConverter.TryWriteBytes(pixel[2..], (ushort)(current.G * 257));
                    BitConverter.TryWriteBytes(pixel[4..], (ushort)(current.B * 257));
                    BitConverter.TryWriteBytes(pixel[6..], (ushort)(current.A * 257));
                    break;
            }
        }

        return format switch
        {
            PixelFormat.Rgba32 => Image.ImportPixelBytes<Rgba32>(data, width, height),
            PixelFormat.Bgra32 => Image.ImportPixelBytes<Bgra32>(data, width, height),
            PixelFormat.Rgb24 => Image.ImportPixelBytes<Rgb24>(data, width, height),
            PixelFormat.Rgba64 => Image.ImportPixelBytes<Rgba64>(data, width, height),
            PixelFormat.Gray8 => Image.ImportPixelBytes<Gray8>(data, width, height),
            _ => Image.ImportPixelBytes<Gray16>(data, width, height),
        };
    }

    /// <summary>
    /// Checks an indexed PNG with the reference reader: color type 3, the palette and the alpha values computed from the
    /// pixels by the harness, zero padding bits, and the pixels expanded through the palette.
    /// </summary>
    private static ReferencePng AssertIndexedDecodesIndependently(byte[] png, Image image, IndexedPngExpectation expectation)
    {
        var reference = ReferencePng.Parse(png);
        Assert.Equal(image.Width, reference.Width);
        Assert.Equal(image.Height, reference.Height);
        Assert.Equal((byte)3, reference.ColorType);
        Assert.Equal(expectation.BitDepth, reference.BitDepth);
        string[] expectedTypes = ["IHDR", .. expectation.PaletteChunkTypes, "IDAT", "IEND"];
        Assert.Equal(expectedTypes, reference.ChunkTypes.Where((type, index) => index == 0 || type != "IDAT" || reference.ChunkTypes[index - 1] != "IDAT"));
        Assert.Equal(expectation.Palette.ToArray(), reference.Palette.ToArray());
        Assert.Equal(expectation.Transparency.ToArray(), reference.Transparency.ToArray());
        Assert.True(reference.ArePaddingBitsZero());
        var expected = IndexedPngExpectation.ToRgba8(ImageSnapshots.CaptureFrame(image.Frames[0]));
        var result = PixelBufferComparer.Compare(expected, reference.DecodePixels(), ComparisonPolicy.Exact, $"{image.PixelFormat} indexed PNG decoded by the reference reader");
        Assert.True(result.IsMatch, result.Describe());
        return reference;
    }

    private static void AssertRejected(Image image, string feature)
    {
        using var stream = new TestOutputStream();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new PngEncoder { PixelLayout = PngPixelLayout.Indexed }));
        Assert.Equal(ImageFormat.Png, exception.Format);
        Assert.Equal(feature, exception.Feature);
        Assert.Equal(0, stream.BytesWritten);
    }

    /// <summary>Inflates the image data of a PNG: for each scanline, its filter type byte and its filtered bytes.</summary>
    private static byte[] InflateImageData(ReferencePng reference)
    {
        using var compressed = new MemoryStream([.. reference.GetChunks("IDAT").SelectMany(chunk => chunk.Data.ToArray())]);
        using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
        using var inflated = new MemoryStream();
        inflater.CopyTo(inflated);
        return inflated.ToArray();
    }

    private static int CountAdam7Scanlines(int width, int height)
    {
        (int X0, int Y0, int Dx, int Dy)[] passes = [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];
        var count = 0;
        foreach (var (x0, y0, dx, dy) in passes)
        {
            if (width > x0 && height > y0)
            {
                count += ((height - y0 - 1) / dy) + 1;
            }
        }

        return count;
    }

    private static byte SelectAdaptiveFilter(byte[] row, byte[] previous, int bytesPerPixel)
    {
        // Written from the PNG specification (section 12.8): minimum sum of absolute signed differences, lowest type on ties
        var bestType = 0;
        var bestCost = long.MaxValue;
        for (var type = 0; type <= 4; type++)
        {
            long cost = 0;
            for (var i = 0; i < row.Length; i++)
            {
                int a = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
                int b = previous[i];
                int c = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
                var predictor = type switch
                {
                    0 => 0,
                    1 => a,
                    2 => b,
                    3 => (a + b) / 2,
                    _ => Paeth(a, b, c),
                };

                cost += Math.Abs((int)(sbyte)(byte)(row[i] - predictor));
            }

            if (cost < bestCost)
            {
                bestCost = cost;
                bestType = type;
            }
        }

        return (byte)bestType;

        static int Paeth(int a, int b, int c)
        {
            var p = a + b - c;
            var pa = Math.Abs(p - a);
            var pb = Math.Abs(p - b);
            var pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }
}
