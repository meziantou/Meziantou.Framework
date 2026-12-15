using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The encoded frames that a sender sends to a receiver of the same process, when one of them has an
/// <see cref="RtcRtpScriptTransform"/>: the frames of the track are encoded, given to the transform of the sender, then to the
/// one of the receiver, and decoded. Without transform, the receiver plays the track of the sender directly.
/// </summary>
internal sealed class RtcEncodedMediaLink
{
    private const string VideoMimeType = "video/VP8";
    private const string AudioMimeType = "audio/opus";
    private const double DefaultFrameDuration = 1000.0 / 30;

    private readonly GlobalScope _global;
    private readonly RtcRtpSender _sender;
    private readonly RtcRtpReceiver _receiver;
    private readonly MediaStreamTrack _track;
    private readonly MediaStreamTrackReader _reader;
    private readonly bool _isVideo;
    private MediaVideoEncoder? _videoEncoder;
    private MediaVideoDecoder? _videoDecoder;
    private MediaAudioEncoder? _audioEncoder;
    private MediaAudioDecoder? _audioDecoder;
    private (uint Width, uint Height) _videoSize;
    private (uint SampleRate, uint Channels) _audioFormat;
    private ulong _frameId;
    private short _sequenceNumber;
    private bool _stopped;

    public RtcEncodedMediaLink(GlobalScope global, RtcRtpSender sender, RtcRtpReceiver receiver, MediaStreamTrack track)
    {
        _global = global;
        _sender = sender;
        _receiver = receiver;
        _track = track;
        _isVideo = sender.Transceiver.Kind == "video";
        Decoded = new GeneratorTrackSource(_isVideo ? MediaTrackKinds.Video : MediaTrackKinds.Audio);
        _reader = new MediaStreamTrackReader(global, track, OnVideoFrame, OnAudioData, static () => { });
        _reader.Start();
    }

    /// <summary>The source of the decoded media.</summary>
    public GeneratorTrackSource Decoded { get; }

    private MediaCodecBackend? Codecs => _global.Options.MediaCodecs;

    /// <summary>Whether the link is the one of a track that a sender sends.</summary>
    public bool Matches(RtcRtpSender sender, MediaStreamTrack track) => ReferenceEquals(_sender, sender) && ReferenceEquals(_track, track);

    public void Stop()
    {
        if (_stopped)
            return;

        _stopped = true;
        _reader.Stop();
        _videoEncoder?.Dispose();
        _videoDecoder?.Dispose();
        _audioEncoder?.Dispose();
        _audioDecoder?.Dispose();
    }

    private void OnVideoFrame(VideoFrame frame)
    {
        try
        {
            if (!_stopped)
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
            if (!_stopped)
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

        if (_videoEncoder is null || _videoSize != (width, height))
        {
            _videoEncoder?.Dispose();
            _videoSize = (width, height);
            var config = new VideoEncoderConfig { Codec = "vp8", Width = width, Height = height, LatencyMode = LatencyMode.Realtime };
            _videoEncoder = Codecs is { } codecs && codecs.IsConfigSupported(config) ? codecs.CreateVideoEncoder(config) : null;
            _sender.KeyFrameRequested = true;
        }

        if (_videoEncoder is null)
            return;

        var keyFrame = _sender.KeyFrameRequested;
        _sender.KeyFrameRequested = false;
        var rtpTimestamp = GetRtpTimestamp();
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
            }, AudioMetadata: null));
        }
    }

    private void EncodeAudio(AudioData data)
    {
        var format = ((uint)data.SampleRate, data.NumberOfChannels);
        if (_audioEncoder is null || _audioFormat != format)
        {
            _audioEncoder?.Dispose();
            _audioDecoder?.Dispose();
            _audioDecoder = null;
            _audioFormat = format;
            var config = new AudioEncoderConfig { Codec = "opus", SampleRate = _audioFormat.SampleRate, NumberOfChannels = _audioFormat.Channels };
            _audioEncoder = Codecs is { } codecs && codecs.IsConfigSupported(config) ? codecs.CreateAudioEncoder(config) : null;
        }

        if (_audioEncoder is null)
            return;

        var rtpTimestamp = GetRtpTimestamp();
        foreach (var output in _audioEncoder.Encode(data))
        {
            Send(new RtcEncodedFramePacket(this, output.Chunk.Data.ToArray(), EncodedVideoChunkType.Key, output.Chunk.Timestamp, output.Chunk.Duration, VideoMetadata: null, new RtcEncodedAudioFrameMetadata
            {
                SynchronizationSource = _sender.Ssrc,
                PayloadType = GetPayloadType(AudioMimeType),
                ContributingSources = [],
                RtpTimestamp = rtpTimestamp,
                MimeType = AudioMimeType,
            }));
        }
    }

    private uint GetRtpTimestamp() => _receiver.Source.GetRtpTimestamp(_global.EventLoop.GetTimestamp()) ?? 0;

    private byte GetPayloadType(string mimeType)
        => _sender.Transceiver.NegotiatedCodecs.FirstOrDefault(codec => string.Equals(codec.MimeType, mimeType, StringComparison.OrdinalIgnoreCase))?.PayloadType ?? 0;

    /// <summary>The encoder of the sender created a frame.</summary>
    private void Send(RtcEncodedFramePacket packet)
    {
        if (_sender.Transform is { } transform)
        {
            transform.PostFrame(packet);
        }
        else
        {
            Receive(packet);
        }
    }

    /// <summary>A transform wrote a frame: the frames of a transform that is not used anymore are dropped.</summary>
    public void OnFrameWritten(RtcRtpScriptTransform transform, RtcEncodedFramePacket packet)
    {
        if (_stopped)
            return;

        if (ReferenceEquals(transform, _sender.Transform))
        {
            Receive(packet);
        }
        else if (ReferenceEquals(transform, _receiver.Transform))
        {
            Decode(packet);
        }
    }

    /// <summary>The receiver received a frame. A frame without data is not sent: the packets have a payload.</summary>
    private void Receive(RtcEncodedFramePacket packet)
    {
        if (packet.Data.Length == 0)
            return;

        if (_receiver.Transform is not { } transform)
        {
            Decode(packet);
            return;
        }

        var receiveTime = _global.ToRelativeHighResolutionTime(_global.EventLoop.GetTimestamp());
        transform.PostFrame(packet with
        {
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
        _videoDecoder ??= Codecs is { } codecs && codecs.IsConfigSupported(config) ? codecs.CreateVideoDecoder(config) : null;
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
        var config = new AudioDecoderConfig { Codec = "opus", SampleRate = 48000, NumberOfChannels = _audioFormat.Channels };
        _audioDecoder ??= Codecs is { } codecs && codecs.IsConfigSupported(config) ? codecs.CreateAudioDecoder(config) : null;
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
