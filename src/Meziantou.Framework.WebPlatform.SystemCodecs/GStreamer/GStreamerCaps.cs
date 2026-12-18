using Meziantou.Framework.WebPlatform.Media;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.GStreamer;

/// <summary>The caps of GStreamer of the compressed streams of the WebCodecs codecs.</summary>
internal static class GStreamerCaps
{
    /// <summary>Returns the caps of the chunks of a video codec (the description of the AVC and HEVC streams is their <c>codec_data</c>), or null for an unsupported codec.</summary>
    public static string? GetVideoCaps(MediaCodec codec, byte[]? description, uint? width, uint? height)
    {
        var caps = codec switch
        {
            MediaCodec.Avc => description is null ? "video/x-h264,stream-format=(string)byte-stream,alignment=(string)au" : "video/x-h264,stream-format=(string)avc,alignment=(string)au,codec_data=(buffer)" + Convert.ToHexStringLower(description),
            MediaCodec.Hevc => description is null ? "video/x-h265,stream-format=(string)byte-stream,alignment=(string)au" : "video/x-h265,stream-format=(string)hvc1,alignment=(string)au,codec_data=(buffer)" + Convert.ToHexStringLower(description),
            MediaCodec.Vp8 => "video/x-vp8",
            MediaCodec.Vp9 => "video/x-vp9",
            MediaCodec.Av1 => "video/x-av1,stream-format=(string)obu-stream,alignment=(string)tu",
            _ => null,
        };

        if (caps is not null && width is > 0 && height is > 0)
        {
            caps += $",width=(int){width},height=(int){height}";
        }

        return caps;
    }

    /// <summary>
    /// Returns the caps of an Opus stream: the decoder needs the channel mapping family of the identification header
    /// (<c>OpusHead</c>), and the numbers of streams for the families other than 0.
    /// </summary>
    private static string GetOpusCaps(byte[]? header)
    {
        if (header is not { Length: >= 21 } || !header.AsSpan().StartsWith("OpusHead"u8) || header[18] == 0)
            return "audio/x-opus,channel-mapping-family=(int)0";

        return $"audio/x-opus,channel-mapping-family=(int){header[18]},channels=(int){header[9]},stream-count=(int){header[19]},coupled-count=(int){header[20]}";
    }

    /// <summary>Returns the caps of the chunks of an audio codec, or null for an unsupported codec.</summary>
    public static string? GetAudioCaps(MediaCodec codec, byte[]? audioSpecificConfig, bool isAdts, uint sampleRate, uint channels) => codec switch
    {
        MediaCodec.Aac when isAdts => "audio/mpeg,mpegversion=(int)4,stream-format=(string)adts",
        MediaCodec.Aac when audioSpecificConfig is not null => $"audio/mpeg,mpegversion=(int)4,stream-format=(string)raw,codec_data=(buffer){Convert.ToHexStringLower(audioSpecificConfig)},rate=(int){sampleRate},channels=(int){channels}",
        MediaCodec.Aac => "audio/mpeg,mpegversion=(int)4,stream-format=(string)raw",
        MediaCodec.Mp3 => "audio/mpeg,mpegversion=(int)1,layer=(int)3",
        MediaCodec.Flac => "audio/x-flac",
        MediaCodec.Opus => GetOpusCaps(audioSpecificConfig),
        MediaCodec.Vorbis => "audio/x-vorbis",
        _ => null,
    };
}
