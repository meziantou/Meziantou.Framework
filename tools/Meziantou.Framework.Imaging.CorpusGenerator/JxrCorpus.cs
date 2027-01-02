using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.CorpusGenerator.Infrastructure;
using Meziantou.Framework.Imaging.TestHarness.Dng;
using Meziantou.Framework.Imaging.TestHarness.ExternalTools;
using Meziantou.Framework.Imaging.TestHarness.JpegXr;
using Meziantou.Prebuilt;

namespace Meziantou.Framework.Imaging.CorpusGenerator;

/// <summary>
/// Generates the JPEG XR fixtures of the golden corpus (tests/Meziantou.Framework.Imaging.Fixtures/jxr, invalid/jxr and
/// limit/jxr entries). This generator is the reviewed, reproducible recipe of every committed JPEG XR fixture. It is NEVER
/// run by the tests and does not use the library under test.
/// <para>
/// The valid files are written by <c>JxrEncApp</c> of jxrlib, the reference implementation of Microsoft, from patterns; the
/// ones with metadata, or with the version 0 of the container, are a codestream of the tool in a container assembled by
/// <see cref="JpegXrFileBuilder"/> (test harness). The reference of a lossless file is its pattern, which <c>JxrDecApp</c>
/// must give back. The reference of a lossy file is what <c>JxrDecApp</c> decodes.
/// </para>
/// <para>
/// Every valid file is also decoded by the Windows Imaging Component (WIC) of Windows 11, which does not run on the other
/// systems: <see cref="WicSamples"/> has the SHA-256 of the samples it gave, and the generator checks that the reference has
/// the same one (<see cref="WicDifferences"/> has the files whose chroma is interpolated, which differ). WIC and jxrlib have the same author, so for the lossy files this check is not fully independent.
/// </para>
/// Malformed and unsupported files are codestreams of <see cref="JpegXrCodestreamBuilder"/> with one defect each.
/// It only replaces the JPEG XR entries of tests/Meziantou.Framework.Imaging.Fixtures/manifest.json (format "jxr") and their
/// files, and keeps every other entry and file unchanged.
/// Usage (from the repository root):
///     dotnet run --project tools/Meziantou.Framework.Imaging.CorpusGenerator -- jxr
///     dotnet run --project tools/Meziantou.Framework.Imaging.CorpusGenerator -- jxr --write
/// Requirements: JxrEncApp, JxrDecApp and FFmpeg from the meziantou/prebuilt release pinned by the Meziantou.Prebuilt package. Any OS.
/// </summary>
internal static class JxrCorpus
{
    public const string ScriptPath = "tools/Meziantou.Framework.Imaging.CorpusGenerator/JxrCorpus.cs";

    private const string WicDecoder = "Windows Imaging Component, Windows 11 (BitmapDecoder.Frames[0].CopyPixels)";

    // The jxrlib version of the tools of the pinned meziantou/prebuilt release
    private const string PinnedJxrlib = "1.1+f752187";

    private const ushort TagPixelFormat = 0xBC01;
    private const ushort TagSpatialTransform = 0xBC02;
    private const ushort TagImageWidth = 0xBC80;
    private const ushort TagImageHeight = 0xBC81;
    private const ushort TagHorizontalResolution = 0xBC82;
    private const ushort TagVerticalResolution = 0xBC83;
    private const ushort TagImageOffset = 0xBCC0;
    private const ushort TagImageByteCount = 0xBCC1;

    /// <summary>The SHA-256 of the samples WIC gives for each valid file (BitmapDecoder.Frames[0].CopyPixels with IgnoreColorProfile, in the pixel format of the file). WIC turns the pixels of a file with an orientation.</summary>
    private static readonly Dictionary<string, string> WicSamples = new(StringComparer.Ordinal)
    {
        ["gray8"] = "8ff58f48aa7f16cc6add2726b0ef90015145f649716ecea40f83d9a2e95750f5",
        ["gray16"] = "375940bd5aec0c2f820b290493069fe654085578a91f968a91ae114b17049eab",
        ["gray-half"] = "6b8c038e0872852f18686576537d01335f06329f367438b6eb6fd0a9a29a445e",
        ["gray-fixed16"] = "c4586016bc730fc986d8cbd2fc8d40a60ccf49235cb4ae0034df8da9421bef46",
        ["rgb8"] = "6bf40c5318bfbb8e06c3bc9df827588e849ec61dcbe6ef8841b02101381de049",
        ["rgb8-spatial"] = "6bf40c5318bfbb8e06c3bc9df827588e849ec61dcbe6ef8841b02101381de049",
        ["rgb8-overlap-0"] = "6bf40c5318bfbb8e06c3bc9df827588e849ec61dcbe6ef8841b02101381de049",
        ["rgb8-overlap-2"] = "6bf40c5318bfbb8e06c3bc9df827588e849ec61dcbe6ef8841b02101381de049",
        ["rgb8-tiles"] = "473bd8e19f78cb0b969ea5a6ba7b41b41d64fe431d50996a7d69db8f93b1c803",
        ["rgb8-tiles-spatial"] = "473bd8e19f78cb0b969ea5a6ba7b41b41d64fe431d50996a7d69db8f93b1c803",
        ["rgb8-1x1"] = "4018ffcb6285d428401f78382b03788ba93d2c7a272d98b0defed5db6e719a89",
        ["rgb16"] = "54571cb1a48b41df2ca090ea017bf4fe2da9bd395e63f6845e93669a1b0e2c86",
        ["rgb-half"] = "5daba1cdf7bed8f8b71baa2473dd3bd96124f013607d1b8c1d8a745d7bf4b215",
        ["rgb-fixed16"] = "67cd50ab025b82d5fa5cbfb2629f375ba07ac0d3169ac6b86247475918488b85",
        ["bgra8-planar-alpha"] = "69f66ead197c98a6654128632f6d1ea1efc51a7ac3e88020372db9a0599ea5ea",
        ["bgra8-alpha-plane"] = "69f66ead197c98a6654128632f6d1ea1efc51a7ac3e88020372db9a0599ea5ea",
        ["rgba16"] = "0e34b8530bc0fb7ebd43e43968c11d182701c6fe2a9cc5a981b860b2594b4961",
        ["rgba-half"] = "737d3ef83e5f220ad3400da734b08c4af80813121f58798a57377ef47477e700",
        ["gray8-lossy"] = "ee8cf34054125d8aef5cca2e06e9cffe370e93d31dba19494e2f64e1781594fa",
        ["rgb8-lossy-444"] = "80db203e33752dfee613fb47f7a0f729961589541aa0e48e296e39b8b55833b6",
        ["rgb8-lossy-luma-only"] = "8001171721dac43887c049843324140d39f39afae549ebf525f504cecfe61ad1",
        ["rgb8-lossy-no-flexbits"] = "05e561055746bef8326bb1d7de2d826c92d3892934b63dca856025090f0def22",
        ["rgb8-lossy-no-highpass"] = "016b1455192148141ac6afc7580015159affd6eba60d685b2c8102faf0a30e6e",
        ["rgb8-lossy-dc-only"] = "aeb0e5864ea6adc1d754883e00bacd674c68a92869c0a38e8c83d72622d1a4b0",
        ["rgb8-lossy-trimmed-flexbits"] = "e763046bee9f3fd5581da2752bba9bbdb72ea944b17bc949985fa288e644d666",
        ["rgb16-lossy"] = "5264f4b5a784d0bb853268818d206f1e8685accfdc98017cd658730e56b02b59",
        ["bgra8-lossy"] = "5737e1ec6a24a3be28adcd8bf0ef172bf2bc20e731ecab35f24b30db82e3d786",
        ["gray-float"] = "6b5c6ebc194a60847d9d88449bb688403994ef30a1bbca9bfe64d3cad6bacbdc",
        ["rgba-half-lossy"] = "554f3b4caccb9f13aba9f8721015f07b6fc3d6a59116cf9a742f1316d64eb494",
        ["rgba-float"] = "9c8520c456e543e512b6a07a4c2e8e422b541b534e19c118ec6ea935b702dc64",
        ["container-version-0"] = "bbb4dfe70f5d0d4e616d9f4feb2e40a77fcc40c2412b092571ae7873014c319d",
        ["resolution"] = "bbb4dfe70f5d0d4e616d9f4feb2e40a77fcc40c2412b092571ae7873014c319d",
        ["icc-profile"] = "bbb4dfe70f5d0d4e616d9f4feb2e40a77fcc40c2412b092571ae7873014c319d",
        ["xmp"] = "bbb4dfe70f5d0d4e616d9f4feb2e40a77fcc40c2412b092571ae7873014c319d",
        ["orientation-6"] = "f857be566c2b0d18cb36213ea5490c0fee259d2c174da1dfbdea25af1d35860b",
    };

    /// <summary>The largest and the mean differences between the reference and the samples WIC gives, for the files whose chroma is interpolated.</summary>
    private static readonly Dictionary<string, (int Maximum, double Mean)> WicDifferences = new(StringComparer.Ordinal)
    {
        ["rgb8-lossy-422"] = (12, 1.5173),
        ["rgb8-lossy-420"] = (12, 1.6695),
        ["rgb8-lossy-420-overlap-2"] = (13, 1.5084),
    };

    private static bool IsJxrFixture(Obj fixture) => (string?)fixture["format"] == "jxr";

    public static int Run(GeneratorOptions options)
    {
        var tools = new JxrTools(options.AcceptToolVersions);
        return CorpusDriver.Run(options, "mfi-jxr-corpus-", output => Generate(output, tools),
            (fixtures, files, bytes) => $"{fixtures} JPEG XR fixtures; corpus: {files} files, {bytes} bytes",
            "The committed JPEG XR fixtures are reproducible.");
    }

    private static int Generate(FullPath outDir, JxrTools tools)
    {
        List<Obj> fixtures;
        using (var corpus = new Corpus<JxrTools>(outDir, tools, ScriptPath))
        {
            BuildLossless(corpus);
            BuildLossy(corpus);
            BuildContainers(corpus);
            BuildInvalid(corpus);
            BuildUnsupported(corpus);
            BuildLimits(corpus);
            fixtures = corpus.Fixtures;
        }

        foreach (var fixture in fixtures)
            Py.Assert(IsJxrFixture(fixture), (string?)fixture["id"]);

        CorpusDriver.MergeIntoCommittedManifest(outDir, fixtures, IsJxrFixture);
        return fixtures.Count;
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Fixtures
    // -----------------------------------------------------------------------------------------------------------------

    private static void BuildLossless(Corpus<JxrTools> c)
    {
        const string Function = nameof(BuildLossless);
        foreach (var (name, format, width, height, options, description) in new (string, JxrSampleFormat, int, int, string[], string)[]
        {
            ("gray8", JxrSampleFormat.Gray8, 33, 17, ["-l", "1"], "8-bit gray samples"),
            ("gray16", JxrSampleFormat.Gray16, 21, 18, ["-l", "1"], "16-bit gray samples"),
            ("gray-half", JxrSampleFormat.GrayHalf, 21, 18, ["-l", "1"], "half-precision gray samples"),
            ("gray-fixed16", JxrSampleFormat.GrayFixed16, 21, 18, ["-l", "1"], "gray samples in 2.13 fixed point"),
            ("rgb8", JxrSampleFormat.Rgb24, 37, 21, ["-l", "1"], "8-bit RGB samples"),
            ("rgb8-spatial", JxrSampleFormat.Rgb24, 37, 21, ["-l", "1", "-f"], "8-bit RGB samples in spatial order"),
            ("rgb8-overlap-0", JxrSampleFormat.Rgb24, 37, 21, ["-l", "0"], "8-bit RGB samples without overlap filter"),
            ("rgb8-overlap-2", JxrSampleFormat.Rgb24, 37, 21, ["-l", "2"], "8-bit RGB samples with two levels of overlap filters"),
            ("rgb8-tiles", JxrSampleFormat.Rgb24, 67, 50, ["-l", "2", "-V", "1", "2", "-H", "1"], "8-bit RGB samples in six tiles, whose bands are separate"),
            ("rgb8-tiles-spatial", JxrSampleFormat.Rgb24, 67, 50, ["-l", "1", "-f", "-V", "1", "2", "-H", "1"], "8-bit RGB samples in six tiles in spatial order"),
            ("rgb8-1x1", JxrSampleFormat.Rgb24, 1, 1, ["-l", "1"], "one pixel of 8-bit RGB samples"),
            ("rgb16", JxrSampleFormat.Rgb48, 21, 18, ["-l", "1"], "16-bit RGB samples"),
            ("rgb-half", JxrSampleFormat.RgbHalf, 21, 18, ["-l", "1"], "half-precision RGB samples"),
            ("rgb-fixed16", JxrSampleFormat.RgbFixed16, 21, 18, ["-l", "1"], "RGB samples in 2.13 fixed point"),
            ("bgra8-planar-alpha", JxrSampleFormat.Bgra32, 21, 18, ["-l", "1", "-a", "2"], "8-bit BGRA samples, the alpha in its own codestream"),
            ("bgra8-alpha-plane", JxrSampleFormat.Bgra32, 21, 18, ["-l", "1", "-a", "3"], "8-bit BGRA samples, the alpha in a plane of the codestream"),
            ("rgba16", JxrSampleFormat.Rgba64, 21, 18, ["-l", "1", "-a", "2"], "16-bit RGBA samples, the alpha in its own codestream"),
            ("rgba-half", JxrSampleFormat.RgbaHalf, 21, 18, ["-l", "1", "-a", "2"], "half-precision RGBA samples, the alpha in its own codestream"),
        })
        {
            var samples = Pattern(format, width, height);
            var (data, command) = Encode(c, name, format, samples, width, height, options);
            AddValid(c, name, Function, data, format, samples, width, height, isLossless: true, $"Lossless: {description}.", Features(format, options), command);
        }
    }

    private static void BuildLossy(Corpus<JxrTools> c)
    {
        const string Function = nameof(BuildLossy);
        foreach (var (name, format, width, height, options, description) in new (string, JxrSampleFormat, int, int, string[], string)[]
        {
            ("gray8-lossy", JxrSampleFormat.Gray8, 37, 21, ["-q", "60", "-l", "1"], "8-bit gray samples"),
            ("rgb8-lossy-444", JxrSampleFormat.Rgb24, 50, 35, ["-q", "60", "-d", "3", "-l", "1"], "8-bit RGB samples, chroma 4:4:4"),
            ("rgb8-lossy-422", JxrSampleFormat.Rgb24, 50, 35, ["-q", "60", "-d", "2", "-l", "1"], "8-bit RGB samples, chroma 4:2:2"),
            ("rgb8-lossy-420", JxrSampleFormat.Rgb24, 50, 35, ["-q", "60", "-d", "1", "-l", "1"], "8-bit RGB samples, chroma 4:2:0"),
            ("rgb8-lossy-420-overlap-2", JxrSampleFormat.Rgb24, 67, 50, ["-q", "90", "-d", "1", "-l", "2", "-f", "-V", "1", "2", "-H", "1"], "8-bit RGB samples, chroma 4:2:0, two levels of overlap filters, six tiles in spatial order"),
            ("rgb8-lossy-luma-only", JxrSampleFormat.Rgb24, 37, 21, ["-q", "60", "-d", "0", "-l", "1"], "8-bit RGB samples whose chroma is dropped"),
            ("rgb8-lossy-no-flexbits", JxrSampleFormat.Rgb24, 50, 35, ["-q", "20", "-d", "3", "-l", "1", "-s", "1"], "8-bit RGB samples without flexbits"),
            ("rgb8-lossy-no-highpass", JxrSampleFormat.Rgb24, 50, 35, ["-q", "20", "-d", "3", "-l", "1", "-s", "2"], "8-bit RGB samples without the high-pass band"),
            ("rgb8-lossy-dc-only", JxrSampleFormat.Rgb24, 50, 35, ["-q", "20", "-d", "3", "-l", "1", "-s", "3"], "8-bit RGB samples with the DC band only"),
            ("rgb8-lossy-trimmed-flexbits", JxrSampleFormat.Rgb24, 50, 35, ["-q", "10", "-d", "3", "-l", "1", "-F", "3"], "8-bit RGB samples with 3 trimmed flexbits"),
            ("rgb16-lossy", JxrSampleFormat.Rgb48, 37, 21, ["-q", "60", "-d", "3", "-l", "1"], "16-bit RGB samples"),
            ("bgra8-lossy", JxrSampleFormat.Bgra32, 37, 21, ["-q", "60", "-d", "3", "-l", "1", "-a", "2"], "8-bit BGRA samples"),
            ("gray-float", JxrSampleFormat.GrayFloat, 37, 21, ["-q", "20", "-l", "1"], "single-precision gray samples"),
            ("rgba-half-lossy", JxrSampleFormat.RgbaHalf, 37, 21, ["-q", "20", "-d", "3", "-l", "1", "-a", "2"], "half-precision RGBA samples"),
            ("rgba-float", JxrSampleFormat.RgbaFloat, 37, 21, ["-q", "20", "-d", "3", "-l", "1", "-a", "2"], "single-precision RGBA samples"),
        })
        {
            var (data, command) = Encode(c, name, format, Pattern(format, width, height), width, height, options);
            var reference = Decode(c, name, data, format, width, height);
            AddValid(c, name, Function, data, format, reference, width, height, isLossless: false, $"Lossy: {description}.", Features(format, options), command);
        }
    }

    private static void BuildContainers(Corpus<JxrTools> c)
    {
        const string Function = nameof(BuildContainers);
        var samples = Pattern(JxrSampleFormat.Rgb24, 21, 18);
        var (source, command) = Encode(c, "container", JxrSampleFormat.Rgb24, samples, 21, 18, ["-l", "1"]);
        var icc = CommonCorpus.IccProfile("RGB ");
        var xmp = Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"/></x:xmpmeta>");
        foreach (var (name, description, feature, edit) in new (string, string, string, Action<JpegXrFileBuilder>)[]
        {
            ("container-version-0", "the version 0 of the container, the one of HD Photo", "jxr.container-version=0", builder => builder.Version = 0),
            ("resolution", "a resolution of 300 by 150 pixels per inch", "jxr.resolution", builder => builder.SetSingle(TagHorizontalResolution, 300).SetSingle(TagVerticalResolution, 150)),
            ("orientation-6", "the spatial transformation 4, a clockwise rotation of 90 degrees", "jxr.orientation", builder => builder.SetUInt32(TagSpatialTransform, 4)),
            ("icc-profile", "an RGB ICC profile", "jxr.icc", builder => builder.Set(34675, 7, (uint)icc.Length, icc)),
            ("xmp", "an XMP packet", "jxr.xmp", builder => builder.Set(700, 1, (uint)xmp.Length, xmp)),
        })
        {
            var builder = Rebuild(source);
            edit(builder);
            AddValid(c, name, Function, builder.Build(), JxrSampleFormat.Rgb24, samples, 21, 18, isLossless: true, $"Lossless: 8-bit RGB samples, in a container with {description}.", [.. Features(JxrSampleFormat.Rgb24, ["-l", "1"]), feature], command, orientation: name == "orientation-6" ? 6 : 1, iccLabel: name == "icc-profile" ? "rgb" : "none");
        }
    }

    private static void BuildInvalid(Corpus<JxrTools> c)
    {
        const string Function = nameof(BuildInvalid);
        Add("overlap-3", "OVERLAP_MODE 3, which is reserved.", codestream => codestream.Overlap = 3);
        Add("color-format-9", "OUTPUT_CLR_FMT 9, which is reserved.", codestream => codestream.ColorFormat = 9);
        Add("bit-depth-5", "OUTPUT_BITDEPTH 5, which is reserved.", codestream => codestream.BitDepth = 5);
        Add("bands-4", "BANDS_PRESENT 4, which is reserved.", codestream => codestream.Plane.Bands = 4);
        Add("no-index-table", "Two tiles without the index table that locates them.", codestream => codestream.HasIndexTable = false);
        Add("index-table-start-code", "An index table that starts with the code 2.", codestream => codestream.IndexTableStartCode = 2);
        Add("index-table-offset", "An index table that locates the second tile 100,000 bytes after the first one.", codestream => codestream.EditOffsets = offsets => offsets[1] = 100_000);
        Add("tile-start-code", "An index table that locates the second tile one byte too far, where it has no start code.", codestream => codestream.EditOffsets = offsets => offsets[1]++);
        Add("tiles-wider-than-image", "A column of tiles as wide as the image, before another one.", codestream => codestream.TileWidths[0] = 2);
        Add("no-pixel-format", "No PIXEL_FORMAT tag.", edit: null, builder => builder.Remove(TagPixelFormat));
        Add("no-image-offset", "No IMAGE_OFFSET tag.", edit: null, builder => builder.Remove(TagImageOffset));
        Add("no-image-byte-count", "No IMAGE_BYTE_COUNT tag.", edit: null, builder => builder.Remove(TagImageByteCount));
        Add("pixel-format-mismatch", "The pixel format is 24bppRGB and the codestream has one component.", edit: null, builder => SetPixelFormat(builder, 0x0D));
        Add("codestream-signature", "A codestream that does not start with WMPHOTO.", edit: null, builder => builder.Image[3] = (byte)'X');

        var (data, _) = Encode(c, "truncated", JxrSampleFormat.Rgb24, Pattern(JxrSampleFormat.Rgb24, 37, 21), 37, 21, ["-l", "1", "-f"]);
        AddError(c, "invalid", "truncated-samples", Function, data[..(data.Length * 2 / 3)], Invalid(), "The file ends in the middle of its samples.");

        void Add(string name, string notes, Action<JpegXrCodestreamBuilder>? edit, Action<JpegXrFileBuilder>? editFile = null)
        {
            var codestream = TwoTiles();
            edit?.Invoke(codestream);
            var builder = TwoTilesFile(codestream);
            editFile?.Invoke(builder);
            AddError(c, "invalid", name, Function, builder.Build(), Invalid(), notes);
        }
    }

    private static void BuildUnsupported(Corpus<JxrTools> c)
    {
        const string Function = nameof(BuildUnsupported);
        Add("codestream-version-2", "JPEG XR codestream version: 2", "The version 2 of the codestream.", codestream => codestream.Version = 2);
        Add("codestream-subversion-2", "JPEG XR codestream subversion: 2", "The subversion 2 of the codestream.", codestream => codestream.Subversion = 2);
        Add("tile-stretching", "JPEG XR tile stretching", "TILING_STRETCHING_FLAG, which is reserved.", codestream => codestream.TileStretching = true);
        Add("cmyk-alpha", "JPEG XR pixel format: 6fddc324-4e03-4bfe-b185-3d77768dc92c", "The pixel format 40bppCMYKAlpha.", edit: null, builder => SetPixelFormat(builder, 0x2C));
        Add("three-channels", "JPEG XR pixel format: 6fddc324-4e03-4bfe-b185-3d77768dc920", "The pixel format 24bpp3Channels, whose channels have no color.", edit: null, builder => SetPixelFormat(builder, 0x20));

        void Add(string name, string feature, string notes, Action<JpegXrCodestreamBuilder>? edit, Action<JpegXrFileBuilder>? editFile = null)
        {
            var codestream = TwoTiles();
            edit?.Invoke(codestream);
            var builder = TwoTilesFile(codestream);
            editFile?.Invoke(builder);
            AddError(c, "unsupported", name, Function, builder.Build(), new Obj { ["exception"] = "UnsupportedImageFeatureException", ["format"] = "JpegXr", ["feature"] = feature }, notes);
        }
    }

    private static void BuildLimits(Corpus<JxrTools> c)
    {
        const string Function = nameof(BuildLimits);
        var data = TwoTilesFile(TwoTiles()).Build();
        Add("width-over-limit", "Width", "MaxWidth", 31, "The image has 32 columns.", data);
        Add("height-over-limit", "Height", "MaxHeight", 15, "The image has 16 rows.", data);
        Add("frame-pixels-over-limit", "FramePixels", "MaxFramePixels", 511, "The image has 512 pixels.", data);
        var xmp = Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">" + new string(' ', 2000) + "</x:xmpmeta>");
        Add("metadata-bytes-over-limit", "MetadataBytes", "MaxMetadataBytes", 1000, "An XMP packet of more than 2,000 bytes.", TwoTilesFile(TwoTiles()).Set(700, 1, (uint)xmp.Length, xmp).Build());

        void Add(string name, string kind, string property, int limit, string notes, byte[] file)
            => AddError(c, "limit", name, Function, file, new Obj { ["exception"] = "ImageResourceLimitException", ["limitKind"] = kind }, notes, new Obj { ["limits"] = new Obj { [property] = limit } });
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Files
    // -----------------------------------------------------------------------------------------------------------------

    /// <summary>A gray image of 32x16 pixels, two tiles of a flat color.</summary>
    private static JpegXrCodestreamBuilder TwoTiles()
    {
        var builder = new JpegXrCodestreamBuilder { Width = 32, Height = 16 };
        builder.TileWidths.Add(1);
        return builder.AddTile(10).AddTile(20);
    }

    private static JpegXrFileBuilder TwoTilesFile(JpegXrCodestreamBuilder codestream)
        => new JpegXrFileBuilder(0x08, codestream.Build()).SetUInt32(TagImageWidth, 32).SetUInt32(TagImageHeight, 16);

    private static void SetPixelFormat(JpegXrFileBuilder builder, byte last) => builder.SetPixelFormat(new Guid("6fddc324-4e03-4bfe-b185-3d77768dc900"), last);

    /// <summary>A container with the pixel format and the codestream of a file of JxrEncApp.</summary>
    private static JpegXrFileBuilder Rebuild(byte[] data)
    {
        var file = new TiffFile(data);
        var directory = file.ReadDirectory(file.FirstDirectory);
        var image = data.AsSpan((int)directory.Number(TagImageOffset), (int)directory.Number(TagImageByteCount)).ToArray();

        // WIC needs the size of the image in the container too
        return new JpegXrFileBuilder(directory.Bytes(TagPixelFormat)[15], image)
            .SetUInt32(TagImageWidth, (uint)directory.Number(TagImageWidth))
            .SetUInt32(TagImageHeight, (uint)directory.Number(TagImageHeight));
    }

    private static (byte[] Data, string Command) Encode(Corpus<JxrTools> c, string name, JxrSampleFormat format, byte[] samples, int width, int height, string[] options)
    {
        var path = c.Scratch / (name + ".jxr");
        c.Tools.Jxr.EncodeAsync(format, samples, width, height, path, options, CancellationToken.None).GetAwaiter().GetResult();
        return (File.ReadAllBytes(path), string.Create(CultureInfo.InvariantCulture, $"JxrEncApp -i {{pattern}} -o {{output}} -c {(int)format} {string.Join(' ', options)}"));
    }

    private static byte[] Decode(Corpus<JxrTools> c, string name, byte[] data, JxrSampleFormat format, int width, int height)
    {
        var path = c.Scratch / (name + "-check.jxr");
        File.WriteAllBytes(path, data);
        return c.Tools.Jxr.DecodeAsync(path, format, width, height, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>A wave in each channel with a sharp edge and some seeded noise, over most of the range of the samples.</summary>
    private static byte[] Pattern(JxrSampleFormat format, int width, int height)
    {
        var (count, bits) = JxrTool.GetLayout(format);
        var random = new PyRandom((width * 1000) + height);
        var result = new byte[width * height * count * bits / 8];
        for (var i = 0; i < width * height * count; i++)
        {
            var (x, y, channel) = (i / count % width, i / count / width, i % count);

            // In 1/4096, from integers only for the noise and the edge: the same samples on every system
            var wave = Py.Round(1400 * Math.Sin((x * 0.21 * (channel + 1)) + (y * 0.13)));
            var value = (int)Math.Clamp(2048 + wave + (x > width / 2 ? 500 : 0) + random.RandInt(-90, 90), 0, 4095);
            var destination = result.AsSpan(i * bits / 8);
            switch (format)
            {
                case JxrSampleFormat.Gray8 or JxrSampleFormat.Rgb24 or JxrSampleFormat.Bgra32:
                    destination[0] = (byte)(value / 16);
                    break;
                case JxrSampleFormat.Gray16 or JxrSampleFormat.Rgb48 or JxrSampleFormat.Rgba64:
                    BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)((value * 16) + (i % 16)));
                    break;
                case JxrSampleFormat.GrayFixed16 or JxrSampleFormat.RgbFixed16:
                    BinaryPrimitives.WriteInt16LittleEndian(destination, (short)((value * 4) - 2048));
                    break;
                case JxrSampleFormat.GrayHalf or JxrSampleFormat.RgbHalf or JxrSampleFormat.RgbaHalf:
                    // The alpha is between 0 and 1, the colors can be negative or above 1
                    BinaryPrimitives.WriteHalfLittleEndian(destination, channel == 3 ? (Half)(value / 4096f) : (Half)((value - 512) / 1024f));
                    break;
                default:
                    BinaryPrimitives.WriteSingleLittleEndian(destination, channel == 3 ? value / 4096f : (value - 512) / 1024f);
                    break;
            }
        }

        return result;
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Entries
    // -----------------------------------------------------------------------------------------------------------------

    private static List<string> Features(JxrSampleFormat format, string[] options)
    {
        string? Get(string name) => Array.IndexOf(options, name) is var index and >= 0 ? options[index + 1] : null;
        var features = new List<string>
        {
            "jxr.samples=" + format switch
            {
                JxrSampleFormat.Gray8 => "gray8",
                JxrSampleFormat.Gray16 => "gray16",
                JxrSampleFormat.GrayFixed16 => "gray-fixed16",
                JxrSampleFormat.GrayHalf => "gray-half",
                JxrSampleFormat.GrayFloat => "gray-float",
                JxrSampleFormat.Rgb24 => "rgb8",
                JxrSampleFormat.Rgb48 => "rgb16",
                JxrSampleFormat.RgbFixed16 => "rgb-fixed16",
                JxrSampleFormat.RgbHalf => "rgb-half",
                JxrSampleFormat.Bgra32 => "bgra8",
                JxrSampleFormat.Rgba64 => "rgba16",
                JxrSampleFormat.RgbaHalf => "rgba-half",
                _ => "rgba-float",
            },
            "jxr.order=" + (Array.IndexOf(options, "-f") >= 0 ? "spatial" : "frequency"),
            "jxr.overlap=" + Get("-l"),
            "jxr.compression=" + (Get("-q") is null ? "lossless" : "lossy"),
        };
        if (Get("-d") is { } subsampling)
        {
            features.Add("jxr.chroma=" + (subsampling switch { "0" => "400", "1" => "420", "2" => "422", _ => "444" }));
        }

        if (Get("-s") is { } bands)
        {
            features.Add("jxr.bands=" + (bands switch { "1" => "no-flexbits", "2" => "no-highpass", _ => "dc-only" }));
        }

        if (Get("-a") is { } alpha)
        {
            features.Add("jxr.alpha=" + (alpha == "3" ? "plane" : "codestream"));
        }

        if (Get("-F") is not null)
        {
            features.Add("jxr.trimmed-flexbits");
        }

        if (Get("-V") is not null)
        {
            features.Add("jxr.tiles");
        }

        return features;
    }

    private static void AddValid(Corpus<JxrTools> c, string name, string function, byte[] data, JxrSampleFormat format, byte[] samples, int width, int height, bool isLossless, string description, List<string> features, string command, int orientation = 1, string iccLabel = "none")
    {
        var fixtureId = "jxr/" + name;
        var checks = new List<object?>();
        if (isLossless)
        {
            Py.Assert(Decode(c, name, data, format, width, height).AsSpan().SequenceEqual(samples), name + ": JxrDecApp gives the pattern back");
            checks.Add(Exact($"jxrlib {JxrTool.Version} (JxrDecApp)", "The samples of the pattern, exactly."));
        }

        var digest = Bytes.Sha256Hex(samples);
        if (WicSamples.TryGetValue(name, out var wic))
        {
            Py.Assert(wic == (orientation == 6 ? Bytes.Sha256Hex(RotateClockwise(samples, width, height)) : digest), $"{name}: the samples are those WIC gave");
            Py.Assert(!features.Contains("jxr.chroma=420") && !features.Contains("jxr.chroma=422"), name);
            checks.Add(Exact(WicDecoder, "Recorded: the SHA-256 of its samples is the one of the reference" + (orientation == 6 ? " turned by 90 degrees clockwise, as the file asks." : ".") + (isLossless ? "" : " WIC and jxrlib have the same author.")));
        }
        else if (WicDifferences.TryGetValue(name, out var difference))
        {
            checks.Add(new Obj
            {
                ["decoder"] = WicDecoder,
                ["result"] = "differs",
                ["maxAbsoluteError"] = difference.Maximum,
                ["meanAbsoluteError"] = difference.Mean,
                ["excludedFromTolerance"] = true,
                ["notes"] = "Recorded. WIC interpolates the chroma samples with another filter: ITU-T T.832 clause 9.10.3 leaves the filter to the decoder, and jxrlib uses the one of its example (table 180).",
            });
        }
        else
        {
            Console.Error.WriteLine($"{name}: no WIC result is recorded (reference {digest})");
        }

        var (count, _) = JxrTool.GetLayout(format);
        var isFloat = format is not (JxrSampleFormat.Gray8 or JxrSampleFormat.Gray16 or JxrSampleFormat.Rgb24 or JxrSampleFormat.Rgb48 or JxrSampleFormat.Bgra32 or JxrSampleFormat.Rgba64);
        var file = new TiffFile(data);
        var directory = file.ReadDirectory(file.FirstDirectory);
        var resolution = directory.TryNumber(TagHorizontalResolution) is { } horizontal and not 0 && directory.TryNumber(TagVerticalResolution) is { } vertical and not 0
            ? new Obj { ["horizontalDpi"] = horizontal, ["verticalDpi"] = vertical, ["encoded"] = new Obj { ["unit"] = "inch", ["x"] = (long)horizontal, ["y"] = (long)vertical } }
            : null;
        var expected = new Obj
        {
            ["width"] = width,
            ["height"] = height,
            ["pixelFormat"] = format switch
            {
                JxrSampleFormat.Gray8 => "Gray8",
                JxrSampleFormat.Gray16 => "Gray16",
                JxrSampleFormat.GrayHalf => "GrayHalf",
                JxrSampleFormat.GrayFixed16 or JxrSampleFormat.GrayFloat => "GrayFloat",
                JxrSampleFormat.Rgb24 => "Rgb24",
                JxrSampleFormat.Rgb48 => "Rgb48",
                JxrSampleFormat.Bgra32 => "Rgba32",
                JxrSampleFormat.Rgba64 => "Rgba64",
                JxrSampleFormat.RgbHalf or JxrSampleFormat.RgbaHalf => "RgbaHalf",
                _ => "RgbaFloat",
            },
            ["colorModel"] = count switch { 1 => "Grayscale", 3 => "Rgb", _ => "Rgba" },
            ["bitsPerComponent"] = JxrTool.GetLayout(format).BitsPerSample,
            ["orientation"] = orientation,
            ["iccProfile"] = iccLabel,
        };
        if (isFloat)
        {
            expected["transferFunction"] = "linear";
        }

        expected["animation"] = null;
        expected["resolution"] = resolution;
        expected["profiles"] = new Obj
        {
            ["icc"] = directory.TryBytes(34675) is { } icc ? CommonCorpus.ProfileRecord(icc) : null,
            ["exif"] = null,
            ["xmp"] = directory.TryBytes(700) is { } xmp ? CommonCorpus.ProfileRecord(xmp) : null,
        };
        expected["text"] = new List<object?>();
        expected["frameCount"] = 1;
        var buffers = new List<object?>();
        if (isFloat)
        {
            buffers.Add(Buffer(c, fixtureId, "rgbaf32le", width, height, ToFloats(format, samples), 16));
        }
        else if (format is JxrSampleFormat.Gray16 or JxrSampleFormat.Rgb48 or JxrSampleFormat.Rgba64)
        {
            buffers.Add(Buffer(c, fixtureId, "rgba16le", width, height, ToRgba(samples, count, 2), 8));
        }
        else
        {
            buffers.Add(Buffer(c, fixtureId, "rgba8", width, height, ToRgba(samples, count, 1, swap: format == JxrSampleFormat.Bgra32), 4));
        }

        if (format is JxrSampleFormat.Gray8 or JxrSampleFormat.Gray16 or JxrSampleFormat.Rgb24)
        {
            buffers.Add(Buffer(c, fixtureId, format switch { JxrSampleFormat.Gray8 => "gray8", JxrSampleFormat.Gray16 => "gray16le", _ => "rgb8" }, width, height, samples, samples.Length / (width * height)));
        }

        expected["frames"] = new List<object?> { new Obj { ["duration"] = "0/1", ["buffers"] = buffers } };
        expected["poster"] = null;
        var reference = new Obj
        {
            ["method"] = isLossless ? "hand-computed" : "decoded",
            ["description"] = description + (isLossless ? " The reference is the pattern." : $" The reference is the output of JxrDecApp (jxrlib {JxrTool.Version}).")
                + (format is JxrSampleFormat.GrayFixed16 or JxrSampleFormat.RgbFixed16 ? " A sample is divided by 8192." : ""),
        };
        if (!isLossless)
        {
            reference["decoder"] = $"jxrlib {JxrTool.Version} (JxrDecApp)";
            reference["backend"] = $"jxrlib {JxrTool.Version} (scalar transform and entropy decoder)";
            reference["command"] = string.Create(CultureInfo.InvariantCulture, $"JxrDecApp -i {{input}} -o {{output}} -c {(int)format}");
        }

        reference["crossChecks"] = checks;
        var input = c.Write(fixtureId + ".jxr", data);
        input["role"] = "encoded";
        features.Sort(StringComparer.Ordinal);
        c.Fixtures.Add(new Obj
        {
            ["id"] = fixtureId,
            ["kind"] = "valid",
            ["format"] = "jxr",
            ["input"] = input,
            ["provenance"] = c.Provenance("generated", function, new Obj { ["pattern"] = nameof(Pattern), ["width"] = width, ["height"] = height }, [$"jxrlib {JxrTool.Version} (JxrEncApp, JxrDecApp)", ToolSet.RuntimeLabel], [command]),
            ["features"] = features,
            ["reference"] = reference,
            ["expected"] = expected,
            ["comparison"] = new Obj { ["mode"] = "exact" },
        });
    }

    /// <summary>The 24-bit pixels turned by 90 degrees clockwise.</summary>
    private static byte[] RotateClockwise(byte[] samples, int width, int height)
    {
        var result = new byte[samples.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                samples.AsSpan(((y * width) + x) * 3, 3).CopyTo(result.AsSpan(((x * height) + height - 1 - y) * 3));
            }
        }

        return result;
    }

    private static Obj Exact(string decoder, string notes) => new()
    {
        ["decoder"] = decoder,
        ["result"] = "exact",
        ["maxAbsoluteError"] = 0,
        ["meanAbsoluteError"] = 0.0,
        ["notes"] = notes,
    };

    private static Obj Buffer(Corpus<JxrTools> c, string fixtureId, string layout, int width, int height, byte[] bytes, int pixelSize)
    {
        var entry = c.Write($"{fixtureId}.frame-0.{layout}.raw", bytes);
        entry["layout"] = layout;
        entry["width"] = width;
        entry["height"] = height;
        entry["rowBytes"] = width * pixelSize;
        entry["byteLength"] = bytes.Length;
        entry["alpha"] = layout.StartsWith("rgba", StringComparison.Ordinal) ? "straight" : "none";
        entry["rowOrder"] = "top-down";
        entry["compression"] = "none";
        return entry;
    }

    /// <summary>Repeats the gray samples and adds an opaque alpha to the integer samples without one.</summary>
    private static byte[] ToRgba(byte[] samples, int count, int size, bool swap = false)
    {
        var pixels = samples.Length / (count * size);
        var result = new byte[pixels * 4 * size];
        for (var i = 0; i < pixels; i++)
        {
            for (var channel = 0; channel < 4; channel++)
            {
                var destination = result.AsSpan(((i * 4) + channel) * size, size);
                if (channel == 3 && count < 4)
                {
                    destination.Fill(255);
                    continue;
                }

                var source = count == 1 ? 0 : swap && channel < 3 ? 2 - channel : channel;
                samples.AsSpan(((i * count) + source) * size, size).CopyTo(destination);
            }
        }

        return result;
    }

    private static byte[] ToFloats(JxrSampleFormat format, byte[] samples)
    {
        var (count, bits) = JxrTool.GetLayout(format);
        var pixels = samples.Length / (count * bits / 8);
        var result = new byte[pixels * 16];
        for (var i = 0; i < pixels; i++)
        {
            for (var channel = 0; channel < 4; channel++)
            {
                var value = 1f;
                if (channel < 3 || count == 4)
                {
                    var source = samples.AsSpan(((i * count) + (count == 1 ? 0 : channel)) * bits / 8);
                    value = format switch
                    {
                        JxrSampleFormat.GrayFixed16 or JxrSampleFormat.RgbFixed16 => BinaryPrimitives.ReadInt16LittleEndian(source) / 8192f,
                        _ when bits == 16 => (float)BinaryPrimitives.ReadHalfLittleEndian(source),
                        _ => BinaryPrimitives.ReadSingleLittleEndian(source),
                    };
                }

                BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan(((i * 4) + channel) * 4), value);
            }
        }

        return result;
    }

    private static void AddError(Corpus<JxrTools> c, string kind, string name, string function, byte[] data, Obj expectedError, string notes, Obj? decodeOptions = null)
    {
        var fixtureId = (kind == "limit" ? "limit/jxr/" : "invalid/jxr/") + name;
        c.AddError(fixtureId, kind, fixtureId + ".jxr", data, "jxr", c.Provenance("generated", function, null, [ToolSet.RuntimeLabel]), expectedError, decodeOptions: decodeOptions, notes: notes);
    }

    private static Obj Invalid() => new() { ["exception"] = "InvalidImageContentException", ["format"] = "JpegXr" };

    private sealed class JxrTools : ToolSet
    {
        public JxrTools(bool acceptVersions)
            : base(PrebuiltTools.Ffmpeg.GetOrDownloadAsync(CancellationToken.None).GetAwaiter().GetResult())
        {
            Jxr = JxrTool.LocateAsync(CancellationToken.None).GetAwaiter().GetResult();
            if (JxrTool.Version != PinnedJxrlib && !acceptVersions)
                throw new FatalException($"Tool versions differ from the pinned versions: jxrlib {JxrTool.Version} (pinned {PinnedJxrlib}). Review the impact and rerun with --accept-tool-versions (then update the pinned versions).");

            DisplayNames = new Dictionary<string, string>(StringComparer.Ordinal) { [Ffmpeg] = "ffmpeg", [Jxr.EncoderPath] = "JxrEncApp", [Jxr.DecoderPath] = "JxrDecApp" };
        }

        public JxrTool Jxr { get; }

        public override IReadOnlyDictionary<string, string> DisplayNames { get; }
    }
}
