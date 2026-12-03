using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A raw WebP file (lossy, lossless, extended with alpha, metadata and animation), checked by
/// <see cref="RawImageTarget"/>: the identifications, the load and the sequential reader agree.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The FourCCs of the RIFF container, and the signatures of the VP8 and VP8L bitstreams. A property: All, in another
    // file of the class, reads it, and the initializers of the files of a partial class run in no defined order
    private static string[] WebPDecoderTokens =>
    [
        "RIFF", "WEBP", "VP8 ", "VP8L", "VP8X", "ANIM", "ANMF", "ALPH", "ICCP", "EXIF", "XMP ", RawToken(0x9D, 0x01, 0x2A), "/",
        "\0\0\0\0", RawToken(0xFF, 0xFF, 0xFF, 0xFF), "\u0010\0\0\0", "\n\0\0\0", "\u0012\0\0\0", "\u0006\0\0\0", "\u0002", "\u0010", " ", "\u0008",
    ];

    private static void WebPDecoderTarget(ReadOnlySpan<byte> data) => RawImageTarget(data, ImageFormat.WebP);

    private static IEnumerable<FuzzSeed> GetWebPDecoderSeeds() => GetEmbeddedSeeds("Seeds/webp/");
}
