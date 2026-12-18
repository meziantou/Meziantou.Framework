using Meziantou.Framework.WebPlatform.Media.Containers;
using Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;

namespace Meziantou.Framework.WebPlatform.Media.Decoding;

/// <summary>
/// The player of <see cref="DecodingMediaBackend"/>: the metadata and the clock of <see cref="MetadataMediaPlayer"/>, and the
/// video frames and the audio decoded by the codecs of the backend from the packets of the demuxed resource.
/// </summary>
internal sealed class DecodingMediaPlayer : MetadataMediaPlayer
{
    /// <summary>The time of media data ahead of the current position from which the resource can be played through, in microseconds.</summary>
    private const long EnoughDataAhead = 3_000_000;

    private readonly MediaDemuxer _demuxer;
    private readonly long[] _trackIds;
    private readonly VideoTrackDecoder? _video;
    private readonly AudioTrackDecoder? _audio;
    private MediaPlayerError _error;
    private string _errorMessage = "";
    private bool _isComplete;
    private long _availableEnd = -1;
    private double _seekTarget;

    public DecodingMediaPlayer(TimeProvider timeProvider, MediaContainerInfo info, bool isComplete, MediaDemuxer demuxer, long[] trackIds, VideoTrackDecoder? video, AudioTrackDecoder? audio)
        : base(timeProvider, info, isComplete)
    {
        _demuxer = demuxer;
        _trackIds = trackIds;
        _isComplete = isComplete;
        _video = video;
        _audio = audio;
    }

    public override MediaPlayerError Error => _error;

    public override string ErrorMessage => _errorMessage;

    public override bool ProvidesVideoFrames => _video is not null;

    public override int AudioSampleRate => _audio?.SampleRate ?? 0;

    public override int AudioChannelCount => _audio?.ChannelCount ?? 0;

    public override long TotalVideoFrames => _video?.TotalFrames ?? 0;

    public override long DroppedVideoFrames => _video?.DroppedFrames ?? 0;

    /// <summary>
    /// Gets the readiness of the current position: a resource that is not complete plays from the packets received so far,
    /// and has enough data once it has a few seconds ahead of the position, or its end.
    /// </summary>
    public override MediaReadyState ReadyState
    {
        get
        {
            if (_isComplete)
                return MediaReadyState.HaveEnoughData;

            var end = GetAvailableEnd();
            var position = ToMicroseconds(base.CurrentTime);
            var duration = Duration;
            if (end >= position + EnoughDataAhead || (double.IsFinite(duration) && end >= ToMicroseconds(duration)))
                return MediaReadyState.HaveEnoughData;

            if (end > position)
                return MediaReadyState.HaveFutureData;

            return end >= 0 && end == position ? MediaReadyState.HaveCurrentData : MediaReadyState.HaveMetadata;
        }
    }

    /// <summary>Gets the media received so far: from the start to the end of the packets of the played tracks that are downloaded.</summary>
    public override IReadOnlyList<MediaTimeRange> Buffered
    {
        get
        {
            if (_isComplete)
                return base.Buffered;

            var end = GetAvailableEnd();
            return end > 0 ? [new MediaTimeRange(0, end / 1_000_000.0)] : [];
        }
    }

    /// <summary>Gets the current playback position: playing does not go past the media received so far (a seek can).</summary>
    public override double CurrentTime
    {
        get
        {
            var time = base.CurrentTime;
            if (_isComplete)
                return time;

            return Math.Min(time, Math.Max(GetAvailableEnd() / 1_000_000.0, _seekTarget));
        }
    }

    public override void Seek(double time)
    {
        _seekTarget = time;
        base.Seek(time);
    }

    public override void OnDataReceived(ReadOnlyMemory<byte> content, bool isComplete)
    {
        base.OnDataReceived(content, isComplete);
        _demuxer.Update(content, isComplete);
        _isComplete = isComplete;
        _availableEnd = -1;
    }

    /// <summary>The end of the packets of the played tracks that are downloaded, in microseconds: the earliest of the tracks.</summary>
    private long GetAvailableEnd()
    {
        if (_availableEnd < 0)
        {
            var end = long.MaxValue;
            foreach (var trackId in _trackIds)
            {
                end = Math.Min(end, _demuxer.GetAvailableEnd(trackId));
            }

            _availableEnd = end == long.MaxValue ? 0 : end;
        }

        return _availableEnd;
    }

    public override MediaVideoFrame? GetVideoFrame()
    {
        if (_video is null || _error is not MediaPlayerError.None)
            return null;

        try
        {
            return _video.GetFrame(ToMicroseconds(CurrentTime));
        }
#pragma warning disable CA1031 // A failure of the codec is a decode error of the media element
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Fail(ex);
            return null;
        }
    }

    public override void ReadAudio(long position, Span<float> destination)
    {
        if (_audio is null || _error is not MediaPlayerError.None)
        {
            destination.Clear();
            return;
        }

        try
        {
            _audio.Read(position, destination);
        }
#pragma warning disable CA1031 // A failure of the codec is a decode error of the media element
        catch (Exception ex)
#pragma warning restore CA1031
        {
            destination.Clear();
            Fail(ex);
        }
    }

    private void Fail(Exception exception)
    {
        _error = MediaPlayerError.Decode;
        _errorMessage = "The media cannot be decoded: " + exception.Message;
        NotifyStateChanged();
    }

    internal static long ToMicroseconds(double seconds) => double.IsFinite(seconds) ? (long)Math.Round(seconds * 1_000_000, MidpointRounding.AwayFromZero) : 0;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _video?.Dispose();
            _audio?.Dispose();
        }

        base.Dispose(disposing);
    }
}
