using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The metadata of an encoded frame (https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedframemetadata). A null member is not present.</summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedframemetadata"/>
[IdlInterface("RTCEncodedFrameMetadata", "https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedframemetadata")]
public class RtcEncodedFrameMetadata
{
    /// <summary>Gets the synchronization source of the RTP stream.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-synchronizationsource"/>
    [IdlMember("synchronizationSource", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-synchronizationsource")]
    public uint? SynchronizationSource { get; init; }

    /// <summary>Gets the payload type of the RTP packets.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-payloadtype"/>
    [IdlMember("payloadType", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-payloadtype")]
    public byte? PayloadType { get; init; }

    /// <summary>Gets the contributing sources.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-contributingsources"/>
    [IdlMember("contributingSources", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-contributingsources")]
    public IReadOnlyList<uint>? ContributingSources { get; init; }

    /// <summary>Gets the RTP timestamp.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-rtptimestamp"/>
    [IdlMember("rtpTimestamp", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-rtptimestamp")]
    public uint? RtpTimestamp { get; init; }

    /// <summary>Gets the time at which a received frame was received, in milliseconds.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-receivetime"/>
    [IdlMember("receiveTime", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-receivetime")]
    public double? ReceiveTime { get; init; }

    /// <summary>Gets the time at which the frame was captured, in milliseconds.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-capturetime"/>
    [IdlMember("captureTime", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-capturetime")]
    public double? CaptureTime { get; init; }

    /// <summary>Gets the offset between the clock of the sender and the one of the capture system, in milliseconds.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-sendercapturetimeoffset"/>
    [IdlMember("senderCaptureTimeOffset", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-sendercapturetimeoffset")]
    public double? SenderCaptureTimeOffset { get; init; }

    /// <summary>Gets the MIME type of the codec.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-mimetype"/>
    [IdlMember("mimeType", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedframemetadata-mimetype")]
    public string? MimeType { get; init; }
}

/// <summary>The metadata of an <see cref="RtcEncodedVideoFrame"/> (https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedvideoframemetadata).</summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedvideoframemetadata"/>
[IdlInterface("RTCEncodedVideoFrameMetadata", "https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedvideoframemetadata")]
public sealed class RtcEncodedVideoFrameMetadata : RtcEncodedFrameMetadata
{
    /// <summary>Gets the identifier of the frame, which increases in decoding order.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-frameid"/>
    [IdlMember("frameId", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-frameid")]
    public ulong? FrameId { get; init; }

    /// <summary>Gets the identifiers of the frames that the frame references.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-dependencies"/>
    [IdlMember("dependencies", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-dependencies")]
    public IReadOnlyList<ulong>? Dependencies { get; init; }

    /// <summary>Gets the width of the frame.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-width"/>
    [IdlMember("width", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-width")]
    public ushort? Width { get; init; }

    /// <summary>Gets the height of the frame.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-height"/>
    [IdlMember("height", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-height")]
    public ushort? Height { get; init; }

    /// <summary>Gets the index of the spatial layer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-spatialindex"/>
    [IdlMember("spatialIndex", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-spatialindex")]
    public uint? SpatialIndex { get; init; }

    /// <summary>Gets the index of the temporal layer.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-temporalindex"/>
    [IdlMember("temporalIndex", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-temporalindex")]
    public uint? TemporalIndex { get; init; }

    /// <summary>Gets the presentation timestamp, in microseconds.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-timestamp"/>
    [IdlMember("timestamp", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframemetadata-timestamp")]
    public long? Timestamp { get; init; }

    /// <summary>The metadata with the members of <paramref name="other"/> that are present.</summary>
    internal RtcEncodedVideoFrameMetadata With(RtcEncodedVideoFrameMetadata? other) => other is null ? this : new()
    {
        SynchronizationSource = other.SynchronizationSource ?? SynchronizationSource,
        PayloadType = other.PayloadType ?? PayloadType,
        ContributingSources = other.ContributingSources is { } sources ? [.. sources] : ContributingSources,
        RtpTimestamp = other.RtpTimestamp ?? RtpTimestamp,
        ReceiveTime = other.ReceiveTime ?? ReceiveTime,
        CaptureTime = other.CaptureTime ?? CaptureTime,
        SenderCaptureTimeOffset = other.SenderCaptureTimeOffset ?? SenderCaptureTimeOffset,
        MimeType = other.MimeType ?? MimeType,
        FrameId = other.FrameId ?? FrameId,
        Dependencies = other.Dependencies is { } dependencies ? [.. dependencies] : Dependencies,
        Width = other.Width ?? Width,
        Height = other.Height ?? Height,
        SpatialIndex = other.SpatialIndex ?? SpatialIndex,
        TemporalIndex = other.TemporalIndex ?? TemporalIndex,
        Timestamp = other.Timestamp ?? Timestamp,
    };
}

/// <summary>The metadata of an <see cref="RtcEncodedAudioFrame"/> (https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedaudioframemetadata).</summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedaudioframemetadata"/>
[IdlInterface("RTCEncodedAudioFrameMetadata", "https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedaudioframemetadata")]
public sealed class RtcEncodedAudioFrameMetadata : RtcEncodedFrameMetadata
{
    /// <summary>Gets the sequence number of the RTP packet of a received frame.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframemetadata-sequencenumber"/>
    [IdlMember("sequenceNumber", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframemetadata-sequencenumber")]
    public short? SequenceNumber { get; init; }

    /// <summary>Gets the audio level of the frame, from 0 to 1.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframemetadata-audiolevel"/>
    [IdlMember("audioLevel", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframemetadata-audiolevel")]
    public double? AudioLevel { get; init; }

    /// <summary>The metadata with the members of <paramref name="other"/> that are present.</summary>
    internal RtcEncodedAudioFrameMetadata With(RtcEncodedAudioFrameMetadata? other) => other is null ? this : new()
    {
        SynchronizationSource = other.SynchronizationSource ?? SynchronizationSource,
        PayloadType = other.PayloadType ?? PayloadType,
        ContributingSources = other.ContributingSources is { } sources ? [.. sources] : ContributingSources,
        RtpTimestamp = other.RtpTimestamp ?? RtpTimestamp,
        ReceiveTime = other.ReceiveTime ?? ReceiveTime,
        CaptureTime = other.CaptureTime ?? CaptureTime,
        SenderCaptureTimeOffset = other.SenderCaptureTimeOffset ?? SenderCaptureTimeOffset,
        MimeType = other.MimeType ?? MimeType,
        SequenceNumber = other.SequenceNumber ?? SequenceNumber,
        AudioLevel = other.AudioLevel ?? AudioLevel,
    };
}

/// <summary>The options of the constructor of <see cref="RtcEncodedVideoFrame"/> (https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedvideoframeoptions).</summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedvideoframeoptions"/>
[IdlInterface("RTCEncodedVideoFrameOptions", "https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedvideoframeoptions")]
public sealed class RtcEncodedVideoFrameOptions
{
    /// <summary>Gets the members that replace the ones of the metadata of the original frame.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframeoptions-metadata"/>
    [IdlMember("metadata", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframeoptions-metadata")]
    public RtcEncodedVideoFrameMetadata? Metadata { get; init; }
}

/// <summary>The options of the constructor of <see cref="RtcEncodedAudioFrame"/> (https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedaudioframeoptions).</summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedaudioframeoptions"/>
[IdlInterface("RTCEncodedAudioFrameOptions", "https://w3c.github.io/webrtc-encoded-transform/#dictdef-rtcencodedaudioframeoptions")]
public sealed class RtcEncodedAudioFrameOptions
{
    /// <summary>Gets the members that replace the ones of the metadata of the original frame.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframeoptions-metadata"/>
    [IdlMember("metadata", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframeoptions-metadata")]
    public RtcEncodedAudioFrameMetadata? Metadata { get; init; }
}

/// <summary>
/// An encoded video frame of an RTP stream, given to an <see cref="RtcRtpScriptTransformer"/>
/// (https://w3c.github.io/webrtc-encoded-transform/#RTCEncodedVideoFrame-interface).
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#rtcencodedvideoframe"/>
[IdlInterface("RTCEncodedVideoFrame", "https://w3c.github.io/webrtc-encoded-transform/#rtcencodedvideoframe")]
public sealed class RtcEncodedVideoFrame : IAgentClusterSerializable
{
    private readonly RtcEncodedVideoFrameMetadata _metadata;
    private JsBufferSource _data;

    /// <summary>Creates a copy of a frame, with other metadata (https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframe-constructor).</summary>
    /// <param name="originalFrame">The frame to copy.</param>
    /// <param name="options">The metadata that replace the ones of the frame.</param>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframe-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframe-constructor")]
    public RtcEncodedVideoFrame(RtcEncodedVideoFrame originalFrame, RtcEncodedVideoFrameOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(originalFrame);
        Type = originalFrame.Type;
        _data = RtcEncodedFramePacket.CopyData(originalFrame._data);
        _metadata = originalFrame._metadata.With(options?.Metadata);
    }

    internal RtcEncodedVideoFrame(RtcEncodedFramePacket packet, object? owner, long counter)
    {
        Type = packet.Type;
        _data = new JsBufferSource(JsBufferKind.ArrayBuffer, packet.Data);
        _metadata = packet.VideoMetadata!;
        Packet = packet;
        Owner = owner;
        Counter = counter;
    }

    /// <summary>The transformer that can write the frame ([[owner]]), or null for a frame created by the scripts.</summary>
    internal object? Owner { get; }

    /// <summary>The position of the frame in the stream of its owner ([[counter]]).</summary>
    internal long Counter { get; }

    /// <summary>The frame of the pipeline, or null for a frame created by the scripts.</summary>
    internal RtcEncodedFramePacket? Packet { get; }

    /// <summary>Gets the type of the frame.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframe-type"/>
    [IdlMember("type", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframe-type")]
    public EncodedVideoChunkType Type { get; }

    /// <summary>Gets or sets the encoded bytes: an <c>ArrayBuffer</c> of the scripts; a <see cref="byte"/> array can also be set.</summary>
    /// <exception cref="TypeErrorException">The value is not a buffer.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframe-data"/>
    [IdlMember("data", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframe-data")]
    public object Data
    {
        get => _data;
        set => _data = RtcEncodedFramePacket.ToBuffer(value);
    }

    /// <summary>Returns the metadata of the frame.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframe-getmetadata"/>
    [IdlMember("getMetadata", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedvideoframe-getmetadata")]
    public RtcEncodedVideoFrameMetadata GetMetadata() => _metadata;

    /// <summary>Takes the bytes of a written frame: the buffer of the scripts is detached.</summary>
    internal byte[] TakeData() => RtcEncodedFramePacket.TakeData(_data);

    // https://w3c.github.io/webrtc-encoded-transform/#RTCEncodedVideoFrame-serialization: the bytes are copied, and the clone has no owner
    object IStructuredSerializable.CloneForStructuredSerialization() => new RtcEncodedVideoFrame(this);
}

/// <summary>
/// An encoded audio frame of an RTP stream, given to an <see cref="RtcRtpScriptTransformer"/>
/// (https://w3c.github.io/webrtc-encoded-transform/#RTCEncodedAudioFrame-interface).
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#rtcencodedaudioframe"/>
[IdlInterface("RTCEncodedAudioFrame", "https://w3c.github.io/webrtc-encoded-transform/#rtcencodedaudioframe")]
public sealed class RtcEncodedAudioFrame : IAgentClusterSerializable
{
    private readonly RtcEncodedAudioFrameMetadata _metadata;
    private JsBufferSource _data;

    /// <summary>Creates a copy of a frame, with other metadata (https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframe-constructor).</summary>
    /// <param name="originalFrame">The frame to copy.</param>
    /// <param name="options">The metadata that replace the ones of the frame.</param>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframe-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframe-constructor")]
    public RtcEncodedAudioFrame(RtcEncodedAudioFrame originalFrame, RtcEncodedAudioFrameOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(originalFrame);
        _data = RtcEncodedFramePacket.CopyData(originalFrame._data);
        _metadata = originalFrame._metadata.With(options?.Metadata);
    }

    internal RtcEncodedAudioFrame(RtcEncodedFramePacket packet, object? owner, long counter)
    {
        _data = new JsBufferSource(JsBufferKind.ArrayBuffer, packet.Data);
        _metadata = packet.AudioMetadata!;
        Packet = packet;
        Owner = owner;
        Counter = counter;
    }

    /// <summary>The transformer that can write the frame ([[owner]]), or null for a frame created by the scripts.</summary>
    internal object? Owner { get; }

    /// <summary>The position of the frame in the stream of its owner ([[counter]]).</summary>
    internal long Counter { get; }

    /// <summary>The frame of the pipeline, or null for a frame created by the scripts.</summary>
    internal RtcEncodedFramePacket? Packet { get; }

    /// <summary>Gets or sets the encoded bytes: an <c>ArrayBuffer</c> of the scripts; a <see cref="byte"/> array can also be set.</summary>
    /// <exception cref="TypeErrorException">The value is not a buffer.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframe-data"/>
    [IdlMember("data", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframe-data")]
    public object Data
    {
        get => _data;
        set => _data = RtcEncodedFramePacket.ToBuffer(value);
    }

    /// <summary>Returns the metadata of the frame.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframe-getmetadata"/>
    [IdlMember("getMetadata", "https://w3c.github.io/webrtc-encoded-transform/#dom-rtcencodedaudioframe-getmetadata")]
    public RtcEncodedAudioFrameMetadata GetMetadata() => _metadata;

    /// <summary>Takes the bytes of a written frame: the buffer of the scripts is detached.</summary>
    internal byte[] TakeData() => RtcEncodedFramePacket.TakeData(_data);

    // https://w3c.github.io/webrtc-encoded-transform/#RTCEncodedAudioFrame-serialization: the bytes are copied, and the clone has no owner
    object IStructuredSerializable.CloneForStructuredSerialization() => new RtcEncodedAudioFrame(this);
}

/// <summary>An encoded frame that goes through the pipeline (it is immutable: it is given to the threads of the workers).</summary>
internal sealed record RtcEncodedFramePacket(IRtcFrameTransformClient Client, byte[] Data, EncodedVideoChunkType Type, long Timestamp, ulong? Duration, RtcEncodedVideoFrameMetadata? VideoMetadata, RtcEncodedAudioFrameMetadata? AudioMetadata, (uint SampleRate, uint Channels) AudioFormat)
{
    public uint RtpTimestamp => (VideoMetadata?.RtpTimestamp ?? AudioMetadata?.RtpTimestamp).GetValueOrDefault();

    public static JsBufferSource ToBuffer(object value) => value switch
    {
        JsBufferSource { Kind: JsBufferKind.ArrayBuffer } source => source,
        byte[] bytes => new JsBufferSource(JsBufferKind.ArrayBuffer, bytes),
        _ => throw new TypeErrorException("The data must be an ArrayBuffer"),
    };

    /// <summary>Returns a buffer with a copy of the bytes: the one of a written frame is detached, so the frame cannot be copied.</summary>
    public static JsBufferSource CopyData(JsBufferSource source) => source.IsDetached
        ? throw new DomException("The data of the frame is detached", "DataCloneError")
        : new JsBufferSource(JsBufferKind.ArrayBuffer, source.CurrentBytes.ToArray());

    public static byte[] TakeData(JsBufferSource source)
    {
        var bytes = source.CurrentBytes.ToArray();
        _ = source.TryDetach();
        return bytes;
    }
}
