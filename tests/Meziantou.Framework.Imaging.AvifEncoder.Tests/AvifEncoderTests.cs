using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Heif;
using Meziantou.Framework.Imaging.TestHarness.Streams;
using static Meziantou.Framework.Imaging.Tests.HeifEncoderTestImages;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// AVIF encoding through the public save API. The structure of the output is validated with the independent harness reader
/// (<see cref="ReferenceHeif"/>: boxes, items, properties). The harness has no AV1 decoder: the samples are read back with
/// the decoder of the library, which the conformance vectors pin to the reference decoders byte for byte, and the reference
/// decoders themselves decode the output of the encoder in the interoperability tests.
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
public sealed class AvifEncoderTests
{
    [Fact]
    public void SettingsHaveDocumentedDefaultsAndRanges()
    {
        var encoder = new AvifEncoder();
        Assert.Equal(ImageFormat.Avif, encoder.Format);
        Assert.Equal(AvifCompression.Lossless, encoder.Compression);
        Assert.Equal(75, encoder.Quality);
        Assert.Equal(5, encoder.Effort);
        Assert.Equal(AvifChromaSubsampling.Auto, encoder.ChromaSubsampling);
        Assert.Null(encoder.BitDepth);
        Assert.False(encoder.AllowBitDepthReduction);
        Assert.False(encoder.ClearTransparentColors);
        Assert.Null(encoder.CleanAperture);
        Assert.False(encoder.PremultiplyAlpha);
        Assert.Null(encoder.GridTileSize);
        Assert.False(encoder.AutoTiling);
        Assert.Equal(0, encoder.KeyFrameInterval);
        Assert.Equal(FrameDurationRounding.RequireExact, encoder.DurationRounding);
        Assert.Equal(MetadataHandling.Strict, encoder.MetadataHandling);

        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { Compression = (AvifCompression)2 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { Quality = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { Quality = 101 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { Effort = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { Effort = 10 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { ChromaSubsampling = (AvifChromaSubsampling)4 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { BitDepth = 9 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { BitDepth = 16 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { KeyFrameInterval = -1 });
        Assert.Equal(12, new AvifEncoder { KeyFrameInterval = 12 }.KeyFrameInterval);
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { CleanAperture = new Rectangle(0, 0, 0, 1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { CleanAperture = new Rectangle(0, 0, 1, 0) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { CleanAperture = new Rectangle(-1, 0, 1, 1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { CleanAperture = new Rectangle(0, -1, 1, 1) });
        Assert.Equal(new Rectangle(1, 2, 3, 4), new AvifEncoder { CleanAperture = new Rectangle(1, 2, 3, 4) }.CleanAperture);
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { GridTileSize = new Size(63, 64) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { GridTileSize = new Size(64, 63) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { GridTileSize = new Size(65537, 64) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { GridTileSize = new Size(64, 65537) });
        Assert.Equal(new Size(64, 65536), new AvifEncoder { GridTileSize = new Size(64, 65536) }.GridTileSize);
        foreach (var bitDepth in new int?[] { null, 8, 10, 12 })
        {
            Assert.Equal(bitDepth, new AvifEncoder { BitDepth = bitDepth }.BitDepth);
        }
    }

    [Theory]
    [InlineData("image.avif")]
    [InlineData("IMAGE.AVIF")]
    [InlineData("image.avifs")]
    public void PathSavesInferAvifFromTheExtension(string name)
    {
        var directory = FullPath.FromFileSystemInfo(Directory.CreateTempSubdirectory("meziantou-avif-"));
        try
        {
            using var image = CreateImage(5, 3, seed: 1, transparent: false);
            var path = directory / name;
            image.Save(path);
            var reader = ReferenceHeif.Parse(File.ReadAllBytes(path));
            Assert.Equal("avif", reader.MajorBrand);
            Assert.Equal(ImageFormat.Avif, Image.Identify(path).Format);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(7, 5)]
    [InlineData(64, 64)]
    [InlineData(70, 33)]
    public void LosslessOutputPreservesEverySampleOfAnOpaqueImage(int width, int height)
    {
        using var image = CreateImage(width, height, seed: width + height, transparent: false);
        var data = Encode(image, new AvifEncoder());
        var reader = ReferenceHeif.Parse(data);

        // The structure: one AV1 item of the High profile, 8-bit 4:4:4 with the identity matrix in full range
        Assert.Equal("avif", reader.MajorBrand);
        Assert.Contains("mif1", reader.CompatibleBrands);
        Assert.Contains("miaf", reader.CompatibleBrands);
        Assert.Contains("MA1A", reader.CompatibleBrands);
        Assert.False(reader.IsSequence);
        var item = reader.PrimaryItem;
        Assert.NotNull(item);
        Assert.Equal("av01", item.Type);
        Assert.Equal((width, height), item.Size);
        Assert.Equal([8, 8, 8], item.PixelInformation);
        Assert.Equal(new ReferenceHeif.Av1Configuration(SequenceProfile: 1, Av1Levels.GetLevelIndex(width, height), BitDepth: 8, IsMonochrome: false, SubsamplingX: 0, SubsamplingY: 0, ChromaSamplePosition: 0), item.Configuration);
        Assert.Equal(new ReferenceHeif.ColorDescription(2, 2, 0, FullRange: true), item.Nclx);
        Assert.Null(item.IccProfile);
        Assert.Null(reader.AlphaItem);
        Assert.Single(reader.Items);
        Assert.Empty(item.Transforms);
        Assert.True(item.Associations.Single(association => association.Property.Type is "av1C").IsEssential);
        Assert.Equal(["ftyp", "meta", "mdat"], reader.TopLevelBoxes.Select(box => box.Type));

        // The item is the end of the file
        var (offset, length) = Assert.Single(item.Extents);
        Assert.Equal(data.Length, offset + length);

        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(GetBytes(image), GetBytes(decoded));
        Assert.Equal(new CicpColorDescription(2, 2, 0, fullRange: true), decoded.Metadata.Cicp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AlphaIsALosslessAuxiliaryImageThatKeepsHiddenColorsUnlessClearingIsRequested(bool clear)
    {
        using var image = CreateImage(19, 11, seed: 2, transparent: true);
        var source = GetBytes(image);
        var data = Encode(image, new AvifEncoder { ClearTransparentColors = clear });
        var reader = ReferenceHeif.Parse(data);
        var color = reader.PrimaryItem;
        var alpha = reader.AlphaItem;
        Assert.NotNull(color);
        Assert.NotNull(alpha);
        Assert.Equal("av01", alpha.Type);
        Assert.Equal(ReferenceHeif.AlphaAuxiliaryType, alpha.AuxiliaryType);
        Assert.Equal((19, 11), alpha.Size);
        Assert.Equal([8], alpha.PixelInformation);
        Assert.True(alpha.Configuration!.IsMonochrome);
        Assert.Equal(8, alpha.Configuration.BitDepth);
        Assert.HasCount(2, reader.Items);
        var reference = Assert.Single(reader.ItemReferences);
        Assert.Equal(("auxl", alpha.Id, color.Id), (reference.Type, reference.FromItemId, Assert.Single(reference.ToItemIds)));

        // The alpha plane precedes the color image, and both are in the media data
        Assert.True(Assert.Single(alpha.Extents).Offset < Assert.Single(color.Extents).Offset);

        using var decoded = Image.Load<Rgba32>(data);
        var actual = GetBytes(decoded);
        for (var i = 0; i < source.Length; i += 4)
        {
            var expected = source.AsSpan(i, 4).ToArray();
            if (clear && expected[3] is 0)
                expected = [0, 0, 0, 0];

            Assert.Equal(expected, actual.AsSpan(i, 4).ToArray());
        }
    }

    [Fact]
    public void AnOpaqueImageOfAPixelFormatWithAlphaHasNoAlphaItem()
    {
        using var image = CreateImage(9, 9, seed: 3, transparent: false);
        var reader = ReferenceHeif.Parse(Encode(image, new AvifEncoder()));
        Assert.Null(reader.AlphaItem);
        Assert.Single(reader.Items);
    }

    [Fact]
    public void GrayPixelsAreAMonochromeImage()
    {
        var pixels = new Gray8[13 * 6];
        var random = new Random(4);
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Gray8((byte)random.Next(256));
        }

        using var image = Image.ImportPixelData<Gray8>(pixels, 13, 6);
        var data = Encode(image, new AvifEncoder());
        var item = ReferenceHeif.Parse(data).PrimaryItem;
        Assert.NotNull(item);
        Assert.Equal([8], item.PixelInformation);
        Assert.True(item.Configuration!.IsMonochrome);
        Assert.Equal(0, item.Configuration.SequenceProfile);
        Assert.Contains("MA1B", ReferenceHeif.Parse(data).CompatibleBrands);

        using var decoded = Image.Load(data);
        Assert.Equal(PixelFormat.Gray8, decoded.PixelFormat);
        var actual = new byte[pixels.Length];
        decoded.Frames[0].CopyPixelBytesTo(actual);
        Assert.Equal(pixels.Select(pixel => pixel.Value), actual);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(12)]
    public void SixteenBitPixelsNeedABitDepthAndKeepTheSamplesOfThatDepth(int bitDepth)
    {
        // Samples of the bit depth scaled to 16 bits, as the decoder produces them: they are coded back exactly
        var max = (1 << bitDepth) - 1;
        var random = new Random(bitDepth);
        var pixels = new Rgba64[11 * 7];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Rgba64(Scale(random.Next(max + 1)), Scale(random.Next(max + 1)), Scale(random.Next(max + 1)), Scale(i % 3 is 0 ? random.Next(max + 1) : max));
        }

        using var image = Image.ImportPixelData<Rgba64>(pixels, 11, 7);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new AvifEncoder()));
        Assert.Equal((ImageFormat.Avif, "Bit depth reduction"), (exception.Format, exception.Feature));

        var data = Encode(image, new AvifEncoder { BitDepth = bitDepth });
        var reader = ReferenceHeif.Parse(data);
        Assert.Equal(bitDepth, reader.PrimaryItem!.Configuration!.BitDepth);
        Assert.Equal(bitDepth, reader.AlphaItem!.Configuration!.BitDepth);
        Assert.Equal(bitDepth is 12 ? 2 : 1, reader.PrimaryItem.Configuration.SequenceProfile);
        using var decoded = Image.Load<Rgba64>(data);
        var actual = new Rgba64[pixels.Length];
        decoded.Frames[0].CopyPixelDataTo(actual);
        Assert.Equal(pixels, actual);

        // Without a bit depth, the consent to reduce the samples selects 12 bits
        var reduced = ReferenceHeif.Parse(Encode(image, new AvifEncoder { AllowBitDepthReduction = true }));
        Assert.Equal(12, reduced.PrimaryItem!.Configuration!.BitDepth);

        ushort Scale(int value) => (ushort)(((value * 65535L) + (max / 2)) / max);
    }

    [Fact]
    public void EightBitPixelsCanBeWrittenWithMoreBitsWithoutLoss()
    {
        using var image = CreateImage(8, 5, seed: 6, transparent: true);
        var data = Encode(image, new AvifEncoder { BitDepth = 10 });
        Assert.Equal(10, ReferenceHeif.Parse(data).PrimaryItem!.Configuration!.BitDepth);
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(GetBytes(image), GetBytes(decoded));
    }

    /// <summary>
    /// A decoder interpolates subsampled chroma (3/4 of the nearest sample and 1/4 of the next one), and the conversion
    /// stores the mean of the pixels of a sample: the filter of the effort 9 finds the samples that were interpolated.
    /// </summary>
    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(2, 3, true)]
    [InlineData(5, 1, false)]
    [InlineData(9, 8, true)]
    [InlineData(40, 33, true)]
    [InlineData(33, 20, false)]
    public void TheInverseOfTheSmoothingOfTheDecodersGivesTheChromaBack(int width, int height, bool filtersRows)
    {
        const int Range = 1 << 16;
        var random = new Random(width + height);
        var expected = new int[width * height];
        foreach (ref var sample in expected.AsSpan())
        {
            sample = random.Next(-Range / 2, Range / 2);
        }

        var samples = new int[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // The mean of the interpolated pixels of the sample: 1/8, 6/8 and 1/8 in each subsampled direction
                double sum = 0;
                for (var i = -1; i <= 1; i++)
                {
                    for (var j = -1; j <= 1; j++)
                    {
                        var weight = (j is 0 ? 0.75 : 0.125) * (filtersRows ? (i is 0 ? 0.75 : 0.125) : (i is 0 ? 1 : 0));
                        sum += weight * expected[(Math.Clamp(y + i, 0, height - 1) * width) + Math.Clamp(x + j, 0, width - 1)];
                    }
                }

                samples[(y * width) + x] = (int)Math.Round(sum, MidpointRounding.AwayFromZero);
            }
        }

        AvifColorRefiner.InvertSmoothing(samples, width, height, filtersRows, new int[AvifColorRefiner.GetRowBufferLength(width)]);

        // The terms that the filter leaves out are 1/4000 of the range of the samples in each direction
        for (var i = 0; i < samples.Length; i++)
        {
            Assert.InRange(samples[i], expected[i] - (Range / 1000), expected[i] + (Range / 1000));
        }
    }

    /// <summary>
    /// An image whose chroma was already subsampled, like the one of a JPEG file: the effort 9 finds its planes again, even
    /// where the conversion to RGB limited the saturated colors, so that coding the image again loses little.
    /// </summary>
    [Theory]
    [InlineData(64, 48, AvifChromaSubsampling.Ratio420, 8, 6, true, null)]
    [InlineData(61, 47, AvifChromaSubsampling.Ratio420, 8, 1, false, null)]
    [InlineData(61, 47, AvifChromaSubsampling.Ratio422, 10, 9, false, null)]
    [InlineData(64, 48, AvifChromaSubsampling.Ratio420, 12, 8, true, null)]
    [InlineData(150, 100, AvifChromaSubsampling.Ratio420, 8, 6, true, 80)]
    public void TheHighestEffortKeepsTheColorsOfAnImageWhoseChromaWasSubsampled(int width, int height, AvifChromaSubsampling subsampling, int bitDepth, int matrix, bool fullRange, int? tileSize)
    {
        // Areas of saturated colors with a few shades
        using var source = new Image<Rgba32>(width, height);
        var random = new Random(width);
        source.Metadata.Cicp = new CicpColorDescription(1, 13, (byte)matrix, fullRange);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var shade = (byte)random.Next(12);
                source.Frames[0][x, y] = (((x / 7) + (y / 5)) % 4) switch
                {
                    0 => new Rgba32(255, shade, shade, 255),
                    1 => new Rgba32(shade, (byte)(255 - shade), 0, 255),
                    2 => new Rgba32((byte)(255 - shade), 255, 255, 255),
                    _ => new Rgba32(0, shade, 255, 255),
                };
            }
        }

        using var subsampled = Encode(8, source);
        using var highEffort = Encode(8, subsampled);
        using var highestEffort = Encode(9, subsampled);
        var high = GetPsnr(subsampled, highEffort);
        var highest = GetPsnr(subsampled, highestEffort);
        TestContext.Current.TestOutputHelper?.WriteLine($"{high:F2} dB at effort 8, {highest:F2} dB at effort 9");
        Assert.True(highest > high + 6, $"{highest} dB at effort 9 and {high} dB at effort 8");

        Image<Rgba32> Encode(int effort, Image<Rgba32> image)
        {
            var encoder = new AvifEncoder { Compression = AvifCompression.Lossy, Quality = 98, Effort = effort, BitDepth = bitDepth, ChromaSubsampling = subsampling, GridTileSize = tileSize is { } size ? new Size(size, size) : null };
            using var decoded = Image.Load(AvifEncoderTests.Encode(image, encoder));
            return decoded.CloneAs<Rgba32>();
        }

        static double GetPsnr(Image<Rgba32> expected, Image<Rgba32> actual)
        {
            double error = 0;
            for (var y = 0; y < expected.Height; y++)
            {
                for (var x = 0; x < expected.Width; x++)
                {
                    var (a, b) = (expected.Frames[0][x, y], actual.Frames[0][x, y]);
                    error += Math.Pow(a.R - b.R, 2) + Math.Pow(a.G - b.G, 2) + Math.Pow(a.B - b.B, 2);
                }
            }

            return 10 * Math.Log10(255.0 * 255 * 3 * expected.Width * expected.Height / error);
        }
    }

    [Fact]
    public void TheHighestEffortDoesNotMakeColoredTextLarger()
    {
        using var image = CreateStrokes(64, 48);
        var high = Encode(image, new AvifEncoder { Compression = AvifCompression.Lossy, Quality = 75, Effort = 8 });
        var highest = Encode(image, new AvifEncoder { Compression = AvifCompression.Lossy, Quality = 75, Effort = 9 });

        // The search of an effort minimizes the sum of the error and of the size: the size alone can be a little larger
        Assert.True(highest.Length <= 1.1 * high.Length, $"{highest.Length} bytes at effort 9 and {high.Length} bytes at effort 8");
    }

    /// <summary>
    /// No samples of subsampled planes give back the colors of thin strokes of saturated colors: their blocks keep the samples
    /// of the conversion, which are smaller. The other blocks of the picture are refined.
    /// </summary>
    [Fact]
    public void TheBlocksWhoseColorsCannotBeGivenBackAreNotRefined()
    {
        // The strokes are on the left. The right part has the colors of an image whose chroma was subsampled
        const int Width = 128;
        const int Height = 48;
        using var image = CreateStrokes(Width, Height);
        for (var y = 0; y < Height; y++)
        {
            for (var x = Width / 2; x < Width; x++)
            {
                image.Frames[0][x, y] = new Rgba32((byte)(100 + (x % 8)), (byte)(120 + (y % 8)), (byte)(90 + ((x + y) % 8)), 255);
            }
        }

        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheBlocksWhoseColorsCannotBeGivenBackAreNotRefined));
        using var luma = Av1Plane.Create(scope, Width, Height, alignment: 64);
        using var u = Av1Plane.Create(scope, Width / 2, Height / 2, alignment: 64);
        using var v = Av1Plane.Create(scope, Width / 2, Height / 2, alignment: 64);
        var settings = new HeifPictureSettings(Width, Height, BitDepth: 8, Monochrome: false, SubsamplingX: 1, SubsamplingY: 1, ColorPrimaries: 1, TransferCharacteristics: 13, MatrixCoefficients: 6, FullRange: true, StillPicture: true, Lossless: false, Quality: 60, Effort: 9, KeyFrameInterval: 0, ClearTransparentColors: true);
        using var refiner = new AvifColorRefiner(scope, settings);
        var pixels = GetBytes(image);
        for (var y = 0; y < Height; y++)
        {
            refiner.SetSourceRow(y, pixels.AsSpan(y * Width * 4, Width * 4), PixelFormat.Rgba32);
        }

        // The planes have the samples of the conversion before they are refined
        var converter = new HeifRgbConverter(PixelFormat.Rgba32, bitDepth: 8, subsamplingX: 1, subsamplingY: 1, matrixCoefficients: 6, fullRange: true, clearTransparentColors: true, cositedColumns: false);
        for (var y = 0; y < Height; y += 2)
        {
            converter.ConvertRows(pixels.AsSpan(y * Width * 4, Width * 4), pixels.AsSpan((y + 1) * Width * 4, Width * 4), luma.GetRow(y), luma.GetRow(y + 1), u.GetRow(y / 2), v.GetRow(y / 2), [], [], hasSecondRow: true);
        }

        var converted = new[] { GetSamples(luma), GetSamples(u), GetSamples(v) };
        refiner.Apply(luma, u, v);
        var refined = new[] { GetSamples(luma), GetSamples(u), GetSamples(v) };
        for (var plane = 0; plane < 3; plane++)
        {
            for (var y = 0; y < converted[plane].Length; y++)
            {
                var middle = converted[plane][y].Length / 2;
                Assert.Equal(converted[plane][y][..middle], refined[plane][y][..middle]);
            }

            Assert.Contains(Enumerable.Range(0, converted[plane].Length), y => !converted[plane][y].AsSpan().SequenceEqual(refined[plane][y]));
        }

        static ushort[][] GetSamples(Av1Plane plane) => [.. Enumerable.Range(0, plane.Height).Select(y => plane.GetRow(y).ToArray())];
    }

    // Strokes of one pixel of saturated colors on white, like small colored text: one glyph per 8x8 pixels
    private static Image<Rgba32> CreateStrokes(int width, int height)
    {
        var image = new Image<Rgba32>(width, height, new Rgba32(255, 255, 255, 255));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (column, row) = (x % 8, y % 8);
                if ((column is 1 && row is <= 6) || (row is 3 && column is >= 1 and <= 6) || column == row)
                {
                    image.Frames[0][x, y] = (((x / 8) + (y / 8)) % 3) switch
                    {
                        0 => new Rgba32(230, 0, 0, 255),
                        1 => new Rgba32(0, 0, 230, 255),
                        _ => new Rgba32(0, 140, 0, 255),
                    };
                }
            }
        }

        return image;
    }

    [Theory]
    [InlineData(1, 1, 1, true)]
    [InlineData(20_000, 15_000, 1, true)]
    [InlineData(20_000, 18_000, 1, false)]
    [InlineData(20_000, 13_000, 0, true)]
    [InlineData(20_000, 15_000, 0, false)]
    [InlineData(65_536, 65_536, 0, false)]
    public void ThePicturesWhoseBuffersAreTooLargeAreNotRefined(int width, int height, int subsamplingY, bool expected)
        => Assert.Equal(expected, AvifColorRefiner.IsSupported(width, height, subsamplingY));

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(255, 255, 255)]
    [InlineData(127, 127, 127)]
    [InlineData(255, 0, 0)]
    [InlineData(0, 0, 255)]
    [InlineData(37, 201, 90)]
    public void TheRefinedSamplesOfAFlatPictureAreTheOnesOfTheConversion(byte red, byte green, byte blue)
    {
        const int Width = 23;
        const int Height = 17;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheRefinedSamplesOfAFlatPictureAreTheOnesOfTheConversion));
        using var luma = Av1Plane.Create(scope, Width, Height, alignment: 64);
        using var u = Av1Plane.Create(scope, (Width + 1) / 2, (Height + 1) / 2, alignment: 64);
        using var v = Av1Plane.Create(scope, (Width + 1) / 2, (Height + 1) / 2, alignment: 64);

        // The transparent pixels have no color: the planes are the ones of a black picture where all of them are
        foreach (var alpha in (byte[])[255, 0])
        {
            var row = new byte[4 * Width];
            for (var x = 0; x < Width; x++)
            {
                (row[4 * x], row[(4 * x) + 1], row[(4 * x) + 2], row[(4 * x) + 3]) = (red, green, blue, alpha);
            }

            var settings = new HeifPictureSettings(Width, Height, BitDepth: 8, Monochrome: false, SubsamplingX: 1, SubsamplingY: 1, ColorPrimaries: 1, TransferCharacteristics: 13, MatrixCoefficients: 6, FullRange: true, StillPicture: true, Lossless: false, Quality: 60, Effort: 9, KeyFrameInterval: 0, ClearTransparentColors: true);
            using var refiner = new AvifColorRefiner(scope, settings);
            for (var y = 0; y < Height; y++)
            {
                refiner.SetSourceRow(y, row, PixelFormat.Rgba32);
            }

            refiner.Apply(luma, u, v);
            var converter = new HeifRgbConverter(PixelFormat.Rgba32, bitDepth: 8, subsamplingX: 1, subsamplingY: 1, matrixCoefficients: 6, fullRange: true, clearTransparentColors: true, cositedColumns: false);
            var expectedLuma = new ushort[Width];
            var expectedU = new ushort[(Width + 1) / 2];
            var expectedV = new ushort[(Width + 1) / 2];
            converter.ConvertRows(row, row, expectedLuma, new ushort[Width], expectedU, expectedV, [], [], hasSecondRow: true);
            AssertPlane(expectedLuma[0], luma);
            AssertPlane(expectedU[0], u);
            AssertPlane(expectedV[0], v);
        }

        static void AssertPlane(ushort expected, Av1Plane plane)
        {
            for (var y = 0; y < plane.Height; y++)
            {
                Assert.All(plane.GetRow(y).ToArray(), sample => Assert.InRange(sample, (ushort)Math.Max(0, expected - 1), (ushort)(expected + 1)));
            }
        }
    }

    [Fact]
    public void AStillImageIsWrittenToANonSeekableStreamWithTheSameBytes()
    {
        using var image = CreateImage(33, 17, seed: 7, transparent: true);
        var seekable = Encode(image, new AvifEncoder());
        using var stream = new TestOutputStream();
        image.Save(stream, new AvifEncoder());
        Assert.Equal(seekable, stream.ToArray());
    }

    [Fact]
    public void EncodingIsDeterministic()
    {
        using var image = CreateImage(40, 23, seed: 8, transparent: true);
        Assert.Equal(Encode(image, new AvifEncoder()), Encode(image, new AvifEncoder()));
    }

    [Theory]
    [InlineData(ExifOrientation.TopLeft, 0, -1)]
    [InlineData(ExifOrientation.TopRight, 0, 1)]
    [InlineData(ExifOrientation.BottomRight, 2, -1)]
    [InlineData(ExifOrientation.BottomLeft, 0, 0)]
    [InlineData(ExifOrientation.LeftTop, 1, 0)]
    [InlineData(ExifOrientation.RightTop, 3, -1)]
    [InlineData(ExifOrientation.RightBottom, 3, 0)]
    [InlineData(ExifOrientation.LeftBottom, 1, -1)]
    public void TheOrientationIsARotationThenAMirroring(ExifOrientation orientation, int angle, int axis)
    {
        // irot rotates anti-clockwise by quarter turns; imir then exchanges the top and the bottom (0) or the left and the
        // right (1) of the rotated image (ISO/IEC 23008-12, sections 6.5.10 and 6.5.12)
        Assert.Equal((angle, axis), HeifFileWriter.GetTransformations(orientation));

        using var image = CreateImage(6, 4, seed: 9, transparent: true);
        image.Metadata.Orientation = orientation;
        var data = Encode(image, new AvifEncoder());
        var reader = ReferenceHeif.Parse(data);
        var item = reader.PrimaryItem;
        Assert.NotNull(item);
        Assert.Equal((int)orientation, item.Orientation);
        var expected = new List<string>();
        if (angle is not 0)
            expected.Add("irot");

        if (axis >= 0)
            expected.Add("imir");

        Assert.Equal(expected, item.Transforms.Select(property => property.Type));
        Assert.All(item.Associations.Where(association => association.Property.Type is "irot" or "imir"), association => Assert.True(association.IsEssential));

        // The alpha plane has the transformations of the image it belongs to
        Assert.Equal(expected, reader.AlphaItem!.Transforms.Select(property => property.Type));
        if (angle is not 0)
            Assert.Equal(angle, item.Find("irot")!.Payload.Span[0]);

        if (axis >= 0)
            Assert.Equal(axis, item.Find("imir")!.Payload.Span[0]);

        // No EXIF block is created to hold the orientation, and the pixels are not transformed
        Assert.Empty(reader.FindDescriptions(item.Id));
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(orientation, decoded.Metadata.Orientation);
        Assert.Equal(GetBytes(image), GetBytes(decoded));
    }

    [Theory]
    [InlineData(150, 100, 64, 64, 3, 2)] // the right column and the bottom row extend past the image
    [InlineData(128, 64, 64, 64, 2, 1)] // tiles that cover the image exactly
    [InlineData(65, 130, 64, 65, 2, 2)] // one column and one row of samples in the last tiles
    [InlineData(70, 200, 128, 64, 1, 4)] // a tile wider than the image: one column
    public void AnImageLargerThanATileIsAGridOfTiles(int width, int height, int tileWidth, int tileHeight, int columns, int rows)
    {
        using var image = CreateSmoothImage(width, height, transparent: true);
        var data = Encode(image, new AvifEncoder { GridTileSize = new Size(tileWidth, tileHeight), Effort = 0 });
        var reader = ReferenceHeif.Parse(data);

        // ISO/IEC 23008-12, section 6.6.2.3: the primary item is a grid, whose data are its descriptor, derived from its
        // tiles in row-major order; the tiles are hidden items of one size
        var grid = reader.PrimaryItem;
        Assert.NotNull(grid);
        Assert.Equal("grid", grid.Type);
        Assert.Equal((width, height), grid.Size);
        Assert.Equal((rows, columns, (long)width, (long)height), reader.ReadGridDescriptor(grid));
        Assert.Null(grid.Configuration);
        var tiles = reader.GetGridTiles(grid);
        Assert.HasCount(columns * rows, tiles);
        Assert.All(tiles, tile =>
        {
            Assert.Equal("av01", tile.Type);
            Assert.True(tile.IsHidden);
            Assert.Equal((tileWidth, tileHeight), tile.Size);
            Assert.NotNull(tile.Configuration);
        });
        Assert.Equal(Enumerable.Range(2, columns * rows).Select(id => (uint)id), tiles.Select(tile => tile.Id));
        Assert.False(grid.IsHidden);

        // The alpha plane is a grid of the same tiles
        var alpha = reader.AlphaItem;
        Assert.NotNull(alpha);
        Assert.Equal("grid", alpha.Type);
        Assert.Equal((rows, columns, (long)width, (long)height), reader.ReadGridDescriptor(alpha));
        var alphaTiles = reader.GetGridTiles(alpha);
        Assert.HasCount(columns * rows, alphaTiles);
        Assert.All(alphaTiles, tile => Assert.Equal((tileWidth, tileHeight), tile.Size));
        Assert.All(alphaTiles, tile => Assert.True(tile.IsHidden));

        // Lossless: every sample of the image is decoded back, and nothing of what the tiles hold past the image
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal((width, height), (decoded.Width, decoded.Height));
        Assert.Equal(GetBytes(image), GetBytes(decoded));
        var info = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.Equal((width, height), (info.Width, info.Height));
        Assert.True(info.MayHaveTransparency);
    }

    [Fact]
    public void AGridHasThePropertiesOfTheImageAndItsTilesTheOnesOfTheirData()
    {
        using var image = CreateSmoothImage(150, 100, transparent: true);
        var xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"/></x:xmpmeta>"u8.ToArray();
        image.Metadata.Orientation = ExifOrientation.RightTop;
        image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob(xmp));
        image.Metadata.Cicp = new CicpColorDescription(12, 13, 0, fullRange: true);
        image.Metadata.PixelAspectRatio = new PixelAspectRatio(4, 3);
        var aperture = new Rectangle(10, 20, 100, 70);
        var data = Encode(image, new AvifEncoder { GridTileSize = new Size(64, 64), CleanAperture = aperture, Effort = 0 });
        var reader = ReferenceHeif.Parse(data);
        var grid = reader.PrimaryItem!;
        var alpha = reader.AlphaItem!;

        // The grids describe the image: its size, its colors, its transformations, the shape of its pixels
        Assert.Equal(["ispe", "pixi", "colr", "pasp", "clap", "irot"], grid.Associations.Select(association => association.Property.Type));
        Assert.Equal(["ispe", "pixi", "auxC", "pasp", "clap", "irot"], alpha.Associations.Select(association => association.Property.Type));
        Assert.Equal(new ReferenceHeif.ColorDescription(12, 13, 0, FullRange: true), grid.Nclx);
        Assert.Equal((10, 20, 100, 70), grid.CleanAperture!.GetRectangle(150, 100));
        Assert.Equal((int)ExifOrientation.RightTop, grid.Orientation);

        // The tiles describe their coded data, which a reader must be able to decode
        foreach (var tile in reader.GetGridTiles(grid))
        {
            Assert.Equal(["ispe", "pixi", "av1C"], tile.Associations.Select(association => association.Property.Type));
            Assert.True(tile.Associations[2].IsEssential);
        }

        foreach (var tile in reader.GetGridTiles(alpha))
        {
            Assert.Equal(["ispe", "pixi", "av1C", "auxC"], tile.Associations.Select(association => association.Property.Type));
        }

        // The grids are derived from their tiles, the alpha grid belongs to the color grid, which the XMP item describes
        Assert.Equal(["dimg", "dimg", "auxl", "cdsc"], reader.ItemReferences.Select(reference => reference.Type));
        Assert.Equal((alpha.Id, grid.Id), (reader.ItemReferences[2].FromItemId, reader.ItemReferences[2].ToItemIds[0]));
        Assert.Equal(grid.Id, reader.ItemReferences[3].ToItemIds[0]);

        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal((100, 70), (decoded.Width, decoded.Height));
        Assert.Equal(ExifOrientation.RightTop, decoded.Metadata.Orientation);
        Assert.Equal(new PixelAspectRatio(4, 3), decoded.Metadata.PixelAspectRatio);
        Assert.Equal(xmp, decoded.Metadata.XmpProfile!.Data.ToArray());
        using var expected = image.Clone();
        expected.Crop(aperture, TestContext.Current.CancellationToken);
        Assert.Equal(GetBytes(expected), GetBytes(decoded));
    }

    [Fact]
    public void AGridIsOnlyWrittenForAStillImageThatIsLargerThanATile()
    {
        // An image that one tile holds is one item, whatever the setting
        using var small = CreateSmoothImage(64, 48, transparent: false);
        Assert.Equal(Encode(small, new AvifEncoder { Effort = 0 }), Encode(small, new AvifEncoder { GridTileSize = new Size(64, 64), Effort = 0 }));

        // An opaque image of a pixel format with alpha has no alpha grid
        using var opaque = CreateSmoothImage(100, 70, transparent: false);
        var reader = ReferenceHeif.Parse(Encode(opaque, new AvifEncoder { GridTileSize = new Size(64, 64), Effort = 0 }));
        Assert.Equal("grid", reader.PrimaryItem!.Type);
        Assert.Null(reader.AlphaItem);
        Assert.Equal(["dimg"], reader.ItemReferences.Select(reference => reference.Type));

        // An image sequence is not a grid
        using var frame = CreateSmoothImage(100, 70, transparent: false, phase: 3);
        opaque.AppendFrame(frame.Frames[0]);
        opaque.Frames[0].Metadata.Duration = new FrameDuration(1, 10);
        opaque.Frames[1].Metadata.Duration = new FrameDuration(1, 10);
        var sequence = ReferenceHeif.Parse(Encode(opaque, new AvifEncoder { GridTileSize = new Size(64, 64), Effort = 0 }));
        Assert.True(sequence.IsSequence);
        Assert.Equal("av01", sequence.PrimaryItem!.Type);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    [InlineData(64)]
    public void TheTilesOfAGridAreCodedByWorkersAsByOne(int workers)
    {
        // 20 tiles of 64x64, whose last column and last row extend past the image: batches of 3 tiles span two rows of 5
        // tiles, and 64 workers are more than the tiles. The file is the one of one worker, with its alpha grid
        using var transparent = CreateSmoothImage(300, 250, transparent: true);
        var lossless = new AvifEncoder { GridTileSize = new Size(64, 64), Effort = 0 };
        var expected = Encode(transparent, lossless);
        using var transparentWithWorkers = WithWorkers(transparent, workers);
        Assert.Equal(expected, Encode(transparentWithWorkers, lossless));

        // Lossy tiles of subsampled chroma, at an effort that searches more
        using var opaque = CreateSmoothImage(300, 250, transparent: false);
        var lossy = new AvifEncoder { Compression = AvifCompression.Lossy, GridTileSize = new Size(64, 64), Effort = 4 };
        using var opaqueWithWorkers = WithWorkers(opaque, workers);
        Assert.Equal(Encode(opaque, lossy), Encode(opaqueWithWorkers, lossy));

        // Every sample of the image is decoded back
        using var decoded = Image.Load<Rgba32>(expected);
        Assert.Equal(GetBytes(transparent), GetBytes(decoded));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    public void TheTilesOfAFrameAreCodedByWorkersAsByOne(int workers)
    {
        // A frame wider than 4096 samples has two columns of AV1 tiles, which workers code, in the color image and in the
        // alpha plane: lossless, and lossy at an effort whose tiles are written once the frame is filtered
        using var image = CreateSmoothImage(4160, 64, transparent: true);
        using var withWorkers = WithWorkers(image, workers);
        var lossless = new AvifEncoder { Effort = 0 };
        var expected = Encode(image, lossless);
        Assert.Equal(expected, Encode(withWorkers, lossless));
        var lossy = new AvifEncoder { Compression = AvifCompression.Lossy, Effort = 0 };
        Assert.Equal(Encode(image, lossy), Encode(withWorkers, lossy));

        using var decoded = Image.Load<Rgba32>(expected);
        Assert.Equal(GetBytes(image), GetBytes(decoded));

        // A grid of such frames: the workers code the tiles of the grid, and each frame its AV1 tiles on its own worker
        using var tall = CreateSmoothImage(4160, 128, transparent: false);
        using var tallWithWorkers = WithWorkers(tall, workers);
        var grid = new AvifEncoder { Compression = AvifCompression.Lossy, GridTileSize = new Size(4160, 64), Effort = 0 };
        Assert.Equal(Encode(tall, grid), Encode(tallWithWorkers, grid));
    }

    [Theory]
    [InlineData(511, 512, 0, 0)] // less than one tile of 512x512 pixels
    [InlineData(1023, 512, 0, 0)] // less than two: one tile
    [InlineData(1024, 512, 1, 0)]
    [InlineData(512, 1024, 0, 1)]
    [InlineData(1024, 1024, 1, 1)]
    [InlineData(1920, 1080, 1, 1)] // 7.9 tiles of 512x512 pixels: 4
    [InlineData(3840, 2160, 2, 1)] // 31.6: at most 8, along the longer side of the tiles first
    [InlineData(2160, 3840, 1, 2)]
    [InlineData(65536, 65536, 2, 1)]
    [InlineData(16384, 512, 3, 0)] // 8 columns of tiles of 2048x512
    [InlineData(64, 65536, 0, 3)] // one column of superblocks: rows only
    public void AutoTilingHasALayoutThatDependsOnTheSizeOnly(int width, int height, int colsLog2, int rowsLog2)
    {
        Assert.Equal((colsLog2, rowsLog2), Av1Encoder.GetAutoTileLayout(width, height));
    }

    [Fact]
    public void AutoTilingSplitsTheFramesIntoTiles()
    {
        // Off by default: the fewest tiles, one tile up to 4096 pixels of width
        using var image = CreateSmoothImage(1024, 1024, transparent: false);
        var untiled = new AvifEncoder { Compression = AvifCompression.Lossy, Effort = 0 };
        var autoTiled = new AvifEncoder { Compression = AvifCompression.Lossy, Effort = 0, AutoTiling = true };
        var (expected, tiles) = EncodeCountingTiles(image, untiled);
        Assert.Equal(1, tiles);
        Assert.Equal(expected, Encode(image, new AvifEncoder { Compression = AvifCompression.Lossy, Effort = 0, AutoTiling = false }));

        // 2x2 tiles of 512x512 pixels, which the decoder decodes by one worker or by several
        var (tiled, autoTiles) = EncodeCountingTiles(image, autoTiled);
        Assert.Equal(4, autoTiles);
        Assert.NotEqual(expected, tiled);
        using var decoded = Image.Load<Rgba32>(tiled);
        Assert.Equal((1024, 1024), (decoded.Width, decoded.Height));
        using var decodedByWorkers = Image.Load<Rgba32>(tiled, new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = 4 } });
        Assert.Equal(GetBytes(decoded), GetBytes(decodedByWorkers));

        // The tiles of a grid have the layout of their own size: the data of a tile is the image of its pixels coded alone
        var grid = new AvifEncoder { Compression = AvifCompression.Lossy, Effort = 0, AutoTiling = true, GridTileSize = new Size(1024, 512) };
        var reader = ReferenceHeif.Parse(Encode(image, grid));
        var firstTile = reader.ReadItemData(reader.GetGridTiles(reader.PrimaryItem!)[0]);
        using var top = image.Clone();
        top.Crop(new Rectangle(0, 0, 1024, 512), TestContext.Current.CancellationToken);
        var (alone, topTiles) = EncodeCountingTiles(top, autoTiled);
        Assert.Equal(2, topTiles);
        var aloneReader = ReferenceHeif.Parse(alone);
        Assert.Equal(aloneReader.ReadItemData(aloneReader.PrimaryItem!), firstTile);

        // An image smaller than two tiles of 512x512 pixels has one tile, and a frame wider than 4096 pixels the two
        // tiles it needs: the same files as without the setting
        using var small = CreateSmoothImage(1023, 512, transparent: false);
        Assert.Equal(Encode(small, untiled), Encode(small, autoTiled));
        using var wide = CreateSmoothImage(4160, 64, transparent: false);
        Assert.Equal(Encode(wide, untiled), Encode(wide, autoTiled));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(16)]
    public void AutoTiledFramesAreCodedByWorkersAsByOne(int workers)
    {
        // 2x1 tiles in the color image and in the alpha plane: lossless, and lossy at an effort whose tiles are written
        // once the frame is filtered. The layout does not depend on the number of workers, nor the file
        using var image = CreateSmoothImage(1024, 512, transparent: true);
        using var withWorkers = WithWorkers(image, workers);
        var lossless = new AvifEncoder { Effort = 0, AutoTiling = true };
        var expected = Encode(image, lossless);
        Assert.Equal(expected, Encode(withWorkers, lossless));
        var lossy = new AvifEncoder { Compression = AvifCompression.Lossy, Effort = 0, AutoTiling = true };
        Assert.Equal(Encode(image, lossy), Encode(withWorkers, lossy));

        // Every sample of the image is decoded back, by one worker and by several
        using var decoded = Image.Load<Rgba32>(expected);
        Assert.Equal(GetBytes(image), GetBytes(decoded));
        using var decodedByWorkers = Image.Load<Rgba32>(expected, new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
        Assert.Equal(GetBytes(image), GetBytes(decodedByWorkers));
    }

    [Fact]
    public void AGridOfSubsampledChromaNeedsEvenSizes()
    {
        static AvifEncoder Lossy(AvifChromaSubsampling subsampling, int tileWidth, int tileHeight) => new() { Compression = AvifCompression.Lossy, ChromaSubsampling = subsampling, GridTileSize = new Size(tileWidth, tileHeight), Effort = 0 };
        using var even = CreateSmoothImage(100, 70, transparent: false);
        using var oddWidth = CreateSmoothImage(101, 70, transparent: false);
        using var oddHeight = CreateSmoothImage(100, 71, transparent: false);

        // 4:2:0: the widths and the heights of the tiles and of the image are even
        Assert.Equal("grid", ReferenceHeif.Parse(Encode(even, Lossy(AvifChromaSubsampling.Ratio420, 64, 64))).PrimaryItem!.Type);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Encode(oddWidth, Lossy(AvifChromaSubsampling.Ratio420, 64, 64)));
        Assert.Equal(ImageFormat.Avif, exception.Format);
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(oddHeight, Lossy(AvifChromaSubsampling.Ratio420, 64, 64)));
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(even, Lossy(AvifChromaSubsampling.Ratio420, 65, 64)));
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(even, Lossy(AvifChromaSubsampling.Ratio420, 64, 65)));

        // 4:2:2: only the widths; 4:4:4, the lossless coding and gray pixels: any size
        Assert.Equal("grid", ReferenceHeif.Parse(Encode(oddHeight, Lossy(AvifChromaSubsampling.Ratio422, 64, 65))).PrimaryItem!.Type);
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(oddWidth, Lossy(AvifChromaSubsampling.Ratio422, 64, 64)));
        Assert.Equal("grid", ReferenceHeif.Parse(Encode(oddWidth, Lossy(AvifChromaSubsampling.Ratio444, 65, 65))).PrimaryItem!.Type);
        Assert.Equal("grid", ReferenceHeif.Parse(Encode(oddWidth, new AvifEncoder { GridTileSize = new Size(65, 65), Effort = 0 })).PrimaryItem!.Type);
        using var gray = oddWidth.CloneAs<Gray8>();
        Assert.Equal("grid", ReferenceHeif.Parse(Encode(gray, Lossy(AvifChromaSubsampling.Ratio420, 65, 65))).PrimaryItem!.Type);

        // At most 256 columns and 256 rows
        using var wide = new Image<Gray8>(64 * 257, 64);
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(wide, new AvifEncoder { GridTileSize = new Size(64, 64), Effort = 0 }));
    }

    [Theory]
    [InlineData(false, AvifCompression.Lossless)]
    [InlineData(true, AvifCompression.Lossless)]
    public void PremultipliedAlphaMultipliesTheColorsAndRefersToTheAlphaPlane(bool isSequence, AvifCompression compression)
    {
        // Alphas 0, 255, 128, 1 and 254 over random colors
        using var image = CreateImage(7, 5, seed: 33, transparent: true);
        if (isSequence)
        {
            using var second = CreateImage(7, 5, seed: 34, transparent: true);
            image.AppendFrame(second.Frames[0]);
            image.Frames[0].Metadata.Duration = new FrameDuration(1, 10);
            image.Frames[1].Metadata.Duration = new FrameDuration(1, 10);
        }

        var data = Encode(image, new AvifEncoder { Compression = compression, PremultiplyAlpha = true });
        var reader = ReferenceHeif.Parse(data);

        // ISO/IEC 23008-12, section 6.6.2.2: the color image refers to the alpha plane that its colors are multiplied by
        var item = reader.PrimaryItem;
        var alpha = reader.AlphaItem;
        Assert.NotNull(item);
        Assert.NotNull(alpha);
        var reference = Assert.Single(reader.ItemReferences, candidate => candidate.Type == "prem");
        Assert.Equal(item.Id, reference.FromItemId);
        Assert.Equal([alpha.Id], reference.ToItemIds);
        Assert.True(reader.IsPremultiplied);
        if (isSequence)
        {
            var premultiplied = Assert.Single(reader.ColorTrack!.References, candidate => candidate.Type == "prem");
            Assert.Equal([reader.AlphaTrack!.Id], premultiplied.TrackIds);
            Assert.DoesNotContain(reader.AlphaTrack.References, candidate => candidate.Type == "prem");
        }

        // The color is multiplied by the alpha and rounded once, coded exactly, then divided by the alpha and rounded:
        // an opaque pixel is unchanged, nothing is left of the color of a transparent pixel, and alpha is exact
        using var decoded = Image.Load<Rgba32>(data);
        for (var frame = 0; frame < image.Frames.Count; frame++)
        {
            var source = GetBytes(image, frame);
            var actual = GetBytes(decoded, frame);
            for (var i = 0; i < source.Length; i += 4)
            {
                var a = source[i + 3];
                Assert.Equal(a, actual[i + 3]);
                for (var channel = 0; channel < 3; channel++)
                {
                    var stored = ((source[i + channel] * a) + 127) / 255;
                    var expected = a is 0 ? 0 : Math.Min(255, ((stored * 255) + (a / 2)) / a);
                    Assert.Equal(expected, actual[i + channel]);
                    if (a is 255)
                        Assert.Equal(source[i + channel], actual[i + channel]);
                }
            }
        }
    }

    [Fact]
    public void PremultipliedAlphaIsNotDeclaredWithoutAnAlphaPlane()
    {
        // Colors and alpha are independent by default
        using var transparent = CreateImage(7, 5, seed: 33, transparent: true);
        var straight = ReferenceHeif.Parse(Encode(transparent, new AvifEncoder()));
        Assert.DoesNotContain(straight.ItemReferences, reference => reference.Type == "prem");
        Assert.False(straight.IsPremultiplied);

        // An opaque still image has no alpha plane, and its colors are not changed
        using var opaque = CreateImage(7, 5, seed: 35, transparent: false);
        var data = Encode(opaque, new AvifEncoder { PremultiplyAlpha = true });
        var reader = ReferenceHeif.Parse(data);
        Assert.Null(reader.AlphaItem);
        Assert.DoesNotContain(reader.ItemReferences, reference => reference.Type == "prem");
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(GetBytes(opaque), GetBytes(decoded));

        // A gray pixel format has no alpha
        using var gray = opaque.CloneAs<Gray8>();
        Assert.DoesNotContain(ReferenceHeif.Parse(Encode(gray, new AvifEncoder { PremultiplyAlpha = true })).ItemReferences, reference => reference.Type == "prem");

        // Clearing the transparent colors changes nothing: they are already black
        Assert.Equal(Encode(transparent, new AvifEncoder { PremultiplyAlpha = true }), Encode(transparent, new AvifEncoder { PremultiplyAlpha = true, ClearTransparentColors = true }));
    }

    [Theory]
    // ISO/IEC 14496-12, section 12.1.4: the size of the aperture, then the offset of its center from the center of the
    // image, as fractions. For a 9x6 image: (1, 2, 5, 3) is centered at 3 + 1/2 - 4 = -1/2 and 3 + 1 - 5/2 = 1/2... written
    // as the numerators and denominators below, computed by hand from left + (width - 9) / 2 and top + (height - 6) / 2
    [InlineData(1, 2, 5, 3, -1, 1, 1, 2)] // 1 + (5 - 9) / 2 = -1; 2 + (3 - 6) / 2 = 1/2
    [InlineData(0, 0, 4, 6, -5, 2, 0, 1)] // 0 + (4 - 9) / 2 = -5/2; 0
    [InlineData(4, 1, 5, 5, 2, 1, 1, 2)] // 4 + (5 - 9) / 2 = 2; 1 + (5 - 6) / 2 = 1/2
    [InlineData(8, 5, 1, 1, 4, 1, 5, 2)] // the last sample: 8 + (1 - 9) / 2 = 4; 5 + (1 - 6) / 2 = 5/2
    public void TheCleanApertureIsAPropertyThatHidesTheRestOfTheImage(int x, int y, int width, int height, int horizontalOffsetNumerator, uint horizontalOffsetDenominator, int verticalOffsetNumerator, uint verticalOffsetDenominator)
    {
        using var image = CreateImage(9, 6, seed: 21, transparent: true);
        image.Metadata.Orientation = ExifOrientation.RightTop;
        var aperture = new Rectangle(x, y, width, height);
        var data = Encode(image, new AvifEncoder { CleanAperture = aperture });
        var reader = ReferenceHeif.Parse(data);
        var item = reader.PrimaryItem;
        Assert.NotNull(item);

        // The whole image is coded; the aperture is a property a reader must apply, before the rotation
        Assert.Equal((9, 6), item.Size);
        Assert.Equal(new ReferenceHeif.CleanAperture((uint)width, 1, (uint)height, 1, horizontalOffsetNumerator, horizontalOffsetDenominator, verticalOffsetNumerator, verticalOffsetDenominator), item.CleanAperture);
        Assert.Equal((x, y, width, height), item.CleanAperture!.GetRectangle(9, 6));
        Assert.Equal(["clap", "irot"], item.Transforms.Select(property => property.Type));
        Assert.True(item.HasMiafTransformOrder);
        Assert.All(item.Associations.Where(association => association.Property.Type is "clap"), association => Assert.True(association.IsEssential));

        // The alpha plane has the same aperture
        var alpha = reader.AlphaItem;
        Assert.NotNull(alpha);
        Assert.Equal(["clap", "irot"], alpha.Transforms.Select(property => property.Type));
        Assert.Equal(item.Find("clap")!.Index, alpha.Find("clap")!.Index);

        // Loading the file gives the aperture, with the orientation of the image
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal((width, height), (decoded.Width, decoded.Height));
        Assert.Equal(ExifOrientation.RightTop, decoded.Metadata.Orientation);
        using var expected = image.Clone();
        expected.Crop(aperture, TestContext.Current.CancellationToken);
        Assert.Equal(GetBytes(expected), GetBytes(decoded));
    }

    [Fact]
    public void TheCleanApertureMustSelectWholeSamplesOfEveryPlaneOfAStillImage()
    {
        using var image = CreateImage(8, 6, seed: 22, transparent: false);

        // The whole image is no aperture
        var whole = ReferenceHeif.Parse(Encode(image, new AvifEncoder { CleanAperture = new Rectangle(0, 0, 8, 6) })).PrimaryItem;
        Assert.NotNull(whole);
        Assert.Null(whole.CleanAperture);

        // Outside the image
        Assert.Throws<ArgumentException>(() => Encode(image, new AvifEncoder { CleanAperture = new Rectangle(4, 0, 5, 6) }));
        Assert.Throws<ArgumentException>(() => Encode(image, new AvifEncoder { CleanAperture = new Rectangle(0, 3, 8, 4) }));

        // The largest bounds that a rectangle can have are compared without overflow, and larger ones cannot be expressed
        foreach (var (x, y, width, height) in new[] { (int.MaxValue - 1, 0, 1, 1), (0, int.MaxValue - 1, 1, 1), (0, 0, int.MaxValue, 1), (0, 0, 1, int.MaxValue), (1, 1, int.MaxValue - 1, int.MaxValue - 1) })
        {
            Assert.Throws<ArgumentException>(() => Encode(image, new AvifEncoder { CleanAperture = new Rectangle(x, y, width, height) }));
        }

        foreach (var (x, y, width, height) in new[] { (int.MaxValue, 0, 1, 1), (0, int.MaxValue, 1, 1), (1, 0, int.MaxValue, 1), (0, 1, 1, int.MaxValue), (int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue) })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new AvifEncoder { CleanAperture = new Rectangle(x, y, width, height) });
        }


        // With subsampled chroma, the aperture starts on a chroma sample: an even column, and an even row for 4:2:0
        static AvifEncoder Lossy(Rectangle aperture, AvifChromaSubsampling subsampling = AvifChromaSubsampling.Auto) => new() { Compression = AvifCompression.Lossy, ChromaSubsampling = subsampling, CleanAperture = aperture };
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, Lossy(new Rectangle(1, 0, 4, 4))));
        Assert.Equal(ImageFormat.Avif, exception.Format);
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, Lossy(new Rectangle(0, 1, 4, 4))));
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, Lossy(new Rectangle(1, 0, 4, 4), AvifChromaSubsampling.Ratio422)));
        Assert.Equal((0, 1, 4, 4), ReferenceHeif.Parse(Encode(image, Lossy(new Rectangle(0, 1, 4, 4), AvifChromaSubsampling.Ratio422))).PrimaryItem!.CleanAperture!.GetRectangle(8, 6));
        Assert.Equal((1, 1, 4, 4), ReferenceHeif.Parse(Encode(image, Lossy(new Rectangle(1, 1, 4, 4), AvifChromaSubsampling.Ratio444))).PrimaryItem!.CleanAperture!.GetRectangle(8, 6));
        Assert.Equal((2, 2, 3, 3), ReferenceHeif.Parse(Encode(image, Lossy(new Rectangle(2, 2, 3, 3)))).PrimaryItem!.CleanAperture!.GetRectangle(8, 6));

        // The lossless coding and the gray pixel formats have no subsampled plane
        Assert.Equal((1, 1, 4, 4), ReferenceHeif.Parse(Encode(image, new AvifEncoder { CleanAperture = new Rectangle(1, 1, 4, 4) })).PrimaryItem!.CleanAperture!.GetRectangle(8, 6));
        using var gray = image.CloneAs<Gray8>();
        Assert.Equal((1, 1, 4, 4), ReferenceHeif.Parse(Encode(gray, Lossy(new Rectangle(1, 1, 4, 4)))).PrimaryItem!.CleanAperture!.GetRectangle(8, 6));

    }

    [Theory]
    // ISO/IEC 14496-12, section 8.3.2: the matrix { a, b, u, c, d, v, x, y, w } maps the point (p, q) of an image to
    // (a p + c q + x, b p + d q + y). For images of 9x6, derived by hand: the translation brings the turned or mirrored
    // image back to positive coordinates (9 where a column is mirrored along the width, 6 where a row is)
    [InlineData(ExifOrientation.TopLeft, 1, 0, 0, 1, 0, 0)]
    [InlineData(ExifOrientation.TopRight, -1, 0, 0, 1, 9, 0)]
    [InlineData(ExifOrientation.BottomRight, -1, 0, 0, -1, 9, 6)]
    [InlineData(ExifOrientation.BottomLeft, 1, 0, 0, -1, 0, 6)]
    [InlineData(ExifOrientation.LeftTop, 0, 1, 1, 0, 0, 0)]
    [InlineData(ExifOrientation.RightTop, 0, 1, -1, 0, 6, 0)] // a quarter turn clockwise: p' = 6 - q, q' = p
    [InlineData(ExifOrientation.RightBottom, 0, -1, -1, 0, 6, 9)]
    [InlineData(ExifOrientation.LeftBottom, 0, -1, 1, 0, 0, 9)] // a quarter turn anti-clockwise: p' = q, q' = 9 - p
    public void TheOrientationOfASequenceIsTheMatrixOfItsTrackHeaders(ExifOrientation orientation, int a, int b, int c, int d, int x, int y)
    {
        const int One = 0x00010000;
        using var image = CreateImage(9, 6, seed: 61, transparent: true);
        using var second = CreateImage(9, 6, seed: 62, transparent: true);
        image.AppendFrame(second.Frames[0]);
        image.Frames[0].Metadata.Duration = new FrameDuration(1, 10);
        image.Frames[1].Metadata.Duration = new FrameDuration(1, 10);
        image.Metadata.Orientation = orientation;
        var data = Encode(image, new AvifEncoder());
        var reader = ReferenceHeif.Parse(data);

        // Both tracks have the matrix: the orientation of the color images is the one of their alpha planes
        int[] expected = [a * One, b * One, 0, c * One, d * One, 0, x * One, y * One, 0x40000000];
        var color = reader.ColorTrack;
        var alpha = reader.AlphaTrack;
        Assert.NotNull(color);
        Assert.NotNull(alpha);
        Assert.Equal(expected, color.Matrix);
        Assert.Equal(expected, alpha.Matrix);
        Assert.Equal((int)orientation, color.Orientation);
        Assert.Equal((9u * One, 6u * One), (color.HeaderWidth, color.HeaderHeight));

        // The first image, which is the primary item of the file, has the orientation as its properties
        Assert.Equal((int)orientation, reader.PrimaryItem!.Orientation);

        // The pixels are stored as they are, and the orientation is read back
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(2, decoded.Frames.Count);
        Assert.Equal((9, 6), (decoded.Width, decoded.Height));
        Assert.Equal(orientation, decoded.Metadata.Orientation);
        Assert.Equal(GetBytes(image, 1), GetBytes(decoded, 1));
        Assert.Equal(orientation, Image.Identify(data).Metadata.Orientation);
    }

    [Fact]
    public void TheCleanApertureOfASequenceIsABoxOfItsSampleEntries()
    {
        using var image = CreateImage(9, 6, seed: 63, transparent: true);
        using var second = CreateImage(9, 6, seed: 64, transparent: true);
        image.AppendFrame(second.Frames[0]);
        image.Frames[0].Metadata.Duration = new FrameDuration(1, 10);
        image.Frames[1].Metadata.Duration = new FrameDuration(1, 10);
        image.Metadata.Orientation = ExifOrientation.BottomRight;
        var aperture = new Rectangle(1, 2, 5, 3);
        var data = Encode(image, new AvifEncoder { CleanAperture = aperture });
        var reader = ReferenceHeif.Parse(data);

        // The images are coded whole, and the tracks show the aperture. The track headers keep the size of the coded
        // images, which libavif and FFmpeg take for the size the aperture applies to, and the half turn moves that size
        // back to positive coordinates
        const int One = 0x00010000;
        foreach (var track in new[] { reader.ColorTrack!, reader.AlphaTrack! })
        {
            Assert.Equal((9, 6), (track.Width, track.Height));
            Assert.Equal((1, 2, 5, 3), track.CleanAperture!.GetRectangle(9, 6));
            Assert.Equal((9u * One, 6u * One), (track.HeaderWidth, track.HeaderHeight));
            Assert.Equal([-One, 0, 0, 0, -One, 0, 9 * One, 6 * One, 0x40000000], track.Matrix);
        }

        // The first image has the aperture as a property
        Assert.Equal((1, 2, 5, 3), reader.PrimaryItem!.CleanAperture!.GetRectangle(9, 6));

        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal((5, 3), (decoded.Width, decoded.Height));
        Assert.Equal(ExifOrientation.BottomRight, decoded.Metadata.Orientation);
        using var expected = image.Clone();
        expected.Crop(aperture, TestContext.Current.CancellationToken);
        for (var frame = 0; frame < 2; frame++)
        {
            Assert.Equal(GetBytes(expected, frame), GetBytes(decoded, frame));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LightLevelsMasteringDisplayAndPixelShapeAreStoredInTheirBoxes(bool isSequence)
    {
        using var image = CreateImage(6, 4, seed: 12, transparent: true);
        if (isSequence)
        {
            using var second = CreateImage(6, 4, seed: 13, transparent: true);
            image.AppendFrame(second.Frames[0]);
            image.Frames[0].Metadata.Duration = new FrameDuration(1, 10);
            image.Frames[1].Metadata.Duration = new FrameDuration(1, 10);
        }

        var lightLevel = new ContentLightLevel(maxContentLightLevel: 1000, maxPictureAverageLightLevel: 400);
        var display = new MasteringDisplayColorVolume(redX: 35400, redY: 14600, greenX: 8500, greenY: 39850, blueX: 6550, blueY: 2300, whitePointX: 15635, whitePointY: 16450, maxLuminance: 10_000_000, minLuminance: 50);
        var shape = new PixelAspectRatio(4, 3);
        image.Metadata.ContentLightLevel = lightLevel;
        image.Metadata.MasteringDisplay = display;
        image.Metadata.PixelAspectRatio = shape;
        var data = Encode(image, new AvifEncoder());

        // ISO/IEC 14496-12, sections 12.1.6, 12.1.7 and 12.1.4: big-endian fields, written by hand. The primaries of the
        // display are stored in the order green, blue, red; the luminances in units of 0.0001 cd/m2
        byte[] expectedLightLevel = [0x03, 0xE8, 0x01, 0x90];
        byte[] expectedDisplay = [0x21, 0x34, 0x9B, 0xAA, 0x19, 0x96, 0x08, 0xFC, 0x8A, 0x48, 0x39, 0x08, 0x3D, 0x13, 0x40, 0x42, 0x00, 0x98, 0x96, 0x80, 0x00, 0x00, 0x00, 0x32];
        byte[] expectedShape = [0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0x03];

        // The primary item, which is the first image of a sequence, has the three properties; none is needed to decode it
        var reader = ReferenceHeif.Parse(data);
        var item = reader.PrimaryItem;
        Assert.NotNull(item);
        Assert.Equal(expectedLightLevel, item.Find("clli")!.Payload.ToArray());
        Assert.Equal(expectedDisplay, item.Find("mdcv")!.Payload.ToArray());
        Assert.Equal(expectedShape, item.Find("pasp")!.Payload.ToArray());
        Assert.All(item.Associations.Where(association => association.Property.Type is "clli" or "mdcv" or "pasp"), association => Assert.False(association.IsEssential));

        // The light levels and the display describe colors: the alpha plane only has the shape of its pixels
        var alpha = reader.AlphaItem;
        Assert.NotNull(alpha);
        Assert.Equal(expectedShape, alpha.Find("pasp")!.Payload.ToArray());
        Assert.Null(alpha.Find("clli"));
        Assert.Null(alpha.Find("mdcv"));

        if (isSequence)
        {
            var track = reader.ColorTrack;
            Assert.NotNull(track);
            Assert.Equal(expectedLightLevel, track.FindSampleEntryBox("clli")!.Payload.ToArray());
            Assert.Equal(expectedDisplay, track.FindSampleEntryBox("mdcv")!.Payload.ToArray());
            Assert.Equal(expectedShape, track.FindSampleEntryBox("pasp")!.Payload.ToArray());

            var alphaTrack = reader.AlphaTrack;
            Assert.NotNull(alphaTrack);
            Assert.Equal(expectedShape, alphaTrack.FindSampleEntryBox("pasp")!.Payload.ToArray());
            Assert.Null(alphaTrack.FindSampleEntryBox("clli"));
            Assert.Null(alphaTrack.FindSampleEntryBox("mdcv"));
        }

        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(isSequence ? 2 : 1, decoded.Frames.Count);
        Assert.Equal(lightLevel, decoded.Metadata.ContentLightLevel);
        Assert.Equal(display, decoded.Metadata.MasteringDisplay);
        Assert.Equal(shape, decoded.Metadata.PixelAspectRatio);
        Assert.Equal(GetBytes(image), GetBytes(decoded));

        // An identification reads them too
        var info = Image.Identify(data);
        Assert.Equal(lightLevel, info.Metadata.ContentLightLevel);
        Assert.Equal(display, info.Metadata.MasteringDisplay);
        Assert.Equal(shape, info.Metadata.PixelAspectRatio);
    }

    [Fact]
    public void AnImageWithoutLightLevelsMasteringDisplayOrPixelShapeHasNoBoxForThem()
    {
        using var image = CreateImage(6, 4, seed: 12, transparent: false);
        var item = ReferenceHeif.Parse(Encode(image, new AvifEncoder())).PrimaryItem;
        Assert.NotNull(item);
        Assert.Null(item.Find("clli"));
        Assert.Null(item.Find("mdcv"));
        Assert.Null(item.Find("pasp"));

        // Stripping the metadata removes them
        image.Metadata.ContentLightLevel = new ContentLightLevel(1000, 400);
        image.Metadata.PixelAspectRatio = new PixelAspectRatio(2, 1);
        var data = Encode(image, new AvifEncoder { MetadataHandling = MetadataHandling.Strip });
        item = ReferenceHeif.Parse(data).PrimaryItem;
        Assert.NotNull(item);
        Assert.Null(item.Find("clli"));
        Assert.Null(item.Find("pasp"));
        using var decoded = Image.Load(data);
        Assert.Null(decoded.Metadata.ContentLightLevel);
        Assert.Null(decoded.Metadata.PixelAspectRatio);
    }

    [Theory]
    [InlineData(AvifChromaSubsampling.Auto, 1, 1, 0)]
    [InlineData(AvifChromaSubsampling.Ratio420, 1, 1, 0)]
    [InlineData(AvifChromaSubsampling.Ratio422, 1, 0, 2)]
    [InlineData(AvifChromaSubsampling.Ratio444, 0, 0, 1)]
    public void LossyOutputIsYCbCrWithTheRequestedSubsamplingAndExactAlpha(AvifChromaSubsampling subsampling, int subsamplingX, int subsamplingY, int profile)
    {
        using var image = CreateSmoothImage(75, 41, transparent: true);
        var source = GetBytes(image);
        var data = Encode(image, new AvifEncoder { Compression = AvifCompression.Lossy, Quality = 90, ChromaSubsampling = subsampling });
        var reader = ReferenceHeif.Parse(data);
        var color = reader.PrimaryItem;
        Assert.NotNull(color);
        Assert.Equal(new ReferenceHeif.Av1Configuration(profile, Av1Levels.GetLevelIndex(75, 41), BitDepth: 8, IsMonochrome: false, subsamplingX, subsamplingY, ChromaSamplePosition: 0), color.Configuration);

        // BT.601 in full range, with the primaries and the transfer function left unspecified
        Assert.Equal(new ReferenceHeif.ColorDescription(2, 2, 6, FullRange: true), color.Nclx);
        Assert.NotNull(reader.AlphaItem);

        using var decoded = Image.Load<Rgba32>(data);
        var actual = GetBytes(decoded);
        double squaredError = 0;
        for (var i = 0; i < source.Length; i += 4)
        {
            Assert.Equal(source[i + 3], actual[i + 3]);
            for (var channel = 0; channel < 3; channel++)
            {
                double difference = source[i + channel] - actual[i + channel];
                squaredError += difference * difference;
            }
        }

        var psnr = 10 * Math.Log10(255.0 * 255.0 * (source.Length / 4 * 3) / Math.Max(squaredError, 1));
        Assert.True(psnr >= 34, string.Create(CultureInfo.InvariantCulture, $"PSNR {psnr:F2} dB"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(9)]
    public void QualityTradesSizeForFidelity(int effort)
    {
        // Each effort keeps the order of the quality scale: the search and the optimization of the levels never make a
        // higher quality smaller or less faithful
        using var image = CreateSmoothImage(96, 64, transparent: false);
        var source = GetBytes(image);
        var previousSize = int.MaxValue;
        var previousError = -1.0;
        foreach (var quality in new[] { 100, 80, 50, 20, 0 })
        {
            var data = Encode(image, new AvifEncoder { Compression = AvifCompression.Lossy, Quality = quality, Effort = effort });
            using var decoded = Image.Load<Rgba32>(data);
            var actual = GetBytes(decoded);
            double error = 0;
            for (var i = 0; i < source.Length; i++)
            {
                error += Math.Abs(source[i] - actual[i]);
            }

            Assert.HasCountLessThan(previousSize, data);
            Assert.True(error > previousError, string.Create(CultureInfo.InvariantCulture, $"effort {effort}, quality {quality}: error {error}, the previous quality {previousError}"));
            previousSize = data.Length;
            previousError = error;
        }
    }

    [Theory]
    [InlineData(3000, 2000, 1, 0)]
    [InlineData(600, 600, 12, 0)]
    [InlineData(200, 200, 30, 0)]
    [InlineData(200, 200, 30, 1)]
    [InlineData(200, 200, 30, 2)]
    [InlineData(136, 72, 40, 0)]
    [InlineData(72, 136, 40, 2)]
    public void LossyFramesOfPredictableContentCanBeDecoded(int width, int height, int frameCount, int effort)
    {
        // The blocks across the edge of these frames are never split: the distributions adapt until they leave no
        // probability to it, in the loop restored frames whose syntax elements are written last
        using var image = CreateWideGradient(width, height, phase: 0);
        for (var i = 1; i < frameCount; i++)
        {
            using var frame = CreateWideGradient(width, height, phase: i);
            image.AppendFrame(frame.Frames[0]);
        }

        for (var i = 0; frameCount > 1 && i < frameCount; i++)
        {
            image.Frames[i].Metadata.Duration = new FrameDuration(1, 10);
        }

        var data = Encode(image, new AvifEncoder { Compression = AvifCompression.Lossy, Quality = 60, Effort = effort });
        using var decoded = Image.Load<Rgb24>(data);
        Assert.HasCount(frameCount, decoded.Frames);
        var expected = new byte[width * height * 3];
        var actual = new byte[width * height * 3];
        for (var i = 0; i < frameCount; i++)
        {
            image.Frames[i].CopyPixelBytesTo(expected);
            decoded.Frames[i].CopyPixelBytesTo(actual);
            var error = 0;
            for (var j = 0; j < expected.Length; j++)
            {
                error = Math.Max(error, Math.Abs(expected[j] - actual[j]));
            }

            Assert.True(error <= 24, string.Create(CultureInfo.InvariantCulture, $"frame {i}: the largest error is {error}"));
        }

        static Image<Rgb24> CreateWideGradient(int width, int height, int phase)
        {
            var pixels = new Rgb24[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    pixels[(y * width) + x] = new Rgb24((byte)(30 + (x * 180 / width) + phase), (byte)(40 + (y * 180 / height)), 128);
                }
            }

            return Image.ImportPixelData<Rgb24>(pixels, width, height);
        }
    }

    [Fact]
    public void LossyGrayPixelsAreAMonochromeImage()
    {
        var pixels = new Gray8[40 * 30];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Gray8((byte)(((i % 40) * 4) + (i / 40 * 2)));
        }

        using var image = Image.ImportPixelData<Gray8>(pixels, 40, 30);
        var data = Encode(image, new AvifEncoder { Compression = AvifCompression.Lossy, Quality = 95 });
        var item = ReferenceHeif.Parse(data).PrimaryItem;
        Assert.True(item!.Configuration!.IsMonochrome);
        using var decoded = Image.Load(data);
        Assert.Equal(PixelFormat.Gray8, decoded.PixelFormat);
        var actual = new byte[pixels.Length];
        decoded.Frames[0].CopyPixelBytesTo(actual);
        for (var i = 0; i < pixels.Length; i++)
        {
            Assert.True(Math.Abs(pixels[i].Value - actual[i]) <= 6, $"pixel {i}: {pixels[i].Value} was decoded as {actual[i]}");
        }
    }

    [Fact]
    public void TheMatrixAndTheRangeOfTheColorDescriptionAreKeptByLossyOutput()
    {
        using var image = CreateSmoothImage(32, 32, transparent: false);
        image.Metadata.Cicp = new CicpColorDescription(9, 16, 9, fullRange: false);
        var data = Encode(image, new AvifEncoder { Compression = AvifCompression.Lossy, Quality = 90, BitDepth = 10 });
        Assert.Equal(new ReferenceHeif.ColorDescription(9, 16, 9, FullRange: false), ReferenceHeif.Parse(data).PrimaryItem!.Nclx);
        using var decoded = Image.Load(data);
        Assert.Equal(new CicpColorDescription(9, 16, 9, fullRange: false), decoded.Metadata.Cicp);

        // The lossless coding has no matrix: the description keeps the primaries and the transfer function
        var lossless = Encode(image, new AvifEncoder());
        Assert.Equal(new ReferenceHeif.ColorDescription(9, 16, 0, FullRange: true), ReferenceHeif.Parse(lossless).PrimaryItem!.Nclx);
    }

    [Theory]
    [InlineData(AvifCompression.Lossless, false, null)]
    [InlineData(AvifCompression.Lossless, true, 3)]
    [InlineData(AvifCompression.Lossy, true, 1)]
    public void AnAnimationIsAnImageSequenceWithExactDurationsAndPlayCount(AvifCompression compression, bool transparent, int? totalPlays)
    {
        FrameDuration[] durations = [new(1, 30), new(1, 25), new(0, 1), new(7, 3), new(1, 25)];
        using var image = CreateSmoothImage(40, 26, transparent);
        for (var i = 1; i < durations.Length; i++)
        {
            using var frame = CreateSmoothImage(40, 26, transparent, phase: i * 5);
            image.AppendFrame(frame.Frames[0]);
        }

        for (var i = 0; i < durations.Length; i++)
        {
            image.Frames[i].Metadata.Duration = durations[i];
        }

        image.Animation = new AnimationMetadata { TotalPlays = totalPlays };
        var data = Encode(image, new AvifEncoder { Compression = compression, Quality = 95 });
        var reader = ReferenceHeif.Parse(data);
        Assert.Equal("avis", reader.MajorBrand);
        Assert.True(reader.IsSequence);
        Assert.Contains("avif", reader.CompatibleBrands);
        Assert.Contains("msf1", reader.CompatibleBrands);
        Assert.False(reader.IsFragmented);

        // The boxes of the first image, the moov box in the room reserved for it, then the media data
        Assert.Equal(["ftyp", "meta", "moov", "free", "mdat"], reader.TopLevelBoxes.Select(box => box.Type));
        Assert.Equal(data.Length, reader.TopLevelBoxes[^1].Offset + reader.TopLevelBoxes[^1].Size);
        Assert.True(reader.TopLevelBoxes[^1].HasLargeSize);

        // The time scale is the smallest one that holds 1/30, 1/25, 0 and 7/3 exactly: 150
        var track = reader.ColorTrack;
        Assert.NotNull(track);
        Assert.Equal(150u, track.Timescale);
        Assert.Equal([5u, 6u, 0u, 350u, 6u], track.Samples.Select(sample => sample.Duration));
        Assert.Equal("av01", track.SampleEntryType);
        Assert.Equal((40, 26), (track.Width, track.Height));
        Assert.Equal(totalPlays, track.TotalPlays);
        Assert.Equal("stco", track.ChunkOffsetBox);

        // The first image is the only key frame of both tracks: the others are predicted from the image before them
        Assert.Equal([1u], track.SyncSamples);
        var alpha = reader.AlphaTrack;
        Assert.Equal([1u], alpha?.SyncSamples);
        if (transparent)
        {
            Assert.NotNull(alpha);
            Assert.Equal(ReferenceHeif.AlphaAuxiliaryType, alpha.AuxiliaryType);
            Assert.HasCount(durations.Length, alpha.Samples);
            Assert.Equal(("auxl", 1u), (Assert.Single(alpha.References).Type, Assert.Single(Assert.Single(alpha.References).TrackIds)));
        }
        else
        {
            // An opaque image of a pixel format with alpha still has an alpha track in a sequence
            Assert.NotNull(alpha);
        }

        // The samples are in the media data, one after the other, and the first image is also the primary item
        long position = track.Samples[0].Offset - (alpha?.Samples[0].Size ?? 0);
        for (var i = 0; i < durations.Length; i++)
        {
            if (alpha is not null)
            {
                Assert.Equal(position, alpha.Samples[i].Offset);
                position += alpha.Samples[i].Size;
            }

            Assert.Equal(position, track.Samples[i].Offset);
            position += track.Samples[i].Size;
        }

        Assert.Equal(data.Length, position);
        Assert.Equal((track.Samples[0].Offset, (long)track.Samples[0].Size), Assert.Single(reader.PrimaryItem!.Extents));

        using var decoded = Image.Load<Rgba32>(data);
        Assert.HasCount(durations.Length, decoded.Frames);
        Assert.Equal(totalPlays, decoded.Animation?.TotalPlays);
        for (var i = 0; i < durations.Length; i++)
        {
            Assert.Equal(durations[i], decoded.Frames[i].Metadata.Duration);
            var expected = GetBytes(image, i);
            var actual = GetBytes(decoded, i);
            if (compression is AvifCompression.Lossless)
            {
                Assert.Equal(expected, actual);
            }
            else
            {
                for (var j = 0; j < expected.Length; j++)
                {
                    Assert.True(Math.Abs(expected[j] - actual[j]) <= (j % 4 is 3 ? 0 : 24), $"frame {i}, byte {j}: {expected[j]} was decoded as {actual[j]}");
                }
            }
        }
    }

    [Theory]
    [InlineData(AvifCompression.Lossless)]
    [InlineData(AvifCompression.Lossy)]
    public void TheKeyFrameIntervalSelectsTheSyncSamples(AvifCompression compression)
    {
        // The same scene with a square that moves: most of an image is the image before it
        const int FrameCount = 5;
        using var image = CreateSmoothImage(48, 40, transparent: true);
        for (var i = 1; i < FrameCount; i++)
        {
            using var frame = CreateSmoothImage(48, 40, transparent: true);
            image.AppendFrame(frame.Frames[0]);
        }

        for (var i = 0; i < FrameCount; i++)
        {
            var left = 4 + (6 * i);
            image.Frames[i].ProcessPixelBytes(accessor =>
            {
                for (var y = 4; y < 14; y++)
                {
                    var row = accessor.GetRowSpan(y).Slice(4 * left, 4 * 10);
                    for (var x = 0; x < row.Length; x += 4)
                    {
                        row[x] = 250;
                        row[x + 1] = 20;
                        row[x + 2] = 40;
                        row[x + 3] = 255;
                    }
                }
            });
        }

        var sizes = new Dictionary<int, int>();
        foreach (var (interval, expected) in new (int, uint[]?)[] { (0, [1]), (1, null), (2, [1, 3, 5]), (4, [1, 5]), (100, [1]) })
        {
            var data = Encode(image, new AvifEncoder { Compression = compression, Quality = 90, KeyFrameInterval = interval });
            sizes[interval] = data.Length;
            var reader = ReferenceHeif.Parse(data);
            Assert.True(reader.IsSequence);

            // A track without sync sample box has only sync samples
            Assert.Equal(expected, reader.ColorTrack!.SyncSamples);
            Assert.Equal(expected, reader.AlphaTrack!.SyncSamples);

            using var decoded = Image.Load<Rgba32>(data);
            Assert.HasCount(FrameCount, decoded.Frames);
            for (var i = 0; i < FrameCount; i++)
            {
                var expectedBytes = GetBytes(image, i);
                var actual = GetBytes(decoded, i);
                if (compression is AvifCompression.Lossless)
                {
                    Assert.Equal(expectedBytes, actual);
                    continue;
                }

                // Alpha is lossless, and the error of the color samples does not grow from an image to the next one
                double squaredError = 0;
                for (var j = 0; j < expectedBytes.Length; j++)
                {
                    if ((j & 3) is 3)
                    {
                        Assert.Equal(expectedBytes[j], actual[j]);
                        continue;
                    }

                    double difference = expectedBytes[j] - actual[j];
                    squaredError += difference * difference;
                }

                var psnr = 10 * Math.Log10(255.0 * 255.0 * expectedBytes.Length * 3 / 4 / Math.Max(squaredError, 1));
                TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"interval {interval}, frame {i}: {psnr:F2} dB"));
                Assert.True(psnr >= 30, string.Create(CultureInfo.InvariantCulture, $"interval {interval}: the PSNR of frame {i} is {psnr:F2} dB"));
            }
        }

        // The fewer key frames, the smaller the file
        Assert.True(sizes[0] < sizes[4] && sizes[4] < sizes[2] && sizes[2] < sizes[1], string.Join(", ", sizes.Select(pair => $"{pair.Key}: {pair.Value}")));
        Assert.Equal(sizes[0], sizes[100]);
    }

    [Fact]
    public void AnImageSequenceWithoutDurationPlaysOnceOrForever()
    {
        using var image = CreateSmoothImage(8, 8, transparent: false);
        using (var second = CreateSmoothImage(8, 8, transparent: false, phase: 3))
        {
            image.AppendFrame(second.Frames[0]);
        }

        // An edit list gives the duration of one play: an edit without duration is not repeated, so a sequence that repeats
        // forever has no edit list, which is what a reader plays forever
        foreach (var totalPlays in new int?[] { null, 1 })
        {
            image.Animation = new AnimationMetadata { TotalPlays = totalPlays };
            var data = Encode(image, new AvifEncoder());
            var reader = ReferenceHeif.Parse(data);
            foreach (var track in new[] { reader.ColorTrack!, reader.AlphaTrack! })
            {
                Assert.Equal([0u, 0u], track.Samples.Select(sample => sample.Duration));
                if (totalPlays is null)
                {
                    Assert.Null(track.EditList);
                }
                else
                {
                    Assert.NotNull(track.EditList);
                    Assert.False(track.EditList.IsRepeating);
                    Assert.Equal(0ul, Assert.Single(track.EditList.Entries).SegmentDuration);
                }
            }

            using var decoded = Image.Load<Rgba32>(data);
            Assert.HasCount(2, decoded.Frames);
            Assert.Equal(totalPlays, decoded.Animation?.TotalPlays);
            Assert.Equal(GetBytes(image, 1), GetBytes(decoded, 1));
        }

        // A number of plays is the ratio of two durations
        image.Animation = new AnimationMetadata { TotalPlays = 3 };
        Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new AvifEncoder()));
    }

    [Fact]
    public void APlayCountThatTheDurationOfATrackCannotHoldIsRejected()
    {
        // The duration of a track is the duration of all the plays, in 64 bits: 3 x 4,000,000,000 seconds, 2^31 - 1 times
        using var image = CreateSmoothImage(8, 8, transparent: false);
        for (var i = 1; i < 3; i++)
        {
            using var next = CreateSmoothImage(8, 8, transparent: false, phase: i);
            image.AppendFrame(next.Frames[0]);
        }

        foreach (var frame in image.Frames)
        {
            frame.Metadata.Duration = new FrameDuration(4_000_000_000, 1);
        }

        image.Animation = new AnimationMetadata { TotalPlays = int.MaxValue };
        using var stream = new MemoryStream();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new AvifEncoder { Effort = 0 }));
        Assert.Equal((ImageFormat.Avif, "AVIF play count"), (exception.Format, exception.Feature));

        // The largest play count of durations that fit is stored
        foreach (var frame in image.Frames)
        {
            frame.Metadata.Duration = new FrameDuration(1, 1);
        }

        var data = Encode(image, new AvifEncoder { Effort = 0 });
        Assert.Equal(3ul * int.MaxValue, ReferenceHeif.Parse(data).ColorTrack!.Duration);
        using var decoded = Image.Load(data);
        Assert.Equal(int.MaxValue, decoded.Animation?.TotalPlays);
    }

    [Fact]
    public void AnImageSequenceNeedsASeekableStreamAndTheNumberOfItsFrames()
    {
        using var image = CreateSmoothImage(8, 8, transparent: false);
        using (var second = CreateSmoothImage(8, 8, transparent: false, phase: 3))
        {
            image.AppendFrame(second.Frames[0]);
        }

        using var stream = new TestOutputStream();
        Assert.Equal("stream", Assert.Throws<ArgumentException>(() => image.Save(stream, new AvifEncoder())).ParamName);
        Assert.Equal(0, stream.BytesWritten);

        using var seekable = new MemoryStream();
        Assert.Throws<ArgumentException>(() => Image.CreateWriter<Rgba32>(seekable, new ImageWriterOptions(8, 8) { Encoder = new AvifEncoder() }));
    }

    /// <summary>
    /// The common time scale of the durations has 32 bits, but the longest duration needs more with it: the error is the one
    /// of the image that makes the time scale too fine, and the durations rounded to microseconds fit.
    /// </summary>
    [Theory]
    [InlineData("60/1,1/90000,1/1001", 2, "60000000,11,999")]
    [InlineData("1/90000,1/1001,60/1", 2, "11,999,60000000")]
    [InlineData("100/1,1/100000007", 1, "100000000,0")]
    [InlineData("4294/1,1/2000003", 1, "4294000000,0")]
    public void TheLongestDurationMustFitTheCommonTimeScale(string text, int invalidFrame, string expectedDurations)
    {
        FrameDuration[] durations = [.. text.Split(',').Select(value => value.Split('/')).Select(parts => new FrameDuration(long.Parse(parts[0], CultureInfo.InvariantCulture), long.Parse(parts[1], CultureInfo.InvariantCulture)))];
        using var image = CreateSmoothImage(8, 8, transparent: false);
        for (var i = 1; i < durations.Length; i++)
        {
            using var frame = CreateSmoothImage(8, 8, transparent: false, phase: i);
            image.AppendFrame(frame.Frames[0]);
        }

        for (var i = 0; i < durations.Length; i++)
        {
            image.Frames[i].Metadata.Duration = durations[i];
        }

        using var stream = new MemoryStream();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new AvifEncoder()));
        Assert.Equal("AVIF frame duration range", exception.Feature);
        Assert.Contains("AvifEncoder.DurationRounding", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, stream.Length);

        // The writer gets the images one at a time
        using (var writer = Image.CreateWriter<Rgba32>(new MemoryStream(), new ImageWriterOptions(8, 8) { Encoder = new AvifEncoder(), ExpectedFrameCount = durations.Length }))
        {
            for (var i = 0; i < invalidFrame; i++)
            {
                writer.WriteFrame(image.Frames[i]);
            }

            Assert.Equal("AVIF frame duration range", Assert.Throws<UnsupportedImageFeatureException>(() => writer.WriteFrame(image.Frames[invalidFrame])).Feature);
        }

        var expected = expectedDurations.Split(',').Select(value => uint.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        var encoder = new AvifEncoder { DurationRounding = FrameDurationRounding.RoundToNearest };
        using var written = new MemoryStream();
        using (var writer = Image.CreateWriter<Rgba32>(written, new ImageWriterOptions(8, 8) { Encoder = encoder, ExpectedFrameCount = durations.Length }))
        {
            for (var i = 0; i < durations.Length; i++)
            {
                writer.WriteFrame(image.Frames[i]);
            }

            writer.Complete();
        }

        foreach (var data in new[] { Encode(image, encoder), written.ToArray() })
        {
            var track = Assert.NotNull(ReferenceHeif.Parse(data).ColorTrack);
            Assert.Equal(1_000_000u, track.Timescale);
            Assert.Equal(expected, track.Samples.Select(sample => sample.Duration));
        }
    }

    [Fact]
    public void DurationsWithoutACommonTimeScaleNeedARoundingPolicy()
    {
        // 1/4294967291 and 1/4294967279 (two primes below 2^32) have no common time scale of 32 bits
        using var image = CreateSmoothImage(8, 8, transparent: false);
        using (var second = CreateSmoothImage(8, 8, transparent: false, phase: 3))
        {
            image.AppendFrame(second.Frames[0]);
        }

        image.Frames[0].Metadata.Duration = new FrameDuration(1, 4294967291);
        image.Frames[1].Metadata.Duration = new FrameDuration(1073741820, 4294967279);
        using var stream = new MemoryStream();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new AvifEncoder()));
        Assert.Equal("AVIF frame duration precision", exception.Feature);
        Assert.Equal(0, stream.Length);

        // Rounded to microseconds: 0 and 250,000 (0.25 s)
        var data = Encode(image, new AvifEncoder { DurationRounding = FrameDurationRounding.RoundToNearest });
        var track = ReferenceHeif.Parse(data).ColorTrack;
        Assert.Equal(1_000_000u, track!.Timescale);
        Assert.Equal([0u, 250_000u], track.Samples.Select(sample => sample.Duration));
    }

    [Fact]
    public void AGainMapIsWrittenAsAToneMapItem()
    {
        using var image = CreateSmoothImage(48, 32, transparent: false);
        using var gainMap = CreateSmoothImage(24, 16, transparent: false, phase: 3);
        var metadata = new GainMapMetadata(0, 2.5, [new GainMapChannel(-0.5, 2.5, gamma: 1, baseOffset: 1.0 / 64, alternateOffset: 1.0 / 64)]);
        var data = Encode(image, new AvifEncoder { GainMap = new GainMap(gainMap, metadata) });

        // A hidden gain map item, and a tone map item derived from the primary item and the gain map, offered with the
        // primary item as an alternative ('altr' group) and announced by the 'tmap' brand
        var file = ReferenceHeif.Parse(data);
        Assert.True(file.HasBrand("tmap"));
        var primary = Assert.NotNull(file.PrimaryItem);
        var toneMap = Assert.Single(file.Items, item => item.Type is "tmap");
        Assert.False(toneMap.IsHidden);
        Assert.Equal((48L, 32L), toneMap.Size);
        var derivation = Assert.Single(file.ItemReferences, reference => reference.Type is "dimg");
        Assert.Equal(toneMap.Id, derivation.FromItemId);
        Assert.Equal(primary.Id, derivation.ToItemIds[0]);
        var gainMapItem = Assert.NotNull(file.FindItem(derivation.ToItemIds[1]));
        Assert.Equal("av01", gainMapItem.Type);
        Assert.True(gainMapItem.IsHidden);
        Assert.Equal((24L, 16L), gainMapItem.Size);
        var toneMapData = file.ReadItemData(toneMap);
        Assert.Equal(0, toneMapData[0]);
        Assert.Equal(metadata, GainMapMetadataReader.ReadIso(toneMapData.AsSpan(1), ImageFormat.Avif));
        // The 'altr' box: its type, its version and flags, the identifier of the group, the number of entities, the entities
        var group = data.AsSpan().IndexOf("altr"u8);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(group + 12)));
        Assert.Equal(toneMap.Id, BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(group + 16)));
        Assert.Equal(primary.Id, BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(group + 20)));

        // The primary image is the one written without gain map, and the gain map image is lossless like it
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(GetBytes(image), GetBytes(decoded));
        var images = AuxiliaryImageCollection.Load(data);
        var written = Assert.Single(images);
        Assert.Equal(AuxiliaryImageKind.GainMap, written.Kind);
        Assert.Equal(metadata, written.GainMapMetadata);
        using var decodedGainMap = written.Decode<Rgba32>();
        Assert.Equal(GetBytes(gainMap), GetBytes(decodedGainMap));
        using var rendition = images.DecodeHdr(2.5);
        using var expected = metadata.Apply(image, gainMap, 2.5);
        var expectedPixels = new RgbaFloat[48 * 32];
        var actualPixels = new RgbaFloat[48 * 32];
        expected.Frames[0].CopyPixelDataTo(expectedPixels);
        rendition.Frames[0].CopyPixelDataTo(actualPixels);
        Assert.Equal(expectedPixels, actualPixels);
    }

    [Fact]
    public void AGainMapInTheColorSpaceOfTheAlternateRenditionMatchesLibavif()
    {
        // The images of a file of libavif 1.3.0 whose gain map applies in BT.2020, written again losslessly with the color
        // description of the alternate rendition on the gain map image: the rendition is the reference of the original file
        // (ISO 21496-1 evaluated with numpy on the planes libavif decodes)
        const string Directory = "tests/Meziantou.Framework.Imaging.Avif.Tests/GainMaps/";
        var source = AuxiliaryImageCollection.Load(GainMapTestFiles.Read(Directory + "gainmap-bt2020-alternate.avif"));
        var sourceGainMap = Assert.NotNull(source.GainMapImage);
        var metadata = Assert.NotNull(sourceGainMap.GainMapMetadata);
        Assert.False(metadata.UseBaseColorSpace);
        using var baseImage = Image.Load(GainMapTestFiles.Read(Directory + "gainmap-bt2020-alternate.avif"));
        using var gainMap = sourceGainMap.Decode();
        gainMap.Metadata.Cicp = new CicpColorDescription(9, 16, 9, fullRange: true);
        var data = Encode(baseImage, new AvifEncoder { GainMap = new GainMap(gainMap, metadata) });

        var toneMap = Assert.Single(ReferenceHeif.Parse(data).Items, item => item.Type is "tmap");
        Assert.Equal(9, toneMap.Nclx?.ColorPrimaries);
        var images = AuxiliaryImageCollection.Load(data);
        using var rendition = images.DecodeHdr(hdrHeadroom: 5);
        Assert.Equal(new CicpColorDescription(9, 8, 0, fullRange: true), rendition.Metadata.Cicp);
        GainMapTestFiles.AssertClose(rendition, GainMapTestFiles.ReadHalfFloats(Directory + "gainmap-bt2020-alternate.reference.f16"), channels: 3, tolerance: 0.05, medianTolerance: 0.002, context: "written again");
    }

    [Fact]
    public void TheProfileOfTheAlternateRenditionTellsItsPrimaries()
    {
        // The gain map image has an ICC profile instead of a CICP description: the tone map item gets it, and the rendition
        // is the one of the primaries that the profile has
        using var image = CreateSmoothImage(48, 32, transparent: false);
        using var gainMap = CreateSmoothImage(24, 16, transparent: false, phase: 3);
        var metadata = new GainMapMetadata(0, 2.5, [new GainMapChannel(-0.5, 2.5, 1, 1.0 / 64, 1.0 / 64)], useBaseColorSpace: false);
        gainMap.Metadata.Cicp = new CicpColorDescription(12, 13, 0, fullRange: true);
        using var expected = Render();
        Assert.Equal(new CicpColorDescription(12, 8, 0, fullRange: true), expected.Metadata.Cicp);

        gainMap.Metadata.Cicp = null;
        gainMap.Metadata.IccProfile = IccProfile.DisplayP3;
        using var fromProfile = Render();
        Assert.Equal(expected.Metadata.Cicp, fromProfile.Metadata.Cicp);
        Assert.Equal(GetPixels(expected), GetPixels(fromProfile));

        // Both: a description that does not specify the primaries leaves them to the profile
        gainMap.Metadata.Cicp = new CicpColorDescription(2, 13, 0, fullRange: true);
        using var fromBoth = Render();
        Assert.Equal(GetPixels(expected), GetPixels(fromBoth));

        gainMap.Metadata.IccProfile = null;
        Assert.Throws<UnsupportedImageFeatureException>(Render);

        Image<RgbaFloat> Render() => AuxiliaryImageCollection.Load(Encode(image, new AvifEncoder { GainMap = new GainMap(gainMap, metadata) })).DecodeHdr(2.5);

        static RgbaFloat[] GetPixels(Image<RgbaFloat> image)
        {
            var pixels = new RgbaFloat[image.Width * image.Height];
            image.Frames[0].CopyPixelDataTo(pixels);
            return pixels;
        }
    }

    [Fact]
    public async Task AGainMapKeepsTheOtherItemsOfTheImage()
    {
        // Alpha, EXIF, XMP and a grid: the items of the primary image move with the new boxes
        using var image = CreateSmoothImage(160, 96, transparent: true);
        image.Metadata.ExifProfile = new ExifProfile(new MetadataBlob([(byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0]));
        image.Metadata.XmpProfile = new XmpProfile(new MetadataBlob("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8));
        using var gainMap = CreateSmoothImage(40, 24, transparent: false);
        var metadata = new GainMapMetadata(0, 1, [new GainMapChannel(0, 1, 1, 0, 0)]);
        var encoder = new AvifEncoder { GridTileSize = new Size(64, 64), GainMap = new GainMap(gainMap, metadata) };
        var data = Encode(image, encoder);

        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(GetBytes(image), GetBytes(decoded));
        Assert.Equal(image.Metadata.XmpProfile.Data, decoded.Metadata.XmpProfile?.Data);
        Assert.NotNull(decoded.Metadata.ExifProfile);
        var file = ReferenceHeif.Parse(data);
        Assert.Equal("grid", file.PrimaryItem?.Type);
        Assert.NotNull(file.AlphaItem);
        var written = Assert.Single(AuxiliaryImageCollection.Load(data));
        Assert.Equal(new Size(40, 24), written.Size);
        using var decodedGainMap = written.Decode<Rgba32>();
        Assert.Equal(GetBytes(gainMap), GetBytes(decodedGainMap));

        using var stream = new MemoryStream();
        await image.SaveAsync(stream, encoder, XunitCancellationToken);
        Assert.Equal(data, stream.ToArray());
    }

    /// <summary>
    /// The gain map covers the stored pixels: its item has the orientation of the image, and the tone map item the size of the
    /// stored pixels, then the size of the image that is presented when it is another one (libavif reads the first size, and
    /// ImageIO the last one).
    /// </summary>
    [Theory]
    [InlineData(ExifOrientation.TopLeft, null, 1, 1)]
    [InlineData(ExifOrientation.TopRight, null, 1, 1)]
    [InlineData(ExifOrientation.BottomRight, null, 1, 1)]
    [InlineData(ExifOrientation.BottomLeft, null, 1, 1)]
    [InlineData(ExifOrientation.LeftTop, null, 1, 1)]
    [InlineData(ExifOrientation.RightTop, null, 1, 1)]
    [InlineData(ExifOrientation.RightBottom, null, 1, 1)]
    [InlineData(ExifOrientation.LeftBottom, null, 1, 1)]
    [InlineData(ExifOrientation.TopLeft, "0,0,32,16", 4, 4)]
    [InlineData(ExifOrientation.TopLeft, "16,8,32,16", 4, 4)]
    [InlineData(ExifOrientation.BottomRight, "4,4,32,16", 4, 2)]
    [InlineData(ExifOrientation.RightTop, "16,4,32,24", 4, 4)]
    [InlineData(ExifOrientation.LeftTop, "7,3,5,9", 1, 1)]
    [InlineData(ExifOrientation.LeftBottom, "0,0,64,32", 4, 4)]
    public void AGainMapIsPresentedLikeTheImage(ExifOrientation orientation, string? apertureText, int horizontalScale, int verticalScale)
    {
        using var image = CreateImage(64, 32, seed: 71, transparent: false);
        using var gainMap = CreateImage(64 / horizontalScale, 32 / verticalScale, seed: 72, transparent: false);
        image.Metadata.Orientation = orientation;

        // The gain map covers the stored pixels: an orientation of its own is not written
        gainMap.Metadata.Orientation = ExifOrientation.BottomLeft;
        Rectangle? aperture = null;
        if (apertureText?.Split(',').Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray() is [var x, var y, var width, var height])
        {
            aperture = new Rectangle(x, y, width, height);
        }

        var metadata = new GainMapMetadata(0, 3, [new GainMapChannel(0, 3, 1, 1.0 / 64, 1.0 / 64)]);
        var data = Encode(image, new AvifEncoder { CleanAperture = aperture, GainMap = new GainMap(gainMap, metadata) });

        var file = ReferenceHeif.Parse(data);
        var primary = Assert.NotNull(file.PrimaryItem);
        var toneMap = Assert.Single(file.Items, item => item.Type == "tmap");
        var gainMapItem = Assert.NotNull(file.FindItem(Assert.Single(file.ItemReferences, reference => reference.FromItemId == toneMap.Id).ToItemIds[1]));
        Assert.Equal(GetTransformations(primary, "irot", "imir"), GetTransformations(gainMapItem, "irot", "imir"));
        Assert.Empty(GetTransformations(toneMap, "clap", "irot", "imir"));

        var presentedPart = aperture ?? new Rectangle(0, 0, 64, 32);
        var presented = orientation >= ExifOrientation.LeftTop ? (presentedPart.Height, presentedPart.Width) : (presentedPart.Width, presentedPart.Height);
        var expectedSizes = presented == (64, 32) ? [(64, 32)] : new[] { (64, 32), presented };
        Assert.Equal(expectedSizes, toneMap.Associations.Where(association => association.Property.Type == "ispe").Select(association => ReadSize(association.Property)));

        // The part of the gain map that the readers show is the one of the image
        var gainMapPart = new Rectangle(presentedPart.X / horizontalScale, presentedPart.Y / verticalScale, presentedPart.Width / horizontalScale, presentedPart.Height / verticalScale);
        var written = Assert.NotNull(AuxiliaryImageCollection.Load(data).GainMapImage);
        Assert.Equal(metadata, written.GainMapMetadata);
        using var decodedGainMap = written.Decode<Rgba32>();
        using var expectedGainMap = gainMap.Clone();
        expectedGainMap.Crop(gainMapPart, XunitCancellationToken);
        decodedGainMap.Metadata.Orientation = expectedGainMap.Metadata.Orientation = ExifOrientation.TopLeft;
        Assert.Equal(GetBytes(expectedGainMap), GetBytes(decodedGainMap));

        // The rendition is the one of the images whose pixels are cropped
        using var expectedImage = image.Clone();
        expectedImage.Crop(presentedPart, XunitCancellationToken);
        using var expectedRendition = AuxiliaryImageCollection.Load(Encode(expectedImage, new AvifEncoder { GainMap = new GainMap(expectedGainMap, metadata) })).DecodeHdr(3);
        using var rendition = AuxiliaryImageCollection.Load(data).DecodeHdr(3);
        Assert.Equal((expectedRendition.Width, expectedRendition.Height, expectedRendition.Metadata.Orientation), (rendition.Width, rendition.Height, rendition.Metadata.Orientation));
        Assert.Equal(GetFloats(expectedRendition), GetFloats(rendition));

        static RgbaFloat[] GetFloats(Image<RgbaFloat> image)
        {
            var pixels = new RgbaFloat[image.Width * image.Height];
            image.Frames[0].CopyPixelDataTo(pixels);
            return pixels;
        }

        static (string Type, byte[] Payload)[] GetTransformations(ReferenceHeif.Item item, params string[] types)
            => [.. item.Associations.Where(association => types.Contains(association.Property.Type, StringComparer.Ordinal)).Select(association => (association.Property.Type, association.Property.Payload.ToArray()))];

        static (int Width, int Height) ReadSize(ReferenceHeif.Property property)
            => ((int)BinaryPrimitives.ReadUInt32BigEndian(property.Payload.Span[4..]), (int)BinaryPrimitives.ReadUInt32BigEndian(property.Payload.Span[8..]));
    }

    [Fact]
    public void TheCleanApertureMustSelectWholeSamplesOfTheGainMap()
    {
        using var image = CreateImage(64, 32, seed: 73, transparent: false);
        using var gainMap = CreateImage(16, 8, seed: 74, transparent: false);
        var settings = new GainMap(gainMap, new GainMapMetadata(0, 3, [new GainMapChannel(0, 3, 1, 1.0 / 64, 1.0 / 64)]));
        foreach (var aperture in new[] { new Rectangle(2, 0, 32, 16), new Rectangle(0, 2, 32, 16), new Rectangle(0, 0, 30, 16), new Rectangle(0, 0, 32, 15) })
        {
            Assert.Equal("Clean aperture between gain map samples", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new AvifEncoder { CleanAperture = aperture, GainMap = settings })).Feature);
        }

        // The error of an aperture outside the image is the one of an image without a gain map
        var outside = new Rectangle(40, 0, 32, 16);
        var expected = Assert.Throws<ArgumentException>(() => { _ = Encode(image, new AvifEncoder { CleanAperture = outside }); });
        var actual = Assert.Throws<ArgumentException>(() => { _ = Encode(image, new AvifEncoder { CleanAperture = outside, GainMap = settings }); });
        Assert.Equal(expected.Message, actual.Message);
    }

    [Fact]
    public void AGainMapNeedsAStillImageAndAnOpaqueGainMapImage()
    {
        using var image = CreateSmoothImage(16, 16, transparent: false);
        using var transparent = CreateSmoothImage(16, 16, transparent: true);
        var metadata = new GainMapMetadata(0, 1, [new GainMapChannel(0, 1, 1, 0, 0)]);
        Assert.Equal("Gain map with alpha", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(image, new AvifEncoder { GainMap = new GainMap(transparent, metadata) })).Feature);

        using var animation = CreateSmoothImage(16, 16, transparent: false);
        animation.AppendFrame();
        Assert.Equal("Gain map with an animation", Assert.Throws<UnsupportedImageFeatureException>(() => Encode(animation, new AvifEncoder { GainMap = new GainMap(image, metadata) })).Feature);
    }

    // A copy of an image whose operations use up to that many workers
    private static Image<Rgba32> WithWorkers(Image<Rgba32> image, int workers)
    {
        var pixels = new Rgba32[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        return Image.ImportPixelData<Rgba32>(pixels, image.Width, image.Height, configuration: new ImageConfiguration { MaxDegreeOfParallelism = workers });
    }

    private static byte[] Encode(Image image, AvifEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);

        return stream.ToArray();
    }

    // The file, and the number of AV1 tiles of its frames: workers code the tiles 0 to n - 1 of a frame that has several,
    // and the calling thread codes a frame of one tile on its own
    private static (byte[] Data, int Tiles) EncodeCountingTiles(Image<Rgba32> image, AvifEncoder encoder)
    {
        using var withWorkers = WithWorkers(image, 16);
        var tiles = new HashSet<int>();
        var gate = new Lock();
        Av1TileWorkers.TestTileStarting = tile =>
        {
            lock (gate)
            {
                tiles.Add(tile);
            }
        };
        try
        {
            var data = Encode(withWorkers, encoder);
            return (data, Math.Max(tiles.Count, 1));
        }
        finally
        {
            Av1TileWorkers.TestTileStarting = null;
        }
    }
}
