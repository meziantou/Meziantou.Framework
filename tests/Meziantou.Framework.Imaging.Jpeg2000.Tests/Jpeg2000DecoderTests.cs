using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Jpeg2000;
using Meziantou.Framework.Imaging.TestHarness.Streams;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// JPEG 2000 identification and decoding, on codestreams and files written by the reference tools
/// (<see cref="Jpeg2000TestFiles"/>) and on JP2 files assembled around these codestreams: the main header, the samples,
/// the channels, the metadata boxes, truncation and limits.
/// </summary>
public sealed class Jpeg2000DecoderTests
{
    public static TheoryData<string, int, int, PixelFormat, ImageColorModel, int, bool> Headers => new()
    {
        { nameof(Jpeg2000TestFiles.Gray), 5, 3, PixelFormat.Gray8, ImageColorModel.Grayscale, 8, false },
        { nameof(Jpeg2000TestFiles.Rgb), 5, 3, PixelFormat.Rgb24, ImageColorModel.Rgb, 8, false },
        { nameof(Jpeg2000TestFiles.RgbaFile), 5, 3, PixelFormat.Rgba32, ImageColorModel.Rgba, 8, true },
        { nameof(Jpeg2000TestFiles.GrayAlpha), 5, 3, PixelFormat.La16, ImageColorModel.GrayscaleAlpha, 8, true },
        { nameof(Jpeg2000TestFiles.Gray16), 5, 3, PixelFormat.Gray16, ImageColorModel.Grayscale, 16, false },
        { nameof(Jpeg2000TestFiles.Rgb16File), 5, 3, PixelFormat.Rgb48, ImageColorModel.Rgb, 16, false },
        { nameof(Jpeg2000TestFiles.RgbIrreversible), 5, 3, PixelFormat.Rgb24, ImageColorModel.Rgb, 8, false },
        { nameof(Jpeg2000TestFiles.Tiled), 13, 11, PixelFormat.Rgb24, ImageColorModel.Rgb, 8, false },
        { nameof(Jpeg2000TestFiles.Subsampled), 6, 4, PixelFormat.Rgb24, ImageColorModel.YCbCr, 8, false },
        { nameof(Jpeg2000TestFiles.Gray4), 5, 3, PixelFormat.Gray8, ImageColorModel.Grayscale, 4, false },
        { nameof(Jpeg2000TestFiles.Gray12), 5, 3, PixelFormat.Gray16, ImageColorModel.Grayscale, 12, false },
        { nameof(Jpeg2000TestFiles.HighThroughputGray), 5, 3, PixelFormat.Gray8, ImageColorModel.Grayscale, 8, false },
        { nameof(Jpeg2000TestFiles.HighThroughputRgb), 5, 3, PixelFormat.Rgb24, ImageColorModel.Rgb, 8, false },
        { nameof(Jpeg2000TestFiles.HighThroughputLayers), 7, 6, PixelFormat.Gray8, ImageColorModel.Grayscale, 8, false },
        { nameof(Jpeg2000TestFiles.Signed), 5, 3, PixelFormat.Gray8, ImageColorModel.Grayscale, 8, false },
        { nameof(Jpeg2000TestFiles.SignedGray12), 5, 3, PixelFormat.Gray16, ImageColorModel.Grayscale, 12, false },
        { nameof(Jpeg2000TestFiles.SignedRgb), 5, 3, PixelFormat.Rgb24, ImageColorModel.Rgb, 8, false },
    };

    public static TheoryData<string> Files =>
    [
        nameof(Jpeg2000TestFiles.Gray),
        nameof(Jpeg2000TestFiles.Rgb),
        nameof(Jpeg2000TestFiles.RgbaFile),
        nameof(Jpeg2000TestFiles.GrayAlpha),
        nameof(Jpeg2000TestFiles.Gray16),
        nameof(Jpeg2000TestFiles.Rgb16File),
        nameof(Jpeg2000TestFiles.RgbIrreversible),
        nameof(Jpeg2000TestFiles.Tiled),
        nameof(Jpeg2000TestFiles.Subsampled),
        nameof(Jpeg2000TestFiles.Gray4),
        nameof(Jpeg2000TestFiles.Gray12),
        nameof(Jpeg2000TestFiles.HighThroughputGray),
        nameof(Jpeg2000TestFiles.HighThroughputRgb),
        nameof(Jpeg2000TestFiles.HighThroughputLayers),
        nameof(Jpeg2000TestFiles.Signed),
        nameof(Jpeg2000TestFiles.SignedGray12),
        nameof(Jpeg2000TestFiles.SignedRgb),
    ];

    public static TheoryData<string> LosslessEightBitFiles =>
    [
        nameof(Jpeg2000TestFiles.Gray),
        nameof(Jpeg2000TestFiles.Rgb),
        nameof(Jpeg2000TestFiles.RgbaFile),
        nameof(Jpeg2000TestFiles.GrayAlpha),
        nameof(Jpeg2000TestFiles.Tiled),
        nameof(Jpeg2000TestFiles.HighThroughputGray),
        nameof(Jpeg2000TestFiles.HighThroughputRgb),
    ];

    [Theory]
    [MemberData(nameof(Headers))]
    public void IdentifyReadsTheMainHeader(string file, int width, int height, PixelFormat pixelFormat, ImageColorModel colorModel, int bitsPerComponent, bool hasAlpha)
    {
        var data = GetFile(file);
        Assert.Equal(ImageFormat.Jpeg2000, Image.DetectFormat(data));
        foreach (var mode in new[] { ImageIdentifyMode.Header, ImageIdentifyMode.FullScan })
        {
            var info = Image.Identify(data, new ImageIdentifyOptions { Mode = mode });
            Assert.Equal(ImageFormat.Jpeg2000, info.Format);
            Assert.Equal(ImageFormat.Jpeg2000, info.Metadata.SourceFormat);
            Assert.Equal((width, height), (info.Width, info.Height));
            Assert.Equal(pixelFormat, info.PixelFormat);
            Assert.Equal(colorModel, info.ColorModel);
            Assert.Equal(bitsPerComponent, info.BitsPerComponent);
            Assert.Equal(hasAlpha, info.MayHaveTransparency);
            Assert.Equal(1, info.FrameCount);
            Assert.False(info.IsAnimated);
            Assert.False(info.HasPosterFrame);
            Assert.Null(info.Animation);
            Assert.Null(info.Metadata.IccProfile);
            Assert.Null(info.Metadata.Cicp);
            Assert.Equal(mode, info.IdentifyMode);
        }
    }

    [Theory]
    [MemberData(nameof(LosslessEightBitFiles))]
    public void LosslessEightBitFilesDecodeToTheSamplesGivenToTheEncoder(string file)
    {
        using var image = Image.Load(GetFile(file));
        var pixels = GetBytes(image);

        // The gray level and its opacity of each pixel are a La16 pixel: every format stores the samples as they are
        Assert.Equal(Jpeg2000TestFiles.GetPattern8(pixels.Length), pixels);
    }

    [Fact]
    public void LosslessSixteenBitFilesDecodeToTheSamplesGivenToTheEncoder()
    {
        using (var gray = Image.Load(Jpeg2000TestFiles.Gray16))
        {
            Assert.Equal(PixelFormat.Gray16, gray.PixelFormat);
            Assert.Equal(Jpeg2000TestFiles.GetPattern16(15), GetWords(gray));
        }

        // 16-bit RGB without opacity is Rgb48
        using var color = Image.Load(Jpeg2000TestFiles.Rgb16File);
        Assert.Equal(PixelFormat.Rgb48, color.PixelFormat);
        Assert.Equal(Jpeg2000TestFiles.GetPattern16(45), GetWords(color));
    }

    [Fact]
    public void OtherBitDepthsAreScaledExactly()
    {
        // 4 bits become 8 bits and 12 bits become 16 bits: (v * targetMax + max / 2) / max
        using (var four = Image.Load(Jpeg2000TestFiles.Gray4))
        {
            var expected = new byte[15];
            for (var i = 0; i < 15; i++)
            {
                expected[i] = (byte)(((((i * 7) + 3) % 16) * 255 + 7) / 15);
            }

            Assert.Equal(PixelFormat.Gray8, four.PixelFormat);
            Assert.Equal(expected, GetBytes(four));
        }

        using var twelve = Image.Load(Jpeg2000TestFiles.Gray12);
        var words = new ushort[15];
        for (var i = 0; i < 15; i++)
        {
            words[i] = (ushort)(((((i * 331) + 5) % 4096) * 65535 + 2047) / 4095);
        }

        Assert.Equal(PixelFormat.Gray16, twelve.PixelFormat);
        Assert.Equal(words, GetWords(twelve));
    }

    [Fact]
    public void ScaleTablesGiveTheScaledValueOfEverySample()
    {
        // The row writer scales through a table when the image has enough pixels: every depth below the 8-bit and 16-bit
        // targets, every value of the depth
        foreach (var targetMax in new[] { (int)byte.MaxValue, ushort.MaxValue })
        {
            for (var precision = 1; precision < (targetMax == byte.MaxValue ? 8 : 16); precision++)
            {
                var count = 1 << precision;
                var expected = new int[count];
                for (var value = 0; value < count; value++)
                {
                    expected[value] = (int)((((long)value * targetMax) + ((count - 1) / 2)) / (count - 1));
                }

                var divided = Enumerable.Range(0, count).ToArray();
                Jpeg2000RowWriter.Scale(divided, precision, targetMax);
                var table = new ushort[count];
                Jpeg2000RowWriter.BuildScaleTable(table, precision, targetMax);
                var tabulated = Enumerable.Range(0, count).ToArray();
                Jpeg2000RowWriter.Scale(tabulated, table);
                Assert.Equal(expected, divided, message: $"{precision} bits to {targetMax}, division");
                Assert.Equal(expected, tabulated, message: $"{precision} bits to {targetMax}, table");
            }
        }
    }

    [Fact]
    public void SubsampledColumnsTakeTheSampleUnderEachPixel()
    {
        // The pixel at the column x of the reference grid takes the sample floor(x / XRsiz) of the tile-component, clamped
        // to its first and last samples
        for (var subsampling = 1; subsampling <= 5; subsampling++)
        {
            for (var left = 0L; left <= 13; left++)
            {
                for (var width = 1; width <= 23; width++)
                {
                    var first = (left + subsampling - 1) / subsampling;
                    var end = (left + width + subsampling - 1) / subsampling;
                    for (var x0 = Math.Max(0, first - 1); x0 <= first + 1; x0++)
                    {
                        for (var sampleCount = 1; sampleCount <= end - first + 1; sampleCount++)
                        {
                            var samples = Enumerable.Range(100, sampleCount).ToArray();
                            var expected = new int[width];
                            for (var i = 0; i < width; i++)
                            {
                                expected[i] = samples[(int)(Math.Clamp((left + i) / subsampling, x0, x0 + sampleCount - 1) - x0)];
                            }

                            var actual = new int[width];
                            Jpeg2000RowWriter.ReplicateColumns(samples, actual, left, subsampling, x0);
                            Assert.Equal(expected, actual, message: $"XRsiz {subsampling}, left {left}, width {width}, x0 {x0}, {sampleCount} samples");
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void IrreversibleFilesDecodeToTheSamplesOfTheReferenceDecoders()
    {
        // The file is coded at its full rate with the 9-7 filter: what it lost is at most two levels. The expectation is
        // what opj_decompress and FFmpeg both decode from it, as the difference from the samples given to the encoder
        ReadOnlySpan<sbyte> differences = [0, 1, 0, 0, -1, 1, 0, 0, 1, 1, 0, 0, -1, 0, -1, -1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0, 0, 0, 0, 1, 1, 0, 0, -2, 0, 0];
        using var image = Image.Load(Jpeg2000TestFiles.RgbIrreversible);
        var pixels = GetBytes(image);
        var expected = Jpeg2000TestFiles.GetPattern8(45);
        for (var i = 0; i < expected.Length; i++)
        {
            // The irreversible path is compared with a tolerance of one level: its arithmetic is not the one of the references
            Assert.True(Math.Abs(pixels[i] - (expected[i] + differences[i])) <= 1, $"sample {i}: expected {expected[i] + differences[i]}, got {pixels[i]}");
        }
    }

    [Fact]
    public void SubsampledChrominancesAreReplicatedAndConvertedToRgb()
    {
        // Three components whose last two are sub-sampled alike are a luminance and two chrominances (sYCC). The
        // expectation follows the documented conversion, computed here with decimal numbers
        using var image = Image.Load(Jpeg2000TestFiles.Subsampled);
        Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
        var pixels = GetBytes(image);
        var luminance = Jpeg2000TestFiles.GetPattern8(24);
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                var chrominanceIndex = ((y / 2) * 3) + (x / 2);
                var blueDifference = (((chrominanceIndex * 53) + 7) % 256) - 128;
                var redDifference = (((chrominanceIndex * 71) + 19) % 256) - 128;
                decimal luma = luminance[(y * 6) + x];
                var red = Round(luma + (91881m * redDifference / 65536m));
                var green = Round(luma - (22553m * blueDifference / 65536m) - (46802m * redDifference / 65536m));
                var blue = Round(luma + (116130m * blueDifference / 65536m));
                Assert.Equal([red, green, blue], pixels.AsSpan(((y * 6) + x) * 3, 3).ToArray(), message: $"pixel ({x}, {y})");
            }
        }

        static byte Round(decimal value) => (byte)Math.Clamp(Math.Floor(value + 0.5m), 0, 255);
    }

    [Fact]
    public void PixelsAtTheEdgeOfATileTakeTheChrominancesOfTheTileBefore()
    {
        // The tiles of 5x3 pixels start at odd columns and rows: their first pixels are covered by a chrominance sample of
        // the tile before, and the last tiles, one pixel wide or high, hold none
        var data = Jpeg2000TestFiles.SubsampledTiles;
        var expected = new byte[16 * 10 * 3];
        var luminance = Jpeg2000TestFiles.GetPattern8(160);
        for (var y = 0; y < 10; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var chrominanceIndex = ((y / 2) * 8) + (x / 2);
                var blueDifference = (((chrominanceIndex * 53) + 7) % 256) - 128;
                var redDifference = (((chrominanceIndex * 71) + 19) % 256) - 128;
                decimal luma = luminance[(y * 16) + x];
                expected[((y * 16) + x) * 3] = Round(luma + (91881m * redDifference / 65536m));
                expected[(((y * 16) + x) * 3) + 1] = Round(luma - (22553m * blueDifference / 65536m) - (46802m * redDifference / 65536m));
                expected[(((y * 16) + x) * 3) + 2] = Round(luma + (116130m * blueDifference / 65536m));
            }
        }

        using var full = Image.Load(data);
        Assert.Equal(expected, GetBytes(full));

        // The tiles may be in any order in the codestream
        using var reversed = Image.Load(ReverseTiles(data));
        Assert.Equal(expected, GetBytes(reversed));

        // The conversion to another pixel format goes through the same rows
        using var converted = Image.Load<Rgba32>(data);
        for (var i = 0; i < 160; i++)
        {
            Assert.Equal(new Rgba32(expected[3 * i], expected[(3 * i) + 1], expected[(3 * i) + 2], 255), converted.Frames[0][i % 16, i / 16]);
        }

        // At 1/2, the tiles are 2 or 3 pixels wide: OpenJPEG rounds the conversion of the colors differently
        using var half = Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 2 });
        Assert.Equal(new Size(8, 5), half.Size);
        Assert.True(GetBytes(half).Zip(Jpeg2000TestFiles.SubsampledTilesHalfSize, (a, b) => Math.Abs(a - b)).Max() <= 1, "The image decoded at 1/2 of its size is not the one of OpenJPEG.");

        static byte Round(decimal value) => (byte)Math.Clamp(Math.Floor(value + 0.5m), 0, 255);

        static byte[] ReverseTiles(byte[] codestream)
        {
            // Every tile has one tile-part, whose length is after the index of the tile (Psot)
            var position = codestream.AsSpan().IndexOf([(byte)0xFF, (byte)0x90]);
            var header = codestream[..position];
            var parts = new List<byte[]>();
            while (codestream[position + 1] == 0x90)
            {
                var length = (int)BinaryPrimitives.ReadUInt32BigEndian(codestream.AsSpan(position + 6));
                parts.Add(codestream[position..(position + length)]);
                position += length;
            }

            parts.Reverse();
            Assert.HasCount(16, parts);
            return [.. header, .. parts.SelectMany(part => part), .. codestream[position..]];
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ARegionOfSubsampledTilesHasTheSamplesOfAFullDecode(int denominator)
    {
        // A region reads the chrominances of the tiles before it, which have no pixel in it
        var data = Jpeg2000TestFiles.SubsampledTiles;
        using var full = Image.Load<Rgb24>(data, new ImageDecodeOptions { ScaleDenominator = denominator });
        for (var top = 0; top < 10; top++)
        {
            for (var left = 0; left < 16; left++)
            {
                foreach (var (width, height) in new[] { (1, 1), (2, 5), (7, 2), (16, 10) })
                {
                    var region = new Rectangle(left, top, width, height);
                    using var decoded = Image.Load<Rgb24>(data, new ImageDecodeOptions { ScaleDenominator = denominator, Region = region });
                    var x0 = Math.Min((left + denominator - 1) / denominator, full.Width - 1);
                    var y0 = Math.Min((top + denominator - 1) / denominator, full.Height - 1);
                    for (var y = 0; y < decoded.Height; y++)
                    {
                        for (var x = 0; x < decoded.Width; x++)
                        {
                            Assert.Equal(full.Frames[0][x0 + x, y0 + y], decoded.Frames[0][x, y], message: $"region {region}, pixel ({x}, {y})");
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void AChrominanceWithoutAnySampleIsNeutral()
    {
        // An image of one pixel at the position (1, 1) of the reference grid, where the sub-sampled components, whose samples
        // are at even positions, have none: a component without sample has no packet, so the tile is the one of a gray image
        using var gray = Image.ImportPixelData<Gray8>([new Gray8(77)], 1, 1);
        using var stream = new MemoryStream();
        gray.Save(stream, new Jpeg2000Encoder { Container = Jpeg2000Container.Codestream, Compression = Jpeg2000Compression.Lossless, DecompositionLevels = 0 });
        var codestream = stream.ToArray();
        var length = BinaryPrimitives.ReadUInt16BigEndian(codestream.AsSpan(4));
        Assert.Equal(41, length);
        byte[] size = [0xFF, 0x4F, 0xFF, 0x51, 0, 47, 0, 0, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 3, 7, 1, 1, 7, 2, 2, 7, 2, 2];
        using var image = Image.Load<Rgb24>([.. size, .. codestream[(4 + length)..]]);
        Assert.Equal(new Size(1, 1), image.Size);
        Assert.Equal(new Rgb24(77, 77, 77), image.Frames[0][0, 0]);
    }

    [Fact]
    public void SignedSamplesAreOffsetByHalfTheirRange()
    {
        // A signed sample v of B bits is the unsigned sample v + 2^(B-1), as OpenJPEG and FFmpeg show it
        using (var gray = Image.Load(Jpeg2000TestFiles.Signed))
        {
            var expected = new byte[15];
            for (var i = 0; i < 15; i++)
            {
                expected[i] = (byte)((((i * 37) + 11) % 256) - 128 + 128);
            }

            Assert.Equal(PixelFormat.Gray8, gray.PixelFormat);
            Assert.Equal(expected, GetBytes(gray));
        }

        using (var twelve = Image.Load(Jpeg2000TestFiles.SignedGray12))
        {
            var words = new ushort[15];
            for (var i = 0; i < 15; i++)
            {
                var unsigned = (((i * 331) + 5) % 4096) - 2048 + 2048;
                words[i] = (ushort)(((unsigned * 65535) + 2047) / 4095);
            }

            Assert.Equal(PixelFormat.Gray16, twelve.PixelFormat);
            Assert.Equal(words, GetWords(twelve));
        }

        // The reversible component transformation applies to the signed samples, before the offset
        using var rgb = Image.Load(Jpeg2000TestFiles.SignedRgb);
        var pixels = GetBytes(rgb);
        for (var i = 0; i < 15; i++)
        {
            Assert.Equal([(byte)(((i * 53) + 7) % 256), (byte)(((i * 71) + 19) % 256), (byte)(((i * 29) + 3) % 256)], pixels.AsSpan(3 * i, 3).ToArray(), message: $"pixel {i}");
        }
    }

    [Fact]
    public void SignedPaletteValuesAreOffsetAndSignedIndexesAreNotSupported()
    {
        // Two entries of a signed 8-bit column and of an unsigned one: the signed values are offset like signed samples
        int[][] entries = [[-128, 10], [-1, 20], [0, 30], [127, 40]];
        var file = Jp2FileBuilder.File(
            Jpeg2000TestFiles.Index,
            Jp2FileBuilder.ImageHeader(5, 3, 1, 1),
            Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceGray),
            Jp2FileBuilder.Palette([0x87], entries),
            Jp2FileBuilder.ComponentMapping((0, 1, 0)));
        using (var image = Image.Load(file))
        {
            var pixels = GetBytes(image);
            for (var i = 0; i < 15; i++)
            {
                Assert.Equal((byte)(entries[((i * 3) + 1) % 4][0] + 128), pixels[i]);
            }
        }

        // An index is not signed
        var signedIndexes = Jp2FileBuilder.File(
            Jpeg2000TestFiles.Signed,
            Jp2FileBuilder.ImageHeader(5, 3, 1, 0x87),
            Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceGray),
            Jp2FileBuilder.Palette([7], entries),
            Jp2FileBuilder.ComponentMapping((0, 1, 0)));
        Assert.Equal("signed palette indexes", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(signedIndexes)).Feature);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task EveryInputVariantLoadsTheSameImage(string file)
    {
        var data = GetFile(file);
        using var expected = Image.Load<Rgba64>(data);
        var expectedPixels = GetPixels(expected.Frames[0]);
        foreach (var variant in InputVariants.All)
        {
            using var image = await InputVariants.LoadAsync<Rgba64>(variant, data, ImageFormat.Jpeg2000, options: null, XunitCancellationToken);
            Assert.Equal(expectedPixels, GetPixels(image.Frames[0]));
            var info = await InputVariants.IdentifyAsync(variant, data, ImageFormat.Jpeg2000, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }, XunitCancellationToken);
            Assert.Equal((expected.Width, expected.Height), (info.Width, info.Height));
            await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, data, ImageFormat.Jpeg2000, XunitCancellationToken);
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task ReadersProduceTheSameFramesAsEagerLoads(string file)
    {
        var data = GetFile(file);
        using var eager = Image.Load<Rgba64>(data);
        using var stream = new MemoryStream(data);
        await using var reader = await Image.OpenReaderAsync<Rgba64>(stream, cancellationToken: XunitCancellationToken);
        Assert.Equal((eager.Width, eager.Height), (reader.Info.Width, reader.Info.Height));
        using var frame = await reader.ReadFrameAsync(XunitCancellationToken);
        Assert.NotNull(frame);
        Assert.Equal(GetPixels(eager.Frames[0]), GetPixels(frame.Frames[0]));
        Assert.Null(await reader.ReadFrameAsync(XunitCancellationToken));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void TruncationIsNeverACleanEnd(string file)
    {
        // A full scan and a load need every byte of these files: each proper prefix that is still recognized is invalid
        var data = GetFile(file);
        var options = new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan };
        for (var length = 12; length < data.Length; length++)
        {
            var prefix = data.AsSpan(0, length).ToArray();
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(prefix, options));
            using var stream = new MemoryStream(prefix);
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(stream, options));
            Assert.Throws<InvalidImageContentException>(() => Image.Load(prefix));
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void AHeaderIdentificationStopsBeforeTheTiles(string file)
    {
        // The SOT marker of the first tile-part ends the main header: the bytes that follow it are not needed
        var data = GetFile(file);
        var firstTilePart = data.AsSpan().IndexOf([(byte)0xFF, (byte)0x90]);
        var info = Image.Identify(data.AsSpan(0, firstTilePart + 2).ToArray());
        Assert.Equal(ImageIdentifyMode.Header, info.IdentifyMode);
        Assert.Equal(Image.Identify(data).Size, info.Size);
    }

    [Fact]
    public void LimitsAreCheckedOnTheMainHeader()
    {
        var data = Jpeg2000TestFiles.Rgb;
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, Limits(new ImageResourceLimits { MaxWidth = 4 }))).Kind);
        Assert.Equal(ImageResourceLimitKind.Height, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, Limits(new ImageResourceLimits { MaxHeight = 2 }))).Kind);
        Assert.Equal(ImageResourceLimitKind.FramePixels, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, Limits(new ImageResourceLimits { MaxFramePixels = 14 }))).Kind);
        _ = Image.Identify(data, Limits(new ImageResourceLimits { MaxWidth = 5, MaxHeight = 3, MaxFramePixels = 15 }));
        _ = Image.Identify(data, Limits(new ImageResourceLimits { MaxFrames = 1 }, ImageIdentifyMode.FullScan));
    }

    [Fact]
    public void ContainerRulesAreEnforced()
    {
        var codestream = Jpeg2000TestFiles.Rgb;
        var header = Jp2FileBuilder.Box("jp2h", Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb));
        var codestreamBox = Jp2FileBuilder.Box("jp2c", codestream);

        // The reference: a file type box of the brand 'jp2 ', the header box, the codestream box
        using (var image = Image.Load(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), Jp2FileBuilder.FileType("jp2 ", "jp2 "), header, codestreamBox)))
        {
            Assert.Equal(Jpeg2000TestFiles.GetPattern8(45), GetBytes(image));
        }

        // A compatible brand is enough; the extended format with one codestream is read
        _ = Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), Jp2FileBuilder.FileType("xyz ", "abc ", "jp2 "), header, codestreamBox));
        _ = Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), Jp2FileBuilder.FileType("jpx ", "jpx "), header, codestreamBox));

        // The file type box follows the signature box, and names a brand of still images
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), header, codestreamBox)));
        Assert.Equal("brand 'mjp2'", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), Jp2FileBuilder.FileType("mjp2", "mjp2"), header, codestreamBox))).Feature);
        Assert.Equal("brand 'jpm '", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), Jp2FileBuilder.FileType("jpm ", "abc "), header, codestreamBox))).Feature);

        // The header box precedes the codestream box, once; there is one codestream
        var fileType = Jp2FileBuilder.FileType("jp2 ", "jp2 ");
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, codestreamBox)));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, header, header, codestreamBox)));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, header, codestreamBox, header), FullScan));
        Assert.Equal("several codestreams", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, header, codestreamBox, codestreamBox), FullScan)).Feature);

        // The image header box is required and agrees with the codestream; the color specification box is required
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.File(codestream, Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.File(codestream, Jp2FileBuilder.ImageHeader(5, 3, 3, 7))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.File(codestream, Jp2FileBuilder.ImageHeader(6, 3, 3, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.File(codestream, Jp2FileBuilder.ImageHeader(5, 3, 4, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.File(codestream, Jp2FileBuilder.ImageHeader(5, 3, 3, 7, compressionType: 6), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb))));

        // A box cannot be smaller than its header, and a codestream box holds its whole codestream
        var badBox = Jp2FileBuilder.Box("free");
        badBox[3] = 7;
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, badBox, header, codestreamBox)));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, header, Jp2FileBuilder.Box("jp2c", codestream.AsSpan(0, codestream.Length - 1).ToArray()), Jp2FileBuilder.Box("free")), FullScan));
    }

    [Fact]
    public async Task BoxesMayUseTheLargeSizeAndTheLastOneMayExtendToTheEndOfTheInput()
    {
        var codestream = Jpeg2000TestFiles.Rgb;
        var fileType = Jp2FileBuilder.FileType("jp2 ", "jp2 ");
        var header = Jp2FileBuilder.Box("jp2h", Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb));
        var xmp = XmpPacket;
        byte[][] files =
        [
            Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, Jp2FileBuilder.LargeBox("jp2h", Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb)), Jp2FileBuilder.LargeBox("jp2c", codestream)),
            Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, header, Jp2FileBuilder.BoxToEnd("jp2c", codestream)),
            Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, header, Jp2FileBuilder.Box("jp2c", codestream), Jp2FileBuilder.BoxToEnd("uuid", Jp2FileBuilder.XmpUuid(), xmp)),
            Jp2FileBuilder.Concat(Jp2FileBuilder.Signature(), fileType, header, Jp2FileBuilder.Box("jp2c", codestream), Jp2FileBuilder.BoxToEnd("free", new byte[5])),
        ];

        for (var i = 0; i < files.Length; i++)
        {
            foreach (var variant in InputVariants.All)
            {
                using var image = await InputVariants.LoadAsync(variant, files[i], ImageFormat.Jpeg2000, options: null, XunitCancellationToken);
                Assert.Equal(Jpeg2000TestFiles.GetPattern8(45), GetBytes(image), message: $"file {i}, {variant}");
                Assert.Equal(i == 2 ? xmp.Length : null, image.Metadata.XmpProfile?.Data.Length);
            }
        }
    }

    [Fact]
    public void MetadataBoxesAreRead()
    {
        // The resolution of the header box, then the XMP packet and the EXIF data of the 'uuid' boxes: 3780 grid points
        // per meter are 96.012 dots per inch
        var exif = ExifTiff.CreateMinimal(ExifOrientation.RightTop);
        var xmp = XmpPacket;
        var header = Jp2FileBuilder.Box(
            "jp2h",
            Jp2FileBuilder.ImageHeader(5, 3, 3, 7),
            Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb),
            Jp2FileBuilder.Box("res ", Jp2FileBuilder.Resolution("resd", 1, 1, 0, 1, 1, 0), Jp2FileBuilder.Resolution("resc", 378, 1, 1, 48000, 127, 1)));
        var before = Jp2FileBuilder.Concat(
            Jp2FileBuilder.Signature(),
            Jp2FileBuilder.FileType("jp2 ", "jp2 "),
            header,
            Jp2FileBuilder.Uuid(Jp2FileBuilder.XmpUuid(), xmp),
            Jp2FileBuilder.Uuid(Jp2FileBuilder.ExifUuid(), exif),
            Jp2FileBuilder.Box("xml ", "<a/>"u8.ToArray()),
            Jp2FileBuilder.Box("jp2c", Jpeg2000TestFiles.Rgb));

        // A header identification reads the boxes that precede the codestream
        var info = Image.Identify(before);
        Assert.Equal(xmp, info.Metadata.XmpProfile!.Data.ToArray());
        Assert.Equal(exif, info.Metadata.ExifProfile!.Data.ToArray());
        Assert.Equal(ExifOrientation.RightTop, info.Metadata.Orientation);
        Assert.Equal(new ImageResolution(96, 96012 / 1000.0), info.Metadata.Resolution);

        // The boxes that follow the codestream are read by a full scan and by a load
        var after = Jp2FileBuilder.Concat(
            Jp2FileBuilder.Signature(),
            Jp2FileBuilder.FileType("jp2 ", "jp2 "),
            Jp2FileBuilder.Box("jp2h", Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb)),
            Jp2FileBuilder.Box("jp2c", Jpeg2000TestFiles.Rgb),
            Jp2FileBuilder.Uuid(Jp2FileBuilder.XmpUuid(), xmp),
            Jp2FileBuilder.Uuid(Jp2FileBuilder.XmpUuid(), "<second/>"u8.ToArray()));
        Assert.Null(Image.Identify(after).Metadata.XmpProfile);
        Assert.Equal(xmp, Image.Identify(after, FullScan).Metadata.XmpProfile!.Data.ToArray());
        using var image = Image.Load(after);
        Assert.Equal(xmp, image.Metadata.XmpProfile!.Data.ToArray());

        // The metadata is charged to its limit before it is kept
        _ = Image.Identify(before, Limits(new ImageResourceLimits { MaxMetadataBytes = xmp.Length + exif.Length }));
        Assert.Equal(ImageResourceLimitKind.MetadataBytes, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(before, Limits(new ImageResourceLimits { MaxMetadataBytes = xmp.Length + exif.Length - 1 }))).Kind);
    }

    [Fact]
    public void AnIccProfileLabelsTheImage()
    {
        var profile = IccProfile.Srgb.Data.ToArray();
        foreach (var method in new[] { 2, 3 })
        {
            using var image = Image.Load(Jp2FileBuilder.File(Jpeg2000TestFiles.Rgb, Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.ProfileColor(method, profile)));
            Assert.Equal(profile, image.Metadata.IccProfile!.Data.ToArray());
            Assert.Equal(Jpeg2000TestFiles.GetPattern8(45), GetBytes(image));
        }

        // The color space of the profile says what the colors are: a gray profile leaves two of the three channels undefined
        Assert.Equal("undefined channel", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Jp2FileBuilder.File(Jpeg2000TestFiles.Rgb, Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.ProfileColor(2, IccProfile.SrgbGray.Data.ToArray())))).Feature);

        // The first color specification that is understood gives the colors: here the second one
        using var second = Image.Load(Jp2FileBuilder.File(Jpeg2000TestFiles.Rgb, Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.EnumeratedColor(21), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb)));
        Assert.Null(second.Metadata.IccProfile);
        Assert.Equal("enumerated color space 14", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(Jp2FileBuilder.File(Jpeg2000TestFiles.Rgb, Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.EnumeratedColor(14)))).Feature);
    }

    [Fact]
    public void APaletteGivesTheChannelsOfAnIndexComponent()
    {
        // Four entries of three 8-bit columns, then with a fourth column of 4 bits used as the opacity
        int[][] entries = [[10, 20, 30, 0], [40, 50, 60, 5], [70, 80, 90, 10], [100, 110, 120, 15]];
        var indexes = new int[15];
        for (var i = 0; i < 15; i++)
        {
            indexes[i] = ((i * 3) + 1) % 4;
        }

        var opaque = Jp2FileBuilder.File(
            Jpeg2000TestFiles.Index,
            Jp2FileBuilder.ImageHeader(5, 3, 1, 1),
            Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb),
            Jp2FileBuilder.Palette([7, 7, 7], entries),
            Jp2FileBuilder.ComponentMapping((0, 1, 0), (0, 1, 1), (0, 1, 2)));
        var info = Image.Identify(opaque);
        Assert.Equal((PixelFormat.Rgb24, ImageColorModel.Indexed, 8, false), (info.PixelFormat, info.ColorModel, info.BitsPerComponent, info.MayHaveTransparency));
        using (var image = Image.Load(opaque))
        {
            var pixels = GetBytes(image);
            for (var i = 0; i < 15; i++)
            {
                Assert.Equal(entries[indexes[i]].AsSpan(0, 3).ToArray(), [pixels[3 * i], pixels[(3 * i) + 1], pixels[(3 * i) + 2]]);
            }
        }

        var transparent = Jp2FileBuilder.File(
            Jpeg2000TestFiles.Index,
            Jp2FileBuilder.ImageHeader(5, 3, 1, 1),
            Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb),
            Jp2FileBuilder.Palette([7, 7, 7, 3], entries),
            Jp2FileBuilder.ComponentMapping((0, 1, 0), (0, 1, 1), (0, 1, 2), (0, 1, 3)),
            Jp2FileBuilder.ChannelDefinition((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 0)));
        using (var image = Image.Load(transparent))
        {
            Assert.Equal(PixelFormat.Rgba32, image.PixelFormat);
            var pixels = GetBytes(image);
            for (var i = 0; i < 15; i++)
            {
                var entry = entries[indexes[i]];
                Assert.Equal([(byte)entry[0], (byte)entry[1], (byte)entry[2], (byte)(entry[3] * 17)], pixels.AsSpan(4 * i, 4).ToArray());
            }
        }

        // An index outside the palette is an error of the samples: the header is accepted
        var shortPalette = Jp2FileBuilder.File(
            Jpeg2000TestFiles.Index,
            Jp2FileBuilder.ImageHeader(5, 3, 1, 1),
            Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb),
            Jp2FileBuilder.Palette([7, 7, 7], entries.AsSpan(0, 3)),
            Jp2FileBuilder.ComponentMapping((0, 1, 0), (0, 1, 1), (0, 1, 2)));
        _ = Image.Identify(shortPalette, FullScan);
        Assert.Throws<InvalidImageContentException>(() => Image.Load(shortPalette));

        // A palette needs a component mapping, which refers to its columns and to the components of the codestream
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.File(Jpeg2000TestFiles.Index, Jp2FileBuilder.ImageHeader(5, 3, 1, 1), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb), Jp2FileBuilder.Palette([7, 7, 7], entries))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.File(Jpeg2000TestFiles.Index, Jp2FileBuilder.ImageHeader(5, 3, 1, 1), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb), Jp2FileBuilder.ComponentMapping((0, 0, 0)))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.File(Jpeg2000TestFiles.Index, Jp2FileBuilder.ImageHeader(5, 3, 1, 1), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb), Jp2FileBuilder.Palette([7, 7, 7], entries), Jp2FileBuilder.ComponentMapping((0, 1, 0), (0, 1, 1), (0, 1, 3)))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(Jp2FileBuilder.File(Jpeg2000TestFiles.Index, Jp2FileBuilder.ImageHeader(5, 3, 1, 1), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb), Jp2FileBuilder.Palette([7, 7, 7], entries), Jp2FileBuilder.ComponentMapping((1, 1, 0), (0, 1, 1), (0, 1, 2)))));
    }

    [Fact]
    public void ChannelDefinitionsOrderTheColorsAndNameTheOpacity()
    {
        var samples = Jpeg2000TestFiles.GetPattern8(45);

        // The three components are the blue, green and red colors
        using (var image = Image.Load(Jp2FileBuilder.File(Jpeg2000TestFiles.Rgb, Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb), Jp2FileBuilder.ChannelDefinition((0, 0, 3), (1, 0, 2), (2, 0, 1)))))
        {
            var pixels = GetBytes(image);
            for (var i = 0; i < 15; i++)
            {
                Assert.Equal([samples[(3 * i) + 2], samples[(3 * i) + 1], samples[3 * i]], pixels.AsSpan(3 * i, 3).ToArray());
            }
        }

        // The first component of a gray image is its opacity
        var pairs = Jpeg2000TestFiles.GetPattern8(30);
        using (var image = Image.Load(Jp2FileBuilder.File(Jpeg2000TestFiles.GrayAlpha, Jp2FileBuilder.ImageHeader(5, 3, 2, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceGray), Jp2FileBuilder.ChannelDefinition((0, 1, 0), (1, 0, 1)))))
        {
            var pixels = GetBytes(image);
            Assert.Equal(PixelFormat.La16, image.PixelFormat);
            for (var i = 0; i < 15; i++)
            {
                Assert.Equal([pairs[(2 * i) + 1], pairs[2 * i]], pixels.AsSpan(2 * i, 2).ToArray());
            }
        }

        // What an image cannot hold is rejected by the header
        Assert.Equal("premultiplied alpha", UnsupportedDefinition((0, 0, 1), (1, 2, 0)));
        Assert.Equal("opacity of a single color", UnsupportedDefinition((0, 0, 1), (1, 1, 1)));
        Assert.Equal("channel type", UnsupportedDefinition((0, 0, 1), (1, 65535, 65535)));
        Assert.Equal("undefined channel", UnsupportedDefinition((0, 0, 1)));
        Assert.Equal("unassociated color channel", UnsupportedDefinition((0, 0, 1), (1, 0, 2)));
        Assert.Equal("several opacity channels", UnsupportedDefinition((0, 1, 0), (1, 1, 0)));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(GrayAlphaFile((1, 1, 0))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(GrayAlphaFile((0, 0, 1), (0, 1, 0))));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(GrayAlphaFile((0, 0, 1), (2, 1, 0))));

        static string? UnsupportedDefinition(params ReadOnlySpan<(int Channel, int Type, int Association)> channels)
        {
            var file = GrayAlphaFile(channels);
            return Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(file)).Feature;
        }

        static byte[] GrayAlphaFile(params ReadOnlySpan<(int Channel, int Type, int Association)> channels)
            => Jp2FileBuilder.File(Jpeg2000TestFiles.GrayAlpha, Jp2FileBuilder.ImageHeader(5, 3, 2, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceGray), Jp2FileBuilder.ChannelDefinition(channels));
    }

    [Fact]
    public void CmykIsOnlyLoadedWithAConversion()
    {
        // Four inks, 0 for none: identified as they are, rejected by a load without a conversion
        var file = Jp2FileBuilder.File(Jpeg2000TestFiles.FourComponents, Jp2FileBuilder.ImageHeader(5, 3, 4, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceCmyk));
        var info = Image.Identify(file, FullScan);
        Assert.Equal((PixelFormat.Rgb24, ImageColorModel.Cmyk, 8, false), (info.PixelFormat, info.ColorModel, info.BitsPerComponent, info.MayHaveTransparency));
        Assert.Equal("JPEG 2000 CMYK", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(file)).Feature);
        Assert.Equal("JPEG 2000 CMYK without color profile", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(file, new ImageDecodeOptions { CmykConversion = new CmykConversionOptions { AssumedSourceProfile = null } })).Feature);

        // The inks go through the conversion of the options, and the image is labelled with its destination profile
        var conversion = new CmykConversionOptions();
        using var image = Image.Load(file, new ImageDecodeOptions { CmykConversion = conversion });
        Assert.Equal(PixelFormat.Rgb24, image.PixelFormat);
        Assert.Equal(conversion.DestinationProfile.Data.ToArray(), image.Metadata.IccProfile!.Data.ToArray());
        var transform = IccColorTransform.Create(conversion.AssumedSourceProfile!, conversion.DestinationProfile, conversion.Transform);
        var inks = new byte[60];
        for (var i = 0; i < 15; i++)
        {
            inks[4 * i] = (byte)((i * 37) + 11);
            inks[(4 * i) + 1] = (byte)((i * 41) + 3);
            inks[(4 * i) + 2] = (byte)((i * 43) + 5);
            inks[(4 * i) + 3] = (byte)((i * 13) + 2);
        }

        var expected = new byte[45];
        transform.Convert(inks, expected);
        Assert.Equal(expected, GetBytes(image));
    }

    [Fact]
    public void TheTileGridIsCheckedBeforeAnyTileIsRead()
    {
        // The SIZ marker segment is rewritten to declare an image of 65535x1 in tiles of one sample: 65535 tiles, of which
        // the codestream holds one. The fields follow the marker, its length and Rsiz: Xsiz, Ysiz, the offsets, XTsiz, YTsiz
        var data = Jpeg2000TestFiles.Gray;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 65535);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(24), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(28), 1);
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data)).Kind);

        var limits = new ImageResourceLimits { MaxWidth = 65536 };
        Assert.Equal(65535, Image.Identify(data, Limits(limits)).Width);
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(data, Limits(limits, ImageIdentifyMode.FullScan)));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = limits } }));

        // One more tile than the 16-bit index of a tile-part can name
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 65536);
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(data, Limits(limits)));
    }

    [Fact]
    public void OnlyTheColorSpecificationsThatCanBeSelectedAreKept()
    {
        // 10,000 color specifications of a vendor method, then the ones the library knows, twice, and one more vendor box
        var vendor = Jp2FileBuilder.Box("colr", [9, 0, 0]);
        var gray = Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceGray);
        var rgb = Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb);
        var rgbProfile = new byte[128];
        "RGB "u8.CopyTo(rgbProfile.AsSpan(16));
        var profile = Jp2FileBuilder.ProfileColor(3, rgbProfile);
        byte[][] boxes = [.. Enumerable.Repeat(vendor, 10_000), rgb, gray, profile, rgb, gray, profile, vendor];

        var metadata = new DecodedMetadataBuilder(new InputResourceTracker(ImageResourceLimits.Default), ImageFormat.Jpeg2000);
        var header = new Jpeg2000HeaderBoxes();
        header.Read(Jp2FileBuilder.Concat(boxes), metadata);
        Assert.Equal([(9, null), (1, Jpeg2000ColorKind.Rgb), (1, Jpeg2000ColorKind.Gray), (3, Jpeg2000ColorKind.Rgb)], header.Colors.Select(color => (color.Method, color.Kind)).ToArray());

        // The image has the pixels and the profile of a file with the useful boxes only
        byte[] codestream = Jpeg2000TestFiles.Rgb;
        using var image = Image.Load(Jp2FileBuilder.File(codestream, [Jp2FileBuilder.ImageHeader(5, 3, 3, 7), .. boxes]));
        using var expected = Image.Load(Jp2FileBuilder.File(codestream, Jp2FileBuilder.ImageHeader(5, 3, 3, 7), rgb, profile));
        Assert.Equal(GetBytes(expected), GetBytes(image));
        Assert.Equal(expected.Metadata.IccProfile?.Data.ToArray(), image.Metadata.IccProfile?.Data.ToArray());
    }

    [Fact]
    public void TheChannelsOfAComponentMappingAreCountedBeforeTheyAreRead()
    {
        var mapping = Jp2FileBuilder.Box("cmap", new byte[4 * 200_000]);
        var data = Jp2FileBuilder.File(Jpeg2000TestFiles.Rgb, Jp2FileBuilder.ImageHeader(5, 3, 3, 7), Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb), mapping);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(data));
        Assert.Equal("channel count", exception.Feature);
    }

    [Fact]
    public void RegionOfInterestMarkerSegmentsAreValidated()
    {
        // A RGN marker segment (A.6.3) of this codestream of one component: Crgn on one byte, Srgn (0 for the Maxshift
        // method) and SPrgn, the shift. With a shift of 0, every coefficient is in the region already: nothing changes.
        var data = Jpeg2000TestFiles.Gray;
        using var expected = Image.Load(data);
        foreach (var valid in (byte[][])[InsertRgnInMainHeader(data, [0, 0, 0]), InsertRgnInTilePartHeader(data, [0, 0, 0])])
        {
            using var image = Image.Load(valid);
            Assert.Equal(GetBytes(expected), GetBytes(image));
        }

        // A segment one byte too short or too long
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Identify(InsertRgnInMainHeader(data, [0, 0])));
        Assert.Contains("the length of the RGN marker segment is not the one of its fields", exception.Message);
        exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(InsertRgnInTilePartHeader(data, [0, 0, 3, 0])));
        Assert.Contains("the length of the RGN marker segment is not the one of its fields", exception.Message);

        // A component the image does not have
        exception = Assert.Throws<InvalidImageContentException>(() => Image.Identify(InsertRgnInMainHeader(data, [1, 0, 3])));
        Assert.Contains("a RGN marker segment names the component 1; the image has 1", exception.Message);

        // A style other than Maxshift (the only one T.800 defines; the others are of Part 2)
        Assert.Equal("region of interest style", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(InsertRgnInMainHeader(data, [0, 1, 3]))).Feature);
        Assert.Equal("region of interest style", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(InsertRgnInTilePartHeader(data, [0, 1, 3]))).Feature);

        // Two segments for the same component in one header; one in each header is allowed (the tile-part overrides)
        exception = Assert.Throws<InvalidImageContentException>(() => Image.Identify(InsertRgnInMainHeader(InsertRgnInMainHeader(data, [0, 0, 0]), [0, 0, 0])));
        Assert.Contains("the main header has two RGN marker segments for the component 0", exception.Message);
        exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(InsertRgnInTilePartHeader(InsertRgnInTilePartHeader(data, [0, 0, 0]), [0, 0, 0])));
        Assert.Contains("a tile-part header has two RGN marker segments for the component 0", exception.Message);
        using var both = Image.Load(InsertRgnInTilePartHeader(InsertRgnInMainHeader(data, [0, 0, 0]), [0, 0, 0]));
        Assert.Equal(GetBytes(expected), GetBytes(both));

        static byte[] InsertRgnInMainHeader(byte[] codestream, byte[] content)
        {
            // After the SIZ marker segment, which follows the SOC marker
            var end = 4 + BinaryPrimitives.ReadUInt16BigEndian(codestream.AsSpan(4));
            return InsertRgn(codestream, end, content);
        }

        static byte[] InsertRgnInTilePartHeader(byte[] codestream, byte[] content)
        {
            // After the SOT marker segment of the only tile-part, whose length (Psot) grows with it
            var sot = codestream.AsSpan().IndexOf([(byte)0xFF, (byte)0x90]);
            var result = InsertRgn(codestream, sot + 12, content);
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(sot + 6), BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(sot + 6)) + 4 + (uint)content.Length);
            return result;
        }

        static byte[] InsertRgn(byte[] codestream, int position, byte[] content)
        {
            var segment = new byte[4 + content.Length];
            segment[0] = 0xFF;
            segment[1] = 0x5E;
            BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)(2 + content.Length));
            content.CopyTo(segment, 4);
            return [.. codestream.AsSpan(0, position), .. segment, .. codestream.AsSpan(position)];
        }
    }

    /// <summary>
    /// The code-blocks of a tile of at least 65,536 pixels are decoded by several workers, and its planes transformed by
    /// rows and strips of columns: the samples are those of one worker, for both wavelets, one to four components, both
    /// depths and sizes that leave partial code-blocks and strips.
    /// </summary>
    [Theory]
    [InlineData(PixelFormat.Rgb24, Jpeg2000Compression.Lossless, 331, 223)]
    [InlineData(PixelFormat.Rgb24, Jpeg2000Compression.Lossy, 331, 223)]
    [InlineData(PixelFormat.Gray8, Jpeg2000Compression.Lossless, 401, 170)]
    [InlineData(PixelFormat.Gray8, Jpeg2000Compression.Lossy, 170, 401)]
    [InlineData(PixelFormat.Rgba32, Jpeg2000Compression.Lossy, 257, 256)]
    [InlineData(PixelFormat.Rgba64, Jpeg2000Compression.Lossless, 300, 230)]
    public void CodeBlocksDecodedByWorkersGiveTheSamplesOfOneWorker(PixelFormat format, Jpeg2000Compression compression, int width, int height)
    {
        var data = EncodeLargeImage(format, compression, width, height, seed: width + (int)format);
        using var expected = Image.Load(data, WithWorkers(1));
        var expectedBytes = GetBytes(expected);
        foreach (var workers in (int[])[2, 3, 16])
        {
            using var decoded = Image.Load(data, WithWorkers(workers));
            Assert.True(expectedBytes.AsSpan().SequenceEqual(GetBytes(decoded)), $"{format} {compression} {width}x{height}: {workers} workers decode other samples.");
        }
    }

    /// <summary>
    /// A tile that one worker rebuilds row by row has the samples of its whole planes, for both wavelets and both block
    /// coders, the depths, the numbers of components and of levels, the sizes of the code-blocks and of the tiles (which
    /// give the parities of the first row and column of a level), and sizes down to one row or column.
    /// </summary>
    [Theory]
    [InlineData(Jpeg2000Compression.Lossless, Jpeg2000BlockCoder.Standard)]
    [InlineData(Jpeg2000Compression.Lossy, Jpeg2000BlockCoder.Standard)]
    [InlineData(Jpeg2000Compression.Lossless, Jpeg2000BlockCoder.HighThroughput)]
    [InlineData(Jpeg2000Compression.Lossy, Jpeg2000BlockCoder.HighThroughput)]
    public void ATileDecodedByRowsHasTheSamplesOfItsPlanes(Jpeg2000Compression compression, Jpeg2000BlockCoder blockCoder)
    {
        (int Width, int Height, int TileWidth, int TileHeight, int Levels)[] cases =
        [
            (1, 1, 0, 0, 5), (1, 90, 0, 0, 3), (90, 1, 0, 0, 3), (2, 2, 0, 0, 1), (3, 5, 0, 0, 2), (5, 3, 0, 0, 5), (7, 8, 0, 0, 1),
            (17, 9, 0, 0, 4), (64, 64, 0, 0, 0), (65, 67, 0, 0, 1), (130, 129, 0, 0, 5), (200, 151, 67, 45, 3), (99, 101, 33, 37, 5), (300, 260, 0, 0, 6),
        ];
        foreach (var (width, height, tileWidth, tileHeight, levels) in cases)
        {
            var encoder = new Jpeg2000Encoder { Compression = compression, BlockCoder = blockCoder, TileWidth = tileWidth, TileHeight = tileHeight, DecompositionLevels = levels };
            var data = EncodeImage(width, height, encoder, seed: (width * 1000) + height);
            Assert.Equal(DecodePlanes(data), DecodeRows(data), message: $"{width}x{height}, tiles of {tileWidth}x{tileHeight}, {levels} levels");
        }

        foreach (var format in (PixelFormat[])[PixelFormat.Gray8, PixelFormat.Rgb24, PixelFormat.Rgba64])
        {
            var data = EncodeLargeImage(format, compression, 270, 261, seed: (int)format);
            Assert.Equal(DecodePlanes(data), DecodeRows(data), message: $"{format}");
        }
    }

    /// <summary>
    /// The rows of a tile decode its code-blocks in another order than its planes do, and write pixels before the last
    /// code-block: the pixels or the error of corrupted code-blocks are the same.
    /// </summary>
    [Theory]
    [InlineData(Jpeg2000Compression.Lossless, false)]
    [InlineData(Jpeg2000Compression.Lossless, true)]
    [InlineData(Jpeg2000Compression.Lossy, true)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void CorruptedCodeBlocksDecodeByRowsAsInPlanes(Jpeg2000Compression compression, bool highThroughput)
    {
        var random = new Random(17);
        var encoder = new Jpeg2000Encoder { Compression = compression, BlockCoder = highThroughput ? Jpeg2000BlockCoder.HighThroughput : Jpeg2000BlockCoder.Standard };
        var valid = EncodeImage(200, 150, encoder, seed: 17);
        if (!highThroughput)
        {
            // The style of the code-blocks announces segmentation symbols, which are missing: every code-block fails
            valid[valid.AsSpan().IndexOf([(byte)0xFF, (byte)0x52]) + 12] |= 0x20;
        }

        var start = valid.AsSpan().IndexOf([(byte)0xFF, (byte)0x93]) + 2;
        var failures = 0;
        for (var i = 0; i < 40; i++)
        {
            var data = (byte[])valid.Clone();
            for (var change = random.Next(1, 6); change > 0; change--)
            {
                data[random.Next(start, data.Length - 2)] = (byte)random.Next(256);
            }

            var expected = GetResult(() => DecodePlanes(data));
            Assert.Equal(expected, GetResult(() => DecodeRows(data)), message: $"Corruption {i}");
            failures += expected.StartsWith(nameof(InvalidImageContentException), StringComparison.Ordinal) ? 1 : 0;
        }

        Assert.True(failures > 0, "No corruption fails.");

        static string GetResult(Func<byte[]> decode)
        {
            try
            {
                return Convert.ToHexString(decode());
            }
            catch (ImageException exception)
            {
                return $"{exception.GetType().Name}: {exception.Message}";
            }
        }
    }

    /// <summary>
    /// The memory of one worker does not grow with the height of a tile: it holds rows of code-blocks, not planes. A limit
    /// that the planes exceed does not refuse the file.
    /// </summary>
    [Theory]
    [InlineData(Jpeg2000Compression.Lossless)]
    [InlineData(Jpeg2000Compression.Lossy)]
    public void OneWorkerDoesNotHoldThePlanesOfALargeTile(Jpeg2000Compression compression)
    {
        const int Width = 512;
        const int Height = 2048;
        var data = EncodeLargeImage(PixelFormat.Rgb24, compression, Width, Height, seed: 3);
        const long PlanesSize = Width * Height * 3L * sizeof(int);
        const long PixelsSize = Width * Height * 3L;
        using (var tracking = new AllocationTracking())
        {
            using var image = Image.Load(data, WithWorkers(1));
            var peak = tracking.Scopes.Max(static scope => scope.GetDiagnostics().PeakLiveBytes);
            Assert.True(peak - PixelsSize - data.Length < PlanesSize / 4, $"{peak} bytes, for {PixelsSize} bytes of pixels and a file of {data.Length} bytes.");
        }

        var limits = new ImageResourceLimits { MaxLiveAllocationBytes = PlanesSize };
        using var limited = Image.Load(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = 1, Limits = limits } });
        Assert.Equal(new Size(Width, Height), limited.Size);
    }

    /// <summary>Decodes a file with several workers, which rebuild whole planes, whatever its size.</summary>
    private static byte[] DecodePlanes(byte[] data)
    {
        Jpeg2000Workers.TestIgnoreMinimumSize = true;
        try
        {
            using var image = Image.Load(data, WithWorkers(2));
            return GetBytes(image);
        }
        finally
        {
            Jpeg2000Workers.TestIgnoreMinimumSize = false;
        }
    }

    /// <summary>Decodes a file with one worker, which rebuilds its tiles row by row, whatever its size.</summary>
    private static byte[] DecodeRows(byte[] data)
    {
        Jpeg2000TileRows.TestIgnoreMemory = true;
        try
        {
            using var image = Image.Load(data, WithWorkers(1));
            return GetBytes(image);
        }
        finally
        {
            Jpeg2000TileRows.TestIgnoreMemory = false;
        }
    }

    /// <summary>
    /// The bytes of a code-block are not checked: a corrupted code-block decodes to other coefficients, and the result, a
    /// failure included, is the one of one worker.
    /// </summary>
    [Theory]
    [InlineData(Jpeg2000Compression.Lossless)]
    [InlineData(Jpeg2000Compression.Lossy)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void CorruptedCodeBlocksDecodeAsWithOneWorker(Jpeg2000Compression compression)
    {
        var data = EncodeLargeImage(PixelFormat.Rgb24, compression, 320, 240, seed: 3);
        var body = data.AsSpan().IndexOf([(byte)0xFF, (byte)0x93]) + 2;
        var random = new Random(11);
        foreach (var position in (double[])[0.1, 0.4, 0.75])
        {
            var corrupted = (byte[])data.Clone();
            var start = body + (int)((data.Length - body) * position);
            for (var i = start; i < start + 48; i += 3)
            {
                // A value below FF keeps the bytes free of markers
                corrupted[i] = (byte)random.Next(0x90);
            }

            var expected = Decode(corrupted, workers: 1);
            Assert.NotEqual(Decode(data, workers: 1), expected);
            foreach (var workers in (int[])[2, 16])
            {
                Assert.Equal(expected, Decode(corrupted, workers));
            }
        }

        static string Decode(byte[] data, int workers)
        {
            try
            {
                using var image = Image.Load(data, WithWorkers(workers));
                return Convert.ToHexString(SHA256.HashData(GetBytes(image)));
            }
            catch (ImageException exception)
            {
                return $"{exception.GetType().Name}: {exception.Message}";
            }
        }
    }

    /// <summary>
    /// The segmentation symbols that the code-block style announces are missing from every code-block of a codestream of
    /// the encoder: several workers fail with the error of one worker.
    /// </summary>
    [Fact]
    public void ACodeBlockThatFailsFailsTheDecodingWhateverTheWorkers()
    {
        var data = EncodeLargeImage(PixelFormat.Rgb24, Jpeg2000Compression.Lossless, 300, 240, seed: 5);

        // COD: the marker, Lcod, Scod, the progression order, the number of layers, the component transformation, the
        // number of decomposition levels and the two sizes of the code-blocks, then their style
        var cod = data.AsSpan().IndexOf([(byte)0xFF, (byte)0x52]);
        data[cod + 12] |= 0x20;
        var expected = Assert.Throws<InvalidImageContentException>(() => Image.Load(data, WithWorkers(1)).Dispose()).Message;
        foreach (var workers in (int[])[2, 3, 16])
        {
            Assert.Equal(expected, Assert.Throws<InvalidImageContentException>(() => Image.Load(data, WithWorkers(workers)).Dispose()).Message);
        }
    }

    [Fact]
    public void ATileGetsSeveralWorkersFromItsSizeAndItsCodeBlocks()
    {
        Assert.Equal(1, Jpeg2000Workers.GetWorkerCount(16, RowBands.MinPixelsForParallelism - 1, 100));
        Assert.Equal(16, Jpeg2000Workers.GetWorkerCount(16, RowBands.MinPixelsForParallelism, 100));
        Assert.Equal(1, Jpeg2000Workers.GetWorkerCount(1, 1L << 30, 100));
        Assert.Equal(1, Jpeg2000Workers.GetWorkerCount(16, 1L << 30, 1));
        Assert.Equal(5, Jpeg2000Workers.GetWorkerCount(16, 1L << 30, 5));

        // A pass of the transformations is split into bands of at least the given number of rows
        Assert.Equal(1, Jpeg2000Workers.GetBandCount(8, RowBands.MinPixelsForParallelism - 1, 1000, 32));
        Assert.Equal(3, Jpeg2000Workers.GetBandCount(8, RowBands.MinPixelsForParallelism, 100, 32));
        Assert.Equal(8, Jpeg2000Workers.GetBandCount(8, RowBands.MinPixelsForParallelism, 1000, 32));
    }

    /// <summary>
    /// The error of the code-blocks decoded by several workers is the one of the first code-block that fails, a
    /// cancellation first; the code-blocks after a failure are skipped and the ones before it all run.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    public void WorkersFailWithTheErrorOfTheFirstFailingUnit(int workers)
    {
        foreach (var interleaved in (bool[])[false, true])
        {
            var ran = new int[40];
            var exception = Assert.Throws<InvalidImageContentException>(() => Run(interleaved, workers, 40, (_, unit) =>
            {
                Interlocked.Increment(ref ran[unit]);
                if (unit is 7 or 23 or 31)
                    throw new InvalidImageContentException($"unit {unit}");
            }));
            Assert.Equal("unit 7", exception.Message);
            Assert.All(ran.AsSpan(0, 8).ToArray(), count => Assert.Equal(1, count));
            Assert.All(ran, count => Assert.InRange(count, 0, 1));

            // A unit that fails after a cancellation does not hide it
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(interleaved, workers, 40, (_, unit) =>
            {
                if (unit is 2)
                {
                    cancellation.Cancel();
                }

                if (unit is 10)
                    throw new InvalidImageContentException("unit 10");

                cancellation.Token.ThrowIfCancellationRequested();
            }));
        }

        static void Run(bool interleaved, int workers, int count, Action<int, int> body)
        {
            if (interleaved)
            {
                Jpeg2000Workers.RunInterleaved(workers, count, body);
            }
            else
            {
                Jpeg2000Workers.Run(workers, count, body);
            }
        }
    }

    /// <summary>
    /// The decoding is canceled once the input is read, before the tile is decoded: its few packets do not check the
    /// token, the code-blocks do, by one worker and by several.
    /// </summary>
    [Fact]
    public async Task ADecodingCanceledBeforeTheCodeBlocksThrowsWhateverTheWorkers()
    {
        var data = EncodeLargeImage(PixelFormat.Rgb24, Jpeg2000Compression.Lossless, 300, 240, seed: 7);
        foreach (var workers in (int[])[1, 16])
        {
            using var cancellation = new CancellationTokenSource();
            await using var stream = new TestInputStream(data) { CancellationSource = cancellation, CancelAtPosition = data.Length };
            await Assert.ThrowsAny<OperationCanceledException>(async () => (await Image.LoadAsync(stream, WithWorkers(workers), cancellation.Token)).Dispose());
        }
    }

    /// <summary>The planes of a tile are charged to the live-allocation limit before any worker starts: a limit too small for them fails the same way.</summary>
    [Fact]
    public void ALiveAllocationLimitFailsTheSameWayWhateverTheWorkers()
    {
        var data = EncodeLargeImage(PixelFormat.Rgb24, Jpeg2000Compression.Lossless, 300, 240, seed: 9);
        foreach (var workers in (int[])[1, 16])
        {
            var options = new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers, Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 512 * 1024 } } };
            Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, options).Dispose()).Kind);
        }
    }

    /// <summary>
    /// A scaled decode discards the highest resolution levels: the image has the size of a lower resolution level of the
    /// reference grid (B-14), up to the decomposition levels of the main header. OpenJPEG decodes the same samples with
    /// <c>-r</c> in the interop job.
    /// </summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(128, 96)]
    [InlineData(77, 33)]
    public void AScaledDecodeHasTheSizeOfALowerResolutionLevel(int tileWidth, int tileHeight)
    {
        var data = EncodeImage(301, 213, new Jpeg2000Encoder { Compression = Jpeg2000Compression.Lossy, TileWidth = tileWidth, TileHeight = tileHeight }, seed: tileWidth);
        var levels = ReferenceJpeg2000.Parse(data).CodingStyles[0].DecompositionLevels;
        using var full = Image.Load(data);
        for (var reduction = 1; reduction <= levels; reduction++)
        {
            var denominator = 1 << reduction;
            using var scaled = Image.Load(data, new ImageDecodeOptions { ScaleDenominator = denominator });
            Assert.Equal(((301 + denominator - 1) / denominator, (213 + denominator - 1) / denominator), (scaled.Width, scaled.Height));
            Assert.Equal(full.PixelFormat, scaled.PixelFormat);

            // The low-pass sub-band has the colors of the image: the mean of a scaled image is close to the full one
            Assert.InRange(Math.Abs(GetMean(scaled) - GetMean(full)), 0, 8);
        }

        var tooSmall = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 2 << levels }).Dispose());
        Assert.Contains("decomposition levels", tooSmall.Message, StringComparison.Ordinal);

        // A target size takes the largest denominator whose size is still large enough: 38x27 is not
        using var thumbnail = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(40, 20) });
        Assert.Equal((76, 54), (thumbnail.Width, thumbnail.Height));
        using var smallest = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(1, 1) });
        Assert.Equal(((301 + (1 << levels) - 1) >> levels, (213 + (1 << levels) - 1) >> levels), (smallest.Width, smallest.Height));

        static double GetMean(Image image) => GetBytes(image).Average(value => (double)value);
    }

    /// <summary>
    /// An image that does not start at the origin of the reference grid is reduced on the grid: a reduced length is
    /// <c>ceil(x1 / 2^r) - ceil(x0 / 2^r)</c> (B-14), one less than <c>ceil(width / 2^r)</c> for some offsets. A target
    /// size is compared with this size, so the decoded image is never smaller than the target.
    /// </summary>
    [Fact]
    public void ATargetSizeAccountsForTheOffsetOfTheImageOnTheReferenceGrid()
    {
        var data = MoveByOneSample(EncodeImage(33, 17, new Jpeg2000Encoder { Compression = Jpeg2000Compression.Lossless }, seed: 1), 33, 17);
        using var full = Image.Load(data);
        Assert.Equal((33, 17), (full.Width, full.Height));

        // At 1/4, the image is 8x4 (ceil(34 / 4) - 1, ceil(18 / 4) - 1): too small for 5x5, the image is decoded at 1/2
        using var quarter = Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 4 });
        Assert.Equal((8, 4), (quarter.Width, quarter.Height));
        using var thumbnail = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(5, 5) });
        Assert.Equal((16, 8), (thumbnail.Width, thumbnail.Height));
        using var smaller = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(5, 4) });
        Assert.Equal((8, 4), (smaller.Width, smaller.Height));
    }

    /// <summary>
    /// A small image at an offset of the reference grid may have no sample at a resolution level (B-14): this scale is
    /// refused, as is one that leaves no sample to a component, and a target size takes a larger one.
    /// </summary>
    [Theory]
    [InlineData(17, 17, 16)]
    [InlineData(1, 1, 1)]
    public void AScaleWithoutAnySampleIsRefused(int width, int height, int largestDenominator)
    {
        // The encoder writes no more levels than the size of the image allows: the main header is the one of a larger image,
        // of five levels, and the header of the tile gives those of its samples
        var encoder = new Jpeg2000Encoder { Compression = Jpeg2000Compression.Lossless, DecompositionLevels = 5, Container = Jpeg2000Container.Codestream };
        var small = EncodeImage(width, height, encoder, seed: 1);
        var data = ReplaceTile(EncodeImage(64, 64, encoder, seed: 1), small, tile: 0);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(24), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(28), (uint)height);
        data = MoveByOneSample(data, width, height);
        for (var denominator = 2; denominator <= 32; denominator *= 2)
        {
            var options = new ImageDecodeOptions { ScaleDenominator = denominator };
            if (denominator <= largestDenominator)
            {
                using var scaled = Image.Load(data, options);
                Assert.Equal(new Size(((width + denominator) / denominator) - 1, ((height + denominator) / denominator) - 1), scaled.Size);
            }
            else
            {
                var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, options).Dispose());
                Assert.Contains($"no sample below 1/{largestDenominator} of its size", exception.Message, StringComparison.Ordinal);
            }
        }

        using var smallest = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(1, 1) });
        Assert.Equal(new Size(((width + largestDenominator) / largestDenominator) - 1, ((height + largestDenominator) / largestDenominator) - 1), smallest.Size);
    }

    /// <summary>
    /// The samples of an image with a palette are indexes, whose means are other colors: the image is only decoded at its
    /// full size. The stripes of two entries that are not next to each other in the palette would give the entry between them.
    /// </summary>
    [Fact]
    public void AnImageWithAPaletteIsNotReduced()
    {
        var indexes = new Gray8[64 * 64];
        for (var i = 0; i < indexes.Length; i++)
        {
            indexes[i] = new Gray8((byte)(i % 64 / 3 % 2 * 2));
        }

        using var source = Image.ImportPixelData<Gray8>(indexes, 64, 64);
        using var stream = new MemoryStream();
        source.Save(stream, new Jpeg2000Encoder { Container = Jpeg2000Container.Codestream, Compression = Jpeg2000Compression.Lossless });
        var data = Jp2FileBuilder.File(
            stream.ToArray(),
            Jp2FileBuilder.ImageHeader(64, 64, 1, 7),
            Jp2FileBuilder.EnumeratedColor(Jp2FileBuilder.ColorSpaceSrgb),
            Jp2FileBuilder.Palette([7, 7, 7], [255, 255, 255], [0, 0, 0], [255, 0, 0]),
            Jp2FileBuilder.ComponentMapping((0, 1, 0), (0, 1, 1), (0, 1, 2)));
        using var full = Image.Load<Rgb24>(data);
        Assert.Equal(new Rgb24(255, 255, 255), full.Frames[0][0, 0]);
        Assert.Equal(new Rgb24(255, 0, 0), full.Frames[0][3, 0]);
        using var thumbnail = Image.Load<Rgb24>(data, new ImageDecodeOptions { TargetSize = new Size(8, 8) });
        Assert.Equal(GetBytes(full), GetBytes(thumbnail));
        using var region = Image.Load<Rgb24>(data, new ImageDecodeOptions { TargetSize = new Size(8, 8), Region = new Rectangle(3, 5, 1, 1) });
        Assert.Equal(new Rgb24(255, 0, 0), region.Frames[0][0, 0]);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 2 }).Dispose());
        Assert.Contains("palette", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The header of a tile may give it fewer decomposition levels than the main header: its samples are reduced once they
    /// are rebuilt, by the filter an encoder would have used, so a lossless tile gives the samples of the levels it lacks.
    /// </summary>
    [Theory]
    [InlineData(Jpeg2000Compression.Lossless, 0, 1)]
    [InlineData(Jpeg2000Compression.Lossless, 0, 16)]
    [InlineData(Jpeg2000Compression.Lossless, 1, 1)]
    [InlineData(Jpeg2000Compression.Lossy, 0, 1)]
    [InlineData(Jpeg2000Compression.Lossy, 1, 16)]
    public void ATileWithFewerDecompositionLevelsIsReduced(Jpeg2000Compression compression, int tileLevels, int workers)
    {
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers };
        var expected = EncodeImage(601, 277, CreateEncoder(3), seed: 5);
        var data = ReplaceTile(expected, EncodeImage(601, 277, CreateEncoder(tileLevels), seed: 5), tile: 1);
        for (var denominator = 1; denominator <= 8; denominator *= 2)
        {
            using var reference = Image.Load<Rgba32>(expected, new ImageDecodeOptions { ScaleDenominator = denominator });
            using var decoded = Image.Load<Rgba32>(data, new ImageDecodeOptions { ScaleDenominator = denominator, Configuration = configuration });
            Assert.Equal(reference.Size, decoded.Size);
            var difference = GetBytes(reference).Zip(GetBytes(decoded), (a, b) => Math.Abs(a - b)).Max();
            Assert.True(difference <= (compression == Jpeg2000Compression.Lossless ? 0 : 24), $"1/{denominator}: the largest difference is {difference}.");

            // The samples of a region are those of the full decode
            foreach (var region in new[] { new Rectangle(290, 100, 40, 9), new Rectangle(599, 275, 2, 2), new Rectangle(10, 10, 50, 50) })
            {
                using var area = Image.Load<Rgba32>(data, new ImageDecodeOptions { ScaleDenominator = denominator, Region = region, Configuration = configuration });
                var left = Math.Min((region.X + denominator - 1) / denominator, decoded.Width - 1);
                var top = Math.Min((region.Y + denominator - 1) / denominator, decoded.Height - 1);
                for (var y = 0; y < area.Height; y++)
                {
                    for (var x = 0; x < area.Width; x++)
                    {
                        Assert.Equal(decoded.Frames[0][left + x, top + y], area.Frames[0][x, y], message: $"1/{denominator}, region {region}, pixel ({x}, {y})");
                    }
                }
            }
        }

        using var smallest = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(16, 16) });
        Assert.Equal(new Size(76, 35), smallest.Size);

        Jpeg2000Encoder CreateEncoder(int levels) => new() { Compression = compression, Quality = 95, DecompositionLevels = levels, TileWidth = 300, TileHeight = 277, Container = Jpeg2000Container.Codestream };
    }

    /// <summary>
    /// A region is decoded from the tiles it meets and the code-blocks that reach it, and only the samples it needs are
    /// rebuilt: its samples are those of a full decode, at every scale, with one worker or several, on the edges of the
    /// image and of the tiles, whatever the number of decomposition levels.
    /// </summary>
    [Theory]
    [InlineData(Jpeg2000Compression.Lossless, 0, 0)]
    [InlineData(Jpeg2000Compression.Lossless, 100, 64)]
    [InlineData(Jpeg2000Compression.Lossless, 0, 0, 8)]
    [InlineData(Jpeg2000Compression.Lossy, 0, 0)]
    [InlineData(Jpeg2000Compression.Lossy, 128, 128)]
    [InlineData(Jpeg2000Compression.Lossy, 0, 0, 0)]
    [InlineData(Jpeg2000Compression.Lossy, 0, 0, 1)]
    [InlineData(Jpeg2000Compression.Lossy, 0, 0, 8)]
    public void ARegionHasTheSamplesOfAFullDecode(Jpeg2000Compression compression, int tileWidth, int tileHeight, int levels = 5)
    {
        var data = EncodeImage(300, 230, new Jpeg2000Encoder { Compression = compression, TileWidth = tileWidth, TileHeight = tileHeight, DecompositionLevels = levels }, seed: 3);
        Rectangle[] regions = [new(0, 0, 300, 230), new(0, 0, 1, 1), new(299, 229, 1, 1), new(101, 63, 77, 41), new(250, 10, 400, 30), new(63, 0, 2, 230), new(128, 128, 64, 64), new(1, 1, 298, 228), new(150, 0, 1, 1)];
        foreach (var denominator in ((int[])[1, 2, 8]).Where(denominator => denominator <= 1 << levels))
        {
            foreach (var workers in (int[])[1, 16])
            {
                using var full = Image.Load<Rgba32>(data, new ImageDecodeOptions { ScaleDenominator = denominator });
                foreach (var region in regions)
                {
                    var context = $"{compression}, tiles {tileWidth}x{tileHeight}, {levels} levels, 1/{denominator}, {workers} workers, region {region}";
                    using var decoded = Image.Load<Rgba32>(data, new ImageDecodeOptions { ScaleDenominator = denominator, Region = region, Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });

                    // The region is cut to the image, then divided like the image; at least one pixel is kept
                    var x0 = (region.X + denominator - 1) / denominator;
                    var y0 = (region.Y + denominator - 1) / denominator;
                    var x1 = (Math.Min(region.Right, 300) + denominator - 1) / denominator;
                    var y1 = (Math.Min(region.Bottom, 230) + denominator - 1) / denominator;
                    x0 = x1 > x0 ? x0 : Math.Min(x0, full.Width - 1);
                    y0 = y1 > y0 ? y0 : Math.Min(y0, full.Height - 1);
                    x1 = Math.Max(x1, x0 + 1);
                    y1 = Math.Max(y1, y0 + 1);
                    Assert.Equal((x1 - x0, y1 - y0), (decoded.Width, decoded.Height));
                    for (var y = 0; y < decoded.Height; y++)
                    {
                        for (var x = 0; x < decoded.Width; x++)
                        {
                            if (decoded.Frames[0][x, y] != full.Frames[0][x0 + x, y0 + y])
                            {
                                Assert.Fail($"{context}: the pixel ({x}, {y}) is {decoded.Frames[0][x, y]}, not {full.Frames[0][x0 + x, y0 + y]}.");
                            }
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void RegionsAreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageDecodeOptions { Region = new Rectangle(0, 0, 0, 10) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageDecodeOptions { Region = new Rectangle(-1, 0, 10, 10) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageDecodeOptions { Region = new Rectangle(0, 0, 10, -2) });
        Assert.Null(new ImageDecodeOptions().Region);

        // An area out of the image, and a format that only decodes whole images
        var data = EncodeImage(30, 20, new Jpeg2000Encoder(), seed: 1);
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { Region = new Rectangle(30, 0, 5, 5) }).Dispose());
        using var image = Image.Load(data);
        using var png = new MemoryStream();
        image.Save(png, new PngEncoder());
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(png.ToArray(), new ImageDecodeOptions { Region = new Rectangle(0, 0, 5, 5) }).Dispose());
    }

    [Fact]
    public void TrailingZeroBytesAreIgnored()
    {
        var data = EncodeImage(30, 20, new Jpeg2000Encoder(), seed: 1);
        using var expected = Image.Load<Rgba32>(data);
        for (var count = 1; count < 16; count++)
        {
            foreach (var value in new byte[] { 0, 0xFF })
            {
                // Other bytes are a box that is cut, in its header or after it
                var padded = data.Concat(Enumerable.Repeat(value, count)).ToArray();
                if (value is not 0)
                {
                    Assert.Throws<InvalidImageContentException>(() => Image.Load(padded).Dispose());
                    continue;
                }

                using var image = Image.Load<Rgba32>(padded);
                Assert.Equal(GetBytes(expected), GetBytes(image));
                using var streamed = Image.Load<Rgba32>(new MemoryStream(padded));
                Assert.Equal(GetBytes(expected), GetBytes(streamed));
                Assert.Equal(expected.Size, Image.Identify(padded, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }).Size);
            }
        }
    }

    [Fact]
    public void ASequentialReaderReadsTheScaledImage()
    {
        var data = EncodeImage(301, 213, new Jpeg2000Encoder(), seed: 5);
        using var expected = Image.Load<Rgba32>(data, new ImageDecodeOptions { ScaleDenominator = 4 });
        using var reader = Image.OpenReader<Rgba32>(new MemoryStream(data), new ImageReaderOptions { ScaleDenominator = 4 });
        Assert.Equal(new Size(76, 54), reader.Info.Size);
        using var frame = reader.ReadFrame();
        Assert.NotNull(frame);
        Assert.Equal(GetBytes(expected), GetBytes(frame));
        Assert.Null(reader.ReadFrame());
    }

    [Theory]
    [InlineData(Jpeg2000ProgressionOrder.Lrcp, Jpeg2000Compression.Lossless)]
    [InlineData(Jpeg2000ProgressionOrder.Rpcl, Jpeg2000Compression.Lossless)]
    [InlineData(Jpeg2000ProgressionOrder.Cprl, Jpeg2000Compression.Lossy)]
    public void AQualityLayerLimitDecodesTheFirstLayers(Jpeg2000ProgressionOrder order, Jpeg2000Compression compression)
    {
        var encoder = new Jpeg2000Encoder
        {
            Compression = compression,
            ProgressionOrder = order,
            TileWidth = 64,
            TileHeight = 48,
            QualityLayers = [Jpeg2000QualityLayer.FromBitsPerPixel(0.25), Jpeg2000QualityLayer.FromBitsPerPixel(1), compression == Jpeg2000Compression.Lossless ? Jpeg2000QualityLayer.Complete : Jpeg2000QualityLayer.FromBitsPerPixel(4)],
        };
        var data = EncodeImage(150, 100, encoder, seed: 2);
        using var full = Image.Load(data);
        var fullBytes = GetBytes(full);

        // A limit of at least the number of layers decodes them all
        foreach (var limit in new[] { 3, 4, 1000 })
        {
            using var all = Image.Load(data, LayerLimit(limit));
            Assert.Equal(fullBytes, GetBytes(all));
        }

        // Each layer refines the image
        var errors = new List<double>();
        for (var limit = 1; limit <= 2; limit++)
        {
            using var limited = Image.Load(data, LayerLimit(limit));
            var bytes = GetBytes(limited);
            errors.Add(bytes.Zip(fullBytes, (first, second) => Math.Abs(first - second)).Average());
        }

        Assert.True(errors[0] > errors[1] && errors[1] > 0, $"The mean errors of the layers are {string.Join(", ", errors)}.");

        // A sequential reader decodes the same layers
        using var expected = Image.Load<Rgba32>(data, LayerLimit(1));
        using var reader = Image.OpenReader<Rgba32>(new MemoryStream(data), new ImageReaderOptions { Configuration = LayerLimit(1).Configuration });
        using var frame = reader.ReadFrame();
        Assert.NotNull(frame);
        Assert.Equal(GetBytes(expected), GetBytes(frame));
    }

    [Fact]
    public void TheQualityLayerLimitIsPositive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Jpeg2000DecodingOptions { QualityLayerLimit = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Jpeg2000DecodingOptions { QualityLayerLimit = -1 });
        Assert.Throws<ArgumentNullException>(() => new ImageConfiguration { Jpeg2000Decoding = null! });
        Assert.Same(Jpeg2000DecodingOptions.Default, ImageConfiguration.Default.Jpeg2000Decoding);
        Assert.Null(Jpeg2000DecodingOptions.Default.QualityLayerLimit);
    }

    private static ImageDecodeOptions LayerLimit(int layers) => new() { Configuration = new ImageConfiguration { Jpeg2000Decoding = new Jpeg2000DecodingOptions { QualityLayerLimit = layers } } };

    /// <summary>
    /// The memory of a decode follows what it produces: a decode at a quarter of the size allocates a sixteenth of the
    /// planes, a region inside one tile decodes that tile only, and a region of an image of one tile rebuilds the samples
    /// it needs only.
    /// </summary>
    [Theory]
    [InlineData(Jpeg2000Compression.Lossless, 1)]
    [InlineData(Jpeg2000Compression.Lossy, 1)]
    [InlineData(Jpeg2000Compression.Lossy, 16)]
    public void ScaledDecodesAndRegionsAllocateWhatTheyProduce(Jpeg2000Compression compression, int workers)
    {
        var data = EncodeImage(1024, 768, new Jpeg2000Encoder { Compression = compression, TileWidth = 256, TileHeight = 256 }, seed: 8);
        var full = MeasurePeak(data, scaleDenominator: 1, region: null);
        var quarter = MeasurePeak(data, scaleDenominator: 4, region: null);
        var region = MeasurePeak(data, scaleDenominator: 1, new Rectangle(300, 300, 100, 100));

        // The full decode holds the image (4 bytes a pixel) and the planes of a tile (4 bytes a sample); a region holds the
        // part of the one tile it meets that it needs
        Assert.True(quarter < full / 4, $"Full: {full} bytes; a quarter: {quarter} bytes.");
        Assert.True(region < full / 2, $"Full: {full} bytes; a region: {region} bytes.");

        // One tile: the planes of the tile are 4 times the image, and the areas a region needs are a few more samples than
        // the region (rebuilding the whole tile kept 85 % of the memory of a full decode); the compressed tile is read whole,
        // and the workers have their own buffers
        var oneTile = EncodeImage(1024, 768, new Jpeg2000Encoder { Compression = compression }, seed: 8);
        var oneTileFull = MeasurePeak(oneTile, scaleDenominator: 1, region: null);
        var oneTileRegion = MeasurePeak(oneTile, scaleDenominator: 1, new Rectangle(300, 300, 100, 100));
        Assert.True(oneTileRegion - oneTile.Length < (oneTileFull - oneTile.Length) / 5, $"Full: {oneTileFull} bytes; a region: {oneTileRegion} bytes; the file: {oneTile.Length} bytes.");

        // A region whose planes would exceed the limit of a full decode
        var limit = new ImageResourceLimits { MaxLiveAllocationBytes = oneTileRegion + (512 * 1024) };
        Assert.True(limit.MaxLiveAllocationBytes < oneTileFull);
        using var viewport = Image.Load(oneTile, new ImageDecodeOptions { Region = new Rectangle(300, 300, 100, 100), Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers, Limits = limit } });
        Assert.Equal(new Size(100, 100), viewport.Size);

        long MeasurePeak(byte[] data, int scaleDenominator, Rectangle? region)
        {
            using var tracking = new AllocationTracking();
            using var image = Image.Load(data, new ImageDecodeOptions { ScaleDenominator = scaleDenominator, Region = region, Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
            return tracking.Scopes.Max(static scope => scope.GetDiagnostics().PeakLiveBytes);
        }
    }

    /// <summary>Codes an image of flat areas, gradients, noise and translucent pixels with the encoder of the library.</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static byte[] EncodeImage(int width, int height, Jpeg2000Encoder encoder, int seed)
    {
        var random = new Random(seed);
        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = (((x / 23) + (y / 17)) % 3) switch
                {
                    0 => new Rgba32((byte)(x * 3), (byte)(y * 5), (byte)(x + y), 255),
                    1 => new Rgba32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)),
                    _ => new Rgba32(40, 120, 200, (byte)x),
                };
            }
        }

        using var image = Image.ImportPixelData<Rgba32>(pixels, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    /// <summary>
    /// Replaces a tile of a codestream by the one of another codestream of the same image, whose coding style and
    /// quantization (the COD and COC, QCD and QCC marker segments of its main header) go to the header of the tile.
    /// </summary>
    private static byte[] ReplaceTile(byte[] codestream, byte[] other, int tile)
    {
        var (start, end) = FindTile(codestream, tile);
        var (otherStart, otherEnd) = FindTile(other, tile);
        byte[] part = [.. other[otherStart..(otherStart + 12)], .. GetCodingSegments(other).SelectMany(segment => segment), .. other[(otherStart + 12)..otherEnd]];
        BinaryPrimitives.WriteUInt32BigEndian(part.AsSpan(6), (uint)part.Length);
        return [.. codestream[..start], .. part, .. codestream[end..]];

        static (int Start, int End) FindTile(byte[] codestream, int tile)
        {
            var position = codestream.AsSpan().IndexOf([(byte)0xFF, (byte)0x90, (byte)0x00, (byte)0x0A]);
            while (BinaryPrimitives.ReadUInt16BigEndian(codestream.AsSpan(position + 4)) != tile)
            {
                position += (int)BinaryPrimitives.ReadUInt32BigEndian(codestream.AsSpan(position + 6));
            }

            return (position, position + (int)BinaryPrimitives.ReadUInt32BigEndian(codestream.AsSpan(position + 6)));
        }

        static List<byte[]> GetCodingSegments(byte[] codestream)
        {
            var segments = new List<byte[]>();
            var position = 2;
            while (codestream[position + 1] != 0x90)
            {
                var end = position + 2 + BinaryPrimitives.ReadUInt16BigEndian(codestream.AsSpan(position + 2));
                if (codestream[position + 1] is 0x52 or 0x53 or 0x5C or 0x5D)
                {
                    segments.Add(codestream[position..end]);
                }

                position = end;
            }

            return segments;
        }
    }

    /// <summary>
    /// Moves an image and its only tile by one sample on the reference grid: the SIZ fields follow SOC, the marker, its length
    /// and Rsiz (Xsiz, Ysiz, XOsiz, YOsiz, XTsiz, YTsiz, XTOsiz, YTOsiz).
    /// </summary>
    private static byte[] MoveByOneSample(byte[] data, int width, int height)
    {
        var siz = data.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0x4F, 0xFF, 0x51]) + 8;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(siz), (uint)width + 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(siz + 4), (uint)height + 1);
        foreach (var offset in new[] { 8, 12, 24, 28 })
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(siz + offset), 1);
        }

        return data;
    }

    private static ImageDecodeOptions WithWorkers(int workers) => new() { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } };

    /// <summary>Codes an image of flat areas, gradients and noise with the encoder of the library: one tile of 64x64 code-blocks.</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static byte[] EncodeLargeImage(PixelFormat format, Jpeg2000Compression compression, int width, int height, int seed)
    {
        Assert.InRange((long)width * height, RowBands.MinPixelsForParallelism, long.MaxValue);
        var random = new Random(seed);
        var pixels = new Rgba64[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = (((x / 37) + (y / 29)) % 3) switch
                {
                    0 => new Rgba64((ushort)(x * 190), (ushort)(y * 270), (ushort)((x + y) * 120), 65535),
                    1 => new Rgba64((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536)),
                    _ => new Rgba64(9000, 30000, 52000, (ushort)(x * 211)),
                };
            }
        }

        using var source = Image.ImportPixelData<Rgba64>(pixels, width, height);
        var flatten = new PixelConversionOptions { BackgroundColor = new Rgba64(65535, 65535, 65535, 65535) };
        using Image image = format switch
        {
            PixelFormat.Gray8 => source.CloneAs<Gray8>(flatten),
            PixelFormat.Rgb24 => source.CloneAs<Rgb24>(flatten),
            PixelFormat.Rgba32 => source.CloneAs<Rgba32>(),
            PixelFormat.Rgba64 => source.Clone(),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        using var stream = new MemoryStream();
        image.Save(stream, new Jpeg2000Encoder { Compression = compression, Container = Jpeg2000Container.Codestream });
        return stream.ToArray();
    }

    private static ImageIdentifyOptions FullScan => new() { Mode = ImageIdentifyMode.FullScan };

    private static byte[] XmpPacket => "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>\n"u8.ToArray();

    private static byte[] GetBytes(Image image)
    {
        var bytes = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(image.PixelFormat)];
        image.Frames[0].CopyPixelBytesTo(bytes);
        return bytes;
    }

    private static ushort[] GetWords(Image image) => unsafe(MemoryMarshal.Cast<byte, ushort>(GetBytes(image))).ToArray();

    private static Rgba64[] GetPixels(ImageFrame<Rgba64> frame)
    {
        var pixels = new Rgba64[frame.Width * frame.Height];
        frame.CopyPixelDataTo(pixels);
        return pixels;
    }

    private static byte[] GetFile(string name) => name switch
    {
        nameof(Jpeg2000TestFiles.Gray) => Jpeg2000TestFiles.Gray,
        nameof(Jpeg2000TestFiles.Rgb) => Jpeg2000TestFiles.Rgb,
        nameof(Jpeg2000TestFiles.RgbaFile) => Jpeg2000TestFiles.RgbaFile,
        nameof(Jpeg2000TestFiles.GrayAlpha) => Jpeg2000TestFiles.GrayAlpha,
        nameof(Jpeg2000TestFiles.Gray16) => Jpeg2000TestFiles.Gray16,
        nameof(Jpeg2000TestFiles.Rgb16File) => Jpeg2000TestFiles.Rgb16File,
        nameof(Jpeg2000TestFiles.RgbIrreversible) => Jpeg2000TestFiles.RgbIrreversible,
        nameof(Jpeg2000TestFiles.Tiled) => Jpeg2000TestFiles.Tiled,
        nameof(Jpeg2000TestFiles.Subsampled) => Jpeg2000TestFiles.Subsampled,
        nameof(Jpeg2000TestFiles.Gray4) => Jpeg2000TestFiles.Gray4,
        nameof(Jpeg2000TestFiles.Gray12) => Jpeg2000TestFiles.Gray12,
        nameof(Jpeg2000TestFiles.HighThroughputGray) => Jpeg2000TestFiles.HighThroughputGray,
        nameof(Jpeg2000TestFiles.HighThroughputRgb) => Jpeg2000TestFiles.HighThroughputRgb,
        nameof(Jpeg2000TestFiles.HighThroughputLayers) => Jpeg2000TestFiles.HighThroughputLayers,
        nameof(Jpeg2000TestFiles.Signed) => Jpeg2000TestFiles.Signed,
        nameof(Jpeg2000TestFiles.SignedGray12) => Jpeg2000TestFiles.SignedGray12,
        nameof(Jpeg2000TestFiles.SignedRgb) => Jpeg2000TestFiles.SignedRgb,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown file."),
    };

    private static ImageIdentifyOptions Limits(ImageResourceLimits limits, ImageIdentifyMode mode = ImageIdentifyMode.Header)
        => new() { Mode = mode, Configuration = new ImageConfiguration { Limits = limits } };
}
