namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The candidates that the ICE agent may use (https://w3c.github.io/webrtc-pc/#dom-rtcicetransportpolicy).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportpolicy"/>
[IdlInterface("RTCIceTransportPolicy", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportpolicy")]
public enum RtcIceTransportPolicy
{
    /// <summary>Only the media relay candidates (TURN).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportpolicy-relay"/>
    [IdlMember("relay", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportpolicy-relay")]
    Relay,

    /// <summary>All the candidates.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportpolicy-all"/>
    [IdlMember("all", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportpolicy-all")]
    All,
}

/// <summary>The media-bundling policy of the ICE candidates gathering (https://w3c.github.io/webrtc-pc/#dom-rtcbundlepolicy).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcbundlepolicy"/>
[IdlInterface("RTCBundlePolicy", "https://w3c.github.io/webrtc-pc/#dom-rtcbundlepolicy")]
public enum RtcBundlePolicy
{
    /// <summary>Gathers the candidates of each media type in use.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcbundlepolicy-balanced"/>
    [IdlMember("balanced", "https://w3c.github.io/webrtc-pc/#dom-rtcbundlepolicy-balanced")]
    Balanced,

    /// <summary>Gathers the candidates of each media description.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcbundlepolicy-max-compat"/>
    [IdlMember("max-compat", "https://w3c.github.io/webrtc-pc/#dom-rtcbundlepolicy-max-compat")]
    MaxCompat,

    /// <summary>Gathers the candidates of one media description only.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcbundlepolicy-max-bundle"/>
    [IdlMember("max-bundle", "https://w3c.github.io/webrtc-pc/#dom-rtcbundlepolicy-max-bundle")]
    MaxBundle,
}

/// <summary>The RTCP multiplexing policy (https://w3c.github.io/webrtc-pc/#dom-rtcrtcpmuxpolicy).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtcpmuxpolicy"/>
[IdlInterface("RTCRtcpMuxPolicy", "https://w3c.github.io/webrtc-pc/#dom-rtcrtcpmuxpolicy")]
public enum RtcRtcpMuxPolicy
{
    /// <summary>The RTP and RTCP packets are multiplexed on one transport.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtcpmuxpolicy-require"/>
    [IdlMember("require", "https://w3c.github.io/webrtc-pc/#dom-rtcrtcpmuxpolicy-require")]
    Require,
}

/// <summary>The state of the offer/answer exchange (https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate"/>
[IdlInterface("RTCSignalingState", "https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate")]
public enum RtcSignalingState
{
    /// <summary>No offer/answer exchange is in progress.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-stable"/>
    [IdlMember("stable", "https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-stable")]
    Stable,

    /// <summary>A local offer was applied.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-have-local-offer"/>
    [IdlMember("have-local-offer", "https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-have-local-offer")]
    HaveLocalOffer,

    /// <summary>A remote offer was applied.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-have-remote-offer"/>
    [IdlMember("have-remote-offer", "https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-have-remote-offer")]
    HaveRemoteOffer,

    /// <summary>A remote offer and a local provisional answer were applied.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-have-local-pranswer"/>
    [IdlMember("have-local-pranswer", "https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-have-local-pranswer")]
    HaveLocalPranswer,

    /// <summary>A local offer and a remote provisional answer were applied.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-have-remote-pranswer"/>
    [IdlMember("have-remote-pranswer", "https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-have-remote-pranswer")]
    HaveRemotePranswer,

    /// <summary>The connection is closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-closed"/>
    [IdlMember("closed", "https://w3c.github.io/webrtc-pc/#dom-rtcsignalingstate-closed")]
    Closed,
}

/// <summary>The state of the ICE candidates gathering of a connection (https://w3c.github.io/webrtc-pc/#dom-rtcicegatheringstate).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicegatheringstate"/>
[IdlInterface("RTCIceGatheringState", "https://w3c.github.io/webrtc-pc/#dom-rtcicegatheringstate")]
public enum RtcIceGatheringState
{
    /// <summary>No transport is gathering.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicegatheringstate-new"/>
    [IdlMember("new", "https://w3c.github.io/webrtc-pc/#dom-rtcicegatheringstate-new")]
    New,

    /// <summary>A transport is gathering.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicegatheringstate-gathering"/>
    [IdlMember("gathering", "https://w3c.github.io/webrtc-pc/#dom-rtcicegatheringstate-gathering")]
    Gathering,

    /// <summary>The transports completed their gathering.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicegatheringstate-complete"/>
    [IdlMember("complete", "https://w3c.github.io/webrtc-pc/#dom-rtcicegatheringstate-complete")]
    Complete,
}

/// <summary>The aggregate state of the transports of a connection (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate"/>
[IdlInterface("RTCPeerConnectionState", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate")]
public enum RtcPeerConnectionState
{
    /// <summary>The connection is closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-closed"/>
    [IdlMember("closed", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-closed")]
    Closed,

    /// <summary>A transport failed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-failed"/>
    [IdlMember("failed", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-failed")]
    Failed,

    /// <summary>A transport is disconnected.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-disconnected"/>
    [IdlMember("disconnected", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-disconnected")]
    Disconnected,

    /// <summary>The transports are new or closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-new"/>
    [IdlMember("new", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-new")]
    New,

    /// <summary>A transport is establishing its connection.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-connecting"/>
    [IdlMember("connecting", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-connecting")]
    Connecting,

    /// <summary>The transports are connected.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-connected"/>
    [IdlMember("connected", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionstate-connected")]
    Connected,
}

/// <summary>The aggregate state of the ICE transports of a connection (https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate"/>
[IdlInterface("RTCIceConnectionState", "https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate")]
public enum RtcIceConnectionState
{
    /// <summary>The connection is closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-closed"/>
    [IdlMember("closed", "https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-closed")]
    Closed,

    /// <summary>A transport failed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-failed"/>
    [IdlMember("failed", "https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-failed")]
    Failed,

    /// <summary>A transport is disconnected.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-disconnected"/>
    [IdlMember("disconnected", "https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-disconnected")]
    Disconnected,

    /// <summary>The transports are new or closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-new"/>
    [IdlMember("new", "https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-new")]
    New,

    /// <summary>A transport is checking its candidate pairs.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-checking"/>
    [IdlMember("checking", "https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-checking")]
    Checking,

    /// <summary>The transports completed their checks.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-completed"/>
    [IdlMember("completed", "https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-completed")]
    Completed,

    /// <summary>The transports found a usable connection.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-connected"/>
    [IdlMember("connected", "https://w3c.github.io/webrtc-pc/#dom-rtciceconnectionstate-connected")]
    Connected,
}

/// <summary>The type of a session description (https://w3c.github.io/webrtc-pc/#dom-rtcsdptype).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsdptype"/>
[IdlInterface("RTCSdpType", "https://w3c.github.io/webrtc-pc/#dom-rtcsdptype")]
public enum RtcSdpType
{
    /// <summary>An offer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsdptype-offer"/>
    [IdlMember("offer", "https://w3c.github.io/webrtc-pc/#dom-rtcsdptype-offer")]
    Offer,

    /// <summary>A provisional answer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsdptype-pranswer"/>
    [IdlMember("pranswer", "https://w3c.github.io/webrtc-pc/#dom-rtcsdptype-pranswer")]
    Pranswer,

    /// <summary>A final answer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsdptype-answer"/>
    [IdlMember("answer", "https://w3c.github.io/webrtc-pc/#dom-rtcsdptype-answer")]
    Answer,

    /// <summary>Cancels the current offer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsdptype-rollback"/>
    [IdlMember("rollback", "https://w3c.github.io/webrtc-pc/#dom-rtcsdptype-rollback")]
    Rollback,
}

/// <summary>The protocol of an ICE candidate (https://w3c.github.io/webrtc-pc/#dom-rtciceprotocol).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceprotocol"/>
[IdlInterface("RTCIceProtocol", "https://w3c.github.io/webrtc-pc/#dom-rtciceprotocol")]
public enum RtcIceProtocol
{
    /// <summary>UDP.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceprotocol-udp"/>
    [IdlMember("udp", "https://w3c.github.io/webrtc-pc/#dom-rtciceprotocol-udp")]
    Udp,

    /// <summary>TCP.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceprotocol-tcp"/>
    [IdlMember("tcp", "https://w3c.github.io/webrtc-pc/#dom-rtciceprotocol-tcp")]
    Tcp,
}

/// <summary>The type of a TCP candidate (https://w3c.github.io/webrtc-pc/#dom-rtcicetcpcandidatetype).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetcpcandidatetype"/>
[IdlInterface("RTCIceTcpCandidateType", "https://w3c.github.io/webrtc-pc/#dom-rtcicetcpcandidatetype")]
public enum RtcIceTcpCandidateType
{
    /// <summary>The transport opens outbound connections.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetcpcandidatetype-active"/>
    [IdlMember("active", "https://w3c.github.io/webrtc-pc/#dom-rtcicetcpcandidatetype-active")]
    Active,

    /// <summary>The transport accepts inbound connections.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetcpcandidatetype-passive"/>
    [IdlMember("passive", "https://w3c.github.io/webrtc-pc/#dom-rtcicetcpcandidatetype-passive")]
    Passive,

    /// <summary>A simultaneous-open candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetcpcandidatetype-so"/>
    [IdlMember("so", "https://w3c.github.io/webrtc-pc/#dom-rtcicetcpcandidatetype-so")]
    So,
}

/// <summary>The type of an ICE candidate (https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype"/>
[IdlInterface("RTCIceCandidateType", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype")]
public enum RtcIceCandidateType
{
    /// <summary>A host candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype-host"/>
    [IdlMember("host", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype-host")]
    Host,

    /// <summary>A server reflexive candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype-srflx"/>
    [IdlMember("srflx", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype-srflx")]
    Srflx,

    /// <summary>A peer reflexive candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype-prflx"/>
    [IdlMember("prflx", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype-prflx")]
    Prflx,

    /// <summary>A relay candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype-relay"/>
    [IdlMember("relay", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatetype-relay")]
    Relay,
}

/// <summary>The protocol between a client and a TURN server (https://w3c.github.io/webrtc-pc/#dom-rtciceservertransportprotocol).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceservertransportprotocol"/>
[IdlInterface("RTCIceServerTransportProtocol", "https://w3c.github.io/webrtc-pc/#dom-rtciceservertransportprotocol")]
public enum RtcIceServerTransportProtocol
{
    /// <summary>UDP.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceservertransportprotocol-udp"/>
    [IdlMember("udp", "https://w3c.github.io/webrtc-pc/#dom-rtciceservertransportprotocol-udp")]
    Udp,

    /// <summary>TCP.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceservertransportprotocol-tcp"/>
    [IdlMember("tcp", "https://w3c.github.io/webrtc-pc/#dom-rtciceservertransportprotocol-tcp")]
    Tcp,

    /// <summary>TLS over TCP.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtciceservertransportprotocol-tls"/>
    [IdlMember("tls", "https://w3c.github.io/webrtc-pc/#dom-rtciceservertransportprotocol-tls")]
    Tls,
}

/// <summary>The component of an ICE candidate (https://w3c.github.io/webrtc-pc/#dom-rtcicecomponent).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecomponent"/>
[IdlInterface("RTCIceComponent", "https://w3c.github.io/webrtc-pc/#dom-rtcicecomponent")]
public enum RtcIceComponent
{
    /// <summary>The RTP component (1).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecomponent-rtp"/>
    [IdlMember("rtp", "https://w3c.github.io/webrtc-pc/#dom-rtcicecomponent-rtp")]
    Rtp,

    /// <summary>The RTCP component (2).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecomponent-rtcp"/>
    [IdlMember("rtcp", "https://w3c.github.io/webrtc-pc/#dom-rtcicecomponent-rtcp")]
    Rtcp,
}

/// <summary>The direction of a transceiver (https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection"/>
[IdlInterface("RTCRtpTransceiverDirection", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection")]
public enum RtcRtpTransceiverDirection
{
    /// <summary>Sends and receives.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-sendrecv"/>
    [IdlMember("sendrecv", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-sendrecv")]
    SendRecv,

    /// <summary>Sends only.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-sendonly"/>
    [IdlMember("sendonly", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-sendonly")]
    SendOnly,

    /// <summary>Receives only.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-recvonly"/>
    [IdlMember("recvonly", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-recvonly")]
    RecvOnly,

    /// <summary>Neither sends nor receives.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-inactive"/>
    [IdlMember("inactive", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-inactive")]
    Inactive,

    /// <summary>The transceiver is stopped.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-stopped"/>
    [IdlMember("stopped", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiverdirection-stopped")]
    Stopped,
}

/// <summary>The state of a DTLS transport (https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate"/>
[IdlInterface("RTCDtlsTransportState", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate")]
public enum RtcDtlsTransportState
{
    /// <summary>DTLS has not started negotiating.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-new"/>
    [IdlMember("new", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-new")]
    New,

    /// <summary>DTLS is negotiating a connection.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-connecting"/>
    [IdlMember("connecting", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-connecting")]
    Connecting,

    /// <summary>DTLS negotiated a connection and verified the fingerprint.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-connected"/>
    [IdlMember("connected", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-connected")]
    Connected,

    /// <summary>The transport is closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-closed"/>
    [IdlMember("closed", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-closed")]
    Closed,

    /// <summary>The transport failed (e.g. the fingerprint does not match).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-failed"/>
    [IdlMember("failed", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransportstate-failed")]
    Failed,
}

/// <summary>The state of the candidates gathering of an ICE transport (https://w3c.github.io/webrtc-pc/#dom-rtcicegathererstate).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicegathererstate"/>
[IdlInterface("RTCIceGathererState", "https://w3c.github.io/webrtc-pc/#dom-rtcicegathererstate")]
public enum RtcIceGathererState
{
    /// <summary>The gathering has not started.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicegathererstate-new"/>
    [IdlMember("new", "https://w3c.github.io/webrtc-pc/#dom-rtcicegathererstate-new")]
    New,

    /// <summary>The transport is gathering candidates.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicegathererstate-gathering"/>
    [IdlMember("gathering", "https://w3c.github.io/webrtc-pc/#dom-rtcicegathererstate-gathering")]
    Gathering,

    /// <summary>The gathering is complete.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicegathererstate-complete"/>
    [IdlMember("complete", "https://w3c.github.io/webrtc-pc/#dom-rtcicegathererstate-complete")]
    Complete,
}

/// <summary>The state of an ICE transport (https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate"/>
[IdlInterface("RTCIceTransportState", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate")]
public enum RtcIceTransportState
{
    /// <summary>The transport is closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-closed"/>
    [IdlMember("closed", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-closed")]
    Closed,

    /// <summary>The transport failed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-failed"/>
    [IdlMember("failed", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-failed")]
    Failed,

    /// <summary>The transport lost its connection.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-disconnected"/>
    [IdlMember("disconnected", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-disconnected")]
    Disconnected,

    /// <summary>The transport is gathering or waiting for the remote candidates.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-new"/>
    [IdlMember("new", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-new")]
    New,

    /// <summary>The transport is checking the candidate pairs.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-checking"/>
    [IdlMember("checking", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-checking")]
    Checking,

    /// <summary>The transport completed its checks.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-completed"/>
    [IdlMember("completed", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-completed")]
    Completed,

    /// <summary>The transport found a usable connection.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-connected"/>
    [IdlMember("connected", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransportstate-connected")]
    Connected,
}

/// <summary>The role of an ICE agent (https://w3c.github.io/webrtc-pc/#dom-rtcicerole).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicerole"/>
[IdlInterface("RTCIceRole", "https://w3c.github.io/webrtc-pc/#dom-rtcicerole")]
public enum RtcIceRole
{
    /// <summary>The role is not determined yet.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicerole-unknown"/>
    [IdlMember("unknown", "https://w3c.github.io/webrtc-pc/#dom-rtcicerole-unknown")]
    Unknown,

    /// <summary>The controlling agent (the offerer).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicerole-controlling"/>
    [IdlMember("controlling", "https://w3c.github.io/webrtc-pc/#dom-rtcicerole-controlling")]
    Controlling,

    /// <summary>The controlled agent (the answerer).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicerole-controlled"/>
    [IdlMember("controlled", "https://w3c.github.io/webrtc-pc/#dom-rtcicerole-controlled")]
    Controlled,
}

/// <summary>The state of an SCTP transport (https://w3c.github.io/webrtc-pc/#dom-rtcsctptransportstate).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransportstate"/>
[IdlInterface("RTCSctpTransportState", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransportstate")]
public enum RtcSctpTransportState
{
    /// <summary>The SCTP association is being established.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransportstate-connecting"/>
    [IdlMember("connecting", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransportstate-connecting")]
    Connecting,

    /// <summary>The SCTP association is established.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransportstate-connected"/>
    [IdlMember("connected", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransportstate-connected")]
    Connected,

    /// <summary>The SCTP association is closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransportstate-closed"/>
    [IdlMember("closed", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransportstate-closed")]
    Closed,
}

/// <summary>The state of a data channel (https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate"/>
[IdlInterface("RTCDataChannelState", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate")]
public enum RtcDataChannelState
{
    /// <summary>The channel is being established.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate-connecting"/>
    [IdlMember("connecting", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate-connecting")]
    Connecting,

    /// <summary>The channel is open: the messages can be sent.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate-open"/>
    [IdlMember("open", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate-open")]
    Open,

    /// <summary>The channel is closing.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate-closing"/>
    [IdlMember("closing", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate-closing")]
    Closing,

    /// <summary>The channel is closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate-closed"/>
    [IdlMember("closed", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelstate-closed")]
    Closed,
}

/// <summary>The priority of an encoding or of a data channel (https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype).</summary>
/// <seealso href="https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype"/>
[IdlInterface("RTCPriorityType", "https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype")]
public enum RtcPriorityType
{
    /// <summary>The priority is below normal.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype-very-low"/>
    [IdlMember("very-low", "https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype-very-low")]
    VeryLow,

    /// <summary>The priority is normal.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype-low"/>
    [IdlMember("low", "https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype-low")]
    Low,

    /// <summary>The priority is high.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype-medium"/>
    [IdlMember("medium", "https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype-medium")]
    Medium,

    /// <summary>The priority is extra high.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype-high"/>
    [IdlMember("high", "https://w3c.github.io/webrtc-priority/#dom-rtcprioritytype-high")]
    High,
}

/// <summary>The kind of error of an <see cref="RtcError"/> (https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype"/>
[IdlInterface("RTCErrorDetailType", "https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype")]
public enum RtcErrorDetailType
{
    /// <summary>The data channel failed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-data-channel-failure"/>
    [IdlMember("data-channel-failure", "https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-data-channel-failure")]
    DataChannelFailure,

    /// <summary>The DTLS negotiation failed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-dtls-failure"/>
    [IdlMember("dtls-failure", "https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-dtls-failure")]
    DtlsFailure,

    /// <summary>The certificate of the remote peer does not match its fingerprint.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-fingerprint-failure"/>
    [IdlMember("fingerprint-failure", "https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-fingerprint-failure")]
    FingerprintFailure,

    /// <summary>The SCTP negotiation failed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-sctp-failure"/>
    [IdlMember("sctp-failure", "https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-sctp-failure")]
    SctpFailure,

    /// <summary>The session description is not valid.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-sdp-syntax-error"/>
    [IdlMember("sdp-syntax-error", "https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-sdp-syntax-error")]
    SdpSyntaxError,

    /// <summary>The hardware encoder does not support the parameters.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-hardware-encoder-not-available"/>
    [IdlMember("hardware-encoder-not-available", "https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-hardware-encoder-not-available")]
    HardwareEncoderNotAvailable,

    /// <summary>The hardware encoder does not support the parameters.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-hardware-encoder-error"/>
    [IdlMember("hardware-encoder-error", "https://w3c.github.io/webrtc-pc/#dom-rtcerrordetailtype-hardware-encoder-error")]
    HardwareEncoderError,
}
