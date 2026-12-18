using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The raw AV1 and HEVC streams of the golden corpus, wrapped by the targets into AVIF and HEIC files (<see cref="FuzzAv1Stream"/>,
/// <see cref="FuzzHevcStream"/>) and checked as any decoded file (<see cref="DecoderChecks"/>). Their mutators change the streams
/// at the level of their units before they are wrapped, so that the container stays the one of the new stream and the
/// mutations reach the decoders: <see cref="Av1StreamMutator"/> and <see cref="HevcStreamMutator"/>.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static byte[][] Av1StreamTokens => FuzzDictionary.Binary([
        // The headers of the units: sequence header, temporal delimiter, frame header, tile group, metadata, frame, redundant frame header, tile list, padding
        "\n", "\u0012\0", "\u001A", "\"", "*", "2", ":", "B", "z", "\u000E", "\u0016", "\u0080\u0001", "\0",
    ]);

    private static byte[][] HevcStreamTokens => FuzzDictionary.Binary([
        // Start codes, and the headers of the NAL units: VPS, SPS, PPS, AUD, EOS, EOB, SEI, IDR, CRA, trailing pictures
        "\0\0\0\u0001", "\0\0\u0001", "@\u0001", "B\u0001", "D\u0001", "F\u0001P", "H\u0001", "J\u0001", "N\u0001", "P\u0001", "&\u0001", "(\u0001",
        "*\u0001", "\u0002\u0001", "\0\u0001", "\0\0\u0003",
    ]);

    [FuzzTarget("imaging-av1-stream", MaxLength = 40 * 1024)]
    [FuzzMutator(typeof(Av1StreamMutator))]
    [FuzzSeedSource(nameof(GetAv1StreamSeeds))]
    [FuzzDictionary(nameof(Av1StreamTokens))]
    internal static void Av1Stream(ReadOnlySpan<byte> data)
    {
        if (FuzzAv1Stream.Wrap(data) is { } file)
        {
            DecoderChecks.Check(file, HeifFormats);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAv1StreamSeeds() => GetEmbeddedSeeds("Seeds/av1/");

    [FuzzTarget("imaging-hevc-stream", MaxLength = 40 * 1024)]
    [FuzzMutator(typeof(HevcStreamMutator))]
    [FuzzSeedSource(nameof(GetHevcStreamSeeds))]
    [FuzzDictionary(nameof(HevcStreamTokens))]
    internal static void HevcStream(byte options, ReadOnlySpan<byte> data)
    {
        if (FuzzHevcStream.Wrap(FuzzHevcStream.SplitAnnexB(data), FuzzHevcStream.Options.FromByte(options)) is { } file)
        {
            DecoderChecks.Check(file, HeifFormats);
        }
    }

    /// <summary>The streams, wrapped with the default options; a few small ones are also the alpha plane of themselves.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetHevcStreamSeeds()
    {
        var index = 0;
        foreach (var (name, data) in GetEmbeddedSeeds("Seeds/hevc/"))
        {
            yield return (name, [0, .. data]);
            if (index++ % 16 is 0 && data.Length < 4096)
            {
                yield return (name + "-alpha", [0x80, .. data]);
            }
        }
    }
}
