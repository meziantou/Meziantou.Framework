using System.Text;
using Meziantou.Framework.WebPlatform.Media;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The host hooks of WebRTC (https://w3c.github.io/webrtc-pc/, <see cref="BrowsingContextOptions.WebRtc"/>).</summary>
public sealed class WebRtcOptions
{
    /// <summary>
    /// Gets or sets the network that connects the <c>RTCPeerConnection</c> objects of the pages to the peers that are not in
    /// the process. The connections of the process connect to each other without it. The default is null: a connection whose
    /// remote peer is not in the process does not connect (its ICE transport stays <c>new</c>).
    /// </summary>
    public RtcNetworkProvider? Provider { get; init; }
}

/// <summary>
/// The network that connects an <c>RTCPeerConnection</c> to a remote peer that is not in the process
/// (<see cref="WebRtcOptions.Provider"/>): the application implements the remote end of the connection with an
/// <see cref="RtcRemotePeer"/>, for example by relaying it to a WebRTC stack or by playing a scripted peer in a test.
/// </summary>
/// <remarks>
/// <para>
/// The library negotiates the session descriptions and the data channels as for a connection of the process. The pages
/// exchange the descriptions and the candidates with their own signaling (e.g. <c>fetch()</c> or a <c>WebSocket</c>), so the
/// application can read the description of the page in its signaling server and answer it.
/// </para>
/// <para>A provider can be shared by several browsing contexts, and used from any thread.</para>
/// </remarks>
public abstract class RtcNetworkProvider
{
    /// <summary>
    /// Connects a connection to its remote peer: the remote description of the connection names a peer that is not in the
    /// process (its ICE username fragment is unknown), and the connection has at least one remote candidate. The ICE
    /// transport is <c>checking</c> until the task completes: the connection is connected when it returns a peer, and its
    /// ICE transport fails when it returns null or fails. The token is canceled when the connection is closed.
    /// </summary>
    /// <param name="request">The descriptions and the candidates of the connection.</param>
    /// <param name="cancellationToken">Canceled when the connection is closed.</param>
    /// <returns>The remote peer, or null when the peer cannot be reached.</returns>
    public abstract Task<RtcRemotePeer?> ConnectAsync(RtcConnectionRequest request, CancellationToken cancellationToken);
}

/// <summary>A connection to a remote peer, given to <see cref="RtcNetworkProvider.ConnectAsync"/>.</summary>
public sealed class RtcConnectionRequest
{
    internal RtcConnectionRequest(CallbackContext context, string localDescription, string remoteDescription, string localUsernameFragment, string remoteUsernameFragment, string? remoteFingerprint, string localFingerprint, IReadOnlyList<string> remoteCandidates, bool? isDtlsClient)
    {
        Context = context;
        LocalDescription = localDescription;
        RemoteDescription = remoteDescription;
        LocalUsernameFragment = localUsernameFragment;
        RemoteUsernameFragment = remoteUsernameFragment;
        RemoteFingerprint = remoteFingerprint;
        LocalFingerprint = localFingerprint;
        RemoteCandidates = remoteCandidates;
        IsDtlsClient = isDtlsClient;
    }

    /// <summary>Gets the context of the window (or the worker) of the connection.</summary>
    public CallbackContext Context { get; }

    /// <summary>Gets the SDP of the local description of the connection.</summary>
    public string LocalDescription { get; }

    /// <summary>Gets the SDP of the remote description of the connection.</summary>
    public string RemoteDescription { get; }

    /// <summary>Gets the ICE username fragment of the local description.</summary>
    public string LocalUsernameFragment { get; }

    /// <summary>Gets the ICE username fragment of the remote description: it identifies the remote peer.</summary>
    public string RemoteUsernameFragment { get; }

    /// <summary>Gets the SHA-256 fingerprint of the DTLS certificate of the remote description (e.g. <c>AB:CD:...</c>), or null when it has none.</summary>
    public string? RemoteFingerprint { get; }

    /// <summary>Gets the SHA-256 fingerprint of the DTLS certificate of the connection (e.g. <c>AB:CD:...</c>).</summary>
    public string LocalFingerprint { get; }

    /// <summary>Gets the remote candidates of the connection (the <c>candidate</c> attributes, e.g. <c>candidate:1 1 udp 2122260223 192.0.2.1 50000 typ host</c>).</summary>
    public IReadOnlyList<string> RemoteCandidates { get; }

    /// <summary>Gets whether the connection is the DTLS client (its <c>a=setup</c> is <c>active</c>), or null when the role is not negotiated.</summary>
    public bool? IsDtlsClient { get; }
}

/// <summary>
/// The remote end of an <c>RTCPeerConnection</c> connected by an <see cref="RtcNetworkProvider"/>. The application overrides
/// the <c>On...</c> methods to receive what the page sends, and calls the other methods to send to the page.
/// </summary>
/// <remarks>
/// <para>
/// The <c>On...</c> methods are called on the thread of the event loop of the connection: they should not block. The other
/// methods can be called from any thread: their effects are queued as tasks of the event loop.
/// </para>
/// <para>
/// The media of the remote tracks of the page is produced by the <see cref="RtcRemoteMediaSource"/> of their media
/// description (<see cref="SetMediaSource"/>).
/// </para>
/// </remarks>
public abstract class RtcRemotePeer
{
    private readonly Lock _lock = new();
    private readonly Dictionary<ushort, RtcRemoteDataChannel> _channels = [];
    private readonly RtcStreamIdAllocator _ids = new();
    private readonly Dictionary<string, RtcRemoteMediaSource> _mediaSources = new(StringComparer.Ordinal);
    private RtcPeerConnection? _connection;
    private bool _closed;

    /// <summary>Gets whether the connection is closed, by the page or by <see cref="Close"/>.</summary>
    public bool IsClosed
    {
        get
        {
            lock (_lock)
            {
                return _closed;
            }
        }
    }

    /// <summary>Gets the data channels that are open.</summary>
    public IReadOnlyList<RtcRemoteDataChannel> DataChannels
    {
        get
        {
            lock (_lock)
            {
                return [.. _channels.Values];
            }
        }
    }

    /// <summary>
    /// A data channel of the page opened: a channel created by the page (<c>createDataChannel()</c>, or a negotiated channel
    /// once the SCTP association is established). The default implementation does nothing.
    /// </summary>
    /// <param name="channel">The channel.</param>
    protected virtual void OnDataChannelOpened(RtcRemoteDataChannel channel)
    {
    }

    /// <summary>The page sent a message on a data channel. The default implementation does nothing.</summary>
    /// <param name="channel">The channel.</param>
    /// <param name="data">The message: UTF-8 text when <paramref name="isText"/> is true, binary data otherwise.</param>
    /// <param name="isText">Whether the message is text (a string) or binary data (an <c>ArrayBuffer</c>, a <c>Blob</c>...).</param>
    protected virtual void OnMessageReceived(RtcRemoteDataChannel channel, ReadOnlyMemory<byte> data, bool isText)
    {
    }

    /// <summary>A data channel was closed by the page, or because the connection was closed. The default implementation does nothing.</summary>
    /// <param name="channel">The channel.</param>
    protected virtual void OnDataChannelClosed(RtcRemoteDataChannel channel)
    {
    }

    /// <summary>
    /// The page closed the connection (<c>close()</c>, or its document was unloaded or destroyed). It is called once, unless
    /// the peer called <see cref="Close"/> first. When the page closed the connection before
    /// <see cref="RtcNetworkProvider.ConnectAsync"/> returned the peer, it is called by the thread that completes the task. The
    /// default implementation does nothing.
    /// </summary>
    protected virtual void OnClosed()
    {
    }

    /// <summary>
    /// Opens a data channel to the page: the page gets a <c>datachannel</c> event, as for the DCEP open message of a remote
    /// peer. The channel can be used once the method returns: the messages are delivered after the event.
    /// </summary>
    /// <param name="label">The label of the channel.</param>
    /// <param name="protocol">The subprotocol of the channel.</param>
    /// <param name="id">The SCTP stream identifier, or null to use the first one that is free for the DTLS role of the remote peer.</param>
    /// <returns>The channel, or null when the connection is closed, the SCTP association is not established, or no identifier is free.</returns>
    public RtcRemoteDataChannel? OpenDataChannel(string label, string protocol = "", ushort? id = null)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(protocol);
        RtcPeerConnection connection;
        RtcRemoteDataChannel channel;
        lock (_lock)
        {
            if (_closed || _connection is null)
                return null;

            connection = _connection;
            var isClient = connection.IsDtlsClient;
            if (id is null)
            {
                // The remote peer has the other DTLS role: the client uses the even identifiers
                id = _ids.FindFree(even: isClient is false, connection.Network.IsDataChannelIdReserved);
                if (id is null)
                    return null;
            }
            else if (_channels.ContainsKey(id.Value))
            {
                return null;
            }

            channel = new RtcRemoteDataChannel(this, id.Value, label, protocol, negotiated: false);
            _channels.Add(id.Value, channel);
            _ids.Use(id.Value);
        }

        connection.Network.OnRemoteDataChannelOpened(channel);
        return channel;
    }

    /// <summary>
    /// Sets the media that the remote peer sends on a media description: the remote track of the page whose transceiver has
    /// the <paramref name="mid"/> plays it (it is unmuted) while the transceiver receives. Null stops sending (the track is muted).
    /// </summary>
    /// <param name="mid">The media identifier of the media description (<c>a=mid</c>).</param>
    /// <param name="source">The media, or null.</param>
    public void SetMediaSource(string mid, RtcRemoteMediaSource? source)
    {
        ArgumentNullException.ThrowIfNull(mid);
        RtcPeerConnection? connection;
        lock (_lock)
        {
            if (source is null)
            {
                _mediaSources.Remove(mid);
            }
            else
            {
                _mediaSources[mid] = source;
            }

            connection = _closed ? null : _connection;
        }

        connection?.OnRemoteMediaSourceChanged();
    }

    /// <summary>Closes the connection from the remote peer: the data channels of the page close, and its DTLS transport is closed.</summary>
    public void Close()
    {
        RtcPeerConnection? connection;
        RtcRemoteDataChannel[] channels;
        lock (_lock)
        {
            if (_closed)
                return;

            _closed = true;
            connection = _connection;
            channels = [.. _channels.Values];
            _channels.Clear();
            _mediaSources.Clear();
        }

        foreach (var channel in channels)
        {
            channel.MarkClosed();
        }

        connection?.Network.OnRemotePeerClosed();
    }

    internal void RaiseDataChannelOpened(RtcRemoteDataChannel channel) => OnDataChannelOpened(channel);

    internal void RaiseMessageReceived(RtcRemoteDataChannel channel, ReadOnlyMemory<byte> data, bool isText) => OnMessageReceived(channel, data, isText);

    internal void RaiseDataChannelClosed(RtcRemoteDataChannel channel) => OnDataChannelClosed(channel);

    internal RtcPeerConnection? Connection
    {
        get
        {
            lock (_lock)
            {
                return _closed ? null : _connection;
            }
        }
    }

    internal bool Attach(RtcPeerConnection connection)
    {
        lock (_lock)
        {
            if (_closed || _connection is not null)
                return false;

            _connection = connection;
            return true;
        }
    }

    internal RtcRemoteMediaSource? GetMediaSource(string mid)
    {
        lock (_lock)
        {
            return _closed ? null : _mediaSources.GetValueOrDefault(mid);
        }
    }

    internal RtcRemoteDataChannel? GetDataChannel(ushort id)
    {
        lock (_lock)
        {
            return _channels.GetValueOrDefault(id);
        }
    }

    /// <summary>A channel of the page opened: it is added unless the remote peer already has a channel with this identifier.</summary>
    internal RtcRemoteDataChannel? AddPageDataChannel(ushort id, string label, string protocol, bool negotiated)
    {
        lock (_lock)
        {
            if (_closed)
                return null;

            if (_channels.TryGetValue(id, out var existing))
                return negotiated ? existing : null;

            var channel = new RtcRemoteDataChannel(this, id, label, protocol, negotiated);
            _channels.Add(id, channel);
            _ids.Use(id);
            return channel;
        }
    }

    internal bool RemoveDataChannel(RtcRemoteDataChannel channel)
    {
        lock (_lock)
        {
            if (!_channels.TryGetValue(channel.Id, out var existing) || !ReferenceEquals(existing, channel))
                return false;

            _channels.Remove(channel.Id);
            _ids.Release(channel.Id);
        }

        channel.MarkClosed();
        return true;
    }

    /// <summary>The page closed the connection: the channels are closed, then <see cref="OnClosed"/> is called.</summary>
    internal void OnConnectionClosed()
    {
        RtcRemoteDataChannel[] channels;
        lock (_lock)
        {
            if (_closed)
                return;

            _closed = true;
            channels = [.. _channels.Values];
            _channels.Clear();
            _mediaSources.Clear();
        }

        foreach (var channel in channels)
        {
            channel.MarkClosed();
            OnDataChannelClosed(channel);
        }

        OnClosed();
    }
}

/// <summary>A data channel between a page and an <see cref="RtcRemotePeer"/>, seen from the remote peer.</summary>
public sealed class RtcRemoteDataChannel
{
    private volatile bool _closed;

    internal RtcRemoteDataChannel(RtcRemotePeer peer, ushort id, string label, string protocol, bool negotiated)
    {
        Peer = peer;
        Id = id;
        Label = label;
        Protocol = protocol;
        Negotiated = negotiated;
    }

    /// <summary>Gets the remote peer of the channel.</summary>
    public RtcRemotePeer Peer { get; }

    /// <summary>Gets the SCTP stream identifier of the channel.</summary>
    public ushort Id { get; }

    /// <summary>Gets the label of the channel.</summary>
    public string Label { get; }

    /// <summary>Gets the subprotocol of the channel.</summary>
    public string Protocol { get; }

    /// <summary>Gets whether the channel was negotiated by the application (<c>negotiated: true</c>) rather than announced in band.</summary>
    public bool Negotiated { get; }

    /// <summary>Gets whether the channel is closed.</summary>
    public bool IsClosed => _closed;

    /// <summary>Sends a text message to the page: the channel of the page fires a <c>message</c> event whose data is a string.</summary>
    /// <param name="message">The message.</param>
    public void Send(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Send(Encoding.UTF8.GetBytes(message), isText: true);
    }

    /// <summary>Sends a binary message to the page: the data of the <c>message</c> event is an <c>ArrayBuffer</c> or a <c>Blob</c>, depending on the <c>binaryType</c> of the channel.</summary>
    /// <param name="data">The message.</param>
    public void Send(ReadOnlySpan<byte> data) => Send(data.ToArray(), isText: false);

    private void Send(byte[] data, bool isText)
    {
        if (_closed || Peer.Connection is not { } connection)
            return;

        connection.Network.OnRemoteMessage(Id, data, isText);
    }

    /// <summary>Closes the channel: the channel of the page fires <c>closing</c>, then <c>close</c>.</summary>
    public void Close()
    {
        if (_closed)
            return;

        var connection = Peer.Connection;
        if (Peer.RemoveDataChannel(this))
        {
            connection?.Network.OnRemoteDataChannelClosed(Id);
        }
    }

    internal void MarkClosed() => _closed = true;
}

/// <summary>
/// The media that an <see cref="RtcRemotePeer"/> sends on a media description (<see cref="RtcRemotePeer.SetMediaSource"/>):
/// the video frames or the audio samples that the remote track of the page plays. The library pulls the media when a sink
/// needs it (a <c>video</c> element paints a frame, a <c>MediaRecorder</c> records, a Web Audio graph renders a quantum...).
/// </summary>
/// <remarks>The methods are called on the thread of the event loop of the connection.</remarks>
public abstract class RtcRemoteMediaSource
{
    /// <summary>
    /// Returns the video frame at a time, or null when there is no frame (an audio source, or no frame was received yet). The
    /// default implementation returns null.
    /// </summary>
    /// <param name="timestamp">The time since the track started to receive this source, measured with the clock of the event loop.</param>
    public virtual MediaVideoFrame? GetVideoFrame(TimeSpan timestamp) => null;

    /// <summary>Gets the number of audio channels of the samples of <see cref="ReadAudio"/>. The default is 1.</summary>
    public virtual int AudioChannelCount => 1;

    /// <summary>Gets the sample rate of the samples of <see cref="ReadAudio"/>, in hertz. The default is 48000.</summary>
    public virtual int AudioSampleRate => 48000;

    /// <summary>
    /// Reads the audio samples: <paramref name="destination"/> receives the interleaved samples (one per channel) of the frames
    /// from <paramref name="position"/>, as 32-bit floats between -1 and 1. The default implementation writes silence.
    /// </summary>
    /// <param name="position">The index of the first sample frame (the number of frames since the track started to receive this source).</param>
    /// <param name="destination">The buffer to fill: a whole number of frames.</param>
    public virtual void ReadAudio(long position, Span<float> destination) => destination.Clear();
}
