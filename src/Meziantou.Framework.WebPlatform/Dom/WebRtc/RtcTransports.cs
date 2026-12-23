namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The DTLS transport of the RTP and SCTP packets of a connection (https://w3c.github.io/webrtc-pc/#rtcdtlstransport-interface).
/// The connections of the library are emulated in the process: the transport is connected when its ICE transport is, and
/// when the certificate of the remote peer matches the fingerprint of the remote description.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport"/>
[IdlInterface("RTCDtlsTransport", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport")]
public sealed class RtcDtlsTransport : EventTarget
{
    private readonly GlobalScope? _global;

    internal RtcDtlsTransport(RtcPeerConnection connection, string mid)
    {
        _global = connection.Global;
        Connection = connection;
        Mid = mid;
        IceTransport = new RtcIceTransport(this);
        Link = new RtcTransportLink(this);
    }

    internal override GlobalScope? RelevantGlobal => _global;

    internal RtcPeerConnection Connection { get; }

    /// <summary>The mid of the media description that defines the transport (the first mid of a BUNDLE group).</summary>
    internal string Mid { get; }

    /// <summary>The link of the transport on the emulated network.</summary>
    internal RtcTransportLink Link { get; }

    /// <summary>The certificate of the remote peer, once connected.</summary>
    internal RtcCertificate? RemoteCertificate { get; set; }

    /// <summary>Whether the local peer is the DTLS client (<c>a=setup:active</c>).</summary>
    internal bool? IsClient { get; set; }

    /// <summary>Gets the ICE transport of the DTLS transport.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-icetransport"/>
    [IdlMember("iceTransport", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-icetransport")]
    public RtcIceTransport IceTransport { get; }

    /// <summary>Gets the state of the transport.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-state"/>
    [IdlMember("state", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-state")]
    public RtcDtlsTransportState State { get; private set; }

    /// <summary>Gets or sets the handler of the <c>statechange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-onstatechange"/>
    [IdlMember("onstatechange", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-onstatechange")]
    public Action<Event>? OnStateChange
    {
        get => GetEventHandler("statechange");
        set => SetEventHandler("statechange", value);
    }

    /// <summary>Gets or sets the handler of the <c>error</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-onerror"/>
    [IdlMember("onerror", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-onerror")]
    public Action<Event>? OnError
    {
        get => GetEventHandler("error");
        set => SetEventHandler("error", value);
    }

    /// <summary>Returns the certificate chain of the remote peer (DER), once connected.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-getremotecertificates"/>
    [IdlMember("getRemoteCertificates", "https://w3c.github.io/webrtc-pc/#dom-rtcdtlstransport-getremotecertificates")]
    public IReadOnlyList<byte[]> GetRemoteCertificates() => RemoteCertificate is { } certificate ? [certificate.Der.ToArray()] : [];

    /// <summary>Changes the state, and fires <c>statechange</c> unless <paramref name="fireEvent"/> is false.</summary>
    internal void SetState(RtcDtlsTransportState state, bool fireEvent = true)
    {
        if (State == state)
            return;

        State = state;
        if (fireEvent)
        {
            FireEvent(new Event("statechange"));
        }
    }

    internal void FireError(RtcErrorDetailType detail, string message)
    {
        FireEvent(new RtcErrorEvent("error", new RtcErrorEventInit { Error = new RtcError(new RtcErrorInit { ErrorDetail = detail }, message) }));
    }
}

/// <summary>
/// The ICE transport of a DTLS transport (https://w3c.github.io/webrtc-pc/#rtcicetransport-interface): its candidates and
/// its connectivity state. The candidates of the library are host candidates of the loopback interface, and the checks are
/// emulated: two transports of the process are connected when one knows a candidate of the other.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport"/>
[IdlInterface("RTCIceTransport", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport")]
public sealed class RtcIceTransport : EventTarget
{
    private readonly RtcDtlsTransport _dtlsTransport;

    internal RtcIceTransport(RtcDtlsTransport dtlsTransport)
    {
        _dtlsTransport = dtlsTransport;
    }

    internal override GlobalScope? RelevantGlobal => _dtlsTransport.Connection.Global;

    internal RtcDtlsTransport DtlsTransport => _dtlsTransport;

    /// <summary>The local candidates of the current generation.</summary>
    internal List<RtcIceCandidate> LocalCandidates { get; } = [];

    private readonly List<RtcIceCandidate> _remoteCandidates = [];
    private readonly HashSet<string> _remoteCandidateTexts = new(StringComparer.Ordinal);
    private readonly HashSet<(string? Address, ushort? Port)> _remoteEndpoints = [];

    /// <summary>The remote candidates (the ones of the remote description and the added ones).</summary>
    internal IReadOnlyList<RtcIceCandidate> RemoteCandidates => _remoteCandidates;

    /// <summary>Adds a remote candidate, unless the transport already has it.</summary>
    internal void AddRemoteCandidate(RtcLocalIceCandidateInit init)
    {
        if (!_remoteCandidateTexts.Add(init.Candidate))
            return;

        var candidate = new RtcIceCandidate(init);
        _remoteCandidates.Add(candidate);
        _remoteEndpoints.Add((candidate.Address, candidate.Port));
    }

    /// <summary>Whether a local candidate of the remote peer was signaled to this transport.</summary>
    internal bool KnowsRemoteCandidate(RtcIceCandidate candidate) => _remoteEndpoints.Contains((candidate.Address, candidate.Port));

    /// <summary>The remote candidates discovered by the ICE checks, before they are signaled.</summary>
    internal List<RtcIceCandidate> PeerReflexiveCandidates { get; } = [];

    /// <summary>The credentials of the gathered candidates.</summary>
    internal string? LocalUsernameFragment { get; set; }

    internal string? LocalPassword { get; set; }

    internal string? RemoteUsernameFragment { get; set; }

    internal string? RemotePassword { get; set; }

    /// <summary>The ICE transport of the remote peer this transport is connected to.</summary>
    internal RtcIceTransport? Peer { get; set; }

    internal RtcIceCandidatePair? SelectedPair { get; set; }

    /// <summary>Gets the role of the agent.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-role"/>
    [IdlMember("role", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-role")]
    public RtcIceRole Role { get; internal set; }

    /// <summary>Gets the component of the transport (always RTP: RTCP is multiplexed).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-component"/>
    [IdlMember("component", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-component")]
    public RtcIceComponent Component => RtcIceComponent.Rtp;

    /// <summary>Gets the state of the transport.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-state"/>
    [IdlMember("state", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-state")]
    public RtcIceTransportState State { get; private set; } = RtcIceTransportState.New;

    /// <summary>Gets the state of the gathering of the transport.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-gatheringstate"/>
    [IdlMember("gatheringState", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-gatheringstate")]
    public RtcIceGathererState GatheringState { get; private set; }

    /// <summary>Gets or sets the handler of the <c>statechange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-onstatechange"/>
    [IdlMember("onstatechange", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-onstatechange")]
    public Action<Event>? OnStateChange
    {
        get => GetEventHandler("statechange");
        set => SetEventHandler("statechange", value);
    }

    /// <summary>Gets or sets the handler of the <c>gatheringstatechange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-ongatheringstatechange"/>
    [IdlMember("ongatheringstatechange", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-ongatheringstatechange")]
    public Action<Event>? OnGatheringStateChange
    {
        get => GetEventHandler("gatheringstatechange");
        set => SetEventHandler("gatheringstatechange", value);
    }

    /// <summary>Gets or sets the handler of the <c>selectedcandidatepairchange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-onselectedcandidatepairchange"/>
    [IdlMember("onselectedcandidatepairchange", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-onselectedcandidatepairchange")]
    public Action<Event>? OnSelectedCandidatePairChange
    {
        get => GetEventHandler("selectedcandidatepairchange");
        set => SetEventHandler("selectedcandidatepairchange", value);
    }

    /// <summary>Returns the local candidates.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getlocalcandidates"/>
    [IdlMember("getLocalCandidates", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getlocalcandidates")]
    public IReadOnlyList<RtcIceCandidate> GetLocalCandidates() => [.. LocalCandidates];

    /// <summary>Returns the remote candidates.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getremotecandidates"/>
    [IdlMember("getRemoteCandidates", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getremotecandidates")]
    public IReadOnlyList<RtcIceCandidate> GetRemoteCandidates() => [.. RemoteCandidates];

    /// <summary>Returns the selected candidate pair, or null.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getselectedcandidatepair"/>
    [IdlMember("getSelectedCandidatePair", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getselectedcandidatepair")]
    public RtcIceCandidatePair? GetSelectedCandidatePair() => SelectedPair;

    /// <summary>Returns the local ICE parameters, or null before the gathering.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getlocalparameters"/>
    [IdlMember("getLocalParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getlocalparameters")]
    public RtcIceParameters? GetLocalParameters() => LocalUsernameFragment is null ? null : new RtcIceParameters { UsernameFragment = LocalUsernameFragment, Password = LocalPassword };

    /// <summary>Returns the remote ICE parameters, or null before the remote description.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getremoteparameters"/>
    [IdlMember("getRemoteParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcicetransport-getremoteparameters")]
    public RtcIceParameters? GetRemoteParameters() => RemoteUsernameFragment is null ? null : new RtcIceParameters { UsernameFragment = RemoteUsernameFragment, Password = RemotePassword };

    internal void SetState(RtcIceTransportState state, bool fireEvent = true)
    {
        if (State == state)
            return;

        State = state;
        if (fireEvent)
        {
            _dtlsTransport.Connection.UpdateIceConnectionState();
            FireEvent(new Event("statechange"));
        }
    }

    internal void SetGatheringState(RtcIceGathererState state, bool fireEvent = true)
    {
        if (GatheringState == state)
            return;

        GatheringState = state;
        if (fireEvent)
        {
            FireEvent(new Event("gatheringstatechange"));
        }
    }
}

/// <summary>A pair of a local and a remote ICE candidate (https://w3c.github.io/webrtc-pc/#rtcicecandidatepair).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatepair"/>
[IdlInterface("RTCIceCandidatePair", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatepair")]
public sealed class RtcIceCandidatePair
{
    internal RtcIceCandidatePair(RtcIceCandidate local, RtcIceCandidate remote, double selectedAt)
    {
        SelectedAt = selectedAt;
        Local = local;
        Remote = remote;
    }

    /// <summary>The time of the selection of the pair, in the timeline of the global object.</summary>
    internal double SelectedAt { get; }

    /// <summary>Gets the local candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatepair-local"/>
    [IdlMember("local", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatepair-local")]
    public RtcIceCandidate Local { get; }

    /// <summary>Gets the remote candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatepair-remote"/>
    [IdlMember("remote", "https://w3c.github.io/webrtc-pc/#dom-rtcicecandidatepair-remote")]
    public RtcIceCandidate Remote { get; }
}

/// <summary>The SCTP transport of the data channels of a connection (https://w3c.github.io/webrtc-pc/#rtcsctptransport-interface).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport"/>
[IdlInterface("RTCSctpTransport", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport")]
public sealed class RtcSctpTransport : EventTarget
{
    internal const double LocalMaxMessageSize = 262144;

    private readonly GlobalScope? _global;

    internal RtcSctpTransport(RtcPeerConnection connection, RtcDtlsTransport transport)
    {
        _global = connection.Global;
        Connection = connection;
        Transport = transport;
    }

    internal override GlobalScope? RelevantGlobal => _global;

    internal RtcPeerConnection Connection { get; }

    /// <summary>The SCTP transport of the remote peer, once connected.</summary>
    internal RtcSctpTransport? Peer { get; set; }

    /// <summary>Gets the DTLS transport of the SCTP packets.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-transport"/>
    [IdlMember("transport", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-transport")]
    public RtcDtlsTransport Transport { get; internal set; }

    /// <summary>Gets the state of the transport.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-state"/>
    [IdlMember("state", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-state")]
    public RtcSctpTransportState State { get; private set; }

    /// <summary>Gets the maximum size of the messages that <c>send()</c> accepts.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-maxmessagesize"/>
    [IdlMember("maxMessageSize", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-maxmessagesize")]
    public double? MaxMessageSize { get; internal set; }

    /// <summary>Gets the maximum number of data channels, once connected.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-maxchannels"/>
    [IdlMember("maxChannels", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-maxchannels")]
    public ushort? MaxChannels { get; private set; }

    /// <summary>Gets or sets the handler of the <c>statechange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-onstatechange"/>
    [IdlMember("onstatechange", "https://w3c.github.io/webrtc-pc/#dom-rtcsctptransport-onstatechange")]
    public Action<Event>? OnStateChange
    {
        get => GetEventHandler("statechange");
        set => SetEventHandler("statechange", value);
    }

    internal void SetState(RtcSctpTransportState state, bool fireEvent = true)
    {
        if (State == state)
            return;

        State = state;
        if (state == RtcSctpTransportState.Connected)
        {
            MaxChannels = 65534;
        }

        if (fireEvent)
        {
            FireEvent(new Event("statechange"));
        }
    }

    /// <summary>
    /// https://w3c.github.io/webrtc-pc/#sctp-transport-update-mms: the maximum message size is the one of the remote peer
    /// (<c>a=max-message-size</c>, 64 KiB when it is absent, unlimited when it is 0), limited to the one of the local peer.
    /// </summary>
    internal void UpdateMaxMessageSize(double? remoteMaxMessageSize)
    {
        var remote = remoteMaxMessageSize switch
        {
            null => 65536,
            0 => double.PositiveInfinity,
            { } value => value,
        };

        MaxMessageSize = Math.Min(remote, LocalMaxMessageSize);
    }
}
