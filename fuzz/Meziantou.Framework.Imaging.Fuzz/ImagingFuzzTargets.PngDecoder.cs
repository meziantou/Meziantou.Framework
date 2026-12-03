using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A raw PNG or APNG file (the chunks, the animation, the ICC profile, the EXIF block and the text chunks), checked by
/// <see cref="RawImageTarget"/>: the identifications, the load and the sequential reader agree.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The signature, the chunk types and the zlib headers. A property: All, in another file of the class, reads it, and
    // the initializers of the files of a partial class run in no defined order
    private static string[] PngDecoderTokens =>
    [
        RawToken(0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A),
        "IHDR", "PLTE", "IDAT", "IEND", "tRNS", "gAMA", "cHRM", "sRGB", "iCCP", "eXIf", "tEXt", "zTXt", "iTXt", "bKGD", "pHYs", "sBIT",
        "sPLT", "hIST", "tIME", "acTL", "fcTL", "fdAT", "cICP", "mDCV", "cLLI", "XML:com.adobe.xmp", "Comment", "Raw profile type exif",
        "\0\0\0\r", "\0\0\0\u0008", "\0\0\0\u001A", "\0\0\0\0", RawToken(0xFF, 0xFF, 0xFF, 0xFF),
        RawToken(0x78, 0x9C), RawToken(0x78, 0x01), RawToken(0x78, 0xDA), "\u0001\0\0", "\u0008\u0002", "\u0008\u0006", "\u0010\u0006", "\u0008\u0003", "\u0001\0",
    ];

    private static void PngDecoderTarget(ReadOnlySpan<byte> data) => RawImageTarget(data, ImageFormat.Png);

    private static IEnumerable<FuzzSeed> GetPngDecoderSeeds() => GetEmbeddedSeeds("Seeds/png/");
}
