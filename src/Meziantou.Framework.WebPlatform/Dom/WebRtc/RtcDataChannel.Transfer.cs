using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Dom;

// The transfer of the data channels (https://w3c.github.io/webrtc-pc/#rtcdatachannel, "RTCDataChannel objects are transferable
// objects"), e.g. to a dedicated worker. The channel of the connection stays on the event loop of the connection: the transferred
// object is closed, and the channel forwards its messages and its state to the received channel through a relay.
public sealed partial class RtcDataChannel : IStructuredTransferable
{
    private bool _isTransferable = true;
    private bool _isDetached;
    private RtcDataChannelRelay? _relay;
    private double? _maxMessageSize;

    /// <summary>Creates the channel received by a transfer, in the global object of the receiver.</summary>
    private RtcDataChannel(GlobalScope global, TransferredDataChannel data)
    {
        var channel = data.Channel;
        _global = global;
        _isTransferable = false;
        _relay = data.Relay;
        _maxMessageSize = data.MaxMessageSize;
        _bufferedAmountLowThreshold = data.BufferedAmountLowThreshold;
        Label = channel.Label;
        Ordered = channel.Ordered;
        MaxPacketLifeTime = channel.MaxPacketLifeTime;
        MaxRetransmits = channel.MaxRetransmits;
        Protocol = channel.Protocol;
        Negotiated = channel.Negotiated;
        Id = data.Id;
        State = data.State;
        BufferedAmount = data.BufferedAmount;
        BinaryType = data.BinaryType;
    }

    /// <summary>Calls the received channel on its event loop when the channel was transferred; returns false when it was not.</summary>
    private bool Forward(Action<RtcDataChannel> action)
    {
        if (!_isDetached)
            return false;

        _relay!.Post(action);
        return true;
    }

    /// <summary>The channel of the connection opened: the received channel gets its identifier, and opens.</summary>
    private void AnnounceTransferredOpen(ushort? id, double? maxMessageSize)
    {
        Id = id;
        _maxMessageSize = maxMessageSize;
        AnnounceOpen();
    }

    /// <summary>The connection was closed by <c>RTCPeerConnection.close()</c>: the channel is closed without any event.</summary>
    internal void OnConnectionClosed()
    {
        OnLeavingOpenState();
        State = RtcDataChannelState.Closed;
        Forward(channel => channel.OnConnectionClosed());
    }

    void IStructuredTransferable.ValidateTransfer(bool serialized)
    {
        if (!_isTransferable)
            throw new DomException("The data channel can only be transferred by the task that created it", "DataCloneError");
    }

    ITransferredData IStructuredTransferable.Transfer()
    {
        _relay = new RtcDataChannelRelay(this);
        var data = new TransferredDataChannel(this, _relay);
        _isTransferable = false;
        _isDetached = true;
        return data;
    }

    /// <summary>
    /// Links a transferred channel of a connection with the received channel. The calls made before the channel is received are
    /// run once it is, in order.
    /// </summary>
    private sealed class RtcDataChannelRelay(RtcDataChannel source)
    {
        private readonly Lock _lock = new();
        private readonly List<Action<RtcDataChannel>> _pending = [];
        private RtcDataChannel? _received;

        /// <summary>Queues a task that calls the received channel, from the event loop of the connection.</summary>
        public void Post(Action<RtcDataChannel> action)
        {
            lock (_lock)
            {
                if (_received is { } received)
                {
                    received._global!.QueueGlobalTask(() => action(received));
                }
                else
                {
                    _pending.Add(action);
                }
            }
        }

        /// <summary>The channel was received, on the event loop of the receiver.</summary>
        public void Connect(RtcDataChannel received)
        {
            lock (_lock)
            {
                _received = received;
                foreach (var action in _pending)
                {
                    received._global!.QueueGlobalTask(() => action(received));
                }

                _pending.Clear();
            }

            // The channel closes with the event loop of the received channel (e.g. its worker is terminated)
            _ = received._global!.EventLoop.WhenDisposed.ContinueWith(_ => Close(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        public void Send(byte[] data, bool isText) => source.Connection!.QueueTask(() =>
        {
            if (source.State == RtcDataChannelState.Open)
            {
                source.Connection.Network.SendMessage(source, data, isText);
            }
        });

        public void Close() => source.Connection!.QueueTask(source.CloseChannel);
    }

    /// <summary>The state of a transferred channel (read on the event loop of its connection), from which the receiving steps create the received channel.</summary>
    private sealed class TransferredDataChannel(RtcDataChannel channel, RtcDataChannelRelay relay) : ITransferredData
    {
        private RtcDataChannel? _received;

        public RtcDataChannel Channel { get; } = channel;

        public RtcDataChannelRelay Relay { get; } = relay;

        public ushort? Id { get; } = channel.Id;

        public RtcDataChannelState State { get; } = channel.State;

        public uint BufferedAmount { get; } = channel.BufferedAmount;

        public uint BufferedAmountLowThreshold { get; } = channel.BufferedAmountLowThreshold;

        public BinaryType BinaryType { get; } = channel.BinaryType;

        public double? MaxMessageSize { get; } = channel.Connection?.Sctp?.MaxMessageSize;

        public object Receive(GlobalScope? target)
        {
            if (_received is null)
            {
                // The interface is only exposed to the windows and to the dedicated workers
                if (target is null || (!target.Exposure.HasFlag(ExposureSet.Window) && !target.Exposure.HasFlag(ExposureSet.DedicatedWorker)))
                {
                    Relay.Close();
                    throw new DomException("The data channel cannot be received", "DataCloneError");
                }

                _received = new RtcDataChannel(target, this);
                Relay.Connect(_received);
            }

            return _received;
        }
    }
}
