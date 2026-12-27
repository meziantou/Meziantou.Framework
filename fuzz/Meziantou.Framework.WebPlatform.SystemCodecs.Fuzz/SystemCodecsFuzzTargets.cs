using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Fuzz;

/// <summary>
/// The parsers that read the chunks and the descriptions of WebCodecs before they reach the codecs of the operating system:
/// the configuration records and the NAL units of AVC and HEVC, the headers of VP9 and AV1, and the headers of AAC, MP3 and
/// FLAC. A first byte selects the parser. The parsers return null or throw <see cref="InvalidDataException"/> on invalid
/// data, and what they read stays within the input and round-trips through the writers.
/// </summary>
public static class SystemCodecsFuzzTargets
{
    private const int MaxLength = 64 * 1024;

    private static readonly byte[][] VideoTokens =
    [
        [0x00, 0x00, 0x01],
        [0x00, 0x00, 0x00, 0x01],
        [0x67], [0x68], [0x65], [0x41], // AVC SPS, PPS, IDR, slice
        [0x40, 0x01], [0x42, 0x01], [0x44, 0x01], [0x26, 0x01], // HEVC VPS, SPS, PPS, IDR
        [0x01, 0x64, 0x00, 0x0A, 0xFF, 0xE1], // AVCDecoderConfigurationRecord
        [0x49, 0x83, 0x42], // VP9 frame sync code
        [0x0A], [0x12, 0x00], [0x32], // AV1 sequence header, temporal delimiter, frame OBUs
    ];

    private static readonly byte[][] AudioTokens =
    [
        [0xFF, 0xF1],
        [0xFF, 0xF9],
        [0xFF, 0xFB],
        [0x12, 0x10], // AudioSpecificConfig: AAC LC, 44.1 kHz, stereo
        "fLaC"u8.ToArray(),
        [0x80, 0x00, 0x00, 0x22], // last STREAMINFO block header
    ];

    /// <summary>The video parsers: 0 avcC, 1 hvcC, 2 AVC Annex B, 3 HEVC Annex B, 4 VP9 key frame, 5 AV1 temporal unit.</summary>
    [FuzzTarget("systemcodecs-video-bitstreams", MaxLength = MaxLength)]
    [FuzzSeedSource(nameof(GetVideoSeeds))]
    [FuzzDictionary(nameof(VideoTokens))]
    internal static void VideoBitstreams(byte parser, ReadOnlySpan<byte> data)
    {
        switch (parser % 6)
        {
            case 0:
                CheckConfigurationRecord(data, isHevc: false);
                break;

            case 1:
                CheckConfigurationRecord(data, isHevc: true);
                break;

            case 2:
                CheckAnnexB(data, isHevc: false);
                break;

            case 3:
                CheckAnnexB(data, isHevc: true);
                break;

            case 4:
                if (Internals.VideoBitstreams.ReadVp9KeyFrameSize(data) is { } size)
                {
                    FuzzAssert.True(size.Width is >= 1 and <= 65536 && size.Height is >= 1 and <= 65536, $"The VP9 size {size} is out of range");
                }

                break;

            default:
                var sequenceHeader = Internals.VideoBitstreams.FindAv1SequenceHeader(data);
                if (!sequenceHeader.IsEmpty)
                {
                    FuzzAssert.True(sequenceHeader.Length <= data.Length && ((sequenceHeader[0] >> 3) & 0xF) == 1, "The AV1 sequence header is not a sequence header OBU of the input");
                    FuzzAssert.True(MediaCodecString.TryParse("av01.0.04M.08", out var codec), "The AV1 codec string is invalid");
                    var configuration = Internals.VideoBitstreams.CreateAv1C(codec, sequenceHeader);
                    FuzzAssert.True(configuration[0] == 0x81 && configuration.Length >= 4 + sequenceHeader.Length, "The av1C record does not hold the sequence header");
                }

                break;
        }
    }

    private static void CheckConfigurationRecord(ReadOnlySpan<byte> data, bool isHevc)
    {
        ParameterSets parameterSets;
        try
        {
            parameterSets = isHevc ? ParameterSets.ParseHevcDecoderConfigurationRecord(data) : ParameterSets.ParseAvcDecoderConfigurationRecord(data);
        }
        catch (InvalidDataException)
        {
            return;
        }

        FuzzAssert.True(parameterSets.LengthSize is 1 or 2 or 4, $"The length size {parameterSets.LengthSize} is invalid");
        long total = 0;
        foreach (var unit in parameterSets.Units)
        {
            total += unit.Length;
        }

        FuzzAssert.True(total <= data.Length, "The parameter sets are longer than the record");
        CheckParameterSetCount(parameterSets);

        // The units round-trip through the length-prefixed and the Annex B formats
        var units = parameterSets.Units.Select(unit => (ReadOnlyMemory<byte>)unit).ToList();
        var lengthPrefixed = NalUnits.SplitLengthPrefixed(NalUnits.ToLengthPrefixed(units), 4);
        FuzzAssert.True(lengthPrefixed.Count == units.Count, "The length-prefixed units do not round-trip");
        for (var i = 0; i < units.Count; i++)
        {
            FuzzAssert.True(lengthPrefixed[i].Span.SequenceEqual(units[i].Span), $"The length-prefixed unit {i} does not round-trip");
        }

        _ = parameterSets.HasRequiredUnits;
    }

    /// <summary>The number of parameter sets given to the decoders is limited by the formats: 32 SPS and 256 PPS for AVC, 16 VPS, 16 SPS and 64 PPS for HEVC.</summary>
    private static void CheckParameterSetCount(ParameterSets parameterSets)
        => FuzzAssert.True(parameterSets.Units.Count <= (parameterSets.IsHevc ? 16 + 16 + 64 : 32 + 256), $"The stream has {parameterSets.Units.Count} parameter sets");

    private static void CheckAnnexB(ReadOnlySpan<byte> data, bool isHevc)
    {
        var memory = data.ToArray().AsMemory();
        var units = NalUnits.SplitAnnexB(memory);
        long total = 0;
        foreach (var unit in units)
        {
            total += unit.Length;
            FuzzAssert.True(!unit.IsEmpty && unit.Span[^1] != 0, "A unit is empty or ends with a zero byte");
            FuzzAssert.True(unit.Span.IndexOf((ReadOnlySpan<byte>)[0, 0, 1]) < 0, "A unit holds a start code");
        }

        FuzzAssert.True(total <= data.Length, "The units are longer than the input");

        // Written back with start codes, the units split the same way
        var split = NalUnits.SplitAnnexB(NalUnits.ToAnnexB(units));
        FuzzAssert.True(split.Count == units.Count, "The Annex B units do not round-trip");
        for (var i = 0; i < units.Count; i++)
        {
            FuzzAssert.True(split[i].Span.SequenceEqual(units[i].Span), $"The Annex B unit {i} does not round-trip");
        }

        ParameterSets? parameterSets;
        try
        {
            parameterSets = ParameterSets.FromUnits(isHevc, units);
        }
        catch (InvalidDataException)
        {
            // Too many parameter sets
            return;
        }

        if (parameterSets is not null)
        {
            FuzzAssert.True(parameterSets.LengthSize == 4 && parameterSets.Units.Count > 0, "The parameter sets of the units are invalid");
            FuzzAssert.True(parameterSets.Units.TrueForAll(unit => parameterSets.IsParameterSet(unit)), "A unit that is not a parameter set was collected");
            CheckParameterSetCount(parameterSets);
        }

        if (isHevc && Internals.VideoBitstreams.ReadHevcSequenceParameterSetSize(memory) is { } size)
        {
            FuzzAssert.True(size.Width >= 0 && size.Height >= 0, $"The HEVC size {size} is negative");
        }
    }

    /// <summary>
    /// The audio parsers: 0 ADTS header, 1 ADTS frames, 2 AudioSpecificConfig, 3 MPEG audio header, 4 FLAC description, 5 FLAC
    /// chunk decoder (a STREAMINFO block of 34 bytes, then the frames of the chunk).
    /// </summary>
    [FuzzTarget("systemcodecs-audio-bitstreams", MaxLength = MaxLength)]
    [FuzzSeedSource(nameof(GetAudioSeeds))]
    [FuzzDictionary(nameof(AudioTokens))]
    internal static void AudioBitstreams(byte parser, ReadOnlySpan<byte> data)
    {
        switch (parser % 6)
        {
            case 0:
                if (Internals.AudioBitstreams.ReadAdtsHeader(data) is { } header)
                {
                    FuzzAssert.True(header.HeaderLength is 7 or 9 && header.AudioSpecificConfig.Length == 2, "The ADTS header is invalid");
                    FuzzAssert.True(Internals.AudioBitstreams.ReadAudioSpecificConfig(header.AudioSpecificConfig) is not null, "The AudioSpecificConfig of an ADTS header cannot be read");
                }

                break;

            case 1:
                try
                {
                    var frames = Internals.AudioBitstreams.SplitAdtsFrames(data);
                    FuzzAssert.True(frames.Count > 0 && frames.Sum(frame => (long)frame.Length) <= data.Length, "The ADTS frames are longer than the input");
                }
                catch (InvalidDataException)
                {
                }

                break;

            case 2:
                if (Internals.AudioBitstreams.ReadAudioSpecificConfig(data) is { } config)
                {
                    FuzzAssert.True(config.SampleRate is >= 0 and < (1 << 24) && config.Channels is >= 0 and <= 15, $"The AudioSpecificConfig {config} is out of range");
                }

                // The ES_Descriptor holds the AudioSpecificConfig after its headers
                var descriptor = Internals.AudioBitstreams.CreateEsDescriptor(data);
                FuzzAssert.True(descriptor.Length == 37 + data.Length && descriptor.AsSpan(31, data.Length).SequenceEqual(data), "The ES_Descriptor does not hold the AudioSpecificConfig");
                break;

            case 3:
                if (Internals.AudioBitstreams.ReadMpegAudioHeader(data) is { } mpeg)
                {
                    FuzzAssert.True(mpeg.SampleRate is >= 8000 and <= 48000 && mpeg.Channels is 1 or 2 && mpeg.SamplesPerFrame is 384 or 576 or 1152, $"The MPEG audio header {mpeg} is out of range");
                }

                break;

            case 5:
                DecodeFlacChunk(data);
                break;

            default:
                if (Internals.AudioBitstreams.ReadFlacStreamInfo(data) is { } streamInfo)
                {
                    FuzzAssert.True(streamInfo.StreamInfo.Length == 34 && streamInfo.Channels is >= 1 and <= 8 && streamInfo.SampleRate is >= 0 and < (1 << 20), "The FLAC STREAMINFO is out of range");
                }

                break;
        }
    }

    private static void DecodeFlacChunk(ReadOnlySpan<byte> data)
    {
        if (data.Length < 34)
            return;

        using var decoder = FlacAudioDecoder.Create(data[..34].ToArray());
        if (decoder is null)
            return;

        // A frame of a few bytes can hold 65535 samples of 8 channels
        decoder.MaxDecodedSize = 1024 * 1024;
        var chunk = new EncodedAudioChunk(new EncodedAudioChunkInit { Type = EncodedAudioChunkType.Key, Timestamp = 0, Data = data[34..].ToArray() });
        try
        {
            foreach (var output in decoder.Decode(chunk))
            {
                FuzzAssert.True(output.NumberOfFrames > 0 && output.NumberOfChannels is >= 1 and <= 8, $"The FLAC output has {output.NumberOfFrames} frames of {output.NumberOfChannels} channels");
                FuzzAssert.True((long)output.NumberOfFrames * output.NumberOfChannels * sizeof(float) <= decoder.MaxDecodedSize, $"The FLAC output of {output.NumberOfFrames} frames of {output.NumberOfChannels} channels is larger than the limit");
                output.Close();
            }
        }
        catch (InvalidDataException)
        {
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetVideoSeeds()
    {
        foreach (var seed in GetSeeds("video"))
        {
            yield return seed;
        }

        // As many different picture parameter sets as the format allows, and one more
        foreach (var count in (int[])[256, 257])
        {
            List<byte> annexB = [2];
            for (var i = 0; i < count; i++)
            {
                annexB.AddRange([0, 0, 1, 0x68, (byte)(i >> 7), (byte)(i | 0x80)]);
            }

            yield return ($"h264-annexb-{count}-pps.bin", annexB.ToArray());
        }

        // The same for the video parameter sets of an HEVCDecoderConfigurationRecord
        foreach (var count in (int[])[16, 17])
        {
            List<byte> record = [1, 1, .. new byte[20], 3, 1, 32, 0, (byte)count];
            for (var i = 0; i < count; i++)
            {
                record.AddRange([0, 3, 0x40, 1, (byte)i]);
            }

            yield return ($"hvcc-{count}-vps.bin", record.ToArray());
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAudioSeeds()
    {
        foreach (var seed in GetSeeds("audio"))
        {
            yield return seed;
        }

        // Frames of silence of 65536 samples and 8 channels: 2 MB each once decoded
        var streamInfo = new byte[34];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(streamInfo.AsSpan(10), (48000UL << 44) | (7UL << 41) | (15UL << 36));
        byte[] frame = [0xFF, 0xF8, 0x70, 0x70, 0, 0xFF, 0xFF, 0, .. new byte[8 * 3], 0, 0];
        yield return ("flac-long-frames", [5, .. streamInfo, .. frame, .. frame]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string directory)
    {
        var assembly = typeof(SystemCodecsFuzzTargets).Assembly;
        var prefix = "Seeds/" + directory + "/";

        // The names of the resources use the directory separator of the OS that built the project (%(RecursiveDir))
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name[prefix.Length..], memory.ToArray());
        }
    }
}
