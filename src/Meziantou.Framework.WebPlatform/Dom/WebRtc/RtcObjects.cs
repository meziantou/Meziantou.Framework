using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>A session description (https://w3c.github.io/webrtc-pc/#rtcsessiondescription-class): its type and its SDP.</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescription"/>
[IdlInterface("RTCSessionDescription", "https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescription")]
public sealed class RtcSessionDescription
{
    /// <summary>Creates a session description.</summary>
    /// <param name="descriptionInitDict">The type and the SDP of the description.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-sessiondescription"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-sessiondescription")]
    public RtcSessionDescription(RtcSessionDescriptionInit descriptionInitDict)
    {
        ArgumentNullException.ThrowIfNull(descriptionInitDict);
        Type = descriptionInitDict.Type;
        Sdp = descriptionInitDict.Sdp;
    }

    internal RtcSessionDescription(RtcSdpType type, string sdp)
    {
        Type = type;
        Sdp = sdp;
    }

    /// <summary>Gets the type of the description.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescription-type"/>
    [IdlMember("type", "https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescription-type")]
    public RtcSdpType Type { get; }

    /// <summary>Gets the SDP of the description.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescription-sdp"/>
    [IdlMember("sdp", "https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescription-sdp")]
    public string Sdp { get; }
}

/// <summary>
/// A certificate used to authenticate the DTLS connections of an <see cref="RtcPeerConnection"/>
/// (https://w3c.github.io/webrtc-pc/#dom-rtccertificate). The connections of the library are emulated in the process: the
/// certificate is a random identifier whose fingerprint (SHA-256) is the one of the SDP.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtccertificate"/>
[IdlInterface("RTCCertificate", "https://w3c.github.io/webrtc-pc/#dom-rtccertificate")]
public sealed class RtcCertificate : Scripting.IStructuredSerializable
{
    // The default validity of a generated certificate (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-generatecertificate): 30 days
    internal const ulong DefaultExpiration = 30UL * 24 * 60 * 60 * 1000;

    private readonly byte[] _der;

    internal RtcCertificate(ulong expires)
    {
        _der = RandomNumberGenerator.GetBytes(64);
        Expires = expires;
        Fingerprint = string.Join(':', SHA256.HashData(_der).Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>Gets the expiration date of the certificate, in milliseconds since the epoch.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtccertificate-expires"/>
    [IdlMember("expires", "https://w3c.github.io/webrtc-pc/#dom-rtccertificate-expires")]
    public ulong Expires { get; }

    /// <summary>The SHA-256 fingerprint of the certificate: lowercase hexadecimal bytes separated by colons.</summary>
    internal string Fingerprint { get; }

    /// <summary>The DER encoding of the certificate (the bytes the fingerprint is computed from).</summary>
    internal ReadOnlyMemory<byte> Der => _der;

    /// <summary>Returns the fingerprints of the certificate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtccertificate-getfingerprints"/>
    [IdlMember("getFingerprints", "https://w3c.github.io/webrtc-pc/#dom-rtccertificate-getfingerprints")]
    public IReadOnlyList<RtcDtlsFingerprint> GetFingerprints() => [new RtcDtlsFingerprint { Algorithm = "sha-256", Value = Fingerprint }];

    // https://w3c.github.io/webrtc-pc/#dfn-rtccertificate-serialization-steps: the object is immutable, and its interface is
    // not exposed in the workers
    object Scripting.IStructuredSerializable.CloneForStructuredSerialization() => this;
}

/// <summary>The initialization dictionary of an <see cref="RtcError"/> (https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit"/>
[IdlInterface("RTCErrorInit", "https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit")]
public sealed class RtcErrorInit
{
    /// <summary>Gets the kind of error.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-errordetail"/>
    [IdlMember("errorDetail", "https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-errordetail")]
    public required RtcErrorDetailType ErrorDetail { get; init; }

    /// <summary>Gets the number of the invalid line of the SDP.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-sdplinenumber"/>
    [IdlMember("sdpLineNumber", "https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-sdplinenumber")]
    public int? SdpLineNumber { get; init; }

    /// <summary>Gets the SCTP cause code.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-sctpcausecode"/>
    [IdlMember("sctpCauseCode", "https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-sctpcausecode")]
    public int? SctpCauseCode { get; init; }

    /// <summary>Gets the DTLS alert received.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-receivedalert"/>
    [IdlMember("receivedAlert", "https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-receivedalert")]
    public uint? ReceivedAlert { get; init; }

    /// <summary>Gets the DTLS alert sent.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-sentalert"/>
    [IdlMember("sentAlert", "https://w3c.github.io/webrtc-pc/#dom-rtcerrorinit-sentalert")]
    public uint? SentAlert { get; init; }
}

/// <summary>An error of WebRTC (https://w3c.github.io/webrtc-pc/#rtcerror-interface): an <c>OperationError</c> <see cref="DomException"/> with the details of the error.</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerror"/>
[IdlInterface("RTCError", "https://w3c.github.io/webrtc-pc/#dom-rtcerror")]
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "The constructor of the IDL takes the details of the error")]
public sealed class RtcError : DomException
{
    /// <summary>Creates an error.</summary>
    /// <param name="init">The details of the error.</param>
    /// <param name="message">The message of the error.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerror-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-rtcerror-constructor")]
    public RtcError(RtcErrorInit init, string message = "")
        : base(message ?? "", "OperationError")
    {
        ArgumentNullException.ThrowIfNull(init);
        ErrorDetail = init.ErrorDetail;
        SdpLineNumber = init.SdpLineNumber;
        SctpCauseCode = init.SctpCauseCode;
        ReceivedAlert = init.ReceivedAlert;
        SentAlert = init.SentAlert;
    }

    /// <summary>Gets the kind of error.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerror-errordetail"/>
    [IdlMember("errorDetail", "https://w3c.github.io/webrtc-pc/#dom-rtcerror-errordetail")]
    public RtcErrorDetailType ErrorDetail { get; }

    /// <summary>Gets the number of the invalid line of the SDP of an <c>sdp-syntax-error</c>.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerror-sdplinenumber"/>
    [IdlMember("sdpLineNumber", "https://w3c.github.io/webrtc-pc/#dom-rtcerror-sdplinenumber")]
    public int? SdpLineNumber { get; }

    /// <summary>Gets the SCTP cause code of an <c>sctp-failure</c>.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerror-sctpcausecode"/>
    [IdlMember("sctpCauseCode", "https://w3c.github.io/webrtc-pc/#dom-rtcerror-sctpcausecode")]
    public int? SctpCauseCode { get; }

    /// <summary>Gets the DTLS alert received of a <c>dtls-failure</c>.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerror-receivedalert"/>
    [IdlMember("receivedAlert", "https://w3c.github.io/webrtc-pc/#dom-rtcerror-receivedalert")]
    public uint? ReceivedAlert { get; }

    /// <summary>Gets the DTLS alert sent of a <c>dtls-failure</c>.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerror-sentalert"/>
    [IdlMember("sentAlert", "https://w3c.github.io/webrtc-pc/#dom-rtcerror-sentalert")]
    public uint? SentAlert { get; }
}

/// <summary>The initialization dictionary of an <see cref="RtcErrorEvent"/> (https://w3c.github.io/webrtc-pc/#dom-rtcerroreventinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerroreventinit"/>
[IdlInterface("RTCErrorEventInit", "https://w3c.github.io/webrtc-pc/#dom-rtcerroreventinit")]
public sealed class RtcErrorEventInit : EventInit
{
    /// <summary>Gets the error.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerroreventinit-error"/>
    [IdlMember("error", "https://w3c.github.io/webrtc-pc/#dom-rtcerroreventinit-error")]
    public required RtcError Error { get; init; }
}

/// <summary>The <c>error</c> event of a data channel or a DTLS transport (https://w3c.github.io/webrtc-pc/#rtcerrorevent-interface).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrorevent"/>
[IdlInterface("RTCErrorEvent", "https://w3c.github.io/webrtc-pc/#dom-rtcerrorevent")]
public sealed class RtcErrorEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <param name="type">The type of the event.</param>
    /// <param name="eventInitDict">The initialization dictionary, with the error.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrorevent-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-rtcerrorevent-constructor")]
    public RtcErrorEvent(string type, RtcErrorEventInit eventInitDict)
        : base(type, eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(eventInitDict);
        Error = eventInitDict.Error;
    }

    /// <summary>Gets the error.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcerrorevent-error"/>
    [IdlMember("error", "https://w3c.github.io/webrtc-pc/#dom-rtcerrorevent-error")]
    public RtcError Error { get; }
}

/// <summary>The initialization dictionary of an <see cref="RtcPeerConnectionIceEvent"/> (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceeventinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceeventinit"/>
[IdlInterface("RTCPeerConnectionIceEventInit", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceeventinit")]
public sealed class RtcPeerConnectionIceEventInit : EventInit
{
    /// <summary>Gets the candidate, or null for the end of the gathering.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceeventinit-candidate"/>
    [IdlMember("candidate", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceeventinit-candidate")]
    public RtcIceCandidate? Candidate { get; init; }

    /// <summary>Gets the URL of the server the candidate was obtained from.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceeventinit-url"/>
    [IdlMember("url", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceeventinit-url")]
    public string? Url { get; init; }
}

/// <summary>The <c>icecandidate</c> event of an <see cref="RtcPeerConnection"/> (https://w3c.github.io/webrtc-pc/#rtcpeerconnectioniceevent).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent"/>
[IdlInterface("RTCPeerConnectionIceEvent", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent")]
public sealed class RtcPeerConnectionIceEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <param name="type">The type of the event.</param>
    /// <param name="eventInitDict">The initialization dictionary.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent-constructor")]
    public RtcPeerConnectionIceEvent(string type, RtcPeerConnectionIceEventInit? eventInitDict = null)
        : base(type, eventInitDict)
    {
        Candidate = eventInitDict?.Candidate;
        Url = eventInitDict?.Url;
    }

    /// <summary>Gets the candidate, or null for the end of the gathering.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent-candidate"/>
    [IdlMember("candidate", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent-candidate")]
    public RtcIceCandidate? Candidate { get; }

    /// <summary>Gets the URL of the server the candidate was obtained from.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent-url"/>
    [IdlMember("url", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent-url")]
    public string? Url { get; }
}

/// <summary>The initialization dictionary of an <see cref="RtcPeerConnectionIceErrorEvent"/> (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit"/>
[IdlInterface("RTCPeerConnectionIceErrorEventInit", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit")]
public sealed class RtcPeerConnectionIceErrorEventInit : EventInit
{
    /// <summary>Gets the local address used to communicate with the server.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-address"/>
    [IdlMember("address", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-address")]
    public string? Address { get; init; }

    /// <summary>Gets the local port used to communicate with the server.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-port"/>
    [IdlMember("port", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-port")]
    public ushort? Port { get; init; }

    /// <summary>Gets the URL of the server.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-url"/>
    [IdlMember("url", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-url")]
    public string? Url { get; init; }

    /// <summary>Gets the STUN error code.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-errorcode"/>
    [IdlMember("errorCode", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-errorcode")]
    public required ushort ErrorCode { get; init; }

    /// <summary>Gets the STUN reason text.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-errortext"/>
    [IdlMember("errorText", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerroreventinit-errortext")]
    public string? ErrorText { get; init; }
}

/// <summary>The <c>icecandidateerror</c> event of an <see cref="RtcPeerConnection"/> (https://w3c.github.io/webrtc-pc/#rtcpeerconnectioniceerrorevent).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent"/>
[IdlInterface("RTCPeerConnectionIceErrorEvent", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent")]
public sealed class RtcPeerConnectionIceErrorEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <param name="type">The type of the event.</param>
    /// <param name="eventInitDict">The initialization dictionary, with the error code.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-constructor")]
    public RtcPeerConnectionIceErrorEvent(string type, RtcPeerConnectionIceErrorEventInit eventInitDict)
        : base(type, eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(eventInitDict);
        Address = eventInitDict.Address;
        Port = eventInitDict.Port;
        Url = eventInitDict.Url ?? "";
        ErrorCode = eventInitDict.ErrorCode;
        ErrorText = eventInitDict.ErrorText ?? "";
    }

    /// <summary>Gets the local address used to communicate with the server.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-address"/>
    [IdlMember("address", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-address")]
    public string? Address { get; }

    /// <summary>Gets the local port used to communicate with the server.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-port"/>
    [IdlMember("port", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-port")]
    public ushort? Port { get; }

    /// <summary>Gets the URL of the server.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-url"/>
    [IdlMember("url", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-url")]
    public string Url { get; }

    /// <summary>Gets the STUN error code.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-errorcode"/>
    [IdlMember("errorCode", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-errorcode")]
    public ushort ErrorCode { get; }

    /// <summary>Gets the STUN reason text.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-errortext"/>
    [IdlMember("errorText", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceerrorevent-errortext")]
    public string ErrorText { get; }
}

/// <summary>The initialization dictionary of an <see cref="RtcTrackEvent"/> (https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit"/>
[IdlInterface("RTCTrackEventInit", "https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit")]
public sealed class RtcTrackEventInit : EventInit
{
    /// <summary>Gets the receiver of the track.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit-receiver"/>
    [IdlMember("receiver", "https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit-receiver")]
    public required RtcRtpReceiver Receiver { get; init; }

    /// <summary>Gets the track.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit-track"/>
    [IdlMember("track", "https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit-track")]
    public required MediaStreamTrack Track { get; init; }

    /// <summary>Gets the streams of the track.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit-streams"/>
    [IdlMember("streams", "https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit-streams")]
    public IReadOnlyList<MediaStream> Streams { get; init; } = [];

    /// <summary>Gets the transceiver of the receiver.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit-transceiver"/>
    [IdlMember("transceiver", "https://w3c.github.io/webrtc-pc/#dom-rtctrackeventinit-transceiver")]
    public required RtcRtpTransceiver Transceiver { get; init; }
}

/// <summary>The <c>track</c> event of an <see cref="RtcPeerConnection"/>: a remote track was negotiated (https://w3c.github.io/webrtc-pc/#rtctrackevent).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackevent"/>
[IdlInterface("RTCTrackEvent", "https://w3c.github.io/webrtc-pc/#dom-rtctrackevent")]
public sealed class RtcTrackEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <param name="type">The type of the event.</param>
    /// <param name="eventInitDict">The initialization dictionary.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-constructor")]
    public RtcTrackEvent(string type, RtcTrackEventInit eventInitDict)
        : base(type, eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(eventInitDict);
        Receiver = eventInitDict.Receiver;
        Track = eventInitDict.Track;
        Streams = [.. eventInitDict.Streams];
        Transceiver = eventInitDict.Transceiver;
    }

    /// <summary>Gets the receiver of the track.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-receiver"/>
    [IdlMember("receiver", "https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-receiver")]
    public RtcRtpReceiver Receiver { get; }

    /// <summary>Gets the track.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-track"/>
    [IdlMember("track", "https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-track")]
    public MediaStreamTrack Track { get; }

    /// <summary>Gets the streams of the track.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-streams"/>
    [IdlMember("streams", "https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-streams")]
    public IReadOnlyList<MediaStream> Streams { get; }

    /// <summary>Gets the transceiver of the receiver.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-transceiver"/>
    [IdlMember("transceiver", "https://w3c.github.io/webrtc-pc/#dom-rtctrackevent-transceiver")]
    public RtcRtpTransceiver Transceiver { get; }
}

/// <summary>The initialization dictionary of an <see cref="RtcDataChannelEvent"/> (https://w3c.github.io/webrtc-pc/#dom-rtcdatachanneleventinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachanneleventinit"/>
[IdlInterface("RTCDataChannelEventInit", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachanneleventinit")]
public sealed class RtcDataChannelEventInit : EventInit
{
    /// <summary>Gets the data channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachanneleventinit-channel"/>
    [IdlMember("channel", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachanneleventinit-channel")]
    public required RtcDataChannel Channel { get; init; }
}

/// <summary>The <c>datachannel</c> event of an <see cref="RtcPeerConnection"/>: the remote peer opened a data channel (https://w3c.github.io/webrtc-pc/#rtcdatachannelevent).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelevent"/>
[IdlInterface("RTCDataChannelEvent", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelevent")]
public sealed class RtcDataChannelEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <param name="type">The type of the event.</param>
    /// <param name="eventInitDict">The initialization dictionary, with the channel.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelevent-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelevent-constructor")]
    public RtcDataChannelEvent(string type, RtcDataChannelEventInit eventInitDict)
        : base(type, eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(eventInitDict);
        Channel = eventInitDict.Channel;
    }

    /// <summary>Gets the data channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelevent-channel"/>
    [IdlMember("channel", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannelevent-channel")]
    public RtcDataChannel Channel { get; }
}

/// <summary>The callback of the legacy methods of <see cref="RtcPeerConnection"/> that receives an error (https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionerrorcallback).</summary>
/// <param name="error">The error.</param>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionerrorcallback"/>
[IdlInterface("RTCPeerConnectionErrorCallback", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectionerrorcallback")]
public delegate void RtcPeerConnectionErrorCallback(DomException error);

/// <summary>The callback of the legacy methods of <see cref="RtcPeerConnection"/> that receives a description (https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioncallback).</summary>
/// <param name="description">The created offer or answer.</param>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioncallback"/>
[IdlInterface("RTCSessionDescriptionCallback", "https://w3c.github.io/webrtc-pc/#dom-rtcsessiondescriptioncallback")]
public delegate void RtcSessionDescriptionCallback(RtcSessionDescriptionInit description);
