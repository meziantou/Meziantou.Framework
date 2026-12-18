namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>The headers of the compressed audio formats that the decoders need to configure the codecs of the operating system.</summary>
internal static class AudioBitstreams
{
    private static readonly int[] AacSampleRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

    /// <summary>Reads the header of an ADTS frame (ISO/IEC 13818-7): the AAC chunks of WebCodecs without a description.</summary>
    /// <returns>The <c>AudioSpecificConfig</c> of the frame and the size of the header, or null when the data does not start with an ADTS header.</returns>
    public static (byte[] AudioSpecificConfig, int HeaderLength)? ReadAdtsHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 7 || data[0] != 0xFF || (data[1] & 0xF6) != 0xF0)
            return null;

        // A header followed by a CRC has 9 bytes
        var protectionAbsent = (data[1] & 1) != 0;
        if (!protectionAbsent && data.Length < 9)
            return null;

        var objectType = ((data[2] >> 6) & 3) + 1;
        var frequencyIndex = (data[2] >> 2) & 0xF;
        var channelConfiguration = ((data[2] & 1) << 2) | ((data[3] >> 6) & 3);
        if (frequencyIndex >= AacSampleRates.Length)
            return null;

        // The AudioSpecificConfig: 5 bits of object type, 4 bits of frequency index, 4 bits of channel configuration
        var config = new byte[2];
        config[0] = (byte)((objectType << 3) | (frequencyIndex >> 1));
        config[1] = (byte)(((frequencyIndex & 1) << 7) | (channelConfiguration << 3));
        return (config, protectionAbsent ? 7 : 9);
    }

    /// <summary>
    /// Splits a chunk of ADTS frames (one frame, or several frames in a row) into raw AAC frames, without their headers. A
    /// chunk that does not start with an ADTS header is one raw frame.
    /// </summary>
    /// <exception cref="InvalidDataException">The bytes after a frame are not an ADTS frame.</exception>
    public static List<byte[]> SplitAdtsFrames(ReadOnlySpan<byte> data)
    {
        if (ReadAdtsHeader(data) is null)
            return [data.ToArray()];

        var frames = new List<byte[]>();
        while (!data.IsEmpty)
        {
            if (ReadAdtsHeader(data) is not { } header)
                throw new InvalidDataException("The bytes after an ADTS frame are not an ADTS frame");

            // The last frame of a chunk may be shorter than its header says: the decoder gets what there is
            var frameLength = ((data[3] & 3) << 11) | (data[4] << 3) | (data[5] >> 5);
            if (frameLength < header.HeaderLength || frameLength > data.Length)
            {
                frames.Add(data[header.HeaderLength..].ToArray());
                break;
            }

            frames.Add(data[header.HeaderLength..frameLength].ToArray());
            data = data[frameLength..];
        }

        return frames;
    }

    /// <summary>Gets the sample rate and the channel count of an <c>AudioSpecificConfig</c> (ISO/IEC 14496-3), without the extensions.</summary>
    public static (int SampleRate, int Channels)? ReadAudioSpecificConfig(ReadOnlySpan<byte> config)
    {
        if (config.Length < 2)
            return null;

        var objectType = config[0] >> 3;
        var bitIndex = 5;
        if (objectType == 31)
        {
            bitIndex += 6;
        }

        var frequencyIndex = ReadBits(config, ref bitIndex, 4);
        int sampleRate;
        if (frequencyIndex == 15)
        {
            if (config.Length < 5)
                return null;

            sampleRate = ReadBits(config, ref bitIndex, 24);
        }
        else if (frequencyIndex < AacSampleRates.Length)
        {
            sampleRate = AacSampleRates[frequencyIndex];
        }
        else
        {
            return null;
        }

        if ((bitIndex + 4 + 7) / 8 > config.Length)
            return null;

        var channels = ReadBits(config, ref bitIndex, 4);
        return (sampleRate, channels == 7 ? 8 : channels);

        static int ReadBits(ReadOnlySpan<byte> data, ref int bitIndex, int count)
        {
            var result = 0;
            for (var i = 0; i < count; i++)
            {
                var byteIndex = bitIndex >> 3;
                var bit = byteIndex < data.Length ? (data[byteIndex] >> (7 - (bitIndex & 7))) & 1 : 0;
                result = (result << 1) | bit;
                bitIndex++;
            }

            return result;
        }
    }

    /// <summary>
    /// Writes the <c>ES_Descriptor</c> of MPEG-4 Systems (ISO/IEC 14496-1) of an AAC stream: the content of the <c>esds</c>
    /// box of the MP4 files, the "magic cookie" of AudioToolbox.
    /// </summary>
    public static byte[] CreateEsDescriptor(ReadOnlySpan<byte> audioSpecificConfig)
    {
        var decoderSpecificInfo = Descriptor(0x05, audioSpecificConfig);
        var decoderConfig = new byte[13 + decoderSpecificInfo.Length];
        decoderConfig[0] = 0x40; // objectTypeIndication: Audio ISO/IEC 14496-3
        decoderConfig[1] = 0x15; // streamType: audio (5), upStream 0, reserved 1
        decoderSpecificInfo.CopyTo(decoderConfig.AsSpan(13));
        var decoderConfigDescriptor = Descriptor(0x04, decoderConfig);
        var slConfigDescriptor = Descriptor(0x06, [0x02]);

        var esDescriptor = new byte[3 + decoderConfigDescriptor.Length + slConfigDescriptor.Length];
        decoderConfigDescriptor.CopyTo(esDescriptor.AsSpan(3));
        slConfigDescriptor.CopyTo(esDescriptor.AsSpan(3 + decoderConfigDescriptor.Length));
        return Descriptor(0x03, esDescriptor);

        static byte[] Descriptor(byte tag, ReadOnlySpan<byte> content)
        {
            // The size takes 4 bytes of 7 bits: the decoders accept the long form for every size
            var result = new byte[5 + content.Length];
            result[0] = tag;
            result[1] = (byte)(0x80 | ((content.Length >> 21) & 0x7F));
            result[2] = (byte)(0x80 | ((content.Length >> 14) & 0x7F));
            result[3] = (byte)(0x80 | ((content.Length >> 7) & 0x7F));
            result[4] = (byte)(content.Length & 0x7F);
            content.CopyTo(result.AsSpan(5));
            return result;
        }
    }

    /// <summary>Reads the header of an MPEG audio frame (MP1, MP2, MP3).</summary>
    /// <returns>The sample rate, the channel count and the number of samples per channel of the frame, or null.</returns>
    public static (int SampleRate, int Channels, int SamplesPerFrame)? ReadMpegAudioHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || (data[1] & 0xE0) != 0xE0)
            return null;

        var version = (data[1] >> 3) & 3; // 0: MPEG 2.5, 2: MPEG 2, 3: MPEG 1
        var layer = (data[1] >> 1) & 3; // 1: layer III, 2: layer II, 3: layer I
        var rateIndex = (data[2] >> 2) & 3;
        if (version == 1 || layer == 0 || rateIndex == 3)
            return null;

        int[] rates = [44100, 48000, 32000];
        var sampleRate = version switch
        {
            3 => rates[rateIndex],
            2 => rates[rateIndex] / 2,
            _ => rates[rateIndex] / 4,
        };
        var samplesPerFrame = layer switch
        {
            3 => 384,
            2 => 1152,
            _ => version == 3 ? 1152 : 576,
        };
        var channels = (data[3] >> 6) == 3 ? 1 : 2;
        return (sampleRate, channels, samplesPerFrame);
    }

    /// <summary>Reads the STREAMINFO block of the FLAC description of WebCodecs (the "fLaC" marker followed by the metadata blocks).</summary>
    /// <returns>The maximum block size, the sample rate, the channel count and the STREAMINFO block (34 bytes), or null.</returns>
    public static (int MaximumBlockSize, int SampleRate, int Channels, byte[] StreamInfo)? ReadFlacStreamInfo(ReadOnlySpan<byte> description)
    {
        if (description.Length >= 4 && description[..4].SequenceEqual("fLaC"u8))
        {
            description = description[4..];
        }

        // A metadata block header (type 0 = STREAMINFO) followed by the 34 bytes of STREAMINFO
        if (description.Length >= 38 && (description[0] & 0x7F) == 0)
        {
            description = description.Slice(4, 34);
        }
        else if (description.Length != 34)
        {
            return null;
        }

        var maximumBlockSize = (description[2] << 8) | description[3];
        var sampleRate = (description[10] << 12) | (description[11] << 4) | (description[12] >> 4);
        var channels = ((description[12] >> 1) & 7) + 1;
        return (maximumBlockSize, sampleRate, channels, description.ToArray());
    }
}
