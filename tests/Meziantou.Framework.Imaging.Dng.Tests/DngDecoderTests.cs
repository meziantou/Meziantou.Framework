using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Dng;
using Meziantou.Framework.Imaging.Tests.Conformance.Hardening;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// DNG decoding of files assembled by <see cref="DngFileBuilder"/> from the DNG specification 1.7.1: detection, the
/// metadata, the raw image API, the opcodes, the previews, the errors, lenient decoding and the requests. The rendered
/// pixels are compared with <see cref="ReferenceDng"/>, the independent renderer of the test harness; the corpus
/// (<c>dng</c> fixtures) covers every scene, and the interop tests compare with the DNG SDK.
/// </summary>
public sealed class DngDecoderTests
{
    [Fact]
    public void ADngFileIsDetectedFromItsFirstDirectory()
    {
        var data = DngScenes.Get("bayer-rggb").Build();
        Assert.Equal(ImageFormat.Dng, Image.DetectFormat(data));

        // The first directory follows the samples: a prefix of 18 bytes only shows a TIFF file
        Assert.Equal(ImageFormat.Tiff, Image.DetectFormat(data.AsSpan(0, Image.FormatDetectionPrefixLength)));
        using var stream = new MemoryStream(data);
        Assert.Equal(ImageFormat.Dng, Image.Identify(stream).Format);
    }

    [Fact]
    public void ADngVersionTagAfterALargerTagIsDetected()
    {
        // The entries of IFD 0 are not sorted: the private tag 65000 comes first, before DNGVersion (50706)
        var builder = Variant(DngScenes.Get("bayer-rggb"));
        builder.ExtraIfd0Tags.Add(DngTag.UInt32s(65000, 1));
        var data = builder.Build();
        var ifd0 = (int)BitConverter.ToUInt32(data, 4);
        var count = BitConverter.ToUInt16(data, ifd0);
        var entries = data.AsSpan(ifd0 + 2, count * 12);
        Assert.Equal((ushort)65000, BitConverter.ToUInt16(entries[^12..]));
        var last = entries[^12..].ToArray();
        entries[..^12].CopyTo(entries[12..]);
        last.CopyTo(entries);

        Assert.Equal(ImageFormat.Dng, Image.DetectFormat(data));
        Assert.Equal(ImageFormat.Dng, Image.Identify(data).Format);
        using var raw = DngRawImage.Load(data);
        using var stream = new MemoryStream(data);
        using var fromStream = DngRawImage.Load(stream);
        Assert.Equal(raw.Size, fromStream.Size);
    }

    [Fact]
    public void AnActiveAreaWithoutASampleOfEveryColorIsRejected()
    {
        // A 1x1 active area of an RGGB pattern holds a red sample only: no window of it holds green or blue
        var builder = new DngFileBuilder
        {
            Width = 8,
            Height = 8,
            Samples = DngScenes.Mosaic(8, 8, 2, 2, [0, 1, 1, 2], 0, 65535),
            ColorMatrix1 = DngScenes.CameraMatrixD65,
            ActiveArea = [0, 0, 1, 1],
            DefaultCropOrigin = [0, 0],
            DefaultCropSize = [1, 1],
        };

        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(builder.Build()));
        Assert.Contains("cannot be demosaiced", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IdentifyReportsTheDefaultCropAndTheProperties()
    {
        var info = Image.Identify(DngScenes.Get("active-area-crop").Build());
        Assert.Equal(ImageFormat.Dng, info.Format);
        Assert.Equal(new Size(40, 28), info.Size);
        Assert.Equal(PixelFormat.RgbaFloat, info.PixelFormat);
        Assert.Equal(32, info.BitsPerComponent);
        Assert.Equal(ColorTransferFunction.Linear, info.Metadata.TransferFunction);
        var properties = info.Metadata.DngProperties!;
        Assert.Equal(new Version(1, 4, 0, 0), properties.Version);
        Assert.Equal(new Version(1, 4, 0, 0), properties.BackwardVersion);
        Assert.Equal("Meziantou Synthetic", properties.UniqueCameraModel);
        Assert.Equal("Meziantou", properties.Make);
        Assert.Equal("Synthetic", properties.Model);
    }

    [Fact]
    public void MetadataOfTheFileIsReportedAndTheOrientationIsNotApplied()
    {
        var builder = new DngFileBuilder
        {
            Width = 32,
            Height = 24,
            Samples = DngScenes.Mosaic(32, 24, 2, 2, [0, 1, 1, 2], 0, 65535),
            ColorMatrix1 = DngScenes.CameraMatrixD65,
            Orientation = 6,
            CameraSerialNumber = "SN 7",
            ProfileName = "Neutral",
            BaselineExposure = 0.25,
            ExifTags = [(36867, "2026:11:15 10:00:00"), (42036, "Synthetic lens")],
            Xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray(),
        };

        using var image = Image.Load(builder.Build());
        Assert.Equal(new Size(32, 24), image.Size);
        Assert.Equal(ExifOrientation.RightTop, image.Metadata.Orientation);
        Assert.Equal("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray(), image.Metadata.XmpProfile!.Data.ToArray());
        var exif = image.Metadata.ExifProfile!.Data.ToArray();
        Assert.True(ExifTiff.IsValid(exif));
        Assert.True(exif.AsSpan().IndexOf("Synthetic lens"u8) >= 0, "The tags of the EXIF IFD are in the EXIF data.");
        Assert.True(exif.AsSpan().IndexOf("Meziantou"u8) >= 0, "The make of IFD 0 is in the EXIF data.");
        var properties = image.Metadata.DngProperties!;
        Assert.Equal("SN 7", properties.CameraSerialNumber);
        Assert.Equal("Neutral", properties.ProfileName);
        Assert.Equal(0.25, properties.BaselineExposure);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void TheGpsDirectoryIsInTheExifData(bool isBigEndian, bool hasExif)
    {
        var data = new DngFileBuilder
        {
            Width = 32,
            Height = 24,
            IsBigEndian = isBigEndian,
            Samples = DngScenes.Mosaic(32, 24, 2, 2, [0, 1, 1, 2], 0, 65535),
            ColorMatrix1 = DngScenes.CameraMatrixD65,
            ExifTags = hasExif ? [(36867, "2026:11:15 10:00:00")] : null,
            GpsTags = [DngTag.Bytes(0, [2, 3, 0, 0]), DngTag.Ascii(1, "N"), DngTag.Rationals(2, [48, 51, 29.5]), DngTag.Ascii(3, "E"), DngTag.Rationals(4, [2, 17, 40.25])],
        }.Build();

        using var image = Image.Load(data);
        var exif = image.Metadata.ExifProfile!.Data.ToArray();
        Assert.True(ExifTiff.IsValid(exif));
        Assert.Equal(DngExifReference.Build(data)!, exif);
        var file = new TiffFile(exif);
        var ifd0 = file.ReadDirectory(file.FirstDirectory);
        Assert.Equal(hasExif, ifd0.TryNumber(34665) is not null);
        var gps = file.ReadDirectory((uint)ifd0.Number(34853));
        Assert.Equal("N", gps.TryString(1));
        Assert.Equal([48, 51, 29.5], gps.Numbers(2));
        Assert.Equal([2, 17, 40.25], gps.Numbers(4));
        Assert.Equal(exif, Image.Identify(data).Metadata.ExifProfile!.Data.ToArray());
    }

    [Fact]
    public void ADirectoryOfTheExifDataThatCannotBeReadIsLeftOut()
    {
        var builder = new DngFileBuilder
        {
            Width = 32,
            Height = 24,
            Samples = DngScenes.Mosaic(32, 24, 2, 2, [0, 1, 1, 2], 0, 65535),
            ColorMatrix1 = DngScenes.CameraMatrixD65,
            ExifTags = [(36867, "2026:11:15 10:00:00")],
        };
        builder.ExtraIfd0Tags.Add(DngTag.Scalar(34853, 0x7FFFFFF0));
        using var image = Image.Load(builder.Build());
        var exif = image.Metadata.ExifProfile!.Data.ToArray();
        Assert.True(ExifTiff.IsValid(exif));
        Assert.True(exif.AsSpan().IndexOf("2026:11:15"u8) >= 0, "The EXIF IFD is kept.");
        var file = new TiffFile(exif);
        Assert.Null(file.ReadDirectory(file.FirstDirectory).TryNumber(34853));
    }

    [Theory]
    [MemberData(nameof(SceneNames))]
    public void ScenesRenderLikeTheReference(string name)
    {
        var data = DngScenes.Get(name).Build();
        using var image = Image.Load<RgbaFloat>(data);
        var reference = ReferenceDng.Render(data);
        Assert.Equal(new Size(reference.Width, reference.Height), image.Size);
        var pixels = new RgbaFloat[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        for (var i = 0; i < pixels.Length; i++)
        {
            Assert.Equal(reference.Rgba[i * 4], pixels[i].R);
            Assert.Equal(reference.Rgba[(i * 4) + 1], pixels[i].G);
            Assert.Equal(reference.Rgba[(i * 4) + 2], pixels[i].B);
            Assert.Equal(1f, pixels[i].A);
        }
    }

    public static TheoryData<string> SceneNames => [.. DngScenes.All.Select(scene => scene.Name)];

    [Fact]
    public void TheRawImageGivesTheStoredSamplesAndTheLinearValues()
    {
        var builder = DngScenes.Get("black-level-pattern");
        var data = builder.Build();
        using var raw = DngRawImage.Load(data);
        Assert.Equal(new Size(40, 24), raw.Size);
        Assert.True(raw.IsColorFilterArray);
        Assert.Equal(16, raw.BitsPerSample);
        Assert.False(raw.IsFloatingPoint);
        Assert.Equal(2, raw.CfaPatternRows);
        Assert.Equal(2, raw.CfaPatternColumns);
        Assert.Equal([0, 1, 2], raw.CfaPlaneColors);
        Assert.Equal(0, raw.GetCfaColor(0, 0));
        Assert.Equal(1, raw.GetCfaColor(1, 0));
        Assert.Equal(2, raw.GetCfaColor(3, 5));
        Assert.Equal(2, raw.BlackLevelRepeatRows);
        Assert.Equal([400.0, 404, 410, 414], raw.BlackLevels);
        Assert.HasCount(40, raw.BlackLevelDeltaH!);
        Assert.Equal([8000.0], raw.WhiteLevels);

        var reference = ReferenceDng.Render(data);
        var row = new float[40];
        for (var y = 0; y < 24; y++)
        {
            raw.CopyStoredRow(y, row);
            Assert.Equal(builder.Samples.AsSpan(y * 40, 40).ToArray().Select(value => (float)value), row);
            raw.CopyLinearRow(y, row);
            Assert.Equal(reference.Stage2.AsSpan(y * 40, 40).ToArray(), row);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => raw.CopyLinearRow(24, row));
        Assert.Throws<ArgumentException>(() => raw.CopyStoredRow(0, new float[39]));
        raw.Dispose();
        Assert.Throws<ObjectDisposedException>(() => raw.CopyStoredRow(0, row));
    }

    [Fact]
    public void TheRawImageOfLinearRawDataHasNoColorFilterArray()
    {
        using var raw = DngRawImage.Load(DngScenes.Get("linear-raw-rgb").Build());
        Assert.False(raw.IsColorFilterArray);
        Assert.Equal(3, raw.SamplesPerPixel);
        Assert.Empty(raw.CfaPlaneColors);
        Assert.Throws<InvalidOperationException>(() => raw.GetCfaColor(0, 0));
    }

    [Fact]
    public void TheRawImageApiRejectsOtherFormats()
    {
        Assert.Throws<UnknownImageFormatException>(() => DngRawImage.Load("not an image"u8));
        var tiff = new DngFileBuilder { Width = 16, Height = 16, Samples = new double[256], DngVersion = [1, 4, 0, 0] }.Build();
        Assert.Equal(ImageFormat.Dng, Image.DetectFormat(tiff));
    }

    [Fact]
    public void AnOptionalOpcodeThatIsNotImplementedIsSkipped()
    {
        var plain = DngScenes.Get("bayer-rggb");
        var optional = Variant(plain, opcodeList3: new DngOpcodeWriter().Add(6, new byte[16], optional: true).ToArray());
        AssertSamePixels(plain.Build(), optional.Build());
    }

    [Fact]
    public void ARequiredOpcodeThatIsNotImplementedIsRejectedStrictlyAndSkippedLeniently()
    {
        var plain = DngScenes.Get("bayer-rggb");
        var data = Variant(plain, opcodeList3: new DngOpcodeWriter().Add(6, new byte[16]).ToArray()).Build();
        var error = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(data));
        Assert.Equal(ImageFormat.Dng, error.Format);
        Assert.Equal("Opcode: TrimBounds", error.Feature);
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data));

        var lenient = new ImageDecodeOptions { Configuration = new ImageConfiguration { DecodingStrictness = DecodingStrictness.Lenient } };
        using var expected = Image.Load<RgbaFloat>(plain.Build());
        using var actual = Image.Load<RgbaFloat>(data, lenient);
        Assert.Equal(GetPixels(expected), GetPixels(actual));
    }

    [Fact]
    public void AnOpcodeOfALaterVersionIsNotUnderstood()
    {
        var data = Variant(DngScenes.Get("bayer-rggb"), opcodeList2: new DngOpcodeWriter().Add(12, new byte[36], version: [1, 8, 0, 0]).ToArray()).Build();
        Assert.Equal("Opcode: ScalePerRow", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(data)).Feature);
    }

    [Fact]
    public void AnOpcodeWhoseCountDoesNotMatchItsAreaIsMalformed()
    {
        var data = Variant(DngScenes.Get("bayer-rggb"), opcodeList2: new DngOpcodeWriter().PerLine(12, new DngOpcodeArea(0, 0, 32, 48), [1f, 1f]).ToArray()).Build();
        Assert.Equal(ImageFormat.Dng, Assert.Throws<InvalidImageContentException>(() => Image.Identify(data)).Format);
    }

    [Fact]
    public void AGainMapWhoseSizeOverflowsIsMalformed()
    {
        // 2^21 x 2^21 points of 2^20 planes: the bytes of the 2^62 gains overflow a long
        var data = Variant(DngScenes.Get("bayer-rggb"), opcodeList2: new DngOpcodeWriter().GainMap(new DngOpcodeArea(0, 0, 32, 48), 1 << 21, 1 << 21, 0.5, 0.5, 0, 0, 1 << 20, []).ToArray()).Build();
        Assert.Equal(ImageFormat.Dng, Assert.Throws<InvalidImageContentException>(() => Image.Identify(data)).Format);
    }

    [Fact]
    public void ThePreviewsAreAuxiliaryImages()
    {
        var data = DngScenes.Get("thumbnail-exif-xmp").Build();
        var images = AuxiliaryImageCollection.Load(data);
        var thumbnail = Assert.Single(images);
        Assert.Equal(AuxiliaryImageKind.Thumbnail, thumbnail.Kind);
        Assert.Equal(new Size(16, 12), thumbnail.Size);
        using var decoded = thumbnail.Decode<Rgb24>();
        var pixels = new Rgb24[16 * 12];
        decoded.Frames[0].CopyPixelDataTo(pixels);
        for (var i = 0; i < pixels.Length; i++)
        {
            Assert.Equal(new Rgb24((byte)((i * 3 * 7) % 251), (byte)((((i * 3) + 1) * 7) % 251), (byte)((((i * 3) + 2) * 7) % 251)), pixels[i]);
        }

        // The raw image is the primary image, not an auxiliary one
        Assert.Empty(AuxiliaryImageCollection.Load(DngScenes.Get("bayer-rggb").Build()));
    }

    [Fact]
    public void LossyJpegLinearRawDataIsTheSamplesOfItsDatastream()
    {
        // DNG 1.4 compresses 8-bit linear raw data with baseline JPEG (compression 34892): the samples are the decoded
        // colors of the datastream, which codes three samples as JFIF does
        using var source = new Image<Rgb24>(32, 16);
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                source.Frames[0][x, y] = new Rgb24((byte)(40 + (x * 5)), (byte)(120 - (y * 2)), (byte)(200 - (x * 4) - (y * 3)));
            }
        }

        using var jpeg = new MemoryStream();
        source.Save(jpeg, new JpegEncoder { Quality = 95 });
        var builder = new DngFileBuilder
        {
            Width = 32,
            Height = 16,
            Photometric = 34892,
            SamplesPerPixel = 3,
            BitsPerSample = 8,
            Samples = new double[32 * 16 * 3],
            Compression = 34892,
            EncodedBlocks = [jpeg.ToArray()],
            WhiteLevel = [255, 255, 255],
            ColorMatrix1 = DngScenes.CameraMatrixD65,
        };

        using var decoded = Image.Load<Rgb24>(jpeg.ToArray());
        var expected = new Rgb24[32 * 16];
        decoded.Frames[0].CopyPixelDataTo(expected);
        using var raw = DngRawImage.Load(builder.Build());
        var row = new float[32 * 3];
        for (var y = 0; y < 16; y++)
        {
            raw.CopyStoredRow(y, row);
            for (var x = 0; x < 32; x++)
            {
                var pixel = expected[(y * 32) + x];
                Assert.Equal((pixel.R, pixel.G, pixel.B), ((byte)row[x * 3], (byte)row[(x * 3) + 1], (byte)row[(x * 3) + 2]));
            }
        }
    }

    [Fact]
    public void ADngFileIsNotACollection()
    {
        var error = Assert.Throws<UnsupportedImageFeatureException>(() => ImageCollection.Load(DngScenes.Get("bayer-rggb").Build()));
        Assert.Equal(ImageFormat.Dng, error.Format);
    }

    [Fact]
    public void ARegionHasThePixelsOfTheFullDecodeInThatArea()
    {
        var data = DngScenes.Get("cfa-6x6").Build();
        using var full = Image.Load<RgbaFloat>(data);
        var area = new Rectangle(5, 3, 20, 11);
        using var region = Image.Load<RgbaFloat>(data, new ImageDecodeOptions { Region = area });
        Assert.Equal(area.Size, region.Size);
        var fullPixels = GetPixels(full);
        var regionPixels = GetPixels(region);
        for (var y = 0; y < area.Height; y++)
        {
            Assert.Equal(fullPixels.AsSpan(((area.Y + y) * full.Width) + area.X, area.Width).ToArray(), regionPixels.AsSpan(y * area.Width, area.Width).ToArray());
        }
    }

    [Fact]
    public void AScaledDecodeIsAtFullResolution()
    {
        var data = DngScenes.Get("bayer-rggb").Build();
        using var target = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(8, 8) });
        Assert.Equal(new Size(48, 32), target.Size);
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 2 }));
    }

    [Fact]
    public void TheRenderingConvertsToOtherPixelFormatsOnRequest()
    {
        var data = DngScenes.Get("bayer-rggb").Build();
        using var floats = Image.Load<RgbaFloat>(data);
        using var half = Image.Load<RgbaHalf>(data);
        var expected = GetPixels(floats);
        var actual = new RgbaHalf[expected.Length];
        half.Frames[0].CopyPixelDataTo(actual);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal((Half)expected[i].G, actual[i].G);
        }
    }

    [Fact]
    public void DngIsReadAndWritten()
    {
        Assert.IsType<DngEncoder>(ImageEncoder.Create(ImageFormat.Dng));
        Assert.IsType<DngEncoder>(ImageEncoder.FromFileExtension(".dng"));
        Assert.Equal(ImageFormat.Dng, ImageFormatInfo.Get(ImageFormat.Dng).Format);
        Assert.Contains(".dng", ImageFormatInfo.Get(ImageFormat.Dng).FileExtensions);
    }

    [Fact]
    public void TheCanvasLimitsApplyToTheStoredRawImage()
    {
        // The raw image (52x36) is allocated, then cropped to the image (40x28)
        var data = DngScenes.Get("active-area-crop").Build();
        using (Image.Load(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFramePixels = 52 * 36, MaxWidth = 52, MaxHeight = 36 } } }))
        {
        }

        Assert.Equal(ImageResourceLimitKind.FramePixels, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, new ImageIdentifyOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxFramePixels = (52 * 36) - 1 } } })).Kind);
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 51 } } })).Kind);
    }

    [Fact]
    public void ASequentialReaderRejectsADngFile()
    {
        using var stream = new MemoryStream(DngScenes.Get("bayer-rggb").Build());
        var error = Assert.Throws<UnsupportedImageFeatureException>(() => Image.OpenReader<RgbaFloat>(stream));
        Assert.Equal("Sequential reading", error.Feature);
    }

    [Fact]
    public void TheLiveAllocationLimitBoundsTheStages()
    {
        var data = DngScenes.Get("bayer-rggb").Build();
        Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 4096 } } }));
    }

    [Fact]
    public void TheDirectoriesAreReleasedWithWhatRetainsThem()
    {
        var data = DngScenes.Get("bayer-rggb").Build();
        using var audit = new PoolAudit();
        using (var raw = DngRawImage.Load(data))
        {
            Assert.True(audit.LiveBytes > 0);
        }

        audit.AssertClean("a raw image");
        Image.Load(data).Dispose();
        _ = Image.Identify(data);
        audit.AssertClean("a rendered image");

        // A failure of each rental releases the directories too
        var failures = 0;
        for (var failing = 1; ; failing++)
        {
            audit.FailureInjector = attempt => attempt == failing ? new InvalidOperationException("Simulated allocation failure") : null;
            try
            {
                DngRawImage.Load(data).Dispose();
                break;
            }
            catch (InvalidOperationException)
            {
                failures++;
            }

            audit.AssertClean(string.Create(CultureInfo.InvariantCulture, $"a raw image whose rental {failing} fails"));
        }

        Assert.True(failures > 0);
    }

    [Fact]
    public void BadPixelsWithoutAGoodNeighborAreLeftAsTheyAre()
    {
        // A rectangle larger than the image marks every pixel: none has a good neighbor to be repaired from
        var scene = DngScenes.Get("bayer-rggb");
        var fixedData = new DngFileBuilder
        {
            Width = scene.Width,
            Height = scene.Height,
            Samples = scene.Samples,
            BlackLevel = scene.BlackLevel,
            WhiteLevel = scene.WhiteLevel,
            ColorMatrix1 = scene.ColorMatrix1,
            AsShotNeutral = scene.AsShotNeutral,
            OpcodeList1 = new DngOpcodeWriter().FixBadPixelsList(0, [], [(0, 0, scene.Height + 10, scene.Width + 10)]).ToArray(),
        }.Build();
        AssertSamePixels(Variant(scene).Build(), fixedData);
    }

    [Fact]
    public void ABadPixelListHasAtMost1024Rectangles()
    {
        // Rectangles that cover the same pixels repair them as one does; a list of more than 1,024 rectangles is invalid
        var scene = DngScenes.Get("bayer-rggb");
        byte[] Build(int count) => new DngFileBuilder
        {
            Width = scene.Width,
            Height = scene.Height,
            Samples = scene.Samples,
            BlackLevel = scene.BlackLevel,
            WhiteLevel = scene.WhiteLevel,
            ColorMatrix1 = scene.ColorMatrix1,
            AsShotNeutral = scene.AsShotNeutral,
            OpcodeList1 = new DngOpcodeWriter().FixBadPixelsList(0, [], [.. Enumerable.Repeat((2, 2, 6, 8), count - 1), (4, 0, 5, int.MaxValue)]).ToArray(),
        }.Build();

        AssertSamePixels(Build(2), Build(1024));
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(Build(1025)).Dispose());
        Assert.Contains("1025 rectangles", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOpcodesOfALargeListAreChargedToTheLiveAllocationLimit()
    {
        // A gain map of 256x256 points takes 256 KiB: the bytes read from the tag, their copy and the parsed gains are all
        // live while the list is parsed
        var gains = new float[256 * 256];
        gains.AsSpan().Fill(1);
        var list = new DngOpcodeWriter().GainMap(new DngOpcodeArea(0, 0, 32, 48), 256, 256, 1 / 255.0, 1 / 255.0, 0, 0, 1, gains).ToArray();
        var data = Variant(DngScenes.Get("bayer-rggb"), opcodeList2: list).Build();
        var limit = 2L * list.Length;
        var error = Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, new ImageIdentifyOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } } }));
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, error.Kind);

        var info = Image.Identify(data, new ImageIdentifyOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 2 * limit } } });
        Assert.Equal(ImageFormat.Dng, info.Format);
    }

    [Theory]
    [InlineData(0.3127, 0.3290, 6504)]
    [InlineData(0.44757, 0.40745, 2856)]
    [InlineData(0.34567, 0.35850, 5003)]
    public void TheCorrelatedColorTemperatureIsTheOneOfRobertson(double x, double y, double kelvins)
    {
        Assert.True(Math.Abs(kelvins - DngColorProfile.GetTemperature(x, y)) < 5, "The temperature of a CIE illuminant is its nominal one.");
        Assert.True(Math.Abs(DngColorProfile.GetTemperature(x, y) - ReferenceDng.Cct(x, y)) < 1e-9, "The reference computes the same temperature.");
    }

    [Fact]
    public void TheNeutralOfTheCameraIsWhite()
    {
        // A pixel whose camera values are the neutral renders as the white of D65: (1, 1, 1)
        var neutral = new[] { 0.5, 1, 0.7 };
        var samples = new double[16 * 16 * 3];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = Math.Round(neutral[i % 3] * 60000, MidpointRounding.AwayFromZero);
        }

        var builder = new DngFileBuilder { Width = 16, Height = 16, Photometric = 34892, SamplesPerPixel = 3, Samples = samples, WhiteLevel = [60000, 60000, 60000], ColorMatrix1 = DngScenes.CameraMatrixD65, AsShotNeutral = neutral };
        using var image = Image.Load<RgbaFloat>(builder.Build());
        var pixel = GetPixels(image)[0];
        Assert.True(Math.Abs(pixel.R - 1) < 1e-5 && Math.Abs(pixel.G - 1) < 1e-5 && Math.Abs(pixel.B - 1) < 1e-5, $"The neutral renders as ({pixel.R}, {pixel.G}, {pixel.B}).");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void HighlightsBeyondTheNeutralOfTheCameraAreWhite(double exposure)
    {
        // The sensor saturates at 1 in every plane, and the neutral is (0.5, 1, 0.7): without a limit, red and blue would be
        // brighter than white where green is saturated
        var samples = new double[16 * 16 * 3];
        Array.Fill(samples, 65535);
        var builder = new DngFileBuilder { Width = 16, Height = 16, Photometric = 34892, SamplesPerPixel = 3, Samples = samples, ColorMatrix1 = DngScenes.CameraMatrixD65, AsShotNeutral = [0.5, 1, 0.7], BaselineExposure = exposure };
        using var image = Image.Load<RgbaFloat>(builder.Build());
        var white = Math.Pow(2, exposure);
        Assert.All(GetPixels(image), pixel => Assert.True(Math.Abs(pixel.R - white) < 1e-5 && Math.Abs(pixel.G - white) < 1e-5 && Math.Abs(pixel.B - white) < 1e-5, $"A clipped highlight renders as ({pixel.R}, {pixel.G}, {pixel.B})."));

        // A demosaiced image, whose exact values are the ones of the reference
        var mosaic = new DngFileBuilder { Width = 40, Height = 36, Samples = [.. DngScenes.Mosaic(40, 36, 2, 2, [0, 1, 1, 2], 0, 65535).Select(value => Math.Min(65535, value * 2))], ColorMatrix1 = DngScenes.CameraMatrixD65, AsShotNeutral = [0.5, 1, 0.7], BaselineExposure = exposure };
        AssertRendersLikeTheReference(mosaic.Build());
    }

    [Theory]
    [InlineData("color-matrix")]
    [InlineData("forward-matrix")]
    [InlineData("negative-white")]
    public void ACameraOfFourColorsIsClippedToTheNeutralOfItsWhite(string profile)
    {
        // Four values are rarely the neutral of a color: AsShotNeutral selects the white, whose own camera values (0.881, 0.996,
        // 0.982, 1 for the first two profiles, 0.910, 0.931, 1, -0.033 for the last one) are the limits and the white of the
        // rendering. Flat patches, which no demosaicing changes: below the limits, then beyond one, two and three of them. The
        // expected values are the rendering of dng_validate 1.7.1, whose working space clips the colors outside of ProPhoto RGB
        (double[] Camera, double[] Expected)[] patches = profile switch
        {
            "color-matrix" =>
            [
                ([0.3525, 0.3982, 0.3926, 0.4], [0.3998, 0.4001, 0.4]),
                ([0.45, 0.4, 0.5, 0.3], [0.425, 0.425, 0.425]),
                ([0.4, 0.5, 0.6, 0.45], [0.9336, 0.3506, 0.3565]),
                ([1, 1, 1, 1], [1, 1, 1]),
            ],
            "forward-matrix" =>
            [
                ([0.3525, 0.3982, 0.3926, 0.4], [0.4, 0.4, 0.4]),
                ([0.45, 0.4, 0.5, 0.3], [0.4965, 0.3994, 0.4583]),
                ([0.4, 0.5, 0.6, 0.45], [0.3846, 0.5585, 0.5571]),
                ([1, 0.896, 0.8835, 0.9], [1, 0.8705, 0.9084]),
                ([0.7931, 1, 0.8835, 0.9], [0.8931, 0.9574, 0.9064]),
                ([1, 1, 0.8835, 0.9], [1, 0.9279, 0.9148]),
                ([1, 1, 1, 0.9], [0.9895, 0.9772, 0.9788]),
                ([1, 1, 1, 1], [1, 1, 1]),
            ],
            _ =>
            [
                ([0.5, 0.45, 0.55, 0], [0.1451, 0.719, 0.5449]),
                ([0.3, 0.3, 0.3, 1], [0.4079, 0.2957, 0.2839]),
            ],
        };
        var isNegative = profile is "negative-white";
        var data = new DngFileBuilder
        {
            Width = patches.Length,
            Height = 1,
            Photometric = 34892,
            SamplesPerPixel = 4,
            Samples = [.. patches.SelectMany(patch => patch.Camera).Select(value => Math.Round(value * 65535, MidpointRounding.AwayFromZero))],
            ColorMatrix1 = isNegative ? [0.3, 0.7, 0.1, 0.6, 0.3, 0.2, 0.1, 0.3, 0.8, 0.1, -0.2, 0.05] : [-0.2, 0.8, 0.4, 0.6, -0.1, 0.5, 0.5, 0.6, -0.15, 0.1, 0.9, 0.05],
            ForwardMatrix1 = profile is "forward-matrix" ? [0.5, 0.2, 0.1, 0.1642, 0.1, 0.4, 0.3, 0.2, 0.05, 0.1, 0.5, 0.1749] : null,
            AsShotNeutral = isNegative ? [0.95, 0.9, 1, 0.05] : [0.9, 0.8, 1, 0.6],
        }.Build();
        using var image = Image.Load<RgbaFloat>(data);
        var pixels = GetPixels(image);
        for (var i = 0; i < patches.Length; i++)
        {
            foreach (var (actual, expected) in new[] { (pixels[i].R, patches[i].Expected[0]), (pixels[i].G, patches[i].Expected[1]), (pixels[i].B, patches[i].Expected[2]) })
            {
                Assert.True(Math.Abs(Math.Clamp(actual, 0, 1) - expected) < 0.001, string.Create(CultureInfo.InvariantCulture, $"The patch {i} renders as ({pixels[i].R}, {pixels[i].G}, {pixels[i].B}) instead of ({string.Join(", ", patches[i].Expected)})."));
            }
        }

        AssertRendersLikeTheReference(data);
    }

    [Fact]
    public void TheDefaultWhiteLevelIsTheOneOfTheBitsOfTheSamplesWithALinearizationTable()
    {
        // The largest value of the table is not the white level: 2^8 - 1 is
        var data = new DngFileBuilder
        {
            Width = 32,
            Height = 24,
            BitsPerSample = 8,
            Samples = [.. Enumerable.Range(0, 32 * 24).Select(value => (double)(value % 256))],
            LinearizationTable = [.. Enumerable.Range(0, 256).Select(value => (ushort)(value / 2))],
            ColorMatrix1 = DngScenes.CameraMatrixD65,
        }.Build();
        using var raw = DngRawImage.Load(data);
        Assert.Equal([255.0], raw.WhiteLevels);
        var row = new float[32];
        raw.CopyLinearRow(1, row);
        Assert.Equal([.. Enumerable.Range(32, 32).Select(value => (float)(value / 2 * (1 / 255.0)))], row);
        AssertRendersLikeTheReference(data);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    public void PackedSamplesOfEveryWidthAreRead(int bits)
    {
        // An odd width: the rows end within a byte, and every position of a sample in its bytes is read
        var max = (1 << bits) - 1;
        var builder = new DngFileBuilder { Width = 37, Height = 35, BitsPerSample = bits, Samples = [.. Enumerable.Range(0, 37 * 35).Select(value => (double)(value * 2654435761 % (max + 1)))], ColorMatrix1 = DngScenes.CameraMatrixD65 };
        builder.Samples[0] = max;
        builder.Samples[^1] = max;
        var data = builder.Build();
        using var raw = DngRawImage.Load(data);
        var row = new float[37];
        for (var y = 0; y < 35; y++)
        {
            raw.CopyStoredRow(y, row);
            Assert.Equal(builder.Samples.AsSpan(y * 37, 37).ToArray().Select(value => (float)value), row);
        }

        AssertRendersLikeTheReference(data);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 7)]
    [InlineData(2, 100)]
    [InlineData(3, 0)]
    [InlineData(3, 40)]
    public void OpcodesAppliedByBandsRenderLikeTheReference(int list, int rowsPerStrip)
    {
        // An image of several bands of rows. The rows of the pitches do not start with the bands, and the warps read rows far
        // from the ones they write, in both directions
        const int Width = 61;
        const int Height = 171;
        var planes = list == 2 ? 1 : 3;
        double[][] warps =
        [
            [1, 0, 0, 0, 0, 0],
            [1.2, -0.3, 0.1, 0.02, 0.03, -0.02],
            [-1, 0, 0, 0, 0, 0],
            [0.2, 1.5, -2, 0.7, 0.2, 0.1],
            [5, 0, 0, 0, 0, 0],
            [1e200, 1e200, 0, 0, 0, 0],
        ];
        foreach (var warp in warps)
        {
            foreach (var isRepeated in new[] { false, true })
            {
                var writer = new DngOpcodeWriter()
                    .PerLine(12, new DngOpcodeArea(5, 3, Height - 4, Width, RowPitch: 7, ColumnPitch: 3), [.. Enumerable.Range(0, 24).Select(i => 0.8f + (i * 0.02f))])
                    .FixVignetteRadial([0.2, -0.05, 0.01, 0, 0], 0.4, 0.6)
                    .WarpRectilinear([warp], 0.45, 0.55)
                    .MapPolynomial(new DngOpcodeArea(1, 0, Height, Width - 1, RowPitch: 50, ColumnPitch: 2, Planes: planes), [0.01, 1.1, -0.15]);
                if (isRepeated)
                {
                    writer.WarpRectilinear([warps[1]], 0.5, 0.5);
                }

                AssertRendersLikeTheReference(new DngFileBuilder
                {
                    Width = Width,
                    Height = Height,
                    RowsPerStrip = rowsPerStrip,
                    Samples = DngScenes.Mosaic(Width, Height, 2, 2, [0, 1, 1, 2], 0, 65535),
                    ColorMatrix1 = DngScenes.CameraMatrixD65,
                    AsShotNeutral = [0.5, 1, 0.7],
                    DefaultCropOrigin = [3, 41],
                    DefaultCropSize = [50, 90],
                    OpcodeList2 = list == 2 ? writer.ToArray() : null,
                    OpcodeList3 = list == 3 ? writer.ToArray() : null,
                }.Build());
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ToneMappingUsesThePeakOfTheWholeRendering(bool isCfa)
    {
        // The brightest pixels are in the last band of rows. The opcode is applied in both passes, and charged once
        const int Width = 40;
        const int Height = 100;
        var samples = isCfa ? DngScenes.Mosaic(Width, Height, 2, 2, [0, 1, 1, 2], 0, 20000) : DngScenes.Linear(Width, Height, 3, 0, 20000);
        Array.Fill(samples, 65535, samples.Length - (Width * 5), Width * 5);
        var writer = new DngOpcodeWriter();
        for (var i = 0; i < 4; i++)
        {
            writer.FixVignetteRadial([0.1, 0, 0, 0, 0], 0.5, 0.5);
        }

        var data = new DngFileBuilder
        {
            Width = Width,
            Height = Height,
            Photometric = isCfa ? 32803 : 34892,
            SamplesPerPixel = isCfa ? 1 : 3,
            Samples = samples,
            ColorMatrix1 = DngScenes.CameraMatrixD65,
            AsShotNeutral = [0.5, 1, 0.7],
            BaselineExposure = 2,
            OpcodeList3 = writer.ToArray(),
        }.Build();
        var conversion = new PixelConversionOptions { ToneMapping = new HdrToneMappingOptions(), OutOfRangeSamples = OutOfRangeSampleHandling.Clip };
        using var linear = Image.Load<RgbaFloat>(data);
        using var expected = linear.CloneAs<Rgba32>(conversion);
        using var actual = Image.Load<Rgba32>(data, new ImageDecodeOptions { Conversion = conversion });
        var expectedPixels = new Rgba32[Width * Height];
        var actualPixels = new Rgba32[Width * Height];
        expected.Frames[0].CopyPixelDataTo(expectedPixels);
        actual.Frames[0].CopyPixelDataTo(actualPixels);
        Assert.Equal(expectedPixels, actualPixels);
    }

    [Theory]
    [InlineData(PixelFormat.RgbaFloat, false, 17.5)]
    [InlineData(PixelFormat.Rgba32, false, 5.2)]
    [InlineData(PixelFormat.Rgba32, true, 9.2)]
    public void AnImageIsRenderedWithoutHoldingItsStages(PixelFormat format, bool isToneMapped, double bytesPerPixel)
    {
        // The largest images of the default limits: the rendering takes 16 bytes per pixel, and the limit is 512 MiB
        const int Width = 1500;
        const int Height = 1000;
        var data = new DngFileBuilder { Width = Width, Height = Height, Samples = DngScenes.Mosaic(Width, Height, 2, 2, [0, 1, 1, 2], 0, 65535), ColorMatrix1 = DngScenes.CameraMatrixD65, AsShotNeutral = [0.5, 1, 0.7] }.Build();
        var options = new ImageDecodeOptions
        {
            Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = (long)(Width * Height * bytesPerPixel) } },
            Conversion = new PixelConversionOptions { OutOfRangeSamples = OutOfRangeSampleHandling.Clip, ToneMapping = isToneMapped ? new HdrToneMappingOptions() : null },
        };
        using Image image = format is PixelFormat.Rgba32 ? Image.Load<Rgba32>(data, options) : Image.Load<RgbaFloat>(data, options);
        Assert.Equal(new Size(Width, Height), image.Size);
        Assert.Equal(format, image.PixelFormat);
    }

    [Fact]
    public void TheRowsOutsideTheActiveAreaAreNotHeld()
    {
        const int Width = 400;
        const int Height = 2000;
        var data = new DngFileBuilder { Width = Width, Height = Height, Samples = DngScenes.Mosaic(Width, Height, 2, 2, [0, 1, 1, 2], 0, 65535), ActiveArea = [950, 0, 1050, Width], ColorMatrix1 = DngScenes.CameraMatrixD65, AsShotNeutral = [0.5, 1, 0.7] }.Build();

        // The rendering takes 640,000 bytes, and the samples outside the active area 3,040,000 bytes
        using var image = Image.Load<RgbaFloat>(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 1_600_000 } } });
        Assert.Equal(new Size(Width, 100), image.Size);
        Assert.Equal(ReferenceDng.Render(data).Rgba, GetPixels(image).SelectMany(pixel => new[] { pixel.R, pixel.G, pixel.B, pixel.A }));
    }

    [Fact]
    public void TheExposureOfTheProfileScalesTheRendering()
    {
        var plain = DngScenes.Get("bayer-rggb");
        var brighter = Variant(plain, baselineExposure: 1);
        var a = GetPixels(Image.Load<RgbaFloat>(plain.Build()));
        var b = GetPixels(Image.Load<RgbaFloat>(brighter.Build()));
        for (var i = 0; i < a.Length; i++)
        {
            Assert.True(Math.Abs((a[i].G * 2) - b[i].G) <= a[i].G * 1e-5f, "One stop doubles the linear values.");
        }
    }

    [Theory]
    [InlineData(32767, "BitsPerSample", 32)]
    [InlineData(259, "Compression", 5)]
    [InlineData(262, "PhotometricInterpretation", 2)]
    public void UnsupportedVariantsOfTheRawImageAreReportedForDng(ushort tag, string name, int value)
    {
        _ = name;
        var builder = Variant(DngScenes.Get("bayer-rggb"));
        if (tag == 32767)
        {
            builder.OmittedRawTags.Add(258);
            builder.ExtraRawTags.Add(DngTag.Shorts(258, (ushort)value));
        }
        else
        {
            builder.OmittedRawTags.Add(tag);
            builder.ExtraRawTags.Add(DngTag.Shorts(tag, (ushort)value));
        }

        var error = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Identify(builder.Build()));
        Assert.Equal(ImageFormat.Dng, error.Format);
    }

    [Fact]
    public void ASubIfdTreeWithACycleIsMalformed()
    {
        // IFD 0 is written last, after the samples: adding an entry to it does not move it
        var first = Variant(DngScenes.Get("bayer-rggb")).Build();
        var ifd0 = BitConverter.ToUInt32(first, 4);
        var builder = Variant(DngScenes.Get("bayer-rggb"));
        builder.ExtraIfd0Tags.Add(DngTag.UInt32s(330, ifd0));
        var data = builder.Build();
        Assert.Equal(ifd0, BitConverter.ToUInt32(data, 4));
        Assert.Equal(ImageFormat.Dng, Assert.Throws<InvalidImageContentException>(() => Image.Identify(data)).Format);
    }

    [Theory]
    [InlineData(2, 2, 1, 5)]
    [InlineData(2, 2, 37, 29)]
    [InlineData(6, 6, 41, 31)]
    [InlineData(16, 16, 17, 70)]
    [InlineData(16, 16, 61, 45)]
    [InlineData(3, 16, 50, 40)]
    [InlineData(16, 1, 9, 48)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DemosaicsEveryPatternLikeTheReference(int rows, int columns, int width, int height)
    {
        // Sparse patterns: green but for a few red and blue samples, so that the windows are large and cross the edges
        var random = new Random((rows * 1000) + (columns * 100) + width);
        var pattern = new byte[rows * columns];
        Array.Fill(pattern, (byte)1);
        pattern[0] = 0;
        pattern[^1] = 2;
        for (var i = 0; i < pattern.Length / 32; i++)
        {
            pattern[random.Next(1, pattern.Length - 1)] = (byte)random.Next(3);
        }

        var builder = new DngFileBuilder { Width = Math.Max(width, columns), Height = Math.Max(height, rows), Samples = DngScenes.Mosaic(Math.Max(width, columns), Math.Max(height, rows), rows, columns, pattern, 0, 65535), CfaRows = rows, CfaColumns = columns, CfaPattern = pattern, ColorMatrix1 = DngScenes.CameraMatrixD65 };
        var data = builder.Build();
        using var image = Image.Load<RgbaFloat>(data);
        Assert.Equal(ReferenceDng.Render(data).Rgba, GetPixels(image).SelectMany(pixel => new[] { pixel.R, pixel.G, pixel.B, pixel.A }));
    }

    [Fact]
    public void ToleratesTilesThatAreNotMultiplesOf16()
    {
        var builder = new DngFileBuilder { Width = 30, Height = 21, Samples = DngScenes.Mosaic(30, 21, 2, 2, [0, 1, 1, 2], 0, 65535), Tile = (30, 21), ColorMatrix1 = DngScenes.CameraMatrixD65 };
        var data = builder.Build();
        using var image = Image.Load<RgbaFloat>(data);
        Assert.Equal(ReferenceDng.Render(data).Rgba, GetPixels(image).SelectMany(pixel => new[] { pixel.R, pixel.G, pixel.B, pixel.A }));
    }

    [Fact]
    public void ACameraProfileWhoseOutputOverflowsIsMalformed()
    {
        // Finite values so far from each other in scale that the inverse has a coefficient of 6E41 (fuzz regression)
        AssertOverflows(50721, [-7.674044172745198e-05, -2.941403803566569e+31, -1.0449379767591436e-19, -0.0781073272228241, 3.434643845376395e-12, -6.855414014239614e-10, 4.469305135899813e+32, 6.97170859697111e+16, -2.059816622823618e-10]);

        // Forward matrices beyond the single-precision values, and beyond the double-precision ones once transformed
        AssertOverflows(50964, [1e39, 0, 0, 0, 1e39, 0, 0, 0, 1e39]);
        AssertOverflows(50964, [double.MaxValue, 0, 0, 0, double.MaxValue, 0, 0, 0, double.MaxValue]);

        // Large values that fit are rendered
        using var image = Image.Load<RgbaFloat>(CreateFile(50964, [1e30, 0, 0, 0, 1e30, 0, 0, 0, 1e30]));
        Assert.All(GetPixels(image), pixel => Assert.True(float.IsFinite(pixel.R) && float.IsFinite(pixel.G) && float.IsFinite(pixel.B), "The samples are finite."));

        static byte[] CreateFile(int tag, double[] values)
        {
            var builder = new DngFileBuilder { Width = 16, Height = 16, Samples = DngScenes.Mosaic(16, 16, 2, 2, [0, 1, 1, 2], 0, 65535), AsShotNeutral = null };
            builder.ExtraIfd0Tags.Add(new DngTag((ushort)tag, 12, values.Length, values.SelectMany(BitConverter.GetBytes).ToArray()));
            return builder.Build();
        }

        static void AssertOverflows(int tag, double[] values)
        {
            var data = CreateFile(tag, values);
            var error = Assert.Throws<InvalidImageContentException>(() => Image.Identify(data));
            Assert.Equal(ImageFormat.Dng, error.Format);
            Assert.Contains("beyond the range", error.Message, StringComparison.Ordinal);
            Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
        }
    }

    private static DngFileBuilder Variant(DngFileBuilder builder, byte[]? opcodeList2 = null, byte[]? opcodeList3 = null, double? baselineExposure = null) => new()
    {
        Width = builder.Width,
        Height = builder.Height,
        Samples = builder.Samples,
        BlackLevel = builder.BlackLevel,
        WhiteLevel = builder.WhiteLevel,
        ColorMatrix1 = builder.ColorMatrix1,
        AsShotNeutral = builder.AsShotNeutral,
        OpcodeList2 = opcodeList2,
        OpcodeList3 = opcodeList3,
        BaselineExposure = baselineExposure,
    };

    private static void AssertRendersLikeTheReference(byte[] data)
    {
        using var image = Image.Load<RgbaFloat>(data);
        Assert.Equal(ReferenceDng.Render(data).Rgba, GetPixels(image).SelectMany(pixel => new[] { pixel.R, pixel.G, pixel.B, pixel.A }));
    }

    private static RgbaFloat[] GetPixels(Image<RgbaFloat> image)
    {
        var pixels = new RgbaFloat[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        return pixels;
    }

    private static void AssertSamePixels(byte[] expected, byte[] actual)
    {
        using var a = Image.Load<RgbaFloat>(expected);
        using var b = Image.Load<RgbaFloat>(actual);
        Assert.Equal(GetPixels(a), GetPixels(b));
    }

    [Theory]
    [InlineData(50706, 7, true)] // DNGVersion
    [InlineData(50706, 2, true)]
    [InlineData(50707, 7, true)] // DNGBackwardVersion
    [InlineData(33422, 7, false)] // CFAPattern
    [InlineData(33422, 6, false)]
    [InlineData(50710, 7, false)] // CFAPlaneColor
    [InlineData(51009, 1, false)] // OpcodeList2, which is UNDEFINED
    [InlineData(51009, 2, false)]
    public void ByteArraysOfAnotherTypeAreMalformed(int tag, int type, bool isInIfd0)
    {
        byte[] value = tag switch
        {
            50706 or 50707 => [1, 4, 0, 0],
            33422 => [0, 1, 1, 2],
            50710 => [0, 1, 2],
            _ => new DngOpcodeWriter().ToArray(),
        };
        var builder = Variant(DngScenes.Get("bayer-rggb"));
        (isInIfd0 ? builder.ExtraIfd0Tags : builder.ExtraRawTags).Add(new DngTag((ushort)tag, (ushort)type, value.Length, value));
        var data = builder.Build();
        Assert.Equal(ImageFormat.Dng, Assert.Throws<InvalidImageContentException>(() => Image.Identify(data)).Format);
        Assert.Throws<InvalidImageContentException>(() => DngRawImage.Load(data));

        var valid = Variant(DngScenes.Get("bayer-rggb"));
        (isInIfd0 ? valid.ExtraIfd0Tags : valid.ExtraRawTags).Add(new DngTag((ushort)tag, (ushort)(tag == 51009 ? 7 : 1), value.Length, value));
        Assert.Equal(ImageFormat.Dng, Image.Identify(valid.Build()).Format);
    }

    [Fact]
    public void BytesAfterTheLastOpcodeAreMalformed()
    {
        foreach (var list in new[] { new DngOpcodeWriter().ToArray(), new DngOpcodeWriter().PerLine(12, new DngOpcodeArea(0, 0, 1, 48), [1f]).ToArray() })
        {
            Assert.Equal(ImageFormat.Dng, Image.Identify(Variant(DngScenes.Get("bayer-rggb"), opcodeList2: list).Build()).Format);
            var data = Variant(DngScenes.Get("bayer-rggb"), opcodeList2: [.. list, 0]).Build();
            Assert.Contains("after its last opcode", Assert.Throws<InvalidImageContentException>(() => Image.Identify(data)).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AnUnsupportedBlockOfTheRawImageIsReportedForDng()
    {
        // A DHP segment, which has the syntax of the frame header, makes the block a hierarchical image
        using var source = new Image<Rgb24>(32, 16);
        using var stream = new MemoryStream();
        source.Save(stream, new JpegEncoder());
        var jpeg = stream.ToArray();
        var frame = jpeg.AsSpan().IndexOf((byte[])[0xFF, 0xC0]);
        var hierarchy = jpeg.AsSpan(frame, 2 + ((jpeg[frame + 2] << 8) | jpeg[frame + 3])).ToArray();
        hierarchy[1] = 0xDE;
        jpeg = [.. jpeg.AsSpan(0, frame), .. hierarchy, .. jpeg.AsSpan(frame)];
        var data = new DngFileBuilder
        {
            Width = 32,
            Height = 16,
            Photometric = 34892,
            SamplesPerPixel = 3,
            BitsPerSample = 8,
            Samples = new double[32 * 16 * 3],
            Compression = 34892,
            EncodedBlocks = [jpeg],
            WhiteLevel = [255, 255, 255],
            ColorMatrix1 = DngScenes.CameraMatrixD65,
        }.Build();
        Assert.Equal(ImageFormat.Dng, Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data)).Format);
        Assert.Equal(ImageFormat.Dng, Assert.Throws<UnsupportedImageFeatureException>(() => DngRawImage.Load(data)).Format);
    }

    /// <summary>The tiles share the limits and the work budget of the file: thousands of small ones are within them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThousandsOfJpegXlTilesAreDecoded(bool lossy)
    {
        const int Tile = 16;
        const int TilesPerSide = 64;
        using var source = new Image<Rgb24>(Tile, Tile);
        source.Frames[0].ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = new Rgb24((byte)(x * 15), (byte)(y * 15), (byte)((x * y) + 10));
                }
            }
        });
        using var stream = new MemoryStream();
        source.Save(stream, new JpegXlEncoder { Compression = lossy ? JpegXlCompression.Lossy : JpegXlCompression.Lossless });
        var data = new DngFileBuilder
        {
            Width = Tile * TilesPerSide,
            Height = Tile * TilesPerSide,
            Tile = (Tile, Tile),
            Photometric = 34892,
            SamplesPerPixel = 3,
            BitsPerSample = 8,
            Samples = new double[Tile * TilesPerSide * Tile * TilesPerSide * 3],
            Compression = 52546,
            EncodedBlocks = [.. Enumerable.Repeat(stream.ToArray(), TilesPerSide * TilesPerSide)],
            WhiteLevel = [255, 255, 255],
            ColorMatrix1 = DngScenes.CameraMatrixD65,
        }.Build();

        using var image = Image.Load(data);
        Assert.Equal((Tile * TilesPerSide, Tile * TilesPerSide), (image.Width, image.Height));
    }

    [Fact]
    public void AJpegXlBlockLargerThanTheBlockIsNotDecoded()
    {
        // A codestream of 512x512 pixels cut after its header: the size of the header is enough to reject it
        using var source = new Image<Rgb24>(512, 512);
        using var stream = new MemoryStream();
        source.Save(stream, new JpegXlEncoder());
        Assert.True(stream.Length > 32);
        var codestream = stream.ToArray()[..32];
        var data = new DngFileBuilder
        {
            Width = 8,
            Height = 8,
            Photometric = 34892,
            SamplesPerPixel = 3,
            BitsPerSample = 8,
            Samples = new double[8 * 8 * 3],
            Compression = 52546,
            EncodedBlocks = [codestream],
            WhiteLevel = [255, 255, 255],
            ColorMatrix1 = DngScenes.CameraMatrixD65,
        }.Build();
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
        Assert.Contains("is 512x512; the block is 8x8", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheBlackLevelDeltasAreChargedToTheLimits(bool isHorizontal)
    {
        // A value per column or per row: 20,000 values take 160,000 bytes
        const int Length = 20_000;
        var builder = new DngFileBuilder
        {
            Width = isHorizontal ? Length : 2,
            Height = isHorizontal ? 2 : Length,
            Samples = new double[Length * 2],
            ColorMatrix1 = DngScenes.CameraMatrixD65,
            BlackLevelDeltaH = isHorizontal ? new double[Length] : null,
            BlackLevelDeltaV = isHorizontal ? null : new double[Length],
        };
        var data = builder.Build();
        Assert.Equal(ImageResourceLimitKind.MetadataBytes, Assert.Throws<ImageResourceLimitException>(() => Identify(new ImageResourceLimits { MaxMetadataBytes = (Length * 8) - 1 })).Kind);

        // The values are charged besides the bytes of the tag, which take as many
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, Assert.Throws<ImageResourceLimitException>(() => Identify(new ImageResourceLimits { MaxLiveAllocationBytes = (2 * Length * 8) - 1 })).Kind);
        Assert.Equal(ImageFormat.Dng, Identify(new ImageResourceLimits { MaxLiveAllocationBytes = 1024 * 1024 }).Format);

        ImageInfo Identify(ImageResourceLimits limits) => Image.Identify(data, new ImageIdentifyOptions { Configuration = new ImageConfiguration { Limits = limits } });
    }

    [Fact]
    public void InterleavedRawImagesAllocateNothingOutsideOfTheScope()
    {
        // A value per column of a wide image: the order of the lines is not an array of the size of the image
        const int Width = 400_000;
        var builder = new DngFileBuilder { Width = Width, Height = 2, Samples = new double[Width * 2], ColorMatrix1 = DngScenes.CameraMatrixD65 };
        builder.ExtraRawTags.Add(DngTag.Shorts(52547, 4));
        for (var i = 0; i < builder.Samples.Length; i++)
        {
            builder.Samples[i] = i % 60_000;
        }

        var data = builder.Build();
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = Width } };
        using (DngRawImage.Load(data, configuration))
        {
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        using var raw = DngRawImage.Load(data, configuration);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < Width * sizeof(int), "The order of the columns was allocated.");
        var row = new float[Width];
        raw.CopyStoredRow(0, row);

        // Field f holds the columns f, f + 4, f + 8, ...: the second field starts at a quarter of the stored row
        Assert.Equal([0f, 100_000 % 60_000, 200_000 % 60_000, 300_000 % 60_000, 1f], row[..5]);
    }

    [Theory]
    [InlineData("polynomial")]
    [InlineData("vignette")]
    [InlineData("clip")]
    public void AnOpcodeIsCanceledWithinItsPass(string opcode)
    {
        // Another thread cancels the operation once the first sample is written: the rest of the image takes far longer. A
        // busy machine may still not run that thread before the end of the pass, so a pass that completes is tried again;
        // no attempt is canceled when the passes do not check the token
        const int MaxAttempts = 20;
        var initial = opcode == "clip" ? 2f : 0.25f;
        var writer = opcode switch
        {
            "polynomial" => new DngOpcodeWriter().Add(8, Polynomial()),
            "vignette" => new DngOpcodeWriter().Add(3, Vignette()),
            _ => new DngOpcodeWriter().Add(13, [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0]),
        };
        var list = DngOpcodeList.Parse(writer.ToArray(), 2, isLenient: false);
        var isCanceled = false;
        for (var attempt = 0; attempt < MaxAttempts && !isCanceled; attempt++)
        {
            using var cancellation = new CancellationTokenSource();
            var context = new ImageCodecContext(ImageConfiguration.Default, "Test", cancellation.Token);
            using var image = DngPlanes.Create(context, 4096, 4096, 1);
            image.Samples.Fill(initial);
            var canceler = new Thread(() =>
            {
                while (Volatile.Read(ref image.Samples[0]) == initial)
                {
                    Thread.SpinWait(1);
                }

                cancellation.Cancel();
            }) { IsBackground = true };
            canceler.Start();
            try
            {
                list.Apply(image, DngSampleValues.Linear, context);
            }
            catch (OperationCanceledException)
            {
                isCanceled = true;
            }

            canceler.Join();
        }

        Assert.True(isCanceled, "The opcode was not canceled within its pass.");

        static byte[] Area() => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 16, 0, 0, 0, 16, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1];

        static byte[] Polynomial() => [.. Area(), 0, 0, 0, 1, 0x3F, 0xE0, 0, 0, 0, 0, 0, 0, 0x3F, 0xE0, 0, 0, 0, 0, 0, 0];

        static byte[] Vignette() => [0x3F, 0xE0, 0, 0, 0, 0, 0, 0, .. new byte[32], 0x3F, 0xE0, 0, 0, 0, 0, 0, 0, 0x3F, 0xE0, 0, 0, 0, 0, 0, 0];
    }

    [Fact]
    public void TheOpcodesOfACameraAreNotCharged()
    {
        // A gain map per color of the mosaic, one correction of the lens, of its shading and of the bad pixels
        var context = new ImageCodecContext(ImageConfiguration.Default, "Test", TestContext.Current.CancellationToken);
        using var mosaic = DngPlanes.Create(context, 64, 48, 1);
        using var planes = DngPlanes.Create(context, 64, 48, 3);
        mosaic.Samples.Fill(0.5f);
        planes.Samples.Fill(0.5f);
        double[] identity = [1, 0, 0, 0, 0, 0];
        var writer = new DngOpcodeWriter().FixBadPixelsConstant(0, 0).FixBadPixelsList(0, [(4, 4)], [(0, 10, 48, 11)]);
        foreach (var (row, column) in new[] { (0, 0), (0, 1), (1, 0), (1, 1) })
        {
            writer.GainMap(new DngOpcodeArea(row, column, 48, 64, RowPitch: 2, ColumnPitch: 2), 1, 1, 1, 1, 0, 0, 1, [1.5f]);
        }

        DngOpcodeList.Parse(writer.ToArray(), 2, isLenient: false).Apply(mosaic, DngSampleValues.Linear, context);
        DngOpcodeList.Parse(new DngOpcodeWriter().WarpRectilinear([identity, identity, identity], 0.5, 0.5).FixVignetteRadial([0.1, 0, 0, 0, 0], 0.5, 0.5).ToArray(), 3, isLenient: false).Apply(planes, DngSampleValues.Linear, context);
        Assert.Equal(0, context.Tracker.Work.Used);
        Assert.All(mosaic.Samples.ToArray(), sample => Assert.Equal(0.75f, sample));
    }

    [Theory]
    [InlineData("warp", 16 * 64 * 48)]
    [InlineData("vignette", 3 * 64 * 48)]
    [InlineData("table", 5 * 64 * 48)]
    [InlineData("pitch", 4 * 8 * 48)]
    [InlineData("rectangles", (48 * 1024) + (2 * 64 * 48) + 48 + (10 * 64 * 48))]
    public void TheOpcodesThatProcessTheImageAgainAreCharged(string opcode, int units)
    {
        var writer = new DngOpcodeWriter();
        const int Count = 100;
        for (var i = 0; i < Count; i++)
        {
            _ = opcode switch
            {
                "warp" => writer.WarpRectilinear([[1, 0, 0, 0, 0, 0]], 0.5, 0.5),
                "vignette" => writer.FixVignetteRadial([0, 0, 0, 0, 0], 0.5, 0.5),
                "table" => writer.MapTable(new DngOpcodeArea(0, 0, 48, 64), [0]),
                "pitch" => writer.PerLine(12, new DngOpcodeArea(0, 0, 48, 64, RowPitch: 1, ColumnPitch: 8), new float[48]),
                _ => writer.FixBadPixelsList(0, [], [.. Enumerable.Repeat((0, 0, 48, 64), 1024)]),
            };
        }

        var context = new ImageCodecContext(ImageConfiguration.Default, "Test", TestContext.Current.CancellationToken);
        using var image = DngPlanes.Create(context, 64, 48, 1);
        DngOpcodeList.Parse(writer.ToArray(), 2, isLenient: false).Apply(image, DngSampleValues.Linear, context);
        var unitsPerSample = opcode switch { "warp" => 16, "vignette" => 3, "table" => 5, "pitch" => 4, _ => 12 };
        Assert.Equal(((long)units * Count) - (2L * unitsPerSample * 64 * 48), context.Tracker.Work.Used);
    }

    [Fact]
    public void AListThatWarpsTheImageManyTimesIsRejected()
    {
        var scene = DngScenes.Get("bayer-rggb");
        var writer = new DngOpcodeWriter();
        for (var i = 0; i < 1024; i++)
        {
            writer.WarpRectilinear([[1, 0, 0, 0, 0, 0]], 0.5, 0.5);
        }

        var data = new DngFileBuilder
        {
            Width = 200,
            Height = 200,
            Samples = new double[200 * 200],
            BlackLevel = scene.BlackLevel,
            WhiteLevel = scene.WhiteLevel,
            ColorMatrix1 = scene.ColorMatrix1,
            AsShotNeutral = scene.AsShotNeutral,
            OpcodeList2 = writer.ToArray(),
        }.Build();
        Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, cancellationToken: TestContext.Current.CancellationToken).Dispose());
        Assert.Throws<ImageResourceLimitException>(() => DngRawImage.Load(data).Dispose());
        Assert.Equal(new Size(200, 200), Image.Identify(data).Size);
    }

    [Fact]
    public void TheRepairOfBadPixelsIsCanceled()
    {
        // The mask of the bad pixels is rented by the opcode: the operation is canceled there
        using var cancellation = new CancellationTokenSource();
        var allocator = new CancelingAllocator();
        var context = new ImageCodecContext(new ImageConfiguration { BufferAllocator = allocator }, "Test", cancellation.Token);
        using var image = DngPlanes.Create(context, 64, 64, 1);
        allocator.Cancellation = cancellation;
        foreach (var list in new[] { new DngOpcodeWriter().FixBadPixelsList(0, [], [(0, 0, 64, 64)]), new DngOpcodeWriter().FixBadPixelsList(0, [(0, 0)], []) })
        {
            Assert.Throws<OperationCanceledException>(() => DngOpcodeList.Parse(list.ToArray(), 1, isLenient: false).Apply(image, DngSampleValues.StoredFloats, context));
        }

        Assert.Equal(1, allocator.Rentals);
    }

    private sealed class CancelingAllocator : ImageBufferAllocator
    {
        public CancellationTokenSource? Cancellation { get; set; }

        public int Rentals { get; private set; }

        public override byte[] Rent(int length)
        {
            if (Cancellation is { } cancellation)
            {
                Rentals++;
                cancellation.Cancel();
            }

            return new byte[length];
        }

        public override void Return(byte[] buffer)
        {
        }
    }
}
