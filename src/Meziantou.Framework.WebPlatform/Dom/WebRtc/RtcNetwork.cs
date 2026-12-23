namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The emulated network of an <see cref="RtcPeerConnection"/>. Each transport has its link (<see cref="RtcTransportLink"/>) to a
/// transport of another connection of the process; the peers outside of the process come from the
/// <see cref="RtcNetworkProvider"/>. The SCTP association is established when both descriptions have a data channel media
/// description.
/// </summary>
internal sealed class RtcNetwork(RtcPeerConnection connection)
{
    private CancellationTokenSource? _remoteConnecting;

    /// <summary>The connection of the data channels of this connection, or null.</summary>
    private RtcPeerConnection? Peer => (connection.Sctp?.Transport ?? connection.Transport)?.Link.ConnectedPeer?.Connection;

    /// <summary>The packets of the peer that wait for the SCTP association of this side.</summary>
    private readonly Queue<Action> _receivedPackets = new();

    /// <summary>Whether this side will establish the SCTP association: its description or its DTLS handshake is not done, or the transport is handed over to another peer.</summary>
    private bool IsSctpPending => !connection.IsClosed && connection.Sctp switch
    {
        { State: RtcSctpTransportState.Connected, Transport: var transport } => transport.Link.IsConnecting,
        { State: RtcSctpTransportState.Closed } => false,
        _ => true,
    };

    /// <summary>
    /// Processes a packet of the SCTP association of the peer. The two sides are not associated at the same time (they can
    /// have different event loops): a side that is not associated yet could not answer, so the packets wait for the association.
    /// </summary>
    private void Receive(Action packet)
    {
        if (_receivedPackets.Count > 0 || IsSctpPending)
        {
            _receivedPackets.Enqueue(packet);
        }
        else
        {
            packet();
        }
    }

    private void ProcessReceivedPackets()
    {
        while (!IsSctpPending && _receivedPackets.TryDequeue(out var packet))
        {
            packet();
        }
    }

    /// <summary>The peer outside of the process this connection is connected to (<see cref="RtcNetworkProvider"/>), or null.</summary>
    public RtcRemotePeer? RemotePeer { get; private set; }

    /// <summary>A description was applied: the gathering starts for new local credentials, and the connection is attempted.</summary>
    public void OnDescriptionApplied(bool remote)
    {
        foreach (var transport in connection.Transports.ToArray())
        {
            if (!remote)
            {
                transport.Link.GatherCandidates();
            }

            transport.Link.PublishDescriptions();
            transport.Link.TryConnect();
        }

        // A description can add and remove transports
        connection.QueueTask(connection.UpdateConnectionStates);

        // The data channels can be negotiated after the connection of their transport
        ConnectSctp();
    }

    /// <summary>The descriptions of a negotiation were rolled back.</summary>
    public void OnRolledBack()
    {
        foreach (var transport in connection.Transports)
        {
            transport.Link.PublishDescriptions();
        }
    }

    /// <summary>Connects the transports to the remote peer when the credentials and the candidates allow it.</summary>
    public void TryConnect()
    {
        foreach (var transport in connection.Transports.ToArray())
        {
            transport.Link.TryConnect();
        }
    }

    /// <summary>
    /// The remote peer is not in the process: the provider of the options connects to it, once the connection has a remote
    /// candidate. The ICE transport is checking until the provider returns.
    /// </summary>
    public void TryConnectRemote(RtcDtlsTransport transport, string localUsernameFragment, string remoteUsernameFragment)
    {
        var ice = transport.IceTransport;
        if (RemotePeer is not null || _remoteConnecting is not null || ice.RemoteCandidates.Count == 0 || connection.Global is not { } global || global.Options.WebRtc?.Provider is not { } provider)
            return;

        if (connection.LocalDescription is not { } localDescription || connection.RemoteDescription is not { } remoteDescription)
            return;

        var cancellation = new CancellationTokenSource();
        _remoteConnecting = cancellation;
        var request = new RtcConnectionRequest(
            CallbackContext.For(global),
            localDescription.Sdp,
            remoteDescription.Sdp,
            localUsernameFragment,
            remoteUsernameFragment,
            connection.GetRemoteFingerprint(transport),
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
        if (connection.IsClosed || !connection.Transports.Contains(transport))
        {
            peer?.Close();
            return;
        }

        connection.UpdateDtlsRole();
        if (peer is null || !peer.Attach(connection))
        {
            ice.SetState(RtcIceTransportState.Failed);
            connection.UpdateConnectionStates();
            return;
        }

        RemotePeer = peer;

        // The peer answers for every transport of the connection
        var transports = connection.Transports.Where(candidate => candidate.Link.Peer is null).ToArray();
        foreach (var connected in transports)
        {
            var connectedIce = connected.IceTransport;
            if (connectedIce.LocalCandidates.Count > 0 && connectedIce.RemoteCandidates.Count > 0)
            {
                connectedIce.SelectedPair = new RtcIceCandidatePair(connectedIce.LocalCandidates[^1], connectedIce.RemoteCandidates[0], connection.Now);
                connectedIce.FireEvent(new Event("selectedcandidatepairchange"));
            }

            connectedIce.SetState(RtcIceTransportState.Connected);
            connected.SetState(RtcDtlsTransportState.Connecting);
        }

        connection.UpdateConnectionStates();
        connection.QueueTask(() =>
        {
            if (connection.IsClosed || RemotePeer is not { IsClosed: false })
                return;

            // The provider authenticates the remote peer: its certificate is not known
            foreach (var connected in transports)
            {
                connected.SetState(RtcDtlsTransportState.Connected);
            }

            connection.UpdateConnectionStates();
            ConnectSctp();
            connection.OnMediaFlowChanged();
        });
    }

    /// <summary>
    /// Establishes the SCTP association, when both descriptions have a data channel media description. An association that is
    /// already established is replaced when its transport was handed over to another connection.
    /// </summary>
    public void ConnectSctp()
    {
        EstablishSctpAssociation();

        // After the tasks that open the channels
        if (_receivedPackets.Count > 0 && !IsSctpPending)
        {
            connection.QueueTask(ProcessReceivedPackets);
        }
    }

    private void EstablishSctpAssociation()
    {
        if (connection.IsClosed || connection.Sctp is not { State: RtcSctpTransportState.Connecting or RtcSctpTransportState.Connected } sctp || !connection.IsDataNegotiated)
            return;

        var transport = sctp.Transport;
        if (transport.State != RtcDtlsTransportState.Connected)
            return;

        var peerSctp = Peer?.Sctp;
        if (peerSctp is null && RemotePeer is null)
            return;

        if (sctp.State == RtcSctpTransportState.Connected && ReferenceEquals(sctp.Peer, peerSctp))
            return;

        sctp.Peer = peerSctp;
        sctp.SetState(RtcSctpTransportState.Connected);
        foreach (var channel in connection.DataChannels.ToArray())
        {
            if (transport.IsClient is { } isClient)
            {
                connection.DataChannels.AssignId(channel, isClient);
            }

            if (channel.State == RtcDataChannelState.Connecting)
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
            Priority = channel.Priority,
        };
        var label = channel.Label;
        peer.QueueTask(() => peer.Network.Receive(() =>
        {
            if (peer.IsClosed)
                return;

            // https://w3c.github.io/webrtc-pc/#announce-datachannel: the channel is open when the datachannel event is fired
            var remote = new RtcDataChannel(peer, label, init, RtcDataChannelState.Open) { OpenSent = true };
            peer.AddRemoteDataChannel(remote);
            connection.QueueTask(channel.AnnounceOpen);
            peer.FireEvent(new RtcDataChannelEvent("datachannel", new RtcDataChannelEventInit { Channel = remote }));
            remote.FireOpenEvent();
        }));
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
            if (remote is not null && !remote.IsClosed && channel.State == RtcDataChannelState.Connecting && !connection.IsClosed)
            {
                remotePeer.RaiseDataChannelOpened(remote);
            }

            channel.AnnounceOpen();
        });
    }

    /// <summary>Whether a channel of the page uses an SCTP stream identifier. Called from any thread.</summary>
    public bool IsDataChannelIdReserved(ushort id) => connection.DataChannels.IsIdUsed(id);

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
            connection.DataChannels.FindOpen(id)?.OnMessageReceived(data, isText);
        });
    }

    /// <summary>A peer outside of the process closed a channel: the channel of the page closes. Called from any thread.</summary>
    public void OnRemoteDataChannelClosed(ushort id)
    {
        connection.QueueTask(() =>
        {
            var channel = connection.DataChannels.Find(id);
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
        channel.Counters.MessagesSent++;
        channel.Counters.BytesSent += data.Length;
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

        peer.QueueTask(() => peer.Network.Receive(() => peer.DataChannels.FindOpen(id.Value)?.OnMessageReceived(data, isText)));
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
            peer.QueueTask(() => peer.Network.Receive(() =>
            {
                var remote = peer.DataChannels.Find(id.Value);
                if (remote is null)
                    return;

                remote.OnRemoteClosing();
                peer.QueueTask(() => remote.AnnounceClosed());
            }));
        }

        connection.QueueTask(() => channel.AnnounceClosed());
    }

    /// <summary>The connection was closed: the remote connection sees its DTLS transports and its data channels close.</summary>
    public void OnClosed()
    {
        _receivedPackets.Clear();
        if (_remoteConnecting is { } remoteConnecting)
        {
            _remoteConnecting = null;
            remoteConnecting.Cancel();
            remoteConnecting.Dispose();
        }

        RemotePeer?.OnConnectionClosed();
        foreach (var transport in connection.Transports)
        {
            transport.Link.OnClosed();
        }
    }

    private void OnPeerClosed()
    {
        if (connection.IsClosed)
            return;

        AbortSctp();
        foreach (var transport in connection.Transports)
        {
            transport.SetState(RtcDtlsTransportState.Closed);
        }

        connection.UpdateConnectionStates();
        connection.OnMediaFlowChanged();
    }

    /// <summary>The remote peer closed the SCTP association: the data channels close.</summary>
    public void AbortSctp()
    {
        _receivedPackets.Clear();
        foreach (var channel in connection.DataChannels.ToArray())
        {
            if (channel.State == RtcDataChannelState.Closed)
                continue;

            channel.OnRemoteClosing();

            // The SCTP association was aborted: the channels are closed with an error
            connection.QueueTask(() => channel.AnnounceClosed(new RtcError(new RtcErrorInit { ErrorDetail = RtcErrorDetailType.SctpFailure, SctpCauseCode = 12 }, "The remote peer closed the connection.")));
        }

        connection.Sctp?.SetState(RtcSctpTransportState.Closed);
    }
}
