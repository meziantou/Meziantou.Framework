using System.Globalization;
using System.Security.Cryptography;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The emulated network of an <see cref="RtcPeerConnection"/>: the connections of the process find each other by the
/// ICE username fragments of their descriptions. A connection gathers one host candidate on the loopback address, and
/// two connections connect when each one has the credentials of the other and one of them knows a candidate of the other.
/// The DTLS handshake succeeds when the fingerprint of the remote description is the one of the certificate of the remote
/// connection; the SCTP association is established when both descriptions have a data channel media description.
/// </summary>
internal sealed class RtcNetwork(RtcPeerConnection connection)
{
    private static readonly Lock RegistryLock = new();
    private static readonly Dictionary<string, RtcPeerConnection> Registry = new(StringComparer.Ordinal);

    private readonly List<string> _registeredUsernameFragments = [];
    private string? _gatheredUsernameFragment;
    private bool _connecting;
    private CancellationTokenSource? _remoteConnecting;

    /// <summary>The connection this connection is connected to, or null.</summary>
    public RtcPeerConnection? Peer { get; private set; }

    /// <summary>The peer outside of the process this connection is connected to (<see cref="RtcNetworkProvider"/>), or null.</summary>
    public RtcRemotePeer? RemotePeer { get; private set; }

    private static RtcPeerConnection? Find(string usernameFragment)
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
            Registry[usernameFragment] = connection;
        }

        _registeredUsernameFragments.Add(usernameFragment);
    }

    private void Unregister()
    {
        lock (RegistryLock)
        {
            foreach (var usernameFragment in _registeredUsernameFragments)
            {
                if (Registry.TryGetValue(usernameFragment, out var registered) && ReferenceEquals(registered, connection))
                {
                    Registry.Remove(usernameFragment);
                }
            }
        }

        _registeredUsernameFragments.Clear();
    }

    /// <summary>A description was applied: the gathering starts for new local credentials, and the connection is attempted.</summary>
    public void OnDescriptionApplied(bool remote)
    {
        if (!remote && connection.Transport is { } transport && transport.IceTransport.LocalUsernameFragment is { } usernameFragment && usernameFragment != _gatheredUsernameFragment)
        {
            StartGathering(transport.IceTransport, usernameFragment);
        }

        TryConnect();
    }

    /// <summary>The transport was discarded by a rollback of the first offer: its gathering stops.</summary>
    public void OnTransportDiscarded()
    {
        _gatheredUsernameFragment = null;
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnectioniceevent (the gathering of a host candidate)</summary>
    private void StartGathering(RtcIceTransport ice, string usernameFragment)
    {
        _gatheredUsernameFragment = usernameFragment;
        Register(usernameFragment);
        connection.QueueTask(() =>
        {
            if (connection.IsClosed || _gatheredUsernameFragment != usernameFragment || !ReferenceEquals(connection.Transport?.IceTransport, ice))
                return;

            ice.SetGatheringState(RtcIceGathererState.Gathering);
            connection.UpdateIceGatheringState();
            connection.QueueTask(() =>
            {
                if (connection.IsClosed || _gatheredUsernameFragment != usernameFragment || !ReferenceEquals(connection.Transport?.IceTransport, ice))
                    return;

                if (!connection.GathersRelayOnly)
                {
                    GatherHostCandidate(ice, usernameFragment);
                }

                TryConnect();
                connection.QueueTask(() =>
                {
                    if (connection.IsClosed || _gatheredUsernameFragment != usernameFragment || !ReferenceEquals(connection.Transport?.IceTransport, ice))
                        return;

                    // https://w3c.github.io/webrtc-pc/#dfn-ice-gathering-complete: an empty candidate, then the gathering state
                    var (endMid, endIndex) = connection.GetCandidateMediaDescription();
                    var end = new RtcIceCandidate(new RtcLocalIceCandidateInit { Candidate = "", SdpMid = endMid, SdpMLineIndex = endIndex, UsernameFragment = usernameFragment });
                    connection.FireEvent(new RtcPeerConnectionIceEvent("icecandidate", new RtcPeerConnectionIceEventInit { Candidate = end }));
                    ice.SetGatheringState(RtcIceGathererState.Complete);
                    connection.UpdateIceGatheringState();
                    TryConnect();
                });
            });
        });
    }

    private void GatherHostCandidate(RtcIceTransport ice, string usernameFragment)
    {
        var (mid, index) = connection.GetCandidateMediaDescription();
        var port = RandomNumberGenerator.GetInt32(49152, 65536);
        var foundation = RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString(CultureInfo.InvariantCulture);
        var text = string.Create(CultureInfo.InvariantCulture, $"candidate:{foundation} 1 udp 2122260223 127.0.0.1 {port} typ host generation 0 ufrag {usernameFragment} network-id 1");
        var candidate = new RtcIceCandidate(new RtcLocalIceCandidateInit { Candidate = text, SdpMid = mid, SdpMLineIndex = index, UsernameFragment = usernameFragment });
        ice.LocalCandidates.Add(candidate);
        connection.AddLocalCandidateToDescription(text);
        connection.FireEvent(new RtcPeerConnectionIceEvent("icecandidate", new RtcPeerConnectionIceEventInit { Candidate = candidate }));
    }

    private static bool KnowsCandidateOf(RtcIceTransport transport, RtcIceTransport other)
        => transport.RemoteCandidates.Exists(remote => other.LocalCandidates.Exists(local => local.Port == remote.Port && local.Address == remote.Address));

    /// <summary>Connects to the remote connection when the credentials and the candidates allow it.</summary>
    public void TryConnect()
    {
        if (connection.IsClosed || _connecting || connection.Transport is not { } transport)
            return;

        var ice = transport.IceTransport;
        if (ice.LocalUsernameFragment is not { } local || ice.RemoteUsernameFragment is not { } remote)
            return;

        var found = Find(remote);
        if (found is null)
        {
            TryConnectRemote(transport, local, remote);
            return;
        }

        if (found is not { IsClosed: false } peer || ReferenceEquals(peer, connection) || peer.Transport is not { } peerTransport)
            return;

        var peerIce = peerTransport.IceTransport;
        if (peerIce.RemoteUsernameFragment != local || peer.Network._connecting)
            return;

        if (!KnowsCandidateOf(ice, peerIce) && !KnowsCandidateOf(peerIce, ice))
            return;

        _connecting = true;
        peer.Network._connecting = true;
        Peer = peer;
        peer.Network.Peer = connection;
        Connect();
        peer.QueueTask(peer.Network.Connect);
    }

    /// <summary>
    /// The remote peer is not in the process: the provider of the options connects to it, once the connection has a remote
    /// candidate. The ICE transport is checking until the provider returns.
    /// </summary>
    private void TryConnectRemote(RtcDtlsTransport transport, string localUsernameFragment, string remoteUsernameFragment)
    {
        var ice = transport.IceTransport;
        if (ice.RemoteCandidates.Count == 0 || connection.Global is not { } global || global.Options.WebRtc?.Provider is not { } provider)
            return;

        if (connection.LocalDescription is not { } localDescription || connection.RemoteDescription is not { } remoteDescription)
            return;

        _connecting = true;
        var cancellation = new CancellationTokenSource();
        _remoteConnecting = cancellation;
        var request = new RtcConnectionRequest(
            CallbackContext.For(global),
            localDescription.Sdp,
            remoteDescription.Sdp,
            localUsernameFragment,
            remoteUsernameFragment,
            connection.GetRemoteFingerprint(),
            connection.Certificate.Fingerprint,
            [.. ice.RemoteCandidates.Select(candidate => candidate.Candidate)],
            transport.IsClient);

        ice.SetState(RtcIceTransportState.Checking);
        connection.UpdateConnectionStates();

        Task<RtcRemotePeer?> task;
        try
        {
            task = provider.ConnectAsync(request, cancellation.Token);
        }
        catch (Exception ex)
        {
            task = Task.FromException<RtcRemotePeer?>(ex);
        }

        _ = task.ContinueWith(completed =>
        {
            var peer = completed.IsCompletedSuccessfully ? completed.Result : null;
            connection.QueueTask(() => OnRemoteConnected(transport, cancellation, peer));
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void OnRemoteConnected(RtcDtlsTransport transport, CancellationTokenSource cancellation, RtcRemotePeer? peer)
    {
        if (!ReferenceEquals(_remoteConnecting, cancellation))
        {
            // The connection was closed meanwhile
            peer?.Close();
            return;
        }

        _remoteConnecting = null;
        cancellation.Dispose();
        var ice = transport.IceTransport;
        if (connection.IsClosed || !ReferenceEquals(connection.Transport, transport))
        {
            peer?.Close();
            return;
        }

        if (peer is null || !peer.Attach(connection))
        {
            ice.SetState(RtcIceTransportState.Failed);
            connection.UpdateConnectionStates();
            return;
        }

        RemotePeer = peer;
        if (ice.LocalCandidates.Count > 0 && ice.RemoteCandidates.Count > 0)
        {
            ice.SelectedPair = new RtcIceCandidatePair(ice.LocalCandidates[^1], ice.RemoteCandidates[0]);
            ice.FireEvent(new Event("selectedcandidatepairchange"));
        }

        ice.SetState(RtcIceTransportState.Connected);
        transport.SetState(RtcDtlsTransportState.Connecting);
        connection.UpdateConnectionStates();
        connection.QueueTask(() =>
        {
            if (connection.IsClosed || RemotePeer is not { IsClosed: false })
                return;

            // The provider authenticates the remote peer: its certificate is not known
            transport.SetState(RtcDtlsTransportState.Connected);
            connection.UpdateConnectionStates();
            ConnectSctp();
            connection.OnMediaFlowChanged();
        });
    }

    /// <summary>The ICE checks, then the DTLS handshake, then the SCTP association.</summary>
    private void Connect()
    {
        connection.QueueTask(() =>
        {
            if (connection.IsClosed || connection.Transport is not { } transport)
                return;

            var ice = transport.IceTransport;
            ice.SetState(RtcIceTransportState.Checking);
            connection.UpdateConnectionStates();
            connection.QueueTask(() =>
            {
                if (connection.IsClosed || Peer is not { } peer)
                    return;

                var peerIce = peer.Transport?.IceTransport;
                var localCandidate = ice.LocalCandidates.Count > 0 ? ice.LocalCandidates[^1] : null;
                var remoteCandidate = ice.RemoteCandidates.Find(remote => peerIce?.LocalCandidates.Exists(local => local.Port == remote.Port) ?? false)
                    ?? (peerIce is { LocalCandidates.Count: > 0 } ? peerIce.LocalCandidates[^1] : null);
                if (localCandidate is not null && remoteCandidate is not null)
                {
                    ice.SelectedPair = new RtcIceCandidatePair(localCandidate, remoteCandidate);
                    ice.FireEvent(new Event("selectedcandidatepairchange"));
                }

                ice.SetState(RtcIceTransportState.Connected);
                transport.SetState(RtcDtlsTransportState.Connecting);
                connection.UpdateConnectionStates();
                connection.QueueTask(() =>
                {
                    if (connection.IsClosed || Peer is not { } peer)
                        return;

                    var fingerprint = connection.GetRemoteFingerprint();
                    if (fingerprint is null || !string.Equals(fingerprint, peer.Certificate.Fingerprint, StringComparison.OrdinalIgnoreCase))
                    {
                        transport.SetState(RtcDtlsTransportState.Failed);
                        transport.FireError(RtcErrorDetailType.FingerprintFailure, "The fingerprint of the remote certificate does not match the remote description.");
                        connection.UpdateConnectionStates();
                        return;
                    }

                    transport.RemoteCertificate = peer.Certificate;
                    transport.SetState(RtcDtlsTransportState.Connected);
                    connection.UpdateConnectionStates();
                    ConnectSctp();
                    connection.OnMediaFlowChanged();
                });
            });
        });
    }

    /// <summary>Establishes the SCTP association, when both descriptions have a data channel media description.</summary>
    public void ConnectSctp()
    {
        if (connection.IsClosed || connection.Sctp is not { State: RtcSctpTransportState.Connecting } sctp)
            return;

        var peerSctp = Peer?.Sctp;
        if (peerSctp is null && RemotePeer is null)
            return;

        if (connection.Transport is not { State: RtcDtlsTransportState.Connected } transport)
            return;

        sctp.Peer = peerSctp;
        sctp.Transport = transport;
        sctp.SetState(RtcSctpTransportState.Connected);
        foreach (var channel in connection.DataChannels.ToArray())
        {
            if (channel.Id is null && transport.IsClient is { } isClient)
            {
                channel.Id = connection.AllocateDataChannelId(isClient);
            }

            if (channel.ReadyState == RtcDataChannelState.Connecting)
            {
                OpenDataChannel(channel);
            }
        }

        // The remote association may wait for this one (its data channel media description was negotiated later)
        if (Peer is { } peer)
        {
            peer.QueueTask(peer.Network.ConnectSctp);
        }
    }

    /// <summary>
    /// Opens a data channel on the SCTP association: a negotiated channel opens, and the other channels are announced to
    /// the remote peer (the DCEP open message), which creates its channel and acknowledges.
    /// </summary>
    public void OpenDataChannel(RtcDataChannel channel)
    {
        if (RemotePeer is { } remotePeer)
        {
            OpenRemoteDataChannel(remotePeer, channel);
            return;
        }

        if (channel.Negotiated)
        {
            connection.QueueTask(channel.AnnounceOpen);
            return;
        }

        if (channel.OpenSent || channel.Id is not { } id || Peer is not { } peer)
            return;

        channel.OpenSent = true;
        var init = new RtcDataChannelInit
        {
            Ordered = channel.Ordered,
            MaxPacketLifeTime = channel.MaxPacketLifeTime,
            MaxRetransmits = channel.MaxRetransmits,
            Protocol = channel.Protocol,
            Negotiated = false,
            Id = id,
        };
        var label = channel.Label;
        peer.QueueTask(() =>
        {
            if (peer.IsClosed)
                return;

            // https://w3c.github.io/webrtc-pc/#announce-datachannel: the channel is open when the datachannel event is fired
            var remote = new RtcDataChannel(peer, label, init, RtcDataChannelState.Open) { OpenSent = true };
            peer.AddRemoteDataChannel(remote);
            connection.QueueTask(channel.AnnounceOpen);
            peer.FireEvent(new RtcDataChannelEvent("datachannel", new RtcDataChannelEventInit { Channel = remote }));
            remote.FireOpenEvent();
        });
    }

    /// <summary>Opens a channel of the page on a peer outside of the process: the remote peer gets the channel, and the page channel opens.</summary>
    private void OpenRemoteDataChannel(RtcRemotePeer remotePeer, RtcDataChannel channel)
    {
        if (channel.OpenSent || channel.Id is not { } id)
            return;

        channel.OpenSent = true;
        var remote = remotePeer.AddPageDataChannel(id, channel.Label, channel.Protocol, channel.Negotiated);
        connection.QueueTask(() =>
        {
            // The remote peer gets the channel before the page can send on it
            if (remote is not null && !remote.IsClosed && channel.ReadyState == RtcDataChannelState.Connecting && !connection.IsClosed)
            {
                remotePeer.RaiseDataChannelOpened(remote);
            }

            channel.AnnounceOpen();
        });
    }

    /// <summary>Whether a channel of the page uses an SCTP stream identifier.</summary>
    public bool IsDataChannelIdReserved(ushort id) => connection.DataChannels.Any(channel => channel.Id == id);

    /// <summary>A peer outside of the process opened a channel: the page gets a datachannel event. Called from any thread.</summary>
    public void OnRemoteDataChannelOpened(RtcRemoteDataChannel remote)
    {
        connection.QueueTask(() =>
        {
            if (connection.IsClosed || !ReferenceEquals(RemotePeer, remote.Peer))
                return;

            var init = new RtcDataChannelInit { Protocol = remote.Protocol, Negotiated = false, Id = remote.Id };
            var channel = new RtcDataChannel(connection, remote.Label, init, RtcDataChannelState.Open) { OpenSent = true };
            connection.AddRemoteDataChannel(channel);
            connection.FireEvent(new RtcDataChannelEvent("datachannel", new RtcDataChannelEventInit { Channel = channel }));
            channel.FireOpenEvent();
        });
    }

    /// <summary>A peer outside of the process sent a message on a channel. Called from any thread.</summary>
    public void OnRemoteMessage(ushort id, byte[] data, bool isText)
    {
        connection.QueueTask(() =>
        {
            foreach (var channel in connection.DataChannels)
            {
                if (channel.Id == id && channel.ReadyState is RtcDataChannelState.Open)
                {
                    channel.OnMessageReceived(data, isText);
                    return;
                }
            }
        });
    }

    /// <summary>A peer outside of the process closed a channel: the channel of the page closes. Called from any thread.</summary>
    public void OnRemoteDataChannelClosed(ushort id)
    {
        connection.QueueTask(() =>
        {
            var channel = connection.DataChannels.FirstOrDefault(c => c.Id == id && c.ReadyState != RtcDataChannelState.Closed);
            if (channel is null)
                return;

            channel.OnRemoteClosing();
            connection.QueueTask(() => channel.AnnounceClosed());
        });
    }

    /// <summary>The peer outside of the process closed the connection. Called from any thread.</summary>
    public void OnRemotePeerClosed()
    {
        connection.QueueTask(OnPeerClosed);
    }

    /// <summary>Sends a message to the channel of the remote peer with the same identifier.</summary>
    public void SendMessage(RtcDataChannel channel, byte[] data, bool isText)
    {
        var id = channel.Id;
        connection.QueueTask(() => channel.OnMessageSent(data.Length));
        if (RemotePeer is { } remotePeer)
        {
            if (id is not null && remotePeer.GetDataChannel(id.Value) is { IsClosed: false } remote)
            {
                connection.QueueTask(() =>
                {
                    if (!remote.IsClosed)
                    {
                        remotePeer.RaiseMessageReceived(remote, data, isText);
                    }
                });
            }

            return;
        }

        if (Peer is not { } peer || id is null)
            return;

        peer.QueueTask(() =>
        {
            foreach (var remote in peer.DataChannels)
            {
                if (remote.Id == id && remote.ReadyState is RtcDataChannelState.Open)
                {
                    remote.OnMessageReceived(data, isText);
                    return;
                }
            }
        });
    }

    /// <summary>Closes a data channel (https://w3c.github.io/webrtc-pc/#data-transport-closing-procedure): the remote channel closes too.</summary>
    public void CloseDataChannel(RtcDataChannel channel)
    {
        var id = channel.Id;
        if (RemotePeer is { } remotePeer && id is not null && remotePeer.GetDataChannel(id.Value) is { } remote)
        {
            // After the messages sent before the closing
            connection.QueueTask(() =>
            {
                if (remotePeer.RemoveDataChannel(remote))
                {
                    remotePeer.RaiseDataChannelClosed(remote);
                }
            });
        }

        if (Peer is { IsClosed: false } peer && id is not null && connection.Sctp is { State: RtcSctpTransportState.Connected })
        {
            peer.QueueTask(() =>
            {
                var remote = peer.DataChannels.FirstOrDefault(c => c.Id == id && c.ReadyState != RtcDataChannelState.Closed);
                if (remote is null)
                    return;

                remote.OnRemoteClosing();
                peer.QueueTask(() => remote.AnnounceClosed());
            });
        }

        connection.QueueTask(() => channel.AnnounceClosed());
    }

    /// <summary>The connection was closed: the remote connection sees its DTLS transport and its data channels close.</summary>
    public void OnClosed()
    {
        Unregister();
        if (_remoteConnecting is { } remoteConnecting)
        {
            _remoteConnecting = null;
            remoteConnecting.Cancel();
            remoteConnecting.Dispose();
        }

        RemotePeer?.OnConnectionClosed();
        if (Peer is { } peer)
        {
            peer.QueueTask(peer.Network.OnPeerClosed);
        }
    }

    private void OnPeerClosed()
    {
        if (connection.IsClosed)
            return;

        foreach (var channel in connection.DataChannels.ToArray())
        {
            if (channel.ReadyState == RtcDataChannelState.Closed)
                continue;

            channel.OnRemoteClosing();
            connection.QueueTask(() => channel.AnnounceClosed());
        }

        connection.Sctp?.SetState(RtcSctpTransportState.Closed);
        connection.Transport?.SetState(RtcDtlsTransportState.Closed);
        connection.UpdateConnectionStates();
        connection.OnMediaFlowChanged();
    }
}
