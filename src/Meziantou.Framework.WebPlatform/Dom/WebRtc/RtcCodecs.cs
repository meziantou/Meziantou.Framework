using System.Globalization;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>A codec of the RTP media descriptions, with its payload type in the generated offers.</summary>
internal sealed record RtcCodecDescription(byte PayloadType, string MimeType, uint ClockRate, ushort? Channels, string? Fmtp, string[] Feedback)
{
    /// <summary>The encoding name of the <c>a=rtpmap</c> line (the subtype of the MIME type).</summary>
    public string EncodingName => MimeType[(MimeType.IndexOf('/', StringComparison.Ordinal) + 1)..];

    public bool IsRtx => EncodingName.Equals("rtx", StringComparison.OrdinalIgnoreCase);

    /// <summary>The payload type of the codec a retransmission codec repairs (<c>apt</c>), or null.</summary>
    public int? AssociatedPayloadType => IsRtx && RtcCodecs.GetFmtpParameter(Fmtp, "apt") is { } apt && SdpDescription.IsDecimal(apt) && int.TryParse(apt, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    public RtcRtpCodec ToCodec() => new() { MimeType = MimeType, ClockRate = ClockRate, Channels = Channels, SdpFmtpLine = Fmtp };

    public RtcRtpCodecParameters ToParameters() => new() { MimeType = MimeType, ClockRate = ClockRate, Channels = Channels, SdpFmtpLine = Fmtp, PayloadType = PayloadType };
}

/// <summary>The codecs and the RTP header extensions that the emulated media engine supports.</summary>
internal static class RtcCodecs
{
    public static readonly RtcCodecDescription[] Audio =
    [
        new(111, "audio/opus", 48000, 2, "minptime=10;useinbandfec=1", ["transport-cc"]),
        new(63, "audio/red", 48000, 2, "111/111", []),
        new(9, "audio/G722", 8000, 1, null, []),
        new(0, "audio/PCMU", 8000, 1, null, []),
        new(8, "audio/PCMA", 8000, 1, null, []),
        new(13, "audio/CN", 8000, 1, null, []),
        new(110, "audio/telephone-event", 48000, 1, null, []),
        new(126, "audio/telephone-event", 8000, 1, null, []),
    ];

    private static readonly string[] VideoFeedback = ["goog-remb", "transport-cc", "ccm fir", "nack", "nack pli"];

    public static readonly RtcCodecDescription[] Video =
    [
        new(96, "video/VP8", 90000, null, null, VideoFeedback),
        new(97, "video/rtx", 90000, null, "apt=96", []),
        new(98, "video/VP9", 90000, null, "profile-id=0", VideoFeedback),
        new(99, "video/rtx", 90000, null, "apt=98", []),
        new(100, "video/VP9", 90000, null, "profile-id=2", VideoFeedback),
        new(101, "video/rtx", 90000, null, "apt=100", []),
        new(102, "video/H264", 90000, null, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42001f", VideoFeedback),
        new(103, "video/rtx", 90000, null, "apt=102", []),
        new(104, "video/H264", 90000, null, "level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=42001f", VideoFeedback),
        new(105, "video/rtx", 90000, null, "apt=104", []),
        new(106, "video/H264", 90000, null, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", VideoFeedback),
        new(107, "video/rtx", 90000, null, "apt=106", []),
        new(108, "video/H264", 90000, null, "level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=42e01f", VideoFeedback),
        new(109, "video/rtx", 90000, null, "apt=108", []),
        new(45, "video/AV1", 90000, null, "level-idx=5;profile=0;tier=0", VideoFeedback),
        new(46, "video/rtx", 90000, null, "apt=45", []),
        new(116, "video/red", 90000, null, null, []),
        new(117, "video/rtx", 90000, null, "apt=116", []),
        new(118, "video/ulpfec", 90000, null, null, []),
    ];

    public static readonly string[] AudioHeaderExtensions =
    [
        "urn:ietf:params:rtp-hdrext:ssrc-audio-level",
        "http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time",
        "http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01",
        "urn:ietf:params:rtp-hdrext:sdes:mid",
    ];

    public static readonly string[] VideoHeaderExtensions =
    [
        "urn:ietf:params:rtp-hdrext:toffset",
        "http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time",
        "urn:3gpp:video-orientation",
        "http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01",
        "http://www.webrtc.org/experiments/rtp-hdrext/playout-delay",
        "urn:ietf:params:rtp-hdrext:sdes:mid",
        "urn:ietf:params:rtp-hdrext:sdes:rtp-stream-id",
        "urn:ietf:params:rtp-hdrext:sdes:repaired-rtp-stream-id",
    ];

    /// <summary>The header extensions that are accepted in the remote descriptions, but that are not offered (as in Chromium and WebKit).</summary>
    public static readonly string[] AcceptedHeaderExtensions = ["http://www.webrtc.org/experiments/rtp-hdrext/abs-capture-time"];

    /// <summary>The identifiers of the header extensions in the generated offers.</summary>
    public static int GetHeaderExtensionId(string uri) => uri switch
    {
        "urn:ietf:params:rtp-hdrext:ssrc-audio-level" => 1,
        "http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time" => 2,
        "http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01" => 3,
        "urn:ietf:params:rtp-hdrext:sdes:mid" => 4,
        "http://www.webrtc.org/experiments/rtp-hdrext/playout-delay" => 5,
        "urn:ietf:params:rtp-hdrext:sdes:rtp-stream-id" => 10,
        "urn:ietf:params:rtp-hdrext:sdes:repaired-rtp-stream-id" => 11,
        "urn:3gpp:video-orientation" => 13,
        "urn:ietf:params:rtp-hdrext:toffset" => 14,
        _ => 0,
    };

    public static RtcCodecDescription[] For(string kind) => kind == "audio" ? Audio : Video;

    public static string[] HeaderExtensionsFor(string kind) => kind == "audio" ? AudioHeaderExtensions : VideoHeaderExtensions;

    /// <summary>The capabilities of the senders and the receivers (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getcapabilities).</summary>
    public static RtcRtpCapabilities? GetCapabilities(string kind)
    {
        if (kind is not ("audio" or "video"))
            return null;

        // A codec appears once (the retransmission codecs have no apt parameter)
        var codecs = new List<RtcRtpCodec>();
        foreach (var codec in For(kind))
        {
            var fmtp = codec.IsRtx ? null : codec.Fmtp;
            if (codecs.Exists(c => c.MimeType == codec.MimeType && c.ClockRate == codec.ClockRate && c.Channels == codec.Channels && c.SdpFmtpLine == fmtp))
                continue;

            codecs.Add(new RtcRtpCodec { MimeType = codec.MimeType, ClockRate = codec.ClockRate, Channels = codec.Channels, SdpFmtpLine = fmtp });
        }

        return new RtcRtpCapabilities
        {
            Codecs = codecs,
            HeaderExtensions = [.. HeaderExtensionsFor(kind).Select(uri => new RtcRtpHeaderExtensionCapability { Uri = uri })],
        };
    }

    /// <summary>Returns the value of a parameter of an <c>a=fmtp</c> line (<c>name=value;name=value</c>).</summary>
    public static string? GetFmtpParameter(string? fmtp, string name)
    {
        if (fmtp is null)
            return null;

        foreach (var parameter in fmtp.Split(';'))
        {
            var index = parameter.IndexOf('=', StringComparison.Ordinal);
            if (index > 0 && parameter[..index].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return parameter[(index + 1)..].Trim();
        }

        return null;
    }

    /// <summary>
    /// Whether two codecs are the same codec (https://w3c.github.io/webrtc-pc/#dfn-codec-match): the same MIME type (ASCII
    /// case-insensitive), clock rate and channels, and the same format parameters, compared as a set.
    /// </summary>
    public static bool Matches(RtcRtpCodec a, RtcRtpCodec b, bool ignoreLevels = false)
    {
        if (!a.MimeType.Equals(b.MimeType, StringComparison.OrdinalIgnoreCase) || a.ClockRate != b.ClockRate)
            return false;

        if ((a.Channels ?? 1) != (b.Channels ?? 1) && (a.Channels is not null || b.Channels is not null))
            return false;

        return FmtpEquals(a.SdpFmtpLine, b.SdpFmtpLine, ignoreLevels);
    }

    private static bool FmtpEquals(string? a, string? b, bool ignoreLevels)
    {
        static SortedDictionary<string, string> Parse(string? fmtp, bool ignoreLevels)
        {
            var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(fmtp))
                return result;

            foreach (var parameter in fmtp.Split(';'))
            {
                var index = parameter.IndexOf('=', StringComparison.Ordinal);
                var name = (index < 0 ? parameter : parameter[..index]).Trim();
                var value = index < 0 ? "" : parameter[(index + 1)..].Trim();
                if (ignoreLevels && name.Equals("profile-level-id", StringComparison.OrdinalIgnoreCase) && value.Length == 6)
                {
                    value = value[..4];
                }

                if (ignoreLevels && name.Equals("level-asymmetry-allowed", StringComparison.OrdinalIgnoreCase))
                    continue;

                result[name] = value;
            }

            return result;
        }

        var left = Parse(a, ignoreLevels);
        var right = Parse(b, ignoreLevels);
        return left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether a codec of a remote description is one of the supported codecs (the H.264 level is negotiated).</summary>
    public static RtcCodecDescription? FindSupported(string kind, RtcRtpCodec codec)
    {
        foreach (var supported in For(kind))
        {
            if (supported.IsRtx || !supported.MimeType.Equals(codec.MimeType, StringComparison.OrdinalIgnoreCase))
                continue;

            if (Matches(supported.ToCodec(), codec, ignoreLevels: true))
                return supported;

            // The codecs without format parameters of the remote peer (e.g. opus without minptime) are the same codec
            if (string.IsNullOrEmpty(codec.SdpFmtpLine) && supported.ClockRate == codec.ClockRate && !supported.MimeType.EndsWith("/H264", StringComparison.OrdinalIgnoreCase) && !supported.MimeType.EndsWith("/VP9", StringComparison.OrdinalIgnoreCase))
                return supported;
        }

        return null;
    }
}
