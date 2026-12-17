using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.WebAudio.Rendering;

namespace Meziantou.Framework.WebPlatform.WebAudio;

/// <summary>The options of a <see cref="MediaStreamAudioSourceNode"/> (https://webaudio.github.io/web-audio-api/#MediaStreamAudioSourceOptions).</summary>
/// <seealso href="https://webaudio.github.io/web-audio-api/#MediaStreamAudioSourceOptions"/>
[IdlInterface("MediaStreamAudioSourceOptions", "https://webaudio.github.io/web-audio-api/#MediaStreamAudioSourceOptions")]
public sealed class MediaStreamAudioSourceOptions
{
    /// <summary>Gets the stream whose audio is played.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiosourceoptions-mediastream"/>
    [IdlMember("mediaStream", "https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiosourceoptions-mediastream")]
    public required MediaStream MediaStream { get; init; }
}

/// <summary>The options of a <see cref="MediaStreamTrackAudioSourceNode"/> (https://webaudio.github.io/web-audio-api/#MediaStreamTrackAudioSourceOptions).</summary>
/// <seealso href="https://webaudio.github.io/web-audio-api/#MediaStreamTrackAudioSourceOptions"/>
[IdlInterface("MediaStreamTrackAudioSourceOptions", "https://webaudio.github.io/web-audio-api/#MediaStreamTrackAudioSourceOptions")]
public sealed class MediaStreamTrackAudioSourceOptions
{
    /// <summary>Gets the audio track that is played.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediastreamtrackaudiosourceoptions-mediastreamtrack"/>
    [IdlMember("mediaStreamTrack", "https://webaudio.github.io/web-audio-api/#dom-mediastreamtrackaudiosourceoptions-mediastreamtrack")]
    public required MediaStreamTrack MediaStreamTrack { get; init; }
}

/// <summary>The options of a <see cref="MediaElementAudioSourceNode"/> (https://webaudio.github.io/web-audio-api/#MediaElementAudioSourceOptions).</summary>
/// <seealso href="https://webaudio.github.io/web-audio-api/#MediaElementAudioSourceOptions"/>
[IdlInterface("MediaElementAudioSourceOptions", "https://webaudio.github.io/web-audio-api/#MediaElementAudioSourceOptions")]
public sealed class MediaElementAudioSourceOptions
{
    /// <summary>Gets the media element whose audio is played.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediaelementaudiosourceoptions-mediaelement"/>
    [IdlMember("mediaElement", "https://webaudio.github.io/web-audio-api/#dom-mediaelementaudiosourceoptions-mediaelement")]
    public required HtmlMediaElement MediaElement { get; init; }
}

/// <summary>
/// A source whose output is the audio of a track of a <see cref="Dom.MediaStream"/> (https://webaudio.github.io/web-audio-api/#MediaStreamAudioSourceNode):
/// the audio track whose identifier is the first in code unit order when the node is created. The track is played even
/// when it is removed from the stream; a track that is ended, disabled or muted outputs silence.
/// </summary>
/// <seealso href="https://webaudio.github.io/web-audio-api/#MediaStreamAudioSourceNode"/>
[IdlInterface("MediaStreamAudioSourceNode", "https://webaudio.github.io/web-audio-api/#MediaStreamAudioSourceNode")]
public sealed class MediaStreamAudioSourceNode : AudioNode
{
    private readonly MediaStreamTrackAudioReader _reader;

    /// <summary>Creates a source of the audio of a stream.</summary>
    /// <param name="context">The context.</param>
    /// <param name="options">The options, with the stream.</param>
    /// <exception cref="DomException">An <c>InvalidStateError</c>: the stream has no audio track.</exception>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiosourcenode-mediastreamaudiosourcenode"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiosourcenode-mediastreamaudiosourcenode")]
    public MediaStreamAudioSourceNode(AudioContext context, MediaStreamAudioSourceOptions options)
        : base(context, numberOfInputs: 0, numberOfOutputs: 1, channelCount: 2, ChannelCountMode.Max, ChannelInterpretation.Speakers)
    {
        var tracks = options.MediaStream.GetAudioTracks();
        if (tracks.Count == 0)
            throw DomException.InvalidState("The stream has no audio track");

        var track = tracks.OrderBy(t => t.Id, StringComparer.Ordinal).First();
        MediaStream = options.MediaStream;
        _reader = new MediaStreamTrackAudioReader(track, context);
    }

    /// <summary>Gets the stream given to the constructor.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiosourcenode-mediastream"/>
    [IdlMember("mediaStream", "https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiosourcenode-mediastream")]
    public MediaStream MediaStream { get; }

    // A source whose track ended outputs nothing (https://webaudio.github.io/web-audio-api/#MediaStreamAudioSourceNode)
    private protected override bool IsSourceActive(long startFrame, int length) => _reader.IsLive;

    private protected override void Process(long startFrame, int length) => _reader.Read(GetOutputBus(0), length);
}

/// <summary>A source whose output is the audio of a <see cref="MediaStreamTrack"/> (https://webaudio.github.io/web-audio-api/#MediaStreamTrackAudioSourceNode).</summary>
/// <seealso href="https://webaudio.github.io/web-audio-api/#MediaStreamTrackAudioSourceNode"/>
[IdlInterface("MediaStreamTrackAudioSourceNode", "https://webaudio.github.io/web-audio-api/#MediaStreamTrackAudioSourceNode")]
public sealed class MediaStreamTrackAudioSourceNode : AudioNode
{
    private readonly MediaStreamTrackAudioReader _reader;

    /// <summary>Creates a source of the audio of a track.</summary>
    /// <param name="context">The context.</param>
    /// <param name="options">The options, with the track.</param>
    /// <exception cref="DomException">An <c>InvalidStateError</c>: the track is not an audio track.</exception>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediastreamtrackaudiosourcenode-mediastreamtrackaudiosourcenode"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-audio-api/#dom-mediastreamtrackaudiosourcenode-mediastreamtrackaudiosourcenode")]
    public MediaStreamTrackAudioSourceNode(AudioContext context, MediaStreamTrackAudioSourceOptions options)
        : base(context, numberOfInputs: 0, numberOfOutputs: 1, channelCount: 2, ChannelCountMode.Max, ChannelInterpretation.Speakers)
    {
        var track = options.MediaStreamTrack;
        if (track.Source.Kind != MediaTrackKinds.Audio)
            throw DomException.InvalidState("The track is not an audio track");

        _reader = new MediaStreamTrackAudioReader(track, context);
    }

    // A source whose track ended outputs nothing (https://webaudio.github.io/web-audio-api/#MediaStreamAudioSourceNode)
    private protected override bool IsSourceActive(long startFrame, int length) => _reader.IsLive;

    private protected override void Process(long startFrame, int length) => _reader.Read(GetOutputBus(0), length);
}

/// <summary>
/// A source whose output is the audio of a media element (https://webaudio.github.io/web-audio-api/#MediaElementAudioSourceNode):
/// the audio of the element is no longer played by the element itself. The output is the decoded audio of the media resource
/// (<see cref="Media.MediaPlayer.ReadAudio"/>), or the audio of the media stream it plays, while the element plays, at its
/// effective media volume (<c>volume</c>, <c>muted</c>). It is silence when the media backend does not decode the audio
/// (<see cref="Media.MetadataMediaBackend"/>), and when the resource is not CORS-same-origin.
/// </summary>
/// <seealso href="https://webaudio.github.io/web-audio-api/#MediaElementAudioSourceNode"/>
[IdlInterface("MediaElementAudioSourceNode", "https://webaudio.github.io/web-audio-api/#MediaElementAudioSourceNode")]
public sealed class MediaElementAudioSourceNode : AudioNode
{
    private readonly AudioSampleReader _reader;

    /// <summary>Creates a source of the audio of a media element.</summary>
    /// <param name="context">The context.</param>
    /// <param name="options">The options, with the media element.</param>
    /// <exception cref="DomException">An <c>InvalidStateError</c>: the element is already the source of a node.</exception>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediaelementaudiosourcenode-mediaelementaudiosourcenode"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-audio-api/#dom-mediaelementaudiosourcenode-mediaelementaudiosourcenode")]
    public MediaElementAudioSourceNode(AudioContext context, MediaElementAudioSourceOptions options)
        : base(context, numberOfInputs: 0, numberOfOutputs: 1, channelCount: 2, ChannelCountMode.Max, ChannelInterpretation.Speakers)
    {
        if (options.MediaElement.AudioSourceNode is not null)
            throw DomException.InvalidState("The media element is already the source of a MediaElementAudioSourceNode");

        options.MediaElement.AudioSourceNode = this;
        MediaElement = options.MediaElement;
        _reader = new AudioSampleReader(context);

        // The audio output of the element follows the playback of its resource from now on
        _ = MediaElement.GetAudioOutput();
    }

    /// <summary>Gets the media element given to the constructor.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediaelementaudiosourcenode-mediaelement"/>
    [IdlMember("mediaElement", "https://webaudio.github.io/web-audio-api/#dom-mediaelementaudiosourcenode-mediaelement")]
    public HtmlMediaElement MediaElement { get; }

    private protected override bool IsSourceActive(long startFrame, int length) => true;

    private protected override void Process(long startFrame, int length)
    {
        // A resource that is not CORS-same-origin outputs silence (https://webaudio.github.io/web-audio-api/#MediaElementAudioSourceNode-security)
        var element = MediaElement;
        if (!element.IsMediaDataCorsSameOrigin || element.GetAudioOutput() is not { } output)
        {
            GetOutputBus(0).Zero(1);
            return;
        }

        _reader.Read(output, GetOutputBus(0), length, (float)element.EffectiveMediaVolume);
    }
}

/// <summary>
/// A destination whose input is the audio of a <see cref="Dom.MediaStream"/> (https://webaudio.github.io/web-audio-api/#MediaStreamAudioDestinationNode):
/// the stream has one audio track, which the other sinks (a media element, another context, <c>MediaStreamTrackProcessor</c>...) can play.
/// </summary>
/// <seealso href="https://webaudio.github.io/web-audio-api/#MediaStreamAudioDestinationNode"/>
[IdlInterface("MediaStreamAudioDestinationNode", "https://webaudio.github.io/web-audio-api/#MediaStreamAudioDestinationNode")]
public sealed class MediaStreamAudioDestinationNode : AudioNode
{
    private readonly WebAudioTrackSource _source;

    /// <summary>Creates a destination and its stream.</summary>
    /// <param name="context">The context.</param>
    /// <param name="options">The options of the node.</param>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiodestinationnode-mediastreamaudiodestinationnode"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiodestinationnode-mediastreamaudiodestinationnode")]
    public MediaStreamAudioDestinationNode(AudioContext context, AudioNodeOptions? options = null)
        : base(context, numberOfInputs: 1, numberOfOutputs: 0, channelCount: 2, ChannelCountMode.Explicit, ChannelInterpretation.Speakers)
    {
        _source = new WebAudioTrackSource((int)context.SampleRate, (int)ChannelCount);
        ApplyOptions(options);
        var global = context.Window ?? GlobalScope.Current ?? throw DomException.InvalidState("The context has no window");
        Stream = new MediaStream(global, [new MediaStreamTrack(global, _source)]);
    }

    /// <summary>Gets the stream, with one audio track whose audio is the input of the node.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiodestinationnode-stream"/>
    [IdlMember("stream", "https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiodestinationnode-stream")]
    public MediaStream Stream { get; }

    private protected override bool IsSourceActive(long startFrame, int length) => true;

    private protected override void OnChannelPropertiesChanged() => _source.SetChannelCount((int)ChannelCount);

    private protected override void Process(long startFrame, int length) => _source.Write(GetInputBus(0), length);
}

/// <summary>The audio of a track or of a media element, read by the nodes of a context (see <see cref="AudioSampleReader"/>).</summary>
internal interface IAudioSampleSource
{
    /// <summary>Gets the sample rate of the audio, in Hz.</summary>
    int AudioSampleRate { get; }

    /// <summary>Gets the number of channels of the audio.</summary>
    int AudioChannelCount { get; }

    /// <summary>Gets the position of the audio now, in sample frames since the start of the source.</summary>
    long AudioPosition { get; }

    /// <summary>Reads the interleaved samples of the frames from a position.</summary>
    void ReadAudio(long position, Span<float> destination);
}

/// <summary>Reads the audio of a track for the render quanta of a context.</summary>
internal sealed class MediaStreamTrackAudioReader(MediaStreamTrack track, AudioContext context) : IAudioSampleSource
{
    private readonly AudioSampleReader _reader = new(context);

    /// <summary>Whether the track is live: a source of an ended track is not actively processing.</summary>
    public bool IsLive => track.ReadyState == MediaStreamTrackState.Live;

    int IAudioSampleSource.AudioSampleRate => track.Source.AudioSampleRate;

    int IAudioSampleSource.AudioChannelCount => track.AudioChannelCount;

    long IAudioSampleSource.AudioPosition => track.Source.AudioPosition;

    void IAudioSampleSource.ReadAudio(long position, Span<float> destination) => track.ReadAudio(position, destination);

    public void Read(AudioBus output, int length) => _reader.Read(this, output, length, gain: 1);
}

/// <summary>
/// Reads the audio of a source for the render quanta of a context: the frames that follow the ones of the previous quantum,
/// resampled (linear interpolation) when the sample rate of the source is not the one of the context.
/// </summary>
internal sealed class AudioSampleReader(AudioContext context)
{
    private IAudioSampleSource? _source;
    private int _sourceSampleRate;
    private double _position;
    private int _renderingRun;
    private float[] _buffer = [];

    public void Read(IAudioSampleSource source, AudioBus output, int length, float gain)
    {
        // The sample rate is limited as the one of an AudioBuffer: the frames of a quantum fit in the buffer
        var sampleRate = Math.Clamp(source.AudioSampleRate, 0, (int)AudioBuffer.MaxSampleRate);
        var channels = Math.Clamp(source.AudioChannelCount, 1, 32);
        var step = sampleRate / (double)context.SampleRate;
        if (_renderingRun != context.RenderingRun || !ReferenceEquals(source, _source) || sampleRate != _sourceSampleRate)
        {
            // The audio starts with the frames that the source produces now: the ones that it produced while the context was
            // suspended are not buffered. The quantum reads the frames produced before the last quantum of the source, so the
            // audio is the same whether the source produces its frames before or after the quantum (e.g. a destination node of
            // the same context): before the first frames, it reads silence.
            _source = source;
            _sourceSampleRate = sampleRate;
            _renderingRun = context.RenderingRun;
            _position = source.AudioPosition - (long)Math.Ceiling(length * step);
        }

        var first = (long)Math.Floor(_position);
        var frameCount = (int)(Math.Floor(_position + (length * step)) - first) + 2;
        var size = frameCount * channels;
        if (_buffer.Length < size)
        {
            _buffer = new float[size];
        }

        var buffer = _buffer.AsSpan(0, size);
        var silentFrames = (int)Math.Clamp(-first, 0, frameCount);
        buffer[..(silentFrames * channels)].Clear();
        if (silentFrames < frameCount)
        {
            source.ReadAudio(first + silentFrames, buffer[(silentFrames * channels)..]);
        }
        output.SetNumberOfChannels(channels);
        var silent = true;
        for (var channel = 0; channel < channels; channel++)
        {
            var destination = output.GetChannelSpan(channel);
            for (var i = 0; i < length; i++)
            {
                var position = _position + (i * step) - first;
                var index = (int)position;
                var fraction = (float)(position - index);
                var value = buffer[(index * channels) + channel];
                if (fraction != 0)
                {
                    value += (buffer[((index + 1) * channels) + channel] - value) * fraction;
                }

                value *= gain;
                destination[i] = value;
                silent &= value == 0;
            }
        }

        _position += length * step;
        if (silent)
        {
            output.Zero(channels);
        }
        else
        {
            output.MarkNonSilent();
        }
    }
}

/// <summary>The source of the track of a <see cref="MediaStreamAudioDestinationNode"/>: the frames rendered by the node, kept for one second.</summary>
internal sealed class WebAudioTrackSource : MediaStreamTrackSource
{
    private readonly int _capacity;
    private float[] _frames;
    private int _channelCount;
    private long _written;

    public WebAudioTrackSource(int sampleRate, int channelCount)
        : base(MediaTrackKinds.Audio, "")
    {
        AudioSampleRate = sampleRate;
        _channelCount = Math.Clamp(channelCount, 1, 32);
        _capacity = Math.Max(sampleRate, 128);
        _frames = new float[_capacity * _channelCount];
    }

    public override int AudioSampleRate { get; }

    public override int AudioChannelCount => _channelCount;

    public override long AudioPosition => _written;

    public override Dictionary<string, object> GetInitialSettings()
    {
        var settings = new Dictionary<string, object>(StringComparer.Ordinal) { ["sampleRate"] = (double)AudioSampleRate };
        UpdateSettings(settings);
        return settings;
    }

    /// <summary>The number of channels of the track follows the channel count of the node.</summary>
    public override void UpdateSettings(Dictionary<string, object> settings) => settings["channelCount"] = (double)_channelCount;

    /// <summary>
    /// The channel count of the node changed: the track has the same number of channels as the node
    /// (https://webaudio.github.io/web-audio-api/#dom-mediastreamaudiodestinationnode-stream). The frames kept for the
    /// readers are dropped: the next ones have the new number of channels.
    /// </summary>
    public void SetChannelCount(int channelCount)
    {
        channelCount = Math.Clamp(channelCount, 1, 32);
        if (channelCount == _channelCount)
            return;

        _channelCount = channelCount;
        _frames = new float[_capacity * channelCount];
        NotifyTracksChanged();
    }

    public void Write(AudioBus input, int length)
    {
        for (var i = 0; i < length; i++)
        {
            var offset = (int)((_written + i) % _capacity) * _channelCount;
            for (var channel = 0; channel < _channelCount; channel++)
            {
                _frames[offset + channel] = input.IsSilent || channel >= input.NumberOfChannels ? 0 : input.GetChannel(channel)[i];
            }
        }

        _written += length;
    }

    public override void ReadAudio(long position, Span<float> destination)
    {
        var frames = destination.Length / _channelCount;
        for (var i = 0; i < frames; i++)
        {
            var frame = position + i;
            var target = destination.Slice(i * _channelCount, _channelCount);
            if (frame < 0 || frame >= _written || frame < _written - _capacity)
            {
                target.Clear();
                continue;
            }

            _frames.AsSpan((int)(frame % _capacity) * _channelCount, _channelCount).CopyTo(target);
        }
    }
}
