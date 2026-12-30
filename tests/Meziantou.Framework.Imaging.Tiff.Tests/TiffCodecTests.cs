using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Color;
using Meziantou.Framework.Imaging.Tests.Codecs;
using Meziantou.Framework.Imaging.Tests.Conformance.Hardening;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// TIFF and BigTIFF decoding and encoding through the public APIs, on files assembled byte by byte by
/// <see cref="TiffFileBuilder"/> with literal expected pixels: both byte orders, both offset sizes, strips and tiles,
/// samples of 1 to 16 bits, signed and floating-point samples, the supported photometric interpretations and
/// compressions, the predictors, metadata, the rejections of the unsupported variants, and the malformed structures that
/// must not turn into unbounded work.
/// </summary>
/// <remarks>
/// The compressed strips never come from the encoders of the library: LZW and PackBits data is written by the reference
/// encoders of the tests (<see cref="TiffReferenceCodecs"/>) and by the examples of the specifications, CCITT data is
/// spelled out code by code from the tables of ITU-T T.4 and T.6 or was written by libtiff, and JPEG datastreams come
/// from the test-side JPEG encoders (<see cref="JpegTestImage"/>, and <see cref="JpegLosslessTestImage"/> for the
/// lossless ones), whose pixels are computed from the specification. The
/// colors of CMYK pages are checked against the decimal ICC reference of the test harness. Signed and floating-point
/// pages also come from GDAL and libtiff, kept as literal files.
/// </remarks>
public sealed class TiffCodecTests
{
    [Fact]
    public void SettingsHaveDocumentedDefaults()
    {
        var encoder = new TiffEncoder();
        Assert.Equal(ImageFormat.Tiff, encoder.Format);
        Assert.Equal(TiffCompression.Deflate, encoder.Compression);
        Assert.False(encoder.BigTiff);
        Assert.False(encoder.BigEndian);
        Assert.Equal(0, encoder.RowsPerStrip);
        Assert.Equal(TiffPixelLayout.Auto, encoder.PixelLayout);
        Assert.Equal(TiffPredictor.None, encoder.Predictor);
        Assert.Equal(0, encoder.TileWidth);
        Assert.Equal(0, encoder.TileHeight);
        Assert.Equal(90, encoder.JpegQuality);
        Assert.Equal(JpegChromaSubsampling.Auto, encoder.JpegChromaSubsampling);
        Assert.Equal(MetadataHandling.Strict, encoder.MetadataHandling);
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { Compression = (TiffCompression)42 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { PixelLayout = (TiffPixelLayout)42 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { JpegQuality = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { JpegQuality = 101 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { JpegChromaSubsampling = (JpegChromaSubsampling)42 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { RowsPerStrip = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { Predictor = (TiffPredictor)2 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { TileWidth = -16 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { TileWidth = 8 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffEncoder { TileHeight = 17 });
    }

    [Fact]
    public void DetectsClassicAndBigTiffInBothByteOrders()
    {
        Assert.Equal(ImageFormat.Tiff, Image.DetectFormat(Gray(bigEndian: false, bigTiff: false)));
        Assert.Equal(ImageFormat.Tiff, Image.DetectFormat(Gray(bigEndian: true, bigTiff: false)));
        Assert.Equal(ImageFormat.Tiff, Image.DetectFormat(Gray(bigEndian: false, bigTiff: true)));
        Assert.Equal(ImageFormat.Tiff, Image.DetectFormat(Gray(bigEndian: true, bigTiff: true)));

        // A BigTIFF must declare an 8-byte offset size and a zero reserved field
        var broken = Gray(bigEndian: false, bigTiff: true);
        broken[4] = 4;
        Assert.Equal(ImageFormat.Unknown, Image.DetectFormat(broken));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ByteOrderAndOffsetSizeProduceTheSamePixels(bool bigEndian, bool bigTiff)
    {
        var pixels = Decode<Gray8>(Gray(bigEndian, bigTiff));
        Assert.Equal([new Gray8(10), new Gray8(20), new Gray8(30), new Gray8(40), new Gray8(50), new Gray8(60)], pixels);
    }

    [Fact]
    public void WhiteIsZeroInvertsTheSamples()
    {
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            Photometric = 0,
            Samples = [0, 255],
        }).Build();

        Assert.Equal([new Gray8(255), new Gray8(0)], Decode<Gray8>(data));
    }

    [Theory]
    [InlineData(1, 0, false)]
    [InlineData(1, 1, false)]
    [InlineData(1, 1, true)]
    [InlineData(2, 1, false)]
    [InlineData(3, 2, false)]
    [InlineData(3, 2, true)]
    [InlineData(4, 2, false)]
    [InlineData(4, 2, true)]
    public void SamplesLoadedInAnotherPixelFormatAreTheOnesOfThePage(int samplesPerPixel, int photometric, bool tiled)
    {
        // The rows that already are pixels are converted without being expanded first; the others are expanded (inverted or
        // widened).
        const int Width = 37;
        const int Height = 21;
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            SamplesPerPixel = samplesPerPixel,
            Photometric = photometric,
            ExtraSamples = samplesPerPixel is 2 or 4 ? [2] : null,
            RowsPerStrip = 8,
            TileWidth = tiled ? 16 : null,
            TileLength = tiled ? 16 : null,
            Samples = [.. Enumerable.Range(0, Width * Height * samplesPerPixel).Select(i => (byte)((i * 7) + (i / 256)))],
        }).Build();
        using var image = Image.Load(data);
        using var expected = image.CloneAs<Rgba64>();
        using var actual = Image.Load<Rgba64>(data);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                Assert.Equal(expected.Frames[0][x, y], actual.Frames[0][x, y]);
                if (samplesPerPixel >= 3)
                {
                    var sample = ((y * Width) + x) * samplesPerPixel;
                    Assert.Equal((byte)((sample * 7) + (sample / 256)) * 257, actual.Frames[0][x, y].R);
                }
            }
        }
    }

    [Fact]
    public void RgbAndRgbaSamplesDecodeToTheirLosslessRepresentation()
    {
        var rgb = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            SamplesPerPixel = 3,
            Photometric = 2,
            Samples = [1, 2, 3, 4, 5, 6],
        }).Build();

        using (var image = Image.Load(rgb))
        {
            Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
        }

        Assert.Equal([new Rgb24(1, 2, 3), new Rgb24(4, 5, 6)], Decode<Rgb24>(rgb));

        var rgba = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            SamplesPerPixel = 4,
            Photometric = 2,
            ExtraSamples = [2],
            Samples = [1, 2, 3, 4, 5, 6, 7, 8],
        }).Build();

        using (var image = Image.Load(rgba))
        {
            Assert.Equal(PixelFormat.Rgba32, image.PixelFormat);
        }

        Assert.Equal([new Rgba32(1, 2, 3, 4), new Rgba32(5, 6, 7, 8)], Decode<Rgba32>(rgba));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SixteenBitSamplesAreReadInTheByteOrderOfTheFile(bool bigEndian)
    {
        var samples = new ushort[] { 0x0102, 0xFFFE, 0x8000 };
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), samples[i]);
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), samples[i]);
            }
        }

        var data = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec
        {
            Width = 3,
            Height = 1,
            BitsPerSample = 16,
            Samples = bytes,
        }).Build();

        using var image = Image.Load(data);
        Assert.Equal(PixelFormat.Gray16, image.PixelFormat);
        Assert.Equal([new Gray16(0x0102), new Gray16(0xFFFE), new Gray16(0x8000)], Decode<Gray16>(data));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FloatingPointRgbSamplesAreReadInTheByteOrderOfTheFile(bool bigEndian)
    {
        // Rows of 1 to 6 pixels: the last pixel of a row and the others are expanded by different loops
        float[] values = [0.25f, -1.5f, 2e-40f, float.PositiveInfinity, 1, 0, -0f, 3.4e38f, 0.1f, 7, 0.5f, 1e-3f, 42, -2, 0.75f, 0.33f, 9, 1.25f];
        for (var width = 1; width <= 6; width++)
        {
            var bytes = new byte[width * 12];
            for (var i = 0; i < width * 3; i++)
            {
                var bits = BitConverter.SingleToUInt32Bits(values[i]);
                if (bigEndian)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), bits);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), bits);
                }
            }

            var data = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec
            {
                Width = width,
                Height = 1,
                BitsPerSample = 32,
                SamplesPerPixel = 3,
                Photometric = 2,
                SampleFormat = 3,
                Samples = bytes,
            }).Build();

            var expected = Enumerable.Range(0, width).Select(x => new RgbaFloat(values[x * 3], values[(x * 3) + 1], values[(x * 3) + 2], 1)).ToArray();
            Assert.Equal(expected, Decode<RgbaFloat>(data));
        }
    }

    [Fact]
    public void SixteenBitRgbIsWidenedToRgba64BecauseThereIsNoSixteenBitRgbFormat()
    {
        var bytes = new byte[6 * 2];
        for (var i = 0; i < 6; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), (ushort)((i + 1) * 1000));
        }

        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            BitsPerSample = 16,
            SamplesPerPixel = 3,
            Photometric = 2,
            Samples = bytes,
        }).Build();

        Assert.Equal(
            [new Rgba64(1000, 2000, 3000), new Rgba64(4000, 5000, 6000)],
            Decode<Rgba64>(data));
    }

    [Fact]
    public void GrayscaleWithAlphaDecodesToRgba32()
    {
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            SamplesPerPixel = 2,
            Photometric = 1,
            ExtraSamples = [2],
            Samples = [10, 200, 20, 100],
        }).Build();

        Assert.Equal([new Rgba32(10, 10, 10, 200), new Rgba32(20, 20, 20, 100)], Decode<Rgba32>(data));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(1, 8)]
    [InlineData(2, 8)]
    [InlineData(2, 32946)]
    public void StripsAndCompressionProduceTheSamePixels(int rowsPerStrip, int compression)
    {
        var samples = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 3,
            Height = 3,
            RowsPerStrip = rowsPerStrip,
            Compression = compression,
            Samples = samples,
        }).Build();

        Assert.Equal([.. samples.Select(static value => new Gray8(value))], Decode<Gray8>(data));
    }

    [Fact]
    public void TilesAreAssembledAndTheirPaddingIsIgnored()
    {
        // A 20x20 page of 16x16 tiles: four tiles, three of which extend past the edges
        var samples = new byte[20 * 20];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)(i % 251);
        }

        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 20,
            Height = 20,
            TileWidth = 16,
            TileLength = 16,
            Samples = samples,
        }).Build();

        Assert.Equal([.. samples.Select(static value => new Gray8(value))], Decode<Gray8>(data));
    }

    [Fact]
    public void TilesWorkWithDeflateAndThePredictor()
    {
        var samples = new byte[32 * 20 * 3];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)(i * 7 % 256);
        }

        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 32,
            Height = 20,
            SamplesPerPixel = 3,
            Photometric = 2,
            TileWidth = 16,
            TileLength = 16,
            Compression = 8,
            Predictor = 2,
            Samples = samples,
        }).Build();

        var expected = new Rgb24[32 * 20];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = new Rgb24(samples[i * 3], samples[(i * 3) + 1], samples[(i * 3) + 2]);
        }

        Assert.Equal(expected, Decode<Rgb24>(data));
    }

    [Fact]
    public void TheHorizontalPredictorIsUndoneForEightAndSixteenBitSamples()
    {
        var eightBit = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 4,
            Height = 2,
            Compression = 8,
            Predictor = 2,
            Samples = [10, 20, 30, 40, 200, 100, 50, 25],
        }).Build();

        Assert.Equal(
            [new Gray8(10), new Gray8(20), new Gray8(30), new Gray8(40), new Gray8(200), new Gray8(100), new Gray8(50), new Gray8(25)],
            Decode<Gray8>(eightBit));

        var values = new ushort[] { 1000, 1001, 60000, 5 };
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        }

        var sixteenBit = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 4,
            Height = 1,
            BitsPerSample = 16,
            Compression = 8,
            Predictor = 2,
            Samples = bytes,
        }).Build();

        Assert.Equal([.. values.Select(static value => new Gray16(value))], Decode<Gray16>(sixteenBit));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(1, 3)]
    [InlineData(1, 99)]
    [InlineData(32773, 2)]
    [InlineData(32773, 3)]
    public void ThePredictorIsIgnoredWithoutLzwOrDeflate(int compression, int predictor)
    {
        // TIFF 6.0 section 14 defines the tag for the LZW compression only (Deflate came later): the samples of the other
        // compressions are stored as they are, which is what libtiff, ImageMagick and Apple ImageIO read
        byte[] samples = [10, 20, 30, 40, 200, 100, 50, 25];
        foreach (var tiled in new[] { false, true })
        {
            var gray = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 4, Height = 2, Compression = compression, Predictor = predictor, TileWidth = tiled ? 16 : null, TileLength = tiled ? 16 : null, Samples = samples }).Build();
            Assert.Equal(Grays(samples), Decode<Gray8>(gray));
        }

        // Samples the predictor is not defined for
        var bilevel = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 4, Height = 1, BitsPerSample = 1, Compression = compression, Predictor = predictor, Samples = [0b1010_0000] }).Build();
        Assert.Equal(Grays(255, 0, 255, 0), Decode<Gray8>(bilevel));

        // Floating-point samples
        float[] values = [0.5f, 0.25f, 1f, 0.75f];
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 4, Height = 1, BitsPerSample = 32, SampleFormat = 3, Compression = compression, Predictor = predictor, Samples = [.. values.SelectMany(BitConverter.GetBytes)] }).Build();
        using var image = Image.Load<RgbaFloat>(data);
        Assert.Equal(values, [.. Enumerable.Range(0, 4).Select(x => image.Frames[0][x, 0].R)]);
    }

    [Fact]
    public void ResolutionAndOrientationAreReportedAsMetadataAndNeverApplied()
    {
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            Orientation = 6,
            Resolution = new TiffResolutionSpec(300, 600, 1, 2),
            Samples = [1, 2],
        }).Build();

        using var image = Image.Load(data);
        Assert.Equal(new Size(2, 1), image.Size);
        Assert.Equal(ExifOrientation.RightTop, image.Metadata.Orientation);
        Assert.Equal(300, image.Metadata.Resolution!.HorizontalDpi);
        Assert.Equal(600, image.Metadata.Resolution.VerticalDpi);

        // A resolution in centimeters is converted to dots per inch
        var centimeters = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            Resolution = new TiffResolutionSpec(100, 100, 1, 3),
            Samples = [1, 2],
        }).Build();

        using var metric = Image.Load(centimeters);
        Assert.Equal(254, metric.Metadata.Resolution!.HorizontalDpi);
    }

    [Fact]
    public void IdentifyReportsTheFirstPageAndNeverTurnsPagesIntoFrames()
    {
        var data = TwoPages();
        var header = Image.Identify(data);
        Assert.Equal(ImageFormat.Tiff, header.Format);
        Assert.Equal(new Size(2, 1), header.Size);
        Assert.Equal(1, header.FrameCount);
        Assert.False(header.IsAnimated);
        Assert.Null(header.CollectionEntryCount);

        var full = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.Equal(2, full.CollectionEntryCount);
        Assert.Equal(1, full.FrameCount);
    }

    [Fact]
    public void LoadDecodesTheFirstPageOnly()
    {
        using var image = Image.Load(TwoPages());
        Assert.Equal(new Size(2, 1), image.Size);
        Assert.Equal(1, image.Frames.Count);
        Assert.False(image.IsAnimated);
    }

    [Fact]
    public void TheCollectionExposesEveryPageWithItsOwnSizeAndPixelFormat()
    {
        using var collection = ImageCollection.Load(TwoPages());
        Assert.Equal(ImageFormat.Tiff, collection.Format);
        Assert.Equal(ImageCollectionKind.Pages, collection.Kind);
        Assert.Equal(2, collection.Count);
        Assert.Equal(new Size(2, 1), collection[0].Size);
        Assert.Equal(PixelFormat.Gray8, collection[0].PixelFormat);
        Assert.Equal(new Size(3, 2), collection[1].Size);
        Assert.Equal(PixelFormat.Rgb24, collection[1].PixelFormat);

        using var page1 = collection[1].Decode();
        Assert.Equal(new Size(3, 2), page1.Size);
        Assert.Equal(PixelFormat.Rgb24, page1.PixelFormat);
        Assert.Equal(1, page1.Frames.Count);
        Assert.False(page1.IsAnimated);
    }

    [Fact]
    public void ExtractingOnePageDoesNotReadTheOtherPages()
    {
        // A tiny first page followed by a large one: neither describing the document nor decoding the first page may
        // read the samples of the second
        var large = new byte[200 * 200 * 3];
        for (var i = 0; i < large.Length; i++)
        {
            large[i] = (byte)i;
        }

        var data = new TiffFileBuilder()
            .AddPage(new TiffPageSpec { Width = 2, Height = 1, Samples = [7, 9] })
            .AddPage(new TiffPageSpec { Width = 200, Height = 200, SamplesPerPixel = 3, Photometric = 2, Samples = large })
            .Build();

        using var stream = new CountingStream(data);
        using var collection = ImageCollection.Load(stream);
        Assert.Equal(2, collection.Count);
        var afterLoad = stream.BytesRead;
        using (var page = collection[0].Decode())
        {
            Assert.Equal(new Size(2, 1), page.Size);
        }

        var total = stream.BytesRead;
        Assert.True(afterLoad < 1024, $"Describing the document read {afterLoad} of {data.Length} bytes.");
        Assert.True(total < 1024, $"Describing the document and decoding its first page read {total} of {data.Length} bytes.");

        // The second page is read only when it is asked for
        using var second = collection[1].Decode();
        Assert.True(stream.BytesRead > large.Length, "Decoding the large page must read its samples.");
    }

    [Theory]
    [InlineData(32771, "compression 32771")]
    [InlineData(34713, "compression 34713")]
    public void UnsupportedCompressionIsRecognizedAndRejected(int compression, string name)
    {
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            Compression = compression,
            Samples = [1, 2],
        }).Build();

        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data));
        Assert.Contains(name, exception.Message, StringComparison.Ordinal);
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"Compression: {compression}"), exception.Feature);
    }

    [Fact]
    public void CieLabPagesOfPillowAreConvertedLikeLittleCms()
    {
        // Pillow 11.3 wrote this 23x7 CIELab page (8 bits, signed a* and b*, no WhitePoint, the Lab identity profile of
        // LittleCMS embedded) from sRGB colors converted by LittleCMS 2 through ImageCms (D50, relative colorimetric). The
        // reference is LittleCMS converting the page back to sRGB without its 8-bit optimizations (cmsFLAGS_NOOPTIMIZE)
        var data = Convert.FromHexString("49492A00080000000B000001040001000000170000000101040001000000070000000201030003000000920000000301030001000000010000000601030001000000080000001101040001000000D40200001501030001000000030000001601040001000000070000001701040001000000E30100001C0103000100000001000000738707003C02000098000000000000000800080008000000023C6C636D7302100000616273744C6162204C61622007EA000B00080006000F003B616373704150504C0000000000000000000000000000000000000000000000000000F6D6000100000000D32D6C636D7300000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000564657363000000C00000009C637072740000015C0000002177747074000001800000001463686164000001940000002C41324230000001C00000007C6465736300000000000000164C6162206964656E74697479206275696C742D696E000000000000000016004C006100620020006900640065006E00740069007400790020006200750069006C0074002D0069006E00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000074657874000000004E6F20636F707972696768742C2075736520667265656C790000000058595A20000000000000F6D6000100000000D32D7366333200000000000100050000000300000009000000060000FFF80000000300000003FFFFFFFB0001003F6D6674320000000003030200000100000000000000000000000000000001000000000000000000000000000000010000000200020000FFFF0000FFFF0000FFFF00000000000000000000FFFF0000FFFF00000000FFFFFFFFFFFF00000000FFFF0000FFFFFFFFFFFF0000FFFFFFFFFFFF0000FFFF0000FFFF0000FFFF000000201FD04A36AD45210D6432DF8545B98B3A17640AC263E01D78F7EE9212C597FD1FAE10F4BA0D46A8CF0DB9E3E1BEC933CFD90AD9D34EE9DF338A56C91410DC3D2BB642E51359FEE2761CB97801159116E99D113FB31E1C9EEDD6A1CD2BB2DE00BCD546CDE22AE0F502EBF04FE1BD1D18160B3B28DD603DB8643019803EEC903E4456EFF2700CC584D22395E4F59FD83EB0E521C4F9F7CFF347E20225D7D6E9DBBB384D3EB14B3113693FE48950BD8F491C5519BA52F3176B0BE98824C18E141DA725F2B5234795D805A9F0D8C0C130CFCF06D8C34CE7CF2E764EB87A47179554EA2FF70C4C13DC6D2DB57018138B2AE799284078E1FA8DFACD90DA25A4EFF9AFE843C1F627D608FEC2BC3CD0C615D9BB4F2D1CCF5535AC511D096F2FDD7D2C399537147207C271DE1C86F4EE90EB3BA3F91DBA0DF3C60946B5CD0CC6E1E0CBC732DBD709E5D04F7248EC9057C4240CDB4929B5470D1567FCE28319B985FD139D13E8A90D3EBE1B1AABEBD6AECA2ABFDCFFC9D248D9DF29ECF201F7ED4E3531AE25120A4726DB6A3BB56E2D158A3CE9983B4365ECF17E09C581ED20A3E2F5ACD540BCE220D1F7F6DBF047EEFE23DBB44F2D2AD1553FAE53300D713EE07F3D3D9747186216BA61F0167908E89521C09A101BB222F193CA2FA3D604B6EED8BBD52D");
        var info = Image.Identify(data);
        Assert.Equal(ImageColorModel.CieLab, info.ColorModel);
        Assert.Equal(PixelFormat.Rgb24, info.PixelFormat);

        // Like CMYK samples, the colors are only loaded with an explicit conversion
        Assert.Equal("PhotometricInterpretation: 8 without color conversion", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data)).Feature);

        using var image = Image.Load(data, new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default });
        Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
        Assert.Equal(IccProfile.Srgb.Data.ToArray(), image.Metadata.IccProfile?.Data.ToArray());
        var expected = Convert.FromHexString("000000240D66481BCB6F272E943394B940F9DF4E5F005BC32868284E758D7282F2978F57BC9DBDE0A9210BB6862EC2EA51D05075DDB59BEA1BBEF77FE501E30B11482E1EAD0C471E3055825661E77B6E4CA07BB1C38814E9967A05A2E035AF4558BCA97CC90FA2D675C7E3D8EBF03C0DFDA2360A095A176D8123D1A43137CA3E9CEF4C001657653765CB1A8E3A3A9B9F61A80285B56AA9C2CECECF33F5DC971CE9FC3BF6626401C788102BAD1E91D32AF7F7365B1C45C1405126665E898A6BEEB07854D585B9FA921E1E9F8244ACE925D55845E2BC6CEF1F91FC86B508EADA1750FF23B624301B4A3D7F6D49E493574AB864AFDE7114057E79268BDD4B984272A5A896B20EBBBF70DFCCD508D93C2FE6A04FF3042B1C745229D976363E9B43A2C15009E65D6D096AD330773754849C7891009D9E66C3ABCBE8B83014C59634D2FA59DF607AECC4A2F92BC7038EEA16F3102059372CBC5B3A223963905D70F6817D5BA78AC0CB9726F0A4891AB0EE38BE545ECBB984D81DA8E583CDF2E7F3FF4E180DB23E191862277C8533E1AC4146D24DABF659101867753F74DB65813F43AAAD69B7128AC478B2D1DED7DE41FBECA823F8084504716B10D68F1E3BB32DA0D83906FE466A2553CF4860346E6D99917AFEB78763DC93C708A12C26AF924DBBF770C85B");
        var actual = GetBytes(image);
        Assert.HasCount(expected.Length, actual);
        Assert.InRange(expected.Zip(actual, (left, right) => Math.Abs(left - right)).Max(), 0, 1);
    }

    [Theory]
    [InlineData(8, 8, false, false)]
    [InlineData(8, 8, true, false)]
    [InlineData(8, 8, false, true)]
    [InlineData(9, 8, false, false)]
    [InlineData(9, 8, true, true)]
    [InlineData(8, 16, false, false)]
    [InlineData(8, 16, true, true)]
    public void CieLabSamplesAreConvertedFromTheirEncoding(int photometric, int bits, bool alpha, bool planar)
    {
        // Colors spread over the L*a*b* space, many of them outside the gamut of sRGB: CIELab stores a* and b* as two's
        // complement integers (8 bits) or 1/256 units (16 bits), ICCLab as 8-bit integers offset by 128 (TIFF 6.0
        // section 23 and Adobe's TIFF technical notes). The reference is the public CieLab conversion to sRGB
        const int Width = 11;
        const int Height = 5;
        var samplesPerPixel = alpha ? 4 : 3;
        var colors = new List<(CieLab Color, int Alpha)>();
        var samples = new List<byte>();
        for (var i = 0; i < Width * Height; i++)
        {
            var l = (i * 37) % 101;
            var a = ((i * 53) % 255) - 128;
            var b = ((i * 29) % 255) - 128;
            var opacity = (i * 71) % 256;
            if (bits == 8)
            {
                var lightness = (byte)(((l * 255) + 50) / 100);
                colors.Add((new CieLab(lightness * 100 / 255.0, a, b), opacity));
                samples.Add(lightness);
                samples.Add((byte)(photometric == 8 ? (sbyte)a : a + 128));
                samples.Add((byte)(photometric == 8 ? (sbyte)b : b + 128));
                if (alpha)
                {
                    samples.Add((byte)opacity);
                }
            }
            else
            {
                // A fraction of a* and b*, and a lightness that 8 bits cannot store
                var lightness = (ushort)((l * 655) + (i % 7));
                var fineA = (short)((a * 256) + (i * 13 % 256));
                var fineB = (short)((b * 256) + (i * 7 % 256));
                colors.Add((new CieLab(lightness * 100.0 / 65535, fineA / 256.0, fineB / 256.0), opacity * 257));
                foreach (var value in alpha ? [lightness, (ushort)fineA, (ushort)fineB, (ushort)(opacity * 257)] : new[] { lightness, (ushort)fineA, (ushort)fineB })
                {
                    samples.Add((byte)value);
                    samples.Add((byte)(value >> 8));
                }
            }
        }

        var page = new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = samplesPerPixel, BitsPerSample = bits, Photometric = photometric, Compression = 5, Predictor = 2, RowsPerStrip = 2, PlanarConfiguration = planar ? 2 : null, ExtraSamples = alpha ? [2] : null, Samples = [.. samples] };
        var data = new TiffFileBuilder().AddPage(page).Build();
        Assert.Equal(ImageColorModel.CieLab, Image.Identify(data).ColorModel);
        using var image = Image.Load(data, new ImageDecodeOptions { CieLabConversion = new CieLabConversionOptions() });
        Assert.Equal(bits == 8 ? alpha ? PixelFormat.Rgba32 : PixelFormat.Rgb24 : alpha ? PixelFormat.Rgba64 : PixelFormat.Rgb48, image.PixelFormat);
        using var converted = image.CloneAs<Rgba64>();
        var maxError = 0;
        for (var i = 0; i < colors.Count; i++)
        {
            var (color, opacity) = colors[i];
            var pixel = converted.Frames[0][i % Width, i / Width];
            var reference = color.ToRgba64();
            maxError = Math.Max(maxError, Math.Max(Math.Abs(pixel.R - reference.R), Math.Max(Math.Abs(pixel.G - reference.G), Math.Abs(pixel.B - reference.B))));
            Assert.Equal(alpha ? bits == 8 ? opacity * 257 : opacity : ushort.MaxValue, pixel.A);
        }

        // CieLab rounds the white of D50 differently from the connection space of ICC profiles (0.9642, 1, 0.8249)
        Assert.InRange(maxError, 0, bits == 8 ? 257 : 40);
    }

    [Fact]
    public void CieLabColorsAreRelativeToTheWhitePointOfThePage()
    {
        // The colors relative to the D65 white of the page are adapted to D50 with the Bradford transform, so the white of
        // the page (L* = 100, no chroma) stays white, and a color differs from the same L*a*b* values relative to D50
        byte[] Page(bool d65)
        {
            var page = new TiffPageSpec { Width = 2, Height = 1, SamplesPerPixel = 3, Photometric = 8, Samples = [255, 0, 0, 153, 40, unchecked((byte)-30)] };
            if (d65)
            {
                page.ExtraFields.Add(new TiffFieldSpec(318, 5, [3127, 10000, 3290, 10000]));
            }

            return new TiffFileBuilder().AddPage(page).Build();
        }

        var options = new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default };
        using var relativeToD65 = Image.Load<Rgba64>(Page(d65: true), options);
        using var relativeToD50 = Image.Load<Rgba64>(Page(d65: false), options);
        Assert.Equal(new Rgba64(65535, 65535, 65535), relativeToD65.Frames[0][0, 0]);
        Assert.Equal(new Rgba64(65535, 65535, 65535), relativeToD50.Frames[0][0, 0]);

        var white = new CieXyz(0.3127 / 0.3290, 1, (1 - 0.3127 - 0.3290) / 0.3290);
        var color = new CieLab(60, 40, -30);
        AssertClose(color.ToXyz(white).Adapt(white, CieXyz.D50).ToRgba64(), relativeToD65.Frames[0][1, 0]);
        AssertClose(color.ToRgba64(), relativeToD50.Frames[0][1, 0]);
        Assert.True(Math.Abs(relativeToD65.Frames[0][1, 0].R - relativeToD50.Frames[0][1, 0].R) > 1000, "The white point changes the colors.");

        static void AssertClose(Rgba64 expected, Rgba64 actual)
        {
            Assert.InRange(Math.Abs(expected.R - actual.R), 0, 160);
            Assert.InRange(Math.Abs(expected.G - actual.G), 0, 160);
            Assert.InRange(Math.Abs(expected.B - actual.B), 0, 160);
        }

        var invalid = new TiffPageSpec { Width = 1, Height = 1, SamplesPerPixel = 3, Photometric = 8, Samples = [255, 0, 0] };
        invalid.ExtraFields.Add(new TiffFieldSpec(318, 5, [7, 10, 5, 10]));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(new TiffFileBuilder().AddPage(invalid).Build()));
    }

    [Fact]
    public void CieLabConversionUsesItsDestinationAndItsOptions()
    {
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 2, Height = 1, SamplesPerPixel = 3, Photometric = 8, Samples = [128, 100, 156, 200, 20, 236] }).Build();
        var destination = IccProfile.DisplayP3;
        using var image = Image.Load(data, new ImageDecodeOptions { CieLabConversion = new CieLabConversionOptions { DestinationProfile = destination, Transform = new IccColorTransformOptions { BlackPointCompensation = false } } });
        Assert.Equal(destination.Data.ToArray(), image.Metadata.IccProfile?.Data.ToArray());

        // The same colors, converted to sRGB then to Display P3
        using var srgb = Image.Load(data, new ImageDecodeOptions { CieLabConversion = new CieLabConversionOptions { Transform = new IccColorTransformOptions { BlackPointCompensation = false } } });
        Assert.NotEqual(GetBytes(srgb), GetBytes(image));
        Assert.Throws<ArgumentException>(() => new CieLabConversionOptions { DestinationProfile = IccProfile.Cgats001CompatibleCmyk });

        // Through ImageCollection too
        using var collection = ImageCollection.Load(data);
        Assert.Equal(ImageColorModel.CieLab, collection[0].ColorModel);
        using var page = collection[0].Decode(new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default });
        Assert.Equal(GetBytes(Image.Load(data, new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default })), GetBytes(page));
    }

    [Fact]
    public void UnsupportedCieLabLayoutsAreRejected()
    {
        byte[] Page(int photometric, int samplesPerPixel, int bits, int compression = 1)
            => new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 1, Height = 1, SamplesPerPixel = samplesPerPixel, BitsPerSample = bits, Photometric = photometric, Compression = compression, EncodedBlocks = compression == 1 ? null : [[0]], Samples = new byte[((samplesPerPixel * bits) + 7) / 8] }).Build();

        Assert.Equal("BitsPerSample: 16", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(9, 3, 16))).Feature);
        Assert.Equal("BitsPerSample: 4", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(8, 3, 4))).Feature);
        Assert.Equal("BitsPerSample: 4", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(10, 1, 4))).Feature);
        Assert.Equal("Compression: JPEG with this sample layout", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(8, 3, 8, compression: 7))).Feature);
        Assert.Equal("Compression: JPEG with this sample layout", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(10, 3, 8, compression: 6))).Feature);
        Assert.Equal("ExtraSamples: several extra channels", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(8, 5, 8))).Feature);
        Assert.Equal("PhotometricInterpretation: 10 without color conversion", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(10, 3, 8))).Feature);
    }

    [Theory]
    [InlineData(8, false, false)]
    [InlineData(8, true, true)]
    [InlineData(16, false, true)]
    [InlineData(16, true, false)]
    public void ItuLabSamplesEncodeTheRangesOfTheirComponents(int bits, bool alpha, bool customRanges)
    {
        // Each sample of ITULab is a linear encoding of a range of its component (RFC 2301, section 6.2.3): the sample 0 is
        // the minimum, the largest sample the maximum. The default ranges are those of ITU-T T.42 (RFC 3949, section 6.2.3):
        // L* from 0 to 100, a* spans 170 from -170 * 2^(n-1) / (2^n - 1), b* spans 200 from -200 * 3 * 2^(n-3) / (2^n - 1).
        // The reference is the public CieLab conversion to sRGB
        const int Width = 9;
        const int Height = 4;
        int[] customValues = [10, 90, 60, -60, -100, 100];
        double[] ranges = customRanges ? [.. customValues] : bits == 8 ? [0, 100, -21760d / 255, 21590d / 255, -19200d / 255, 31800d / 255] : [0, 100, -5570560d / 65535, 5570390d / 65535, -4915200d / 65535, 8191800d / 65535];
        var max = (1 << bits) - 1;
        var samplesPerPixel = alpha ? 4 : 3;
        var colors = new List<(CieLab Color, int Alpha)>();
        var samples = new List<byte>();
        for (var i = 0; i < Width * Height; i++)
        {
            var codes = new[] { (i * 37 * max / 35) % (max + 1), (i * 53 * max / 70) % (max + 1), (i * 29 * max / 50) % (max + 1) };
            var opacity = (i * 71) % 256 * (bits == 8 ? 1 : 257);
            colors.Add((new CieLab(Decode(codes[0], 0), Decode(codes[1], 2), Decode(codes[2], 4)), opacity));
            foreach (var value in alpha ? [.. codes, opacity] : codes)
            {
                samples.Add((byte)value);
                if (bits == 16)
                {
                    samples.Add((byte)(value >> 8));
                }
            }
        }

        double Decode(int code, int component) => ranges[component] + (code * (ranges[component + 1] - ranges[component]) / max);

        var page = new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = samplesPerPixel, BitsPerSample = bits, Photometric = 10, Compression = 8, RowsPerStrip = 3, ExtraSamples = alpha ? [2] : null, Samples = [.. samples] };
        if (customRanges)
        {
            // The ranges of the alpha sample are not read; a decreasing range is valid
            page.ExtraFields.Add(TiffFieldSpec.SignedRationals(433, alpha ? [.. customValues, 0, 1] : customValues));
        }

        var data = new TiffFileBuilder().AddPage(page).Build();
        Assert.Equal(ImageColorModel.CieLab, Image.Identify(data).ColorModel);
        using var image = Image.Load(data, new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default });
        Assert.Equal(bits == 8 ? alpha ? PixelFormat.Rgba32 : PixelFormat.Rgb24 : alpha ? PixelFormat.Rgba64 : PixelFormat.Rgb48, image.PixelFormat);
        using var converted = image.CloneAs<Rgba64>();
        var maxError = 0;
        for (var i = 0; i < colors.Count; i++)
        {
            var (color, opacity) = colors[i];
            var pixel = converted.Frames[0][i % Width, i / Width];
            var reference = color.ToRgba64();
            maxError = Math.Max(maxError, Math.Max(Math.Abs(pixel.R - reference.R), Math.Max(Math.Abs(pixel.G - reference.G), Math.Abs(pixel.B - reference.B))));
            Assert.Equal(alpha ? bits == 8 ? opacity * 257 : opacity : ushort.MaxValue, pixel.A);
        }

        // CieLab rounds the white of D50 differently from the connection space of ICC profiles (0.9642, 1, 0.8249)
        Assert.InRange(maxError, 0, bits == 8 ? 257 : 40);
    }

    [Fact]
    public void MalformedItuLabRangesAreReported()
    {
        byte[] Page(TiffFieldSpec decode)
        {
            var page = new TiffPageSpec { Width = 1, Height = 1, SamplesPerPixel = 3, Photometric = 10, Samples = [1, 2, 3] };
            page.ExtraFields.Add(decode);
            return new TiffFileBuilder().AddPage(page).Build();
        }

        // Too few values, too many, another type, a zero denominator, a value that is no component of a color
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Page(TiffFieldSpec.SignedRationals(433, [0, 100, -85, 85]))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Page(TiffFieldSpec.SignedRationals(433, [.. Enumerable.Repeat(1, 13)]))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Page(TiffFieldSpec.Shorts(433, [0, 100, 0, 85, 0, 125]))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Page(new TiffFieldSpec(433, 10, [0, 1, 100, 0, 0, 1, 1, 1, 0, 1, 1, 1]))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Page(TiffFieldSpec.SignedRationals(433, [0, 100, -85, 85, -75, 5000]))));

        // A RATIONAL field is read too: its ranges are not negative
        Image.Identify(Page(new TiffFieldSpec(433, 5, [0, 1, 100, 1, 0, 1, 85, 1, 0, 1, 125, 1])));
    }

    [Theory]
    [InlineData(8, 8, false)]
    [InlineData(9, 8, true)]
    [InlineData(8, 16, true)]
    [InlineData(10, 8, false)]
    [InlineData(10, 16, true)]
    public void LightnessOnlyLabPagesHaveNeutralColors(int photometric, int bits, bool alpha)
    {
        // A page that stores the lightness only (TIFF 6.0 section 23) has the colors of the same lightness with a* and b* 0:
        // the page of three samples whose a* and b* are 0 (in the encoding of each photometric interpretation)
        const int Width = 13;
        const int Height = 3;
        var max = (1 << bits) - 1;
        var lightnessOnly = new List<byte>();
        var neutral = new List<byte>();
        for (var i = 0; i < Width * Height; i++)
        {
            var lightness = i * max / ((Width * Height) - 1);
            var opacity = (i * 71) % (max + 1);

            // a* and b* 0: 0 for CIELab, half of the range for ICCLab, the sample 0 for ITULab with ranges that start at 0
            // (the default ones have no sample for 0)
            var (a, b) = photometric == 9 ? (1 << (bits - 1), 1 << (bits - 1)) : (0, 0);

            Add(lightnessOnly, alpha ? [lightness, opacity] : [lightness]);
            Add(neutral, alpha ? [lightness, a, b, opacity] : [lightness, a, b]);
        }

        void Add(List<byte> samples, int[] values)
        {
            foreach (var value in values)
            {
                samples.Add((byte)value);
                if (bits == 16)
                {
                    samples.Add((byte)(value >> 8));
                }
            }
        }

        byte[] Page(List<byte> samples, int samplesPerPixel)
        {
            var page = new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = samplesPerPixel, BitsPerSample = bits, Photometric = photometric, ExtraSamples = alpha ? [2] : null, Samples = [.. samples] };
            if (photometric == 10)
            {
                page.ExtraFields.Add(TiffFieldSpec.SignedRationals(433, samplesPerPixel < 3 ? [0, 100] : [0, 100, 0, 10, 0, 10]));
            }

            return new TiffFileBuilder().AddPage(page).Build();
        }

        var data = Page(lightnessOnly, alpha ? 2 : 1);
        var info = Image.Identify(data);
        Assert.Equal(ImageColorModel.CieLab, info.ColorModel);
        var options = new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default };
        using var image = Image.Load(data, options);
        using var reference = Image.Load(Page(neutral, alpha ? 4 : 3), options);
        Assert.Equal(reference.PixelFormat, image.PixelFormat);

        Assert.Equal(GetBytes(reference), GetBytes(image));

        // The colors are neutral: the three components of each pixel are within the rounding of the conversion
        using var converted = image.CloneAs<Rgba64>();
        for (var i = 0; i < Width * Height; i++)
        {
            var pixel = converted.Frames[0][i % Width, i / Width];
            Assert.InRange(Math.Max(Math.Abs(pixel.R - pixel.G), Math.Abs(pixel.G - pixel.B)), 0, 300);
        }

        AssertRegionsAreCropsOfTheFullDecode(data, options);
    }

    [Fact]
    public void JpegCompressedItuLabPagesHoldTheSamplesInTheirComponents()
    {
        // TIFF-FX (RFC 2301) codes ITULab data with JPEG, without color transformation: a lossless datastream (written by
        // the test-side encoder, independent of the library) holds the samples exactly in its components, so the page
        // decodes as the uncompressed page of the same samples
        const int Width = 19;
        const int Height = 11;
        var datastream = JpegLosslessTestImage.CreateRandom(Width, Height, [(1, 1), (1, 1), (1, 1)], precision: 8, seed: 42);
        var samples = datastream.GetStoredSamples().Select(sample => (byte)sample).ToArray();
        var compressed = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 3, Photometric = 10, Compression = 7, EncodedBlocks = [datastream.Encode()], Samples = [] }).Build();
        var uncompressed = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 3, Photometric = 10, Samples = samples }).Build();
        var options = new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default };
        Assert.Equal(Decode<Rgb24>(uncompressed, options), Decode<Rgb24>(compressed, options));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(32803)]
    public void UnsupportedPhotometricInterpretationsAreRejected(int photometric)
    {
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            Photometric = photometric,
            Samples = [1, 2],
        }).Build();

        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data));
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"PhotometricInterpretation: {photometric}"), exception.Feature);
    }

    [Fact]
    public void FloatingPointSamplesOfEightBitsAndUnusualDepthsAreRejected()
    {
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            SampleFormat = 3,
            Samples = [1, 2],
        }).Build()));

        // Sample widths no working pixel format stores exactly, and widths a photometric interpretation is not read with
        foreach (var (bits, photometric, samplesPerPixel) in new[] { (3, 1, 1), (12, 1, 1), (32, 1, 1), (4, 2, 3), (1, 2, 3) })
        {
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec
            {
                Width = 8,
                Height = 1,
                BitsPerSample = bits,
                SamplesPerPixel = samplesPerPixel,
                Photometric = photometric,
                Samples = new byte[8 * samplesPerPixel * 4],
            }).Build()));
            Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"BitsPerSample: {bits}"), exception.Feature);
        }

        // An alpha channel next to packed grayscale samples
        var alpha = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 4,
            Height = 1,
            BitsPerSample = 4,
            SamplesPerPixel = 2,
            ExtraSamples = [2],
            Samples = [1, 2, 3, 4],
        }).Build()));
        Assert.Equal("ExtraSamples: alpha with this sample layout", alpha.Feature);
    }

    /// <summary>
    /// The pages of separate planes of <see cref="CreatePlanarPageSpec"/>: every sample layout with several samples,
    /// strips and tiles (with partial tiles on the right and bottom edges), every lossless compression, both predictors
    /// and both byte orders.
    /// </summary>
    public static TheoryData<string> PlanarPages =>
    [
        "gray-alpha-8-uncompressed-strips", "gray-alpha-16-deflate-predictor-tiles-big-endian", "rgb-8-lzw-predictor-strips",
        "rgb-8-packbits-tiles", "rgb-16-uncompressed-tiles-big-endian", "rgba-8-deflate-tiles", "rgba-16-lzw-predictor-strips",
        "rgb-signed-16-deflate-predictor-strips", "rgba-float-32-deflate-float-predictor-tiles", "gray-alpha-half-16-lzw-float-predictor-strips",
        "rgb-float-24-uncompressed-strips", "cmyk-8-lzw-predictor-tiles", "cmyk-alpha-16-deflate-strips",
        "ycbcr-8-lzw-strips", "ycbcr-8-packbits-tiles-big-endian", "lab-8-deflate-predictor-tiles", "lab-alpha-16-lzw-strips",
    ];

    [Theory]
    [MemberData(nameof(PlanarPages))]
    public void SeparatePlanesDecodeToThePixelsOfChunkySamples(string name)
    {
        // The planes hold the samples of the chunky page, each compressed and predicted on its own by the reference codecs
        var bigEndian = name.EndsWith("-big-endian", StringComparison.Ordinal);
        var options = name.StartsWith("cmyk-", StringComparison.Ordinal) ? InkOptions : name.StartsWith("lab-", StringComparison.Ordinal) ? new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default } : ImageDecodeOptions.Default;
        var chunky = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(CreatePlanarPageSpec(name, planar: false)).Build();
        var planar = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(CreatePlanarPageSpec(name, planar: true)).Build();
        using var expected = Image.Load(chunky, options);
        using var actual = Image.Load(planar, options);
        Assert.Equal(expected.PixelFormat, actual.PixelFormat);
        Assert.Equal(GetBytes(expected), GetBytes(actual));

        // Identification describes the page as it does the chunky one
        var info = Image.Identify(planar);
        Assert.Equal(Image.Identify(chunky).ColorModel, info.ColorModel);
        Assert.Equal(actual.Size, info.Size);

        // The planes of a page of a document, and of a page read from a stream, are decoded the same way
        using var document = ImageCollection.Load(planar);
        using var page = document[0].Decode(options);
        Assert.Equal(GetBytes(expected), GetBytes(page));
        using var stream = new MemoryStream(planar, writable: false);
        using var streamed = Image.Load(stream, options);
        Assert.Equal(GetBytes(expected), GetBytes(streamed));
    }

    [Fact]
    public void OneSampleIsOnePlaneHoweverItIsCalled()
    {
        Assert.Equal(Grays(1, 2), Decode<Gray8>(new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            PlanarConfiguration = 2,
            Samples = [1, 2],
        }).Build()));
    }

    /// <summary>
    /// Pages of separate planes written by libtiff 4.7.2 (<c>tiffcp -p separate</c>) and GDAL 3.13.0
    /// (<c>gdal_translate -co INTERLEAVE=BAND</c>, the <c>ghcr.io/osgeo/gdal:ubuntu-small-3.13.0</c> image) from chunky
    /// 20x18 pages of the pixels of <see cref="CreatePlanarReferencePixels"/>. libtiff only separates 8-bit samples, so the
    /// 16-bit and floating-point pages come from GDAL.
    /// </summary>
    private static readonly (string Name, PixelFormat Format, string File)[] PlanarReferenceFileCases =
    [
        ("libtiff, RGBA, LZW, predictor, 16x16 tiles", PixelFormat.Rgba32, "49492A0086040000800001B03824160C07834260A0E854342B0D85072210911C4E0C2A8B4146319820E239031FC7C1A469113644549116E4462911A6450180002050382416040384426150B0001A1D0F8844400098A4562D1700032351B8E474000F9048645230004A4D27944A40015964B65D2F0006265339A4D4001B9C4E6753B0007A7D3FA05040021A25168D4700092954BA65340027A8546A553000AAAD57AC564002DAE576BD5F8080803FDEB03824160D0283426090885426190D82C3E21038944E2B108BC36330A8DC3A27078FC46430B91C524AF58EC1A020800002303824160C1D834260A3A85434AF0D851D2210948C4E0CAE8B4159719823A2390302C7C2222910FE445C911E64496912CE4501803401B03268460D0784045AF030698E130F6F430F30F84B96188F8A421D90C52C660EF3862EE3D067D431A3230880618E79402218FD9403E18139405A182994076183F940921855940AE186B940CA1881940E6189794404800020400220460D07840446003860A2130F3001A240C87C2520098C3C22B08600323CD48DC1DE00F922E243061004A549C93844A015982025A800C4D4C92D5806E744896B803D3F164B42021A20425A4012525E92D3809E9CD896A8055535E4B5A02DAC2825B0108013DEB030B0460D0784046050319C261D0B7A9421D09881B627088822A2F078829E3706883123F0A81BD5C323883FA51250DCAE0638973D4AB31394C51F31564C5932380880040230300C0E0D07818B60D0584420950B86C20CF1088C1909148A84543188AAFA39116DC7E1AF8914202B25838CA510627CAE066C970451331534C587318080801C01B03824160C77834260A4A08C34030D884461A678843E2512424562F1250C6A37105F47A3E116DC8A3EF89346C2B298B8CA591227CBE226C99441133586A9A701161CEE02800006103824160C0019C26150B86128230F00C3E25138799E25118A45109178CC51431C8EC497D2090845B72490BE2511D0ACAE3232974509F31899B2691244CDE1EA69D045873D8080803FDEB03824160D0283426084A08C34030D884461A678843E2512424562F1250C6A37105F47A3E116DC8A3EF89346C2B298B8CA591227CBE226C99441133586A9A701161CEE02803402303824160CED834260A4A82006150533C361F044244A261150C5A26BE8D43DB71D853E241090AC8E0C32934149F29821B2590344CBC22A69930E6501801001B03568460D07840448F0306B0E130F2541C030F8499E2514842122F1883286371C5F47E30DB91451F125878565109194AE104F9741CD931832266811534DE1D0689C702301800006103420460D07840446033861A2130F2541C030F8499E2514844160D138C41943178E8457D208EB6E49187C49E28159543C652D8493E6108364CE0E899B4194D3908B0E79018013DEB03730460D0784046050301C261C4A838061D0933C4627084245A2F0650C6A36BE8F45DB72189BE2490E0AC9E1232954209F2D839B2610644CCC22A69B30E6D01080380230300C0E0D0781BF60D0584420950B86C20CF1088C1909148A84543188AAFA39116DC7E1AF8914202B25838CA510627CAE066C970451331534C587318080000F000001030001000000140000000101030001000000120000000201030004000000400500000301030001000000050000000601030001000000020000001201030001000000010000001501030001000000040000001C01030001000000020000003D01030001000000020000004201030001000000100000004301030001000000100000004401040010000000680500004501030010000000480500005201030001000000020000005301030004000000A805000000000000080008000800080036005800470048006E0068004A0048003100450047004400360041003F004100080000001301000059020000700300003E0000006B010000A0020000B8030000AC000000D3010000EA02000000040000DD0000001802000031030000440400000100010001000100"),
        ("libtiff, gray and alpha, Deflate, predictor, strips of 5 rows", PixelFormat.La16, "49492A00BC000000789C63E0C504EC58C4F8B08889621193C1220600FC8A051A789C53E6C5045A58C40CB188596011B3C7220600259D05C9789C73E3C504BE58C442B0884563114BC22206004EA10678789CCBE4C5040558C4CAB18801008A7A0436789C6310C404B258C4ACB0888563112BC122060069310772789C9B288809D661113B8D45EC051631562C6200FF1D0947789C5312C404F658C462B0885562119B86450C009109081C789CDB2C88092E60117B8B450C00CEC2063A0E0000010300010000001400000001010300010000001200000002010300020000000800080003010300010000000800000006010300010000000100000011010400080000007A01000012010300010000000100000015010300010000000200000016010300010000000500000017010300080000006A0100001C01030001000000020000003D0103000100000002000000520103000100000002000000530103000200000001000100000000001800180018001200180018001800120008000000200000003800000050000000620000007A00000092000000AA000000"),
        ("GDAL, 16-bit RGB, big-endian, Deflate, predictor, strips of 5 rows", PixelFormat.Rgb48, "4D4D002A00000008000C01000003000000010014000001010003000000010012000001020003000000030000009E010300030000000100080000010600030000000100020000011100040000000C000000BC011500030000000100030000011600030000000100050000011700030000000C000000A4011C00030000000100020000013D000300000001000200000153000300000003000000EC00000000001000100010001F001F00200017002000250025001A001F001F001E0015000000F20000011100000130000002160000015000000170000001950000022D000001BA000001D9000001F800000247000100010001789C6360E0DE490C64BE489C3AF645C4A9E32E264E1DBF0B71EA002D2A4B0B789C1316E5DE490C147B469C3AA9EDC4A993EB204E9D522471EA008A814BD3789C53D3E2DE490CD4FC4D9C3ADD33C4A9339C4B9C3AD33CE2D40100E7D84C9B789C63201A30B61203191898B988810C0C2CFDC44006063611622000709217C1789C6360609F490C6460E09423063230702D26063230F0681003191878D7120301C69B2D47789C6360E03722063230086C2706323008D910031918840F1203191844DD888100CAA72FE0789CFBFF9F8128F0B9863875CF7E12A7EE561971EACE7E264E1D00007F085D789C3B58C04014D8F29638752BB2885337FB3971EAFA53885307000FD3065A789C6B7AC84014288B234E5DE66DE2D4C54610A72EE02A71EA0095AF0556789CB3B4E7DE490CB415204E9DC343E2D401008E952D8B789C6360103B4D0C6460900820063230485E2506020092832A16789C730962200A989F274E9DB60F71EA00A9D30214"),
        ("GDAL, 32-bit floating-point RGB, Deflate, floating-point predictor, strips of 6 rows", PixelFormat.RgbaFloat, "49492A00080000000C0000010300010000001400000001010300010000001200000002010300030000009E0000000301030001000000080000000601030001000000020000001101040009000000B60000001501030001000000030000001601030001000000060000001701030009000000A40000001C01030001000000020000003D01030001000000030000005301030003000000DA0000000000000020002000200055005A005A005F0086008D00220022002200E0000000350100008F010000E901000048020000CE0200005B0300007D0300009F030000030003000300789C63B063640001080901071A1A1C1C148040000A38383832188803FB9C300D7468C034B08048F3F6FFC73410E83E0C032B88358F8138031B88360FD340870398064E20DE3C0C03131E601AB88048F30050E92801789C8DCC311180301044D1C5011250C26450162948C0414E4224AC8473109249B9CDFEE297AF61369EFBC06ABF92117556CA353B571FBC1A147CA960985E0C05830A76D783823D15A4ED29C854307D4FC04C0561F603BBA94E01789C3BC00004FF19C0A4931D2398C1F801081E00C181030D40E0E0A000040CC481030C98060A7EC034D08124F3500D54FC8069600269E6A11868F801D3C00612CD4336D0F103A6810748350FC940CF1F98063210090007846801789C63A036B063606044E282D807181A1C1C148040000A3838385E106D1E23DC1C1838D080695E0649E631A2081D38D0106060A0200104223C502043AC79F698FEDD4F897F91CD8332F62B00DDA7A121230202425C60708848E300C5751401789C63B0676064800018CDB0DFA121C0C0404102084478A0600E0391006E1EDC3886FD090D1E163A324020C007059CD5449BC788661AD0BC8606070705201080020E0E8E0C4ACC9B00749F8A8A8A881018707302412869E6211BC7B07F0130FC343464444040880B0C9C48320FC53886FD1B1A42747434C44040881B02F489340E00FB391801789C63B067646060006104D87FA021C0C0404102084478A04086814800320FD53886FD171A7C4C8CA4804082170638C9378F71DF83060F0B1D192010E08302CEDF649BC7C8B0EF43838B8D9A9C9C9C383F1470B07FC2D4D9D080CD3C0754E340EC7D0C0D0E0E0A402000051C1C1C2F88751F36F33880EE535252921284004E0E4E8EFB98AEC3EA3E00C23E1D01789CB3674003FF19189A7E40C1072878F0E041020371C07ED4BC41651E00CBF17801789CB3674003FF19189A7E40C1072878F0E041020371C07ED4BC41651E00CBF17801789CB3674003FF19189A7E40C1072878F0E041020371C07ED4BC41651E00CBF17801"),
    ];

    public static TheoryData<string> PlanarReferenceFiles => [.. PlanarReferenceFileCases.Select(item => item.Name)];

    [Theory]
    [MemberData(nameof(PlanarReferenceFiles))]
    public void PlanarPagesOfReferenceWritersDecodeToTheirSourcePixels(string name)
    {
        var (_, format, file) = PlanarReferenceFileCases.Single(item => item.Name == name);
        using var image = Image.Load(Convert.FromHexString(file));
        Assert.Equal(format, image.PixelFormat);
        using var expected = CreatePlanarReferencePixels(format);
        Assert.Equal(GetBytes(expected), GetBytes(image));
    }

    [Fact]
    public void TheReversedFillOrderOfDataWiderThanOneBitDecodesLikeLibTiff()
    {
        // tiffcp -f lsb2msb of libtiff 4.6.0 (Alpine 3.20 tiff-tools) on uncompressed pages written by ImageMagick: libtiff
        // reverses the bits of every stored byte, whatever the width of the samples, before LZW or Deflate decompression.
        // "tiffcp -f msb2lsb -c none" gives back the samples of the source, which are the expected values
        Assert.Equal([new Rgb24(0, 255, 5), new Rgb24(80, 195, 5), new Rgb24(160, 135, 5), new Rgb24(7, 255, 125), new Rgb24(87, 195, 125), new Rgb24(167, 135, 125)], Decode<Rgb24>(Convert.FromHexString("49492A00200000000100F8074AC1305005C28102F7CF97BA61BECA85F30D08000F000001030001000000030000000101030001000000020000000201030003000000DA0000000301030001000000050000000601030001000000020000000A01030001000000020000001101040001000000080000001201030001000000010000001501030001000000030000001601030001000000020000001701040001000000170000001C01030001000000010000002901030002000000000001003E01050002000000E00000003F01050006000000F000000000000000080008000800371AA000000000022B870A000000200085EB510000008000C3F5A80000000002CDCC4C0000000001CDCC4C0000008000CDCC4C00000000028FC2F50000000010")));

        Assert.Equal([new Rgb24(0, 255, 5), new Rgb24(80, 195, 5), new Rgb24(160, 135, 5), new Rgb24(7, 255, 125), new Rgb24(87, 195, 125), new Rgb24(167, 135, 125)], Decode<Rgb24>(Convert.FromHexString("49492A002A0000001E39C61FF3580E19AE82DCD400085BC0921E39C6FFFAD87E1D6E9EDEB400681F20630F000001030001000000030000000101030001000000020000000201030003000000E40000000301030001000000080000000601030001000000020000000A01030001000000020000001101040002000000EA0000001201030001000000010000001501030001000000030000001601030001000000010000001701030002000000110011001C01030001000000010000002901030002000000000001003E01050002000000F20000003F0105000600000002010000000000000800080008000800000019000000371AA000000000022B870A000000200085EB510000008000C3F5A80000000002CDCC4C0000000001CDCC4C0000008000CDCC4C00000000028FC2F50000000010")));

        // 16-bit samples: the two bytes of each sample are reversed one by one, then read in the byte order of the file
        Assert.Equal([new Gray16(1), new Gray16(20001), new Gray16(40001), new Gray16(3001), new Gray16(23001), new Gray16(43001)], Decode<Gray16>(Convert.FromHexString("49492A00140000008000847282399DD09B9A9FE50D000001030001000000030000000101030001000000020000000201030001000000100000000301030001000000010000000601030001000000010000000A010300010000000200000011010400010000000800000012010300010000000100000015010300010000000100000016010300010000000200000017010400010000000C0000001C010300010000000100000029010300020000000000010000000000")));

        // A JPEG datastream has its own bit order, which libtiff never reverses
        var jpeg = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 2, Height = 1, Compression = 7, FillOrder = 2, EncodedBlocks = [[0xFF, 0xD8, 0xFF, 0xD9]], Samples = [] }).Build();
        Assert.Equal("FillOrder: 2 with JPEG", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(jpeg)).Feature);
    }

    [Fact]
    public void JpegCompressedPlanesDecodeLikeLibTiff()
    {
        // tiffcp -p separate -c jpeg:r:90 -t -w 16 -l 16 of libtiff 4.7.2: each 16x16 tile of each plane is a grayscale JPEG
        // datastream with the tables of JPEGTables, from the first 16x16 pixels of the RGB colors of
        // CreatePlanarReferencePixels. The reference is what tiff2rgba of libtiff decodes; the two JPEG decoders round
        // their inverse transforms differently by one level at most
        using var image = Image.Load(Convert.FromHexString("49492A006A010000FFD8FFC0000B080010001001001100FFDA0008010000003F00F993E047C3FF00F8F7FDDFA76AFD16F811F0FF00FE3DFF0077E9DABE7FF811F0FF00FE3DFF0077E9DABDABF6ADF8B1FF000CE3FB385E7F655D7D93C69E28CE8DA2F932EC9E0DEBFE9176BB644917CA889DB226ED93496F9186AFFFD9FFD8FFC0000B080010001001011100FFDA0008010100003F00F833E0FF00C1FF00F84FBC8FDC799BF1DB35F5AE97FB0D783FC33E153E24F1BDEE9FE1DD15723ED3A8304F35C2349E544BF7A594AC6E56340CEDB4ED5268FD86B4BD0FC33F0E2F7C6FE243B345D1AC8DEDC6D645925DA3E58A3DECAAD2C8C563452C373BAAE726BB5D2348FED4DBF167E2CAFF00C241E2BD63FD1741F0CD9FEEFCED9CA5ADB21DDE4DB45BC1790EEDBBCB37992CA049FFD9FFD8FFC0000B080010001001021100FFDA0008010200003F00FBB3E327FCB7FC6BE14F8C9FF2DFF1AFBAFE327FCB7FC6BE14F8C9FF002DFF001AFFD90E000001030001000000100000000101030001000000100000000201030003000000180200000301030001000000070000000601030001000000020000001201030001000000010000001501030001000000030000001C010300010000000200000042010300010000001000000043010300010000001000000044010400030000002402000045010300030000001E0200005301030003000000300200005B0107002101000036020000000000000800080008007500B1003C00080000007D0000002E010000010001000100FFD8FFDB0043000302020302020303030304030304050805050404050A070706080C0A0C0C0B0A0B0B0D0E12100D0E110E0B0B1016101113141515150C0F171816141812141514FFC4001F0000010501010101010100000000000000000102030405060708090A0BFFC400B5100002010303020403050504040000017D01020300041105122131410613516107227114328191A1082342B1C11552D1F02433627282090A161718191A25262728292A3435363738393A434445464748494A535455565758595A636465666768696A737475767778797A838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE1E2E3E4E5E6E7E8E9EAF1F2F3F4F5F6F7F8F9FAFFD9"));
        Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
        var expected = Convert.FromHexString("0000FF0D01F41A00E92600DF3401D24100C84E00BD5B01B26801A775009C8201918F00869D017AA90770B60065C3055A0700FF1403F42105E92D08DF3B0DD2480FC85511BD6216B26F16A77C1E9C891C91962A86A41E7AB02470BD2F65CA275A0E00FF1A07F4280CE93412DF4219D24F1FC85C24BD692BB27634A783329C903C919C3D86AA467AB75A70C45065D15C5A1401FF210AF42E13E93B1BDF4925D2552CC86335BD6F3FB27D4AA7894F9C975891A36786B16E7ABE6C70CB7A65D88A5A1C00FF290BF43618E94324DF5131D25D3CC86B49BD7756B2855CA791729C9F7891AB8386B9907AC6A170D3AB65E0B45A2300FF300EF43D1EE94A2DDF583CD2644AC8715ABD7E69B28B78A798879CA59591B2A686C0B57ACCC470DACF65E6E05A2A01FF3712F44425E95037DF5E48D26B5AC8786DBD857EB2928FA79F9E9CACB891B9C586C7D37AD3ED70E0FF65ED0E5A3101FF3E14F44B2AE9573FDF6554D27269C87F7FBD8C93B299A8A7A6BE9CB3D291C0E786CEFF7ADA0F70E72265F43B5A3806FF4514F4522CE95F47DF6D66D27975C88694BD93A8B2A0BDA7ADDC9CB8EF91C70486D3237AE23870EE5065FB675A3F00FF4C24F45939E9664DDF746DD28085C88D9DBD9ABBB2A7D5A7B1F39CC30C91D52E86D9407AE06070FC776502985A4603FF5319F4603FE96C57DF7A79D28799C894B3BDA1D5B2ACF0A7C1119CC52B91D04986E6657AF18870F6A76509C15A4D00FF5924F46741E9735FDF8187D28EA8C89BC4BDA8E9B2B309A7C1249CD54F91D96B86E8937AFAAA7004CB6510EE5A5505FF6121F46F49E97B6BDF898FD296AFC8A3D5BDB0FFB2BF20A7C5459CD26891E38A86F1AB7AFFD47003FB65171C5A5B00FF6825F47555E98274DF909DD29CC5C8AAEFBDB610B2C036A7D15B9CDE8691EDB386F6D47A03F57010266521485A6200FF6F33F47C49E98982DF97A8D2A3D0C8B0FBBDBD23B2C952A7D87C9CE4A691F0C886FEF97A0729701C476521755A6902FF7628F4835FE99086DF9EB1D2AAE4C8B70FBDC43AB2CF6AA7E3919CE7C291F8F386051A7A1746701A78652EA45A");
        var actual = GetBytes(image);
        Assert.HasCount(expected.Length, actual);
        Assert.InRange(expected.Zip(actual, (left, right) => Math.Abs(left - right)).Max(), 0, 1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public void TruncatedOrMissingPlanesAreInvalid(int workers)
    {
        // An RGB page of 300x230 pixels in strips of 7 rows (33 per plane), so that several workers decode its blocks
        var spec = CreateWorkerPageSpec("deflate-planar-rgb-predictor");
        var blocks = spec.BuildBlocks();
        Assert.HasCount(3 * 33, blocks);

        // A plane that stops early, a plane cut in the middle of a block, and a page that stores the first plane only
        var truncated = Build([.. blocks[..^1], blocks[^1][..(blocks[^1].Length / 2)]]);
        var expectedTruncation = Assert.Throws<InvalidImageContentException>(() => Image.Load(truncated, WithWorkers(1)));
        Assert.Contains("block 98", expectedTruncation.Message, StringComparison.Ordinal);
        Assert.Equal(expectedTruncation.Message, Assert.Throws<InvalidImageContentException>(() => Image.Load(truncated, WithWorkers(workers))).Message);

        Assert.Throws<InvalidImageContentException>(() => Image.Load(Build(blocks[..33]), WithWorkers(workers)));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Build(blocks[..33])));

        // The blocks are decoded one place at a time: the error is the one of the third plane of the first strip, decoded
        // before the first plane of the second strip
        var empty = Build([.. blocks.Select((block, i) => i is 1 or 66 ? [] : block)]);
        var first = Assert.Throws<InvalidImageContentException>(() => Image.Load(empty, WithWorkers(workers)));
        Assert.Contains("block 66", first.Message, StringComparison.Ordinal);

        // An uncompressed plane shorter than its rows
        var uncompressed = new TiffPageSpec { Width = 4, Height = 2, SamplesPerPixel = 3, Photometric = 2, PlanarConfiguration = 2, RowsPerStrip = 1, Samples = new byte[24] };
        var uncompressedBlocks = uncompressed.BuildBlocks();
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 4,
            Height = 2,
            SamplesPerPixel = 3,
            Photometric = 2,
            PlanarConfiguration = 2,
            RowsPerStrip = 1,
            EncodedBlocks = [.. uncompressedBlocks[..^1], uncompressedBlocks[^1][..3]],
            Samples = [],
        }).Build()));

        byte[] Build(byte[][] encoded) => new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = spec.Width,
            Height = spec.Height,
            SamplesPerPixel = spec.SamplesPerPixel,
            Photometric = spec.Photometric,
            Compression = spec.Compression,
            Predictor = spec.Predictor,
            RowsPerStrip = spec.RowsPerStrip,
            PlanarConfiguration = 2,
            EncodedBlocks = encoded,
            Samples = [],
        }).Build();
    }

    [Fact]
    public void JpegCompressedYCbCrPlanesAndUnknownPlanarConfigurationsAreRejected()
    {
        // A JPEG datastream would hold each plane of YCbCr data as an image: they are not read, by Identify either
        var ycbcr = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 2,
            SamplesPerPixel = 3,
            Photometric = 6,
            PlanarConfiguration = 2,
            Compression = 7,
            ExtraFields = { TiffFieldSpec.Shorts(530, [2, 1]) },
            EncodedBlocks = [[0xFF, 0xD8, 0xFF, 0xD9], [0xFF, 0xD8, 0xFF, 0xD9], [0xFF, 0xD8, 0xFF, 0xD9]],
            Samples = [],
        }).Build();
        Assert.Equal("PlanarConfiguration: 2 with YCbCr data", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(ycbcr)).Feature);
        Assert.Equal("PlanarConfiguration: 2 with YCbCr data", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(ycbcr)).Feature);

        var unknown = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            SamplesPerPixel = 3,
            Photometric = 2,
            PlanarConfiguration = 3,
            Samples = [1, 2, 3, 4, 5, 6],
        }).Build();
        Assert.Equal("PlanarConfiguration: 3", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(unknown)).Feature);
    }

    /// <summary>The pages of <see cref="PlanarPages"/>, with chunky samples or separate planes.</summary>
    private static TiffPageSpec CreatePlanarPageSpec(string name, bool planar)
    {
        // 37x23 pixels: strips of 5 rows end with a strip of 3, and 16x16 tiles leave partial tiles on both edges
        const int Width = 37;
        const int Height = 23;
        var (samplesPerPixel, photometric, extraSamples) = name.Split('-')[0] switch
        {
            "gray" => (2, 1, true),
            "rgb" => (3, 2, false),
            "rgba" => (4, 2, true),
            "ycbcr" => (3, 6, false),
            "lab" => name.StartsWith("lab-alpha-", StringComparison.Ordinal) ? (4, 8, true) : (3, 8, false),
            _ => name.StartsWith("cmyk-alpha-", StringComparison.Ordinal) ? (5, 5, true) : (4, 5, false),
        };

        var bitsPerSample = name.Contains("-32-", StringComparison.Ordinal) ? 32 : name.Contains("-24-", StringComparison.Ordinal) ? 24 : name.Contains("-16-", StringComparison.Ordinal) ? 16 : 8;
        int? sampleFormat = name.Contains("-float-", StringComparison.Ordinal) || name.Contains("-half-", StringComparison.Ordinal) ? 3 : name.Contains("-signed-", StringComparison.Ordinal) ? 2 : null;
        int? predictor = name.Contains("-float-predictor", StringComparison.Ordinal) ? 3 : name.Contains("-predictor", StringComparison.Ordinal) ? 2 : null;
        var compression = name.Contains("-lzw-", StringComparison.Ordinal) ? 5 : name.Contains("-deflate-", StringComparison.Ordinal) ? 8 : name.Contains("-packbits-", StringComparison.Ordinal) ? 32773 : 1;
        var tiled = name.Contains("-tiles", StringComparison.Ordinal);
        var samples = new byte[Width * Height * samplesPerPixel * bitsPerSample / 8];
        Noise(samples, name.Length);
        var page = new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            SamplesPerPixel = samplesPerPixel,
            BitsPerSample = bitsPerSample,
            Photometric = photometric,
            SampleFormat = sampleFormat,
            ExtraSamples = extraSamples ? [2] : null,
            Compression = compression,
            Predictor = predictor,
            RowsPerStrip = tiled ? int.MaxValue : 5,
            TileWidth = tiled ? 16 : null,
            TileLength = tiled ? 16 : null,
            PlanarConfiguration = planar ? 2 : null,
            Samples = samples,
        };

        // YCbCr samples without subsampling: each pixel is a data unit of its own
        if (photometric == 6)
        {
            page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [1, 1]));
        }

        return page;
    }

    /// <summary>
    /// The 20x18 pixels the planar reference files were written from: RGBA and gray with alpha of 8 bits, RGB of 16 bits,
    /// and floating-point RGB whose values have few significant bits.
    /// </summary>
    private static Image CreatePlanarReferencePixels(PixelFormat format)
    {
        const int Width = 20;
        const int Height = 18;
        var rgba = new Rgba32[Width * Height];
        var gray = new La16[Width * Height];
        var deep = new Rgb48[Width * Height];
        var floats = new RgbaFloat[Width * Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var i = (y * Width) + x;
                rgba[i] = new Rgba32((byte)((x * 13) + (y * 7)), (byte)(x * y * 3), (byte)(255 - (x * 11)), (byte)((x * 17) + (y * 29)));
                gray[i] = new La16((byte)((x * 13) + (y * 7)), (byte)((x * 17) + (y * 29)));
                deep[i] = new Rgb48((ushort)((x * 3001) + (y * 977)), (ushort)(x * y * 389), (ushort)(65535 - (y * 3203)));
                floats[i] = new RgbaFloat((x - y) * 0.25f, x * y * 0.125f, 1.5f - (x * 0.0625f), 1);
            }
        }

        return format switch
        {
            PixelFormat.Rgba32 => Image.ImportPixelData<Rgba32>(rgba, Width, Height),
            PixelFormat.La16 => Image.ImportPixelData<La16>(gray, Width, Height),
            PixelFormat.Rgb48 => Image.ImportPixelData<Rgb48>(deep, Width, Height),
            _ => Image.ImportPixelData<RgbaFloat>(floats, Width, Height),
        };
    }

    /// <summary>
    /// The values of the floating-point files written by GDAL and libtiff (<see cref="FloatingPointReferenceFileCases"/>):
    /// signed zeros, values outside [0, 1], the largest single, subnormal numbers, infinities and a not-a-number value.
    /// Each plane of a file is a rotation of the list (<see cref="Rotate"/>).
    /// </summary>
    private static readonly float[] ReferenceSingles =
    [
        0f, -0f, 1f, 0.5f, -0.25f,
        float.MaxValue, 1e-40f, 1.17549435e-38f, 65504f, -1234.5678f,
        float.PositiveInfinity, float.NegativeInfinity, BitConverter.UInt32BitsToSingle(0x7FC0_0000), 0.1f, MathF.ScaleB(1, -20),
    ];

    /// <summary>The values of the half-precision files, all of them halves: the largest one and subnormal ones too.</summary>
    private static readonly float[] ReferenceHalves =
    [
        0f, -0f, 1f, 0.5f, -0.25f,
        65504f, MathF.ScaleB(1, -24), MathF.ScaleB(1, -14), 1000f, -3.140625f,
        float.PositiveInfinity, float.NegativeInfinity, 0.0999755859375f, 0.333251953125f, 6.103515625E-05f,
    ];

    private static readonly float[] ReferenceAlphas = [1, 0, 0.5f, 0.25f, 2, 1, 1, -1, 0.75f, 1, 0, 1, 1, 0.125f, 1];

    private static readonly float[] ReferenceGrayAlphas = [1, 0, 0.5f, 0.25f, 1, 1, 1, 0.5f, 0.75f, 1, 0, 1, 1, 0.125f, 1];

    private static readonly float[] ReferenceHalfAlphas = [1, 0, 0.5f, 0.25f, 1, 1, 1, 0.75f, 0.75f, 1, 0, 1, 1, 0.125f, 1];

    /// <summary>
    /// 24-bit floating-point numbers (1 sign bit, 7 exponent bits with a bias of 63, 16 fraction bits) and their values:
    /// zeros, the largest number, the smallest and the largest subnormal numbers, the smallest normal number, infinities and
    /// a not-a-number value. No writer at hand makes such samples: GDAL 3.13.0 reads these values from a page assembled with
    /// these numbers, in both byte orders, and from its copy compressed by <c>tiffcp -c zip:3</c> of libtiff 4.7.0.
    /// </summary>
    private static readonly (uint Bits, float Value)[] Float24Values =
    [
        (0x00_0000, 0f), (0x80_0000, -0f), (0x3F_0000, 1f), (0x3E_0000, 0.5f), (0xBD_0000, -0.25f),
        (0x7E_FFFF, MathF.ScaleB(0x1_FFFF, 47)), (0x00_0001, MathF.ScaleB(1, -78)), (0x00_FFFF, MathF.ScaleB(0xFFFF, -78)), (0x01_0000, MathF.ScaleB(1, -62)), (0x3F_8000, 1.5f),
        (0x7F_0000, float.PositiveInfinity), (0xFF_0000, float.NegativeInfinity), (0x7F_8000, BitConverter.UInt32BitsToSingle(0x7FC0_0000)), (0x41_ABCD, 109517f / 16384), (0xC2_AAAA, -109226f / 8192),
    ];

    /// <summary>
    /// 5x3 floating-point pages written by GDAL 3.13.0 (its Python bindings, <c>PROFILE=BASELINE</c>, from planes of
    /// <see cref="ReferenceSingles"/> and <see cref="ReferenceHalves"/>; <c>NBITS=16</c> for half-precision samples) and by
    /// <c>tiffcp</c> of libtiff 4.7.0 from uncompressed GDAL pages: the floating-point predictor with Deflate and LZW, both
    /// byte orders, strips and tiles, samples of 16, 24 and 32 bits, gray, gray and alpha, RGB and RGBA. GDAL reads each
    /// file back to the values it was given. On a little-endian computer, <c>tiffcp -B</c> writes big-endian pages whose
    /// predicted samples libtiff and GDAL read back with their bytes swapped, so the big-endian page comes from GDAL.
    /// </summary>
    private static readonly (string Name, ImageColorModel Model, int Bits, float[][] Planes, string File)[] FloatingPointReferenceFileCases =
    [
        ("GDAL, gray, Deflate, predictor", ImageColorModel.Grayscale, 32, [ReferenceSingles], "49492A00080000000C0000010300010000000500000001010300010000000300000002010300010000002000000003010300010000000800000006010300010000000100000011010400020000009E000000150103000100000001000000160103000100000002000000170103000200000029001F001C01030001000000010000003D010300010000000300000053010300010000000300000000000000A6000000CF000000789C6368D8CF50EFC4D000040C3050DFC8E05EBBBBA9FEBF74AAF8AB07456B0FDB31680300EBBA0D2C789C011400EBFF7F8080BEF84B00400CB4800000CC34000000CD3356280701"),
        ("GDAL, RGB, LZW, predictor, big-endian, tiles", ImageColorModel.Rgb, 32, [Rotate(ReferenceSingles, 0), Rotate(ReferenceSingles, 5), Rotate(ReferenceSingles, 10)], "4D4D002A00000008000D0100000300000001000500000101000300000001000300000102000300000003000000AA010300030000000100050000010600030000000100020000011500030000000100030000011C00030000000100010000013D000300000001000300000142000300000001001000000143000300000001001000000144000400000001000000B60145000400000001000000F80153000300000003000000B00000000000200020002000030003000380000FE7F4020102BF4000000BE239FDF07D2132C790A8A4562D178C455007F85209004082031FE805A06E0A668CCA655167FC282F0A7500198E0000D0E50A574AE752996801870A1F0019B0A198AE14D59DD26291C3FA060A008411E167D870F2234AA54710082854108123064996866A7D62773D9780262009A3326E349CD9A933D9F802831466D186748B94EE06008353D7F0C0043CFF12215F6571B8E8024080914924C80B262A5768984CA69369C65B2F0ABAD068600A2D1F3DA7D46A755ABD66B75DAFD86C765B3DA6D76DB7DC6E775BBDE6F77DBFE070785C3E27178DC7E472795CBE67379DCFE8747A5D3EA757ADD7EC76793010"),
        ("GDAL, half RGBA, Deflate, predictor", ImageColorModel.Rgba, 16, [Rotate(ReferenceHalves, 0), Rotate(ReferenceHalves, 4), Rotate(ReferenceHalves, 8), ReferenceHalfAlphas], "49492A00080000000D000001030001000000050000000101030001000000030000000201030004000000AA0000000301030001000000080000000601030001000000020000001101040001000000BA0000001501030001000000040000001601030001000000030000001701040001000000760000001C01030001000000010000003D01030001000000030000005201030001000000020000005301030004000000B20000000000000010001000100010000300030003000300789C2DCCB109C3301040D18F1028456649E12A85B24176B82E3318A2E21A4DE3058C712970A94C91D64DCA23B60CFEF5E3633E6A27650E72B73A5932BD3CF185D707D61E8691A3B7DE629E03DEEA5F92218BBA47FE16C7CAC640D3F41B2422EA2D769208B2FCEA94AF96290D9DCBA647C70E3DDC2F49"),
        ("GDAL, RGBA, uncompressed", ImageColorModel.Rgba, 32, [Rotate(ReferenceSingles, 0), Rotate(ReferenceSingles, 5), Rotate(ReferenceSingles, 10), ReferenceAlphas], "49492A00080000000C0000010300010000000500000001010300010000000300000002010300040000009E0000000301030001000000010000000601030001000000020000001101040001000000AE0000001501030001000000040000001601030001000000030000001701040001000000F00000001C01030001000000010000005201030001000000020000005301030004000000A60000000000000020002000200020000300030003000300000000000000807FFFFF7F7F0000803F00000080000080FFC2160100000000000000803F0000C07F000080000000003F0000003FCDCCCC3D00E07F470000803E000080BE000080352B529AC400000040FFFF7F7F000000000000807F0000803FC216010000000080000080FF0000803F000080000000803F0000C07F000080BF00E07F470000003FCDCCCC3D0000403F2B529AC4000080BE000080350000803F0000807FFFFF7F7F0000000000000000000080FFC2160100000000800000803F0000C07F000080000000803F0000803FCDCCCC3D00E07F470000003F0000003E000080352B529AC4000080BE0000803F"),
        ("libtiff, gray and alpha, LZW, predictor, two strips", ImageColorModel.GrayscaleAlpha, 32, [Rotate(ReferenceSingles, 3), ReferenceGrayAlphas], "49492A0074000000801FC7EBE60BE07ECB7FA0002402083100B40020100008A20198001A452351466800671B000FC7F143F801820040C448313893FC80822042636FF0005C00EA904D186008088000000471F9F400BB7FA00028160C2436007320000808A3800072002BA051B810AC00D58DC0400E000001030001000000050000000101030001000000030000000201030002000000200020000301030001000000050000000601030001000000010000001101040002000000220100001201030001000000010000001501030001000000020000001601030001000000020000001701030002000000450027001C01030001000000010000003D010300010000000300000052010300010000000200000053010300020000000300030000000000080000004D000000"),
        ("libtiff, RGBA, Deflate, predictor, tiles", ImageColorModel.Rgba, 32, [Rotate(ReferenceSingles, 0), Rotate(ReferenceSingles, 5), Rotate(ReferenceSingles, 10), ReferenceAlphas], "49492A00C0000000789CEDD1211282501485E15FB3DDE0128C1A196128ECC405D8997B60412633E818816827BB02DA336A7C580CDEAF9FF0CFC12C95AA5B2B529A22D8542EF32EB9124B26A8A5CCD02A48978DA423F102B0069ED08FB03F01E799FB3B708001D86D8147F4DAB0B492A0950A1A953691E4DD2D7E2FD58029236875DDE8921D25C5EE3FEA19E939B1FFB61E18D8B29B510F66A04AA968690AC254DAA24BF2E87E1950A3CCC4FBFEF8FE1FDFEF9C73CE39E79C737FE3051BBF55010F0000010300010000000500000001010300010000000300000002010300040000007A0100000301030001000000080000000601030001000000020000001201030001000000010000001501030001000000040000001C01030001000000010000003D01030001000000030000004201030001000000100000004301030001000000100000004401040001000000080000004501040001000000B80000005201030001000000020000005301030004000000820100000000000020002000200020000300030003000300"),
        ("libtiff, half RGBA, LZW, predictor", ImageColorModel.Rgba, 16, [Rotate(ReferenceHalves, 0), Rotate(ReferenceHalves, 4), Rotate(ReferenceHalves, 8), ReferenceHalfAlphas], "49492A007600000080001F8041E200645F622F00E5F1C3F19EBA7E1F1F88004130000462000CCD000001DE788EAAD711D921ED002E1E2161517873F8BF120017D8E80010F50AE66200A3C007F80156008E474F13D001F0003C0020008FC1E41E8D0B63BD21E85063F10A008CD12371D8FCF6453A80800E0000010300010000000500000001010300010000000300000002010300040000002401000003010300010000000500000006010300010000000200000011010400010000000800000012010300010000000100000015010300010000000400000016010300010000000300000017010400010000006E0000001C01030001000000010000003D010300010000000300000052010300010000000200000053010300040000002C0100000000000010001000100010000300030003000300"),
        ("libtiff, 24-bit gray, Deflate, predictor", ImageColorModel.Grayscale, 24, [[.. Float24Values.Select(static item => item.Value)]], "49492A0038000000789C6368D8FFBFDE990106EA9A1818ED0E30FE676CA867FAC7C850DFD070A8D18EA141FB7F1803C3D9BB00287D0EAB000D0000010300010000000500000001010300010000000300000002010300010000001800000003010300010000000800000006010300010000000100000011010400010000000800000012010300010000000100000015010300010000000100000016010300010000000300000017010400010000002F0000001C01030001000000010000003D010300010000000300000053010300010000000300000000000000"),
    ];

    public static TheoryData<string> FloatingPointReferenceFiles => [.. FloatingPointReferenceFileCases.Select(static item => item.Name)];

    [Theory]
    [MemberData(nameof(FloatingPointReferenceFiles))]
    public void FloatingPointFilesWrittenByGdalAndLibTiffDecodeToTheirValues(string name)
    {
        var (_, model, bits, planes, file) = FloatingPointReferenceFileCases.Single(item => item.Name == name);
        var data = Convert.FromHexString(file);
        var format = (planes.Length, bits == 16) switch
        {
            (1, true) => PixelFormat.GrayHalf,
            (1, false) => PixelFormat.GrayFloat,
            (2, true) => PixelFormat.LaHalf,
            (2, false) => PixelFormat.LaFloat,
            (_, true) => PixelFormat.RgbaHalf,
            _ => PixelFormat.RgbaFloat,
        };

        // The layout is known without decoding a sample
        var info = Image.Identify(data);
        Assert.Equal((format, model, bits, ColorTransferFunction.Linear), (info.PixelFormat, info.ColorModel, info.BitsPerComponent, info.Metadata.TransferFunction));

        using var image = Image.Load(data);
        Assert.Equal(format, image.PixelFormat);
        Assert.Equal(ColorTransferFunction.Linear, image.Metadata.TransferFunction);
        Assert.Equal(GetExpectedComponentBits(planes, format), GetComponentBits(image));
    }

    [Fact]
    public void SignedFilesWrittenByGdalDecodeToTheSamplesLargerByHalfOfTheirRange()
    {
        // GDAL 3.13.0 (PROFILE=BASELINE): 16-bit gray with Deflate and horizontal differencing, 8-bit RGB with PackBits
        short[] words = [-32768, -32767, -1, 0, 1, 32767, 1234, -1234, 255, -256, 100, -100, 20000, -20000, 7];
        var gray = Convert.FromHexString("49492A00080000000C0000010300010000000500000001010300010000000300000002010300010000001000000003010300010000000800000006010300010000000100000011010400010000009E0000001501030001000000010000001601030001000000030000001701040001000000270000001C01030001000000010000003D010300010000000200000053010300010000000200000000000000789C63686064F857CFC8C0C8F0BFFE724BCCB78BAC8CFF52182CFEB7F81D4856F70300AAE10C02");
        var info = Image.Identify(gray);
        Assert.Equal((PixelFormat.Gray16, ImageColorModel.Grayscale, 16, ColorTransferFunction.Srgb), (info.PixelFormat, info.ColorModel, info.BitsPerComponent, info.Metadata.TransferFunction));
        Assert.Equal([.. words.Select(static value => new Gray16((ushort)(value + 32768)))], Decode<Gray16>(gray));

        sbyte[] bytes = [-128, -127, -1, 0, 1, 127, 12, -12, 64, -64, 100, -100, 50, -50, 7];
        var rgb = Convert.FromHexString("49492A00080000000B0000010300010000000500000001010300010000000300000002010300030000009200000003010300010000000580000006010300010000000200000011010400010000009E0000001501030001000000030000001601030001000000030000001701040001000000300000001C0103000100000001000000530103000300000098000000000000000800080008000200020002000E80647F819C0CFF32F400CE400107C00E7F80640C819CF4FF324000CEC001070E647F809C0C8132F4FFCE400007C001");
        var rgbInfo = Image.Identify(rgb);
        Assert.Equal((PixelFormat.Rgb24, ImageColorModel.Rgb, 8), (rgbInfo.PixelFormat, rgbInfo.ColorModel, rgbInfo.BitsPerComponent));
        var expected = new Rgb24[15];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = new Rgb24((byte)(bytes[i] + 128), (byte)(bytes[(i + 10) % 15] + 128), (byte)(bytes[(i + 5) % 15] + 128));
        }

        Assert.Equal(expected, Decode<Rgb24>(rgb));
    }

    public static TheoryData<int, int, bool, int, int> FloatingPointLayouts()
    {
        var data = new TheoryData<int, int, bool, int, int>();
        foreach (var bits in new[] { 16, 24, 32 })
        {
            foreach (var samplesPerPixel in new[] { 1, 2, 3, 4 })
            {
                foreach (var bigEndian in new[] { false, true })
                {
                    foreach (var (predictor, compression) in new[] { (1, 1), (3, 8), (3, 5), (1, 32773) })
                    {
                        data.Add(bits, samplesPerPixel, bigEndian, predictor, compression);
                    }
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FloatingPointLayouts))]
    public void FloatingPointSamplesOfEveryLayoutDecodeExactly(int bits, int samplesPerPixel, bool bigEndian, int predictor, int compression)
    {
        // The values of the files of the other tests, a different one in each sample; tiles in half of the cases
        const int Width = 5;
        const int Height = 3;
        uint[] values = bits switch
        {
            16 => [.. ReferenceHalves.Select(static value => (uint)BitConverter.HalfToUInt16Bits((Half)value))],
            24 => [.. Float24Values.Select(static item => item.Bits)],
            _ => ReferenceSingles.Select(BitConverter.SingleToUInt32Bits).ToArray(),
        };

        var bytesPerSample = bits / 8;
        var samples = new byte[Width * Height * samplesPerPixel * bytesPerSample];
        var expected = new uint[Width * Height * 4];
        for (var i = 0; i < Width * Height; i++)
        {
            for (var sample = 0; sample < samplesPerPixel; sample++)
            {
                var value = values[(i + (4 * sample)) % values.Length];
                for (var b = 0; b < bytesPerSample; b++)
                {
                    var shift = 8 * (bigEndian ? bytesPerSample - 1 - b : b);
                    samples[(((i * samplesPerPixel) + sample) * bytesPerSample) + b] = (byte)(value >> shift);
                }
            }

            uint Expected(int sample) => bits == 24 ? BitConverter.SingleToUInt32Bits(Float24Values[(i + (4 * sample)) % 15].Value) : values[(i + (4 * sample)) % values.Length];
            var one = bits == 16 ? BitConverter.HalfToUInt16Bits(Half.One) : BitConverter.SingleToUInt32Bits(1f);
            uint[] pixel = samplesPerPixel switch
            {
                1 => [Expected(0), Expected(0), Expected(0), one],
                2 => [Expected(0), Expected(0), Expected(0), Expected(1)],
                3 => [Expected(0), Expected(1), Expected(2), one],
                _ => [Expected(0), Expected(1), Expected(2), Expected(3)],
            };
            pixel.CopyTo(expected, i * 4);
        }

        var tiled = bigEndian == (samplesPerPixel % 2 == 0);
        var data = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            BitsPerSample = bits,
            SamplesPerPixel = samplesPerPixel,
            Photometric = samplesPerPixel <= 2 ? 1 : 2,
            ExtraSamples = samplesPerPixel is 2 or 4 ? [2] : null,
            SampleFormat = 3,
            Predictor = predictor,
            Compression = compression,
            RowsPerStrip = 2,
            TileWidth = tiled ? 16 : null,
            TileLength = tiled ? 16 : null,
            Samples = samples,
        }).Build();

        using var image = Image.Load(data);
        var expectedFormat = (samplesPerPixel, bits == 16) switch
        {
            (1, true) => PixelFormat.GrayHalf,
            (1, false) => PixelFormat.GrayFloat,
            (2, true) => PixelFormat.LaHalf,
            (2, false) => PixelFormat.LaFloat,
            (_, true) => PixelFormat.RgbaHalf,
            _ => PixelFormat.RgbaFloat,
        };
        Assert.Equal(expectedFormat, image.PixelFormat);
        Assert.Equal(expected, GetComponentBits(image));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A24BitFloatingPointNumberIsTheSingleOfTheSameValue(bool bigEndian)
    {
        foreach (var (bits, value) in Float24Values)
        {
            byte[] sample = bigEndian ? [(byte)(bits >> 16), (byte)(bits >> 8), (byte)bits] : [(byte)bits, (byte)(bits >> 8), (byte)(bits >> 16)];
            var data = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec { Width = 1, Height = 1, BitsPerSample = 24, SampleFormat = 3, Samples = sample }).Build();
            using var image = Image.Load<RgbaFloat>(data);
            var pixel = image.Frames[0][0, 0];
            Assert.Equal(BitConverter.SingleToUInt32Bits(value), BitConverter.SingleToUInt32Bits(pixel.R));
            Assert.Equal((pixel.R, pixel.R, 1f), (pixel.G, pixel.B, pixel.A));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SignedSamplesAreTheUnsignedSamplesLargerByHalfOfTheirRange(bool bigEndian)
    {
        static byte[] Words(bool bigEndian, params short[] values) => [.. values.SelectMany(value => bigEndian ? new[] { (byte)(value >> 8), (byte)value } : [(byte)value, (byte)(value >> 8)])];

        // The smallest value is 0, zero is the middle of the range and the largest value the largest unsigned one
        var gray = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec { Width = 5, Height = 1, SampleFormat = 2, Samples = [0x80, 0xFF, 0x00, 0x01, 0x7F] }).Build();
        Assert.Equal(Grays(0, 127, 128, 129, 255), Decode<Gray8>(gray));

        // WhiteIsZero samples are inverted once they are unsigned
        var inverted = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec { Width = 5, Height = 1, Photometric = 0, SampleFormat = 2, Samples = [0x80, 0xFF, 0x00, 0x01, 0x7F] }).Build();
        Assert.Equal(Grays(255, 128, 127, 126, 0), Decode<Gray8>(inverted));

        // 16-bit samples in the byte order of the file, after horizontal differencing (modulo 2^16, like unsigned samples), the alpha sample too
        var rgba = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 2,
            BitsPerSample = 16,
            SamplesPerPixel = 4,
            Photometric = 2,
            ExtraSamples = [2],
            SampleFormat = 2,
            Predictor = 2,
            Compression = 5,
            Samples = Words(bigEndian, -32768, -1, 0, 32767, 32767, 0, -1, -32768, 1234, -1234, 100, 0, -100, 20000, -20000, 32767),
        }).Build();
        Assert.Equal(
            [new Rgba64(0, 32767, 32768, 65535), new Rgba64(65535, 32768, 32767, 0), new Rgba64(34002, 31534, 32868, 32768), new Rgba64(32668, 52768, 12768, 65535)],
            Decode<Rgba64>(rgba));

        var words = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec { Width = 3, Height = 1, BitsPerSample = 16, SampleFormat = 2, Compression = 8, Samples = Words(bigEndian, -32768, 0, 32767) }).Build();
        Assert.Equal([new Gray16(0), new Gray16(32768), new Gray16(65535)], Decode<Gray16>(words));
    }

    [Theory]
    [InlineData(3, 64, 1, 1, 1, "BitsPerSample: 64")]
    [InlineData(3, 8, 1, 1, 1, "BitsPerSample: 8")]
    [InlineData(2, 32, 1, 1, 1, "BitsPerSample: 32")]
    [InlineData(2, 4, 1, 1, 1, "BitsPerSample: 4")]
    [InlineData(3, 32, 0, 1, 1, "SampleFormat: 3 with PhotometricInterpretation 0")]
    [InlineData(2, 8, 3, 1, 1, "SampleFormat: 2 with PhotometricInterpretation 3")]
    [InlineData(3, 16, 6, 1, 1, "SampleFormat: 3 with PhotometricInterpretation 6")]
    [InlineData(5, 8, 1, 1, 1, "SampleFormat: 5")]
    [InlineData(1, 8, 1, 3, 5, "Predictor: 3 with integer samples")]
    [InlineData(2, 16, 1, 3, 8, "Predictor: 3 with integer samples")]
    [InlineData(3, 32, 1, 2, 8, "Predictor: 2 with this sample layout")]
    [InlineData(1, 1, 1, 2, 5, "Predictor: 2 with this sample layout")]
    [InlineData(3, 16, 1, 1, 7, "Compression: JPEG with SampleFormat 3")]
    [InlineData(2, 16, 1, 1, 34712, "Compression: JPEG 2000 with SampleFormat 2")]
    public void UnsupportedSignedAndFloatingPointLayoutsAreRejected(int sampleFormat, int bits, int photometric, int predictor, int compression, string feature)
    {
        var samplesPerPixel = photometric == 6 ? 3 : 1;
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            BitsPerSample = bits,
            SamplesPerPixel = samplesPerPixel,
            Photometric = photometric,
            SampleFormat = sampleFormat,
            Predictor = predictor == 1 ? null : predictor,
            Compression = compression,
            EncodedBlocks = compression == 1 ? null : [new byte[16]],
            Samples = new byte[2 * samplesPerPixel * bits / 8],
        }).Build();

        // Identification rejects them too: nothing depends on the pixels
        Assert.Equal(feature, Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(data)).Feature);
        Assert.Equal(feature, Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data)).Feature);
    }

    [Fact]
    public void EverySampleMustHaveTheSameFormat()
    {
        var page = new TiffPageSpec { Width = 1, Height = 1, BitsPerSample = 32, SamplesPerPixel = 2, ExtraSamples = [2], Samples = new byte[8] };
        page.ExtraFields.Add(TiffFieldSpec.Shorts(339, [3, 1]));
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(new TiffFileBuilder().AddPage(page).Build()));
        Assert.Equal("SampleFormat: mixed formats", exception.Feature);

        // An undefined format is unsigned integer data, and one value describes every sample
        var undefined = new TiffPageSpec { Width = 1, Height = 1, SamplesPerPixel = 3, Photometric = 2, Samples = [1, 2, 3] };
        undefined.ExtraFields.Add(TiffFieldSpec.Shorts(339, [4, 1, 4]));
        Assert.Equal([new Rgb24(1, 2, 3)], Decode<Rgb24>(new TiffFileBuilder().AddPage(undefined).Build()));
        var single = new TiffPageSpec { Width = 1, Height = 1, BitsPerSample = 32, SamplesPerPixel = 3, Photometric = 2, Samples = [0, 0, 0x80, 0x3F, 0, 0, 0, 0x40, 0, 0, 0x80, 0x40] };
        single.ExtraFields.Add(TiffFieldSpec.Shorts(339, [3]));
        Assert.Equal([new RgbaFloat(1, 2, 4)], Decode<RgbaFloat>(new TiffFileBuilder().AddPage(single).Build()));
    }

    [Fact]
    public void FloatingPointPagesAreConvertedWithThePolicyOfTheRequest()
    {
        // Little-endian singles: (0.25, 0.5, 1) and (2, 0, -0)
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            BitsPerSample = 32,
            SamplesPerPixel = 3,
            Photometric = 2,
            SampleFormat = 3,
            Samples = [0, 0, 0x80, 0x3E, 0, 0, 0, 0x3F, 0, 0, 0x80, 0x3F, 0, 0, 0, 0x40, 0, 0, 0, 0, 0, 0, 0, 0x80],
        }).Build();

        // A sample above 1 is not clipped silently
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load<Rgba64>(data));
        var clipped = Decode<Rgba64>(data, new ImageDecodeOptions { Conversion = new PixelConversionOptions { OutOfRangeSamples = OutOfRangeSampleHandling.Clip } });
        Assert.Equal([new Rgba64(16384, 32768, 65535, 65535), new Rgba64(65535, 0, 0, 65535)], clipped);

        // Half-precision samples widen exactly
        var halves = new TiffFileBuilder { BigEndian = true }.AddPage(new TiffPageSpec { Width = 2, Height = 1, BitsPerSample = 16, SampleFormat = 3, Samples = [0x3C, 0x00, 0xC0, 0x00] }).Build();
        Assert.Equal([new RgbaFloat(1, 1, 1), new RgbaFloat(-2, -2, -2)], Decode<RgbaFloat>(halves));
    }

    [Fact]
    public void AnIccProfileDescribesFloatingPointSamplesInsteadOfTheLinearLabel()
    {
        var page = new TiffPageSpec { Width = 1, Height = 1, BitsPerSample = 32, SamplesPerPixel = 3, Photometric = 2, SampleFormat = 3, Samples = new byte[12] };
        page.ExtraFields.Add(TiffFieldSpec.Bytes(34675, 7, IccProfile.Srgb.Data.ToArray()));
        var data = new TiffFileBuilder().AddPage(page).Build();
        using var image = Image.Load(data);
        Assert.Equal(PixelFormat.RgbaFloat, image.PixelFormat);
        Assert.Equal(IccProfile.Srgb.Data.ToArray(), image.Metadata.IccProfile?.Data.ToArray());
        Assert.Equal(ColorTransferFunction.Srgb, image.Metadata.TransferFunction);
    }

    [Theory]
    [InlineData(8, 128, 96)]
    [InlineData(16, 32768, 24576)]
    public void TheNeutralColorsOfItuLabSamplesAreExact(int bits, int neutralA, int neutralB)
    {
        // The offsets of ITU-T T.42 are samples: 128 and 96 for 8 bits
        var bytesPerSample = bits / 8;
        var samples = new byte[33 * 3 * bytesPerSample];
        for (var i = 0; i < 33; i++)
        {
            int[] pixel = [((1 << bits) - 1) * i / 32, neutralA, neutralB];
            for (var c = 0; c < 3; c++)
            {
                for (var b = 0; b < bytesPerSample; b++)
                {
                    samples[(((i * 3) + c) * bytesPerSample) + b] = (byte)(pixel[c] >> (8 * b));
                }
            }
        }

        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 33, Height = 1, SamplesPerPixel = 3, BitsPerSample = bits, Photometric = 10, Samples = samples }).Build();
        using var image = Image.Load<Rgb48>(data, new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default });
        for (var x = 0; x < 33; x++)
        {
            var pixel = image.Frames[0][x, 0];
            Assert.InRange(Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) - Math.Min(pixel.R, Math.Min(pixel.G, pixel.B)), 0, bits == 8 ? 0 : 8);
        }
    }

    [Fact]
    public void AssociatedAndUnspecifiedExtraSamplesAreRejectedInsteadOfBeingGuessed()
    {
        foreach (var extra in new[] { 0, 1 })
        {
            var data = new TiffFileBuilder().AddPage(new TiffPageSpec
            {
                Width = 1,
                Height = 1,
                SamplesPerPixel = 4,
                Photometric = 2,
                ExtraSamples = [extra],
                Samples = [1, 2, 3, 4],
            }).Build();

            Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data));
        }
    }

    [Fact]
    public void AnExtraSampleTagWithoutAValueIsReportedAsMalformedContent()
    {
        // A four-sample page whose ExtraSamples tag declares no value says nothing about its fourth channel
        var page = new TiffPageSpec
        {
            Width = 1,
            Height = 1,
            SamplesPerPixel = 4,
            Photometric = 2,
            Samples = [1, 2, 3, 4],
        };

        page.ExtraFields.Add(new TiffFieldSpec(338, 3, []) { CountOverride = 0 });
        var data = new TiffFileBuilder().AddPage(page).Build();
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
        Assert.Contains("ExtraSamples", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACyclicDirectoryChainIsRejected()
    {
        var data = new TiffFileBuilder { CycleToFirstDirectory = true }.AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            Samples = [1, 2],
        }).Build();

        // The chain points back at the first directory
        var exception = Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(data));
        Assert.Contains("cyclic", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OffsetsAndCountsOutsideTheInputAreRejected()
    {
        // A first-IFD offset past the end of the file
        var data = new TiffFileBuilder { FirstDirectoryOffsetOverride = 1_000_000 }.AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            Samples = [1, 2],
        }).Build();

        Assert.Throws<InvalidImageContentException>(() => Image.Load(data));

        // A strip-offset array whose declared count does not match the geometry
        var mismatched = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 4,
            RowsPerStrip = 1,
            OmitByteCounts = true,
            Samples = [1, 2, 3, 4, 5, 6, 7, 8],
        }).Build();

        Assert.Throws<InvalidImageContentException>(() => Image.Load(mismatched));
    }

    [Fact]
    public void AnImpossibleEntryCountIsRejectedBeforeAnythingIsAllocated()
    {
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            Samples = [1, 2],
        }).Build();

        // The directory of a classic TIFF starts with a 16-bit entry count; claiming 60,000 entries cannot fit
        var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((int)directoryOffset), 60_000);
        Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
    }

    [Fact]
    public void AMissingRequiredTagIsReportedAsMalformedContent()
    {
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 1,
            OmitPhotometric = true,
            Samples = [1, 2],
        }).Build();

        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
        Assert.Contains("PhotometricInterpretation", exception.Message, StringComparison.Ordinal);
    }

    // The lenient repairs are the readings libtiff 4.7.2 (tiffcp), Pillow 11.3 and Apple ImageIO (sips) agree on, measured
    // on the same pages; the pages they disagree on stay rejected in both modes

    [Fact]
    public void LenientDecodingReadsTheUndescribedFourthSampleOfAnRgbPageAsStraightAlpha()
    {
        // libtiff, Pillow and Apple ImageIO read it as an alpha channel that is not associated with the color
        var eightBit = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 2, Height = 1, SamplesPerPixel = 4, Photometric = 2, Samples = [255, 128, 0, 64, 1, 2, 3, 255] }).Build();
        AssertLenientRepair(eightBit, "ExtraSamples", rejectedByIdentify: true, [new Rgba32(255, 128, 0, 64), new Rgba32(1, 2, 3, 255)]);

        var sixteenBit = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 1, Height = 1, BitsPerSample = 16, SamplesPerPixel = 4, Photometric = 2, PlanarConfiguration = 2, Samples = [0xFF, 0xFF, 0, 0x80, 0, 0, 0, 0x40] }).Build();
        AssertLenientRepair(sixteenBit, "ExtraSamples", rejectedByIdentify: true, [new Rgba64(0xFFFF, 0x8000, 0, 0x4000)]);

        // The extra sample of the other color models, and a tag without value, say nothing
        foreach (var (photometric, samplesPerPixel) in new[] { (1, 2), (5, 5), (8, 4) })
        {
            var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 1, Height = 1, SamplesPerPixel = samplesPerPixel, Photometric = photometric, Samples = new byte[samplesPerPixel] }).Build();
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(data, new ImageIdentifyOptions { Configuration = LenientConfiguration }));
        }

        var page = new TiffPageSpec { Width = 1, Height = 1, SamplesPerPixel = 4, Photometric = 2, Samples = [1, 2, 3, 4] };
        page.ExtraFields.Add(new TiffFieldSpec(338, 3, []) { CountOverride = 0 });
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(page).Build(), LenientOptions));
    }

    [Fact]
    public void LenientDecodingAppliesOneBitsPerSampleValueToEverySample()
    {
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 2,
            SamplesPerPixel = 3,
            Photometric = 2,
            OmitBitsPerSample = true,
            ExtraFields = { TiffFieldSpec.Short(258, 8) },
            Samples = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120],
        }).Build();

        AssertLenientRepair(data, "declares 1 BitsPerSample values for 3 samples per pixel", rejectedByIdentify: true, [new Rgb24(10, 20, 30), new Rgb24(40, 50, 60), new Rgb24(70, 80, 90), new Rgb24(100, 110, 120)]);
        Assert.Equal(8, Image.Identify(data, new ImageIdentifyOptions { Configuration = LenientConfiguration }).BitsPerComponent);

        // Pillow and Apple ImageIO reject two values for three samples, which libtiff completes with the first one
        var twoValues = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 2,
            SamplesPerPixel = 3,
            Photometric = 2,
            OmitBitsPerSample = true,
            ExtraFields = { TiffFieldSpec.Shorts(258, [8, 8]) },
            Samples = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120],
        }).Build();

        Assert.Throws<InvalidImageContentException>(() => Image.Load(twoValues));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(twoValues, LenientOptions));
    }

    [Fact]
    public void LenientDecodingIgnoresPerSampleValuesBeyondTheSamples()
    {
        // The values past the number of samples are ignored, even when they differ from the others
        AssertLenientRepair(GrayPage(new TiffFieldSpec(258, 3, [8, 8, 8])), "The TIFF tag 258 declares 3 values; at most 1 are supported.", rejectedByIdentify: true, Grays(10, 20, 30, 40, 50, 60, 70, 80));
        AssertLenientRepair(RgbPage(new TiffFieldSpec(258, 3, [8, 8, 8, 16])), "The TIFF tag 258 declares 4 values; at most 3 are supported.", rejectedByIdentify: true, [new Rgb24(10, 20, 30), new Rgb24(40, 50, 60), new Rgb24(70, 80, 90), new Rgb24(100, 110, 120)]);
        AssertLenientRepair(RgbPage(TiffFieldSpec.Shorts(258, [8, 8, 8]), TiffFieldSpec.Shorts(339, [1, 1, 1, 1])), "The TIFF tag 339 declares 4 values; at most 3 are supported.", rejectedByIdentify: true, [new Rgb24(10, 20, 30), new Rgb24(40, 50, 60), new Rgb24(70, 80, 90), new Rgb24(100, 110, 120)]);

        static byte[] RgbPage(params TiffFieldSpec[] fields)
        {
            var page = new TiffPageSpec { Width = 2, Height = 2, SamplesPerPixel = 3, Photometric = 2, OmitBitsPerSample = true, Samples = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120] };
            foreach (var field in fields)
            {
                page.ExtraFields.Add(field);
            }

            return new TiffFileBuilder().AddPage(page).Build();
        }

        static byte[] GrayPage(TiffFieldSpec bitsPerSample) => new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 4,
            OmitBitsPerSample = true,
            ExtraFields = { bitsPerSample },
            Samples = [10, 20, 30, 40, 50, 60, 70, 80],
        }).Build();
    }

    [Fact]
    public void LenientDecodingReadsTheOnlyUncompressedBlockOfAPageFromItsGeometry()
    {
        // No byte counts: the strip, or the tile, is as long as its rows
        AssertLenientRepair(Gray2x4(byteCounts: null), "declares StripOffsets without the matching byte counts", rejectedByIdentify: true, Grays(10, 20, 30, 40, 50, 60, 70, 80));
        var tile = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 16,
            Height = 16,
            TileWidth = 16,
            TileLength = 16,
            OmitByteCounts = true,
            Samples = [.. Enumerable.Range(0, 256).Select(static value => (byte)value)],
        }).Build();
        AssertLenientRepair(tile, "declares TileOffsets without the matching byte counts", rejectedByIdentify: true, [.. Enumerable.Range(0, 256).Select(static value => new Gray8((byte)value))]);

        // A strip shorter than its rows, empty included, is read for the length of its rows
        AssertLenientRepair(Gray2x4(byteCounts: [0]), "declares 0 bytes for the uncompressed block 0; its geometry needs 8", rejectedByIdentify: false, Grays(10, 20, 30, 40, 50, 60, 70, 80));
        AssertLenientRepair(Gray2x4(byteCounts: [5]), "declares 5 bytes for the uncompressed block 0; its geometry needs 8", rejectedByIdentify: false, Grays(10, 20, 30, 40, 50, 60, 70, 80));

        // Rows past the end of the file are missing pixels
        var truncated = Gray2x4(byteCounts: null);
        SetStripOffset(truncated, (uint)truncated.Length - 4);
        Assert.Throws<InvalidImageContentException>(() => Image.Load(truncated, LenientOptions));

        // libtiff and Apple ImageIO reject several strips without byte counts (Pillow reads them), libtiff rejects a short
        // tile and a short strip among several, and the length of a compressed block is not given by its geometry (libtiff
        // then reads up to the end of the file, and fails on a PackBits strip that Pillow and ImageIO read)
        var strips = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 2, Height = 4, RowsPerStrip = 1, OmitByteCounts = true, Samples = [10, 20, 30, 40, 50, 60, 70, 80] }).Build();
        var shortStrip = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 2, Height = 4, RowsPerStrip = 2, OmitByteCounts = true, ExtraFields = { new TiffFieldSpec(279, 4, [4, 0]) }, Samples = [10, 20, 30, 40, 50, 60, 70, 80] }).Build();
        var compressed = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 2, Height = 4, Compression = 8, OmitByteCounts = true, Samples = [10, 20, 30, 40, 50, 60, 70, 80] }).Build();
        var shortTile = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 16,
            Height = 16,
            TileWidth = 16,
            TileLength = 16,
            OmitByteCounts = true,
            ExtraFields = { TiffFieldSpec.Long(325, 100) },
            Samples = new byte[256],
        }).Build();
        foreach (var data in new[] { strips, shortStrip, compressed, shortTile })
        {
            Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
            Assert.Throws<InvalidImageContentException>(() => Image.Load(data, LenientOptions));
        }

        static void SetStripOffset(byte[] data, uint offset)
        {
            var directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
            var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(directory));
            for (var i = 0; i < count; i++)
            {
                var entry = data.AsSpan(directory + 2 + (12 * i), 12);
                if (BinaryPrimitives.ReadUInt16LittleEndian(entry) == 273)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], offset);
                }
            }
        }
    }

    [Fact]
    public void LenientDecodingIgnoresByteCountsBeyondTheBlocks()
    {
        AssertLenientRepair(Gray2x4(byteCounts: [8, 0, 0, 0]), "The TIFF tag 279 declares 4 values; 1 are expected.", rejectedByIdentify: true, Grays(10, 20, 30, 40, 50, 60, 70, 80));
        var twoStrips = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 4,
            RowsPerStrip = 2,
            OmitByteCounts = true,
            ExtraFields = { new TiffFieldSpec(279, 4, [4, 4, 9, 9]) },
            Samples = [10, 20, 30, 40, 50, 60, 70, 80],
        }).Build();
        AssertLenientRepair(twoStrips, "The TIFF tag 279 declares 4 values; 2 are expected.", rejectedByIdentify: true, Grays(10, 20, 30, 40, 50, 60, 70, 80));

        // libtiff ignores byte counts that are fewer than the strips, then rejects the strips without one
        var fewer = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = 2,
            Height = 4,
            RowsPerStrip = 1,
            OmitByteCounts = true,
            ExtraFields = { TiffFieldSpec.Long(279, 2) },
            Samples = [10, 20, 30, 40, 50, 60, 70, 80],
        }).Build();
        Assert.Throws<InvalidImageContentException>(() => Image.Load(fewer));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(fewer, LenientOptions));
    }

    [Fact]
    public async Task LenientDecodingKeepsTheResourceLimits()
    {
        // A non-seekable stream is buffered whole: exactly its length in encoded bytes, in both modes
        var data = Gray2x4(byteCounts: null);
        using (await InputVariants.LoadAsync(InputVariant.NonSeekableStream, data, ImageFormat.Tiff, Options(data.Length), XunitCancellationToken))
        {
        }

        var exception = await Assert.ThrowsAsync<ImageResourceLimitException>(() => InputVariants.LoadAsync(InputVariant.NonSeekableStream, data, ImageFormat.Tiff, Options(data.Length - 1), XunitCancellationToken));
        Assert.Equal(ImageResourceLimitKind.EncodedBytes, exception.Kind);

        var pixels = new ImageDecodeOptions { Configuration = new ImageConfiguration { DecodingStrictness = DecodingStrictness.Lenient, Limits = new ImageResourceLimits { MaxFramePixels = 7 } } };
        Assert.Equal(ImageResourceLimitKind.FramePixels, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, pixels)).Kind);

        static ImageDecodeOptions Options(int maxEncodedBytes) => new()
        {
            Configuration = new ImageConfiguration { DecodingStrictness = DecodingStrictness.Lenient, Limits = new ImageResourceLimits { MaxEncodedBytes = maxEncodedBytes } },
        };
    }

    [Fact]
    public void TheNumberOfPagesIsBoundedByTheFrameLimit()
    {
        var builder = new TiffFileBuilder();
        for (var i = 0; i < 4; i++)
        {
            builder.AddPage(new TiffPageSpec { Width = 1, Height = 1, Samples = [(byte)i] });
        }

        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFrames = 2 } };
        Assert.Throws<ImageResourceLimitException>(() => ImageCollection.Load(builder.Build(), configuration));
    }

    /// <summary>The inputs a TIFF is buffered whole from: every one that is not a synchronous read of a seekable source.</summary>
    public static TheoryData<InputVariant> BufferedVariants =>
        [InputVariant.Span, InputVariant.NonSeekableStream, InputVariant.ShortReadStream, InputVariant.AsyncPath, InputVariant.AsyncStream, InputVariant.AsyncShortReadStream];

    [Theory]
    [MemberData(nameof(BufferedVariants))]
    public async Task ABufferedInputNeedsExactlyItsLengthInEncodedBytes(InputVariant variant)
    {
        // The whole input is buffered up to its end, which a stream only reports once it is read past
        await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, Gray(bigEndian: false, bigTiff: false), ImageFormat.Tiff, XunitCancellationToken);
        await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, Gray(bigEndian: true, bigTiff: true), ImageFormat.Tiff, XunitCancellationToken);
        await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, TwoPages(), ImageFormat.Tiff, XunitCancellationToken);
    }

    [Theory]
    [MemberData(nameof(BufferedVariants))]
    public async Task ABufferedInputJustAboveAGrowthBoundaryIsNotOverAllocated(InputVariant variant)
    {
        // The file is just above 64 KiB, a step of the doubling read buffer
        var data = new TiffFileBuilder()
            .AddPage(new TiffPageSpec { Width = 260, Height = 260, Samples = [.. Enumerable.Range(0, 260 * 260).Select(static value => (byte)value)] })
            .Build();
        var options = new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = data.Length } } };
        var (expected, spanPeak) = await LoadMeasuringPeakAsync(InputVariant.Span, data, options);
        var (actual, peak) = await LoadMeasuringPeakAsync(variant, data, options);
        Assert.Equal(expected, actual);

        // A span is decoded in place; a stream is buffered up to its length, never into a doubled buffer
        Assert.InRange(peak - spanPeak, 0, Internals.SlabPool.Shared.GetRentCapacity(data.Length + 1));

        static async Task<(byte[] Pixels, long PeakLiveBytes)> LoadMeasuringPeakAsync(InputVariant variant, byte[] data, ImageDecodeOptions options)
        {
            using var tracking = new Internals.AllocationTracking();
            using var image = await InputVariants.LoadAsync(variant, data, ImageFormat.Tiff, options, XunitCancellationToken);
            return (GetBytes(image), tracking.Scopes.Max(static scope => scope.GetDiagnostics().PeakLiveBytes));
        }
    }

    [Fact]
    public void ASequentialReaderRejectsTiffExplicitly()
    {
        using var stream = new MemoryStream(TwoPages());
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.OpenReader<Gray8>(stream));
        Assert.Contains("ImageCollection", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACollectionCannotBeLoadedFromASingleImageFormat()
    {
        var png = Codecs.SyntheticImages.Png(2, 2);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => ImageCollection.Load(png.AsSpan()));
        Assert.Equal(ImageFormat.Png, exception.Format);
    }

    [Fact]
    public void LzwDecodesTheExampleOfTheSpecification()
    {
        // TIFF 6.0, section 13: the strip 7 7 7 8 8 7 7 6 6 is written as the codes 256 7 258 8 8 258 6 6 257
        var strip = TiffReferenceCodecs.PackBitString(string.Concat(new[] { 256, 7, 258, 8, 8, 258, 6, 6, 257 }.Select(static code => Convert.ToString(code, 2).PadLeft(9, '0'))));
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 9, Height = 1, Compression = 5, EncodedBlocks = [strip], Samples = [] }).Build();
        Assert.Equal(Grays(7, 7, 7, 8, 8, 7, 7, 6, 6), Decode<Gray8>(data));
    }

    [Theory]
    [InlineData("256 7 258 257", 2, new byte[] { 7, 7 })]
    [InlineData("256 7 258 257", 3, new byte[] { 7, 7, 7 })]
    [InlineData("256 7 8 258 257", 3, new byte[] { 7, 8, 7 })]
    [InlineData("256 7 8 258 260 257", 6, new byte[] { 7, 8, 7, 8, 7, 8 })]
    [InlineData("256 7 8 258 260 257", 7, new byte[] { 7, 8, 7, 8, 7, 8, 7 })]
    [InlineData("256 7 8 258 260 256 9 258 257", 9, new byte[] { 7, 8, 7, 8, 7, 8, 7, 9, 9 })]
    public void LzwStringsAreCopiedAndTheLastOneIsCutAtTheEndOfTheBlock(string codes, int width, byte[] expected)
    {
        // Table codes are strings the block already wrote: 258 is the entry being defined (7 7) or an earlier pair (7 8),
        // 260 is the entry being defined after 258 (7 8 7 8); a string past the end of the block is cut there. After a
        // clear, 258 is defined again
        var strip = TiffReferenceCodecs.PackBitString(string.Concat(codes.Split(' ').Select(static code => Convert.ToString(int.Parse(code, CultureInfo.InvariantCulture), 2).PadLeft(9, '0'))));
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = width, Height = 1, Compression = 5, EncodedBlocks = [strip], Samples = [] }).Build();
        Assert.Equal(Grays(expected), Decode<Gray8>(data));
    }

    [Theory]
    [InlineData(5, 600, 1)]
    [InlineData(5, 5000, 1)]
    [InlineData(5, 20000, 7)]
    [InlineData(32773, 600, 1)]
    [InlineData(32773, 20000, 7)]
    public void LzwAndPackBitsStripsDecodeToTheirSamples(int compression, int length, int rowsPerStrip)
    {
        // Noise makes a new LZW string of almost every byte (the codes grow to 12 bits and the table is cleared), runs
        // make the strings of a table that refers to itself, and a row of noise is a row of PackBits literals
        var width = 100;
        var height = length / width;
        var samples = new byte[width * height];
        Noise(samples, seed: length);
        samples.AsSpan(width * (height / 2), width * 2).Fill(42);
        samples.AsSpan(0, 31).Fill(200);
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = width, Height = height, Compression = compression, RowsPerStrip = rowsPerStrip * 20, Samples = samples }).Build();
        Assert.Equal(Grays(samples), Decode<Gray8>(data));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(32773)]
    public void LzwAndPackBitsWorkWithTilesThePredictorAndSixteenBitSamples(int compression)
    {
        // 40x24 RGB pixels in 16x16 tiles: the tiles of the right and bottom edges are padded
        var samples = new byte[40 * 24 * 3];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)((i / 3) + (i % 3 * 50));
        }

        var tiled = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 40, Height = 24, SamplesPerPixel = 3, Photometric = 2, Compression = compression, Predictor = 2, TileWidth = 16, TileLength = 16, Samples = samples }).Build();
        var decoded = Decode<Rgb24>(tiled);
        for (var i = 0; i < decoded.Length; i++)
        {
            Assert.Equal(new Rgb24(samples[i * 3], samples[(i * 3) + 1], samples[(i * 3) + 2]), decoded[i]);
        }

        var words = new ushort[] { 0, 1, 65535, 32768, 513, 514, 40000, 3 };
        var bytes = new byte[words.Length * 2];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), words[i]);
        }

        var deep = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 4, Height = 2, BitsPerSample = 16, Compression = compression, Predictor = 2, Samples = bytes }).Build();
        Assert.Equal([.. words.Select(static value => new Gray16(value))], Decode<Gray16>(deep));
    }

    [Fact]
    public void LzwCodeSizesChangeWhereTheSpecificationSaysSo()
    {
        // A sequence without a repeated pair of bytes makes one code of every byte, so the number of bytes says which
        // entry the table has reached when the strip ends: the lengths cover the strips whose last codes are read just
        // before, at and after each change of code size (511, 1023 and 2047), and the clearing of the table (4093)
        var sequence = SequenceWithoutRepeatedPair(4200);
        foreach (var boundary in new[] { 254, 766, 1790, 3836 })
        {
            for (var length = boundary - 4; length <= boundary + 4; length++)
            {
                var samples = sequence[..length];
                var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = length, Height = 1, Compression = 5, Samples = samples }).Build();
                Assert.Equal(Grays(samples), Decode<Gray8>(data));
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LzwDecoderAgreesWithTheReferenceDecoderOnRandomStreams()
    {
        // The strips of predictor output (small differences: short strings), of noise, and of random valid codes (long
        // strings, malformed codes, clears), whole or truncated, into destinations of every size around their output,
        // pre-filled with garbage: the bytes the decoder reports must be the bytes of the reference decoder
        var random = new Random(20261208);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(LzwDecoderAgreesWithTheReferenceDecoderOnRandomStreams));
        using var decoder = new TiffLzwDecoder(scope);
        for (var iteration = 0; iteration < 600; iteration++)
        {
            var stream = (iteration % 3) switch
            {
                0 => TiffReferenceCodecs.EncodeLzw(LzwSamples(random, predictor: true)),
                1 => TiffReferenceCodecs.EncodeLzw(LzwSamples(random, predictor: false)),
                _ => RandomLzwCodes(random),
            };

            if (random.Next(4) == 0)
            {
                stream = stream[..random.Next(stream.Length + 1)];
            }

            TiffReferenceCodecs.TryDecodeLzw(stream, int.MaxValue, out var full);
            var capacity = random.Next(5) switch
            {
                0 => full.Length,
                1 => full.Length + random.Next(1, 20),
                2 => random.Next(Math.Min(full.Length, 16) + 1),
                _ => random.Next(full.Length + 1),
            };

            var expectedResult = TiffReferenceCodecs.TryDecodeLzw(stream, capacity, out var expected);
            var destination = new byte[capacity];
            random.NextBytes(destination);
            var result = decoder.TryDecode(stream, destination, out var written);
            Assert.Equal(expectedResult, result);
            Assert.Equal(expected.Length, written);
            Assert.Equal(expected, destination[..written]);
        }
    }

    [Fact]
    public void MalformedLzwDataIsReportedAndTheOldBitOrderIsRejectedExplicitly()
    {
        static byte[] Page(string bits) => new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 4, Height = 1, Compression = 5, EncodedBlocks = [TiffReferenceCodecs.PackBitString(bits)], Samples = [] }).Build();

        // A code the table does not hold yet: 300 after one byte (the next code is 258)
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page("100000000 000000111 100101100")));

        // A table code as the first code after a clear: there is no string to extend
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page("100000000 100000010")));

        // The end of information code before the last sample, and data that simply stops
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page("100000000 000000111 100000001")));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page("100000000 000000111")));

        // The clear code of the LZW of TIFF 5.0 drafts, least significant bit first: 00 01
        var old = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 4, Height = 1, Compression = 5, EncodedBlocks = [[0x00, 0x01, 0x1C, 0x10]], Samples = [] }).Build();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(old));
        Assert.Equal("Compression: LZW with the old bit order", exception.Feature);
    }

    [Fact]
    public void PackBitsDecodesTheExampleOfItsSpecification()
    {
        // Apple Technical Note TN1023, which TIFF 6.0 section 9 refers to; the no-operation header (0x80) is skipped
        byte[] packed = [0xFE, 0xAA, 0x02, 0x80, 0x00, 0x2A, 0x80, 0xFD, 0xAA, 0x03, 0x80, 0x00, 0x2A, 0x22, 0xF7, 0xAA];
        byte[] unpacked = [0xAA, 0xAA, 0xAA, 0x80, 0x00, 0x2A, 0xAA, 0xAA, 0xAA, 0xAA, 0x80, 0x00, 0x2A, 0x22, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA];
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 24, Height = 1, Compression = 32773, EncodedBlocks = [packed], Samples = [] }).Build();
        Assert.Equal(Grays(unpacked), Decode<Gray8>(data));

        // A strip that ends before its last row, in a literal run or before the byte of a repeated run
        foreach (var truncated in new byte[][] { [0xFE, 0xAA, 0x02, 0x80], [0xFE, 0xAA, 0xFD], [0xFE, 0xAA] })
        {
            var broken = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 24, Height = 1, Compression = 32773, EncodedBlocks = [truncated], Samples = [] }).Build();
            Assert.Throws<InvalidImageContentException>(() => Image.Load(broken));
        }
    }

    // Six rows of eight pixels that need every kind of code: . is a pixel of a white run, # of a black run
    internal static readonly string[] FaxRows = ["........", "...##...", "########", "#.......", ".##.....", "........"];

    // The rows above in one dimension (ITU-T T.4, tables 2 and 3): white 8; white 3, black 2, white 3; white 0, black 8;
    // white 0, black 1, white 7; white 1, black 2, white 5
    internal static readonly string[] FaxRowsInOneDimension = ["10011", "1000 11 1000", "00110101 000101", "00110101 010 1111", "000111 11 1100", "10011"];

    // The same rows in two dimensions (ITU-T T.6, table 1), each one relative to the row above it (a white row for the
    // first one): V0; horizontal (white 3, black 2), V0; VL3, VR3; V0, horizontal (black 1, white 7); VR1, horizontal
    // (black 2, white 5); pass, V0
    internal static readonly string[] FaxRowsInTwoDimensions = ["1", "001 1000 11 1", "0000010 0000011", "1 001 010 1111", "011 001 11 1100", "0001 1"];

    internal const string FaxEndOfLine = "000000000001";

    [Fact]
    public void ModifiedHuffmanRowsStartOnByteBoundaries()
    {
        var strip = FaxRowsInOneDimension.SelectMany(TiffReferenceCodecs.PackBitString).ToArray();
        AssertFaxRows(strip, compression: 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GroupThreeRowsFollowEndOfLineCodes(bool fillBits)
    {
        // With fill bits, zeros are added before each end-of-line code so that it ends on a byte boundary
        var bits = new StringBuilder();
        foreach (var row in FaxRowsInOneDimension)
        {
            AppendEndOfLine(bits, fillBits);
            bits.Append(row.Replace(" ", "", StringComparison.Ordinal));
        }

        AssertFaxRows(TiffReferenceCodecs.PackBitString(bits.ToString()), compression: 3, options: fillBits ? 4u : 0u);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GroupThreeTwoDimensionalRowsAreTaggedAfterTheEndOfLineCode(bool fillBits)
    {
        // The bit after an end-of-line code is 1 for a row coded in one dimension: the first and the fourth here
        var bits = new StringBuilder();
        for (var row = 0; row < FaxRows.Length; row++)
        {
            var oneDimension = row is 0 or 3;
            AppendEndOfLine(bits, fillBits);
            bits.Append(oneDimension ? '1' : '0');
            bits.Append((oneDimension ? FaxRowsInOneDimension : FaxRowsInTwoDimensions)[row].Replace(" ", "", StringComparison.Ordinal));
        }

        AssertFaxRows(TiffReferenceCodecs.PackBitString(bits.ToString()), compression: 3, options: fillBits ? 5u : 1u);
    }

    [Fact]
    public void GroupFourRowsReferToTheRowAbove()
    {
        // The end-of-facsimile-block sequence (two end-of-line codes) follows the last row
        var bits = string.Concat(FaxRowsInTwoDimensions) + FaxEndOfLine + FaxEndOfLine;
        AssertFaxRows(TiffReferenceCodecs.PackBitString(bits), compression: 4);

        // The bits of each byte in the other order (FillOrder 2), the order of fax devices
        AssertFaxRows(TiffReferenceCodecs.ReverseBits(TiffReferenceCodecs.PackBitString(bits)), compression: 4, fillOrder: 2);

        // BlackIsZero displays the pixels of the white runs as black
        var reversed = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 8, Height = FaxRows.Length, BitsPerSample = 1, Photometric = 1, Compression = 4, EncodedBlocks = [TiffReferenceCodecs.PackBitString(bits)], Samples = [] }).Build();
        Assert.Equal([.. FaxRows.SelectMany(static row => row.Select(static pixel => new Gray8(pixel == '#' ? (byte)255 : (byte)0)))], Decode<Gray8>(reversed));
    }

    [Fact]
    public void FaxRunsLongerThanTheLongestMakeUpCodeRepeatIt()
    {
        // 5,200 pixels: 2560 + 2560 + 64 + 16 white; the same in black after a white run of 0; then 2623 white (2560 + 63)
        // and 2577 black (2560 + 17). The make-up codes from 1792 are shared by both colors
        const string Run2560 = "000000011111";
        string[] rows =
        [
            Run2560 + Run2560 + "11011" + "101010",
            "00110101" + Run2560 + Run2560 + "0000001111" + "0000010111",
            Run2560 + "00110100" + Run2560 + "0000011000",
        ];

        var strip = rows.SelectMany(TiffReferenceCodecs.PackBitString).ToArray();
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5200, Height = 3, BitsPerSample = 1, Photometric = 0, Compression = 2, EncodedBlocks = [strip], Samples = [] }).Build();
        var pixels = Decode<Gray8>(data);
        for (var x = 0; x < 5200; x++)
        {
            Assert.Equal(255, pixels[x].Value);
            Assert.Equal(0, pixels[5200 + x].Value);
            Assert.Equal(x < 2623 ? 255 : 0, pixels[10400 + x].Value);
        }
    }

    /// <summary>
    /// The strips of a 53x12 bilevel image (<see cref="IsFaxPatternBlack"/>) as libtiff wrote them (<c>tiffcp -c</c> of
    /// libtiff 4.7.2, and the libtiff of Pillow 11.3.0 for modified Huffman), an encoder that shares nothing with the
    /// library: modified Huffman, Group 3 in one and two dimensions with and without fill bits, and Group 4 in both fill
    /// orders. libtiff wrote <c>BlackIsZero</c> pages, so the black pixels of the pattern are the white runs.
    /// </summary>
    private static readonly (string Name, int Compression, uint Options, int FillOrder, string Strip)[] LibTiffFaxStripCases =
    [
        ("modified Huffman", 2, 0, 1, "350370241d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8735c7c743a1d3a74f8f8f0e9d3c3a1f1d0e9d0e87354e874f0f8e8743a74e9f1f1e1d3a78743e383543a1f1e743a787c743a1d3a74f8f8f0e9d381d3a743a1d0f8f3a1d3c3e3a1d0e9d3a7c7c7435c7c7dd3a743a1d0f8f3a1d3c3e3a1d0e9d3a354e9d0f0f8fba74e8743a1f1e743a787c74383543e3a1e74e8787c7dd3a743a1d0f8f3a1d38743a743a1f1d0f3a743c3e3ee9d3a1d0e87c741d0f8fc21d3a1d0f8e879d3a1e1f1f74e9d0"),
        ("Group 3, one dimension", 3, 0, 1, "00135037001240011d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8700135c7c743a1d3a74f8f8f0e9d3c3a1f1d0e9d0e87001354e874f0f8e8743a74e9f1f1e1d3a78743e38009aa1d0f8f3a1d3c3e3a1d0e9d3a7c7c7874e9c00474e9d0e8743e3ce874f0f8e8743a74e9f1f1d0009ae3e3ee9d3a1d0e87c79d0e9e1f1d0e874e9d0009aa74e8787c7dd3a743a1d0f8f3a1d3c3e3a1c004d50f8e879d3a1e1f1f74e9d0e8743e3ce874e002e874e8743e3a1e74e8787c7dd3a743a1d0f8e8004743e3f0874e8743e3a1e74e8787c7dd3a740"),
        ("Group 3, two dimensions", 3, 1, 1, "0019a81b80089206e0031d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e870012da4925b56b1ed47da497c0066a9d0e9e1f1d0e874e9d3e3e3c3a74f0e87c7001692a54946a9040aaa12aa49540063a74e8743a1f1e743a787c743a1d3a74f8f8e8004aaad542054952a4a354820555800cd53a743c3e3ee9d3a1d0e87c79d0e9e1f1d0e002d524aa82aab550815254a92800dd0e9d0e87c743ce9d0f0f8fba74e8743a1f1d00092551a4a102aa495505556ab0"),
        ("Group 3, two dimensions, fill bits", 3, 5, 1, "00019a81b800011240dc00018e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e8743a1d0e874380012da4925b56b1ed47da497c00019aa743a787c743a1d3a74f8f8f0e9d3c3a1f1c0001692a54946a9040aaa12aa49540018e9d3a1d0e87c79d0e9e1f1d0e874e9d3e3e3a00012aab550815254a928d5208155600019aa74e8787c7dd3a743a1d0f8f3a1d3c3e3a1c00016a925541555aa840a92a54940001ba1d3a1d0f8e879d3a1e1f1f74e9d0e8743e3a000124aa34942055492aa0aaad56"),
        ("Group 4", 4, 0, 1, "26a06e4903723a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a23a0956d2492dab58f6a3ed24bf54946a9040aaa12aa4954692f4952a4a354820555095524aad542054952a4a35482055509555555aa840a92a54946a9040aabaaa0aaad542054952a4a354baa495505556aa102a4a95251a4a102aa495505556aa102a4aa92a8d250815524aa82aab5580080080"),
        ("Group 4, least significant bit first", 4, 0, 2, "64057692c04e5cc4455cc4455cc4455cc4455cc4455cc4455cc4455cc4455cc4455cc4455cc4455cc4455c906a4b92b4d51a6fc5b724fd2a2956090255855425a962492fa95452ac1204aa0aa94a52b52a042aa95452ac1204aa0aa9aaaa5a150295542a29560902555d555055ab42a0924a25c52a5d25a90aaa6a55085452a9a45852085425a90aaa6a550854529554b1a410a84a521554d5aa01100001"),
    ];

    public static TheoryData<string> LibTiffFaxStrips => [.. LibTiffFaxStripCases.Select(static item => item.Name)];

    [Theory]
    [MemberData(nameof(LibTiffFaxStrips))]
    public void FaxStripsWrittenByLibTiffDecodeToTheirPattern(string name)
    {
        var (_, compression, options, fillOrder, strip) = LibTiffFaxStripCases.Single(item => item.Name == name);
        var page = new TiffPageSpec { Width = 53, Height = 12, BitsPerSample = 1, Photometric = 1, Compression = compression, FillOrder = fillOrder == 1 ? null : fillOrder, EncodedBlocks = [Convert.FromHexString(strip)], Samples = [] };
        if (compression == 3)
        {
            page.ExtraFields.Add(TiffFieldSpec.Long(292, options));
        }

        var pixels = Decode<Gray8>(new TiffFileBuilder().AddPage(page).Build());
        for (var y = 0; y < 12; y++)
        {
            for (var x = 0; x < 53; x++)
            {
                if (pixels[(y * 53) + x].Value != (IsFaxPatternBlack(x, y) ? 0 : 255))
                    Assert.Fail($"{name}: the pixel ({x}, {y}) is {pixels[(y * 53) + x].Value}.");
            }
        }
    }

    [Fact]
    public void MalformedFaxDataIsReportedAndTheUncompressedModeIsRejectedExplicitly()
    {
        static byte[] Page(int compression, string bits, int bitsPerSample = 1, uint? options = null)
        {
            var page = new TiffPageSpec { Width = 8, Height = 2, BitsPerSample = bitsPerSample, Photometric = 0, Compression = compression, EncodedBlocks = [TiffReferenceCodecs.PackBitString(bits)], Samples = [] };
            if (options is { } value)
            {
                page.ExtraFields.Add(TiffFieldSpec.Long(compression == 3 ? (ushort)292 : (ushort)293, value));
            }

            return new TiffFileBuilder().AddPage(page).Build();
        }

        // The data ends, or the end-of-facsimile-block sequence comes, before the second row
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(4, "1")));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(4, "1" + FaxEndOfLine + FaxEndOfLine)));

        // A two-dimensional code that does not exist, a run that passes the end of the row (white 9), a run code that
        // does not exist (nine zeros and a one), and a vertical code that puts a change before the first pixel (VL1 under a
        // black row, whose first change is at 0)
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(4, "0000000001 1111")));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(2, "10100000 10011000")));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(2, "0000000001000000 10011000")));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(4, "001 00110101 000101 010")));

        // A Group 3 row coded in two dimensions needs the tag bit of an end-of-line code
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(3, "1 10011 1 10011", options: 1)));

        // The CCITT compressions code bilevel data only
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(4, "11", bitsPerSample: 8)));

        // The uncompressed mode extension, declared by the options or met in the data
        var declared = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(4, "11", options: 2)));
        Assert.Equal("T6Options: uncompressed mode", declared.Feature);
        declared = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(3, FaxEndOfLine + "10011", options: 2)));
        Assert.Equal("T4Options: uncompressed mode", declared.Feature);
        var met = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(4, "1 0000001111")));
        Assert.Equal("Compression: CCITT uncompressed mode", met.Feature);

        // The predictor is not a part of these compressions
        var predicted = new TiffPageSpec { Width = 8, Height = 2, BitsPerSample = 1, Photometric = 0, Compression = 4, EncodedBlocks = [[0xC0]], Samples = [] };
        predicted.ExtraFields.Add(TiffFieldSpec.Short(317, 2));
        Assert.Equal(Enumerable.Repeat(new Gray8(255), 16), Decode<Gray8>(new TiffFileBuilder().AddPage(predicted).Build()));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(4, 1)]
    public void JpegStripsOfYCbCrSamplesDecodeLikeAJpegFile(int horizontal, int vertical)
    {
        // Three strips, each one a JPEG datastream of its own written by the test-side encoder, whose pixels are computed
        // from the specifications; the last strip holds the rows that are left
        (int H, int V)[] sampling = [(horizontal, vertical), (1, 1), (1, 1)];
        var strips = new[] { JpegTestImage.CreateRandom(21, 16, sampling, seed: 1), JpegTestImage.CreateRandom(21, 16, sampling, seed: 2), JpegTestImage.CreateRandom(21, 5, sampling, seed: 3) };
        var page = new TiffPageSpec { Width = 21, Height = 37, SamplesPerPixel = 3, Photometric = 6, Compression = 7, RowsPerStrip = 16, EncodedBlocks = [.. strips.Select(static strip => strip.Encode())], Samples = [] };
        page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [(ushort)horizontal, (ushort)vertical]));
        var data = new TiffFileBuilder().AddPage(page).Build();

        var info = Image.Identify(data);
        Assert.Equal(ImageColorModel.YCbCr, info.ColorModel);
        Assert.Equal(PixelFormat.Rgb24, info.PixelFormat);
        using var image = Image.Load(data);
        Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
        Assert.Equal([.. strips.SelectMany(static strip => strip.GetExpectedPixels())], GetBytes(image));
    }

    [Theory]
    [InlineData(2, 2, 3, false, 0, 8)]
    [InlineData(1, 1, 3, false, 0, 8)]
    [InlineData(2, 1, 3, true, 0, 8)]
    [InlineData(1, 1, 1, false, 0, 8)]
    [InlineData(1, 1, 1, true, 0, 8)]
    [InlineData(2, 2, 3, false, 2, 8)]
    [InlineData(2, 2, 3, false, 0, 12)]
    [InlineData(2, 1, 3, true, 2, 12)]
    [InlineData(1, 1, 1, false, 0, 12)]
    [InlineData(1, 1, 1, true, 0, 12)]
    public void OldJpegPagesWithTablesInTagsDecodeLikeTheirBlocks(int horizontal, int vertical, int componentCount, bool tiled, int restartInterval, int precision)
    {
        // TIFF 6.0 section 22: the tables are in JPEGQTables, JPEGDCTables and JPEGACTables, and each strip or tile holds
        // the entropy-coded data of a frame of its size, without markers. The blocks are written by the test-side encoder,
        // with the same tables, and the page is expected to have their pixels (libtiff reads such pages the same way)
        const int Width = 21;
        const int Height = 37;
        (int H, int V)[] sampling = componentCount == 1 ? [(1, 1)] : [(horizontal, vertical), (1, 1), (1, 1)];
        var blocks = CreateOldJpegBlocks(Width, Height, sampling, tiled, precision);
        var options = new JpegTestEncodeOptions { RestartInterval = restartInterval };
        var encoded = blocks.Select(block => ParseJpeg(block.Image.Encode(options))).ToArray();
        var tables = encoded[0];
        var page = new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            SamplesPerPixel = componentCount,
            BitsPerSample = precision,
            Photometric = componentCount == 1 ? 1 : 6,
            Compression = 6,
            RowsPerStrip = 16,
            TileWidth = tiled ? 16 : null,
            TileLength = tiled ? 16 : null,
            EncodedBlocks = [.. encoded.Select(static block => block.Scan)],
            Samples = [],
        };
        if (componentCount == 3)
        {
            page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [(ushort)horizontal, (ushort)vertical]));
        }

        if (restartInterval > 0)
        {
            page.ExtraFields.Add(TiffFieldSpec.Short(515, (ushort)restartInterval));
        }

        // The tables are appended to the file, at offsets the tags give: each component reads its own tables
        var blob = new List<byte>();
        var quantization = new ulong[componentCount];
        var dc = new ulong[componentCount];
        var ac = new ulong[componentCount];
        var data = BuildWithAppendedData(page, blob, offset =>
        {
            blob.Clear();
            for (var component = 0; component < componentCount; component++)
            {
                quantization[component] = offset + (ulong)blob.Count;
                blob.AddRange(tables.QuantizationTables[tables.ComponentQuantization[component]]);
                dc[component] = offset + (ulong)blob.Count;
                blob.AddRange(tables.HuffmanTables[(0, tables.ScanSelectors[component].Dc)]);
                ac[component] = offset + (ulong)blob.Count;
                blob.AddRange(tables.HuffmanTables[(1, tables.ScanSelectors[component].Ac)]);
            }

            return [new TiffFieldSpec(512, 3, [1]), new TiffFieldSpec(519, 4, quantization), new TiffFieldSpec(520, 4, dc), new TiffFieldSpec(521, 4, ac)];
        });

        using var image = Image.Load(data);
        Assert.Equal(blocks[0].Image.PixelFormat, image.PixelFormat);
        Assert.Equal(ComposeOldJpegPixels(Width, Height, blocks), GetExpectedLayoutBytes(image));
    }

    [Theory]
    [InlineData(false, 0, 8, false)]
    [InlineData(false, 0, 8, true)]
    [InlineData(false, 2, 8, false)]
    [InlineData(true, 0, 8, false)]
    [InlineData(true, 0, 8, true)]
    [InlineData(true, 2, 8, true)]
    [InlineData(false, 0, 12, false)]
    [InlineData(true, 0, 12, true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void OldJpegPlanesWithHuffmanTablesOfDifferentLengthsDecodeLikeTheirBlocks(bool tiled, int restartInterval, int precision, bool longestFirst)
    {
        // Each plane has its own tables, limited to the first symbols of the fixed codes of the test-side encoder (the code
        // of a symbol is its rank, so the other codes do not change): the frame headers of the planes start at different
        // offsets. The last strip is shorter than the others
        const int Width = 21;
        const int Height = 37;
        (int DcSymbols, int AcSymbols)[] planes = precision == 8 ? [(4, 1), (6, 9), (12, 162)] : [(4, 1), (6, 9), (16, 226)];
        if (longestFirst)
        {
            Array.Reverse(planes);
        }

        (int H, int V)[] sampling = [(1, 1)];
        var random = new Random(1234);
        ushort[][] quantization = [[.. Enumerable.Range(0, 64).Select(static i => (ushort)(i + 1))], [.. Enumerable.Repeat((ushort)1, 64)]];
        var blocks = new List<(int X, int Y, JpegTestImage Image)>[3];
        var encoded = new List<ParsedJpeg>();
        for (var plane = 0; plane < 3; plane++)
        {
            blocks[plane] = [];
            var (dcSymbols, acSymbols) = planes[plane];
            for (var y = 0; y < Height; y += 16)
            {
                for (var x = 0; x < Width; x += tiled ? 16 : Width)
                {
                    var block = JpegTestImage.FromCoefficients(tiled ? 16 : Width, tiled ? 16 : Math.Min(16, Height - y), sampling, quantization, (_, _, _) => CreateBlock(dcSymbols, acSymbols), precision: precision);
                    blocks[plane].Add((x, y, block));
                    encoded.Add(ParseJpeg(block.Encode(new JpegTestEncodeOptions { RestartInterval = restartInterval })));
                }
            }
        }

        var page = new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            SamplesPerPixel = 3,
            BitsPerSample = precision,
            Photometric = 2,
            Compression = 6,
            PlanarConfiguration = 2,
            RowsPerStrip = 16,
            TileWidth = tiled ? 16 : null,
            TileLength = tiled ? 16 : null,
            EncodedBlocks = [.. encoded.Select(static parsed => parsed.Scan)],
            Samples = [],
        };
        if (restartInterval > 0)
        {
            page.ExtraFields.Add(TiffFieldSpec.Short(515, (ushort)restartInterval));
        }

        var blob = new List<byte>();
        var data = BuildWithAppendedData(page, blob, offset =>
        {
            blob.Clear();
            var offsets = new ulong[3][];
            for (var plane = 0; plane < 3; plane++)
            {
                var tables = encoded[plane * blocks[0].Count];
                offsets[plane] = new ulong[3];
                offsets[plane][0] = offset + (ulong)blob.Count;
                blob.AddRange(tables.QuantizationTables[0]);
                offsets[plane][1] = offset + (ulong)blob.Count;
                blob.AddRange(KeepFirstSymbols(tables.HuffmanTables[(0, 0)], planes[plane].DcSymbols));
                offsets[plane][2] = offset + (ulong)blob.Count;
                blob.AddRange(KeepFirstSymbols(tables.HuffmanTables[(1, 0)], planes[plane].AcSymbols));
            }

            return [new TiffFieldSpec(512, 3, [1]), .. Enumerable.Range(0, 3).Select(table => new TiffFieldSpec((ushort)(519 + table), 4, [.. offsets.Select(values => values[table])]))];
        });

        using var image = Image.Load(data);
        var samples = blocks.Select(plane => ComposeOldJpegPixels(Width, Height, [.. plane])).ToArray();
        if (precision == 8)
        {
            Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
            Assert.Equal([.. Enumerable.Range(0, Width * Height).SelectMany(i => samples.Select(plane => plane[i]))], GetBytes(image));
        }
        else
        {
            Assert.Equal(PixelFormat.Rgb48, image.PixelFormat);
            Assert.Equal([.. Enumerable.Range(0, Width * Height).SelectMany(i => samples.SelectMany(plane => plane.AsSpan(i * 2, 2).ToArray()))], GetBytes(image));
        }

        // The DC differences have at most dcSymbols - 1 bits; the AC symbols after the end of block and ZRL are the runs of
        // no zeros, by category
        int[] CreateBlock(int dcSymbols, int acSymbols)
        {
            var largestDc = Math.Min((1 << (dcSymbols - 2)) - 1, 1000);
            while (true)
            {
                var block = new int[64];
                block[0] = random.Next(-largestDc, largestDc + 1);
                if (acSymbols > 1)
                {
                    block[1] = random.Next(1, 100);
                    block[8] = -random.Next(1, 100);
                }

                if (acSymbols > 100)
                {
                    block[10] = random.Next(1, 100);
                }

                if (JpegTestImage.TryTransform(block, quantization[0], precision, out _))
                    return block;
            }
        }

        static byte[] KeepFirstSymbols(byte[] table, int count)
        {
            var result = table.AsSpan(0, 16 + count).ToArray();
            result[Array.FindIndex(result, static value => value != 0)] = (byte)count;
            return result;
        }
    }

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 8)]
    [InlineData(false, 12)]
    [InlineData(true, 12)]
    public void OldJpegPagesWithAJpegInterchangeFormatDecodeLikeLibTiff(bool frameOfThePage, int precision)
    {
        // JPEGInterchangeFormat points at the markers of the image up to its start of scan, and each strip holds the
        // entropy-coded data of its rows, coded on its own: libtiff requires the frame of the header to be as tall as the
        // page and decodes each strip with its height. A frame as tall as a strip describes the same strips
        const int Width = 19;
        const int Height = 41;
        (int H, int V)[] sampling = [(2, 2), (1, 1), (1, 1)];
        var blocks = CreateOldJpegBlocks(Width, Height, sampling, tiled: false, precision);
        var datastreams = blocks.Select(static block => block.Image.Encode()).ToArray();
        var headerLength = ParseJpeg(datastreams[0]).HeaderLength;
        var header = datastreams[0][..headerLength];
        var frameMarker = precision == 8 ? (byte)0xC0 : (byte)0xC1;
        if (frameOfThePage)
        {
            var frame = FindSegment(header, frameMarker);
            header[frame + 5] = 0;
            header[frame + 6] = Height;
        }

        var page = new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            SamplesPerPixel = 3,
            BitsPerSample = precision,
            Photometric = 6,
            Compression = 6,
            RowsPerStrip = 16,
            EncodedBlocks = [.. datastreams.Select(static datastream => datastream[ParseJpeg(datastream).HeaderLength..^2])],
            Samples = [],
        };
        page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [2, 2]));
        var data = BuildWithAppendedData(page, [.. header], offset => [new TiffFieldSpec(513, 4, [offset]), new TiffFieldSpec(514, 4, [(ulong)header.Length])]);
        using (var image = Image.Load(data))
        {
            Assert.Equal(ComposeOldJpegPixels(Width, Height, blocks), GetExpectedLayoutBytes(image));
        }

        // A frame of another height describes neither the page nor its strips
        var frameHeader = header.ToArray();
        frameHeader[FindSegment(frameHeader, frameMarker) + 6] = 7;
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(BuildWithAppendedData(page, [.. frameHeader], offset => [new TiffFieldSpec(513, 4, [offset]), new TiffFieldSpec(514, 4, [(ulong)frameHeader.Length])])));

        // The frame codes the samples of the page: its precision must be the one of BitsPerSample
        var otherPrecision = header.ToArray();
        otherPrecision[FindSegment(otherPrecision, frameMarker) + 4] = (byte)(20 - precision);
        Assert.Throws<InvalidImageContentException>(() => Image.Load(BuildWithAppendedData(page, [.. otherPrecision], offset => [new TiffFieldSpec(513, 4, [offset]), new TiffFieldSpec(514, 4, [(ulong)otherPrecision.Length])])));
    }

    [Fact]
    public void OldJpegPagesWithoutStripsDecodeTheirJpegInterchangeFormat()
    {
        // Some writers store the whole JPEG datastream at JPEGInterchangeFormat, and no byte counts for the strips
        (int H, int V)[] sampling = [(2, 1), (1, 1), (1, 1)];
        var jpeg = JpegTestImage.CreateRandom(23, 18, sampling, seed: 41);
        var datastream = jpeg.Encode();
        var page = new TiffPageSpec { Width = 23, Height = 18, SamplesPerPixel = 3, Photometric = 6, Compression = 6, OmitByteCounts = true, EncodedBlocks = [[0]], Samples = [] };
        page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [2, 1]));
        var data = BuildWithAppendedData(page, [.. datastream], offset => [new TiffFieldSpec(513, 4, [offset]), new TiffFieldSpec(514, 4, [(ulong)datastream.Length])]);
        var info = Image.Identify(data);
        Assert.Equal(ImageColorModel.YCbCr, info.ColorModel);
        using var image = Image.Load(data);
        Assert.Equal(jpeg.GetExpectedPixels(), GetBytes(image));

        // Without its length, the datastream cannot be delimited
        var withoutLength = BuildWithAppendedData(page, [.. datastream], offset => [new TiffFieldSpec(513, 4, [offset])]);
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(withoutLength));
    }

    [Fact]
    public void UnsupportedOrMalformedOldJpegPagesAreRejected()
    {
        var page = new TiffPageSpec { Width = 8, Height = 8, SamplesPerPixel = 1, Compression = 6, EncodedBlocks = [[0]], Samples = [] };
        Assert.Equal("Compression: old-style JPEG with JPEGProc 14", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(BuildWithAppendedData(page, [], _ => [new TiffFieldSpec(512, 3, [14])]))).Feature);

        // Neither an interchange format nor tables, an interchange format without start of scan or outside the input
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(BuildWithAppendedData(page, [], _ => [])));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(BuildWithAppendedData(page, [0xFF, 0xD8, 0xFF, 0xD9], offset => [new TiffFieldSpec(513, 4, [offset]), new TiffFieldSpec(514, 4, [4])])));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(BuildWithAppendedData(page, [], offset => [new TiffFieldSpec(513, 4, [offset + 100])])));

        // The DCT-based processes code 8- and 12-bit samples only
        var deep = new TiffPageSpec { Width = 8, Height = 8, SamplesPerPixel = 1, BitsPerSample = 10, Compression = 6, EncodedBlocks = [[0]], Samples = [] };
        Assert.Equal("Compression: old-style JPEG with 10-bit samples", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(new TiffFileBuilder().AddPage(deep).Build())).Feature);
    }

    /// <summary>The blocks of an old-style JPEG page: one test image per strip or 16x16 tile, all with the quantization tables of the first one.</summary>
    private static (int X, int Y, JpegTestImage Image)[] CreateOldJpegBlocks(int width, int height, (int H, int V)[] sampling, bool tiled, int precision = 8)
    {
        var result = new List<(int, int, JpegTestImage)>();
        ushort[][]? quantization = null;
        var seed = 100;
        for (var y = 0; y < height; y += 16)
        {
            for (var x = 0; x < width; x += tiled ? 16 : width)
            {
                // A tile is coded in full; a strip has the rows of the page it covers
                var blockWidth = tiled ? 16 : width;
                var blockHeight = tiled ? 16 : Math.Min(16, height - y);
                var random = JpegTestImage.CreateRandom(blockWidth, blockHeight, sampling, seed++, precision: precision);
                quantization ??= random.QuantizationTables;
                var image = JpegTestImage.FromCoefficients(blockWidth, blockHeight, sampling, quantization, (component, blockX, blockY) => random.Components[component].Blocks[(blockY * random.Components[component].BlocksX) + blockX], precision: precision);
                result.Add((x, y, image));
            }
        }

        return [.. result];
    }

    /// <summary>The pixels of a page made of the blocks of <see cref="CreateOldJpegBlocks"/>, in the layout of <see cref="JpegTestImage.GetExpectedPixels()"/>.</summary>
    private static byte[] ComposeOldJpegPixels(int width, int height, (int X, int Y, JpegTestImage Image)[] blocks)
    {
        var first = blocks[0].Image;
        var bytesPerPixel = first.Precision == 8 ? first.Components.Length : first.Components.Length == 1 ? 2 : 8;
        var result = new byte[width * height * bytesPerPixel];
        foreach (var (x, y, image) in blocks)
        {
            var pixels = image.GetExpectedPixels();
            for (var row = 0; row < image.Height && y + row < height; row++)
            {
                var columns = Math.Min(image.Width, width - x);
                pixels.AsSpan(row * image.Width * bytesPerPixel, columns * bytesPerPixel).CopyTo(result.AsSpan((((y + row) * width) + x) * bytesPerPixel));
            }
        }

        return result;
    }

    /// <summary>
    /// Builds a page whose tags point at bytes appended to the file: <paramref name="createFields"/> receives the offset of
    /// the appended bytes (the length of the file, which the values of the fields do not change) and gives the fields.
    /// </summary>
    private static byte[] BuildWithAppendedData(TiffPageSpec page, List<byte> appended, Func<ulong, TiffFieldSpec[]> createFields)
    {
        TiffPageSpec WithFields(TiffFieldSpec[] fields)
        {
            var copy = new TiffPageSpec { Width = page.Width, Height = page.Height, BitsPerSample = page.BitsPerSample, SamplesPerPixel = page.SamplesPerPixel, Photometric = page.Photometric, Compression = page.Compression, RowsPerStrip = page.RowsPerStrip, TileWidth = page.TileWidth, TileLength = page.TileLength, OmitByteCounts = page.OmitByteCounts, PlanarConfiguration = page.PlanarConfiguration, EncodedBlocks = page.EncodedBlocks, Samples = page.Samples };
            foreach (var field in page.ExtraFields.Concat(fields))
            {
                copy.ExtraFields.Add(field);
            }

            return copy;
        }

        var length = (ulong)new TiffFileBuilder().AddPage(WithFields(createFields(0))).Build().Length;
        var fields = createFields(length);
        return [.. new TiffFileBuilder().AddPage(WithFields(fields)).Build(), .. appended];
    }

    private static int FindSegment(byte[] datastream, byte marker)
    {
        var position = 2;
        while (datastream[position + 1] != marker)
        {
            position += 2 + ((datastream[position + 2] << 8) | datastream[position + 3]);
        }

        return position;
    }

    /// <summary>Reads the tables, the frame and the scan of a baseline datastream written by <see cref="JpegTestImage"/>.</summary>
    private static ParsedJpeg ParseJpeg(byte[] datastream)
    {
        var quantization = new Dictionary<int, byte[]>();
        var huffman = new Dictionary<(int Class, int Id), byte[]>();
        var componentQuantization = new List<int>();
        var selectors = new List<(int Dc, int Ac)>();
        var position = 2;
        while (true)
        {
            var marker = datastream[position + 1];
            var length = (datastream[position + 2] << 8) | datastream[position + 3];
            var payload = datastream.AsSpan(position + 4, length - 2);
            switch (marker)
            {
                case 0xDB:
                    for (var i = 0; i < payload.Length; i += 65)
                    {
                        quantization[payload[i] & 15] = payload.Slice(i + 1, 64).ToArray();
                    }

                    break;

                case 0xC4:
                    for (var i = 0; i < payload.Length;)
                    {
                        var count = 16;
                        for (var k = 0; k < 16; k++)
                        {
                            count += payload[i + 1 + k];
                        }

                        huffman[(payload[i] >> 4, payload[i] & 15)] = payload.Slice(i + 1, count).ToArray();
                        i += 1 + count;
                    }

                    break;

                case 0xC0 or 0xC1:
                    for (var i = 0; i < payload[5]; i++)
                    {
                        componentQuantization.Add(payload[6 + (i * 3) + 2]);
                    }

                    break;

                case 0xDA:
                    for (var i = 0; i < payload[0]; i++)
                    {
                        selectors.Add((payload[2 + (i * 2)] >> 4, payload[2 + (i * 2)] & 15));
                    }

                    position += 2 + length;
                    return new ParsedJpeg(quantization, huffman, [.. componentQuantization], [.. selectors], position, datastream[position..^2]);
            }

            position += 2 + length;
        }
    }

    private sealed record ParsedJpeg(Dictionary<int, byte[]> QuantizationTables, Dictionary<(int Class, int Id), byte[]> HuffmanTables, int[] ComponentQuantization, (int Dc, int Ac)[] ScanSelectors, int HeaderLength, byte[] Scan);

    [Fact]
    public void JpegStripsUseTheTablesOfTheJpegTablesTag()
    {
        // TIFF Technical Note 2: the quantization and Huffman tables are stored once, in a datastream of their own, and
        // each strip is an abbreviated datastream without tables
        (int H, int V)[] sampling = [(2, 2), (1, 1), (1, 1)];
        var first = JpegTestImage.CreateRandom(19, 16, sampling, seed: 11);
        var (tables, firstStrip) = SplitJpegTables(first.Encode());
        var second = JpegTestImage.FromCoefficients(19, 9, sampling, first.QuantizationTables, (component, blockX, blockY) => first.Components[component].Blocks[(blockY * first.Components[component].BlocksX) + blockX]);
        var (_, secondStrip) = SplitJpegTables(second.Encode());

        TiffPageSpec Page(byte[]? jpegTables)
        {
            var page = new TiffPageSpec { Width = 19, Height = 25, SamplesPerPixel = 3, Photometric = 6, Compression = 7, RowsPerStrip = 16, EncodedBlocks = [firstStrip, secondStrip], Samples = [] };
            if (jpegTables is not null)
            {
                page.ExtraFields.Add(TiffFieldSpec.Bytes(347, 7, jpegTables));
            }

            return page;
        }

        using (var image = Image.Load(new TiffFileBuilder().AddPage(Page(tables)).Build()))
        {
            Assert.Equal([.. first.GetExpectedPixels(), .. second.GetExpectedPixels()], GetBytes(image));
        }

        // Without the tag the strips refer to tables nothing defines, and a tag that is not a datastream of tables is malformed
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(Page(jpegTables: null)).Build()));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(Page([0xFF, 0xD8, 0x12, 0x34])).Build()));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(Page([.. tables.AsSpan(0, tables.Length - 6)])).Build()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PagesThatReadTheSameJpegHeaderShareIt(bool oldJpeg)
    {
        // 100 pages whose JPEG header or JPEGTables is at the same place of the file, with an application segment of 60,000
        // bytes in it: a collection keeps the header of its pages, and one copy fits in the limit
        const int PageCount = 100;
        const int Offset = 8;
        var jpeg = JpegTestImage.CreateRandom(8, 8, [(1, 1)], seed: 7);
        var datastream = jpeg.Encode();
        byte[] application = [0xFF, 0xE5, 0xEA, 0x60, .. new byte[59998]];
        byte[] header;
        byte[] block;
        if (oldJpeg)
        {
            var headerLength = ParseJpeg(datastream).HeaderLength;
            header = [0xFF, 0xD8, .. application, .. datastream.AsSpan(2, headerLength - 2)];
            block = datastream[headerLength..^2];
        }
        else
        {
            (var tables, block) = SplitJpegTables(datastream);
            header = [0xFF, 0xD8, .. application, .. tables.AsSpan(2)];
        }

        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 1024 * 1024 } };
        var data = Build(static _ => 0);
        ImageCollection.Load(data, configuration).Dispose();
        var before = GC.GetAllocatedBytesForCurrentThread();
        using (var pages = ImageCollection.Load(data, configuration))
        {
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, PageCount * header.Length / 4);
            Assert.Equal(PageCount, pages.Count);
            foreach (var index in (int[])[0, PageCount - 1])
            {
                using var image = pages[index].Decode();
                Assert.Equal(jpeg.GetExpectedPixels(), GetBytes(image));
            }
        }

        if (!oldJpeg)
        {
            // Tables of other lengths are other tables: each page has its own
            var exception = Assert.Throws<ImageResourceLimitException>(() => ImageCollection.Load(Build(static page => page), configuration));
            Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
        }

        byte[] Build(Func<int, int> getMissingBytes)
        {
            var builder = new TiffFileBuilder { Gap = header.Length };
            for (var i = 0; i < PageCount; i++)
            {
                var page = new TiffPageSpec { Width = 8, Height = 8, Compression = oldJpeg ? 6 : 7, EncodedBlocks = [block], Samples = [] };
                if (oldJpeg)
                {
                    page.ExtraFields.Add(TiffFieldSpec.Long(513, Offset));
                    page.ExtraFields.Add(TiffFieldSpec.Long(514, (uint)header.Length));
                }
                else
                {
                    // The four bytes of the entry are the offset of its values
                    page.ExtraFields.Add(new TiffFieldSpec(347, 7, [Offset, 0, 0, 0]) { CountOverride = (ulong)(header.Length - getMissingBytes(i)) });
                }

                builder.AddPage(page);
            }

            var file = builder.Build();
            header.CopyTo(file, Offset);
            return file;
        }
    }

    [Fact]
    public void TheColorMapsOfThePagesAreLiveAllocations()
    {
        // 100 pages that read the color map of 256 colors at the same place of the file: each keeps the 1,536 bytes
        var builder = new TiffFileBuilder { Gap = 1536 };
        for (var i = 0; i < 100; i++)
        {
            var page = new TiffPageSpec { Width = 1, Height = 1, Photometric = 3, Samples = [0] };
            page.ExtraFields.Add(new TiffFieldSpec(320, 3, [8, 0]) { CountOverride = 768 });
            builder.AddPage(page);
        }

        var data = builder.Build();
        var exception = Assert.Throws<ImageResourceLimitException>(() => ImageCollection.Load(data, WithLimit(data.Length + 150_000)));
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
        using var pages = ImageCollection.Load(data, WithLimit(data.Length + 300_000));
        Assert.Equal(100, pages.Count);

        static ImageConfiguration WithLimit(long limit) => new() { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } };
    }

    [Fact]
    public void JpegTilesAreDecodedOneDatastreamEach()
    {
        // 40x24 pixels in 16x16 tiles: six datastreams, those of the right and bottom edges extend past the page
        (int H, int V)[] sampling = [(2, 1), (1, 1), (1, 1)];
        var tiles = Enumerable.Range(0, 6).Select(index => JpegTestImage.CreateRandom(16, 16, sampling, seed: 40 + index)).ToArray();
        var page = new TiffPageSpec { Width = 40, Height = 24, SamplesPerPixel = 3, Photometric = 6, Compression = 7, TileWidth = 16, TileLength = 16, EncodedBlocks = [.. tiles.Select(static tile => tile.Encode())], Samples = [] };
        page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [2, 1]));
        using var image = Image.Load(new TiffFileBuilder().AddPage(page).Build());
        var actual = GetBytes(image);
        var expected = tiles.Select(static tile => tile.GetExpectedPixels()).ToArray();
        for (var y = 0; y < 24; y++)
        {
            for (var x = 0; x < 40; x++)
            {
                var tile = expected[((y / 16) * 3) + (x / 16)].AsSpan((((y % 16) * 16) + (x % 16)) * 3, 3);
                if (!tile.SequenceEqual(actual.AsSpan(((y * 40) + x) * 3, 3)))
                    Assert.Fail($"The pixel ({x}, {y}) differs from the pixel of its tile.");
            }
        }
    }

    [Fact]
    public void TheRepeatedScansOfTheJpegTilesOfAPageShareOneBound()
    {
        static byte[] Create(int scanCount)
        {
            var tile = JpegTestImage.EncodeEmptyProgression(64, 64, scanCount);
            return new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 1024, Height = 1024, Photometric = 1, Compression = 7, TileWidth = 64, TileLength = 64, EncodedBlocks = [.. Enumerable.Repeat(tile, 256)], Samples = [] }).Build();
        }

        using (var image = Image.Load(Create(scanCount: 20)))
        {
            Assert.Equal(new Size(1024, 1024), image.Size);
        }

        // Each tile alone is far below the bound
        Image.Load(JpegTestImage.EncodeEmptyProgression(64, 64, scanCount: 883)).Dispose();
        var data = Create(scanCount: 883);
        Assert.Contains("repeats", Assert.Throws<ImageResourceLimitException>(() => Image.Load(data)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePhotometricInterpretationSaysWhatTheComponentsOfAJpegStripAre()
    {
        // Grayscale: one component, inverted when 0 is white
        var gray = JpegTestImage.CreateRandom(13, 9, [(1, 1)], seed: 5);
        var grayPixels = gray.GetExpectedPixels();
        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 13, Height = 9, Photometric = 1, Compression = 7, EncodedBlocks = [gray.Encode()], Samples = [] }).Build()))
        {
            Assert.Equal(PixelFormat.Gray8, image.PixelFormat);
            Assert.Equal(grayPixels, GetBytes(image));
        }

        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 13, Height = 9, Photometric = 0, Compression = 7, EncodedBlocks = [gray.Encode()], Samples = [] }).Build()))
        {
            Assert.Equal([.. grayPixels.Select(static value => (byte)(255 - value))], GetBytes(image));
        }

        // RGB: the three components are the samples, whatever the datastream would mean as a JPEG file (this one has no
        // Adobe segment and no R, G, B component identifiers: a JPEG file would convert it from YCbCr)
        (int H, int V)[] full = [(1, 1), (1, 1), (1, 1)];
        var color = JpegTestImage.CreateRandom(13, 9, full, seed: 6);
        var stored = Enumerable.Range(0, 3).Select(color.GetComponentSamples).ToArray();
        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 13, Height = 9, SamplesPerPixel = 3, Photometric = 2, Compression = 7, EncodedBlocks = [color.Encode()], Samples = [] }).Build()))
        {
            var actual = GetBytes(image);
            for (var i = 0; i < 13 * 9; i++)
            {
                Assert.Equal((stored[0][i], stored[1][i], stored[2][i]), (actual[i * 3], actual[(i * 3) + 1], actual[(i * 3) + 2]));
            }
        }

        // CMYK: the four components are ink amounts as TIFF stores them (0 is no ink), not the complements of a JPEG file
        var inks = JpegTestImage.CreateRandom(13, 9, [(1, 1), (1, 1), (1, 1), (1, 1)], seed: 7, inks: JpegTestInkCoding.CmykWithoutAdobe);
        var amounts = inks.GetExpectedInks().Select(static value => (byte)(255 - value)).ToArray();
        var cmyk = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 13, Height = 9, SamplesPerPixel = 4, Photometric = 5, Compression = 7, EncodedBlocks = [inks.Encode()], Samples = [] }).Build();
        using (var image = Image.Load(cmyk, InkOptions))
        {
            Assert.Empty(InkReference.Compare(amounts, GetBytes(image)));
        }
    }

    [Fact]
    public void Jpeg2000StripsDecodeToTheSamplesGivenToTheEncoderOfTheCodestream()
    {
        // The codestreams are written by opj_compress (Jpeg2000TestFiles): the page says what their components are.
        // Grayscale, inverted when 0 is white
        var gray = Jpeg2000TestFiles.GetPattern8(15);
        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 3, Photometric = 1, Compression = 34712, EncodedBlocks = [Jpeg2000TestFiles.Gray], Samples = [] }).Build()))
        {
            Assert.Equal(PixelFormat.Gray8, image.PixelFormat);
            Assert.Equal(gray, GetBytes(image));
        }

        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 3, Photometric = 0, Compression = 34712, EncodedBlocks = [Jpeg2000TestFiles.Gray], Samples = [] }).Build()))
        {
            Assert.Equal([.. gray.Select(static value => (byte)(255 - value))], GetBytes(image));
        }

        // RGB: the component transformation of the codestream is undone by its decoder
        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 3, SamplesPerPixel = 3, Photometric = 2, Compression = 34712, EncodedBlocks = [Jpeg2000TestFiles.Rgb], Samples = [] }).Build()))
        {
            Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
            Assert.Equal(Jpeg2000TestFiles.GetPattern8(45), GetBytes(image));
        }

        // 16-bit samples, whatever the byte order of the file
        foreach (var bigEndian in new[] { false, true })
        {
            using var image = Image.Load(new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec { Width = 5, Height = 3, BitsPerSample = 16, Photometric = 1, Compression = 34712, EncodedBlocks = [Jpeg2000TestFiles.Gray16], Samples = [] }).Build());
            Assert.Equal(PixelFormat.Gray16, image.PixelFormat);
            Assert.Equal(Jpeg2000TestFiles.GetPattern16(15), unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(image))).ToArray());
        }

        // A block may hold a whole JP2 file: its boxes are not interpreted. Here its fourth component is the unassociated
        // alpha of the page
        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 3, SamplesPerPixel = 4, Photometric = 2, Compression = 34712, ExtraSamples = [2], EncodedBlocks = [Jpeg2000TestFiles.RgbaFile], Samples = [] }).Build()))
        {
            Assert.Equal(PixelFormat.Rgba32, image.PixelFormat);
            Assert.Equal(Jpeg2000TestFiles.GetPattern8(60), GetBytes(image));
        }
    }

    [Fact]
    public void Jpeg2000StripsAndTilesAreDecodedOneCodestreamEach()
    {
        // Three strips of three rows: the last one holds the two rows the page still has, and a third one that is not kept
        var gray = Jpeg2000TestFiles.GetPattern8(15);
        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 8, Photometric = 1, Compression = 34712, RowsPerStrip = 3, EncodedBlocks = [Jpeg2000TestFiles.Gray, Jpeg2000TestFiles.Gray, Jpeg2000TestFiles.Gray], Samples = [] }).Build()))
        {
            var actual = GetBytes(image);
            for (var y = 0; y < 8; y++)
            {
                Assert.Equal(gray.AsSpan((y % 3) * 5, 5).ToArray(), actual.AsSpan(y * 5, 5).ToArray());
            }
        }

        // 20x14 pixels in tiles of 16x16, each of which is the codestream of a 13x11 image in four tiles of its own: the
        // codestream of a block must have the size of the block
        var tile = Jpeg2000TestFiles.Tiled;
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 20, Height = 14, SamplesPerPixel = 3, Photometric = 2, Compression = 34712, TileWidth = 16, TileLength = 16, EncodedBlocks = [tile, tile], Samples = [] }).Build()));

        // One strip that is this codestream: its four tiles fill the rows of the strip in any order
        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 13, Height = 11, SamplesPerPixel = 3, Photometric = 2, Compression = 34712, EncodedBlocks = [tile], Samples = [] }).Build()))
        {
            Assert.Equal(Jpeg2000TestFiles.GetPattern8(13 * 11 * 3), GetBytes(image));
        }
    }

    [Fact]
    public void CmykJpeg2000StripsAreConvertedLikeTheOtherCmykPages()
    {
        // Four components are the ink amounts of the page (0 is no ink)
        var inks = new byte[60];
        for (var i = 0; i < 15; i++)
        {
            inks[4 * i] = (byte)((i * 37) + 11);
            inks[(4 * i) + 1] = (byte)((i * 41) + 3);
            inks[(4 * i) + 2] = (byte)((i * 43) + 5);
            inks[(4 * i) + 3] = (byte)((i * 13) + 2);
        }

        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 3, SamplesPerPixel = 4, Photometric = 5, Compression = 34712, EncodedBlocks = [Jpeg2000TestFiles.FourComponents], Samples = [] }).Build();
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data));
        using var image = Image.Load(data, InkOptions);
        Assert.Empty(InkReference.Compare(inks, GetBytes(image)));
    }

    [Fact]
    public void AJpeg2000StripMustMatchThePageItBelongsTo()
    {
        static byte[] Page(int width, int height, int samplesPerPixel, int photometric, byte[] block, int bitsPerSample = 8, Action<TiffPageSpec>? configure = null)
        {
            var page = new TiffPageSpec { Width = width, Height = height, SamplesPerPixel = samplesPerPixel, BitsPerSample = bitsPerSample, Photometric = photometric, Compression = 34712, EncodedBlocks = [block], Samples = [] };
            configure?.Invoke(page);
            return new TiffFileBuilder().AddPage(page).Build();
        }

        var strip = Jpeg2000TestFiles.Rgb;
        Image.Load(Page(5, 3, 3, 2, strip)).Dispose();

        // A codestream taller than the strip is not the codestream of the strip; another width, too few rows, another
        // number of components, another depth
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(5, 2, 3, 2, strip)));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(4, 3, 3, 2, strip)));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(5, 4, 3, 2, strip)));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(5, 3, 1, 1, strip)));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(5, 3, 3, 2, strip, bitsPerSample: 16)));

        // A codestream that is cut, or that is not one
        var truncated = Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(5, 3, 3, 2, strip[..^20])));
        Assert.Equal(ImageFormat.Tiff, truncated.Format);
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(5, 3, 3, 2, strip[..^2])));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(5, 3, 3, 2, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14])));

        // A codestream of signed samples is not the one of a page of unsigned samples
        var signed = Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(5, 3, 1, 1, Jpeg2000TestFiles.Signed)));
        Assert.Equal(ImageFormat.Tiff, signed.Format);

        // What the codestream cannot be: a JPEG 2000 feature that is not supported is one of the page
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(6, 4, 3, 2, Jpeg2000TestFiles.Subsampled)));

        // What the page cannot declare with this compression: these are known from the directory, without reading a block
        Assert.Equal("Compression: JPEG 2000 with 4-bit samples", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(5, 3, 1, 1, Jpeg2000TestFiles.Gray4, bitsPerSample: 4))).Feature);
        Assert.Equal("Compression: JPEG 2000 with this sample layout", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(5, 3, 3, 6, strip))).Feature);

        // The predictor is not a part of this compression
        var predicted = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 3, SamplesPerPixel = 3, Photometric = 2, Compression = 34712, Predictor = 2, EncodedBlocks = [strip], Samples = [] }).Build();
        Assert.Equal(Decode<Rgb24>(Page(5, 3, 3, 2, strip)), Decode<Rgb24>(predicted));
    }

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(2, 1, true)]
    [InlineData(2, 2, false)]
    [InlineData(2, 2, true)]
    public void TwelveBitJpegStripsDecodeLikeATwelveBitJpegFile(int horizontal, int vertical, bool bigEndian)
    {
        // The datastreams of a page of 12-bit samples have 12-bit samples: they are decoded like a JPEG file of that
        // precision, each sample scaled to 16 bits. The expected pixels are those of the test-side encoder
        (int H, int V)[] sampling = [(horizontal, vertical), (1, 1), (1, 1)];
        var strips = new[] { JpegTestImage.CreateRandom(21, 16, sampling, seed: 81, precision: 12), JpegTestImage.CreateRandom(21, 16, sampling, seed: 82, precision: 12), JpegTestImage.CreateRandom(21, 5, sampling, seed: 83, precision: 12) };
        byte[] Build(TiffFieldSpec? referenceBlackWhite)
        {
            var page = new TiffPageSpec { Width = 21, Height = 37, SamplesPerPixel = 3, BitsPerSample = 12, Photometric = 6, Compression = 7, RowsPerStrip = 16, EncodedBlocks = [.. strips.Select(static strip => strip.Encode())], Samples = [] };
            page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [(ushort)horizontal, (ushort)vertical]));
            if (referenceBlackWhite is not null)
            {
                page.ExtraFields.Add(referenceBlackWhite);
            }

            return new TiffFileBuilder { BigEndian = bigEndian }.AddPage(page).Build();
        }

        var data = Build(referenceBlackWhite: null);
        var info = Image.Identify(data);
        Assert.Equal(ImageColorModel.YCbCr, info.ColorModel);
        Assert.Equal(PixelFormat.Rgb48, info.PixelFormat);
        Assert.Equal(12, info.BitsPerComponent);
        byte[] expected = [.. strips.SelectMany(static strip => strip.GetExpectedPixels())];
        using (var image = Image.Load(data))
        {
            Assert.Equal(PixelFormat.Rgb48, image.PixelFormat);
            Assert.Equal(expected, GetRgba64Bytes(image));
        }

        // The full range of 12-bit samples, which libtiff writes: black at 0, white at 4095, chroma centered on 2048
        using (var image = Image.Load(Build(new TiffFieldSpec(532, 5, [0, 1, 4095, 1, 2048, 1, 4095, 1, 2048, 1, 4095, 1]))))
        {
            Assert.Equal(expected, GetRgba64Bytes(image));
        }

        // The full range of 8-bit samples is another conversion for 12-bit ones
        Assert.Equal("Compression: JPEG with other YCbCr coefficients", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Build(new TiffFieldSpec(532, 5, [0, 1, 255, 1, 128, 1, 255, 1, 128, 1, 255, 1])))).Feature);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwelveBitJpegTilesAreDecodedOneDatastreamEach(bool bigEndian)
    {
        // 40x24 pixels in 16x16 tiles of 12-bit grayscale samples: the samples of a tile are kept in the byte order of the
        // file until the rows of the page are assembled
        var tiles = Enumerable.Range(0, 6).Select(index => JpegTestImage.CreateRandom(16, 16, [(1, 1)], seed: 90 + index, precision: 12)).ToArray();
        var expected = tiles.Select(static tile => unsafe(MemoryMarshal.Cast<byte, ushort>(tile.GetExpectedPixels().AsSpan())).ToArray()).ToArray();
        foreach (var photometric in new[] { 1, 0 })
        {
            var page = new TiffPageSpec { Width = 40, Height = 24, BitsPerSample = 12, Photometric = photometric, Compression = 7, TileWidth = 16, TileLength = 16, EncodedBlocks = [.. tiles.Select(static tile => tile.Encode())], Samples = [] };
            using var image = Image.Load(new TiffFileBuilder { BigEndian = bigEndian }.AddPage(page).Build());
            Assert.Equal(PixelFormat.Gray16, image.PixelFormat);
            var actual = unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(image).AsSpan()));
            for (var y = 0; y < 24; y++)
            {
                for (var x = 0; x < 40; x++)
                {
                    // 0 is white: the scaled samples are inverted
                    var sample = expected[((y / 16) * 3) + (x / 16)][((y % 16) * 16) + (x % 16)];
                    if (actual[(y * 40) + x] != (photometric == 0 ? ushort.MaxValue - sample : sample))
                        Assert.Fail($"The pixel ({x}, {y}) differs from the pixel of its tile.");
                }
            }
        }
    }

    [Fact]
    public void ThePhotometricInterpretationSaysWhatTheComponentsOfATwelveBitJpegStripAre()
    {
        // RGB: the three components are the samples, scaled to 16 bits (this datastream has no Adobe segment and no R, G,
        // B component identifiers: a JPEG file would convert it from YCbCr)
        (int H, int V)[] full = [(1, 1), (1, 1), (1, 1)];
        var color = JpegTestImage.CreateRandom(13, 9, full, seed: 6, precision: 12);
        var stored = Enumerable.Range(0, 3).Select(color.GetComponentValues).ToArray();
        using (var image = Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 13, Height = 9, SamplesPerPixel = 3, BitsPerSample = 12, Photometric = 2, Compression = 7, EncodedBlocks = [color.Encode()], Samples = [] }).Build()))
        {
            Assert.Equal(PixelFormat.Rgb48, image.PixelFormat);
            var actual = unsafe(MemoryMarshal.Cast<byte, ushort>(GetRgba64Bytes(image).AsSpan()));
            for (var i = 0; i < 13 * 9; i++)
            {
                Assert.Equal((Scale(stored[0][i]), Scale(stored[1][i]), Scale(stored[2][i]), ushort.MaxValue), (actual[i * 4], actual[(i * 4) + 1], actual[(i * 4) + 2], actual[(i * 4) + 3]));
            }
        }

        // CMYK: the four components are ink amounts as TIFF stores them (0 is no ink), not the complements of a JPEG file
        var inks = JpegTestImage.CreateRandom(13, 9, [(1, 1), (1, 1), (1, 1), (1, 1)], seed: 7, inks: JpegTestInkCoding.CmykWithoutAdobe, precision: 12);
        var amounts = inks.GetExpectedDeepInks().Select(static value => (ushort)(ushort.MaxValue - value)).ToArray();
        var cmyk = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 13, Height = 9, SamplesPerPixel = 4, BitsPerSample = 12, Photometric = 5, Compression = 7, EncodedBlocks = [inks.Encode()], Samples = [] }).Build();
        Assert.Equal(12, Image.Identify(cmyk).BitsPerComponent);
        using (var image = Image.Load(cmyk, InkOptions))
        {
            Assert.Equal(PixelFormat.Rgb48, image.PixelFormat);
            var pixels = unsafe(MemoryMarshal.Cast<byte, ushort>(GetRgba64Bytes(image).AsSpan()));
            var colors = new ushort[13 * 9 * 3];
            for (var pixel = 0; pixel < 13 * 9; pixel++)
            {
                pixels.Slice(4 * pixel, 3).CopyTo(colors.AsSpan(3 * pixel));
                Assert.Equal(ushort.MaxValue, pixels[(4 * pixel) + 3]);
            }

            Assert.Empty(InkReference.Compare(amounts, colors));
        }

        // The nearest 16-bit value of the same fraction of the range
        static ushort Scale(int sample) => (ushort)(((sample * 65535) + 2047) / 4095);
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(10, false)]
    [InlineData(12, true)]
    [InlineData(16, false)]
    [InlineData(16, true)]
    public void LosslessJpegStripsDecodeToTheirSamples(int bitsPerSample, bool bigEndian)
    {
        // The datastreams of a page may be lossless ones (T.81 Annex H), of any precision from 8 to 16 bits: the samples of
        // the page are the ones given to the test-side encoder, scaled to 16 bits when they have more than 8
        ushort[] Words(Image image) => bitsPerSample == 8 ? [.. GetBytes(image).Select(static value => (ushort)value)] : unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(image).AsSpan())).ToArray();
        var deep = bitsPerSample != 8;

        // Three strips of grayscale samples; 0 is white on the second page
        var strips = new[] { JpegLosslessTestImage.CreateRandom(21, 8, [(1, 1)], bitsPerSample, seed: 31), JpegLosslessTestImage.CreateRandom(21, 8, [(1, 1)], bitsPerSample, seed: 32), JpegLosslessTestImage.CreateRandom(21, 3, [(1, 1)], bitsPerSample, seed: 33) };
        ushort[] graySamples = [.. strips.SelectMany(strip => strip.GetStoredSamples().Select(sample => deep ? strip.ScaleToSixteenBits(sample) : (ushort)sample))];
        foreach (var photometric in new[] { 1, 0 })
        {
            var page = new TiffPageSpec { Width = 21, Height = 19, BitsPerSample = bitsPerSample, Photometric = photometric, Compression = 7, RowsPerStrip = 8, EncodedBlocks = [.. strips.Select((strip, index) => strip.Encode(new JpegLosslessTestOptions { Predictor = 1 + index, RestartRows = index }))], Samples = [] };
            var data = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(page).Build();
            Assert.Equal(bitsPerSample, Image.Identify(data).BitsPerComponent);
            using var image = Image.Load(data);
            Assert.Equal(deep ? PixelFormat.Gray16 : PixelFormat.Gray8, image.PixelFormat);
            var white = deep ? ushort.MaxValue : byte.MaxValue;
            Assert.Equal(photometric == 0 ? [.. graySamples.Select(sample => (ushort)(white - sample))] : graySamples, Words(image));
        }

        // RGB tiles: the three components are the samples (the datastream is the one of a YCbCr JPEG file)
        var tiles = Enumerable.Range(0, 4).Select(index => JpegLosslessTestImage.CreateRandom(16, 16, [(1, 1), (1, 1), (1, 1)], bitsPerSample, seed: 40 + index)).ToArray();
        var tiled = new TiffPageSpec { Width = 30, Height = 20, SamplesPerPixel = 3, BitsPerSample = bitsPerSample, Photometric = 2, Compression = 7, TileWidth = 16, TileLength = 16, EncodedBlocks = [.. tiles.Select(static tile => tile.Encode(new JpegLosslessTestOptions { Predictor = 4 }))], Samples = [] };
        using (var image = Image.Load(new TiffFileBuilder { BigEndian = bigEndian }.AddPage(tiled).Build()))
        {
            Assert.Equal(deep ? PixelFormat.Rgb48 : PixelFormat.Rgb24, image.PixelFormat);
            var actual = Words(image);
            const int Channels = 3;
            var stored = tiles.Select(static tile => tile.GetStoredSamples()).ToArray();
            for (var y = 0; y < 20; y++)
            {
                for (var x = 0; x < 30; x++)
                {
                    var tile = ((y / 16) * 2) + (x / 16);
                    for (var c = 0; c < 3; c++)
                    {
                        var sample = stored[tile][((((y % 16) * 16) + (x % 16)) * 3) + c];
                        if (actual[(((y * 30) + x) * Channels) + c] != (deep ? tiles[tile].ScaleToSixteenBits(sample) : sample))
                            Assert.Fail($"The sample {c} of the pixel ({x}, {y}) differs from the sample of its tile.");
                    }
                }
            }
        }

        // YCbCr with subsampled chroma: converted like the components of a JPEG file, at the precision of the samples
        var color = JpegLosslessTestImage.CreateRandom(17, 11, [(2, 2), (1, 1), (1, 1)], bitsPerSample, seed: 50);
        var ycbcr = new TiffPageSpec { Width = 17, Height = 11, SamplesPerPixel = 3, BitsPerSample = bitsPerSample, Photometric = 6, Compression = 7, EncodedBlocks = [color.Encode(new JpegLosslessTestOptions { Predictor = 7, PaddingSeed = 1 })], Samples = [] };
        ycbcr.ExtraFields.Add(TiffFieldSpec.Shorts(530, [2, 2]));
        using (var image = Image.Load(new TiffFileBuilder { BigEndian = bigEndian }.AddPage(ycbcr).Build()))
        {
            Assert.Equal(color.GetExpectedPixels(), deep ? GetRgba64Bytes(image) : GetBytes(image));
        }

        // A datastream of another precision is not the one of the page
        var other = JpegLosslessTestImage.CreateRandom(21, 19, [(1, 1)], bitsPerSample == 16 ? 15 : bitsPerSample + 1, seed: 34);
        var mismatch = new TiffPageSpec { Width = 21, Height = 19, BitsPerSample = bitsPerSample, Photometric = 1, Compression = 7, EncodedBlocks = [other.Encode()], Samples = [] };
        Assert.Contains($"the page declares {bitsPerSample}", Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(mismatch).Build())).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AJpegStripMustMatchThePageItBelongsTo()
    {
        (int H, int V)[] sampling = [(1, 1), (1, 1), (1, 1)];
        var strip = JpegTestImage.CreateRandom(16, 8, sampling, seed: 9).Encode();
        byte[] Page(int width, int height, int samplesPerPixel, int photometric, byte[] block, int bitsPerSample = 8, Action<TiffPageSpec>? configure = null)
        {
            var page = new TiffPageSpec { Width = width, Height = height, SamplesPerPixel = samplesPerPixel, BitsPerSample = bitsPerSample, Photometric = photometric, Compression = 7, EncodedBlocks = [block], Samples = [] };
            page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [1, 1]));
            configure?.Invoke(page);
            return new TiffFileBuilder().AddPage(page).Build();
        }

        Image.Load(Page(16, 8, 3, 6, strip)).Dispose();

        // Some writers give the last strip the height of the others: the rows past the page are not kept
        var lastStrip = new TiffPageSpec { Width = 16, Height = 13, SamplesPerPixel = 3, Photometric = 6, Compression = 7, RowsPerStrip = 8, EncodedBlocks = [strip, strip], Samples = [] };
        lastStrip.ExtraFields.Add(TiffFieldSpec.Shorts(530, [1, 1]));
        using (var padded = Image.Load(new TiffFileBuilder().AddPage(lastStrip).Build()))
        {
            Assert.Equal(new Size(16, 13), padded.Size);
        }

        // A frame taller than a strip would be decoded to be thrown away: it is not the frame of the strip
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(16, 5, 3, 6, strip)));

        // Another width, too few rows, another number of components
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(15, 8, 3, 6, strip)));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(16, 9, 3, 6, strip)));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(16, 8, 1, 1, strip)));

        // A datastream that is cut, or that is not one
        var truncated = Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(16, 8, 3, 6, strip[..^20])));
        Assert.Equal(ImageFormat.Tiff, truncated.Format);
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(16, 8, 3, 6, [1, 2, 3, 4])));

        // The lenient decoding of JPEG files does not apply to the datastream of a strip: it still needs its EOI marker
        var lenient = new ImageDecodeOptions { Configuration = new ImageConfiguration { DecodingStrictness = DecodingStrictness.Lenient } };
        Assert.Equal(ImageFormat.Tiff, Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(16, 8, 3, 6, strip[..^2]), lenient)).Format);

        // What a JPEG file cannot be either is reported for the page: here a frame of the JPG extension marker (0xFFC8)
        var extension = (byte[])strip.Clone();
        extension[extension.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC0]) + 1] = 0xC8;
        var unsupported = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(16, 8, 3, 6, extension)));
        Assert.Equal(ImageFormat.Tiff, unsupported.Format);
        Assert.Equal("Compression: JPEG extensions", unsupported.Feature);

        // And what a JPEG file can be is decoded: an arithmetic-coded datastream has the samples of the Huffman-coded one
        var image = JpegTestImage.CreateRandom(16, 8, sampling, seed: 9);
        using (var huffman = Image.Load(Page(16, 8, 3, 6, strip)))
        using (var arithmetic = Image.Load(Page(16, 8, 3, 6, image.Encode(new JpegTestEncodeOptions { Arithmetic = true, RestartInterval = 1 }))))
        {
            Assert.Equal(GetBytes(huffman), GetBytes(arithmetic));
        }

        // The samples of a datastream have the precision the page declares: the page is described without its strips
        var deep = JpegTestImage.CreateRandom(16, 8, sampling, seed: 9, precision: 12).Encode();
        Image.Load(Page(16, 8, 3, 6, deep, bitsPerSample: 12)).Dispose();
        Assert.Contains("samples of 12 bits; the page declares 8", Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(16, 8, 3, 6, deep))).Message, StringComparison.Ordinal);
        Assert.Contains("samples of 8 bits; the page declares 12", Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(16, 8, 3, 6, strip, bitsPerSample: 12))).Message, StringComparison.Ordinal);
        Assert.Contains("samples of 8 bits; the page declares 16", Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(16, 8, 3, 2, strip, bitsPerSample: 16))).Message, StringComparison.Ordinal);
        Assert.Equal(16, Image.Identify(Page(16, 8, 3, 2, strip, bitsPerSample: 16)).BitsPerComponent);

        // JPEG stores samples of 8 to 16 bits without alpha, no palette indexes, and YCbCr samples as JFIF defines them
        Assert.Equal("Compression: JPEG with 4-bit samples", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(16, 8, 1, 1, strip, bitsPerSample: 4))).Feature);
        Assert.Equal("BitsPerSample: 3", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(16, 8, 1, 1, strip, bitsPerSample: 3))).Feature);
        Assert.Equal("Compression: JPEG with this sample layout", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(16, 8, 4, 2, strip, configure: static page => page.ExtraFields.Add(TiffFieldSpec.Short(338, 2))))).Feature);
        Assert.Equal("Compression: JPEG with other YCbCr coefficients", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(16, 8, 3, 6, strip, configure: static page => page.ExtraFields.Add(new TiffFieldSpec(529, 5, [2126, 10000, 7152, 10000, 722, 10000]))))).Feature);
        Assert.Equal("Compression: JPEG with other YCbCr coefficients", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(16, 8, 3, 6, strip, configure: static page => page.ExtraFields.Add(new TiffFieldSpec(532, 5, [16, 1, 235, 1, 128, 1, 240, 1, 128, 1, 240, 1]))))).Feature);

        // The full-range values libtiff writes for JPEG are the ones of JFIF
        Image.Load(Page(16, 8, 3, 6, strip, configure: static page => page.ExtraFields.Add(new TiffFieldSpec(532, 5, [0, 1, 255, 1, 128, 1, 255, 1, 128, 1, 255, 1])))).Dispose();
    }

    [Fact]
    public void BilevelAndSmallGraySamplesAreScaledExactlyToEightBits()
    {
        // One bit per pixel, most significant bit first; a row is padded to a whole byte
        var bilevel = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 10, Height = 2, BitsPerSample = 1, Photometric = 1, Samples = [0b1010_0000, 0b1100_0000, 0b0000_1111, 0b0100_0000] }).Build();
        var info = Image.Identify(bilevel);
        Assert.Equal(1, info.BitsPerComponent);
        Assert.Equal(ImageColorModel.Grayscale, info.ColorModel);
        Assert.Equal(PixelFormat.Gray8, info.PixelFormat);
        Assert.Equal(Grays(255, 0, 255, 0, 0, 0, 0, 0, 255, 255, 0, 0, 0, 0, 255, 255, 255, 255, 0, 255), Decode<Gray8>(bilevel));

        // WhiteIsZero inverts; BitsPerSample defaults to 1
        var inverted = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 4, Height = 1, BitsPerSample = 1, Photometric = 0, OmitBitsPerSample = true, Samples = [0b1010_0000] }).Build();
        Assert.Equal(Grays(0, 255, 0, 255), Decode<Gray8>(inverted));

        // Two bits: 0, 1, 2, 3 are 0, 85, 170, 255. Four bits: n is 17 n
        var two = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 1, BitsPerSample = 2, Photometric = 1, Samples = [0b00_01_10_11, 0b10_00_00_00] }).Build();
        Assert.Equal(2, Image.Identify(two).BitsPerComponent);
        Assert.Equal(Grays(0, 85, 170, 255, 170), Decode<Gray8>(two));
        var four = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 3, Height = 1, BitsPerSample = 4, Photometric = 0, Samples = [0x0F, 0x70] }).Build();
        Assert.Equal(Grays(255, 0, 136), Decode<Gray8>(four));

        // The bits of each byte in the other order (FillOrder 2), the order of fax devices
        var reversed = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 10, Height = 1, BitsPerSample = 1, Photometric = 1, FillOrder = 2, Samples = [0b0000_0101, 0b0000_0011] }).Build();
        Assert.Equal(Grays(255, 0, 255, 0, 0, 0, 0, 0, 255, 255), Decode<Gray8>(reversed));
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 2, Height = 1, FillOrder = 3, Samples = [1, 2] }).Build()));
        Assert.Equal("FillOrder: 3", exception.Feature);

        // Bilevel tiles: a tile starts on a byte of the row whatever the sample width
        var samples = new byte[3 * 20];
        Noise(samples, seed: 4);
        var tiled = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 20, Height = 20, BitsPerSample = 1, Photometric = 1, Compression = 5, TileWidth = 16, TileLength = 16, Samples = samples }).Build();
        var pixels = Decode<Gray8>(tiled);
        for (var i = 0; i < 400; i++)
        {
            var (x, y) = (i % 20, i / 20);
            Assert.Equal(((samples[(y * 3) + (x / 8)] >> (7 - (x % 8))) & 1) * 255, pixels[i].Value);
        }
    }

    [Fact]
    public void PaletteIndexesDecodeToTheColorsOfTheColorMap()
    {
        // A color map stores all the red values, then the green ones, then the blue ones. Writers store an 8-bit color c
        // as 257 c or as 256 c: both are 8-bit colors
        ushort[] Map(int entries, int factor, params (int Index, byte R, byte G, byte B)[] colors)
        {
            var map = new ushort[entries * 3];
            foreach (var (index, r, g, b) in colors)
            {
                map[index] = (ushort)(r * factor);
                map[entries + index] = (ushort)(g * factor);
                map[(2 * entries) + index] = (ushort)(b * factor);
            }

            return map;
        }

        foreach (var factor in new[] { 257, 256 })
        {
            var page = new TiffPageSpec { Width = 3, Height = 1, Photometric = 3, Samples = [2, 0, 255] };
            page.ExtraFields.Add(TiffFieldSpec.Shorts(320, Map(256, factor, (0, 10, 20, 30), (2, 255, 0, 128), (255, 1, 2, 3))));
            var data = new TiffFileBuilder().AddPage(page).Build();
            var info = Image.Identify(data);
            Assert.Equal(ImageColorModel.Indexed, info.ColorModel);
            Assert.Equal(PixelFormat.Rgb24, info.PixelFormat);
            Assert.Equal(8, info.BitsPerComponent);
            Assert.Equal([new Rgb24(255, 0, 128), new Rgb24(10, 20, 30), new Rgb24(1, 2, 3)], Decode<Rgb24>(data));
        }

        // Indexes of 4, 2 and 1 bits are packed, the first one in the most significant bits
        var four = new TiffPageSpec { Width = 3, Height = 1, BitsPerSample = 4, Photometric = 3, Compression = 32773, Samples = [0xF1, 0x00] };
        four.ExtraFields.Add(TiffFieldSpec.Shorts(320, Map(16, 257, (0, 1, 1, 1), (1, 9, 8, 7), (15, 200, 100, 50))));
        Assert.Equal([new Rgb24(200, 100, 50), new Rgb24(9, 8, 7), new Rgb24(1, 1, 1)], Decode<Rgb24>(new TiffFileBuilder().AddPage(four).Build()));
        var two = new TiffPageSpec { Width = 4, Height = 1, BitsPerSample = 2, Photometric = 3, Samples = [0b11_00_01_10] };
        two.ExtraFields.Add(TiffFieldSpec.Shorts(320, Map(4, 257, (0, 0, 0, 0), (1, 1, 1, 1), (2, 2, 2, 2), (3, 3, 3, 3))));
        Assert.Equal([new Rgb24(3, 3, 3), new Rgb24(0, 0, 0), new Rgb24(1, 1, 1), new Rgb24(2, 2, 2)], Decode<Rgb24>(new TiffFileBuilder().AddPage(two).Build()));
        var one = new TiffPageSpec { Width = 3, Height = 1, BitsPerSample = 1, Photometric = 3, Samples = [0b101_00000] };
        one.ExtraFields.Add(TiffFieldSpec.Shorts(320, Map(2, 257, (0, 255, 255, 0), (1, 0, 0, 255))));
        Assert.Equal(1, Image.Identify(new TiffFileBuilder().AddPage(one).Build()).BitsPerComponent);
        Assert.Equal([new Rgb24(0, 0, 255), new Rgb24(255, 255, 0), new Rgb24(0, 0, 255)], Decode<Rgb24>(new TiffFileBuilder().AddPage(one).Build()));

        // Entries that are neither all multiples of 257 nor all multiples of 256 are colors that 8 bits cannot store:
        // the page keeps them, as opaque 16-bit pixels
        var deep = new TiffPageSpec { Width = 2, Height = 1, BitsPerSample = 1, Photometric = 3, Samples = [0b01_000000] };
        deep.ExtraFields.Add(TiffFieldSpec.Shorts(320, [1000, 65535, 2000, 257, 3000, 256]));
        var deepData = new TiffFileBuilder().AddPage(deep).Build();
        Assert.Equal(PixelFormat.Rgb48, Image.Identify(deepData).PixelFormat);
        Assert.Equal([new Rgba64(1000, 2000, 3000, 65535), new Rgba64(65535, 257, 256, 65535)], Decode<Rgba64>(deepData));
    }

    [Fact]
    public void AMalformedOrUnsupportedPaletteIsReported()
    {
        // No color map, a color map of another size, an alpha channel, 16-bit indexes
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 1, Height = 1, Photometric = 3, Samples = [0] }).Build()));
        var wrongSize = new TiffPageSpec { Width = 1, Height = 1, Photometric = 3, Samples = [0] };
        wrongSize.ExtraFields.Add(TiffFieldSpec.Shorts(320, new ushort[48]));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(wrongSize).Build()));

        var alpha = new TiffPageSpec { Width = 1, Height = 1, SamplesPerPixel = 2, Photometric = 3, ExtraSamples = [2], Samples = [0, 255] };
        alpha.ExtraFields.Add(TiffFieldSpec.Shorts(320, new ushort[768]));
        Assert.Equal("ExtraSamples: alpha with this sample layout", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(new TiffFileBuilder().AddPage(alpha).Build())).Feature);

        var deep = new TiffPageSpec { Width = 1, Height = 1, BitsPerSample = 16, Photometric = 3, Samples = [0, 0] };
        Assert.Equal("BitsPerSample: 16", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(new TiffFileBuilder().AddPage(deep).Build())).Feature);
    }

    [Theory]
    [InlineData(1, false, 1)]
    [InlineData(5, false, 3)]
    [InlineData(5, true, 3)]
    [InlineData(8, false, 1)]
    [InlineData(32773, true, 1)]
    public void CmykSamplesAreConvertedFromTheirInkAmounts(int compression, bool tiled, int rowsPerStrip)
    {
        // The samples of a separated page are ink amounts (0 is no ink): they are what the ICC conversion expects
        const int Width = 19;
        const int Height = 17;
        var inks = new byte[Width * Height * 4];
        Noise(inks, seed: compression);
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            SamplesPerPixel = 4,
            Photometric = 5,
            Compression = compression,
            RowsPerStrip = rowsPerStrip,
            TileWidth = tiled ? 16 : null,
            TileLength = tiled ? 16 : null,
            Samples = inks,
        }).Build();

        // Identification needs no conversion; a load does
        var info = Image.Identify(data);
        Assert.Equal(ImageColorModel.Cmyk, info.ColorModel);
        Assert.Equal(PixelFormat.Rgb24, info.PixelFormat);
        Assert.Null(info.Metadata.IccProfile);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data));
        Assert.Equal("PhotometricInterpretation: 5 without color conversion", exception.Feature);
        Assert.Equal(ImageFormat.Tiff, exception.Format);

        using var image = Image.Load(data, InkOptions);
        Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
        Assert.Equal(IccProfile.Srgb.Data.ToArray(), image.Metadata.IccProfile?.Data.ToArray());
        Assert.Empty(InkReference.Compare(inks, GetBytes(image)));
    }

    [Theory]
    [InlineData(1, false, 1, null)]
    [InlineData(5, false, 3, null)]
    [InlineData(5, true, 3, null)]
    [InlineData(8, false, 2, 2)]
    [InlineData(32773, true, 1, null)]
    public void CmykSamplesAreLoadedAsCmykPixels(int compression, bool tiled, int rowsPerStrip, int? planarConfiguration)
    {
        // The ink amounts are the pixels, without conversion
        const int Width = 19;
        const int Height = 17;
        var inks = new byte[Width * Height * 4];
        Noise(inks, seed: compression + 100);
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            SamplesPerPixel = 4,
            Photometric = 5,
            Compression = compression,
            RowsPerStrip = rowsPerStrip,
            TileWidth = tiled ? 16 : null,
            TileLength = tiled ? 16 : null,
            PlanarConfiguration = planarConfiguration,
            Samples = inks,
        }).Build();

        using (var image = Image.Load<Cmyk32>(data))
        {
            Assert.Equal(inks, GetBytes(image));
            Assert.Null(image.Metadata.IccProfile);
        }

        Assert.Equal(inks.Select(static ink => (ushort)(ink * 257)), Decode<Cmyk64>(data).SelectMany(static pixel => new[] { pixel.C, pixel.M, pixel.Y, pixel.K }));

        // A region has the inks of that area
        foreach (var region in GetRegions(Width, Height))
        {
            var area = Rectangle.Intersect(region, new Rectangle(0, 0, Width, Height));
            using var cropped = Image.Load<Cmyk32>(data, new ImageDecodeOptions { Region = region });
            Assert.Equal(area.Size, cropped.Size);
            Assert.Equal(Crop(inks, Width, 4, area), GetBytes(cropped));
        }

        // Another pixel format converts the inks with the conversion of the pixels, which is the one of the decoder
        using var direct = Image.Load(data, InkOptions);
        using var converted = Image.Load<Rgb24>(data, new ImageDecodeOptions { Conversion = new PixelConversionOptions { CmykConversion = new CmykPixelConversionOptions { CmykProfile = IccProfile.Cgats001CompatibleCmyk } } });
        Assert.Equal(GetBytes(direct), GetBytes(converted));
    }

    [Fact]
    public void SixteenBitCmykSamplesAreLoadedAsCmyk64PixelsAndAlphaIsNeverDropped()
    {
        foreach (var bigEndian in new[] { false, true })
        {
            var words = new ushort[5 * 3 * 4];
            for (var i = 0; i < words.Length; i++)
            {
                words[i] = (ushort)((i * 7919) + (i % 4 * 12345));
            }

            var bytes = new byte[words.Length * 2];
            for (var i = 0; i < words.Length; i++)
            {
                if (bigEndian)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), words[i]);
                }
                else
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), words[i]);
                }
            }

            var profile = IccTestProfiles.CmykLabLut16();
            var page = new TiffPageSpec { Width = 5, Height = 3, SamplesPerPixel = 4, BitsPerSample = 16, Photometric = 5, Compression = 5, Samples = bytes };
            page.ExtraFields.Add(TiffFieldSpec.Bytes(34675, 7, profile.Data.ToArray()));
            var deep = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(page).Build();
            using var image = Image.Load<Cmyk64>(deep);
            Assert.Equal(words, unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(image).AsSpan())).ToArray());
            Assert.Equal(profile.Data.ToArray(), image.Metadata.IccProfile?.Data.ToArray());
        }

        // CMYK pixels have no alpha: a page with alpha is only loaded with a conversion that keeps it
        var withAlpha = new byte[4 * 2 * 5];
        Noise(withAlpha, seed: 41);
        var data = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 4, Height = 2, SamplesPerPixel = 5, Photometric = 5, ExtraSamples = [2], Samples = withAlpha }).Build();
        Assert.Equal("PhotometricInterpretation: 5 with alpha as CMYK pixels", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load<Cmyk32>(data)).Feature);
        Assert.Equal("PhotometricInterpretation: 5 without color conversion", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data)).Feature);
    }

    [Fact]
    public void CmykSamplesKeepTheirAlphaAndTheirSixteenBits()
    {
        // Eight bits with an unassociated alpha sample: Rgba32, the alpha sample copied
        var inks = new byte[7 * 5 * 5];
        Noise(inks, seed: 21);
        var withAlpha = new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 7, Height = 5, SamplesPerPixel = 5, Photometric = 5, ExtraSamples = [2], Samples = inks }).Build();
        Assert.True(Image.Identify(withAlpha).MayHaveTransparency is true);
        using (var image = Image.Load(withAlpha, InkOptions))
        {
            Assert.Equal(PixelFormat.Rgba32, image.PixelFormat);
            var actual = GetBytes(image);
            var source = new byte[7 * 5 * 4];
            var colors = new byte[7 * 5 * 3];
            for (var i = 0; i < 7 * 5; i++)
            {
                inks.AsSpan(i * 5, 4).CopyTo(source.AsSpan(i * 4));
                actual.AsSpan(i * 4, 3).CopyTo(colors.AsSpan(i * 3));
                Assert.Equal(inks[(i * 5) + 4], actual[(i * 4) + 3]);
            }

            Assert.Empty(InkReference.Compare(source, colors));
        }

        // Sixteen bits, in both byte orders: Rgba64, opaque, converted with the precision of the samples
        foreach (var bigEndian in new[] { false, true })
        {
            var words = new ushort[5 * 3 * 4];
            for (var i = 0; i < words.Length; i++)
            {
                words[i] = (ushort)((i * 7919) + (i % 4 * 12345));
            }

            var bytes = new byte[words.Length * 2];
            for (var i = 0; i < words.Length; i++)
            {
                if (bigEndian)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), words[i]);
                }
                else
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), words[i]);
                }
            }

            var deep = new TiffFileBuilder { BigEndian = bigEndian }.AddPage(new TiffPageSpec { Width = 5, Height = 3, SamplesPerPixel = 4, BitsPerSample = 16, Photometric = 5, Compression = 5, Samples = bytes }).Build();
            var pixels = Decode<Rgba64>(deep, InkOptions);
            var colors = new ushort[5 * 3 * 3];
            for (var i = 0; i < pixels.Length; i++)
            {
                (colors[i * 3], colors[(i * 3) + 1], colors[(i * 3) + 2]) = (pixels[i].R, pixels[i].G, pixels[i].B);
                Assert.Equal(ushort.MaxValue, pixels[i].A);
            }

            Assert.Empty(InkReference.Compare(words, colors));
        }
    }

    [Fact]
    public void CmykSamplesUseTheProfileOfThePageAndTheOptionsOfTheConversion()
    {
        var profile = IccTestProfiles.CmykLabLut16().Data.ToArray();
        var inks = new byte[11 * 6 * 4];
        Noise(inks, seed: 33);
        TiffPageSpec Page(byte[]? icc)
        {
            var page = new TiffPageSpec { Width = 11, Height = 6, SamplesPerPixel = 4, Photometric = 5, Samples = inks };
            if (icc is not null)
            {
                page.ExtraFields.Add(TiffFieldSpec.Bytes(34675, 7, icc));
            }

            return page;
        }

        // Identification reports the profile of the inks; the loaded pixels are labeled with the destination
        var data = new TiffFileBuilder().AddPage(Page(profile)).Build();
        Assert.Equal(profile, Image.Identify(data).Metadata.IccProfile?.Data.ToArray());
        var destination = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
        var conversion = new CmykConversionOptions { DestinationProfile = destination, Transform = new IccColorTransformOptions { Intent = IccRenderingIntent.Perceptual, BlackPointCompensation = false } };
        using (var image = Image.Load(data, new ImageDecodeOptions { CmykConversion = conversion }))
        {
            Assert.Equal(destination.Data.ToArray(), image.Metadata.IccProfile?.Data.ToArray());
            Assert.Empty(ReferenceIccTransform.Create(profile, destination.Data.Span, (int)IccRenderingIntent.Perceptual, blackPointCompensation: false).Compare(inks, GetBytes(image)));
        }

        // The pages of a document are converted like the first one, with the options of each decode
        using (var pages = ImageCollection.Load(new MemoryStream(data)))
        {
            Assert.Equal(ImageColorModel.Cmyk, pages[0].ColorModel);
            Assert.Throws<UnsupportedImageFeatureException>(() => pages[0].Decode());
            using var page = pages[0].Decode(new ImageDecodeOptions { CmykConversion = conversion });
            Assert.Equal(destination.Data.ToArray(), page.Metadata.IccProfile?.Data.ToArray());
        }

        // Without profile the assumed one is used, and nothing is assumed when there is none. A profile of another color
        // space does not describe inks: it is not the profile of the page
        var withoutProfile = new TiffFileBuilder().AddPage(Page(icc: null)).Build();
        var assumed = IccTestProfiles.CmykLabLutAToB();
        using (var image = Image.Load(withoutProfile, new ImageDecodeOptions { CmykConversion = new CmykConversionOptions { AssumedSourceProfile = assumed } }))
        {
            Assert.Empty(ReferenceIccTransform.Create(assumed.Data.Span, IccProfile.Srgb.Data.Span, intent: 1, blackPointCompensation: true).Compare(inks, GetBytes(image)));
        }

        var nothingAssumed = new ImageDecodeOptions { CmykConversion = new CmykConversionOptions { AssumedSourceProfile = null } };
        Assert.Equal("PhotometricInterpretation: 5 without color profile", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(withoutProfile, nothingAssumed)).Feature);
        var withRgbProfile = new TiffFileBuilder().AddPage(Page(IccProfile.Srgb.Data.ToArray())).Build();
        Assert.Null(Image.Identify(withRgbProfile).Metadata.IccProfile);
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(withRgbProfile, nothingAssumed));

        // Other pages are not affected by the options
        using (var gray = Image.Load(Gray(bigEndian: false, bigTiff: false), InkOptions))
        {
            Assert.Equal(PixelFormat.Gray8, gray.PixelFormat);
            Assert.Null(gray.Metadata.IccProfile);
        }
    }

    [Fact]
    public void SeparationsThatAreNotCmykAreRejected()
    {
        byte[] Page(Action<TiffPageSpec> configure, int samplesPerPixel = 4, int bitsPerSample = 8)
        {
            var page = new TiffPageSpec { Width = 1, Height = 1, SamplesPerPixel = samplesPerPixel, BitsPerSample = bitsPerSample, Photometric = 5, Samples = new byte[samplesPerPixel * bitsPerSample / 8] };
            configure(page);
            return new TiffFileBuilder().AddPage(page).Build();
        }

        Assert.Equal("InkSet: 2", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(static page => page.ExtraFields.Add(TiffFieldSpec.Short(332, 2))), InkOptions)).Feature);
        Assert.Equal("NumberOfInks: 6", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(static page => page.ExtraFields.Add(TiffFieldSpec.Short(334, 6))), InkOptions)).Feature);
        Assert.Equal("DotRange", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(static page => page.ExtraFields.Add(TiffFieldSpec.Shorts(336, [10, 240]))), InkOptions)).Feature);
        Assert.Equal("BitsPerSample: 4", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(static _ => { }, bitsPerSample: 4), InkOptions)).Feature);
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(static _ => { }, samplesPerPixel: 3), InkOptions));

        // A range for each sample (TIFF 6.0 section 16), and one of them that is not the whole range
        Image.Load(Page(static page => page.ExtraFields.Add(TiffFieldSpec.Shorts(336, [0, 255, 0, 255, 0, 255, 0, 255]))), InkOptions).Dispose();
        Assert.Equal("DotRange", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(static page => page.ExtraFields.Add(TiffFieldSpec.Shorts(336, [0, 255, 0, 255, 0, 255, 0, 254]))), InkOptions)).Feature);

        // The pair of the alpha sample describes no ink
        Image.Load(Page(static page =>
        {
            page.ExtraFields.Add(TiffFieldSpec.Shorts(336, [0, 255, 0, 255, 0, 255, 0, 255, 1, 2]));
            page.ExtraFields.Add(TiffFieldSpec.Short(338, 2));
        }, samplesPerPixel: 5), InkOptions).Dispose();

        // The values that describe CMYK inks over the whole range of the samples are accepted
        var described = Page(static page =>
        {
            page.ExtraFields.Add(TiffFieldSpec.Short(332, 1));
            page.ExtraFields.Add(TiffFieldSpec.Short(334, 4));
            page.ExtraFields.Add(TiffFieldSpec.Shorts(336, [0, 255]));
        });
        Image.Load(described, InkOptions).Dispose();
    }

    [Fact]
    public void YCbCrSamplesAreConvertedWithTheFormulaOfTheSpecification()
    {
        // Full range, ITU-R BT.601 (the defaults), one chroma sample per pixel. With Y' = Y, Cb' = Cb - 128, Cr' = Cr - 128:
        // R = Y' + 1.402 Cr', B = Y' + 1.772 Cb', G = (Y' - 0.114 B - 0.299 R) / 0.587, rounded to nearest and clamped
        var page = new TiffPageSpec
        {
            Width = 8,
            Height = 1,
            SamplesPerPixel = 3,
            Photometric = 6,
            Samples = [255, 128, 128, 0, 128, 128, 76, 85, 255, 150, 44, 21, 29, 255, 107, 128, 128, 128, 200, 100, 150, 60, 160, 90],
        };

        page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [1, 1]));
        var data = new TiffFileBuilder().AddPage(page).Build();
        var info = Image.Identify(data);
        Assert.Equal(ImageColorModel.YCbCr, info.ColorModel);
        Assert.Equal(PixelFormat.Rgb24, info.PixelFormat);
        Assert.Equal(
            [new Rgb24(255, 255, 255), new Rgb24(0, 0, 0), new Rgb24(254, 0, 0), new Rgb24(0, 255, 1), new Rgb24(0, 0, 254), new Rgb24(128, 128, 128), new Rgb24(231, 194, 150), new Rgb24(7, 76, 117)],
            Decode<Rgb24>(data));

        // The same samples with the luma range 16 to 235 and the chroma range 128 to 240, then with ITU-R BT.709
        var video = Clone(page);
        video.ExtraFields.Add(new TiffFieldSpec(532, 5, [16, 1, 235, 1, 128, 1, 240, 1, 128, 1, 240, 1]));
        Assert.Equal(
            [new Rgb24(255, 255, 255), new Rgb24(0, 0, 0), new Rgb24(255, 0, 0), new Rgb24(0, 255, 0), new Rgb24(0, 0, 255), new Rgb24(130, 130, 130), new Rgb24(249, 207, 158), new Rgb24(0, 70, 116)],
            Decode<Rgb24>(new TiffFileBuilder().AddPage(video).Build()));
        var hdtv = Clone(page);
        hdtv.ExtraFields.Add(new TiffFieldSpec(529, 5, [2126, 10000, 7152, 10000, 722, 10000]));
        Assert.Equal(
            [new Rgb24(255, 255, 255), new Rgb24(0, 0, 0), new Rgb24(255, 25, 0), new Rgb24(0, 216, 0), new Rgb24(0, 15, 255), new Rgb24(128, 128, 128), new Rgb24(235, 195, 148), new Rgb24(0, 72, 119)],
            Decode<Rgb24>(new TiffFileBuilder().AddPage(hdtv).Build()));

        static TiffPageSpec Clone(TiffPageSpec source)
        {
            var copy = new TiffPageSpec { Width = source.Width, Height = source.Height, SamplesPerPixel = 3, Photometric = 6, Samples = source.Samples };
            foreach (var field in source.ExtraFields)
            {
                copy.ExtraFields.Add(field);
            }

            return copy;
        }
    }

    [Theory]
    [InlineData(1, 1, 1, false)]
    [InlineData(2, 1, 5, false)]
    [InlineData(2, 2, 32773, false)]
    [InlineData(4, 1, 8, false)]
    [InlineData(4, 4, 5, false)]
    [InlineData(1, 2, 1, false)]
    [InlineData(2, 2, 5, true)]
    [InlineData(4, 2, 1, true)]
    public void SubsampledYCbCrDataUnitsReplicateTheirChromaSamples(int horizontal, int vertical, int compression, bool tiled)
    {
        // A data unit is h x v luma samples followed by one Cb and one Cr sample; a strip or a tile stores whole units,
        // so the samples of the units of the right and bottom edges that are outside the page are padding
        const int Width = 21;
        const int Height = 19;
        var blockWidth = tiled ? 16 : Width;
        var blockHeight = tiled ? 16 : 8;
        var blocks = new List<byte[]>();
        var expected = new Rgb24[Width * Height];
        var seed = 0;
        for (var top = 0; top < Height; top += blockHeight)
        {
            for (var left = 0; left < Width; left += blockWidth)
            {
                var rows = tiled ? blockHeight : Math.Min(blockHeight, Height - top);
                var unitsAcross = (blockWidth + horizontal - 1) / horizontal;
                var unitsDown = (rows + vertical - 1) / vertical;
                var unitLength = (horizontal * vertical) + 2;
                var units = new byte[unitsAcross * unitsDown * unitLength];
                Noise(units, seed: 100 + seed++);
                for (var y = 0; y < rows && top + y < Height; y++)
                {
                    for (var x = 0; x < blockWidth && left + x < Width; x++)
                    {
                        var unit = units.AsSpan((((y / vertical) * unitsAcross) + (x / horizontal)) * unitLength, unitLength);
                        expected[((top + y) * Width) + left + x] = ConvertYCbCr(unit[((y % vertical) * horizontal) + (x % horizontal)], unit[^2], unit[^1]);
                    }
                }

                blocks.Add(compression switch
                {
                    5 => TiffReferenceCodecs.EncodeLzw(units),
                    8 => TiffFileBuilder.Deflate(units),
                    32773 => TiffReferenceCodecs.EncodePackBits(units, unitsAcross * unitLength),
                    _ => units,
                });
            }
        }

        var page = new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            SamplesPerPixel = 3,
            Photometric = 6,
            Compression = compression,
            RowsPerStrip = blockHeight,
            TileWidth = tiled ? 16 : null,
            TileLength = tiled ? 16 : null,
            EncodedBlocks = [.. blocks],
            Samples = [],
        };

        page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [(ushort)horizontal, (ushort)vertical]));
        Assert.Equal(expected, Decode<Rgb24>(new TiffFileBuilder().AddPage(page).Build()));
    }

    [Theory]
    [InlineData(2, 1, 1, false)]
    [InlineData(2, 2, 5, false)]
    [InlineData(4, 2, 32773, false)]
    [InlineData(1, 2, 8, false)]
    [InlineData(4, 4, 8, true)]
    [InlineData(2, 2, 1, true)]
    public void SubsampledYCbCrPlanesReplicateTheirChromaSamples(int horizontal, int vertical, int compression, bool tiled)
    {
        // A block of a chroma plane covers the area of the blocks of the luma plane with one sample for h x v pixels (TIFF
        // 6.0 section 21): its rows have ceil(width / h) samples, and it has ceil(rows / v) rows. The chroma samples are
        // replicated, as the ones of chunky data units are
        const int Width = 21;
        const int Height = 19;
        var blockWidth = tiled ? 16 : Width;
        var blockHeight = tiled ? 16 : 8;
        var blocksAcross = (Width + blockWidth - 1) / blockWidth;
        var planes = new List<byte[]>[] { [], [], [] };
        var lumaSamples = new byte[Width * Height];
        var chroma = new (byte Blue, byte Red)[Width * Height];
        var seed = 0;
        for (var top = 0; top < Height; top += blockHeight)
        {
            for (var left = 0; left < blocksAcross * blockWidth; left += blockWidth)
            {
                var rows = tiled ? blockHeight : Math.Min(blockHeight, Height - top);
                var chromaAcross = (blockWidth + horizontal - 1) / horizontal;
                var chromaDown = (rows + vertical - 1) / vertical;
                var luma = new byte[blockWidth * rows];
                var blue = new byte[chromaAcross * chromaDown];
                var red = new byte[chromaAcross * chromaDown];
                Noise(luma, seed: 200 + seed++);
                Noise(blue, seed: 200 + seed++);
                Noise(red, seed: 200 + seed++);
                for (var y = 0; y < rows && top + y < Height; y++)
                {
                    for (var x = 0; x < blockWidth && left + x < Width; x++)
                    {
                        var pixel = ((top + y) * Width) + left + x;
                        var sample = ((y / vertical) * chromaAcross) + (x / horizontal);
                        lumaSamples[pixel] = luma[(y * blockWidth) + x];
                        chroma[pixel] = (blue[sample], red[sample]);
                    }
                }

                planes[0].Add(Encode(luma, blockWidth));
                planes[1].Add(Encode(blue, chromaAcross));
                planes[2].Add(Encode(red, chromaAcross));
            }
        }

        byte[] Encode(byte[] samples, int rowLength) => compression switch
        {
            5 => TiffReferenceCodecs.EncodeLzw(samples),
            8 => TiffFileBuilder.Deflate(samples),
            32773 => TiffReferenceCodecs.EncodePackBits(samples, rowLength),
            _ => samples,
        };

        var page = new TiffPageSpec
        {
            Width = Width,
            Height = Height,
            SamplesPerPixel = 3,
            Photometric = 6,
            Compression = compression,
            PlanarConfiguration = 2,
            RowsPerStrip = blockHeight,
            TileWidth = tiled ? 16 : null,
            TileLength = tiled ? 16 : null,
            EncodedBlocks = [.. planes.SelectMany(plane => plane)],
            Samples = [],
        };

        page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [(ushort)horizontal, (ushort)vertical]));
        var data = new TiffFileBuilder().AddPage(page).Build();
        Assert.Equal(ImageColorModel.YCbCr, Image.Identify(data).ColorModel);
        Assert.Equal([.. lumaSamples.Select((luma, i) => ConvertYCbCr(luma, chroma[i].Blue, chroma[i].Red))], Decode<Rgb24>(data));
        AssertRegionsAreCropsOfTheFullDecode(data, ImageDecodeOptions.Default);

        // A chroma block shorter than its geometry is reported
        var blocks = page.EncodedBlocks;
        if (compression == 1)
        {
            var truncated = new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 3, Photometric = 6, PlanarConfiguration = 2, RowsPerStrip = blockHeight, TileWidth = page.TileWidth, TileLength = page.TileLength, EncodedBlocks = [.. blocks[..^1], blocks[^1][..^1]], Samples = [] };
            truncated.ExtraFields.Add(TiffFieldSpec.Shorts(530, [(ushort)horizontal, (ushort)vertical]));
            Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(truncated).Build()));
        }
    }

    [Fact]
    public void MalformedOrUnsupportedYCbCrPagesAreReported()
    {
        byte[] Page(Action<TiffPageSpec> configure, int bitsPerSample = 8, int rowsPerStrip = 2, int samplesPerPixel = 3, int compression = 1)
        {
            var page = new TiffPageSpec { Width = 2, Height = 4, Compression = compression, SamplesPerPixel = samplesPerPixel, BitsPerSample = bitsPerSample, Photometric = 6, RowsPerStrip = rowsPerStrip, Samples = new byte[2 * 4 * samplesPerPixel * bitsPerSample / 8] };
            configure(page);
            return new TiffFileBuilder().AddPage(page).Build();
        }

        // Subsampling factors other than 1, 2 and 4, a strip that ends in the middle of a data unit, a white equal to its
        // black, a coefficient of zero
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(static page => page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [3, 1])))));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(static page => page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [2, 2])), rowsPerStrip: 3)));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(static page => page.ExtraFields.Add(new TiffFieldSpec(532, 5, [0, 1, 255, 1, 128, 1, 128, 1, 128, 1, 255, 1])))));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(Page(static page => page.ExtraFields.Add(new TiffFieldSpec(529, 5, [299, 1000, 0, 1000, 114, 1000])))));

        // The default subsampling is 2 x 2: four rows of two pixels are two data units of six bytes each
        var units = new TiffPageSpec { Width = 2, Height = 4, SamplesPerPixel = 3, Photometric = 6, EncodedBlocks = [[255, 255, 255, 255, 128, 128, 0, 0, 0, 0, 128, 128]], Samples = [] };
        Assert.Equal([.. Enumerable.Repeat(new Rgb24(255, 255, 255), 4), .. Enumerable.Repeat(new Rgb24(0, 0, 0), 4)], Decode<Rgb24>(new TiffFileBuilder().AddPage(units).Build()));
        var tooShort = new TiffPageSpec { Width = 2, Height = 4, SamplesPerPixel = 3, Photometric = 6, EncodedBlocks = [new byte[11]], Samples = [] };
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new TiffFileBuilder().AddPage(tooShort).Build()));

        // 16-bit samples, an alpha channel, the predictor
        Assert.Equal("BitsPerSample: 16", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(static _ => { }, bitsPerSample: 16))).Feature);
        Assert.Equal("ExtraSamples: alpha with this sample layout", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(Page(static page => page.ExtraFields.Add(TiffFieldSpec.Short(338, 2)), samplesPerPixel: 4))).Feature);

        // The builder stores the samples as they are: only the tags matter
        Assert.Equal("Predictor: 2 with this sample layout", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Page(static page => page.ExtraFields.Add(TiffFieldSpec.Short(317, 2)), compression: 5))).Feature);
    }

    [Fact]
    public void MutatedPagesFailOnlyWithDocumentedErrorsAndLeakNothing()
    {
        // One page per decoder, a few bytes changed or the end cut off: whatever the tags and the compressed data
        // become, a load succeeds or fails with an image exception, and returns every buffer it rented
        (int H, int V)[] sampling = [(2, 2), (1, 1), (1, 1)];
        var (jpegTables, jpegStrip) = SplitJpegTables(JpegTestImage.CreateRandom(16, 16, sampling, seed: 71).Encode());
        var samples = new byte[20 * 12 * 8];
        Noise(samples, seed: 70);
        samples.AsSpan(100, 300).Fill(7);
        var colorMap = new ushort[48];
        for (var i = 0; i < colorMap.Length; i++)
        {
            colorMap[i] = (ushort)(i * 257);
        }

        var pages = new List<TiffPageSpec>
        {
            new() { Width = 20, Height = 12, Compression = 5, Predictor = 2, RowsPerStrip = 5, Samples = samples[..240] },
            new() { Width = 20, Height = 12, SamplesPerPixel = 3, Photometric = 2, Compression = 32773, TileWidth = 16, TileLength = 16, Samples = samples[..720] },
            new() { Width = 20, Height = 12, BitsPerSample = 16, SamplesPerPixel = 4, Photometric = 5, Compression = 5, Samples = samples[..1920] },
            new() { Width = 20, Height = 12, SamplesPerPixel = 5, Photometric = 5, ExtraSamples = [2], Compression = 8, Samples = samples[..1200] },
            new() { Width = 20, Height = 12, SamplesPerPixel = 3, Photometric = 6, RowsPerStrip = 4, EncodedBlocks = [samples[..120], samples[120..240], samples[240..360]], Samples = [] },
            new() { Width = 20, Height = 12, BitsPerSample = 4, Photometric = 3, Compression = 32773, Samples = samples[..120] },
            new() { Width = 53, Height = 12, BitsPerSample = 1, Photometric = 1, Compression = 2, EncodedBlocks = [Convert.FromHexString(LibTiffFaxStripCases[0].Strip)], Samples = [] },
            new() { Width = 53, Height = 12, BitsPerSample = 1, Photometric = 1, Compression = 3, EncodedBlocks = [Convert.FromHexString(LibTiffFaxStripCases[3].Strip)], Samples = [] },
            new() { Width = 53, Height = 12, BitsPerSample = 1, Photometric = 1, Compression = 4, EncodedBlocks = [Convert.FromHexString(LibTiffFaxStripCases[4].Strip)], Samples = [] },
            new() { Width = 16, Height = 16, SamplesPerPixel = 3, Photometric = 6, Compression = 7, EncodedBlocks = [jpegStrip], Samples = [] },
            new() { Width = 16, Height = 16, SamplesPerPixel = 3, BitsPerSample = 12, Photometric = 6, Compression = 7, EncodedBlocks = [JpegTestImage.CreateRandom(16, 16, sampling, seed: 72, precision: 12).Encode()], Samples = [] },
            new() { Width = 16, Height = 16, SamplesPerPixel = 3, BitsPerSample = 16, Photometric = 2, Compression = 7, TileWidth = 16, TileLength = 16, EncodedBlocks = [JpegLosslessTestImage.CreateRandom(16, 16, [(1, 1), (1, 1), (1, 1)], 16, seed: 73).Encode(new JpegLosslessTestOptions { Predictor = 4, RestartRows = 4 })], Samples = [] },
        };

        pages[5].ExtraFields.Add(TiffFieldSpec.Shorts(320, colorMap));
        pages[7].ExtraFields.Add(TiffFieldSpec.Long(292, 5));
        pages[9].ExtraFields.Add(TiffFieldSpec.Bytes(347, 7, jpegTables));

        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 4096, MaxHeight = 4096, MaxFramePixels = 1 << 20, MaxLiveAllocationBytes = 64L << 20 } };
        var options = new ImageDecodeOptions { Configuration = configuration, CmykConversion = CmykConversionOptions.Default };
        var state = 99991u;
        uint Next(int exclusiveMaximum)
        {
            state = (state * 1664525) + 1013904223;
            return (uint)(((ulong)(state >> 8) * (ulong)exclusiveMaximum) >> 24);
        }

        var decoded = 0;
        for (var index = 0; index < pages.Count; index++)
        {
            var seed = new TiffFileBuilder { BigTiff = index % 4 == 3, BigEndian = index % 3 == 2 && pages[index].BitsPerSample != 16 }.AddPage(pages[index]).Build();
            Image.Load(seed, options).Dispose();
            using var audit = new PoolAudit();
            for (var iteration = 0; iteration < 300; iteration++)
            {
                var mutated = iteration % 10 == 9 ? seed[..(int)Next(seed.Length)] : (byte[])seed.Clone();
                for (var change = Next(4); mutated.Length > 0 && change < 4; change++)
                {
                    mutated[Next(mutated.Length)] = (byte)Next(256);
                }

                try
                {
                    Image.Identify(mutated, new ImageIdentifyOptions { Configuration = configuration, Mode = ImageIdentifyMode.FullScan });
                    Image.Load(mutated, options).Dispose();
                    using var document = ImageCollection.Load(mutated, configuration);
                    document[document.Count - 1].Decode<Rgba64>(options).Dispose();
                    decoded++;
                }
                catch (ImageException)
                {
                }
            }

            audit.AssertClean(string.Create(CultureInfo.InvariantCulture, $"mutations of the page {index}"));
        }

        // The mutations reach the decoders, not only the validation of the tags
        Assert.True(decoded > 100, string.Create(CultureInfo.InvariantCulture, $"Only {decoded} mutated pages decoded."));
    }

    /// <summary>The pages of <see cref="CreateWorkerPage"/>: every compression, strips and tiles, and the sample layouts the blocks are transformed for.</summary>
    public static TheoryData<string> WorkerPages =>
    [
        "lzw-predictor", "lzw-tiles", "lzw-lsb-first", "lzw-float-predictor", "lzw-bilevel", "lzw-planar",
        "deflate-planar-rgb-predictor", "lzw-planar-tiles-alpha-16bit",
        "deflate-16bit-big-endian", "deflate-tiles-alpha", "deflate-signed", "deflate-ycbcr", "old-deflate-4bit",
        "ccitt-group3", "ccitt-group4", "packbits", "uncompressed-predictor",
    ];

    [Theory]
    [MemberData(nameof(WorkerPages))]
    public void BlocksDecodedByWorkersHaveThePixelsOfOneWorker(string name)
    {
        var data = CreateWorkerPage(name);
        var (expected, format, peak) = DecodeWithWorkers(data, workers: 1, fromStream: false);
        foreach (var workers in new[] { 2, 3, 16 })
        {
            foreach (var fromStream in new[] { false, true })
            {
                var (pixels, pixelFormat, workerPeak) = DecodeWithWorkers(data, workers, fromStream);
                Assert.Equal(format, pixelFormat);
                Assert.Equal(expected, pixels);
                if (fromStream)
                    continue;

                // Each worker rents the memory of a block: the LZW, Deflate and CCITT blocks are decoded by workers, the others,
                // which cost about what copying them costs, by one
                if (name is "packbits" or "uncompressed-predictor")
                {
                    Assert.Equal(peak, workerPeak);
                }
                else
                {
                    Assert.InRange(workerPeak, peak + 1, long.MaxValue);
                }
            }
        }

        // The pages of a document are decoded the same way
        using var document = ImageCollection.Load(data, new ImageConfiguration { MaxDegreeOfParallelism = 16 });
        using var page = document[0].Decode();
        Assert.Equal(expected, GetBytes(page));
    }

    /// <summary>Areas of a page of <paramref name="width"/> by <paramref name="height"/> pixels: single pixels, areas across blocks and planes of tiles, areas that extend past the page, and the whole page.</summary>
    private static Rectangle[] GetRegions(int width, int height) =>
    [
        new(0, 0, 1, 1),
        new(width - 1, height - 1, 1, 1),
        new(width / 3, height / 4, 1, 1),
        new(3, 2, width / 2, height / 3),
        new(width / 5, height / 2, 7, height),
        new(1, height / 2, width - 2, 3),
        new(width / 2, 0, 3, height),
        new(width - 2, height - 2, int.MaxValue - width, int.MaxValue - height),
        new(0, 0, width, height),
    ];

    /// <summary>Gets the bytes of the pixels of an area of rows of <paramref name="width"/> pixels.</summary>
    private static byte[] Crop(byte[] pixels, int width, int bytesPerPixel, Rectangle area)
    {
        var result = new byte[area.Width * area.Height * bytesPerPixel];
        for (var y = 0; y < area.Height; y++)
        {
            pixels.AsSpan((((area.Y + y) * width) + area.X) * bytesPerPixel, area.Width * bytesPerPixel).CopyTo(result.AsSpan(y * area.Width * bytesPerPixel));
        }

        return result;
    }

    /// <summary>Checks that every area of <see cref="GetRegions"/> decodes to the pixels of the full decode in that area, with one and several workers.</summary>
    private static void AssertRegionsAreCropsOfTheFullDecode(byte[] data, ImageDecodeOptions options)
    {
        using var full = Image.Load(data, options);
        var expected = GetBytes(full);
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(full.PixelFormat);
        foreach (var region in GetRegions(full.Width, full.Height))
        {
            var area = Rectangle.Intersect(region, new Rectangle(0, 0, full.Width, full.Height));
            foreach (var workers in new[] { 1, 16 })
            {
                using var audit = new PoolAudit();
                using (var actual = Image.Load(data, new ImageDecodeOptions { Region = region, CmykConversion = options.CmykConversion, CieLabConversion = options.CieLabConversion, Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } }))
                {
                    Assert.Equal(area.Size, actual.Size);
                    Assert.Equal(full.PixelFormat, actual.PixelFormat);
                    if (!Crop(expected, full.Width, bytesPerPixel, area).AsSpan().SequenceEqual(GetBytes(actual)))
                        Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"The region {region} decoded by {workers} workers differs from the full decode."));
                }

                audit.AssertClean(string.Create(CultureInfo.InvariantCulture, $"the region {region}"));
            }
        }
    }

    [Theory]
    [MemberData(nameof(WorkerPages))]
    public void ARegionHasThePixelsOfTheFullDecodeInThatArea(string name)
    {
        var data = CreateWorkerPage(name);
        AssertRegionsAreCropsOfTheFullDecode(data, ImageDecodeOptions.Default);

        // The page of a document and a page read from a stream are decoded the same way
        var region = new Rectangle(70, 50, 100, 60);
        using var full = Image.Load(data);
        var expected = Crop(GetBytes(full), full.Width, PixelFormats.GetBytesPerPixel(full.PixelFormat), region);
        using var document = ImageCollection.Load(data, new ImageConfiguration { MaxDegreeOfParallelism = 16 });
        using var page = document[0].Decode(new ImageDecodeOptions { Region = region });
        Assert.Equal(expected, GetBytes(page));
        using var stream = new MemoryStream(data, writable: false);
        using var streamed = Image.Load(stream, new ImageDecodeOptions { Region = region });
        Assert.Equal(expected, GetBytes(streamed));
    }

    [Theory]
    [MemberData(nameof(PlanarPages))]
    public void ARegionOfSeparatePlanesHasThePixelsOfTheFullDecodeInThatArea(string name)
    {
        var bigEndian = name.EndsWith("-big-endian", StringComparison.Ordinal);
        var options = name switch
        {
            _ when name.StartsWith("cmyk-", StringComparison.Ordinal) => InkOptions,
            _ when name.StartsWith("lab-", StringComparison.Ordinal) => new ImageDecodeOptions { CieLabConversion = CieLabConversionOptions.Default },
            _ => ImageDecodeOptions.Default,
        };
        AssertRegionsAreCropsOfTheFullDecode(new TiffFileBuilder { BigEndian = bigEndian }.AddPage(CreatePlanarPageSpec(name, planar: true)).Build(), options);
    }

    [Fact]
    public void ARegionOfJpegStripsAndTilesHasThePixelsOfTheFullDecodeInThatArea()
    {
        (int H, int V)[] sampling = [(2, 1), (1, 1), (1, 1)];
        var tiles = Enumerable.Range(0, 6).Select(index => JpegTestImage.CreateRandom(16, 16, sampling, seed: 40 + index)).ToArray();
        var tiled = new TiffPageSpec { Width = 40, Height = 24, SamplesPerPixel = 3, Photometric = 6, Compression = 7, TileWidth = 16, TileLength = 16, EncodedBlocks = [.. tiles.Select(static tile => tile.Encode())], Samples = [] };
        tiled.ExtraFields.Add(TiffFieldSpec.Shorts(530, [2, 1]));
        AssertRegionsAreCropsOfTheFullDecode(new TiffFileBuilder().AddPage(tiled).Build(), ImageDecodeOptions.Default);

        var strips = Enumerable.Range(0, 3).Select(index => JpegTestImage.CreateRandom(40, 16, sampling, seed: 50 + index)).ToArray();
        var stripped = new TiffPageSpec { Width = 40, Height = 40, SamplesPerPixel = 3, Photometric = 6, Compression = 7, RowsPerStrip = 16, EncodedBlocks = [.. strips.Select(static strip => strip.Encode())], Samples = [] };
        stripped.ExtraFields.Add(TiffFieldSpec.Shorts(530, [2, 1]));
        AssertRegionsAreCropsOfTheFullDecode(new TiffFileBuilder().AddPage(stripped).Build(), ImageDecodeOptions.Default);
    }

    [Fact]
    public void ARegionOfPackedAndPaletteSamplesStartsAnywhereInAByte()
    {
        // 1, 2 and 4-bit gray and palette samples: the expansion starts at the byte that holds the first pixel of the region
        foreach (var bits in new[] { 1, 2, 4 })
        {
            var samples = new byte[((37 * bits) + 7) / 8 * 11];
            Noise(samples, seed: bits);
            AssertRegionsAreCropsOfTheFullDecode(new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 37, Height = 11, BitsPerSample = bits, Photometric = 1, RowsPerStrip = 4, Samples = samples }).Build(), ImageDecodeOptions.Default);

            var map = new ushort[3 << bits];
            for (var i = 0; i < map.Length; i++)
            {
                map[i] = (ushort)(i * 997 % 256 * 257);
            }

            var palette = new TiffPageSpec { Width = 37, Height = 11, BitsPerSample = bits, Photometric = 3, TileWidth = 16, TileLength = 16, Samples = samples };
            palette.ExtraFields.Add(TiffFieldSpec.Shorts(320, map));
            AssertRegionsAreCropsOfTheFullDecode(new TiffFileBuilder().AddPage(palette).Build(), ImageDecodeOptions.Default);
        }
    }

    [Theory]
    [InlineData("lzw-tiles", 1)]
    [InlineData("lzw-tiles", 16)]
    [InlineData("lzw-predictor", 1)]
    [InlineData("lzw-predictor", 16)]
    [InlineData("lzw-planar-tiles-alpha-16bit", 16)]
    public void OnlyTheBlocksThatARegionMeetsAreRead(string name, int workers)
    {
        // Every block that the region does not meet is empty: a full decode fails, the region does not read them. The
        // tiles have 64x48 pixels (5 across), the strips 7 rows
        var spec = CreateWorkerPageSpec(name);
        var region = new Rectangle(70, 50, 40, 40);
        var page = new TiffFileBuilder().AddPage(spec).Build();
        using var full = Image.Load(page);
        var expected = Crop(GetBytes(full), full.Width, PixelFormats.GetBytesPerPixel(full.PixelFormat), region);

        var blocksPerPlane = spec.TileWidth is null ? (spec.Height + spec.RowsPerStrip - 1) / spec.RowsPerStrip : 5 * 5;
        var damaged = new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = spec.Width,
            Height = spec.Height,
            SamplesPerPixel = spec.SamplesPerPixel,
            BitsPerSample = spec.BitsPerSample,
            Photometric = spec.Photometric,
            ExtraSamples = spec.ExtraSamples,
            SampleFormat = spec.SampleFormat,
            PlanarConfiguration = spec.PlanarConfiguration,
            Compression = spec.Compression,
            Predictor = spec.Predictor,
            RowsPerStrip = spec.RowsPerStrip,
            TileWidth = spec.TileWidth,
            TileLength = spec.TileLength,
            EncodedBlocks = [.. spec.BuildBlocks().Select((block, i) => IsInRegion(i % blocksPerPlane) ? block : [])],
            Samples = [],
        }).Build();

        Assert.Throws<InvalidImageContentException>(() => Image.Load(damaged, WithWorkers(workers)));
        using var actual = Image.Load(damaged, new ImageDecodeOptions { Region = region, Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
        Assert.Equal(expected, GetBytes(actual));

        bool IsInRegion(int block) => spec.TileWidth is null
            ? block * spec.RowsPerStrip < region.Bottom && (block + 1) * spec.RowsPerStrip > region.Y
            : block / 5 == 1 && block % 5 is 1;
    }

    [Fact]
    public void ARegionAllocatesTheMemoryOfItsBlocksInsteadOfThePage()
    {
        // A 40x40 region in a single 64x48 tile of a 300x230 page: the image, the band of tiles and the expanded rows have the
        // width of the region or of its tile
        var data = CreateWorkerPage("lzw-tiles");
        using var full = Image.Load<Rgb24>(data);
        using var region = Image.Load<Rgb24>(data, new ImageDecodeOptions { Region = new Rectangle(70, 50, 40, 40) });
        var fullScope = full.Owner.Scope;
        var regionScope = region.Owner.Scope;
        // The pixels are rented from pools whose buffers may be a little larger than asked for
        Assert.InRange(regionScope.GetLiveBytes(Internals.AllocationKind.ImagePixels), 40 * 40 * 3, 2 * 40 * 40 * 3);
        Assert.Equal(0, regionScope.GetLiveBytes(Internals.AllocationKind.DecoderState));
        var fullState = fullScope.GetDiagnostics().PeakLiveBytes - fullScope.GetLiveBytes(Internals.AllocationKind.ImagePixels);
        var regionState = regionScope.GetDiagnostics().PeakLiveBytes - regionScope.GetLiveBytes(Internals.AllocationKind.ImagePixels);

        // The working memory of a tile (its rows, the LZW tables) is the same; the band of tiles is one tile wide instead of five
        Assert.True(fullState - regionState >= (300 - 64) * 48 * 3, string.Create(CultureInfo.InvariantCulture, $"Peak decoder state {regionState} bytes for the region, {fullState} bytes for the page."));
        Assert.True(regionScope.GetDiagnostics().PeakLiveBytes * 4 < fullScope.GetDiagnostics().PeakLiveBytes);
    }

    [Fact]
    public void ARegionOutsideThePageOrWithAScaleIsRejected()
    {
        var data = CreateWorkerPage("lzw-tiles");
        var outside = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { Region = new Rectangle(300, 0, 10, 10) }));
        Assert.Equal("Region decoding", outside.Feature);
        Assert.Equal(ImageFormat.Tiff, outside.Format);
        Assert.Equal("Region decoding", Assert.Throws<UnsupportedImageFeatureException>(() => ImageCollection.Load(data)[0].Decode(new ImageDecodeOptions { Region = new Rectangle(0, 230, 10, 10) })).Feature);

        // A page without reduced-resolution images is only decoded at full resolution: an exact scale is rejected, a target
        // size is the full page
        Assert.Equal("Scaled decoding", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { Region = new Rectangle(0, 0, 10, 10), ScaleDenominator = 2 })).Feature);
        using var target = Image.Load(data, new ImageDecodeOptions { Region = new Rectangle(0, 0, 10, 10), TargetSize = new Size(5, 5) });
        Assert.Equal(new Size(10, 10), target.Size);
    }

    [Theory]
    [InlineData("chain", false)]
    [InlineData("chain", true)]
    [InlineData("sub-directories", false)]
    [InlineData("sub-directories", true)]
    public void ATargetSizeReadsTheSmallestReducedResolutionImageThatIsLargeEnough(string layout, bool bigTiff)
    {
        // A page of 300x200 pixels and its images at 1/2, 1/4 (tiled) and 1/8 (38x25: rounded up), stored after it in the
        // chain of directories (Cloud Optimized GeoTIFF) or in its SubIFDs (OME-TIFF, libvips)
        var levels = new[] { CreatePyramidLevel(150, 100, 2), CreatePyramidLevel(75, 50, 4, tiled: true), CreatePyramidLevel(38, 25, 8) };
        var data = CreatePyramid(layout, levels, bigTiff);
        foreach (var (target, expected) in new (Size Target, int Level)[] { (new(150, 100), 0), (new(100, 60), 0), (new(70, 50), 1), (new(10, 10), 2), (new(1, 1), 2), (new(151, 100), -1), (new(300, 200), -1) })
        {
            using var decoded = Image.Load(data, new ImageDecodeOptions { TargetSize = target });
            var page = expected < 0 ? CreatePyramidLevel(300, 200, 1) : levels[expected];
            Assert.Equal(new Size(page.Width, page.Height), decoded.Size);
            Assert.Equal(PixelFormat.Rgb24, decoded.PixelFormat);
            Assert.Equal(page.Samples, GetBytes(decoded));
            Assert.Equal(ExifOrientation.RightTop, decoded.Metadata.Orientation);
            var pixels = decoded.Owner.Scope.GetLiveBytes(Internals.AllocationKind.ImagePixels);
            Assert.True(pixels >= page.Width * page.Height * 3 && pixels < page.Width * page.Height * 6, $"{pixels} bytes of pixels for {decoded.Size}.");
        }

        // An exact scale reads its level, or is rejected; the size of the file is the size of the page
        using (var quarter = Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 4 }))
        {
            Assert.Equal(levels[1].Samples, GetBytes(quarter));
        }

        var missing = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 16 }));
        Assert.Equal(("Scaled decoding", ImageFormat.Tiff), (missing.Feature, missing.Format));
        Assert.Contains("1/2, 1/4, 1/8", missing.Message, StringComparison.Ordinal);
        Assert.Equal(new Size(300, 200), Image.Identify(data).Size);
    }

    [Fact]
    public void ARegionOfAReducedResolutionImageHasThePixelsThatCoverIt()
    {
        // The area is in pixels of the page: at 1/4 it is divided, rounded outward, and cropped to the level (75x50)
        var levels = new[] { CreatePyramidLevel(150, 100, 2), CreatePyramidLevel(75, 50, 4, tiled: true), CreatePyramidLevel(38, 25, 8) };
        var data = CreatePyramid("chain", levels, bigTiff: false);
        foreach (var (region, expected) in new (Rectangle Region, Rectangle Area)[]
        {
            (new(0, 0, 1, 1), new(0, 0, 1, 1)),
            (new(10, 21, 30, 9), Rectangle.FromLTRB(2, 5, 10, 8)),
            (new(299, 199, 1, 1), new(74, 49, 1, 1)),
            (new(100, 0, 500, 500), Rectangle.FromLTRB(25, 0, 75, 50)),
            (new(0, 0, 300, 200), new(0, 0, 75, 50)),
        })
        {
            using var decoded = Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 4, Region = region });
            Assert.Equal(expected.Size, decoded.Size);
            Assert.Equal(Crop(levels[1].Samples, 75, 3, expected), GetBytes(decoded));
        }

        Assert.Equal("Region decoding", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(20, 20), Region = new Rectangle(300, 0, 1, 1) })).Feature);
    }

    [Fact]
    public void TheMetadataOfAReducedResolutionImageIsNotRead()
    {
        // Every image of the pyramid embeds the same profile: only the one of the page is read and charged, so a budget
        // that fits the metadata of the page fits a decode of a level, which has the profile of the page
        var profile = IccProfile.Srgb.Data.ToArray();
        TiffPageSpec WithProfile(TiffPageSpec spec)
        {
            spec.ExtraFields.Add(TiffFieldSpec.Bytes(34675, 7, profile));
            return spec;
        }

        var data = new TiffFileBuilder()
            .AddPage(WithProfile(CreatePyramidPage()))
            .AddPage(WithProfile(CreatePyramidLevel(150, 100, 2)))
            .AddPage(WithProfile(CreatePyramidLevel(75, 50, 4)))
            .Build();
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxMetadataBytes = profile.Length + (profile.Length / 2) } };
        using var decoded = Image.Load(data, new ImageDecodeOptions { Configuration = configuration, TargetSize = new Size(70, 50) });
        Assert.Equal(new Size(75, 50), decoded.Size);
        Assert.Equal(profile, decoded.Metadata.IccProfile!.Data.ToArray());
    }

    [Fact]
    public void ImagesThatAreNotReducedResolutionVersionsOfThePageAreNotUsed()
    {
        // Masks, sizes that are not a power-of-two reduction, other pixel formats, images that cannot be decoded, images of
        // the next page, and images without a subfile type: the target size gives the page
        static TiffPageSpec Gray(int width, int height, int? newSubfileType)
        {
            var spec = new TiffPageSpec { Width = width, Height = height, Samples = new byte[width * height] };
            if (newSubfileType is { } type)
            {
                spec.ExtraFields.Add(TiffFieldSpec.Long(254, (uint)type));
            }

            return spec;
        }

        var mask = CreatePyramidLevel(150, 100, 2);
        mask.ExtraFields.Clear();
        mask.ExtraFields.Add(TiffFieldSpec.Long(254, 5));
        var broken = new TiffPageSpec { Width = 75, Height = 50, SamplesPerPixel = 3, Photometric = 2, Compression = 99, EncodedBlocks = [[0]], Samples = [] };
        broken.ExtraFields.Add(TiffFieldSpec.Long(254, 1));
        var files = new (string Name, byte[] Data)[]
        {
            ("mask", CreatePyramid("chain", [mask], bigTiff: false)),
            ("not a power of two", CreatePyramid("chain", [CreatePyramidLevel(100, 67, 3)], bigTiff: false)),
            ("rounded to another scale", CreatePyramid("chain", [CreatePyramidLevel(150, 50, 2)], bigTiff: false)),
            ("gray", CreatePyramid("chain", [Gray(150, 100, 1)], bigTiff: false)),
            ("unknown compression", CreatePyramid("sub-directories", [broken], bigTiff: false)),
            ("level of the next page", new TiffFileBuilder().AddPage(CreatePyramidPage()).AddPage(Gray(300, 200, null)).AddPage(CreatePyramidLevel(150, 100, 2)).Build()),
            ("no subfile type", new TiffFileBuilder().AddPage(CreatePyramidPage()).AddPage(CreatePyramidLevel(150, 100, 2, newSubfileType: null)).Build()),
        };
        foreach (var (name, data) in files)
        {
            using var decoded = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(10, 10) });
            Assert.True(decoded.Size == new Size(300, 200), $"{name}: {decoded.Size}");
            Assert.Equal("Scaled decoding", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 2 })).Feature);
        }

        // An image beyond the limits, which the page is within, is larger than the page: it is not a reduced resolution
        var taller = CreatePyramid("chain", [CreatePyramidLevel(150, 400, 2)], bigTiff: false);
        var limited = new ImageConfiguration { Limits = new ImageResourceLimits { MaxHeight = 300 } };
        using (var decoded = Image.Load(taller, new ImageDecodeOptions { Configuration = limited, TargetSize = new Size(10, 10) }))
        {
            Assert.Equal(new Size(300, 200), decoded.Size);
        }

        Assert.Equal("Scaled decoding", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(taller, new ImageDecodeOptions { Configuration = limited, ScaleDenominator = 2 })).Feature);

        // Every image of the file is still a page of the collection, decoded at full resolution
        var pyramid = CreatePyramid("chain", [CreatePyramidLevel(150, 100, 2)], bigTiff: false);
        var collection = ImageCollection.Load(pyramid);
        Assert.Equal(2, collection.Count);
        using var level = collection[1].Decode(new ImageDecodeOptions { TargetSize = new Size(10, 10) });
        Assert.Equal(new Size(150, 100), level.Size);
    }

    /// <summary>A page of 300x200 RGB pixels, LZW compressed, with an orientation (the levels have none).</summary>
    private static TiffPageSpec CreatePyramidPage()
    {
        var page = CreatePyramidLevel(300, 200, 1, newSubfileType: null);
        return new TiffPageSpec { Width = page.Width, Height = page.Height, SamplesPerPixel = 3, Photometric = 2, Compression = 5, Orientation = 6, Samples = page.Samples };
    }

    /// <summary>An image of RGB samples that depend on its scale, marked as a reduced-resolution image.</summary>
    private static TiffPageSpec CreatePyramidLevel(int width, int height, int scale, bool tiled = false, int? newSubfileType = 1)
    {
        var samples = new byte[width * height * 3];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)((i * 7) + (i / (width * 3) * 13) + (scale * 31));
        }

        var spec = new TiffPageSpec { Width = width, Height = height, SamplesPerPixel = 3, Photometric = 2, Compression = 5, TileWidth = tiled ? 16 : null, TileLength = tiled ? 16 : null, Samples = samples };
        if (newSubfileType is { } type)
        {
            spec.ExtraFields.Add(TiffFieldSpec.Long(254, (uint)type));
        }

        return spec;
    }

    /// <summary>A file of the pyramid page and its levels, after it in the chain of directories or in its SubIFDs.</summary>
    private static byte[] CreatePyramid(string layout, TiffPageSpec[] levels, bool bigTiff)
    {
        var builder = new TiffFileBuilder { BigTiff = bigTiff };
        var page = CreatePyramidPage();
        if (layout == "chain")
        {
            builder.AddPage(page);
            foreach (var level in levels)
            {
                builder.AddPage(level);
            }
        }
        else
        {
            foreach (var level in levels)
            {
                page.SubPages.Add(level);
            }

            builder.AddPage(page);
        }

        return builder.Build();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    public void BlocksDecodedByWorkersFailWithTheErrorOfTheFirstFailingBlock(int workers)
    {
        // Strip 18 (the first of a batch of 2, 3 or 16 workers) and strips after it fail differently: the error of the first one
        // is the error of one worker, whether a block fails while it is read (an empty block) or while it is decompressed (a
        // truncated one), in the same batch or not
        var spec = CreateWorkerPageSpec("lzw-predictor");
        var blocks = spec.BuildBlocks();
        byte[][] Mutate(params (int Index, bool Empty)[] failures)
        {
            var mutated = blocks.ToArray();
            foreach (var (index, empty) in failures)
            {
                mutated[index] = empty ? [] : mutated[index][..(mutated[index].Length / 3)];
            }

            return mutated;
        }

        (byte[][] Blocks, byte[][] Reference)[] cases =
        [
            (Mutate((18, false), (19, false)), Mutate((18, false))),
            (Mutate((18, false), (20, true)), Mutate((18, false))),
            (Mutate((18, true), (19, false)), Mutate((18, true))),
            (Mutate((18, false), (31, false)), Mutate((18, false))),
            (Mutate((0, false), (32, true)), Mutate((0, false))),
        ];

        using var audit = new PoolAudit();
        foreach (var (failing, reference) in cases)
        {
            var expected = Assert.Throws<InvalidImageContentException>(() => Image.Load(Build(reference), WithWorkers(1)));
            var actual = Assert.Throws<InvalidImageContentException>(() => Image.Load(Build(failing), WithWorkers(workers)));
            Assert.Equal(expected.Message, actual.Message);
            using var stream = new MemoryStream(Build(failing));
            Assert.Equal(expected.Message, Assert.Throws<InvalidImageContentException>(() => Image.Load(stream, WithWorkers(workers))).Message);
        }

        // A later block alone fails with an error of its own
        var later = Assert.Throws<InvalidImageContentException>(() => Image.Load(Build(Mutate((19, false))), WithWorkers(workers)));
        Assert.NotEqual(Assert.Throws<InvalidImageContentException>(() => Image.Load(Build(Mutate((18, false))), WithWorkers(workers))).Message, later.Message);
        audit.AssertClean("pages whose blocks fail");

        byte[] Build(byte[][] encoded) => new TiffFileBuilder().AddPage(new TiffPageSpec
        {
            Width = spec.Width,
            Height = spec.Height,
            SamplesPerPixel = spec.SamplesPerPixel,
            Photometric = spec.Photometric,
            Compression = spec.Compression,
            Predictor = spec.Predictor,
            RowsPerStrip = spec.RowsPerStrip,
            EncodedBlocks = encoded,
            Samples = [],
        }).Build();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public void ACancellationWhileWorkersDecodeTheBlocksIsReported(int workers)
    {
        // The input cancels the decoding once half of it is read: the workers of the batch that was read meanwhile stop, and
        // nothing stays rented
        var data = CreateWorkerPage("lzw-predictor");
        using var cancellation = new CancellationTokenSource();
        var context = new Internals.ImageCodecContext(new ImageConfiguration { MaxDegreeOfParallelism = workers }, "test", cancellation.Token);
        using var input = new CancellingInput(data, data.Length / 2, cancellation);
        var source = new Internals.RandomAccessSource(input, context, ImageFormat.Tiff);
        var request = Internals.ImageDecodeRequest.Create(ImageDecodeOptions.Default, pixelFormat: null);
        Assert.Throws<OperationCanceledException>(() => Internals.TiffCodec.Instance.DecodeRandomAccess(source, request, context));
        Assert.Equal(0, context.Scope.LiveBytes);
    }

    [Theory]
    [InlineData("lzw-predictor")]
    [InlineData("deflate-tiles-alpha")]
    [InlineData("ccitt-group4")]
    [InlineData("deflate-planar-rgb-predictor")]
    [InlineData("lzw-planar-tiles-alpha-16bit")]
    public void WorkersDecodeWithinTheAllocationLimitOfOneWorker(string name)
    {
        // At the smallest limit one worker decodes the page with, the workers decode it too, with the same pixels; below it,
        // they fail as one worker does
        var data = CreateWorkerPage(name);
        var low = 0L;
        var high = 64L << 20;
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            try
            {
                Image.Load(data, WithWorkers(1, middle)).Dispose();
                high = middle;
            }
            catch (ImageResourceLimitException)
            {
                low = middle;
            }
        }

        using var expected = Image.Load(data, WithWorkers(1, high));
        var failure = Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, WithWorkers(1, low)));
        foreach (var workers in new[] { 2, 16 })
        {
            using var image = Image.Load(data, WithWorkers(workers, high));
            Assert.Equal(GetBytes(expected), GetBytes(image));
            Assert.Equal(failure.Message, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, WithWorkers(workers, low))).Message);

            // A limit that leaves room for some workers only decodes the page too
            using var some = Image.Load(data, WithWorkers(workers, high + (256 << 10)));
            Assert.Equal(GetBytes(expected), GetBytes(some));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEntriesOfADirectoryAreChargedToTheLiveAllocationLimit(bool bigTiff)
    {
        // 9 entries of the builder and 2,000 private ones: 24 bytes each (tag, type, count, value) are retained, while their
        // 12 bytes (20 in a BigTIFF) are read from the file
        var page = new TiffPageSpec { Width = 1, Height = 1, Samples = [7] };
        for (var i = 0; i < 2000; i++)
        {
            page.ExtraFields.Add(TiffFieldSpec.Short((ushort)(40000 + i), 1));
        }

        var data = new TiffFileBuilder { BigTiff = bigTiff }.AddPage(page).Build();
        AssertIdentifyLimit(data, (2009 * 24) + GetBufferSize(2009 * (bigTiff ? 20 : 12)), ImageIdentifyMode.Header);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TheTablesOfTheStripsAndTilesAreChargedToTheLiveAllocationLimit(bool tiled, bool bigTiff)
    {
        // 4,096 strips or tiles: 8 bytes each for the offsets and for the byte counts, retained while the 4 bytes (8 in a
        // BigTIFF) of each byte count are read from the file. Their blocks are not read
        var page = CreateManyBlocks(tiled);
        var entries = (tiled ? 10 : 9) * 24;
        var data = new TiffFileBuilder { BigTiff = bigTiff }.AddPage(page).Build();
        var limit = entries + (2 * 4096 * 8) + GetBufferSize(4096 * (bigTiff ? 8 : 4));
        AssertIdentifyLimit(data, limit, ImageIdentifyMode.Header);

        // An identification of every page retains the first page and the one it resolves, however many there are
        var pages = new TiffFileBuilder { BigTiff = bigTiff }.AddPage(page).AddPage(page).AddPage(page).AddPage(page).Build();
        AssertIdentifyLimit(pages, limit, ImageIdentifyMode.Header);
        AssertIdentifyLimit(pages, limit + entries + (2 * 4096 * 8), ImageIdentifyMode.FullScan);
    }

    [Fact]
    public void TheLeadingByteCountsOfALenientPageAreChargedToTheLiveAllocationLimit()
    {
        // 4,096 strips with 5,000 byte counts: the ones that are used are retained, after the 10 entries and the offsets
        var page = new TiffPageSpec { Width = 1, Height = 4096, RowsPerStrip = 1, OmitByteCounts = true, EncodedBlocks = [.. Enumerable.Repeat<byte[]>([0], 4096)], Samples = [] };
        page.ExtraFields.Add(new TiffFieldSpec(279, 4, [.. Enumerable.Repeat(1UL, 5000)]));
        var data = new TiffFileBuilder().AddPage(page).Build();
        AssertIdentifyLimit(data, (9 * 24) + (2 * 4096 * 8) + GetBufferSize(4096 * 4), ImageIdentifyMode.Header, DecodingStrictness.Lenient);
    }

    [Fact]
    public void TheTablesOfTheCollectionsAndTheLevelsAreReleased()
    {
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits() };
        var data = new TiffFileBuilder().AddPage(CreateManyBlocks(tiled: false)).AddPage(CreateManyBlocks(tiled: true)).Build();
        using (var audit = new PoolAudit())
        {
            // A collection describes its pages until it is disposed
            using (var collection = ImageCollection.Load(data, configuration))
            {
                Assert.Equal(2, collection.Count);
                Assert.Equal(GetBufferSize(data.Length) + ((9 + 10) * 24) + (2 * 2 * 4096 * 8), audit.LiveBytes);
            }

            audit.AssertClean("a disposed collection");

            // The limit bounds the tables of every page: without room for the second page, the first one is released. The
            // file stays in the stream, so nothing else is charged
            var limit = ((9 + 10) * 24) + (2 * 2 * 4096 * 8) + GetBufferSize(4096 * 4);
            using (var stream = new MemoryStream(data, writable: false))
            {
                using var collection = ImageCollection.Load(stream, WithLimit(limit));
                Assert.Equal(2, collection.Count);
            }

            audit.AssertClean("a collection at the limit");
            using (var stream = new MemoryStream(data, writable: false))
            {
                Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, Assert.Throws<ImageResourceLimitException>(() => ImageCollection.Load(stream, WithLimit(limit - 1))).Kind);
            }

            audit.AssertClean("a collection above the limit");

            // A chain that comes back to its first directory, and a directory that overlaps another one
            Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(new TiffFileBuilder { CycleToFirstDirectory = true }.AddPage(CreateManyBlocks(tiled: false)).Build()));
            audit.AssertClean("a cyclic chain");
        }

        // The levels that are not decoded, the ones that are not usable, and the level that is decoded
        var page = new TiffPageSpec { Width = 64, Height = 64, RowsPerStrip = 1, Samples = new byte[64 * 64] };
        foreach (var (size, samplesPerPixel, type) in new[] { (32, 1, 1), (16, 1, 1), (32, 3, 1), (16, 1, 4) })
        {
            var level = new TiffPageSpec { Width = size, Height = size, SamplesPerPixel = samplesPerPixel, Photometric = samplesPerPixel == 1 ? 1 : 2, RowsPerStrip = 1, Samples = new byte[size * size * samplesPerPixel] };
            level.ExtraFields.Add(TiffFieldSpec.Long(254, (uint)type));
            page.SubPages.Add(level);
        }

        var pyramid = new TiffFileBuilder().AddPage(page).Build();
        using (var audit = new PoolAudit())
        {
            foreach (var target in new[] { 64, 32, 10 })
            {
                using (var image = Image.Load(pyramid, new ImageDecodeOptions { TargetSize = new Size(target, target) }))
                {
                    Assert.Equal(Math.Max(target, 16), image.Width);
                }

                audit.AssertClean("a level of a pyramid");
            }

            Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(pyramid, new ImageDecodeOptions { ScaleDenominator = 8 }));
            audit.AssertClean("a scale without level");
        }

        static ImageConfiguration WithLimit(long limit) => new() { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } };
    }

    /// <summary>A page of 4,096 strips of one row, or tiles of 16x16 pixels, that all have the same byte.</summary>
    private static TiffPageSpec CreateManyBlocks(bool tiled) => new()
    {
        Width = tiled ? 64 * 16 : 1,
        Height = tiled ? 64 * 16 : 4096,
        RowsPerStrip = 1,
        TileWidth = tiled ? 16 : null,
        TileLength = tiled ? 16 : null,
        EncodedBlocks = [.. Enumerable.Repeat<byte[]>([0], 4096)],
        Samples = [],
    };

    /// <summary>The size charged for a buffer rented from the pool.</summary>
    private static long GetBufferSize(int length) => new AllocationScope(new ImageResourceLimits()).GetChargedSize(length);

    /// <summary>Asserts that the limit is enough to identify a file, and that one byte less is not.</summary>
    private static void AssertIdentifyLimit(byte[] data, long limit, ImageIdentifyMode mode, DecodingStrictness strictness = DecodingStrictness.Strict)
    {
        using var audit = new PoolAudit();
        ImageIdentifyOptions Options(long bytes) => new() { Mode = mode, Configuration = new ImageConfiguration { DecodingStrictness = strictness, Limits = new ImageResourceLimits { MaxLiveAllocationBytes = bytes } } };
        _ = Image.Identify(data, Options(limit));
        audit.AssertClean("an identification at the limit");
        var exception = Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, Options(limit - 1)));
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
        audit.AssertClean("an identification above the limit");
    }

    private static ImageDecodeOptions WithWorkers(int workers, long maxLiveAllocationBytes = long.MaxValue) => new()
    {
        Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers, Limits = new ImageResourceLimits { MaxLiveAllocationBytes = maxLiveAllocationBytes } },
    };

    /// <summary>Decodes a page, measures the most live bytes of the decoding, and checks that no buffer was used after its return or leaked.</summary>
    private static (byte[] Pixels, PixelFormat Format, long PeakLiveBytes) DecodeWithWorkers(byte[] data, int workers, bool fromStream)
    {
        using var audit = new PoolAudit();
        byte[] pixels;
        PixelFormat format;
        using (var stream = fromStream ? new MemoryStream(data, writable: false) : null)
        using (var image = stream is null ? Image.Load(data, WithWorkers(workers)) : Image.Load(stream, WithWorkers(workers)))
        {
            pixels = GetBytes(image);
            format = image.PixelFormat;
        }

        var peak = audit.Scopes.Max(static scope => scope.GetDiagnostics().PeakLiveBytes);
        audit.AssertClean(string.Create(CultureInfo.InvariantCulture, $"a decoding by {workers} workers"));
        return (pixels, format, peak);
    }

    /// <summary>
    /// A page of 300x230 pixels (more than the 65,536 pixels from which blocks are decoded by several workers), in strips of
    /// 7 rows or in tiles of 64x48 pixels, so that the last strip and the tiles of the right and bottom edges are partial.
    /// </summary>
    private static byte[] CreateWorkerPage(string name)
    {
        if (name.StartsWith("ccitt-", StringComparison.Ordinal))
        {
            // Bilevel strips written by the encoder of the library
            var pixels = new Gray8[300 * 230];
            for (var i = 0; i < pixels.Length; i++)
            {
                var (x, y) = (i % 300, i / 300);
                pixels[i] = new Gray8((((x / (1 + (y % 13))) + (y / 5)) % 3) == 0 ? (byte)0 : (byte)255);
            }

            using var bilevel = Image.ImportPixelData<Gray8>(pixels, 300, 230);
            using var stream = new MemoryStream();
            bilevel.Save(stream, new TiffEncoder { PixelLayout = TiffPixelLayout.Bilevel, Compression = name == "ccitt-group3" ? TiffCompression.CcittGroup3 : TiffCompression.CcittGroup4, RowsPerStrip = 7 });
            return stream.ToArray();
        }

        var spec = CreateWorkerPageSpec(name);
        if (name == "lzw-lsb-first")
        {
            spec = new TiffPageSpec { Width = spec.Width, Height = spec.Height, BitsPerSample = spec.BitsPerSample, Photometric = spec.Photometric, Compression = 5, RowsPerStrip = spec.RowsPerStrip, FillOrder = 2, EncodedBlocks = [.. spec.BuildBlocks().Select(static block => TiffReferenceCodecs.ReverseBits(block))], Samples = [] };
        }

        return new TiffFileBuilder { BigEndian = name == "deflate-16bit-big-endian" }.AddPage(spec).Build();
    }

    private static TiffPageSpec CreateWorkerPageSpec(string name)
    {
        const int Width = 300;
        const int Height = 230;
        byte[] Samples(int bitsPerPixel, int seed)
        {
            // Rows of noise between rows that repeat, so that every compression finds something to compress
            var rowLength = ((Width * bitsPerPixel) + 7) / 8;
            var samples = new byte[rowLength * Height];
            Noise(samples, seed);
            for (var y = 1; y < Height; y += 2)
            {
                samples.AsSpan((y - 1) * rowLength, rowLength).CopyTo(samples.AsSpan(y * rowLength));
            }

            return samples;
        }

        var spec = name switch
        {
            "lzw-predictor" => new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 3, Photometric = 2, Compression = 5, Predictor = 2, RowsPerStrip = 7, Samples = Samples(24, 1) },
            "lzw-tiles" => new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 3, Photometric = 2, Compression = 5, Predictor = 2, TileWidth = 64, TileLength = 48, Samples = Samples(24, 2) },
            "lzw-float-predictor" => new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 3, BitsPerSample = 32, SampleFormat = 3, Photometric = 2, Compression = 5, Predictor = 3, RowsPerStrip = 7, Samples = Samples(96, 3) },
            "lzw-bilevel" or "lzw-lsb-first" => new TiffPageSpec { Width = Width, Height = Height, BitsPerSample = 1, Photometric = 0, Compression = 5, RowsPerStrip = 7, Samples = Samples(1, 4) },
            "lzw-planar" => new TiffPageSpec { Width = Width, Height = Height, PlanarConfiguration = 2, Compression = 5, RowsPerStrip = 7, Samples = Samples(8, 5) },
            "deflate-planar-rgb-predictor" => new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 3, Photometric = 2, PlanarConfiguration = 2, Compression = 8, Predictor = 2, RowsPerStrip = 7, Samples = Samples(24, 12) },
            "lzw-planar-tiles-alpha-16bit" => new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 4, BitsPerSample = 16, Photometric = 2, ExtraSamples = [2], PlanarConfiguration = 2, Compression = 5, Predictor = 2, TileWidth = 64, TileLength = 48, Samples = Samples(64, 13) },
            "deflate-16bit-big-endian" => new TiffPageSpec { Width = Width, Height = Height, BitsPerSample = 16, Compression = 8, Predictor = 2, RowsPerStrip = 7, Samples = Samples(16, 6) },
            "deflate-tiles-alpha" => new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 4, Photometric = 2, ExtraSamples = [2], Compression = 8, TileWidth = 64, TileLength = 48, Samples = Samples(32, 7) },
            "deflate-signed" => new TiffPageSpec { Width = Width, Height = Height, BitsPerSample = 16, SampleFormat = 2, Compression = 8, Predictor = 2, RowsPerStrip = 7, Samples = Samples(16, 8) },
            "old-deflate-4bit" => new TiffPageSpec { Width = Width, Height = Height, BitsPerSample = 4, Compression = 32946, RowsPerStrip = 7, Samples = Samples(4, 9) },
            "packbits" => new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 3, Photometric = 2, Compression = 32773, RowsPerStrip = 7, Samples = Samples(24, 10) },
            "uncompressed-predictor" => new TiffPageSpec { Width = Width, Height = Height, SamplesPerPixel = 3, Photometric = 2, Predictor = 2, TileWidth = 64, TileLength = 48, Samples = Samples(24, 11) },
            "deflate-ycbcr" => CreateYCbCrWorkerPage(Width, Height),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, message: null),
        };

        return spec;
    }

    /// <summary>A YCbCr page of 2x2 data units compressed with Deflate, in strips of 8 rows.</summary>
    private static TiffPageSpec CreateYCbCrWorkerPage(int width, int height)
    {
        var blocks = new List<byte[]>();
        for (var top = 0; top < height; top += 8)
        {
            var units = new byte[(width / 2) * ((Math.Min(8, height - top) + 1) / 2) * 6];
            Noise(units, seed: top);
            blocks.Add(TiffFileBuilder.Deflate(units));
        }

        var page = new TiffPageSpec { Width = width, Height = height, SamplesPerPixel = 3, Photometric = 6, Compression = 8, RowsPerStrip = 8, EncodedBlocks = [.. blocks], Samples = [] };
        page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [2, 2]));
        return page;
    }

    private static readonly ImageDecodeOptions InkOptions = new() { CmykConversion = CmykConversionOptions.Default };

    // The independent decimal reference of the default conversion of inks: the built-in CMYK profile to sRGB, relative
    // colorimetric with black point compensation
    private static readonly ReferenceIccTransform InkReference = ReferenceIccTransform.Create(IccProfile.Cgats001CompatibleCmyk.Data.Span, IccProfile.Srgb.Data.Span, intent: 1, blackPointCompensation: true);

    private static Gray8[] Grays(params byte[] values) => [.. values.Select(static value => new Gray8(value))];

    private static readonly ImageConfiguration LenientConfiguration = new() { DecodingStrictness = DecodingStrictness.Lenient };

    private static readonly ImageDecodeOptions LenientOptions = new() { Configuration = LenientConfiguration };

    /// <summary>A 2x4 gray page of one uncompressed strip, with the given byte counts or none.</summary>
    private static byte[] Gray2x4(ulong[]? byteCounts)
    {
        var page = new TiffPageSpec { Width = 2, Height = 4, OmitByteCounts = true, Samples = [10, 20, 30, 40, 50, 60, 70, 80] };
        if (byteCounts is not null)
        {
            page.ExtraFields.Add(new TiffFieldSpec(279, 4, byteCounts));
        }

        return new TiffFileBuilder().AddPage(page).Build();
    }

    /// <summary>
    /// Checks a deviation that the lenient decoding repairs: the strict mode rejects it as before (when the page is resolved,
    /// so identification too, or when its pixels are read), and the lenient mode gives the pixels of the reference decoders
    /// in the eager load, the identification and the collection.
    /// </summary>
    private static void AssertLenientRepair<TPixel>(byte[] data, string strictMessage, bool rejectedByIdentify, TPixel[] expected)
        where TPixel : unmanaged, IEquatable<TPixel>
    {
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load<TPixel>(data));
        Assert.Contains(strictMessage, exception.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidImageContentException>(() =>
        {
            using var collection = ImageCollection.Load(data);
            using var page = collection[0].Decode();
        });
        if (rejectedByIdentify)
        {
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(data));
        }

        Assert.Equal(expected, Decode<TPixel>(data, LenientOptions));
        var info = Image.Identify(data, new ImageIdentifyOptions { Configuration = LenientConfiguration, Mode = ImageIdentifyMode.FullScan });
        using var lenientCollection = ImageCollection.Load(data, LenientConfiguration);
        using var entry = lenientCollection[0].Decode<TPixel>();
        Assert.Equal(info.Size, entry.Size);
        Assert.Equal(expected.Length, info.Size.Width * info.Size.Height);
        var pixels = new TPixel[expected.Length];
        entry.Frames[0].CopyPixelDataTo(pixels);
        Assert.Equal(expected, pixels);
    }

    /// <summary>Fills a buffer with a fixed pseudo-random sequence (a linear congruential generator).</summary>
    private static void Noise(Span<byte> destination, int seed)
    {
        var state = (uint)((seed * 2654435761L) + 12345);
        for (var i = 0; i < destination.Length; i++)
        {
            state = (state * 1664525) + 1013904223;
            destination[i] = (byte)(state >> 24);
        }
    }

    /// <summary>Builds the samples of an LZW strip: the output of the horizontal predictor (mostly 0, 1 and -1), or noise.</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static byte[] LzwSamples(Random random, bool predictor)
    {
        var samples = new byte[random.Next(12000)];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = predictor
                ? random.Next(10) switch
                {
                    < 5 => (byte)0,
                    < 7 => (byte)1,
                    < 9 => (byte)255,
                    _ => (byte)random.Next(256),
                }
                : (byte)random.Next(256);
        }

        return samples;
    }

    /// <summary>
    /// Builds an LZW strip of random codes that the table holds (with the entry being defined, so strings grow long),
    /// with a few clear codes, malformed codes and end of information codes, and the code sizes of a decoder.
    /// </summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static byte[] RandomLzwCodes(Random random)
    {
        var bits = new StringBuilder();
        var codeSize = 9;
        var nextCode = 258;
        var afterClear = true;
        void Write(int code) => bits.Append(Convert.ToString(code, 2).PadLeft(codeSize, '0'));

        Write(256);
        var count = random.Next(4000);
        for (var i = 0; i < count; i++)
        {
            var kind = random.Next(10000);
            if (kind < 3)
            {
                Write(256);
                codeSize = 9;
                nextCode = 258;
                afterClear = true;
                continue;
            }

            if (kind < 4)
            {
                // A code the table does not hold yet, or a table code right after a clear
                Write(afterClear ? 258 : Math.Min(nextCode + 1 + random.Next(4), (1 << codeSize) - 1));
                continue;
            }

            if (kind < 5)
            {
                Write(257);
                continue;
            }

            if (afterClear)
            {
                Write(random.Next(256));
                afterClear = false;
                continue;
            }

            var code = random.Next(Math.Min(nextCode + 1, 4096));
            if (code is 256 or 257)
            {
                code = random.Next(256);
            }

            Write(code);
            if (nextCode < 4096)
            {
                nextCode++;
                if (nextCode > (1 << codeSize) - 2 && codeSize < 12)
                {
                    codeSize++;
                }
            }
        }

        Write(257);
        return TiffReferenceCodecs.PackBitString(bits.ToString());
    }

    /// <summary>Builds a sequence of bytes in which no pair of consecutive bytes appears twice.</summary>
    internal static byte[] SequenceWithoutRepeatedPair(int length)
    {
        var used = new HashSet<(byte, byte)>();
        var sequence = new List<byte> { 0 };
        while (sequence.Count < length)
        {
            var previous = sequence[^1];
            for (var candidate = 0; candidate < 256; candidate++)
            {
                var value = (byte)((candidate * 37) + (sequence.Count * 11));
                if (used.Add((previous, value)))
                {
                    sequence.Add(value);
                    break;
                }
            }
        }

        return [.. sequence];
    }

    private static void AppendEndOfLine(StringBuilder bits, bool fillBits)
    {
        while (fillBits && (bits.Length + FaxEndOfLine.Length) % 8 != 0)
        {
            bits.Append('0');
        }

        bits.Append(FaxEndOfLine);
    }

    /// <summary>Decodes a strip that codes <see cref="FaxRows"/> and compares the pixels: <c>WhiteIsZero</c> displays a white run as white.</summary>
    private static void AssertFaxRows(byte[] strip, int compression, uint options = 0, int fillOrder = 1)
    {
        var page = new TiffPageSpec { Width = 8, Height = FaxRows.Length, BitsPerSample = 1, Photometric = 0, Compression = compression, FillOrder = fillOrder == 1 ? null : fillOrder, EncodedBlocks = [strip], Samples = [] };
        if (compression == 3)
        {
            page.ExtraFields.Add(TiffFieldSpec.Long(292, options));
        }

        var expected = FaxRows.SelectMany(static row => row.Select(static pixel => new Gray8(pixel == '#' ? (byte)0 : (byte)255))).ToArray();
        Assert.Equal(expected, Decode<Gray8>(new TiffFileBuilder().AddPage(page).Build()));
    }

    /// <summary>The 53x12 pattern of <see cref="LibTiffFaxStripCases"/>: a white row, a black row, a row of alternating pixels, then rows of irregular runs.</summary>
    private static bool IsFaxPatternBlack(int x, int y) => y switch
    {
        0 => false,
        1 => true,
        2 => x % 2 == 0,
        _ => (((x * 7) + (y * 3)) % 11 < 4) != ((x / 9) % 2 == y % 2),
    };

    /// <summary>
    /// Splits a JPEG datastream as TIFF Technical Note 2 stores it: the quantization and Huffman tables in a datastream
    /// of their own (the <c>JPEGTables</c> tag), and the rest as an abbreviated datastream.
    /// </summary>
    private static (byte[] Tables, byte[] Stream) SplitJpegTables(byte[] jpeg)
    {
        var tables = new List<byte> { 0xFF, 0xD8 };
        var stream = new List<byte> { 0xFF, 0xD8 };
        var position = 2;
        while (jpeg[position + 1] != 0xDA)
        {
            var length = 2 + ((jpeg[position + 2] << 8) | jpeg[position + 3]);
            (jpeg[position + 1] is 0xDB or 0xC4 ? tables : stream).AddRange(jpeg.AsSpan(position, length));
            position += length;
        }

        tables.AddRange([0xFF, 0xD9]);
        stream.AddRange(jpeg.AsSpan(position));
        return ([.. tables], [.. stream]);
    }

    /// <summary>
    /// Converts one full-range ITU-R BT.601 YCbCr color with the formula of TIFF 6.0 (section 21), in decimal arithmetic:
    /// an implementation that shares nothing with the library.
    /// </summary>
    private static Rgb24 ConvertYCbCr(byte luma, byte blue, byte red)
    {
        var r = luma + ((red - 128) * (2 - (2 * 0.299m)));
        var b = luma + ((blue - 128) * (2 - (2 * 0.114m)));
        var g = (luma - (0.114m * b) - (0.299m * r)) / 0.587m;
        return new Rgb24(Round(r), Round(g), Round(b));

        static byte Round(decimal value) => (byte)Math.Clamp(Math.Floor(value + 0.5m), 0, 255);
    }

    /// <summary>Gets the pixels as <see cref="Rgba64"/> bytes (an opaque alpha for <see cref="Rgb48"/>).</summary>
    /// <summary>Gets the pixels of an image in the layout of <see cref="JpegTestImage.GetExpectedPixels()"/>: <see cref="PixelFormat.Rgb48"/> pixels as opaque <see cref="PixelFormat.Rgba64"/> ones.</summary>
    private static byte[] GetExpectedLayoutBytes(Image image) => image.PixelFormat == PixelFormat.Rgb48 ? GetRgba64Bytes(image) : GetBytes(image);

    private static byte[] GetRgba64Bytes(Image image)
    {
        using var wide = image.CloneAs<Rgba64>();
        return GetBytes(wide);
    }

    private static byte[] GetBytes(Image image)
    {
        var bytes = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(image.PixelFormat)];
        image.Frames[0].CopyPixelBytesTo(bytes);
        return bytes;
    }

    private static byte[] Gray(bool bigEndian, bool bigTiff) => new TiffFileBuilder { BigEndian = bigEndian, BigTiff = bigTiff, Gap = 16 }
        .AddPage(new TiffPageSpec { Width = 3, Height = 2, Samples = [10, 20, 30, 40, 50, 60] })
        .Build();

    private static byte[] TwoPages() => new TiffFileBuilder()
        .AddPage(new TiffPageSpec { Width = 2, Height = 1, Samples = [7, 9] })
        .AddPage(new TiffPageSpec { Width = 3, Height = 2, SamplesPerPixel = 3, Photometric = 2, Samples = [.. Enumerable.Range(1, 18).Select(static value => (byte)value)] })
        .Build();

    /// <summary>Rotates a list like <c>numpy.roll</c>: the value at <c>i</c> moves to <c>i + shift</c>.</summary>
    private static float[] Rotate(float[] values, int shift) => [.. values.Select((_, i) => values[(((i - shift) % values.Length) + values.Length) % values.Length])];

    /// <summary>
    /// Gets the bits of the components of the pixels that the planes of a page stand for: a gray plane is repeated in the
    /// three colors, and a page without alpha plane is opaque.
    /// </summary>
    private static uint[] GetExpectedComponentBits(float[][] planes, PixelFormat format)
    {
        var count = planes[0].Length;
        var result = new uint[count * 4];
        for (var i = 0; i < count; i++)
        {
            float[] pixel = planes.Length switch
            {
                1 => [planes[0][i], planes[0][i], planes[0][i], 1],
                2 => [planes[0][i], planes[0][i], planes[0][i], planes[1][i]],
                3 => [planes[0][i], planes[1][i], planes[2][i], 1],
                _ => [planes[0][i], planes[1][i], planes[2][i], planes[3][i]],
            };

            for (var c = 0; c < 4; c++)
            {
                result[(i * 4) + c] = PixelFormats.GetBitsPerComponent(format) == 16 ? BitConverter.HalfToUInt16Bits((Half)pixel[c]) : BitConverter.SingleToUInt32Bits(pixel[c]);
            }
        }

        return result;
    }

    /// <summary>Gets the bits of the components of an <see cref="RgbaHalf"/> or <see cref="RgbaFloat"/> image, so that signed zeros and not-a-number values are compared exactly.</summary>
    /// <summary>Gets the bits of the components of a floating-point image, four per pixel: a gray level is repeated in the three colors, and a missing alpha is 1.</summary>
    private static uint[] GetComponentBits(Image image)
    {
        var bytes = GetBytes(image);
        var isHalf = PixelFormats.GetBitsPerComponent(image.PixelFormat) == 16;
        uint[] components = isHalf
            ? [.. unsafe(MemoryMarshal.Cast<byte, ushort>(bytes.AsSpan())).ToArray().Select(static value => (uint)value)]
            : unsafe(MemoryMarshal.Cast<byte, uint>(bytes.AsSpan())).ToArray();
        var count = PixelFormats.GetComponentCount(image.PixelFormat);
        if (count == 4)
            return components;

        var one = isHalf ? BitConverter.HalfToUInt16Bits(Half.One) : BitConverter.SingleToUInt32Bits(1f);
        var result = new uint[components.Length / count * 4];
        for (var i = 0; i < components.Length / count; i++)
        {
            var level = components[i * count];
            (result[i * 4], result[(i * 4) + 1], result[(i * 4) + 2], result[(i * 4) + 3]) = (level, level, level, count == 2 ? components[(i * count) + 1] : one);
        }

        return result;
    }

    private static TPixel[] Decode<TPixel>(byte[] data, ImageDecodeOptions? options = null)
        where TPixel : unmanaged
    {
        using var image = Image.Load<TPixel>(data, options ?? ImageDecodeOptions.Default);
        var pixels = new TPixel[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        return pixels;
    }

    /// <summary>An input that is not held in memory, which cancels a token once more than a number of its bytes are read.</summary>
    private sealed class CancellingInput(byte[] data, long cancelAfter, CancellationTokenSource cancellation) : Internals.RandomAccessInput
    {
        private long _read;

        public override long Length => data.Length;

        public override void Read(long offset, Span<byte> destination)
        {
            data.AsSpan((int)offset, destination.Length).CopyTo(destination);
            _read += destination.Length;
            if (_read > cancelAfter)
            {
                cancellation.Cancel();
            }
        }
    }

    /// <summary>A seekable stream that counts the bytes actually read, to show that one page is read without the others.</summary>
    private sealed class CountingStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public long BytesRead { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            var read = base.Read(buffer);
            BytesRead += read;
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }
    }
}
