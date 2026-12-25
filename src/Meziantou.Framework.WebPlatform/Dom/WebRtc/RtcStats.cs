using System.Collections;
using System.Globalization;
using System.Text.Json;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The type of a statistics object (https://w3c.github.io/webrtc-stats/#dom-rtcstatstype).</summary>
/// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype"/>
[IdlInterface("RTCStatsType", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype")]
public enum RtcStatsType
{
    /// <summary>A codec of the RTP streams.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-codec"/>
    [IdlMember("codec", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-codec")]
    Codec,

    /// <summary>A received RTP stream.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-inbound-rtp"/>
    [IdlMember("inbound-rtp", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-inbound-rtp")]
    InboundRtp,

    /// <summary>A sent RTP stream.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-outbound-rtp"/>
    [IdlMember("outbound-rtp", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-outbound-rtp")]
    OutboundRtp,

    /// <summary>The reception of a sent RTP stream by the remote peer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-remote-inbound-rtp"/>
    [IdlMember("remote-inbound-rtp", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-remote-inbound-rtp")]
    RemoteInboundRtp,

    /// <summary>The sending of a received RTP stream by the remote peer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-remote-outbound-rtp"/>
    [IdlMember("remote-outbound-rtp", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-remote-outbound-rtp")]
    RemoteOutboundRtp,

    /// <summary>The track of a sender.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-media-source"/>
    [IdlMember("media-source", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-media-source")]
    MediaSource,

    /// <summary>The playout of the audio.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-media-playout"/>
    [IdlMember("media-playout", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-media-playout")]
    MediaPlayout,

    /// <summary>The connection.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-peer-connection"/>
    [IdlMember("peer-connection", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-peer-connection")]
    PeerConnection,

    /// <summary>A data channel.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-data-channel"/>
    [IdlMember("data-channel", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-data-channel")]
    DataChannel,

    /// <summary>A transport.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-transport"/>
    [IdlMember("transport", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-transport")]
    Transport,

    /// <summary>A pair of ICE candidates.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-candidate-pair"/>
    [IdlMember("candidate-pair", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-candidate-pair")]
    CandidatePair,

    /// <summary>A local ICE candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-local-candidate"/>
    [IdlMember("local-candidate", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-local-candidate")]
    LocalCandidate,

    /// <summary>A remote ICE candidate.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-remote-candidate"/>
    [IdlMember("remote-candidate", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-remote-candidate")]
    RemoteCandidate,

    /// <summary>A certificate of a transport.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-certificate"/>
    [IdlMember("certificate", "https://w3c.github.io/webrtc-stats/#dom-rtcstatstype-certificate")]
    Certificate,
}

/// <summary>
/// A statistics object of an <see cref="RtcStatsReport"/> (https://w3c.github.io/webrtc-pc/#dom-rtcstats). The members of the
/// dictionary of its type (https://w3c.github.io/webrtc-stats/) are in <see cref="Values"/>.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcstats"/>
[IdlInterface("RTCStats", "https://w3c.github.io/webrtc-pc/#dom-rtcstats")]
public sealed class RtcStats
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);

    internal RtcStats(RtcStatsType type, string id, double timestamp)
    {
        Type = type;
        Id = id;
        Timestamp = timestamp;
    }

    /// <summary>Gets the time of the statistics, in milliseconds since the Unix epoch.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcstats-timestamp"/>
    [IdlMember("timestamp", "https://w3c.github.io/webrtc-pc/#dom-rtcstats-timestamp")]
    public double Timestamp { get; }

    /// <summary>Gets the type of the object, which defines its members.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcstats-type"/>
    [IdlMember("type", "https://w3c.github.io/webrtc-pc/#dom-rtcstats-type")]
    public RtcStatsType Type { get; }

    /// <summary>Gets the identifier of the object, which the other objects use to reference it.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcstats-id"/>
    [IdlMember("id", "https://w3c.github.io/webrtc-pc/#dom-rtcstats-id")]
    public string Id { get; }

    /// <summary>
    /// Gets the members of the dictionary of the type (e.g. <c>packetsSent</c> of <c>RTCOutboundRtpStreamStats</c>): strings,
    /// numbers (<see cref="double"/>) and <see cref="bool"/> values.
    /// </summary>
    [NotInIdl("The members of the dictionaries that inherit from RTCStats")]
    public IReadOnlyDictionary<string, object> Values => _values;

    internal RtcStats Set(string name, string? value)
    {
        if (value is not null)
        {
            _values[name] = value;
        }

        return this;
    }

    internal RtcStats Set(string name, double value)
    {
        _values[name] = value;
        return this;
    }

    internal RtcStats Set(string name, bool value)
    {
        _values[name] = value;
        return this;
    }

    /// <summary>The JavaScript object of the statistics, the same for each access to the report.</summary>
    internal Scripting.JsonText Json => field ??= new Scripting.JsonText(ToJson());

    private string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("id", Id);
            writer.WriteNumber("timestamp", Timestamp);
            writer.WriteString("type", RtcStatsCollector.GetName(Type));
            foreach (var (name, value) in _values)
            {
                switch (value)
                {
                    case string text:
                        writer.WriteString(name, text);
                        break;
                    case double number:
                        writer.WriteNumber(name, number);
                        break;
                    case bool boolean:
                        writer.WriteBoolean(name, boolean);
                        break;
                }
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}

/// <summary>The statistics of a connection, by identifier (https://w3c.github.io/webrtc-pc/#rtcstatsreport-object).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcstatsreport"/>
[IdlInterface("RTCStatsReport", "https://w3c.github.io/webrtc-pc/#dom-rtcstatsreport")]
public sealed class RtcStatsReport : IReadOnlyCollection<KeyValuePair<string, RtcStats>>
{
    private readonly List<KeyValuePair<string, RtcStats>> _entries = [];
    private readonly Dictionary<string, RtcStats> _stats = new(StringComparer.Ordinal);

    internal RtcStatsReport(IEnumerable<RtcStats> stats)
    {
        foreach (var item in stats)
        {
            if (_stats.TryAdd(item.Id, item))
            {
                _entries.Add(KeyValuePair.Create(item.Id, item));
            }
        }
    }

    /// <summary>Gets the number of statistics objects.</summary>
    [NotInIdl("The size member of maplike<DOMString, object>")]
    public int Count => _entries.Count;

    /// <summary>Returns the statistics object with an identifier, or null.</summary>
    /// <param name="id">The identifier.</param>
    [NotInIdl("The get() member of maplike<DOMString, object>")]
    public RtcStats? Get(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _stats.GetValueOrDefault(id);
    }

    /// <summary>Returns whether the report has a statistics object with an identifier.</summary>
    /// <param name="id">The identifier.</param>
    [NotInIdl("The has() member of maplike<DOMString, object>")]
    public bool Has(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _stats.ContainsKey(id);
    }

    /// <summary>Enumerates the identifiers and the statistics objects.</summary>
    [NotInIdl("The entries of maplike<DOMString, object>")]
    public IEnumerator<KeyValuePair<string, RtcStats>> GetEnumerator() => _entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// The time during which an RTP stream flows: the emulated network does not create packets, their number is computed from
/// this time.
/// </summary>
internal sealed class RtcFlowClock
{
    private double _elapsed;
    private double? _startedAt;

    public bool IsRunning => _startedAt is not null;

    /// <summary>Whether the stream has ever flowed.</summary>
    public bool HasStarted { get; private set; }

    /// <summary>The time at which the stream stopped, in the timeline of the global object.</summary>
    public double? StoppedAt { get; private set; }

    public void SetRunning(bool running, double now)
    {
        if (running == IsRunning)
            return;

        if (running)
        {
            _startedAt = now;
            HasStarted = true;
        }
        else
        {
            _elapsed += Math.Max(0, now - _startedAt!.Value);
            _startedAt = null;
            StoppedAt = now;
        }
    }

    /// <summary>Adds the duration of a frame to a clock that does not run, in milliseconds.</summary>
    public void Advance(double duration, double now)
    {
        _elapsed += duration;
        HasStarted = true;
        StoppedAt = now;
    }

    /// <summary>The duration of the flow, in seconds.</summary>
    public double GetSeconds(double now) => (_elapsed + (_startedAt is { } start ? Math.Max(0, now - start) : 0)) / 1000;
}

/// <summary>The counters of a data channel (https://w3c.github.io/webrtc-stats/#dcstats-dict*).</summary>
internal sealed class RtcDataChannelCounters
{
    public int MessagesSent { get; set; }

    public long BytesSent { get; set; }

    public int MessagesReceived { get; set; }

    public long BytesReceived { get; set; }
}

/// <summary>
/// Collects the statistics of a connection (https://w3c.github.io/webrtc-pc/#the-stats-selection-algorithm). The emulated
/// network neither encodes the media nor creates packets: the counters of the RTP streams are the ones of usual streams
/// (an Opus packet every 20ms, and one packet of 1000 bytes for each video frame) during the time the media flows.
/// </summary>
internal sealed class RtcStatsCollector
{
    private const double AudioPacketsPerSecond = 50;
    private const int AudioPacketSize = 80;
    private const int VideoPacketSize = 1000;
    private const int RtpHeaderSize = 12;

    /// <summary>The round-trip time of the emulated network, in seconds.</summary>
    private const double RoundTripTime = 0.001;

    private readonly RtcPeerConnection _connection;
    private readonly Dictionary<string, RtcStats> _stats = new(StringComparer.Ordinal);
    private readonly double _now;
    private readonly double _timestamp;
    private readonly Dictionary<RtcDtlsTransport, TransportTraffic> _traffic = [];

    /// <summary>The packets of a transport.</summary>
    private sealed class TransportTraffic
    {
        public double PacketsSent { get; set; }

        public double PacketsReceived { get; set; }

        public double BytesSent { get; set; }

        public double BytesReceived { get; set; }
    }

    private RtcStatsCollector(RtcPeerConnection connection)
    {
        _connection = connection;
        _now = connection.Now;
        _timestamp = connection.Global!.TimeOrigin + _now;
    }

    public static string GetName(RtcStatsType type) => type switch
    {
        RtcStatsType.Codec => "codec",
        RtcStatsType.InboundRtp => "inbound-rtp",
        RtcStatsType.OutboundRtp => "outbound-rtp",
        RtcStatsType.RemoteInboundRtp => "remote-inbound-rtp",
        RtcStatsType.RemoteOutboundRtp => "remote-outbound-rtp",
        RtcStatsType.MediaSource => "media-source",
        RtcStatsType.MediaPlayout => "media-playout",
        RtcStatsType.PeerConnection => "peer-connection",
        RtcStatsType.DataChannel => "data-channel",
        RtcStatsType.Transport => "transport",
        RtcStatsType.CandidatePair => "candidate-pair",
        RtcStatsType.LocalCandidate => "local-candidate",
        RtcStatsType.RemoteCandidate => "remote-candidate",
        RtcStatsType.Certificate => "certificate",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>The report of a connection, or the one of a sender or a receiver: its RTP streams, and the objects they reference.</summary>
    public static RtcStatsReport Collect(RtcPeerConnection connection, RtcRtpSender? sender, RtcRtpReceiver? receiver)
    {
        var collector = new RtcStatsCollector(connection);
        collector.CollectAll();
        if (sender is null && receiver is null)
            return new RtcStatsReport(collector._stats.Values);

        // The objects referenced directly or indirectly by the RTP streams of the selector
        var selected = new Dictionary<string, RtcStats>(StringComparer.Ordinal);
        var prefix = sender is not null ? "O" + sender.Transceiver.StatsId + "_" : "I" + receiver!.Transceiver.StatsId + "_";
        var queue = new Queue<RtcStats>(collector._stats.Values.Where(stats => stats.Id.StartsWith(prefix, StringComparison.Ordinal)));
        while (queue.TryDequeue(out var stats))
        {
            if (!selected.TryAdd(stats.Id, stats))
                continue;

            foreach (var (name, value) in stats.Values)
            {
                if (name.EndsWith("Id", StringComparison.Ordinal) && value is string id && collector._stats.TryGetValue(id, out var referenced))
                {
                    queue.Enqueue(referenced);
                }
            }
        }

        return new RtcStatsReport(selected.Values);
    }

    private RtcStats Add(RtcStatsType type, string id)
    {
        var stats = new RtcStats(type, id, _timestamp);
        _stats[id] = stats;
        return stats;
    }

    private void CollectAll()
    {
        Add(RtcStatsType.PeerConnection, "P")
            .Set("dataChannelsOpened", _connection.OpenedDataChannelCount)
            .Set("dataChannelsClosed", _connection.ClosedDataChannelCount);

        foreach (var channel in _connection.DataChannels)
        {
            CollectDataChannel(channel);
        }

        // A closed connection has no RTP stream and no transport
        if (_connection.IsClosed)
            return;

        foreach (var transceiver in _connection.GetTransceivers())
        {
            CollectSender(transceiver);
            CollectReceiver(transceiver);
        }

        foreach (var transport in _connection.Transports)
        {
            CollectTransport(transport);
        }
    }

    private static string GetTransportId(RtcDtlsTransport? transport)
    {
        var index = transport is null ? 0 : Math.Max(0, transport.Connection.Transports.ToList().IndexOf(transport));
        return string.Create(CultureInfo.InvariantCulture, $"T{index + 1:00}");
    }

    private TransportTraffic GetTraffic(RtcDtlsTransport? transport)
    {
        if (transport is null)
            return new TransportTraffic();

        if (!_traffic.TryGetValue(transport, out var traffic))
        {
            traffic = new TransportTraffic();
            _traffic.Add(transport, traffic);
        }

        return traffic;
    }

    private void CollectDataChannel(RtcDataChannel channel)
    {
        var counters = channel.Counters;
        var stats = Add(RtcStatsType.DataChannel, "D" + channel.StatsId)
            .Set("label", channel.Label)
            .Set("protocol", channel.Protocol)
            .Set("state", FormatEnum(channel.State))
            .Set("messagesSent", counters.MessagesSent)
            .Set("bytesSent", counters.BytesSent)
            .Set("messagesReceived", counters.MessagesReceived)
            .Set("bytesReceived", counters.BytesReceived);
        if (channel.Id is { } id)
        {
            stats.Set("dataChannelIdentifier", id);
        }

        var traffic = GetTraffic(_connection.Sctp?.Transport);
        traffic.PacketsSent += counters.MessagesSent;
        traffic.PacketsReceived += counters.MessagesReceived;
        traffic.BytesSent += counters.BytesSent;
        traffic.BytesReceived += counters.BytesReceived;
    }

    private static string FormatEnum<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();

    private static double GetFrameRate(MediaStreamTrack? track, RtcRtpEncodingParameters? encoding) => GetFrameRate(track?.LiveSettings.GetValueOrDefault("frameRate"), encoding);

    private static double GetFrameRate(object? trackFrameRate, RtcRtpEncodingParameters? encoding)
    {
        var frameRate = trackFrameRate is { } value ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : 30;
        if (frameRate <= 0)
        {
            frameRate = 30;
        }

        return encoding?.MaxFramerate is { } maxFramerate ? Math.Min(frameRate, maxFramerate) : frameRate;
    }

    private static (int Width, int Height)? GetFrameSize(MediaStreamTrack? track, RtcRtpEncodingParameters? encoding)
    {
        if (track?.Source.GetVideoFrame() is not { } frame)
            return null;

        var scale = Math.Max(1, encoding?.ScaleResolutionDownBy ?? 1);
        return ((int)(frame.Width / scale), (int)(frame.Height / scale));
    }

    private string? CollectCodec(RtcRtpTransceiver transceiver, RtcRtpEncodingParameters? encoding)
    {
        var codec = encoding?.Codec is { } wanted ? transceiver.NegotiatedCodecs.FirstOrDefault(candidate => RtcCodecs.Matches(candidate.ToCodec(), wanted)) : null;
        codec ??= transceiver.NegotiatedCodecs.FirstOrDefault(candidate => !RtcRtpTransceiver.IsResiliencyCodec(candidate.ToCodec().MimeType));
        if (codec is null)
            return null;

        var parameters = codec.ToParameters();
        var transportId = GetTransportId(_connection.GetNetworkTransport(transceiver));
        var id = string.Create(CultureInfo.InvariantCulture, $"C{transportId}_{parameters.PayloadType}");
        if (!_stats.ContainsKey(id))
        {
            var stats = Add(RtcStatsType.Codec, id)
                .Set("payloadType", parameters.PayloadType)
                .Set("transportId", transportId)
                .Set("mimeType", parameters.MimeType)
                .Set("clockRate", parameters.ClockRate)
                .Set("sdpFmtpLine", parameters.SdpFmtpLine);
            if (parameters.Channels is { } channels)
            {
                stats.Set("channels", channels);
            }
        }

        return id;
    }

    private void CollectSender(RtcRtpTransceiver transceiver)
    {
        var sender = transceiver.Sender;
        var isAudio = transceiver.Kind == "audio";
        string? mediaSourceId = null;
        if (sender.Track is { } track && !transceiver.IsStopped)
        {
            mediaSourceId = "S" + transceiver.StatsId;
            var duration = Math.Max(0, _now - sender.CreatedAt) / 1000;
            var source = Add(RtcStatsType.MediaSource, mediaSourceId)
                .Set("trackIdentifier", track.Id)
                .Set("kind", transceiver.Kind);
            if (isAudio)
            {
                source.Set("audioLevel", 0.5).Set("totalAudioEnergy", 0.25 * duration).Set("totalSamplesDuration", duration);
            }
            else
            {
                var frameRate = GetFrameRate(track, encoding: null);
                source.Set("frames", Math.Floor(duration * frameRate)).Set("framesPerSecond", frameRate);
                if (GetFrameSize(track, encoding: null) is { } size)
                {
                    source.Set("width", size.Width).Set("height", size.Height);
                }
            }
        }

        // The streams exist once they are negotiated, even when no packet is sent
        if (transceiver.IsStopped || transceiver.NegotiatedDirection is not (RtcRtpTransceiverDirection.SendRecv or RtcRtpTransceiverDirection.SendOnly))
            return;

        for (var index = 0; index < sender.Encodings.Count; index++)
        {
            CollectOutboundStream(transceiver, index, mediaSourceId);
        }
    }

    private void CollectOutboundStream(RtcRtpTransceiver transceiver, int index, string? mediaSourceId)
    {
        var sender = transceiver.Sender;
        var isAudio = transceiver.Kind == "audio";
        var encoding = sender.Encodings[index];
        var clock = sender.GetFlowClock(index);
        var seconds = clock.GetSeconds(_now);
        var frames = clock.HasStarted ? 1 + Math.Floor(seconds * GetFrameRate(sender.Track, encoding)) : 0;
        var packets = isAudio ? (clock.HasStarted ? 1 + Math.Floor(seconds * AudioPacketsPerSecond) : 0) : frames;
        var bytes = packets * (isAudio ? AudioPacketSize : VideoPacketSize);
        var suffix = string.Create(CultureInfo.InvariantCulture, $"{transceiver.StatsId}_{index}");
        var codecId = CollectCodec(transceiver, encoding);
        var ssrc = unchecked(sender.Ssrc + (uint)index);
        var transport = _connection.GetNetworkTransport(transceiver);
        var transportId = GetTransportId(transport);
        var traffic = GetTraffic(transport);
        var stats = Add(RtcStatsType.OutboundRtp, "O" + suffix)
            .Set("ssrc", ssrc)
            .Set("kind", transceiver.Kind)
            .Set("transportId", transportId)
            .Set("codecId", codecId)
            .Set("mid", transceiver.Mid)
            .Set("mediaSourceId", mediaSourceId)
            .Set("rid", encoding.Rid)
            .Set("encodingIndex", index)
            .Set("packetsSent", packets)
            .Set("bytesSent", bytes)
            .Set("headerBytesSent", packets * RtpHeaderSize)
            .Set("retransmittedPacketsSent", 0)
            .Set("retransmittedBytesSent", 0)
            .Set("totalPacketSendDelay", 0)
            .Set("nackCount", 0)
            .Set("active", encoding.Active && sender.Track is not null);
        if (!isAudio)
        {
            stats.Set("framesEncoded", frames)
                .Set("framesSent", frames)
                .Set("hugeFramesSent", 0)
                .Set("keyFramesEncoded", Math.Min(frames, 1))
                .Set("qpSum", frames * 20)
                .Set("totalEncodeTime", frames * 0.001)
                .Set("qualityLimitationReason", "none")
                .Set("qualityLimitationResolutionChanges", 0)
                .Set("firCount", 0)
                .Set("pliCount", 0)
                .Set("rtxSsrc", unchecked(sender.RtxSsrc + (uint)index))
                .Set("encoderImplementation", "emulated");
            if (clock.IsRunning)
            {
                stats.Set("framesPerSecond", GetFrameRate(sender.Track, encoding));
            }

            if (clock.HasStarted && GetFrameSize(sender.Track, encoding) is { } size)
            {
                stats.Set("frameWidth", size.Width).Set("frameHeight", size.Height);
            }
        }

        traffic.PacketsSent += packets;
        traffic.BytesSent += bytes + (packets * RtpHeaderSize);
        if (!clock.HasStarted)
            return;

        // The RTCP receiver reports of the remote peer
        var reports = 1 + Math.Floor(seconds);
        stats.Set("remoteId", "RI" + suffix);
        Add(RtcStatsType.RemoteInboundRtp, "RI" + suffix)
            .Set("ssrc", ssrc)
            .Set("kind", transceiver.Kind)
            .Set("transportId", transportId)
            .Set("codecId", codecId)
            .Set("localId", "O" + suffix)
            .Set("packetsReceived", packets)
            .Set("packetsLost", 0)
            .Set("jitter", 0)
            .Set("fractionLost", 0)
            .Set("roundTripTime", RoundTripTime)
            .Set("totalRoundTripTime", RoundTripTime * reports)
            .Set("roundTripTimeMeasurements", reports);
    }

    private void CollectReceiver(RtcRtpTransceiver transceiver)
    {
        var receiver = transceiver.Receiver;
        var clock = receiver.Source.FlowClock;
        if (transceiver.IsStopped || !clock.HasStarted)
            return;

        var isAudio = transceiver.Kind == "audio";
        var (remoteMedia, remoteTrack) = receiver.Source.LastRemoteMedia ?? default;
        var remoteEncoding = remoteMedia?.Encodings.FirstOrDefault(encoding => encoding.Rid is not null && encoding.Rid == transceiver.Mid) ?? remoteMedia?.Encodings.FirstOrDefault(encoding => encoding.Active);
        var frameRate = GetFrameRate(remoteMedia?.FrameRate, remoteEncoding);
        var seconds = clock.GetSeconds(_now);
        var frames = 1 + Math.Floor(seconds * frameRate);
        var packets = isAudio ? 1 + Math.Floor(seconds * AudioPacketsPerSecond) : frames;
        var bytes = packets * (isAudio ? AudioPacketSize : VideoPacketSize);
        var suffix = transceiver.StatsId + "_0";
        var codecId = CollectCodec(transceiver, encoding: null);
        var ssrc = remoteMedia?.Ssrc ?? 1;
        var lastPacket = _connection.Global!.TimeOrigin + (clock.IsRunning ? _now : clock.StoppedAt ?? _now);
        var samples = Math.Floor(seconds * 48000);
        var emitted = isAudio ? samples : frames;
        var jitterBufferDelay = receiver.UpdateJitterBufferDelay(emitted);
        var transport = _connection.GetNetworkTransport(transceiver);
        var transportId = GetTransportId(transport);
        var traffic = GetTraffic(transport);
        var stats = Add(RtcStatsType.InboundRtp, "I" + suffix)
            .Set("ssrc", ssrc)
            .Set("kind", transceiver.Kind)
            .Set("transportId", transportId)
            .Set("codecId", codecId)
            .Set("remoteId", "RO" + suffix)
            .Set("trackIdentifier", receiver.Track.Id)
            .Set("mid", transceiver.Mid)
            .Set("packetsReceived", packets)
            .Set("bytesReceived", bytes)
            .Set("headerBytesReceived", packets * RtpHeaderSize)
            .Set("lastPacketReceivedTimestamp", lastPacket)
            .Set("packetsLost", 0)
            .Set("packetsDiscarded", 0)
            .Set("jitter", 0)
            .Set("nackCount", 0)
            .Set("jitterBufferDelay", jitterBufferDelay)
            .Set("jitterBufferTargetDelay", jitterBufferDelay)
            .Set("jitterBufferMinimumDelay", jitterBufferDelay)
            .Set("jitterBufferEmittedCount", emitted)
            .Set("estimatedPlayoutTimestamp", lastPacket);
        if (isAudio)
        {
            stats.Set("audioLevel", 0.5)
                .Set("totalAudioEnergy", 0.25 * seconds)
                .Set("totalSamplesDuration", seconds)
                .Set("totalSamplesReceived", samples)
                .Set("concealedSamples", 0)
                .Set("silentConcealedSamples", 0)
                .Set("concealmentEvents", 0)
                .Set("insertedSamplesForDeceleration", 0)
                .Set("removedSamplesForAcceleration", 0);
        }
        else
        {
            stats.Set("framesReceived", frames)
                .Set("framesDecoded", frames)
                .Set("framesRendered", frames)
                .Set("keyFramesDecoded", 1)
                .Set("framesDropped", 0)
                .Set("firCount", 0)
                .Set("pliCount", 0)
                .Set("qpSum", frames * 20)
                .Set("totalDecodeTime", frames * 0.001)
                .Set("totalInterFrameDelay", seconds)
                .Set("pauseCount", 0)
                .Set("totalPausesDuration", 0)
                .Set("freezeCount", 0)
                .Set("totalFreezesDuration", 0)
                .Set("decoderImplementation", "emulated");
            if (clock.IsRunning)
            {
                stats.Set("framesPerSecond", frameRate);
            }

            if (GetFrameSize(remoteTrack, remoteEncoding) is { } size)
            {
                stats.Set("frameWidth", size.Width).Set("frameHeight", size.Height);
            }
        }

        traffic.PacketsReceived += packets;
        traffic.BytesReceived += bytes + (packets * RtpHeaderSize);

        // The RTCP sender reports of the remote peer
        Add(RtcStatsType.RemoteOutboundRtp, "RO" + suffix)
            .Set("ssrc", ssrc)
            .Set("kind", transceiver.Kind)
            .Set("transportId", transportId)
            .Set("codecId", codecId)
            .Set("localId", "I" + suffix)
            .Set("packetsSent", packets)
            .Set("bytesSent", bytes)
            .Set("remoteTimestamp", lastPacket)
            .Set("reportsSent", 1 + Math.Floor(seconds))
            .Set("roundTripTimeMeasurements", 0)
            .Set("totalRoundTripTime", 0);
    }

    private void CollectTransport(RtcDtlsTransport transport)
    {
        var ice = transport.IceTransport;
        var transportId = GetTransportId(transport);
        var traffic = GetTraffic(transport);
        var stats = Add(RtcStatsType.Transport, transportId)
            .Set("packetsSent", traffic.PacketsSent)
            .Set("packetsReceived", traffic.PacketsReceived)
            .Set("bytesSent", traffic.BytesSent)
            .Set("bytesReceived", traffic.BytesReceived)
            .Set("iceRole", FormatEnum(ice.Role))
            .Set("iceLocalUsernameFragment", ice.LocalUsernameFragment)
            .Set("dtlsState", FormatEnum(transport.State))
            .Set("iceState", FormatEnum(ice.State))
            .Set("dtlsRole", transport.IsClient switch { true => "client", false => "server", null => "unknown" })
            .Set("selectedCandidatePairChanges", ice.SelectedPair is null ? 0 : 1)
            .Set("localCertificateId", CollectCertificate(_connection.Certificate));
        if (transport.RemoteCertificate is { } remoteCertificate)
        {
            stats.Set("remoteCertificateId", CollectCertificate(remoteCertificate));
        }

        if (transport.State == RtcDtlsTransportState.Connected)
        {
            stats.Set("tlsVersion", "FEFD").Set("dtlsCipher", "TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256").Set("srtpCipher", "SRTP_AEAD_AES_128_GCM");
        }

        foreach (var candidate in ice.LocalCandidates)
        {
            CollectCandidate(candidate, transportId, local: true);
        }

        // The username fragment of a peer-reflexive candidate is only exposed once it is signaled
        foreach (var candidate in ice.PeerReflexiveCandidates)
        {
            if (!ice.DtlsTransport.Link.KnowsRemoteEndpoint(candidate))
            {
                var id = CollectCandidate(candidate, transportId, local: false);
                _stats[id].Set("usernameFragment", ice.RemoteUsernameFragment);
            }
        }

        foreach (var candidate in ice.RemoteCandidates)
        {
            CollectCandidate(candidate, transportId, local: false);
        }

        if (ice.SelectedPair is not { } pair)
            return;

        var localId = CollectCandidate(pair.Local, transportId, local: true);
        var remoteId = CollectCandidate(pair.Remote, transportId, local: false);
        var pairId = "CP" + localId + "_" + remoteId;
        stats.Set("selectedCandidatePairId", pairId);

        // A consent check every 2.5 seconds (https://www.rfc-editor.org/rfc/rfc7675)
        var checks = 1 + Math.Floor(Math.Max(0, _now - pair.SelectedAt) / 2500);
        Add(RtcStatsType.CandidatePair, pairId)
            .Set("transportId", transportId)
            .Set("localCandidateId", localId)
            .Set("remoteCandidateId", remoteId)
            .Set("state", "succeeded")
            .Set("nominated", true)
            .Set("packetsSent", traffic.PacketsSent)
            .Set("packetsReceived", traffic.PacketsReceived)
            .Set("bytesSent", traffic.BytesSent)
            .Set("bytesReceived", traffic.BytesReceived)
            .Set("totalRoundTripTime", RoundTripTime * checks)
            .Set("currentRoundTripTime", RoundTripTime)
            .Set("availableOutgoingBitrate", 100_000_000)
            .Set("requestsReceived", checks)
            .Set("requestsSent", checks)
            .Set("responsesReceived", checks)
            .Set("responsesSent", checks)
            .Set("consentRequestsSent", checks - 1)
            .Set("packetsDiscardedOnSend", 0)
            .Set("bytesDiscardedOnSend", 0);
    }

    private string CollectCandidate(RtcIceCandidate candidate, string transportId, bool local)
    {
        var id = string.Create(CultureInfo.InvariantCulture, $"{(local ? "L" : "R")}{candidate.Address}_{candidate.Port}_{candidate.Foundation}");
        if (_stats.ContainsKey(id))
            return id;

        var stats = Add(local ? RtcStatsType.LocalCandidate : RtcStatsType.RemoteCandidate, id)
            .Set("transportId", transportId)
            .Set("address", candidate.Address)
            .Set("protocol", candidate.Protocol is { } protocol ? FormatEnum(protocol) : null)
            .Set("candidateType", candidate.Type is { } type ? FormatEnum(type) : "host")
            .Set("foundation", candidate.Foundation)
            .Set("usernameFragment", candidate.UsernameFragment);
        if (candidate.Port is { } port)
        {
            stats.Set("port", port);
        }

        if (candidate.Priority is { } priority)
        {
            stats.Set("priority", priority);
        }

        return id;
    }

    private string CollectCertificate(RtcCertificate certificate)
    {
        var id = "CF" + certificate.Fingerprint;
        if (!_stats.ContainsKey(id))
        {
            Add(RtcStatsType.Certificate, id)
                .Set("fingerprint", certificate.Fingerprint)
                .Set("fingerprintAlgorithm", "sha-256")
                .Set("base64Certificate", Convert.ToBase64String(certificate.Der.Span));
        }

        return id;
    }
}
