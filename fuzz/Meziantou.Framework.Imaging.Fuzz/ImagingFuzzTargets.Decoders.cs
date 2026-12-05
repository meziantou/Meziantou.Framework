using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The decoders of the PNG (and APNG), GIF, JPEG, WebP, QOI, BMP, TGA, TIFF, ICO and CUR, ANI, AVIF, HEIC, JPEG XL, JPEG 2000
/// and OpenEXR files: one target per format, which ignores the inputs detected as another format, and checks the properties
/// of <see cref="DecoderChecks"/>. The seeds are the files of the golden corpus (valid, invalid, unsupported and over the
/// limits), and the files the encoders of the library write for the formats the corpus has no file of.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static string[] PngDecoderTokens =>
    [
        "\u0089PNG\r\n\u001A\n", "IHDR", "PLTE", "IDAT", "IEND", "tRNS", "gAMA", "cHRM", "sRGB", "iCCP", "sBIT", "bKGD", "hIST", "pHYs", "sPLT", "tIME",
        "tEXt", "zTXt", "iTXt", "eXIf", "cICP", "mDCV", "cLLI", "acTL", "fcTL", "fdAT", "\r\n\u001A\n", "\0\0\0\r", "\0\0\0\0",
        "x\u0001", "x^", "XML:com.adobe.xmp", "\b\u0006\0\0\0", "\b\u0002\0\0\0", "\u0010\u0006\0\0\0", "\b\u0003\0\0\0",
    ];

    private static string[] GifDecoderTokens =>
    [
        "GIF87a", "GIF89a", "!ù\u0004", "!ÿ\u000BNETSCAPE2.0", "!ÿ\u000BXMP DataXMP", "!ÿ\u000BICCRGBG1012", "!þ",
        "!\u0001", ",\0\0\0\0", ";", "\0", "\u0003\u0001\0\0\0", "\u0004", "\u0002", "\u0008", "\u0080", "÷",
    ];

    private static string[] JpegDecoderTokens =>
    [
        // Markers: start and end of image, frames (baseline, extended, progressive, lossless, arithmetic), tables, scans, restart, application segments, comments
        "ÿØ", "ÿÙ", "ÿÀ", "ÿÁ", "ÿÂ", "ÿÃ", "ÿÉ", "ÿÊ", "ÿË",
        "ÿÄ", "ÿÌ", "ÿÛ", "ÿÝ", "ÿÚ", "ÿÐ", "ÿ×", "ÿà", "ÿá",
        "ÿâ", "ÿî", "ÿþ", "ÿÜ", "ÿÞ", "ÿß", "ÿ\u0000", "ÿÿ",
        "JFIF\0", "JFXX\0", "Exif\0\0", "ICC_PROFILE\0", "Adobe", "http://ns.adobe.com/xap/1.0/\0", "http://ns.adobe.com/xmp/extension/\0",
        "MPF\0", "II*\0", "MM\0*", "\0\u0010", "\0\u0011", "\u0008", "\u000C", "\u0001\u0011\0", "\u0002\u0011\u0001", "\u0003\u0011\u0001",
        "\u0001\"\0", "\u0004", "\0\u0004",
    ];

    private static string[] WebPDecoderTokens =>
    [
        "RIFF", "WEBP", "VP8 ", "VP8L", "VP8X", "ALPH", "ANIM", "ANMF", "ICCP", "EXIF", "XMP ", "\u009D\u0001*", "/", "\0\0\0\0",
        "\u0010\0\0\0", "\u0002\0\0\0", "\u0004\0\0\0",
    ];

    private static string[] SmallFormatDecoderTokens =>
    [
        "qoif", "\u0003\0", "\u0004\u0001", "\0\0\0\0\0\0\0\u0001", "BM", "BA", "CI", "CP", "IC", "PT", "(\0\0\0", "l\0\0\0", "|\0\0\0",
        "\u0001\0\u0018\0", "\u0001\0 \0", "\u0001\0\u0008\0", "\u0001\0\u0004\0", "\u0001\0\u0001\0", "\u0003\0\0\0", "\u0006\0\0\0",
        "BGRs", "Win ", "LINK", "MBED", "TRUEVISION-XFILE.\0", "\u0002\0\0", "\u0001\u0001\0", "\u000A\0\0", "\u0003\0\0", "\u000B\0\0",
        "\0\0\0\0", "\u0010\0", " \0", "\u0008\0",
    ];

    private static string[] TiffDecoderTokens =>
    [
        "II*\0", "MM\0*", "II+\0\u0008\0\0\0", "MM\0+\0\u0008\0\0", "\0\u0001\u0003\0\u0001\0\0\0", "\u0001\u0001\u0003\0\u0001\0\0\0",
        "\u0002\u0001\u0003\0", "\u0003\u0001\u0003\0", "\u0006\u0001\u0003\0", "\u0011\u0001\u0004\0", "\u0015\u0001\u0003\0",
        "\u0016\u0001\u0004\0", "\u0017\u0001\u0004\0", "\u001C\u0001\u0003\0", "=\u0001\u0003\0", "@\u0001\u0003\0",
        "B\u0001\u0003\0", "C\u0001\u0003\0", "D\u0001\u0004\0", "E\u0001\u0004\0", "R\u0001\u0003\0",
        "S\u0001\u0003\0", "J\u0001\u0004\0", "\u0012\u0001\u0003\0", "\u0001\0", "\u0005\0", "\u0007\0", "\u0008\0",
        "\0\0\0\0", "\u0001\0\0\0", "\u0003\0", "\u0004\0", "\u0010\0", " \0",
    ];

    private static string[] IconDecoderTokens =>
    [
        "\0\0\u0001\0", "\0\0\u0002\0", "\u0001\0", "\u0002\0", "(\0\0\0", "\u0001\0 \0", "\u0001\0\u0018\0", "\u0001\0\u0008\0",
        "\u0001\0\u0004\0", "\u0001\0\u0001\0", "\u0089PNG\r\n\u001A\n", "IHDR", "IDAT", "IEND", "RIFF", "ACON", "anih", "rate", "seq ", "LIST",
        "fram", "icon", "INFO", "INAM", "IART", "$\0\0\0", "\0\0\0\0", "\u0001\0\0\0", "\u0003\0\0\0",
    ];

    private static string[] HeifDecoderTokens =>
    [
        "ftyp", "avif", "avis", "heic", "heix", "hevc", "heim", "heis", "mif1", "msf1", "miaf", "MA1B", "MA1A", "meta", "hdlr",
        "pict", "pitm", "iloc", "iinf", "infe", "iref", "auxl", "thmb", "dimg", "cdsc", "iprp", "ipco", "ipma", "ispe", "pixi",
        "av1C", "hvcC", "colr", "nclx", "prof", "rICC", "irot", "imir", "clap", "pasp", "auxC", "urn:mpeg:mpegB:cicp:systems:auxiliary:alpha",
        "urn:mpeg:hevc:2015:auxid:1", "grid", "iden", "av01", "hvc1", "Exif", "mime", "idat", "mdat", "moov", "mvhd", "trak", "tkhd",
        "mdia", "mdhd", "minf", "stbl", "stsd", "stts", "stsc", "stsz", "stco", "co64", "stss", "edts", "elst", "\0\0\0\0", "\u0001\0\0\0",
    ];

    private static string[] JpegXlDecoderTokens =>
    [
        "\0\0\0\u000CJXL \r\n\u0087\n", "ÿ\n", "ftyp", "jxl ", "jxlc", "jxlp", "jxll", "jbrd", "Exif", "xml ", "jumb", "brob", "jxli", "\0\0\0\0", "\u0001\0\0\0",
    ];

    private static string[] Jpeg2000DecoderTokens =>
    [
        // The signature box, then the markers of the codestream: SOC, SIZ, COD, COC, QCD, QCC, RGN, POC, CAP, TLM, SOT, SOP, EPH, SOD, EOC
        "\0\0\0\u000CjP  \r\n\u0087\n", "ÿOÿQ", "ÿO", "ÿQ", "ÿR", "ÿS", "ÿ\\",
        "ÿ]", "ÿ^", "ÿ_", "ÿP", "ÿU", "ÿ\u0090", "ÿ\u0091", "ÿ\u0092", "ÿ\u0093",
        "ÿÙ", "ftyp", "jp2 ", "jph ", "jp2h", "ihdr", "colr", "bpcc", "pclr", "cmap", "cdef", "res ",
        "resc", "resd", "jp2c", "uuid", "xml ", "asoc", "lbl ", "\0\0\0\0", "\u0001\0\0\0", "\u0001\u0001", "\0\u0001", "\u0007\u0001\u0001",
    ];

    private static string[] OpenExrDecoderTokens =>
    [
        "v/1\u0001", "\u0002\0\0\0", "\u0002\u0002\0\0", "\u0002\u0010\0\0", "channels\0chlist\0", "compression\0compression\0\u0001\0\0\0",
        "dataWindow\0box2i\0\u0010\0\0\0", "displayWindow\0box2i\0\u0010\0\0\0", "lineOrder\0lineOrder\0\u0001\0\0\0",
        "pixelAspectRatio\0float\0\u0004\0\0\0", "screenWindowCenter\0v2f\0\u0008\0\0\0", "screenWindowWidth\0float\0\u0004\0\0\0",
        "tiles\0tiledesc\0\u0009\0\0\0", "name\0string\0", "type\0string\0", "scanlineimage", "tiledimage", "deepscanline", "deeptile",
        "chunkCount\0int\0\u0004\0\0\0", "version\0int\0", "R\0", "G\0", "B\0", "A\0", "Y\0", "RY\0", "BY\0", "Z\0", "\0\0\0\0",
        "\u0001\0\0\0", "\u0002\0\0\0",
    ];

    /// <summary>The detection of a file of the HEIF family only sees the brands of its first bytes, which can name both AVIF and HEIC.</summary>
    private static ImageFormat[] HeifFormats => [ImageFormat.Avif, ImageFormat.Heic];

    /// <summary>Gets the targets of the decoders: a method, since the static fields of partial files are initialized in no particular order.</summary>
    private static FuzzTarget[] GetDecoderTargets() =>
    [
        Decoder("imaging-png", [ImageFormat.Png], PngDecoderTokens, "png", GetPngDecoderSeeds),
        Decoder("imaging-gif", [ImageFormat.Gif], GifDecoderTokens, "gif"),
        Decoder("imaging-jpeg", [ImageFormat.Jpeg], JpegDecoderTokens, "jpeg", GetJpegDecoderSeeds),
        Decoder("imaging-webp", [ImageFormat.WebP], WebPDecoderTokens, "webp"),
        Decoder("imaging-qoi", [ImageFormat.Qoi], SmallFormatDecoderTokens, "qoi"),
        Decoder("imaging-bmp", [ImageFormat.Bmp], SmallFormatDecoderTokens, "bmp"),
        Decoder("imaging-tga", [ImageFormat.Tga], SmallFormatDecoderTokens, "tga"),
        Decoder("imaging-tiff", [ImageFormat.Tiff], TiffDecoderTokens, generated: GetTiffDecoderSeeds),
        Decoder("imaging-ico", [ImageFormat.Ico, ImageFormat.Cur], IconDecoderTokens, generated: GetIconDecoderSeeds),
        Decoder("imaging-ani", [ImageFormat.Ani], IconDecoderTokens, generated: GetAnimatedCursorDecoderSeeds),
        Decoder("imaging-avif", HeifFormats, HeifDecoderTokens, "avif"),
        Decoder("imaging-heic", HeifFormats, HeifDecoderTokens, "heic"),
        Decoder("imaging-jxl", [ImageFormat.JpegXl], JpegXlDecoderTokens, "jxl", () => GetEmbeddedSeeds("Seeds/jxl/")),
        Decoder("imaging-jpeg2000", [ImageFormat.Jpeg2000], Jpeg2000DecoderTokens, "jp2"),
        Decoder("imaging-openexr", [ImageFormat.OpenExr], OpenExrDecoderTokens, "exr", GetOpenExrDecoderSeeds),
    ];

    private static FuzzTarget Decoder(string name, ImageFormat[] formats, string[] tokens, string? embeddedSeeds = null, Func<IEnumerable<FuzzSeed>>? generated = null)
        => new(name, data => DecoderChecks.Check(data, formats))
        {
            Seeds = () => [.. embeddedSeeds is null ? [] : GetEmbeddedSeeds($"Seeds/decoders/{embeddedSeeds}/"), .. generated?.Invoke() ?? []],
            Dictionary = tokens,
            DictionaryEncoding = FuzzDictionaryEncoding.Binary,
        };

    private static IEnumerable<FuzzSeed> GetTiffDecoderSeeds()
    {
        using (var rgb = CreateDecoderSeedImage<Rgb24>(17, 11, 1))
        {
            yield return EncodeSeed("rgb24-deflate", rgb, new TiffEncoder());
            yield return EncodeSeed("rgb24-lzw-strips-predictor", rgb, new TiffEncoder { Compression = TiffCompression.Lzw, RowsPerStrip = 3, Predictor = TiffPredictor.HorizontalDifferencing });
            yield return EncodeSeed("rgb24-jpeg", rgb, new TiffEncoder { Compression = TiffCompression.Jpeg, JpegQuality = 80, JpegChromaSubsampling = JpegChromaSubsampling.Ratio420 });
            yield return EncodeSeed("rgb24-indexed-lzw", rgb, new TiffEncoder { Compression = TiffCompression.Lzw, PixelLayout = TiffPixelLayout.Indexed });
            yield return EncodeSeed("rgb24-tiles-planes", rgb, new TiffEncoder { TileWidth = 16, TileHeight = 16, SeparatePlanes = true });
        }

        using (var rgba = CreateDecoderSeedImage<Rgba32>(9, 7, 2))
        {
            yield return EncodeSeed("rgba32-packbits-big-endian", rgba, new TiffEncoder { Compression = TiffCompression.PackBits, BigEndian = true });
        }

        using (var gray = CreateDecoderSeedImage<Gray8>(37, 9, 3))
        {
            yield return EncodeSeed("gray8-none", gray, new TiffEncoder { Compression = TiffCompression.None });
        }

        using (var deep = CreateDecoderSeedImage<Rgba64>(6, 5, 4))
        {
            yield return EncodeSeed("rgba64-deflate-bigtiff", deep, new TiffEncoder { BigTiff = true, RowsPerStrip = 2 });
        }

        using (var floats = CreateFloatDecoderSeedImage(9, 6))
        {
            yield return EncodeSeed("rgbafloat-lzw-predictor-big-endian", floats, new TiffEncoder { Compression = TiffCompression.Lzw, BigEndian = true, Predictor = TiffPredictor.HorizontalDifferencing });
        }

        // Black-and-white images with the CCITT compressions
        using (var bilevel = Image.ImportPixelBytes<Gray8>([.. Enumerable.Range(0, 37 * 9).Select(i => (((i % 37) / 3) + (i / 37)) % 3 is 0 ? (byte)0 : (byte)255)], 37, 9))
        {
            yield return EncodeSeed("bilevel-ccitt-mh", bilevel, new TiffEncoder { Compression = TiffCompression.CcittModifiedHuffman, PixelLayout = TiffPixelLayout.Bilevel });
            yield return EncodeSeed("bilevel-ccitt-g3", bilevel, new TiffEncoder { Compression = TiffCompression.CcittGroup3, PixelLayout = TiffPixelLayout.Bilevel });
            yield return EncodeSeed("bilevel-ccitt-g4", bilevel, new TiffEncoder { Compression = TiffCompression.CcittGroup4, PixelLayout = TiffPixelLayout.Bilevel, RowsPerStrip = 4 });
        }

        // A document whose pages differ in size and pixel format
        using var collection = ImageCollection.Create(ImageCollectionKind.Pages);
        using var first = CreateDecoderSeedImage<Rgb24>(8, 6, 6);
        using var second = CreateDecoderSeedImage<Gray8>(5, 9, 7);
        using var third = CreateDecoderSeedImage<Rgba32>(4, 4, 8);
        collection.Add(first);
        collection.Add(second);
        collection.Add(third);
        yield return SaveSeed("pages", collection, new TiffEncoder { RowsPerStrip = 2 });
        yield return SaveSeed("pages-packbits-bigtiff", collection, new TiffEncoder { Compression = TiffCompression.PackBits, BigTiff = true });
    }

    private static IEnumerable<FuzzSeed> GetPngDecoderSeeds()
    {
        // Color keys whose bits above the bit depth are set: decoders mask them (PNG specification, section 11.3.1.1)
        using var gray = Image.ImportPixelBytes<Gray8>([0, 128, 255], 3, 1);
        yield return new FuzzSeed("trns-gray-high-bits", InsertPngChunk(Save(gray, new PngEncoder()), "tRNS"u8, [0xFF, 0xFF]));
        using var rgb = Image.ImportPixelBytes<Rgb24>([0, 0, 0, 1, 2, 3], 2, 1);
        yield return new FuzzSeed("trns-rgb-high-bits", InsertPngChunk(Save(rgb, new PngEncoder()), "tRNS"u8, [0x01, 0x00, 0x00, 0x00, 0x00, 0x00]));

        // A chunk after IHDR (the signature and IHDR are 33 bytes)
        static byte[] InsertPngChunk(byte[] png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            var chunk = new System.Buffers.ArrayBufferWriter<byte>();
            Internals.PngChunkWriter.Write(chunk, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(type), data);
            return [.. png.AsSpan(0, 33), .. chunk.WrittenSpan, .. png.AsSpan(33)];
        }
    }

    private static IEnumerable<FuzzSeed> GetJpegDecoderSeeds()
    {
        using var image = CreateDecoderSeedImage<Rgb24>(16, 16, 22);
        var jpeg = Save(image, new JpegEncoder());

        // JFIF and an Adobe segment of transform 0: JFIF implies YCbCr, as libjpeg-turbo reads them
        yield return new FuzzSeed("jfif-adobe-transform-0", InsertAfterFirstSegment(jpeg, [0xFF, 0xEE, 0, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, 0]));

        // Bytes between two segments, which lenient decoding skips
        yield return new FuzzSeed("bytes-between-segments", InsertAfterFirstSegment(jpeg, [0x00, 0x12, 0x34]));

        // An EXIF block whose link to the thumbnail directory points past its end: the orientation 6 of IFD0 is still read
        byte[] exif = [.. "Exif\0\0II"u8, 0x2A, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0xFF, 0xFF, 0, 0];
        yield return new FuzzSeed("exif-damaged-thumbnail-pointer", InsertAfterFirstSegment(jpeg, [0xFF, 0xE1, 0, (byte)(exif.Length + 2), .. exif]));

        // The first segment follows SOI: its length is at offset 4
        static byte[] InsertAfterFirstSegment(byte[] jpeg, ReadOnlySpan<byte> bytes)
        {
            var end = 4 + ((jpeg[4] << 8) | jpeg[5]);
            return [.. jpeg.AsSpan(0, end), .. bytes, .. jpeg.AsSpan(end)];
        }
    }

    private static IEnumerable<FuzzSeed> GetIconDecoderSeeds()
    {
        // Representations of several sizes and depths: DIB payloads up to 64 pixels per side, PNG payloads above or for 16-bit pixels
        using (var collection = ImageCollection.Create(ImageCollectionKind.Representations))
        {
            using var small = CreateDecoderSeedImage<Rgba32>(16, 16, 11);
            using var medium = CreateDecoderSeedImage<Rgb24>(32, 32, 12);
            using var large = CreateDecoderSeedImage<Rgba32>(72, 72, 13);
            using var gray = CreateDecoderSeedImage<Gray8>(24, 24, 14);
            using var deep = CreateDecoderSeedImage<Rgba64>(16, 16, 15);
            collection.Add(small);
            collection.Add(medium);
            collection.Add(large);
            collection.Add(gray);
            collection.Add(deep);
            yield return SaveSeed("ico-representations", collection, new IcoEncoder());
            yield return SaveSeed("ico-representations-png", collection, new IcoEncoder { PayloadFormat = IconPayloadFormat.Png });
        }

        // DIB payloads only: they store 8-bit samples
        using (var collection = ImageCollection.Create(ImageCollectionKind.Representations))
        {
            using var small = CreateDecoderSeedImage<Rgba32>(5, 3, 16);
            using var gray = CreateDecoderSeedImage<Gray8>(9, 4, 17);
            collection.Add(small);
            collection.Add(gray);
            yield return SaveSeed("ico-representations-dib", collection, new IcoEncoder { PayloadFormat = IconPayloadFormat.Dib });

            // The reserved byte of the entries, which some writers set to 255: it is ignored
            var reserved = SaveSeed("ico-reserved-byte", collection, new IcoEncoder { PayloadFormat = IconPayloadFormat.Dib }).Data.ToArray();
            reserved[6 + 3] = 255;
            reserved[6 + 16 + 3] = 7;
            yield return new FuzzSeed("ico-reserved-byte", reserved);
        }

        // Cursors with a hotspot per representation
        using (var collection = ImageCollection.Create(ImageCollectionKind.Representations))
        {
            using var small = CreateDecoderSeedImage<Rgba32>(12, 12, 18);
            using var large = CreateDecoderSeedImage<Rgba32>(20, 20, 19);
            collection.Add(small, new Point(3, 7));
            collection.Add(large, new Point(19, 0));
            yield return SaveSeed("cur-hotspots-dib", collection, new IcoEncoder { Kind = IconKind.Cursor, PayloadFormat = IconPayloadFormat.Dib });
            yield return SaveSeed("cur-hotspots-png", collection, new IcoEncoder { Kind = IconKind.Cursor, PayloadFormat = IconPayloadFormat.Png });
        }
    }

    private static IEnumerable<FuzzSeed> GetAnimatedCursorDecoderSeeds()
    {
        using (var animation = CreateDecoderSeedImage<Rgba32>(6, 5, 30))
        {
            animation.Frames[0].Metadata.Duration = new FrameDuration(6, 60);
            animation.Frames[0].Metadata.Hotspot = new Point(1, 1);
            using (var second = CreateDecoderSeedImage<Rgba32>(6, 5, 31))
            {
                animation.AppendFrame(second.Frames[0]).Metadata.Duration = new FrameDuration(3, 60);
            }

            // A repeated drawing is stored once and shown through the sequence table
            using (var third = animation.CloneFrame(0))
            {
                var frame = animation.AppendFrame(third.Frames[0]);
                frame.Metadata.Duration = new FrameDuration(6, 60);
                frame.Metadata.Hotspot = new Point(1, 1);
            }

            yield return EncodeSeed("three-steps", animation, new AniEncoder());
            yield return EncodeSeed("three-steps-png", animation, new AniEncoder { PayloadFormat = IconPayloadFormat.Png });
            yield return EncodeSeed("three-steps-dib", animation, new AniEncoder { PayloadFormat = IconPayloadFormat.Dib });
        }

        using var still = CreateDecoderSeedImage<Rgba64>(7, 3, 21);
        yield return EncodeSeed("still-rgba64", still, new AniEncoder());
    }

    private static IEnumerable<FuzzSeed> GetOpenExrDecoderSeeds()
    {
        using var image = CreateFloatDecoderSeedImage(19, 37);
        image.Frames[0][3, 4] = new RgbaFloat(12.5f, -3f, float.PositiveInfinity, 1f);
        using var half = image.CloneAs<RgbaHalf>();
        foreach (var compression in Enum.GetValues<OpenExrCompression>())
        {
            yield return EncodeSeed("generated-half-" + compression.ToString().ToLowerInvariant(), half, new OpenExrEncoder { Compression = compression });
            yield return EncodeSeed("generated-float-" + compression.ToString().ToLowerInvariant(), image, new OpenExrEncoder { Compression = compression });
        }

        yield return EncodeSeed("generated-half-tiles", half, new OpenExrEncoder { Tiling = new OpenExrTiling { TileWidth = 16, TileHeight = 16 } });
    }

    /// <summary>Creates an image whose samples cover their range, from the bytes of a pattern.</summary>
    private static Image<TPixel> CreateDecoderSeedImage<TPixel>(int width, int height, int salt)
        where TPixel : unmanaged
    {
        var bytes = new byte[width * height * System.Runtime.InteropServices.Marshal.SizeOf<TPixel>()];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)((i * 37) + (i / 7 * 11) + salt);
        }

        return Image.ImportPixelBytes<TPixel>(bytes, width, height);
    }

    /// <summary>Creates an image of finite floating-point samples, some of them outside [0, 1].</summary>
    private static Image<RgbaFloat> CreateFloatDecoderSeedImage(int width, int height)
    {
        var bytes = new byte[width * height * 4 * sizeof(float)];
        for (var i = 0; i < bytes.Length / sizeof(float); i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * sizeof(float)), ((i * 37) % 23 / 16f) - 0.25f);
        }

        var image = Image.ImportPixelBytes<RgbaFloat>(bytes, width, height);
        image.Metadata.TransferFunction = Metadata.ColorTransferFunction.Linear;
        return image;
    }

    private static FuzzSeed EncodeSeed(string name, Image image, ImageEncoder encoder) => new(name, Save(image, encoder));

    private static FuzzSeed SaveSeed(string name, ImageCollection collection, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        collection.Save(stream, encoder);
        return new FuzzSeed(name, stream.ToArray());
    }
}
