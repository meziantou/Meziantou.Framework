using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Tests.Conformance.Hardening;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.JpegXl;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Lossy (VarDCT) and progressive JPEG XL encoding through the public save API: the settings, the structure of the
/// output read by the independent reader of the harness (<see cref="ReferenceJpegXl"/>), the distance to the source once
/// decoded by the library decoder (itself compared with djxl and jxl-oxide in the conformance and interop suites), the
/// alpha channel, which is exact, and what the encoder refuses to store. djxl and jxl-oxide decode the outputs in the
/// interop job.
/// </summary>
public sealed class JpegXlLossyEncoderTests
{
    private static readonly byte[] ContainerSignature = [0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A];

    [Fact]
    public void SettingsHaveDocumentedDefaults()
    {
        var encoder = new JpegXlEncoder();
        Assert.Equal(JpegXlCompression.Lossless, encoder.Compression);
        Assert.Equal(75, encoder.Quality);
        Assert.False(encoder.Progressive);
    }

    [Fact]
    public void SettingsAreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegXlEncoder { Quality = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegXlEncoder { Quality = 101 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegXlEncoder { Compression = (JpegXlCompression)2 });
        Assert.Equal(0, new JpegXlEncoder { Quality = 0 }.Quality);
        Assert.Equal(100, new JpegXlEncoder { Quality = 100 }.Quality);
        Assert.Equal(JpegXlCompression.Lossy, new JpegXlEncoder { Compression = JpegXlCompression.Lossy }.Compression);
    }

    [Theory]
    [InlineData(PixelFormat.Gray8, false)]
    [InlineData(PixelFormat.Gray16, false)]
    [InlineData(PixelFormat.Rgb24, false)]
    [InlineData(PixelFormat.Rgba32, false)]
    [InlineData(PixelFormat.Bgra32, true)]
    [InlineData(PixelFormat.Rgba64, false)]
    [InlineData(PixelFormat.Rgb24, true)]
    [InlineData(PixelFormat.Rgba64, true)]
    public void LossyOutputIsCloseToTheSourceAndItsAlphaIsExact(PixelFormat format, bool progressive)
    {
        // One block, a partial block, one group, several groups with partial ones on both sides, and a side of one sample
        foreach (var (width, height) in new[] { (8, 8), (13, 9), (1, 1), (70, 1), (1, 70), (256, 256), (300, 270), (520, 31) })
        {
            using var source = CreatePhoto(width, height, seed: width + (int)format);
            using var image = ConvertTo(source, format);
            var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90, Progressive = progressive });
            var context = $"{format} {width}x{height}{(progressive ? " progressive" : "")}";

            // The structure: an image stored in XYB, one VarDCT frame, of one or three passes
            var bitsPerComponent = format is PixelFormat.Gray16 or PixelFormat.Rgba64 ? 16 : 8;
            var hasAlpha = format is PixelFormat.Rgba32 or PixelFormat.Bgra32 or PixelFormat.Rgba64;
            var reference = ReferenceJpegXl.Parse(data);
            Assert.True(reference.IsXybEncoded, context);
            Assert.Equal((width, height, bitsPerComponent), (reference.Width, reference.Height, reference.BitsPerSample));
            Assert.HasCount(hasAlpha ? 1 : 0, reference.ExtraChannels);
            Assert.Equal(bitsPerComponent == 16, data.AsSpan().StartsWith(ContainerSignature));
            var frame = Assert.Single(reference.Frames!);
            Assert.Equal((0, false, false, progressive ? 3 : 1, true), (frame.Type, frame.IsModular, frame.IsYCbCr, frame.PassCount, frame.IsLast));

            var storedFormat = format == PixelFormat.Bgra32 ? PixelFormat.Rgba32 : format;
            var info = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan });
            Assert.Equal((ImageFormat.JpegXl, width, height, storedFormat, bitsPerComponent, 1), (info.Format, info.Width, info.Height, info.PixelFormat, info.BitsPerComponent, info.FrameCount));

            using var decoded = Image.Load(data);
            Assert.Equal(storedFormat, decoded.PixelFormat);
            var (psnr, alphaIsExact) = Measure(image, decoded);
            Assert.True(alphaIsExact, $"{context}: the alpha channel differs.");

            // A side of a few samples has too few of them for the measure to mean much
            if (width >= 8 && height >= 8)
            {
                Assert.True(psnr >= 36, $"{context}: PSNR {psnr:F2} dB.");
            }
        }
    }

    [Fact]
    public void AHigherQualityIsCloserToTheSourceAndLarger()
    {
        using var image = CreatePhoto(300, 270, seed: 5);
        var previousLength = 0;
        var previousPsnr = 0.0;
        foreach (var quality in new[] { 0, 25, 50, 75, 90, 100 })
        {
            var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality });
            using var decoded = Image.Load(data);
            var (psnr, _) = Measure(image, decoded);
            var length = data.Length;
            Assert.True(length > previousLength, $"quality {quality}: {length} bytes after {previousLength}.");
            Assert.True(psnr > previousPsnr, $"quality {quality}: {psnr:F2} dB after {previousPsnr:F2} dB.");
            previousLength = length;
            previousPsnr = psnr;
        }

        // The finest quantization is still lossy, and close
        Assert.True(previousPsnr >= 45, $"quality 100: {previousPsnr:F2} dB.");
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Gray16)]
    public void ProgressiveLossyOutputDecodesToThePixelsOfASinglePass(PixelFormat format)
    {
        // The passes split the coefficients of a frame of one pass: their sum is the same coefficients
        foreach (var (width, height) in new[] { (13, 9), (300, 270) })
        {
            using var source = CreatePhoto(width, height, seed: 31);
            using var image = ConvertTo(source, format);
            var single = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy });
            var progressive = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Progressive = true });
            Assert.False(single.AsSpan().SequenceEqual(progressive));
            using var first = Image.Load<Rgba64>(single);
            using var second = Image.Load<Rgba64>(progressive);
            Assert.True(GetPixels(first).AsSpan().SequenceEqual(GetPixels(second)), $"{format} {width}x{height}: the decoded pixels differ.");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(9)]
    public void EveryEffortGivesAValidLossyFile(int effort)
    {
        using var source = CreatePhoto(300, 270, seed: 44);
        using var image = ConvertTo(source, PixelFormat.Rgba32);
        var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90, Effort = effort });
        using var decoded = Image.Load(data);
        var (psnr, alphaIsExact) = Measure(image, decoded);
        Assert.True(alphaIsExact);
        Assert.True(psnr >= 36, $"effort {effort}: PSNR {psnr:F2} dB.");

        // The same input gives the same bytes
        Assert.Equal(data, Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90, Effort = effort }));
    }

    /// <summary>
    /// The alpha channel is exact whatever it holds, at every effort, in one group and in several, and it never changes the
    /// colors: they are those of the same image with an opaque alpha channel.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void TheAlphaChannelIsExactAndDoesNotChangeTheColors(int effort)
    {
        foreach (var (width, height) in new[] { (1, 1), (3, 70), (64, 64), (256, 256), (300, 270) })
        {
            AssertAlphaIsExact(effort, width, height, is16Bits: false);
            AssertAlphaIsExact(effort, width, height, is16Bits: true);
        }
    }

    private static void AssertAlphaIsExact(int effort, int width, int height, bool is16Bits)
    {
        var encoder = new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 60, Effort = effort, Progressive = effort % 2 == 0 };
        using var opaque = CreateWithAlpha(AlphaKind.Opaque, width, height, is16Bits);
        using var decodedOpaque = Image.Load(Save(opaque, encoder));
        using var expectedColors = decodedOpaque.CloneAs<Rgba64>();
        var colors = GetPixels(expectedColors);
        foreach (var kind in Enum.GetValues<AlphaKind>())
        {
            using var image = CreateWithAlpha(kind, width, height, is16Bits);
            using var decoded = Image.Load(Save(image, encoder));
            Assert.Equal(image.PixelFormat, decoded.PixelFormat);
            using var source = image.CloneAs<Rgba64>();
            using var actual = decoded.CloneAs<Rgba64>();
            var expected = GetPixels(source);
            var pixels = GetPixels(actual);
            for (var i = 0; i < pixels.Length; i++)
            {
                var pixel = new Rgba64(colors[i].R, colors[i].G, colors[i].B, expected[i].A);
                if (pixels[i] != pixel)
                {
                    Assert.Fail($"{kind} {width}x{height}, 16 bits: {is16Bits}: the pixel {i} is {pixels[i]}, not {pixel}.");
                }
            }
        }
    }

    /// <summary>
    /// The bytes that the alpha channel adds to a file of 300x270 pixels at the default effort. The comments give what was
    /// measured, then what a tree of one leaf per group took.
    /// </summary>
    [Theory]
    [InlineData(AlphaKind.Opaque, 40)] // 13, 113
    [InlineData(AlphaKind.Transparent, 40)] // below 40, 73
    [InlineData(AlphaKind.Shadow, 6000)] // 5,620, 11,801
    [InlineData(AlphaKind.Gradient, 180)] // 123, 617
    [InlineData(AlphaKind.Binary, 300)] // 251, 736
    [InlineData(AlphaKind.Repeated, 2100)] // 1,840, 27,073
    [InlineData(AlphaKind.Noise, 48000)] // 46,412, 71,223
    public void TheAlphaChannelIsSmall(AlphaKind kind, int maxLength)
    {
        using var image = CreateWithAlpha(kind, 300, 270, is16Bits: false);
        using var colors = CreateWithAlpha(AlphaKind.Opaque, 300, 270, is16Bits: false);
        using var withoutAlpha = colors.CloneAs<Rgb24>();
        var encoder = new JpegXlEncoder { Compression = JpegXlCompression.Lossy };
        var length = Save(image, encoder).Length - Save(withoutAlpha, encoder).Length;
        Assert.True(length < maxLength, $"{kind}: the alpha channel takes {length} bytes.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(9)]
    public void TheBytesOfAnImageWithAlphaDoNotDependOnTheWorkers(int effort)
    {
        foreach (var kind in new[] { AlphaKind.Shadow, AlphaKind.Repeated, AlphaKind.Noise, AlphaKind.Transparent })
        {
            AssertSameBytesWithWorkers(effort, kind, 700, 520);
        }

        if (effort == 5)
        {
            // More samples than the encoder keeps between its two passes over the alpha channel
            AssertSameBytesWithWorkers(effort, AlphaKind.Shadow, 1100, 1000);
            AssertSameBytesWithWorkers(effort, AlphaKind.Repeated, 1100, 1000);
        }
    }

    private static void AssertSameBytesWithWorkers(int effort, AlphaKind kind, int width, int height)
    {
        var encoder = new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Effort = effort, Progressive = kind == AlphaKind.Repeated };
        using var sequential = CreateWithAlpha(kind, width, height, is16Bits: false, new ImageConfiguration { MaxDegreeOfParallelism = 1 });
        using var parallel = CreateWithAlpha(kind, width, height, is16Bits: false, new ImageConfiguration { MaxDegreeOfParallelism = 4 });
        var data = Save(sequential, encoder);
        Assert.True(data.AsSpan().SequenceEqual(Save(parallel, encoder)), $"{kind} {width}x{height}");
        using var decoded = Image.Load(data);
        Assert.True(Measure(sequential, decoded).AlphaIsExact, $"{kind} {width}x{height}");
    }

    /// <summary>
    /// The memory of the alpha channel is returned when an allocation fails or when the encoding is canceled, in any part of
    /// it: with a learned tree, with copies, and when the channel turns out to be noise.
    /// </summary>
    [Theory]
    [InlineData(AlphaKind.Repeated, 300, 270, 1)]
    [InlineData(AlphaKind.Repeated, 300, 270, 4)]
    [InlineData(AlphaKind.Shadow, 90, 70, 1)]
    [InlineData(AlphaKind.Noise, 300, 270, 1)]
    public async Task AFailedEncodingOfTheAlphaChannelReturnsItsMemory(AlphaKind kind, int width, int height, int workers)
    {
        var encoder = new JpegXlEncoder { Compression = JpegXlCompression.Lossy };
        using var audit = new PoolAudit();
        using var image = CreateWithAlpha(kind, width, height, is16Bits: false, new ImageConfiguration { MaxDegreeOfParallelism = workers });
        var live = audit.LiveBytes;
        audit.FailureInjector = _ => null;
        Save(image, encoder);
        var rentals = audit.Attempts;
        Assert.Equal(live, audit.LiveBytes);

        var step = Math.Max(1, rentals / 40);
        for (var rental = 1; rental <= rentals; rental += step)
        {
            // With several workers, the number of rentals varies a little: the last ones may not be reached
            var failing = rental;
            audit.FailureInjector = attempt => attempt == failing ? new InsufficientMemoryException() : null;
            try
            {
                Save(image, encoder);
            }
            catch (InsufficientMemoryException)
            {
            }

            Assert.Equal(live, audit.LiveBytes);

            using var cancellation = new CancellationTokenSource();
            audit.FailureInjector = attempt =>
            {
                if (attempt == failing)
                {
                    cancellation.Cancel();
                }

                return null;
            };
            try
            {
                using var stream = new MemoryStream();
                await image.SaveAsync(stream, encoder, cancellation.Token);
            }
            catch (OperationCanceledException)
            {
            }

            Assert.Equal(live, audit.LiveBytes);
        }
    }

    /// <summary>
    /// The shapes on plain backgrounds (letters, icons) are stored once, in a hidden frame that the frame refers to, whatever
    /// the format and the quality: the structure read by the harness, the closeness to the source, and the exact alpha channel.
    /// </summary>
    [Theory]
    [InlineData(PixelFormat.Gray8, 50, 5, false)]
    [InlineData(PixelFormat.Gray16, 90, 5, false)]
    [InlineData(PixelFormat.Rgb24, 20, 5, false)]
    [InlineData(PixelFormat.Rgb24, 50, 0, false)]
    [InlineData(PixelFormat.Rgb24, 75, 9, false)]
    [InlineData(PixelFormat.Rgb24, 97, 7, true)]
    [InlineData(PixelFormat.Rgba32, 75, 5, false)]
    [InlineData(PixelFormat.Bgra32, 75, 5, true)]
    [InlineData(PixelFormat.Rgba64, 75, 5, false)]
    public void RepeatedShapesAreStoredOnce(PixelFormat format, int quality, int effort, bool progressive)
    {
        using var source = CreateText(600, 420, seed: 1, translucent: true);
        using var image = ConvertTo(source, format);
        var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality, Effort = effort, Progressive = progressive });
        var reference = ReferenceJpegXl.Parse(data);
        Assert.HasCount(2, reference.Frames);
        var (atlas, frame) = (reference.Frames[0], reference.Frames[1]);
        Assert.Equal((2, true, false, 3), (atlas.Type, atlas.IsModular, atlas.IsLast, atlas.SaveAsReference));
        Assert.Equal((0, false, true, 2UL), (frame.Type, frame.IsModular, frame.IsLast, frame.Flags & 2));
        Assert.True(atlas.Width * atlas.Height < image.Width * image.Height / 8, $"The hidden frame has {atlas.Width}x{atlas.Height} pixels.");

        using var decoded = Image.Load(data);
        Assert.Equal((image.Size, 1), (decoded.Size, decoded.Frames.Count));
        var (psnr, alphaIsExact) = Measure(image, decoded);
        Assert.True(alphaIsExact);
        Assert.True(psnr >= (quality < 50 ? 30 : 34), $"PSNR {psnr:F2} dB.");
        Assert.Equal(1, Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }).FrameCount);
    }

    /// <summary>No shape is missing, misplaced or left behind: every block of the image is close to the source.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(50)]
    [InlineData(90)]
    public void EveryRepeatedShapeIsAtItsPlace(int quality)
    {
        // Several groups, several backgrounds
        using var source = CreateText(1100, 560, seed: 2, translucent: false);
        using var image = ConvertTo(source, PixelFormat.Rgba64);
        using var decoded = Image.Load<Rgba64>(Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality }));
        using var expected = ReduceByEight(image);
        using var actual = ReduceByEight(decoded);
        var a = GetPixels(expected);
        var b = GetPixels(actual);
        var worst = 0;
        for (var i = 0; i < a.Length; i++)
        {
            worst = Math.Max(worst, Math.Max(Math.Abs(a[i].R - b[i].R), Math.Max(Math.Abs(a[i].G - b[i].G), Math.Abs(a[i].B - b[i].B))));
        }

        Assert.True(worst <= 12 * 257, $"The mean of a block differs by {worst / 257.0:F1} of 255.");
    }

    [Fact]
    public void ImagesWithoutPlainBackgroundHaveNoPatches()
    {
        using var photo = CreatePhoto(300, 270, seed: 4);
        using var waves = CreateWaves();
        using var noise = CreateNoisyImage(300, 270, seed: 4);
        using var small = CreateText(40, 30, seed: 4, translucent: false);
        foreach (var image in new Image[] { photo, waves, noise, small })
        {
            var frame = Assert.Single(ReferenceJpegXl.Parse(Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy })).Frames!);
            Assert.Equal(0UL, frame.Flags & 2);
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(9)]
    public void TheBytesOfAnImageWithPatchesDoNotDependOnTheWorkers(int effort)
    {
        var encoder = new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Effort = effort };
        using var sequential = CreateText(700, 520, seed: 5, translucent: true, new ImageConfiguration { MaxDegreeOfParallelism = 1 });
        using var parallel = CreateText(700, 520, seed: 5, translucent: true, new ImageConfiguration { MaxDegreeOfParallelism = 4 });
        var data = Save(sequential, encoder);
        Assert.HasCount(2, ReferenceJpegXl.Parse(data).Frames!);
        Assert.Equal(data, Save(parallel, encoder));
    }

    /// <summary>The frames of an animation each have their hidden frame, which is not a frame of the image.</summary>
    [Fact]
    public void AnimationsKeepTheirFramesWithPatches()
    {
        using var image = CreateText(320, 240, seed: 6, translucent: false);
        using (var second = CreateText(320, 240, seed: 7, translucent: false))
        {
            image.AppendFrame(second.Frames[0]);
        }

        image.Frames[0].Metadata.Duration = new FrameDuration(1, 10);
        image.Frames[1].Metadata.Duration = new FrameDuration(1, 4);
        image.Animation = new AnimationMetadata { TotalPlays = 3 };
        var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90 });
        Assert.Equal([2, 0, 2, 0], ReferenceJpegXl.Parse(data).Frames!.Select(frame => frame.Type));
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(2, decoded.Frames.Count);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(image.Frames[i].Metadata.Duration, decoded.Frames[i].Metadata.Duration);
            using var expected = image.CloneFrame(i);
            using var actual = decoded.CloneFrame(i);
            var (psnr, alphaIsExact) = Measure(expected, actual);
            Assert.True(alphaIsExact && psnr >= 36, $"frame {i}: PSNR {psnr:F2} dB.");
        }
    }

    /// <summary>The reader and the decode at 1/8, which do not keep the whole frame, add the patches too.</summary>
    [Theory]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    public void PatchesAreAddedByTheRowsAndByTheEighthOfAnImage(PixelFormat format)
    {
        using var source = CreateText(1100, 900, seed: 8, translucent: false);
        using var image = ConvertTo(source, format);
        var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 75 });
        Assert.HasCount(2, ReferenceJpegXl.Parse(data).Frames);
        using var full = Image.Load(data);

        // A frame decoded as a whole: the output in floating point does not go through the rows
        using var whole = Image.Load<RgbaFloat>(data);
        using var wholeAsIntegers = whole.CloneAs<Rgba64>(new PixelConversionOptions { DiscardIncompatibleColorProfile = true, OutOfRangeSamples = OutOfRangeSampleHandling.Clip });
        Assert.True(Measure(wholeAsIntegers, full).Psnr >= 50);

        using var eighth = Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 8 });
        Assert.Equal(new Size(138, 113), eighth.Size);
        using var mean = ReduceByEight(full);
        var (psnr, _) = Measure(mean, eighth);
        Assert.True(psnr >= 30, $"PSNR {psnr:F2} dB against the mean of the blocks of the full decode.");
        Assert.True(eighth.Owner.Scope.GetDiagnostics().PeakLiveBytes * 2 < full.Owner.Scope.GetDiagnostics().PeakLiveBytes);
    }

    /// <summary>When the memory limit leaves no room for the patches, the frame is written without them.</summary>
    [Fact]
    public void AFrameWithoutMemoryForItsPatchesIsWrittenWithoutThem()
    {
        const int Width = 1200;
        const int Height = 900;
        using var unlimited = CreateText(Width, Height, seed: 9, translucent: false);
        var encoder = new JpegXlEncoder { Compression = JpegXlCompression.Lossy };
        Assert.HasCount(2, ReferenceJpegXl.Parse(Save(unlimited, encoder)).Frames!);

        var withoutPatches = 0;
        for (var bytesPerPixel = 5; bytesPerPixel <= 40; bytesPerPixel += 2)
        {
            using var image = CreateText(Width, Height, seed: 9, translucent: false, new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = (long)bytesPerPixel * Width * Height } });
            byte[] data;
            try
            {
                data = Save(image, encoder);
            }
            catch (ImageResourceLimitException)
            {
                continue;
            }

            withoutPatches += ReferenceJpegXl.Parse(data).Frames!.Count == 1 ? 1 : 0;
            using var decoded = Image.Load(data);
            var (psnr, _) = Measure(unlimited, decoded);
            Assert.True(psnr >= 28, $"{bytesPerPixel} bytes per pixel, {ReferenceJpegXl.Parse(data).Frames!.Count} frames: PSNR {psnr:F2} dB.");
        }

        Assert.True(withoutPatches > 0);
    }

    [Fact]
    public void AFailedEncodingOfPatchesReturnsItsMemory()
    {
        var encoder = new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Effort = 1 };
        using var audit = new PoolAudit();
        using var image = CreateText(300, 270, seed: 10, translucent: true, new ImageConfiguration { MaxDegreeOfParallelism = 1 });
        var live = audit.LiveBytes;
        audit.FailureInjector = _ => null;
        Assert.HasCount(2, ReferenceJpegXl.Parse(Save(image, encoder)).Frames!);
        var rentals = audit.Attempts;
        Assert.Equal(live, audit.LiveBytes);
        for (var rental = 1; rental <= rentals; rental += Math.Max(1, rentals / 100))
        {
            var failing = rental;
            audit.FailureInjector = attempt => attempt == failing ? new InsufficientMemoryException() : null;
            Assert.Throws<InsufficientMemoryException>(() => Save(image, encoder));
            Assert.Equal(live, audit.LiveBytes);
        }
    }

    /// <summary>
    /// What each tier of the effort adds is used, and pays, on an image of slow ramps, of bands that vary in one direction,
    /// of noise and of hard edges. The effort 3 gives each block its own quantization factor and chooses between the 8x8
    /// and the 16x16 transform: the file is closer to the source, for a size that stays the one of the quality (measured:
    /// 0.3 to 2.2 dB for 7 to 20 % of the file). The transforms that are not square (7) and the larger ones (8) each change
    /// the file again, for the same closeness and about the same size: on so small an image, what names the transforms in
    /// the block list costs about what their coefficients save (at quality 75, the effort 7 is 1 % larger than the effort 3).
    /// </summary>
    [Theory]
    [InlineData(50)]
    [InlineData(75)]
    [InlineData(90)]
    public void EachTierOfTheEffortChoosesOtherTransformsAndIsCloserToTheSource(int quality)
    {
        using var image = CreateWaves();
        var fixedTransform = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality, Effort = 2 });
        using var fixedDecoded = Image.Load(fixedTransform);
        var (fixedPsnr, _) = Measure(image, fixedDecoded);

        var chosen = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality, Effort = 3 });
        Assert.NotEqual(fixedTransform, chosen);
        using var chosenDecoded = Image.Load(chosen);
        var (chosenPsnr, _) = Measure(image, chosenDecoded);
        Assert.True(chosenPsnr >= fixedPsnr + 0.1, $"quality {quality}, effort 3: {chosenPsnr:F2} dB, {fixedPsnr:F2} dB with the 8x8 transform and one quantization factor.");
        Assert.True(chosen.Length <= fixedTransform.Length * 1.3, $"quality {quality}, effort 3: {chosen.Length} bytes, {fixedTransform.Length} bytes with the 8x8 transform and one quantization factor.");

        var previous = chosen;
        foreach (var effort in new[] { 7, 8 })
        {
            var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality, Effort = effort });
            Assert.NotEqual(previous, data);
            using var decoded = Image.Load(data);
            var (psnr, _) = Measure(image, decoded);
            Assert.True(psnr >= chosenPsnr - 0.1, $"quality {quality}, effort {effort}: {psnr:F2} dB, {chosenPsnr:F2} dB at the effort 3.");
            Assert.True(data.Length <= chosen.Length * 1.03, $"quality {quality}, effort {effort}: {data.Length} bytes, {chosen.Length} bytes at the effort 3.");
            previous = data;
        }
    }

    /// <summary>
    /// The decoder never smooths a lossy frame with the Gabor-like filter, and applies more iterations of the
    /// edge-preserving filter as the quantization gets coarser: none at the highest qualities, three at the lowest.
    /// </summary>
    [Theory]
    [InlineData(0, 3)]
    [InlineData(70, 3)]
    [InlineData(75, 2)]
    [InlineData(90, 1)]
    [InlineData(95, 0)]
    [InlineData(100, 0)]
    public void TheDecoderFiltersTheFramesOfTheQualitiesThatNeedIt(int quality, int expectedIterations)
    {
        using var image = CreatePhoto(96, 80, seed: 3);
        var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality });
        var frame = Assert.Single(ReferenceJpegXl.Parse(data).Frames);
        Assert.Equal((false, expectedIterations), (frame.IsGaborishEnabled, frame.EdgePreservingIterations));

        // A lossless frame is never filtered
        var lossless = Assert.Single(ReferenceJpegXl.Parse(Save(image, new JpegXlEncoder())).Frames);
        Assert.Equal((false, 0), (lossless.IsGaborishEnabled, lossless.EdgePreservingIterations));
    }

    /// <summary>
    /// The size of a file grows with the quality across the qualities where the filters of the decoder change: the number
    /// of iterations of the edge-preserving filter, its sharpness, and the weight of the adaptive quantization field.
    /// </summary>
    [Fact]
    public void TheQualityScaleIsMonotonicAroundTheFilterThresholds()
    {
        using var image = CreatePhoto(300, 270, seed: 9);
        var previousLength = 0;
        foreach (var quality in new[] { 70, 72, 74, 76, 82, 84, 86, 88, 90, 91, 93, 94, 95, 97 })
        {
            var length = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = quality }).Length;
            Assert.True(length > previousLength, $"quality {quality}: {length} bytes after {previousLength}.");
            previousLength = length;
        }
    }

    /// <summary>
    /// The one-dimensional forward DCT, computed by halving, is the DCT of the format multiplied by the number of values:
    /// <c>X[0] = sum(x[n])</c> and <c>X[k] = sqrt(2) * sum(x[n] * cos(pi * k * (n + 1/2) / N))</c>, within float rounding.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void TheForwardDctIsTheDctOfTheFormat(int count)
    {
        var state = (uint)count * 2654435761u;
        var values = new float[count];
        for (var round = 0; round < 20; round++)
        {
            for (var i = 0; i < count; i++)
            {
                state = (state * 1664525u) + 1013904223u;
                values[i] = ((state >> 8) * (1f / (1 << 24))) - 0.5f;
            }

            var expected = new double[count];
            for (var k = 0; k < count; k++)
            {
                var sum = 0.0;
                for (var n = 0; n < count; n++)
                {
                    sum += values[n] * Math.Cos(Math.PI * k * (n + 0.5) / count);
                }

                expected[k] = k == 0 ? sum : Math.Sqrt(2) * sum;
            }

            var actual = values.ToArray();
            JpegXlForwardTransform.ForwardDct(actual, new float[count]);
            for (var k = 0; k < count; k++)
            {
                Assert.True(Math.Abs(actual[k] - expected[k]) <= 2e-6 * count, $"coefficient {k} of {count}: {actual[k]} instead of {expected[k]}.");
            }
        }
    }

    /// <summary>
    /// The forward transforms give the coefficients from which the transforms of the decoder give the samples back, for
    /// every transform the encoder chooses; the lowest frequencies of a transform of several blocks go through the LF
    /// samples of its blocks, as they do in a file.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    public void TheForwardTransformIsTheInverseOfTheTransformOfTheDecoder(int transform)
    {
        var blocksWide = JpegXlVarDctTables.BlocksWide[transform];
        var blocksHigh = JpegXlVarDctTables.BlocksHigh[transform];
        var width = blocksWide * 8;
        var height = blocksHigh * 8;
        var samples = new float[width * height];
        var state = (uint)(transform + 1) * 2654435761u;
        for (var i = 0; i < samples.Length; i++)
        {
            // A ramp, a wave of a few samples and noise: every frequency
            state = (state * 1664525u) + 1013904223u;
            samples[i] = (0.3f * (i % width) / width) + (0.2f * ((i / width) % 5)) + ((state >> 8) * (0.5f / (1 << 24)));
        }

        var coefficients = new float[samples.Length];
        JpegXlForwardTransform.ForwardDct(samples, width, height, width, coefficients, new float[samples.Length]);

        // The LF sample of each block, then the lowest frequencies again from these samples, as the decoder computes them
        var lowFrequency = new float[blocksWide * blocksHigh];
        JpegXlForwardTransform.GetLowFrequencies(coefficients, blocksHigh, blocksWide, lowFrequency);
        var stride = Math.Max(blocksWide, blocksHigh) * 8;
        var original = (float[])coefficients.Clone();
        for (var v = 0; v < Math.Min(blocksWide, blocksHigh); v++)
        {
            Array.Clear(coefficients, v * stride, Math.Max(blocksWide, blocksHigh));
        }

        var scratch = new float[JpegXlInverseTransform.ScratchLength];
        JpegXlInverseTransform.SetLowestFrequencies(lowFrequency, blocksWide, blocksHigh, blocksWide, coefficients, scratch);
        for (var i = 0; i < coefficients.Length; i++)
        {
            Assert.True(Math.Abs(coefficients[i] - original[i]) < 2e-5f, $"coefficient {i}: {coefficients[i]} after the LF samples, {original[i]} before.");
        }

        var decoded = new float[samples.Length];
        JpegXlInverseTransform.Apply(transform, coefficients, decoded, width, scratch);
        for (var i = 0; i < samples.Length; i++)
        {
            Assert.True(Math.Abs(decoded[i] - samples[i]) < 1e-4f, $"sample {i}: {decoded[i]} instead of {samples[i]}.");
        }
    }

    /// <summary>
    /// The quantization field is finer where the image is flat than where it is textured, and a block counts as flat as
    /// soon as it is next to a flat area: an error would be seen there. A flat area has one value.
    /// </summary>
    [Theory]
    [InlineData(0.5f)]
    [InlineData(1f)]
    [InlineData(4f)]
    public void TheQuantizationFieldIsFinerWhereTheImageIsFlat(float distance)
    {
        const int BlocksWide = 16;
        const int BlocksHigh = 8;
        const int Margin = JpegXlAdaptiveQuantization.Margin;
        const int Stride = (BlocksWide * 8) + (2 * Margin);

        // The left half is flat and the right half is noise; outside the frame, its nearest sample
        var planeX = new float[Stride * ((BlocksHigh * 8) + (2 * Margin))];
        var planeY = new float[planeX.Length];
        for (var y = 0; y < (BlocksHigh * 8) + (2 * Margin); y++)
        {
            for (var x = 0; x < Stride; x++)
            {
                var frameX = Math.Clamp(x - Margin, 0, (BlocksWide * 8) - 1);
                var frameY = Math.Clamp(y - Margin, 0, (BlocksHigh * 8) - 1);
                var noise = (((uint)((frameX * 73856093) ^ (frameY * 19349663)) * 2654435761u) >> 8) * (1f / (1 << 24));
                planeY[(y * Stride) + x] = frameX < BlocksWide * 4 ? 0.5f : 0.4f + (0.2f * noise);
            }
        }

        var field = new float[BlocksWide * BlocksHigh];
        var scratch = new float[JpegXlAdaptiveQuantization.GetScratchLength(BlocksWide, BlocksHigh)];
        JpegXlAdaptiveQuantization.ComputeField(planeX, planeY, planeY, Stride, 0, 0, BlocksWide, BlocksHigh, BlocksWide, BlocksHigh, distance, scale: 1f, scratch, field, BlocksWide);
        for (var y = 0; y < BlocksHigh; y++)
        {
            var row = field.AsSpan(y * BlocksWide, BlocksWide);
            // The last flat block has samples whose neighbors are in the texture
            for (var x = 1; x < (BlocksWide / 2) - 1; x++)
            {
                Assert.Equal(row[0], row[x]);
            }

            for (var x = (BlocksWide / 2) + 1; x < BlocksWide; x++)
            {
                Assert.True(row[x] < row[0] * 0.8f, $"distance {distance}, block ({x}, {y}): {row[x]} in the texture, {row[0]} in the flat area.");
                Assert.True(row[x] > 0, $"distance {distance}, block ({x}, {y}): {row[x]}.");
            }

            // The block of texture that touches the flat area is finer than the ones inside the texture
            Assert.True(row[BlocksWide / 2] > row[(BlocksWide / 2) + 2], $"distance {distance}, row {y}: {row[BlocksWide / 2]} at the edge of the texture, {row[(BlocksWide / 2) + 2]} inside.");
        }

        // A rectangle of a frame has the values that the frame has there: the field of a frame is computed group by group
        var part = new float[4 * 3];
        var partStride = (4 * 8) + (2 * Margin);
        var partY = new float[partStride * ((3 * 8) + (2 * Margin))];
        for (var y = 0; y < (3 * 8) + (2 * Margin); y++)
        {
            planeY.AsSpan(((y + (2 * 8)) * Stride) + (6 * 8), partStride).CopyTo(partY.AsSpan(y * partStride));
        }

        JpegXlAdaptiveQuantization.ComputeField(new float[partY.Length], partY, partY, partStride, 6, 2, 4, 3, BlocksWide, BlocksHigh, distance, scale: 1f, scratch, part, 4);
        for (var y = 0; y < 3; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                Assert.Equal(field[((y + 2) * BlocksWide) + x + 6], part[(y * 4) + x]);
            }
        }
    }

    /// <summary>
    /// The cube root of the conversion to XYB is within 3e-7 relative of <see cref="MathF.Cbrt"/>, and a vector of values
    /// has the roots of the values one by one, whatever the vector width.
    /// </summary>
    [Fact]
    public void TheCubeRootOfTheConversionToXybIsTheCubeRoot()
    {
        var values = new List<float> { 0, float.Epsilon, 1e-31f, 7.888609e-31f, 1e-20f, 1e-10f, 0.0037930732f, 0.5f, 1, 2, 64, 1000, 1e10f, float.MaxValue };
        for (var i = 0; i < 4096; i++)
        {
            values.Add(MathF.Pow(2, (i / 128f) - 24));
        }

        foreach (var value in values)
        {
            var root = JpegXlForwardColor.CubeRoot(value);
            if (value < 7.888609e-31f)
            {
                Assert.Equal(0f, root);
                continue;
            }

            var expected = MathF.Cbrt(value);
            Assert.True(MathF.Abs(root - expected) <= 3e-7f * expected, $"{value}: {root}, {expected}");
        }

        var lanes = new float[System.Numerics.Vector<float>.Count];
        for (var start = 0; start + lanes.Length <= values.Count; start += lanes.Length)
        {
            values.CopyTo(start, lanes, 0, lanes.Length);
            var roots = JpegXlForwardColor.CubeRoot(new System.Numerics.Vector<float>(lanes));
            for (var lane = 0; lane < lanes.Length; lane++)
            {
                Assert.Equal(JpegXlForwardColor.CubeRoot(lanes[lane]), roots[lane]);
            }
        }
    }

    /// <summary>
    /// The scale of the quantization of a frame gives the median of its field, less its median absolute deviation, the
    /// factor 5, and a transform of several blocks has one factor: of the largest value of its blocks at a low distance, of
    /// their mean at a high one.
    /// </summary>
    [Fact]
    public void TheScaleOfTheFrameAndTheFactorOfATransformFollowTheField()
    {
        // The median is 3 and the median of the distances to it (0, 1, 1, 2, 2) is 1: (3 - 1) / 5 in units of 1/65536
        ReadOnlySpan<float> field = [5, 1, 4, 2, 3];
        var scratch = new float[field.Length];
        var scale = JpegXlAdaptiveQuantization.GetGlobalScale(field, scratch, maximum: int.MaxValue);
        Assert.Equal(26214, scale);
        Assert.Equal(5, JpegXlAdaptiveQuantization.GetQuantFactor(2, 65536f / scale));
        Assert.Equal(13, JpegXlAdaptiveQuantization.GetQuantFactor(5, 65536f / scale));
        Assert.Equal(1000, JpegXlAdaptiveQuantization.GetGlobalScale(field, scratch, maximum: 1000));
        Assert.Equal(1 << 15, JpegXlAdaptiveQuantization.GetGlobalScale([100, 100, 100], scratch, maximum: int.MaxValue));
        Assert.Equal(1, JpegXlAdaptiveQuantization.GetGlobalScale([0, 0, 0], scratch, maximum: int.MaxValue));

        // A factor is from 1 to 256
        Assert.Equal(1, JpegXlAdaptiveQuantization.GetQuantFactor(0, 65536f / scale));
        Assert.Equal(JpegXlAdaptiveQuantization.MaxQuantFactor, JpegXlAdaptiveQuantization.GetQuantFactor(1000, 65536f / scale));

        // Four blocks: the largest value below the distance 1.54, the mean from the distance 3.32 on, between the two in between
        ReadOnlySpan<float> square = [1, 2, 3, 6];
        Assert.Equal(6f, JpegXlAdaptiveQuantization.GetTransformValue(square, 2, 2, 2, distance: 1f));
        Assert.Equal(3f, JpegXlAdaptiveQuantization.GetTransformValue(square, 2, 2, 2, distance: 4f));
        Assert.InRange(JpegXlAdaptiveQuantization.GetTransformValue(square, 2, 2, 2, distance: 2.4f), 4.4f, 4.7f);

        // Two blocks: the largest value at every distance; one block: its value
        Assert.Equal(6f, JpegXlAdaptiveQuantization.GetTransformValue([1, 6], 2, 2, 1, distance: 10f));
        Assert.Equal(6f, JpegXlAdaptiveQuantization.GetTransformValue([1, 6], 1, 1, 2, distance: 10f));
        Assert.Equal(2f, JpegXlAdaptiveQuantization.GetTransformValue(square[1..], 2, 1, 1, distance: 10f));
    }

    [Theory]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Gray16)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgba64)]
    public void ProgressiveLosslessOutputRoundTripsExactly(PixelFormat format)
    {
        // An image that is not squeezed, one that is squeezed in one direction, one group, several groups, and sides of one sample
        foreach (var (width, height) in new[] { (8, 8), (5, 23), (1, 1), (70, 1), (1, 70), (256, 256), (300, 270), (520, 31), (257, 2), (1, 512), (2100, 70) })
        {
            using var source = CreateNoisyImage(width, height, seed: width + (int)format);
            using var image = ConvertTo(source, format);
            foreach (var effort in new[] { 1, 5 })
            {
                var data = Save(image, new JpegXlEncoder { Progressive = true, Effort = effort });
                var context = $"{format} {width}x{height} effort {effort}";
                var reference = ReferenceJpegXl.Parse(data);
                Assert.False(reference.IsXybEncoded, context);
                var frame = Assert.Single(reference.Frames!);
                Assert.Equal((0, true, 3, true), (frame.Type, frame.IsModular, frame.PassCount, frame.IsLast));

                var storedFormat = format == PixelFormat.Bgra32 ? PixelFormat.Rgba32 : format;
                using var decoded = Image.Load(data);
                Assert.Equal(storedFormat, decoded.PixelFormat);
                using var expected = image.CloneAs<Rgba64>();
                using var actual = decoded.CloneAs<Rgba64>();
                Assert.True(GetPixels(expected).AsSpan().SequenceEqual(GetPixels(actual)), $"{context}: the decoded samples differ.");
            }
        }
    }

    /// <summary>
    /// The channels computed group by group are those of the squeezes of the whole image: the residuals of each group, and
    /// the channels that the groups do not code.
    /// </summary>
    [Theory]
    [InlineData(2049, 1025, 3)]
    [InlineData(2700, 1130, 4)]
    [InlineData(1300, 4100, 3)]
    [InlineData(2561, 2817, 1)]
    [InlineData(5000, 70, 3)]
    [InlineData(65, 5003, 4)]
    public void TheSqueezesOfAGroupAreThoseOfTheImage(int width, int height, int channelCount)
    {
        const int GroupDimension = 256;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheSqueezesOfAGroupAreThoseOfTheImage));
        using (var expected = CreateChannels(new Rectangle(0, 0, width, height)))
        using (var squeeze = JpegXlWindowedSqueeze.TryCreate(width, height, channelCount, bitDepth: 8, GroupDimension, scope))
        {
            JpegXlModularTransform.ApplyDefaultSqueeze(expected, scope);
            Assert.NotNull(squeeze);

            // The steps that follow add their channels before the residuals of the groups
            var added = expected.Channels.Count - squeeze.Image.Channels.Count;
            var residualCount = 0L;
            for (var y = 0; y < height; y += GroupDimension)
            {
                for (var x = 0; x < width; x += GroupDimension)
                {
                    var bounds = squeeze.GetWindow(x, y);
                    using var window = CreateChannels(bounds);
                    squeeze.SqueezeGroup(window, x, y, scope);
                    for (var i = squeeze.FirstResidual; i < window.Channels.Count; i++)
                    {
                        var full = expected.Channels[i + added];
                        if (!JpegXlFrameDecoder.TryGetGroupRectangle(full, x, y, GroupDimension, 0, 2, out var channelX, out var channelY, out var channelWidth, out var channelHeight))
                            continue;

                        for (var row = 0; row < channelHeight; row++)
                        {
                            var actual = window.Channels[i].GetRow(channelY + row - (bounds.Y >> full.VerticalShift)).Slice(channelX - (bounds.X >> full.HorizontalShift), channelWidth);
                            Assert.True(actual.SequenceEqual(full.GetRow(channelY + row).Slice(channelX, channelWidth)), $"group ({x}, {y}), channel {i}, row {row}");
                        }

                        residualCount += (long)channelWidth * channelHeight;
                    }
                }
            }

            squeeze.Complete(scope);
            Assert.HasCount(expected.Channels.Count, squeeze.Image.Channels);
            for (var i = 0; i < expected.Channels.Count; i++)
            {
                var (actual, full) = (squeeze.Image.Channels[i], expected.Channels[i]);
                Assert.Equal((full.Width, full.Height, full.HorizontalShift, full.VerticalShift), (actual.Width, actual.Height, actual.HorizontalShift, actual.VerticalShift));
                if (actual.Samples.IsEmpty)
                    continue;

                Assert.True(actual.Samples.SequenceEqual(full.Samples), $"channel {i}");
                residualCount += full.Samples.Length;
            }

            Assert.Equal((long)width * height * channelCount, residualCount);
        }

        Assert.Equal(0, scope.LiveBytes);

        // The global section of a small image codes channels of the groups, and one direction of a narrow image is not squeezed
        Assert.Null(JpegXlWindowedSqueeze.TryCreate(1024, 1024, channelCount, bitDepth: 8, GroupDimension, scope));
        Assert.Null(JpegXlWindowedSqueeze.TryCreate(20_000, 8, channelCount, bitDepth: 8, GroupDimension, scope));

        JpegXlModularImage CreateChannels(Rectangle bounds)
        {
            var image = new JpegXlModularImage(8);
            for (var c = 0; c < channelCount; c++)
            {
                image.AddChannel(bounds.Width, bounds.Height, 0, 0);
                image.Channels[c].Allocate(scope);
                for (var y = 0; y < bounds.Height; y++)
                {
                    var row = image.Channels[c].GetRow(y);
                    for (var x = 0; x < row.Length; x++)
                    {
                        row[x] = unchecked((int)((uint)(((bounds.X + x) * 7919) ^ ((bounds.Y + y) * 104_729) ^ c) * 2_654_435_761) >> 24);
                    }
                }
            }

            return image;
        }
    }

    [Theory]
    [InlineData(1, 40)]
    [InlineData(67, 4000)]
    [InlineData(4032, 4096)]
    public void QuantizedCoefficientsAreKeptExactly(int position, int count)
    {
        const int Stride = 4096;
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(QuantizedCoefficientsAreKeptExactly));
        using (var coefficients = new JpegXlQuantizedCoefficients(3 * Stride, groupCount: 3, scope))
        {
            // The values of the first and of the last group fit 16 bits; one of the second group does not
            var groups = new int[3][];
            foreach (var (group, value) in new[] { (0, short.MinValue), (1, short.MaxValue + 1), (2, short.MaxValue) })
            {
                var values = groups[group] = new int[3 * Stride];
                for (var i = 0; i < values.Length; i += 5)
                {
                    values[i] = (i % 401) - 200;
                }

                values[(group * Stride) + position] = value;
                coefficients.SetGroup(group, group * Stride, values, Stride, count);
            }

            var buffer = new int[8];
            foreach (var group in new[] { 2, 0, 1 })
            {
                for (var channel = 0; channel < 3; channel++)
                {
                    for (var offset = 0; offset + buffer.Length <= count; offset += buffer.Length)
                    {
                        var expected = groups[group].AsSpan((channel * Stride) + offset, buffer.Length);
                        var actual = coefficients.Get(channel, group, group * Stride, offset, buffer);
                        Assert.True(actual.IsEmpty ? !expected.ContainsAnyExcept(0) : actual.SequenceEqual(expected), $"group {group}, channel {channel}, offset {offset}");
                    }
                }
            }
        }

        Assert.Equal(0, scope.LiveBytes);
    }

    /// <summary>The working memory of a frame is well below the 12 bytes per pixel of its samples as 32-bit integers.</summary>
    [Fact]
    public void LargeFramesAreCompressedInBoundedMemory()
    {
        const int Side = 2400;
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 9L * Side * Side } };
        var pixels = new Rgb24[Side * Side];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Rgb24((byte)(i / 10), (byte)((i % Side) / 10), (byte)(i / Side / 10));
        }

        using var image = Image.ImportPixelData<Rgb24>(pixels, Side, Side, configuration: configuration);
        foreach (var encoder in new[] { new JpegXlEncoder { Compression = JpegXlCompression.Lossy }, new JpegXlEncoder { Progressive = true, Effort = 1 } })
        {
            using var decoded = Image.Load<Rgb24>(Save(image, encoder));
            Assert.Equal((Side, Side), (decoded.Width, decoded.Height));
        }

        foreach (var subsampling in new[] { JpegChromaSubsampling.Ratio420, JpegChromaSubsampling.Ratio444 })
        {
            var jpeg = Save(image, new JpegEncoder { ChromaSubsampling = subsampling });
            using var recompressed = new MemoryStream();
            JpegXlTranscoder.RecompressJpeg(jpeg, recompressed, new JpegXlTranscodeOptions { Configuration = configuration });
            using var rebuilt = new MemoryStream();
            JpegXlTranscoder.ReconstructJpeg(recompressed.ToArray(), rebuilt);
            Assert.Equal(jpeg, rebuilt.ToArray());
        }
    }

    [Fact]
    public void LossyAnimationsKeepTheirFramesAndTheirTiming()
    {
        using var image = CreatePhoto(40, 30, seed: 1);
        using (var second = CreatePhoto(40, 30, seed: 2))
        {
            image.AppendFrame(second.Frames[0]);
        }

        image.Frames[0].Metadata.Duration = new FrameDuration(1, 10);
        image.Frames[1].Metadata.Duration = new FrameDuration(1, 4);
        image.Animation = new AnimationMetadata { TotalPlays = 3 };
        var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90 });
        using var decoded = Image.Load<Rgba32>(data);
        Assert.Equal(2, decoded.Frames.Count);
        Assert.Equal(3, decoded.Animation?.TotalPlays);
        Assert.Equal((new FrameDuration(1, 10), new FrameDuration(1, 4)), (decoded.Frames[0].Metadata.Duration, decoded.Frames[1].Metadata.Duration));
        for (var i = 0; i < 2; i++)
        {
            using var expected = image.CloneFrame(i);
            using var actual = decoded.CloneFrame(i);
            var (psnr, alphaIsExact) = Measure(expected, actual);
            Assert.True(alphaIsExact && psnr >= 36, $"frame {i}: PSNR {psnr:F2} dB.");
        }
    }

    [Fact]
    public void AnSrgbProfileIsStoredWithLossyOutputAndAnotherProfileIsRefused()
    {
        using var image = CreatePhoto(16, 16, seed: 3);
        image.Metadata.IccProfile = IccProfile.Srgb;
        using (var decoded = Image.Load(Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy })))
        {
            Assert.Equal(IccProfile.Srgb.Data.ToArray(), decoded.Metadata.IccProfile?.Data.ToArray());
        }

        // A decoder converts XYB samples to the color space of the image, which it does not know for another profile
        image.Metadata.IccProfile = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
        using var stream = new MemoryStream();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new JpegXlEncoder { Compression = JpegXlCompression.Lossy }));
        Assert.Equal(ImageFormat.JpegXl, exception.Format);
        Assert.Equal(0, stream.Length);

        // The lossless coding stores the samples as they are, with their profile
        using var lossless = Image.Load(Save(image, new JpegXlEncoder()));
        Assert.Equal(image.Metadata.IccProfile.Data.ToArray(), lossless.Metadata.IccProfile?.Data.ToArray());
    }

    [Theory]
    [InlineData(9, 16)]
    [InlineData(9, 18)]
    public void LossyOutputRefusesTheTransferFunctionsItDoesNotImplement(byte primaries, byte transfer)
    {
        using var image = CreatePhoto(16, 16, seed: 3);
        image.Metadata.Cicp = new CicpColorDescription(primaries, transfer, 0, fullRange: true);
        using var stream = new MemoryStream();
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Save(stream, new JpegXlEncoder { Compression = JpegXlCompression.Lossy }));
        Assert.Equal(0, stream.Length);
    }

    [Theory]
    [InlineData(1, 13)]
    [InlineData(1, 8)]
    [InlineData(12, 13)]
    [InlineData(9, 1)]
    [InlineData(11, 17)]
    public void LossyOutputKeepsTheEnumeratedColorEncoding(byte primaries, byte transfer)
    {
        using var image = CreatePhoto(64, 48, seed: 9);
        var cicp = new CicpColorDescription(primaries, transfer, 0, fullRange: true);
        if (primaries != 1 || transfer != 13)
        {
            image.Metadata.Cicp = cicp;
        }

        using var decoded = Image.Load(Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90 }));
        if (primaries == 1 && transfer == 8)
        {
            Assert.Equal(ColorTransferFunction.Linear, decoded.Metadata.TransferFunction);
        }
        else if (primaries != 1 || transfer != 13)
        {
            Assert.Equal((primaries, transfer), (decoded.Metadata.Cicp?.ColorPrimaries, decoded.Metadata.Cicp?.TransferCharacteristics));
        }

        // The samples are those of the color encoding: converting to XYB and back does not move them
        var (psnr, _) = Measure(image, decoded);
        Assert.True(psnr >= 34, $"primaries {primaries}, transfer {transfer}: PSNR {psnr:F2} dB.");
    }

    /// <summary>The white point that the primaries of a grayscale image name does not change its samples: they are neutral.</summary>
    [Theory]
    [InlineData(PixelFormat.Gray8, 1)]
    [InlineData(PixelFormat.Gray8, 8)]
    [InlineData(PixelFormat.Gray8, 13)]
    [InlineData(PixelFormat.Gray16, 17)]
    public void LossyGrayscaleOutputIsReadBackWithEveryWhitePoint(PixelFormat format, byte transfer)
    {
        using var photo = CreatePhoto(64, 48, seed: 9);
        using var image = ConvertTo(photo, format);
        var samples = new List<byte[]>();
        foreach (byte primaries in new byte[] { 12, 11 })
        {
            image.Metadata.Cicp = new CicpColorDescription(primaries, transfer, 0, fullRange: true);
            using var decoded = Image.Load(Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90 }));
            Assert.Equal(format, decoded.PixelFormat);
            var bytes = new byte[64 * 48 * PixelFormats.GetBytesPerPixel(format)];
            decoded.Frames[0].CopyPixelBytesTo(bytes);
            samples.Add(bytes);
        }

        Assert.Equal(samples[0], samples[1]);
    }

    [Theory]
    [InlineData(PixelFormat.Rgb24, false)]
    [InlineData(PixelFormat.Rgb24, true)]
    [InlineData(PixelFormat.Gray8, false)]
    [InlineData(PixelFormat.Gray16, true)]
    public void AnEighthOfALossyImageIsDecodedFromItsLfImage(PixelFormat format, bool progressive)
    {
        // Each pixel is the LF value of a block of 8x8 pixels: close to the mean of the pixels of the full decode
        foreach (var (width, height) in new[] { (8, 8), (13, 9), (1, 1), (300, 270), (520, 31) })
        {
            using var source = CreatePhoto(width, height, seed: width + (int)format);
            using var image = ConvertTo(source, format);
            var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90, Progressive = progressive });
            var context = $"{format} {width}x{height}{(progressive ? " progressive" : "")}";
            var reduced = new Size((width + 7) / 8, (height + 7) / 8);
            using var full = Image.Load(data);
            using var eighth = Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 8 });
            Assert.True(eighth.Size == reduced, $"{context}: {eighth.Size}");
            Assert.Equal(full.PixelFormat, eighth.PixelFormat);
            using var mean = ReduceByEight(full);
            var (psnr, _) = Measure(mean, eighth);
            Assert.True(psnr >= 30, $"{context}: PSNR {psnr:F2} dB against the mean of the blocks of the full decode.");

            // A target size takes 1/8 when it keeps that size, the full size otherwise
            using (var target = Image.Load(data, new ImageDecodeOptions { TargetSize = reduced }))
            {
                Assert.True(Measure(eighth, target).Psnr == double.PositiveInfinity, context);
            }

            using (var larger = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(reduced.Width + 1, reduced.Height) }))
            {
                Assert.Equal(full.Size, larger.Size);
            }
        }
    }

    [Fact]
    public void AnEighthOfALargeLossyImageNeedsAFractionOfTheMemoryOfAFullDecode()
    {
        using var source = CreatePhoto(1024, 768, seed: 3);
        using var image = ConvertTo(source, PixelFormat.Rgb24);
        var data = Save(image, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90 });
        using var full = Image.Load(data);
        using var eighth = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(100, 90) });
        Assert.Equal(new Size(128, 96), eighth.Size);
        var fullPeak = full.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        var eighthPeak = eighth.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        Assert.True(eighthPeak * 8 < fullPeak, $"Peak {eighthPeak} bytes at 1/8, {fullPeak} bytes for the full decode.");
    }

    [Fact]
    public void ImagesThatAreNotOneVarDctFrameAreDecodedAtFullSize()
    {
        // Lossless (Modular) images, images with alpha, animations and readers: a target size gives the full size, an exact
        // scale is rejected; scales other than 1/8 are rejected for every image
        using var source = CreatePhoto(40, 24, seed: 5);
        using var rgb = ConvertTo(source, PixelFormat.Rgb24);
        var lossy = Save(rgb, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90 });
        var lossless = Save(rgb, new JpegXlEncoder());
        var alpha = Save(source, new JpegXlEncoder { Compression = JpegXlCompression.Lossy, Quality = 90 });
        foreach (var (name, data) in new[] { ("lossless", lossless), ("alpha", alpha), ("animation", JpegXlTestFiles.LayeredAnimation) })
        {
            using (var full = Image.Load(data))
            using (var target = Image.Load(data, new ImageDecodeOptions { TargetSize = new Size(1, 1) }))
            {
                Assert.True(target.Size == full.Size, name);
            }

            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data, new ImageDecodeOptions { ScaleDenominator = 8 }));
            Assert.Equal(("Scaled decoding", ImageFormat.JpegXl), (exception.Feature, exception.Format));
        }

        foreach (var scale in (int[])[2, 4, 16])
        {
            Assert.Equal("Scaled decoding", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(lossy, new ImageDecodeOptions { ScaleDenominator = scale })).Feature);
        }

        Assert.Equal("Scaled decoding", Assert.Throws<UnsupportedImageFeatureException>(() => Image.OpenReader<Rgb24>(new MemoryStream(lossy), new ImageReaderOptions { ScaleDenominator = 8 })).Feature);
        using var reader = Image.OpenReader<Rgb24>(new MemoryStream(lossy), new ImageReaderOptions { TargetSize = new Size(1, 1) });
        Assert.Equal(new Size(40, 24), reader.Info.Size);
    }

    /// <summary>What the alpha channel of <see cref="CreateWithAlpha"/> holds.</summary>
    public enum AlphaKind
    {
        Opaque,
        Transparent,

        /// <summary>A disc with antialiased edges over its soft shadow, on a transparent background.</summary>
        Shadow,

        /// <summary>A ramp from transparent to opaque.</summary>
        Gradient,

        /// <summary>0 or the largest value only.</summary>
        Binary,

        /// <summary>The same small shape again and again.</summary>
        Repeated,

        /// <summary>A ramp and bars, with few values, and a second group of a single one, which is smaller without the tree of the frame.</summary>
        FlatGroup,

        /// <summary>Values that nothing predicts.</summary>
        Noise,
    }

    /// <summary>Creates an image of smooth colors, which are the same for every kind of alpha channel.</summary>
    private static Image CreateWithAlpha(AlphaKind kind, int width, int height, bool is16Bits, ImageConfiguration? configuration = null)
    {
        var pixels = new Rgba64[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var alpha = kind switch
                {
                    AlphaKind.Opaque => 1,
                    AlphaKind.Transparent => 0,
                    AlphaKind.Shadow => GetShadow(x - (width / 2), y - (height / 2), Math.Max(width, height) / 4.0),
                    AlphaKind.Gradient => (x + 1.0) / width,
                    AlphaKind.Binary => ((x - (width / 2)) * (x - (width / 2))) + ((y - (height / 2)) * (y - (height / 2))) < width * height / 9 ? 1 : 0,
                    AlphaKind.Repeated => GetShadow((x % 40) - 20, (y % 40) - 20, 10),
                    AlphaKind.FlatGroup => y % 64 < 4 ? 0.1 : 0.5 - (Math.Clamp((x - 75) / 60.0, 0, 1) * 0.4),
                    _ => (((((uint)((x * 374761393) + (y * 668265263)) * 2654435761u) >> 7) * 2246822519u) >> 16) / 65535.0,
                };
                var value = is16Bits ? (ushort)(alpha * ushort.MaxValue) : (ushort)((int)(alpha * byte.MaxValue) * 257);
                pixels[(y * width) + x] = new Rgba64((ushort)((x * 65535) / width), (ushort)((y * 65535) / height), (ushort)(((x + y) * 128) & 0xFFFF), value);
            }
        }

        var image = Image.ImportPixelData<Rgba64>(pixels, width, height, configuration: configuration);
        if (is16Bits)
            return image;

        using (image)
        {
            return image.CloneAs<Rgba32>();
        }

        static double GetShadow(double x, double y, double radius)
        {
            var disc = Math.Clamp(radius - Math.Sqrt((x * x) + (y * y)), 0, 1);
            var distance = Math.Max(0, Math.Sqrt(((x - 3) * (x - 3)) + ((y - 4) * (y - 4))) - radius) / (radius / 4);
            var shadow = distance > 3 ? 0 : 0.5 * (1 - (distance / 3)) * (1 - (distance / 3));
            return disc + (shadow * (1 - disc));
        }
    }

    /// <summary>Gets the mean of the pixels of each block of 8x8 pixels (fewer on the right and bottom edges), at 16 bits.</summary>
    private static Image<Rgba64> ReduceByEight(Image image)
    {
        using var wide = image.CloneAs<Rgba64>();
        var pixels = GetPixels(wide);
        var width = (image.Width + 7) / 8;
        var height = (image.Height + 7) / 8;
        var result = new Rgba64[width * height];
        for (var by = 0; by < height; by++)
        {
            for (var bx = 0; bx < width; bx++)
            {
                long red = 0, green = 0, blue = 0, count = 0;
                for (var y = by * 8; y < Math.Min(image.Height, (by * 8) + 8); y++)
                {
                    for (var x = bx * 8; x < Math.Min(image.Width, (bx * 8) + 8); x++)
                    {
                        var pixel = pixels[(y * image.Width) + x];
                        red += pixel.R;
                        green += pixel.G;
                        blue += pixel.B;
                        count++;
                    }
                }

                result[(by * width) + bx] = new Rgba64((ushort)(red / count), (ushort)(green / count), (ushort)(blue / count), ushort.MaxValue);
            }
        }

        return Image.ImportPixelData<Rgba64>(result, width, height);
    }

    /// <summary>Measures the peak signal-to-noise ratio of the color samples, at 16 bits, and whether the alpha samples are equal.</summary>
    private static (double Psnr, bool AlphaIsExact) Measure(Image expected, Image actual)
    {
        using var first = expected.CloneAs<Rgba64>();
        using var second = actual.CloneAs<Rgba64>(new PixelConversionOptions { DiscardIncompatibleColorProfile = true });
        var a = GetPixels(first);
        var b = GetPixels(second);
        Assert.HasCount(a.Length, b);
        double squares = 0;
        var alphaIsExact = true;
        for (var i = 0; i < a.Length; i++)
        {
            double red = a[i].R - b[i].R;
            double green = a[i].G - b[i].G;
            double blue = a[i].B - b[i].B;
            squares += (red * red) + (green * green) + (blue * blue);
            alphaIsExact &= a[i].A == b[i].A;
        }

        var psnr = squares == 0 ? double.PositiveInfinity : 10 * Math.Log10(65535.0 * 65535.0 * a.Length * 3 / squares);
        return (psnr, alphaIsExact);
    }

    private static Rgba64[] GetPixels(Image<Rgba64> image)
    {
        var pixels = new Rgba64[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        return pixels;
    }

    private static Image ConvertTo(Image<Rgba32> source, PixelFormat format)
    {
        var flatten = new PixelConversionOptions { BackgroundColor = new Rgba64(65535, 65535, 65535, 65535) };
        return format switch
        {
            PixelFormat.Rgba32 => source.Clone(),
            PixelFormat.Bgra32 => source.CloneAs<Bgra32>(),
            PixelFormat.Rgba64 => source.CloneAs<Rgba64>(),
            PixelFormat.Rgb24 => source.CloneAs<Rgb24>(flatten),
            PixelFormat.Gray8 => source.CloneAs<Gray8>(flatten),
            PixelFormat.Gray16 => source.CloneAs<Gray16>(flatten),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    private static byte[] Save(Image image, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    /// <summary>Smooth colors with a soft texture, as a photograph has, and an alpha channel with opaque, translucent and transparent areas.</summary>
    /// <summary>
    /// Creates an image of slow ramps, of bands that vary in one direction only, of long diagonal waves, of noise and of a
    /// bar with hard edges: each suits another transform. Integer operations only.
    /// </summary>
    private static Image<Rgb24> CreateWaves()
    {
        const int Width = 320;
        const int Height = 320;
        var pixels = new Rgb24[Width * Height];
        Span<byte> values = stackalloc byte[3];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var value = 40 + (c * 30) + ((x * (3 - c)) / 4) + ((y * (c + 1)) / 5);
                    if (y < 96 && x >= 160)
                    {
                        value += Triangle(x, 32) * 2;
                    }

                    if (y is >= 96 and < 192 && x < 160)
                    {
                        value += Triangle(y, 24) * 2;
                    }

                    if (y >= 192 && x >= 192)
                    {
                        value += (int)((((ulong)((x * 7) + (y * 13) + (c * 5)) * 2654435761UL) >> 27) & 31);
                    }

                    if (y is >= 200 and < 216 && x is >= 32 and < 120)
                    {
                        value = 230 - (c * 40);
                    }

                    if (y < 192 && ((x / 64) + (y / 96)) % 2 == 0)
                    {
                        value += Triangle(x + y, 64) / 2;
                    }

                    values[c] = (byte)Math.Clamp(value, 0, 255);
                }

                pixels[(y * Width) + x] = new Rgb24(values[0], values[1], values[2]);
            }
        }

        return Image.ImportPixelData<Rgb24>(pixels, Width, Height);

        static int Triangle(int value, int period)
        {
            value %= 2 * period;
            return value < period ? value : (2 * period) - value;
        }
    }

    /// <summary>
    /// Creates lines of small antialiased shapes, as the letters of a text, in several colors, on a panel, on a colored
    /// header and on a white page. Integer operations only.
    /// </summary>
    private static Image<Rgba32> CreateText(int width, int height, int seed, bool translucent, ImageConfiguration? configuration = null)
    {
        const int GlyphCount = 24;
        const int GlyphWidth = 7;
        const int GlyphHeight = 10;
        var random = (uint)seed * 2654435761u;
        var glyphs = new byte[GlyphCount * GlyphWidth * GlyphHeight];
        for (var i = 0; i < glyphs.Length; i++)
        {
            glyphs[i] = (Next() % 5) switch { 0 or 1 => 255, 2 => 130, _ => 0 };
        }

        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var color = y < height / 5 ? new Rgba32(30, 70, 120, 255) : x < width / 4 ? new Rgba32(240, 242, 245, 255) : new Rgba32(255, 255, 255, 255);
                pixels[(y * width) + x] = translucent && y > height * 3 / 4 ? new Rgba32(color.R, color.G, color.B, 128) : color;
            }
        }

        for (var top = 4; top + GlyphHeight < height; top += 16)
        {
            for (var left = 3; left + GlyphWidth < width; left += GlyphWidth + 2)
            {
                var value = Next();
                if (value % 6 == 0)
                    continue;

                var glyph = (int)(value / 6 % GlyphCount) * GlyphWidth * GlyphHeight;
                var (red, green, blue) = top < height / 5 ? (255, 255, 255) : top % 5 == 0 ? (190, 30, 40) : (34, 34, 34);
                for (var y = 0; y < GlyphHeight; y++)
                {
                    for (var x = 0; x < GlyphWidth; x++)
                    {
                        var coverage = glyphs[glyph + (y * GlyphWidth) + x];
                        ref var pixel = ref pixels[((top + y) * width) + left + x];
                        pixel = new Rgba32(Mix(pixel.R, red, coverage), Mix(pixel.G, green, coverage), Mix(pixel.B, blue, coverage), pixel.A);
                    }
                }
            }
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height, configuration: configuration);

        static byte Mix(int background, int color, int coverage) => (byte)(((background * (255 - coverage)) + (color * coverage) + 127) / 255);

        uint Next()
        {
            random = (random * 1664525) + 1013904223;
            return random >> 12;
        }
    }

    private static Image<Rgba32> CreatePhoto(int width, int height, int seed)
    {
        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var red = 128 + (90 * Math.Sin((x + seed) / 23.0) * Math.Cos(y / 17.0));
                var green = 128 + (70 * Math.Sin((x + (2 * y)) / 31.0)) + (20 * Math.Sin(x / 3.0) * Math.Sin(y / 4.0));
                var blue = 128 + (100 * Math.Cos((y + seed) / 29.0));
                var alpha = (x / 16) % 3 == 0 ? 255 : (x / 16) % 3 == 1 ? (x * 7) + (y * 3) : 0;
                pixels[(y * width) + x] = new Rgba32((byte)Math.Clamp(red, 0, 255), (byte)Math.Clamp(green, 0, 255), (byte)Math.Clamp(blue, 0, 255), (byte)alpha);
            }
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height);
    }

    /// <summary>Flat areas, gradients and noise, with every alpha value.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static Image<Rgba32> CreateNoisyImage(int width, int height, int seed)
    {
        var random = new Random(seed);
        var pixels = new Rgba32[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = (((x / 5) + (y / 30)) % 3) switch
                {
                    0 => new Rgba32(30, 60, 90, 255),
                    1 => new Rgba32((byte)(x * 5), (byte)(y * 7), (byte)(x + y), (byte)(x * 3)),
                    _ => new Rgba32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)),
                };
            }
        }

        return Image.ImportPixelData<Rgba32>(pixels, width, height);
    }
}
