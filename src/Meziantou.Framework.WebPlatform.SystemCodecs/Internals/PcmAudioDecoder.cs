using System.Buffers.Binary;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>
/// Decodes the linear PCM and G.711 codecs of WebCodecs (https://w3c.github.io/webcodecs/pcm_codec_registration.html,
/// https://w3c.github.io/webcodecs/ulaw_codec_registration.html): they need no codec of the operating system.
/// </summary>
internal sealed class PcmAudioDecoder(MediaCodec codec, uint sampleRate, uint channels) : MediaAudioDecoder
{
    public static bool IsPcm(MediaCodec codec) => codec is MediaCodec.PcmU8 or MediaCodec.PcmS16 or MediaCodec.PcmS24 or MediaCodec.PcmS32 or MediaCodec.PcmF32 or MediaCodec.Ulaw or MediaCodec.Alaw;

    public override IReadOnlyList<AudioData> Decode(EncodedAudioChunk chunk)
    {
        var input = chunk.Data.Span;
        var bytesPerSample = codec switch
        {
            MediaCodec.PcmU8 or MediaCodec.Ulaw or MediaCodec.Alaw => 1,
            MediaCodec.PcmS16 => 2,
            MediaCodec.PcmS24 => 3,
            _ => 4,
        };
        var frameSize = bytesPerSample * (int)channels;
        if (input.Length % frameSize != 0)
            throw new InvalidDataException("The chunk does not hold whole frames");

        var frames = (uint)(input.Length / frameSize);
        if (frames == 0)
            return [];

        if ((long)frames * channels * sizeof(float) > MaxDecodedSize)
            throw new InvalidDataException($"The audio of {frames} frames and {channels} channels is larger than {MaxDecodedSize} bytes");

        (AudioSampleFormat Format, byte[] Data) output = codec switch
        {
            MediaCodec.PcmU8 => (AudioSampleFormat.U8, input.ToArray()),
            MediaCodec.PcmS16 => (AudioSampleFormat.S16, input.ToArray()),
            MediaCodec.PcmS32 => (AudioSampleFormat.S32, input.ToArray()),
            MediaCodec.PcmF32 => (AudioSampleFormat.F32, input.ToArray()),
            MediaCodec.PcmS24 => (AudioSampleFormat.S32, ExpandS24(input)),
            _ => (AudioSampleFormat.S16, ExpandG711(input, codec == MediaCodec.Ulaw)),
        };

        return [new AudioData(new AudioDataInit
        {
            Format = output.Format,
            SampleRate = sampleRate,
            NumberOfChannels = channels,
            NumberOfFrames = frames,
            Timestamp = chunk.Timestamp,
            Data = output.Data,
        })];
    }

    private static byte[] ExpandS24(ReadOnlySpan<byte> input)
    {
        var result = new byte[input.Length / 3 * 4];
        for (int i = 0, j = 0; i < input.Length; i += 3, j += 4)
        {
            result[j + 1] = input[i];
            result[j + 2] = input[i + 1];
            result[j + 3] = input[i + 2];
        }

        return result;
    }

    private static byte[] ExpandG711(ReadOnlySpan<byte> input, bool isUlaw)
    {
        var result = new byte[input.Length * 2];
        for (var i = 0; i < input.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(i * 2), isUlaw ? DecodeUlaw(input[i]) : DecodeAlaw(input[i]));
        }

        return result;
    }

    // ITU-T G.711
    private static short DecodeUlaw(byte value)
    {
        value = (byte)~value;
        var magnitude = ((((value & 0x0F) << 3) + 0x84) << ((value & 0x70) >> 4)) - 0x84;
        return (short)((value & 0x80) != 0 ? -magnitude : magnitude);
    }

    private static short DecodeAlaw(byte value)
    {
        value ^= 0x55;
        var exponent = (value & 0x70) >> 4;
        var magnitude = (value & 0x0F) << 4;
        magnitude = exponent switch
        {
            0 => magnitude + 8,
            1 => magnitude + 0x108,
            _ => (magnitude + 0x108) << (exponent - 1),
        };
        return (short)((value & 0x80) != 0 ? magnitude : -magnitude);
    }
}
