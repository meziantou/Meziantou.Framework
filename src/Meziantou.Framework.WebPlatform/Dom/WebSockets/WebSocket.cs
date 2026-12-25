using System.Buffers;
using System.Collections;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;
using NetWebSocket = System.Net.WebSockets.WebSocket;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// A WebSocket connection (https://websockets.spec.whatwg.org/#the-websocket-interface): a two-way communication with a
/// server, established by an opening handshake that is fetched as specified (cookies, <c>Origin</c>, mixed content, bad
/// ports...), whose connection is opened by <see cref="DocumentLoader.ConnectWebSocketAsync"/>. The frames of the WebSocket
/// protocol (https://www.rfc-editor.org/rfc/rfc6455) are read and written by <see cref="NetWebSocket"/>, with the
/// permessage-deflate extension when the server accepts it.
/// </summary>
/// <remarks>
/// <para>
/// The relevant global object of the WebSocket is the current global object when it is created (the window or the worker
/// of the script that creates it): its events are fired by tasks of its event loop. A WebSocket created without current
/// global object cannot connect: its <see cref="ReadyState"/> is <see cref="Closed"/>.
/// </para>
/// <para>
/// A received message is limited to <see cref="MaxMessageLength"/> bytes (once decompressed): a longer message fails the
/// connection.
/// </para>
/// <para>
/// A WebSocket that is connecting or closing is an asynchronous operation of its event loop (see
/// <see cref="DomEventLoop.RunUntilIdleAsync"/>), as are the messages that are being sent. An open connection that waits
/// for messages is not: <see cref="DomEventLoop.RunUntilIdleAsync"/> does not wait for the next message. The WebSockets of
/// a document are closed when the document is unloaded, with the <c>1001</c> (going away) status code, and so are the
/// WebSockets of a worker when it ends.
/// </para>
/// </remarks>
/// <seealso href="https://websockets.spec.whatwg.org/#websocket"/>
[IdlInterface("WebSocket", "https://websockets.spec.whatwg.org/#websocket")]
#pragma warning disable CA1001 // The fetch controller and the connection are disposed when the connection is closed
public sealed class WebSocket : EventTarget
#pragma warning restore CA1001
{
    /// <summary>
    /// The maximum length of a received message, once decompressed (256 MiB, as <see cref="DocumentLoader.DefaultMaxResponseBodyLength"/>):
    /// a longer message fails the connection.
    /// </summary>
    [NotInIdl("The limit of the received messages")]
    public const int MaxMessageLength = 256 * 1024 * 1024;

    private const int ReceiveBufferSize = 16 * 1024;

    // The received messages whose task has not run yet: beyond this size, the connection is not read until their tasks run
    // (the server stops sending when the buffers of the connection are full), and the fixed size counted for each message
    private const long MaxQueuedMessageBytes = 64 * 1024 * 1024;
    private const int QueuedMessageOverhead = 256;

    /// <summary>The WebSockets of each global object that are not closed, for the unloading document cleanup steps.</summary>
    private static readonly ConditionalWeakTable<GlobalScope, List<WebSocket>> ActiveWebSockets = [];

    /// <summary>The state of a WebSocket whose connection has not yet been established.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-connecting"/>
    [IdlMember("CONNECTING", "https://websockets.spec.whatwg.org/#dom-websocket-connecting")]
    public const ushort Connecting = 0;

    /// <summary>The state of a WebSocket whose connection is established: the messages can be sent and received.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-open"/>
    [IdlMember("OPEN", "https://websockets.spec.whatwg.org/#dom-websocket-open")]
    public const ushort Open = 1;

    /// <summary>The state of a WebSocket whose closing handshake was started, or whose <see cref="Close"/> method was called.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-closing"/>
    [IdlMember("CLOSING", "https://websockets.spec.whatwg.org/#dom-websocket-closing")]
    public const ushort Closing = 2;

    /// <summary>The state of a WebSocket whose connection is closed or could not be opened.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-closed"/>
    [IdlMember("CLOSED", "https://websockets.spec.whatwg.org/#dom-websocket-closed")]
    public const ushort Closed = 3;

    private readonly GlobalScope? _global;
    private readonly DomEventLoop? _eventLoop;
    private readonly UrlRecord _url;
    private readonly string[] _protocols;
    private readonly Queue<OutgoingMessage> _sendQueue = new();

    // The WebSocket of a WebSocketStream: its messages are received one at a time, when the readable stream asks for one
    private readonly bool _isStream;
    private readonly SemaphoreSlim? _receivePermits;
    private volatile bool _receiveGateOpen;
    private IWebSocketReceiveFlowControl? _flowControl;
    private readonly Lock _queuedMessagesLock = new();
    private long _queuedMessageBytes;
    private TaskCompletionSource? _queuedMessagesDrained;
    private OutgoingMessage? _inFlightMessage;
    private CancellationTokenSource? _fetchController;
    private FetchRequest? _request;
    private ConnectingQueue? _connectingQueue;
    private bool _holdsConnectingSlot;
    private string? _key;
    private NetWebSocket? _connection;
    private Stream? _rawConnection;
    private WebSocketFrameObserver? _frameObserver;
    private bool _holdsOperation;

    // The state of the WebSocket protocol (https://www.rfc-editor.org/rfc/rfc6455), which changes in parallel with the ready
    // state: the ready state changes in the tasks queued for the scripts
    private bool _isEstablished;
    private bool _closingHandshakeStarted;
    private bool _closeFrameSent;
    private bool _closeFrameReceived;
    private bool _isSending;
    private bool _isConnectionClosed;
    private bool _failed;
    private ushort _receivedCloseCode;
    private string _receivedCloseReason = "";

    /// <summary>
    /// Creates a WebSocket and starts to establish its connection (https://websockets.spec.whatwg.org/#dom-websocket-websocket).
    /// </summary>
    /// <param name="url">
    /// The URL of the server: a <c>ws:</c> or <c>wss:</c> URL (an <c>http:</c> or <c>https:</c> URL is converted), possibly
    /// relative to the API base URL of the relevant global object, without fragment.
    /// </param>
    /// <param name="protocols">
    /// The subprotocols the server can select: null (none), a string, or a sequence of strings (e.g. a <see cref="string"/>
    /// array). The connection fails when the server does not select one of them.
    /// </param>
    /// <exception cref="DomException">
    /// A <c>SyntaxError</c> when the URL is not valid, has another scheme or a fragment, or when a subprotocol is not a valid
    /// token or appears twice (ASCII case-insensitively).
    /// </exception>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-websocket"/>
    [IdlMember("constructor", "https://websockets.spec.whatwg.org/#dom-websocket-websocket")]
    public WebSocket(string url, object? protocols = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        _global = RelevantGlobal;
        _eventLoop = _global?.EventLoop;

        // Steps 1 to 9: the URL record and the subprotocols
        _url = ParseUrl(url, _global);
        _protocols = GetProtocols(protocols);

        // Step 12: the connection is established in parallel
        Establish();
    }

    /// <summary>
    /// Creates the WebSocket of a <see cref="WebSocketStream"/> (https://whatpr.org/websockets/48.html#the-websocketstream-interface):
    /// its URL and its subprotocols are validated, its messages are received when <see cref="ReleaseBackpressure"/> allows it,
    /// and a Close frame received while a message is being sent closes the connection abnormally.
    /// </summary>
    internal WebSocket(UrlRecord url, string[] protocols)
    {
        _global = RelevantGlobal;
        _eventLoop = _global?.EventLoop;
        _url = url;
        _protocols = protocols;
        _isStream = true;
        _receivePermits = new SemaphoreSlim(1, 1);
        BinaryType = BinaryType.ArrayBuffer;
        Establish();
    }

    /// <summary>The URL of the constructor (https://websockets.spec.whatwg.org/#dom-websocket-websocket, steps 1 to 7).</summary>
    /// <exception cref="DomException">A <c>SyntaxError</c> when the URL is not valid, has another scheme or a fragment.</exception>
    internal static UrlRecord ParseUrl(string url, GlobalScope? global)
    {
        var urlRecord = UrlParser.Parse(url, global?.ApiBaseUrl) ?? throw DomException.Syntax("The URL is not valid: " + url);
        if (urlRecord.Scheme == "http")
        {
            urlRecord.Scheme = "ws";
        }
        else if (urlRecord.Scheme == "https")
        {
            urlRecord.Scheme = "wss";
        }

        if (urlRecord.Scheme is not ("ws" or "wss"))
            throw DomException.Syntax("The URL scheme must be 'ws' or 'wss': " + url);

        if (urlRecord.Fragment is not null)
            throw DomException.Syntax("The URL of a WebSocket must not have a fragment: " + url);

        return urlRecord;
    }

    /// <summary>Gets the URL of the WebSocket, serialized (https://websockets.spec.whatwg.org/#dom-websocket-url).</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-url"/>
    [IdlMember("url", "https://websockets.spec.whatwg.org/#dom-websocket-url")]
    public string Url => _url.Serialize();

    /// <summary>
    /// Gets the state of the connection (https://websockets.spec.whatwg.org/#dom-websocket-readystate):
    /// <see cref="Connecting"/>, <see cref="Open"/>, <see cref="Closing"/> or <see cref="Closed"/>.
    /// </summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-readystate"/>
    [IdlMember("readyState", "https://websockets.spec.whatwg.org/#dom-websocket-readystate")]
    public ushort ReadyState { get; private set; }

    /// <summary>
    /// Gets the number of bytes of the messages queued by <see cref="Send(object)"/> that were not yet transmitted to the
    /// network as of the last task (https://websockets.spec.whatwg.org/#dom-websocket-bufferedamount). It only increases
    /// once the connection is closed.
    /// </summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-bufferedamount"/>
    [IdlMember("bufferedAmount", "https://websockets.spec.whatwg.org/#dom-websocket-bufferedamount")]
    public ulong BufferedAmount { get; private set; }

    /// <summary>Gets the extensions selected by the server (the <c>Sec-WebSocket-Extensions</c> header of its response), or the empty string.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-extensions"/>
    [IdlMember("extensions", "https://websockets.spec.whatwg.org/#dom-websocket-extensions")]
    public string Extensions { get; private set; } = "";

    /// <summary>Gets the subprotocol selected by the server (the <c>Sec-WebSocket-Protocol</c> header of its response), or the empty string.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-protocol"/>
    [IdlMember("protocol", "https://websockets.spec.whatwg.org/#dom-websocket-protocol")]
    public string Protocol { get; private set; } = "";

    /// <summary>Gets or sets how the binary messages are exposed: as a <see cref="Blob"/> (the default) or as a <see cref="byte"/> array (an <c>ArrayBuffer</c>).</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-binarytype"/>
    [IdlMember("binaryType", "https://websockets.spec.whatwg.org/#dom-websocket-binarytype")]
    public BinaryType BinaryType { get; set; }

    /// <summary>Gets or sets the event handler of the <c>open</c> event.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#handler-websocket-onopen"/>
    [IdlMember("onopen", "https://websockets.spec.whatwg.org/#handler-websocket-onopen")]
    public Action<Event>? OnOpen
    {
        get => GetEventHandler("open");
        set => SetEventHandler("open", value);
    }

    /// <summary>Gets or sets the event handler of the <c>error</c> event.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#handler-websocket-onerror"/>
    [IdlMember("onerror", "https://websockets.spec.whatwg.org/#handler-websocket-onerror")]
    public Action<Event>? OnError
    {
        get => GetEventHandler("error");
        set => SetEventHandler("error", value);
    }

    /// <summary>Gets or sets the event handler of the <c>close</c> event.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#handler-websocket-onclose"/>
    [IdlMember("onclose", "https://websockets.spec.whatwg.org/#handler-websocket-onclose")]
    public Action<Event>? OnClose
    {
        get => GetEventHandler("close");
        set => SetEventHandler("close", value);
    }

    /// <summary>Gets or sets the event handler of the <c>message</c> event.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#handler-websocket-onmessage"/>
    [IdlMember("onmessage", "https://websockets.spec.whatwg.org/#handler-websocket-onmessage")]
    public Action<Event>? OnMessage
    {
        get => GetEventHandler("message");
        set => SetEventHandler("message", value);
    }

    /// <summary>
    /// Closes the connection (https://websockets.spec.whatwg.org/#dom-websocket-close): starts the closing handshake, or
    /// fails the connection when it is not established yet.
    /// </summary>
    /// <param name="code">The status code of the Close frame: <c>1000</c> or a code from <c>3000</c> to <c>4999</c>, or null for a Close frame without status code.</param>
    /// <param name="reason">The reason of the Close frame (at most 123 bytes in UTF-8), or null.</param>
    /// <exception cref="DomException">An <c>InvalidAccessError</c> when the code is not valid, or a <c>SyntaxError</c> when the reason is too long.</exception>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-close"/>
    [IdlMember("close", "https://websockets.spec.whatwg.org/#dom-websocket-close")]
    public void Close(ushort? code = null, string? reason = null)
    {
        // Step 1
        if (code is { } value && value != 1000 && value is not (>= 3000 and <= 4999))
            throw new DomException("The close code must be 1000 or between 3000 and 4999", "InvalidAccessError");

        // Step 2
        if (reason is not null)
        {
            reason = InfraString.ToScalarValueString(reason);
            if (Encoding.UTF8.GetByteCount(reason) > 123)
                throw DomException.Syntax("The close reason must not be longer than 123 bytes");
        }

        // Step 3
        if (ReadyState is Closing or Closed)
            return;

        if (!_isEstablished)
        {
            Fail();
        }
        else if (!_closingHandshakeStarted)
        {
            // A Close frame without status code has no reason (the reason requires a code)
            StartClosingHandshake(code, code is null ? null : reason);
        }

        ReadyState = Closing;
        UpdateOperation();
    }

    /// <summary>
    /// Sends a message (https://websockets.spec.whatwg.org/#dom-websocket-send): a text message for a string, a binary message
    /// for a <see cref="Blob"/> or bytes (a <see cref="byte"/> array, a <see cref="ReadOnlyMemory{T}"/> of bytes, or a buffer
    /// source of the script engine). The message is not sent when the closing handshake was started, but
    /// <see cref="BufferedAmount"/> increases anyway.
    /// </summary>
    /// <param name="data">The message.</param>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the connection is not established yet.</exception>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-websocket-send"/>
    [IdlMember("send", "https://websockets.spec.whatwg.org/#dom-websocket-send")]
    public void Send(object? data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (ReadyState == Connecting)
            throw DomException.InvalidState("The WebSocket is not open");

        var (bytes, type) = data switch
        {
            string text => (Encoding.UTF8.GetBytes(InfraString.ToScalarValueString(text)), WebSocketMessageType.Text),
            Blob blob => (blob.Data.ToArray(), WebSocketMessageType.Binary),
            byte[] buffer => (buffer.ToArray(), WebSocketMessageType.Binary),
            ReadOnlyMemory<byte> memory => (memory.ToArray(), WebSocketMessageType.Binary),
            Scripting.JsBufferSource bufferSource => (bufferSource.Bytes.ToArray(), WebSocketMessageType.Binary),
            _ => (Encoding.UTF8.GetBytes(InfraString.ToScalarValueString(data.ToString() ?? "")), WebSocketMessageType.Text),
        };

        BufferedAmount += (ulong)bytes.Length;
        if (_isEstablished && !_closingHandshakeStarted && !_isConnectionClosed)
        {
            _sendQueue.Enqueue(new OutgoingMessage(bytes, type, CloseCode: null, CloseReason: null));
            SendQueuedMessages();
        }
    }

    /// <summary>
    /// Sends a text message (https://websockets.spec.whatwg.org/#dom-websocket-send).
    /// </summary>
    /// <param name="data">The text of the message.</param>
    [NotInIdl("Convenience overload of send(USVString) for .NET callers")]
    public void Send(string data) => Send((object)data);

    /// <summary>
    /// Sends a message of a <see cref="WebSocketStream"/>: <paramref name="completed"/> is called on the event loop with true
    /// once the message is sent (or is not sent because the closing handshake was started), or with false when the connection
    /// is closed before.
    /// </summary>
    internal void SendForStream(byte[] data, WebSocketMessageType type, Action<bool> completed)
    {
        if (_isConnectionClosed)
        {
            completed(false);
            return;
        }

        if (!_isEstablished || _closingHandshakeStarted)
        {
            completed(true);
            return;
        }

        BufferedAmount += (ulong)data.Length;
        _sendQueue.Enqueue(new OutgoingMessage(data, type, CloseCode: null, CloseReason: null) { Completed = completed });
        SendQueuedMessages();
    }

    /// <summary>
    /// https://whatpr.org/websockets/48.html#release-backpressure: the next message of the connection of a
    /// <see cref="WebSocketStream"/> is received from the network.
    /// </summary>
    internal void ReleaseBackpressure()
    {
        if (_receivePermits is { CurrentCount: 0 } permits)
        {
            // The connection is told before the receiving task resumes: the network is read again from now on
            _flowControl?.SetReceivePaused(paused: false);
            permits.Release();
        }
    }

    /// <summary>The status code and the reason of the Close frame received from the server, if any (the WebSocket connection close code of RFC 6455 when the connection is not closed cleanly).</summary>
    internal (ushort Code, string Reason)? ReceivedCloseFrame => _closeFrameReceived ? (_receivedCloseCode, _receivedCloseReason) : null;

    /// <summary>The messages are no longer subject to the backpressure of the readable stream (e.g. the closing handshake was started).</summary>
    private void OpenReceiveGate()
    {
        _receiveGateOpen = true;
        ReleaseBackpressure();
    }

    /// <summary>
    /// The unloading document cleanup steps (https://html.spec.whatwg.org/multipage/document-lifecycle.html#unloading-document-cleanup-steps)
    /// and the end of a worker: makes the WebSockets of a global object disappear.
    /// </summary>
    internal static void MakeDisappear(GlobalScope global)
    {
        if (!ActiveWebSockets.TryGetValue(global, out var webSockets))
            return;

        ActiveWebSockets.Remove(global);
        foreach (var webSocket in webSockets.ToArray())
        {
            webSocket.MakeDisappear();
        }
    }

    /// <summary>Whether a WebSocket of the global object is connecting or open (its closing handshake was not started).</summary>
    internal static bool HasConnectingOrOpenWebSockets(GlobalScope global)
        => ActiveWebSockets.TryGetValue(global, out var webSockets) && webSockets.Exists(webSocket => webSocket.ReadyState is Connecting or Open);

    /// <summary>https://websockets.spec.whatwg.org/#make-disappear</summary>
    private void MakeDisappear()
    {
        if (_isConnectionClosed)
            return;

        if (!_isEstablished)
        {
            Fail();
            return;
        }

        // The events are no longer fired, and the connection is closed once its Close frame is sent: the document goes away
        // (its event loop may stop), so the closing handshake is not completed
        var connection = _connection!;
        var rawConnection = _rawConnection!;
        var sendCloseFrame = !_closingHandshakeStarted || !_closeFrameSent;
        _closingHandshakeStarted = true;
        OpenReceiveGate();
        ClearSendQueue();
        _connection = null;
        _rawConnection = null;
        _isConnectionClosed = true;
        ReadyState = Closed;
        RemoveFromActiveWebSockets();
        UpdateOperation();

        // The task of the Close frame may never run: the peer must not wait for it, as the Close frame may be sent after a message
        _flowControl?.OnCloseFrameProcessed();
        _ = CloseAndDisposeAsync(connection, rawConnection, sendCloseFrame);

        static async Task CloseAndDisposeAsync(NetWebSocket connection, Stream rawConnection, bool sendCloseFrame)
        {
            try
            {
                if (sendCloseFrame)
                {
                    await connection.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "", CancellationToken.None).ConfigureAwait(false);
                }
            }
#pragma warning disable CA1031 // The connection is closed anyway
            catch (Exception)
#pragma warning restore CA1031
            {
            }
            finally
            {
                connection.Dispose();
                await rawConnection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The subprotocols of the constructor (https://websockets.spec.whatwg.org/#dom-websocket-websocket, steps 8 and 9): a
    /// <c>SyntaxError</c> is thrown when one of them is not a token or appears twice.
    /// </summary>
    internal static string[] GetProtocols(object? protocols)
    {
        string[] result = protocols switch
        {
            null => [],
            string protocol => [protocol],
            IEnumerable<string> strings => [.. strings],
            IEnumerable items => [.. items.Cast<object?>().Select(item => item as string ?? Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture) ?? "")],
            _ => [protocols.ToString() ?? ""],
        };

        // The tokens are ASCII, so the ordinal comparison that ignores the case is the ASCII case-insensitive one
        var names = new HashSet<string>(result.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var protocol in result)
        {
            if (!FetchHeaders.IsToken(protocol))
                throw DomException.Syntax("The subprotocol is not valid: " + protocol);

            if (!names.Add(protocol))
                throw DomException.Syntax("The subprotocol is specified more than once: " + protocol);
        }

        return result;
    }

    /// <summary>https://websockets.spec.whatwg.org/#concept-websocket-establish</summary>
    private void Establish()
    {
        if (_global is null || _eventLoop is null)
        {
            // There is no event loop to fire the events: the connection fails silently
            _isConnectionClosed = true;
            ReadyState = Closed;
            return;
        }

        var client = _global.EnvironmentDocument;

        // Step 1: the URL of the request has the http or https scheme
        var requestUrl = _url.Clone();
        requestUrl.Scheme = _url.Scheme == "ws" ? "http" : "https";

        // Steps 2 to 10: the request and the headers of the handshake
        _key = WebSocketHandshake.CreateKey();
        var headers = new List<KeyValuePair<string, string>>
        {
            new("Upgrade", "websocket"),
            new("Connection", "Upgrade"),
            new("Sec-WebSocket-Key", _key),
            new("Sec-WebSocket-Version", "13"),
        };

        if (_protocols.Length > 0)
        {
            headers.Add(new("Sec-WebSocket-Protocol", string.Join(", ", _protocols)));
        }

        headers.Add(new("Sec-WebSocket-Extensions", WebSocketHandshake.PermessageDeflateOffer));
        var request = new FetchRequest(requestUrl)
        {
            HeaderList = headers,
            Client = client,
            Origin = client.SerializeOrigin(),
            Referrer = "no-referrer",
            Mode = RequestMode.WebSocket,
            CredentialsMode = FetchCredentialsMode.Include,
            CacheMode = "no-store",
            RedirectMode = FetchRedirectMode.Error,

            // The credentials of the URL are sent when the server requests them (there is no prompt)
            UseUrlCredentials = requestUrl.IncludesCredentials,
        };

        ActiveWebSockets.GetOrCreateValue(_global).Add(this);
        UpdateOperation();
        _request = request;
        _connectingQueue = ConnectingQueue.Get(client);
        if (_connectingQueue is null || _connectingQueue.Enter(this))
        {
            StartFetch();
        }
    }

    /// <summary>The key of the connections that are established one at a time: the host and the port of the URL.</summary>
    private string ConnectingKey => _url.Host!.Value.Serialized + ":" + (_url.Port >= 0 ? _url.Port : UrlSchemes.GetDefaultPort(_url.Scheme)).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Fetches the opening handshake, once the other connections to the same host are established or have failed.</summary>
    private void StartFetch()
    {
        _holdsConnectingSlot = true;
        if (_isConnectionClosed || _request is not { } request)
        {
            ReleaseConnectingSlot();
            return;
        }

        _request = null;
        _fetchController = new CancellationTokenSource();
        _ = FetchAsync(request, _fetchController.Token);
    }

    /// <summary>The connection is established or has failed: the next connection to the same host can be established.</summary>
    private void ReleaseConnectingSlot()
    {
        if (_holdsConnectingSlot)
        {
            _holdsConnectingSlot = false;
            _connectingQueue?.Exit(this);
        }
        else
        {
            _connectingQueue?.Remove(this);
        }
    }

    private async Task FetchAsync(FetchRequest request, CancellationToken cancellationToken)
    {
        FetchResponse response;
        try
        {
            response = await Fetching.FetchAsync(request, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A failure is a network error
        catch (Exception)
#pragma warning restore CA1031
        {
            response = FetchResponse.NetworkError();
        }

        // The response is processed in another task: the connection is never established during the task that creates the
        // WebSocket (e.g. close() fails a WebSocket that was just created), as the network is in parallel
        var connection = response.Internal.Connection;
        if (_eventLoop!.IsDisposed)
        {
            connection?.Dispose();
            _holdsConnectingSlot = false;
            _connectingQueue?.Exit(this);
            return;
        }

        _eventLoop.QueueTask(() => ProcessResponse(response, connection));
    }

    /// <summary>https://websockets.spec.whatwg.org/#concept-websocket-establish, step 11 (processResponse)</summary>
    private void ProcessResponse(FetchResponse response, Stream? connection)
    {
        _fetchController?.Dispose();
        _fetchController = null;
        ReleaseConnectingSlot();
        if (_isConnectionClosed)
        {
            connection?.Dispose();
            return;
        }

        // Steps 11.1 to 11.3
        var internalResponse = response.Internal;
        if (response.IsNetworkError || internalResponse.Status != 101 || connection is null
            || !WebSocketHandshake.Validate(internalResponse.HeaderList, _key!, _protocols, out var protocol, out var extensions, out var deflateOptions))
        {
            connection?.Dispose();
            Fail();
            return;
        }

        // The WebSocket connection is established (https://websockets.spec.whatwg.org/#feedback-from-the-protocol)
        NetWebSocket webSocket;
#pragma warning disable CA2000 // The connection is disposed when it is closed
        var observer = new WebSocketFrameObserver(connection) { OwnsStream = false };
        try
        {
            webSocket = NetWebSocket.CreateFromStream(observer, new WebSocketCreationOptions
            {
                IsServer = false,
                SubProtocol = protocol.Length == 0 ? null : protocol,

                // The user agent does not send pings (https://websockets.spec.whatwg.org/#ping-and-pong-frames)
                KeepAliveInterval = TimeSpan.Zero,
                DangerousDeflateOptions = deflateOptions,
            });
#pragma warning restore CA2000
        }
#pragma warning disable CA1031 // The connection cannot be used
        catch (Exception)
#pragma warning restore CA1031
        {
            connection.Dispose();
            Fail();
            return;
        }

        _connection = webSocket;
        _rawConnection = connection;
        _frameObserver = observer;
        if (_isStream)
        {
            _flowControl = connection as IWebSocketReceiveFlowControl;
        }

        _isEstablished = true;
        QueueWebSocketTask(() =>
        {
            // close() may have been called since the connection was established: the closing handshake is in progress
            if (ReadyState != Connecting)
                return;

            ReadyState = Open;
            Extensions = extensions;
            Protocol = protocol;
            UpdateOperation();
            FireEvent(new Event("open"));
        });

        // The messages are received after the open task is queued: their tasks run after it
        _ = ReceiveAsync(webSocket, observer);
    }

    /// <summary>
    /// Receives the messages of the connection, in parallel: each message (and the Close frame) is processed by a task of the
    /// event loop (https://websockets.spec.whatwg.org/#feedback-from-the-protocol).
    /// </summary>
    private async Task ReceiveAsync(NetWebSocket webSocket, WebSocketFrameObserver observer)
    {
        var buffer = new byte[ReceiveBufferSize];
        var message = new ArrayBufferWriter<byte>();
        var isMessageStart = true;
        try
        {
            while (true)
            {
                // The WebSocket of a WebSocketStream applies backpressure: a message is received when the readable asks for it
                // (https://whatpr.org/websockets/48.html#apply-backpressure), so the server stops sending when the buffers are full
                if (isMessageStart && _receivePermits is { } permits && !_receiveGateOpen && !await permits.WaitAsync(0).ConfigureAwait(false))
                {
                    _flowControl?.SetReceivePaused(paused: true);
                    await permits.WaitAsync().ConfigureAwait(false);
                    _flowControl?.SetReceivePaused(paused: false);
                }

                var result = await webSocket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None).ConfigureAwait(false);
                isMessageStart = result.EndOfMessage;
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    // A Close frame without status code is reported as a normal closure
                    var status = observer.LastCloseFrameHasStatusCode ? webSocket.CloseStatus : null;
                    var description = webSocket.CloseStatusDescription;
                    _eventLoop!.QueueTask(() =>
                    {
                        // The connection is told once the task has run: the peer may otherwise read a message while the event loop
                        // is sending it, so that its transmission completes synchronously, before this task
                        try
                        {
                            OnCloseFrameReceived(webSocket, status, description);
                        }
                        finally
                        {
                            _flowControl?.OnCloseFrameProcessed();
                        }
                    });
                    return;
                }

                // A message that never ends, or that inflates to more than the limit, fails the connection
                if ((long)message.WrittenCount + result.Count > MaxMessageLength)
                {
                    _eventLoop!.QueueTask(() => OnConnectionError(webSocket, abnormalClosure: false));
                    return;
                }

                message.Write(buffer.AsSpan(0, result.Count));
                if (!result.EndOfMessage)
                    continue;

                var data = message.WrittenSpan.ToArray();
                message.ResetWrittenCount();
                var isText = result.MessageType == WebSocketMessageType.Text;
                var size = data.Length + QueuedMessageOverhead;
                Task? drained;
                lock (_queuedMessagesLock)
                {
                    _queuedMessageBytes += size;
                    drained = _queuedMessageBytes > MaxQueuedMessageBytes ? (_queuedMessagesDrained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task : null;
                }

                QueueWebSocketTask(() =>
                {
                    OnMessageQueueProcessed(size);
                    OnMessageReceived(isText, data);
                });

                // The event loop processes the messages more slowly than they arrive: the connection is read once it catches up
                if (drained is not null)
                {
                    _flowControl?.SetReceivePaused(paused: true);
                    await drained.ConfigureAwait(false);
                    _flowControl?.SetReceivePaused(paused: false);
                    if (_connection != webSocket)
                        return;
                }
            }
        }
#pragma warning disable CA1031 // The errors of the connection close it
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // A connection closed without Close frame (e.g. the server dropped it) is closed abnormally; a protocol error (e.g.
            // an invalid frame, or a text message that is not valid UTF-8) fails the connection
            var abnormal = ex is WebSocketException { WebSocketErrorCode: System.Net.WebSockets.WebSocketError.ConnectionClosedPrematurely } || ex.InnerException is IOException || ex is IOException;
            _eventLoop!.QueueTask(() => OnConnectionError(webSocket, abnormal));
        }
    }

    /// <summary>The task of a received message runs: the connection is read again once half of the queued messages are processed.</summary>
    private void OnMessageQueueProcessed(long size)
    {
        TaskCompletionSource? drained = null;
        lock (_queuedMessagesLock)
        {
            _queuedMessageBytes -= size;
            if (_queuedMessageBytes <= MaxQueuedMessageBytes / 2)
            {
                drained = _queuedMessagesDrained;
                _queuedMessagesDrained = null;
            }
        }

        drained?.TrySetResult();
    }

    /// <summary>https://websockets.spec.whatwg.org/#feedback-from-the-protocol: a WebSocket message has been received.</summary>
    private void OnMessageReceived(bool isText, byte[] data)
    {
        if (ReadyState != Open)
            return;

        object dataForEvent = isText
            ? Encoding.UTF8.GetString(data)
            : BinaryType == BinaryType.ArrayBuffer ? data : new Blob([data]);
        FireEvent(new MessageEvent("message", new MessageEventInit { Data = dataForEvent, Origin = _url.SerializeOrigin() }));
    }

    /// <summary>A Close frame has been received (https://www.rfc-editor.org/rfc/rfc6455#section-5.5.1).</summary>
    private void OnCloseFrameReceived(NetWebSocket webSocket, WebSocketCloseStatus? status, string? description)
    {
        if (!ReferenceEquals(webSocket, _connection) || _isConnectionClosed)
            return;

        _closeFrameReceived = true;
        _receivedCloseCode = status is null or WebSocketCloseStatus.Empty ? (ushort)1005 : (ushort)status.Value;
        _receivedCloseReason = description ?? "";

        // The data of a WebSocketStream that is not sent when the server closes the connection is discarded, as in Chromium:
        // the connection is closed abnormally, with the status code of the server (the write is rejected)
        if (_isStream && (_inFlightMessage is { Type: not WebSocketMessageType.Close } || _sendQueue.Any(message => message.Type != WebSocketMessageType.Close)))
        {
            CloseConnection(_receivedCloseCode, _receivedCloseReason, wasClean: false);
            return;
        }

        // The closing handshake was started by the server: the Close frame is echoed with its status code and its reason, as in
        // the browsers, after the messages that are being sent (https://www.rfc-editor.org/rfc/rfc6455#section-5.5.1)
        if (!_closingHandshakeStarted)
        {
            // https://websockets.spec.whatwg.org/#feedback-from-the-protocol: the closing handshake is started
            QueueWebSocketTask(() =>
            {
                if (ReadyState == Open)
                {
                    ReadyState = Closing;
                    UpdateOperation();
                }
            });
            StartClosingHandshake(status is null or WebSocketCloseStatus.Empty ? null : (ushort)status.Value, description);
        }

        CompleteClosingHandshake();
    }

    private void OnConnectionError(NetWebSocket webSocket, bool abnormalClosure)
    {
        if (!ReferenceEquals(webSocket, _connection) || _isConnectionClosed)
            return;

        if (abnormalClosure)
        {
            CloseConnection(1006, "", wasClean: false);
        }
        else
        {
            Fail();
        }
    }

    /// <summary>
    /// https://www.rfc-editor.org/rfc/rfc6455#section-7.1.2: starts the closing handshake by sending a Close frame, after the
    /// messages that are queued.
    /// </summary>
    private void StartClosingHandshake(ushort? code, string? reason)
    {
        _closingHandshakeStarted = true;
        OpenReceiveGate();
        _sendQueue.Enqueue(new OutgoingMessage([], WebSocketMessageType.Close, code, reason));
        SendQueuedMessages();
    }

    /// <summary>The closing handshake is complete once a Close frame has been sent and received: the connection is closed cleanly.</summary>
    private void CompleteClosingHandshake()
    {
        if (_closeFrameSent && _closeFrameReceived && !_isConnectionClosed)
        {
            CloseConnection(_receivedCloseCode, _receivedCloseReason, wasClean: true);
        }
    }

    /// <summary>
    /// Sends the queued messages, one at a time. A message whose transmission completes synchronously is followed by the
    /// next one; otherwise, the next message is sent by a task queued when the transmission completes.
    /// </summary>
    private void SendQueuedMessages()
    {
        while (!_isSending && !_isConnectionClosed && _connection is { } connection && _sendQueue.TryDequeue(out var message))
        {
            // bufferedAmount is the amount that was not transmitted as of the last time the event loop reached step 1: it decreases
            // in a task, queued before the message is handed to the connection. The task of a message received in reply (e.g.
            // the echo of the message) is queued after it, whichever thread observes the end of the transmission or the reply first.
            var length = (ulong)message.Data.Length;
            var handedToConnection = true;
            if (length > 0)
            {
                _eventLoop!.QueueTask(() =>
                {
                    if (handedToConnection)
                    {
                        BufferedAmount -= length;
                    }
                });
            }

            ValueTask transmission;
            try
            {
                if (message.Type != WebSocketMessageType.Close)
                {
                    transmission = connection.SendAsync(message.Data.AsMemory(), message.Type, endOfMessage: true, CancellationToken.None);
                }
                else if (message.CloseCode is { } code)
                {
                    transmission = new ValueTask(connection.CloseOutputAsync((WebSocketCloseStatus)code, message.CloseReason ?? "", CancellationToken.None));
                }
                else
                {
                    // A Close frame without body (https://websockets.spec.whatwg.org/#dom-websocket-close, step 3)
                    _frameObserver!.WriteNextCloseFrameWithoutStatusCode = true;
                    transmission = new ValueTask(connection.CloseOutputAsync(WebSocketCloseStatus.Empty, statusDescription: null, CancellationToken.None));
                }
            }
#pragma warning disable CA1031 // A failure of the connection fails it
            catch (Exception)
#pragma warning restore CA1031
            {
                handedToConnection = false;
                Fail();
                return;
            }

            if (transmission.IsCompleted)
            {
                OnMessageTransmitted(connection, message, transmission.IsCompletedSuccessfully);
                continue;
            }

            _isSending = true;
            _inFlightMessage = message;
            UpdateOperation();
            _ = WaitForTransmissionAsync(connection, message, transmission);
        }
    }

    private async Task WaitForTransmissionAsync(NetWebSocket connection, OutgoingMessage message, ValueTask transmission)
    {
        var succeeded = true;
        try
        {
            await transmission.ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A failure of the connection fails it
        catch (Exception)
#pragma warning restore CA1031
        {
            succeeded = false;
        }

        _eventLoop!.QueueTask(() =>
        {
            _isSending = false;
            _inFlightMessage = null;
            OnMessageTransmitted(connection, message, succeeded);
            SendQueuedMessages();
            UpdateOperation();
        });
    }

    /// <param name="connection">The connection that transmitted the message.</param>
    /// <param name="message">The message.</param>
    /// <param name="succeeded">Whether the transmission succeeded.</param>
    private void OnMessageTransmitted(NetWebSocket connection, OutgoingMessage message, bool succeeded)
    {
        if (!ReferenceEquals(connection, _connection) || _isConnectionClosed)
        {
            message.Complete(false);
            return;
        }

        if (!succeeded)
        {
            message.Complete(false);
            Fail();
            return;
        }

        message.Complete(true);
        if (message.Type == WebSocketMessageType.Close)
        {
            _closeFrameSent = true;
            CompleteClosingHandshake();
        }
    }

    /// <summary>The connection is closed: the messages that are queued or being transmitted are not sent.</summary>
    private void ClearSendQueue()
    {
        var inFlightMessage = _inFlightMessage;
        _inFlightMessage = null;
        var messages = _sendQueue.ToArray();
        _sendQueue.Clear();
        inFlightMessage?.Complete(false);
        foreach (var message in messages)
        {
            message.Complete(false);
        }
    }

    /// <summary>https://www.rfc-editor.org/rfc/rfc6455#section-7.1.7: fail the WebSocket connection.</summary>
    private void Fail()
    {
        if (_isConnectionClosed)
            return;

        _failed = true;
        CloseConnection(1006, "", wasClean: false);
    }

    /// <summary>
    /// https://www.rfc-editor.org/rfc/rfc6455#section-7.1.1 (close the WebSocket connection) and
    /// https://websockets.spec.whatwg.org/#feedback-from-the-protocol (the WebSocket connection is closed).
    /// </summary>
    private void CloseConnection(ushort code, string reason, bool wasClean)
    {
        _isConnectionClosed = true;
        OpenReceiveGate();
        ClearSendQueue();
        _request = null;
        ReleaseConnectingSlot();
        if (_fetchController is { } fetchController)
        {
            _fetchController = null;
            fetchController.Cancel();
            fetchController.Dispose();
        }

        RemoveFromActiveWebSockets();
        var failed = _failed;
        void FireCloseEvents()
        {
            if (failed)
            {
                FireEvent(new Event("error"));
            }

            FireEvent(new CloseEvent("close", new CloseEventInit { WasClean = wasClean, Code = code, Reason = reason }));
        }

        _eventLoop!.QueueTask(() =>
        {
            ReadyState = Closed;
            UpdateOperation();

            // The events of a WebSocket closed while its document is in the back/forward cache (e.g. by a pagehide event
            // handler) are fired once the document is restored
            if (_global is Window { Document: { IsInBackForwardCache: true } cachedDocument })
            {
                cachedDocument.DeferTaskUntilReactivated(FireCloseEvents);
                return;
            }

            if (_global is not { CanRunScript: true })
                return;

            FireCloseEvents();
        });

        // The connection is closed once the task is queued
        _connection?.Dispose();
        _rawConnection?.Dispose();
        _connection = null;
        _rawConnection = null;
        _frameObserver = null;

        // The receive loop that waits for the tasks of the queued messages ends
        TaskCompletionSource? drained;
        lock (_queuedMessagesLock)
        {
            drained = _queuedMessagesDrained;
            _queuedMessagesDrained = null;
        }

        drained?.TrySetResult();
    }

    private void RemoveFromActiveWebSockets()
    {
        if (_global is not null && ActiveWebSockets.TryGetValue(_global, out var webSockets))
        {
            webSockets.Remove(this);
        }
    }

    /// <summary>Queues a task of the WebSocket task source, which runs only if the scripts of the relevant global object can run.</summary>
    private void QueueWebSocketTask(Action task) => _global?.QueueGlobalTask(task);

    /// <summary>
    /// The connection is an asynchronous operation of the event loop while it is connecting or closing, or a message is being
    /// transmitted (see <see cref="DomEventLoop.HasPendingOperations"/>).
    /// </summary>
    private void UpdateOperation()
    {
        if (_eventLoop is null)
            return;

        var pending = ReadyState is Connecting or Closing || _isSending;
        if (pending == _holdsOperation)
            return;

        _holdsOperation = pending;
        if (pending)
        {
            _eventLoop.BeginOperation();
        }
        else
        {
            _eventLoop.EndOperation();
        }
    }

    /// <summary>
    /// The connections that are being established (https://www.rfc-editor.org/rfc/rfc6455#section-4.1, item 2 of the client
    /// requirements): there is at most one connection in the CONNECTING state to a host and a port (the host of the URL, which
    /// is not resolved), the other ones wait until it is established or has failed. The queue of a top-level browsing context
    /// is shared by the windows of its browsing context group and by their workers (which run on other threads).
    /// </summary>
    private sealed class ConnectingQueue
    {
        private static readonly ConditionalWeakTable<BrowsingContext, ConnectingQueue> Queues = [];

        private readonly Lock _lock = new();
        private readonly Dictionary<string, List<WebSocket>> _connections = new(StringComparer.Ordinal);

        /// <summary>The queue of the top-level browsing context of a client (a document, or the document of a worker), or null.</summary>
        public static ConnectingQueue? Get(Document client)
        {
            return client.EnvironmentBrowsingContext?.Top is { } top ? Queues.GetValue(top, static _ => new ConnectingQueue()) : null;
        }

        /// <summary>Adds a connection: returns true when it can be established now, otherwise it is started when its turn comes.</summary>
        public bool Enter(WebSocket webSocket)
        {
            lock (_lock)
            {
                if (_connections.TryGetValue(webSocket.ConnectingKey, out var waiting))
                {
                    waiting.Add(webSocket);
                    return false;
                }

                _connections.Add(webSocket.ConnectingKey, []);
                return true;
            }
        }

        /// <summary>The connection being established is established or has failed: the next one is started.</summary>
        public void Exit(WebSocket webSocket)
        {
            while (true)
            {
                WebSocket? next;
                lock (_lock)
                {
                    if (!_connections.TryGetValue(webSocket.ConnectingKey, out var waiting))
                        return;

                    if (waiting.Count == 0)
                    {
                        _connections.Remove(webSocket.ConnectingKey);
                        return;
                    }

                    next = waiting[0];
                    waiting.RemoveAt(0);
                }

                // The connection is started by a task of its event loop; a connection whose event loop ended is skipped
                if (next._eventLoop is { IsDisposed: false } eventLoop)
                {
                    eventLoop.QueueTask(next.StartFetch);
                    return;
                }
            }
        }

        /// <summary>Removes a connection that is waiting for its turn (it was closed).</summary>
        public void Remove(WebSocket webSocket)
        {
            lock (_lock)
            {
                if (_connections.TryGetValue(webSocket.ConnectingKey, out var waiting))
                {
                    waiting.Remove(webSocket);
                }
            }
        }
    }

    /// <summary>A message queued by <see cref="Send(object)"/>, or the Close frame of the closing handshake.</summary>
    private sealed record OutgoingMessage(byte[] Data, WebSocketMessageType Type, ushort? CloseCode, string? CloseReason)
    {
        /// <summary>The callback of a message of a <see cref="WebSocketStream"/>, called once (see <see cref="SendForStream"/>).</summary>
        public Action<bool>? Completed { get; set; }

        public void Complete(bool succeeded)
        {
            var completed = Completed;
            Completed = null;
            completed?.Invoke(succeeded);
        }
    }
}

/// <summary>How the binary messages of a <see cref="WebSocket"/> are exposed (https://websockets.spec.whatwg.org/#enumdef-binarytype).</summary>
/// <seealso href="https://websockets.spec.whatwg.org/#enumdef-binarytype"/>
[IdlInterface("BinaryType", "https://websockets.spec.whatwg.org/#enumdef-binarytype")]
public enum BinaryType
{
    /// <summary>A <see cref="Dom.FileApi.Blob"/>.</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-binarytype-blob"/>
    [IdlMember("blob", "https://websockets.spec.whatwg.org/#dom-binarytype-blob")]
    Blob,

    /// <summary>A <see cref="byte"/> array (an <c>ArrayBuffer</c> in JavaScript).</summary>
    /// <seealso href="https://websockets.spec.whatwg.org/#dom-binarytype-arraybuffer"/>
    [IdlMember("arraybuffer", "https://websockets.spec.whatwg.org/#dom-binarytype-arraybuffer")]
    ArrayBuffer,
}

/// <summary>
/// A connection (<see cref="DocumentResource.Connection"/>) that is told when the WebSocket of a <see cref="WebSocketStream"/>
/// stops reading it because its readable stream is full (backpressure), e.g. so that a test server knows that the bytes it
/// sent are not waiting to be processed.
/// </summary>
internal interface IWebSocketReceiveFlowControl
{
    /// <summary>The WebSocket stops (true) or resumes (false) reading the connection.</summary>
    void SetReceivePaused(bool paused);

    /// <summary>
    /// Called once the task that processes the Close frame of the server has run, or will not (the WebSocket disappeared): the
    /// messages that are being sent no longer change how the connection is closed.
    /// </summary>
    void OnCloseFrameProcessed();
}
