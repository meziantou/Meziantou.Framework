using System.Buffers.Binary;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.Tests.Codecs;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// ICO and CUR decoding and encoding through the public APIs, on files assembled byte by byte by
/// <see cref="IcoFileBuilder"/> with literal expected pixels: the directory and its checked offsets, PNG-backed and
/// DIB-backed representations, the doubled DIB height, the AND mask and the implicit alpha of a 32-bit payload, cursor
/// hotspots, the selection rules, and the malformed files that must be rejected.
/// </summary>
public sealed class IcoCodecTests
{
    [Fact]
    public void SettingsHaveDocumentedDefaults()
    {
        var encoder = new IcoEncoder();
        Assert.Equal(ImageFormat.Ico, encoder.Format);
        Assert.Equal(IconKind.Icon, encoder.Kind);
        Assert.Equal(IconPayloadFormat.Auto, encoder.PayloadFormat);
        Assert.Equal(ImageFormat.Cur, new IcoEncoder { Kind = IconKind.Cursor }.Format);
        Assert.Throws<ArgumentOutOfRangeException>(() => new IcoEncoder { Kind = (IconKind)42 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new IcoEncoder { PayloadFormat = (IconPayloadFormat)42 });
    }

    [Fact]
    public void IconsAndCursorsAreDetectedAndDistinguishedFromTga()
    {
        Assert.Equal(ImageFormat.Ico, Image.DetectFormat(SingleIcon()));
        Assert.Equal(ImageFormat.Cur, Image.DetectFormat(SingleCursor(hotspotX: 1, hotspotY: 1)));

        // A directory with no entry is not an icon; a TGA without a color map has zeros where the count is
        var empty = SingleIcon();
        BinaryPrimitives.WriteUInt16LittleEndian(empty.AsSpan(4), 0);
        Assert.NotEqual(ImageFormat.Ico, Image.DetectFormat(empty));
    }

    [Fact]
    public void ADibRepresentationUsesItsAlphaChannelWhenItHasOne()
    {
        Rgba32[] pixels = [new Rgba32(10, 20, 30, 255), new Rgba32(40, 50, 60, 128), new Rgba32(70, 80, 90, 0), new Rgba32(1, 2, 3, 200)];
        var data = new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 2,
            Height = 2,
            Payload = IcoFileBuilder.Dib32(2, 2, pixels),
        }).Build();

        using var image = Image.Load(data);
        Assert.Equal(ImageFormat.Ico, image.Metadata.SourceFormat);
        Assert.Equal(PixelFormat.Rgba32, image.PixelFormat);
        Assert.Equal(pixels, Pixels<Rgba32>(data));
    }

    [Fact]
    public void AnAllZeroAlphaChannelIsUnusedAndTheAndMaskDecidesTransparency()
    {
        // Old 32-bit icons leave the fourth byte at zero; reading it as alpha would make the whole icon invisible
        Rgba32[] stored = [new Rgba32(10, 20, 30, 0), new Rgba32(40, 50, 60, 0)];
        bool[] mask = [false, true];
        var data = new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 2,
            Height = 1,
            Payload = IcoFileBuilder.Dib32(2, 1, stored, mask),
        }).Build();

        Assert.Equal([new Rgba32(10, 20, 30, 255), new Rgba32(40, 50, 60, 0)], Pixels<Rgba32>(data));
    }

    [Fact]
    public void TheAndMaskOfALowDepthRepresentationBecomesAlpha()
    {
        Rgb24[] pixels = [new Rgb24(10, 20, 30), new Rgb24(40, 50, 60)];
        bool[] mask = [true, false];
        var data = new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 2,
            Height = 1,
            BitCountOrHotspotY = 24,
            Payload = IcoFileBuilder.Dib24(2, 1, pixels, mask),
        }).Build();

        using var image = Image.Load(data);
        Assert.Equal(PixelFormat.Rgba32, image.PixelFormat);
        Assert.Equal([new Rgba32(10, 20, 30, 0), new Rgba32(40, 50, 60, 255)], Pixels<Rgba32>(data));
    }

    [Fact]
    public void APaletteRepresentationIsExpandedThroughItsPalette()
    {
        Rgb24[] palette = [new Rgb24(1, 2, 3), new Rgb24(200, 150, 100)];
        var data = new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 3,
            Height = 1,
            ColorCount = 2,
            BitCountOrHotspotY = 8,
            Payload = IcoFileBuilder.Dib8(3, 1, [1, 0, 1], palette),
        }).Build();

        Assert.Equal(
            [new Rgba32(200, 150, 100), new Rgba32(1, 2, 3), new Rgba32(200, 150, 100)],
            Pixels<Rgba32>(data));
    }

    [Fact]
    public void RowsOfADibRepresentationAreStoredBottomUp()
    {
        Rgba32[] pixels = [new Rgba32(1, 1, 1), new Rgba32(2, 2, 2), new Rgba32(3, 3, 3), new Rgba32(4, 4, 4)];
        var data = new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 2,
            Height = 2,
            Payload = IcoFileBuilder.Dib32(2, 2, pixels),
        }).Build();

        // The builder stores them bottom-up; the decoder must put them back in display order
        Assert.Equal(pixels, Pixels<Rgba32>(data));
    }

    [Fact]
    public void APngRepresentationIsDecodedByThePngCodec()
    {
        var png = SyntheticImages.Png(4, 4);
        var data = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 4, Height = 4, Payload = png }).Build();

        using var collection = ImageCollection.Load(data);
        Assert.Equal(ImageFormat.Png, collection[0].PayloadFormat);
        Assert.Equal(new Size(4, 4), collection[0].Size);

        using var direct = Image.Load(png);
        using var fromIcon = collection[0].Decode();
        Assert.Equal(ImageFormat.Ico, fromIcon.Metadata.SourceFormat);
        TestImages.AssertSamePixels((Image<Rgba32>)direct, (Image<Rgba32>)fromIcon);
    }

    [Fact]
    public void AnInterlacedPngRepresentationIsDecodedAtFullSizeForATargetSize()
    {
        // The PNG codec decodes an interlaced image at a reduced size, but an icon representation is not reduced
        using var source = new Image<Rgba32>(16, 16, new Rgba32(10, 20, 30, 255));
        using var stream = new MemoryStream();
        source.Save(stream, new PngEncoder { Interlaced = true });
        var data = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 16, Height = 16, Payload = stream.ToArray() }).Build();
        using (var image = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(1, 1) }))
        {
            Assert.Equal(new Size(16, 16), image.Size);
        }

        using var collection = ImageCollection.Load(data);
        using var entry = collection[0].Decode(new ImageDecodeOptions { TargetSize = new Size(1, 1) });
        Assert.Equal(new Size(16, 16), entry.Size);
    }

    [Fact]
    public void RunLengthAndOs2DibPayloadsAreRejected()
    {
        // The standalone BMP decoder reads both; an icon payload has fixed-length color rows followed by its AND mask
        var payload = IcoFileBuilder.Dib8(2, 2, [0, 1, 1, 0], [new Rgb24(1, 2, 3), new Rgb24(4, 5, 6)]);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16), 1);
        var runLength = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(new IcoFileBuilder().Add(new IcoEntrySpec { Width = 2, Height = 2, Payload = payload }).Build()));
        Assert.Equal(ImageFormat.Ico, runLength.Format);
        Assert.Equal("Compression: RLE", runLength.Feature);

        foreach (var headerLength in new uint[] { 12, 16, 64 })
        {
            payload = IcoFileBuilder.Dib8(2, 2, [0, 1, 1, 0], [new Rgb24(1, 2, 3), new Rgb24(4, 5, 6)]);
            BinaryPrimitives.WriteUInt32LittleEndian(payload, headerLength);
            var os2 = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(new IcoFileBuilder().Add(new IcoEntrySpec { Width = 2, Height = 2, Payload = payload }).Build()));
            Assert.Equal(ImageFormat.Ico, os2.Format);
            Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"Payload: DIB header of {headerLength} bytes"), os2.Feature);
        }
    }

    [Fact]
    public void APngPayloadWithAnIllegalColorTypeOrBitDepthIsInvalid()
    {
        // IHDR: the bit depth is at offset 24 of the PNG file, the color type at offset 25 (the CRC is not read to describe the representation)
        foreach (var (bitDepth, colorType) in new (byte, byte)[] { (8, 255), (8, 1), (4, 2), (16, 3), (3, 0) })
        {
            var png = SyntheticImages.Png(4, 4);
            png[24] = bitDepth;
            png[25] = colorType;
            var data = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 4, Height = 4, Payload = png }).Build();
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(data));
            Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
            Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(data));
        }
    }

    [Fact]
    public void AnAnimatedPngPayloadIsRejected()
    {
        var apng = SyntheticImages.Apng(4, 4, frames: 2);
        var data = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 4, Height = 4, Payload = apng }).Build();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data));
        Assert.Contains("animat", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RepresentationsKeepTheirOwnSizeAndTheDirectoryIsNeverAnimation()
    {
        var data = ThreeSizes();
        using var collection = ImageCollection.Load(data);
        Assert.Equal(ImageCollectionKind.Representations, collection.Kind);
        Assert.Equal(ImageFormat.Ico, collection.Format);
        Assert.Equal(3, collection.Count);
        Assert.Equal(new Size(1, 1), collection[0].Size);
        Assert.Equal(new Size(4, 4), collection[1].Size);
        Assert.Equal(new Size(2, 2), collection[2].Size);

        foreach (var entry in collection.Entries)
        {
            using var image = entry.Decode();
            Assert.Equal(1, image.Frames.Count);
            Assert.False(image.IsAnimated);
            Assert.Null(image.Animation);
            Assert.Null(image.PosterFrame);
        }

        var info = Image.Identify(data);
        Assert.Equal(1, info.FrameCount);
        Assert.False(info.IsAnimated);
        Assert.Equal(3, info.CollectionEntryCount);
    }

    [Fact]
    public void LoadAndIdentifySelectTheLargestRepresentation()
    {
        var data = ThreeSizes();
        using var image = Image.Load(data);
        Assert.Equal(new Size(4, 4), image.Size);
        Assert.Equal(new Size(4, 4), Image.Identify(data).Size);
    }

    [Fact]
    public void SelectBySizePicksTheSmallestRepresentationThatIsLargeEnough()
    {
        using var collection = ImageCollection.Load(ThreeSizes());
        Assert.Equal(new Size(2, 2), collection.SelectBySize(new Size(2, 2)).Size);
        Assert.Equal(new Size(4, 4), collection.SelectBySize(new Size(3, 3)).Size);
        Assert.Equal(new Size(1, 1), collection.SelectBySize(new Size(1, 1)).Size);

        // Nothing is large enough: the largest representation is selected, and nothing is resized
        Assert.Equal(new Size(4, 4), collection.SelectBySize(new Size(64, 64)).Size);
    }

    [Fact]
    public void CursorHotspotsArePreservedAndValidatedAgainstTheirOwnRepresentation()
    {
        var data = SingleCursor(hotspotX: 1, hotspotY: 0);
        using var collection = ImageCollection.Load(data);
        Assert.Equal(ImageFormat.Cur, collection.Format);
        Assert.Equal(new Point(1, 0), collection[0].Hotspot);

        // An icon entry stores color planes and a bit count there, not a hotspot
        using var icon = ImageCollection.Load(SingleIcon());
        Assert.Null(icon[0].Hotspot);

        var outside = SingleCursor(hotspotX: 4, hotspotY: 0);
        var exception = Assert.Throws<InvalidImageContentException>(() => ImageCollection.Load(outside.AsSpan()));
        Assert.Contains("hotspot", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ALoadedCursorCarriesTheHotspotOfItsRepresentationOnItsFrame()
    {
        using (var cursor = Image.Load(SingleCursor(hotspotX: 1, hotspotY: 0)))
        {
            Assert.Equal(new Point(1, 0), cursor.Frames[0].Metadata.Hotspot);
        }

        using (var typed = Image.Load<Bgra32>(SingleCursor(hotspotX: 0, hotspotY: 1)))
        {
            Assert.Equal(new Point(0, 1), typed.Frames[0].Metadata.Hotspot);
        }

        // An icon has none
        using (var icon = Image.Load(SingleIcon()))
        {
            Assert.Null(icon.Frames[0].Metadata.Hotspot);
        }

        // Image.Load decodes the largest representation: the hotspot is the one of that representation, PNG payload or not
        var data = new IcoFileBuilder { Type = 2 }
            .Add(new IcoEntrySpec { Width = 2, Height = 2, PlanesOrHotspotX = 1, BitCountOrHotspotY = 1, Payload = IcoFileBuilder.Dib32(2, 2, new Rgba32[4]) })
            .Add(new IcoEntrySpec { Width = 4, Height = 4, PlanesOrHotspotX = 3, BitCountOrHotspotY = 2, Payload = SyntheticImages.Png(4, 4) })
            .Build();

        using var largest = Image.Load(data);
        Assert.Equal(new Size(4, 4), largest.Size);
        Assert.Equal(new Point(3, 2), largest.Frames[0].Metadata.Hotspot);

        // A decoded entry is the same image as the one Image.Load returns for it
        using var collection = ImageCollection.Load(data);
        using var small = collection[0].Decode();
        using var large = collection[1].Decode<Rgba32>();
        Assert.Equal(new Point(1, 1), small.Frames[0].Metadata.Hotspot);
        Assert.Equal(new Point(3, 2), large.Frames[0].Metadata.Hotspot);
    }

    [Fact]
    public void MalformedDirectoriesAreRejected()
    {
        // A payload that starts inside the directory
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 2,
            Height = 1,
            OffsetOverride = 4,
            Payload = IcoFileBuilder.Dib32(2, 1, [new Rgba32(1, 2, 3), new Rgba32(4, 5, 6)]),
        }).Build()));

        // A payload that runs past the end of the file
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 2,
            Height = 1,
            LengthOverride = 1_000_000,
            Payload = IcoFileBuilder.Dib32(2, 1, [new Rgba32(1, 2, 3), new Rgba32(4, 5, 6)]),
        }).Build()));

        // An empty payload, after a valid one
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new IcoFileBuilder()
            .Add(new IcoEntrySpec { Width = 2, Height = 1, Payload = IcoFileBuilder.Dib32(2, 1, [new Rgba32(1, 2, 3), new Rgba32(4, 5, 6)]) })
            .Add(new IcoEntrySpec
            {
                Width = 2,
                Height = 1,
                LengthOverride = 0,
                Payload = IcoFileBuilder.Dib32(2, 1, [new Rgba32(1, 2, 3), new Rgba32(4, 5, 6)]),
            }).Build()));

        // The detection prefix already requires a non-empty first payload, so a file whose only entry is empty is not
        // recognized as an icon at all: the four signature bytes of an icon are too weak on their own
        Assert.Throws<UnknownImageFormatException>(() => Image.Load(new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 2,
            Height = 1,
            LengthOverride = 0,
            Payload = IcoFileBuilder.Dib32(2, 1, [new Rgba32(1, 2, 3), new Rgba32(4, 5, 6)]),
        }).Build()));
    }

    [Fact]
    public void TheReservedByteOfADirectoryEntryIsIgnored()
    {
        // ICONDIRENTRY.bReserved "should be 0", but some writers store 255 there, and Windows and browsers ignore it
        Rgba32[] pixels = [new Rgba32(1, 2, 3), new Rgba32(4, 5, 6)];
        var first = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 2, Height = 1, Reserved = 255, Payload = IcoFileBuilder.Dib32(2, 1, pixels) }).Build();
        Assert.Equal(ImageFormat.Ico, Image.DetectFormat(first));
        Assert.Equal(pixels, Pixels<Rgba32>(first));

        // Any value is accepted after the first entry, whose byte the format detection reads
        var second = new IcoFileBuilder()
            .Add(new IcoEntrySpec { Width = 1, Height = 1, Payload = IcoFileBuilder.Dib32(1, 1, [new Rgba32(7, 8, 9)]) })
            .Add(new IcoEntrySpec { Width = 2, Height = 1, Reserved = 7, Payload = IcoFileBuilder.Dib32(2, 1, pixels) })
            .Build();
        Assert.Equal(pixels, Pixels<Rgba32>(second));

        // The detection prefix accepts only 0 and 255 in the first entry: the four signature bytes of an icon are too weak
        var other = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 2, Height = 1, Reserved = 7, Payload = IcoFileBuilder.Dib32(2, 1, pixels) }).Build();
        Assert.NotEqual(ImageFormat.Ico, Image.DetectFormat(other));
    }

    [Fact]
    public void ADibPayloadMustDeclareTheDoubledHeightOfAnIcon()
    {
        var rows = new byte[1][];
        rows[0] = new byte[8];
        var odd = IcoFileBuilder.Dib(2, 1, 32, palette: null, rows, mask: null, includeMask: true, storedHeightOverride: 3);
        var data = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 2, Height = 1, Payload = odd }).Build();
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
        Assert.Contains("doubled", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ADirectoryDimensionThatContradictsThePayloadIsRejected()
    {
        var data = new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 2,
            Height = 1,
            DeclaredWidth = 8,
            Payload = IcoFileBuilder.Dib32(2, 1, [new Rgba32(1, 2, 3), new Rgba32(4, 5, 6)]),
        }).Build();

        Assert.Throws<InvalidImageContentException>(() => Image.Load(data));

        // A 256-pixel side is stored as 0, and a payload of a different size next to a 0 byte is accepted
        var png = SyntheticImages.Png(4, 4);
        var tolerated = new IcoFileBuilder().Add(new IcoEntrySpec
        {
            Width = 4,
            Height = 4,
            DeclaredWidth = 0,
            DeclaredHeight = 0,
            Payload = png,
        }).Build();

        using var image = Image.Load(tolerated);
        Assert.Equal(new Size(4, 4), image.Size);
    }

    [Fact]
    public void APngRepresentationLargerThan256PixelsIsDeclaredAsZero()
    {
        var png = SyntheticImages.Png(512, 300);
        var data = new IcoFileBuilder()
            .Add(new IcoEntrySpec { Width = 256, Height = 256, DeclaredWidth = 0, DeclaredHeight = 0, Payload = png })
            .Add(new IcoEntrySpec { Width = 4, Height = 4, Payload = SyntheticImages.Png(4, 4) })
            .Build();

        Assert.Equal(new Size(512, 300), Image.Identify(data).Size);
        using var collection = ImageCollection.Load(data);
        Assert.Equal(new Size(512, 300), collection[0].Size);
        using var direct = Image.Load(png);
        using var fromIcon = Image.Load(data);
        TestImages.AssertSamePixels((Image<Rgba32>)direct, (Image<Rgba32>)fromIcon);

        // A side above 256 pixels next to a non-zero directory byte contradicts it, and a DIB cannot be larger
        var contradicting = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 255, Height = 0, DeclaredWidth = 255, DeclaredHeight = 0, Payload = png }).Build();
        Assert.Throws<InvalidImageContentException>(() => Image.Load(contradicting));
        var largeDib = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 257, Height = 1, DeclaredWidth = 0, Payload = IcoFileBuilder.Dib32(257, 1, new Rgba32[257]) }).Build();
        Assert.Throws<InvalidImageContentException>(() => Image.Load(largeDib));
    }

    /// <summary>The inputs an icon is buffered whole from: every one that is not a synchronous read of a seekable source.</summary>
    public static TheoryData<InputVariant> BufferedVariants =>
        [InputVariant.Span, InputVariant.NonSeekableStream, InputVariant.ShortReadStream, InputVariant.AsyncPath, InputVariant.AsyncStream, InputVariant.AsyncShortReadStream];

    [Theory]
    [MemberData(nameof(BufferedVariants))]
    public async Task ABufferedInputNeedsExactlyItsLengthInEncodedBytes(InputVariant variant)
    {
        // The whole input is buffered up to its end, which a stream only reports once it is read past
        await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, SingleIcon(), ImageFormat.Ico, XunitCancellationToken);
        await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, SingleCursor(1, 1), ImageFormat.Cur, XunitCancellationToken);
        await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, ThreeSizes(), ImageFormat.Ico, XunitCancellationToken);

        // The PNG codec reads bytes that are already charged
        var png = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 64, Height = 64, Payload = SyntheticImages.Png(64, 64) }).Build();
        await InputVariants.AssertEncodedByteLimitBoundaryAsync(variant, png, ImageFormat.Ico, XunitCancellationToken);
    }

    [Theory]
    [InlineData(InputVariant.Span)]
    [InlineData(InputVariant.SeekableStream)]
    public async Task OverlappingPayloadsAreBoundedByTheEncodedByteLimit(InputVariant variant)
    {
        // The payloads end with the same chunks, whose headers are read again for each entry: a buffered input bounds these
        // repeated reads too, instead of reading them once per entry for free
        var data = OverlappingPngPayloads(entries: 50, chunks: 200);
        var options = new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = data.Length } } };
        var exception = await Assert.ThrowsAsync<ImageResourceLimitException>(() => InputVariants.LoadAsync(variant, data, ImageFormat.Ico, options, XunitCancellationToken));
        Assert.Equal(ImageResourceLimitKind.EncodedBytes, exception.Kind);

        using var image = await InputVariants.LoadAsync(variant, data, ImageFormat.Ico, options: null, XunitCancellationToken);
        Assert.Equal(new Size(4, 4), image.Size);
    }

    [Fact]
    public void TheChunksOfAPayloadThatManyEntriesShareAreReadOnce()
    {
        var png = new SyntheticImages.PngBuilder().Header(4, 4);
        for (var i = 0; i < 1000; i++)
        {
            png.Chunk("teSt", []);
        }

        var data = SharedPayload(png.ImageData(4, 4).End().ToArray(), entries: 500);
        using var source = new CountingInput(data);
        var context = new ImageCodecContext(ImageConfiguration.Default, "Test", XunitCancellationToken);
        var (_, representations) = IcoDirectory.Read(new RandomAccessSource(source, context, ImageFormat.Ico), context);
        Assert.HasCount(500, representations);

        // The directory, the signature and the header of each entry, and the 12,012 bytes of chunks
        Assert.InRange(source.Reads, 0, 2 + (500 * 2) + 30);
        Assert.InRange(context.Tracker.Work.Used, 0, WorkBudget.MinimumAllowance / 1000);
    }

    [Fact]
    public void AnEntryThatEndsBeforeTheImageDataOfItsSharedPayloadIsInvalid()
    {
        // The second entry is too short to reach the image data that the first one finds
        var payload = new SyntheticImages.PngBuilder().Header(4, 4).Chunk("teSt", []).ImageData(4, 4).End().ToArray();
        var data = SharedPayload(payload, entries: 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(6 + 16 + 8), 33 + 12 + 11);
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Identify(data));
        Assert.Contains("entry 1 has no image data", exception.Message, StringComparison.Ordinal);

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(6 + 16 + 8), 33 + 12 + 12);
        Assert.Equal(new Size(4, 4), Image.Identify(data).Size);
    }

    [Fact]
    public void OverlappingPayloadsThatRepeatTheirChunksAreRejected()
    {
        // 1,000 payloads that end with the same 8,000 chunks: 8 million chunk headers in a file of 153 KB
        var data = OverlappingPngPayloads(entries: 1000, chunks: 8000);
        Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data));
        Assert.Throws<ImageResourceLimitException>(() => ImageCollection.Load(data).Dispose());
    }

    /// <summary>Builds an icon whose entries point at the same PNG payload.</summary>
    private static byte[] SharedPayload(byte[] payload, int entries)
    {
        var directoryLength = 6 + (entries * 16);
        var builder = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 4, Height = 4, Payload = payload });
        for (var i = 1; i < entries; i++)
        {
            builder.Add(new IcoEntrySpec { Width = 4, Height = 4, Payload = [], LengthOverride = (uint)payload.Length, OffsetOverride = (uint)directoryLength });
        }

        return builder.Build();
    }

    /// <summary>
    /// Builds an icon whose PNG payloads start at different offsets and end with the same chunks: the first chunk of each one
    /// skips the headers of the next ones.
    /// </summary>
    private static byte[] OverlappingPngPayloads(int entries, int chunks)
    {
        const int HeaderLength = 33;
        const int Stride = HeaderLength + 8;
        var png = new SyntheticImages.PngBuilder().Header(4, 4);
        for (var i = 0; i < chunks; i++)
        {
            png.Chunk("teSt", []);
        }

        var last = png.ImageData(4, 4).End().ToArray();
        var payload = new byte[((entries - 1) * Stride) + last.Length];
        for (var i = 0; i < entries - 1; i++)
        {
            var start = payload.AsSpan(i * Stride);
            last.AsSpan(0, HeaderLength).CopyTo(start);
            BinaryPrimitives.WriteInt32BigEndian(start[HeaderLength..], ((entries - 1 - i) * Stride) - 12);
            "skIp"u8.CopyTo(start[(HeaderLength + 4)..]);
        }

        last.CopyTo(payload, (entries - 1) * Stride);
        var directoryLength = 6 + (entries * 16);
        var builder = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 4, Height = 4, Payload = payload, LengthOverride = (uint)last.Length, OffsetOverride = (uint)(directoryLength + ((entries - 1) * Stride)) });
        for (var i = 0; i < entries - 1; i++)
        {
            builder.Add(new IcoEntrySpec { Width = 4, Height = 4, Payload = [], LengthOverride = (uint)(payload.Length - (i * Stride)), OffsetOverride = (uint)(directoryLength + (i * Stride)) });
        }

        return builder.Build();
    }

    [Fact]
    public void ASequentialReaderRejectsIconsExplicitly()
    {
        using var stream = new MemoryStream(SingleIcon());
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.OpenReader<Rgba32>(stream));
        Assert.Contains("ImageCollection", exception.Message, StringComparison.Ordinal);
    }

    private static byte[] SingleIcon() => new IcoFileBuilder().Add(new IcoEntrySpec
    {
        Width = 2,
        Height = 2,
        Payload = IcoFileBuilder.Dib32(2, 2, [new Rgba32(1, 2, 3, 255), new Rgba32(4, 5, 6, 255), new Rgba32(7, 8, 9, 255), new Rgba32(10, 11, 12, 255)]),
    }).Build();

    private static byte[] SingleCursor(int hotspotX, int hotspotY) => new IcoFileBuilder { Type = 2 }.Add(new IcoEntrySpec
    {
        Width = 2,
        Height = 2,
        PlanesOrHotspotX = (ushort)hotspotX,
        BitCountOrHotspotY = (ushort)hotspotY,
        Payload = IcoFileBuilder.Dib32(2, 2, [new Rgba32(1, 2, 3, 255), new Rgba32(4, 5, 6, 255), new Rgba32(7, 8, 9, 255), new Rgba32(10, 11, 12, 255)]),
    }).Build();

    private static byte[] ThreeSizes() => new IcoFileBuilder()
        .Add(new IcoEntrySpec { Width = 1, Height = 1, Payload = IcoFileBuilder.Dib32(1, 1, [new Rgba32(1, 1, 1, 255)]) })
        .Add(new IcoEntrySpec { Width = 4, Height = 4, Payload = IcoFileBuilder.Dib32(4, 4, [.. Enumerable.Range(0, 16).Select(static i => new Rgba32((byte)i, (byte)i, (byte)i, 255))]) })
        .Add(new IcoEntrySpec { Width = 2, Height = 2, Payload = IcoFileBuilder.Dib32(2, 2, [.. Enumerable.Range(0, 4).Select(static i => new Rgba32((byte)i, 0, 0, 255))]) })
        .Build();

    private static TPixel[] Pixels<TPixel>(byte[] data)
        where TPixel : unmanaged
    {
        using var image = Image.Load<TPixel>(data);
        var pixels = new TPixel[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        return pixels;
    }

    /// <summary>An input that counts its reads.</summary>
    private sealed class CountingInput(byte[] data) : RandomAccessInput
    {
        public int Reads { get; private set; }

        public override long Length => data.Length;

        public override void Read(long offset, Span<byte> destination)
        {
            Reads++;
            data.AsSpan((int)offset, destination.Length).CopyTo(destination);
        }
    }
}
