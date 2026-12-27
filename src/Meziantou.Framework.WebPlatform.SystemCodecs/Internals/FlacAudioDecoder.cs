using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebAudio.Decoding;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>
/// Decodes the FLAC chunks of WebCodecs (https://w3c.github.io/webcodecs/flac_codec_registration.html) with the FLAC decoder
/// of the library: FLAC is lossless, so every operating system gives the same samples, and the FLAC decoder of Media
/// Foundation can block in <c>IMFTransform::ProcessOutput</c>.
/// </summary>
internal sealed class FlacAudioDecoder : MediaAudioDecoder
{
    private readonly byte[] _streamInfo;
    private readonly int _sampleRate;
    private readonly int _channels;

    private FlacAudioDecoder(byte[] streamInfo, int sampleRate, int channels)
    {
        _streamInfo = streamInfo;
        _sampleRate = sampleRate;
        _channels = channels;
    }

    /// <summary>Creates the decoder of a configuration whose description has a STREAMINFO block, or returns null.</summary>
    public static FlacAudioDecoder? Create(byte[]? description)
    {
        if (description is null || AudioBitstreams.ReadFlacStreamInfo(description) is not { SampleRate: > 0 } streamInfo)
            return null;

        return new FlacAudioDecoder(streamInfo.StreamInfo, streamInfo.SampleRate, streamInfo.Channels);
    }

    public override IReadOnlyList<AudioData> Decode(EncodedAudioChunk chunk)
    {
        var data = chunk.Data.Span;
        if (data.IsEmpty)
            throw new InvalidDataException("The chunk is empty");

        var channels = FlacDecoder.DecodeFrames(_streamInfo, data, MaxDecodedSize);
        var frames = channels[0].Length;
        var interleaved = new float[frames * _channels];
        for (var c = 0; c < _channels; c++)
        {
            var source = channels[c];
            for (var i = 0; i < frames; i++)
            {
                interleaved[(i * _channels) + c] = source[i];
            }
        }

        return [DecodedOutputs.CreateF32(interleaved, _channels, _sampleRate, chunk.Timestamp)];
    }
}
