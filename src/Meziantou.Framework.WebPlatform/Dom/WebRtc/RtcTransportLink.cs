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
internal sealed class RtcTransportLink(RtcDtlsTransport transport)
{
    private static readonly Lock RegistryLock = new();
    private static readonly Dictionary<string, RtcDtlsTransport> Registry = new(StringComparer.Ordinal);

    private readonly List<string> _registeredUsernameFragments = [];
    private string? _gatheredUsernameFragment;

    /// <summary>The credentials of the current association, or of the attempt to establish it.</summary>
    private (string Local, string Remote)? _credentials;

    /// <summary>The number of the attempt: the tasks of the previous ones do nothing.</summary>
    private int _attempt;
    private bool _discarded;
    private bool _isAssociated;

    /// <summary>The credentials of the ICE checks that succeeded before the remote peer got the answer.</summary>
    private (string Local, string Remote)? _checkedCredentials;

    private RtcPeerConnection Connection => transport.Connection;

    /// <summary>The transport this transport is connected to, or null.</summary>
    public RtcDtlsTransport? Peer { get; private set; }

    /// <summary>The transport this transport is associated with, once the DTLS handshake is done, or null.</summary>
    public RtcDtlsTransport? ConnectedPeer => _isAssociated ? Peer : null;

    private bool IsUnusable => _discarded || Connection.IsClosed;

    internal static RtcDtlsTransport? Find(string usernameFragment)
    {
        lock (RegistryLock)
        {
            return Registry.GetValueOrDefault(usernameFragment);
        }
    }

    private void Register(string usernameFragment)
    {
        lock (RegistryLock)
        {
            Registry[usernameFragment] = transport;
        }

        _registeredUsernameFragments.Add(usernameFragment);
    }

    private void Unregister()
    {
        lock (RegistryLock)
        {
            foreach (var usernameFragment in _registeredUsernameFragments)
            {
                if (Registry.TryGetValue(usernameFragment, out var registered) && ReferenceEquals(registered, transport))
                {
                    Registry.Remove(usernameFragment);
                }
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
        _discarded = true;
        _attempt++;
        Unregister();
        if (Peer is { } peer)
        {
            Peer = null;
            peer.Connection.QueueTask(() => peer.Link.OnPeerLost(transport));
        }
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
        Connection.AddLocalCandidateToDescription(transport, text);
        Connection.FireEvent(new RtcPeerConnectionIceEvent("icecandidate", new RtcPeerConnectionIceEventInit { Candidate = candidate }));
    }

    private static bool KnowsCandidateOf(RtcIceTransport transport, RtcIceTransport other)
        => transport.RemoteCandidates.Exists(remote => other.LocalCandidates.Exists(local => local.Port == remote.Port && local.Address == remote.Address));

    /// <summary>Connects to the remote transport when the credentials and the candidates allow it.</summary>
    public void TryConnect()
    {
        if (IsUnusable)
            return;

        var ice = transport.IceTransport;
        if (ice.LocalUsernameFragment is not { } local || ice.RemoteUsernameFragment is not { } remote || _credentials == (local, remote))
            return;

        var found = Find(remote);
        if (found is null)
        {
            Connection.Network.TryConnectRemote(transport, local, remote);
            return;
        }

        var peerLink = found.Link;
        if (peerLink.IsUnusable || ReferenceEquals(found.Connection, Connection))
            return;

        var peerIce = found.IceTransport;
        if (peerIce.RemoteUsernameFragment is null && peerIce.LocalUsernameFragment == remote && KnowsCandidateOf(ice, peerIce))
        {
            CheckConnectivity(found, (local, remote));
            return;
        }

        if (peerIce.RemoteUsernameFragment != local || peerIce.LocalUsernameFragment != remote)
            return;

        if (!KnowsCandidateOf(ice, peerIce) && !KnowsCandidateOf(peerIce, ice))
            return;

        _credentials = (local, remote);
        peerLink._credentials = (remote, local);

        // An ICE restart between the same connections keeps the DTLS association
        if (ReferenceEquals(Peer, found) && ReferenceEquals(peerLink.Peer, transport) && IsAssociated(found) && peerLink.IsAssociated(transport))
            return;

        SetPeer(found);
        peerLink.SetPeer(transport);
        Connect();
        peerLink.Connect();
    }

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
        peer.IceTransport.PeerReflexiveCandidates.Add(new RtcIceCandidate(new RtcLocalIceCandidateInit { Candidate = text, SdpMid = local.SdpMid }));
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

    private bool IsAssociated(RtcDtlsTransport peer) => transport.State == RtcDtlsTransportState.Connected && HasFingerprintOf(peer);

    private bool HasFingerprintOf(RtcDtlsTransport peer)
        => Connection.GetRemoteFingerprint(transport) is { } fingerprint && string.Equals(fingerprint, peer.Connection.Certificate.Fingerprint, StringComparison.OrdinalIgnoreCase);

    private void SetPeer(RtcDtlsTransport peer)
    {
        var previous = Peer;
        Peer = peer;
        _isAssociated = false;
        if (previous is not null && !ReferenceEquals(previous, peer))
        {
            // The transport is handed over to another connection: the previous one does not send or receive anymore
            previous.Connection.QueueTask(() => previous.Link.OnPeerLost(transport));
        }
    }

    private void OnPeerLost(RtcDtlsTransport peer)
    {
        if (!ReferenceEquals(Peer, peer))
            return;

        Peer = null;
        Connection.OnMediaFlowChanged();
    }

    /// <summary>The ICE checks, then the DTLS handshake, then the SCTP association.</summary>
    private void Connect()
    {
        var attempt = ++_attempt;
        Connection.QueueTask(() =>
        {
            if (IsUnusable || attempt != _attempt)
                return;

            var ice = transport.IceTransport;
            if (_checkedCredentials != _credentials || ice.State != RtcIceTransportState.Connected)
            {
                ice.SetState(RtcIceTransportState.Checking);
                Connection.UpdateConnectionStates();
            }

            Connection.QueueTask(() =>
            {
                if (IsUnusable || attempt != _attempt || Peer is not { } peer)
                    return;

                var peerIce = peer.IceTransport;
                var localCandidate = ice.LocalCandidates.Count > 0 ? ice.LocalCandidates[^1] : null;
                var remoteCandidate = ice.RemoteCandidates.Find(remote => peerIce.LocalCandidates.Exists(local => local.Port == remote.Port))
                    ?? (peerIce.LocalCandidates.Count > 0 ? peerIce.LocalCandidates[^1] : null);
                if (localCandidate is not null && remoteCandidate is not null)
                {
                    ice.SelectedPair = new RtcIceCandidatePair(localCandidate, remoteCandidate, Connection.Now);
                    ice.FireEvent(new Event("selectedcandidatepairchange"));
                }

                ice.SetState(RtcIceTransportState.Connected);
                transport.SetState(RtcDtlsTransportState.Connecting);
                Connection.UpdateConnectionStates();
                Connection.QueueTask(() =>
                {
                    if (IsUnusable || attempt != _attempt || Peer is not { } peer)
                        return;

                    if (!HasFingerprintOf(peer))
                    {
                        transport.SetState(RtcDtlsTransportState.Failed);
                        transport.FireError(RtcErrorDetailType.FingerprintFailure, "The fingerprint of the remote certificate does not match the remote description.");
                        Connection.UpdateConnectionStates();
                        Connection.OnMediaFlowChanged();

                        // The DTLS alert fails the handshake of the remote peer
                        peer.Connection.QueueTask(() => peer.Link.OnPeerHandshakeFailed(transport));
                        return;
                    }

                    if (transport.State != RtcDtlsTransportState.Connecting)
                        return;

                    _isAssociated = true;
                    transport.RemoteCertificate = peer.Connection.Certificate;
                    transport.SetState(RtcDtlsTransportState.Connected);
                    Connection.UpdateConnectionStates();
                    Connection.Network.ConnectSctp();
                    Connection.OnMediaFlowChanged();
                });
            });
        });
    }

    private void OnPeerHandshakeFailed(RtcDtlsTransport peer)
    {
        if (IsUnusable || !ReferenceEquals(Peer, peer))
            return;

        transport.SetState(RtcDtlsTransportState.Failed);
        Connection.UpdateConnectionStates();
        Connection.OnMediaFlowChanged();
    }

    /// <summary>The connection was closed: the remote transport closes.</summary>
    public void OnClosed()
    {
        Unregister();
        if (Peer is { } peer)
        {
            peer.Connection.QueueTask(() => peer.Link.OnPeerClosed(transport));
        }
    }

    private void OnPeerClosed(RtcDtlsTransport peer)
    {
        if (IsUnusable || !ReferenceEquals(Peer, peer))
            return;

        if (ReferenceEquals(Connection.Sctp?.Transport, transport))
        {
            Connection.Network.AbortSctp();
        }

        transport.SetState(RtcDtlsTransportState.Closed);
        Connection.UpdateConnectionStates();
        Connection.OnMediaFlowChanged();
    }
}
