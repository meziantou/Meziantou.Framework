using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.TestHarness.Golden;
using Meziantou.Framework.Imaging.TestHarness.Streams;
using Meziantou.Framework.Imaging.Tests.Codecs;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// <see cref="JpegXlTranscoder"/>: a JPEG file recompressed as a JPEG XL file, and the JPEG file rebuilt from it. The
/// assertions are on bytes: a rebuilt file is the original file, never a file that decodes to similar pixels. The inputs
/// are the JPEG files of the corpus (written by libjpeg-turbo and FFmpeg), the files of the corpus that cjxl made from
/// some of them, and files the test JPEG writer builds with the scan scripts, restart intervals, Huffman tables and
/// segments an encoder may choose. djxl and jxl-oxide rebuild the files the library writes in the interop job.
/// </summary>
public sealed class JpegXlTranscoderTests
{
    public static TheoryData<string> JpegFixtures => [.. GoldenCorpus.Default.GetIds(format: "jpeg", kind: FixtureKinds.Valid)];

    public static TheoryData<string> InvalidJpegFixtures => [.. GoldenCorpus.Default.GetIds(format: "jpeg", kind: FixtureKinds.Invalid)];

    public static TheoryData<string> UnsupportedJpegFixtures => [.. GoldenCorpus.Default.GetIds(format: "jpeg", kind: FixtureKinds.Unsupported)];

    [Theory]
    [InlineData("jxl/jpeg-420", "jpeg/ffmpeg-mjpeg-420-37x23")]
    [InlineData("jxl/jpeg-422", "jpeg/baseline-422-odd-restart")]
    [InlineData("jxl/jpeg-444", "jpeg/baseline-444-detail")]
    [InlineData("jxl/jpeg-gray", "jpeg/progressive-gray-odd-refinement")]
    public void AFileWrittenByTheReferenceEncoderGivesBackItsJpegFile(string id, string sourceId)
    {
        var data = GoldenCorpus.Default.Get(id).ReadInput();
        var expected = GoldenCorpus.Default.Get(sourceId).ReadInput();
        Assert.True(JpegXlTranscoder.HasJpegReconstructionData(data));
        using var output = new MemoryStream();
        JpegXlTranscoder.ReconstructJpeg(data, output);
        Assert.Equal(expected, output.ToArray());
    }

    /// <summary>
    /// What a decoder reads and the encoders of the corpus do not write: bytes after the last block of a scan, a
    /// quantization table defined between two scans (before the scan of its component, again with the same values, or in
    /// the slot of another one), a table that repeats the one before it and that no component uses. A table that no
    /// component uses and that is not such a copy has no place in a JPEG XL file: the file is refused, and nothing is written.
    /// </summary>
    [Fact]
    public void FilesWithMovedAndRepeatedSegmentsAreRebuiltOrRefused()
    {
        var variants = JpegTestVariants.Create(GoldenCorpus.Default.Get("jpeg/baseline-420").ReadInput(), GoldenCorpus.Default.Get("jpeg/multiscan-chroma-interleaved").ReadInput());
        Assert.Contains(variants, variant => variant.IsRecompressed);
        Assert.Contains(variants, variant => !variant.IsRecompressed);
        foreach (var variant in variants)
        {
            // Every variant is a file the decoder reads: what is refused is refused as a file a JPEG XL file cannot hold
            using var loaded = Image.Load<Rgba32>(variant.File);
            using var output = new MemoryStream();
            if (!variant.IsRecompressed)
            {
                var exception = Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.RecompressJpeg(variant.File, output));
                Assert.Equal(ImageFormat.Jpeg, exception.Format);
                Assert.Equal(0, output.Length);
                continue;
            }

            AssertRoundTrips(variant.File, variant.Name);

            // The pixels of the JPEG XL file are the ones of the JPEG file, to the rounding of the two decoders
            JpegXlTranscoder.RecompressJpeg(variant.File, output);
            using var recompressed = Image.Load<Rgba32>(output.ToArray());
            Assert.True(GetMaxDifference(loaded, recompressed) <= 48, $"{variant.Name}: the pixels of the recompressed file differ by {GetMaxDifference(loaded, recompressed)}.");
        }
    }

    /// <summary>
    /// The JFIF segment, the Adobe segment and the identifiers of the components of a JPEG file may disagree on what its
    /// components are: the pixels of the JPEG XL file are the ones the library decodes from the JPEG file, and the file is
    /// rebuilt. libjpeg-turbo and cjxl decide the same colors, and cjxl recompresses every one of these files.
    /// </summary>
    [Theory]
    [InlineData("jpeg/baseline-444")]
    [InlineData("jpeg/baseline-420")]
    public void TheColorsOfARecompressedFileAreTheOnesOfTheJpegFile(string id)
    {
        foreach (var (name, file) in JpegTestVariants.CreateColorVariants(GoldenCorpus.Default.Get(id).ReadInput()))
        {
            using var output = new MemoryStream();
            var isRgb = Image.Identify(file).ColorModel == ImageColorModel.Rgb;
            Assert.Equal(name is "ids-1-2-3-no-jfif-adobe-0" or "ids-0-1-2-no-jfif-adobe-0" or "ids-82-71-66-no-jfif-adobe-0" or "ids-82-71-66-no-jfif-no-adobe", isRgb);
            if (isRgb && id == "jpeg/baseline-420")
            {
                Assert.Contains("subsampled", Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.RecompressJpeg(file, output)).Message, StringComparison.Ordinal);
                continue;
            }

            AssertRoundTrips(file, $"{id} {name}");
            JpegXlTranscoder.RecompressJpeg(file, output);
            using var expected = Image.Load<Rgba32>(file);
            using var actual = Image.Load<Rgba32>(output.ToArray());
            var difference = GetMaxDifference(expected, actual);
            Assert.True(difference <= (id == "jpeg/baseline-420" ? 48 : 4), $"{id} {name}: the pixels of the recompressed file differ by {difference}.");
        }
    }

    /// <summary>The file of the corpus whose reconstruction data follow the codestream gives back the JPEG file it was made from.</summary>
    [Fact]
    public void AFileWhoseReconstructionDataFollowTheCodestreamGivesBackItsJpegFile()
    {
        var data = GoldenCorpus.Default.Get("jxl/jpeg-420-reconstruction-after").ReadInput();
        var expected = GoldenCorpus.Default.Get("jpeg/ffmpeg-mjpeg-420-37x23").ReadInput();

        // The reconstruction data are the last box of the file: 124 bytes
        Assert.Equal(124u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(^124..)));
        Assert.Equal("jbrd"u8, data.AsSpan(^120..^116));
        Assert.True(JpegXlTranscoder.HasJpegReconstructionData(data));
        using var output = new MemoryStream();
        JpegXlTranscoder.ReconstructJpeg(data, output);
        Assert.Equal(expected, output.ToArray());
    }

    [Theory]
    [MemberData(nameof(JpegFixtures))]
    public void AJpegFileIsRecompressedAndRebuilt(string id)
    {
        var jpeg = GoldenCorpus.Default.Get(id).ReadInput();
        using var recompressed = new MemoryStream();

        // What a JPEG XL frame cannot hold is refused, never approximated: a sampling factor of 4, a file that changes its
        // restart interval between scans, arithmetic coding, samples of 12 bits and lossless frames, which have no coefficient
        if (id is "jpeg/baseline-411-odd" or "jpeg/progressive-411-separate-dc" or "jpeg/progressive-420-odd-restart-rows-deep"
            || id.Contains("arithmetic", StringComparison.Ordinal) || id.Contains("precision12", StringComparison.Ordinal) || id.Contains("lossless", StringComparison.Ordinal))
        {
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.RecompressJpeg(jpeg, recompressed));
            Assert.Equal(ImageFormat.Jpeg, exception.Format);
            Assert.Equal(0, recompressed.Length);
            return;
        }

        JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
        var data = recompressed.ToArray();
        Assert.True(JpegXlTranscoder.HasJpegReconstructionData(data));
        using var rebuilt = new MemoryStream();
        Assert.True(JpegXlTranscoder.TryReconstructJpeg(data, rebuilt));
        Assert.Equal(jpeg, rebuilt.ToArray());

        // The JPEG XL file is an image like any other: the same size, the same metadata, and the same picture. The two
        // formats do not reconstruct the samples in the same way (the chroma is not upsampled with the same filter, and
        // JPEG XL moves a quantized value towards zero), so the pixels are only required to be those of the same picture:
        // djxl decodes these files in the interop job, and the decoder of the library is compared with it there
        using var expected = Image.Load(jpeg);
        using var actual = Image.Load(data);
        Assert.Equal((expected.Width, expected.Height, expected.PixelFormat), (actual.Width, actual.Height, actual.PixelFormat));
        Assert.Equal(expected.Metadata.Orientation, actual.Metadata.Orientation);
        Assert.Equal(expected.Metadata.IccProfile?.Data.ToArray(), actual.Metadata.IccProfile?.Data.ToArray());
        Assert.Equal(expected.Metadata.XmpProfile?.Data.ToArray(), actual.Metadata.XmpProfile?.Data.ToArray());
        var discardProfile = new PixelConversionOptions { DiscardIncompatibleColorProfile = true };
        using var expectedPixels = expected.CloneAs<Rgba32>(discardProfile);
        using var actualPixels = actual.CloneAs<Rgba32>(discardProfile);
        var maxDifference = GetMaxDifference(expectedPixels, actualPixels);
        Assert.True(maxDifference <= 48, $"{id}: the pixels differ by {maxDifference}.");
    }

    [Theory]
    [MemberData(nameof(InvalidJpegFixtures))]
    [MemberData(nameof(UnsupportedJpegFixtures))]
    public void AJpegFileThatDoesNotLoadIsRefusedLikeALoad(string id)
    {
        var jpeg = GoldenCorpus.Default.Get(id).ReadInput();
        Exception? loadException = null;
        try
        {
            using var image = Image.Load(jpeg);
        }
        catch (ImageException exception)
        {
            loadException = exception;
        }

        // A file with four components loads once converted, and is not recompressed: the others fail in the same way
        using var output = new MemoryStream();
        var recompressException = Assert.ThrowsAny<ImageException>(() => JpegXlTranscoder.RecompressJpeg(jpeg, output));
        Assert.Equal(0, output.Length);
        if (loadException is not null)
        {
            // A lossless file is refused for what it is: the defects that only a decoding of its samples finds are not reached
            var refusedBeforeItsData = id is "invalid/jpeg/lossless-restart-interval-partial-line" or "invalid/jpeg/lossless-truncated-scan";
            Assert.Equal(refusedBeforeItsData ? typeof(UnsupportedImageFeatureException) : loadException.GetType(), recompressException.GetType());
        }
    }

    public static TheoryData<string, int, int, bool> SyntheticCases()
    {
        var data = new TheoryData<string, int, int, bool>();
        foreach (var (width, height) in new[] { (8, 8), (13, 9), (33, 17), (300, 270) })
        {
            foreach (var sampling in new[] { "gray", "444", "420", "422", "440", "all-1x2" })
            {
                data.Add(sampling, width, height, false);
                data.Add(sampling, width, height, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SyntheticCases))]
    public void EveryChoiceOfAnEncoderIsRebuilt(string sampling, int width, int height, bool progressive)
    {
        (int H, int V)[] factors = sampling switch
        {
            "gray" => [(1, 1)],
            "444" => [(1, 1), (1, 1), (1, 1)],
            "420" => [(2, 2), (1, 1), (1, 1)],
            "422" => [(2, 1), (1, 1), (1, 1)],
            "440" => [(1, 2), (1, 1), (1, 1)],
            _ => [(1, 2), (1, 2), (1, 2)],
        };
        var image = JpegTestImage.CreateRandom(width, height, factors, seed: width + height + factors.Length);
        var all = Enumerable.Range(0, factors.Length).ToArray();
        var comment = JpegTestImage.Segment(0xFE, "a comment"u8);
        var application = JpegTestImage.Segment(0xE5, [1, 2, 3, 0xFF, 0x00, 0xD9]);
        JpegTestEncodeOptions[] options = progressive
            ?
            [
                new JpegTestEncodeOptions { Progression = JpegTestProgressiveScan.ParseScript(GetScript(all, deep: false)) },
                new JpegTestEncodeOptions { Progression = JpegTestProgressiveScan.ParseScript(GetScript(all, deep: true)), RestartInterval = 3, Huffman = JpegTestHuffmanStyle.Skewed },

                // Runs of blocks that an encoder would join: the file says where they stop
                new JpegTestEncodeOptions { Progression = JpegTestProgressiveScan.ParseScript(GetScript(all, deep: true)), MaxEndOfBandRun = 1, SegmentsBeforeFrame = [comment] },
                new JpegTestEncodeOptions { Progression = JpegTestProgressiveScan.ParseScript(GetScript(all, deep: true)), MaxEndOfBandRun = 3, TablesBeforeEachScan = true, HuffmanSeed = 5 },

                // Runs of zeros before the end of a band, which an encoder would leave to the end of the band
                new JpegTestEncodeOptions { Progression = JpegTestProgressiveScan.ParseScript(GetScript(all, deep: true)), MaxEndOfBandRun = 2, ZeroRunsBeforeEndOfBlock = 2 },
            ]
            :
            [
                new JpegTestEncodeOptions(),
                new JpegTestEncodeOptions { Huffman = JpegTestHuffmanStyle.Skewed, RestartInterval = 1 },
                new JpegTestEncodeOptions { FrameMarker = 0xC1, RestartInterval = 3, HuffmanSeed = 7, SegmentsBeforeFrame = [application, comment], SegmentsAfterScans = [comment] },
                new JpegTestEncodeOptions { Scans = [.. all.Reverse().Select(index => new[] { index })], TablesBeforeEachScan = true, RestartInterval = 2 },

                // Runs of zeros before the end of a block, which an encoder would leave to the end of the block
                new JpegTestEncodeOptions { Scans = [.. all.Select(index => new[] { index })], ZeroRunsBeforeEndOfBlock = 3 },
            ];

        for (var i = 0; i < options.Length; i++)
        {
            var jpeg = image.Encode(options[i]);
            AssertRoundTrips(jpeg, $"{sampling} {width}x{height} options {i}");

            // Bytes after the end of the image, and fill bytes before a marker, are part of the file
            byte[] withTail = [.. jpeg, 1, 2, 0xFF, 0xD9, 3];
            AssertRoundTrips(withTail, $"{sampling} {width}x{height} options {i} with a tail");
            byte[] withFill = [.. jpeg[..^2], 0xFF, 0xFF, 0xFF, .. jpeg[^2..]];
            AssertRoundTrips(withFill, $"{sampling} {width}x{height} options {i} with fill bytes before the end of image");
        }

        static string GetScript(int[] components, bool deep)
        {
            // The DC coefficients of every component, then the AC coefficients of each: in one scan, or in two bands with
            // their last bit in a scan of its own
            var list = string.Join(',', components);
            var scans = new List<string> { deep ? $"{list}: 0 0 0 1" : $"{list}: 0 0 0 0" };
            foreach (var component in components)
            {
                if (deep)
                {
                    scans.Add($"{component}: 1 5 0 2");
                    scans.Add($"{component}: 6 63 0 1");
                    scans.Add($"{component}: 1 5 2 1");
                    scans.Add($"{component}: 1 63 1 0");
                }
                else
                {
                    scans.Add($"{component}: 1 63 0 0");
                }
            }

            if (deep)
            {
                scans.Add($"{list}: 0 0 1 0");
            }

            return string.Join("; ", scans);
        }
    }

    /// <summary>
    /// A file that lets decoders smooth its LF image, which cjxl 0.13 writes by default when the chroma is not subsampled
    /// and with <c>--jpeg_reconstruction_lfs=1</c> otherwise, is decoded (each subsampled channel is smoothed alone), and
    /// still gives back the JPEG file. The smoothing moves the pixels a little, except where no channel is wider and higher
    /// than two blocks: 16x16 pixels at 4:2:0 have two blocks of luma and one of chroma in each direction; 24x24 pixels
    /// smooth the luma only. The interop job compares the pixels with the reference decoders.
    /// </summary>
    [Theory]
    [InlineData(JpegChromaSubsampling.Ratio444, 64, 48, true)]
    [InlineData(JpegChromaSubsampling.Ratio422, 64, 48, true)]
    [InlineData(JpegChromaSubsampling.Ratio420, 64, 48, true)]
    [InlineData(JpegChromaSubsampling.Ratio420, 40, 33, true)]
    [InlineData(JpegChromaSubsampling.Ratio420, 24, 24, true)]
    [InlineData(JpegChromaSubsampling.Ratio420, 16, 16, false)]
    public void ASmoothedLfImageIsDecodedAndTheJpegFileRebuilt(JpegChromaSubsampling subsampling, int width, int height, bool changesPixels)
    {
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = ((y * width) + x) * 3;
                pixels[offset] = (byte)((x * x / 20) + y);
                pixels[offset + 1] = (byte)(128 + x - y);
                pixels[offset + 2] = (byte)Math.Min(255, x * y / 12);
            }
        }

        byte[] jpeg;
        using (var image = Image.ImportPixelBytes<Rgb24>(pixels, width, height))
        using (var output = new MemoryStream())
        {
            image.Save(output, new JpegEncoder { Quality = 20, ChromaSubsampling = subsampling });
            jpeg = output.ToArray();
        }

        var context = new ImageCodecContext(ImageConfiguration.Default, nameof(ASmoothedLfImageIsDecodedAndTheJpegFileRebuilt), TestContext.Current.CancellationToken);
        var smoothed = JpegXlJpegRecompressor.Recompress(jpeg, effort: 7, context, smoothLf: true);
        var plain = JpegXlJpegRecompressor.Recompress(jpeg, effort: 7, context);
        Assert.False(plain.AsSpan().SequenceEqual(smoothed));
        using (var rebuilt = new MemoryStream())
        {
            Assert.True(JpegXlTranscoder.TryReconstructJpeg(new MemoryStream(smoothed), rebuilt));
            Assert.True(jpeg.AsSpan().SequenceEqual(rebuilt.ToArray()));
        }

        using var smoothedImage = Image.Load<Rgb24>(smoothed);
        using var plainImage = Image.Load<Rgb24>(plain);
        var smoothedPixels = new byte[pixels.Length];
        var plainPixels = new byte[pixels.Length];
        smoothedImage.Frames[0].CopyPixelBytesTo(smoothedPixels);
        plainImage.Frames[0].CopyPixelBytesTo(plainPixels);
        var total = 0L;
        for (var i = 0; i < pixels.Length; i++)
        {
            total += Math.Abs(smoothedPixels[i] - plainPixels[i]);
        }

        var meanDifference = (double)total / pixels.Length;
        if (changesPixels)
        {
            Assert.True(meanDifference is > 0 and < 2, $"The smoothing moves the samples by {meanDifference:F3} on average.");
        }
        else
        {
            Assert.Equal(0L, total);
        }
    }

    /// <summary>
    /// The files of the JPEG encoder of the library, with the options that change their structure: the computed Huffman
    /// tables of a baseline file and restart intervals of one MCU, of a few MCUs and longer than the scan, in baseline and
    /// progressive files, gray or with subsampled chroma, of sizes with partial MCUs.
    /// </summary>
    [Theory]
    [InlineData(JpegEncodingProcess.Baseline)]
    [InlineData(JpegEncodingProcess.Progressive)]
    public void FilesOfTheJpegEncoderAreRebuilt(JpegEncodingProcess process)
    {
        foreach (var (width, height) in new[] { (1, 1), (37, 23), (130, 70) })
        {
            var pixels = new Rgb24[width * height];
            for (var i = 0; i < pixels.Length; i++)
            {
                var noise = (byte)(((uint)i * 2654435761u) >> 24);
                pixels[i] = new Rgb24((byte)(i % width * 255 / width), (byte)((i / width * 3) + (noise >> 3)), noise);
            }

            using var color = Image.ImportPixelData<Rgb24>(pixels, width, height);
            using var gray = color.CloneAs<Gray8>();
            foreach (var (image, subsampling) in new (Image Image, JpegChromaSubsampling Subsampling)[] { (color, JpegChromaSubsampling.Ratio420), (color, JpegChromaSubsampling.Ratio422), (color, JpegChromaSubsampling.Ratio444), (gray, JpegChromaSubsampling.Auto) })
            {
                foreach (var (optimize, restartInterval) in new[] { (false, 0), (true, 0), (false, 1), (true, 3), (false, 1000) })
                {
                    using var jpeg = new MemoryStream();
                    image.Save(jpeg, new JpegEncoder { Process = process, ChromaSubsampling = subsampling, OptimizeHuffmanTables = optimize, RestartInterval = restartInterval });
                    AssertRoundTrips(jpeg.ToArray(), string.Create(CultureInfo.InvariantCulture, $"{process} {width}x{height} {image.PixelFormat} {subsampling} optimized {optimize} interval {restartInterval}"));
                }
            }
        }
    }

    [Fact]
    public void TheEffortDoesNotChangeTheRebuiltFile()
    {
        var jpeg = GoldenCorpus.Default.Get("jpeg/baseline-420").ReadInput();
        foreach (var effort in new[] { 0, 3, 9 })
        {
            using var recompressed = new MemoryStream();
            JpegXlTranscoder.RecompressJpeg(jpeg, recompressed, new JpegXlTranscodeOptions { Effort = effort });
            using var rebuilt = new MemoryStream();
            JpegXlTranscoder.ReconstructJpeg(recompressed.ToArray(), rebuilt);
            Assert.Equal(jpeg, rebuilt.ToArray());
        }

        Assert.Equal(5, JpegXlTranscodeOptions.Default.Effort);
        Assert.Same(ImageConfiguration.Default, JpegXlTranscodeOptions.Default.Configuration);
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegXlTranscodeOptions { Effort = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new JpegXlTranscodeOptions { Effort = 10 });
        Assert.Throws<ArgumentNullException>(() => new JpegXlTranscodeOptions { Configuration = null! });
    }

    /// <summary>
    /// The groups of a large JPEG file (600x300 pixels: six groups) are written by several workers when the configuration
    /// allows it: the JPEG XL file is the one of a single worker, and it still rebuilds the JPEG file.
    /// </summary>
    [Fact]
    public void FilesRecompressedByWorkersAreTheFilesOfOneWorker()
    {
        var pixels = new Rgb24[600 * 300];
        for (var i = 0; i < pixels.Length; i++)
        {
            var noise = (byte)(((uint)i * 2654435761u) >> 24);
            pixels[i] = new Rgb24((byte)(i % 600), (byte)((i / 600) + (noise >> 2)), noise);
        }

        using var image = Image.ImportPixelData<Rgb24>(pixels, 600, 300);
        using var jpegStream = new MemoryStream();
        image.Save(jpegStream, new JpegEncoder());
        var jpeg = jpegStream.ToArray();
        using var expected = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, expected);
        foreach (var workers in (int[])[2, 4, 16])
        {
            using var recompressed = new MemoryStream();
            JpegXlTranscoder.RecompressJpeg(jpeg, recompressed, new JpegXlTranscodeOptions { Configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers } });
            Assert.Equal(expected.ToArray(), recompressed.ToArray());
        }

        using var rebuilt = new MemoryStream();
        JpegXlTranscoder.ReconstructJpeg(expected.ToArray(), rebuilt);
        Assert.Equal(jpeg, rebuilt.ToArray());
    }

    [Fact]
    public void AFileWithoutReconstructionDataIsNotRebuilt()
    {
        // A JPEG XL file made from pixels: by the reference encoder, and by the encoder of the library
        using var image = new Image<Rgb24>(40, 24);
        using var encoded = new MemoryStream();
        image.Save(encoded, new JpegXlEncoder { Compression = JpegXlCompression.Lossy });
        foreach (var data in new[] { GoldenCorpus.Default.Get("jxl/lossy-rgb8").ReadInput(), GoldenCorpus.Default.Get("jxl/lossless-container").ReadInput(), encoded.ToArray() })
        {
            Assert.False(JpegXlTranscoder.HasJpegReconstructionData(data));
            using var output = new MemoryStream();
            Assert.False(JpegXlTranscoder.TryReconstructJpeg(data, output));
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.ReconstructJpeg(data, output));
            Assert.Equal(ImageFormat.JpegXl, exception.Format);
            Assert.Equal(0, output.Length);
        }
    }

    [Fact]
    public void AnInputOfAnotherFormatIsRefused()
    {
        var jpeg = GoldenCorpus.Default.Get("jpeg/baseline-420").ReadInput();
        var jpegXl = GoldenCorpus.Default.Get("jxl/jpeg-420").ReadInput();
        using var output = new MemoryStream();
        Assert.Equal(ImageFormat.JpegXl, Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.RecompressJpeg(jpegXl, output)).Format);
        Assert.Equal(ImageFormat.Jpeg, Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.ReconstructJpeg(jpeg, output)).Format);
        Assert.Equal(ImageFormat.Jpeg, Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.TryReconstructJpeg(jpeg, output)).Format);
        Assert.Equal(ImageFormat.Jpeg, Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.HasJpegReconstructionData(jpeg)).Format);
        Assert.Throws<UnknownImageFormatException>(() => JpegXlTranscoder.RecompressJpeg("not an image"u8, output));
        Assert.Throws<UnknownImageFormatException>(() => JpegXlTranscoder.ReconstructJpeg("not an image"u8, output));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task StreamsAndPathsGiveTheSameFiles()
    {
        var jpeg = GoldenCorpus.Default.Get("jpeg/progressive-420-partial-mcu").ReadInput();
        using var expected = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, expected);
        var jpegXl = expected.ToArray();

        // A stream that cannot seek and gives a few bytes at each read
        using (var input = CreateStream(jpeg, isAsynchronous: false))
        using (var output = new MemoryStream())
        {
            JpegXlTranscoder.RecompressJpeg(input, output);
            Assert.Equal(jpegXl, output.ToArray());
        }

        using (var input = CreateStream(jpeg, isAsynchronous: true))
        using (var output = new MemoryStream())
        {
            await JpegXlTranscoder.RecompressJpegAsync(input, output, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(jpegXl, output.ToArray());
        }

        using (var input = CreateStream(jpegXl, isAsynchronous: false))
        using (var output = new MemoryStream())
        {
            Assert.True(JpegXlTranscoder.HasJpegReconstructionData(new MemoryStream(jpegXl)));
            Assert.True(JpegXlTranscoder.TryReconstructJpeg(input, output));
            Assert.Equal(jpeg, output.ToArray());
        }

        using (var input = CreateStream(jpegXl, isAsynchronous: true))
        using (var output = new MemoryStream())
        {
            Assert.True(await JpegXlTranscoder.HasJpegReconstructionDataAsync(new MemoryStream(jpegXl), cancellationToken: TestContext.Current.CancellationToken));
            Assert.True(await JpegXlTranscoder.TryReconstructJpegAsync(input, output, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(jpeg, output.ToArray());
        }

        using (var input = new MemoryStream(jpegXl))
        using (var output = new MemoryStream())
        {
            await JpegXlTranscoder.ReconstructJpegAsync(input, output, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(jpeg, output.ToArray());
        }

        // Paths: the destination is created, then replaced
        var directory = Directory.CreateTempSubdirectory("mfi-jxl-transcoder-");
        try
        {
            var jpegPath = Path.Combine(directory.FullName, "source.jpg");
            var jpegXlPath = Path.Combine(directory.FullName, "recompressed.jxl");
            var rebuiltPath = Path.Combine(directory.FullName, "rebuilt.jpg");
            await File.WriteAllBytesAsync(jpegPath, jpeg, TestContext.Current.CancellationToken);
            JpegXlTranscoder.RecompressJpeg(jpegPath, jpegXlPath);
            Assert.Equal(jpegXl, await File.ReadAllBytesAsync(jpegXlPath, TestContext.Current.CancellationToken));
            await JpegXlTranscoder.RecompressJpegAsync(jpegPath, jpegXlPath, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(jpegXl, await File.ReadAllBytesAsync(jpegXlPath, TestContext.Current.CancellationToken));
            Assert.True(JpegXlTranscoder.HasJpegReconstructionData(jpegXlPath));
            Assert.True(JpegXlTranscoder.TryReconstructJpeg(jpegXlPath, rebuiltPath));
            Assert.Equal(jpeg, await File.ReadAllBytesAsync(rebuiltPath, TestContext.Current.CancellationToken));
            JpegXlTranscoder.ReconstructJpeg(jpegXlPath, rebuiltPath);
            await JpegXlTranscoder.ReconstructJpegAsync(jpegXlPath, rebuiltPath, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(jpeg, await File.ReadAllBytesAsync(rebuiltPath, TestContext.Current.CancellationToken));
            Assert.Equal(["rebuilt.jpg", "recompressed.jxl", "source.jpg"], directory.GetFiles().Select(file => file.Name).Order(StringComparer.Ordinal));

            // A file that cannot be rebuilt creates nothing
            var missingPath = Path.Combine(directory.FullName, "missing.jpg");
            Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.ReconstructJpeg(jpegPath, missingPath));
            Assert.False(File.Exists(missingPath));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvalidArgumentsAreRefusedBeforeAnyInputIsReadOrOutputIsWritten()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var jpeg = GoldenCorpus.Default.Get("jpeg/progressive-420-partial-mcu").ReadInput();
        using var recompressed = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
        var jpegXl = recompressed.ToArray();

        // A destination that cannot be written: nothing is read from the input
        using var notWritable = new TestInputStream([]);
        using var jpegInput = new TestInputStream(jpeg);
        using var jpegXlInput = new TestInputStream(jpegXl);
        Assert.Throws<ArgumentNullException>("destination", () => JpegXlTranscoder.RecompressJpeg(jpegInput, null!));
        Assert.Throws<ArgumentException>("destination", () => JpegXlTranscoder.RecompressJpeg(jpeg, notWritable));
        Assert.Throws<ArgumentException>("destination", () => JpegXlTranscoder.RecompressJpeg(jpegInput, notWritable));
        await Assert.Throws<ArgumentException>("destination", () => JpegXlTranscoder.RecompressJpegAsync(jpegInput, notWritable, cancellationToken: cancellationToken));
        Assert.Throws<ArgumentException>("destination", () => JpegXlTranscoder.ReconstructJpeg(jpegXl, notWritable));
        Assert.Throws<ArgumentException>("destination", () => JpegXlTranscoder.ReconstructJpeg(jpegXlInput, notWritable));
        await Assert.Throws<ArgumentException>("destination", () => JpegXlTranscoder.ReconstructJpegAsync(jpegXlInput, notWritable, cancellationToken: cancellationToken));
        Assert.Throws<ArgumentException>("destination", () => JpegXlTranscoder.TryReconstructJpeg(jpegXl, notWritable));
        Assert.Throws<ArgumentException>("destination", () => JpegXlTranscoder.TryReconstructJpeg(jpegXlInput, notWritable));
        await Assert.Throws<ArgumentException>("destination", () => JpegXlTranscoder.TryReconstructJpegAsync(jpegXlInput, notWritable, cancellationToken: cancellationToken));
        Assert.Equal(0, jpegInput.BytesRead);
        Assert.Equal(0, jpegXlInput.BytesRead);

        // A source that cannot be read: nothing is written to the destination
        using var notReadable = new TestOutputStream();
        using var output = new TestOutputStream();
        Assert.Throws<ArgumentNullException>("jpeg", () => JpegXlTranscoder.RecompressJpeg((Stream)null!, output));
        Assert.Throws<ArgumentException>("jpegXl", () => JpegXlTranscoder.HasJpegReconstructionData(notReadable));
        await Assert.Throws<ArgumentException>("jpegXl", () => JpegXlTranscoder.HasJpegReconstructionDataAsync(notReadable, cancellationToken: cancellationToken));
        Assert.Throws<ArgumentException>("jpeg", () => JpegXlTranscoder.RecompressJpeg(notReadable, output));
        await Assert.Throws<ArgumentException>("jpeg", () => JpegXlTranscoder.RecompressJpegAsync(notReadable, output, cancellationToken: cancellationToken));
        Assert.Throws<ArgumentException>("jpegXl", () => JpegXlTranscoder.ReconstructJpeg(notReadable, output));
        await Assert.Throws<ArgumentException>("jpegXl", () => JpegXlTranscoder.ReconstructJpegAsync(notReadable, output, cancellationToken: cancellationToken));
        Assert.Throws<ArgumentException>("jpegXl", () => JpegXlTranscoder.TryReconstructJpeg(notReadable, output));
        await Assert.Throws<ArgumentException>("jpegXl", () => JpegXlTranscoder.TryReconstructJpegAsync(notReadable, output, cancellationToken: cancellationToken));
        Assert.Equal(0, output.BytesWritten);

        // Empty paths: refused before the source is opened (it does not exist) or the destination is created
        var directory = Directory.CreateTempSubdirectory("mfi-jxl-transcoder-");
        try
        {
            var missingPath = Path.Combine(directory.FullName, "missing");
            var destinationPath = Path.Combine(directory.FullName, "destination");
            Assert.Throws<ArgumentException>("jpegXlPath", () => JpegXlTranscoder.HasJpegReconstructionData(""));
            Assert.Throws<ArgumentNullException>("destinationPath", () => JpegXlTranscoder.RecompressJpeg(missingPath, null!));
            Assert.Throws<ArgumentException>("destinationPath", () => JpegXlTranscoder.RecompressJpeg(missingPath, ""));
            await Assert.Throws<ArgumentException>("destinationPath", () => JpegXlTranscoder.RecompressJpegAsync(missingPath, "", cancellationToken: cancellationToken));
            Assert.Throws<ArgumentException>("destinationPath", () => JpegXlTranscoder.ReconstructJpeg(missingPath, ""));
            await Assert.Throws<ArgumentException>("destinationPath", () => JpegXlTranscoder.ReconstructJpegAsync(missingPath, "", cancellationToken: cancellationToken));
            Assert.Throws<ArgumentException>("destinationPath", () => JpegXlTranscoder.TryReconstructJpeg(missingPath, ""));
            Assert.Throws<ArgumentException>("jpegPath", () => JpegXlTranscoder.RecompressJpeg("", destinationPath));
            await Assert.Throws<ArgumentException>("jpegPath", () => JpegXlTranscoder.RecompressJpegAsync("", destinationPath, cancellationToken: cancellationToken));
            Assert.Throws<ArgumentException>("jpegXlPath", () => JpegXlTranscoder.ReconstructJpeg("", destinationPath));
            await Assert.Throws<ArgumentException>("jpegXlPath", () => JpegXlTranscoder.ReconstructJpegAsync("", destinationPath, cancellationToken: cancellationToken));
            Assert.Throws<ArgumentException>("jpegXlPath", () => JpegXlTranscoder.TryReconstructJpeg("", destinationPath));
            Assert.Empty(directory.GetFileSystemInfos());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void DamagedReconstructionDataAreRefusedOrGiveAFile()
    {
        var jpeg = GoldenCorpus.Default.Get("jpeg/progressive-422-odd-restart").ReadInput();
        using var recompressed = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
        var data = recompressed.ToArray();

        // The box that describes the JPEG file follows the signature and the file type boxes
        var start = 12 + 20 + 8;
        var length = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12 + 20)) - 8;
        Assert.Equal("jbrd"u8, data.AsSpan(12 + 20 + 4, 4));
        var failures = 0;
        for (var i = 0; i < length; i++)
        {
            var damaged = (byte[])data.Clone();
            damaged[start + i] ^= 0x10;
            using var output = new MemoryStream();
            try
            {
                // Another description may still be the one of a JPEG file: nothing in the box tells that it changed
                Assert.True(JpegXlTranscoder.TryReconstructJpeg(damaged, output));
            }
            catch (InvalidImageContentException)
            {
                Assert.Equal(0, output.Length);
                failures++;
            }
        }

        Assert.True(failures > length / 2, $"{failures} of {length} damaged files were refused.");
    }

    /// <summary>
    /// The list of identifiers of the reconstruction data may give from one to four components, and libjxl only rebuilds
    /// the files of one component (gray) or three (color): a description of two or four components is refused before
    /// anything is written, and three components of other identifiers are still rebuilt.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void TheReconstructionDataDescribeOneOrThreeComponents(int componentCount)
    {
        var jpeg = GoldenCorpus.Default.Get("jpeg/baseline-420").ReadInput();
        using var recompressed = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
        var boxes = SplitBoxes(recompressed.ToArray());
        var index = boxes.FindIndex(box => box.Type == "jbrd");
        var payload = boxes[index].Bytes[8..];
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheReconstructionDataDescribeOneOrThreeComponents));
        using var data = JpegXlJpegReconstructionData.Read(payload, payload.Length, scope, new InputResourceTracker(ImageConfiguration.Default.Limits));
        var model = data.Model;
        Assert.Equal([1, 2, 3], model.Components.Select(component => component.Id));

        // The identifiers 1, 2 and 4 are not those of a known layout: the box lists them, as it lists 1 and 2, or 1 to 4
        model.Components[2] = model.Components[2] with { Id = 4 };
        if (componentCount == 2)
        {
            model.Components.RemoveAt(2);
            foreach (var scan in model.Scans)
            {
                scan.Components.RemoveAll(component => component.Component == 2);
            }
        }
        else if (componentCount == 4)
        {
            model.Components.Add(new JpegBitstreamComponent(5, model.Components[2].QuantizationTable));
        }

        var description = JpegXlJpegReconstructionData.Write(model, [.. data.ApplicationSegments.Select(segment => segment.Kind)], brotliQuality: 11, scope);
        boxes[index] = ("jbrd", JpegXlTestFiles.Box("jbrd", description));
        var file = Join(boxes);
        using var output = new MemoryStream();
        if (componentCount == 3)
        {
            Assert.True(JpegXlTranscoder.TryReconstructJpeg(file, output));
            using var rebuilt = Image.Load(output.ToArray());
            using var original = Image.Load(jpeg);
            Assert.Equal(original.Width, rebuilt.Width);
            Assert.Equal(original.Height, rebuilt.Height);
        }
        else
        {
            Assert.Throws<InvalidImageContentException>(() => JpegXlTranscoder.TryReconstructJpeg(file, output));
            Assert.Equal(0, output.Length);
        }
    }

    [Fact]
    public void AJpegFileOfTooManyScansIsNotRebuilt()
    {
        // The reconstruction data of a file, its scan repeated: 1,000 scans are read, 1,001 are refused
        var jpeg = GoldenCorpus.Default.Get("jpeg/baseline-420").ReadInput();
        using var recompressed = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
        var boxes = SplitBoxes(recompressed.ToArray());
        var payload = boxes.Find(box => box.Type == "jbrd").Bytes[8..];
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(AJpegFileOfTooManyScansIsNotRebuilt));
        using var data = JpegXlJpegReconstructionData.Read(payload, payload.Length, scope, new InputResourceTracker(ImageConfiguration.Default.Limits));
        using (var repeated = Read(JpegBitstreamReader.MaxScans))
        {
            Assert.HasCount(JpegBitstreamReader.MaxScans, repeated.Model.Scans);
        }

        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Read(JpegBitstreamReader.MaxScans + 1));
        Assert.Equal("The JPEG file of the JPEG XL file cannot be rebuilt: it has more than 1000 scans.", exception.Message);

        JpegXlJpegReconstructionData Read(int scans)
        {
            var model = data.Model;
            var last = model.Scans[^1];
            var position = model.MarkerOrder.LastIndexOf(0xDA) + 1;
            while (model.Scans.Count < scans)
            {
                model.Scans.Add(last);
                model.MarkerOrder.Insert(position, 0xDA);
            }

            var description = JpegXlJpegReconstructionData.Write(model, [.. data.ApplicationSegments.Select(segment => segment.Kind)], brotliQuality: 11, scope);
            return JpegXlJpegReconstructionData.Read(description, description.Length, scope, new InputResourceTracker(ImageConfiguration.Default.Limits));
        }
    }

    /// <summary>
    /// The data that rebuild the JPEG file may follow the codestream, which no encoder writes: the file is rebuilt all the
    /// same, from a stream that cannot seek as from memory, whether the codestream is in one box (the library) or in
    /// several (cjxl), and with the metadata boxes on either side.
    /// </summary>
    [Theory]
    [InlineData("jpeg/baseline-420", false)]
    [InlineData("jpeg/progressive-422-odd-restart", false)]
    [InlineData("jpeg/metadata-icc-exif-dpcm", false)]
    [InlineData("jpeg/metadata-density-xmp-comment", false)]
    [InlineData("jpeg/metadata-icc-exif-dpcm", true)]
    [InlineData("jxl/jpeg-420", false)]
    [InlineData("jxl/jpeg-gray", false)]
    public async Task ReconstructionDataThatFollowTheCodestreamRebuildTheFile(string id, bool everyBoxAfter)
    {
        byte[] jpeg;
        byte[] data;
        if (id.StartsWith("jxl/", StringComparison.Ordinal))
        {
            // A file of cjxl, whose JPEG file is the one it gives back as it is
            data = GoldenCorpus.Default.Get(id).ReadInput();
            using var source = new MemoryStream();
            JpegXlTranscoder.ReconstructJpeg(data, source);
            jpeg = source.ToArray();
        }
        else
        {
            jpeg = GoldenCorpus.Default.Get(id).ReadInput();
            using var recompressed = new MemoryStream();
            JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
            data = recompressed.ToArray();
        }

        var boxes = SplitBoxes(data);
        Assert.Contains(boxes, box => box.Type == "jbrd");
        var isCodestream = (string type) => type is "jxlc" or "jxlp";
        var moved = Join(
        [
            .. boxes.Where(box => box.Type is "JXL " or "ftyp" or "jxll"),
            .. boxes.Where(box => !everyBoxAfter && box.Type is not ("JXL " or "ftyp" or "jxll" or "jbrd") && !isCodestream(box.Type)),
            .. boxes.Where(box => isCodestream(box.Type)),
            .. boxes.Where(box => everyBoxAfter && box.Type is not ("JXL " or "ftyp" or "jxll" or "jbrd") && !isCodestream(box.Type)),
            .. boxes.Where(box => box.Type == "jbrd"),
        ]);
        Assert.HasCount(data.Length, moved);
        Assert.NotEqual(data, moved);

        Assert.True(JpegXlTranscoder.HasJpegReconstructionData(moved));
        using var output = new MemoryStream();
        JpegXlTranscoder.ReconstructJpeg(moved, output);
        Assert.Equal(jpeg, output.ToArray());

        using (var stream = CreateStream(moved, isAsynchronous: false))
        {
            Assert.True(JpegXlTranscoder.HasJpegReconstructionData(stream));
        }

        using var fromStream = new MemoryStream();
        using (var stream = CreateStream(moved, isAsynchronous: true))
        {
            Assert.True(await JpegXlTranscoder.TryReconstructJpegAsync(stream, fromStream, cancellationToken: TestContext.Current.CancellationToken));
        }

        Assert.Equal(jpeg, fromStream.ToArray());

        // The pixels do not depend on where the box is
        using var expected = Image.Load<Rgba32>(data);
        using var actual = Image.Load<Rgba32>(moved);
        Assert.Equal(0, GetMaxDifference(expected, actual));
    }

    /// <summary>
    /// A container whose frame could be the one of a JPEG file is read to its end before it is said to hold no
    /// reconstruction data; a frame that could not be is not looked past, whatever follows it; two boxes are an error
    /// wherever they are; and a box that is cut is an error, not an absence.
    /// </summary>
    [Fact]
    public void ReconstructionDataAreLookedForToTheEndOfAFileThatCouldHoldAJpegFile()
    {
        var jpeg = GoldenCorpus.Default.Get("jpeg/baseline-420").ReadInput();
        using var recompressed = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
        var boxes = SplitBoxes(recompressed.ToArray());
        var description = boxes.Single(box => box.Type == "jbrd");
        var others = boxes.Where(box => box.Type != "jbrd").ToArray();

        // The frame of a JPEG file without the box: nothing to rebuild
        var without = Join(others);
        AssertNotRebuilt(without);

        // Two boxes: before and after the codestream, or both after it
        foreach (var twice in new[] { Join([.. boxes, description]), Join([.. others, description, description]) })
        {
            using var output = new MemoryStream();
            Assert.Throws<InvalidImageContentException>(() => JpegXlTranscoder.TryReconstructJpeg(twice, output));
            Assert.Equal(0, output.Length);
        }

        // The box is cut
        var cut = Join([.. others, description])[..^5];
        Assert.Throws<InvalidImageContentException>(() => JpegXlTranscoder.HasJpegReconstructionData(cut));
        using (var output = new MemoryStream())
        {
            Assert.Throws<InvalidImageContentException>(() => JpegXlTranscoder.TryReconstructJpeg(cut, output));
            Assert.Equal(0, output.Length);
        }

        // A frame that is not the one of a JPEG file (it is stored in XYB), in a container, followed by the box: the box is not looked for
        using var image = new Image<Rgb24>(40, 24);
        using var encoded = new MemoryStream();
        image.Save(encoded, new JpegXlEncoder { Compression = JpegXlCompression.Lossy });
        AssertNotRebuilt([.. JpegXlTestFiles.ContainerStart, .. JpegXlTestFiles.Box("jxlc", encoded.ToArray()), .. description.Bytes]);

        // A bare codestream has no box
        AssertNotRebuilt(encoded.ToArray());

        static void AssertNotRebuilt(byte[] data)
        {
            Assert.False(JpegXlTranscoder.HasJpegReconstructionData(data));
            using var output = new MemoryStream();
            Assert.False(JpegXlTranscoder.TryReconstructJpeg(data, output));
            Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.ReconstructJpeg(data, output));
            Assert.Equal(0, output.Length);
            using var loaded = Image.Load(data);
            Assert.True(loaded.Width > 0);
        }
    }

    [Fact]
    public void LimitsApplyToBothDirections()
    {
        var jpeg = GoldenCorpus.Default.Get("jpeg/baseline-420").ReadInput();
        using var recompressed = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
        var options = new JpegXlTranscodeOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 4 } } };
        using var output = new MemoryStream();
        Assert.Throws<ImageResourceLimitException>(() => JpegXlTranscoder.RecompressJpeg(jpeg, output, options));
        Assert.Throws<ImageResourceLimitException>(() => JpegXlTranscoder.ReconstructJpeg(recompressed.ToArray(), output, options));
        Assert.Equal(0, output.Length);
    }

    /// <summary>
    /// The reader of the recompressor loads the entropy-coded data ahead of the bits it reads: a read fails only where a bit
    /// is missing, at the end of the file or at a marker, and 16 bits of ones are never a code. The decoder of the library
    /// refuses these files before the reader sees them, so the reader is called directly.
    /// </summary>
    [Theory]
    [InlineData("jpeg/baseline-422-odd-restart")]
    [InlineData("jpeg/progressive-gray-odd-refinement")]
    [InlineData("jpeg/progressive-422-odd-restart")]
    public void TheEntropyCodedDataOfAJpegFileEndWhereABitIsMissing(string id)
    {
        var jpeg = GoldenCorpus.Default.Get(id).ReadInput();
        var position = 2;
        while (jpeg[position + 1] != 0xDA)
        {
            position += 2 + ((jpeg[position + 2] << 8) | jpeg[position + 3]);
        }

        var dataStart = position + 2 + ((jpeg[position + 2] << 8) | jpeg[position + 3]);
        var dataEnd = dataStart;
        while (jpeg[dataEnd] != 0xFF || jpeg[dataEnd + 1] == 0)
        {
            dataEnd++;
        }

        // Every cut that leaves the last byte of the first interval out, by the end of the file or by a marker
        for (var end = dataStart; end < dataEnd; end++)
        {
            if (end > dataStart && jpeg[end - 1] == 0xFF)
                continue;

            AssertReadFails([.. jpeg.AsSpan(0, end)], "the data of a scan are truncated.");
            AssertReadFails([.. jpeg.AsSpan(0, end), 0xFF, 0xD9], "the data of a scan end before its last block.");
        }

        // The first code of the scan replaced by ones: 16 of them are not a code, and fewer are cut short like any code
        AssertReadFails([.. jpeg.AsSpan(0, dataStart), 0xFF, 0x00, 0xFF, 0x00, .. jpeg.AsSpan(dataStart)], "a code of the data of a scan is not in its Huffman table.");
        AssertReadFails([.. jpeg.AsSpan(0, dataStart), 0xFF, 0x00, 0xFF, 0x00], "a code of the data of a scan is not in its Huffman table.");
        AssertReadFails([.. jpeg.AsSpan(0, dataStart), 0xFF, 0x00], "the data of a scan are truncated.");
        AssertReadFails([.. jpeg.AsSpan(0, dataStart), 0xFF, 0x00, 0xFF, 0xD9], "the data of a scan end before its last block.");

        static void AssertReadFails(byte[] file, string message)
        {
            var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheEntropyCodedDataOfAJpegFileEndWhereABitIsMissing));
            var exception = Assert.Throws<InvalidImageContentException>(() => JpegBitstreamReader.Read(file, scope, new WorkBudget(), CancellationToken.None, out _));
            Assert.Equal("The JPEG file is invalid: " + message, exception.Message);
        }
    }

    [Fact]
    public void AJpegFileOfTooManyScansIsNotRecompressed()
    {
        // A progressive block of gray: a scan of its DC coefficient, then scans of its first AC coefficient, each one an
        // end-of-band symbol. Each scan visits every block of the frame: more than 1,000 are refused.
        static byte[] Create(int acScans)
        {
            var file = new List<byte> { 0xFF, 0xD8, 0xFF, 0xDB, 0x00, 0x43, 0x00 };
            file.AddRange(Enumerable.Repeat((byte)1, 64));
            file.AddRange([0xFF, 0xC2, 0x00, 0x0B, 0x08, 0x00, 0x08, 0x00, 0x08, 0x01, 0x01, 0x11, 0x00]);
            file.AddRange([0xFF, 0xC4, 0x00, 0x14, 0x00, 0x01, .. new byte[15], 0x00]);
            file.AddRange([0xFF, 0xC4, 0x00, 0x14, 0x10, 0x01, .. new byte[15], 0x00]);
            file.AddRange([0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00, 0x7F]);
            for (var i = 0; i < acScans; i++)
            {
                file.AddRange([0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x01, 0x01, 0x00, 0x7F]);
            }

            file.AddRange([0xFF, 0xD9]);
            return [.. file];
        }

        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(AJpegFileOfTooManyScansIsNotRecompressed));
        using var model = JpegBitstreamReader.Read(Create(JpegBitstreamReader.MaxScans - 1), scope, new WorkBudget(), CancellationToken.None, out var coefficients);
        coefficients.Dispose();
        Assert.HasCount(JpegBitstreamReader.MaxScans, model.Scans);

        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => JpegBitstreamReader.Read(Create(JpegBitstreamReader.MaxScans), scope, new WorkBudget(), CancellationToken.None, out _));
        Assert.Equal("The JPEG file cannot be recompressed: it has more than 1000 scans.", exception.Message);
    }

    [Theory]
    [InlineData(false, "that number of runs of blocks an encoder would not write")]
    [InlineData(true, "that number of blocks that end with runs of zeros")]
    public void TheListsOfAJpegFileEndAtTheLimitOfTheirDescription(bool zeroRuns, string what)
    {
        // Every block has a run of its own, or ends with 16 zeros: one element per block and per scan, of which the
        // description counts 65,555 at most
        var file = CreateGrayProgression(2064, 2064, acScans: 2, zeroRuns);
        var message = $"The JPEG file cannot be recompressed: it has {what}, which the JPEG reconstruction data of a JPEG XL file cannot describe.";
        using var output = new MemoryStream();
        Assert.Equal(message, Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.RecompressJpeg(file, output)).Message);

        // The error is the one of the block that reaches the limit: the end of the file is not read
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheListsOfAJpegFileEndAtTheLimitOfTheirDescription));
        Assert.Equal(message, Assert.Throws<UnsupportedImageFeatureException>(() => JpegBitstreamReader.Read(file.AsSpan(0, file.Length - 200), scope, new WorkBudget(), CancellationToken.None, out _)).Message);
        Assert.Equal(0, scope.LiveBytes);
    }

    [Fact]
    public void TheListsOfAJpegFileAreChargedToItsAllocationLimit()
    {
        // 62,500 blocks, each one with a run of its own in each of 21 scans. The coefficients take 8 MB
        const int BlockCount = 62_500;
        var file = CreateGrayProgression(2000, 2000, acScans: 21, zeroRuns: false);
        var limits = new ImageResourceLimits { MaxLiveAllocationBytes = 11_000_000 };
        var bounded = new AllocationScope(limits, name: "bounded");
        Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, Assert.Throws<ImageResourceLimitException>(() => JpegBitstreamReader.Read(file, bounded, new WorkBudget(), CancellationToken.None, out _)).Kind);
        Assert.Equal(0, bounded.LiveBytes);

        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheListsOfAJpegFileAreChargedToItsAllocationLimit));
        byte[] description;
        using (var model = JpegBitstreamReader.Read(file, scope, new WorkBudget(), CancellationToken.None, out var coefficients))
        {
            coefficients.Dispose();
            Assert.All(model.Scans.Skip(1), scan => Assert.Equal(BlockCount - 1, scan.ResetPoints.Count));
            Assert.InRange(scope.LiveBytes, 21L * BlockCount * sizeof(int), 11_000_000);
            description = JpegXlJpegReconstructionData.Write(model, [], brotliQuality: 0, scope);
        }

        Assert.Equal(0, scope.LiveBytes);
        using (var data = JpegXlJpegReconstructionData.Read(description, description.Length, scope, new InputResourceTracker(limits)))
        {
            Assert.All(data.Model.Scans.Skip(1), scan => Assert.Equal(BlockCount - 1, scan.ResetPoints.Count));
        }

        Assert.Equal(0, scope.LiveBytes);
        bounded = new AllocationScope(new ImageResourceLimits { MaxLiveAllocationBytes = 2_000_000 }, name: "bounded");
        Assert.Throws<ImageResourceLimitException>(() => JpegXlJpegReconstructionData.Read(description, description.Length, bounded, new InputResourceTracker(limits)));
        Assert.Equal(0, bounded.LiveBytes);
    }

    [Fact]
    public void TheRepeatedScansOfAJpegFileThatIsRebuiltAreBounded()
    {
        // The reconstruction data of a large file, its last scan repeated: a few bytes per scan, and every block of the frame
        var jpeg = CreateGrayProgression(1024, 1024, acScans: 1, zeroRuns: false);
        using var recompressed = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
        var scope = AllocationScope.Create(ImageConfiguration.Default, nameof(TheRepeatedScansOfAJpegFileThatIsRebuiltAreBounded));
        var boxes = SplitBoxes(recompressed.ToArray());
        var index = boxes.FindIndex(box => box.Type == "jbrd");
        var payload = boxes[index].Bytes[8..];

        var accepted = Rebuild(300);
        using (var model = JpegBitstreamReader.Read(accepted, scope, new WorkBudget(), CancellationToken.None, out var coefficients))
        {
            coefficients.Dispose();
            Assert.HasCount(300, model.Scans);
        }

        Assert.Contains("repeats", Assert.Throws<ImageResourceLimitException>(() => Rebuild(900)).Message, StringComparison.Ordinal);

        byte[] Rebuild(int scans)
        {
            using var data = JpegXlJpegReconstructionData.Read(payload, payload.Length, scope, new InputResourceTracker(ImageConfiguration.Default.Limits));
            var model = data.Model;
            var last = model.Scans[^1];

            // No list of blocks: the runs of blocks are as long as they can be, and a scan takes a few bytes
            last.Dispose();
            model.Scans.AddRange(Enumerable.Repeat(last, scans - 2));
            model.MarkerOrder.InsertRange(model.MarkerOrder.LastIndexOf(0xDA) + 1, Enumerable.Repeat((byte)0xDA, scans - 2));

            // The runs of blocks need a symbol each: 14 bits of length for 16,384 blocks
            var table = model.HuffmanTables.FindIndex(table => table.IsAc);
            model.HuffmanTables[table] = model.HuffmanTables[table] with { Values = [0xE0] };
            boxes[index] = ("jbrd", JpegXlTestFiles.Box("jbrd", JpegXlJpegReconstructionData.Write(model, [], brotliQuality: 0, scope)));
            using var output = new MemoryStream();
            JpegXlTranscoder.ReconstructJpeg(Join(boxes), output);
            return output.ToArray();
        }
    }

    [Fact]
    public void TheRepeatedScansOfAJpegFileThatIsRecompressedAreBounded()
    {
        AssertRoundTrips(CreateGrayProgression(512, 512, acScans: 100, zeroRuns: false), "101 scans");
        var file = CreateGrayProgression(1024, 1024, acScans: 880, zeroRuns: false);
        using var output = new MemoryStream();
        Assert.Contains("repeats", Assert.Throws<ImageResourceLimitException>(() => JpegXlTranscoder.RecompressJpeg(file, output)).Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void AJpegFileOfTooManySegmentsIsNotRecompressed()
    {
        // The description counts 16,384 markers before the end of image, and 89 Huffman tables
        var file = CreateGrayProgression(8, 8, acScans: 1, zeroRuns: false);
        using var output = new MemoryStream();
        byte[] segments = [.. Enumerable.Repeat<byte[]>([0xFF, 0xFE, 0x00, 0x02], 16_384).SelectMany(segment => segment)];
        byte[] comments = [.. file.AsSpan(0, 2), .. segments, .. file.AsSpan(2)];
        Assert.Contains("that number of markers", Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.RecompressJpeg(comments, output)).Message, StringComparison.Ordinal);

        // The largest number that is described: the file has 6 other markers, its two table segments included
        comments = [.. file.AsSpan(0, 2), .. segments.AsSpan(0, segments.Length - (4 * 6)), .. file.AsSpan(2)];
        AssertRoundTrips(comments, "16,384 markers");

        byte[] table = [0xFF, 0xC4, 0x00, 0x14, 0x10, 0x01, .. new byte[15], 0x00];
        byte[] tables = [.. file.AsSpan(0, 2), .. Enumerable.Repeat(table, 87).SelectMany(segment => segment), .. file.AsSpan(2)];
        AssertRoundTrips(tables, "89 Huffman tables");
        tables = [.. file.AsSpan(0, 2), .. table, .. tables.AsSpan(2)];
        Assert.Contains("that number of Huffman tables", Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.RecompressJpeg(tables, output)).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Creates a gray progressive file whose coefficients are zero: a scan of the DC coefficients, then scans whose blocks
    /// have each an end-of-band symbol of their own.
    /// </summary>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="acScans">The number of scans of AC coefficients: of one coefficient each, or of all of them (<paramref name="zeroRuns"/>, 14 scans at most).</param>
    /// <param name="zeroRuns">Whether a run of 16 zeros precedes the end of the band of each block.</param>
    private static byte[] CreateGrayProgression(int width, int height, int acScans, bool zeroRuns)
    {
        var blocks = ((width + 7) / 8) * ((height + 7) / 8);
        var file = new List<byte> { 0xFF, 0xD8, 0xFF, 0xDB, 0x00, 0x43, 0x00 };
        file.AddRange(Enumerable.Repeat((byte)1, 64));
        file.AddRange([0xFF, 0xC2, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00]);
        file.AddRange([0xFF, 0xC4, 0x00, 0x14, 0x00, 0x01, .. new byte[15], 0x00]);
        file.AddRange(zeroRuns ? [0xFF, 0xC4, 0x00, 0x15, 0x10, 0x01, 0x01, .. new byte[14], 0x00, 0xF0] : [0xFF, 0xC4, 0x00, 0x14, 0x10, 0x01, .. new byte[15], 0x00]);
        file.AddRange([0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00, .. GetData("0")]);
        var data = GetData(zeroRuns ? "100" : "0");
        for (var i = 0; i < acScans; i++)
        {
            var bit = 13 - (zeroRuns ? i : i / 63);
            var first = (byte)(zeroRuns ? 1 : 1 + (i % 63));
            file.AddRange([0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, first, zeroRuns ? (byte)63 : first, (byte)(((bit == 13 ? 0 : bit + 1) << 4) | bit), .. data]);
        }

        file.AddRange([0xFF, 0xD9]);
        return [.. file];

        // The same code for every block, padded with ones
        byte[] GetData(string code)
        {
            var bytes = new byte[((blocks * code.Length) + 7) / 8];
            for (var i = 0; i < bytes.Length * 8; i++)
            {
                if (i >= blocks * code.Length || code[i % code.Length] == '1')
                {
                    bytes[i / 8] |= (byte)(0x80 >> (i % 8));
                }
            }

            return bytes;
        }
    }

    private static void AssertRoundTrips(byte[] jpeg, string context)
    {
        using var recompressed = new MemoryStream();
        JpegXlTranscoder.RecompressJpeg(jpeg, recompressed);
        using var rebuilt = new MemoryStream();
        JpegXlTranscoder.ReconstructJpeg(recompressed.ToArray(), rebuilt);
        Assert.True(jpeg.AsSpan().SequenceEqual(rebuilt.ToArray()), $"{context}: the rebuilt file differs.");
    }

    /// <summary>Splits a JPEG XL container into its boxes; a last box that extends to the end of the file is given its size.</summary>
    private static List<(string Type, byte[] Bytes)> SplitBoxes(byte[] data)
    {
        var boxes = new List<(string Type, byte[] Bytes)>();
        var position = 0;
        while (position < data.Length)
        {
            var size = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
            var type = System.Text.Encoding.ASCII.GetString(data, position + 4, 4);
            Assert.NotEqual(1, size);
            if (size == 0)
            {
                size = data.Length - position;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(position), (uint)size);
            }

            boxes.Add((type, data.AsSpan(position, (int)size).ToArray()));
            position += (int)size;
        }

        return boxes;
    }

    private static byte[] Join(IEnumerable<(string Type, byte[] Bytes)> boxes) => [.. boxes.SelectMany(box => box.Bytes)];

    private static TestInputStream CreateStream(byte[] data, bool isAsynchronous)
        => new(data) { Seekable = false, MaxBytesPerRead = 97, ForbidSynchronousReads = isAsynchronous };

    private static int GetMaxDifference(Image<Rgba32> expected, Image<Rgba32> actual)
    {
        var a = new Rgba32[expected.Width * expected.Height];
        var b = new Rgba32[a.Length];
        expected.Frames[0].CopyPixelDataTo(a);
        actual.Frames[0].CopyPixelDataTo(b);
        var max = 0;
        for (var i = 0; i < a.Length; i++)
        {
            max = Math.Max(max, Math.Max(Math.Abs(a[i].R - b[i].R), Math.Max(Math.Abs(a[i].G - b[i].G), Math.Abs(a[i].B - b[i].B))));
        }

        return max;
    }
}
