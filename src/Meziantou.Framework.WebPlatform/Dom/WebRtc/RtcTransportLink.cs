using System.Globalization;
using System.Security.Cryptography;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The link of a transport of an <see cref="RtcPeerConnection"/> on the emulated network: the transports of the process find
/// each other by the ICE username fragments of their descriptions. A transport gathers one host candidate on the loopback
/// address, and two transports connect when each one has the credentials of the other and one of them knows a candidate of
/// the other. The DTLS handshake succeeds when the fingerprint of the remote description is the one of the certificate of the
/// remote connection. An ICE restart with the credentials of another connection hands the transport over to it.
/// </summary>
/// <remarks>
/// <para>
/// The two transports can belong to browsing contexts whose event loops run on two threads. A connection, its transports
/// and its channels are only used by the event loop of the connection. What the link of the other transport needs is copied
/// to the fields of the link that are guarded by <see cref="NetworkLock"/>, a lock of the whole network of the process.
/// </para>
/// <para>
/// This lock is a leaf: no other lock is taken, no task is queued, and no code of the page or of the host runs while it is
/// held. The changes of the other side are tasks of its event loop, queued once the lock is released.
/// </para>
/// </remarks>
internal sealed class RtcTransportLink(RtcDtlsTransport transport)
{
    private static readonly Lock NetworkLock = new();

    /// <summary>The transports by local ICE username fragment (guarded by <see cref="NetworkLock"/>).</summary>
    private static readonly Dictionary<string, RtcDtlsTransport> Registry = new(StringComparer.Ordinal);

    // The state used by the event loop of the connection only
    private string? _gatheredUsernameFragment;

    /// <summary>The credentials of the ICE checks that succeeded before the remote peer got the answer.</summary>
    private (string Local, string Remote)? _checkedCredentials;

    // The state guarded by NetworkLock
    private readonly List<string> _registeredUsernameFragments = [];
    private readonly List<RtcIceCandidate> _localCandidates = [];
    private readonly HashSet<(string? Address, ushort? Port)> _remoteEndpoints = [];
    private string? _localUsernameFragment;
    private string? _remoteUsernameFragment;
    private string? _remoteFingerprint;

    /// <summary>The credentials of the current association, or of the attempt to establish it.</summary>
    private (string Local, string Remote)? _credentials;

    /// <summary>The number of the attempt: the tasks of the previous ones do nothing.</summary>
    private int _attempt;
    private bool _isDiscarded;
    private bool _isAssociated;
    private bool _isDtlsConnected;
    private RtcDtlsTransport? _peer;

    private RtcPeerConnection Connection => transport.Connection;

    /// <summary>The transport this transport is connected to, or null.</summary>
    public RtcDtlsTransport? Peer
    {
        get
        {
            lock (NetworkLock)
            {
                return _peer;
            }
        }
    }

    /// <summary>The transport this transport is associated with, once the DTLS handshake is done, or null.</summary>
    public RtcDtlsTransport? ConnectedPeer
    {
        get
        {
            lock (NetworkLock)
            {
                return _isAssociated ? _peer : null;
            }
        }
    }

    /// <summary>Whether the transport is connected to a peer of the process, and its DTLS handshake is not done.</summary>
    public bool IsConnecting
    {
        get
        {
            lock (NetworkLock)
            {
                return _peer is not null && !_isAssociated;
            }
        }
    }

    // A closed connection discards its links
    private bool IsUnusable
    {
        get
        {
            lock (NetworkLock)
            {
                return _isDiscarded;
            }
        }
    }

    internal static RtcDtlsTransport? Find(string usernameFragment)
    {
        lock (NetworkLock)
        {
            return Registry.GetValueOrDefault(usernameFragment);
        }
    }

    /// <summary>Gives the credentials and the fingerprint of the applied descriptions to the network.</summary>
    public void PublishDescriptions()
    {
        var ice = transport.IceTransport;
        var fingerprint = Connection.GetRemoteFingerprint(transport);
        lock (NetworkLock)
        {
            _localUsernameFragment = ice.LocalUsernameFragment;
            _remoteUsernameFragment = ice.RemoteUsernameFragment;
            _remoteFingerprint = fingerprint;
        }
    }

    /// <summary>A candidate of the remote peer was signaled.</summary>
    public void AddRemoteEndpoint(RtcIceCandidate candidate)
    {
        lock (NetworkLock)
        {
            _remoteEndpoints.Add((candidate.Address, candidate.Port));
        }
    }

    /// <summary>Whether a local candidate of the remote peer was signaled to this transport.</summary>
    public bool KnowsRemoteEndpoint(RtcIceCandidate candidate)
    {
        lock (NetworkLock)
        {
            return _remoteEndpoints.Contains((candidate.Address, candidate.Port));
        }
    }

    /// <summary>The state of the DTLS transport changed.</summary>
    public void OnDtlsStateChanged(RtcDtlsTransportState state)
    {
        lock (NetworkLock)
        {
            _isDtlsConnected = state == RtcDtlsTransportState.Connected;
        }
    }

    /// <summary>The local candidates of this transport, for the event loop of the peer (a candidate is immutable, but the object belongs to the page of this transport).</summary>
    private RtcIceCandidate[] GetLocalCandidates()
    {
        lock (NetworkLock)
        {
            return [.. _localCandidates];
        }
    }

    private void Register(string usernameFragment)
    {
        lock (NetworkLock)
        {
            if (_isDiscarded)
                return;

            Registry[usernameFragment] = transport;
            _registeredUsernameFragments.Add(usernameFragment);
        }
    }

    /// <summary>Removes the transport from the network (under <see cref="NetworkLock"/>): the other transports cannot find it anymore.</summary>
    private void LeaveNetwork()
    {
        _isDiscarded = true;
        _attempt++;
        foreach (var usernameFragment in _registeredUsernameFragments)
        {
            if (Registry.TryGetValue(usernameFragment, out var registered) && ReferenceEquals(registered, transport))
            {
                Registry.Remove(usernameFragment);
            }
        }

        _registeredUsernameFragments.Clear();
    }

    /// <summary>A local description was applied: the gathering starts for new credentials.</summary>
    public void GatherCandidates()
    {
        if (transport.IceTransport.LocalUsernameFragment is { } usernameFragment && usernameFragment != _gatheredUsernameFragment)
        {
            StartGathering(usernameFragment);
        }
    }

    /// <summary>The transport is not used anymore (a rollback, or its media descriptions are bundled on another transport).</summary>
    public void Discard()
    {
        RtcDtlsTransport? peer;
        lock (NetworkLock)
        {
            LeaveNetwork();
            peer = _peer;
            _peer = null;
        }

        peer?.Connection.QueueTask(() => peer.Link.OnPeerLost(transport));
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent (the gathering of a host candidate)</summary>
    private void StartGathering(string usernameFragment)
    {
        var ice = transport.IceTransport;
        _gatheredUsernameFragment = usernameFragment;
        Register(usernameFragment);
        Connection.QueueTask(() =>
        {
            if (IsUnusable || _gatheredUsernameFragment != usernameFragment)
                return;

            ice.SetGatheringState(RtcIceGathererState.Gathering);
            Connection.UpdateIceGatheringState();
            Connection.QueueTask(() =>
            {
                if (IsUnusable || _gatheredUsernameFragment != usernameFragment)
                    return;

                if (!Connection.GathersRelayOnly)
                {
                    GatherHostCandidate(ice, usernameFragment);
                }

                TryConnect();
                Connection.QueueTask(() =>
                {
                    if (IsUnusable || _gatheredUsernameFragment != usernameFragment)
                        return;

                    // https://w3c.github.io/webrtc-pc/#dfn-ice-gathering-complete: an empty candidate, then the gathering state
                    var (endMid, endIndex) = Connection.GetCandidateMediaDescription(transport);
                    var end = new RtcIceCandidate(new RtcLocalIceCandidateInit { Candidate = "", SdpMid = endMid, SdpMLineIndex = endIndex, UsernameFragment = usernameFragment });
                    Connection.FireEvent(new RtcPeerConnectionIceEvent("icecandidate", new RtcPeerConnectionIceEventInit { Candidate = end }));
                    ice.SetGatheringState(RtcIceGathererState.Complete);
                    Connection.UpdateIceGatheringState();
                    TryConnect();
                });
            });
        });
    }

    private void GatherHostCandidate(RtcIceTransport ice, string usernameFragment)
    {
        var (mid, index) = Connection.GetCandidateMediaDescription(transport);
        var port = RandomNumberGenerator.GetInt32(49152, 65536);
        var foundation = RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString(CultureInfo.InvariantCulture);
        var text = string.Create(CultureInfo.InvariantCulture, $"candidate:{foundation} 1 udp 2122260223 127.0.0.1 {port} typ host generation 0 ufrag {usernameFragment} network-id 1");
        var candidate = new RtcIceCandidate(new RtcLocalIceCandidateInit { Candidate = text, SdpMid = mid, SdpMLineIndex = index, UsernameFragment = usernameFragment });
        ice.LocalCandidates.Add(candidate);
        lock (NetworkLock)
        {
            _localCandidates.Add(candidate);
        }

        Connection.AddLocalCandidateToDescription(transport, text);
        Connection.FireEvent(new RtcPeerConnectionIceEvent("icecandidate", new RtcPeerConnectionIceEventInit { Candidate = candidate }));
    }

    /// <summary>Whether a local candidate of another link was signaled to this one (under <see cref="NetworkLock"/>).</summary>
    private bool KnowsCandidateOf(RtcTransportLink other)
        => other._localCandidates.Exists(local => _remoteEndpoints.Contains((local.Address, local.Port)));

    /// <summary>Connects to the remote transport when the credentials and the candidates allow it.</summary>
    public void TryConnect()
    {
        var ice = transport.IceTransport;
        if (ice.LocalUsernameFragment is not { } local || ice.RemoteUsernameFragment is not { } remote)
            return;

        RtcDtlsTransport? found;
        Handover? handover;
        lock (NetworkLock)
        {
            if (_isDiscarded || _credentials == (local, remote))
                return;

            if (Registry.TryGetValue(remote, out found))
            {
                var peerLink = found.Link;
                if (ReferenceEquals(found.Connection, Connection) || peerLink._localUsernameFragment != remote)
                    return;

                if (peerLink._remoteUsernameFragment is null)
                {
                    if (!KnowsCandidateOf(peerLink))
                        return;

                    handover = null;
                }
                else
                {
                    if (peerLink._remoteUsernameFragment != local || (!KnowsCandidateOf(peerLink) && !peerLink.KnowsCandidateOf(this)))
                        return;

                    // The first side that sees that they can be connected connects both of them
                    _credentials = (local, remote);
                    peerLink._credentials = (remote, local);

                    // An ICE restart between the same connections keeps the DTLS association
                    if (ReferenceEquals(_peer, found) && ReferenceEquals(peerLink._peer, transport) && IsAssociatedWith(peerLink) && peerLink.IsAssociatedWith(this))
                        return;

                    handover = new Handover(SetPeer(found), peerLink.SetPeer(transport), ++_attempt, ++peerLink._attempt);
                }
            }
            else
            {
                handover = null;
            }
        }

        if (found is null)
        {
            Connection.Network.TryConnectRemote(transport, local, remote);
            return;
        }

        if (handover is null)
        {
            CheckConnectivity(found, (local, remote));
            return;
        }

        // The previous peers of a transport that is handed over to another connection do not send or receive anymore
        handover.PreviousPeer?.Connection.QueueTask(() => handover.PreviousPeer.Link.OnPeerLost(transport));
        handover.PreviousPeerOfPeer?.Connection.QueueTask(() => handover.PreviousPeerOfPeer.Link.OnPeerLost(found));
        Connect(handover.Attempt);
        found.Link.Connect(handover.PeerAttempt);
    }

    /// <summary>Two transports were linked: the peers they had, and the numbers of their attempts.</summary>
    private sealed record Handover(RtcDtlsTransport? PreviousPeer, RtcDtlsTransport? PreviousPeerOfPeer, int Attempt, int PeerAttempt);

    /// <summary>
    /// The remote transport does not have the answer yet: it replies to the ICE checks, which this transport can send, and it
    /// learns a peer-reflexive candidate (https://www.rfc-editor.org/rfc/rfc8445#section-7.3.1.3). The DTLS handshake waits for the answer.
    /// </summary>
    private void CheckConnectivity(RtcDtlsTransport peer, (string Local, string Remote) credentials)
    {
        var ice = transport.IceTransport;
        if (_checkedCredentials == credentials || ice.State != RtcIceTransportState.New || ice.LocalCandidates.Count == 0)
            return;

        _checkedCredentials = credentials;
        var local = ice.LocalCandidates[^1];
        var text = string.Create(CultureInfo.InvariantCulture, $"candidate:{local.Foundation} 1 udp 1845501695 {local.Address} {local.Port} typ prflx raddr 0.0.0.0 rport 0");
        var peerReflexive = new RtcLocalIceCandidateInit { Candidate = text, SdpMid = local.SdpMid };
        peer.Connection.RunOnEventLoop(Connection, () => peer.IceTransport.PeerReflexiveCandidates.Add(new RtcIceCandidate(peerReflexive)));
        Connection.QueueTask(() =>
        {
            if (IsUnusable || ice.State != RtcIceTransportState.New)
                return;

            ice.SetState(RtcIceTransportState.Checking);
            Connection.UpdateConnectionStates();
            Connection.QueueTask(() =>
            {
                if (IsUnusable || ice.State != RtcIceTransportState.Checking)
                    return;

                ice.SetState(RtcIceTransportState.Connected);
                Connection.UpdateConnectionStates();
            });
        });
    }

    /// <summary>Whether the DTLS handshake with a peer is done, and its certificate is still the one of the remote description (under <see cref="NetworkLock"/>).</summary>
    private bool IsAssociatedWith(RtcTransportLink peer) => _isDtlsConnected && HasFingerprintOf(peer);

    /// <summary>Whether the certificate of a peer is the one of the remote description (under <see cref="NetworkLock"/>).</summary>
    private bool HasFingerprintOf(RtcTransportLink peer) => string.Equals(_remoteFingerprint, peer.Connection.Certificate.Fingerprint, StringComparison.OrdinalIgnoreCase);

    /// <summary>Sets the peer (under <see cref="NetworkLock"/>), and returns the previous one when it is replaced.</summary>
    private RtcDtlsTransport? SetPeer(RtcDtlsTransport peer)
    {
        var previous = _peer;
        _peer = peer;
        _isAssociated = false;
        return ReferenceEquals(previous, peer) ? null : previous;
    }

    /// <summary>The peer of an attempt to connect, or null when the attempt was replaced or the transport left the network.</summary>
    private RtcDtlsTransport? GetPeer(int attempt)
    {
        lock (NetworkLock)
        {
            return attempt == _attempt ? _peer : null;
        }
    }

    /// <summary>Whether the certificate of a peer is the one of the remote description.</summary>
    private bool HasPublishedFingerprintOf(RtcTransportLink peer)
    {
        lock (NetworkLock)
        {
            return HasFingerprintOf(peer);
        }
    }

    /// <summary>The DTLS handshake of an attempt to connect is done: returns false when the attempt was replaced meanwhile.</summary>
    private bool TryAssociate(int attempt)
    {
        lock (NetworkLock)
        {
            if (attempt != _attempt)
                return false;

            _isAssociated = true;
            return true;
        }
    }

    private void OnPeerLost(RtcDtlsTransport peer)
    {
        lock (NetworkLock)
        {
            if (!ReferenceEquals(_peer, peer))
                return;

            _peer = null;
        }

        Connection.OnMediaFlowChanged();
    }

    /// <summary>The ICE checks, then the DTLS handshake, then the SCTP association (called by the event loop of either transport).</summary>
    private void Connect(int attempt) => Connection.QueueTask(() =>
    {
        if (GetPeer(attempt) is null)
            return;

        var ice = transport.IceTransport;
        (string Local, string Remote)? credentials;
        lock (NetworkLock)
        {
            credentials = _credentials;
        }

        if (_checkedCredentials != credentials || ice.State != RtcIceTransportState.Connected)
        {
            ice.SetState(RtcIceTransportState.Checking);
            Connection.UpdateConnectionStates();
        }

        Connection.QueueTask(() => OnCheckingDone(attempt));
    });

    private void OnCheckingDone(int attempt)
    {
        if (GetPeer(attempt) is not { } peer)
            return;

        var ice = transport.IceTransport;
        var peerCandidates = peer.Link.GetLocalCandidates();
        if (ice.LocalCandidates.Count > 0 && (ice.RemoteCandidates.FirstOrDefault(remote => Array.Exists(peerCandidates, local => local.Port == remote.Port)) ?? CreateRemoteCandidate(peerCandidates)) is { } remoteCandidate)
        {
            ice.SelectedPair = new RtcIceCandidatePair(ice.LocalCandidates[^1], remoteCandidate, Connection.Now);
            ice.FireEvent(new Event("selectedcandidatepairchange"));
        }

        // The handlers of the events can close the connection
        if (GetPeer(attempt) is null)
            return;

        ice.SetState(RtcIceTransportState.Connected);
        if (GetPeer(attempt) is null)
            return;

        transport.SetState(RtcDtlsTransportState.Connecting);
        Connection.UpdateConnectionStates();
        Connection.QueueTask(() => OnHandshakeDone(attempt));

        // The candidate of the peer that was not signaled
        static RtcIceCandidate? CreateRemoteCandidate(RtcIceCandidate[] candidates) => candidates.Length == 0
            ? null
            : new RtcIceCandidate(new RtcLocalIceCandidateInit { Candidate = candidates[^1].Candidate, SdpMid = candidates[^1].SdpMid, SdpMLineIndex = candidates[^1].SdpMLineIndex, UsernameFragment = candidates[^1].UsernameFragment });
    }

    private void OnHandshakeDone(int attempt)
    {
        if (GetPeer(attempt) is not { } peer)
            return;

        if (!HasPublishedFingerprintOf(peer.Link))
        {
            transport.SetState(RtcDtlsTransportState.Failed);
            transport.FireError(RtcErrorDetailType.FingerprintFailure, "The fingerprint of the remote certificate does not match the remote description.");
            Connection.UpdateConnectionStates();
            Connection.OnMediaFlowChanged();

            // The DTLS alert fails the handshake of the remote peer
            if (GetAttemptOfPeer(attempt, peer) is { } peerAttempt)
            {
                peer.Connection.QueueTask(() => peer.Link.OnPeerHandshakeFailed(peerAttempt));
            }

            return;
        }

        if (transport.State != RtcDtlsTransportState.Connecting || !TryAssociate(attempt))
            return;

        transport.RemoteCertificate = peer.Connection.Certificate;
        transport.SetState(RtcDtlsTransportState.Connected);
        Connection.UpdateConnectionStates();
        Connection.Network.ConnectSctp();
        Connection.OnMediaFlowChanged();
    }

    /// <summary>The attempt of the peer that is connected to an attempt of this transport, or null when this one was replaced.</summary>
    private int? GetAttemptOfPeer(int attempt, RtcDtlsTransport peer)
    {
        lock (NetworkLock)
        {
            return attempt == _attempt && ReferenceEquals(peer.Link._peer, transport) ? peer.Link._attempt : null;
        }
    }

    private void OnPeerHandshakeFailed(int attempt)
    {
        lock (NetworkLock)
        {
            if (_isDiscarded || attempt != _attempt)
                return;

            // The next steps of the attempt do nothing
            _attempt++;
        }

        transport.SetState(RtcDtlsTransportState.Failed);
        Connection.UpdateConnectionStates();
        Connection.OnMediaFlowChanged();
    }

    /// <summary>The connection was closed: the remote transport closes.</summary>
    public void OnClosed()
    {
        RtcDtlsTransport? peer;
        lock (NetworkLock)
        {
            LeaveNetwork();
            peer = _peer;
        }

        peer?.Connection.QueueTask(() => peer.Link.OnPeerClosed(transport));
    }

    private void OnPeerClosed(RtcDtlsTransport peer)
    {
        lock (NetworkLock)
        {
            if (_isDiscarded || !ReferenceEquals(_peer, peer))
                return;

            // The ICE checks or the handshake with the peer can be in progress: their next steps do nothing. The credentials are
            // kept, so that the transport does not try to connect again.
            _attempt++;
        }

        if (ReferenceEquals(Connection.Sctp?.Transport, transport))
        {
            Connection.Network.AbortSctp();
        }

        // Nothing answers the checks anymore (a browser waits for a while before they fail)
        if (transport.IceTransport.State == RtcIceTransportState.Checking)
        {
            transport.IceTransport.SetState(RtcIceTransportState.Failed);
        }

        transport.SetState(RtcDtlsTransportState.Closed);
        Connection.UpdateConnectionStates();
        Connection.OnMediaFlowChanged();
    }
}
