namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The type of an audio session, which tells how its audio interacts with the audio of the other applications (https://w3c.github.io/audio-session/#audio-session-types).</summary>
/// <seealso href="https://w3c.github.io/audio-session/#enumdef-audiosessiontype"/>
[IdlInterface("AudioSessionType", "https://w3c.github.io/audio-session/#enumdef-audiosessiontype")]
public enum AudioSessionType
{
    /// <summary>The user agent chooses the type according to what the page does.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosessiontype-auto"/>
    [IdlMember("auto", "https://w3c.github.io/audio-session/#dom-audiosessiontype-auto")]
    Auto,

    /// <summary>Audio such as a video or a song, which does not mix with other playback audio.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosessiontype-playback"/>
    [IdlMember("playback", "https://w3c.github.io/audio-session/#dom-audiosessiontype-playback")]
    Playback,

    /// <summary>Short audio such as a notification, which plays on top of the other audio.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosessiontype-transient"/>
    [IdlMember("transient", "https://w3c.github.io/audio-session/#dom-audiosessiontype-transient")]
    Transient,

    /// <summary>Short audio that pauses the other audio, such as driving directions.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosessiontype-transient-solo"/>
    [IdlMember("transient-solo", "https://w3c.github.io/audio-session/#dom-audiosessiontype-transient-solo")]
    TransientSolo,

    /// <summary>Audio that mixes with the other audio, such as the sounds of a game.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosessiontype-ambient"/>
    [IdlMember("ambient", "https://w3c.github.io/audio-session/#dom-audiosessiontype-ambient")]
    Ambient,

    /// <summary>Audio that is played and recorded, such as a video conference.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosessiontype-play-and-record"/>
    [IdlMember("play-and-record", "https://w3c.github.io/audio-session/#dom-audiosessiontype-play-and-record")]
    PlayAndRecord,
}

/// <summary>The state of an audio session (https://w3c.github.io/audio-session/#audio-session-states).</summary>
/// <seealso href="https://w3c.github.io/audio-session/#enumdef-audiosessionstate"/>
[IdlInterface("AudioSessionState", "https://w3c.github.io/audio-session/#enumdef-audiosessionstate")]
public enum AudioSessionState
{
    /// <summary>The audio session plays and records no sound.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosessionstate-inactive"/>
    [IdlMember("inactive", "https://w3c.github.io/audio-session/#dom-audiosessionstate-inactive")]
    Inactive,

    /// <summary>The audio session plays or records sound.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosessionstate-active"/>
    [IdlMember("active", "https://w3c.github.io/audio-session/#dom-audiosessionstate-active")]
    Active,

    /// <summary>The audio session is interrupted by the platform (e.g. a phone call), and can become active again.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosessionstate-interrupted"/>
    [IdlMember("interrupted", "https://w3c.github.io/audio-session/#dom-audiosessionstate-interrupted")]
    Interrupted,
}

/// <summary>
/// The default audio session of a document (https://w3c.github.io/audio-session/#the-audiosession-interface,
/// <c>navigator.audioSession</c>). The host, which plays the audio, reads the <see cref="Type"/> that the page chose and
/// reports the state of the session of the platform with <see cref="SetState"/>.
/// </summary>
/// <seealso href="https://w3c.github.io/audio-session/#audiosession"/>
[IdlInterface("AudioSession", "https://w3c.github.io/audio-session/#audiosession")]
public sealed class AudioSession : EventTarget
{
    private readonly Window _window;

    internal AudioSession(Window window) => _window = window;

    internal override GlobalScope? RelevantGlobal => _window;

    /// <summary>Gets or sets the type of the audio session (<see cref="AudioSessionType.Auto"/> by default).</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosession-type"/>
    [IdlMember("type", "https://w3c.github.io/audio-session/#dom-audiosession-type")]
    public AudioSessionType Type { get; set; }

    /// <summary>Gets the state of the audio session (<see cref="AudioSessionState.Inactive"/> until the host reports another one with <see cref="SetState"/>).</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosession-state"/>
    [IdlMember("state", "https://w3c.github.io/audio-session/#dom-audiosession-state")]
    public AudioSessionState State { get; private set; }

    /// <summary>Gets or sets the event handler of the <c>statechange</c> event.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-audiosession-onstatechange"/>
    [IdlMember("onstatechange", "https://w3c.github.io/audio-session/#dom-audiosession-onstatechange")]
    public Action<Event>? OnStateChange
    {
        get => GetEventHandler("statechange");
        set => SetEventHandler("statechange", value);
    }

    /// <summary>
    /// Reports the state of the audio session of the platform (https://w3c.github.io/audio-session/#audio-session-notify-the-state-s-change):
    /// a task updates <see cref="State"/> and fires the <c>statechange</c> event when the state changes. It can be called from any thread.
    /// </summary>
    /// <param name="state">The state of the audio session.</param>
    [NotInIdl("The host reports the state of the audio session of the platform")]
    public void SetState(AudioSessionState state) => _window.QueueGlobalTask(() =>
    {
        if (State == state)
            return;

        State = state;
        FireEvent(new Event("statechange"));
    });
}

// The Audio Session API (https://w3c.github.io/audio-session/)
public sealed partial class Navigator
{
    private AudioSession? _audioSession;

    /// <summary>Gets the default audio session of the document.</summary>
    /// <seealso href="https://w3c.github.io/audio-session/#dom-navigator-audiosession"/>
    [IdlMember("audioSession", "https://w3c.github.io/audio-session/#dom-navigator-audiosession")]
    public AudioSession AudioSession => _audioSession ??= new AudioSession(_window);
}
