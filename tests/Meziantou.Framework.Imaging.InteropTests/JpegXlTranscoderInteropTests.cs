using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness.ExternalTools;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.TestHarness.Golden;
using Meziantou.Framework.Imaging.Tests.Codecs;

namespace Meziantou.Framework.Imaging.InteropTests;

/// <summary>
/// <see cref="JpegXlTranscoder"/> against the reference tools, in both directions and on bytes:
/// <list type="bullet">
/// <item><description>a JPEG file recompressed by the library is rebuilt, byte for byte, by libjxl's <c>djxl</c> and by jxl-oxide, and decodes to the pixels the reference decoders show;</description></item>
/// <item><description>a JPEG file recompressed by <c>cjxl</c>, with and without chroma from luma, is rebuilt byte for byte by the library;</description></item>
/// <item><description>the files the library refuses to recompress are files the reference encoder refuses too.</description></item>
/// </list>
/// The JPEG files are those of the corpus (written by libjpeg-turbo and FFmpeg) and files the JPEG encoder of the library writes.
/// </summary>
public sealed class JpegXlTranscoderInteropTests
{
    public static TheoryData<string> JpegFixtures => [.. GoldenCorpus.Default.GetIds(format: "jpeg", kind: FixtureKinds.Valid)];

    /// <summary>
    /// A sampling factor of 4, a restart interval that changes between scans, arithmetic coding, samples of 12 bits or a
    /// lossless frame, which has no coefficient: a JPEG XL file cannot describe them.
    /// </summary>
    private static bool IsRefusedByTheLibrary(string id)
        => id is "jpeg/baseline-411-odd" or "jpeg/progressive-411-separate-dc" or "jpeg/progressive-420-odd-restart-rows-deep"
            || id.Contains("arithmetic", StringComparison.Ordinal) || id.Contains("precision12", StringComparison.Ordinal) || id.Contains("lossless", StringComparison.Ordinal);

    /// <summary>cjxl (0.12 and 0.13) also refuses a file whose metadata it cannot place in the reconstruction data; the library recompresses it.</summary>
    private static bool IsRefusedByCjxl(string id) => IsRefusedByTheLibrary(id) || id is "jpeg/metadata-icc-exif-dpcm";

    [Theory]
    [MemberData(nameof(JpegFixtures))]
    public async Task AFileRecompressedByTheLibraryIsRebuiltByTheReferenceDecoders(string id)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var oxide = await RequiredTools.JxlOxideAsync();
        var fixture = GoldenCorpus.Default.Get(id);
        var jpeg = fixture.ReadInput();
        var directory = InteropSettings.GetArtifactsDirectory(nameof(AFileRecompressedByTheLibraryIsRebuiltByTheReferenceDecoders));
        var name = id.Replace('/', '-');
        var path = directory / (name + ".jxl");

        // Every effort is exercised across the corpus; the effort of a case only depends on its name
        var options = new JpegXlTranscodeOptions { Effort = id.Sum(c => c) % 10 };
        if (IsRefusedByTheLibrary(id))
        {
            Assert.Throws<UnsupportedImageFeatureException>(() => JpegXlTranscoder.RecompressJpeg(fixture.InputPath, path, options));
            Assert.False(File.Exists(path));

            // What the library refuses is not a file it fails to describe: the reference encoder refuses it too
            await Assert.ThrowsAsync<InvalidOperationException>(() => jxl.EncodeAsync(fixture.InputPath, directory / (name + ".cjxl.jxl"), ["--lossless_jpeg=1"], XunitCancellationToken));
            return;
        }

        File.Delete(path);
        await JpegXlTranscoder.RecompressJpegAsync(fixture.InputPath, path, options, XunitCancellationToken);
        var info = await jxl.GetInfoAsync(path, XunitCancellationToken);
        Assert.True(info.HasJpegReconstruction);
        Assert.True(info.IsContainer);
        Assert.False(info.IsXybEncoded);

        var rebuilt = await jxl.ReconstructJpegAsync(path, XunitCancellationToken);
        Assert.True(jpeg.AsSpan().SequenceEqual(rebuilt), $"{id}: djxl {jxl.Version} rebuilds {rebuilt.Length} bytes that are not the {jpeg.Length} bytes of the JPEG file.");

        // jxl-oxide 0.12.6 does not rebuild every JPEG file. When it fails on the file of the library, it must fail in the
        // same way on the file cjxl makes from the same JPEG file: the limit is then its own. Like the file of the library,
        // that file does not smooth its LF image, which jxl-oxide 0.12.6 refuses to rebuild
        var oxideRebuilt = await oxide.TryReconstructJpegAsync(path, XunitCancellationToken);
        if (oxideRebuilt is null || !jpeg.AsSpan().SequenceEqual(oxideRebuilt))
        {
            Assert.False(IsRefusedByCjxl(id), $"{id}: jxl-oxide {oxide.Version} does not rebuild the file, and there is no file of cjxl to compare with.");
            var referencePath = directory / (name + ".cjxl.jxl");
            await jxl.EncodeAsync(fixture.InputPath, referencePath, ["--lossless_jpeg=1", "--jpeg_reconstruction_lfs=0"], XunitCancellationToken);
            var oxideReference = await oxide.TryReconstructJpegAsync(referencePath, XunitCancellationToken);
            Assert.True(oxideReference is null || !jpeg.AsSpan().SequenceEqual(oxideReference), $"{id}: jxl-oxide {oxide.Version} rebuilds the file of cjxl but not the file of the library.");
        }
    }

    /// <summary>
    /// The reference encoder chooses what the library does not: chroma from luma for files without subsampling, and its
    /// own layout of the reconstruction data at every effort.
    /// </summary>
    [Theory]
    [MemberData(nameof(JpegFixtures))]
    public async Task AFileRecompressedByCjxlIsRebuiltByTheLibrary(string id)
    {
        if (IsRefusedByCjxl(id))
            return;

        var jxl = await RequiredTools.LibJxlAsync();
        var fixture = GoldenCorpus.Default.Get(id);
        var jpeg = fixture.ReadInput();
        var directory = InteropSettings.GetArtifactsDirectory(nameof(AFileRecompressedByCjxlIsRebuiltByTheLibrary));
        var count = 0;
        foreach (var arguments in new[] { "--lossless_jpeg=1", "--lossless_jpeg=1 --jpeg_reconstruction_cfl=0", "--lossless_jpeg=1 -e 3", "--lossless_jpeg=1 -e 9" })
        {
            var path = directory / $"{id.Replace('/', '-')}-{count++}.jxl";
            await jxl.EncodeAsync(fixture.InputPath, path, arguments.Split(' '), XunitCancellationToken);
            var data = await File.ReadAllBytesAsync(path, XunitCancellationToken);
            Assert.True(JpegXlTranscoder.HasJpegReconstructionData(data));
            using var rebuilt = new MemoryStream();
            JpegXlTranscoder.ReconstructJpeg(data, rebuilt);
            Assert.True(jpeg.AsSpan().SequenceEqual(rebuilt.GetBuffer().AsSpan(0, (int)rebuilt.Length)), $"{id}: the library rebuilds {rebuilt.Length} bytes that are not the {jpeg.Length} bytes of the JPEG file from the output of cjxl {jxl.Version} {arguments}.");
        }
    }

    /// <summary>
    /// Files of the JPEG encoder of the library, baseline and progressive, with computed Huffman tables and restart markers, through both chains: recompressed by the library and rebuilt by djxl,
    /// recompressed by cjxl and rebuilt by the library. The recompressed file of the library also decodes to the pixels
    /// the reference decoders show.
    /// </summary>
    [Theory]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio444, 85, JpegEncodingProcess.Baseline)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio422, 85, JpegEncodingProcess.Baseline)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio420, 85, JpegEncodingProcess.Baseline)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio444, 100, JpegEncodingProcess.Baseline)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio420, 20, JpegEncodingProcess.Baseline)]
    [InlineData("photo-gray8", JpegChromaSubsampling.Auto, 85, JpegEncodingProcess.Baseline)]
    [InlineData("large-rgb8", JpegChromaSubsampling.Ratio420, 75, JpegEncodingProcess.Baseline)]
    [InlineData("text-rgb8", JpegChromaSubsampling.Ratio444, 90, JpegEncodingProcess.Baseline)]
    [InlineData("smooth-rgb8", JpegChromaSubsampling.Ratio422, 50, JpegEncodingProcess.Baseline)]
    [InlineData("smooth-gray8", JpegChromaSubsampling.Auto, 95, JpegEncodingProcess.Baseline)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio444, 85, JpegEncodingProcess.Progressive)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio420, 60, JpegEncodingProcess.Progressive)]
    [InlineData("photo-gray8", JpegChromaSubsampling.Auto, 90, JpegEncodingProcess.Progressive)]
    [InlineData("text-rgb8", JpegChromaSubsampling.Ratio422, 75, JpegEncodingProcess.Progressive)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio420, 85, JpegEncodingProcess.Baseline, true)]
    [InlineData("photo-gray8", JpegChromaSubsampling.Auto, 85, JpegEncodingProcess.Baseline, true, 1)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio422, 85, JpegEncodingProcess.Baseline, false, 5)]
    [InlineData("large-rgb8", JpegChromaSubsampling.Ratio420, 75, JpegEncodingProcess.Baseline, true, 7)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio420, 60, JpegEncodingProcess.Progressive, false, 3)]
    [InlineData("photo-gray8", JpegChromaSubsampling.Auto, 90, JpegEncodingProcess.Progressive, false, 1)]
    public async Task FilesOfTheJpegEncoderGoThroughBothChains(string patternName, JpegChromaSubsampling subsampling, int quality, JpegEncodingProcess process, bool optimize = false, int restartInterval = 0)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var pattern = JpegXlPattern.Get(patternName);
        var directory = InteropSettings.GetArtifactsDirectory(nameof(FilesOfTheJpegEncoderGoThroughBothChains));
        var name = $"{patternName}-{subsampling}-q{quality}-{process}" + (optimize ? "-optimized" : "") + (restartInterval > 0 ? $"-restart{restartInterval}" : "");
        var jpegPath = directory / (name + ".jpg");
        var libraryPath = directory / (name + ".library.jxl");
        var referencePath = directory / (name + ".cjxl.jxl");
        using (var image = CreateImage(pattern))
        {
            await image.SaveAsync(jpegPath, new JpegEncoder { Quality = quality, ChromaSubsampling = subsampling, Process = process, AllowBitDepthReduction = true, OptimizeHuffmanTables = optimize, RestartInterval = restartInterval }, XunitCancellationToken);
        }

        var jpeg = await File.ReadAllBytesAsync(jpegPath, XunitCancellationToken);

        File.Delete(libraryPath);
        await JpegXlTranscoder.RecompressJpegAsync(jpegPath, libraryPath, cancellationToken: XunitCancellationToken);
        Assert.True((await jxl.GetInfoAsync(libraryPath, XunitCancellationToken)).HasJpegReconstruction);
        var rebuiltByDjxl = await jxl.ReconstructJpegAsync(libraryPath, XunitCancellationToken);
        Assert.True(jpeg.AsSpan().SequenceEqual(rebuiltByDjxl), $"{name}: djxl {jxl.Version} rebuilds {rebuiltByDjxl.Length} bytes that are not the {jpeg.Length} bytes of the JPEG file.");

        // Smaller than the JPEG file: the point of the recompression. Not for an image of a few thousand samples, where the
        // reconstruction data (the Huffman tables of the JPEG file, 250 bytes) outweigh the gain, for cjxl as well
        if (pattern.Width * pattern.Height >= 256 * 256)
        {
            Assert.True(new FileInfo(libraryPath).Length < jpeg.Length, $"{name}: the recompressed file has {new FileInfo(libraryPath).Length} bytes, the JPEG file {jpeg.Length}.");
        }

        // The pixels of the recompressed file, which stores the coefficients without chroma from luma
        using (await JpegXlReferenceComparison.AssertDecodesLikeTheReferencesAsync(libraryPath, JpegXlReferenceComparison.DjxlTolerance, JpegXlReferenceComparison.OxideTolerance, name))
        {
        }

        await jxl.EncodeAsync(jpegPath, referencePath, ["--lossless_jpeg=1"], XunitCancellationToken);
        using var rebuilt = new MemoryStream();
        await using (var reference = File.OpenRead(referencePath))
        {
            Assert.True(await JpegXlTranscoder.TryReconstructJpegAsync(reference, rebuilt, cancellationToken: XunitCancellationToken));
        }

        Assert.True(jpeg.AsSpan().SequenceEqual(rebuilt.GetBuffer().AsSpan(0, (int)rebuilt.Length)), $"{name}: the library does not rebuild the JPEG file from the output of cjxl {jxl.Version}.");
    }

    /// <summary>
    /// Since libjxl 0.13, a recompressed JPEG file may let decoders smooth its LF image: cjxl does it by default when the
    /// chroma is not subsampled, and with <c>--jpeg_reconstruction_lfs=1</c> otherwise, where each channel is smoothed
    /// alone. The library writes the same frames when asked (its transcoder does not, by default), decodes them like the
    /// reference decoders, and still rebuilds the JPEG file. A frame with subsampled channels that smooths its LF image
    /// makes jxl-oxide 0.12.6 panic, so only djxl (0.13) checks those. The smoothing must move the pixels of the library a
    /// little from the ones of the same file without smoothing, so that the test checks the smoothing.
    /// </summary>
    [Theory]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio444, 20)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio422, 20)]
    [InlineData("photo-rgb8", JpegChromaSubsampling.Ratio420, 20)]
    [InlineData("large-rgb8", JpegChromaSubsampling.Ratio420, 30)]
    [InlineData("smooth-rgb8", JpegChromaSubsampling.Ratio422, 50)]
    public async Task ASmoothedLfImageIsDecodedLikeTheReferences(string patternName, JpegChromaSubsampling subsampling, int quality)
    {
        var pattern = JpegXlPattern.Get(patternName);
        var directory = InteropSettings.GetArtifactsDirectory(nameof(ASmoothedLfImageIsDecodedLikeTheReferences));
        var name = $"{patternName}-{subsampling}-q{quality}";
        var jpegPath = directory / (name + ".jpg");
        var smoothedPath = directory / (name + ".smoothed.jxl");
        using (var image = CreateImage(pattern))
        {
            await image.SaveAsync(jpegPath, new JpegEncoder { Quality = quality, ChromaSubsampling = subsampling }, XunitCancellationToken);
        }

        var jpeg = await File.ReadAllBytesAsync(jpegPath, XunitCancellationToken);
        var context = new ImageCodecContext(ImageConfiguration.Default, nameof(ASmoothedLfImageIsDecodedLikeTheReferences), XunitCancellationToken);
        var smoothed = JpegXlJpegRecompressor.Recompress(jpeg, effort: 7, context, smoothLf: true);
        var plain = JpegXlJpegRecompressor.Recompress(jpeg, effort: 7, context);
        await File.WriteAllBytesAsync(smoothedPath, smoothed, XunitCancellationToken);

        // The smoothing changes the pixels, not the coefficients: the JPEG file is rebuilt
        using (var rebuilt = new MemoryStream())
        {
            Assert.True(JpegXlTranscoder.TryReconstructJpeg(new MemoryStream(smoothed), rebuilt));
            Assert.True(jpeg.AsSpan().SequenceEqual(rebuilt.GetBuffer().AsSpan(0, (int)rebuilt.Length)), $"{name}: the library does not rebuild the JPEG file.");
        }

        var oxideTolerance = subsampling is JpegChromaSubsampling.Ratio444 ? JpegXlReferenceComparison.OxideTolerance : JpegXlReferenceComparison.Skip;
        using var smoothedImage = await JpegXlReferenceComparison.AssertDecodesLikeTheReferencesAsync(smoothedPath, JpegXlReferenceComparison.DjxlTolerance, oxideTolerance, name);

        using var plainImage = Image.Load(plain);
        var smoothedPixels = GetPixelBytes(smoothedImage);
        var plainPixels = GetPixelBytes(plainImage);
        var total = 0L;
        for (var i = 0; i < smoothedPixels.Length; i++)
        {
            total += Math.Abs(smoothedPixels[i] - plainPixels[i]);
        }

        var meanDifference = (double)total / smoothedPixels.Length;
        Assert.True(meanDifference is > 0 and < 2, $"{name}: the smoothing moves the samples by {meanDifference:F3} on average.");

        static byte[] GetPixelBytes(Image image)
        {
            var bytes = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(image.PixelFormat)];
            image.Frames[0].CopyPixelBytesTo(bytes);
            return bytes;
        }
    }

    public static TheoryData<string> VariantNames => [.. CreateVariants().Select(variant => variant.Name)];

    /// <summary>
    /// Files whose segments were moved, repeated and changed (<see cref="JpegTestVariants"/>), through both chains: what the
    /// library recompresses is rebuilt by djxl, and what cjxl recompresses is rebuilt by the library. The library refuses
    /// nothing that cjxl recompresses, and recompresses one file that cjxl refuses (a table slot used again for other
    /// values between two scans), which djxl rebuilds.
    /// </summary>
    [Theory]
    [MemberData(nameof(VariantNames))]
    public async Task FilesWithMovedAndRepeatedSegmentsGoThroughBothChains(string name)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var variant = CreateVariants().Single(variant => variant.Name == name);
        var directory = InteropSettings.GetArtifactsDirectory(nameof(FilesWithMovedAndRepeatedSegmentsGoThroughBothChains));
        var jpegPath = directory / (name + ".jpg");
        var libraryPath = directory / (name + ".library.jxl");
        var referencePath = directory / (name + ".cjxl.jxl");
        await File.WriteAllBytesAsync(jpegPath, variant.File, XunitCancellationToken);
        File.Delete(libraryPath);
        if (variant.IsRecompressed)
        {
            await JpegXlTranscoder.RecompressJpegAsync(jpegPath, libraryPath, cancellationToken: XunitCancellationToken);
            var rebuiltByDjxl = await jxl.ReconstructJpegAsync(libraryPath, XunitCancellationToken);
            Assert.True(variant.File.AsSpan().SequenceEqual(rebuiltByDjxl), $"{name}: djxl {jxl.Version} rebuilds {rebuiltByDjxl.Length} bytes that are not the {variant.File.Length} bytes of the JPEG file.");
        }
        else
        {
            await Assert.ThrowsAsync<UnsupportedImageFeatureException>(() => JpegXlTranscoder.RecompressJpegAsync(jpegPath, libraryPath, cancellationToken: XunitCancellationToken));
            Assert.False(File.Exists(libraryPath));
        }

        if (!variant.IsRecompressedByCjxl)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => jxl.EncodeAsync(jpegPath, referencePath, ["--lossless_jpeg=1"], XunitCancellationToken));
            return;
        }

        await jxl.EncodeAsync(jpegPath, referencePath, ["--lossless_jpeg=1"], XunitCancellationToken);
        using var rebuilt = new MemoryStream();
        Assert.True(JpegXlTranscoder.TryReconstructJpeg(await File.ReadAllBytesAsync(referencePath, XunitCancellationToken), rebuilt));
        Assert.True(variant.File.AsSpan().SequenceEqual(rebuilt.GetBuffer().AsSpan(0, (int)rebuilt.Length)), $"{name}: the library does not rebuild the JPEG file from the output of cjxl {jxl.Version}.");
    }

    public static TheoryData<string> ColorVariantNames => [.. CreateColorVariants().Select(variant => variant.Name)];

    /// <summary>
    /// Files whose JFIF segment, Adobe segment and component identifiers disagree on the colors, through both chains: djxl
    /// rebuilds what the library recompresses, the library rebuilds what cjxl recompresses, and both
    /// files have the same colors.
    /// </summary>
    [Theory]
    [MemberData(nameof(ColorVariantNames))]
    public async Task FilesWhoseColorSegmentsDisagreeGoThroughBothChains(string name)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var file = CreateColorVariants().Single(variant => variant.Name == name).File;
        var directory = InteropSettings.GetArtifactsDirectory(nameof(FilesWhoseColorSegmentsDisagreeGoThroughBothChains));
        var jpegPath = directory / (name + ".jpg");
        var libraryPath = directory / (name + ".library.jxl");
        var referencePath = directory / (name + ".cjxl.jxl");
        await File.WriteAllBytesAsync(jpegPath, file, XunitCancellationToken);
        await JpegXlTranscoder.RecompressJpegAsync(jpegPath, libraryPath, cancellationToken: XunitCancellationToken);
        var rebuiltByDjxl = await jxl.ReconstructJpegAsync(libraryPath, XunitCancellationToken);
        Assert.True(file.AsSpan().SequenceEqual(rebuiltByDjxl), $"{name}: djxl {jxl.Version} rebuilds {rebuiltByDjxl.Length} bytes that are not the {file.Length} bytes of the JPEG file.");

        await jxl.EncodeAsync(jpegPath, referencePath, ["--lossless_jpeg=1", "--jpeg_reconstruction_lfs=0"], XunitCancellationToken);
        using var rebuilt = new MemoryStream();
        Assert.True(JpegXlTranscoder.TryReconstructJpeg(await File.ReadAllBytesAsync(referencePath, XunitCancellationToken), rebuilt));
        Assert.True(file.AsSpan().SequenceEqual(rebuilt.GetBuffer().AsSpan(0, (int)rebuilt.Length)), $"{name}: the library does not rebuild the JPEG file from the output of cjxl {jxl.Version}.");

        // The same color model: another one would change the colors by more than 100. cjxl predicts the chroma from the luma,
        // whose rounding changes the decoded pixels a little
        using var fromLibrary = Image.Load<Rgb24>(await File.ReadAllBytesAsync(libraryPath, XunitCancellationToken));
        using var fromCjxl = Image.Load<Rgb24>(await File.ReadAllBytesAsync(referencePath, XunitCancellationToken));
        var expected = new byte[fromCjxl.Width * fromCjxl.Height * 3];
        var actual = new byte[fromLibrary.Width * fromLibrary.Height * 3];
        fromCjxl.Frames[0].CopyPixelBytesTo(expected);
        fromLibrary.Frames[0].CopyPixelBytesTo(actual);
        Assert.HasCount(expected.Length, actual);
        var difference = expected.Zip(actual, (a, b) => Math.Abs(a - b)).Max();
        Assert.True(difference <= 4, $"{name}: the colors of the file of the library differ by {difference} from the ones of the file of cjxl {jxl.Version}.");
    }

    private static IReadOnlyList<(string Name, byte[] File)> CreateColorVariants()
        => JpegTestVariants.CreateColorVariants(GoldenCorpus.Default.Get("jpeg/baseline-444").ReadInput());

    private static IReadOnlyList<JpegTestVariants.Variant> CreateVariants()
        => JpegTestVariants.Create(GoldenCorpus.Default.Get("jpeg/baseline-420").ReadInput(), GoldenCorpus.Default.Get("jpeg/multiscan-chroma-interleaved").ReadInput());

    /// <summary>
    /// The reconstruction data may follow the codestream, which no encoder writes: the library and jxl-oxide rebuild the
    /// same JPEG file, the one the file was made from. djxl 0.12.0 sees the data (jxlinfo reports them) and does not
    /// rebuild the file, which is why nothing is asserted on what it gives.
    /// </summary>
    [Fact]
    public async Task ReconstructionDataAfterTheCodestreamAreReadLikeJxlOxide()
    {
        var jxl = await RequiredTools.LibJxlAsync();
        var oxide = await RequiredTools.JxlOxideAsync();
        var fixture = GoldenCorpus.Default.Get("jxl/jpeg-420-reconstruction-after");
        var jpeg = GoldenCorpus.Default.Get("jpeg/ffmpeg-mjpeg-420-37x23").ReadInput();

        // The tools write next to their input: not in the corpus
        var path = InteropSettings.GetArtifactsDirectory(nameof(ReconstructionDataAfterTheCodestreamAreReadLikeJxlOxide)) / "jpeg-420-reconstruction-after.jxl";
        await File.WriteAllBytesAsync(path, fixture.ReadInput(), XunitCancellationToken);
        var info = await jxl.GetInfoAsync(path, XunitCancellationToken);
        Assert.True(info.HasJpegReconstruction);
        Assert.Equal("jbrd", info.Boxes[^1].Type);

        var rebuiltByOxide = await oxide.TryReconstructJpegAsync(path, XunitCancellationToken);
        Assert.NotNull(rebuiltByOxide);
        Assert.True(jpeg.AsSpan().SequenceEqual(rebuiltByOxide), $"jxl-oxide {oxide.Version} rebuilds {rebuiltByOxide.Length} bytes that are not the {jpeg.Length} bytes of the JPEG file.");

        using var rebuilt = new MemoryStream();
        Assert.True(JpegXlTranscoder.TryReconstructJpeg(fixture.ReadInput(), rebuilt));
        Assert.True(jpeg.AsSpan().SequenceEqual(rebuilt.GetBuffer().AsSpan(0, (int)rebuilt.Length)), "The library does not rebuild the JPEG file.");
    }

    /// <summary>
    /// Files with what an encoder is free to write and a decoder must give back, through both chains: runs of blocks
    /// without coefficient that stop early (the reset points of the reconstruction data), and runs of sixteen zeros
    /// before the end of a block (its extra zero runs), in one scan and in several, where the order of the two lists in
    /// the reconstruction data shows.
    /// </summary>
    [Theory]
    [InlineData("gray", false, 0, 1)]
    [InlineData("444", false, 0, 2)]
    [InlineData("420", false, 0, 1)]
    [InlineData("gray", true, 1, 0)]
    [InlineData("444", true, 1, 0)]
    [InlineData("420", true, 3, 0)]
    [InlineData("gray", true, 0, 2)]
    [InlineData("444", true, 3, 2)]
    [InlineData("422", true, 2, 1)]
    [InlineData("420", true, 1, 3)]
    public async Task FilesWithRedundantSymbolsGoThroughBothChains(string sampling, bool progressive, int maxEndOfBandRun, int zeroRuns)
    {
        var jxl = await RequiredTools.LibJxlAsync();
        (int H, int V)[] factors = sampling switch
        {
            "gray" => [(1, 1)],
            "444" => [(1, 1), (1, 1), (1, 1)],
            "420" => [(2, 2), (1, 1), (1, 1)],
            _ => [(2, 1), (1, 1), (1, 1)],
        };

        // Few coefficients: blocks without any, and blocks that end with more than sixteen zeros
        var image = JpegTestImage.CreateRandom(72, 56, factors, seed: factors.Length + maxEndOfBandRun + (zeroRuns * 4), acDensity: 0.06, dcOnlyProbability: 0.4);
        var components = string.Join(',', Enumerable.Range(0, factors.Length));
        var script = new List<string> { $"{components}: 0 0 0 1" };
        for (var c = 0; c < factors.Length; c++)
        {
            script.AddRange([$"{c}: 1 5 0 2", $"{c}: 6 63 0 1", $"{c}: 1 5 2 1", $"{c}: 1 63 1 0"]);
        }

        script.Add($"{components}: 0 0 1 0");
        var progression = progressive ? JpegTestProgressiveScan.ParseScript(string.Join("; ", script)) : null;
        var plain = image.Encode(new JpegTestEncodeOptions { Progression = progression });
        var jpeg = image.Encode(new JpegTestEncodeOptions { Progression = progression, MaxEndOfBandRun = maxEndOfBandRun == 0 ? 0x7FFF : maxEndOfBandRun, ZeroRunsBeforeEndOfBlock = zeroRuns });
        Assert.False(plain.AsSpan().SequenceEqual(jpeg), "The file has no redundant symbol: it tests nothing.");

        var directory = InteropSettings.GetArtifactsDirectory(nameof(FilesWithRedundantSymbolsGoThroughBothChains));
        var name = $"{sampling}-{(progressive ? "progressive" : "sequential")}-eob{maxEndOfBandRun}-zrl{zeroRuns}";
        var jpegPath = directory / (name + ".jpg");
        var libraryPath = directory / (name + ".library.jxl");
        var referencePath = directory / (name + ".cjxl.jxl");
        await File.WriteAllBytesAsync(jpegPath, jpeg, XunitCancellationToken);

        File.Delete(libraryPath);
        await JpegXlTranscoder.RecompressJpegAsync(jpegPath, libraryPath, cancellationToken: XunitCancellationToken);
        var rebuiltByDjxl = await jxl.ReconstructJpegAsync(libraryPath, XunitCancellationToken);
        Assert.True(jpeg.AsSpan().SequenceEqual(rebuiltByDjxl), $"{name}: djxl {jxl.Version} rebuilds {rebuiltByDjxl.Length} bytes that are not the {jpeg.Length} bytes of the JPEG file.");

        await jxl.EncodeAsync(jpegPath, referencePath, ["--lossless_jpeg=1"], XunitCancellationToken);
        using var rebuilt = new MemoryStream();
        Assert.True(JpegXlTranscoder.TryReconstructJpeg(await File.ReadAllBytesAsync(referencePath, XunitCancellationToken), rebuilt));
        Assert.True(jpeg.AsSpan().SequenceEqual(rebuilt.GetBuffer().AsSpan(0, (int)rebuilt.Length)), $"{name}: the library does not rebuild the JPEG file from the output of cjxl {jxl.Version}.");
    }

    private static Image CreateImage(JpegXlPattern pattern)
    {
        Assert.Equal(255, pattern.MaxValue);
        var bytes = new byte[pattern.Samples.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)pattern.Samples[i];
        }

        return pattern.Channels switch
        {
            1 => Image.ImportPixelBytes<Gray8>(bytes, pattern.Width, pattern.Height),
            3 => Image.ImportPixelBytes<Rgb24>(bytes, pattern.Width, pattern.Height),
            _ => throw new ArgumentException("The pattern has no pixel format a JPEG file stores.", nameof(pattern)),
        };
    }
}
