namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The permissions that the user gave to the origins (https://w3c.github.io/permissions/#permission-store): the states read
/// by <c>navigator.permissions.query()</c> (<see cref="Permissions.Query"/>). It plays the role of the permission prompts of
/// a browser. The state of a permission that was not set is <see cref="PermissionState.Prompt"/>. A store can be shared by
/// several browsing contexts (<see cref="BrowsingContextOptions.Permissions"/>), and used from any thread.
/// </summary>
/// <remarks>
/// The state is keyed by the top-level origin of the document that queries it (the permission key of the specification),
/// except for an opaque top-level origin (e.g. a sandboxed document), whose answers to the permission requests are only
/// given to the documents of the same opaque origin (it only reads the states set for every origin), and except the state of the <c>storage-access</c> permission, keyed by the sites of the top-level origin and of the origin
/// of the document, separated by a space (e.g. <c>https://news.example https://social.example</c>).
/// The documents that are not allowed to use a feature by their permissions policy, and the documents and workers that are
/// not secure contexts, see the permissions as <see cref="PermissionState.Denied"/>. Changing a state fires the
/// <c>change</c> event of the <see cref="PermissionStatus"/> objects whose state changed. Changing the state of the
/// <c>camera</c> or <c>microphone</c> permission to a state other than <see cref="PermissionState.Granted"/> revokes it:
/// the live camera or microphone tracks of the documents that lost the permission end, and fire <c>ended</c>.
/// </remarks>
public sealed class PermissionStore
{
    /// <summary>
    /// The name, in the store, of the permission to control the pan, the tilt and the zoom of a camera: the descriptor
    /// <c>{ name: "camera", panTiltZoom: true }</c> (https://w3c.github.io/mediacapture-image/#permission-integration). The
    /// <c>pan</c>, <c>tilt</c> and <c>zoom</c> of a camera are exposed to the tracks created while it is
    /// <see cref="PermissionState.Granted"/> (and the <c>camera</c> permission is not denied).
    /// </summary>
    public const string CameraPanTiltZoom = "camera-pan-tilt-zoom";

    private readonly Lock _lock = new();
    private readonly Dictionary<(string Name, string? Origin), PermissionState> _states = [];
    private readonly List<WeakReference<PermissionStatus>> _statuses = [];
    private readonly List<WeakReference<MediaDevices>> _mediaDevices = [];
    private readonly List<WeakReference<IPermissionObserver>> _observers = [];

    /// <summary>Returns the state of a permission for a top-level origin.</summary>
    /// <param name="name">The name of the powerful feature (e.g. <c>geolocation</c>).</param>
    /// <param name="origin">The serialization of the top-level origin (e.g. <c>https://example.com</c>).</param>
    public PermissionState GetState(string name, string origin)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(origin);
        lock (_lock)
        {
            if (_states.TryGetValue((name, origin), out var state) || _states.TryGetValue((name, null), out state))
                return state;
        }

        // https://w3c.github.io/webauthn/#sctn-remote-client-data-json-extension: the user is never asked for this permission
        return name == "publickey-credentials-remote-client-data-json" ? PermissionState.Denied : PermissionState.Prompt;
    }

    /// <summary>Sets the state of a permission for every origin (and removes the states set for an origin).</summary>
    /// <param name="name">The name of the powerful feature (e.g. <c>geolocation</c>).</param>
    /// <param name="state">The new state.</param>
    public void SetState(string name, PermissionState state)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            foreach (var key in _states.Keys.Where(key => key.Name == name && key.Origin is not null).ToArray())
            {
                _states.Remove(key);
            }

            _states[(name, null)] = state;
        }

        NotifyChanged(name);
    }

    /// <summary>Sets the state of a permission for a top-level origin.</summary>
    /// <param name="name">The name of the powerful feature (e.g. <c>geolocation</c>).</param>
    /// <param name="origin">The serialization of the top-level origin (e.g. <c>https://example.com</c>).</param>
    /// <param name="state">The new state.</param>
    public void SetState(string name, string origin, PermissionState state)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(origin);
        lock (_lock)
        {
            _states[(name, origin)] = state;
        }

        NotifyChanged(name);
    }

    /// <summary>Registers a status, whose state is read again when the state of its permission changes.</summary>
    internal void Register(PermissionStatus status)
    {
        lock (_lock)
        {
            _statuses.RemoveAll(static reference => !reference.TryGetTarget(out _));
            _statuses.Add(new WeakReference<PermissionStatus>(status));
        }
    }

    /// <summary>Registers the media devices of a window, whose capture tracks end when the camera or microphone permission is revoked.</summary>
    internal void Register(MediaDevices mediaDevices)
    {
        lock (_lock)
        {
            _mediaDevices.RemoveAll(static reference => !reference.TryGetTarget(out _));
            _mediaDevices.Add(new WeakReference<MediaDevices>(mediaDevices));
        }
    }

    /// <summary>
    /// Registers an object whose permission revocation algorithm (https://w3c.github.io/permissions/#dfn-permission-revocation-algorithm)
    /// runs when the state of a permission changes. The store keeps a weak reference to it.
    /// </summary>
    internal void Register(IPermissionObserver observer)
    {
        lock (_lock)
        {
            _observers.RemoveAll(static reference => !reference.TryGetTarget(out _));
            _observers.Add(new WeakReference<IPermissionObserver>(observer));
        }
    }

    /// <summary>
    /// https://w3c.github.io/permissions/#dfn-permissionstatus-update-steps for the statuses of a permission, and the
    /// permission revocation algorithm of the <c>camera</c> and <c>microphone</c> permissions
    /// (https://w3c.github.io/mediacapture-main/#permissions-integration) and of the registered observers.
    /// </summary>
    private void NotifyChanged(string name)
    {
        List<PermissionStatus> statuses = [];
        List<MediaDevices> mediaDevices = [];
        List<IPermissionObserver> observers = [];
        lock (_lock)
        {
            foreach (var reference in _observers)
            {
                if (reference.TryGetTarget(out var observer))
                {
                    observers.Add(observer);
                }
            }

            foreach (var reference in _statuses)
            {
                if (reference.TryGetTarget(out var status) && status.Name == name)
                {
                    statuses.Add(status);
                }
            }

            if (name is "camera" or "microphone")
            {
                foreach (var reference in _mediaDevices)
                {
                    if (reference.TryGetTarget(out var target))
                    {
                        mediaDevices.Add(target);
                    }
                }
            }
        }

        foreach (var status in statuses)
        {
            status.OnPermissionChanged();
        }

        foreach (var target in mediaDevices)
        {
            target.OnPermissionChanged(name);
        }

        foreach (var observer in observers)
        {
            observer.OnPermissionChanged(name);
        }
    }
}

/// <summary>An object of a global object that a change of the state of a permission affects (see <see cref="PermissionStore.Register(IPermissionObserver)"/>).</summary>
internal interface IPermissionObserver
{
    /// <summary>The state of a permission may have changed. Called from any thread: the state is read again by a task.</summary>
    void OnPermissionChanged(string name);
}
