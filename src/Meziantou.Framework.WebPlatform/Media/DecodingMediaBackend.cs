using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;
using Meziantou.Framework.WebPlatform.Media.Decoding;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.Media;

/// <summary>
/// A media backend that plays the media resources with the decoders of a <see cref="MediaCodecBackend"/> (for example the
/// codecs of the operating system): the library demuxes the containers it reads (MP4, WebM and Matroska, Ogg, MP3, ADTS,
/// FLAC and WAVE), the codec backend decodes the packets, and the <c>video</c> elements paint the decoded frames
/// (<c>drawImage()</c>, <c>createImageBitmap()</c>, <c>new VideoFrame(video)</c>) while the decoded audio reaches the
/// <c>MediaElementAudioSourceNode</c> of the elements and the audio tracks of <c>captureStream()</c>.
/// </summary>
/// <remarks>
/// <para>
/// The metadata, the ready states and the clock of the playback are the ones of <see cref="MetadataMediaBackend"/>: the
/// current playback position advances with the clock of the event loop, and the frame at the position is decoded when it is
/// painted. A resource whose tracks the codec backend cannot decode is not played by this backend: combine it with
/// <see cref="MetadataMediaBackend"/> to keep reading the metadata of the other resources.
/// </para>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.WebPlatform.SystemCodecs.Tests/SystemMediaCodecBackendTests.cs" ref:region="SystemMediaCodecBackend_BrowsingContextOptions" ref:dedent="true">
/// // The codecs of the operating system, or null on an operating system without codec library
/// var codecs = SystemMediaCodecBackend.Create();
/// var options = new Dom.BrowsingContextOptions
/// {
///     // WebCodecs, MediaRecorder, MediaCapabilities and decodeAudioData()
///     MediaCodecs = codecs,
///
///     // The media elements: the resources whose codecs the operating system decodes are decoded, the other ones are only read
///     MediaBackend = codecs is null
///         ? MetadataMediaBackend.Instance
///         : MediaBackend.Combine(new DecodingMediaBackend(codecs), MetadataMediaBackend.Instance),
/// };
/// </code>
/// </example>
/// </remarks>
public sealed class DecodingMediaBackend : MediaBackend
{
    private readonly ConditionalWeakTable<MediaResource, MediaDemuxer> _demuxers = [];

    /// <summary>Creates a backend that decodes the media resources with the decoders of a codec backend.</summary>
    /// <param name="codecs">The codec backend, for example the one of <see cref="Dom.BrowsingContextOptions.MediaCodecs"/>.</param>
    public DecodingMediaBackend(MediaCodecBackend codecs)
    {
        ArgumentNullException.ThrowIfNull(codecs);
        Codecs = codecs;
    }

    /// <summary>Gets the codec backend that decodes the packets.</summary>
    public MediaCodecBackend Codecs { get; }

    /// <summary>
    /// Answers as <see cref="MetadataMediaBackend"/> for the containers, and checks that the codec backend decodes each codec
    /// of the <c>codecs</c> parameter.
    /// </summary>
    /// <inheritdoc/>
    public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs)
    {
        var support = MetadataMediaBackend.Instance.CanPlayType(mimeType, codecs);
        if (support is MediaTypeSupport.NotSupported)
            return support;

        foreach (var codec in codecs)
        {
            if (!IsCodecSupported(codec))
                return MediaTypeSupport.NotSupported;
        }

        return support;
    }

    private bool IsCodecSupported(string codec)
    {
        // The codecs parameter of the media types uses a few names that are not WebCodecs codec strings
        var name = codec switch
        {
            "vp8" or "vp8.0" => "vp8",
            "vp9" or "vp9.0" => "vp09.00.10.08",
            "1" => "pcm-s16",
            _ => codec,
        };

        if (!MediaCodecString.TryParse(name, out var parsed))
            return false;

        return parsed.IsAudio
            ? Codecs.IsConfigSupported(new AudioDecoderConfig { Codec = name, SampleRate = 48000, NumberOfChannels = 2 })
            : Codecs.IsConfigSupported(new VideoDecoderConfig { Codec = name });
    }

    /// <summary>
    /// Plays the resources in a container of <see cref="MetadataMediaBackend"/> with at least one track the codec backend
    /// decodes: <see cref="MediaResourceMatch.NeedMoreData"/> while the tracks of an incomplete resource are not known.
    /// </summary>
    /// <inheritdoc/>
    public override MediaResourceMatch Match(MediaResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        var match = MetadataMediaBackend.Instance.Match(resource);
        if (match is not MediaResourceMatch.Supported)
            return match;

        if (GetDemuxer(resource) is not { HasTracks: true } demuxer)
            return resource.IsComplete ? MediaResourceMatch.NotSupported : MediaResourceMatch.NeedMoreData;

        return SelectVideoTrack(demuxer, resource) is not null || SelectAudioTrack(demuxer) is not null ? MediaResourceMatch.Supported : MediaResourceMatch.NotSupported;
    }

    /// <inheritdoc/>
    public override MediaPlayer? CreatePlayer(MediaResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        if (MetadataMediaBackend.ReadMetadata(resource) is not { } info || GetDemuxer(resource) is not { HasTracks: true } demuxer)
            return null;

        VideoTrackDecoder? video = null;
        AudioTrackDecoder? audio = null;
        var trackIds = new List<long>(2);
        try
        {
            if (SelectVideoTrack(demuxer, resource) is { } videoTrack && Codecs.CreateVideoDecoder(CreateVideoConfig(videoTrack)) is { } videoDecoder)
            {
                video = new VideoTrackDecoder(new DemuxerPacketSource(demuxer.CreateTrackReader(videoTrack.Id)), videoDecoder);
                trackIds.Add(videoTrack.Id);
            }

            if (SelectAudioTrack(demuxer) is { } audioTrack && Codecs.CreateAudioDecoder(CreateAudioConfig(audioTrack)) is { } audioDecoder)
            {
                audioDecoder.MaxDecodedSize = resource.MaxDecodedAudioSize;
                var (sampleRate, channelCount) = GetOutputFormat(audioTrack);
                audio = new AudioTrackDecoder(new DemuxerPacketSource(demuxer.CreateTrackReader(audioTrack.Id)), audioDecoder, sampleRate, channelCount);
                trackIds.Add(audioTrack.Id);
            }

            if (video is null && audio is null)
                return null;

            _demuxers.Remove(resource);
            var player = new DecodingMediaPlayer(resource.TimeProvider, info, resource.IsComplete, demuxer, [.. trackIds], video, audio);
            video = null;
            audio = null;
            return player;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A codec rejects the description of its track (e.g. an invalid avcC box): the resource is not supported
            return null;
        }
        finally
        {
            video?.Dispose();
            audio?.Dispose();
        }
    }

    private MediaDemuxer? GetDemuxer(MediaResource resource)
    {
        if (_demuxers.TryGetValue(resource, out var demuxer))
            return demuxer;

        demuxer = MediaDemuxer.Create(resource.Content, resource.IsComplete);
        if (demuxer is not null)
        {
            _demuxers.AddOrUpdate(resource, demuxer);
        }

        return demuxer;
    }

    /// <summary>The first video track the codec backend decodes, for a <c>video</c> element (an <c>audio</c> element does not paint the video).</summary>
    private MediaDemuxedTrack? SelectVideoTrack(MediaDemuxer demuxer, MediaResource resource)
    {
        if (!resource.IsVideoElement)
            return null;

        return demuxer.Tracks.FirstOrDefault(track => track.IsVideo && track.Codec.Length > 0 && Codecs.IsConfigSupported(CreateVideoConfig(track)));
    }

    /// <summary>The first audio track that the codecs decode, at a sample rate that Web Audio supports (3 to 768 kHz): the audio is played at the rate of its track.</summary>
    private MediaDemuxedTrack? SelectAudioTrack(MediaDemuxer demuxer)
        => demuxer.Tracks.FirstOrDefault(track => !track.IsVideo && track.Codec.Length > 0 && GetOutputFormat(track).SampleRate is >= 3000 and <= 768000 && Codecs.IsConfigSupported(CreateAudioConfig(track)));

    internal static VideoDecoderConfig CreateVideoConfig(MediaDemuxedTrack track) => new()
    {
        Codec = track.Codec,
        Description = track.Description,
        CodedWidth = track.CodedWidth > 0 ? (uint)track.CodedWidth : null,
        CodedHeight = track.CodedHeight > 0 ? (uint)track.CodedHeight : null,
    };

    internal static AudioDecoderConfig CreateAudioConfig(MediaDemuxedTrack track)
    {
        var (sampleRate, channelCount) = GetOutputFormat(track);
        return new AudioDecoderConfig
        {
            Codec = track.Codec,
            Description = track.Description,
            SampleRate = (uint)(track.SampleRate > 0 ? track.SampleRate : sampleRate),
            NumberOfChannels = (uint)channelCount,
        };
    }

    /// <summary>The sample rate and the channels of the decoded audio of a track: Opus is always decoded at 48 kHz.</summary>
    internal static (int SampleRate, int ChannelCount) GetOutputFormat(MediaDemuxedTrack track)
    {
        var sampleRate = track.Codec is "opus" || track.SampleRate <= 0 ? 48000 : track.SampleRate;
        var channelCount = track.ChannelCount is > 0 and <= 32 ? track.ChannelCount : 2;
        return (sampleRate, channelCount);
    }
}
