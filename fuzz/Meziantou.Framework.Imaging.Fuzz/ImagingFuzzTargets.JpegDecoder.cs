using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A raw JPEG file (baseline, extended, progressive, lossless, arithmetic coding, CMYK, metadata segments), checked by
/// <see cref="RawImageTarget"/>: the identifications, the load, the sequential reader and a region agree.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The markers and the identifiers of the application segments. A property: All, in another file of the class, reads
    // it, and the initializers of the files of a partial class run in no defined order
    private static string[] JpegDecoderTokens =>
    [
        RawToken(0xFF, 0xD8), RawToken(0xFF, 0xD9), RawToken(0xFF, 0xC0), RawToken(0xFF, 0xC1), RawToken(0xFF, 0xC2), RawToken(0xFF, 0xC3),
        RawToken(0xFF, 0xC9), RawToken(0xFF, 0xCA), RawToken(0xFF, 0xCB), RawToken(0xFF, 0xC4), RawToken(0xFF, 0xCC), RawToken(0xFF, 0xDA),
        RawToken(0xFF, 0xDB), RawToken(0xFF, 0xDD), RawToken(0xFF, 0xDC), RawToken(0xFF, 0xD0), RawToken(0xFF, 0xD7), RawToken(0xFF, 0xE0),
        RawToken(0xFF, 0xE1), RawToken(0xFF, 0xE2), RawToken(0xFF, 0xEE), RawToken(0xFF, 0xFE), RawToken(0xFF, 0x00), RawToken(0xFF, 0xFF),
        "JFIF\0", "JFXX\0", "Exif\0\0", "ICC_PROFILE\0", "Adobe", "http://ns.adobe.com/xap/1.0/\0", "MPF\0", "II*\0", "MM\0*",
        "\0\u0011\u0008", "\0\u000B\u0008", "\0C\0", "\u0001\u0011\0", "\u0002\u0011\u0001", "\u0003\u0011\u0001", "\"", "\u0011", "\u0012", "!", "A",
    ];

    private static void JpegDecoderTarget(ReadOnlySpan<byte> data) => RawImageTarget(data, ImageFormat.Jpeg);

    private static IEnumerable<FuzzSeed> GetJpegDecoderSeeds() => GetEmbeddedSeeds("Seeds/jpeg/");
}
