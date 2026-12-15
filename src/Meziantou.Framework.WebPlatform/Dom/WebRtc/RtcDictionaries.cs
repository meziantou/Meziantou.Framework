namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The configuration of an <see cref="RtcPeerConnection"/> (https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration"/>
[IdlInterface("RTCConfiguration", "https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration")]
public sealed class RtcConfiguration
{
    /// <summary>Gets the STUN and TURN servers.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-iceservers"/>
    [IdlMember("iceServers", "https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-iceservers")]
    public IReadOnlyList<RtcIceServer> IceServers { get; init; } = [];

    /// <summary>Gets the candidates that the ICE agent may use.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-icetransportpolicy"/>
    [IdlMember("iceTransportPolicy", "https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-icetransportpolicy")]
    public RtcIceTransportPolicy IceTransportPolicy { get; init; } = RtcIceTransportPolicy.All;

    /// <summary>Gets the media-bundling policy.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-bundlepolicy"/>
    [IdlMember("bundlePolicy", "https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-bundlepolicy")]
    public RtcBundlePolicy BundlePolicy { get; init; } = RtcBundlePolicy.Balanced;

    /// <summary>Gets the RTCP multiplexing policy.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-rtcpmuxpolicy"/>
    [IdlMember("rtcpMuxPolicy", "https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-rtcpmuxpolicy")]
    public RtcRtcpMuxPolicy RtcpMuxPolicy { get; init; } = RtcRtcpMuxPolicy.Require;

    /// <summary>Gets the certificates used to authenticate the DTLS connections (one is generated when there is none).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-certificates"/>
    [IdlMember("certificates", "https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-certificates")]
    public IReadOnlyList<RtcCertificate> Certificates { get; init; } = [];

    /// <summary>Gets the size of the prefetched ICE pool.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-icecandidatepoolsize"/>
    [IdlMember("iceCandidatePoolSize", "https://w3c.github.io/webrtc-pc/#dom-rtcconfiguration-icecandidatepoolsize")]
    public byte IceCandidatePoolSize { get; init; }

    /// <summary>
    /// Gets whether the offers always have a media description for the data channels, before the new media descriptions of the
    /// transceivers: the creation of the first data channel does not need a negotiation.
    /// </summary>
    /// <seealso href="https://w3c.github.io/webrtc-extensions/#dom-rtcconfiguration-alwaysnegotiatedatachannels"/>
    [IdlMember("alwaysNegotiateDataChannels", "https://w3c.github.io/webrtc-extensions/#dom-rtcconfiguration-alwaysnegotiatedatachannels")]
    public bool AlwaysNegotiateDataChannels { get; init; }
}

/// <summary>A STUN or TURN server (https://w3c.github.io/webrtc-pc/#dom-rtciceserver).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceserver"/>
[IdlInterface("RTCIceServer", "https://w3c.github.io/webrtc-pc/#dom-rtciceserver")]
public sealed class RtcIceServer
{
    /// <summary>Gets the URLs of the server (<c>stun:</c>, <c>stuns:</c>, <c>turn:</c> or <c>turns:</c>).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceserver-urls"/>
    [IdlMember("urls", "https://w3c.github.io/webrtc-pc/#dom-rtciceserver-urls")]
    public required StringOrStringList Urls { get; init; }

    /// <summary>Gets the user name of a TURN server.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceserver-username"/>
    [IdlMember("username", "https://w3c.github.io/webrtc-pc/#dom-rtciceserver-username")]
    public string? Username { get; init; }

    /// <summary>Gets the credential of a TURN server.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceserver-credential"/>
    [IdlMember("credential", "https://w3c.github.io/webrtc-pc/#dom-rtciceserver-credential")]
    public string? Credential { get; init; }
}

/// <summary>The options of <c>createOffer()</c> and <c>createAnswer()</c> (https://w3c.github.io/webrtc-pc/#dom-rtcofferansweroptions).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcofferansweroptions"/>
[IdlInterface("RTCOfferAnswerOptions", "https://w3c.github.io/webrtc-pc/#dom-rtcofferansweroptions")]
public class RtcOfferAnswerOptions
{
}

/// <summary>The options of <c>createOffer()</c> (https://w3c.github.io/webrtc-pc/#dom-rtcofferoptions).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcofferoptions"/>
[IdlInterface("RTCOfferOptions", "https://w3c.github.io/webrtc-pc/#dom-rtcofferoptions")]
public sealed class RtcOfferOptions : RtcOfferAnswerOptions
{
    /// <summary>Gets whether the offer restarts ICE (new credentials).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcofferoptions-icerestart"/>
    [IdlMember("iceRestart", "https://w3c.github.io/webrtc-pc/#dom-rtcofferoptions-icerestart")]
    public bool IceRestart { get; init; }

    /// <summary>Gets whether the offer receives audio (legacy): a <c>recvonly</c> audio transceiver is added when there is none.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcofferoptions-offertoreceiveaudio"/>
    [IdlMember("offerToReceiveAudio", "https://w3c.github.io/webrtc-pc/#dom-rtcofferoptions-offertoreceiveaudio")]
    public bool? OfferToReceiveAudio { get; init; }

    /// <summary>Gets whether the offer receives video (legacy): a <c>recvonly</c> video transceiver is added when there is none.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcofferoptions-offertoreceivevideo"/>
    [IdlMember("offerToReceiveVideo", "https://w3c.github.io/webrtc-pc/#dom-rtcofferoptions-offertoreceivevideo")]
    public bool? OfferToReceiveVideo { get; init; }
}

/// <summary>The options of <c>createAnswer()</c> (https://w3c.github.io/webrtc-pc/#dom-rtcansweroptions).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcansweroptions"/>
[IdlInterface("RTCAnswerOptions", "https://w3c.github.io/webrtc-pc/#dom-rtcansweroptions")]
public sealed class RtcAnswerOptions : RtcOfferAnswerOptions
{
}

/// <summary>A session description (https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioninit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioninit"/>
[IdlInterface("RTCSessionDescriptionInit", "https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioninit")]
public sealed class RtcSessionDescriptionInit
{
    /// <summary>Gets the type of the description.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioninit-type"/>
    [IdlMember("type", "https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioninit-type")]
    public required RtcSdpType Type { get; init; }

    /// <summary>Gets the SDP of the description.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioninit-sdp"/>
    [IdlMember("sdp", "https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioninit-sdp")]
    public string Sdp { get; init; } = "";
}

/// <summary>The description of <c>setLocalDescription()</c>, whose type may be omitted (https://w3c.github.io/webrtc-pc/#dom-rtclocalsessiondescriptioninit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtclocalsessiondescriptioninit"/>
[IdlInterface("RTCLocalSessionDescriptionInit", "https://w3c.github.io/webrtc-pc/#dom-rtclocalsessiondescriptioninit")]
public sealed class RtcLocalSessionDescriptionInit
{
    /// <summary>Gets the type of the description, or null to create an offer or an answer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtclocalsessiondescriptioninit-type"/>
    [IdlMember("type", "https://w3c.github.io/webrtc-pc/#dom-rtclocalsessiondescriptioninit-type")]
    public RtcSdpType? Type { get; init; }

    /// <summary>Gets the SDP of the description, or an empty string to use the last created offer or answer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtclocalsessiondescriptioninit-sdp"/>
    [IdlMember("sdp", "https://w3c.github.io/webrtc-pc/#dom-rtclocalsessiondescriptioninit-sdp")]
    public string Sdp { get; init; } = "";
}

/// <summary>The initialization dictionary of an <see cref="RtcIceCandidate"/> (https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit"/>
[IdlInterface("RTCIceCandidateInit", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit")]
public class RtcIceCandidateInit
{
    /// <summary>Gets the <c>candidate-attribute</c> of the candidate, or an empty string for an end-of-candidates indication.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit-candidate"/>
    [IdlMember("candidate", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit-candidate")]
    public string Candidate { get; init; } = "";

    /// <summary>Gets the media stream identification tag of the media description of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit-sdpmid"/>
    [IdlMember("sdpMid", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit-sdpmid")]
    public string? SdpMid { get; init; }

    /// <summary>Gets the index of the media description of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit-sdpmlineindex"/>
    [IdlMember("sdpMLineIndex", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit-sdpmlineindex")]
    public ushort? SdpMLineIndex { get; init; }

    /// <summary>Gets the ICE username fragment of the candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit-usernamefragment"/>
    [IdlMember("usernameFragment", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidateinit-usernamefragment")]
    public string? UsernameFragment { get; init; }
}

/// <summary>The initialization dictionary of a local <see cref="RtcIceCandidate"/> (https://w3c.github.io/webrtc-pc/#dom-rtclocalicecandidateinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtclocalicecandidateinit"/>
[IdlInterface("RTCLocalIceCandidateInit", "https://w3c.github.io/webrtc-pc/#dom-rtclocalicecandidateinit")]
public sealed class RtcLocalIceCandidateInit : RtcIceCandidateInit
{
    /// <summary>Gets the protocol between the client and the TURN server of a relay candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtclocalicecandidateinit-relayprotocol"/>
    [IdlMember("relayProtocol", "https://w3c.github.io/webrtc-pc/#dom-rtclocalicecandidateinit-relayprotocol")]
    public RtcIceServerTransportProtocol? RelayProtocol { get; init; }

    /// <summary>Gets the URL of the server the candidate was obtained from.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtclocalicecandidateinit-url"/>
    [IdlMember("url", "https://w3c.github.io/webrtc-pc/#dom-rtclocalicecandidateinit-url")]
    public string? Url { get; init; }
}

/// <summary>The expiration of a generated certificate (https://w3c.github.io/webrtc-pc/#dom-rtccertificateexpiration).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtccertificateexpiration"/>
[IdlInterface("RTCCertificateExpiration", "https://w3c.github.io/webrtc-pc/#dom-rtccertificateexpiration")]
public sealed class RtcCertificateExpiration
{
    /// <summary>Gets the validity of the certificate, in milliseconds.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtccertificateexpiration-expires"/>
    [IdlMember("expires", "https://w3c.github.io/webrtc-pc/#dom-rtccertificateexpiration-expires")]
    public ulong? Expires { get; init; }
}

/// <summary>The fingerprint of a certificate (https://w3c.github.io/webrtc-pc/#dom-rtcdtlsfingerprint).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlsfingerprint"/>
[IdlInterface("RTCDtlsFingerprint", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlsfingerprint")]
public sealed class RtcDtlsFingerprint
{
    /// <summary>Gets the hash function (e.g. <c>sha-256</c>).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlsfingerprint-algorithm"/>
    [IdlMember("algorithm", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlsfingerprint-algorithm")]
    public string? Algorithm { get; init; }

    /// <summary>Gets the value of the fingerprint: lowercase hexadecimal bytes separated by colons.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlsfingerprint-value"/>
    [IdlMember("value", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlsfingerprint-value")]
    public string? Value { get; init; }
}

/// <summary>The options of <c>addTransceiver()</c> (https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverinit"/>
[IdlInterface("RTCRtpTransceiverInit", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverinit")]
public sealed class RtcRtpTransceiverInit
{
    /// <summary>Gets the direction of the transceiver.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverinit-direction"/>
    [IdlMember("direction", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverinit-direction")]
    public RtcRtpTransceiverDirection Direction { get; init; } = RtcRtpTransceiverDirection.SendRecv;

    /// <summary>Gets the streams of the track of the sender.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverinit-streams"/>
    [IdlMember("streams", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverinit-streams")]
    public IReadOnlyList<MediaStream> Streams { get; init; } = [];

    /// <summary>Gets the encodings of the sender.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverinit-sendencodings"/>
    [IdlMember("sendEncodings", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverinit-sendencodings")]
    public IReadOnlyList<RtcRtpEncodingParameters> SendEncodings { get; init; } = [];
}

/// <summary>The parameters of a sender or a receiver (https://w3c.github.io/webrtc-pc/#dom-rtcrtpparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpparameters"/>
[IdlInterface("RTCRtpParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpparameters")]
public class RtcRtpParameters
{
    /// <summary>Gets the negotiated RTP header extensions.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpparameters-headerextensions"/>
    [IdlMember("headerExtensions", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpparameters-headerextensions")]
    public required IReadOnlyList<RtcRtpHeaderExtensionParameters> HeaderExtensions { get; init; }

    /// <summary>Gets the RTCP parameters.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpparameters-rtcp"/>
    [IdlMember("rtcp", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpparameters-rtcp")]
    public required RtcRtcpParameters Rtcp { get; init; }

    /// <summary>Gets the negotiated codecs.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpparameters-codecs"/>
    [IdlMember("codecs", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpparameters-codecs")]
    public required IReadOnlyList<RtcRtpCodecParameters> Codecs { get; init; }
}

/// <summary>The parameters of a sender (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsendparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsendparameters"/>
[IdlInterface("RTCRtpSendParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsendparameters")]
public sealed class RtcRtpSendParameters : RtcRtpParameters
{
    /// <summary>Gets the identifier of the <c>getParameters()</c> call that returned the parameters.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsendparameters-transactionid"/>
    [IdlMember("transactionId", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsendparameters-transactionid")]
    public required string TransactionId { get; init; }

    /// <summary>Gets the encodings.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsendparameters-encodings"/>
    [IdlMember("encodings", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsendparameters-encodings")]
    public required IReadOnlyList<RtcRtpEncodingParameters> Encodings { get; init; }
}

/// <summary>The parameters of a receiver (https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiveparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiveparameters"/>
[IdlInterface("RTCRtpReceiveParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiveparameters")]
public sealed class RtcRtpReceiveParameters : RtcRtpParameters
{
}

/// <summary>The parameters of an RTP stream (https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodingparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodingparameters"/>
[IdlInterface("RTCRtpCodingParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodingparameters")]
public class RtcRtpCodingParameters
{
    /// <summary>Gets the RTP stream identifier (simulcast).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodingparameters-rid"/>
    [IdlMember("rid", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodingparameters-rid")]
    public string? Rid { get; init; }
}

/// <summary>The parameters of an encoding of a sender (https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters"/>
[IdlInterface("RTCRtpEncodingParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters")]
public sealed class RtcRtpEncodingParameters : RtcRtpCodingParameters
{
    /// <summary>Gets whether the encoding is sent.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-active"/>
    [IdlMember("active", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-active")]
    public bool Active { get; init; } = true;

    /// <summary>Gets the codec of the encoding, or null to use the negotiated one.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-codec"/>
    [IdlMember("codec", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-codec")]
    public RtcRtpCodec? Codec { get; init; }

    /// <summary>Gets the maximum bitrate, in bits per second.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-maxbitrate"/>
    [IdlMember("maxBitrate", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-maxbitrate")]
    public uint? MaxBitrate { get; init; }

    /// <summary>Gets the maximum frame rate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-maxframerate"/>
    [IdlMember("maxFramerate", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-maxframerate")]
    public double? MaxFramerate { get; init; }

    /// <summary>Gets the factor by which the resolution of the video is scaled down.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-scaleresolutiondownby"/>
    [IdlMember("scaleResolutionDownBy", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpencodingparameters-scaleresolutiondownby")]
    public double? ScaleResolutionDownBy { get; init; }

    /// <summary>Gets the priority of the encoding relative to the other encodings. The library does not schedule the packets: the value is only exposed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-priority/#dom-rtcrtpencodingparameters-priority"/>
    [IdlMember("priority", "https://w3c.github.io/webrtc-priority/#dom-rtcrtpencodingparameters-priority")]
    public RtcPriorityType Priority { get; init; } = RtcPriorityType.Low;

    /// <summary>Gets the priority of the packets on the network (the DSCP marking), or null to follow <see cref="Priority"/>.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-priority/#dom-rtcrtpencodingparameters-networkpriority"/>
    [IdlMember("networkPriority", "https://w3c.github.io/webrtc-priority/#dom-rtcrtpencodingparameters-networkpriority")]
    public RtcPriorityType? NetworkPriority { get; init; }
}

/// <summary>The RTCP parameters (https://w3c.github.io/webrtc-pc/#dom-rtcrtcpparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtcpparameters"/>
[IdlInterface("RTCRtcpParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtcpparameters")]
public sealed class RtcRtcpParameters
{
    /// <summary>Gets the canonical name of the RTCP packets.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtcpparameters-cname"/>
    [IdlMember("cname", "https://w3c.github.io/webrtc-pc/#dom-rtcrtcpparameters-cname")]
    public string? Cname { get; init; }

    /// <summary>Gets whether reduced-size RTCP is used.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtcpparameters-reducedsize"/>
    [IdlMember("reducedSize", "https://w3c.github.io/webrtc-pc/#dom-rtcrtcpparameters-reducedsize")]
    public bool? ReducedSize { get; init; }
}

/// <summary>A negotiated RTP header extension (https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensionparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensionparameters"/>
[IdlInterface("RTCRtpHeaderExtensionParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensionparameters")]
public sealed class RtcRtpHeaderExtensionParameters
{
    /// <summary>Gets the URI of the extension.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensionparameters-uri"/>
    [IdlMember("uri", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensionparameters-uri")]
    public required string Uri { get; init; }

    /// <summary>Gets the identifier of the extension in the RTP packets.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensionparameters-id"/>
    [IdlMember("id", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensionparameters-id")]
    public required ushort Id { get; init; }

    /// <summary>Gets whether the extension is encrypted.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensionparameters-encrypted"/>
    [IdlMember("encrypted", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensionparameters-encrypted")]
    public bool Encrypted { get; init; }
}

/// <summary>A codec (https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec"/>
[IdlInterface("RTCRtpCodec", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec")]
public class RtcRtpCodec
{
    /// <summary>Gets the MIME type of the codec (e.g. <c>audio/opus</c>).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec-mimetype"/>
    [IdlMember("mimeType", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec-mimetype")]
    public required string MimeType { get; init; }

    /// <summary>Gets the clock rate, in hertz.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec-clockrate"/>
    [IdlMember("clockRate", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec-clockrate")]
    public required uint ClockRate { get; init; }

    /// <summary>Gets the number of channels of an audio codec.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec-channels"/>
    [IdlMember("channels", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec-channels")]
    public ushort? Channels { get; init; }

    /// <summary>Gets the format-specific parameters of the <c>a=fmtp</c> line.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec-sdpfmtpline"/>
    [IdlMember("sdpFmtpLine", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodec-sdpfmtpline")]
    public string? SdpFmtpLine { get; init; }
}

/// <summary>A negotiated codec (https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodecparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodecparameters"/>
[IdlInterface("RTCRtpCodecParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodecparameters")]
public sealed class RtcRtpCodecParameters : RtcRtpCodec
{
    /// <summary>Gets the RTP payload type of the codec.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodecparameters-payloadtype"/>
    [IdlMember("payloadType", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcodecparameters-payloadtype")]
    public required byte PayloadType { get; init; }
}

/// <summary>The capabilities of the senders or the receivers (https://w3c.github.io/webrtc-pc/#dom-rtcrtpcapabilities).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcapabilities"/>
[IdlInterface("RTCRtpCapabilities", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcapabilities")]
public sealed class RtcRtpCapabilities
{
    /// <summary>Gets the supported codecs.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcapabilities-codecs"/>
    [IdlMember("codecs", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcapabilities-codecs")]
    public required IReadOnlyList<RtcRtpCodec> Codecs { get; init; }

    /// <summary>Gets the supported RTP header extensions.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcapabilities-headerextensions"/>
    [IdlMember("headerExtensions", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcapabilities-headerextensions")]
    public required IReadOnlyList<RtcRtpHeaderExtensionCapability> HeaderExtensions { get; init; }
}

/// <summary>A supported RTP header extension (https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensioncapability).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensioncapability"/>
[IdlInterface("RTCRtpHeaderExtensionCapability", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensioncapability")]
public sealed class RtcRtpHeaderExtensionCapability
{
    /// <summary>Gets the URI of the extension.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensioncapability-uri"/>
    [IdlMember("uri", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpheaderextensioncapability-uri")]
    public required string Uri { get; init; }
}

/// <summary>The options of <c>setParameters()</c> (https://w3c.github.io/webrtc-pc/#dom-rtcsetparameteroptions).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsetparameteroptions"/>
[IdlInterface("RTCSetParameterOptions", "https://w3c.github.io/webrtc-pc/#dom-rtcsetparameteroptions")]
public sealed class RtcSetParameterOptions
{
}

/// <summary>A contributing source of the received RTP packets (https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource"/>
[IdlInterface("RTCRtpContributingSource", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource")]
public class RtcRtpContributingSource
{
    /// <summary>Gets the time at which the last frame of the source was delivered.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource-timestamp"/>
    [IdlMember("timestamp", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource-timestamp")]
    public required double Timestamp { get; init; }

    /// <summary>Gets the CSRC or SSRC of the source.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource-source"/>
    [IdlMember("source", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource-source")]
    public required uint Source { get; init; }

    /// <summary>Gets the audio level of the source, between 0 and 1.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource-audiolevel"/>
    [IdlMember("audioLevel", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource-audiolevel")]
    public double? AudioLevel { get; init; }

    /// <summary>Gets the RTP timestamp of the last frame of the source.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource-rtptimestamp"/>
    [IdlMember("rtpTimestamp", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpcontributingsource-rtptimestamp")]
    public required uint RtpTimestamp { get; init; }
}

/// <summary>A synchronization source of the received RTP packets (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsynchronizationsource).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsynchronizationsource"/>
[IdlInterface("RTCRtpSynchronizationSource", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsynchronizationsource")]
public sealed class RtcRtpSynchronizationSource : RtcRtpContributingSource
{
}

/// <summary>The ICE parameters of a transport (https://w3c.github.io/webrtc-pc/#dom-rtciceparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceparameters"/>
[IdlInterface("RTCIceParameters", "https://w3c.github.io/webrtc-pc/#dom-rtciceparameters")]
public sealed class RtcIceParameters
{
    /// <summary>Gets the ICE username fragment.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceparameters-usernamefragment"/>
    [IdlMember("usernameFragment", "https://w3c.github.io/webrtc-pc/#dom-rtciceparameters-usernamefragment")]
    public string? UsernameFragment { get; init; }

    /// <summary>Gets the ICE password.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceparameters-password"/>
    [IdlMember("password", "https://w3c.github.io/webrtc-pc/#dom-rtciceparameters-password")]
    public string? Password { get; init; }
}

/// <summary>The options of <c>createDataChannel()</c> (https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit"/>
[IdlInterface("RTCDataChannelInit", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit")]
public sealed class RtcDataChannelInit
{
    /// <summary>Gets whether the messages are delivered in order.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-ordered"/>
    [IdlMember("ordered", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-ordered")]
    public bool Ordered { get; init; } = true;

    /// <summary>Gets the time during which a message is retransmitted, in milliseconds (unreliable mode).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-maxpacketlifetime"/>
    [IdlMember("maxPacketLifeTime", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-maxpacketlifetime")]
    public ushort? MaxPacketLifeTime { get; init; }

    /// <summary>Gets the maximum number of retransmissions of a message (unreliable mode).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-maxretransmits"/>
    [IdlMember("maxRetransmits", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-maxretransmits")]
    public ushort? MaxRetransmits { get; init; }

    /// <summary>Gets the subprotocol of the channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-protocol"/>
    [IdlMember("protocol", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-protocol")]
    public string Protocol { get; init; } = "";

    /// <summary>Gets whether the channel is negotiated by the application (both peers create it with the same identifier).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-negotiated"/>
    [IdlMember("negotiated", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-negotiated")]
    public bool Negotiated { get; init; }

    /// <summary>Gets the identifier of a negotiated channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-id"/>
    [IdlMember("id", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelinit-id")]
    public ushort? Id { get; init; }

    /// <summary>Gets the priority of the channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-priority/#dom-rtcdatachannelinit-priority"/>
    [IdlMember("priority", "https://w3c.github.io/webrtc-priority/#dom-rtcdatachannelinit-priority")]
    public RtcPriorityType Priority { get; init; } = RtcPriorityType.Low;
}
