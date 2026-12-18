using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;
using static Meziantou.Framework.WebPlatform.SystemCodecs.Apple.AppleInterop;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Apple;

/// <summary>The codecs of macOS: VideoToolbox for the video, AudioToolbox for the audio.</summary>
[SupportedOSPlatform("macos")]
internal sealed class AppleCodecBackend(Constants symbols, SystemMediaCodecOptions options) : SystemCodecBackend(options)
{
    private static readonly Lazy<HashSet<uint>> DecodableAudioFormats = new(GetDecodableAudioFormats);

    public static AppleCodecBackend? TryCreate(SystemMediaCodecOptions options) => Symbols is { } symbols ? new AppleCodecBackend(symbols, options) : null;

    protected override bool IsAudioCodecSupported(MediaCodecString codec)
    {
        var formatId = AppleAudioDecoder.GetFormatId(codec.Codec);
        if (formatId == 0)
            return false;

        // AAC: LC, HE-AAC and HE-AAC v2 (the object type of the codec string)
        if (codec.Codec == MediaCodec.Aac && codec.Profile is not (2 or 5 or 29 or 0x67))
            return false;

        return DecodableAudioFormats.Value.Contains(formatId);
    }

    protected override bool IsVideoCodecSupported(MediaCodecString codec)
    {
        unsafe
        {
            switch (codec.Codec)
            {
                case MediaCodec.Avc:
                    // The 8-bit 4:2:0 profiles: baseline, main, extended, high
                    return codec.Profile is 0x42 or 0x4D or 0x58 or 0x64;

                case MediaCodec.Hevc:
                    // Main, Main 10, Main Still Picture
                    return codec.Profile is 1 or 2 or 3;

                case MediaCodec.Vp9:
                    if (codec.Profile is not (0 or 2))
                        return false;

                    VTRegisterSupplementalVideoDecoderIfAvailable(KCMVideoCodecTypeVp9);
                    return VTIsHardwareDecodeSupported(KCMVideoCodecTypeVp9) != 0 && AppleVideoDecoder.CanCreateSession(symbols, codec, Options);

                case MediaCodec.Av1:
                    return codec.Profile == 0 && VTIsHardwareDecodeSupported(KCMVideoCodecTypeAv1) != 0 && AppleVideoDecoder.CanCreateSession(symbols, codec, Options);

                default:
                    return false;
            }
        }
    }

    protected override bool SupportsHardwareDecoding(MediaCodecString codec)
    {
        unsafe
        {
            return codec.Codec switch
            {
                MediaCodec.Avc => VTIsHardwareDecodeSupported(KCMVideoCodecTypeH264) != 0,
                MediaCodec.Hevc => VTIsHardwareDecodeSupported(KCMVideoCodecTypeHevc) != 0,
                _ => true,
            };
        }
    }

    protected override MediaAudioDecoder? CreateAudioDecoderCore(AudioDecoderConfig config, MediaCodecString codec, byte[]? description) => new AppleAudioDecoder(codec, config, description);

    protected override MediaVideoDecoder? CreateVideoDecoderCore(VideoDecoderConfig config, MediaCodecString codec, byte[]? description) => new AppleVideoDecoder(symbols, codec, config, description, Options);

    private static HashSet<uint> GetDecodableAudioFormats()
    {
        var result = new HashSet<uint>();
        unsafe
        {
            uint size;
            if (AudioFormatGetPropertyInfo(KAudioFormatPropertyDecodeFormatIds, 0, null, &size) != 0 || size == 0)
                return result;

            var formats = new uint[size / sizeof(uint)];
            fixed (uint* pointer = formats)
            {
                if (AudioFormatGetProperty(KAudioFormatPropertyDecodeFormatIds, 0, null, &size, pointer) != 0)
                    return result;
            }

            result.UnionWith(formats.AsSpan(0, (int)(size / sizeof(uint))).ToArray());
        }

        return result;
    }
}
