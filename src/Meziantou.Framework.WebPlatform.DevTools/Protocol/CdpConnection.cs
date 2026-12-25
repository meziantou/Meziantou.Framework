using System.Buffers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Meziantou.Framework.WebPlatform.DevTools.Browser;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.DevTools.Protocol;

/// <summary>
/// A connection of a client: it reads the commands, gives them to their session, and sends the responses and the events in
/// the order they are produced. Each connection has its own browser (its browser contexts, targets and sessions).
/// </summary>
internal sealed class CdpConnection : IDisposable
{
    /// <summary>
    /// The size of the messages that wait to be sent from which the connection is closed: a client that does not read its
    /// messages does not make the server keep all of them. It is the size of the send buffer of a DevTools client in Chromium.
    /// </summary>
    internal const long MaxOutgoingSize = 256 * 1024 * 1024;

    /// <summary>The time given to the client to read the messages that remain once the connection is closed.</summary>
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, CdpSession> _sessions = new(StringComparer.Ordinal);
    // The UTF-8 messages to send: the channel owns a buffer once it is written to it, and the writer of the messages disposes it
    // once it is sent, or when the connection is closed before.
    private readonly Channel<PooledBufferWriter> _outgoing = Channel.CreateUnbounded<PooledBufferWriter>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _closed = new();
    private readonly List<Task> _pendingCommands = [];
    private long _outgoingSize;
    private int _isClosed;

    public CdpConnection(DevToolsServerOptions options)
    {
        Options = options;
        Browser = new DevToolsBrowser(this);
        RootSession = new BrowserSession(this, Browser);
    }

    public DevToolsServerOptions Options { get; }

    public DevToolsBrowser Browser { get; }

    public BrowserSession RootSession { get; }

    /// <summary>Gets a token canceled when the connection is closed.</summary>
    public CancellationToken Closed => _closed.Token;

    public bool IsClosed => Volatile.Read(ref _isClosed) != 0;

    /// <summary>Creates an identifier as Chromium does for the targets, the browser contexts and the sessions (32 hexadecimal digits).</summary>
    public static string CreateId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public void AddSession(CdpSession session)
    {
        lock (_sessions)
        {
            _sessions.Add(session.Id!, session);
        }
    }

    public void RemoveSession(CdpSession session)
    {
        lock (_sessions)
        {
            _sessions.Remove(session.Id!);
        }

        session.MarkDetached();
    }

    public CdpSession? FindSession(string? sessionId)
    {
        if (sessionId is null)
            return RootSession;

        lock (_sessions)
        {
            return _sessions.GetValueOrDefault(sessionId);
        }
    }

    public async Task RunAsync(WebSocket webSocket, CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(static state => ((CancellationTokenSource)state!).Cancel(), _closed);

        // The client may never read the remaining messages: sending them must not block the end of the connection. The
        // cancellation of a send aborts the WebSocket.
        using var abort = new CancellationTokenSource();
        using var abortRegistration = abort.Token.Register(static state => ((WebSocket)state!).Abort(), webSocket);
        var writer = WriteMessagesAsync(webSocket, abort.Token);
        try
        {
            await ReadMessagesAsync(webSocket).ConfigureAwait(false);
        }
        finally
        {
            Close();
            abort.CancelAfter(CloseTimeout);
            await writer.ConfigureAwait(false);
            if (webSocket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await webSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }
    }

    private async Task ReadMessagesAsync(WebSocket webSocket)
    {
        var buffer = new ArrayBufferWriter<byte>();
        try
        {
            while (!_closed.IsCancellationRequested)
            {
                buffer.Clear();
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await webSocket.ReceiveAsync(buffer.GetMemory(16 * 1024), _closed.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return;

                    buffer.Advance(result.Count);
                }
                while (!result.EndOfMessage);

                Dispatch(buffer.WrittenMemory);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private async Task WriteMessagesAsync(WebSocket webSocket, CancellationToken abortToken)
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                using (message)
                {
                    Interlocked.Add(ref _outgoingSize, -message.WrittenCount);
                    await webSocket.SendAsync(message.WrittenMemory, WebSocketMessageType.Text, endOfMessage: true, abortToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            Close();
        }

        // The connection is closed, so no message is written anymore: the ones not sent return their buffer to the pool
        while (_outgoing.Reader.TryRead(out var message))
        {
            message.Dispose();
        }
    }

    /// <summary>Dispatches a message of the client: the commands run concurrently (e.g. an evaluation that awaits a promise).</summary>
    internal void Dispatch(ReadOnlyMemory<byte> utf8)
    {
        if (!CdpMessage.TryParse(utf8, out var message, out var id, out var errorCode, out var errorMessage))
        {
            SendError(id, sessionId: null, errorCode, errorMessage!);
            return;
        }

        var session = FindSession(message.SessionId);
        if (session is null)
        {
            SendError(message.Id, message.SessionId, ProtocolException.ServerError, "Session with given id not found.");
            return;
        }

        message = message with { Telemetry = WebPlatformTelemetry.StartDevToolsCommand(message.Method, isSessionCommand: message.SessionId is not null) };
        Task task;
        using (WebPlatformTelemetry.EnterActivity(message.Telemetry.Activity))
        {
            task = DispatchAsync(session, message);
        }

        lock (_pendingCommands)
        {
            _pendingCommands.RemoveAll(t => t.IsCompleted);
            _pendingCommands.Add(task);
        }
    }

    private static Task DispatchAsync(CdpSession session, CdpMessage message)
    {
        // The command starts synchronously: the commands of a session start in order
        return session.DispatchAsync(message);
    }

    /// <summary>
    /// Sends the response of a command. A result that cannot be written (e.g. it is nested too deeply) is an error of the
    /// command: the client always gets a response.
    /// </summary>
    public void Complete(CdpMessage message, JsonObject? result)
    {
        PooledBufferWriter? response = null;
        if (!IsClosed)
        {
            try
            {
#pragma warning disable CA2000 // Send gives the buffer to the channel, or disposes it
                response = Serialize(CreateResponse(message.Id, message.SessionId, result));
#pragma warning restore CA2000
            }
#pragma warning disable CA1031 // The errors of the commands are reported to the client
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Fail(message, new ProtocolException("Failed to convert response to JSON: " + ex.Message, ex));
                return;
            }
        }

        WebPlatformTelemetry.StopDevToolsCommand(message.Telemetry, message.Method, methodExists: true, exception: null);
        if (response is not null)
        {
            Send(response);
        }
    }

    public void Fail(CdpMessage message, Exception exception)
    {
        WebPlatformTelemetry.StopDevToolsCommand(message.Telemetry, message.Method, methodExists: exception is not ProtocolException { Code: ProtocolException.MethodNotFound }, exception);
        switch (exception)
        {
            case ProtocolException protocolException:
                SendError(message.Id, message.SessionId, protocolException.Code, protocolException.Message);
                break;

            case OperationCanceledException when IsClosed:
                break;

            default:
                SendError(message.Id, message.SessionId, ProtocolException.ServerError, exception.Message);
                break;
        }
    }

    private static JsonObject CreateResponse(long id, string? sessionId, JsonObject? result)
    {
        var message = new JsonObject { ["id"] = id, ["result"] = result ?? [] };
        if (sessionId is not null)
        {
            message["sessionId"] = sessionId;
        }

        return message;
    }

    public void SendError(long? id, string? sessionId, int code, string errorMessage)
    {
        var message = new JsonObject();
        if (id is not null)
        {
            message["id"] = id.Value;
        }

        message["error"] = new JsonObject { ["code"] = code, ["message"] = errorMessage };
        if (sessionId is not null)
        {
            message["sessionId"] = sessionId;
        }

        Send(message);
    }

    public void SendEvent(string? sessionId, string method, JsonObject parameters)
    {
        var message = new JsonObject { ["method"] = method, ["params"] = parameters };
        if (sessionId is not null)
        {
            message["sessionId"] = sessionId;
        }

        Send(message);
    }

    private void Send(JsonObject message)
    {
        if (IsClosed)
            return;

#pragma warning disable CA2000 // Send gives the buffer to the channel, or disposes it
        Send(Serialize(message));
#pragma warning restore CA2000
    }

    /// <summary>Queues a message to send: the channel owns the buffer, or the buffer is disposed when the connection is closed.</summary>
    private void Send(PooledBufferWriter buffer)
    {
        // The size is counted before the writer of the messages can read the message. A large message is sent whatever its size:
        // only the messages that wait before it are limited.
        var size = buffer.WrittenCount;
        var waitingSize = Interlocked.Add(ref _outgoingSize, size) - size;
        if (!_outgoing.Writer.TryWrite(buffer))
        {
            buffer.Dispose();
            return;
        }

        if (waitingSize > MaxOutgoingSize)
        {
            Close();
        }
    }

    /// <summary>
    /// Writes a message in UTF-8: the bytes of <c>Encoding.UTF8.GetBytes(message.ToJsonString())</c>, which writes with the same
    /// default options, without the UTF-16 string and its two transcodings (a message can be several MB, e.g. the base64 data of
    /// a screenshot). The caller disposes the buffer.
    /// </summary>
    internal static PooledBufferWriter Serialize(JsonNode message)
    {
        var buffer = new PooledBufferWriter();
        try
        {
            using var writer = new Utf8JsonWriter(buffer);
            message.WriteTo(writer);
            writer.Flush();
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    /// <summary>Closes the connection: its browser contexts are closed.</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _isClosed, 1) != 0)
            return;

        _outgoing.Writer.TryComplete();
        _closed.Cancel();
        Browser.Shutdown();
    }

    public void Dispose()
    {
        Close();
        _closed.Dispose();
    }
}
