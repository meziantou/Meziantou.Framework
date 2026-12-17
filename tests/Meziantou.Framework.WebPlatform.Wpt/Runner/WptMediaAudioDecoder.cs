using System.Buffers.Binary;
using Meziantou.Framework.WebPlatform.WebAudio.Decoding;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>The decoded audio of a media file: interleaved samples.</summary>
internal sealed record WptDecodedAudio(float[] Samples, int SampleRate, int Channels);

/// <summary>
/// Decodes the audio of the media files of the tests, for the players of <see cref="WptMediaBackend"/>: WAV and FLAC files
/// (the decoders of <c>decodeAudioData()</c>), and the first audio track of the WebM files, whose frames are decoded by the
/// codecs of the tests (<see cref="WptMediaCodecBackend"/>: Vorbis, Opus).
/// </summary>
internal static class WptMediaAudioDecoder
{
    /// <summary>The longest audio that is decoded, in seconds.</summary>
    private const int MaxDurationSeconds = 600;

    /// <summary>Decodes the audio of a file, or returns null when its format is not supported or the file is invalid.</summary>
    public static WptDecodedAudio? Decode(ReadOnlyMemory<byte> file)
    {
        try
        {
            var data = file.Span;
            if (WavDecoder.IsWav(data))
                return Interleave(WavDecoder.Decode(data, CheckLength));

            if (FlacDecoder.TryGetStreamOffset(data, out var offset))
                return Interleave(FlacDecoder.Decode(data[offset..], CheckLength));

            if (WebMDemuxer.IsWebM(data))
                return DecodeWebM(file);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or Dom.DomException or Dom.TypeErrorException or Dom.RangeErrorException)
        {
        }

        return null;
    }

    private static void CheckLength(double sampleRate, long frames, int _)
    {
        if (frames > sampleRate * MaxDurationSeconds)
            throw new InvalidDataException("The audio is too long");
    }

    private static WptDecodedAudio Interleave(DecodedAudio audio)
    {
        var channels = audio.Channels.Length;
        var frames = audio.Channels[0].Length;
        var samples = new float[frames * channels];
        for (var channel = 0; channel < channels; channel++)
        {
            var source = audio.Channels[channel];
            for (var i = 0; i < frames; i++)
            {
                samples[(i * channels) + channel] = source[i];
            }
        }

        return new WptDecodedAudio(samples, (int)audio.SampleRate, channels);
    }

    /// <summary>Decodes the first audio track of a WebM file: the samples of the frames follow each other from the time 0.</summary>
    private static WptDecodedAudio? DecodeWebM(ReadOnlyMemory<byte> file)
    {
        var webm = WebMDemuxer.Read(file);
        if (webm.Tracks.FirstOrDefault(track => track.IsAudio) is not { } track)
            return null;

        var codec = track.CodecId switch
        {
            "A_VORBIS" => "vorbis",
            "A_OPUS" => "opus",
            _ => null,
        };
        if (codec is null || track.SampleRate <= 0)
            return null;

        var config = new AudioDecoderConfig { Codec = codec, SampleRate = (uint)track.SampleRate, NumberOfChannels = (uint)track.Channels, Description = track.CodecPrivate };
        using var decoder = new WptMediaCodecBackend().CreateAudioDecoder(config);
        if (decoder is null)
            return null;

        var samples = new List<float>();
        var sampleRate = 0;
        var channels = 0;
        foreach (var frame in webm.Frames)
        {
            if (frame.Track != track.Number)
                continue;

            var chunk = new EncodedAudioChunk(new EncodedAudioChunkInit { Type = EncodedAudioChunkType.Key, Timestamp = (long)(frame.Timestamp * 1_000_000), Data = frame.Data.ToArray() });
            foreach (var data in decoder.Decode(chunk))
            {
                Append(data);
            }

            if (samples.Count > (long)MaxDurationSeconds * track.SampleRate * track.Channels)
                return null;
        }

        foreach (var data in decoder.Flush())
        {
            Append(data);
        }

        return channels == 0 ? null : new WptDecodedAudio([.. samples], sampleRate, channels);

        void Append(AudioData data)
        {
            try
            {
                // The format of the first output is the one of the audio
                if (channels == 0)
                {
                    sampleRate = (int)data.SampleRate;
                    channels = (int)data.NumberOfChannels;
                }

                if (data.NumberOfChannels != channels)
                    return;

                var buffer = new byte[data.NumberOfFrames * data.NumberOfChannels * sizeof(float)];
                data.CopyTo(buffer, new AudioDataCopyToOptions { PlaneIndex = 0, Format = AudioSampleFormat.F32 });
                for (var i = 0; i < buffer.Length; i += sizeof(float))
                {
                    samples.Add(BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(i)));
                }
            }
            finally
            {
                data.Close();
            }
        }
    }
}
