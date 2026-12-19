using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;
using static Meziantou.Framework.WebPlatform.SystemCodecs.MediaFoundation.MediaFoundationInterop;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.MediaFoundation;

/// <summary>
/// The codecs of Windows: the decoder transforms of Media Foundation. HEVC, VP9 and AV1 need the video extensions of the
/// Microsoft Store; the decoding is done in software (no Direct3D device is given to the transforms).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class MediaFoundationCodecBackend(SystemMediaCodecOptions options) : SystemCodecBackend(options)
{
    public static MediaFoundationCodecBackend? TryCreate(SystemMediaCodecOptions options) => EnsureStarted() ? new MediaFoundationCodecBackend(options) : null;

    protected override bool IsAudioCodecSupported(MediaCodecString codec)
    {
        // AAC: LC, HE-AAC and HE-AAC v2 (the object type of the codec string)
        if (codec.Codec == MediaCodec.Aac && codec.Profile is not (2 or 5 or 29 or 0x67))
            return false;

        return MediaFoundationAudioDecoder.GetSubtype(codec.Codec) is { } subtype && MediaFoundationTransform.Exists(MftCategoryAudioDecoder, MfMediaTypeAudio, subtype);
    }

    protected override bool IsVideoCodecSupported(MediaCodecString codec)
    {
        // The 8-bit profiles: the decoders give NV12 frames
        var isSupportedProfile = codec.Codec switch
        {
            MediaCodec.Avc => codec.Profile is 0x42 or 0x4D or 0x58 or 0x64,
            MediaCodec.Hevc => codec.Profile is 1 or 3,
            MediaCodec.Vp8 => true,
            MediaCodec.Vp9 => codec.Profile == 0 && codec.BitDepth is 0 or 8,
            MediaCodec.Av1 => codec.Profile == 0 && codec.BitDepth is 0 or 8,
            _ => false,
        };

        return isSupportedProfile && MediaFoundationVideoDecoder.GetSubtype(codec.Codec) is { } subtype && MediaFoundationTransform.Exists(MftCategoryVideoDecoder, MfMediaTypeVideo, subtype);
    }

    // The transforms decode in software
    protected override bool SupportsHardwareDecoding(MediaCodecString codec) => false;

    protected override MediaAudioDecoder? CreateAudioDecoderCore(AudioDecoderConfig config, MediaCodecString codec, byte[]? description) => new MediaFoundationAudioDecoder(codec, config, description);

    protected override MediaVideoDecoder? CreateVideoDecoderCore(VideoDecoderConfig config, MediaCodecString codec, byte[]? description) => new MediaFoundationVideoDecoder(codec, config, description, Options);
}
