using Meziantou.Framework.WebPlatform.Media.Containers;

namespace Meziantou.Framework.WebPlatform.Media;

/// <summary>
/// A media backend that reads the metadata of the media resources without decoding them: the duration, the dimensions of
/// the video and the audio and video tracks. The media elements load their resources, fire their events
/// (<c>loadedmetadata</c>, <c>canplay</c>, <c>timeupdate</c>, <c>ended</c>...) and play them with the clock of the event
/// loop; <c>canPlayType()</c> and the Media Source Extensions (<c>MediaSource</c>, <c>SourceBuffer</c>) support the
/// containers it reads.
/// </summary>
/// <remarks>
/// <para>
/// The containers are ISO BMFF (MP4, QuickTime, fragmented MP4 with Common Encryption), Matroska and WebM, Ogg, RIFF/WAVE,
/// MPEG audio (MP3), FLAC and ADTS (AAC). The format of a resource is sniffed: its <c>Content-Type</c> is ignored.
/// </para>
/// <para>
/// Nothing is decoded: the video has no frame (a <c>video</c> element paints its poster frame, or nothing, and
/// <c>drawImage()</c> draws nothing) and the audio is silent (<c>MediaElementAudioSourceNode</c> outputs silence).
/// </para>
/// </remarks>
public sealed class MetadataMediaBackend : MediaBackend
{
    // The codecs of each container, as the browsers answer: the type of a container without codecs is "maybe", a type whose
    // codecs are all known is "probably", and a type with an unknown codec is not supported
    private static readonly string[] Mp4AudioCodecs = ["mp4a.", "opus", "flac", "iamf."];
    private static readonly string[] Mp4VideoCodecs = ["avc1.", "avc3.", "vp09.", "av01."];
    private static readonly string[] OggAudioCodecs = ["opus", "vorbis", "flac"];
    private static readonly string[] OggVideoCodecs = ["theora"];
    private static readonly string[] WebMAudioCodecs = ["opus", "vorbis"];
    private static readonly string[] WebMVideoCodecs = ["vp8", "vp8.0", "vp9", "vp9.0", "vp09.", "av01."];

    private MetadataMediaBackend()
    {
    }

    /// <summary>Gets the instance of the backend. It can be shared by several browsing contexts.</summary>
    public static MetadataMediaBackend Instance { get; } = new();

    /// <inheritdoc/>
    public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs)
    {
        ArgumentNullException.ThrowIfNull(mimeType);
        ArgumentNullException.ThrowIfNull(codecs);

        return mimeType switch
        {
            "audio/mp4" or "audio/x-m4a" => GetSupport(codecs, Mp4AudioCodecs, []),
            "video/mp4" or "video/x-m4v" => GetSupport(codecs, Mp4AudioCodecs, Mp4VideoCodecs),
            "audio/ogg" => GetSupport(codecs, OggAudioCodecs, []),
            "video/ogg" or "application/ogg" => GetSupport(codecs, OggAudioCodecs, OggVideoCodecs),
            "audio/webm" => GetSupport(codecs, WebMAudioCodecs, []),
            "video/webm" => GetSupport(codecs, WebMAudioCodecs, WebMVideoCodecs),

            // The codec of a WAVE file is the format tag of RFC 2361 (1 is PCM)
            "audio/wav" or "audio/wave" or "audio/x-wav" or "audio/vnd.wave" => GetSupport(codecs, ["1"], []),

            // The types of a single codec: as in Chromium, only audio/mpeg accepts a codecs parameter (mp3)
            "audio/mpeg" => codecs.Count == 0 ? MediaTypeSupport.Probably : GetSupport(codecs, ["mp3"], []),
            "audio/mp3" or "audio/flac" or "audio/aac" => codecs.Count == 0 ? MediaTypeSupport.Probably : MediaTypeSupport.NotSupported,
            _ => MediaTypeSupport.NotSupported,
        };
    }

    private static MediaTypeSupport GetSupport(IReadOnlyList<string> codecs, string[] audioCodecs, string[] videoCodecs)
    {
        if (codecs.Count == 0)
            return MediaTypeSupport.Maybe;

        foreach (var codec in codecs)
        {
            if (!IsKnown(codec, audioCodecs) && !IsKnown(codec, videoCodecs))
                return MediaTypeSupport.NotSupported;
        }

        return MediaTypeSupport.Probably;

        // A codec is its exact name, or a name with parameters (e.g. "avc1.42E01E") when the known name ends with a dot
        static bool IsKnown(string codec, string[] known)
        {
            foreach (var name in known)
            {
                if (name.EndsWith('.', StringComparison.Ordinal) ? codec.StartsWith(name, StringComparison.OrdinalIgnoreCase) && codec.Length > name.Length : codec.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return name != "mp4a." || IsValidMp4AudioCodec(codec);
            }

            return false;
        }
    }

    /// <summary>
    /// The codec ID of the MPEG-4 audio (RFC 6381): <c>mp4a.</c>, the object type indication in hexadecimal, then the audio
    /// object type for MPEG-4 audio (<c>mp4a.40.2</c>: AAC-LC); the other object types (<c>mp4a.67</c>: MPEG-2 AAC-LC,
    /// <c>mp4a.69</c> and <c>mp4a.6B</c>: MP3) have no audio object type.
    /// </summary>
    private static bool IsValidMp4AudioCodec(string codec)
    {
        var parts = codec.Split('.');
        if (parts.Length < 2 || parts[1].Length != 2 || !parts[1].All(char.IsAsciiHexDigit))
            return false;

        if (parts[1] == "40")
            return parts.Length == 3 && parts[2].Length > 0 && parts[2].All(char.IsAsciiDigit);

        return parts.Length == 2;
    }

    /// <summary>
    /// Creates the parser of the byte stream formats of the Media Source Extensions: ISO BMFF, WebM, MPEG audio and ADTS (which
    /// do not allow the codecs parameter), with the codecs of <see cref="CanPlayType"/>.
    /// </summary>
    /// <inheritdoc/>
    public override MediaSegmentParser? CreateSegmentParser(string mimeType, IReadOnlyList<string> codecs)
    {
        ArgumentNullException.ThrowIfNull(mimeType);
        ArgumentNullException.ThrowIfNull(codecs);

        var container = mimeType switch
        {
            "audio/mp4" or "video/mp4" => "mp4",
            "audio/webm" or "video/webm" => "webm",
            "audio/mpeg" when codecs.Count == 0 => "mpeg",
            "audio/aac" when codecs.Count == 0 => "aac",
            _ => null,
        };

        if (container is null || CanPlayType(mimeType, codecs) == MediaTypeSupport.NotSupported)
            return null;

        // The codecs of the tracks of the initialization segments: the sample entry types of MP4, the codec IDs of WebM
        return MediaContainer.CreateSegmentParser(container, IsSegmentCodecSupported);
    }

    private static bool IsSegmentCodecSupported(string codec)
        => codec is "avc1" or "avc3" or "mp4a" or "vp09" or "av01" or "Opus" or "fLaC" or "iamf" or "V_VP8" or "V_VP9" or "V_AV1" or "A_VORBIS" or "A_OPUS";

    /// <summary>
    /// Tells whether the backend plays a media resource: <see cref="MediaResourceMatch.Supported"/> when the bytes received so
    /// far describe all the tracks of a supported container, <see cref="MediaResourceMatch.NeedMoreData"/> when an incomplete
    /// resource is too short to identify its container or does not describe all its tracks yet, and
    /// <see cref="MediaResourceMatch.NotSupported"/> otherwise.
    /// </summary>
    /// <inheritdoc/>
    public override MediaResourceMatch Match(MediaResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        return Read(resource, out _);
    }

    /// <inheritdoc/>
    public override MediaPlayer? CreatePlayer(MediaResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        if (ReadMetadata(resource) is not { } info)
            return null;

        return new MetadataMediaPlayer(resource.TimeProvider, info, resource.IsComplete);
    }

    /// <summary>
    /// Reads the metadata of a resource, or returns null when it is not in a supported format or when the received bytes do
    /// not describe all of its tracks yet (the element creates the player again when more bytes are received).
    /// </summary>
    internal static MediaContainerInfo? ReadMetadata(MediaResource resource)
    {
        return Read(resource, out var info) is MediaResourceMatch.Supported ? info : null;
    }

    private static MediaResourceMatch Read(MediaResource resource, out MediaContainerInfo? info)
    {
        // The format is sniffed: the Content-Type of the response is ignored (e.g. the files served as text/plain)
        var content = resource.Content.Span;
        info = MediaContainer.Parse(content);
        if (info is null)
        {
            if (resource.IsComplete)
                return MediaResourceMatch.NotSupported;

            // The container is known, but its headers are not received yet; or too few bytes are received to know it
            return MediaContainer.SniffContainer(content) is not null || content.Length < MediaContainer.SignatureLength
                ? MediaResourceMatch.NeedMoreData
                : MediaResourceMatch.NotSupported;
        }

        // The tracks of the media resource are known once: a player created from the first tracks of the header would miss
        // the other ones
        if (!resource.IsComplete && !info.HasAllTracks)
        {
            info = null;
            return MediaResourceMatch.NeedMoreData;
        }

        return MediaResourceMatch.Supported;
    }
}

/// <summary>
/// The player of <see cref="MetadataMediaBackend"/>: the metadata of the container of the resource, played with the clock
/// of the event loop (the default playback of <see cref="MediaPlayer"/>). It gives no video frame.
/// </summary>
internal class MetadataMediaPlayer : MediaPlayer
{
    private readonly MediaTrackInfo[] _audioTracks;
    private readonly MediaTrackInfo[] _videoTracks;
    private MediaContainerInfo _info;
    private bool _isComplete;

    public MetadataMediaPlayer(TimeProvider timeProvider, MediaContainerInfo info, bool isComplete)
        : base(timeProvider)
    {
        _info = info;
        _isComplete = isComplete;

        // The first track of each type is the main track
        _audioTracks = [.. info.Tracks.Where(track => !track.IsVideo).Select((track, index) => new MediaTrackInfo(track.Id, index == 0 ? "main" : "", track.Label, track.Language))];
        _videoTracks = [.. info.Tracks.Where(track => track.IsVideo).Select((track, index) => new MediaTrackInfo(track.Id, index == 0 ? "main" : "", track.Label, track.Language))];
    }

    // A file whose duration cannot be read is a stream that is not known to be bounded
    public override double Duration => double.IsNaN(_info.Duration) ? double.PositiveInfinity : _info.Duration;

    public override int VideoWidth => GetVideoSize().Width;

    public override int VideoHeight => GetVideoSize().Height;

    public override IReadOnlyList<MediaTrackInfo> AudioTracks => _audioTracks;

    public override IReadOnlyList<MediaTrackInfo> VideoTracks => _videoTracks;

    // Nothing is decoded: the player cannot tell which part of an incomplete resource can be played, so it only has the
    // metadata until the entire resource is received
    public override MediaReadyState ReadyState => _isComplete ? MediaReadyState.HaveEnoughData : MediaReadyState.HaveMetadata;

    public override IReadOnlyList<MediaTimeRange> Buffered => _isComplete ? base.Buffered : [];

    public override bool ProvidesVideoFrames => false;

    public override void OnDataReceived(ReadOnlyMemory<byte> content, bool isComplete)
    {
        if (!isComplete)
            return;

        // The duration read from the first bytes of some containers is the one of the data received so far
        _isComplete = true;
        if (MediaContainer.Parse(content.Span) is { } info)
        {
            _info = info;
        }
    }

    /// <summary>Returns the size of the frames of the video at the current playback position (the size of a video can change), or (0, 0) without video.</summary>
    internal (int Width, int Height) GetVideoSize()
    {
        var sizes = _info.VideoSizes;
        if (sizes.Count == 0)
            return (0, 0);

        var time = CurrentTime;
        var size = sizes[0];
        for (var i = 1; i < sizes.Count && sizes[i].Time <= time; i++)
        {
            size = sizes[i];
        }

        return (size.Width, size.Height);
    }
}
