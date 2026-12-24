using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// What a transceiver of a connection sends, as the remote connection sees it. A connection publishes the list for the peers
/// whose event loops are not its own: the values are immutable, and the objects (<see cref="Sender"/> and <see cref="Track"/>)
/// are only compared, or used by a task of the event loop of the sender.
/// </summary>
/// <param name="Sender">The sender.</param>
/// <param name="Track">The track of the sender.</param>
/// <param name="Mid">The mid of the transceiver.</param>
/// <param name="Kind">The kind of the transceiver.</param>
/// <param name="IsSending">Whether the sender sends media.</param>
/// <param name="HasTransform">Whether the sender has a transform of its encoded frames.</param>
/// <param name="Ssrc">The synchronization source of the first encoding.</param>
/// <param name="Encodings">The encodings of the sender.</param>
internal sealed record RtcSentMedia(RtcRtpSender Sender, MediaStreamTrack? Track, string? Mid, string Kind, bool IsSending, bool HasTransform, uint Ssrc, IReadOnlyList<RtcRtpEncodingParameters> Encodings)
{
    /// <summary>The frame rate of the settings of the track, or null.</summary>
    public object? FrameRate { get; init; }

    /// <summary>Describes what a transceiver sends (on the event loop of its connection).</summary>
    public static RtcSentMedia Create(RtcRtpTransceiver transceiver)
    {
        var sender = transceiver.Sender;
        var isSending = !transceiver.IsStopped && !transceiver.Stopping && RtcPeerConnection.Sends(transceiver.NegotiatedDirection) && sender.IsSending;
        return new RtcSentMedia(sender, sender.Track, transceiver.Mid, transceiver.Kind, isSending, sender.Transform is not null, sender.Ssrc, [.. sender.Encodings])
        {
            FrameRate = sender.Track?.LiveSettings.GetValueOrDefault("frameRate"),
        };
    }

    /// <summary>
    /// The media that a media description of the receiver gets: the one of the transceiver with the same mid, or a simulcast
    /// layer that the remote description sends as a media description of its own (its mid is the rid of the layer).
    /// </summary>
    public static RtcSentMedia? Find(IReadOnlyList<RtcSentMedia> media, string mid, string kind)
    {
        var result = media.FirstOrDefault(sent => sent.Mid == mid) ?? media.FirstOrDefault(sent => sent.Kind == kind && sent.Encodings.Any(encoding => encoding.Rid == mid));
        return result is { IsSending: true } ? result : null;
    }
}

/// <summary>
/// The media that a receiver gets from a sender whose event loop is another one (the two pages can run on two threads). The
/// track and its source are only read by the event loop of the sender: its frames and its audio samples are posted to the
/// event loop of the receiver, where <see cref="Track"/> plays them. When a sender or a receiver has a transform, the frames
/// are encoded by the event loop of the sender, and decoded by the one of the receiver.
/// </summary>
internal sealed class RtcRemoteMediaFeed
{
    private readonly RtcPeerConnection _receivingConnection;
    private readonly RtcPeerConnection _sendingConnection;
    private readonly RtcRtpSender _sender;
    private readonly MediaStreamTrack _sentTrack;
    private readonly RemoteTrackSource _source;
    private readonly RtcEncodedMediaLink? _link;
    private readonly string? _mid;

    // The state of the event loop of the sender
    private MediaStreamTrackReader? _reader;
    private RtcFrameEncoder? _encoder;
    private double _startTime;
    private bool? _isSilenced;
    private bool _isSendingStopped;

    // Whether the sender had another track when the feed had to start (set before the sender publishes its next track)
    private volatile bool _isNeverStarted;

    /// <summary>Creates a feed, on the event loop of the receiver.</summary>
    public RtcRemoteMediaFeed(RtcPeerConnection receivingConnection, RtcSentMedia media, MediaStreamTrack sentTrack, string? mid, RtcEncodedMediaLink? link)
    {
        var global = receivingConnection.Global!;
        _receivingConnection = receivingConnection;
        _sendingConnection = media.Sender.Connection;
        _sender = media.Sender;
        _sentTrack = sentTrack;
        _link = link;
        _mid = mid;
        Media = media;
        _source = new RemoteTrackSource(global, relay: null, media.Kind == "video" ? MediaTrackKinds.Video : MediaTrackKinds.Audio, "", muted: false);
        Track = new MediaStreamTrack(global, _source);
        _sendingConnection.QueueTask(StartSending);
    }

    /// <summary>What the sender last published.</summary>
    public RtcSentMedia Media { get; private set; }

    /// <summary>The track of the receiver that plays the media. It is disabled while the track of the sender is disabled, muted or ended.</summary>
    public MediaStreamTrack Track { get; }

    /// <summary>Uses what the sender published again. Returns false when another feed is needed (another track, the frames are encoded or not, or this feed did not start).</summary>
    public bool TryUpdate(RtcSentMedia media, bool isEncoded)
    {
        if (!ReferenceEquals(media.Sender, _sender) || !ReferenceEquals(media.Track, _sentTrack) || isEncoded != _link is not null || _isNeverStarted)
            return false;

        Media = media;
        return true;
    }

    /// <summary>The receiver requests a key frame.</summary>
    public void RequestKeyFrame(string? rid) => _sendingConnection.QueueTask(() => _sender.RequestKeyFrame(rid));

    /// <summary>The receiver does not use the feed anymore.</summary>
    public void Stop()
    {
        Track.Stop();
        _sendingConnection.QueueTask(StopSending);
    }

    private void StartSending()
    {
        if (_isSendingStopped || _sendingConnection.IsClosed)
            return;

        // The peer is told when its sender changes: it creates another feed, also when the sender has the first track again
        if (!ReferenceEquals(_sender.Track, _sentTrack))
        {
            _isNeverStarted = true;
            return;
        }

        var global = _sendingConnection.Global!;
        _sendingConnection.MediaFeeds.Add(this);
        _startTime = _sendingConnection.Now;
        _sentTrack.AddStateChangedCallback(OnSentTrackStateChanged);
        _sentTrack.AddEnabledChangedCallback(OnSentTrackStateChanged);
        OnSentTrackStateChanged();
        if (_link is null)
        {
            _reader = new MediaStreamTrackReader(global, _sentTrack, _source.PostVideoFrame, _source.PostAudioData, static () => { });
            _reader.Start();
        }
        else
        {
            _encoder = new RtcFrameEncoder(global, _sender, _sentTrack, _mid, GetRtpTimestamp, packet => _receivingConnection.QueueTask(() => _link.Receive(packet)));
        }
    }

    /// <summary>Stops the reading of the track of the sender, on the event loop of the sender.</summary>
    public void StopSending()
    {
        if (_isSendingStopped)
            return;

        _isSendingStopped = true;
        _sendingConnection.MediaFeeds.Remove(this);
        _sentTrack.RemoveStateChangedCallback(OnSentTrackStateChanged);
        _sentTrack.RemoveEnabledChangedCallback(OnSentTrackStateChanged);
        _reader?.Stop();
        _encoder?.Stop();
    }

    private uint GetRtpTimestamp() => unchecked((uint)(long)(Math.Max(0, _sendingConnection.Now - _startTime) * (_sentTrack.Source.Kind == MediaTrackKinds.Audio ? 48 : 90)));

    private void OnSentTrackStateChanged()
    {
        var isSilenced = _link is null ? RtcRemoteTrackSource.IsSilenced(_sentTrack) : RtcRemoteTrackSource.HasNothingToEncode(_sentTrack);
        if (_isSilenced == isSilenced)
            return;

        _isSilenced = isSilenced;

        // The reader only gets the next frames of a source that pushes them, when the track is enabled
        if (!isSilenced && _link is null && _sentTrack is { Source: { PushesMedia: true, Kind: MediaTrackKinds.Video } } && _sentTrack.GetVideoFrame() is { } current)
        {
            _source.PostVideoFrame(new VideoFrame(new BitmapPixels(current.Width, current.Height, current.Pixels.ToArray()), timestamp: 0, duration: null, rotation: 0, flip: false));
        }

        _receivingConnection.QueueTask(() => Track.Enabled = !isSilenced);
    }
}
