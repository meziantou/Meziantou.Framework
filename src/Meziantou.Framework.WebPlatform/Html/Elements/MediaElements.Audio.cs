using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.WebAudio;

namespace Meziantou.Framework.WebPlatform.Dom;

// The decoded audio of the media resource of a media element, played in sync with its playback for the consumers of the
// audio: a MediaElementAudioSourceNode (https://webaudio.github.io/web-audio-api/#MediaElementAudioSourceNode) and the audio
// tracks of captureStream() (https://w3c.github.io/mediacapture-fromelement/#dom-htmlmediaelement-capturestream)
public partial class HtmlMediaElement
{
    private MediaElementAudioOutput? _audioOutput;

    /// <summary>The effective media volume (https://html.spec.whatwg.org/multipage/media.html#effective-media-volume): 0 when the element is muted.</summary>
    internal double EffectiveMediaVolume => IsMuted ? 0 : _volume;

    /// <summary>Returns the audio output of the current player of the element (created on first use), or null when the element has no player.</summary>
    internal MediaElementAudioOutput? GetAudioOutput()
    {
        if (_player is not { } player)
            return null;

        if (_audioOutput is null || !ReferenceEquals(_audioOutput.Player, player))
        {
            _audioOutput = player is MediaStreamPlayer streamPlayer
                ? new MediaStreamAudioOutput(this, streamPlayer)
                : new MediaResourceAudioOutput(player, NodeDocument.EventLoop?.TimeProvider ?? TimeProvider.System, _isAdvancing);
        }

        return _audioOutput;
    }

    /// <summary>
    /// The audio of a new player is played from its start when the element already has a consumer of its audio (the audio
    /// output records the playback of the player from its first change).
    /// </summary>
    private void CreateAudioOutputForConsumers()
    {
        if (AudioSourceNode is not null || _captureStreams is not null)
        {
            _ = GetAudioOutput();
        }
    }

    /// <summary>The playback of the player started, stopped, or changed its position or its rate: the audio output follows it.</summary>
    private void OnAudioPlaybackChanged()
    {
        if (_audioOutput is { } output && ReferenceEquals(output.Player, _player))
        {
            output.OnPlaybackChanged(_isAdvancing);
        }
    }
}

/// <summary>
/// The audio of the media resource of a media element, as a continuous stream of sample frames: the audio of the player
/// while the element plays, silence otherwise. Its consumers read it on their own clock (the frames since the creation of
/// the output, see <see cref="AudioPosition"/>), as the audio of a <see cref="MediaStreamTrackSource"/>.
/// </summary>
internal abstract class MediaElementAudioOutput(MediaPlayer player) : IAudioSampleSource
{
    /// <summary>The player whose audio is played.</summary>
    public MediaPlayer Player => player;

    public abstract int AudioSampleRate { get; }

    public abstract int AudioChannelCount { get; }

    public abstract long AudioPosition { get; }

    public abstract void ReadAudio(long position, Span<float> destination);

    /// <summary>The element starts or stops advancing, or the position or the rate of the playback changed.</summary>
    /// <param name="advancing">Whether the current playback position advances.</param>
    public virtual void OnPlaybackChanged(bool advancing)
    {
    }
}

/// <summary>
/// The audio output of a media resource (<see cref="MediaPlayer.ReadAudio"/>). The playback of the element is recorded as
/// segments of the media timeline (from the position where the element starts advancing to the position where it stops),
/// with the time of the output at which they start; the frames are produced when they are read, in order: the audio of the
/// segments, one after the other, each one from the time at which it started (silence before, e.g. while the element was
/// paused), then silence while the element does not play. The audio is continuous within a segment, whatever the pace at
/// which the consumers read it.
/// </summary>
internal sealed class MediaResourceAudioOutput : MediaElementAudioOutput
{
    /// <summary>The largest delay between the audio produced and the playback of the element: the audio that is later is skipped.</summary>
    private const double MaxLagSeconds = 0.5;

    /// <summary>The largest difference between the end of a segment and the start of the next one for which the audio is continuous.</summary>
    private const double ContinuityToleranceSeconds = 0.001;

    /// <summary>The number of segments that are kept when no consumer reads the audio.</summary>
    private const int MaxSegments = 16;

    /// <summary>The largest number of frames of the media timeline read at once when the playback rate is not 1.</summary>
    private const int MaxMediaBufferFrames = 8192;

    private readonly TimeProvider _clock;
    private readonly long _startTimestamp;
    private readonly List<Segment> _segments = [];

    // The format of the audio of the player, read when it is first needed (the player may know it once the resource is decoded)
    private int _sampleRate;
    private int _channelCount;

    // The frames produced (at the positions of the output), kept for the consumers that read them again
    private float[] _frames = [];
    private int _capacity;
    private long _firstProduced;
    private long _produced = -1;

    // The frame of the media timeline (at the sample rate of the player) of the next frame of the first segment
    private double _cursor;
    private bool _cursorInitialized;
    private float[] _mediaBuffer = [];

    // Whether the frames of the first segment are being produced (before, the output is silent until the time at which the
    // element started to advance)
    private bool _segmentStarted;

    public MediaResourceAudioOutput(MediaPlayer player, TimeProvider clock, bool advancing)
        : base(player)
    {
        _clock = clock;
        _startTimestamp = clock.GetTimestamp();
        if (advancing)
        {
            OnPlaybackChanged(advancing: true);
        }
    }

    /// <summary>The sample rate of the audio of the player; 48 kHz (and silence) when the player gives no audio.</summary>
    public override int AudioSampleRate
    {
        get
        {
            UpdateFormat();
            return _sampleRate;
        }
    }

    public override int AudioChannelCount
    {
        get
        {
            UpdateFormat();
            return _channelCount;
        }
    }

    public override long AudioPosition => (long)(_clock.GetElapsedTime(_startTimestamp).TotalSeconds * AudioSampleRate);

    private bool HasAudio => Player.AudioSampleRate > 0 && Player.AudioChannelCount > 0;

    /// <summary>Reads the format of the audio of the player: a new format restarts the production of the frames.</summary>
    private void UpdateFormat()
    {
        var hasAudio = HasAudio;
        var sampleRate = hasAudio ? Player.AudioSampleRate : 48000;
        var channelCount = hasAudio ? Math.Min(Player.AudioChannelCount, 32) : 1;
        if (sampleRate == _sampleRate && channelCount == _channelCount)
            return;

        _sampleRate = sampleRate;
        _channelCount = channelCount;
        _capacity = Math.Max(sampleRate, 4096);
        _frames = new float[_capacity * channelCount];
        _produced = -1;
        _cursorInitialized = false;
    }

    public override void OnPlaybackChanged(bool advancing)
    {
        var position = Player.CurrentTime;
        if (_segments.Count > 0 && _segments[^1].IsOpen)
        {
            _segments[^1] = _segments[^1] with { End = position };
        }

        if (advancing)
        {
            _segments.Add(new Segment(position, double.NaN, Player.PlaybackRate, _clock.GetElapsedTime(_startTimestamp).TotalSeconds));
        }

        // The segments that no consumer read are forgotten
        if (_segments.Count > MaxSegments)
        {
            _segments.RemoveRange(0, _segments.Count - MaxSegments);
            _cursorInitialized = false;
            _segmentStarted = false;
        }
    }

    public override void ReadAudio(long position, Span<float> destination)
    {
        UpdateFormat();
        var channels = _channelCount;
        var frameCount = destination.Length / channels;
        var end = position + frameCount;
        if (_produced < 0 || end - _produced > _capacity)
        {
            // The first read, or a read after a long time without consumer: the production starts at the position
            _produced = position;
            _firstProduced = position;
        }

        while (_produced < end)
        {
            var offset = (int)(_produced % _capacity);
            var count = (int)Math.Min(end - _produced, _capacity - offset);
            Produce(_frames.AsSpan(offset * channels, count * channels), _produced);
            _produced += count;
        }

        for (var i = 0; i < frameCount; i++)
        {
            var frame = position + i;
            var target = destination.Slice(i * channels, channels);
            if (frame < _firstProduced || frame < _produced - _capacity || frame >= _produced)
            {
                target.Clear();
            }
            else
            {
                _frames.AsSpan((int)(frame % _capacity) * channels, channels).CopyTo(target);
            }
        }
    }

    /// <summary>Produces the next frames, from a position of the output: the audio of the segments of the playback, in order, then silence.</summary>
    private void Produce(Span<float> destination, long outputPosition)
    {
        if (!HasAudio)
        {
            destination.Clear();
            return;
        }

        var channels = _channelCount;
        var sampleRate = _sampleRate;
        var frameCount = destination.Length / channels;
        var offset = 0;
        SkipLateSegments();
        while (offset < frameCount)
        {
            if (_segments.Count == 0)
            {
                destination[(offset * channels)..].Clear();
                return;
            }

            var segment = _segments[0];
            if (!_segmentStarted)
            {
                // The output is silent until the time at which the element started to advance (e.g. the time during which it
                // was paused between two segments that the consumers read later)
                var startFrame = (long)Math.Round(segment.OutputTime * sampleRate, MidpointRounding.AwayFromZero);
                var current = outputPosition + offset;
                if (startFrame > current)
                {
                    var silence = (int)Math.Min(frameCount - offset, startFrame - current);
                    destination.Slice(offset * channels, silence * channels).Clear();
                    offset += silence;
                    continue;
                }

                _segmentStarted = true;
            }

            if (!_cursorInitialized)
            {
                // (a whole frame: the frames of the player are read as they are)
                _cursor = Math.Round(segment.Start * sampleRate, MidpointRounding.AwayFromZero);
                _cursorInitialized = true;
            }

            var count = frameCount - offset;
            if (segment.Rate <= 0 || double.IsNaN(segment.Rate))
            {
                // The audio is not played backwards
                if (segment.IsOpen)
                {
                    destination[(offset * channels)..].Clear();
                    return;
                }

                NextSegment();
                continue;
            }

            if (segment.IsOpen)
            {
                // The audio that is late on the playback of the element is skipped
                var position = Player.CurrentTime * sampleRate;
                if (position - _cursor > MaxLagSeconds * sampleRate)
                {
                    _cursor = Math.Floor(position);
                }
            }
            else
            {
                var remaining = Math.Ceiling(((segment.End * sampleRate) - _cursor) / segment.Rate);
                if (remaining <= 0)
                {
                    NextSegment();
                    continue;
                }

                count = (int)Math.Min(count, remaining);
            }

            ReadMedia(destination.Slice(offset * channels, count * channels), segment.Rate);
            offset += count;
        }
    }

    private void NextSegment()
    {
        var end = _segments[0].End;
        _segments.RemoveAt(0);
        _segmentStarted = false;

        // The playback continues from the position where it stopped (e.g. the element was paused, or waited for data): the
        // audio continues from the last frame produced
        if (_cursorInitialized && _segments.Count > 0 && Math.Abs(_segments[0].Start - end) <= ContinuityToleranceSeconds)
            return;

        _cursorInitialized = false;
    }

    /// <summary>The segments that are entirely late on the playback of the element (the consumers did not read them in time) are skipped.</summary>
    private void SkipLateSegments()
    {
        if (_segments.Count < 2 || !_segments[^1].IsOpen)
            return;

        var pending = 0d;
        for (var i = 0; i < _segments.Count - 1; i++)
        {
            var segment = _segments[i];
            if (segment.Rate > 0)
            {
                var start = i == 0 && _cursorInitialized ? _cursor / _sampleRate : segment.Start;
                pending += Math.Max(0, segment.End - start) / segment.Rate;
            }
        }

        if (pending > MaxLagSeconds)
        {
            _segments.RemoveRange(0, _segments.Count - 1);
            _cursorInitialized = false;
            _segmentStarted = false;
        }
    }

    /// <summary>Reads the audio of the player from the cursor at a playback rate (linear interpolation between the frames when the rate is not 1).</summary>
    private void ReadMedia(Span<float> destination, double rate)
    {
        var channels = _channelCount;
        var frameCount = destination.Length / channels;
        if (rate == 1 && _cursor == Math.Floor(_cursor))
        {
            Player.ReadAudio((long)_cursor, destination);
            _cursor += frameCount;
            return;
        }

        // The frames are read in chunks whose frames of the media timeline fit in a bounded buffer, whatever the rate
        var chunkFrames = (int)Math.Clamp(Math.Floor((MaxMediaBufferFrames - 2) / rate) + 1, 1, frameCount);
        for (var offset = 0; offset < frameCount; offset += chunkFrames)
        {
            var count = Math.Min(chunkFrames, frameCount - offset);
            ReadMediaChunk(destination.Slice(offset * channels, count * channels), rate);
        }
    }

    /// <summary>Reads frames of the audio of the player from the cursor at a playback rate, at most <see cref="MaxMediaBufferFrames"/> frames of the media timeline.</summary>
    private void ReadMediaChunk(Span<float> destination, double rate)
    {
        var channels = _channelCount;
        var frameCount = destination.Length / channels;
        var first = (long)Math.Floor(_cursor);
        var size = ((long)Math.Floor(_cursor + ((frameCount - 1) * rate)) - first + 2) * channels;
        if (_mediaBuffer.Length < size)
        {
            _mediaBuffer = new float[size];
        }

        var buffer = _mediaBuffer.AsSpan(0, (int)size);
        Player.ReadAudio(first, buffer);
        for (var i = 0; i < frameCount; i++)
        {
            var position = _cursor + (i * rate) - first;
            var index = (int)position;
            var fraction = (float)(position - index);
            for (var channel = 0; channel < channels; channel++)
            {
                var value = buffer[(index * channels) + channel];
                if (fraction != 0)
                {
                    value += (buffer[((index + 1) * channels) + channel] - value) * fraction;
                }

                destination[(i * channels) + channel] = value;
            }
        }

        _cursor += frameCount * rate;
    }

    /// <summary>
    /// A part of the playback: the element advanced from <see cref="Start"/> to <see cref="End"/> (NaN while it advances) at a
    /// rate, from a time of the output (in seconds since its creation).
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Segment(double Start, double End, double Rate, double OutputTime)
    {
        public bool IsOpen => double.IsNaN(End);
    }
}

/// <summary>The audio output of a media stream played by the element: the audio of its first live audio track while the element plays, silence otherwise.</summary>
internal sealed class MediaStreamAudioOutput(HtmlMediaElement element, MediaStreamPlayer player) : MediaElementAudioOutput(player)
{
    private MediaStreamTrack? Track => player.GetAudioTrack();

    public override int AudioSampleRate => Track?.Source.AudioSampleRate ?? 48000;

    public override int AudioChannelCount => Track?.AudioChannelCount ?? 1;

    public override long AudioPosition => Track?.Source.AudioPosition ?? 0;

    public override void ReadAudio(long position, Span<float> destination)
    {
        if (element.IsAdvancingPlayback && Track is { } track)
        {
            track.ReadAudio(position, destination);
        }
        else
        {
            destination.Clear();
        }
    }
}
