using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.JpegXr;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// JPEG XR decoding of files assembled by <see cref="JpegXrFileBuilder"/> and <see cref="JpegXrCodestreamBuilder"/> (ITU-T
/// T.832): the container, the headers, the tiles, the margins, the types of samples, the metadata, the errors and the limits.
/// The tiles have a flat color, and the expected values are computed by hand from the specification: with the quantization
/// parameter 48, a coefficient is the value of the samples, before their bias.
/// </summary>
public sealed class JpegXrDecoderTests
{
    private const byte Gray8 = 0x08;
    private const byte Gray16 = 0x0B;
    private const byte Rgb24 = 0x0D;
    private const byte Bgra32 = 0x0F;
    private const byte PremultipliedBgra32 = 0x10;

    private static JpegXrCodestreamBuilder Gray(int width, int height, params int[] tiles)
    {
        var builder = new JpegXrCodestreamBuilder { Width = width, Height = height };
        foreach (var tile in tiles)
        {
            builder.AddTile(tile);
        }

        return builder;
    }

    private static JpegXrCodestreamBuilder Rgb(int width, int height, int colorFormat = 7) => new() { Width = width, Height = height, ColorFormat = colorFormat, Plane = new JpegXrPlane { ColorFormat = 3 } };

    private static byte[] File(byte pixelFormat, JpegXrCodestreamBuilder codestream) => new JpegXrFileBuilder(pixelFormat, codestream.Build()).Build();

    private static void AssertFlat<TPixel>(Image<TPixel> image, TPixel expected)
        where TPixel : unmanaged
    {
        var frame = image.Frames[0];
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                Assert.Equal(expected, frame[x, y]);
            }
        }
    }

    [Fact]
    public void GrayImageLoads()
    {
        var data = File(Gray8, Gray(40, 20, 10));
        using var image = Assert.IsType<Image<Gray8>>(Image.Load(data));
        Assert.Equal(new Size(40, 20), image.Size);
        AssertFlat(image, new Gray8(138));
        Assert.Equal(ImageFormat.JpegXr, image.Metadata.SourceFormat);
        Assert.Equal(ImageFormat.JpegXr, Image.DetectFormat(data));

        var info = Image.Identify(data);
        Assert.Equal(ImageFormat.JpegXr, info.Format);
        Assert.Equal(new Size(40, 20), info.Size);
        Assert.Equal(PixelFormat.Gray8, info.PixelFormat);
        Assert.Equal(ImageColorModel.Grayscale, info.ColorModel);
        Assert.Equal(8, info.BitsPerComponent);
        Assert.False(info.MayHaveTransparency);
        Assert.Equal(1, info.FrameCount);
    }

    [Fact]
    public void BothVersionsOfTheContainerLoad()
    {
        var builder = new JpegXrFileBuilder(Gray8, Gray(4, 4, 10).Build()) { Version = 0 };
        using (var image = Image.Load<Gray8>(builder.Build()))
        {
            AssertFlat(image, new Gray8(138));
        }

        builder.Version = 2;
        Assert.Equal(ImageFormat.Unknown, Image.DetectFormat(builder.Build()));
    }

    [Fact]
    public void ColorsUseTheReversibleTransform()
    {
        // Clause 9.10.4.3, with Y = 10, U = -20 and V = 30: G = 10 - 10 = 0, R = 20 + 0 - 15 = 5, B = 30 + 5 = 35
        using var image = Assert.IsType<Image<Rgb24>>(Image.Load(File(Rgb24, Rgb(20, 20).AddTile(10, -20, 30))));
        AssertFlat(image, new Rgb24(133, 128, 163));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void SubsampledChromaIsUpsampled(int chromaFormat)
    {
        // A coefficient is 8 times a sample after the transform of 2 x 2 blocks: -10 and 15 are the chroma -20 and 30. That of
        // 2 x 4 blocks halves the sum of two of them
        var codestream = Rgb(40, 36);
        codestream.Plane.ColorFormat = chromaFormat;
        codestream.AddTile(10, -10, 15);
        using var image = Image.Load<Rgb24>(File(Rgb24, codestream));
        AssertFlat(image, new Rgb24(133, 128, 163));
    }

    [Fact]
    public void InksAreGivenAsTheyAreStored()
    {
        // Clause 9.10.4.4, with Y = 20, U = 10, V = -6 and K = 100: K = 110, M = 110 - 20 - 5 = 85, C = 10 + 85 - 3 = 92 and
        // Y = 92 + 6 = 98. The bias is 64 for the colors and -64 for the black
        var cmyk = new JpegXrCodestreamBuilder { ColorFormat = 4, Plane = new JpegXrPlane { ColorFormat = 4 } }.AddTile(20, 10, -6, 100);
        using (var image = Image.Load<Cmyk32>(File(0x1C, cmyk)))
        {
            AssertFlat(image, new Cmyk32(156, 149, 162, 46));
        }

        // Clause 9.10.4.5: the components are K, C, M and Y, with the bias of the other images
        var direct = new JpegXrCodestreamBuilder { ColorFormat = 5, Plane = new JpegXrPlane { ColorFormat = 4 } }.AddTile(-10, 20, 30, 40);
        using (var image = Image.Load<Cmyk32>(File(0x54, direct)))
        {
            AssertFlat(image, new Cmyk32(148, 158, 168, 118));
        }

        // Without a color conversion, CMYK samples are only loaded as CMYK pixels
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(File(0x1C, cmyk)));
        var info = Image.Identify(File(0x1C, cmyk));
        Assert.Equal(ImageColorModel.Cmyk, info.ColorModel);
    }

    [Fact]
    public void AlphaIsReadFromAnotherPlaneOrAnotherCodestream()
    {
        var interleaved = Rgb(20, 20).AddTile(10, -20, 30, -28);
        interleaved.AlphaPlane = new JpegXrPlane();
        using (var image = Assert.IsType<Image<Rgba32>>(Image.Load(File(Bgra32, interleaved))))
        {
            AssertFlat(image, new Rgba32(133, 128, 163, 100));
        }

        var separate = new JpegXrFileBuilder(Bgra32, Rgb(20, 20).AddTile(10, -20, 30).Build()) { Alpha = Gray(20, 20, -28).Build() };
        using (var image = Image.Load<Rgba32>(separate.Build()))
        {
            AssertFlat(image, new Rgba32(133, 128, 163, 100));
        }

        Assert.True(Image.Identify(separate.Build()).MayHaveTransparency);

        separate.Alpha = Gray(20, 21, -28).Build();
        Assert.Throws<InvalidImageContentException>(() => Image.Load(separate.Build()));
        separate.Alpha = null;
        Assert.Throws<InvalidImageContentException>(() => Image.Load(separate.Build()));
    }

    [Fact]
    public void PremultipliedColorsAreDividedByTheAlpha()
    {
        // A gray of 64 with an alpha of 128: 64 * 255 / 128 = 127.5
        var codestream = Rgb(16, 16).AddTile(-64, 0, 0, 0);
        codestream.AlphaPlane = new JpegXrPlane();
        codestream.Premultiplied = true;
        using (var image = Image.Load<Rgba32>(File(PremultipliedBgra32, codestream)))
        {
            AssertFlat(image, new Rgba32(128, 128, 128, 128));
        }

        // The colors of transparent pixels are lost
        codestream.Tiles[0] = [-64, 0, 0, -128];
        using (var image = Image.Load<Rgba32>(File(PremultipliedBgra32, codestream)))
        {
            AssertFlat(image, new Rgba32(0, 0, 0, 0));
        }
    }

    [Fact]
    public void DeepSamplesKeepTheirBits()
    {
        // The quantization parameter 80 is the factor 64: 4 times the coefficient. The samples lose 2 bits, which are zero
        var gray = Gray(16, 16, 50);
        gray.BitDepth = 2;
        gray.Plane.DcQuantizer = 80;
        gray.Plane.ShiftOrMantissa = 2;
        using (var image = Assert.IsType<Image<Gray16>>(Image.Load(File(Gray16, gray))))
        {
            AssertFlat(image, new Gray16((8192 + 200) * 4));
        }
    }

    [Fact]
    public void FloatingPointSamplesAreLinearLight()
    {
        // The quantization parameter 208 is the factor 16384: 15 coefficients are 15360, the bits 0x3C00 of 1.0
        var half = Rgb(16, 16);
        half.BitDepth = 4;
        half.Plane.DcQuantizer = 208;
        half.AddTile(15, 0, 0);
        using (var image = Assert.IsType<Image<RgbaHalf>>(Image.Load(File(0x3B, half))))
        {
            AssertFlat(image, new RgbaHalf((Half)1f, (Half)1f, (Half)1f, (Half)1f));
            Assert.Equal(ColorTransferFunction.Linear, image.Metadata.TransferFunction);
        }

        // Another pixel format goes through a staging image
        using (var image = Image.Load<Rgba64>(File(0x3B, half)))
        {
            AssertFlat(image, new Rgba64(65535, 65535, 65535, 65535));
        }

        using (var image = Image.Load<RgbaFloat>(File(0x3B, half)))
        {
            AssertFlat(image, new RgbaFloat(1f, 1f, 1f, 1f));
        }

        // 2.13 fixed point: 15360 / 8192
        half.BitDepth = 3;
        using (var image = Assert.IsType<Image<RgbaFloat>>(Image.Load(File(0x12, half))))
        {
            AssertFlat(image, new RgbaFloat(1.875f, 1.875f, 1.875f, 1f));
        }

        // A mantissa of 10 bits and the bias 15 are the layout of a half
        var single = Gray(16, 16, 15);
        single.BitDepth = 7;
        single.Plane.DcQuantizer = 208;
        single.Plane.ShiftOrMantissa = 10;
        single.Plane.ExponentBias = 15;
        using (var image = Assert.IsType<Image<GrayFloat>>(Image.Load(File(0x11, single))))
        {
            AssertFlat(image, new GrayFloat(1f));
        }

        single.Tiles[0] = [-15];
        using (var image = Image.Load<GrayFloat>(File(0x11, single)))
        {
            AssertFlat(image, new GrayFloat(-1f));
        }
    }

    [Fact]
    public void PackedSamplesAreTheNearestValueOfTheirFraction()
    {
        // 5-5-5: Y = 5, U = 0 and V = 4 give G = 5, R = 3 and B = 7, with a bias of 16: 21, 19 and 23 of 31
        var codestream = Rgb(16, 16).AddTile(5, 0, 4);
        codestream.BitDepth = 8;
        using (var image = Image.Load<Rgb24>(File(0x09, codestream)))
        {
            AssertFlat(image, new Rgb24(156, 173, 189));
        }

        // The first component is the blue one when RED_BLUE_NOT_SWAPPED_FLAG is not set
        codestream.RedFirst = false;
        using (var image = Image.Load<Rgb24>(File(0x09, codestream)))
        {
            AssertFlat(image, new Rgb24(189, 173, 156));
        }
    }

    [Fact]
    public void BlackAndWhiteSamplesFollowTheirPolarity()
    {
        var codestream = Gray(20, 3, 1);
        codestream.BitDepth = 0;
        using (var image = Image.Load<Gray8>(File(0x05, codestream)))
        {
            AssertFlat(image, new Gray8(255));
        }

        codestream.BitDepth = 15;
        using (var image = Image.Load<Gray8>(File(0x05, codestream)))
        {
            AssertFlat(image, new Gray8(0));
        }

        Assert.Equal(1, Image.Identify(File(0x05, codestream)).BitsPerComponent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HardTilesDecodeAsIndependentImages(bool frequencyOrder)
    {
        int[] left = [0, 32, 48, 70];
        int[] top = [0, 16, 50];
        for (var overlap = 0; overlap <= 2; overlap++)
        {
            var codestream = Gray(70, 50, -40, -20, 0, 20, 30, 50);
            codestream.Subversion = 9;
            codestream.Overlap = overlap;
            codestream.FrequencyOrder = frequencyOrder;
            codestream.TileWidths.Add(2);
            codestream.TileWidths.Add(1);
            codestream.TileHeights.Add(1);
            using var image = Image.Load<Gray8>(File(Gray8, codestream));
            for (var tile = 0; tile < 6; tile++)
            {
                var (column, row) = (tile % 3, tile / 3);
                var single = Gray(left[column + 1] - left[column], top[row + 1] - top[row], codestream.Tiles[tile][0]);
                single.Overlap = overlap;
                using var expected = Image.Load<Gray8>(File(Gray8, single));
                if (overlap == 0)
                {
                    AssertFlat(expected, new Gray8((byte)(128 + codestream.Tiles[tile][0])));
                }

                for (var y = 0; y < expected.Height; y++)
                {
                    for (var x = 0; x < expected.Width; x++)
                    {
                        Assert.Equal(expected.Frames[0][x, y], image.Frames[0][left[column] + x, top[row] + y]);
                    }
                }
            }
        }
    }

    [Fact]
    public void SoftTilesOverlap()
    {
        // The filter of the first level covers 2 samples on each side of the boundary, whatever the second tile holds
        var codestream = Gray(64, 16, -40, 40);
        codestream.TileWidths.Add(2);
        codestream.Overlap = 1;
        using var image = Image.Load<Gray8>(File(Gray8, codestream));
        codestream.Tiles[1] = [-40];
        using var other = Image.Load<Gray8>(File(Gray8, codestream));
        for (var x = 0; x < 64; x++)
        {
            Assert.Equal(x < 30, image.Frames[0][x, 8] == other.Frames[0][x, 8]);
        }
    }

    [Fact]
    public void MarginsAreCropped()
    {
        var codestream = Gray(20, 10, 1, 2, 3, 4);
        codestream.Window = (10, 5, 12, 7);
        codestream.TileWidths.Add(1);
        codestream.TileHeights.Add(1);
        using var image = Image.Load<Gray8>(File(Gray8, codestream));
        Assert.Equal(new Size(20, 10), image.Size);
        for (var y = 0; y < 10; y++)
        {
            for (var x = 0; x < 20; x++)
            {
                Assert.Equal(129 + (x < 11 ? 0 : 1) + (y < 6 ? 0 : 2), image.Frames[0][x, y].Value);
            }
        }
    }

    [Fact]
    public void ResolutionOrientationAndBlobsAreRead()
    {
        var xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray();
        var codestream = Gray(4, 4, 10);

        // The transformation of the codestream is not the one of the file
        codestream.SpatialTransform = 3;
        var builder = new JpegXrFileBuilder(Gray8, codestream.Build())
            .SetSingle(0xBC82, 300f)
            .SetSingle(0xBC83, 150f)
            .SetUInt32(0xBC02, 4)
            .Set(0x02BC, 1, (uint)xmp.Length, xmp);
        var metadata = Image.Identify(builder.Build()).Metadata;
        Assert.Equal(new ImageResolution(300, 150), metadata.Resolution);
        Assert.Equal(ExifOrientation.RightTop, metadata.Orientation);
        Assert.Equal(xmp, metadata.XmpProfile!.Data.ToArray());

        Assert.Equal(ExifOrientation.TopLeft, Image.Identify(File(Gray8, codestream)).Metadata.Orientation);
        Assert.Null(Image.Identify(File(Gray8, codestream)).Metadata.Resolution);
    }

    [Fact]
    public void AnImageByteCountOfZeroIsTheEndOfTheFile()
    {
        // Clause A.7.28
        var builder = new JpegXrFileBuilder(Gray8, Gray(40, 20, 10).Build()) { ImageByteCount = 0 };
        using var image = Image.Load<Gray8>(builder.Build());
        AssertFlat(image, new Gray8(138));
        Assert.Equal(new Size(40, 20), Image.Identify(builder.Build()).Size);

        // An offset at the end of the file leaves no codestream
        builder.Image = [];
        Assert.Throws<InvalidImageContentException>(() => Image.Load(builder.Build()));
    }

    [Fact]
    public void DescriptiveTagsAreExifDataWithoutAnExifDirectory()
    {
        var builder = new JpegXrFileBuilder(Gray8, Gray(4, 4, 10).Build())
            .Set(0x013B, 2, 7, "Artist\0"u8.ToArray())
            .Set(0x8298, 2, 10, "Copyright\0"u8.ToArray())
            .Set(0xEA1C, 7, 8, new byte[8]);
        var data = Image.Identify(builder.Build()).Metadata.ExifProfile!.Data.ToArray();
        Assert.True(ExifTiff.ExifStructure.TryParse(data, out var structure, out _));
        Assert.Equal([0x013B, 0x8298], structure.Ifd0.Entries.Select(entry => (int)entry.Tag));
        Assert.Null(structure.ExifIfd);
        Assert.Equal("Artist\0"u8.ToArray(), data.AsSpan(structure.Ifd0.Entries[0].ValueOffset, 7).ToArray());

        // The tags of the format alone are not EXIF data
        Assert.Null(Image.Identify(File(Gray8, Gray(4, 4, 10))).Metadata.ExifProfile);
    }

    [Theory]
    [InlineData(1999, false)]
    [InlineData(4000, true)]
    public void ExifDataOverTheMetadataLimitIsReported(int limit, bool isLoaded)
    {
        var options = new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxMetadataBytes = limit } } };
        var file = new JpegXrFileBuilder(Gray8, Gray(4, 4, 10).Build()).Set(0x013B, 2, 2000, [.. Enumerable.Repeat((byte)'a', 1999), 0]).Build();
        if (isLoaded)
        {
            using var image = Image.Load(file, options);
            Assert.NotNull(image.Metadata.ExifProfile);
        }
        else
        {
            Assert.Throws<ImageResourceLimitException>(() => Image.Load(file, options));
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 4)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 6)]
    [InlineData(5, 7)]
    [InlineData(6, 5)]
    [InlineData(7, 8)]
    public void SpatialTransformationsAreOrientations(int transform, int orientation) => Assert.Equal((ExifOrientation)orientation, JpegXrDocument.GetOrientation(transform));

    [Theory]
    [InlineData("version")]
    [InlineData("subversion")]
    [InlineData("stretching")]
    [InlineData("cmyk-alpha")]
    [InlineData("channels")]
    [InlineData("ycc")]
    [InlineData("unknown")]
    public void UnsupportedFeaturesAreReported(string feature)
    {
        var codestream = Gray(16, 16, 10);
        byte pixelFormat = Gray8;
        switch (feature)
        {
            case "version":
                codestream.Version = 2;
                break;
            case "subversion":
                codestream.Subversion = 2;
                break;
            case "stretching":
                codestream.TileStretching = true;
                break;
            default:
                pixelFormat = feature switch { "cmyk-alpha" => 0x2C, "channels" => 0x20, "ycc" => 0x44, _ => 0xF0 };
                break;
        }

        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(File(pixelFormat, codestream)));
        Assert.Equal(ImageFormat.JpegXr, exception.Format);
    }

    public static TheoryData<string> InvalidFiles => ["overlap", "color-format", "bit-depth", "no-index", "index-code", "index-offset", "tile-size", "tile-empty", "bands", "internal-format", "shift", "pixel-format", "no-pixel-format", "no-offset", "no-length", "signature", "narrow", "start-code"];

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void InvalidFilesAreRejected(string defect)
    {
        var codestream = Gray(32, 16, 10, 20);
        codestream.TileWidths.Add(1);
        var builder = new JpegXrFileBuilder(Gray8, []);
        switch (defect)
        {
            case "overlap":
                codestream.Overlap = 3;
                break;
            case "color-format":
                codestream.ColorFormat = 9;
                break;
            case "bit-depth":
                codestream.BitDepth = 5;
                break;
            case "no-index":
                codestream.HasIndexTable = false;
                break;
            case "index-code":
                codestream.IndexTableStartCode = 2;
                break;
            case "index-offset":
                codestream.EditOffsets = offsets => offsets[1] = 100_000;
                break;
            case "start-code":
                codestream.EditOffsets = offsets => offsets[1]++;
                break;
            case "tile-size":
                codestream.TileWidths[0] = 2;
                break;
            case "tile-empty":
                codestream.TileWidths[0] = 0;
                break;
            case "bands":
                codestream.Plane.Bands = 4;
                break;
            case "internal-format":
                codestream.Plane.ColorFormat = 3;
                codestream.Tiles.Clear();
                break;
            case "shift":
                codestream.BitDepth = 2;
                codestream.Plane.ShiftOrMantissa = 16;
                builder.SetPixelFormat(new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90b"));
                break;
            case "pixel-format":
                builder.SetPixelFormat(new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90d"));
                break;
            case "no-pixel-format":
                builder.Remove(0xBC01);
                break;
            case "no-offset":
                builder.Remove(0xBCC0);
                break;
            case "no-length":
                builder.Remove(0xBCC1);
                break;
            case "narrow":
                codestream = Rgb(16, 16).AddTile(0, 0, 0);
                codestream.Overlap = 2;
                codestream.Plane.ColorFormat = 1;
                builder.SetPixelFormat(new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90d"));
                break;
        }

        builder.Image = codestream.Build();
        if (defect == "signature")
        {
            builder.Image[3] = (byte)'X';
        }

        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(builder.Build()));
        Assert.Equal(ImageFormat.JpegXr, exception.Format);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(1, 100_000)]
    public void InvalidIndexTablesReleaseTheirMemory(int startCode, int offset)
    {
        var codestream = Gray(32, 16, 10, 20);
        codestream.TileWidths.Add(1);
        codestream.IndexTableStartCode = startCode;
        codestream.EditOffsets = offsets => offsets[1] += offset;
        var data = codestream.Build();
        var scope = new AllocationScope(new ImageResourceLimits());
        Assert.Throws<InvalidImageContentException>(() => JpegXrCodestreamHeader.Read(data, data.Length, scope, out _));
        Assert.Equal(0L, scope.LiveBytes);
    }

    [Fact]
    public void EveryTruncationIsReported()
    {
        var codestream = Gray(100, 100, 10);
        codestream.Plane.Bands = 3;
        var data = File(Gray8, codestream);
        for (var length = Image.FormatDetectionPrefixLength; length < data.Length - 1; length++)
        {
            var exception = Record.Exception(() => Image.Load(data.AsSpan(0, length)));
            if (exception is not null)
            {
                Assert.IsType<InvalidImageContentException>(exception);
            }
            else
            {
                // The last macroblocks only have zeros
                Assert.True(length > data.Length - 8);
            }
        }
    }

    [Fact]
    public void LimitsAreCheckedBeforeTheAllocations()
    {
        // The size is far beyond the limits: the file is rejected from its header
        Assert.Throws<ImageResourceLimitException>(() => Image.Identify(HugeFile()));

        static byte[] HugeFile()
        {
            var image = Gray(16, 16, 10).Build();

            // SHORT_HEADER_FLAG is the bit 6 of the third byte after the signature: without it, the sizes have 32 bits
            byte[] huge = [.. image[..10], (byte)(image[10] & 0x7F), image[11], 0x7F, 0xFF, 0xFF, 0xFF, 0x7F, 0xFF, 0xFF, 0xFF, .. image[16..]];
            return new JpegXrFileBuilder(Gray8, huge).Build();
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(12)]
    public void EveryCodeOfEveryTableIsDecoded(int symbolCount)
    {
        // The symbols that move a code to each of its tables (clause 8.12.1)
        for (var favorite = 0; favorite < symbolCount; favorite++)
        {
            var vlc = new JpegXrAdaptiveVlc(symbolCount);
            for (var step = 0; step < 6; step++)
            {
                var total = 0.0;
                for (var symbol = 0; symbol < symbolCount; symbol++)
                {
                    var (code, length) = vlc.GetCode(symbol);
                    total += Math.ScaleB(1, -length);
                    var writer = new JpegXrBitWriter();
                    writer.Write((uint)code, length);
                    writer.Write(1, 1);
                    writer.Align();
                    byte[] bytes = [.. writer.ToArray(), .. new byte[8]];
                    var reader = new JpegXrBitReader(bytes, 0, bytes.Length);
                    Assert.Equal(symbol, vlc.Decode(reader));
                    Assert.Equal(1u, reader.Read(1));
                }

                // The codes are complete: every sequence of bits is a symbol
                Assert.Equal(1.0, total);
                for (var i = 0; i < 16; i++)
                {
                    vlc.Count(favorite);
                }

                vlc.Adapt();
            }
        }
    }
}
