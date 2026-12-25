using System.Text;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// A data channel of an <see cref="RtcPeerConnection"/> (https://w3c.github.io/webrtc-pc/#rtcdatachannel): a two-way
/// channel of messages with the remote peer, over the SCTP transport of the connection. The SCTP association of the library
/// is emulated in the process: the messages are delivered to the channel of the remote connection with the same identifier,
/// by tasks of its event loop.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel"/>
[IdlInterface("RTCDataChannel", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel")]
public sealed partial class RtcDataChannel : EventTarget
{
    private readonly GlobalScope? _global;
    private uint _bufferedAmountLowThreshold;

    internal RtcDataChannel(RtcPeerConnection connection, string label, RtcDataChannelInit init, RtcDataChannelState state)
    {
        _global = connection.Global;
        Connection = connection;
        Label = label;
        Ordered = init.Ordered;
        MaxPacketLifeTime = init.MaxPacketLifeTime;
        MaxRetransmits = init.MaxRetransmits;
        Protocol = init.Protocol;
        Negotiated = init.Negotiated;
        Id = init.Id;
        Priority = init.Priority;
        StatsId = connection.CreateStatsId();
        State = state;

        // The channel can only be transferred by the task that creates it ([[IsTransferable]])
        connection.QueueTask(() => _isTransferable = false);
    }

    internal override GlobalScope? RelevantGlobal => _global;

    /// <summary>The identifier of the channel in the identifier of its statistics object.</summary>
    internal string StatsId { get; } = "";

    internal RtcDataChannelCounters Counters { get; } = new();

    /// <summary>The connection of the channel, or null for a channel received by a transfer (its relay sends to the channel of the connection).</summary>
    internal RtcPeerConnection? Connection { get; }

    /// <summary>Whether the in-band channel was announced to the remote peer (the DCEP open message was sent).</summary>
    internal bool OpenSent { get; set; }

    /// <summary>Gets the label of the channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-label"/>
    [IdlMember("label", "https://w3c.github.io/webrtc-pc/#dom-datachannel-label")]
    public string Label { get; }

    /// <summary>Gets whether the messages are delivered in order.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-ordered"/>
    [IdlMember("ordered", "https://w3c.github.io/webrtc-pc/#dom-datachannel-ordered")]
    public bool Ordered { get; }

    /// <summary>Gets the time during which a message is retransmitted (unreliable mode).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-maxpacketlifetime"/>
    [IdlMember("maxPacketLifeTime", "https://w3c.github.io/webrtc-pc/#dom-datachannel-maxpacketlifetime")]
    public ushort? MaxPacketLifeTime { get; }

    /// <summary>Gets the maximum number of retransmissions of a message (unreliable mode).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-maxretransmits"/>
    [IdlMember("maxRetransmits", "https://w3c.github.io/webrtc-pc/#dom-datachannel-maxretransmits")]
    public ushort? MaxRetransmits { get; }

    /// <summary>Gets the subprotocol of the channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-protocol"/>
    [IdlMember("protocol", "https://w3c.github.io/webrtc-pc/#dom-datachannel-protocol")]
    public string Protocol { get; }

    /// <summary>Gets whether the channel was negotiated by the application.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-negotiated"/>
    [IdlMember("negotiated", "https://w3c.github.io/webrtc-pc/#dom-datachannel-negotiated")]
    public bool Negotiated { get; }

    /// <summary>Gets the identifier of the channel (the SCTP stream), or null until the DTLS role is known.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-id"/>
    [IdlMember("id", "https://w3c.github.io/webrtc-pc/#dom-datachannel-id")]
    public ushort? Id { get; internal set; }

    /// <summary>Gets the priority of the channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-priority/#dom-rtcdatachannel-priority"/>
    [IdlMember("priority", "https://w3c.github.io/webrtc-priority/#dom-rtcdatachannel-priority")]
    public RtcPriorityType Priority { get; } = RtcPriorityType.Low;

    /// <summary>Gets the state of the channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-readystate"/>
    [IdlMember("readyState", "https://w3c.github.io/webrtc-pc/#dom-datachannel-readystate")]
    public RtcDataChannelState ReadyState => _isDetached ? RtcDataChannelState.Closed : State;

    /// <summary>The state of the channel of the connection: the transfer of the channel closes the object, not the channel.</summary>
    internal RtcDataChannelState State { get; set; }

    /// <summary>Gets the number of bytes of the messages that are not sent yet.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-bufferedamount"/>
    [IdlMember("bufferedAmount", "https://w3c.github.io/webrtc-pc/#dom-datachannel-bufferedamount")]
    public uint BufferedAmount { get; private set; }

    /// <summary>Gets or sets the threshold below which <c>bufferedamountlow</c> is fired.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-bufferedamountlowthreshold"/>
    [IdlMember("bufferedAmountLowThreshold", "https://w3c.github.io/webrtc-pc/#dom-datachannel-bufferedamountlowthreshold")]
    public uint BufferedAmountLowThreshold
    {
        get => _bufferedAmountLowThreshold;
        set => _bufferedAmountLowThreshold = value;
    }

    /// <summary>Gets or sets the type of the binary messages: <c>blob</c> or <c>arraybuffer</c> (the default).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-datachannel-binarytype"/>
    [IdlMember("binaryType", "https://w3c.github.io/webrtc-pc/#dom-datachannel-binarytype")]
    public BinaryType BinaryType { get; set; } = BinaryType.ArrayBuffer;

    /// <summary>Gets or sets the handler of the <c>open</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onopen"/>
    [IdlMember("onopen", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onopen")]
    public Action<Event>? OnOpen
    {
        get => GetEventHandler("open");
        set => SetEventHandler("open", value);
    }

    /// <summary>Gets or sets the handler of the <c>bufferedamountlow</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onbufferedamountlow"/>
    [IdlMember("onbufferedamountlow", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onbufferedamountlow")]
    public Action<Event>? OnBufferedAmountLow
    {
        get => GetEventHandler("bufferedamountlow");
        set => SetEventHandler("bufferedamountlow", value);
    }

    /// <summary>Gets or sets the handler of the <c>error</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onerror"/>
    [IdlMember("onerror", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onerror")]
    public Action<Event>? OnError
    {
        get => GetEventHandler("error");
        set => SetEventHandler("error", value);
    }

    /// <summary>Gets or sets the handler of the <c>closing</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onclosing"/>
    [IdlMember("onclosing", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onclosing")]
    public Action<Event>? OnClosing
    {
        get => GetEventHandler("closing");
        set => SetEventHandler("closing", value);
    }

    /// <summary>Gets or sets the handler of the <c>close</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onclose"/>
    [IdlMember("onclose", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onclose")]
    public Action<Event>? OnClose
    {
        get => GetEventHandler("close");
        set => SetEventHandler("close", value);
    }

    /// <summary>Gets or sets the handler of the <c>message</c> event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onmessage"/>
    [IdlMember("onmessage", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-onmessage")]
    public Action<Event>? OnMessage
    {
        get => GetEventHandler("message");
        set => SetEventHandler("message", value);
    }

    /// <summary>Closes the channel (https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-close): the messages that are buffered are sent first.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-close"/>
    [IdlMember("close", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-close")]
    public void Close()
    {
        if (ReadyState is RtcDataChannelState.Closing or RtcDataChannelState.Closed)
            return;

        CloseChannel();
    }

    private void CloseChannel()
    {
        if (State is RtcDataChannelState.Closing or RtcDataChannelState.Closed)
            return;

        OnLeavingOpenState();
        State = RtcDataChannelState.Closing;
        if (Connection is null)
        {
            _relay!.Close();
        }
        else
        {
            Connection.Network.CloseDataChannel(this);
        }
    }

    /// <summary>
    /// Sends a message (https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-send): a text message for a string, a binary
    /// message for a <see cref="Blob"/> or bytes (a <see cref="byte"/> array or a buffer source of the script engine).
    /// </summary>
    /// <param name="data">The message.</param>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the channel is not open.</exception>
    /// <exception cref="TypeErrorException">The message is larger than the maximum message size of the SCTP transport.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-send"/>
    [IdlMember("send", "https://w3c.github.io/webrtc-pc/#dom-rtcdatachannel-send")]
    public void Send(object data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (ReadyState != RtcDataChannelState.Open)
            throw DomException.InvalidState("Failed to execute 'send' on 'RTCDataChannel': RTCDataChannel.readyState is not 'open'.");

        var (bytes, isText) = data switch
        {
            string text => (Encoding.UTF8.GetBytes(InfraString.ToScalarValueString(text)), true),
            Blob blob => (blob.Data.ToArray(), false),
            byte[] buffer => (buffer.ToArray(), false),
            ReadOnlyMemory<byte> memory => (memory.ToArray(), false),
            Scripting.JsBufferSource bufferSource => (bufferSource.Bytes.ToArray(), false),
            _ => (Encoding.UTF8.GetBytes(InfraString.ToScalarValueString(data.ToString() ?? "")), true),
        };

        if ((Connection is null ? _maxMessageSize : Connection.Sctp?.MaxMessageSize) is { } maxMessageSize && bytes.Length > maxMessageSize)
            throw new TypeErrorException("Failed to execute 'send' on 'RTCDataChannel': The message is larger than the maximum message size.");

        BufferedAmount += (uint)bytes.Length;
        if (Connection is null)
        {
            _relay!.Send(bytes, isText);
        }
        else
        {
            Connection.Network.SendMessage(this, bytes, isText);
        }
    }

    /// <summary>The message was sent: the buffered amount decreases, and <c>bufferedamountlow</c> is fired when it crosses the threshold.</summary>
    internal void OnMessageSent(int length)
    {
        if (Forward(channel => channel.OnMessageSent(length)))
            return;

        var previous = BufferedAmount;
        BufferedAmount = (uint)Math.Max(0, (long)BufferedAmount - length);
        if (previous > _bufferedAmountLowThreshold && BufferedAmount <= _bufferedAmountLowThreshold && State != RtcDataChannelState.Closed)
        {
            FireEvent(new Event("bufferedamountlow"));
        }
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-announce-the-rtcdatachannel-as-open</summary>
    internal void AnnounceOpen()
    {
        if (Connection is { IsClosed: true } || State != RtcDataChannelState.Connecting)
            return;

        State = RtcDataChannelState.Open;
        if (Connection is not null)
        {
            Connection.OpenedDataChannelCount++;
        }

        var id = Id;
        var maxMessageSize = Connection?.Sctp?.MaxMessageSize;
        if (!Forward(channel => channel.AnnounceTransferredOpen(id, maxMessageSize)))
        {
            FireEvent(new Event("open"));
        }
    }

    /// <summary>Fires <c>open</c> at a channel created by the remote peer, after the <c>datachannel</c> event.</summary>
    internal void FireOpenEvent()
    {
        if (Connection is not { IsClosed: true } && State == RtcDataChannelState.Open && !Forward(channel => channel.FireOpenEvent()))
        {
            FireEvent(new Event("open"));
        }
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#receiving-messages-on-a-rtcdatachannel</summary>
    internal void OnMessageReceived(byte[] data, bool isText)
    {
        if (State != RtcDataChannelState.Open)
            return;

        Counters.MessagesReceived++;
        Counters.BytesReceived += data.Length;
        if (Forward(channel => channel.OnMessageReceived(data, isText)))
            return;

        object value = isText
            ? Encoding.UTF8.GetString(data)
            : BinaryType == BinaryType.ArrayBuffer ? data : new Blob([data]);
        FireEvent(new MessageEvent("message", new MessageEventInit { Data = value }));
    }

    private void OnLeavingOpenState()
    {
        if (State == RtcDataChannelState.Open)
        {
            if (Connection is not null)
            {
                Connection.ClosedDataChannelCount++;
            }
        }
    }

    /// <summary>The closing procedure started by the remote peer: <c>closing</c> is fired.</summary>
    internal void OnRemoteClosing()
    {
        if (State is RtcDataChannelState.Closing or RtcDataChannelState.Closed)
            return;

        OnLeavingOpenState();
        State = RtcDataChannelState.Closing;
        if (!Forward(channel => channel.OnRemoteClosing()))
        {
            FireEvent(new Event("closing"));
        }
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#announcing-a-data-channel-as-closed</summary>
    internal void AnnounceClosed(RtcError? error = null)
    {
        if (State == RtcDataChannelState.Closed)
            return;

        OnLeavingOpenState();
        State = RtcDataChannelState.Closed;
        Connection?.DataChannels.Remove(this);
        if (Forward(channel => channel.AnnounceClosed(error)))
            return;

        if (error is not null)
        {
            FireEvent(new RtcErrorEvent("error", new RtcErrorEventInit { Error = error }));
        }

        FireEvent(new Event("close"));
    }
}
