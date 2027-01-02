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
    private static byte[][] PngDecoderTokens => FuzzDictionary.Binary([
        "\u0089PNG\r\n\u001A\n", "IHDR", "PLTE", "IDAT", "IEND", "tRNS", "gAMA", "cHRM", "sRGB", "iCCP", "sBIT", "bKGD", "hIST", "pHYs", "sPLT", "tIME",
        "tEXt", "zTXt", "iTXt", "eXIf", "cICP", "mDCV", "cLLI", "acTL", "fcTL", "fdAT", "\r\n\u001A\n", "\0\0\0\r", "\0\0\0\0",
        "x\u0001", "x^", "XML:com.adobe.xmp", "\b\u0006\0\0\0", "\b\u0002\0\0\0", "\u0010\u0006\0\0\0", "\b\u0003\0\0\0",
    ]);

    private static byte[][] GifDecoderTokens => FuzzDictionary.Binary([
        "GIF87a", "GIF89a", "!ù\u0004", "!ÿ\u000BNETSCAPE2.0", "!ÿ\u000BXMP DataXMP", "!ÿ\u000BICCRGBG1012", "!þ",
        "!\u0001", ",\0\0\0\0", ";", "\0", "\u0003\u0001\0\0\0", "\u0004", "\u0002", "\u0008", "\u0080", "÷",
    ]);

    private static byte[][] JpegDecoderTokens => FuzzDictionary.Binary([
        // Markers: start and end of image, frames (baseline, extended, progressive, lossless, arithmetic), tables, scans, restart, application segments, comments
        "ÿØ", "ÿÙ", "ÿÀ", "ÿÁ", "ÿÂ", "ÿÃ", "ÿÉ", "ÿÊ", "ÿË",
        "ÿÄ", "ÿÌ", "ÿÛ", "ÿÝ", "ÿÚ", "ÿÐ", "ÿ×", "ÿà", "ÿá",
        "ÿâ", "ÿî", "ÿþ", "ÿÜ", "ÿÞ", "ÿß", "ÿ\u0000", "ÿÿ",
        "JFIF\0", "JFXX\0", "Exif\0\0", "ICC_PROFILE\0", "Adobe", "http://ns.adobe.com/xap/1.0/\0", "http://ns.adobe.com/xmp/extension/\0",
        "MPF\0", "II*\0", "MM\0*", "\0\u0010", "\0\u0011", "\u0008", "\u000C", "\u0001\u0011\0", "\u0002\u0011\u0001", "\u0003\u0011\u0001",
        "\u0001\"\0", "\u0004", "\0\u0004",
    ]);

    private static byte[][] WebPDecoderTokens => FuzzDictionary.Binary([
        "RIFF", "WEBP", "VP8 ", "VP8L", "VP8X", "ALPH", "ANIM", "ANMF", "ICCP", "EXIF", "XMP ", "\u009D\u0001*", "/", "\0\0\0\0",
        "\u0010\0\0\0", "\u0002\0\0\0", "\u0004\0\0\0",
    ]);

    private static byte[][] SmallFormatDecoderTokens => FuzzDictionary.Binary([
        "qoif", "\u0003\0", "\u0004\u0001", "\0\0\0\0\0\0\0\u0001", "BM", "BA", "CI", "CP", "IC", "PT", "(\0\0\0", "l\0\0\0", "|\0\0\0",
        "\u0001\0\u0018\0", "\u0001\0 \0", "\u0001\0\u0008\0", "\u0001\0\u0004\0", "\u0001\0\u0001\0", "\u0003\0\0\0", "\u0006\0\0\0",
        "BGRs", "Win ", "LINK", "MBED", "TRUEVISION-XFILE.\0", "\u0002\0\0", "\u0001\u0001\0", "\u000A\0\0", "\u0003\0\0", "\u000B\0\0",
        "\0\0\0\0", "\u0010\0", " \0", "\u0008\0",
    ]);

    private static byte[][] TiffDecoderTokens => FuzzDictionary.Binary([
        "II*\0", "MM\0*", "II+\0\u0008\0\0\0", "MM\0+\0\u0008\0\0", "\0\u0001\u0003\0\u0001\0\0\0", "\u0001\u0001\u0003\0\u0001\0\0\0",
        "\u0002\u0001\u0003\0", "\u0003\u0001\u0003\0", "\u0006\u0001\u0003\0", "\u0011\u0001\u0004\0", "\u0015\u0001\u0003\0",
        "\u0016\u0001\u0004\0", "\u0017\u0001\u0004\0", "\u001C\u0001\u0003\0", "=\u0001\u0003\0", "@\u0001\u0003\0",
        "B\u0001\u0003\0", "C\u0001\u0003\0", "D\u0001\u0004\0", "E\u0001\u0004\0", "R\u0001\u0003\0",
        "S\u0001\u0003\0", "J\u0001\u0004\0", "\u0012\u0001\u0003\0", "\u0001\0", "\u0005\0", "\u0007\0", "\u0008\0",
        "\0\0\0\0", "\u0001\0\0\0", "\u0003\0", "\u0004\0", "\u0010\0", " \0",
    ]);

    private static byte[][] IconDecoderTokens => FuzzDictionary.Binary([
        "\0\0\u0001\0", "\0\0\u0002\0", "\u0001\0", "\u0002\0", "(\0\0\0", "\u0001\0 \0", "\u0001\0\u0018\0", "\u0001\0\u0008\0",
        "\u0001\0\u0004\0", "\u0001\0\u0001\0", "\u0089PNG\r\n\u001A\n", "IHDR", "IDAT", "IEND", "RIFF", "ACON", "anih", "rate", "seq ", "LIST",
        "fram", "icon", "INFO", "INAM", "IART", "$\0\0\0", "\0\0\0\0", "\u0001\0\0\0", "\u0003\0\0\0",
    ]);

    private static byte[][] HeifDecoderTokens => FuzzDictionary.Binary([
        "ftyp", "avif", "avis", "heic", "heix", "hevc", "heim", "heis", "mif1", "msf1", "miaf", "MA1B", "MA1A", "meta", "hdlr",
        "pict", "pitm", "iloc", "iinf", "infe", "iref", "auxl", "thmb", "dimg", "cdsc", "iprp", "ipco", "ipma", "ispe", "pixi",
        "av1C", "hvcC", "colr", "nclx", "prof", "rICC", "irot", "imir", "clap", "pasp", "auxC", "urn:mpeg:mpegB:cicp:systems:auxiliary:alpha",
        "urn:mpeg:hevc:2015:auxid:1", "grid", "iden", "av01", "hvc1", "Exif", "mime", "idat", "mdat", "moov", "mvhd", "trak", "tkhd",
        "mdia", "mdhd", "minf", "stbl", "stsd", "stts", "stsc", "stsz", "stco", "co64", "stss", "edts", "elst", "\0\0\0\0", "\u0001\0\0\0",
    ]);

    private static byte[][] JpegXlDecoderTokens => FuzzDictionary.Binary([
        "\0\0\0\u000CJXL \r\n\u0087\n", "ÿ\n", "ftyp", "jxl ", "jxlc", "jxlp", "jxll", "jbrd", "Exif", "xml ", "jumb", "brob", "jxli", "\0\0\0\0", "\u0001\0\0\0",
    ]);

    private static byte[][] Jpeg2000DecoderTokens => FuzzDictionary.Binary([
        // The signature box, then the markers of the codestream: SOC, SIZ, COD, COC, QCD, QCC, RGN, POC, CAP, TLM, SOT, SOP, EPH, SOD, EOC
        "\0\0\0\u000CjP  \r\n\u0087\n", "ÿOÿQ", "ÿO", "ÿQ", "ÿR", "ÿS", "ÿ\\",
        "ÿ]", "ÿ^", "ÿ_", "ÿP", "ÿU", "ÿ\u0090", "ÿ\u0091", "ÿ\u0092", "ÿ\u0093",
        "ÿÙ", "ftyp", "jp2 ", "jph ", "jp2h", "ihdr", "colr", "bpcc", "pclr", "cmap", "cdef", "res ",
        "resc", "resd", "jp2c", "uuid", "xml ", "asoc", "lbl ", "\0\0\0\0", "\u0001\0\0\0", "\u0001\u0001", "\0\u0001", "\u0007\u0001\u0001",
    ]);

    private static byte[][] OpenExrDecoderTokens => FuzzDictionary.Binary([
        "v/1\u0001", "\u0002\0\0\0", "\u0002\u0002\0\0", "\u0002\u0010\0\0", "channels\0chlist\0", "compression\0compression\0\u0001\0\0\0",
        "dataWindow\0box2i\0\u0010\0\0\0", "displayWindow\0box2i\0\u0010\0\0\0", "lineOrder\0lineOrder\0\u0001\0\0\0",
        "pixelAspectRatio\0float\0\u0004\0\0\0", "screenWindowCenter\0v2f\0\u0008\0\0\0", "screenWindowWidth\0float\0\u0004\0\0\0",
        "tiles\0tiledesc\0\u0009\0\0\0", "name\0string\0", "type\0string\0", "scanlineimage", "tiledimage", "deepscanline", "deeptile",
        "chunkCount\0int\0\u0004\0\0\0", "version\0int\0", "R\0", "G\0", "B\0", "A\0", "Y\0", "RY\0", "BY\0", "Z\0", "\0\0\0\0",
        "\u0001\0\0\0", "\u0002\0\0\0",
    ]);

    /// <summary>The detection of a file of the HEIF family only sees the brands of its first bytes, which can name both AVIF and HEIC.</summary>
    private static ImageFormat[] HeifFormats => [ImageFormat.Avif, ImageFormat.Heic];

    [FuzzTarget("imaging-png")]
    [FuzzMutator(typeof(PngMutator))]
    [FuzzSeedSource(nameof(GetPngFileSeeds))]
    [FuzzSeedSource(nameof(GetPngDecoderSeeds))]
    [FuzzDictionary(nameof(PngDecoderTokens))]
    internal static void PngDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.Png]);

    private static IEnumerable<(string Name, byte[] Data)> GetPngFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/png/");

    [FuzzTarget("imaging-gif", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetGifFileSeeds))]
    [FuzzDictionary(nameof(GifDecoderTokens))]
    internal static void GifDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.Gif]);

    private static IEnumerable<(string Name, byte[] Data)> GetGifFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/gif/");

    [FuzzTarget("imaging-jpeg", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetJpegFileSeeds))]
    [FuzzSeedSource(nameof(GetJpegDecoderSeeds))]
    [FuzzDictionary(nameof(JpegDecoderTokens))]
    internal static void JpegDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.Jpeg]);

    private static IEnumerable<(string Name, byte[] Data)> GetJpegFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/jpeg/");

    [FuzzTarget("imaging-webp")]
    [FuzzSeedSource(nameof(GetWebPFileSeeds))]
    [FuzzDictionary(nameof(WebPDecoderTokens))]
    internal static void WebPDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.WebP]);

    private static IEnumerable<(string Name, byte[] Data)> GetWebPFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/webp/");

    [FuzzTarget("imaging-qoi")]
    [FuzzSeedSource(nameof(GetQoiFileSeeds))]
    [FuzzDictionary(nameof(SmallFormatDecoderTokens))]
    internal static void QoiDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.Qoi]);

    private static IEnumerable<(string Name, byte[] Data)> GetQoiFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/qoi/");

    [FuzzTarget("imaging-bmp")]
    [FuzzSeedSource(nameof(GetBmpFileSeeds))]
    [FuzzDictionary(nameof(SmallFormatDecoderTokens))]
    internal static void BmpDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.Bmp]);

    private static IEnumerable<(string Name, byte[] Data)> GetBmpFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/bmp/");

    [FuzzTarget("imaging-tga")]
    [FuzzSeedSource(nameof(GetTgaFileSeeds))]
    [FuzzDictionary(nameof(SmallFormatDecoderTokens))]
    internal static void TgaDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.Tga]);

    private static IEnumerable<(string Name, byte[] Data)> GetTgaFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/tga/");

    [FuzzTarget("imaging-tiff")]
    [FuzzSeedSource(nameof(GetTiffDecoderSeeds))]
    [FuzzDictionary(nameof(TiffDecoderTokens))]
    internal static void TiffDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.Tiff]);

    [FuzzTarget("imaging-ico", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetIconDecoderSeeds))]
    [FuzzDictionary(nameof(IconDecoderTokens))]
    internal static void IcoDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.Ico, ImageFormat.Cur]);

    [FuzzTarget("imaging-ani")]
    [FuzzSeedSource(nameof(GetAnimatedCursorDecoderSeeds))]
    [FuzzDictionary(nameof(IconDecoderTokens))]
    internal static void AniDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.Ani]);

    [FuzzTarget("imaging-avif", MaxLength = 40 * 1024)]
    [FuzzMutator(typeof(HeifFileMutator))]
    [FuzzSeedSource(nameof(GetAvifFileSeeds))]
    [FuzzDictionary(nameof(HeifDecoderTokens))]
    internal static void AvifDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, HeifFormats);

    private static IEnumerable<(string Name, byte[] Data)> GetAvifFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/avif/");

    [FuzzTarget("imaging-heic", MaxLength = 32 * 1024)]
    [FuzzMutator(typeof(HeifFileMutator))]
    [FuzzSeedSource(nameof(GetHeicFileSeeds))]
    [FuzzDictionary(nameof(HeifDecoderTokens))]
    internal static void HeicDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, HeifFormats);

    private static IEnumerable<(string Name, byte[] Data)> GetHeicFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/heic/");

    [FuzzTarget("imaging-jxl", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetJpegXlFileSeeds))]
    [FuzzSeedSource(nameof(GetJpegXlConformanceSeeds))]
    [FuzzSeedSource(nameof(GetJpegXlNoiseSeeds))]
    [FuzzSeedSource(nameof(GetJpegXlPatchesSeeds))]
    [FuzzDictionary(nameof(JpegXlDecoderTokens))]
    internal static void JpegXlDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.JpegXl]);

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/jxl/");

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlConformanceSeeds() => GetEmbeddedSeeds("Seeds/jxl/");

    private static IEnumerable<(string Name, byte[] Data)> GetJpegXlNoiseSeeds()
    {
        // A flat image of 300x258 pixels with the noise of a photograph (cjxl 0.13.0, --photon_noise_iso=6400): the last row of
        // groups has fewer rows than the filter of the noise reads
        yield return ("noise-300x258", Convert.FromBase64String("/woICFaChOJCEDCBKABQwQsMAAAAAAAAAAAMMAABBRiAQAK1nyAAABUakgQUDAAAYAEw4cJFCTYAkHMEE2pgTk0XeWp9/UNI/w9BFwjIkTcIwXeDiTUAEAYQC1DggvhxP26McZESg5dAFGIMAA1gLVsAQAgoDB6vY9XhFwKFH1CkRxeMz/YLAEmavhxI0nD3Q5IGkowwNQABc08OUZIA"));
    }

    // The timeout is the one of the campaigns (eng/run-fuzz.ps1), for the replay of the regressions named timeout-*: it starts
    // a process for them, whose first execution takes about 1 s of CPU time (the JIT, then the AVIF encoder in unoptimized
    // code). The default timeout of 10 s is elapsed time: it expired when other tests kept the cores of the machine busy
    [FuzzTarget("imaging-jpeg2000", MaxLength = 8 * 1024, TimeoutMs = 30_000)]
    [FuzzSeedSource(nameof(GetJpeg2000FileSeeds))]
    [FuzzSeedSource(nameof(GetJpeg2000TileSeeds))]
    [FuzzDictionary(nameof(Jpeg2000DecoderTokens))]
    internal static void Jpeg2000Decoder(ReadOnlySpan<byte> data)
    {
        DecoderChecks.Check(data, [ImageFormat.Jpeg2000]);
        DecoderChecks.CheckJpeg2000Rows(data);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpeg2000FileSeeds() => GetEmbeddedSeeds("Seeds/decoders/jp2/");

    /// <summary>The tiles that a decode at a reduced scale or of an area handles on their own, written by opj_compress 2.5.4.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetJpeg2000TileSeeds()
    {
        // The tiles of 5x3 pixels start at odd positions, and the last ones have no sample of the sub-sampled components
        yield return ("odd-tiles-of-subsampled-components", Convert.FromBase64String(
            "/0//UQAvAAAAAAAQAAAACgAAAAAAAAAAAAAABQAAAAMAAAAAAAAAAAADBwEBBwICBwIC/1IADAAAAAEAAQQEAAH/XAAHQEBISFD/ZAAlAAFDcmVhdGVkIGJ5IE9wZW5KUEVHIHZlcnNpb24gMi41LjT/kA" +
            "AKAAAAAABJAAH/k8+0HAbb7hRgqjXD5wQL+M+0DAWLzcfaBz8AOH2gQBCL5w2D5AuLx9oDPwA4/ABABAPucwSh9QGAAZlP/5AACgABAAAATAAB/5PPtBQN0geKVsPnAgLD5wIIx9oPH2gcPtAgDkmwfWK/" +
            "QwYxEwuXw+oCj7QICD8FycPqAo+0Dn5gIAAPBv9/B/+QAAoAAgAAAE4AAf+Tz7QcBAv/MZMMF8D4QQnD5wQBz8faBz8ASPwAgAHcswMhSX8DA8faBx9oFPzAgAveHwGfDF/PwA4fUBAL4cYAH/+QAAoAAw" +
            "AAABQAAf+Tz8AMCerZ/5AACgAEAAAAOQAB/5PB8gMMxj/PtAwKkKfPtAwC/B/D6gKfgDR+AGAJPxRjYDDsfwa2v4DPwAQE/5AACgAFAAAAOgAB/5PD5wQGOcPnBAR/wPhBB8PqA5+ALH4AYAnC9QTfZPc/" +
            "DaJfz8AIAcfH2gQHIf+QAAoABgAAAD8AAf+Tx9QIC/DIFcPnAgLD5wQGv8faBT8AiPwAgANXCGBr4HsWgl8IW8PqAwmYf8/ADANi/v+QAAoABwAAABkAAf+TwfOCj8AMBX8Jy3H/kAAKAAgAAABJAAH/k8" +
            "+0HA3YrcnJXzfPtAwA5KfPtAwMHt/H2gcfaBw+0CAGyTkFcB8BL6H1Ac/MBAj9bwfPwAYfUBgHCFFn/5AACgAJAAAATQAB/5PPtBQL7v73f8HyAgF/w+cCBMfaDx9oHPzAwAHe3KEuTIcG848Ei7/D6gKP" +
            "tAgIPwMZw+oCj7QKfmAgAA8ETwf/kAAKAAoAAABMAAH/k8+0HAqvj99tDq/B8gEJwCEDx9oHPwBI/ACAC8IZDb3tTwu/x9oHH2gU/MCAC94fCF8Li8faBw+oCAn8bwl3/5AACgALAAAAFAAB/5PPwAwFfx" +
            "v/kAAKAAwAAAAbAAH/k8/AFn5gQAwkB6DVB5//kAAKAA0AAAAdAAH/k8/AEn5goADtQ38LWWFyf/+QAAoADgAAABYAAf+Tz8AUDQ87b9f/kAAKAA8AAAATAAH/k8/MCAm3/9k="));

        // The header of the second tile gives it no decomposition level, the main header two
        yield return ("tile-with-fewer-decomposition-levels", Convert.FromBase64String(
            "/0//UQApAAAAAAAoAAAAGAAAAAAAAAAAAAAAFAAAABgAAAAAAAAAAAABBwEB/1IADAAAAAEAAgQEAAH/XAAKQEBISFBISFD/ZAAlAAFDcmVhdGVkIGJ5IE9wZW5KUEVHIHZlcnNpb24gMi41LjT/kAAKAA" +
            "AAAADiAAH/k9+A8AwWsyhJqiycW7Y4u3Uy2rkr5mcDq45haUg0mN/ggc/AVj7Q6PwDgEtN4osEopDatv1w64uEHzq8dxgYvykzU8wyFz6hDlylmoh/KfaHo4XQI27BBPJzpBfPwLo+0fj8CMB0/FVCVbX6" +
            "lqpU0/OjhNd9DhwjlZlRM8guUIUsZBtYxfM+v+UxhKDyFwrdUcTEcS2ELTn06vK04QItbMZsAHb7NDAndPvR15ms/DWTx3Fp554mTl+DW5I/8MMJxjcUUMtm1DXgGgJV2n9YeN5yNzb0/5AACgABAAAB5w" +
            "AB/1IADAAAAAEAAAQEAAH/XAAEQED/k9+G4IBPykRtYp/YASQ9Z0GDU13MKE1GmOtq/eY9ySruuM+ZCozUc2PbaJGU3tlhXXybqDQQPDwiRwQOmwAZTMWgViMvYQTcIuH5VulYM/5ErNKc7IvTPsKSpRxn" +
            "44oM79KLDbLCHDpGx85ZcLb3i4sQXPOOIc2/r4vp/mRmuQ6b6yN04R/9Pr/JoLcGTda2GgtC0pPio9BBVHCoJknV5kQJOgT4o1xPLftzgFW0G0Hociy3hhbrNKHYOiQ2xj7ABHRqQ9tSsDlXc7vNA7M+T7" +
            "lCEOGWetypY30k2hrBq44UIb/KlNx7IqvF7jvOVMJ+SBNgPpi0Nw8MvG+fnAAFSXj80MEJMoVIlut77H5b4VSLBaesMNp3Mby4tr3okb1u5WIPT8cCRXIbvxxu1j4jSyJqB76HPr+NcxENhsMfnGerHPqh" +
            "eoovfd5iVgO/Br4oGj/VTYHPCn3rPWwsYcUut8ZbpSYZNRZU5Smd+dessPHBoYVB8JiGkbNRqoNwFfSf5q2iUi7wyOycINjMYKq3lCSRnO+LJXkDl5FpgwQqflojDi3XIDIiLjVuAJRtjkIJQz6LhMxgqT" +
            "dUgKBnO+LJ0aEULJWBf//Z"));
    }

    [FuzzTarget("imaging-openexr", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetOpenExrFileSeeds))]
    [FuzzSeedSource(nameof(GetOpenExrDecoderSeeds))]
    [FuzzDictionary(nameof(OpenExrDecoderTokens))]
    internal static void OpenExrDecoder(ReadOnlySpan<byte> data) => DecoderChecks.Check(data, [ImageFormat.OpenExr]);

    private static IEnumerable<(string Name, byte[] Data)> GetOpenExrFileSeeds() => GetEmbeddedSeeds("Seeds/decoders/exr/");

    private static IEnumerable<(string Name, byte[] Data)> GetTiffDecoderSeeds()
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

        yield return ("first-page-unsupported", CreateTiffPages(99, 1));
        yield return ("second-page-unsupported", CreateTiffPages(1, 99));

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

        // Gray pages of one pixel that share their strip, with the given compressions
        static byte[] CreateTiffPages(params ReadOnlySpan<ushort> compressions)
        {
            const int DirectoryLength = 2 + (9 * 12) + 4;
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write("II*\0"u8);
            writer.Write(10);
            writer.Write((ushort)128);
            for (var i = 0; i < compressions.Length; i++)
            {
                writer.Write((ushort)9);
                foreach (var (tag, value) in new (ushort, int)[] { (256, 1), (257, 1), (258, 8), (259, compressions[i]), (262, 1), (273, 8), (277, 1), (278, 1), (279, 1) })
                {
                    writer.Write(tag);
                    writer.Write((ushort)4);
                    writer.Write(1);
                    writer.Write(value);
                }

                writer.Write(i == compressions.Length - 1 ? 0 : 10 + ((i + 1) * DirectoryLength));
            }

            return stream.ToArray();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPngDecoderSeeds()
    {
        // Color keys whose bits above the bit depth are set: decoders mask them (PNG specification, section 11.3.1.1)
        using var gray = Image.ImportPixelBytes<Gray8>([0, 128, 255], 3, 1);
        yield return ("trns-gray-high-bits", InsertPngChunk(Save(gray, new PngEncoder()), "tRNS"u8, [0xFF, 0xFF]));
        using var rgb = Image.ImportPixelBytes<Rgb24>([0, 0, 0, 1, 2, 3], 2, 1);
        yield return ("trns-rgb-high-bits", InsertPngChunk(Save(rgb, new PngEncoder()), "tRNS"u8, [0x01, 0x00, 0x00, 0x00, 0x00, 0x00]));

        // What lenient decoding ignores: a pHYs chunk of the wrong length, the palette of a grayscale image, a chunk whose CRC is
        // wrong, and data in IEND
        yield return ("phys-length", InsertPngChunk(Save(gray, new PngEncoder()), "pHYs"u8, [0, 0, 0, 1, 0, 0, 0, 1]));
        yield return ("plte-gray", InsertPngChunk(Save(gray, new PngEncoder()), "PLTE"u8, [1, 2, 3]));
        var corrupted = InsertPngChunk(Save(gray, new PngEncoder()), "tEXt"u8, "Title\0text"u8);
        corrupted[33 + 8 + 10] ^= 1;
        yield return ("text-crc", corrupted);
        var end = new System.Buffers.ArrayBufferWriter<byte>();
        Internals.PngChunkWriter.Write(end, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian("IEND"u8), [1, 2, 3]);
        yield return ("iend-data", [.. Save(gray, new PngEncoder()).AsSpan(..^12), .. end.WrittenSpan]);

        // A chunk after IHDR (the signature and IHDR are 33 bytes)
        static byte[] InsertPngChunk(byte[] png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            var chunk = new System.Buffers.ArrayBufferWriter<byte>();
            Internals.PngChunkWriter.Write(chunk, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(type), data);
            return [.. png.AsSpan(0, 33), .. chunk.WrittenSpan, .. png.AsSpan(33)];
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJpegDecoderSeeds()
    {
        using var image = CreateDecoderSeedImage<Rgb24>(16, 16, 22);
        var jpeg = Save(image, new JpegEncoder());

        // JFIF and an Adobe segment of transform 0: JFIF implies YCbCr, as libjpeg-turbo reads them
        yield return ("jfif-adobe-transform-0", InsertAfterFirstSegment(jpeg, [0xFF, 0xEE, 0, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, 0]));

        // Bytes between two segments, which lenient decoding skips
        yield return ("bytes-between-segments", InsertAfterFirstSegment(jpeg, [0x00, 0x12, 0x34]));

        // An EXIF block whose link to the thumbnail directory points past its end: the orientation 6 of IFD0 is still read
        byte[] exif = [.. "Exif\0\0II"u8, 0x2A, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0xFF, 0xFF, 0, 0];
        yield return ("exif-damaged-thumbnail-pointer", InsertAfterFirstSegment(jpeg, [0xFF, 0xE1, 0, (byte)(exif.Length + 2), .. exif]));

        // The components of a JFIF file are YCbCr whatever their identifiers: the JPEG XL recompression keeps both
        var frame = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xC0]);
        var scan = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]);
        byte[] renamed = [.. jpeg];
        for (var i = 0; i < 3; i++)
        {
            renamed[frame + 10 + (3 * i)] = renamed[scan + 5 + (2 * i)] = "RGB"u8[i];
        }

        yield return ("jfif-components-named-rgb", renamed);

        // The files without Huffman tables use the typical ones, which the lenient decoding knows
        var typical = Save(image, new JpegEncoder { OptimizeHuffmanTables = false });
        var tables = typical.AsSpan().IndexOf([(byte)0xFF, (byte)0xC4]);
        yield return ("no-huffman-tables", [.. typical.AsSpan(0, tables), .. typical.AsSpan(tables + 2 + ((typical[tables + 2] << 8) | typical[tables + 3]))]);

        // The first segment follows SOI: its length is at offset 4
        static byte[] InsertAfterFirstSegment(byte[] jpeg, ReadOnlySpan<byte> bytes)
        {
            var end = 4 + ((jpeg[4] << 8) | jpeg[5]);
            return [.. jpeg.AsSpan(0, end), .. bytes, .. jpeg.AsSpan(end)];
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIconDecoderSeeds()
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
            yield return ("ico-reserved-byte", reserved);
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

    private static IEnumerable<(string Name, byte[] Data)> GetAnimatedCursorDecoderSeeds()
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

    private static IEnumerable<(string Name, byte[] Data)> GetOpenExrDecoderSeeds()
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

    private static (string Name, byte[] Data) EncodeSeed(string name, Image image, ImageEncoder encoder) => (name, Save(image, encoder));

    private static (string Name, byte[] Data) SaveSeed(string name, ImageCollection collection, ImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        collection.Save(stream, encoder);
        return (name, stream.ToArray());
    }
}
