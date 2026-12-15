using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// Sends DTMF tones (https://w3c.github.io/webrtc-pc/#rtcdtmfsender, <see cref="RtcRtpSender.Dtmf"/>). The tones are not added
/// to the media that the remote peer plays: only the <c>tonechange</c> events are fired.
/// </summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender"/>
[IdlInterface("RTCDTMFSender", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender")]
public sealed class RtcDtmfSender : EventTarget
{
    private readonly RtcPeerConnection _connection;
    private readonly RtcRtpTransceiver _transceiver;
    private uint _duration = 100;
    private uint _interToneGap = 70;
    private bool _isPlayoutScheduled;

    internal RtcDtmfSender(RtcPeerConnection connection, RtcRtpTransceiver transceiver)
    {
        _connection = connection;
        _transceiver = transceiver;
    }

    internal override GlobalScope? RelevantGlobal => _connection.Global;

    /// <summary>Gets or sets the event handler of the <c>tonechange</c> event, fired when a tone starts, and with an empty tone when the last one ends.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender-ontonechange"/>
    [IdlMember("ontonechange", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender-ontonechange")]
    public Action<Event>? OnToneChange
    {
        get => GetEventHandler("tonechange");
        set => SetEventHandler("tonechange", value);
    }

    /// <summary>Gets whether the sender can send tones: the connection is connected, and the transceiver sends a live track.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender-caninsertdtmf"/>
    [IdlMember("canInsertDTMF", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender-caninsertdtmf")]
    public bool CanInsertDtmf => _connection.ConnectionState == RtcPeerConnectionState.Connected && !_transceiver.Stopping && IsNegotiatedToSend && _transceiver.Sender.IsSending;

    /// <summary>Gets the tones that remain to be played.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender-tonebuffer"/>
    [IdlMember("toneBuffer", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender-tonebuffer")]
    public string ToneBuffer { get; private set; } = "";

    private bool IsNegotiatedToSend => _transceiver.NegotiatedDirection is RtcRtpTransceiverDirection.SendRecv or RtcRtpTransceiverDirection.SendOnly;

    /// <summary>Replaces the tones to play (https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender-insertdtmf).</summary>
    /// <param name="tones">The tones: <c>0</c> to <c>9</c>, <c>A</c> to <c>D</c>, <c>#</c>, <c>*</c>, and <c>,</c> for a delay of 2 seconds. An empty string stops the playout.</param>
    /// <param name="duration">The duration of each tone, in milliseconds (40 to 6000).</param>
    /// <param name="interToneGap">The gap between the tones, in milliseconds (30 to 6000).</param>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the sender cannot send tones, and an <c>InvalidCharacterError</c> for an unknown tone.</exception>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender-insertdtmf"/>
    [IdlMember("insertDTMF", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmfsender-insertdtmf")]
    public void InsertDtmf(string tones, uint duration = 100, uint interToneGap = 70)
    {
        ArgumentNullException.ThrowIfNull(tones);
        if (_connection.IsClosed || !CanInsertDtmf)
            throw DomException.InvalidState("Failed to execute 'insertDTMF' on 'RTCDTMFSender': The sender cannot send DTMF tones.");

        tones = InfraAscii.ToAsciiUppercase(tones);
        if (tones.AsSpan().ContainsAnyExcept("0123456789ABCD#*,"))
            throw new DomException("Failed to execute 'insertDTMF' on 'RTCDTMFSender': The tones contain an unknown character.", "InvalidCharacterError");

        ToneBuffer = tones;
        _duration = Math.Clamp(duration, 40, 6000);
        _interToneGap = Math.Clamp(interToneGap, 30, 6000);
        if (tones.Length == 0 || _isPlayoutScheduled)
            return;

        _isPlayoutScheduled = true;
        _connection.QueueTask(Playout);
    }

    /// <summary>The playout task of <see cref="InsertDtmf"/>.</summary>
    private void Playout()
    {
        _isPlayoutScheduled = false;
        if (_connection.IsClosed || _transceiver.IsStopped || _transceiver.Stopping || !IsNegotiatedToSend)
            return;

        if (ToneBuffer.Length == 0)
        {
            FireEvent(new RtcDtmfToneChangeEvent("tonechange"));
            return;
        }

        var tone = ToneBuffer[..1];
        ToneBuffer = ToneBuffer[1..];
        _isPlayoutScheduled = true;
        _connection.Global!.EventLoop.QueueTimer(TimeSpan.FromMilliseconds(tone == "," ? 2000 : _duration + _interToneGap), Playout);
        FireEvent(new RtcDtmfToneChangeEvent("tonechange", new RtcDtmfToneChangeEventInit { Tone = tone }));
    }
}

/// <summary>The initialization dictionary of <see cref="RtcDtmfToneChangeEvent"/> (https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeeventinit).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeeventinit"/>
[IdlInterface("RTCDTMFToneChangeEventInit", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeeventinit")]
public sealed class RtcDtmfToneChangeEventInit : EventInit
{
    /// <summary>Gets the tone that starts, or an empty string when the last one ended.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeeventinit-tone"/>
    [IdlMember("tone", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeeventinit-tone")]
    public string Tone { get; init; } = "";
}

/// <summary>The <c>tonechange</c> event of an <see cref="RtcDtmfSender"/> (https://w3c.github.io/webrtc-pc/#rtcdtmftonechangeevent).</summary>
/// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeevent"/>
[IdlInterface("RTCDTMFToneChangeEvent", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeevent")]
public sealed class RtcDtmfToneChangeEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeevent-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeevent-constructor")]
    public RtcDtmfToneChangeEvent(string type, RtcDtmfToneChangeEventInit? eventInitDict = null)
        : base(type, eventInitDict)
    {
        Tone = eventInitDict?.Tone ?? "";
    }

    /// <summary>Gets the tone that starts, or an empty string when the last one ended.</summary>
    /// <seealso href="https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeevent-tone"/>
    [IdlMember("tone", "https://w3c.github.io/webrtc-pc/#dom-rtcdtmftonechangeevent-tone")]
    public string Tone { get; }
}
