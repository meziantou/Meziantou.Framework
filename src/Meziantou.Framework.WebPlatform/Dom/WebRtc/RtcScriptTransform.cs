using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The type of the frames of an <see cref="RtcRtpScriptTransform"/> (https://w3c.github.io/webrtc-encoded-transform/#enumdef-rtcrtpscripttransformtype).</summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#enumdef-rtcrtpscripttransformtype"/>
[IdlInterface("RTCRtpScriptTransformType", "https://w3c.github.io/webrtc-encoded-transform/#enumdef-rtcrtpscripttransformtype")]
public enum RtcRtpScriptTransformType
{
    /// <summary>The frames are packetized as SFrame frames (not supported).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformtype-sframe"/>
    [IdlMember("sframe", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformtype-sframe")]
    SFrame,
}

/// <summary>The worker of an <see cref="RtcRtpScriptTransform"/> and its parameters (https://w3c.github.io/webrtc-encoded-transform/#dictdef-workerandparameters).</summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dictdef-workerandparameters"/>
[IdlInterface("WorkerAndParameters", "https://w3c.github.io/webrtc-encoded-transform/#dictdef-workerandparameters")]
public sealed class WorkerAndParameters
{
    /// <summary>Gets the worker.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-workerandparameters-worker"/>
    [IdlMember("worker", "https://w3c.github.io/webrtc-encoded-transform/#dom-workerandparameters-worker")]
    public required Worker Worker { get; init; }

    /// <summary>Gets the type of the frames.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-workerandparameters-type"/>
    [IdlMember("type", "https://w3c.github.io/webrtc-encoded-transform/#dom-workerandparameters-type")]
    public RtcRtpScriptTransformType? Type { get; init; }
}

/// <summary>
/// Runs a transform of the encoded frames of an <see cref="RtcRtpSender"/> or an <see cref="RtcRtpReceiver"/> in a dedicated
/// worker (https://w3c.github.io/webrtc-encoded-transform/#RTCRtpScriptTransform-interface): the worker receives an
/// <c>rtctransform</c> event with an <see cref="RtcRtpScriptTransformer"/>, whose streams give and take the frames.
/// </summary>
/// <remarks>
/// The frames are encoded and decoded by the codecs of <see cref="BrowsingContextOptions.MediaCodecs"/> (VP8 and Opus): the
/// media that has a transform does not flow when the codecs are not available.
/// </remarks>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#rtcrtpscripttransform"/>
[IdlInterface("RTCRtpScriptTransform", "https://w3c.github.io/webrtc-encoded-transform/#rtcrtpscripttransform")]
public sealed class RtcRtpScriptTransform
{
    private readonly WorkerAgent _agent;
    private readonly GlobalScope _global;

    // The transformer is created and used on the thread of the worker
    private RtcRtpScriptTransformer? _transformer;

    /// <summary>Creates a transform that runs in a worker (https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransform-rtcrtpscripttransform).</summary>
    /// <param name="worker">The worker.</param>
    /// <param name="options">The value given to the worker (<see cref="RtcRtpScriptTransformer.Options"/>), serialized.</param>
    /// <param name="transfer">The objects of <paramref name="options"/> to transfer.</param>
    /// <exception cref="DomException">A <c>DataCloneError</c> when the options cannot be serialized.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransform-rtcrtpscripttransform"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransform-rtcrtpscripttransform")]
    public RtcRtpScriptTransform(Worker worker, object? options = null, IReadOnlyList<object>? transfer = null)
    {
        ArgumentNullException.ThrowIfNull(worker);
        _global = worker.RelevantGlobal ?? throw DomException.InvalidState("The worker has no global object");
        _agent = worker.Agent;
        var serialized = PortMessage.Serialize(_global, options, transfer ?? []);
        _agent.Connect(() =>
        {
            if (_agent.Global is not DedicatedWorkerGlobalScope workerGlobal)
                return;

            _ = serialized.TryDeserialize(workerGlobal, out var data, out _);
            var transformer = new RtcRtpScriptTransformer(workerGlobal, this, data);
            _transformer = transformer;
            workerGlobal.FireEvent(new RtcTransformEvent("rtctransform", transformer));
        });
    }

    /// <summary>Creates a transform that runs in a worker (https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransform-rtcrtpscripttransform).</summary>
    /// <param name="workerAndParameters">The worker and its parameters.</param>
    /// <param name="options">The value given to the worker (<see cref="RtcRtpScriptTransformer.Options"/>), serialized.</param>
    /// <param name="transfer">The objects of <paramref name="options"/> to transfer.</param>
    /// <exception cref="DomException">A <c>DataCloneError</c> when the options cannot be serialized, or a <c>NotSupportedError</c> for the SFrame type.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransform-rtcrtpscripttransform"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransform-rtcrtpscripttransform")]
    public RtcRtpScriptTransform(WorkerAndParameters workerAndParameters, object? options = null, IReadOnlyList<object>? transfer = null)
        : this(GetWorker(workerAndParameters), options, transfer)
    {
    }

    private static Worker GetWorker(WorkerAndParameters workerAndParameters)
    {
        ArgumentNullException.ThrowIfNull(workerAndParameters);
        if (workerAndParameters.Type is not null)
            throw new DomException("The SFrame packetization is not supported", "NotSupportedError");

        return workerAndParameters.Worker;
    }

    /// <summary>The sender or the receiver of the transform, or null (used on the thread of the connection).</summary>
    internal object? Attached { get; private set; }

    // A transform is the one of a single sender or receiver, also after it is removed
    private bool _used;

    /// <summary>
    /// The steps of the setters of the <c>transform</c> attributes
    /// (https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpsender-transform): returns whether the transform changed.
    /// </summary>
    internal static bool Attach(ref RtcRtpScriptTransform? current, RtcRtpScriptTransform? value, object target, RtcTransformSide side)
    {
        if (ReferenceEquals(current, value))
            return false;

        if (value is { _used: true })
            throw DomException.InvalidState("The transform is already used by a sender or a receiver");

        if (current is { } previous)
        {
            previous.Attached = null;
        }

        current = value;
        if (value is not null)
        {
            value._used = true;
            value.Attached = target;
            value.Post(transformer => transformer.Side = side);
        }

        return true;
    }

    /// <summary>The connection has a frame for the transform.</summary>
    internal void PostFrame(RtcEncodedFramePacket packet) => Post(transformer => transformer.Enqueue(packet));

    /// <summary>Runs an action on the thread of the worker, after the transformer was created.</summary>
    private void Post(Action<RtcRtpScriptTransformer> action) => _agent.Connect(() =>
    {
        if (_transformer is { } transformer)
        {
            action(transformer);
        }
    });

    /// <summary>The transformer wrote a frame (called on the thread of the worker).</summary>
    internal void PostWrittenFrame(RtcEncodedFramePacket packet) => _global.EventLoop.QueueTask(() => packet.Client.OnFrameWritten(this, packet));

    /// <summary>The transformer requests a key frame from the encoder of its sender, or from the remote sender (called on the thread of the worker).</summary>
    internal void PostKeyFrameNeeded(string? rid) => _global.EventLoop.QueueTask(() =>
    {
        switch (Attached)
        {
            case RtcRtpSender sender:
                sender.KeyFrameRequested = true;
                break;

            case RtcRtpReceiver { Source: var source }:
                source.RemoteSender?.RequestKeyFrame(rid);
                source.RemoteFeed?.RequestKeyFrame(rid);
                break;
        }
    });

    /// <summary>The remote receiver requests a key frame from the sender of the transform.</summary>
    internal void PostKeyFrameRequest(string? rid) => Post(transformer => transformer.OnKeyFrameRequest(rid));
}

/// <summary>The kind of media and the direction of an <see cref="RtcRtpScriptTransformer"/>.</summary>
/// <param name="IsSender">Whether the transform is the one of a sender.</param>
/// <param name="IsVideo">Whether the media is video.</param>
/// <param name="Rids">The identifiers of the encodings of the sender.</param>
internal sealed record RtcTransformSide(bool IsSender, bool IsVideo, IReadOnlyList<string> Rids);

/// <summary>
/// The side of an <see cref="RtcRtpScriptTransform"/> in its worker (https://w3c.github.io/webrtc-encoded-transform/#RTCRtpScriptTransformer-interface):
/// the frames are read from <see cref="Readable"/>, and the frames to send (or to decode) are written to <see cref="Writable"/>.
/// </summary>
/// <remarks>
/// Only the frames of the transformer can be written, in their order: the other ones (created by the scripts, written twice or
/// out of order) are dropped (https://w3c.github.io/webrtc-encoded-transform/#stream-processing). The data of the written
/// frames is detached.
/// </remarks>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#rtcrtpscripttransformer"/>
[IdlInterface("RTCRtpScriptTransformer", "https://w3c.github.io/webrtc-encoded-transform/#rtcrtpscripttransformer")]
public sealed class RtcRtpScriptTransformer : EventTarget
{
    /// <summary>The largest number of frames that wait for a read, to bound the memory: the oldest one is dropped.</summary>
    private const int MaxPendingFrames = 256;

    private readonly GlobalScope _global;
    private readonly RtcRtpScriptTransform _transform;
    private readonly PlatformReadableStream _readable;
    private readonly PlatformWritableStream _writable;
    private readonly Queue<RtcEncodedFramePacket> _frames = new();
    private readonly List<TaskCompletionSource<ulong>> _keyFrameRequests = [];
    private int _pendingReads;
    private bool _readableClosed;
    private long _lastEnqueuedCounter;
    private long _lastWrittenCounter;

    internal RtcRtpScriptTransformer(DedicatedWorkerGlobalScope global, RtcRtpScriptTransform transform, object? options)
    {
        SetRelevantGlobalCore(global);
        _global = global;
        _transform = transform;
        Options = options;
        _readable = new PlatformReadableStream(Pull, _ =>
        {
            _readableClosed = true;
            _frames.Clear();
        });
        _writable = new PlatformWritableStream(Write, static () => { }, static _ => { });
    }

    /// <summary>The sender or the receiver of the transform, or null when the transform was never used.</summary>
    internal RtcTransformSide? Side { get; set; }

    /// <summary>Gets the <c>ReadableStream</c> of the encoded frames (<see cref="RtcEncodedVideoFrame"/> or <see cref="RtcEncodedAudioFrame"/>).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-readable"/>
    [IdlMember("readable", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-readable")]
    public object Readable => _readable;

    /// <summary>Gets the <c>WritableStream</c> of the frames to send, or to decode.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-writable"/>
    [IdlMember("writable", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-writable")]
    public object Writable => _writable;

    /// <summary>Gets the options given to the constructor of the <see cref="RtcRtpScriptTransform"/>.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-options"/>
    [IdlMember("options", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-options")]
    public object? Options { get; }

    /// <summary>Gets or sets the event handler of the <c>keyframerequest</c> event: the remote peer requests a key frame.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-onkeyframerequest"/>
    [IdlMember("onkeyframerequest", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-onkeyframerequest")]
    public Action<Event>? OnKeyframeRequest
    {
        get => GetEventHandler("keyframerequest");
        set => SetEventHandler("keyframerequest", value);
    }

    /// <summary>
    /// Requests a key frame from the encoder of a video sender
    /// (https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-generatekeyframe): the result is the RTP
    /// timestamp of the key frame, when it is given to <see cref="Readable"/>.
    /// </summary>
    /// <param name="rid">The identifier of an encoding of the sender, or null for all its encodings.</param>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-generatekeyframe"/>
    [IdlMember("generateKeyFrame", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-generatekeyframe")]
    public Task<ulong> GenerateKeyFrame(string? rid = null)
    {
        if (Side is not { IsSender: true, IsVideo: true } side)
            return Task.FromException<ulong>(DomException.InvalidState("The transform is not the one of a video sender"));

        if (rid is not null)
        {
            // https://datatracker.ietf.org/doc/html/rfc8851#section-10: alphanumeric characters only
            if (rid.Length is 0 or > 255 || !rid.All(char.IsAsciiLetterOrDigit))
                return Task.FromException<ulong>(new DomException("The rid is invalid", "NotAllowedError"));

            if (!side.Rids.Contains(rid, StringComparer.Ordinal))
                return Task.FromException<ulong>(new DomException("The sender has no encoding with this rid", "NotFoundError"));
        }

        var completion = new TaskCompletionSource<ulong>();
        _keyFrameRequests.Add(completion);
        _transform.PostKeyFrameNeeded(rid);
        return completion.Task;
    }

    /// <summary>Requests a key frame from the remote sender of a video receiver (https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-sendkeyframerequest).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-sendkeyframerequest"/>
    [IdlMember("sendKeyFrameRequest", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpscripttransformer-sendkeyframerequest")]
    public Task SendKeyFrameRequest()
    {
        if (Side is not { IsSender: false, IsVideo: true })
            return Task.FromException(DomException.InvalidState("The transform is not the one of a video receiver"));

        _transform.PostKeyFrameNeeded(rid: null);
        return Task.CompletedTask;
    }

    /// <summary>The remote receiver requests a key frame: the encoder creates it, unless the event is canceled.</summary>
    internal void OnKeyFrameRequest(string? rid)
    {
        if (FireEvent(new KeyFrameRequestEvent("keyframerequest", rid, cancelable: true)))
        {
            _transform.PostKeyFrameNeeded(rid);
        }
    }

    /// <summary>https://w3c.github.io/webrtc-encoded-transform/#readencodeddata</summary>
    internal void Enqueue(RtcEncodedFramePacket packet)
    {
        if (!_readableClosed)
        {
            if (_frames.Count >= MaxPendingFrames)
            {
                _frames.Dequeue();
            }

            _frames.Enqueue(packet);
        }

        // The promises are resolved before the frame is given to the stream
        if (packet.VideoMetadata is not null && packet.Type == EncodedVideoChunkType.Key && _keyFrameRequests.Count > 0)
        {
            TaskCompletionSource<ulong>[] requests = [.. _keyFrameRequests];
            _keyFrameRequests.Clear();
            foreach (var request in requests)
            {
                request.TrySetResult(packet.RtpTimestamp);
            }
        }

        Flush();
    }

    private void Pull()
    {
        _pendingReads++;
        _global.QueueGlobalTask(Flush);
    }

    private void Flush()
    {
        while (_pendingReads > 0 && _frames.TryDequeue(out var packet))
        {
            _pendingReads--;
            var counter = ++_lastEnqueuedCounter;
            _readable.Enqueue(packet.VideoMetadata is not null ? new RtcEncodedVideoFrame(packet, this, counter) : new RtcEncodedAudioFrame(packet, this, counter));
        }
    }

    /// <summary>https://w3c.github.io/webrtc-encoded-transform/#writeencodeddata</summary>
    private void Write(object? chunk)
    {
        var (owner, counter, packet) = chunk switch
        {
            RtcEncodedVideoFrame frame when Side is not { IsVideo: false } => (frame.Owner, frame.Counter, frame.Packet),
            RtcEncodedAudioFrame frame when Side is not { IsVideo: true } => (frame.Owner, frame.Counter, frame.Packet),
            _ => throw new TypeErrorException("The chunk is not an encoded frame of the kind of the transformer"),
        };

        // "A processor cannot create frames, or move frames between streams", nor reorder them
        if (!ReferenceEquals(owner, this) || counter <= _lastWrittenCounter || packet is null)
            return;

        _lastWrittenCounter = counter;
        var data = chunk is RtcEncodedVideoFrame video ? video.TakeData() : ((RtcEncodedAudioFrame)chunk).TakeData();
        _transform.PostWrittenFrame(packet with { Data = data });
    }
}

/// <summary>The <c>rtctransform</c> event of a <see cref="DedicatedWorkerGlobalScope"/> (https://w3c.github.io/webrtc-encoded-transform/#rtctransformevent).</summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#rtctransformevent"/>
[IdlInterface("RTCTransformEvent", "https://w3c.github.io/webrtc-encoded-transform/#rtctransformevent")]
public sealed class RtcTransformEvent : Event
{
    internal RtcTransformEvent(string type, RtcRtpScriptTransformer transformer)
        : base(type)
    {
        Transformer = transformer;
    }

    /// <summary>Gets the transformer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtctransformevent-transformer"/>
    [IdlMember("transformer", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtctransformevent-transformer")]
    public RtcRtpScriptTransformer Transformer { get; }
}

/// <summary>The <c>keyframerequest</c> event of an <see cref="RtcRtpScriptTransformer"/> (https://w3c.github.io/webrtc-encoded-transform/#keyframerequestevent).</summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#keyframerequestevent"/>
[IdlInterface("KeyFrameRequestEvent", "https://w3c.github.io/webrtc-encoded-transform/#keyframerequestevent")]
public sealed class KeyFrameRequestEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <param name="type">The type of the event.</param>
    /// <param name="rid">The identifier of the encoding, or null.</param>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-keyframerequestevent-keyframerequestevent"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-encoded-transform/#dom-keyframerequestevent-keyframerequestevent")]
    public KeyFrameRequestEvent(string type, string? rid = null)
        : base(type)
    {
        Rid = rid;
    }

    internal KeyFrameRequestEvent(string type, string? rid, bool cancelable)
        : base(type, new EventInit { Cancelable = cancelable })
    {
        Rid = rid;
    }

    /// <summary>Gets the identifier of the encoding, or null.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-keyframerequestevent-rid"/>
    [IdlMember("rid", "https://w3c.github.io/webrtc-encoded-transform/#dom-keyframerequestevent-rid")]
    public string? Rid { get; }
}
