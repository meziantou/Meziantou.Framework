namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The host hooks of the Push API (https://w3c.github.io/push-api/, <see cref="BrowsingContextOptions.Push"/>).</summary>
public sealed class PushOptions
{
    /// <summary>
    /// Gets or sets the callback that creates a push subscription with the push service of the application
    /// (<c>registration.pushManager.subscribe()</c>), once the <c>notifications</c> permission is granted and the application
    /// server key is validated. It returns the endpoint of the subscription: the absolute URL where the application server sends
    /// the push messages. The host then delivers the messages with <see cref="PushSubscriptionRequest.Deliver"/>. When the task
    /// fails, or when the callback is null (the default), <c>subscribe()</c> is rejected with an <c>AbortError</c>.
    /// The first argument is the context of the global object that subscribes (see <see cref="CallbackContext"/>).
    /// </summary>
    public Func<CallbackContext, PushSubscriptionRequest, Task<string>>? Subscribe { get; init; }

    /// <summary>
    /// Gets or sets the callback invoked when a push subscription is deactivated: the script called <c>unsubscribe()</c>, or the
    /// service worker registration is unregistered. It may be invoked from any thread. The default is null.
    /// </summary>
    public Action<PushSubscriptionRequest>? Unsubscribe { get; init; }
}

/// <summary>A push subscription requested by a service worker registration (see <see cref="PushOptions.Subscribe"/>).</summary>
public sealed class PushSubscriptionRequest
{
    private readonly ServiceWorkerRegistrationRecord _registration;

    internal PushSubscriptionRequest(ServiceWorkerRegistrationRecord registration, bool userVisibleOnly, byte[]? applicationServerKey, byte[] p256dh, byte[] auth)
    {
        _registration = registration;
        UserVisibleOnly = userVisibleOnly;
        ApplicationServerKey = applicationServerKey is null ? null : new ReadOnlyMemory<byte>(applicationServerKey);
        P256dh = p256dh;
        Auth = auth;
    }

    /// <summary>Gets the serialized scope URL of the service worker registration.</summary>
    public string Scope => _registration.Scope;

    /// <summary>Gets whether the page declares that each push message has an effect that the user sees.</summary>
    public bool UserVisibleOnly { get; }

    /// <summary>Gets the public key of the application server (an uncompressed point of the P-256 curve), or null.</summary>
    public ReadOnlyMemory<byte>? ApplicationServerKey { get; }

    /// <summary>Gets the public key of the subscription (an uncompressed point of the P-256 curve, https://www.rfc-editor.org/rfc/rfc8291).</summary>
    public ReadOnlyMemory<byte> P256dh { get; }

    /// <summary>Gets the authentication secret of the subscription (16 bytes, https://www.rfc-editor.org/rfc/rfc8291).</summary>
    public ReadOnlyMemory<byte> Auth { get; }

    /// <summary>Gets whether the subscription is active: the messages of <see cref="Deliver"/> are received.</summary>
    public bool IsActive
    {
        get
        {
            lock (_registration.Registry.Lock)
            {
                return ReferenceEquals(_registration.PushSubscription?.Request, this);
            }
        }
    }

    /// <summary>
    /// Delivers a push message (https://w3c.github.io/push-api/#receiving-a-push-message): fires a <c>push</c> event at the
    /// service worker, which is started when it is not running. Returns false when the subscription is not active. The messages
    /// are not encrypted: the host is the push service. The method can be called from any thread.
    /// </summary>
    /// <param name="data">The content of the message, or null for a message without content.</param>
    public bool Deliver(ReadOnlyMemory<byte>? data)
    {
        if (!IsActive)
            return false;

        var bytes = data?.ToArray();
        _registration.Registry.FireFunctionalEvent(_registration, "push", global => new PushEvent(global, bytes));
        return true;
    }
}

/// <summary>The state of the push subscription of a service worker registration (https://w3c.github.io/push-api/#dfn-push-subscription).</summary>
internal sealed record PushSubscriptionRecord(PushSubscriptionRequest Request, string Endpoint, PushOptions Options);
