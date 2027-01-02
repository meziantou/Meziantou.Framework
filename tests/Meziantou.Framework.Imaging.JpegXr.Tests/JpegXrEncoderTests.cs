using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

#pragma warning disable CA5394 // The samples must be the same each time the tests run

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// The JPEG XR encoder: the lossless output of every type of pixels, the error of the lossy one, the structure of the file,
/// the metadata and what the format cannot store. The interop tests read the same kinds of files with jxrlib.
/// </summary>
public sealed class JpegXrEncoderTests
{
    private static readonly Size[] Sizes = [new(1, 1), new(3, 2), new(16, 16), new(17, 33), new(67, 50), new(130, 75)];

    private static byte[] Encode(Image image, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    private static byte[] GetPixels(Image image)
    {
        var pixels = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(image.PixelFormat)];
        image.Frames[0].CopyPixelBytesTo(pixels);
        return pixels;
    }

    /// <summary>A wave with some noise, or noise alone: both the coefficients that are coded and the ones that are stored as they are vary.</summary>
    private static byte[] CreateSamples(PixelFormat format, Size size, int seed)
    {
        var random = new Random(seed);
        var count = PixelFormats.GetComponentCount(format);
        var componentSize = PixelFormats.GetBytesPerPixel(format) / count;
        var result = new byte[size.Width * size.Height * count * componentSize];
        for (var i = 0; i < result.Length; i += componentSize)
        {
            var (x, y, c) = (i / (count * componentSize) % size.Width, i / (count * componentSize) / size.Width, i / componentSize % count);
            var value = seed % 3 == 0 ? random.NextDouble() : Math.Clamp(0.5 + (0.45 * Math.Sin((x * 0.13 * (c + 1)) + (y * 0.07))) + (random.NextDouble() * 0.05 * (seed % 3)), 0, 1);
            var destination = result.AsSpan(i);
            if (componentSize == 1)
            {
                destination[0] = (byte)(value * 255.99);
            }
            else if (componentSize == 4)
            {
                BinaryPrimitives.WriteSingleLittleEndian(destination, (float)((value - 0.1) * 4));
            }
            else if (PixelFormats.IsFloatingPoint(format))
            {
                BinaryPrimitives.WriteHalfLittleEndian(destination, (Half)(((value - 0.2) * 8) + 0.0001));
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)(value * 65535.9));
            }
        }

        return result;
    }

    private static void AssertLossless<TPixel>(JpegXrEncoder encoder)
        where TPixel : unmanaged
    {
        for (var i = 0; i < Sizes.Length; i++)
        {
            using var image = new Image<TPixel>(Sizes[i].Width, Sizes[i].Height);
            var samples = CreateSamples(image.PixelFormat, image.Size, i);
            image.Frames[0].ProcessPixelRows(accessor =>
            {
                for (var y = 0; y < accessor.Height; y++)
                {
                    var row = unsafe(MemoryMarshal.AsBytes(accessor.GetRowSpan(y)));
                    samples.AsSpan(y * row.Length, row.Length).CopyTo(row);
                }
            });
            using var decoded = Image.Load<TPixel>(Encode(image, encoder));
            Assert.Equal(samples, GetPixels(decoded));
        }
    }

    [Theory]
    [InlineData(JpegXrOverlap.Auto, 0, 0)]
    [InlineData(JpegXrOverlap.None, 32, 16)]
    [InlineData(JpegXrOverlap.OneLevel, 0, 0)]
    [InlineData(JpegXrOverlap.TwoLevels, 0, 0)]
    [InlineData(JpegXrOverlap.TwoLevels, 16, 48)]
    public void LosslessOutputKeepsEveryBit(JpegXrOverlap overlap, int tileWidth, int tileHeight)
    {
        var encoder = new JpegXrEncoder { Overlap = overlap, TileWidth = tileWidth, TileHeight = tileHeight };
        AssertLossless<Gray8>(encoder);
        AssertLossless<Gray16>(encoder);
        AssertLossless<GrayHalf>(encoder);
        AssertLossless<Rgb24>(encoder);
        AssertLossless<Rgba32>(encoder);
        AssertLossless<Bgra32>(encoder);
        AssertLossless<Rgb48>(encoder);
        AssertLossless<Rgba64>(encoder);
        AssertLossless<RgbaHalf>(encoder);
        AssertLossless<Cmyk32>(encoder);
        AssertLossless<Cmyk64>(encoder);
    }

    [Theory]
    [InlineData(JpegXrChromaSubsampling.Ratio444)]
    [InlineData(JpegXrChromaSubsampling.Ratio422)]
    [InlineData(JpegXrChromaSubsampling.Ratio420)]
    public void LossyOutputIsCloseToTheSource(JpegXrChromaSubsampling subsampling)
    {
        using var image = new Image<Rgba32>(150, 90);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                image.Frames[0][x, y] = new Rgba32((byte)(x + 50), (byte)(y * 2), (byte)(200 - x), (byte)(x * y));
            }
        }

        foreach (var overlap in new[] { JpegXrOverlap.None, JpegXrOverlap.OneLevel, JpegXrOverlap.TwoLevels })
        {
            long previousLength = 0;
            double previousPsnr = 0;
            foreach (var quality in new[] { 1, 50, 90, 100 })
            {
                var data = Encode(image, new JpegXrEncoder { Compression = JpegXrCompression.Lossy, Quality = quality, ChromaSubsampling = subsampling, Overlap = overlap, TileWidth = 64 });
                using var decoded = Image.Load<Rgba32>(data);
                var psnr = ImageSimilarity.ComputePsnr(image.Frames[0], decoded.Frames[0], XunitCancellationToken);
                Assert.True(data.Length > previousLength && psnr > previousPsnr, $"{overlap} {quality}: {data.Length} bytes, {psnr} dB, after {previousLength} bytes, {previousPsnr} dB");
                (previousLength, previousPsnr) = (data.Length, psnr);

                // The opacity is never quantized
                for (var y = 0; y < image.Height; y++)
                {
                    for (var x = 0; x < image.Width; x++)
                    {
                        Assert.Equal((byte)(x * y), decoded.Frames[0][x, y].A);
                    }
                }
            }

            Assert.True(previousPsnr > 48, $"{overlap}: {previousPsnr} dB");
        }
    }

    [Fact]
    public void FloatingPointSamplesAreLossyOrHalves()
    {
        using var image = new Image<RgbaFloat>(20, 20, new RgbaFloat(0.25f, 1.5f, 40f, 0.5f));
        image.Metadata.TransferFunction = ColorTransferFunction.Linear;
        Assert.Equal(ImageFormat.JpegXr, Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegXrEncoder())).Format);
        using (var decoded = Assert.IsType<Image<RgbaFloat>>(Image.Load(Encode(image, new JpegXrEncoder { Compression = JpegXrCompression.Lossy }))))
        {
            Assert.Equal(ColorTransferFunction.Linear, decoded.Metadata.TransferFunction);
            var pixel = decoded.Frames[0][7, 9];
            Assert.Equal(0.25, pixel.R, 0.01);
            Assert.Equal(1.5, pixel.G, 0.03);
            Assert.Equal(40, pixel.B, 1.0);
            Assert.Equal(0.5f, pixel.A);
        }

        // A sample that is not a number would change its neighbors
        foreach (var value in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            image.Frames[0][19, 19] = new RgbaFloat(0, value, 0, 1);
            Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegXrEncoder { Compression = JpegXrCompression.Lossy }));
        }

        // Without loss, a half-precision sample is any one of its bit patterns, but there is a single zero
        using var halves = new Image<GrayHalf>(4, 1);
        Half[] samples = [Half.NaN, Half.NegativeInfinity, Half.Epsilon, Half.NegativeZero];
        for (var x = 0; x < samples.Length; x++)
        {
            halves.Frames[0][x, 0] = new GrayHalf(samples[x]);
        }

        using var decodedHalves = Assert.IsType<Image<GrayHalf>>(Image.Load(Encode(halves, new JpegXrEncoder())));
        Assert.Equal([.. samples[..3].Select(BitConverter.HalfToUInt16Bits), (ushort)0], Enumerable.Range(0, 4).Select(x => BitConverter.HalfToUInt16Bits(decodedHalves.Frames[0][x, 0].Value)));
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(halves, new JpegXrEncoder { Compression = JpegXrCompression.Lossy }));
    }

    [Theory]
    [InlineData(1f, 13, 4)]
    [InlineData(-2.5f, 13, 4)]
    [InlineData(0f, 13, 4)]
    [InlineData(0.0625f, 13, 4)]
    [InlineData(1000f, 10, 15)]
    public void SinglePrecisionNumbersWithAShortMantissaAreExact(float value, int mantissaLength, int exponentBias)
        => Assert.Equal(BitConverter.SingleToInt32Bits(value), (int)JpegXrRowReader.GetSingleBits(JpegXrSampleReader.GetNumber(value, mantissaLength, exponentBias), mantissaLength, exponentBias, isExact: true));

    [Theory]
    [InlineData(float.MaxValue)]
    [InlineData(float.MinValue)]
    [InlineData(3.4e38f)]
    public void TheLargestSinglePrecisionNumbersAreNotRoundedToInfinity(float value)
    {
        var number = JpegXrSampleReader.GetNumber(value, 13, 4);
        var decoded = BitConverter.Int32BitsToSingle(JpegXrRowReader.GetSingleBits(number, 13, 4, isExact: true));
        Assert.True(float.IsFinite(decoded) && Math.Abs((decoded / value) - 1) < 0.001f, $"{decoded}");

        // The error of a lossy sample can go further
        Assert.Equal(MathF.CopySign(float.MaxValue, value), BitConverter.Int32BitsToSingle(JpegXrRowReader.GetSingleBits(number * 2, 13, 4, isExact: false)));
        Assert.Equal(MathF.CopySign(float.PositiveInfinity, value), BitConverter.Int32BitsToSingle(JpegXrRowReader.GetSingleBits(number * 2, 13, 4, isExact: true)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    [InlineData(90)]
    [InlineData(100)]
    public void LossyHighlightsStayFinite(int quality)
    {
        // The largest number next to a dark color: the quantization gives samples above it
        using var halves = new Image<RgbaHalf>(64, 64, new RgbaHalf((Half)0.1f, (Half)0.2f, (Half)0.3f, (Half)1f));
        using var singles = new Image<RgbaFloat>(64, 64, new RgbaFloat(0.1f, 0.2f, 0.3f, 1f));
        using var gray = new Image<GrayHalf>(64, 64, new GrayHalf((Half)0.1f));
        for (var y = 0; y < 64; y++)
        {
            for (var x = 29; x < 64; x++)
            {
                halves.Frames[0][x, y] = new RgbaHalf(Half.MaxValue, Half.MinValue, Half.MaxValue, Half.MaxValue);
                singles.Frames[0][x, y] = new RgbaFloat(float.MaxValue, float.MinValue, float.MaxValue, float.MaxValue);
                gray.Frames[0][x, y] = new GrayHalf(Half.MaxValue);
            }
        }

        var encoder = new JpegXrEncoder { Compression = JpegXrCompression.Lossy, Quality = quality };
        using var decodedHalves = Assert.IsType<Image<RgbaHalf>>(Image.Load(Encode(halves, encoder)));
        using var decodedSingles = Assert.IsType<Image<RgbaFloat>>(Image.Load(Encode(singles, encoder)));
        using var decodedGray = Assert.IsType<Image<GrayHalf>>(Image.Load(Encode(gray, encoder)));
        for (var y = 0; y < 64; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                var half = decodedHalves.Frames[0][x, y];
                var single = decodedSingles.Frames[0][x, y];
                Assert.True(Half.IsFinite(half.R) && Half.IsFinite(half.G) && Half.IsFinite(half.B) && Half.IsFinite(decodedGray.Frames[0][x, y].Value), $"({x}, {y}): {half}");
                Assert.True(float.IsFinite(single.R) && float.IsFinite(single.G) && float.IsFinite(single.B) && float.IsFinite(single.A), $"({x}, {y}): {single}");
                Assert.Equal(x < 29 ? (Half)1f : Half.MaxValue, half.A);
            }
        }
    }

    [Fact]
    public void GrayPixelsWithAlphaAreStoredAsRgba()
    {
        using var image = new Image<La32>(5, 4, new La32(1000, 2000));
        using var decoded = Assert.IsType<Image<Rgba64>>(Image.Load(Encode(image, new JpegXrEncoder())));
        Assert.Equal(new Rgba64(1000, 1000, 1000, 2000), decoded.Frames[0][4, 3]);
    }

    [Fact]
    public void TheContainerDescribesTheImage()
    {
        using var image = new Image<Gray8>(20, 10, new Gray8(128));
        image.Metadata.Resolution = new ImageResolution(300, 72.5);
        var data = Encode(image, new JpegXrEncoder { TileWidth = 16 });

        // The header, then the directory, whose tags are sorted
        Assert.Equal("4949BC0108000000", Convert.ToHexString(data.AsSpan(0, 8)));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
        var entries = Enumerable.Range(0, count).Select(i => data.AsSpan(10 + (i * 12), 12).ToArray()).ToDictionary(entry => BinaryPrimitives.ReadUInt16LittleEndian(entry), entry => BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(8)));
        Assert.Equal([0xBC01, 0xBC02, 0xBC80, 0xBC81, 0xBC82, 0xBC83, 0xBCC0, 0xBCC1], entries.Keys.Select(tag => (int)tag));
        Assert.Equal("24C3DD6F034EFE4BB1853D77768DC908", Convert.ToHexString(data.AsSpan((int)entries[0xBC01], 16)));
        Assert.Equal((0u, 20u, 10u), (entries[0xBC02], entries[0xBC80], entries[0xBC81]));
        Assert.Equal((300f, 72.5f), (BitConverter.UInt32BitsToSingle(entries[0xBC82]), BitConverter.UInt32BitsToSingle(entries[0xBC83])));
        Assert.Equal((uint)data.Length, entries[0xBCC0] + entries[0xBCC1]);

        // WMPHOTO, version 1.1 with tiles and an index table, short sizes, gray samples of 8 bits, 20x10 pixels, 2 tiles of one
        // macroblock; then the plane header without loss, and the two offsets
        Assert.Equal("574D50484F544F00" + "11" + "84" + "C0" + "01" + "0013" + "0009" + "001000" + "01", Convert.ToHexString(data.AsSpan((int)entries[0xBCC0], 20)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MetadataIsStored(bool isBigEndian)
    {
        var exif = new TiffBuilder(isBigEndian)
            .Ifd0(TiffBuilder.Ascii(0x010F, "Maker"), TiffBuilder.Ascii(0x0110, "A long model name"), TiffBuilder.Short(0x0112, 6))
            .ExifIfd(TiffBuilder.Rational(0x829A, 1, 250), TiffBuilder.Short(0x8827, 400))
            .Build();
        using var image = new Image<Rgb24>(30, 20, new Rgb24(10, 20, 30));
        image.Metadata.Orientation = ExifOrientation.RightTop;
        image.Metadata.Resolution = new ImageResolution(96, 120);
        image.Metadata.IccProfile = IccProfile.Srgb;
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(exif));
        image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray()));
        var data = Encode(image, new JpegXrEncoder());
        using var decoded = Image.Load(data);
        Assert.Equal(new Size(30, 20), decoded.Size);
        Assert.Equal(ExifOrientation.RightTop, decoded.Metadata.Orientation);
        Assert.Equal(new ImageResolution(96, 120), decoded.Metadata.Resolution);
        Assert.Equal(image.Metadata.IccProfile.Data.ToArray(), decoded.Metadata.IccProfile!.Data.ToArray());
        Assert.Equal(image.Metadata.XmpProfile.Data.ToArray(), decoded.Metadata.XmpProfile!.Data.ToArray());

        // The directories of the file are little-endian, whatever the order of the source is
        var profile = decoded.Metadata.ExifProfile!.Data.ToArray();
        Assert.True(ExifTiff.ExifStructure.TryParse(profile, out var structure, out _));
        Assert.Equal("Maker\0", Encoding.ASCII.GetString(GetValue(structure.Ifd0, 0x010F)));
        Assert.Equal("A long model name\0", Encoding.ASCII.GetString(GetValue(structure.Ifd0, 0x0110)));
        Assert.Equal(structure.BigEndian ? "00000001000000FA" : "01000000FA000000", Convert.ToHexString(GetValue(structure.ExifIfd, 0x829A)));
        Assert.Equal(structure.BigEndian ? "0190" : "9001", Convert.ToHexString(GetValue(structure.ExifIfd, 0x8827)));

        // What is stored a second time is the same
        Assert.Equal(data, Encode(decoded, new JpegXrEncoder()));

        byte[] GetValue(ExifTiff.IfdInfo? directory, ushort tag)
        {
            var entry = Assert.Single(directory!.Entries, entry => entry.Tag == tag);
            return profile.AsSpan(entry.ValueOffset, (int)entry.ValueByteCount).ToArray();
        }
    }

    [Fact]
    public void TheResolutionOfTheExifDataIsUsedWithoutAnotherOne()
    {
        // The file has one resolution: the EXIF data of the decoded image has none
        using var image = new Image<Gray8>(3, 2);
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Ascii(0x010F, "M"), TiffBuilder.Rational(0x011A, 72, 1), TiffBuilder.Rational(0x011B, 144, 1), TiffBuilder.Short(0x0128, 2)).Build()));
        foreach (var (resolution, expected) in new[] { (null, new ImageResolution(72, 144)), (new ImageResolution(300, 150), new ImageResolution(300, 150)) })
        {
            image.Metadata.Resolution = resolution;
            using var decoded = Image.Load(Encode(image, new JpegXrEncoder()));
            Assert.Equal(expected, decoded.Metadata.Resolution);
            Assert.Null(ExifTiff.ReadResolution(decoded.Metadata.ExifProfile!.Data.Span));
        }
    }

    [Fact]
    public void EveryDescriptiveTagOfTheExifDataIsStored()
    {
        // T.832 table A.4 (document name, page name and number, artist, computer), then tags of EXIF and of applications
        // (transfer function, rating, copyright, title of Windows)
        ushort[] tags = [0x010D, 0x010E, 0x010F, 0x0110, 0x011D, 0x0129, 0x012D, 0x0131, 0x0132, 0x013B, 0x013C, 0x4746, 0x8298, 0x9C9B];
        using var image = new Image<Gray8>(3, 2);

        // The layout of the image that the data comes from: its width, its compression and the position of its chroma
        TiffEntry[] layout = [TiffBuilder.Long(0x0100, 3), TiffBuilder.Short(0x0103, 6), TiffBuilder.Short(0x0213, 1)];
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(new TiffBuilder(bigEndian: true).Ifd0([.. layout, .. tags.Select(tag => TiffBuilder.Ascii(tag, $"Value {tag}"))]).Build()));
        using var decoded = Image.Load(Encode(image, new JpegXrEncoder()));
        var data = decoded.Metadata.ExifProfile!.Data.ToArray();
        Assert.True(ExifTiff.ExifStructure.TryParse(data, out var structure, out _));
        Assert.Equal(tags.Append(ExifTiff.ExifIfdPointerTag).Order(), structure.Ifd0.Entries.Select(entry => entry.Tag));
        foreach (var entry in structure.Ifd0.Entries.Where(entry => entry.Tag != ExifTiff.ExifIfdPointerTag))
        {
            Assert.Equal($"Value {entry.Tag}\0", Encoding.ASCII.GetString(data.AsSpan(entry.ValueOffset, (int)entry.ValueByteCount)));
        }
    }

    [Fact]
    public void ReservedTagsOfTheExifDataFollowTheMetadataPolicy()
    {
        using var image = new Image<Gray8>(3, 2);
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(new TiffBuilder(bigEndian: false).Ifd0(TiffBuilder.Ascii(0x013B, "Artist"), TiffBuilder.Short(0x5110, 1)).Build()));
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new JpegXrEncoder()));
        using var decoded = Image.Load(Encode(image, new JpegXrEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported }));
        Assert.True(ExifTiff.ExifStructure.TryParse(decoded.Metadata.ExifProfile!.Data.Span, out var structure, out _));
        Assert.Equal([0x013B, 0x8769], structure.Ifd0.Entries.Select(entry => (int)entry.Tag));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(200, false)]
    public void ExifValuesThatShareTheirBytesAreNotCopiedWithoutLimit(int count, bool isStored)
    {
        // A directory whose entries all locate the same value
        const int ValueLength = 4000;
        var exif = new byte[8 + 2 + (count * 12) + 4 + ValueLength];
        "II*\0"u8.CopyTo(exif);
        exif[4] = 8;
        BinaryPrimitives.WriteUInt16LittleEndian(exif.AsSpan(8), (ushort)count);
        for (var i = 0; i < count; i++)
        {
            var entry = exif.AsSpan(10 + (i * 12));
            BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)(0x9C00 + i));
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], 7);
            BinaryPrimitives.WriteInt32LittleEndian(entry[4..], ValueLength);
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], exif.Length - ValueLength);
        }

        using var image = new Image<Gray8>(3, 2);
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob(exif));
        if (isStored)
        {
            using var decoded = Image.Load(Encode(image, new JpegXrEncoder()));
            Assert.NotNull(decoded.Metadata.ExifProfile);
        }
        else
        {
            Assert.Throws<InvalidImageContentException>(() => Encode(image, new JpegXrEncoder()));
        }
    }

    [Fact]
    public void EveryOrientationIsStored()
    {
        foreach (var orientation in Enum.GetValues<ExifOrientation>())
        {
            using var image = new Image<Gray8>(3, 2);
            image.Metadata.Orientation = orientation;
            Assert.Equal(orientation, Image.Identify(Encode(image, new JpegXrEncoder())).Metadata.Orientation);
        }
    }

    [Fact]
    public void TheNumberOfTilesIsLimited()
    {
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 100_000 } };
        using var image = new Image<Gray8>((4096 * 16) + 1, 1, configuration);
        Assert.Throws<ArgumentException>(() => Encode(image, new JpegXrEncoder { TileWidth = 16 }));
        using var decoded = Image.Load(Encode(image, new JpegXrEncoder { TileWidth = 32 }), new ImageDecodeOptions { Configuration = configuration });
        Assert.Equal(image.Size, decoded.Size);
    }

    [Fact]
    public void NarrowImagesWithSubsampledChromaHaveOneLevelOfOverlap()
    {
        foreach (var (width, overlap) in new[] { (16, 1), (17, 2) })
        {
            using var image = new Image<Rgb24>(width, 40, new Rgb24(200, 100, 50));
            var data = Encode(image, new JpegXrEncoder { Compression = JpegXrCompression.Lossy, ChromaSubsampling = JpegXrChromaSubsampling.Ratio420, Overlap = JpegXrOverlap.TwoLevels });
            var codestream = data.AsSpan().IndexOf("WMPHOTO"u8);
            Assert.Equal(overlap, (data[codestream + 9] & 3));
            using var decoded = Image.Load<Rgb24>(data);
            Assert.True(ImageSimilarity.ComputePsnr(image.Frames[0], decoded.Frames[0], XunitCancellationToken) > 40);
        }
    }
}
