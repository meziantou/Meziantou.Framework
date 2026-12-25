namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The host hooks of the Web Speech API (https://webaudio.github.io/web-speech-api/, <see cref="BrowsingContextOptions.Speech"/>).</summary>
public sealed class SpeechOptions
{
    /// <summary>
    /// Gets or sets the voices of the speech synthesizer of the host (<c>speechSynthesis.getVoices()</c>). The default is empty.
    /// </summary>
    public IReadOnlyList<SpeechSynthesisVoice> Voices { get; init; } = [];

    /// <summary>
    /// Gets or sets the callback that speaks an utterance (<c>speechSynthesis.speak()</c>): the task completes when the utterance
    /// is spoken, and its failure fires an <c>error</c> event (<see cref="SpeechSynthesisErrorCode.SynthesisFailed"/>). The token is
    /// canceled when the page cancels the speech or is no longer fully active. The utterances of a page are spoken one at a time.
    /// The callback is invoked on the thread of the event loop, and must not block it. The default is null: the utterances
    /// are silent, and end as soon as they start.
    /// The first argument is the context of the window (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Window"/> is never null.
    /// </summary>
    public Func<CallbackContext, SpeechSynthesisUtterance, CancellationToken, Task>? Speak { get; init; }

    /// <summary>
    /// Gets or sets the callback that recognizes the speech of the user (<c>SpeechRecognition.start()</c>) from the microphone, or
    /// from <see cref="SpeechRecognition.AudioTrack"/>: the task returns the final results. The token is canceled when the page
    /// stops or aborts the recognition, or is no longer fully active (the results of an aborted recognition are ignored). The callback is invoked on the
    /// thread of the event loop, and must not block it. The host must ask the user for the permission to listen. The default
    /// is null: the recognition fails with <see cref="SpeechRecognitionErrorCode.ServiceNotAllowed"/>.
    /// The first argument is the context of the window (see <see cref="CallbackContext"/>): its <see cref="CallbackContext.Window"/> is never null.
    /// </summary>
    public Func<CallbackContext, SpeechRecognition, CancellationToken, Task<IReadOnlyList<SpeechRecognitionResult>>>? Recognize { get; init; }
}

/// <summary>A voice of the speech synthesizer (https://webaudio.github.io/web-speech-api/#speechsynthesisvoice).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechsynthesisvoice"/>
[IdlInterface("SpeechSynthesisVoice", "https://webaudio.github.io/web-speech-api/#speechsynthesisvoice")]
public sealed class SpeechSynthesisVoice
{
    /// <summary>Creates a voice (see <see cref="SpeechOptions.Voices"/>).</summary>
    /// <param name="voiceUri">The location of the synthesis service of the voice.</param>
    /// <param name="name">The name of the voice.</param>
    /// <param name="lang">The BCP 47 tag of the language of the voice.</param>
    /// <param name="localService">Whether the voice is synthesized on the device.</param>
    /// <param name="isDefault">Whether the voice is the default one of its language.</param>
    [NotInIdl("The voices are created by the host")]
    public SpeechSynthesisVoice(string voiceUri, string name, string lang, bool localService = true, bool isDefault = false)
    {
        ArgumentNullException.ThrowIfNull(voiceUri);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(lang);
        VoiceUri = voiceUri;
        Name = name;
        Lang = lang;
        LocalService = localService;
        Default = isDefault;
    }

    /// <summary>Gets the location of the synthesis service of the voice.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-voiceuri"/>
    [IdlMember("voiceURI", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-voiceuri")]
    public string VoiceUri { get; }

    /// <summary>Gets the name of the voice.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-name"/>
    [IdlMember("name", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-name")]
    public string Name { get; }

    /// <summary>Gets the BCP 47 tag of the language of the voice.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-lang"/>
    [IdlMember("lang", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-lang")]
    public string Lang { get; }

    /// <summary>Gets whether the voice is synthesized on the device.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-localservice"/>
    [IdlMember("localService", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-localservice")]
    public bool LocalService { get; }

    /// <summary>Gets whether the voice is the default one of its language.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-default"/>
    [IdlMember("default", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisvoice-default")]
    public bool Default { get; }
}

/// <summary>A text to speak (https://webaudio.github.io/web-speech-api/#speechsynthesisutterance, see <see cref="SpeechSynthesis.Speak"/>).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechsynthesisutterance"/>
[IdlInterface("SpeechSynthesisUtterance", "https://webaudio.github.io/web-speech-api/#speechsynthesisutterance")]
public sealed class SpeechSynthesisUtterance : EventTarget
{
    private readonly GlobalScope? _global = GlobalScope.Current;

    /// <summary>Creates an utterance.</summary>
    /// <param name="text">The text to speak.</param>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-speechsynthesisutterance"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-speechsynthesisutterance")]
    public SpeechSynthesisUtterance(string? text = null) => Text = text ?? "";

    internal override GlobalScope? RelevantGlobal => _global;

    /// <summary>Gets or sets the text to speak.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-text"/>
    [IdlMember("text", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-text")]
    public string Text { get; set; }

    /// <summary>Gets or sets the BCP 47 tag of the language of the text; the empty string is the language of the document.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-lang"/>
    [IdlMember("lang", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-lang")]
    public string Lang { get; set; } = "";

    /// <summary>Gets or sets the voice; null is the default one.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-voice"/>
    [IdlMember("voice", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-voice")]
    public SpeechSynthesisVoice? Voice { get; set; }

    /// <summary>Gets or sets the volume, from 0 to 1 (as in the browsers, the value is clamped).</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-volume"/>
    [IdlMember("volume", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-volume")]
    public double Volume
    {
        get;
        set => field = Math.Clamp(value, 0, 1);
    } = 1;

    /// <summary>Gets or sets the rate, from 0.1 to 10 (as in the browsers, the value is clamped).</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-rate"/>
    [IdlMember("rate", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-rate")]
    public double Rate
    {
        get;
        set => field = Math.Clamp(value, 0.1f, 10);
    } = 1;

    /// <summary>Gets or sets the pitch, from 0 to 2 (as in the browsers, the value is clamped).</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-pitch"/>
    [IdlMember("pitch", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-pitch")]
    public double Pitch
    {
        get;
        set => field = Math.Clamp(value, 0, 2);
    } = 1;

    /// <summary>Gets or sets the event handler of the <c>start</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onstart"/>
    [IdlMember("onstart", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onstart")]
    public Action<Event>? OnStart
    {
        get => GetEventHandler("start");
        set => SetEventHandler("start", value);
    }

    /// <summary>Gets or sets the event handler of the <c>end</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onend"/>
    [IdlMember("onend", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onend")]
    public Action<Event>? OnEnd
    {
        get => GetEventHandler("end");
        set => SetEventHandler("end", value);
    }

    /// <summary>Gets or sets the event handler of the <c>error</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onerror"/>
    [IdlMember("onerror", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onerror")]
    public Action<Event>? OnError
    {
        get => GetEventHandler("error");
        set => SetEventHandler("error", value);
    }

    /// <summary>Gets or sets the event handler of the <c>pause</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onpause"/>
    [IdlMember("onpause", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onpause")]
    public Action<Event>? OnPause
    {
        get => GetEventHandler("pause");
        set => SetEventHandler("pause", value);
    }

    /// <summary>Gets or sets the event handler of the <c>resume</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onresume"/>
    [IdlMember("onresume", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onresume")]
    public Action<Event>? OnResume
    {
        get => GetEventHandler("resume");
        set => SetEventHandler("resume", value);
    }

    /// <summary>Gets or sets the event handler of the <c>mark</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onmark"/>
    [IdlMember("onmark", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onmark")]
    public Action<Event>? OnMark
    {
        get => GetEventHandler("mark");
        set => SetEventHandler("mark", value);
    }

    /// <summary>Gets or sets the event handler of the <c>boundary</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onboundary"/>
    [IdlMember("onboundary", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisutterance-onboundary")]
    public Action<Event>? OnBoundary
    {
        get => GetEventHandler("boundary");
        set => SetEventHandler("boundary", value);
    }
}

/// <summary>The initialization dictionary of <see cref="SpeechSynthesisEvent"/> (https://webaudio.github.io/web-speech-api/#dictdef-speechsynthesiseventinit).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#dictdef-speechsynthesiseventinit"/>
[IdlInterface("SpeechSynthesisEventInit", "https://webaudio.github.io/web-speech-api/#dictdef-speechsynthesiseventinit")]
public class SpeechSynthesisEventInit : EventInit
{
    /// <summary>Gets the utterance of the event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-utterance"/>
    [IdlMember("utterance", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-utterance")]
    public required SpeechSynthesisUtterance Utterance { get; init; }

    /// <summary>Gets the index of the character of the text that is spoken.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-charindex"/>
    [IdlMember("charIndex", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-charindex")]
    public uint CharIndex { get; init; }

    /// <summary>Gets the number of characters of the word or sentence that is spoken.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-charlength"/>
    [IdlMember("charLength", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-charlength")]
    public uint CharLength { get; init; }

    /// <summary>Gets the time since the start of the utterance, in seconds.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-elapsedtime"/>
    [IdlMember("elapsedTime", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-elapsedtime")]
    public double ElapsedTime { get; init; }

    /// <summary>Gets the name of the mark or of the boundary.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-name"/>
    [IdlMember("name", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiseventinit-name")]
    public string Name { get; init; } = "";
}

/// <summary>An event of an utterance (https://webaudio.github.io/web-speech-api/#speechsynthesisevent).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechsynthesisevent"/>
[IdlInterface("SpeechSynthesisEvent", "https://webaudio.github.io/web-speech-api/#speechsynthesisevent")]
public class SpeechSynthesisEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-speechsynthesisevent"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-speechsynthesisevent")]
    public SpeechSynthesisEvent(string type, SpeechSynthesisEventInit eventInitDict)
        : base(type, eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(eventInitDict);
        Utterance = eventInitDict.Utterance;
        CharIndex = eventInitDict.CharIndex;
        CharLength = eventInitDict.CharLength;
        ElapsedTime = eventInitDict.ElapsedTime;
        Name = eventInitDict.Name;
    }

    /// <summary>Gets the utterance of the event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-utterance"/>
    [IdlMember("utterance", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-utterance")]
    public SpeechSynthesisUtterance Utterance { get; }

    /// <summary>Gets the index of the character of the text that is spoken.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-charindex"/>
    [IdlMember("charIndex", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-charindex")]
    public uint CharIndex { get; }

    /// <summary>Gets the number of characters of the word or sentence that is spoken.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-charlength"/>
    [IdlMember("charLength", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-charlength")]
    public uint CharLength { get; }

    /// <summary>Gets the time since the start of the utterance, in seconds.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-elapsedtime"/>
    [IdlMember("elapsedTime", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-elapsedtime")]
    public double ElapsedTime { get; }

    /// <summary>Gets the name of the mark or of the boundary.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-name"/>
    [IdlMember("name", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesisevent-name")]
    public string Name { get; }
}

/// <summary>The error of an utterance (https://webaudio.github.io/web-speech-api/#enumdef-speechsynthesiserrorcode).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#enumdef-speechsynthesiserrorcode"/>
[IdlInterface("SpeechSynthesisErrorCode", "https://webaudio.github.io/web-speech-api/#enumdef-speechsynthesiserrorcode")]
public enum SpeechSynthesisErrorCode
{
    /// <summary>The utterance was removed from the queue before it started.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-canceled"/>
    [IdlMember("canceled", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-canceled")]
    Canceled,

    /// <summary>The utterance was interrupted after it started.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-interrupted"/>
    [IdlMember("interrupted", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-interrupted")]
    Interrupted,

    /// <summary>The audio output device is busy.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-audio-busy"/>
    [IdlMember("audio-busy", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-audio-busy")]
    AudioBusy,

    /// <summary>There is no audio output device.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-audio-hardware"/>
    [IdlMember("audio-hardware", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-audio-hardware")]
    AudioHardware,

    /// <summary>The network communication failed.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-network"/>
    [IdlMember("network", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-network")]
    Network,

    /// <summary>There is no synthesis engine.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-synthesis-unavailable"/>
    [IdlMember("synthesis-unavailable", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-synthesis-unavailable")]
    SynthesisUnavailable,

    /// <summary>The synthesis engine failed.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-synthesis-failed"/>
    [IdlMember("synthesis-failed", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-synthesis-failed")]
    SynthesisFailed,

    /// <summary>There is no voice for the language.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-language-unavailable"/>
    [IdlMember("language-unavailable", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-language-unavailable")]
    LanguageUnavailable,

    /// <summary>The voice is not available.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-voice-unavailable"/>
    [IdlMember("voice-unavailable", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-voice-unavailable")]
    VoiceUnavailable,

    /// <summary>The text is too long.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-text-too-long"/>
    [IdlMember("text-too-long", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-text-too-long")]
    TextTooLong,

    /// <summary>The rate, the pitch or the volume is not supported.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-invalid-argument"/>
    [IdlMember("invalid-argument", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-invalid-argument")]
    InvalidArgument,

    /// <summary>The synthesis is not allowed.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-not-allowed"/>
    [IdlMember("not-allowed", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorcode-not-allowed")]
    NotAllowed,
}

/// <summary>The initialization dictionary of <see cref="SpeechSynthesisErrorEvent"/> (https://webaudio.github.io/web-speech-api/#dictdef-speechsynthesiserroreventinit).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#dictdef-speechsynthesiserroreventinit"/>
[IdlInterface("SpeechSynthesisErrorEventInit", "https://webaudio.github.io/web-speech-api/#dictdef-speechsynthesiserroreventinit")]
public sealed class SpeechSynthesisErrorEventInit : SpeechSynthesisEventInit
{
    /// <summary>Gets the error.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserroreventinit-error"/>
    [IdlMember("error", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserroreventinit-error")]
    public required SpeechSynthesisErrorCode Error { get; init; }
}

/// <summary>The <c>error</c> event of an utterance (https://webaudio.github.io/web-speech-api/#speechsynthesiserrorevent).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechsynthesiserrorevent"/>
[IdlInterface("SpeechSynthesisErrorEvent", "https://webaudio.github.io/web-speech-api/#speechsynthesiserrorevent")]
public sealed class SpeechSynthesisErrorEvent : SpeechSynthesisEvent
{
    /// <summary>Creates an event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorevent-speechsynthesiserrorevent"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorevent-speechsynthesiserrorevent")]
    public SpeechSynthesisErrorEvent(string type, SpeechSynthesisErrorEventInit eventInitDict)
        : base(type, eventInitDict)
    {
        Error = eventInitDict.Error;
    }

    /// <summary>Gets the error.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorevent-error"/>
    [IdlMember("error", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesiserrorevent-error")]
    public SpeechSynthesisErrorCode Error { get; }
}

/// <summary>
/// The speech synthesizer of a window (https://webaudio.github.io/web-speech-api/#speechsynthesis, <c>window.speechSynthesis</c>): it speaks the utterances of its queue
/// with <see cref="SpeechOptions.Speak"/>.
/// </summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechsynthesis"/>
[IdlInterface("SpeechSynthesis", "https://webaudio.github.io/web-speech-api/#speechsynthesis")]
public sealed class SpeechSynthesis : EventTarget
{
    private readonly Window _window;

    /// <summary>The queue: the first utterance is the one that is spoken (https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-speak).</summary>
    private readonly List<SpeechSynthesisUtterance> _queue = [];
    private CancellationTokenSource? _cancellation;
    private bool _started;
    private long _startTimestamp;
    private bool _isAllowed;

    internal SpeechSynthesis(Window window) => _window = window;

    internal override GlobalScope? RelevantGlobal => _window;

    /// <summary>Gets whether the queue contains utterances that have not started yet.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-pending"/>
    [IdlMember("pending", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-pending")]
    public bool Pending => _queue.Count > (_started ? 1 : 0);

    /// <summary>Gets whether an utterance is being spoken, even when the synthesizer is paused.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-speaking"/>
    [IdlMember("speaking", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-speaking")]
    public bool Speaking => _started;

    /// <summary>Gets whether the synthesizer is paused.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-paused"/>
    [IdlMember("paused", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-paused")]
    public bool Paused { get; private set; }

    /// <summary>Gets or sets the event handler of the <c>voiceschanged</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-onvoiceschanged"/>
    [IdlMember("onvoiceschanged", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-onvoiceschanged")]
    public Action<Event>? OnVoicesChanged
    {
        get => GetEventHandler("voiceschanged");
        set => SetEventHandler("voiceschanged", value);
    }

    /// <summary>
    /// Appends an utterance to the queue. As in the browsers, a document that the user has never activated is not allowed to
    /// speak: the utterance fails with <see cref="SpeechSynthesisErrorCode.NotAllowed"/>.
    /// </summary>
    /// <param name="utterance">The utterance.</param>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-speak"/>
    [IdlMember("speak", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-speak")]
    public void Speak(SpeechSynthesisUtterance utterance)
    {
        ArgumentNullException.ThrowIfNull(utterance);
        if (!_window.Document.IsFullyActive)
            return;

        _isAllowed |= _window.HasStickyActivation;
        if (!_isAllowed)
        {
            _window.QueueGlobalTask(() => FireError(utterance, SpeechSynthesisErrorCode.NotAllowed));
            return;
        }

        _queue.Add(utterance);
        if (_queue.Count == 1 && !Paused)
        {
            StartNext();
        }
    }

    /// <summary>Removes the utterances of the queue; the one that is spoken is interrupted.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-cancel"/>
    [IdlMember("cancel", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-cancel")]
    public void Cancel()
    {
        var queue = _queue.ToArray();
        var started = _started;
        _queue.Clear();
        _started = false;
        _cancellation?.Cancel();
        _cancellation = null;
        for (var i = 0; i < queue.Length; i++)
        {
            var utterance = queue[i];
            var error = i == 0 && started ? SpeechSynthesisErrorCode.Interrupted : SpeechSynthesisErrorCode.Canceled;
            _window.QueueGlobalTask(() => FireError(utterance, error));
        }
    }

    /// <summary>Removes the utterances of the queue and interrupts the one that is spoken, without events: the document is no longer fully active.</summary>
    internal void CancelWithoutEvents()
    {
        _queue.Clear();
        _started = false;
        Paused = false;
        _cancellation?.Cancel();
        _cancellation = null;
    }

    /// <summary>
    /// Pauses the synthesizer. The host is not told to pause the utterance that is spoken: the end of the utterance is
    /// reported once the synthesizer is resumed.
    /// </summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-pause"/>
    [IdlMember("pause", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-pause")]
    public void Pause()
    {
        if (Paused)
            return;

        Paused = true;
        if (_started)
        {
            QueueEvent(_queue[0], "pause");
        }
    }

    /// <summary>Resumes the synthesizer.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-resume"/>
    [IdlMember("resume", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-resume")]
    public void Resume()
    {
        if (!Paused)
            return;

        Paused = false;
        if (_started)
        {
            QueueEvent(_queue[0], "resume");
            if (_cancellation is null)
            {
                _window.QueueGlobalTask(() => End(_queue.Count > 0 ? _queue[0] : null, error: null));
            }
        }
        else if (_queue.Count > 0 && _cancellation is null)
        {
            // Otherwise, the task that starts the utterance is still queued
            StartNext();
        }
    }

    /// <summary>Returns the voices of the host (<see cref="SpeechOptions.Voices"/>).</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-getvoices"/>
    [IdlMember("getVoices", "https://webaudio.github.io/web-speech-api/#dom-speechsynthesis-getvoices")]
    public IReadOnlyList<SpeechSynthesisVoice> GetVoices() => _window.Options.Speech?.Voices ?? [];

    private double ElapsedTime => _window.EventLoop.TimeProvider.GetElapsedTime(_startTimestamp).TotalSeconds;

    private void StartNext()
    {
        var utterance = _queue[0];
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        _window.QueueGlobalTask(() =>
        {
            if (cancellation.IsCancellationRequested || !_window.Document.IsFullyActive)
                return;

            if (Paused)
            {
                _cancellation = null;
                return;
            }

            _started = true;
            _startTimestamp = _window.EventLoop.TimeProvider.GetTimestamp();
            Fire(utterance, "start");

            // The listeners of the event may have canceled the speech
            if (cancellation.IsCancellationRequested)
                return;

            Task task;
            try
            {
                task = _window.Options.Speech?.Speak?.Invoke(CallbackContext.For(_window), utterance, cancellation.Token) ?? Task.CompletedTask;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                task = Task.FromException(ex);
            }

            // The end of the speech is reported by a task of the event loop
            _ = task.ContinueWith(
                completed => _window.QueueGlobalTask(() =>
                {
                    if (cancellation.IsCancellationRequested)
                        return;

                    _cancellation = null;
                    if (!Paused || !completed.IsCompletedSuccessfully)
                    {
                        End(utterance, completed.IsCompletedSuccessfully ? null : SpeechSynthesisErrorCode.SynthesisFailed);
                    }
                }),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        });
    }

    private void End(SpeechSynthesisUtterance? utterance, SpeechSynthesisErrorCode? error)
    {
        if (utterance is null || !_started || _queue.Count == 0 || !ReferenceEquals(_queue[0], utterance))
            return;

        _queue.RemoveAt(0);
        _started = false;
        if (_queue.Count > 0 && !Paused)
        {
            StartNext();
        }

        if (error is { } errorCode)
        {
            FireError(utterance, errorCode);
        }
        else
        {
            Fire(utterance, "end");
        }
    }

    private void QueueEvent(SpeechSynthesisUtterance utterance, string type) => _window.QueueGlobalTask(() => Fire(utterance, type));

    private void Fire(SpeechSynthesisUtterance utterance, string type)
        => utterance.FireEvent(new SpeechSynthesisEvent(type, new SpeechSynthesisEventInit { Utterance = utterance, ElapsedTime = ElapsedTime }));

    private static void FireError(SpeechSynthesisUtterance utterance, SpeechSynthesisErrorCode error)
        => utterance.FireEvent(new SpeechSynthesisErrorEvent("error", new SpeechSynthesisErrorEventInit { Utterance = utterance, Error = error }));
}
