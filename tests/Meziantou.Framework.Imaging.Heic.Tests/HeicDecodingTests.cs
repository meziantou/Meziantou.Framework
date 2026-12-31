using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Heif;
using Meziantou.Framework.Imaging.TestHarness.Pixels;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Decoding of HEIC files without any tool: the lossless files of <see cref="HeicTestFiles"/>, whose pixels are known, as
/// they are and laid out differently by <see cref="HeifFileBuilder"/>. The files of the corpus and the reference decoders
/// cover the coding tools and the color conversion; these tests cover what the container asks of the decoder.
/// </summary>
public sealed class HeicDecodingTests
{
    private static void AssertBlocks(RawPixelBuffer pixels, int frame = 0, string? message = null)
    {
        for (var y = 0; y < pixels.Height; y++)
        {
            for (var x = 0; x < pixels.Width; x++)
            {
                var expected = HeicTestFiles.GetBlockSample(x, y, frame);
                var actual = (pixels.GetSample(x, y, 0), pixels.GetSample(x, y, 1), pixels.GetSample(x, y, 2));
                Assert.True(expected == actual, $"{message}: pixel ({x}, {y}) is {actual}, {expected} expected.");
            }
        }
    }

    private static void AssertSource(RawPixelBuffer pixels, bool hasAlpha = false, string? message = null)
    {
        for (var y = 0; y < pixels.Height; y++)
        {
            for (var x = 0; x < pixels.Width; x++)
            {
                var (r, g, b, a) = HeicTestFiles.GetSourceSample(x, y);
                var actual = (pixels.GetSample(x, y, 0), pixels.GetSample(x, y, 1), pixels.GetSample(x, y, 2), hasAlpha ? pixels.GetSample(x, y, 3) : -1);
                Assert.True((r, g, b, hasAlpha ? a : -1) == actual, $"{message}: pixel ({x}, {y}) is {actual}, ({r}, {g}, {b}, {(hasAlpha ? a : -1)}) expected.");
            }
        }
    }

    [Fact]
    public void ALosslessImageDecodesToItsSource()
    {
        var info = Image.Identify(HeicTestFiles.Rgb, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.Equal((ImageFormat.Heic, 8, 6, PixelFormat.Rgb24, ImageColorModel.Rgb, 8), (info.Format, info.Width, info.Height, info.PixelFormat, info.ColorModel, info.BitsPerComponent));
        Assert.Equal(new CicpColorDescription(1, 13, 0, fullRange: true), info.Metadata.Cicp);

        using var image = Image.Load(HeicTestFiles.Rgb);
        Assert.Equal(ImageFormat.Heic, image.Metadata.SourceFormat);
        Assert.Equal((8, 6, PixelFormat.Rgb24), (image.Width, image.Height, image.PixelFormat));
        Assert.Single(image.Frames);
        AssertSource(ImageSnapshots.CaptureFrame(image.Frames[0]));
    }

    [Fact]
    public void TheAlphaPlaneIsAnAuxiliaryImage()
    {
        var info = Image.Identify(HeicTestFiles.Rgba);
        Assert.Equal((PixelFormat.Rgba32, ImageColorModel.Rgba, true), (info.PixelFormat, info.ColorModel, info.MayHaveTransparency));

        using var image = Image.Load(HeicTestFiles.Rgba);
        Assert.Equal(PixelFormat.Rgba32, image.PixelFormat);
        AssertSource(ImageSnapshots.CaptureFrame(image.Frames[0]), hasAlpha: true);

        // The alpha type of MIAF files instead of the one of HEVC
        var file = ReferenceHeif.Parse(HeicTestFiles.Rgba);
        Assert.Equal(ReferenceHeif.HevcAlphaAuxiliaryType, file.AlphaItem!.AuxiliaryType);
        var builder = HeifFileBuilder.From(HeicTestFiles.Rgba);
        var auxiliaryType = file.AlphaItem.Find("auxC")!.Index;
        builder.Properties[auxiliaryType - 1] = HeifFileBuilder.AuxiliaryType(ReferenceHeif.AlphaAuxiliaryType);
        using var generic = Image.Load(builder.Build());
        AssertSource(ImageSnapshots.CaptureFrame(generic.Frames[0]), hasAlpha: true);

        // An auxiliary image of another type is not an alpha plane
        builder.Properties[auxiliaryType - 1] = HeifFileBuilder.AuxiliaryType("urn:mpeg:hevc:2015:auxid:2");
        using var opaque = Image.Load(builder.Build());
        Assert.Equal(PixelFormat.Rgb24, opaque.PixelFormat);
        AssertSource(ImageSnapshots.CaptureFrame(opaque.Frames[0]));
    }

    [Fact]
    public void AGrayImageDecodesToItsSource()
    {
        using var image = Image.Load(HeicTestFiles.Gray);
        Assert.Equal((8, 6), (image.Width, image.Height));
        var pixels = ImageSnapshots.CaptureFrame(image.Frames[0]);
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var (r, g, _, _) = HeicTestFiles.GetSourceSample(x, y);
                Assert.Equal((r + g) & 255, pixels.GetSample(x, y, 0));
            }
        }
    }

    [Fact]
    public void TenBitSamplesAreScaledToSixteenBits()
    {
        var info = Image.Identify(HeicTestFiles.Deep);
        Assert.Equal((PixelFormat.Rgb48, 10), (info.PixelFormat, info.BitsPerComponent));

        using var image = Image.Load(HeicTestFiles.Deep);
        var pixels = ImageSnapshots.CaptureFrame(image.Frames[0]);
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var (r, g, b, _) = HeicTestFiles.GetSourceSample(x, y);
                var expected = (Scale(HeicTestFiles.ToTenBits(r, x)), Scale(HeicTestFiles.ToTenBits(g, x)), Scale(HeicTestFiles.ToTenBits(b, x)), 65535);
                Assert.Equal(expected, (pixels.GetSample(x, y, 0), pixels.GetSample(x, y, 1), pixels.GetSample(x, y, 2), pixels.GetSample(x, y, 3)));
            }
        }

        static int Scale(int sample) => ((sample * 65535) + 511) / 1023;
    }

    [Fact]
    public void TheTilesOfAGridAreAssembled()
    {
        var file = ReferenceHeif.Parse(HeicTestFiles.Grid);
        Assert.Equal("grid", file.PrimaryItem!.Type);
        Assert.Equal((2, 3, 130L, 70L), file.ReadGridDescriptor(file.PrimaryItem));

        using var image = Image.Load(HeicTestFiles.Grid);
        Assert.Equal((130, 70), (image.Width, image.Height));
        AssertBlocks(ImageSnapshots.CaptureFrame(image.Frames[0]));
    }

    [Fact]
    public void AGridFailsAtATileOfItsLastRow()
    {
        // The rows of a grid are converted as soon as their row of tiles is decoded: a tile of the last row that is truncated
        // still fails the load, with the error of a grid whose rows are converted at the end, and the image is released
        var file = ReferenceHeif.Parse(HeicTestFiles.Grid);
        var lastTile = file.GetGridTiles(file.PrimaryItem!)[^1];
        var builder = HeifFileBuilder.From(HeicTestFiles.Grid);
        var tile = builder.GetItem(lastTile.Id);
        tile.Data = tile.Data[..(tile.Data.Length / 2)];
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(builder.Build()));
        Assert.Contains("truncated", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    [InlineData(64)]
    public void TheTilesOfAGridAreDecodedByWorkersAsByOne(int workers)
    {
        // 64 workers are more than the 20 tiles
        var data = CreateLargeGrid(rows: 4, columns: 5).Build();
        using var expected = Image.Load(data);
        using var image = Image.Load(data, WithWorkers(workers));
        Assert.Equal((320, 256), (image.Width, image.Height));
        Assert.Equal(ImageSnapshots.CaptureFrame(expected.Frames[0]).ToArray(), ImageSnapshots.CaptureFrame(image.Frames[0]).ToArray());

        // A forward-only stream gives the same image
        using var stream = new MemoryStream(data);
        using var streamed = Image.Load(stream, WithWorkers(workers));
        Assert.Equal(ImageSnapshots.CaptureFrame(expected.Frames[0]).ToArray(), ImageSnapshots.CaptureFrame(streamed.Frames[0]).ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(16)]
    public void AGridDecodedByWorkersFailsWithTheErrorOfItsFirstFailingTile(int workers)
    {
        // Tile 6 is truncated and tile 13 has no picture (an end of sequence NAL unit): the error is the one of tile 6 alone,
        // whichever tile fails first
        var first = CreateLargeGrid(rows: 4, columns: 5);
        var tiles = first.References.Single(reference => reference.Type == "dimg").ToItemIds;
        first.GetItem(tiles[6]).Data = first.GetItem(tiles[6]).Data[..40];
        var expected = Assert.Throws<InvalidImageContentException>(() => Image.Load(first.Build()));

        var both = CreateLargeGrid(rows: 4, columns: 5);
        both.GetItem(tiles[6]).Data = both.GetItem(tiles[6]).Data[..40];
        both.GetItem(tiles[13]).Data = EndOfSequence;
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(both.Build(), WithWorkers(workers)));
        Assert.Equal(expected.Message, exception.Message);

        // Tile 13 alone fails differently
        var last = CreateLargeGrid(rows: 4, columns: 5);
        last.GetItem(tiles[13]).Data = EndOfSequence;
        var other = Assert.Throws<InvalidImageContentException>(() => Image.Load(last.Build(), WithWorkers(workers)));
        Assert.NotEqual(expected.Message, other.Message);
    }

    /// <summary>
    /// An image whose rows of coding tree blocks are substreams of the wavefront, as the encoder writes a large still image
    /// (and x265 its streams): the rows of the image are decoded by the workers, and a grid of such tiles, which the
    /// encoder writes only for the tests, by one worker per tile, with the pixels of one worker.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    public void TheRowsOfTheWavefrontAreDecodedByWorkersAsByOne(int workers)
    {
        const int Width = 352;
        const int Height = 272;
        var pixels = new Rgb24[Width * Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var (r, g, b) = HeicTestFiles.GetBlockSample(x, y);
                pixels[(y * Width) + x] = new Rgb24((byte)(r ^ (x * y)), (byte)g, (byte)(b + x));
            }
        }

        using var source = Image.ImportPixelData<Rgb24>(pixels, Width, Height);
        using var output = new MemoryStream();
        source.Save(output, new HeicEncoder { Compression = HeicCompression.Lossy, Quality = 60, Effort = 1 });
        var still = output.ToArray();
        byte[] grid;
        Internals.HeicPictureEncoder.TestWavefront = true;
        try
        {
            output.SetLength(0);
            source.Save(output, new HeicEncoder { Compression = HeicCompression.Lossy, Quality = 60, Effort = 1, GridTileSize = new Size(192, 160) });
            grid = output.ToArray();
        }
        finally
        {
            Internals.HeicPictureEncoder.TestWavefront = false;
        }

        foreach (var data in (byte[][])[still, grid])
        {
            using var expected = Image.Load(data);
            using var image = Image.Load(data, WithWorkers(workers));
            Assert.Equal((Width, Height), (image.Width, image.Height));
            Assert.Equal(ImageSnapshots.CaptureFrame(expected.Frames[0]).ToArray(), ImageSnapshots.CaptureFrame(image.Frames[0]).ToArray());
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void TilesWhoseConfigurationRecordsAlternateAreDecodedAsTilesThatShareOne(int workers)
    {
        // A grid of 4 x 2 tiles whose items use two copies of one configuration record in turn: each record keeps its
        // parameter sets for the tiles that follow
        var pixels = new Rgb24[256 * 128];
        for (var i = 0; i < pixels.Length; i++)
        {
            var (r, g, b) = HeicTestFiles.GetBlockSample(i % 256, i / 256);
            pixels[i] = new Rgb24((byte)r, (byte)g, (byte)b);
        }

        using var source = Image.ImportPixelData<Rgb24>(pixels, 256, 128);
        using var output = new MemoryStream();
        source.Save(output, new HeicEncoder { Compression = HeicCompression.Lossy, Quality = 60, Effort = 1, GridTileSize = new Size(64, 64) });
        var data = output.ToArray();
        var builder = HeifFileBuilder.From(data);
        var tiles = builder.Items.Where(item => item.Type == "hvc1").OrderBy(item => item.Id).ToList();
        Assert.HasCount(8, tiles);
        var association = Enumerable.Range(0, tiles[0].Associations.Count).Single(index => System.Text.Encoding.Latin1.GetString(builder.Properties[tiles[0].Associations[index].PropertyIndex - 1].AsSpan(4, 4)) == "hvcC");
        var copy = builder.AddProperty(builder.Properties[tiles[0].Associations[association].PropertyIndex - 1]);
        for (var i = 1; i < tiles.Count; i += 2)
        {
            tiles[i].Associations[association] = (copy, tiles[i].Associations[association].IsEssential);
        }

        using var expected = Image.Load(data);
        using var image = Image.Load(builder.Build(), WithWorkers(workers));
        Assert.Equal(ImageSnapshots.CaptureFrame(expected.Frames[0]).ToArray(), ImageSnapshots.CaptureFrame(image.Frames[0]).ToArray());
    }

    /// <summary>Areas of an image of <paramref name="width"/> by <paramref name="height"/> pixels: single pixels, areas across tiles of 64 pixels, areas that extend past the image, and the whole image.</summary>
    private static Rectangle[] GetRegions(int width, int height) =>
    [
        new(0, 0, 1, 1),
        new(width - 1, height - 1, 1, 1),
        new(width / 3, height / 4, 1, 1),
        new(3, 2, width / 2, height / 3),
        new(Math.Min(width - 1, 63), 0, 2, height),
        new(0, Math.Min(height - 1, 63), width, 2),
        new(Math.Min(width - 1, 61), Math.Min(height - 1, 62), 5, 5),
        new(width / 5, height / 2, 7, height),
        new(width - 2, height - 2, int.MaxValue - width, int.MaxValue - height),
        new(0, 0, width, height),
    ];

    private static byte[] GetFrameBytes(ImageFrame frame)
    {
        var bytes = new byte[frame.Width * frame.Height * PixelFormats.GetBytesPerPixel(frame.PixelFormat)];
        frame.CopyPixelBytesTo(bytes);
        return bytes;
    }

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

    /// <summary>Checks that every area of <see cref="GetRegions"/> decodes, in every frame, to the pixels of the full decode in that area, with one and several workers.</summary>
    private static void AssertRegionsAreCropsOfTheFullDecode(byte[] data)
    {
        using var full = Image.Load(data);
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(full.PixelFormat);
        var expected = full.Frames.Select(GetFrameBytes).ToArray();
        foreach (var region in GetRegions(full.Width, full.Height))
        {
            var area = Rectangle.Intersect(region, new Rectangle(0, 0, full.Width, full.Height));
            foreach (var workers in new[] { 1, 16 })
            {
                using var actual = Image.Load(data, new ImageDecodeOptions { Region = region, Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
                Assert.Equal(area.Size, actual.Size);
                Assert.Equal(full.PixelFormat, actual.PixelFormat);
                Assert.Equal(full.Frames.Count, actual.Frames.Count);
                for (var frame = 0; frame < expected.Length; frame++)
                {
                    if (!Crop(expected[frame], full.Width, bytesPerPixel, area).AsSpan().SequenceEqual(GetFrameBytes(actual.Frames[frame])))
                        Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"Frame {frame} of the region {region} decoded by {workers} workers differs from the full decode."));
                }
            }
        }
    }

    /// <summary>The files of <see cref="ARegionHasThePixelsOfTheFullDecodeInThatArea"/>: grids of lossless and lossy 4:2:0 tiles, images that are not grids, with and without alpha, large enough that a region does not decode their last rows, and a sequence.</summary>
    public static TheoryData<string> RegionFiles => ["grid", "large-grid", "lossy-grid", "transparent-grid", "rgba", "gray", "large-still", "large-transparent-still", "large-lossless-still", "sequence"];

    private static byte[] GetRegionFile(string name)
    {
        switch (name)
        {
            case "grid":
                return HeicTestFiles.Grid;
            case "large-grid":
                return CreateLargeGrid(rows: 4, columns: 5).Build();
            case "rgba":
                return HeicTestFiles.Rgba;
            case "gray":
                return HeicTestFiles.Gray;
            case "sequence":
                return HeicTestFiles.Sequence;
            case "large-still":
                return CreateLargeStill(transparent: false, lossless: false);
            case "large-transparent-still":
                return CreateLargeStill(transparent: true, lossless: false);
            case "large-lossless-still":
                return CreateLargeStill(transparent: false, lossless: true);
            default:
                // Tiles of 64x64 of 4:2:0 samples, whose chroma is upsampled across the edges of the tiles
                using (var source = HeifEncoderTestImages.CreateImage(200, 150, seed: 3, transparent: name == "transparent-grid"))
                using (var output = new MemoryStream())
                {
                    source.Save(output, new HeicEncoder { Compression = HeicCompression.Lossy, ChromaSubsampling = HeicChromaSubsampling.Ratio420, Quality = 60, Effort = 1, GridTileSize = new Size(64, 64) });
                    return output.ToArray();
                }
        }
    }

    [Theory]
    [MemberData(nameof(RegionFiles))]
    public void ARegionHasThePixelsOfTheFullDecodeInThatArea(string name) => AssertRegionsAreCropsOfTheFullDecode(GetRegionFile(name));

    // A copy of a file whose grid lists some of its tiles several times, or the same image from an item for each tile
    private static byte[] RepeatTiles(byte[] data, bool distinctItems)
    {
        var builder = HeifFileBuilder.From(data);
        foreach (var (_, _, tiles) in builder.References.Where(reference => reference.Type is "dimg").ToArray())
        {
            var sources = tiles.ToArray();
            for (var i = 0; i < tiles.Length; i++)
            {
                var source = builder.GetItem(sources[i * i % 7 % 3]);
                tiles[i] = source.Id;
                if (!distinctItems)
                    continue;

                var item = builder.AddItem(builder.Items.Max(other => other.Id) + 1, source.Type, source.Data);
                item.IsHidden = true;
                foreach (var association in source.Associations)
                {
                    item.Associations.Add(association);
                }

                tiles[i] = item.Id;
            }
        }

        return builder.Build();
    }

    [Theory]
    [InlineData("grid", 1)]
    [InlineData("large-grid", 1)]
    [InlineData("large-grid", 16)]
    [InlineData("lossy-grid", 1)]
    [InlineData("lossy-grid", 3)]
    [InlineData("transparent-grid", 1)]
    [InlineData("transparent-grid", 3)]
    public void ATileThatAGridRepeatsIsCopied(string name, int workers)
    {
        var options = new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } };
        using var expected = Image.Load(RepeatTiles(GetRegionFile(name), distinctItems: true), options);
        var repeated = RepeatTiles(GetRegionFile(name), distinctItems: false);
        using var image = Image.Load(repeated, options);
        Assert.Equal(GetFrameBytes(expected.Frames[0]), GetFrameBytes(image.Frames[0]));
        Assert.True(image.Owner.Scope.GetDiagnostics().TotalAllocations * 5 < expected.Owner.Scope.GetDiagnostics().TotalAllocations * 4);
        AssertRegionsAreCropsOfTheFullDecode(repeated);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(16)]
    public void TheDecodingOfATileThatIsNotKeptIsBoundedWhateverTheNumberOfWorkers(int workers)
    {
        // A grid of 64 rows of the same tile of 16 x 16 pixels, which starts with 50,000 empty NAL units. The samples of a
        // row are written before the ones of the next row are decoded: each row decodes the tile again
        using var source = new Image<Rgba32>(16, 16);
        using var stream = new MemoryStream();
        source.Save(stream, new HeicEncoder { ChromaSubsampling = HeicChromaSubsampling.Ratio444 });
        byte[] Grid(int units)
        {
            var builder = HeifFileBuilder.From(stream.ToArray());
            var coded = builder.GetItem(builder.PrimaryItemId!.Value);
            coded.IsHidden = true;
            coded.Data = [.. Enumerable.Repeat<byte[]>([0, 0, 0, 3, 0x46, 1, 0x50], units).SelectMany(unit => unit), .. coded.Data];
            builder.AddItem(100, "grid", HeifFileBuilder.GridDescriptor(64, 16, 256, 1024), builder.AddProperty(HeifFileBuilder.ImageSize(256, 1024)));
            builder.References.Clear();
            builder.References.Add(("dimg", 100, [.. Enumerable.Repeat(coded.Id, 64 * 16)]));
            builder.PrimaryItemId = 100;
            return builder.Build();
        }

        var options = new ImageDecodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } };
        using (var image = Image.Load(Grid(units: 10), options))
        {
            Assert.Equal((256, 1024), (image.Width, image.Height));
        }

        var exception = Assert.Throws<ImageResourceLimitException>(() => Image.Load(Grid(units: 50_000), options).Dispose());
        Assert.Equal(ImageResourceLimitKind.Unknown, exception.Kind);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public void OnlyTheTilesThatARegionNeedsAreDecoded(int workers)
    {
        // Every tile but the second one of the second row is truncated: the full image fails, an area inside that tile (and
        // farther than the margin of the chroma from its edges) does not decode the others
        var region = new Rectangle(64 + 10, 64 + 10, 40, 30);
        using var full = Image.Load(CreateLargeGrid(rows: 4, columns: 5).Build());
        var expected = Crop(GetFrameBytes(full.Frames[0]), full.Width, PixelFormats.GetBytesPerPixel(full.PixelFormat), region);
        var damaged = CreateLargeGrid(rows: 4, columns: 5);
        var tiles = damaged.References.Single(reference => reference.Type == "dimg").ToItemIds;
        for (var i = 0; i < tiles.Length; i++)
        {
            if (i != 6)
            {
                damaged.GetItem(tiles[i]).Data = damaged.GetItem(tiles[i]).Data[..40];
            }
        }

        var data = damaged.Build();
        Assert.Throws<InvalidImageContentException>(() => Image.Load(data, WithWorkers(workers)));
        using var actual = Image.Load(data, new ImageDecodeOptions { Region = region, Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
        Assert.Equal(expected, GetFrameBytes(actual.Frames[0]));
    }

    [Fact]
    public void ARegionOfAGridHoldsThePlanesOfItsTilesOnly()
    {
        var data = CreateLargeGrid(rows: 4, columns: 5).Build();
        using var full = Image.Load(data);
        using var region = Image.Load(data, new ImageDecodeOptions { Region = new Rectangle(74, 74, 40, 30) });
        var fullPeak = full.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        var regionPeak = region.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        Assert.True(regionPeak * 4 < fullPeak, string.Create(CultureInfo.InvariantCulture, $"Peak {regionPeak} bytes for the region, {fullPeak} bytes for the image."));
    }

    [Fact]
    public void ARegionOfAnImageThatIsNotAGridHoldsItsRowsOnly()
    {
        var data = CreateLargeStill(transparent: true, lossless: false, width: 512, height: 1024);
        using var full = Image.Load(data);
        using var region = Image.Load(data, new ImageDecodeOptions { Region = new Rectangle(100, 20, 64, 40) });
        var fullPeak = full.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        var regionPeak = region.Owner.Scope.GetDiagnostics().PeakLiveBytes;

        // The planes of the color image and of the alpha plane hold the rows of coding tree blocks down to the region and
        // its margin: 128 of the 1024 rows. The state of the HEVC decoder is the one of the whole picture
        Assert.True(regionPeak * 3 < fullPeak, string.Create(CultureInfo.InvariantCulture, $"Peak {regionPeak} bytes for the region, {fullPeak} bytes for the image."));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public void TheRowsOfAnImageThatIsNotAGridBelowARegionAreNotDecoded(int workers)
    {
        // The end of the slice data is damaged: the whole image fails, an area at the top is decoded without reading it
        var data = CreateLargeStill(transparent: false, lossless: false, width: 256, height: 512);
        var region = new Rectangle(30, 10, 100, 50);
        using var full = Image.Load(data);
        var expected = Crop(GetFrameBytes(full.Frames[0]), full.Width, PixelFormats.GetBytesPerPixel(full.PixelFormat), region);
        var damaged = HeifFileBuilder.From(data);
        var item = damaged.GetItem(damaged.PrimaryItemId!.Value);
        var bytes = item.Data.ToArray();
        bytes.AsSpan(bytes.Length - (bytes.Length / 4)).Fill(0xFF);
        item.Data = bytes;
        var damagedData = damaged.Build();
        Assert.Throws<InvalidImageContentException>(() => Image.Load(damagedData, WithWorkers(workers)));
        using var actual = Image.Load(damagedData, new ImageDecodeOptions { Region = region, Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
        Assert.Equal(expected, GetFrameBytes(actual.Frames[0]));
    }

    // An image that is not a grid, of lossy 4:2:0 samples or lossless 4:4:4 samples, of several rows of coding tree blocks
    private static byte[] CreateLargeStill(bool transparent, bool lossless, int width = 240, int height = 400)
    {
        using var source = HeifEncoderTestImages.CreateSmoothImage(width, height, transparent);
        using var output = new MemoryStream();
        source.Save(output, lossless
            ? new HeicEncoder { Compression = HeicCompression.Lossless, Effort = 0 }
            : new HeicEncoder { Compression = HeicCompression.Lossy, ChromaSubsampling = HeicChromaSubsampling.Ratio420, Quality = 60, Effort = 0 });
        return output.ToArray();
    }

    [Fact]
    public void ARegionOutsideTheImageIsRejected()
    {
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(HeicTestFiles.Grid, new ImageDecodeOptions { Region = new Rectangle(130, 0, 10, 10) }));
        Assert.Equal(("Region decoding", ImageFormat.Heic), (exception.Feature, exception.Format));
    }

    // An access unit with one NAL unit of 4-byte length: end_of_seq_rbsp (type 36), with no slice
    private static byte[] EndOfSequence => [0, 0, 0, 2, 36 << 1, 1];

    private static ImageDecodeOptions WithWorkers(int workers) => new() { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } };

    /// <summary>The images of <see cref="SeveralWorkersGiveThePixelsOfOne"/>: large enough that the filters, the copies of the tiles and the conversion of the rows are shared.</summary>
    public static TheoryData<string> ParallelFiles => ["still", "transparent-still", "cropped-still", "grid", "cropped-grid", "repeated-grid", "transparent-grid"];

    private static byte[] CreateParallelFile(string name)
    {
        // The encoder splits an image larger than its tiles in a grid; the size is not a multiple of the one of the tiles
        var isGrid = name.EndsWith("grid", StringComparison.Ordinal);
        var (width, height) = isGrid ? (1500, 1010) : (500, 700);
        using var source = HeifEncoderTestImages.CreateSmoothImage(width, height, transparent: name.StartsWith("transparent", StringComparison.Ordinal));
        using var output = new MemoryStream();
        source.Save(output, new HeicEncoder { Compression = HeicCompression.Lossy, ChromaSubsampling = HeicChromaSubsampling.Ratio420, Quality = 60, Effort = 0, GridTileSize = isGrid ? new Size(512, 512) : new Size(1024, 1024) });
        if (name is "repeated-grid")
            return RepeatTiles(output.ToArray(), distinctItems: false);

        if (!name.StartsWith("cropped", StringComparison.Ordinal))
            return output.ToArray();

        var builder = HeifFileBuilder.From(output.ToArray());
        builder.GetItem(builder.PrimaryItemId!.Value).Associations.Add((builder.AddProperty(HeifFileBuilder.CleanAperture((uint)width - 10, 1, (uint)height - 6, 1, 0, 1, 0, 1)), true));
        return builder.Build();
    }

    [Theory]
    [MemberData(nameof(ParallelFiles))]
    public void SeveralWorkersGiveThePixelsOfOne(string name)
    {
        var data = CreateParallelFile(name);
        using var expected = Image.Load(data, WithWorkers(1));
        using var expectedRgba = Image.Load<Rgba32>(data, WithWorkers(1));
        using var expectedRgba64 = Image.Load<Rgba64>(data, WithWorkers(1));
        Assert.Equal(name.StartsWith("cropped", StringComparison.Ordinal), expected.Width % 10 is 0 && expected.Width != 1500 && expected.Width != 500);
        foreach (var workers in new[] { 2, 3, 16, -1 })
        {
            // The rows are stored as they are converted, or in another format
            using var actual = Image.Load(data, WithWorkers(workers));
            using var actualRgba = Image.Load<Rgba32>(data, WithWorkers(workers));
            using var actualRgba64 = Image.Load<Rgba64>(data, WithWorkers(workers));
            Assert.Equal(expected.PixelFormat, actual.PixelFormat);
            Assert.True(GetFrameBytes(expected.Frames[0]).AsSpan().SequenceEqual(GetFrameBytes(actual.Frames[0])), $"{workers} workers");
            Assert.True(GetFrameBytes(expectedRgba.Frames[0]).AsSpan().SequenceEqual(GetFrameBytes(actualRgba.Frames[0])), $"{workers} workers, Rgba32");
            Assert.True(GetFrameBytes(expectedRgba64.Frames[0]).AsSpan().SequenceEqual(GetFrameBytes(actualRgba64.Frames[0])), $"{workers} workers, Rgba64");
        }
    }

    [Theory]
    [InlineData("still")]
    [InlineData("grid")]
    public void TheMemoryOfTheWorkersNeverFailsTheConversionOfTheRows(string name)
    {
        // Whatever the limit, several workers give the pixels of one, or the error of the limit
        var data = CreateParallelFile(name);
        using var expected = Image.Load<Rgba32>(data, WithWorkers(1));
        var expectedBytes = GetFrameBytes(expected.Frames[0]);
        var peak = expected.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        var decoded = 0;
        for (var limit = peak / 2; limit <= 4 * peak; limit += peak / 8)
        {
            var configuration = new ImageConfiguration { MaxDegreeOfParallelism = 8, Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } };
            try
            {
                using var actual = Image.Load<Rgba32>(data, new ImageDecodeOptions { Configuration = configuration });
                Assert.True(expectedBytes.AsSpan().SequenceEqual(GetFrameBytes(actual.Frames[0])), $"Limit of {limit} bytes");
                decoded++;
            }
            catch (ImageResourceLimitException exception)
            {
                Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
                Assert.Equal(0, decoded);
            }
        }

        Assert.NotEqual(0, decoded);
    }

    [Theory]
    [InlineData("grid")]
    [InlineData("repeated-grid")]
    [InlineData("transparent-grid")]
    public void SeveralWorkersDecodeAGridWithTheMemoryLimitOfOne(string name)
    {
        var data = CreateParallelFile(name);
        using var expected = Image.Load<Rgba32>(data, WithWorkers(1));
        var expectedBytes = GetFrameBytes(expected.Frames[0]);
        var peak = expected.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        foreach (var workers in new[] { 1, 2, 3, 16 })
        {
            using var actual = Image.Load<Rgba32>(data, WithLimit(workers, peak));
            Assert.True(expectedBytes.AsSpan().SequenceEqual(GetFrameBytes(actual.Frames[0])), $"{workers} workers");
            var exception = Assert.Throws<ImageResourceLimitException>(() => Image.Load<Rgba32>(data, WithLimit(workers, peak - 1)));
            Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
        }

        static ImageDecodeOptions WithLimit(int workers, long limit) => new() { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers, Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } } };
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void TheWorkersOfAGridNeverExceedTheMaximumNumberOfThreads(int maximum)
    {
        // Each turn adds the next jobs, and runs an operation while the jobs run
        const int JobCount = 60;
        var workers = new HeifGridWorkers(maximum);
        var running = 0;
        var peak = 0;
        var turns = 0;
        var next = 0;
        var items = 0;
        var jobs = new Queue<TestJob>();
        workers.Run(() => jobs.TryPeek(out var job) ? job.IsCompleted : next < JobCount, () =>
        {
            Assert.Equal(1, Interlocked.Increment(ref turns));
            while (jobs.TryPeek(out var job) && job.IsCompleted)
            {
                jobs.Dequeue();
            }

            while (next < JobCount && jobs.Count < maximum)
            {
                var job = new TestJob(Work);
                next++;
                jobs.Enqueue(job);
                workers.Add(job);
            }

            workers.RunInItemOrder(8, maximum, (_, worker) =>
            {
                Assert.InRange(worker, 0, maximum - 1);
                Work();
                Interlocked.Increment(ref items);
            });
            Interlocked.Decrement(ref turns);
        });

        Assert.Empty(jobs);
        Assert.Equal(JobCount, next);
        Assert.True(items >= 8);
        Assert.InRange(peak, 1, maximum);

        void Work()
        {
            var count = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, count);
            Thread.SpinWait(2000);
            Interlocked.Decrement(ref running);
        }

        static void InterlockedMax(ref int location, int value)
        {
            var current = Volatile.Read(ref location);
            while (value > current)
            {
                current = Interlocked.CompareExchange(ref location, value, current);
            }
        }
    }

    [Fact]
    public void TheErrorOfATurnStopsTheWorkersOfAGrid()
    {
        var workers = new HeifGridWorkers(4);
        var completed = 0;
        var isStarted = false;
        var exception = Assert.Throws<InvalidOperationException>(() => workers.Run(() => !isStarted, () =>
        {
            isStarted = true;
            for (var i = 0; i < 100; i++)
            {
                workers.Add(new TestJob(() => Interlocked.Increment(ref completed)));
            }

            // The error is the one of the first item that fails, and every item runs
            var items = 0;
            var failure = Assert.Throws<InvalidOperationException>(() => workers.RunInItemOrder(16, 4, (item, _) =>
            {
                Interlocked.Increment(ref items);
                if (item >= 5)
                    throw new InvalidOperationException($"Item {item}");
            }));
            Assert.Equal(16, items);
            throw failure;
        }));

        // No job runs once the error is thrown
        Assert.Equal("Item 5", exception.Message);
        var count = Volatile.Read(ref completed);
        Thread.Sleep(20);
        Assert.Equal(count, Volatile.Read(ref completed));
    }

    private sealed class TestJob(Action run) : HeifGridWorkers.Job
    {
        public override void Run() => run();
    }

    // The grid of HeicTestFiles.Grid with rows x columns tiles of 64x64, copies of its six tiles, and no tile past the
    // image: from 16 tiles, the grid has the 65,536 samples that a decoding by several workers needs
    private static HeifFileBuilder CreateLargeGrid(int rows, int columns)
    {
        var builder = HeifFileBuilder.From(HeicTestFiles.Grid);
        var index = builder.References.IndexOf(builder.References.Single(reference => reference.Type == "dimg"));
        var (_, gridId, sourceIds) = builder.References[index];
        var sources = sourceIds.Select(builder.GetItem).ToArray();
        var nextId = builder.Items.Max(item => item.Id) + 1;
        var tileIds = new uint[rows * columns];
        for (var i = 0; i < tileIds.Length; i++)
        {
            var source = sources[i % sources.Length];
            var tile = builder.AddItem(nextId++, source.Type, source.Data);
            tile.IsHidden = source.IsHidden;
            foreach (var association in source.Associations)
            {
                tile.Associations.Add(association);
            }

            tileIds[i] = tile.Id;
        }

        foreach (var source in sources)
        {
            builder.Items.Remove(source);
        }

        builder.References[index] = ("dimg", gridId, tileIds);
        var grid = builder.GetItem(gridId);
        grid.Data = HeifFileBuilder.GridDescriptor(rows, columns, (uint)(columns * 64), (uint)(rows * 64));
        foreach (var (property, _) in grid.Associations)
        {
            if (builder.Properties[property - 1].AsSpan(4, 4).SequenceEqual("ispe"u8))
            {
                builder.Properties[property - 1] = HeifFileBuilder.ImageSize((uint)(columns * 64), (uint)(rows * 64));
            }
        }

        return builder;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLayoutOfTheFileDoesNotMatter(bool itemsInItemData)
    {
        foreach (var source in new[] { HeicTestFiles.Rgba, HeicTestFiles.Grid })
        {
            // The media data before the 'meta' box, or the data of the items in the 'idat' box
            var builder = HeifFileBuilder.From(source);
            if (itemsInItemData)
            {
                foreach (var item in builder.Items)
                {
                    if (item.Storage is HeifFileBuilder.ItemStorage.MediaData)
                        item.Storage = HeifFileBuilder.ItemStorage.ItemData;
                }
            }
            else
            {
                builder.Layout.Clear();
                builder.Layout.Add(HeifFileBuilder.FileTypeBox);
                builder.Layout.Add(HeifFileBuilder.MediaDataBox);
                builder.Layout.Add(HeifFileBuilder.MetaBox);
            }

            using var expected = Image.Load(source);
            using var image = Image.Load(builder.Build());
            Assert.Equal(ImageSnapshots.CaptureFrame(expected.Frames[0]).ToArray(), ImageSnapshots.CaptureFrame(image.Frames[0]).ToArray());

            // A stream that is read forward only gives the same image
            using var stream = new MemoryStream(builder.Build());
            using var streamed = Image.Load(stream);
            Assert.Equal(ImageSnapshots.CaptureFrame(expected.Frames[0]).ToArray(), ImageSnapshots.CaptureFrame(streamed.Frames[0]).ToArray());
        }
    }

    [Fact]
    public void TheTransformationsOfTheImageAreReportedOrApplied()
    {
        // A rotation is the orientation of the image, which is not applied
        var rotated = HeifFileBuilder.From(HeicTestFiles.Rgb);
        rotated.GetItem(1).Associations.Add((rotated.AddProperty(HeifFileBuilder.Rotation(1)), true));
        using (var image = Image.Load(rotated.Build()))
        {
            Assert.Equal((8, 6), (image.Width, image.Height));
            Assert.Equal(ExifOrientation.LeftBottom, image.Metadata.Orientation);
            AssertSource(ImageSnapshots.CaptureFrame(image.Frames[0]));
        }

        // A second clean aperture selects a part of the image: 4x2 samples
        var cropped = HeifFileBuilder.From(HeicTestFiles.Rgb);
        cropped.GetItem(1).Associations.Add((cropped.AddProperty(HeifFileBuilder.CleanAperture(4, 1, 2, 1, 0, 1, 2, 1)), true));
        using (var image = Image.Load(cropped.Build()))
        {
            Assert.Equal((4, 2), (image.Width, image.Height));
            var pixels = ImageSnapshots.CaptureFrame(image.Frames[0]);

            // The aperture of the file selects 8x6 samples of the picture; the center of this one is 2 rows below the
            // center of these
            var (left, top) = (2, 4);
            for (var y = 0; y < 2; y++)
            {
                for (var x = 0; x < 4; x++)
                {
                    var (r, g, b, _) = HeicTestFiles.GetSourceSample(left + x, top + y);
                    Assert.Equal((r, g, b), (pixels.GetSample(x, y, 0), pixels.GetSample(x, y, 1), pixels.GetSample(x, y, 2)));
                }
            }
        }
    }

    [Fact]
    public void TheImagesOfASequenceDecodeToTheirSources()
    {
        var info = Image.Identify(HeicTestFiles.Sequence, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.Equal((ImageFormat.Heic, 72, 66, 3, true), (info.Format, info.Width, info.Height, info.FrameCount, info.IsAnimated));
        Assert.Equal(3, info.Animation!.TotalPlays);

        using var image = Image.Load(HeicTestFiles.Sequence);
        Assert.Equal(3, image.Frames.Count);
        Assert.Equal(3, image.Animation!.TotalPlays);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(new FrameDuration(40, 1000), image.Frames[i].Metadata.Duration);
            AssertBlocks(ImageSnapshots.CaptureFrame(image.Frames[i]), frame: i, message: $"image {i}");
        }

        // The frame limit stops the decoding
        using var first = Image.Load(HeicTestFiles.Sequence, new ImageDecodeOptions { FrameLimit = 1 });
        Assert.Single(first.Frames);
        AssertBlocks(ImageSnapshots.CaptureFrame(first.Frames[0]));
    }

    [Theory]
    [InlineData(61, 59, -11, -7, 0, 0)]
    [InlineData(60, 60, 0, 0, 6, 3)]
    [InlineData(40, 30, 10, 4, 21, 20)]
    public void TheCleanApertureOfASequenceIsApplied(int width, int height, int horizontalOffset2, int verticalOffset2, int left, int top)
    {
        // The images are the part of the 72x66 pictures that the 'clap' box of the sample entry keeps: its center is
        // at the offset from the center of the pictures (ISO/IEC 14496-12, section 12.1.4)
        var builder = HeifFileBuilder.From(HeicTestFiles.Sequence);
        builder.Tracks[0].SampleEntryBoxes.Add(HeifFileBuilder.CleanAperture((uint)width, 1, (uint)height, 1, horizontalOffset2, 2, verticalOffset2, 2));
        var data = builder.Build();

        var info = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.Equal((ImageFormat.Heic, width, height, 3), (info.Format, info.Width, info.Height, info.FrameCount));

        using var image = Image.Load(data);
        Assert.Equal((width, height, 3), (image.Width, image.Height, image.Frames.Count));
        for (var i = 0; i < 3; i++)
        {
            var pixels = ImageSnapshots.CaptureFrame(image.Frames[i]);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var expected = HeicTestFiles.GetBlockSample(x + left, y + top, i);
                    var actual = (pixels.GetSample(x, y, 0), pixels.GetSample(x, y, 1), pixels.GetSample(x, y, 2));
                    Assert.True(expected == actual, $"image {i}: pixel ({x}, {y}) is {actual}, {expected} expected.");
                }
            }
        }

        // A clean aperture that is not inside the pictures
        builder = HeifFileBuilder.From(HeicTestFiles.Sequence);
        builder.Tracks[0].SampleEntryBoxes.Add(HeifFileBuilder.CleanAperture(74, 1, 66, 1, 0, 1, 0, 1));
        var invalid = builder.Build();
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Identify(invalid));
        Assert.Equal(ImageFormat.Heic, exception.Format);
    }

    [Fact]
    public void TheImagesOfASequenceAreReadOneByOne()
    {
        using var stream = new MemoryStream(HeicTestFiles.Sequence);
        using var reader = Image.OpenReader<Rgba32>(stream);
        Assert.Equal(ImageFormat.Heic, reader.Info.Format);
        var index = 0;
        while (reader.ReadFrame() is { } frame)
        {
            using (frame)
            {
                Assert.Equal(new FrameDuration(40, 1000), frame.Frames[0].Metadata.Duration);
                AssertBlocks(ImageSnapshots.CaptureFrame(frame.Frames[0]), frame: index, message: $"image {index}");
            }

            index++;
        }

        Assert.Equal(3, index);
    }

    [Fact]
    public void TheImagesOfASequenceArePresentedInTheOrderOfTheirCompositionTimes()
    {
        // The samples are in decoding order: the third one is a picture that is presented before the second one
        var track = ReferenceHeif.Parse(HeicTestFiles.ReorderedSequence).ColorTrack!;
        Assert.Equal([0L, 25L, -25L, 0L], track.CompositionOffsets);
        Assert.Equal([(0, 25L), (2, 25L), (1, 25L), (3, 25L)], track.PresentationOrder);

        using var image = Image.Load(HeicTestFiles.ReorderedSequence);
        Assert.Equal(4, image.Frames.Count);
        Assert.NotNull(image.Animation);
        Assert.Null(image.Animation.TotalPlays);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(new FrameDuration(25, 600), image.Frames[i].Metadata.Duration);
            AssertBlocks(ImageSnapshots.CaptureFrame(image.Frames[i]), frame: i, message: $"image {i}");
        }

        // A reader gives the images in the same order, and a frame limit stops after the images it asks for: the decoder
        // was given the samples that the second image needs, not the image that follows them
        using var reader = Image.OpenReader<Rgba32>(new MemoryStream(HeicTestFiles.ReorderedSequence));
        var index = 0;
        while (reader.ReadFrame() is { } frame)
        {
            using (frame)
            {
                AssertBlocks(ImageSnapshots.CaptureFrame(frame.Frames[0]), frame: index, message: $"image {index} of the reader");
            }

            index++;
        }

        Assert.Equal(4, index);
        using var limited = Image.Load(HeicTestFiles.ReorderedSequence, new ImageDecodeOptions { FrameLimit = 2 });
        Assert.Equal(2, limited.Frames.Count);
        AssertBlocks(ImageSnapshots.CaptureFrame(limited.Frames[1]), frame: 1);

        var info = Image.Identify(HeicTestFiles.ReorderedSequence, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
        Assert.Equal((4, true), (info.FrameCount, info.IsAnimated));
    }

    [Fact]
    public void AnImageThatDoesNotMatchItsDescriptionIsInvalid()
    {
        // The size of the 'ispe' property is not the size of the picture, which is 64x64: the header of the file cannot tell
        var size = HeifFileBuilder.From(HeicTestFiles.Rgb);
        var item = ReferenceHeif.Parse(HeicTestFiles.Rgb).PrimaryItem!;
        Assert.Equal((64L, 64L), item.Size);
        size.Properties[item.Find("ispe")!.Index - 1] = HeifFileBuilder.ImageSize(80, 64);
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(size.Build()));
        Assert.Equal(ImageFormat.Heic, exception.Format);
        Assert.Contains("'ispe'", exception.Message, StringComparison.Ordinal);
        Assert.Equal(6, Image.Identify(size.Build()).Height);

        // The sample format of the configuration record is not the one of the bitstream: a full scan sees it too
        var configuration = item.HevcConfiguration!;
        var record = HeifFileBuilder.From(HeicTestFiles.Rgb);
        record.Properties[item.Find("hvcC")!.Index - 1] = HeifFileBuilder.HevcConfiguration(configuration.ChromaFormat, 10, 10, [.. configuration.Arrays.Select(array => (array.NalUnitType, array.NalUnits.Select(unit => unit.ToArray()).ToArray()))]);
        Assert.Equal(ImageFormat.Heic, Assert.Throws<InvalidImageContentException>(() => Image.Load(record.Build())).Format);
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(record.Build(), new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }));

        // The data of the item is cut inside a NAL unit, or holds the picture twice
        var data = ReferenceHeif.Parse(HeicTestFiles.Rgb).ReadItemData(item);
        var truncated = HeifFileBuilder.From(HeicTestFiles.Rgb);
        truncated.GetItem(item.Id).Data = data[..^3];
        Assert.Equal(ImageFormat.Heic, Assert.Throws<InvalidImageContentException>(() => Image.Load(truncated.Build())).Format);

        var twice = HeifFileBuilder.From(HeicTestFiles.Rgb);
        twice.GetItem(item.Id).Data = [.. data, .. data];
        Assert.Equal(ImageFormat.Heic, Assert.Throws<InvalidImageContentException>(() => Image.Load(twice.Build())).Format);

        // No picture at all: a NAL unit that is not a slice
        var empty = HeifFileBuilder.From(HeicTestFiles.Rgb);
        empty.GetItem(item.Id).Data = [0x00, 0x00, 0x00, 0x02, 0x46, 0x01];
        Assert.Equal(ImageFormat.Heic, Assert.Throws<InvalidImageContentException>(() => Image.Load(empty.Build())).Format);
    }

    [Fact]
    public void TheParameterSetThatTheIdentificationReadsDescribesThePicture()
    {
        // The configuration record has the sequence parameter set of another file (gray samples), and the data of the item
        // start with the parameter set of the picture, which replaces the one of the record for the decoder. The file is
        // described by the parameter set of its record: the identification rejects it, and so do the loads, which found
        // their picture decodable (a fuzzing finding: the regression heic-record-sps-differs-from-item-sps of imaging-heic)
        var file = ReferenceHeif.Parse(HeicTestFiles.Rgb);
        var item = file.PrimaryItem!;
        var configuration = item.HevcConfiguration!;
        var grayConfiguration = ReferenceHeif.Parse(HeicTestFiles.Gray).PrimaryItem!.HevcConfiguration!;
        var sequenceParameterSet = configuration.Arrays.Single(array => array.NalUnitType is 33).NalUnits.Single().ToArray();
        var builder = HeifFileBuilder.From(HeicTestFiles.Rgb);
        builder.Properties[item.Find("hvcC")!.Index - 1] = HeifFileBuilder.HevcConfiguration(configuration.ChromaFormat, configuration.BitDepthLuma, configuration.BitDepthChroma,
            [.. configuration.Arrays.Select(array => (array.NalUnitType, (array.NalUnitType is 33 ? grayConfiguration.Arrays.Single(other => other.NalUnitType is 33) : array).NalUnits.Select(unit => unit.ToArray()).ToArray()))]);
        builder.GetItem(item.Id).Data = [.. HeifFileBuilder.U32((uint)sequenceParameterSet.Length), .. sequenceParameterSet, .. file.ReadItemData(item)];
        var data = builder.Build();
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }));
        Assert.Equal(ImageFormat.Heic, Assert.Throws<InvalidImageContentException>(() => Image.Load(data)).Format);

        // With the parameter set of the picture in the record too, the data may repeat it
        var repeated = HeifFileBuilder.From(HeicTestFiles.Rgb);
        repeated.GetItem(item.Id).Data = [.. HeifFileBuilder.U32((uint)sequenceParameterSet.Length), .. sequenceParameterSet, .. file.ReadItemData(item)];
        using var image = Image.Load(repeated.Build());
        AssertSource(ImageSnapshots.CaptureFrame(image.Frames[0]));
    }

    [Fact]
    public void TheTilesOfAGridShareAConfigurationRecordOfAnySize()
    {
        // The record of the tiles has its picture parameter set 3000 times: it is read once for the image, not once for
        // each tile (a file of 90 KB whose 1024 tiles each read 8000 parameter sets took a minute to decode)
        var file = ReferenceHeif.Parse(HeicTestFiles.Grid);
        var tile = file.GetGridTiles(file.PrimaryItem!)[0];
        var configuration = tile.HevcConfiguration!;
        var builder = HeifFileBuilder.From(HeicTestFiles.Grid);
        builder.Properties[tile.Find("hvcC")!.Index - 1] = HeifFileBuilder.HevcConfiguration(configuration.ChromaFormat, configuration.BitDepthLuma, configuration.BitDepthChroma,
            [.. configuration.Arrays.Select(array => (array.NalUnitType, (array.NalUnitType is 34 ? Enumerable.Repeat(array.NalUnits[0], 3000) : array.NalUnits).Select(unit => unit.ToArray()).ToArray()))]);
        using var image = Image.Load(builder.Build());
        Assert.Equal((130, 70), (image.Width, image.Height));
        AssertBlocks(ImageSnapshots.CaptureFrame(image.Frames[0]));
    }
}
