namespace Meziantou.Framework.WebPlatform.Dom;

// The user activation of the window (https://html.spec.whatwg.org/multipage/interaction.html#tracking-user-activation):
// the timestamp of the last activation-triggering input event (e.g. a trusted mousedown or keydown) and the sticky and
// history-action activation flags, which gate the APIs that need a user gesture.
public partial class Window
{
    private SpeechSynthesis? _speechSynthesis;

    /// <summary>Gets the speech synthesizer of the window (see <see cref="SpeechOptions.Speak"/>).</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-window-speechsynthesis"/>
    [IdlMember("speechSynthesis", "https://webaudio.github.io/web-speech-api/#dom-window-speechsynthesis")]
    public SpeechSynthesis SpeechSynthesis => _speechSynthesis ??= new SpeechSynthesis(this);

    /// <summary>The speech recognitions of the window that are started.</summary>
    internal HashSet<SpeechRecognition> StartedSpeechRecognitions { get; } = [];

    /// <summary>
    /// Stops the speech of the window when its document is no longer fully active: the utterances are canceled and the
    /// recognitions are aborted, without events (the tokens given to <see cref="SpeechOptions"/> are canceled).
    /// </summary>
    internal void StopSpeech()
    {
        _speechSynthesis?.CancelWithoutEvents();
        foreach (var recognition in StartedSpeechRecognitions.ToArray())
        {
            recognition.AbortWithoutEvents();
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#transient-activation-duration</summary>
    private static readonly TimeSpan TransientActivationDuration = TimeSpan.FromSeconds(5);

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#last-activation-timestamp, as a timestamp of the time provider
    /// of the event loop: <see cref="long.MaxValue"/> is positive infinity (never activated), <see cref="long.MinValue"/>
    /// negative infinity (the activation was consumed).
    /// </summary>
    private long _lastActivationTimestamp = long.MaxValue;

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#has-history-action-activation</summary>
    private bool _hasHistoryActionActivation;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#has-sticky-activation: set by the activation notification, or
    /// carried over from the window of the document that a same-origin navigation, reload or traversal replaces (see
    /// <see cref="CarryOverStickyActivation"/>).
    /// </summary>
    private bool _hasStickyActivation;

    private long CurrentTimestamp => EventLoop.TimeProvider.GetTimestamp();

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#sticky-activation</summary>
    internal bool HasStickyActivation => _hasStickyActivation;

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#transient-activation</summary>
    internal bool HasTransientActivation
    {
        get
        {
            if (_lastActivationTimestamp is long.MaxValue or long.MinValue)
                return false;

            var now = CurrentTimestamp;
            return now >= _lastActivationTimestamp && EventLoop.TimeProvider.GetElapsedTime(_lastActivationTimestamp, now) < TransientActivationDuration;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#history-action-activation</summary>
    internal bool HasHistoryActionActivation => _hasHistoryActionActivation;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#update-document-for-history-step-application: the window
    /// of the document that a same-origin navigation, reload or traversal reaches gets the sticky activation of the window of
    /// the document it replaces (but not its transient activation), before the document runs scripts.
    /// </summary>
    internal void CarryOverStickyActivation() => _hasStickyActivation = true;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#activation-notification: the window, the windows of the
    /// ancestor navigables and the windows of the same-origin descendant navigables get the activation, and their close
    /// watcher managers are notified (the next close watcher can start a new group).
    /// </summary>
    internal static void NotifyActivation(Document document)
    {
        if (document.RelevantWindow is not { } window || !ReferenceEquals(window.Document, document))
            return;

        var now = window.CurrentTimestamp;
        window.RecordActivation(now);
        for (var navigable = document.BrowsingContext?.Parent; navigable is not null; navigable = navigable.Parent)
        {
            if (navigable.Document.RelevantWindow is { } ancestorWindow)
            {
                ancestorWindow.RecordActivation(now);
            }
        }

        if (document.BrowsingContext is { } browsingContext)
        {
            foreach (var descendant in browsingContext.GetDescendantNavigables())
            {
                if (descendant.Document.RelevantWindow is { } descendantWindow && OriginRecord.IsSameOrigin(descendant.Document.Origin, document.Origin))
                {
                    descendantWindow.RecordActivation(now);
                }
            }

            // https://wicg.github.io/document-picture-in-picture/#user-activation-propagation: the activation of a Document
            // Picture-in-Picture window activates the window of its opener, and the activation of an opener activates its
            // Picture-in-Picture window and the same-origin windows of its navigables
            var top = browsingContext.Top;
            if (top.IsDocumentPictureInPicture && top.PictureInPictureOpener is { IsDestroyed: false } opener && opener.Document.RelevantWindow is { } openerWindow)
            {
                openerWindow.RecordActivation(now);
            }

            if (top.DocumentPictureInPictureWindow is { IsDestroyed: false } pip)
            {
                foreach (var navigable in pip.GetInclusiveDescendantNavigables())
                {
                    if (navigable.Document.RelevantWindow is { } pipWindow && OriginRecord.IsSameOrigin(navigable.Document.Origin, pip.Document.Origin))
                    {
                        pipWindow.RecordActivation(now);
                    }
                }
            }
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#activation-notification, steps for each window: the window gets
    /// the transient, history-action and sticky activations, and its close watcher manager is notified.
    /// </summary>
    private void RecordActivation(long now)
    {
        _lastActivationTimestamp = now;
        _hasHistoryActionActivation = true;
        _hasStickyActivation = true;
        CloseWatcherManager.NotifyAboutUserActivation();
    }

    /// <summary>Restores the transient activation of the window, consumed by a request that succeeded (e.g. <c>getDisplayMedia()</c>).</summary>
    internal void RestoreTransientActivation()
    {
        if (_lastActivationTimestamp != long.MaxValue)
        {
            _lastActivationTimestamp = CurrentTimestamp;
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#consume-user-activation: the windows of the navigables of the
    /// top-level traversable lose their transient activation.
    /// </summary>
    internal void ConsumeUserActivation()
    {
        if (BrowsingContext is not { } browsingContext)
            return;

        var top = browsingContext;
        while (top.Parent is { } parent)
        {
            top = parent;
        }

        // https://wicg.github.io/document-picture-in-picture/#user-activation-propagation: the activation is also consumed in
        // the navigables of the opener of a Document Picture-in-Picture window, and in the ones of the Picture-in-Picture window
        // of an opener
        var navigables = top.GetDescendantNavigables().Prepend(top);
        if (top.IsDocumentPictureInPicture && top.PictureInPictureOpener is { IsDestroyed: false } opener)
        {
            navigables = navigables.Concat(opener.GetInclusiveDescendantNavigables());
        }

        if (top.DocumentPictureInPictureWindow is { IsDestroyed: false } pip)
        {
            navigables = navigables.Concat(pip.GetInclusiveDescendantNavigables());
        }

        foreach (var navigable in navigables)
        {
            if (navigable.Document.RelevantWindow is { } window && window._lastActivationTimestamp != long.MaxValue)
            {
                window._lastActivationTimestamp = long.MinValue;
            }
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#consume-history-action-user-activation: the windows of the
    /// navigables of the top-level traversable lose their history-action activation.
    /// </summary>
    internal void ConsumeHistoryActionUserActivation()
    {
        if (BrowsingContext is not { } browsingContext)
            return;

        var top = browsingContext;
        while (top.Parent is { } parent)
        {
            top = parent;
        }

        foreach (var navigable in top.GetDescendantNavigables().Prepend(top))
        {
            if (navigable.Document.RelevantWindow is { } window)
            {
                window._hasHistoryActionActivation = false;
            }
        }
    }

    /// <summary>
    /// Whether a trusted event is an activation triggering input event
    /// (https://html.spec.whatwg.org/multipage/interaction.html#activation-triggering-input-event): a <c>keydown</c> that is
    /// not the Escape key, a <c>mousedown</c>, a <c>pointerdown</c> of a mouse, a <c>pointerup</c> of another pointer, or a
    /// <c>touchend</c>.
    /// </summary>
    internal static bool IsActivationTriggeringInputEvent(Event @event) => @event.IsTrusted && @event.Type switch
    {
        "keydown" => @event is not KeyboardEvent { Key: "Escape" },
        "mousedown" or "touchend" => true,
        "pointerdown" => @event is PointerEvent { PointerType: "mouse" },
        "pointerup" => @event is PointerEvent { PointerType: not "mouse" },
        _ => false,
    };
}
