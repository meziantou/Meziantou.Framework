using System.Net.WebSockets;
using System.Text.Json.Nodes;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.DevTools.Protocol;

namespace Meziantou.Framework.WebPlatform.DevTools.Benchmarks;

/// <summary>
/// Sends a message to a client, from the <see cref="JsonObject"/> of the server to the bytes given to the WebSocket: a small
/// event, and the responses of <c>Page.captureScreenshot</c> with 1 MB and 10 MB of base64 data.
/// </summary>
[MemoryDiagnoser]
public class CdpConnectionSendBenchmarks
{
    private const string SessionId = "8A3F0C1D2E4B5A6978C0D1E2F3A4B5C6";

    private CdpConnection _connection = null!;
    private DiscardingWebSocket _webSocket = null!;
    private Task _run = null!;
    private string _data = null!;

    [Params("SmallEvent", "Screenshot_1MB", "Screenshot_10MB")]
    public string Message { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        var size = Message switch
        {
            "Screenshot_1MB" => 1024 * 1024,
            "Screenshot_10MB" => 10 * 1024 * 1024,
            _ => 0,
        };

        var bytes = new byte[size];
        new Random(42).NextBytes(bytes);
        _data = Convert.ToBase64String(bytes);

        _webSocket = new DiscardingWebSocket();
        _connection = new CdpConnection(new DevToolsServerOptions());
        _run = _connection.RunAsync(_webSocket, CancellationToken.None);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _connection.Dispose();
        _run.GetAwaiter().GetResult();
    }

    [Benchmark]
    public Task Send()
    {
        var sent = _webSocket.WaitForMessage();
        if (_data.Length == 0)
        {
            _connection.SendEvent(SessionId, "Runtime.consoleAPICalled", new JsonObject
            {
                ["type"] = "log",
                ["args"] = new JsonArray(new JsonObject { ["type"] = "string", ["value"] = "Hello <world> & \"friends\" é" }),
                ["executionContextId"] = 1,
                ["timestamp"] = 1733650000000.5,
            });
        }
        else
        {
            _connection.Complete(new CdpMessage(1, "Page.captureScreenshot", default, SessionId), new JsonObject { ["data"] = _data });
        }

        return sent;
    }

    /// <summary>A WebSocket that discards the messages it sends, and receives nothing until the connection is closed.</summary>
    private sealed class DiscardingWebSocket : WebSocket
    {
        private TaskCompletionSource _sent = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => WebSocketState.Open;

        public override string? SubProtocol => null;

        public long BytesSent { get; private set; }

        public Task WaitForMessage()
        {
            var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _sent, sent);
            return sent.Task;
        }

        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            BytesSent += buffer.Length;
            Volatile.Read(ref _sent).TrySetResult();
            return ValueTask.CompletedTask;
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            return SendAsync(buffer.AsMemory(), messageType, endOfMessage, cancellationToken).AsTask();
        }

        public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return new ValueWebSocketReceiveResult(0, WebSocketMessageType.Close, endOfMessage: true);
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return new WebSocketReceiveResult(0, WebSocketMessageType.Close, endOfMessage: true);
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Abort()
        {
        }

        public override void Dispose()
        {
        }
    }
}
