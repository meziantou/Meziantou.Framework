using Meziantou.Framework.WebPlatform.Media.Containers;
using Meziantou.Framework.WebPlatform.Media.Containers.Demuxing;

namespace Meziantou.Framework.WebPlatform.Media.Decoding;

/// <summary>
/// The player of <see cref="DecodingMediaBackend"/>: the metadata and the clock of <see cref="MetadataMediaPlayer"/>, and the
/// video frames and the audio decoded by the codecs of the backend from the packets of the demuxed resource.
/// </summary>
internal sealed class DecodingMediaPlayer : MetadataMediaPlayer
{
    private readonly MediaDemuxer _demuxer;
    private readonly VideoTrackDecoder? _video;
    private readonly AudioTrackDecoder? _audio;
    private MediaPlayerError _error;
    private string _errorMessage = "";

    public DecodingMediaPlayer(TimeProvider timeProvider, MediaContainerInfo info, bool isComplete, MediaDemuxer demuxer, VideoTrackDecoder? video, AudioTrackDecoder? audio)
        : base(timeProvider, info, isComplete)
    {
        _demuxer = demuxer;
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

    public override void OnDataReceived(ReadOnlyMemory<byte> content, bool isComplete)
    {
        base.OnDataReceived(content, isComplete);
        _demuxer.Update(content, isComplete);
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
