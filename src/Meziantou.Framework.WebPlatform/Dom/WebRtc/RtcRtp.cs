using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Meziantou.Framework.WebPlatform.Media;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The first argument of <c>addTransceiver()</c>: a track, or the kind of the media (<c>audio</c> or <c>video</c>).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-addtransceiver"/>
[IdlInterface("(MediaStreamTrack or DOMString)", "https://w3c.github.io/webrtc-pc/#dom-rtcpeerconnection-addtransceiver")]
public readonly struct MediaStreamTrackOrString : IUnionValue, IEquatable<MediaStreamTrackOrString>
{
    private MediaStreamTrackOrString(object value) => Value = value;

    /// <summary>Gets the value: a <see cref="MediaStreamTrack"/> or a <see cref="string"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Gets the track, or null.</summary>
    [NotInIdl]
    public MediaStreamTrack? Track => Value as MediaStreamTrack;

    /// <summary>Gets the kind, or null.</summary>
    [NotInIdl]
    public string? Kind => Value as string;

    /// <summary>Converts a track to the union.</summary>
    [NotInIdl]
    public static implicit operator MediaStreamTrackOrString(MediaStreamTrack value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Converts a kind to the union.</summary>
    [NotInIdl]
    public static implicit operator MediaStreamTrackOrString(string value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates the union from a track.</summary>
    [NotInIdl]
    public static MediaStreamTrackOrString FromMediaStreamTrack(MediaStreamTrack value) => value;

    /// <summary>Creates the union from a kind.</summary>
    [NotInIdl]
    public static MediaStreamTrackOrString FromString(string value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(MediaStreamTrackOrString other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is MediaStreamTrackOrString other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <summary>Returns whether the two unions hold the same value.</summary>
    [NotInIdl]
    public static bool operator ==(MediaStreamTrackOrString left, MediaStreamTrackOrString right) => left.Equals(right);

    /// <summary>Returns whether the two unions hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(MediaStreamTrackOrString left, MediaStreamTrackOrString right) => !left.Equals(right);
}

/// <summary>
/// A transceiver of an <see cref="RtcPeerConnection"/> (https://w3c.github.io/webrtc-pc/#rtcrtptransceiver-interface): a
/// sender and a receiver that share a media description.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver"/>
[IdlInterface("RTCRtpTransceiver", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver")]
public sealed class RtcRtpTransceiver
{
    private readonly RtcPeerConnection _connection;
    private RtcRtpTransceiverDirection _direction;

    internal RtcRtpTransceiver(RtcPeerConnection connection, string kind, MediaStreamTrack? track, RtcRtpTransceiverDirection direction, IReadOnlyList<MediaStream> streams, IReadOnlyList<RtcRtpEncodingParameters> sendEncodings)
    {
        _connection = connection;
        Kind = kind;
        StatsId = connection.CreateStatsId();
        _direction = direction;
        Sender = new RtcRtpSender(connection, this, track, streams, sendEncodings);
        Receiver = new RtcRtpReceiver(connection, this);
    }

    internal RtcPeerConnection Connection => _connection;

    /// <summary>The identifier of the transceiver in the identifiers of the statistics objects.</summary>
    internal string StatsId { get; }

    /// <summary>The kind of the media: <c>audio</c> or <c>video</c>.</summary>
    internal string Kind { get; }

    /// <summary>Gets the media stream identification tag of the negotiated media description, or null.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-mid"/>
    [IdlMember("mid", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-mid")]
    public string? Mid { get; internal set; }

    /// <summary>Gets the sender.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-sender"/>
    [IdlMember("sender", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-sender")]
    public RtcRtpSender Sender { get; }

    /// <summary>Gets the receiver.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-receiver"/>
    [IdlMember("receiver", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-receiver")]
    public RtcRtpReceiver Receiver { get; }

    /// <summary>Gets or sets the preferred direction of the transceiver (<c>stopped</c> once it is stopping).</summary>
    /// <exception cref="TypeErrorException">The new direction is <c>stopped</c>.</exception>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the connection is closed or the transceiver is stopping.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-direction"/>
    [IdlMember("direction", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-direction")]
    public RtcRtpTransceiverDirection Direction
    {
        get => Stopping ? RtcRtpTransceiverDirection.Stopped : _direction;
        set
        {
            if (value == RtcRtpTransceiverDirection.Stopped)
                throw new TypeErrorException("Failed to set the 'direction' property on 'RTCRtpTransceiver': The direction cannot be 'stopped'.");

            if (_connection.IsClosed)
                throw DomException.InvalidState("Failed to set the 'direction' property on 'RTCRtpTransceiver': The peer connection is closed.");

            if (Stopping)
                throw DomException.InvalidState("Failed to set the 'direction' property on 'RTCRtpTransceiver': The transceiver is stopping.");

            if (value == _direction)
                return;

            _direction = value;
            _connection.UpdateNegotiationNeededFlag();
        }
    }

    /// <summary>Gets the negotiated direction, or null before the first negotiation.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-currentdirection"/>
    [IdlMember("currentDirection", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-currentdirection")]
    public RtcRtpTransceiverDirection? CurrentDirection => IsStopped ? RtcRtpTransceiverDirection.Stopped : NegotiatedDirection;

    /// <summary>The direction of the last answer ([[CurrentDirection]]).</summary>
    internal RtcRtpTransceiverDirection? NegotiatedDirection { get; set; }

    /// <summary>The direction of the transceiver, ignoring the stopping flag ([[Direction]]).</summary>
    internal RtcRtpTransceiverDirection DirectionCore => _direction;

    /// <summary>Sets [[Direction]] without updating the negotiation-needed flag (<c>addTrack()</c>, <c>removeTrack()</c>, remote offers).</summary>
    internal void SetDirectionCore(RtcRtpTransceiverDirection direction) => _direction = direction;

    /// <summary>The direction of the last applied description of the transceiver, from the local point of view ([[FiredDirection]]).</summary>
    internal RtcRtpTransceiverDirection? FiredDirection { get; set; }

    /// <summary>[[Stopping]]: <c>stop()</c> was called, and the stop is not yet negotiated.</summary>
    internal bool Stopping { get; set; }

    /// <summary>[[Stopped]]: the transceiver is stopped.</summary>
    internal bool IsStopped { get; set; }

    /// <summary>Gets whether the transceiver is stopped: <see cref="Stop"/> was negotiated, the remote peer rejected its media description, or the connection is closed.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#rtcrtptransceiver-interface"/>
    [Experimental(ExperimentalApis.RtpTransceiverStopped, UrlFormat = ExperimentalApis.UrlFormat)]
    [IdlMember("stopped", "https://w3c.github.io/webrtc-pc/#rtcrtptransceiver-interface")]
    public bool Stopped => IsStopped;

    /// <summary>Whether the transceiver was created by <c>addTrack()</c> (it can be associated with a media description of a remote offer).</summary>
    internal bool CreatedByAddTrack { get; set; }

    /// <summary>Whether the transceiver was created by a remote description (it is removed when the description is rolled back).</summary>
    internal bool CreatedByRemoteDescription { get; set; }

    /// <summary>The mid that the next offer gives to the transceiver.</summary>
    internal string? ProposedMid { get; set; }

    /// <summary>The codec preferences (<c>setCodecPreferences()</c>), or an empty list.</summary>
    internal IReadOnlyList<RtcRtpCodec> CodecPreferences { get; private set; } = [];

    /// <summary>The codecs negotiated for the transceiver (the ones of the last applied answer), in the local payload types.</summary>
    internal IReadOnlyList<RtcCodecDescription> NegotiatedCodecs { get; set; } = [];

    /// <summary>The header extensions negotiated for the transceiver.</summary>
    internal IReadOnlyList<RtcRtpHeaderExtensionParameters> NegotiatedHeaderExtensions { get; set; } = [];

    /// <summary>Stops the transceiver (https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-stop): the stop is negotiated by the next offer.</summary>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the connection is closed.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-stop"/>
    [IdlMember("stop", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-stop")]
    public void Stop()
    {
        if (_connection.IsClosed)
            throw DomException.InvalidState("Failed to execute 'stop' on 'RTCRtpTransceiver': The peer connection is closed.");

        if (Stopping)
            return;

        StopSendingAndReceiving();
        _connection.UpdateNegotiationNeededFlag();
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-stop-sending-and-receiving</summary>
    /// <param name="disappear">The connection closes: the receiver track ends at once, without an <c>ended</c> event.</param>
    internal void StopSendingAndReceiving(bool disappear = false)
    {
        Sender.StopSending();
        if (disappear)
        {
            Receiver.StopReceiving();
        }
        else
        {
            // The track ends in a task (https://w3c.github.io/webrtc-pc/#dfn-stop-sending-and-receiving)
            Receiver.StopRemoteSender();
            _connection.QueueTask(Receiver.StopReceiving);
        }

        Stopping = true;
        _connection.OnMediaFlowChanged();
    }

    /// <summary>https://w3c.github.io/webrtc-pc/#dfn-stop-the-rtcrtptransceiver</summary>
    /// <param name="disappear">The connection closes: the receiver track ends at once, without an <c>ended</c> event.</param>
    internal void StopTransceiver(bool disappear = false)
    {
        if (IsStopped)
            return;

        if (!Stopping)
        {
            StopSendingAndReceiving(disappear);
        }

        IsStopped = true;
        Receiver.ClearRemoteStreams();
        NegotiatedDirection = null;
    }

    /// <summary>
    /// Sets the codec preferences of the next offers and answers (https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-setcodecpreferences):
    /// an empty list restores the default codecs.
    /// </summary>
    /// <param name="codecs">The codecs, in the order of preference. Each codec must be a capability of the senders or the receivers.</param>
    /// <exception cref="DomException">An <c>InvalidModificationError</c> when a codec is not supported.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-setcodecpreferences"/>
    [IdlMember("setCodecPreferences", "https://w3c.github.io/webrtc-pc/#dom-rtcrtptransceiver-setcodecpreferences")]
    public void SetCodecPreferences(IReadOnlyList<RtcRtpCodec> codecs)
    {
        ArgumentNullException.ThrowIfNull(codecs);
        if (codecs.Count == 0)
        {
            CodecPreferences = [];
            return;
        }

        // The duplicates are removed, and each codec must be a codec of the capabilities of the kind
        var capabilities = RtcCodecs.GetCapabilities(Kind)!.Codecs;
        var result = new List<RtcRtpCodec>();
        foreach (var codec in codecs)
        {
            if (result.Exists(c => RtcCodecs.Matches(c, codec)))
                continue;

            if (!capabilities.Any(c => RtcCodecs.Matches(c, codec)))
                throw new DomException($"Failed to execute 'setCodecPreferences' on 'RTCRtpTransceiver': The codec '{codec.MimeType}' is not supported.", "InvalidModificationError");

            result.Add(codec);
        }

        // At least one codec that is not a resiliency codec (red, ulpfec, rtx)
        if (result.TrueForAll(codec => IsResiliencyCodec(codec.MimeType)))
            throw new DomException("Failed to execute 'setCodecPreferences' on 'RTCRtpTransceiver': Only resiliency codecs were given.", "InvalidModificationError");

        CodecPreferences = result;
    }

    internal static bool IsResiliencyCodec(string mimeType)
    {
        var subtype = mimeType[(mimeType.IndexOf('/', StringComparison.Ordinal) + 1)..];
        return subtype.Equals("rtx", StringComparison.OrdinalIgnoreCase) || subtype.Equals("red", StringComparison.OrdinalIgnoreCase) || subtype.Equals("ulpfec", StringComparison.OrdinalIgnoreCase) || subtype.Equals("flexfec-03", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The codecs of the media descriptions of the transceiver: the preferences, else the supported codecs.</summary>
    internal List<RtcCodecDescription> GetOfferedCodecs()
    {
        var supported = RtcCodecs.For(Kind);
        if (CodecPreferences.Count == 0)
            return [.. supported];

        var result = new List<RtcCodecDescription>();
        var includeRtx = CodecPreferences.Any(codec => codec.MimeType.EndsWith("/rtx", StringComparison.OrdinalIgnoreCase));
        foreach (var preference in CodecPreferences)
        {
            if (preference.MimeType.EndsWith("/rtx", StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var codec in supported)
            {
                if (!codec.IsRtx && RtcCodecs.Matches(codec.ToCodec(), preference) && !result.Contains(codec))
                {
                    result.Add(codec);
                    if (includeRtx && supported.FirstOrDefault(rtx => rtx.AssociatedPayloadType == codec.PayloadType) is { } rtxCodec)
                    {
                        result.Add(rtxCodec);
                    }
                }
            }
        }

        return result;
    }
}

/// <summary>
/// The sender of a transceiver (https://w3c.github.io/webrtc-pc/#rtcrtpsender-interface): it sends its track to the
/// remote peer. The media of the connections of the library is not encoded: the receiver of the remote peer reads the
/// media of the track.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender"/>
[IdlInterface("RTCRtpSender", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender")]
public sealed class RtcRtpSender
{
    private readonly RtcPeerConnection _connection;
    private readonly RtcRtpTransceiver _transceiver;
    private List<RtcRtpEncodingParameters> _encodings;
    private readonly List<RtcFlowClock> _flowClocks = [];
    private RtcRtpSendParameters? _lastReturnedParameters;

    internal RtcRtpSender(RtcPeerConnection connection, RtcRtpTransceiver transceiver, MediaStreamTrack? track, IReadOnlyList<MediaStream> streams, IReadOnlyList<RtcRtpEncodingParameters> sendEncodings)
    {
        _connection = connection;
        _transceiver = transceiver;
        Track = track;
        AssociatedStreamIds = [.. streams.Select(stream => stream.Id).Distinct(StringComparer.Ordinal)];
        _encodings = sendEncodings.Count == 0 ? [new RtcRtpEncodingParameters()] : [.. sendEncodings];
        CreatedAt = connection.Now;
        Dtmf = transceiver.Kind == "audio" ? new RtcDtmfSender(connection, transceiver) : null;
        Ssrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
        RtxSsrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
    }

    internal RtcRtpTransceiver Transceiver => _transceiver;

    /// <summary>The identifiers of the streams of the track ([[AssociatedMediaStreamIds]]).</summary>
    internal List<string> AssociatedStreamIds { get; private set; }

    internal RtcPeerConnection Connection => _connection;

    /// <summary>The synchronization source of the RTP stream of the sender.</summary>
    internal uint Ssrc { get; }

    /// <summary>The synchronization source of the retransmissions of the sender.</summary>
    internal uint RtxSsrc { get; }

    /// <summary>The identifier of the track in the <c>a=msid</c> lines.</summary>
    internal string MsidTrackId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>Whether the sender is stopped ([[Stopping]] of its transceiver): it no longer sends its track.</summary>
    internal bool IsStopped { get; private set; }

    /// <summary>Whether the sender was used to send: a negotiated direction of its transceiver was <c>sendrecv</c> or <c>sendonly</c>.</summary>
    internal bool HasSent { get; set; }

    internal IReadOnlyList<RtcRtpEncodingParameters> Encodings => _encodings;

    /// <summary>The time of the creation of the sender, in the timeline of the global object.</summary>
    internal double CreatedAt { get; }

    /// <summary>The time during which the RTP stream of an encoding was sent.</summary>
    internal RtcFlowClock GetFlowClock(int encodingIndex)
    {
        while (_flowClocks.Count <= encodingIndex)
        {
            _flowClocks.Add(new RtcFlowClock());
        }

        return _flowClocks[encodingIndex];
    }

    /// <summary>The sender starts or stops to send RTP packets to the remote peer.</summary>
    internal void UpdateFlow(bool flows, double now)
    {
        for (var index = 0; index < _encodings.Count; index++)
        {
            GetFlowClock(index).SetRunning(flows && _encodings[index].Active, now);
        }
    }

    /// <summary>Whether the next encoded frame must be a key frame.</summary>
    internal bool KeyFrameRequested { get; set; } = true;

    /// <summary>The remote receiver requests a key frame: the transform of the sender is asked first.</summary>
    internal void RequestKeyFrame(string? rid)
    {
        if (Transform is { } transform)
        {
            transform.PostKeyFrameRequest(rid);
        }
        else
        {
            KeyFrameRequested = true;
        }
    }

    private RtcRtpScriptTransform? _transform;

    /// <summary>Gets or sets the transform of the encoded frames that the sender sends, or null.</summary>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the transform is used by another sender or receiver.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpsender-transform"/>
    [IdlMember("transform", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpsender-transform")]
    public RtcRtpScriptTransform? Transform
    {
        get => _transform;
        set
        {
            if (RtcRtpScriptTransform.Attach(ref _transform, value, this, new RtcTransformSide(IsSender: true, _transceiver.Kind == "video", [.. _encodings.Select(encoding => encoding.Rid).OfType<string>()])))
            {
                _connection.OnMediaFlowChanged();
            }
        }
    }

    /// <summary>Gets the object that sends DTMF tones, or null for a video sender.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-dtmf"/>
    [IdlMember("dtmf", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-dtmf")]
    public RtcDtmfSender? Dtmf { get; }

    /// <summary>Gets the track the sender sends, or null.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-track"/>
    [IdlMember("track", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-track")]
    public MediaStreamTrack? Track { get; internal set; }

    /// <summary>Gets the transport of the RTP packets of the sender, or null before the negotiation.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-transport"/>
    [IdlMember("transport", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-transport")]
    public RtcDtlsTransport? Transport => _connection.GetTransport(_transceiver);

    /// <summary>Returns the capabilities of the senders of a kind (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getcapabilities).</summary>
    /// <param name="kind">The kind of the media: <c>audio</c> or <c>video</c>.</param>
    /// <returns>The capabilities, or null for another kind.</returns>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getcapabilities"/>
    [IdlMember("getCapabilities", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getcapabilities")]
    public static RtcRtpCapabilities? GetCapabilities(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return RtcCodecs.GetCapabilities(kind);
    }

    /// <summary>Returns the parameters of the sender (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getparameters).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getparameters"/>
    [IdlMember("getParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getparameters")]
    public RtcRtpSendParameters GetParameters()
    {
        var parameters = new RtcRtpSendParameters
        {
            TransactionId = Guid.NewGuid().ToString(),
            Encodings = [.. _encodings.Select(CloneEncoding)],
            HeaderExtensions = [.. _transceiver.NegotiatedHeaderExtensions],
            Rtcp = new RtcRtcpParameters { Cname = _connection.Cname, ReducedSize = true },
            Codecs = [.. _transceiver.NegotiatedCodecs.Select(codec => codec.ToParameters())],
        };

        // The parameters are returned until the end of the task (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getparameters, step 2)
        _lastReturnedParameters = parameters;
        _connection.QueueTask(() =>
        {
            if (ReferenceEquals(_lastReturnedParameters, parameters))
            {
                _lastReturnedParameters = null;
            }
        });
        return parameters;
    }

    /// <summary>Updates the encodings of the sender (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-setparameters).</summary>
    /// <param name="parameters">The parameters returned by <see cref="GetParameters"/> in the same task, with modified encodings.</param>
    /// <param name="setParameterOptions">The options.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-setparameters"/>
    [IdlMember("setParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-setparameters")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "RTCSetParameterOptions has no member (https://w3c.github.io/webrtc-pc/#dictionary-rtcsetparameteroptions-members)")]
    public Task SetParameters(RtcRtpSendParameters parameters, RtcSetParameterOptions? setParameterOptions = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (_transceiver.Stopping)
            return Task.FromException(DomException.InvalidState("Failed to execute 'setParameters' on 'RTCRtpSender': The transceiver is stopping."));

        if (_lastReturnedParameters is not { } last)
            return Task.FromException(DomException.InvalidState("Failed to execute 'setParameters' on 'RTCRtpSender': getParameters() must be called before setParameters()."));

        if (!string.Equals(parameters.TransactionId, last.TransactionId, StringComparison.Ordinal))
            return Task.FromException(new DomException("Failed to execute 'setParameters' on 'RTCRtpSender': The transaction identifier changed.", "InvalidModificationError"));

        if (parameters.Encodings.Count != _encodings.Count)
            return Task.FromException(new DomException("Failed to execute 'setParameters' on 'RTCRtpSender': The number of encodings changed.", "InvalidModificationError"));

        var newEncodings = _transceiver.Kind == "audio" ? [.. parameters.Encodings.Select(ToAudioEncoding)] : parameters.Encodings;
        for (var i = 0; i < newEncodings.Count; i++)
        {
            var encoding = newEncodings[i];
            if (!string.Equals(encoding.Rid, _encodings[i].Rid, StringComparison.Ordinal))
                return Task.FromException(new DomException("Failed to execute 'setParameters' on 'RTCRtpSender': The rid of an encoding changed.", "InvalidModificationError"));

            if (encoding.ScaleResolutionDownBy is < 1.0)
                return Task.FromException(new RangeErrorException("Failed to execute 'setParameters' on 'RTCRtpSender': scaleResolutionDownBy must be at least 1."));

            if (encoding.MaxFramerate is < 0.0)
                return Task.FromException(new RangeErrorException("Failed to execute 'setParameters' on 'RTCRtpSender': maxFramerate must not be negative."));

            if (encoding.Codec is { } codec && !_transceiver.NegotiatedCodecs.Any(c => RtcCodecs.Matches(c.ToCodec(), codec)) && !(RtcCodecs.GetCapabilities(_transceiver.Kind)?.Codecs.Any(c => RtcCodecs.Matches(c, codec)) ?? false))
                return Task.FromException(new DomException("Failed to execute 'setParameters' on 'RTCRtpSender': The codec is not supported.", "InvalidModificationError"));
        }

        if (!SameHeaderExtensions(parameters.HeaderExtensions, last.HeaderExtensions) || !SameCodecs(parameters.Codecs, last.Codecs) || parameters.Rtcp.Cname != last.Rtcp.Cname || parameters.Rtcp.ReducedSize != last.Rtcp.ReducedSize)
            return Task.FromException(new DomException("Failed to execute 'setParameters' on 'RTCRtpSender': A read-only parameter changed.", "InvalidModificationError"));

        _lastReturnedParameters = null;
        var encodings = newEncodings.Select(CloneEncoding).ToList();
        var completion = new TaskCompletionSource();
        _connection.QueueTask(() =>
        {
            _encodings = encodings;
            _connection.OnMediaFlowChanged();
            completion.TrySetResult();
        });
        return completion.Task;
    }

    private static bool SameHeaderExtensions(IReadOnlyList<RtcRtpHeaderExtensionParameters> a, IReadOnlyList<RtcRtpHeaderExtensionParameters> b)
        => a.Count == b.Count && a.Zip(b).All(pair => pair.First.Uri == pair.Second.Uri && pair.First.Id == pair.Second.Id && pair.First.Encrypted == pair.Second.Encrypted);

    private static bool SameCodecs(IReadOnlyList<RtcRtpCodecParameters> a, IReadOnlyList<RtcRtpCodecParameters> b)
        => a.Count == b.Count && a.Zip(b).All(pair => pair.First.PayloadType == pair.Second.PayloadType && RtcCodecs.Matches(pair.First, pair.Second));

    /// <summary>An encoding without the members that only apply to the video (https://w3c.github.io/webrtc-pc/#dfn-addtransceiver-sendencodings-validation-steps).</summary>
    internal static RtcRtpEncodingParameters ToAudioEncoding(RtcRtpEncodingParameters encoding) => new()
    {
        Rid = encoding.Rid,
        Active = encoding.Active,
        Codec = encoding.Codec,
        MaxBitrate = encoding.MaxBitrate,
        Priority = encoding.Priority,
        NetworkPriority = encoding.NetworkPriority,
    };

    /// <summary>The remote peer does not accept the simulcast: only the first encoding is sent.</summary>
    internal void RemoveSimulcastEncodings()
    {
        if (_encodings.Count > 1)
        {
            _encodings = [_encodings[0]];
        }
    }

    private static RtcRtpEncodingParameters CloneEncoding(RtcRtpEncodingParameters encoding) => new()
    {
        Rid = encoding.Rid,
        Active = encoding.Active,
        Codec = encoding.Codec,
        MaxBitrate = encoding.MaxBitrate,
        MaxFramerate = encoding.MaxFramerate,
        ScaleResolutionDownBy = encoding.ScaleResolutionDownBy,
        Priority = encoding.Priority,
        NetworkPriority = encoding.NetworkPriority,
    };

    /// <summary>Replaces the track of the sender without renegotiation (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-replacetrack).</summary>
    /// <param name="withTrack">The new track, of the kind of the transceiver, or null to stop sending.</param>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-replacetrack"/>
    [IdlMember("replaceTrack", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-replacetrack")]
    public Task ReplaceTrack(MediaStreamTrack? withTrack)
    {
        if (withTrack is not null && withTrack.Kind != _transceiver.Kind)
            return Task.FromException(new TypeErrorException("Failed to execute 'replaceTrack' on 'RTCRtpSender': The kind of the track does not match the kind of the transceiver."));

        return _connection.ChainOperation(() =>
        {
            if (_transceiver.Stopping)
                return Task.FromException(DomException.InvalidState("Failed to execute 'replaceTrack' on 'RTCRtpSender': The transceiver is stopping."));

            var completion = new TaskCompletionSource();
            _connection.QueueTask(() =>
            {
                if (!_connection.IsClosed)
                {
                    Track = withTrack;
                    _connection.OnMediaFlowChanged();
                }

                completion.TrySetResult();
            });
            return completion.Task;
        });
    }

    /// <summary>Sets the streams of the track (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-setstreams): they are negotiated by the next offer.</summary>
    /// <param name="streams">The streams.</param>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the connection is closed.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-setstreams"/>
    [IdlMember("setStreams", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-setstreams")]
    public void SetStreams(params ReadOnlySpan<MediaStream> streams)
    {
        if (_connection.IsClosed)
            throw DomException.InvalidState("Failed to execute 'setStreams' on 'RTCRtpSender': The peer connection is closed.");

        var ids = new List<string>();
        foreach (var stream in streams)
        {
            if (!ids.Contains(stream.Id))
            {
                ids.Add(stream.Id);
            }
        }

        AssociatedStreamIds = ids;
        _connection.UpdateNegotiationNeededFlag();
    }

    /// <summary>Returns the statistics of the sender: its RTP streams, and the objects they reference (https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getstats).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getstats"/>
    [IdlMember("getStats", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpsender-getstats")]
    public Task<RtcStatsReport> GetStats() => _connection.CollectStats(sender: this, receiver: null);

    internal void SetStreamIds(IEnumerable<string> ids) => AssociatedStreamIds = [.. ids.Distinct(StringComparer.Ordinal)];

    internal void StopSending()
    {
        IsStopped = true;
    }

    /// <summary>The encodings that the sender sends: its first active encoding when its transceiver sends.</summary>
    internal bool IsSending => !IsStopped && Track is { ReadyState: MediaStreamTrackState.Live } && _encodings.Exists(encoding => encoding.Active);
}

/// <summary>
/// The receiver of a transceiver (https://w3c.github.io/webrtc-pc/#rtcrtpreceiver-interface): its track plays the media
/// that the remote peer sends.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver"/>
[IdlInterface("RTCRtpReceiver", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver")]
public sealed class RtcRtpReceiver
{
    private readonly RtcPeerConnection _connection;
    private readonly RtcRtpTransceiver _transceiver;
    private readonly RtcRemoteTrackSource _source;
    private double? _jitterBufferTarget;
    private double _jitterBufferDelay;
    private double _jitterBufferEmittedCount;

    internal RtcRtpReceiver(RtcPeerConnection connection, RtcRtpTransceiver transceiver)
    {
        _connection = connection;
        _transceiver = transceiver;
        _source = new RtcRemoteTrackSource(transceiver.Kind == "audio" ? MediaTrackKinds.Audio : MediaTrackKinds.Video, transceiver.Kind == "audio" ? "remote audio" : "remote video");
        Track = new MediaStreamTrack(connection.Global!, _source);
    }

    internal RtcRtpTransceiver Transceiver => _transceiver;

    /// <summary>The streams of the remote track ([[AssociatedRemoteMediaStreams]]).</summary>
    internal List<MediaStream> AssociatedRemoteStreams { get; } = [];

    /// <summary>[[ReceiveCodecs]]: the codecs of the remote description.</summary>
    internal RtcRemoteTrackSource Source => _source;

    /// <summary>Whether the remote peer sends media to the receiver (RTP packets are received).</summary>
    internal bool IsReceiving => !_source.IsMuted;

    private RtcRtpScriptTransform? _transform;

    /// <summary>Gets or sets the transform of the encoded frames that the receiver receives, or null.</summary>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the transform is used by another sender or receiver.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpreceiver-transform"/>
    [IdlMember("transform", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcrtpreceiver-transform")]
    public RtcRtpScriptTransform? Transform
    {
        get => _transform;
        set
        {
            if (RtcRtpScriptTransform.Attach(ref _transform, value, this, new RtcTransformSide(IsSender: false, _transceiver.Kind == "video", [])))
            {
                _connection.OnMediaFlowChanged();
            }
        }
    }

    /// <summary>Gets the track that plays the media of the remote peer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-track"/>
    [IdlMember("track", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-track")]
    public MediaStreamTrack Track { get; }

    /// <summary>Gets the transport of the RTP packets of the receiver, or null before the negotiation.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-transport"/>
    [IdlMember("transport", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-transport")]
    public RtcDtlsTransport? Transport => _connection.GetTransport(_transceiver);

    /// <summary>Gets or sets the target of the jitter buffer, in milliseconds (0 to 4000), or null for the default.</summary>
    /// <exception cref="RangeErrorException">The value is not between 0 and 4000.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-jitterbuffertarget"/>
    [IdlMember("jitterBufferTarget", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-jitterbuffertarget")]
    public double? JitterBufferTarget
    {
        get => _jitterBufferTarget;
        set
        {
            if (value is { } target && (double.IsNaN(target) || target < 0 || target > 4000))
                throw new RangeErrorException("Failed to set the 'jitterBufferTarget' property on 'RTCRtpReceiver': The value must be between 0 and 4000.");

            _jitterBufferTarget = value;
        }
    }

    /// <summary>Returns the capabilities of the receivers of a kind (https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getcapabilities).</summary>
    /// <param name="kind">The kind of the media: <c>audio</c> or <c>video</c>.</param>
    /// <returns>The capabilities, or null for another kind.</returns>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getcapabilities"/>
    [IdlMember("getCapabilities", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getcapabilities")]
    public static RtcRtpCapabilities? GetCapabilities(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return RtcCodecs.GetCapabilities(kind);
    }

    /// <summary>Returns the parameters of the receiver (https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getparameters).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getparameters"/>
    [IdlMember("getParameters", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getparameters")]
    public RtcRtpReceiveParameters GetParameters() => new()
    {
        HeaderExtensions = [.. _transceiver.NegotiatedHeaderExtensions],
        Rtcp = new RtcRtcpParameters { ReducedSize = true },
        Codecs = [.. _transceiver.NegotiatedCodecs.Select(codec => codec.ToParameters())],
    };

    /// <summary>Returns the contributing sources of the received packets (none: the media is not mixed).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getcontributingsources"/>
    [IdlMember("getContributingSources", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getcontributingsources")]
    public IReadOnlyList<RtcRtpContributingSource> GetContributingSources() => [];

    /// <summary>Returns the synchronization source of the received packets, if media was received.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getsynchronizationsources"/>
    [IdlMember("getSynchronizationSources", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getsynchronizationsources")]
    public IReadOnlyList<RtcRtpSynchronizationSource> GetSynchronizationSources()
    {
        if (_source.RemoteSsrc is not { } ssrc || _connection.Global is not { } global)
            return [];

        var now = global.EventLoop.GetTimestamp();
        var timestamp = global.TimeOrigin + global.ToRelativeHighResolutionTime(now);
        return
        [
            new RtcRtpSynchronizationSource
            {
                Timestamp = Math.Floor(timestamp),
                Source = ssrc,
                AudioLevel = _transceiver.Kind == "audio" ? 0.5 : null,
                RtpTimestamp = _source.GetRtpTimestamp(now) ?? 0,
            },
        ];
    }

    /// <summary>Returns the statistics of the receiver: its RTP streams, and the objects they reference (https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getstats).</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getstats"/>
    [IdlMember("getStats", "https://w3c.github.io/webrtc-pc/#dom-rtcrtpreceiver-getstats")]
    public Task<RtcStatsReport> GetStats() => _connection.CollectStats(sender: null, receiver: this);

    /// <summary>
    /// The total time spent in the jitter buffer by the samples or the frames it emitted, in seconds: each one waits for
    /// <see cref="JitterBufferTarget"/>, and at least for the duration of a packet.
    /// </summary>
    internal double UpdateJitterBufferDelay(double emittedCount)
    {
        _jitterBufferDelay += Math.Max(0, emittedCount - _jitterBufferEmittedCount) * Math.Max(0.02, (_jitterBufferTarget ?? 0) / 1000);
        _jitterBufferEmittedCount = Math.Max(emittedCount, _jitterBufferEmittedCount);
        return _jitterBufferDelay;
    }

    internal void StopRemoteSender() => _source.ClearRemoteMedia();

    internal void StopReceiving()
    {
        _source.ClearRemoteMedia();
        _source.End();
    }

    internal void ClearRemoteStreams() => AssociatedRemoteStreams.Clear();
}

/// <summary>
/// The source of the track of an <see cref="RtcRtpReceiver"/>: it is muted until the remote peer sends media, and then
/// plays the media of the track of the remote sender (the connections of the library are emulated in the process).
/// </summary>
internal sealed class RtcRemoteTrackSource : MediaStreamTrackSource
{
    public RtcRemoteTrackSource(MediaTrackKinds kind, string label)
        : base(kind, label)
    {
        SetMuted(muted: true);
    }

    private bool _hasReceivedMedia;
    private TimeProvider? _clock;
    private long _remoteMediaStart;
    private GlobalScope? _global;
    private double _receivingSince;

    /// <summary>The sender of the remote peer whose media the source plays, or null. Its connection has the same event loop as the receiver.</summary>
    public RtcRtpSender? RemoteSender { get; private set; }

    /// <summary>The media of a sender whose connection has another event loop, or null.</summary>
    public RtcRemoteMediaFeed? RemoteFeed { get; private set; }

    private RtcRtpSender? _lastRemoteSender;
    private RtcRemoteMediaFeed? _lastRemoteFeed;

    /// <summary>What the last sender of the remote peer sent, and the track to read it, or null.</summary>
    public (RtcSentMedia Media, MediaStreamTrack? Track)? LastRemoteMedia => _lastRemoteSender is { } sender
        ? (RtcSentMedia.Create(sender.Transceiver), sender.Track)
        : _lastRemoteFeed is { } feed ? (feed.Media, feed.Track) : null;

    /// <summary>The synchronization source of the packets that are received, or null.</summary>
    public uint? RemoteSsrc => RemoteSender?.Ssrc ?? RemoteFeed?.Media.Ssrc;

    /// <summary>The track to read the media of the remote sender: its own track, or the one of the feed.</summary>
    private MediaStreamTrack? RemoteTrack => RemoteSender is { } sender ? sender.Track : RemoteFeed?.Track;

    /// <summary>Whether the source plays the media of a sender.</summary>
    public bool IsPlaying(RtcRtpSender sender) => ReferenceEquals(RemoteSender ?? RemoteFeed?.Media.Sender, sender);

    /// <summary>The time during which the source received media.</summary>
    public RtcFlowClock FlowClock { get; } = new();

    /// <summary>The media of a peer outside of the process (<see cref="RtcRemotePeer.SetMediaSource"/>) that the source plays, or null.</summary>
    public RtcRemoteMediaSource? RemoteMediaSource { get; private set; }

    /// <summary>The encoded frames of the remote sender, when a transform is set on the sender or on the receiver, or null.</summary>
    public RtcEncodedMediaLink? EncodedLink { get; private set; }

    private long _audioOffset;
    private MediaVideoFrame? _lastFrame;
    private MediaVideoFrame? _blackFrame;

    /// <summary>The source of the media: its clock is the one of the received audio. The media itself is read through the track of the sender, which hides it while it is disabled, muted or ended.</summary>
    private MediaStreamTrackSource? RemoteSource => EncodedLink is { } link ? link.Decoded : RemoteTrack?.Source;

    /// <summary>
    /// Whether the sender sends black frames and silence instead of the media of its track: the track is disabled, muted or
    /// ended (https://w3c.github.io/webrtc-pc/#rtcrtpsender-interface).
    /// </summary>
    internal static bool IsSilenced(MediaStreamTrack track) => !track.Enabled || track.Muted || track.ReadyState == MediaStreamTrackState.Ended;

    /// <summary>
    /// Whether nothing is given to the encoder while the track is silenced: a source that pushes its frames does not push them
    /// to a disabled track, and a track that is muted or ended has no frame. The media of another disabled track is black
    /// frames and silence, which are encoded (the transforms see them).
    /// </summary>
    internal static bool HasNothingToEncode(MediaStreamTrack track) => IsSilenced(track) && (track.Source.PushesMedia || track.Muted || track.ReadyState == MediaStreamTrackState.Ended);

    /// <summary>A black frame of the size of the track, else of the last frame that was received, or null when no size is known.</summary>
    private MediaVideoFrame? GetBlackFrame(MediaStreamTrack track)
    {
        if (track.GetVideoFrame() is { } trackFrame)
            return trackFrame;

        if (_lastFrame is not { } lastFrame)
            return null;

        if (_blackFrame is null || _blackFrame.Width != lastFrame.Width || _blackFrame.Height != lastFrame.Height)
        {
            _blackFrame = MediaVideoFrames.CreateBlack(lastFrame.Width, lastFrame.Height);
        }

        return _blackFrame;
    }

    private MediaVideoFrame? GetSentVideoFrame()
    {
        if (RemoteMediaSource is { } media)
            return media.GetVideoFrame(RemoteMediaElapsed);

        if (RemoteTrack is not { } track)
            return null;

        if (EncodedLink is { } link)
            return HasNothingToEncode(track) ? GetBlackFrame(track) : link.Decoded.GetVideoFrame();

        return IsSilenced(track) ? GetBlackFrame(track) : track.GetVideoFrame();
    }

    /// <summary>The remote sender, its track or the transforms changed: the frames are encoded when there is a transform.</summary>
    public void UpdateEncodedLink(RtcRtpReceiver receiver, GlobalScope global)
    {
        // The frames of a feed are encoded by the feed
        if (RemoteFeed is not null)
            return;

        var sender = RemoteSender;
        var track = sender is not null && (sender.Transform is not null || receiver.Transform is not null) ? sender.Track : null;
        if (EncodedLink is { } current)
        {
            if (track is not null && current.Matches(sender!, track))
                return;

            StopEncodedLink(current);
        }

        if (track is not null)
        {
            // The position of the decoded audio continues the one of the track of the sender
            _audioOffset = track.Source.AudioPosition;
            EncodedLink = new RtcEncodedMediaLink(global, sender!, receiver, track);
        }
    }

    public override bool HasMediaWhenMuted => _hasReceivedMedia;

    private void StopEncodedLink(RtcEncodedMediaLink link)
    {
        _audioOffset = 0;
        link.Stop();
        EncodedLink = null;
    }

    /// <summary>The source does not receive media anymore.</summary>
    public void ClearRemoteMedia() => SetRemoteMedia(sender: null, feed: null, remoteMediaSource: null, clock: null);

    /// <summary>Plays the media of a sender whose connection has another event loop.</summary>
    public void SetRemoteFeed(RtcPeerConnection connection, RtcRtpReceiver receiver, RtcSentMedia media, TimeProvider clock)
    {
        if (media.Track is not { } track)
        {
            ClearRemoteMedia();
            return;
        }

        var isEncoded = media.HasTransform || receiver.Transform is not null;
        if (RemoteFeed is { } current && current.TryUpdate(media, isEncoded))
            return;

        var link = isEncoded ? new RtcEncodedMediaLink(connection.Global!, receiver) : null;
        SetRemoteMedia(sender: null, new RtcRemoteMediaFeed(connection, media, track, receiver.Transceiver.Mid, link), remoteMediaSource: null, clock);
        EncodedLink = link;
    }

    /// <summary>Plays the media of a sender, of a feed, or of a peer outside of the process.</summary>
    public void SetRemoteMedia(RtcRtpSender? sender, RtcRemoteMediaFeed? feed, RtcRemoteMediaSource? remoteMediaSource, TimeProvider? clock)
    {
        if (!ReferenceEquals(RemoteFeed, feed))
        {
            RemoteFeed?.Stop();
            RemoteFeed = feed;
        }

        // The link is created again by the owner of the source when the frames of the new sender are encoded
        if (EncodedLink is { } link && !(sender is not null && ReferenceEquals(RemoteSender, sender)))
        {
            StopEncodedLink(link);
        }

        RemoteSender = sender;
        if (sender is not null || feed is not null)
        {
            _lastRemoteSender = sender;
            _lastRemoteFeed = feed;
        }

        if (!ReferenceEquals(RemoteMediaSource, remoteMediaSource) && remoteMediaSource is not null && clock is not null)
        {
            _clock = clock;
            _remoteMediaStart = clock.GetTimestamp();
        }

        RemoteMediaSource = remoteMediaSource;
        var receives = sender is not null || feed is not null || remoteMediaSource is not null;
        _hasReceivedMedia |= receives;
        if (!IsStopped)
        {
            SetMuted(!receives);
        }
    }

    private TimeSpan RemoteMediaElapsed => _clock is null ? TimeSpan.Zero : _clock.GetElapsedTime(_remoteMediaStart);

    /// <summary>The source starts to receive media from a remote peer: its RTP clock starts.</summary>
    public void StartReceiving(GlobalScope global)
    {
        _global = global;
        _receivingSince = global.ToRelativeHighResolutionTime(global.EventLoop.GetTimestamp());
    }

    /// <summary>
    /// The RTP timestamp of the media received at a time of the event loop, with the usual clock rates (90 kHz for the video,
    /// and 48 kHz for the audio), or null when no media was received.
    /// </summary>
    public uint? GetRtpTimestamp(long timestamp)
    {
        if (_global is null)
            return null;

        var elapsed = Math.Max(0, _global.ToRelativeHighResolutionTime(timestamp) - _receivingSince);
        return unchecked((uint)(long)(elapsed * (Kind == MediaTrackKinds.Audio ? 48 : 90)));
    }

    // The frames are not delayed by the emulated network: they are received when they are presented
    public override VideoFrameTiming GetVideoFrameTiming(Window window, long timestamp)
    {
        var now = window.ToRelativeHighResolutionTime(timestamp);
        return new VideoFrameTiming(RemoteSource?.GetVideoFrameTiming(window, timestamp).CaptureTime, GetRtpTimestamp(timestamp) is null ? null : now, GetRtpTimestamp(timestamp));
    }

    public void End() => EndAllTracks();

    public override Dictionary<string, object> GetInitialSettings() => new(StringComparer.Ordinal) { ["deviceId"] = "", ["groupId"] = "" };

    /// <summary>The last frame that was received: it stays the current one until the (new) track of the sender has a frame.</summary>
    public override MediaVideoFrame? GetVideoFrame() => _lastFrame = GetSentVideoFrame() ?? _lastFrame;

    public override int AudioChannelCount => RemoteMediaSource?.AudioChannelCount ?? EncodedLink?.Decoded.AudioChannelCount ?? RemoteTrack?.AudioChannelCount ?? 1;

    public override int AudioSampleRate => RemoteMediaSource?.AudioSampleRate ?? RemoteSource?.AudioSampleRate ?? 48000;

    public override long AudioPosition => RemoteMediaSource is { } media ? (long)(RemoteMediaElapsed.TotalSeconds * media.AudioSampleRate) : _audioOffset + (RemoteSource?.AudioPosition ?? 0);

    public override void ReadAudio(long position, Span<float> destination)
    {
        if (RemoteMediaSource is { } media)
        {
            media.ReadAudio(position, destination);
        }
        else if (RemoteTrack is { } track && !(EncodedLink is not null && HasNothingToEncode(track)))
        {
            if (EncodedLink is { } link)
            {
                link.Decoded.ReadAudio(position - _audioOffset, destination);
            }
            else
            {
                track.ReadAudio(position - _audioOffset, destination);
            }
        }
        else
        {
            destination.Clear();
        }
    }
}
