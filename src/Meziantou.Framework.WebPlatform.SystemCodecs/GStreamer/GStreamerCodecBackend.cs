using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.GStreamer;

/// <summary>
/// The codecs of Linux: the decoders of GStreamer, found by <c>decodebin</c>. The codecs depend on the installed plugins
/// (<c>gst-libav</c>, <c>gst-plugins-good</c>, <c>gst-plugins-bad</c>...).
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class GStreamerCodecBackend(SystemMediaCodecOptions options) : SystemCodecBackend(options)
{
    public static GStreamerCodecBackend? TryCreate(SystemMediaCodecOptions options) => GStreamerInterop.EnsureInitialized() ? new GStreamerCodecBackend(options) : null;

    protected override bool IsAudioCodecSupported(MediaCodecString codec)
    {
        // AAC: LC, HE-AAC and HE-AAC v2 (the object type of the codec string)
        if (codec.Codec == MediaCodec.Aac && codec.Profile is not (2 or 5 or 29 or 0x67))
            return false;

        return GStreamerCaps.GetAudioCaps(codec.Codec, audioSpecificConfig: null, isAdts: false, 0, 0) is { } caps && GStreamerInterop.HasDecoder(caps);
    }

    protected override bool IsVideoCodecSupported(MediaCodecString codec)
    {
        // The decoders of 8-bit 4:2:0 streams
        var isSupportedProfile = codec.Codec switch
        {
            MediaCodec.Avc => codec.Profile is 0x42 or 0x4D or 0x58 or 0x64,
            MediaCodec.Hevc => codec.Profile is 1 or 3,
            MediaCodec.Vp8 => true,
            MediaCodec.Vp9 => codec.Profile == 0 && codec.BitDepth is 0 or 8,
            MediaCodec.Av1 => codec.Profile == 0 && codec.BitDepth is 0 or 8,
            _ => false,
        };

        return isSupportedProfile && GStreamerCaps.GetVideoCaps(codec.Codec, description: null, width: null, height: null) is { } caps && GStreamerInterop.HasDecoder(caps);
    }

    // The decoders chosen by decodebin may use the hardware: the backend does not tell
    protected override bool SupportsHardwareDecoding(MediaCodecString codec) => false;

    protected override MediaAudioDecoder? CreateAudioDecoderCore(AudioDecoderConfig config, MediaCodecString codec, byte[]? description) => new GStreamerAudioDecoder(codec, config, description);

    protected override MediaVideoDecoder? CreateVideoDecoderCore(VideoDecoderConfig config, MediaCodecString codec, byte[]? description) => new GStreamerVideoDecoder(codec, config, description, Options);
}
