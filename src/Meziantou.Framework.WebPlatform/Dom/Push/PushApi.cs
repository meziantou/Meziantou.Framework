using System.Buffers.Text;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The name of a key of a push subscription (https://w3c.github.io/push-api/#dom-pushencryptionkeyname).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushencryptionkeyname"/>
[IdlInterface("PushEncryptionKeyName", "https://w3c.github.io/push-api/#dom-pushencryptionkeyname")]
public enum PushEncryptionKeyName
{
    /// <summary>The P-256 ECDH public key.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushencryptionkeyname-p256dh"/>
    [IdlMember("p256dh", "https://w3c.github.io/push-api/#dom-pushencryptionkeyname-p256dh")]
    P256dh,

    /// <summary>The authentication secret.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushencryptionkeyname-auth"/>
    [IdlMember("auth", "https://w3c.github.io/push-api/#dom-pushencryptionkeyname-auth")]
    Auth,
}

/// <summary>The options of <see cref="PushManager.Subscribe"/> (https://w3c.github.io/push-api/#dom-pushsubscriptionoptionsinit).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionoptionsinit"/>
[IdlInterface("PushSubscriptionOptionsInit", "https://w3c.github.io/push-api/#dom-pushsubscriptionoptionsinit")]
public sealed class PushSubscriptionOptionsInit
{
    /// <summary>Gets whether each push message has an effect that the user sees (false by default).</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionoptionsinit-uservisibleonly"/>
    [IdlMember("userVisibleOnly", "https://w3c.github.io/push-api/#dom-pushsubscriptionoptionsinit-uservisibleonly")]
    public bool UserVisibleOnly { get; init; }

    /// <summary>Gets the public key of the application server: an uncompressed point of the P-256 curve, as a <c>byte[]</c> or as a base64url string, or null.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionoptionsinit-applicationserverkey"/>
    [IdlMember("applicationServerKey", "https://w3c.github.io/push-api/#dom-pushsubscriptionoptionsinit-applicationserverkey")]
    public object? ApplicationServerKey { get; init; }
}

/// <summary>
/// The push subscriptions of a service worker registration (https://w3c.github.io/push-api/#pushmanager-interface,
/// <c>registration.pushManager</c>). The subscriptions are created by the host (<see cref="PushOptions.Subscribe"/>). As in
/// the browsers, the push messages need the <c>notifications</c> permission, and the documents that are not same origin with
/// their ancestors cannot subscribe.
/// </summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushmanager"/>
[IdlInterface("PushManager", "https://w3c.github.io/push-api/#dom-pushmanager")]
public sealed class PushManager
{
    private static readonly BigInteger P256Prime = BigInteger.Parse("0FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF", NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    private static readonly BigInteger P256B = BigInteger.Parse("05AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B", NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private readonly ServiceWorkerRegistration _registration;

    internal PushManager(ServiceWorkerRegistration registration) => _registration = registration;

    /// <summary>Gets the content encodings of the push messages (https://w3c.github.io/push-api/#dom-pushmanager-supportedcontentencodings).</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmanager-supportedcontentencodings"/>
    [IdlMember("supportedContentEncodings", "https://w3c.github.io/push-api/#dom-pushmanager-supportedcontentencodings")]
    public static IReadOnlyList<string> SupportedContentEncodings { get; } = ["aes128gcm"];

    /// <summary>
    /// Subscribes to the push messages, or returns the current subscription (https://w3c.github.io/push-api/#dom-pushmanager-subscribe).
    /// The task fails with an <c>InvalidCharacterError</c> or an <c>InvalidAccessError</c> for an invalid application server
    /// key, an <c>InvalidStateError</c> when the registration has no active worker or has a subscription with other options, a
    /// <c>NotAllowedError</c> when the permission is denied, and an <c>AbortError</c> when there is no push service.
    /// </summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmanager-subscribe"/>
    [IdlMember("subscribe", "https://w3c.github.io/push-api/#dom-pushmanager-subscribe")]
    public Task<PushSubscription> Subscribe(PushSubscriptionOptionsInit? options = null)
    {
        byte[]? key;
        try
        {
            key = GetApplicationServerKey(options?.ApplicationServerKey);
        }
        catch (DomException ex)
        {
            return Task.FromException<PushSubscription>(ex);
        }

        var userVisibleOnly = options?.UserVisibleOnly ?? false;
        var promise = new TaskCompletionSource<PushSubscription>();
        _registration.Global.QueueGlobalTask(() =>
        {
            try
            {
                SubscribeCore(userVisibleOnly, key, promise);
            }
            catch (DomException ex)
            {
                promise.TrySetException(ex);
            }
        });
        return promise.Task;
    }

    private void SubscribeCore(bool userVisibleOnly, byte[]? key, TaskCompletionSource<PushSubscription> promise)
    {
        var global = _registration.Global;
        var record = _registration.Record;
        PushSubscriptionRecord? current;
        lock (record.Registry.Lock)
        {
            if (record.Active is null)
                throw DomException.InvalidState("The service worker registration has no active worker");

            current = record.PushSubscription;
        }

        if (Notification.RequestPermissionToUse(global) != Dom.PermissionState.Granted)
            throw DomException.NotAllowed("The permission to receive push messages is denied");

        if (current is not null)
        {
            if (current.Request.UserVisibleOnly != userVisibleOnly || !HasKey(current.Request, key))
                throw DomException.InvalidState("The registration has a push subscription with other options");

            promise.TrySetResult(new PushSubscription(_registration, current));
            return;
        }

        if (global.Options.Push is not { Subscribe: { } subscribe } options)
            throw new DomException("There is no push service", "AbortError");

        var request = new PushSubscriptionRequest(record, userVisibleOnly, key, CreatePublicKey(), RandomNumberGenerator.GetBytes(16));
        _ = SubscribeToServiceAsync(subscribe, options, request, promise);
    }

    private async Task SubscribeToServiceAsync(Func<CallbackContext, PushSubscriptionRequest, Task<string>> subscribe, PushOptions options, PushSubscriptionRequest request, TaskCompletionSource<PushSubscription> promise)
    {
        var global = _registration.Global;
        string endpoint;
        try
        {
            endpoint = await subscribe(CallbackContext.For(global), request).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The failure of the push service is reported to the script
        catch (Exception ex)
#pragma warning restore CA1031
        {
            global.QueueGlobalTask(() => promise.TrySetException(new DomException("The push service failed: " + ex.Message, "AbortError")));
            return;
        }

        global.QueueGlobalTask(() =>
        {
            var record = _registration.Record;
            var subscription = new PushSubscriptionRecord(request, endpoint, options);
            bool isUnregistered;
            PushSubscriptionRecord? current;
            lock (record.Registry.Lock)
            {
                isUnregistered = record.IsUnregistered;
                current = record.PushSubscription;
                if (!isUnregistered && current is null)
                {
                    record.PushSubscription = subscription;
                }
            }

            if (!isUnregistered && current is null)
            {
                promise.TrySetResult(new PushSubscription(_registration, subscription));
                return;
            }

            // The subscription of the push service is not used: the registration was unregistered meanwhile, or another call
            // subscribed first
            options.Unsubscribe?.Invoke(request);
            if (isUnregistered)
            {
                promise.TrySetException(new DomException("The service worker registration is unregistered", "AbortError"));
            }
            else if (current!.Request.UserVisibleOnly != request.UserVisibleOnly || !HasKey(current.Request, request.ApplicationServerKey?.ToArray()))
            {
                promise.TrySetException(DomException.InvalidState("The registration has a push subscription with other options"));
            }
            else
            {
                promise.TrySetResult(new PushSubscription(_registration, current));
            }
        });
    }

    private static byte[] CreatePublicKey()
    {
        if (OperatingSystem.IsBrowser())
            throw new DomException("The P-256 keys are not supported on this platform", "AbortError");

        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var point = ecdh.ExportParameters(includePrivateParameters: false).Q;
        return [0x04, .. point.X!, .. point.Y!];
    }

    private static bool HasKey(PushSubscriptionRequest request, byte[]? key)
        => request.ApplicationServerKey is { } current ? key is not null && current.Span.SequenceEqual(key) : key is null;

    /// <summary>Returns the current push subscription of the registration, or null (https://w3c.github.io/push-api/#dom-pushmanager-getsubscription).</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmanager-getsubscription"/>
    [IdlMember("getSubscription", "https://w3c.github.io/push-api/#dom-pushmanager-getsubscription")]
    public Task<PushSubscription?> GetSubscription()
    {
        var promise = new TaskCompletionSource<PushSubscription?>();
        _registration.Global.QueueGlobalTask(() =>
        {
            PushSubscriptionRecord? current;
            lock (_registration.Record.Registry.Lock)
            {
                current = _registration.Record.PushSubscription;
            }

            promise.TrySetResult(current is null ? null : new PushSubscription(_registration, current));
        });
        return promise.Task;
    }

    /// <summary>Returns the state of the permission to receive push messages (https://w3c.github.io/push-api/#dom-pushmanager-permissionstate).</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmanager-permissionstate"/>
    [IdlMember("permissionState", "https://w3c.github.io/push-api/#dom-pushmanager-permissionstate")]
    public Task<PermissionState> PermissionState(PushSubscriptionOptionsInit? options = null)
    {
        _ = options;
        var promise = new TaskCompletionSource<PermissionState>();
        _registration.Global.QueueGlobalTask(() => promise.TrySetResult(Notification.GetPermissionState(_registration.Global)));
        return promise.Task;
    }

    /// <summary>
    /// Deactivates the push subscription of a registration (https://w3c.github.io/push-api/#dfn-deactivated); returns false when
    /// it has none, or another one than <paramref name="expected"/>.
    /// </summary>
    internal static bool Deactivate(ServiceWorkerRegistrationRecord registration, PushSubscriptionRecord? expected = null)
    {
        PushSubscriptionRecord? current;
        lock (registration.Registry.Lock)
        {
            current = registration.PushSubscription;
            if (current is null || (expected is not null && !ReferenceEquals(expected, current)))
                return false;

            registration.PushSubscription = null;
        }

        current.Options.Unsubscribe?.Invoke(current.Request);
        return true;
    }

    /// <summary>
    /// Returns the bytes of the <c>applicationServerKey</c> member, or null: a string is decoded as base64url, and the bytes
    /// must describe "a valid point on the P-256 curve".
    /// </summary>
    internal static byte[]? GetApplicationServerKey(object? value)
    {
        byte[] bytes;
        switch (value)
        {
            case null:
                return null;

            case string text:
                // (the base64url encoding of RFC 7515 has no padding and no whitespace; Base64Url also accepts '%', the URL
                // encoding of the padding character '=')
                if (text.AsSpan().ContainsAny("=% \t\r\n") || !Base64Url.IsValid(text))
                    throw new DomException("The application server key is not a valid base64url string", "InvalidCharacterError");

                bytes = Base64Url.DecodeFromChars(text);
                break;

            case JsBufferSource source:
                bytes = source.Bytes.ToArray();
                break;

            case byte[] array:
                bytes = [.. array];
                break;

            default:
                throw new ArgumentException("The application server key must be a byte array or a string.", nameof(value));
        }

        if (!IsPointOfP256(bytes))
            throw new DomException("The application server key is not a point of the P-256 curve", "InvalidAccessError");

        return bytes;
    }

    /// <summary>Whether the bytes are an uncompressed point (0x04, x, y) that satisfies the equation of the P-256 curve: y² = x³ - 3x + b (mod p).</summary>
    private static bool IsPointOfP256(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 65 || bytes[0] != 0x04)
            return false;

        var x = new BigInteger(bytes.Slice(1, 32), isUnsigned: true, isBigEndian: true);
        var y = new BigInteger(bytes.Slice(33, 32), isUnsigned: true, isBigEndian: true);
        if (x >= P256Prime || y >= P256Prime)
            return false;

        return (((y * y) - ((x * x * x) - (3 * x) + P256B)) % P256Prime).IsZero;
    }
}

/// <summary>The options of a push subscription (https://w3c.github.io/push-api/#pushsubscriptionoptions-interface).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionoptions"/>
[IdlInterface("PushSubscriptionOptions", "https://w3c.github.io/push-api/#dom-pushsubscriptionoptions")]
public sealed class PushSubscriptionOptions
{
    private readonly PushSubscriptionRequest _request;

    internal PushSubscriptionOptions(PushSubscriptionRequest request) => _request = request;

    /// <summary>Gets whether each push message has an effect that the user sees.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionoptions-uservisibleonly"/>
    [IdlMember("userVisibleOnly", "https://w3c.github.io/push-api/#dom-pushsubscriptionoptions-uservisibleonly")]
    public bool UserVisibleOnly => _request.UserVisibleOnly;

    /// <summary>Gets the public key of the application server, or null.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionoptions-applicationserverkey"/>
    [IdlMember("applicationServerKey", "https://w3c.github.io/push-api/#dom-pushsubscriptionoptions-applicationserverkey")]
    public object? ApplicationServerKey => field ??= _request.ApplicationServerKey is { } key ? new JsBufferSource(JsBufferKind.ArrayBuffer, key.ToArray()) : null;
}

/// <summary>A push subscription of a service worker registration (https://w3c.github.io/push-api/#pushsubscription-interface).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscription"/>
[IdlInterface("PushSubscription", "https://w3c.github.io/push-api/#dom-pushsubscription")]
public sealed class PushSubscription
{
    private readonly ServiceWorkerRegistration _registration;
    private readonly PushSubscriptionRecord _record;

    internal PushSubscription(ServiceWorkerRegistration registration, PushSubscriptionRecord record)
    {
        _registration = registration;
        _record = record;
    }

    /// <summary>Gets the URL where the application server sends the push messages.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscription-endpoint"/>
    [IdlMember("endpoint", "https://w3c.github.io/push-api/#dom-pushsubscription-endpoint")]
    public string Endpoint => _record.Endpoint;

    /// <summary>Gets the expiration time of the subscription: null, the subscriptions do not expire.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscription-expirationtime"/>
    [IdlMember("expirationTime", "https://w3c.github.io/push-api/#dom-pushsubscription-expirationtime")]
    public double? ExpirationTime { get; }

    /// <summary>Gets the options of the subscription.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscription-options"/>
    [IdlMember("options", "https://w3c.github.io/push-api/#dom-pushsubscription-options")]
    public PushSubscriptionOptions Options => field ??= new PushSubscriptionOptions(_record.Request);

    /// <summary>Returns a key of the subscription (https://w3c.github.io/push-api/#dom-pushsubscription-getkey).</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscription-getkey"/>
    [IdlMember("getKey", "https://w3c.github.io/push-api/#dom-pushsubscription-getkey")]
    public byte[]? GetKey(PushEncryptionKeyName name)
        => name switch
        {
            PushEncryptionKeyName.P256dh => _record.Request.P256dh.ToArray(),
            PushEncryptionKeyName.Auth => _record.Request.Auth.ToArray(),
            _ => null,
        };

    /// <summary>Deactivates the subscription, and returns whether it was active (https://w3c.github.io/push-api/#dom-pushsubscription-unsubscribe).</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscription-unsubscribe"/>
    [IdlMember("unsubscribe", "https://w3c.github.io/push-api/#dom-pushsubscription-unsubscribe")]
    public Task<bool> Unsubscribe()
    {
        var promise = new TaskCompletionSource<bool>();
        _registration.Global.QueueGlobalTask(() => promise.TrySetResult(PushManager.Deactivate(_registration.Record, _record)));
        return promise.Task;
    }

    /// <summary>Returns the JSON representation of the subscription, which the application server needs to send push messages (https://w3c.github.io/push-api/#dom-pushsubscription-tojson).</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscription-tojson"/>
    [IdlMember("toJSON", "https://w3c.github.io/push-api/#dom-pushsubscription-tojson")]
    public PushSubscriptionJson ToJson() => new()
    {
        Endpoint = Endpoint,
        ExpirationTime = ExpirationTime,
        Keys = new PushSubscriptionKeys
        {
            P256dh = Base64Url.EncodeToString(_record.Request.P256dh.Span),
            Auth = Base64Url.EncodeToString(_record.Request.Auth.Span),
        },
    };
}

/// <summary>The keys of a <see cref="PushSubscriptionJson"/>, as base64url strings (https://w3c.github.io/push-api/#dom-pushsubscriptionkeys).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionkeys"/>
[IdlInterface("PushSubscriptionKeys", "https://w3c.github.io/push-api/#dom-pushsubscriptionkeys")]
public sealed class PushSubscriptionKeys
{
    /// <summary>Gets the P-256 ECDH public key.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionkeys-p256dh"/>
    [IdlMember("p256dh", "https://w3c.github.io/push-api/#dom-pushsubscriptionkeys-p256dh")]
    public string? P256dh { get; init; }

    /// <summary>Gets the authentication secret.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionkeys-auth"/>
    [IdlMember("auth", "https://w3c.github.io/push-api/#dom-pushsubscriptionkeys-auth")]
    public string? Auth { get; init; }
}

/// <summary>The JSON representation of a push subscription (https://w3c.github.io/push-api/#dom-pushsubscriptionjson).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionjson"/>
[IdlInterface("PushSubscriptionJSON", "https://w3c.github.io/push-api/#dom-pushsubscriptionjson")]
public sealed class PushSubscriptionJson
{
    /// <summary>Gets the URL where the application server sends the push messages.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionjson-endpoint"/>
    [IdlMember("endpoint", "https://w3c.github.io/push-api/#dom-pushsubscriptionjson-endpoint")]
    public string? Endpoint { get; init; }

    /// <summary>Gets the expiration time of the subscription, or null.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionjson-expirationtime"/>
    [IdlMember("expirationTime", "https://w3c.github.io/push-api/#dom-pushsubscriptionjson-expirationtime")]
    public double? ExpirationTime { get; init; }

    /// <summary>Gets the keys of the subscription.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionjson-keys"/>
    [IdlMember("keys", "https://w3c.github.io/push-api/#dom-pushsubscriptionjson-keys")]
    public PushSubscriptionKeys? Keys { get; init; }
}

/// <summary>The content of a push message (https://w3c.github.io/push-api/#pushmessagedata-interface).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushmessagedata"/>
[IdlInterface("PushMessageData", "https://w3c.github.io/push-api/#dom-pushmessagedata")]
public sealed class PushMessageData
{
    private readonly GlobalScope? _global;
    private readonly byte[] _bytes;

    internal PushMessageData(GlobalScope? global, byte[] bytes)
    {
        _global = global;
        _bytes = bytes;
    }

    /// <summary>Returns the bytes of the message, in a new <c>ArrayBuffer</c>.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmessagedata-arraybuffer"/>
    [IdlMember("arrayBuffer", "https://w3c.github.io/push-api/#dom-pushmessagedata-arraybuffer")]
    public byte[] ArrayBuffer() => [.. _bytes];

    /// <summary>Returns the bytes of the message, in a new <c>Blob</c>.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmessagedata-blob"/>
    [IdlMember("blob", "https://w3c.github.io/push-api/#dom-pushmessagedata-blob")]
    public Blob Blob() => new([.. _bytes]);

    /// <summary>Returns the bytes of the message, in a new <c>Uint8Array</c>.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmessagedata-bytes"/>
    [IdlMember("bytes", "https://w3c.github.io/push-api/#dom-pushmessagedata-bytes")]
    public byte[] Bytes() => [.. _bytes];

    /// <summary>Returns the value of the message, parsed as JSON.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmessagedata-json"/>
    [IdlMember("json", "https://w3c.github.io/push-api/#dom-pushmessagedata-json")]
    public object? Json() => _global?.ScriptEngine is { } engine ? engine.ParseJson(_global, Text(), out _) : DotNetJson.Parse(Text(), out _);

    /// <summary>Returns the text of the message (UTF-8, without its byte order mark).</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmessagedata-text"/>
    [IdlMember("text", "https://w3c.github.io/push-api/#dom-pushmessagedata-text")]
    public string Text() => Encoding.UTF8.GetString(_bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? _bytes.AsSpan(3) : _bytes);
}

/// <summary>The initialization dictionary of a <see cref="PushEvent"/> (https://w3c.github.io/push-api/#dom-pusheventinit).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pusheventinit"/>
[IdlInterface("PushEventInit", "https://w3c.github.io/push-api/#dom-pusheventinit")]
public sealed class PushEventInit : ExtendableEventInit
{
    /// <summary>Gets the content of the message (a <c>byte[]</c> or a string), or null.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pusheventinit-data"/>
    [IdlMember("data", "https://w3c.github.io/push-api/#dom-pusheventinit-data")]
    public object? Data { get; init; }
}

/// <summary>The <c>push</c> event of a service worker: a push message was received (https://w3c.github.io/push-api/#the-pushevent-interface).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushevent"/>
[IdlInterface("PushEvent", "https://w3c.github.io/push-api/#dom-pushevent")]
public sealed class PushEvent : ExtendableEvent
{
    /// <summary>Creates a push event.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushevent-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/push-api/#dom-pushevent-constructor")]
    public PushEvent(string type, PushEventInit? eventInitDict = null)
        : base(type, eventInitDict)
    {
        var bytes = eventInitDict?.Data switch
        {
            null => null,
            string text => Encoding.UTF8.GetBytes(text),
            JsBufferSource source => source.Bytes.ToArray(),
            byte[] array => [.. array],
            _ => throw new ArgumentException("The data must be a byte array or a string.", nameof(eventInitDict)),
        };
        Data = bytes is null ? null : new PushMessageData(GlobalScope.Current, bytes);
    }

    internal PushEvent(GlobalScope global, byte[]? data)
        : base("push")
        => Data = data is null ? null : new PushMessageData(global, data);

    /// <summary>Gets the content of the message, or null when it has none.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushevent-data"/>
    [IdlMember("data", "https://w3c.github.io/push-api/#dom-pushevent-data")]
    public PushMessageData? Data { get; }
}

/// <summary>The initialization dictionary of a <see cref="PushSubscriptionChangeEvent"/> (https://w3c.github.io/push-api/#dom-pushsubscriptionchangeeventinit).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionchangeeventinit"/>
[IdlInterface("PushSubscriptionChangeEventInit", "https://w3c.github.io/push-api/#dom-pushsubscriptionchangeeventinit")]
public sealed class PushSubscriptionChangeEventInit : ExtendableEventInit
{
    /// <summary>Gets the new subscription, or null.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionchangeeventinit-newsubscription"/>
    [IdlMember("newSubscription", "https://w3c.github.io/push-api/#dom-pushsubscriptionchangeeventinit-newsubscription")]
    public PushSubscription? NewSubscription { get; init; }

    /// <summary>Gets the old subscription, or null.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionchangeeventinit-oldsubscription"/>
    [IdlMember("oldSubscription", "https://w3c.github.io/push-api/#dom-pushsubscriptionchangeeventinit-oldsubscription")]
    public PushSubscription? OldSubscription { get; init; }
}

/// <summary>The <c>pushsubscriptionchange</c> event of a service worker (https://w3c.github.io/push-api/#the-pushsubscriptionchangeevent-interface).</summary>
/// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionchangeevent"/>
[IdlInterface("PushSubscriptionChangeEvent", "https://w3c.github.io/push-api/#dom-pushsubscriptionchangeevent")]
public sealed class PushSubscriptionChangeEvent : ExtendableEvent
{
    /// <summary>Creates a push subscription change event.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionchangeevent-constructor"/>
    [IdlMember("constructor", "https://w3c.github.io/push-api/#dom-pushsubscriptionchangeevent-constructor")]
    public PushSubscriptionChangeEvent(string type, PushSubscriptionChangeEventInit? eventInitDict = null)
        : base(type, eventInitDict)
    {
        NewSubscription = eventInitDict?.NewSubscription;
        OldSubscription = eventInitDict?.OldSubscription;
    }

    /// <summary>Gets the new subscription, or null.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionchangeevent-newsubscription"/>
    [IdlMember("newSubscription", "https://w3c.github.io/push-api/#dom-pushsubscriptionchangeevent-newsubscription")]
    public PushSubscription? NewSubscription { get; }

    /// <summary>Gets the old subscription, or null.</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushsubscriptionchangeevent-oldsubscription"/>
    [IdlMember("oldSubscription", "https://w3c.github.io/push-api/#dom-pushsubscriptionchangeevent-oldsubscription")]
    public PushSubscription? OldSubscription { get; }
}

public sealed partial class ServiceWorkerRegistration
{
    /// <summary>Gets the push subscriptions of the registration (https://w3c.github.io/push-api/#dom-pushmanagerattribute-pushmanager).</summary>
    /// <seealso href="https://w3c.github.io/push-api/#dom-pushmanagerattribute-pushmanager"/>
    [IdlMember("pushManager", "https://w3c.github.io/push-api/#dom-pushmanagerattribute-pushmanager")]
    public PushManager PushManager => field ??= new PushManager(this);
}
