using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;

/// <summary>
/// The codec strings of the WebCodecs codec registry (https://w3c.github.io/webcodecs/codec_registry.html) and the
/// descriptions of the decoder configurations, built from the configuration records of the containers.
/// </summary>
internal static class CodecConfigurations
{
    /// <summary>Builds the codec string of an <c>AVCDecoderConfigurationRecord</c> (<c>avc1.PPCCLL</c>).</summary>
    public static string? Avc(string prefix, ReadOnlySpan<byte> avcC)
    {
        if (avcC.Length < 7 || avcC[0] != 1)
            return null;

        return string.Create(CultureInfo.InvariantCulture, $"{prefix}.{avcC[1]:x2}{avcC[2]:x2}{avcC[3]:x2}");
    }

    /// <summary>Builds the codec string of an <c>HEVCDecoderConfigurationRecord</c> (ISO/IEC 14496-15, annex E).</summary>
    public static string? Hevc(string prefix, ReadOnlySpan<byte> hvcC)
    {
        if (hvcC.Length < 23 || hvcC[0] != 1)
            return null;

        var profileSpace = hvcC[1] >> 6;
        var tier = (hvcC[1] >> 5) & 1;
        var profile = hvcC[1] & 0x1F;
        var compatibility = BinaryPrimitives.ReadUInt32BigEndian(hvcC[2..]);
        var reversed = 0u;
        for (var i = 0; i < 32; i++)
        {
            reversed = (reversed << 1) | ((compatibility >> i) & 1);
        }

        var builder = new StringBuilder();
        builder.Append(prefix).Append('.');
        if (profileSpace > 0)
        {
            builder.Append((char)('A' + profileSpace - 1));
        }

        builder.Append(profile.ToString(CultureInfo.InvariantCulture));
        builder.Append('.').Append(reversed.ToString("X", CultureInfo.InvariantCulture));
        builder.Append('.').Append(tier == 1 ? 'H' : 'L').Append(hvcC[12].ToString(CultureInfo.InvariantCulture));
        var constraints = hvcC.Slice(6, 6);
        var last = constraints.Length;
        while (last > 0 && constraints[last - 1] == 0)
        {
            last--;
        }

        for (var i = 0; i < last; i++)
        {
            builder.Append('.').Append(constraints[i].ToString("X", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    /// <summary>Builds the codec string of a VP9 stream from the content of a <c>vpcC</c> box (with its version and flags), or the default one.</summary>
    public static string Vp9(ReadOnlySpan<byte> vpcC)
    {
        if (vpcC.Length >= 7 && vpcC[0] == 1)
            return string.Create(CultureInfo.InvariantCulture, $"vp09.{vpcC[4]:D2}.{vpcC[5]:D2}.{vpcC[6] >> 4:D2}");

        return "vp09.00.10.08";
    }

    /// <summary>Builds the codec string of the VP9 codec private data of Matroska (the "codec features": profile, level, bit depth).</summary>
    public static string Vp9FromMatroska(ReadOnlySpan<byte> codecPrivate, int bitsPerChannel)
    {
        int profile = 0, level = 10, bitDepth = bitsPerChannel is 10 or 12 ? bitsPerChannel : 8;
        var index = 0;
        while (index + 2 <= codecPrivate.Length)
        {
            var id = codecPrivate[index];
            var length = codecPrivate[index + 1];
            index += 2;
            if (length != 1 || index >= codecPrivate.Length)
                break;

            switch (id)
            {
                case 1:
                    profile = codecPrivate[index];
                    break;
                case 2:
                    level = codecPrivate[index];
                    break;
                case 3:
                    bitDepth = codecPrivate[index];
                    break;
            }

            index += length;
        }

        return string.Create(CultureInfo.InvariantCulture, $"vp09.{profile:D2}.{level:D2}.{bitDepth:D2}");
    }

    /// <summary>Builds the codec string of an <c>AV1CodecConfigurationRecord</c> (<c>av01.P.LLT.DD</c>).</summary>
    public static string? Av1(ReadOnlySpan<byte> av1C)
    {
        if (av1C.Length < 4 || av1C[0] != 0x81)
            return null;

        var profile = av1C[1] >> 5;
        var level = av1C[1] & 0x1F;
        var tier = (av1C[2] & 0x80) != 0 ? 'H' : 'M';
        var bitDepth = (av1C[2] & 0x40) == 0 ? 8 : (av1C[2] & 0x20) != 0 ? 12 : 10;
        return string.Create(CultureInfo.InvariantCulture, $"av01.{profile}.{level:D2}{tier}.{bitDepth:D2}");
    }

    /// <summary>Builds the codec string of an AAC stream from its <c>AudioSpecificConfig</c> (<c>mp4a.40.N</c>).</summary>
    public static string? Aac(ReadOnlySpan<byte> audioSpecificConfig)
    {
        if (audioSpecificConfig.Length < 2)
            return null;

        var objectType = audioSpecificConfig[0] >> 3;
        if (objectType == 31)
        {
            objectType = 32 + (((audioSpecificConfig[0] & 7) << 3) | (audioSpecificConfig[1] >> 5));
        }

        return objectType is 2 or 5 or 29 ? string.Create(CultureInfo.InvariantCulture, $"mp4a.40.{objectType}") : null;
    }

    /// <summary>Gets the sample rate and the channel count of an <c>AudioSpecificConfig</c>.</summary>
    public static (int SampleRate, int Channels) ReadAudioSpecificConfig(ReadOnlySpan<byte> config)
    {
        int[] rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
        if (config.Length < 2)
            return default;

        var bits = ((uint)config[0] << 24) | ((uint)config[1] << 16) | (config.Length > 2 ? (uint)config[2] << 8 : 0) | (config.Length > 3 ? config[3] : 0u);
        var position = 5;
        if (config[0] >> 3 == 31)
        {
            position += 6;
        }

        var frequencyIndex = (int)((bits >> (32 - position - 4)) & 0xF);
        position += 4;
        if (frequencyIndex == 15)
            return default;

        var channels = (int)((bits >> (32 - position - 4)) & 0xF);
        return (frequencyIndex < rates.Length ? rates[frequencyIndex] : 0, channels == 7 ? 8 : channels);
    }

    /// <summary>Builds the <c>AudioSpecificConfig</c> of the header of an ADTS frame.</summary>
    public static byte[] AudioSpecificConfigFromAdts(ReadOnlySpan<byte> header)
    {
        var objectType = ((header[2] >> 6) & 3) + 1;
        var frequencyIndex = (header[2] >> 2) & 0xF;
        var channels = ((header[2] & 1) << 2) | ((header[3] >> 6) & 3);
        return [(byte)((objectType << 3) | (frequencyIndex >> 1)), (byte)(((frequencyIndex & 1) << 7) | (channels << 3))];
    }

    /// <summary>Converts the content of the <c>dOps</c> box of MP4 (big-endian) to the <c>OpusHead</c> header of WebCodecs and Ogg (little-endian).</summary>
    public static byte[]? OpusHeadFromDops(ReadOnlySpan<byte> dOps)
    {
        if (dOps.Length < 11 || dOps[0] != 0)
            return null;

        var mappingFamily = dOps[10];
        var mappingLength = mappingFamily == 0 ? 0 : 2 + dOps[1];
        if (dOps.Length < 11 + mappingLength)
            return null;

        var result = new byte[19 + mappingLength];
        "OpusHead"u8.CopyTo(result);
        result[8] = 1;
        result[9] = dOps[1];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(10), BinaryPrimitives.ReadUInt16BigEndian(dOps[2..]));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), BinaryPrimitives.ReadUInt32BigEndian(dOps[4..]));
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(16), BinaryPrimitives.ReadInt16BigEndian(dOps[8..]));
        result[18] = mappingFamily;
        dOps.Slice(11, mappingLength).CopyTo(result.AsSpan(19));
        return result;
    }

    /// <summary>Reads the channel count and the pre-skip of an <c>OpusHead</c> header.</summary>
    public static (int Channels, int PreSkip)? ReadOpusHead(ReadOnlySpan<byte> opusHead)
    {
        if (opusHead.Length < 19 || !opusHead[..8].SequenceEqual("OpusHead"u8))
            return null;

        return (opusHead[9], BinaryPrimitives.ReadUInt16LittleEndian(opusHead[10..]));
    }

    /// <summary>Gets the duration of an Opus packet in samples at 48 kHz (RFC 6716, section 3.1).</summary>
    public static int OpusPacketSamples(ReadOnlySpan<byte> packet)
    {
        if (packet.IsEmpty)
            return 0;

        var configuration = packet[0] >> 3;
        int frameSize;
        if (configuration < 12)
        {
            frameSize = 480 << (configuration & 3); // SILK: 10, 20, 40, 60 ms
            if ((configuration & 3) == 3)
            {
                frameSize = 2880;
            }
        }
        else if (configuration < 16)
        {
            frameSize = (configuration & 1) == 0 ? 480 : 960; // Hybrid: 10, 20 ms
        }
        else
        {
            frameSize = 120 << (configuration & 3); // CELT: 2.5, 5, 10, 20 ms
        }

        var frameCount = (packet[0] & 3) switch
        {
            0 => 1,
            1 or 2 => 2,
            _ => packet.Length > 1 ? packet[1] & 0x3F : 0,
        };
        return frameSize * frameCount;
    }

    /// <summary>
    /// Gets the duration of an audio packet whose container gives none, in microseconds, from its content: Opus, AAC (1024
    /// samples per frame) and MPEG audio. Returns 0 for the other codecs.
    /// </summary>
    public static long AudioPacketDuration(MediaDemuxedTrack track, ReadOnlySpan<byte> packet)
    {
        if (track.Codec == "opus")
            return OpusPacketSamples(packet) * 1_000_000L / 48000;

        if (track.SampleRate <= 0)
            return 0;

        var samples = track.Codec switch
        {
            _ when track.Codec.StartsWith("mp4a.40.", StringComparison.Ordinal) || track.Codec == "mp4a.67" => 1024,
            "mp3" when packet.Length >= 4 && packet[0] == 0xFF && (packet[1] & 0xE0) == 0xE0 => ((packet[1] >> 1) & 3, (packet[1] >> 3) & 3) switch
            {
                (3, _) => 384, // Layer I
                (2, _) => 1152, // Layer II
                (1, 3) => 1152, // Layer III, MPEG-1
                (1, _) => 576, // Layer III, MPEG-2 and 2.5
                _ => 0,
            },
            _ => 0,
        };

        return samples * 1_000_000L / track.SampleRate;
    }

    /// <summary>Builds the FLAC description of WebCodecs (the "fLaC" marker and the metadata blocks) from a STREAMINFO block (34 bytes).</summary>
    public static byte[] FlacDescription(ReadOnlySpan<byte> streamInfo)
    {
        var result = new byte[8 + streamInfo.Length];
        "fLaC"u8.CopyTo(result);
        result[4] = 0x80; // the last metadata block, of type STREAMINFO
        result[7] = (byte)streamInfo.Length;
        streamInfo.CopyTo(result.AsSpan(8));
        return result;
    }

    /// <summary>Reads the sample rate, the channel count and the bit depth of a STREAMINFO block.</summary>
    public static (int SampleRate, int Channels, int BitsPerSample) ReadFlacStreamInfo(ReadOnlySpan<byte> streamInfo)
    {
        if (streamInfo.Length < 18)
            return default;

        var sampleRate = (streamInfo[10] << 12) | (streamInfo[11] << 4) | (streamInfo[12] >> 4);
        var channels = ((streamInfo[12] >> 1) & 7) + 1;
        var bitsPerSample = (((streamInfo[12] & 1) << 4) | (streamInfo[13] >> 4)) + 1;
        return (sampleRate, channels, bitsPerSample);
    }

    /// <summary>Gets the codec string of linear PCM samples.</summary>
    public static string? Pcm(bool isFloat, int bitsPerSample) => (isFloat, bitsPerSample) switch
    {
        (false, 8) => "pcm-u8",
        (false, 16) => "pcm-s16",
        (false, 24) => "pcm-s24",
        (false, 32) => "pcm-s32",
        (true, 32) => "pcm-f32",
        _ => null,
    };
}
