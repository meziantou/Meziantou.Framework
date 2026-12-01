using System.IO.Compression;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness.Exr;
using Meziantou.Framework.Imaging.TestHarness.Radiance;
using Meziantou.Framework.Imaging.Tests;

namespace Meziantou.Framework.Imaging.FuzzTests;

/// <summary>
/// The seeds of the formats the golden corpus has no fixture of (TIFF, ICO and CUR, ANI), and of OpenEXR and Radiance HDR, whose corpus fixtures
/// <see cref="FuzzSeeds"/> adds to these: files written by the encoders of
/// the library (every compression, pixel layout and container option they have), and files assembled byte by byte by the
/// builders of the unit tests for what the encoders never write (tiles, the horizontal predictor, packed samples, signed,
/// half-precision and 24-bit floating-point samples, palette and masked DIB payloads, the sequence and rate tables of an
/// animated cursor).
/// </summary>
internal static class FuzzGeneratedSeeds
{
    public static IReadOnlyList<string> Groups { get; } = ["tiff", "ico", "ani", "exr", "hdr"];

    public static List<FuzzSeed> Get(string group) => group switch
    {
        "tiff" => GetTiffSeeds(),
        "ico" => GetIconSeeds(),
        "ani" => GetAnimatedCursorSeeds(),
        "exr" => GetOpenExrSeeds(),
        "hdr" => GetRadianceSeeds(),
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "The group has no generated seeds."),
    };

    private static List<FuzzSeed> GetTiffSeeds()
    {
        var seeds = new List<FuzzSeed>();
        using (var rgb = CreateRgb24(17, 11, salt: 1))
        {
            seeds.Add(Encode("tiff/rgb24-deflate", rgb, new TiffEncoder()));
            seeds.Add(Encode("tiff/rgb24-lzw-strips", rgb, new TiffEncoder { Compression = TiffCompression.Lzw, RowsPerStrip = 3 }));
            seeds.Add(Encode("tiff/rgb24-jpeg", rgb, new TiffEncoder { Compression = TiffCompression.Jpeg, JpegQuality = 80, JpegChromaSubsampling = JpegChromaSubsampling.Ratio420 }));
            seeds.Add(Encode("tiff/rgb24-indexed-lzw", rgb, new TiffEncoder { Compression = TiffCompression.Lzw, PixelLayout = TiffPixelLayout.Indexed }));
        }

        using (var rgba = CreateRgba32(9, 7, salt: 2))
        {
            seeds.Add(Encode("tiff/rgba32-packbits-bigendian", rgba, new TiffEncoder { Compression = TiffCompression.PackBits, BigEndian = true }));
        }

        using (var gray = CreateGray8(13, 6, salt: 3))
        {
            seeds.Add(Encode("tiff/gray8-none", gray, new TiffEncoder { Compression = TiffCompression.None }));
        }

        using (var deep = CreateRgba64(6, 5, salt: 4))
        {
            seeds.Add(Encode("tiff/rgba64-deflate-bigtiff", deep, new TiffEncoder { BigTiff = true, RowsPerStrip = 2 }));
        }

        using (var gray16 = CreateGray16(7, 4, salt: 5))
        {
            seeds.Add(Encode("tiff/gray16-lzw-bigtiff-bigendian", gray16, new TiffEncoder { Compression = TiffCompression.Lzw, BigTiff = true, BigEndian = true }));
        }

        using (var bilevel = CreateBilevel(37, 9))
        {
            seeds.Add(Encode("tiff/bilevel-ccitt-mh", bilevel, new TiffEncoder { Compression = TiffCompression.CcittModifiedHuffman, PixelLayout = TiffPixelLayout.Bilevel }));
            seeds.Add(Encode("tiff/bilevel-ccitt-g3", bilevel, new TiffEncoder { Compression = TiffCompression.CcittGroup3, PixelLayout = TiffPixelLayout.Bilevel }));
            seeds.Add(Encode("tiff/bilevel-ccitt-g4", bilevel, new TiffEncoder { Compression = TiffCompression.CcittGroup4, PixelLayout = TiffPixelLayout.Bilevel, RowsPerStrip = 4 }));
        }

        // A document whose pages differ in size, pixel format and compression
        using (var collection = ImageCollection.Create(ImageCollectionKind.Pages))
        {
            using var first = CreateRgb24(8, 6, salt: 6);
            using var second = CreateGray8(5, 9, salt: 7);
            using var third = CreateRgba32(4, 4, salt: 8);
            collection.Add(first);
            collection.Add(second);
            collection.Add(third);
            seeds.Add(Save("tiff/pages-deflate", collection, new TiffEncoder { RowsPerStrip = 2 }));
            seeds.Add(Save("tiff/pages-packbits-bigtiff", collection, new TiffEncoder { Compression = TiffCompression.PackBits, BigTiff = true }));
        }

        // Floating-point samples with the floating-point predictor
        using (var floats = new Image<RgbaFloat>(9, 6))
        {
            for (var y = 0; y < floats.Height; y++)
            {
                for (var x = 0; x < floats.Width; x++)
                {
                    floats.Frames[0][x, y] = new RgbaFloat((x - 3) * 0.75f, y * 0.5f, (x * y) - 20.25f, x % 3 == 0 ? 1 : 0.5f);
                }
            }

            seeds.Add(Encode("tiff/rgbafloat-deflate-predictor", floats, new TiffEncoder { RowsPerStrip = 2 }));
            seeds.Add(Encode("tiff/rgbafloat-lzw-predictor-bigendian", floats, new TiffEncoder { Compression = TiffCompression.Lzw, BigEndian = true }));
        }

        // Tiles, the horizontal predictor, packed samples and an orientation: TIFF features the encoder never writes
        seeds.Add(new FuzzSeed("tiff/builder-gray8-tiles-lzw", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 20, Height = 20, TileWidth = 16, TileLength = 16, Compression = 5, Samples = Samples(20 * 20, 251) }).Build()));
        seeds.Add(new FuzzSeed("tiff/builder-rgb24-tiles-deflate-predictor", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 32, Height = 20, SamplesPerPixel = 3, Photometric = 2, TileWidth = 16, TileLength = 16, Compression = 8, Predictor = 2, Samples = Samples(32 * 20 * 3, 256) }).Build()));
        seeds.Add(new FuzzSeed("tiff/builder-gray16-predictor-deflate", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 6, Height = 3, BitsPerSample = 16, Compression = 32946, Predictor = 2, Samples = Samples(6 * 3 * 2, 256) }).Build()));
        seeds.Add(new FuzzSeed("tiff/builder-signed16-rgb-predictor-deflate", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 3, BitsPerSample = 16, SamplesPerPixel = 3, Photometric = 2, SampleFormat = 2, Compression = 8, Predictor = 2, Samples = Samples(5 * 3 * 3 * 2, 256) }).Build()));
        seeds.Add(new FuzzSeed("tiff/builder-half-gray-tiles-lzw-predictor-bigendian", new TiffFileBuilder { BigEndian = true }.AddPage(new TiffPageSpec { Width = 18, Height = 5, BitsPerSample = 16, SampleFormat = 3, TileWidth = 16, TileLength = 16, Compression = 5, Predictor = 3, Samples = Samples(18 * 5 * 2, 61) }).Build()));
        seeds.Add(new FuzzSeed("tiff/builder-float24-graya-packbits", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 4, Height = 3, BitsPerSample = 24, SamplesPerPixel = 2, ExtraSamples = [2], SampleFormat = 3, Compression = 32773, Samples = Samples(4 * 3 * 2 * 3, 64) }).Build()));
        seeds.Add(new FuzzSeed("tiff/builder-rgb8-lzw-fillorder2", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 5, Height = 3, SamplesPerPixel = 3, Photometric = 2, Compression = 5, FillOrder = 2, EncodedBlocks = [TiffReferenceCodecs.ReverseBits(TiffReferenceCodecs.EncodeLzw(Samples(5 * 3 * 3, 199)))], Samples = [] }).Build()));
        seeds.Add(new FuzzSeed("tiff/builder-gray4-whiteiszero-packbits", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 7, Height = 5, BitsPerSample = 4, Photometric = 0, Compression = 32773, Orientation = 6, Samples = Samples(4 * 5, 256) }).Build()));
        seeds.Add(new FuzzSeed("tiff/builder-bilevel-strips-bigendian-gap", new TiffFileBuilder { BigEndian = true, Gap = 6 }
            .AddPage(new TiffPageSpec { Width = 10, Height = 4, BitsPerSample = 1, Photometric = 1, RowsPerStrip = 1, Samples = [0b1010_0000, 0b1100_0000, 0b0000_1111, 0b0100_0000, 0b1111_1111, 0b1100_0000, 0b0101_0101, 0b0000_0000] })
            .AddPage(new TiffPageSpec { Width = 3, Height = 2, SamplesPerPixel = 3, Photometric = 2, Compression = 5, Samples = Samples(3 * 2 * 3, 256) })
            .Build()));
        // Pyramids: reduced-resolution images after the page in the chain (Cloud Optimized GeoTIFF), with a mask, and in its SubIFDs
        static TiffPageSpec Level(int width, int height, int newSubfileType, int salt, bool tiled = false)
        {
            var level = new TiffPageSpec { Width = width, Height = height, SamplesPerPixel = 3, Photometric = 2, Compression = 5, TileWidth = tiled ? 16 : null, TileLength = tiled ? 16 : null, Samples = Samples(width * height * 3, salt) };
            level.ExtraFields.Add(TiffFieldSpec.Long(254, (uint)newSubfileType));
            return level;
        }

        seeds.Add(new FuzzSeed("tiff/builder-pyramid-chain", new TiffFileBuilder()
            .AddPage(new TiffPageSpec { Width = 33, Height = 17, SamplesPerPixel = 3, Photometric = 2, Compression = 5, Samples = Samples(33 * 17 * 3, 251) })
            .AddPage(Level(17, 9, 1, 241))
            .AddPage(Level(8, 4, 1, 239, tiled: true))
            .AddPage(Level(17, 9, 5, 233))
            .Build()));
        var pyramid = new TiffPageSpec { Width = 32, Height = 24, SamplesPerPixel = 3, Photometric = 2, Compression = 8, Samples = Samples(32 * 24 * 3, 229) };
        pyramid.SubPages.Add(Level(16, 12, 1, 227));
        pyramid.SubPages.Add(Level(4, 3, 1, 223));
        seeds.Add(new FuzzSeed("tiff/builder-pyramid-subifds-bigtiff", new TiffFileBuilder { BigTiff = true }.AddPage(pyramid).Build()));

        // L*a*b* pages: ITU L*a*b* with the ranges of its Decode tag, with JPEG compression, and pages of the lightness only
        var itu = new TiffPageSpec { Width = 7, Height = 5, SamplesPerPixel = 3, Photometric = 10, Compression = 5, RowsPerStrip = 2, Samples = Samples(7 * 5 * 3, 251) };
        itu.ExtraFields.Add(new TiffFieldSpec(433, 10, [0, 1, 100, 1, unchecked((uint)-85), 1, 85, 1, unchecked((uint)-75), 1, 125, 1]));
        seeds.Add(new FuzzSeed("tiff/builder-itulab-lzw-decode", new TiffFileBuilder().AddPage(itu).Build()));
        using (var components = CreateRgb24(6, 4, salt: 253))
        using (var jpeg = new MemoryStream())
        {
            components.Save(jpeg, new JpegEncoder { Process = JpegEncodingProcess.Lossless });
            seeds.Add(new FuzzSeed("tiff/builder-itulab-jpeg-lossless", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 6, Height = 4, SamplesPerPixel = 3, Photometric = 10, Compression = 7, EncodedBlocks = [jpeg.ToArray()], Samples = [] }).Build()));
        }

        seeds.Add(new FuzzSeed("tiff/builder-cielab-lightness-packbits", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 9, Height = 3, Photometric = 8, Compression = 32773, Samples = Samples(9 * 3, 256) }).Build()));
        seeds.Add(new FuzzSeed("tiff/builder-itulab16-lightness-alpha-tiles", new TiffFileBuilder().AddPage(new TiffPageSpec { Width = 18, Height = 3, SamplesPerPixel = 2, BitsPerSample = 16, Photometric = 10, ExtraSamples = [2], TileWidth = 16, TileLength = 16, Compression = 8, Samples = Samples(18 * 3 * 2 * 2, 256) }).Build()));

        // Subsampled YCbCr data in separate planes: the blocks of the chroma planes have one sample for h x v pixels
        var planarStrips = new TiffPageSpec
        {
            Width = 9,
            Height = 6,
            SamplesPerPixel = 3,
            Photometric = 6,
            PlanarConfiguration = 2,
            Compression = 5,
            RowsPerStrip = 4,
            EncodedBlocks = [.. new[] { Samples(9 * 4, 251), Samples(9 * 2, 241), Samples(5 * 2, 239), Samples(5, 233), Samples(5 * 2, 229), Samples(5, 227) }.Select(block => TiffReferenceCodecs.EncodeLzw(block))],
            Samples = [],
        };
        planarStrips.ExtraFields.Add(TiffFieldSpec.Shorts(530, [2, 2]));
        seeds.Add(new FuzzSeed("tiff/builder-ycbcr-planes-2x2-lzw", new TiffFileBuilder().AddPage(planarStrips).Build()));
        var planarTiles = new TiffPageSpec
        {
            Width = 20,
            Height = 18,
            SamplesPerPixel = 3,
            Photometric = 6,
            PlanarConfiguration = 2,
            TileWidth = 16,
            TileLength = 16,
            EncodedBlocks = [.. Enumerable.Range(0, 4).Select(i => Samples(16 * 16, 250 - i)), .. Enumerable.Range(0, 8).Select(i => Samples(4 * 8, 240 - i))],
            Samples = [],
        };
        planarTiles.ExtraFields.Add(TiffFieldSpec.Shorts(530, [4, 2]));
        seeds.Add(new FuzzSeed("tiff/builder-ycbcr-planes-4x2-tiles", new TiffFileBuilder().AddPage(planarTiles).Build()));
        // Old-style JPEG (compression 6), which no encoder writes: the header of the JPEG interchange format with the
        // scan in a strip, or the whole datastream at JPEGInterchangeFormat, with 8- and 12-bit samples
        using (var rgb = CreateRgb24(19, 13, salt: 6))
        {
            seeds.Add(OldJpeg("tiff/builder-ojpeg-ycbcr420-interchange-strip", rgb, new JpegEncoder { Quality = 80, ChromaSubsampling = JpegChromaSubsampling.Ratio420 }, bitsPerSample: 8, wholeImage: false));
            seeds.Add(OldJpeg("tiff/builder-ojpeg12-ycbcr420-interchange-whole", rgb, new JpegEncoder { Quality = 80, ChromaSubsampling = JpegChromaSubsampling.Ratio420, BitDepth = 12 }, bitsPerSample: 12, wholeImage: true));
            seeds.Add(OldJpegFromTables("tiff/builder-ojpeg12-ycbcr420-table-tags", rgb, new JpegEncoder { Quality = 80, ChromaSubsampling = JpegChromaSubsampling.Ratio420, BitDepth = 12 }, bitsPerSample: 12));
        }

        using (var gray16 = CreateGray16(11, 9, salt: 7))
        {
            seeds.Add(OldJpeg("tiff/builder-ojpeg12-gray-interchange-strip", gray16, new JpegEncoder { Quality = 85, BitDepth = 12 }, bitsPerSample: 12, wholeImage: false));
            seeds.Add(OldJpegFromTables("tiff/builder-ojpeg12-gray-table-tags", gray16, new JpegEncoder { Quality = 85, BitDepth = 12 }, bitsPerSample: 12));
        }

        // Separate planes whose Huffman tables are made from the samples of each plane, and differ in length
        using (var flat = Create(19, 13, (_, _) => new Gray8(90)))
        using (var ramp = CreateGray8(19, 13, salt: 8))
        using (var noise = CreateGray8(19, 13, salt: 9))
        {
            seeds.Add(OldJpegFromTables("tiff/builder-ojpeg-rgb-planes-table-tags", [flat, ramp, noise], new JpegEncoder { Quality = 80, OptimizeHuffmanTables = true }, bitsPerSample: 8));
        }

        seeds.Add(new FuzzSeed("tiff/builder-rgba32-bigtiff-unassociated", new TiffFileBuilder { BigTiff = true }.AddPage(new TiffPageSpec { Width = 5, Height = 4, SamplesPerPixel = 4, Photometric = 2, ExtraSamples = [2], Compression = 8, Samples = Samples(5 * 4 * 4, 256) }).Build()));
        return seeds;
    }

    private static List<FuzzSeed> GetIconSeeds()
    {
        var seeds = new List<FuzzSeed>();

        // Representations of several sizes and depths: DIB payloads up to 64 pixels per side, PNG payloads above or for
        // 16-bit pixels
        using (var collection = ImageCollection.Create(ImageCollectionKind.Representations))
        {
            using var small = CreateRgba32(16, 16, salt: 11);
            using var medium = CreateRgb24(32, 32, salt: 12);
            using var large = CreateRgba32(72, 72, salt: 13);
            using var gray = CreateGray8(24, 24, salt: 14);
            collection.Add(small);
            collection.Add(medium);
            collection.Add(large);
            collection.Add(gray);
            seeds.Add(Save("ico/representations-auto", collection, new IcoEncoder()));
            seeds.Add(Save("ico/representations-png", collection, new IcoEncoder { PayloadFormat = IconPayloadFormat.Png }));
        }

        // Two representations of the largest size: the deepest is the default one
        using (var collection = ImageCollection.Create(ImageCollectionKind.Representations))
        {
            using var shallow = CreateRgb24(8, 8, salt: 15);
            using var deep = CreateRgba64(8, 8, salt: 16);
            collection.Add(shallow);
            collection.Add(deep);
            seeds.Add(Save("ico/same-size-rgba64", collection, new IcoEncoder()));
        }

        using (var single = CreateRgba32(5, 3, salt: 17))
        {
            seeds.Add(Encode("ico/single-dib", single, new IcoEncoder { PayloadFormat = IconPayloadFormat.Dib }));
            seeds.Add(Encode("cur/single-png", single, new IcoEncoder { Kind = IconKind.Cursor, PayloadFormat = IconPayloadFormat.Png }));
        }

        // Cursors with a hotspot per representation
        using (var collection = ImageCollection.Create(ImageCollectionKind.Representations))
        {
            using var small = CreateRgba32(12, 12, salt: 18);
            using var large = CreateRgba32(20, 20, salt: 19);
            collection.Add(small, new Point(3, 7));
            collection.Add(large, new Point(19, 0));
            seeds.Add(Save("cur/hotspots-dib", collection, new IcoEncoder { Kind = IconKind.Cursor, PayloadFormat = IconPayloadFormat.Dib }));
            seeds.Add(Save("cur/hotspots-auto", collection, new IcoEncoder { Kind = IconKind.Cursor }));
        }

        // DIB payloads the encoder never writes: 24 bits with an AND mask, 8-bit palette, 4- and 1-bit palettes, 32 bits
        // with a mask and without one
        var palette = new[] { new Rgb24(0, 0, 0), new Rgb24(255, 255, 255), new Rgb24(200, 30, 40), new Rgb24(10, 160, 90) };
        var mask = Enumerable.Range(0, 6 * 5).Select(index => index % 7 == 0).ToArray();
        seeds.Add(new FuzzSeed("ico/builder-dib24-mask", new IcoFileBuilder().Add(new IcoEntrySpec { Width = 6, Height = 5, BitCountOrHotspotY = 24, Payload = IcoFileBuilder.Dib24(6, 5, [.. Enumerable.Range(0, 30).Select(i => new Rgb24((byte)(i * 8), (byte)(255 - (i * 5)), (byte)(i * 3)))], mask) }).Build()));
        seeds.Add(new FuzzSeed("ico/builder-dib8-palette", new IcoFileBuilder().Add(new IcoEntrySpec { Width = 6, Height = 5, BitCountOrHotspotY = 8, Payload = IcoFileBuilder.Dib8(6, 5, [.. Enumerable.Range(0, 30).Select(i => (byte)(i % palette.Length))], palette, mask) }).Build()));
        seeds.Add(new FuzzSeed("ico/builder-dib4-and-dib1", new IcoFileBuilder()
            .Add(new IcoEntrySpec { Width = 6, Height = 5, ColorCount = 4, BitCountOrHotspotY = 4, Payload = IcoFileBuilder.Dib(6, 5, 4, PaletteTable(palette), PackedRows(6, 5, 4), mask, includeMask: true) })
            .Add(new IcoEntrySpec { Width = 9, Height = 4, ColorCount = 2, BitCountOrHotspotY = 1, Payload = IcoFileBuilder.Dib(9, 4, 1, PaletteTable(palette[..2]), PackedRows(9, 4, 1), mask: null, includeMask: true) })
            .Build()));
        // A PNG payload larger than the 256 pixels a directory byte can declare (stored as 0)
        using (var wide = CreateRgba32(260, 3, salt: 20))
        {
            using var png = new MemoryStream();
            wide.Save(png, new PngEncoder());
            seeds.Add(new FuzzSeed("ico/builder-png-wider-than-256", new IcoFileBuilder().Add(new IcoEntrySpec { Width = 256, Height = 3, DeclaredWidth = 0, Payload = png.ToArray() }).Build()));
        }

        seeds.Add(new FuzzSeed("cur/builder-dib32-mask-and-unmasked", new IcoFileBuilder { Type = 2 }
            .Add(new IcoEntrySpec { Width = 4, Height = 4, PlanesOrHotspotX = 1, BitCountOrHotspotY = 2, Payload = IcoFileBuilder.Dib32(4, 4, [.. Enumerable.Range(0, 16).Select(i => new Rgba32((byte)(i * 16), 7, 9, (byte)(i * 17)))], [.. Enumerable.Range(0, 16).Select(i => i % 3 == 0)]) })
            .Add(new IcoEntrySpec { Width = 3, Height = 2, PlanesOrHotspotX = 2, BitCountOrHotspotY = 1, Payload = IcoFileBuilder.Dib32(3, 2, [.. Enumerable.Range(0, 6).Select(i => new Rgba32(1, (byte)(i * 40), 3))], includeMask: false) })
            .Build()));
        return seeds;
    }

    private static List<FuzzSeed> GetAnimatedCursorSeeds()
    {
        var seeds = new List<FuzzSeed>();
        using (var animation = CreateAnimation(6, 5, [6, 3, 6], hotspots: [new Point(1, 1), null, new Point(5, 4)]))
        {
            seeds.Add(Encode("ani/three-steps-auto", animation, new AniEncoder()));
            seeds.Add(Encode("ani/three-steps-png", animation, new AniEncoder { PayloadFormat = IconPayloadFormat.Png }));
        }

        // The frames of a PNG payload with a color profile, which the animation keeps
        using (var profiled = CreateRgba32(3, 3, salt: 25))
        {
            profiled.Metadata.IccProfile = IccTestProfiles.RgbScanner();
            var payload = Encode("png", profiled, new PngEncoder()).Data.ToArray();
            var cursor = new IcoFileBuilder { Type = 2 }.Add(new IcoEntrySpec { Width = 3, Height = 3, PlanesOrHotspotX = 0, BitCountOrHotspotY = 0, Payload = payload }).Build();
            seeds.Add(new FuzzSeed("ani/builder-color-profile", new AniFileBuilder().AddFrame(cursor).AddFrame(cursor).Build()));
        }

        // A repeated drawing is stored once and shown through the sequence table
        using (var animation = CreateAnimation(4, 4, [2, 2, 5, 2], hotspots: [null, null, null, null], repeatFirst: true))
        {
            seeds.Add(Encode("ani/repeated-frame-dib", animation, new AniEncoder { PayloadFormat = IconPayloadFormat.Dib }));
        }

        using (var still = CreateRgba32(7, 3, salt: 21))
        {
            seeds.Add(Encode("ani/still", still, new AniEncoder()));
        }

        using (var deep = CreateRgba64(5, 5, salt: 22))
        {
            seeds.Add(Encode("ani/rgba64-png", deep, new AniEncoder()));
        }

        // Tables and chunks the encoder never writes: explicit rates and sequence, the tables after the frames, metadata,
        // icon frames instead of cursor frames
        var first = Cursor(CreateRgba32(3, 3, salt: 23), new Point(1, 2));
        var second = Cursor(CreateRgba32(3, 3, salt: 24), new Point(0, 0));
        seeds.Add(new FuzzSeed("ani/builder-sequence-rates", new AniFileBuilder { DisplayRate = 9, Sequence = [1, 0, 0, 1], Rates = [1, 2, 3, 4], Title = "Fuzz", Author = "Seed" }.AddFrame(first).AddFrame(second).Build()));
        seeds.Add(new FuzzSeed("ani/builder-tables-after-frames", new AniFileBuilder { TablesAfterFrames = true, Sequence = [1, 0], Rates = [3, 5], Flags = 1, LeadingChunks = AniFileBuilder.Chunk("JUNK", [1, 2, 3]) }.AddFrame(first).AddFrame(second).Build()));
        var icon = new IcoFileBuilder().Add(new IcoEntrySpec { Width = 3, Height = 2, Payload = IcoFileBuilder.Dib32(3, 2, [.. Enumerable.Range(0, 6).Select(i => new Rgba32((byte)(i * 30), 1, 2, 255))]) }).Build();
        seeds.Add(new FuzzSeed("ani/builder-icon-frames", new AniFileBuilder { DisplayRate = 1, Rates = [0, 7] }.AddFrame(icon).AddFrame(icon).Build()));
        return seeds;
    }

    private static List<FuzzSeed> GetOpenExrSeeds()
    {
        var seeds = new List<FuzzSeed>();
        using (var rgba = CreateRgba32(19, 37, salt: 40))
        using (var half = rgba.CloneAs<RgbaHalf>())
        using (var full = rgba.CloneAs<RgbaFloat>())
        {
            half.Metadata.TransferFunction = Metadata.ColorTransferFunction.Linear;
            full.Metadata.TransferFunction = Metadata.ColorTransferFunction.Linear;
            full.Frames[0][3, 4] = new RgbaFloat(12.5f, -3f, float.PositiveInfinity, 1f);
            foreach (var compression in Enum.GetValues<OpenExrCompression>())
            {
                seeds.Add(Encode("exr/half-" + compression.ToString().ToLowerInvariant(), half, new OpenExrEncoder { Compression = compression }));
                seeds.Add(Encode("exr/float-" + compression.ToString().ToLowerInvariant(), full, new OpenExrEncoder { Compression = compression }));
            }
        }

        using (var gray = CreateGray8(11, 40, salt: 41))
        {
            seeds.Add(Encode("exr/luminance-piz", gray, new OpenExrEncoder { Compression = OpenExrCompression.Piz, MetadataHandling = MetadataHandling.DiscardUnsupported }));
        }

        // Tiles and their levels, windows, sample types and line orders the encoder never writes
        static byte[] Halves(int count, int salt) => ExrFileBuilder.Halves([.. Enumerable.Range(0, count).Select(i => ((i * 7) + salt) % 13 * 0.5f)]);
        var tiled = new ExrFileBuilder { VersionField = 2 | 0x200 };
        foreach (var attribute in ExrFileBuilder.ScanLines(3, 3, 0, ExrChannelDescription.Half("G"), ExrChannelDescription.Half("R")).Attributes)
        {
            tiled.Attributes.Add(attribute);
        }

        tiled.Set("tiles", "tiledesc", ExrFileBuilder.TileDescription(2, 2, levelMode: 1, roundingMode: 0));
        tiled.AddTile(0, 0, 0, 0, Halves(8, 1)).AddTile(1, 0, 0, 0, Halves(4, 2)).AddTile(0, 1, 0, 0, Halves(4, 3)).AddTile(1, 1, 0, 0, Halves(2, 4)).AddTile(0, 0, 1, 1, Halves(2, 5));
        tiled.FileOrder = [4, 2, 0, 3, 1];
        seeds.Add(new FuzzSeed("exr/builder-mipmap-tiles", tiled.Build()));

        var windows = ExrFileBuilder.ScanLines(2, 3, 0, ExrChannelDescription.Half("A"), ExrChannelDescription.FloatingPoint("B"), ExrChannelDescription.UnsignedInt("G"), ExrChannelDescription.Half("R"))
            .Set("displayWindow", "box2i", ExrFileBuilder.Box(-2, -1, 3, 4))
            .Set("lineOrder", "lineOrder", [1])
            .Set("chromaticities", "chromaticities", ExrFileBuilder.Floats(0.708f, 0.292f, 0.170f, 0.797f, 0.131f, 0.046f, 0.3127f, 0.3290f));
        // The offset table lists the chunks by increasing y; with DECREASING_Y, the file stores them the other way round
        for (var y = 0; y < 3; y++)
        {
            windows.AddScanLineChunk(y, [.. Halves(2, y), .. ExrFileBuilder.Floats(y, -y), .. ExrFileBuilder.UInts((uint)y, 7), .. Halves(2, y + 3)]);
        }

        windows.FileOrder = [2, 1, 0];
        seeds.Add(new FuzzSeed("exr/builder-windows-mixed-types", windows.Build()));

        // ZIP-compressed tiles at every level of a ripmap (the corpus has only an RLE ripmap): the large tiles shrink and are
        // compressed, the tiles of a few samples do not and are stored as they are
        var ripmap = new ExrFileBuilder { VersionField = 2 | 0x200 };
        foreach (var attribute in ExrFileBuilder.ScanLines(32, 16, 3, ExrChannelDescription.Half("G"), ExrChannelDescription.Half("R")).Attributes)
        {
            ripmap.Attributes.Add(attribute);
        }

        ripmap.Set("tiles", "tiledesc", ExrFileBuilder.TileDescription(16, 16, levelMode: 2, roundingMode: 0));
        for (var levelY = 0; levelY < 5; levelY++)
        {
            for (var levelX = 0; levelX < 6; levelX++)
            {
                var levelWidth = 32 >> levelX;
                var levelHeight = 16 >> levelY;
                for (var tileY = 0; tileY * 16 < levelHeight; tileY++)
                {
                    for (var tileX = 0; tileX * 16 < levelWidth; tileX++)
                    {
                        var width = Math.Min(16, levelWidth - (tileX * 16));
                        var height = Math.Min(16, levelHeight - (tileY * 16));
                        ripmap.AddTile(tileX, tileY, levelX, levelY, CompressZip(Halves(width * height * 2, (levelX * 3) + levelY)));
                    }
                }
            }
        }

        seeds.Add(new FuzzSeed("exr/builder-ripmap-zip-tiles", ripmap.Build()));
        return seeds;

        // ZIP_COMPRESSION: byte differences of the interleaved halves, then zlib; data that do not shrink are stored as they are
        static byte[] CompressZip(byte[] data)
        {
            var predicted = new byte[data.Length];
            ExrPredictor.Encode(data, predicted);
            using var stream = new MemoryStream();
            using (var zlib = new ZLibStream(stream, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(predicted);
            }

            return stream.Length < data.Length ? stream.ToArray() : data;
        }
    }

    private static Image<Rgba32> CreateAnimation(int width, int height, int[] jiffies, Point?[] hotspots, bool repeatFirst = false)
    {
        var image = CreateRgba32(width, height, salt: 30);
        try
        {
            image.Frames[0].Metadata.Duration = new FrameDuration(jiffies[0], 60);
            image.Frames[0].Metadata.Hotspot = hotspots[0];
            for (var i = 1; i < jiffies.Length; i++)
            {
                using var source = repeatFirst && i % 2 == 0 ? image.CloneFrame(0) : CreateRgba32(width, height, salt: 30 + i);
                var frame = image.AppendFrame(source.Frames[0]);
                frame.Metadata.Duration = new FrameDuration(jiffies[i], 60);
                frame.Metadata.Hotspot = hotspots[i];
            }

            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static byte[] Cursor(Image image, Point hotspot)
    {
        using (image)
        {
            image.Frames[0].Metadata.Hotspot = hotspot;
            using var stream = new MemoryStream();
            image.Save(stream, new IcoEncoder { Kind = IconKind.Cursor, PayloadFormat = IconPayloadFormat.Dib });
            return stream.ToArray();
        }
    }

    /// <summary>
    /// Builds an old-style JPEG page of one strip from a JPEG file: <c>JPEGInterchangeFormat</c> holds the markers of the
    /// file up to its start of scan and the strip its entropy-coded data, or, for <paramref name="wholeImage"/>, it holds
    /// the whole file and the page declares no strip byte counts.
    /// </summary>
    private static FuzzSeed OldJpeg(string id, Image image, JpegEncoder encoder, int bitsPerSample, bool wholeImage)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        var jpeg = stream.ToArray();
        var headerLength = TiffOldJpegLayout.FindHeaderLength(jpeg);
        var isGray = image.PixelFormat is PixelFormat.Gray8 or PixelFormat.Gray16;
        byte[] appended = wholeImage ? jpeg : jpeg[..headerLength];

        TiffPageSpec CreatePage(ulong offset)
        {
            var page = new TiffPageSpec
            {
                Width = image.Width,
                Height = image.Height,
                SamplesPerPixel = isGray ? 1 : 3,
                BitsPerSample = bitsPerSample,
                Photometric = isGray ? 1 : 6,
                Compression = 6,
                RowsPerStrip = image.Height,
                OmitByteCounts = wholeImage,
                EncodedBlocks = [wholeImage ? [0] : jpeg[headerLength..^2]],
                Samples = [],
            };
            page.ExtraFields.Add(TiffFieldSpec.Long(513, (uint)offset));
            page.ExtraFields.Add(TiffFieldSpec.Long(514, (uint)appended.Length));
            return page;
        }

        // The bytes are appended to the file, whose length the value of the offset does not change
        var length = (ulong)new TiffFileBuilder().AddPage(CreatePage(0)).Build().Length;
        return new FuzzSeed(id, [.. new TiffFileBuilder().AddPage(CreatePage(length)).Build(), .. appended]);
    }

    /// <summary>
    /// Builds an old-style JPEG page of one strip from a JPEG file, with its tables in <c>JPEGQTables</c>,
    /// <c>JPEGDCTables</c> and <c>JPEGACTables</c> and the entropy-coded data of its scan in the strip, so that the
    /// decoder assembles the header of the strip from the tags.
    /// </summary>
    private static FuzzSeed OldJpegFromTables(string id, Image image, JpegEncoder encoder, int bitsPerSample)
        => OldJpegFromTables(id, [image], encoder, bitsPerSample);

    /// <summary>
    /// Builds an old-style JPEG page from JPEG files as <see cref="OldJpegFromTables(string, Image, JpegEncoder, int)"/>
    /// does: the strip of one file, or RGB data in separate planes with the strip and the tables of one gray file each.
    /// </summary>
    private static FuzzSeed OldJpegFromTables(string id, Image[] planes, JpegEncoder encoder, int bitsPerSample)
    {
        var image = planes[0];
        var files = planes.Select(plane =>
        {
            using var stream = new MemoryStream();
            plane.Save(stream, encoder);
            return ParseJpegTables(stream.ToArray());
        }).ToArray();
        var components = files.SelectMany(file => file.Components).ToArray();
        var isPlanar = planes.Length > 1;
        var appended = new List<byte>();
        var offsets = (Quantization: new ulong[components.Length], Dc: new ulong[components.Length], Ac: new ulong[components.Length]);

        TiffPageSpec CreatePage(ulong offset)
        {
            // Each component reads its own copy of its tables, at the offsets the tags give
            appended.Clear();
            for (var i = 0; i < components.Length; i++)
            {
                offsets.Quantization[i] = offset + (ulong)appended.Count;
                appended.AddRange(components[i].Quantization);
                offsets.Dc[i] = offset + (ulong)appended.Count;
                appended.AddRange(components[i].Dc);
                offsets.Ac[i] = offset + (ulong)appended.Count;
                appended.AddRange(components[i].Ac);
            }

            var page = new TiffPageSpec
            {
                Width = image.Width,
                Height = image.Height,
                SamplesPerPixel = components.Length,
                BitsPerSample = bitsPerSample,
                Photometric = isPlanar ? 2 : components.Length == 1 ? 1 : 6,
                PlanarConfiguration = isPlanar ? 2 : null,
                Compression = 6,
                RowsPerStrip = image.Height,
                EncodedBlocks = [.. files.Select(file => file.Scan)],
                Samples = [],
            };
            page.ExtraFields.Add(new TiffFieldSpec(512, 3, [1]));
            page.ExtraFields.Add(new TiffFieldSpec(519, 4, offsets.Quantization));
            page.ExtraFields.Add(new TiffFieldSpec(520, 4, offsets.Dc));
            page.ExtraFields.Add(new TiffFieldSpec(521, 4, offsets.Ac));
            if (files[0].RestartInterval > 0)
            {
                page.ExtraFields.Add(TiffFieldSpec.Short(515, (ushort)files[0].RestartInterval));
            }

            if (!isPlanar && components.Length == 3)
            {
                // The sampling factors of the luma component of the file
                page.ExtraFields.Add(TiffFieldSpec.Shorts(530, [(ushort)(files[0].LumaSampling >> 4), (ushort)(files[0].LumaSampling & 15)]));
            }

            return page;
        }

        // The tables are appended to the file, whose length the values of the offsets do not change
        var fileLength = (ulong)new TiffFileBuilder().AddPage(CreatePage(0)).Build().Length;
        var data = new TiffFileBuilder().AddPage(CreatePage(fileLength)).Build();
        return new FuzzSeed(id, [.. data, .. appended]);
    }

    /// <summary>Reads the tables of each component of a JPEG file of one scan, and its entropy-coded data.</summary>
    private static (List<(byte[] Quantization, byte[] Dc, byte[] Ac)> Components, int RestartInterval, int LumaSampling, byte[] Scan) ParseJpegTables(byte[] jpeg)
    {
        // The tables of the file, the quantization table of each component and the Huffman tables of the scan
        var quantization = new Dictionary<int, byte[]>();
        var huffman = new Dictionary<(int Class, int Id), byte[]>();
        var componentQuantization = new List<int>();
        var selectors = new List<(int Dc, int Ac)>();
        var restartInterval = 0;
        var lumaSampling = 0x11;
        var position = 2;
        while (selectors.Count == 0)
        {
            var marker = jpeg[position + 1];
            var length = (jpeg[position + 2] << 8) | jpeg[position + 3];
            var payload = jpeg.AsSpan(position + 4, length - 2);
            switch (marker)
            {
                case 0xDB:
                    for (var i = 0; i < payload.Length; i += 65)
                    {
                        // The tags hold 8-bit quantization values only
                        if (payload[i] >> 4 != 0)
                            throw new InvalidOperationException("The JPEG file has a 16-bit quantization table.");

                        quantization[payload[i] & 15] = payload.Slice(i + 1, 64).ToArray();
                    }

                    break;

                case 0xC4:
                    for (var i = 0; i < payload.Length;)
                    {
                        var count = 16;
                        for (var k = 0; k < 16; k++)
                        {
                            count += payload[i + 1 + k];
                        }

                        huffman[(payload[i] >> 4, payload[i] & 15)] = payload.Slice(i + 1, count).ToArray();
                        i += 1 + count;
                    }

                    break;

                case 0xDD:
                    restartInterval = (payload[0] << 8) | payload[1];
                    break;

                case 0xC0 or 0xC1:
                    lumaSampling = payload[7];
                    for (var i = 0; i < payload[5]; i++)
                    {
                        componentQuantization.Add(payload[6 + (i * 3) + 2]);
                    }

                    break;

                case 0xDA:
                    for (var i = 0; i < payload[0]; i++)
                    {
                        selectors.Add((payload[2 + (i * 2)] >> 4, payload[2 + (i * 2)] & 15));
                    }

                    break;
            }

            position += 2 + length;
        }

        var components = componentQuantization.Select((table, i) => (quantization[table], huffman[(0, selectors[i].Dc)], huffman[(1, selectors[i].Ac)])).ToList();
        return (components, restartInterval, lumaSampling, jpeg[position..^2]);
    }

    private static List<FuzzSeed> GetRadianceSeeds()
    {
        var seeds = new List<FuzzSeed>();
        foreach (var (width, height) in new[] { (7, 3), (19, 11), (130, 2) })
        {
            using var rgba = CreateRgba32(width, height, salt: 50 + width);
            using var full = rgba.CloneAs<RgbaFloat>();
            full.Metadata.TransferFunction = Metadata.ColorTransferFunction.Linear;
            full.Frames[0][1, 1] = new RgbaFloat(12.5f, 0f, 3e20f, 1f);
            foreach (var compression in Enum.GetValues<RadianceCompression>())
            {
                seeds.Add(Encode(string.Create(CultureInfo.InvariantCulture, $"hdr/{compression.ToString().ToLowerInvariant()}-{width}x{height}"), full, new RadianceEncoder { Compression = compression, BackgroundColor = new Rgba64(0, 0, 0, 65535) }));
            }
        }

        // The old encoding, the other orientations and header variables, which the encoder never writes
        var pixels = new byte[9 * 8 * 4];
        for (var i = 0; i < 9 * 8; i++)
        {
            byte[] pixel = i % 3 == 0 ? [200, 100, 50, 130] : [(byte)(128 + i), (byte)i, 3, (byte)(120 + (i % 5))];
            pixel.CopyTo(pixels, i * 4);
        }

        seeds.Add(new FuzzSeed("hdr/builder-old-rle", RadianceFileBuilder.Create(9, 8, pixels, RadianceScanlineEncoding.OldRunLength).Build()));
        foreach (var order in RadianceFileBuilder.ScanOrders.Skip(1))
        {
            seeds.Add(new FuzzSeed("hdr/builder-" + order.Replace(' ', '_'), RadianceFileBuilder.Create(9, 8, pixels, RadianceScanlineEncoding.NewRunLength, order).Build()));
        }

        var header = RadianceFileBuilder.Create(9, 8, pixels, RadianceScanlineEncoding.Flat, format: "32-bit_rle_xyze");
        header.HeaderLines.Add("EXPOSURE=2");
        header.HeaderLines.Add("COLORCORR=1 0.5 2");
        header.HeaderLines.Add("PRIMARIES=0.670 0.330 0.210 0.710 0.140 0.080 0.333 0.333");
        header.HeaderLines.Add("PIXASPECT=0.5");
        header.HeaderLines.Add("VIEW= -vh 45");
        seeds.Add(new FuzzSeed("hdr/builder-xyze-variables", header.Build()));
        return seeds;
    }

    private static FuzzSeed Encode(string id, Image image, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return new FuzzSeed(id, stream.ToArray());
    }

    private static FuzzSeed Save(string id, ImageCollection collection, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        collection.Save(stream, encoder);
        return new FuzzSeed(id, stream.ToArray());
    }

    private static byte[] Samples(int length, int modulo)
    {
        var samples = new byte[length];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)(i * 7 % modulo);
        }

        return samples;
    }

    private static byte[] PaletteTable(Rgb24[] palette)
    {
        var table = new byte[palette.Length * 4];
        for (var i = 0; i < palette.Length; i++)
        {
            table[i * 4] = palette[i].B;
            table[(i * 4) + 1] = palette[i].G;
            table[(i * 4) + 2] = palette[i].R;
        }

        return table;
    }

    // Rows of packed palette indexes, padded to four bytes, whose indexes cycle through the palette
    private static byte[][] PackedRows(int width, int height, int bitCount)
    {
        var rowLength = (((width * bitCount) + 31) / 32) * 4;
        var colors = 1 << bitCount;
        var rows = new byte[height][];
        for (var y = 0; y < height; y++)
        {
            var row = new byte[rowLength];
            for (var x = 0; x < width; x++)
            {
                var index = ((x + y) % Math.Min(colors, 4)) & (colors - 1);
                var bit = x * bitCount;
                row[bit / 8] |= (byte)(index << (8 - bitCount - (bit % 8)));
            }

            rows[y] = row;
        }

        return rows;
    }

    /// <summary>
    /// Recompressed JPEG files that let decoders smooth their LF image, which libjxl 0.13 writes and the corpus has no
    /// fixture of: without subsampled chroma, the three channels are smoothed together; with it, each one alone.
    /// </summary>
    public static List<FuzzSeed> GetSmoothedRecompressedJpegSeeds()
    {
        var seeds = new List<FuzzSeed>();
        var context = new ImageCodecContext(ImageConfiguration.Default, nameof(GetSmoothedRecompressedJpegSeeds), CancellationToken.None);
        using var rgb = Create(40, 33, (x, y) => new Rgb24((byte)((x * x / 20) + y), (byte)(128 + x - y), (byte)(x * y / 12)));
        foreach (var (name, subsampling) in new[] { ("444", JpegChromaSubsampling.Ratio444), ("422", JpegChromaSubsampling.Ratio422), ("420", JpegChromaSubsampling.Ratio420) })
        {
            using var jpeg = new MemoryStream();
            rgb.Save(jpeg, new JpegEncoder { Quality = 20, ChromaSubsampling = subsampling });
            seeds.Add(new FuzzSeed($"jxl/generated-recompressed-jpeg-{name}-smoothed-lf", JpegXlJpegRecompressor.Recompress(jpeg.ToArray(), effort: 7, context, smoothLf: true)));
        }

        return seeds;
    }

    private static Image<Rgb24> CreateRgb24(int width, int height, int salt)
        => Create(width, height, (x, y) => new Rgb24((byte)((x * 37) + salt), (byte)((y * 59) ^ salt), (byte)((x * y) + (salt * 13))));

    private static Image<Rgba32> CreateRgba32(int width, int height, int salt)
        => Create(width, height, (x, y) => new Rgba32((byte)((x * 41) + salt), (byte)((y * 23) ^ salt), (byte)(x + y + salt), (byte)((x + y) % 4 is 0 ? 255 : (x * 70) + (y * 9))));

    private static Image<Rgba64> CreateRgba64(int width, int height, int salt)
        => Create(width, height, (x, y) => new Rgba64((ushort)((x * 4099) + salt), (ushort)((y * 3001) ^ salt), (ushort)((x * y * 257) + salt), (ushort)(x == y ? 65535 : (x * 9000) + y)));

    private static Image<Gray8> CreateGray8(int width, int height, int salt)
        => Create(width, height, (x, y) => new Gray8((byte)((x * 19) + (y * 7) + salt)));

    private static Image<Gray16> CreateGray16(int width, int height, int salt)
        => Create(width, height, (x, y) => new Gray16((ushort)((x * 7919) + (y * 104) + salt)));

    private static Image<Gray8> CreateBilevel(int width, int height)
        => Create(width, height, (x, y) => new Gray8(((x / 3) + y) % 3 is 0 || x == y ? (byte)0 : (byte)255));

    private static Image<TPixel> Create<TPixel>(int width, int height, Func<int, int, TPixel> pixel)
        where TPixel : unmanaged
    {
        var pixels = new TPixel[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = pixel(x, y);
            }
        }

        return Image.ImportPixelData<TPixel>(pixels, width, height);
    }
}
