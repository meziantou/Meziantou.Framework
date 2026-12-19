using System.Collections.Concurrent;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>
/// The part of the backends shared by the operating systems: the codec strings, the cache of the support of the codecs,
/// and the PCM codecs, decoded without the operating system.
/// </summary>
internal abstract class SystemCodecBackend(SystemMediaCodecOptions options) : MediaCodecBackend
{
    private readonly ConcurrentDictionary<(MediaCodec Codec, int Profile, int BitDepth), bool> _support = new();

    public SystemMediaCodecOptions Options { get; } = options;

    public override bool IsConfigSupported(AudioDecoderConfig config)
    {
        if (!MediaCodecString.TryParse(config.Codec, out var codec) || !codec.IsAudio || config.NumberOfChannels == 0 || config.SampleRate == 0)
            return false;

        if (PcmAudioDecoder.IsPcm(codec.Codec))
            return true;

        // FLAC is decoded by the library, with the STREAMINFO block of the description
        if (codec.Codec == MediaCodec.Flac)
            return config.Description is byte[] description && AudioBitstreams.ReadFlacStreamInfo(description) is { SampleRate: > 0 };

        return _support.GetOrAdd((codec.Codec, codec.Profile, 0), static (key, state) => state.Backend.IsAudioCodecSupported(state.Codec), (Backend: this, Codec: codec));
    }

    public override bool IsConfigSupported(VideoDecoderConfig config)
    {
        if (!MediaCodecString.TryParse(config.Codec, out var codec) || codec.IsAudio)
            return false;

        if (config.HardwareAcceleration == HardwareAcceleration.PreferHardware && !SupportsHardwareDecoding(codec))
            return false;

        return _support.GetOrAdd((codec.Codec, codec.Profile, codec.BitDepth), static (key, state) => state.Backend.IsVideoCodecSupported(state.Codec), (Backend: this, Codec: codec));
    }

    public override MediaAudioDecoder? CreateAudioDecoder(AudioDecoderConfig config)
    {
        if (!IsConfigSupported(config) || !MediaCodecString.TryParse(config.Codec, out var codec))
            return null;

        if (PcmAudioDecoder.IsPcm(codec.Codec))
            return new PcmAudioDecoder(codec.Codec, config.SampleRate, config.NumberOfChannels);

        // FLAC is decoded by the library on every operating system
        if (codec.Codec == MediaCodec.Flac)
            return FlacAudioDecoder.Create(config.Description as byte[]);

        return CreateAudioDecoderCore(config, codec, config.Description as byte[]);
    }

    public override MediaVideoDecoder? CreateVideoDecoder(VideoDecoderConfig config)
    {
        if (!IsConfigSupported(config) || !MediaCodecString.TryParse(config.Codec, out var codec))
            return null;

        return CreateVideoDecoderCore(config, codec, config.Description as byte[]);
    }

    /// <summary>Returns whether the operating system has a decoder of an audio codec.</summary>
    protected abstract bool IsAudioCodecSupported(MediaCodecString codec);

    /// <summary>Returns whether the operating system has a decoder of a video codec, its profile and its bit depth.</summary>
    protected abstract bool IsVideoCodecSupported(MediaCodecString codec);

    /// <summary>Returns whether the operating system may decode a video codec with the hardware.</summary>
    protected virtual bool SupportsHardwareDecoding(MediaCodecString codec) => true;

    protected abstract MediaAudioDecoder? CreateAudioDecoderCore(AudioDecoderConfig config, MediaCodecString codec, byte[]? description);

    protected abstract MediaVideoDecoder? CreateVideoDecoderCore(VideoDecoderConfig config, MediaCodecString codec, byte[]? description);
}
