using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// A raw GIF file (the blocks, the LZW image data, the animation), checked by <see cref="RawImageTarget"/>: the
/// identifications, the load and the sequential reader agree.
/// </summary>
public static partial class ImagingFuzzTargets
{
    // The signatures, the block tags and the application identifiers. A property: All, in another file of the class,
    // reads it, and the initializers of the files of a partial class run in no defined order
    private static string[] GifDecoderTokens =>
    [
        "GIF87a", "GIF89a", RawToken(0x21, 0xF9, 0x04), RawToken(0x21, 0xFF, 0x0B), RawToken(0x21, 0xFE), "!\u0001\u000C", ",", ";", "\0",
        "NETSCAPE2.0", "ANIMEXTS1.0", "XMP DataXMP", "ICCRGBG1012", "\u0003\u0001\0\0", "\u0002", "\u0008", RawToken(0x80), RawToken(0xF7), RawToken(0xFF),
    ];

    private static void GifDecoderTarget(ReadOnlySpan<byte> data) => RawImageTarget(data, ImageFormat.Gif);

    private static IEnumerable<FuzzSeed> GetGifDecoderSeeds() => GetEmbeddedSeeds("Seeds/gif/");
}
