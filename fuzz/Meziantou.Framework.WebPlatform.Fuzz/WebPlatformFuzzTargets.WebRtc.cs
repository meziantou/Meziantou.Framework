using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// WebRTC (RTCPeerConnection): the parser of the session descriptions (SDP), the codecs and the header extensions of their
// media descriptions, the candidate attributes of ICE and the URLs of the ICE servers
public static partial class WebPlatformFuzzTargets
{
    /// <summary>The tokens of the webrtc-sdp target.</summary>
    private static string[] SdpTokens =>
    [
        "v=0\r\n", "o=- 1 2 IN IP4 127.0.0.1\r\n", "s=-\r\n", "t=0 0\r\n", "c=IN IP4 0.0.0.0\r\n", "\r\n", "\n", " ", "=", ":", "/", ";",
        "m=audio 9 UDP/TLS/RTP/SAVPF 111 0\r\n", "m=video 9 UDP/TLS/RTP/SAVPF 96 97\r\n", "m=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n", "m=audio 0 ",
        "a=group:BUNDLE 0 1\r\n", "a=mid:0\r\n", "a=ice-ufrag:abcd\r\n", "a=ice-pwd:", "a=fingerprint:sha-256 ", "a=setup:actpass\r\n", "a=setup:active\r\n",
        "a=sendrecv\r\n", "a=sendonly\r\n", "a=recvonly\r\n", "a=inactive\r\n", "a=msid:stream track\r\n", "a=rtcp-mux\r\n",
        "a=rtpmap:111 opus/48000/2\r\n", "a=rtpmap:96 VP8/90000\r\n", "a=rtpmap:97 rtx/90000\r\n", "a=fmtp:97 apt=96\r\n", "a=fmtp:111 minptime=10;useinbandfec=1\r\n",
        "a=rtcp-fb:96 nack\r\n", "a=extmap:1 urn:ietf:params:rtp-hdrext:ssrc-audio-level\r\n", "a=extmap:4/sendrecv urn:ietf:params:rtp-hdrext:sdes:mid\r\n",
        "a=sctp-port:5000\r\n", "a=max-message-size:262144\r\n", "a=candidate:1 1 udp 2122260223 127.0.0.1 50000 typ host\r\n", "a=end-of-candidates\r\n",
        "a=rid:a send\r\n", "a=rid:b recv\r\n", "a=simulcast:send a;b\r\n", "a=simulcast:recv a;~b\r\n", "a=ssrc:1 cname:a\r\n", "a=ssrc-group:FID 1 2\r\n",
    ];

    /// <summary>The tokens of the webrtc-ice-candidate target.</summary>
    private static string[] IceCandidateTokens =>
    [
        "candidate:", "CANDIDATE:", " ", "1", "2", "udp", "tcp", "UDP", "2122260223", "127.0.0.1", "::1", "192.168.1.1", "50000", "65535", "65536",
        "typ", "host", "srflx", "prflx", "relay", "raddr", "rport", "tcptype", "active", "passive", "so", "ufrag", "generation", "0", "network-id", "+", "/",
    ];

    /// <summary>The tokens of the webrtc-ice-server-url target.</summary>
    private static string[] IceServerUrlTokens =>
    [
        "stun:", "stuns:", "turn:", "turns:", "http:", "//", "example.org", "[", "]", "::1", "2001:db8::1", ":", "3478", "65535", "65536",
        "?transport=udp", "?transport=tcp", "?transport=", "?foo=bar", "#", "@", "/", "\\", "%20",
    ];

    /// <summary>
    /// Parses a session description: the number of the invalid line is a line of the text, a parsed description serializes
    /// to a description that parses to the same serialization, and the codecs and the header extensions of its media
    /// descriptions are read without throwing (a payload type has one codec).
    /// </summary>
    [FuzzTarget("webplatform-webrtc-sdp")]
    [FuzzSeedSource(nameof(GetSdpSeeds))]
    [FuzzDictionary(nameof(SdpTokens))]
    public static void WebRtcSdpTarget(string input)
    {
        var description = SdpDescription.Parse(input, out var errorLine);
        if (description is null)
        {
            var lineCount = input.Count(c => c == '\n') + 1;
            FuzzAssert.True(errorLine >= 0 && errorLine <= lineCount, $"The invalid line {errorLine} is not a line of the text ({lineCount} lines)");
            return;
        }

        var serialized = description.ToString();
        var reparsed = SdpDescription.Parse(serialized, out var reparsedErrorLine);
        FuzzAssert.True(reparsed is not null, $"The serialization of the description does not parse (line {reparsedErrorLine})");
        FuzzAssert.Equal(serialized, reparsed.ToString(), "The serialization of the description parses to another description");
        FuzzAssert.Equal(description.Media.Count, reparsed.Media.Count, "The number of media descriptions changed");

        foreach (var section in description.Media)
        {
            FuzzAssert.True(section.Port is >= 0 and <= 65535, "The port of a media description is out of range");
            var codecs = RtcPeerConnection.ParseCodecs(section);
            FuzzAssert.Equal(codecs.Count, codecs.DistinctBy(codec => codec.PayloadType).Count(), "A payload type is described twice");
            foreach (var codec in codecs)
            {
                FuzzAssert.True(codec.PayloadType <= 127, "The payload type of a codec is out of range");
                FuzzAssert.True(section.Formats.Contains(codec.PayloadType.ToString(System.Globalization.CultureInfo.InvariantCulture)), "A codec is not a format of the media description");
            }

            _ = RtcPeerConnection.ParseHeaderExtensions(section);
            _ = RtcPeerConnection.GetDirection(section);
        }
    }

    /// <summary>
    /// Applies a session description to a connection, as the offer then as the answer of the remote peer: a description that is
    /// not valid fails with a <see cref="DomException"/> and does not change the signaling state, and the answer to a valid offer
    /// parses and has the media descriptions of the offer.
    /// </summary>
    [FuzzTarget("webplatform-webrtc-set-description")]
    [FuzzSeedSource(nameof(GetSdpSeeds))]
    [FuzzDictionary(nameof(SdpTokens))]
    public static void WebRtcSetDescriptionTarget(string input)
    {
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        var document = context.Navigate("https://example.com/", _ => "");
        context.EventLoop.RunUntilIdle();

        // The description is the offer of the remote peer
        var connection = CreateFuzzConnection(document);
        if (Apply(connection.SetRemoteDescription(new RtcSessionDescriptionInit { Type = RtcSdpType.Offer, Sdp = input })))
        {
            FuzzAssert.Equal(RtcSignalingState.HaveRemoteOffer, connection.SignalingState, "The signaling state after a remote offer");
            if (Apply(connection.SetLocalDescription()))
            {
                FuzzAssert.Equal(RtcSignalingState.Stable, connection.SignalingState, "The signaling state after a local answer");
                var offer = SdpDescription.Parse(input, out _);
                var answer = SdpDescription.Parse(connection.LocalDescription!.Sdp, out var errorLine);
                FuzzAssert.True(answer is not null, $"The answer does not parse (line {errorLine})");
                FuzzAssert.Equal(offer!.Media.Count, answer.Media.Count, "The number of media descriptions of the answer");
            }
        }
        else
        {
            FuzzAssert.Equal(RtcSignalingState.Stable, connection.SignalingState, "The signaling state after an invalid offer");
        }

        connection.Close();

        // The description is the answer of the remote peer to an offer of the connection
        connection = CreateFuzzConnection(document);
        connection.AddTransceiver("audio");
        connection.CreateDataChannel("channel");
        FuzzAssert.True(Apply(connection.SetLocalDescription()), "The offer of the connection is not applied");
        var isApplied = Apply(connection.SetRemoteDescription(new RtcSessionDescriptionInit { Type = RtcSdpType.Answer, Sdp = input }));
        FuzzAssert.Equal(isApplied ? RtcSignalingState.Stable : RtcSignalingState.HaveLocalOffer, connection.SignalingState, "The signaling state after a remote answer");
        connection.Close();
        context.EventLoop.RunUntilIdle();

        bool Apply(Task task)
        {
            context.EventLoop.RunUntilIdle();
            FuzzAssert.True(task.IsCompleted, "The operation is not completed");
            if (task.IsCompletedSuccessfully)
                return true;

            FuzzAssert.True(task.Exception?.InnerException is DomException, $"The operation failed with {task.Exception}");
            return false;
        }
    }

    private static RtcPeerConnection CreateFuzzConnection(Document document)
    {
        // The connection belongs to the current global object
        var previous = Document.CurrentGlobalDocumentOrNull;
        Document.CurrentGlobalDocumentOrNull = document;
        try
        {
            return new RtcPeerConnection();
        }
        finally
        {
            Document.CurrentGlobalDocumentOrNull = previous;
        }
    }

    /// <summary>
    /// Parses a candidate attribute: the components of a parsed candidate are in their ranges, and the candidate object
    /// created from the attribute has the same values.
    /// </summary>
    [FuzzTarget("webplatform-webrtc-ice-candidate")]
    [FuzzSeedSource(nameof(GetIceCandidateSeeds))]
    [FuzzDictionary(nameof(IceCandidateTokens))]
    public static void WebRtcIceCandidateTarget(string input)
    {
        var attribute = IceCandidateAttribute.Parse(input);
        var candidate = new RtcIceCandidate(new RtcLocalIceCandidateInit { Candidate = input, SdpMid = "0" });
        if (attribute is null)
        {
            FuzzAssert.True(candidate.Foundation is null && candidate.Port is null, "The candidate object of an invalid candidate has values");
            return;
        }

        FuzzAssert.True(attribute.Foundation.Length is > 0 and <= 32, "The foundation is not 1 to 32 characters");
        FuzzAssert.True(attribute.ComponentId is >= 1 and <= 256, "The component is out of range");
        FuzzAssert.True(attribute.Priority is >= 1 and <= int.MaxValue, "The priority is out of range");
        FuzzAssert.True(attribute.Type is not (RtcIceCandidateType.Srflx or RtcIceCandidateType.Prflx or RtcIceCandidateType.Relay) || (attribute.RelatedAddress is not null && attribute.RelatedPort is not null), "A candidate that is not a host candidate has no related address");
        FuzzAssert.Equal(attribute.Foundation, candidate.Foundation, "The foundation of the candidate object differs");
        FuzzAssert.Equal(attribute.Port, candidate.Port, "The port of the candidate object differs");
        FuzzAssert.Equal(attribute.Address, candidate.Address, "The address of the candidate object differs");
    }

    /// <summary>Validates the URL of an ICE server: an invalid URL throws a <c>SyntaxError</c>, a valid URL has a STUN or TURN scheme.</summary>
    [FuzzTarget("webplatform-webrtc-ice-server-url")]
    [FuzzSeedSource(nameof(GetIceServerUrlSeeds))]
    [FuzzDictionary(nameof(IceServerUrlTokens))]
    public static void WebRtcIceServerUrlTarget(string input)
    {
        try
        {
            var scheme = RtcPeerConnection.ParseIceServerUrl(input);
            FuzzAssert.True(scheme is "stun" or "stuns" or "turn" or "turns", $"The scheme '{scheme}' is not a STUN or TURN scheme");
            FuzzAssert.True(input.StartsWith(scheme + ":", StringComparison.Ordinal), "The scheme is not the prefix of the URL");
            FuzzAssert.False(input.Contains('#', StringComparison.Ordinal) || input.Contains('@', StringComparison.Ordinal) || input.Contains('/', StringComparison.Ordinal), "A URL with a fragment, a user or a path is valid");
        }
        catch (DomException ex) when (ex.Name == "SyntaxError")
        {
        }
    }

    /// <summary>The descriptions of the unit tests and of the tests of WPT.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetSdpSeeds()
    {
        string[] seeds =
        [
            "v=0\r\no=- 166855176514521964 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\na=group:BUNDLE 0 1\r\na=extmap-allow-mixed\r\na=msid-semantic: WMS\r\n" +
            "m=audio 9 UDP/TLS/RTP/SAVPF 111 0\r\nc=IN IP4 0.0.0.0\r\na=rtcp:9 IN IP4 0.0.0.0\r\na=ice-ufrag:abcd\r\na=ice-pwd:abcdefghijklmnopqrstuvwx\r\na=ice-options:trickle\r\n" +
            "a=fingerprint:sha-256 0F:74:31:25:CB:A2:13:EC:28:6F:6D:2C:61:FF:5D:C2:BC:B9:DB:3D:98:14:8D:1A:BB:EA:33:0C:A4:60:A8:8E\r\na=setup:actpass\r\na=mid:0\r\n" +
            "a=extmap:1 urn:ietf:params:rtp-hdrext:ssrc-audio-level\r\na=sendrecv\r\na=msid:stream track\r\na=rtcp-mux\r\na=rtpmap:111 opus/48000/2\r\na=fmtp:111 minptime=10;useinbandfec=1\r\na=rtpmap:0 PCMU/8000\r\n" +
            "m=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\nc=IN IP4 0.0.0.0\r\na=ice-ufrag:abcd\r\na=ice-pwd:abcdefghijklmnopqrstuvwx\r\na=setup:actpass\r\na=mid:1\r\na=sctp-port:5000\r\na=max-message-size:262144\r\n",
            "v=0\no=- 0 3 IN IP4 127.0.0.1\ns=-\nt=0 0\nm=video 9 UDP/TLS/RTP/SAVPF 96 97\nc=IN IP4 0.0.0.0\na=mid:0\na=recvonly\na=rtpmap:96 VP8/90000\na=rtcp-fb:96 nack\na=rtpmap:97 rtx/90000\na=fmtp:97 apt=96\n",
            "v=0\r\no=- 1 1 IN IP4 0.0.0.0\r\ns=-\r\nt=0 0\r\nm=audio 0 UDP/TLS/RTP/SAVPF 0\r\nc=IN IP4 0.0.0.0\r\na=mid:0\r\na=inactive\r\n",
            // The answer to an offer with an audio media description and a data channel
            "v=0\r\no=- 2 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\na=group:BUNDLE 0 1\r\na=ice-ufrag:abcd\r\na=ice-pwd:abcdefghijklmnopqrstuvwx\r\n" +
            "a=fingerprint:sha-256 0F:74:31:25:CB:A2:13:EC:28:6F:6D:2C:61:FF:5D:C2:BC:B9:DB:3D:98:14:8D:1A:BB:EA:33:0C:A4:60:A8:8E\r\na=setup:active\r\n" +
            "m=audio 9 UDP/TLS/RTP/SAVPF 111\r\nc=IN IP4 0.0.0.0\r\na=mid:0\r\na=recvonly\r\na=rtcp-mux\r\na=rtpmap:111 opus/48000/2\r\n" +
            "m=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\nc=IN IP4 0.0.0.0\r\na=mid:1\r\na=sctp-port:5000\r\n",

            // A simulcast offer
            "v=0\r\no=- 3 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\na=ice-ufrag:abcd\r\na=ice-pwd:abcdefghijklmnopqrstuvwx\r\n" +
            "a=fingerprint:sha-256 0F:74:31:25:CB:A2:13:EC:28:6F:6D:2C:61:FF:5D:C2:BC:B9:DB:3D:98:14:8D:1A:BB:EA:33:0C:A4:60:A8:8E\r\na=setup:actpass\r\n" +
            "m=video 9 UDP/TLS/RTP/SAVPF 96\r\nc=IN IP4 0.0.0.0\r\na=mid:v\r\na=recvonly\r\na=rtcp-mux\r\na=rtpmap:96 VP8/90000\r\na=rid:a recv\r\na=rid:b recv\r\na=simulcast:recv a;~b\r\n",

            // Repeated formats, with several a=fmtp and a=rtcp-fb lines for a format
            "v=0\no=- 0 3 IN IP4 127.0.0.1\ns=-\nt=0 0\nm=video 9 UDP/TLS/RTP/SAVPF 96 97 96 97\na=rtpmap:96 VP8/90000\na=rtcp-fb:96 nack\na=rtcp-fb:96 nack pli\na=fmtp:96 a=1\na=fmtp:96 a=2\na=rtpmap:97 rtx/90000\na=fmtp:97 apt=96\n",
            "Invalid SDP",
            "!<Invalid SDP Content>;",
            "v=0\r\n",
            "",
        ];

        return seeds.Select((seed, index) => FuzzSeed.FromText($"sdp-{index}", seed));
    }

    /// <summary>The candidates of the unit tests and of the tests of WPT.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetIceCandidateSeeds()
    {
        string[] seeds =
        [
            "candidate:1905690388 1 udp 2113937151 192.168.0.1 58041 typ host generation 0 ufrag thC8 network-cost 50",
            "candidate:1 1 udp 2122260223 127.0.0.1 50000 typ host generation 0 ufrag abcd network-id 1",
            "candidate:3 1 udp 1686052607 203.0.113.1 50001 typ srflx raddr 192.168.0.1 rport 50000",
            "candidate:4 1 tcp 1518280447 192.168.0.1 9 typ host tcptype active",
            "candidate:5 2 UDP 41885439 198.51.100.1 3478 typ relay raddr 203.0.113.1 rport 50001",
            "candidate:1 1 udp 1 ::1 1 typ host",
            "candidate:abc 0 udp 1 1.2.3.4 1 typ host",
            "",
        ];

        return seeds.Select((seed, index) => FuzzSeed.FromText($"candidate-{index}", seed));
    }

    /// <summary>The URLs of the tests of WPT.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetIceServerUrlSeeds()
    {
        string[] seeds =
        [
            "stun:stun1.example.net", "stun:stun1.example.net:3478", "turn:turn.example.org?transport=udp", "turns:turn.example.org:5349?transport=tcp",
            "stun:[2001:db8::1]:3478", "stun:2001:4860:4860::8888", "stun:example.org:131071", "turn:example.org?transport=datachannel",
            "http://example.com", "stun://example.org/foo?x=y", "stun:user@example.org", "stun:example.org#frag", "relative-url", "",
        ];

        return seeds.Select((seed, index) => FuzzSeed.FromText($"ice-server-url-{index}", seed));
    }
}
