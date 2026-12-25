using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The part of the pipeline of the encoded frames that gave a frame to an <see cref="RtcRtpScriptTransform"/>.</summary>
internal interface IRtcFrameTransformClient
{
    /// <summary>The transform wrote the frame (called on the event loop of the owner of the transform). The frames of a transform that is not used anymore are dropped.</summary>
    void OnFrameWritten(RtcRtpScriptTransform transform, RtcEncodedFramePacket packet);
}

/// <summary>The codecs of a part of the pipeline: they are released once, with the global object at the latest.</summary>
internal abstract class RtcFrameCodecs : IMediaCodecOwner
{
    private readonly GlobalScope _global;
    private readonly List<MediaCodecImplementation> _codecs = [];

    protected RtcFrameCodecs(GlobalScope global) => _global = global;

    protected bool IsStopped { get; private set; }

    /// <summary>Stops the coding and releases the codecs.</summary>
    public virtual void Stop()
    {
        IsStopped = true;
        foreach (var codec in _codecs)
        {
            _global.MediaCodecs.Release(codec);
        }

        _codecs.Clear();
    }

    void IMediaCodecOwner.OnGlobalDestroyed() => Stop();

    /// <summary>Keeps a codec until it is released. The codec is null when the backend does not support the format.</summary>
    protected T? Register<T>(T? codec)
        where T : MediaCodecImplementation
    {
        if (codec is null)
            return null;

        _codecs.Add(codec);
        _global.MediaCodecs.Add(this, codec);
        return codec;
    }

    protected void Release<T>(ref T? codec)
        where T : MediaCodecImplementation
    {
        if (codec is null)
            return;

        _codecs.Remove(codec);
        _global.MediaCodecs.Release(codec);
        codec = null;
    }
}

/// <summary>
/// Encodes the frames of the track of a sender, and gives them to the transform of the sender. It is used by the event loop
/// of the sender.
/// </summary>
internal sealed class RtcFrameEncoder : RtcFrameCodecs, IRtcFrameTransformClient
{
    private const string VideoMimeType = "video/VP8";
    private const string AudioMimeType = "audio/opus";

    private readonly GlobalScope _global;
    private readonly RtcRtpSender _sender;
    private readonly Func<uint> _getRtpTimestamp;
    private readonly Action<RtcEncodedFramePacket> _send;
    private readonly string? _layer;
    private readonly MediaStreamTrackReader _reader;
    private MediaVideoEncoder? _videoEncoder;
    private MediaAudioEncoder? _audioEncoder;
    private (uint Width, uint Height) _videoSize;
    private (uint SampleRate, uint Channels) _audioFormat;
    private ulong _frameId;

    /// <summary>Creates an encoder, which reads the track until <see cref="Stop"/>.</summary>
    /// <param name="global">The global object whose event loop and codecs are used.</param>
    /// <param name="sender">The sender.</param>
    /// <param name="track">The track of the sender.</param>
    /// <param name="layer">The mid of the receiver: when it is the rid of a simulcast layer, the frames are encoded at the size of this layer.</param>
    /// <param name="getRtpTimestamp">Returns the RTP timestamp of a frame that is encoded now.</param>
    /// <param name="send">Sends an encoded frame to the receiver.</param>
    public RtcFrameEncoder(GlobalScope global, RtcRtpSender sender, MediaStreamTrack track, string? layer, Func<uint> getRtpTimestamp, Action<RtcEncodedFramePacket> send)
        : base(global)
    {
        _global = global;
        _sender = sender;
        _layer = layer;
        _getRtpTimestamp = getRtpTimestamp;
        _send = send;
        _reader = new MediaStreamTrackReader(global, track, OnVideoFrame, OnAudioData, static () => { });
        _reader.Start();
    }

    public override void Stop()
    {
        _reader.Stop();
        base.Stop();
    }

    public void OnFrameWritten(RtcRtpScriptTransform transform, RtcEncodedFramePacket packet)
    {
        if (!IsStopped && ReferenceEquals(transform, _sender.Transform))
        {
            _send(packet);
        }
    }

    private void OnVideoFrame(VideoFrame frame)
    {
        try
        {
            if (!IsStopped)
            {
                EncodeVideo(frame);
            }
        }
#pragma warning disable CA1031 // A frame that the codec cannot encode is dropped
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
        }
        finally
        {
            frame.Close();
        }
    }

    private void OnAudioData(AudioData data)
    {
        try
        {
            if (!IsStopped)
            {
                EncodeAudio(data);
            }
        }
#pragma warning disable CA1031 // The samples that the codec cannot encode are dropped
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
        }
        finally
        {
            data.Close();
        }
    }

    private void EncodeVideo(VideoFrame frame)
    {
        var (width, height) = (frame.DisplayWidth, frame.DisplayHeight);
        if (width == 0 || height == 0)
            return;

        // The encoder scales the frames to the size of its configuration
        if (_layer is not null && _sender.Encodings.FirstOrDefault(encoding => encoding.Rid == _layer) is { ScaleResolutionDownBy: > 1 and var scale })
        {
            width = Math.Max(1, (uint)(width / scale));
            height = Math.Max(1, (uint)(height / scale));
        }

        if (_videoEncoder is null || _videoSize != (width, height))
        {
            Release(ref _videoEncoder);
            _videoSize = (width, height);
            var config = new VideoEncoderConfig { Codec = "vp8", Width = width, Height = height, LatencyMode = LatencyMode.Realtime };
            _videoEncoder = _global.Options.MediaCodecs is { } codecs && codecs.IsConfigSupported(config) ? Register(codecs.CreateVideoEncoder(config)) : null;
            _sender.KeyFrameRequested = true;
        }

        if (_videoEncoder is null)
            return;

        var keyFrame = _sender.KeyFrameRequested;
        _sender.KeyFrameRequested = false;
        var rtpTimestamp = _getRtpTimestamp();
        foreach (var output in _videoEncoder.Encode(frame, new VideoEncoderEncodeOptions { KeyFrame = keyFrame }))
        {
            var frameId = ++_frameId;
            Send(new RtcEncodedFramePacket(this, output.Chunk.Data.ToArray(), output.Chunk.Type, output.Chunk.Timestamp, output.Chunk.Duration, new RtcEncodedVideoFrameMetadata
            {
                SynchronizationSource = _sender.Ssrc,
                PayloadType = GetPayloadType(VideoMimeType),
                ContributingSources = [],
                RtpTimestamp = rtpTimestamp,
                MimeType = VideoMimeType,
                FrameId = frameId,
                Dependencies = output.Chunk.Type == EncodedVideoChunkType.Key ? [] : [frameId - 1],
                Width = (ushort)Math.Min(width, ushort.MaxValue),
                Height = (ushort)Math.Min(height, ushort.MaxValue),
                SpatialIndex = 0,
                TemporalIndex = output.TemporalLayerId ?? 0,
                Timestamp = output.Chunk.Timestamp,
            }, AudioMetadata: null, AudioFormat: default));
        }
    }

    private void EncodeAudio(AudioData data)
    {
        var format = ((uint)data.SampleRate, data.NumberOfChannels);
        if (_audioEncoder is null || _audioFormat != format)
        {
            Release(ref _audioEncoder);
            _audioFormat = format;
            var config = new AudioEncoderConfig { Codec = "opus", SampleRate = _audioFormat.SampleRate, NumberOfChannels = _audioFormat.Channels };
            _audioEncoder = _global.Options.MediaCodecs is { } codecs && codecs.IsConfigSupported(config) ? Register(codecs.CreateAudioEncoder(config)) : null;
        }

        if (_audioEncoder is null)
            return;

        var rtpTimestamp = _getRtpTimestamp();
        foreach (var output in _audioEncoder.Encode(data))
        {
            Send(new RtcEncodedFramePacket(this, output.Chunk.Data.ToArray(), EncodedVideoChunkType.Key, output.Chunk.Timestamp, output.Chunk.Duration, VideoMetadata: null, new RtcEncodedAudioFrameMetadata
            {
                SynchronizationSource = _sender.Ssrc,
                PayloadType = GetPayloadType(AudioMimeType),
                ContributingSources = [],
                RtpTimestamp = rtpTimestamp,
                MimeType = AudioMimeType,
            }, _audioFormat));
        }
    }

    private byte GetPayloadType(string mimeType)
        => _sender.Transceiver.NegotiatedCodecs.FirstOrDefault(codec => string.Equals(codec.MimeType, mimeType, StringComparison.OrdinalIgnoreCase))?.PayloadType ?? 0;

    private void Send(RtcEncodedFramePacket packet)
    {
        if (_sender.Transform is { } transform)
        {
            transform.PostFrame(packet);
        }
        else
        {
            _send(packet);
        }
    }
}

/// <summary>
/// Gives the received frames to the transform of a receiver, and decodes them. It is used by the event loop of the receiver.
/// </summary>
internal sealed class RtcFrameDecoder : RtcFrameCodecs, IRtcFrameTransformClient
{
    private const double DefaultFrameDuration = 1000.0 / 30;

    private readonly GlobalScope _global;
    private readonly RtcRtpReceiver _receiver;
    private readonly bool _isVideo;
    private MediaVideoDecoder? _videoDecoder;
    private MediaAudioDecoder? _audioDecoder;
    private (uint SampleRate, uint Channels) _audioFormat;
    private short _sequenceNumber;

    public RtcFrameDecoder(GlobalScope global, RtcRtpReceiver receiver)
        : base(global)
    {
        _global = global;
        _receiver = receiver;
        _isVideo = receiver.Transceiver.Kind == "video";
        Decoded = new GeneratorTrackSource(_isVideo ? MediaTrackKinds.Video : MediaTrackKinds.Audio);
    }

    /// <summary>The source of the decoded media.</summary>
    public GeneratorTrackSource Decoded { get; }

    public void OnFrameWritten(RtcRtpScriptTransform transform, RtcEncodedFramePacket packet)
    {
        if (!IsStopped && ReferenceEquals(transform, _receiver.Transform))
        {
            Decode(packet);
        }
    }

    /// <summary>The receiver received a frame. A frame without data is not sent: the packets have a payload.</summary>
    public void Receive(RtcEncodedFramePacket packet)
    {
        if (IsStopped || packet.Data.Length == 0)
            return;

        if (_receiver.Transform is not { } transform)
        {
            Decode(packet);
            return;
        }

        var receiveTime = _global.ToRelativeHighResolutionTime(_global.EventLoop.GetTimestamp());
        transform.PostFrame(packet with
        {
            Client = this,
            VideoMetadata = packet.VideoMetadata?.With(new RtcEncodedVideoFrameMetadata { ReceiveTime = receiveTime }),
            AudioMetadata = packet.AudioMetadata?.With(new RtcEncodedAudioFrameMetadata { ReceiveTime = receiveTime, SequenceNumber = unchecked(_sequenceNumber++) }),
        });
    }

    private void Decode(RtcEncodedFramePacket packet)
    {
        try
        {
            if (_isVideo)
            {
                DecodeVideo(packet);
            }
            else
            {
                DecodeAudio(packet);
            }
        }
#pragma warning disable CA1031 // The frames come from the scripts: the ones that cannot be decoded are dropped
        catch (Exception ex) when (ex is not OutOfMemoryException)
#pragma warning restore CA1031
        {
        }
    }

    private void DecodeVideo(RtcEncodedFramePacket packet)
    {
        var config = new VideoDecoderConfig { Codec = "vp8" };
        _videoDecoder ??= _global.Options.MediaCodecs is { } codecs && codecs.IsConfigSupported(config) ? Register(codecs.CreateVideoDecoder(config)) : null;
        if (_videoDecoder is null)
            return;

        foreach (var frame in _videoDecoder.Decode(new EncodedVideoChunk(new EncodedVideoChunkInit { Type = packet.Type, Timestamp = packet.Timestamp, Duration = packet.Duration, Data = packet.Data })))
        {
            Decoded.Write(frame);
            frame.Close();
            _receiver.Source.FlowClock.Advance(packet.Duration is { } duration and > 0 ? duration / 1000.0 : DefaultFrameDuration, GetNow());
        }
    }

    private void DecodeAudio(RtcEncodedFramePacket packet)
    {
        if (_audioFormat != packet.AudioFormat)
        {
            _audioFormat = packet.AudioFormat;
            Release(ref _audioDecoder);
        }

        var config = new AudioDecoderConfig { Codec = "opus", SampleRate = 48000, NumberOfChannels = _audioFormat.Channels };
        _audioDecoder ??= _global.Options.MediaCodecs is { } codecs && codecs.IsConfigSupported(config) ? Register(codecs.CreateAudioDecoder(config)) : null;
        if (_audioDecoder is null)
            return;

        foreach (var data in _audioDecoder.Decode(new EncodedAudioChunk(new EncodedAudioChunkInit { Type = EncodedAudioChunkType.Key, Timestamp = packet.Timestamp, Duration = packet.Duration, Data = packet.Data })))
        {
            var duration = data.SampleRate > 0 ? data.NumberOfFrames * 1000.0 / data.SampleRate : 0;
            Decoded.Write(data);
            data.Close();
            _receiver.Source.FlowClock.Advance(duration, GetNow());
        }
    }

    private double GetNow() => _global.ToRelativeHighResolutionTime(_global.EventLoop.GetTimestamp());
}

/// <summary>
/// The encoded frames that a sender sends to a receiver, when one of them has an <see cref="RtcRtpScriptTransform"/>: the
/// frames of the track are encoded, given to the transform of the sender, then to the one of the receiver, and decoded.
/// Without transform, the receiver plays the track of the sender directly.
/// </summary>
internal sealed class RtcEncodedMediaLink
{
    private readonly RtcFrameDecoder _decoder;
    private readonly RtcFrameEncoder? _encoder;
    private readonly RtcRtpSender? _sender;
    private readonly MediaStreamTrack? _track;

    /// <summary>Creates the link of a sender and a receiver that share their event loop.</summary>
    public RtcEncodedMediaLink(GlobalScope global, RtcRtpSender sender, RtcRtpReceiver receiver, MediaStreamTrack track)
        : this(global, receiver)
    {
        _sender = sender;
        _track = track;
        _encoder = new RtcFrameEncoder(global, sender, track, receiver.Transceiver.Mid, () => receiver.Source.GetRtpTimestamp(global.EventLoop.GetTimestamp()) ?? 0, _decoder.Receive);
    }

    /// <summary>Creates the link of a receiver whose sender encodes the frames on another event loop (see <see cref="RtcRemoteMediaFeed"/>).</summary>
    public RtcEncodedMediaLink(GlobalScope global, RtcRtpReceiver receiver) => _decoder = new RtcFrameDecoder(global, receiver);

    /// <summary>The source of the decoded media.</summary>
    public GeneratorTrackSource Decoded => _decoder.Decoded;

    /// <summary>Whether the link is the one of a track that a sender sends.</summary>
    public bool Matches(RtcRtpSender sender, MediaStreamTrack track) => ReferenceEquals(_sender, sender) && ReferenceEquals(_track, track);

    /// <summary>The receiver received a frame.</summary>
    public void Receive(RtcEncodedFramePacket packet) => _decoder.Receive(packet);

    public void Stop()
    {
        _encoder?.Stop();
        _decoder.Stop();
    }
}
