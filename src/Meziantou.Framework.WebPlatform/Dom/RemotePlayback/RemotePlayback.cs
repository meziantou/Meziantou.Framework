namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The state of the remote playback of a media element (https://w3c.github.io/remote-playback/#dom-remoteplaybackstate).</summary>
/// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplaybackstate"/>
[IdlInterface("RemotePlaybackState", "https://w3c.github.io/remote-playback/#dom-remoteplaybackstate")]
public enum RemotePlaybackState
{
    /// <summary>The connection to the remote playback device is established.</summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplaybackstate-connecting"/>
    [IdlMember("connecting", "https://w3c.github.io/remote-playback/#dom-remoteplaybackstate-connecting")]
    Connecting,

    /// <summary>The media is played on the remote playback device.</summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplaybackstate-connected"/>
    [IdlMember("connected", "https://w3c.github.io/remote-playback/#dom-remoteplaybackstate-connected")]
    Connected,

    /// <summary>The media is played locally.</summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplaybackstate-disconnected"/>
    [IdlMember("disconnected", "https://w3c.github.io/remote-playback/#dom-remoteplaybackstate-disconnected")]
    Disconnected,
}

/// <summary>
/// The remote playback of a media element (https://w3c.github.io/remote-playback/#remoteplayback-interface, <c>HTMLMediaElement.remote</c>). The library has no
/// remote playback devices: the availability is always false, and <see cref="Prompt"/> fails.
/// </summary>
/// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplayback"/>
[IdlInterface("RemotePlayback", "https://w3c.github.io/remote-playback/#dom-remoteplayback")]
public sealed class RemotePlayback : EventTarget
{
    private readonly HtmlMediaElement _element;

    /// <summary>The list of availability callbacks of the element (https://w3c.github.io/remote-playback/#dfn-set-of-availability-callbacks), by identifier.</summary>
    private readonly Dictionary<int, Action<bool>> _callbacks = [];
    private int _lastId;

    internal RemotePlayback(HtmlMediaElement element) => _element = element;

    internal override GlobalScope? RelevantGlobal => _element.RelevantGlobal;

    /// <summary>Gets the state of the remote playback: always <see cref="RemotePlaybackState.Disconnected"/>.</summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplayback-state"/>
    [IdlMember("state", "https://w3c.github.io/remote-playback/#dom-remoteplayback-state")]
    public RemotePlaybackState State => RemotePlaybackState.Disconnected;

    /// <summary>Gets or sets the event handler of the <c>connecting</c> event.</summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplayback-onconnecting"/>
    [IdlMember("onconnecting", "https://w3c.github.io/remote-playback/#dom-remoteplayback-onconnecting")]
    public Action<Event>? OnConnecting
    {
        get => GetEventHandler("connecting");
        set => SetEventHandler("connecting", value);
    }

    /// <summary>Gets or sets the event handler of the <c>connect</c> event.</summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplayback-onconnect"/>
    [IdlMember("onconnect", "https://w3c.github.io/remote-playback/#dom-remoteplayback-onconnect")]
    public Action<Event>? OnConnect
    {
        get => GetEventHandler("connect");
        set => SetEventHandler("connect", value);
    }

    /// <summary>Gets or sets the event handler of the <c>disconnect</c> event.</summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplayback-ondisconnect"/>
    [IdlMember("ondisconnect", "https://w3c.github.io/remote-playback/#dom-remoteplayback-ondisconnect")]
    public Action<Event>? OnDisconnect
    {
        get => GetEventHandler("disconnect");
        set => SetEventHandler("disconnect", value);
    }

    /// <summary>
    /// Registers a callback that receives the availability of the remote playback devices (https://w3c.github.io/remote-playback/#dom-remoteplayback-watchavailability):
    /// it is called once, with false, after the task completes. The task fails with an <c>InvalidStateError</c>
    /// <see cref="DomException"/> when the remote playback of the element is disabled (<see cref="HtmlMediaElement.DisableRemotePlayback"/>).
    /// </summary>
    /// <param name="callback">The callback.</param>
    /// <returns>The identifier of the callback (see <see cref="CancelWatchAvailability"/>).</returns>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplayback-watchavailability"/>
    [IdlMember("watchAvailability", "https://w3c.github.io/remote-playback/#dom-remoteplayback-watchavailability")]
    public Task<int> WatchAvailability(Action<bool> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (_element.DisableRemotePlayback)
            return Task.FromException<int>(CreateDisabledException());

        var id = ++_lastId;
        _callbacks.Add(id, callback);
        var result = new TaskCompletionSource<int>();
        QueueTask(() =>
        {
            result.TrySetResult(id);
            QueueTask(() =>
            {
                if (_callbacks.TryGetValue(id, out var registered))
                {
                    registered(false);
                }
            });
        });
        return result.Task;
    }

    /// <summary>
    /// Removes a callback, or all of them (https://w3c.github.io/remote-playback/#dom-remoteplayback-cancelwatchavailability). The task fails with a
    /// <c>NotFoundError</c> <see cref="DomException"/> when the callback does not exist, and with an <c>InvalidStateError</c> when
    /// the remote playback of the element is disabled.
    /// </summary>
    /// <param name="id">The identifier of the callback, or null for all the callbacks.</param>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplayback-cancelwatchavailability"/>
    [IdlMember("cancelWatchAvailability", "https://w3c.github.io/remote-playback/#dom-remoteplayback-cancelwatchavailability")]
    public Task CancelWatchAvailability(int? id = null)
    {
        if (_element.DisableRemotePlayback)
            return Task.FromException(CreateDisabledException());

        if (id is { } callbackId)
            return _callbacks.Remove(callbackId) ? Task.CompletedTask : Task.FromException(DomException.NotFound("There is no availability callback with this identifier"));

        _callbacks.Clear();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Asks the user to choose a remote playback device (https://w3c.github.io/remote-playback/#dom-remoteplayback-prompt): the task fails with an
    /// <c>InvalidStateError</c> <see cref="DomException"/> when the remote playback of the element is disabled, with an
    /// <c>InvalidAccessError</c> without transient activation, and with a <c>NotFoundError</c> otherwise (there is no device).
    /// </summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-remoteplayback-prompt"/>
    [IdlMember("prompt", "https://w3c.github.io/remote-playback/#dom-remoteplayback-prompt")]
    public Task Prompt()
    {
        if (_element.DisableRemotePlayback)
            return Task.FromException(CreateDisabledException());

        if (_element.NodeDocument.DefaultView is not { HasTransientActivation: true })
            return Task.FromException(new DomException("The user has not interacted with the page", "InvalidAccessError"));

        return Task.FromException(DomException.NotFound("There is no remote playback device"));
    }

    /// <summary>Removes the callbacks: the remote playback of the element is disabled (https://w3c.github.io/remote-playback/#the-disableremoteplayback-attribute).</summary>
    internal void Disable() => _callbacks.Clear();

    private void QueueTask(Action action)
    {
        if (_element.NodeDocument.DefaultView is { } window)
        {
            window.QueueGlobalTask(action);
        }
        else
        {
            action();
        }
    }

    private static DomException CreateDisabledException() => DomException.InvalidState("The remote playback of the element is disabled");
}

public partial class HtmlMediaElement
{
    private RemotePlayback? _remote;

    /// <summary>Gets the remote playback of the element (https://w3c.github.io/remote-playback/#dom-htmlmediaelement-remote).</summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-htmlmediaelement-remote"/>
    [IdlMember("remote", "https://w3c.github.io/remote-playback/#dom-htmlmediaelement-remote")]
    public RemotePlayback Remote => _remote ??= new RemotePlayback(this);

    /// <summary>Gets or sets whether the remote playback of the element is disabled (the <c>disableremoteplayback</c> attribute).</summary>
    /// <seealso href="https://w3c.github.io/remote-playback/#dom-htmlmediaelement-disableremoteplayback"/>
    [IdlMember("disableRemotePlayback", "https://w3c.github.io/remote-playback/#dom-htmlmediaelement-disableremoteplayback")]
    public bool DisableRemotePlayback
    {
        get => HasAttributeWithLocalName("disableremoteplayback");
        set
        {
            if (value)
            {
                SetAttribute("disableremoteplayback", "");
                _remote?.Disable();
            }
            else
            {
                RemoveAttribute("disableremoteplayback");
            }
        }
    }
}
