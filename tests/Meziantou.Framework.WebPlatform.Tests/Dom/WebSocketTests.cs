using Meziantou.Framework.WebPlatform.Tests.Scripting;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using NetWebSocket = System.Net.WebSockets.WebSocket;
using WebSocketCloseStatus = System.Net.WebSockets.WebSocketCloseStatus;
using WebSocketMessageType = System.Net.WebSockets.WebSocketMessageType;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

/// <summary>The WebSocket interface (https://websockets.spec.whatwg.org/), with a loopback server and with a stub loader.</summary>
public sealed class WebSocketTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private BrowsingContext CreateContext(DocumentLoader loader, CookieJar? cookieJar = null) => _contexts.Create(new BrowsingContextOptions
    {
        DocumentLoader = loader,
        ScriptEngine = _engine,
        CookieJar = cookieJar,
        UnhandledScriptError = (_, error) => _errors.Add(error),
    });

    private Document Load(BrowsingContext context, string html, string url = "http://example.com/")
    {
        var document = context.Navigate(url, _ => html);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        return document;
    }

    /// <summary>Runs the tasks of the event loop until the condition is true (the messages of an open WebSocket are not awaited by RunUntilIdleAsync).</summary>
    private async Task WaitUntilAsync(Func<bool> condition, Func<string> describe)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            _contexts.EventLoop.RunUntilIdle();
            if (condition())
                return;

            if (DateTime.UtcNow > deadline)
                throw new TimeoutException(describe());

            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task WebSocket_ExchangesMessagesWithAServer()
    {
        using var server = new LoopbackServer();
        var cookies = new CookieJar();
        cookies.SetCookie("http://127.0.0.1/", "session=abc");
        var context = CreateContext(DocumentLoader.Create(), cookies);
        var serverTask = Task.Run(async () =>
        {
            var (socket, request) = await server.AcceptAsync(protocol: "chat");
            using (socket)
            {
                // Echo a text message, then a binary message twice
                var text = await ReceiveAsync(socket);
                await socket.SendAsync(Encoding.UTF8.GetBytes("echo:" + Encoding.UTF8.GetString(text.Data)), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
                var binary = await ReceiveAsync(socket);
                await socket.SendAsync(binary.Data, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
                await socket.SendAsync(binary.Data, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);

                // The server closes the connection
                await socket.CloseOutputAsync((WebSocketCloseStatus)4000, "bye", CancellationToken.None);
                await ReceiveAsync(socket);
                return request;
            }
        }, TestContext.Current.CancellationToken);

        var document = Load(context, $$"""
            <script>
              const ws = new WebSocket('ws://127.0.0.1:{{server.Port}}/path?q', ['chat', 'other']);
              const log = [];
              document.documentElement.setAttribute('data-initial', ws.url + '|' + ws.readyState + '|' + ws.binaryType);
              ws.onopen = () => {
                log.push('open:' + ws.readyState + ':' + ws.protocol + ':' + ws.extensions);
                ws.send('hello');
                ws.send(new Uint8Array([1, 2, 3]));
                log.push('buffered:' + ws.bufferedAmount);
              };
              let binaryMessages = 0;
              ws.onmessage = e => {
                if (typeof e.data === 'string') {
                  log.push('text:' + e.data + ':' + e.origin);
                } else if (binaryMessages++ === 0) {
                  log.push('blob:' + (e.data instanceof Blob) + ':' + e.data.size);
                  ws.binaryType = 'arraybuffer';
                } else {
                  log.push('arraybuffer:' + new Uint8Array(e.data).join(','));
                }
              };
              ws.onerror = () => log.push('error');
              ws.onclose = e => {
                log.push('close:' + e.code + ':' + e.reason + ':' + e.wasClean + ':' + ws.readyState + ':' + ws.bufferedAmount);
                document.title = log.join('|');
              };
            </script>
            """, "http://127.0.0.1/");

        // The state when the constructor returns (the loopback server can complete the exchange before the end of Load)
        Assert.Equal($"ws://127.0.0.1:{server.Port}/path?q|0|blob", document.DocumentElement!.GetAttribute("data-initial"));

        await WaitUntilAsync(() => document.Title.Contains("close:", StringComparison.Ordinal), () => document.Title);
        Assert.Equal($"open:1:chat:|buffered:8|text:echo:hello:ws://127.0.0.1:{server.Port}|blob:true:3|arraybuffer:1,2,3|close:4000:bye:true:3:0", document.Title);

        // The opening handshake: an HTTP/1.1 upgrade request with the headers of the fetch algorithm
        var request = await serverTask;
        Assert.Equal("GET /path?q HTTP/1.1", request.RequestLine);
        Assert.Equal("websocket", request.Headers["Upgrade"]);
        Assert.Equal("Upgrade", request.Headers["Connection"]);
        Assert.Equal("13", request.Headers["Sec-WebSocket-Version"]);
        Assert.Equal("chat, other", request.Headers["Sec-WebSocket-Protocol"]);
        Assert.Equal("permessage-deflate; client_max_window_bits", request.Headers["Sec-WebSocket-Extensions"]);
        Assert.Equal("http://127.0.0.1", request.Headers["Origin"]);
        Assert.Equal("session=abc", request.Headers["Cookie"]);
        Assert.Equal(16, Convert.FromBase64String(request.Headers["Sec-WebSocket-Key"]).Length);
        Assert.False(request.Headers.ContainsKey("Referer"));
    }

    [Theory]
    [InlineData("ws.close()", null, null, 1005)]
    [InlineData("ws.close(1000)", 1000, "", 1000)]
    [InlineData("ws.close(3001, 'done')", 3001, "done", 3001)]
    public async Task Close_SendsACloseFrame(string close, int? expectedCode, string? expectedReason, int expectedEventCode)
    {
        using var server = new LoopbackServer();
        var context = CreateContext(DocumentLoader.Create());
        var serverTask = Task.Run(async () =>
        {
            var (socket, _) = await server.AcceptAsync();
            using (socket)
            {
                // The server echoes the Close frame (without status code when it has none)
                var message = await ReceiveAsync(socket);
                Assert.Equal(WebSocketMessageType.Close, message.Type);
                var hasStatusCode = server.Frames!.LastCloseFrameHasStatusCode;
                var observed = (socket.CloseStatus, socket.CloseStatusDescription);
                if (hasStatusCode)
                {
                    await socket.CloseOutputAsync(socket.CloseStatus!.Value, socket.CloseStatusDescription, CancellationToken.None);
                }
                else
                {
                    // A Close frame without body (NetWebSocket would send the 1005 status code for WebSocketCloseStatus.Empty)
                    await server.Frames.WriteAsync(new byte[] { 0x88, 0x00 });
                }

                return (hasStatusCode, observed.CloseStatus, observed.CloseStatusDescription);
            }
        }, TestContext.Current.CancellationToken);

        var document = Load(context, $$"""
            <script>
              const ws = new WebSocket('ws://127.0.0.1:{{server.Port}}/');
              ws.onopen = () => { {{close}}; document.title = 'closing:' + ws.readyState; };
              ws.onclose = e => document.title += '|close:' + e.code + ':' + e.reason + ':' + e.wasClean + ':' + ws.readyState;
            </script>
            """);

        await WaitUntilAsync(() => document.Title.Contains("close:", StringComparison.Ordinal), () => document.Title);
        Assert.Equal($"closing:2|close:{expectedEventCode}:{expectedReason}:true:3", document.Title);
        var (hasStatusCode, status, description) = await serverTask;
        Assert.Equal(expectedCode is not null, hasStatusCode);
        if (expectedCode is not null)
        {
            Assert.Equal(expectedCode, (int)status!.Value);
            Assert.Equal(expectedReason, description);
        }
    }

    [Fact]
    public async Task PermessageDeflate_IsNegotiated()
    {
        using var server = new LoopbackServer();
        var context = CreateContext(DocumentLoader.Create());
        var serverTask = Task.Run(async () =>
        {
            var (socket, _) = await server.AcceptAsync(deflate: true);
            using (socket)
            {
                var message = await ReceiveAsync(socket);
                await socket.SendAsync(message.Data.Concat(message.Data).ToArray(), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
                await ReceiveAsync(socket);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
            }
        }, TestContext.Current.CancellationToken);

        var document = Load(context, $$"""
            <script>
              const ws = new WebSocket('ws://127.0.0.1:{{server.Port}}/');
              ws.onopen = () => ws.send('abc'.repeat(1000));
              ws.onmessage = e => { document.title = ws.extensions + '|' + e.data.length; ws.close(); };
            </script>
            """);

        await WaitUntilAsync(() => document.Title.Contains('|', StringComparison.Ordinal), () => document.Title);
        Assert.Equal("permessage-deflate; client_max_window_bits=12|6000", document.Title);
        await serverTask;
    }

    [Fact]
    public async Task Message_LongerThanTheLimitFailsTheConnection()
    {
        // A compressed message that inflates to more than the limit, and that never ends
        using var server = new LoopbackServer();
        var context = CreateContext(DocumentLoader.Create());
        var serverTask = Task.Run(async () =>
        {
            var (socket, _) = await server.AcceptAsync(deflate: true);
            using (socket)
            {
                var chunk = new byte[16 * 1024 * 1024];
                try
                {
                    for (var i = 0; i <= WebSocket.MaxMessageLength / chunk.Length; i++)
                    {
                        await socket.SendAsync(chunk, WebSocketMessageType.Binary, endOfMessage: false, CancellationToken.None);
                    }
                }
                catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or IOException)
                {
                }
            }
        }, TestContext.Current.CancellationToken);

        var document = Load(context, $$"""
            <script>
              const ws = new WebSocket('ws://127.0.0.1:{{server.Port}}/');
              const log = [];
              ws.onmessage = () => log.push('message');
              ws.onerror = () => log.push('error');
              ws.onclose = e => { log.push('close:' + e.code); document.title = log.join('|'); };
            </script>
            """);

        await WaitUntilAsync(() => document.Title.Contains("close:", StringComparison.Ordinal), () => document.Title);
        Assert.Equal("error|close:1006", document.Title);
        await serverTask;
    }

    [Fact]
    public async Task Messages_AreNotReadWhileTheirTasksDoNotRun()
    {
        const int MessageCount = 200;
        using var server = new LoopbackServer();
        var context = CreateContext(DocumentLoader.Create());
        var sent = 0;
        var startSending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverTask = Task.Run(async () =>
        {
            var (socket, _) = await server.AcceptAsync();
            using (socket)
            {
                await startSending.Task;
                var message = new byte[1024 * 1024];
#pragma warning disable CA5394 // The content of the messages is not secret
                Random.Shared.NextBytes(message);
#pragma warning restore CA5394
                for (var i = 0; i < MessageCount; i++)
                {
                    await socket.SendAsync(message, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
                    Interlocked.Increment(ref sent);
                }

                await socket.ReceiveAsync(new byte[16], CancellationToken.None);
            }
        }, TestContext.Current.CancellationToken);

        var document = Load(context, $$"""
            <script>
              const ws = new WebSocket('ws://127.0.0.1:{{server.Port}}/');
              let count = 0;
              ws.onopen = () => { document.title = 'open'; };
              ws.onmessage = () => { if (++count === {{MessageCount}}) { document.title = 'done ' + count; ws.close(); } };
            </script>
            """);

        // The connection is read once its response is processed by a task of the event loop. The server sends the messages once
        // the WebSocket is open: the event loop then does not run, so that no message is processed
        await WaitUntilAsync(() => document.Title == "open", () => document.Title);
        startSending.SetResult();

        // The WebSocket stops reading the connection once more than 64 MiB of messages are queued (64 messages of 1 MiB), and the
        // server cannot send the other ones. The server sends at least 64 messages before the WebSocket stops reading, so the count
        // is checked until it stops changing only once it reaches 64: a slow machine can pause the server for a while before
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (Volatile.Read(ref sent) < 64 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        var previous = -1;
        while (Volatile.Read(ref sent) != previous && Volatile.Read(ref sent) < MessageCount && DateTime.UtcNow < deadline)
        {
            previous = Volatile.Read(ref sent);
            await Task.Delay(2000, TestContext.Current.CancellationToken);
        }

        Assert.InRange(Volatile.Read(ref sent), 64, MessageCount / 2);

        // The messages are received once their tasks run
        await WaitUntilAsync(() => document.Title.StartsWith("done", StringComparison.Ordinal), () => document.Title);
        Assert.Equal("done " + MessageCount, document.Title);
        await serverTask;
    }

    [Fact]
    public void GetProtocols_ManyProtocols_IsLinear()
    {
        string[] protocols = [.. Enumerable.Range(0, 300_000).Select(i => "p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))];

        Assert.Equal(protocols, CpuTimeBudget.Run("300,000 subprotocols", TimeSpan.FromSeconds(20), () => Meziantou.Framework.WebPlatform.Dom.WebSocket.GetProtocols(protocols)));
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => Meziantou.Framework.WebPlatform.Dom.WebSocket.GetProtocols(protocols.Append("P1"))).Name);
    }

    [Fact]
    public void Constructor_ValidatesTheUrlAndTheProtocols()
    {
        var context = CreateContext(new StubLoader());
        var document = Load(context, """
            <script>
              const results = [];
              function test(f) {
                try { results.push(f()); } catch (e) { results.push(e.name); }
              }
              test(() => new WebSocket('http://example.com/a').url);
              test(() => new WebSocket('https://example.com/b').url);
              test(() => new WebSocket('/relative').url);
              test(() => new WebSocket('ftp://example.com/'));
              test(() => new WebSocket('ws://example.com/#fragment'));
              test(() => new WebSocket('ws://exa mple.com/'));
              test(() => new WebSocket('ws://example.com/', ['a', 'A']));
              test(() => new WebSocket('ws://example.com/', 'a b'));
              test(() => new WebSocket('ws://example.com/', ''));
              test(() => new WebSocket('ws://example.com/', ['a', 'b']).protocol);
              document.title = results.join('|');
            </script>
            """);
        Assert.Equal("ws://example.com/a|wss://example.com/b|ws://example.com/relative|SyntaxError|SyntaxError|SyntaxError|SyntaxError|SyntaxError|SyntaxError|", document.Title);
    }

    [Fact]
    public void Handshake_IsFetchedWithTheWebSocketMode()
    {
        var loader = new StubLoader();
        var context = CreateContext(loader);
        Load(context, """<script>new WebSocket('wss://example.com:8443/socket?x', 'chat');</script>""", "https://example.com/page");

        var request = Assert.Single(loader.WebSocketRequests);
        Assert.Equal("https://example.com:8443/socket?x", request.Url);
        Assert.Equal(RequestMode.WebSocket, request.Mode);
        Assert.Equal(RequestDestination.Empty, request.Destination);
        Assert.Null(request.Referrer);
        Assert.False(request.FollowRedirects);
        Assert.True(request.IncludeCredentials);
        Assert.Equal("https://example.com", request.Origin);
        Assert.Contains(new KeyValuePair<string, string>("Origin", "https://example.com"), request.Headers);
        Assert.Contains(new KeyValuePair<string, string>("Sec-WebSocket-Protocol", "chat"), request.Headers);
        Assert.Contains(new KeyValuePair<string, string>("Sec-Fetch-Mode", "websocket"), request.Headers);
        Assert.Contains(new KeyValuePair<string, string>("Cache-Control", "no-cache"), request.Headers);
        Assert.DoesNotContain(request.Headers, header => header.Key == "Referer");
    }

    [Theory]
    [InlineData("valid", "open|close:1006:false")]
    [InlineData("status", "error|close:1006:false")]
    [InlineData("accept", "error|close:1006:false")]
    [InlineData("upgrade", "error|close:1006:false")]
    [InlineData("connection", "error|close:1006:false")]
    [InlineData("protocol", "error|close:1006:false")]
    [InlineData("no-protocol", "error|close:1006:false")]
    [InlineData("extension", "error|close:1006:false")]
    [InlineData("deflate-parameter", "error|close:1006:false")]
    [InlineData("network-error", "error|close:1006:false")]
    public void Handshake_ValidatesTheResponse(string variant, string expected)
    {
        var loader = new StubLoader
        {
            Respond = request =>
            {
                if (variant == "network-error")
                    return null;

                var key = request.Headers.Single(header => header.Key == "Sec-WebSocket-Key").Value;
                var headers = new List<KeyValuePair<string, string>>
                {
                    new("Upgrade", variant == "upgrade" ? "h2c" : "WebSocket"),
                    new("Connection", variant == "connection" ? "keep-alive" : "keep-alive, Upgrade"),
                    new("Sec-WebSocket-Accept", variant == "accept" ? "invalid" : WebSocketHandshake.ComputeAccept(key)),
                };

                if (variant != "no-protocol")
                {
                    headers.Add(new("Sec-WebSocket-Protocol", variant == "protocol" ? "other" : "chat"));
                }

                if (variant is "extension" or "deflate-parameter")
                {
                    headers.Add(new("Sec-WebSocket-Extensions", variant == "extension" ? "x-unknown" : "permessage-deflate; client_max_window_bits=20"));
                }

                return new DocumentResource(ReadOnlyMemory<byte>.Empty) { StatusCode = variant == "status" ? 200 : 101, Headers = headers, Connection = new MemoryStream() };
            },
        };

        var context = CreateContext(loader);
        var document = Load(context, """
            <script>
              const log = [];
              const ws = new WebSocket('ws://example.com/', 'chat');
              ws.onopen = () => { log.push('open'); document.title = log.join('|'); };
              ws.onerror = () => log.push('error');
              ws.onclose = e => { log.push('close:' + e.code + ':' + e.wasClean); document.title = log.join('|'); };
            </script>
            """);
        Assert.Equal(expected, document.Title);
    }

    [Fact]
    public void CloseAndSend_ValidateTheirArguments()
    {
        var context = CreateContext(new StubLoader());
        var document = Load(context, """
            <script>
              const results = [];
              function test(f) {
                try { f(); results.push('ok'); } catch (e) { results.push(e.name); }
              }
              const ws = new WebSocket('ws://example.com/');
              test(() => ws.send('data'));
              test(() => ws.close(1001));
              test(() => ws.close(2999));
              test(() => ws.close(5000));
              test(() => ws.close(1000, 'a'.repeat(124)));
              test(() => ws.close(1000, 'a'.repeat(123)));
              results.push(ws.readyState);
              test(() => ws.close());
              ws.onclose = e => {
                results.push('close:' + e.code + ':' + e.wasClean);
                test(() => ws.send('after'));
                results.push(ws.bufferedAmount);
                document.title = results.join('|');
              };
            </script>
            """);

        // close() while connecting fails the connection
        Assert.Equal("InvalidStateError|InvalidAccessError|InvalidAccessError|InvalidAccessError|SyntaxError|ok|2|ok|close:1006:false|ok|5", document.Title);
    }

    [Fact]
    public void MixedContent_FailsTheConnection()
    {
        var loader = new StubLoader();
        var context = CreateContext(loader);
        var document = Load(context, """
            <script>
              const ws = new WebSocket('ws://example.com/');
              ws.onerror = () => document.title = 'error';
              ws.onclose = e => document.title += '|' + e.code;
            </script>
            """, "https://example.com/");
        Assert.Equal("error|1006", document.Title);
        Assert.Empty(loader.WebSocketRequests);
    }

    [Fact]
    public async Task Unload_ClosesTheConnectionWithGoingAway()
    {
        using var server = new LoopbackServer();
        var context = CreateContext(DocumentLoader.Create());
        var serverTask = Task.Run(async () =>
        {
            var (socket, _) = await server.AcceptAsync();
            using (socket)
            {
                var message = await ReceiveAsync(socket);
                return (message.Type, socket.CloseStatus);
            }
        }, TestContext.Current.CancellationToken);

        var document = Load(context, $$"""
            <script>
              const ws = new WebSocket('ws://127.0.0.1:{{server.Port}}/');
              ws.onopen = () => document.title = 'open';
            </script>
            """);
        await WaitUntilAsync(() => document.Title == "open", () => document.Title);

        context.Navigate("http://example.com/other", _ => "");
        _contexts.EventLoop.RunUntilIdle();
        var (type, status) = await serverTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(WebSocketMessageType.Close, type);
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, status);
    }

    [Fact]
    public async Task WebSocketStream_ExchangesMessagesWithAServer()
    {
        using var server = new LoopbackServer();
        var context = CreateContext(DocumentLoader.Create());
        var serverTask = Task.Run(async () =>
        {
            var (socket, _) = await server.AcceptAsync(protocol: "chat");
            using (socket)
            {
                // Echo a text message and a binary message, then close the connection
                var text = await ReceiveAsync(socket);
                await socket.SendAsync(text.Data, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
                var binary = await ReceiveAsync(socket);
                await socket.SendAsync(binary.Data, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
                await socket.CloseOutputAsync((WebSocketCloseStatus)4000, "bye", CancellationToken.None);
                await ReceiveAsync(socket);
            }
        }, TestContext.Current.CancellationToken);

        var document = Load(context, $$"""
            <script>
              (async () => {
                const log = [];
                const wss = new WebSocketStream('ws://127.0.0.1:{{server.Port}}/', { protocols: ['chat', 'other'] });
                const { readable, writable, protocol, extensions } = await wss.opened;
                log.push('open:' + protocol + ':' + extensions);
                const writer = writable.getWriter();
                const reader = readable.getReader();
                await writer.write('hello');
                await writer.write(new Uint8Array([1, 2, 3]));
                let result = await reader.read();
                log.push('text:' + result.value);
                result = await reader.read();
                log.push('binary:' + (result.value instanceof Uint8Array) + ':' + result.value.join(','));
                const { closeCode, reason } = await wss.closed;
                log.push('closed:' + closeCode + ':' + reason);
                result = await reader.read();
                log.push('done:' + result.done);
                await writer.ready.catch(e => log.push('writable:' + e.name));
                document.title = log.join('|');
              })().catch(e => document.title = 'error:' + e);
            </script>
            """, "http://127.0.0.1/");

        await WaitUntilAsync(() => document.Title.Length > 0, () => document.Title);
        Assert.Equal("open:chat:|text:hello|binary:true:1,2,3|closed:4000:bye|done:true|writable:InvalidStateError", document.Title);
        await serverTask;
    }

    [Fact]
    public async Task WebSocketStream_CloseFrameReceivedWhileTheEventLoopSendsAMessage_ClosesAbnormally()
    {
        using var connection = new CloseDuringSendConnection();
        var context = CreateContext(new StubLoader
        {
            Respond = request => new DocumentResource(ReadOnlyMemory<byte>.Empty)
            {
                StatusCode = 101,
                Headers =
                [
                    new("Upgrade", "websocket"),
                    new("Connection", "Upgrade"),
                    new("Sec-WebSocket-Accept", WebSocketHandshake.ComputeAccept(request.Headers.Single(header => header.Key == "Sec-WebSocket-Key").Value)),
                ],
                Connection = connection,
            },
        });

        var document = Load(context, """
            <script>
              (async () => {
                const wss = new WebSocketStream('ws://example.com/');
                const { writable } = await wss.opened;
                const write = writable.getWriter().write(new Uint8Array(100));
                const closed = await wss.closed.then(() => 'clean', e => e.constructor.name);
                document.title = closed + '|' + await write.then(() => 'sent', e => e.name);
              })().catch(e => document.title = 'error:' + e);
            </script>
            """);

        await WaitUntilAsync(() => document.Title.Length > 0, () => document.Title);
        Assert.Equal("WebSocketError|InvalidStateError", document.Title);
    }

    [Fact]
    public async Task WebSocketStream_CloseSendsTheCodeAndTheReason()
    {
        using var server = new LoopbackServer();
        var context = CreateContext(DocumentLoader.Create());
        var serverTask = Task.Run(async () =>
        {
            var (socket, _) = await server.AcceptAsync();
            using (socket)
            {
                // The server echoes the Close frame
                var message = await ReceiveAsync(socket);
                Assert.Equal(WebSocketMessageType.Close, message.Type);
                await socket.CloseOutputAsync(socket.CloseStatus!.Value, socket.CloseStatusDescription, CancellationToken.None);
                return (socket.CloseStatus, socket.CloseStatusDescription);
            }
        }, TestContext.Current.CancellationToken);

        var document = Load(context, $$"""
            <script>
              (async () => {
                const results = [];
                function test(f) {
                  try { f(); results.push('ok'); } catch (e) { results.push(e.name); }
                }
                const wss = new WebSocketStream('ws://127.0.0.1:{{server.Port}}/');
                await wss.opened;
                test(() => wss.close({ closeCode: 1001 }));
                test(() => wss.close({ reason: 'x'.repeat(124) }));
                test(() => wss.close({ reason: 'done' }));
                const { closeCode, reason } = await wss.closed;
                results.push(closeCode + ':' + reason);
                document.title = results.join('|');
              })().catch(e => document.title = 'error:' + e);
            </script>
            """);

        await WaitUntilAsync(() => document.Title.Length > 0, () => document.Title);

        // A reason without close code is sent with the 1000 status code
        Assert.Equal("InvalidAccessError|SyntaxError|ok|1000:done", document.Title);
        var (status, description) = await serverTask;
        Assert.Equal(WebSocketCloseStatus.NormalClosure, status);
        Assert.Equal("done", description);
    }

    [Fact]
    public void WebSocketStream_RejectsItsPromisesWithWebSocketErrors()
    {
        var loader = new StubLoader();
        var context = CreateContext(loader);
        var document = Load(context, """
            <script>
              const results = [];
              function test(f) {
                try { f(); results.push('ok'); } catch (e) { results.push(e.name); }
              }
              test(() => new WebSocketStream('ftp://example.com/'));
              test(() => new WebSocketStream('ws://example.com/', { protocols: 'chat' }));
              test(() => new WebSocketError('', { closeCode: 1001 }));
              test(() => new WebSocketError('', { reason: 'x'.repeat(124) }));
              const error = new WebSocketError('message', { reason: 'r' });
              results.push(error.name + ':' + error.code + ':' + error.message + ':' + error.closeCode + ':' + error.reason + ':' + (error instanceof DOMException));
              const aborted = new WebSocketStream('ws://example.com/aborted', { signal: AbortSignal.abort() });
              const failed = new WebSocketStream('ws://example.com/failed');
              Promise.allSettled([aborted.opened, aborted.closed, failed.opened, failed.closed]).then(settled => {
                results.push(settled.map(r => r.status + ':' + r.reason.name + ':' + r.reason.closeCode).join(','));
                document.title = results.join('|');
              });
            </script>
            """);

        Assert.Equal("SyntaxError|TypeError|InvalidAccessError|SyntaxError|WebSocketError:0:message:1000:r:true|rejected:AbortError:undefined,rejected:AbortError:undefined,rejected:WebSocketError:null,rejected:WebSocketError:1006", document.Title);

        // The aborted stream does not connect
        Assert.Equal("http://example.com/failed", Assert.Single(loader.WebSocketRequests).Url);
    }

    [Fact]
    public void WebSocketError_DefaultsTheCloseCode()
    {
        #region WebPlatform_WebSocketError
        // A reason without status code gives the 1000 (normal closure) status code
        var error = new WebSocketError("The chat is closed", new WebSocketCloseInfo { Reason = "maintenance" });
        Assert.Equal("WebSocketError", error.Name);
        Assert.Equal((ushort)1000, error.CloseCode);
        Assert.Equal("maintenance", error.Reason);

        // The status code must be 1000 or between 3000 and 4999, and the reason at most 123 bytes in UTF-8
        var invalid = Assert.Throws<DomException>(() => new WebSocketError("", new WebSocketCloseInfo { CloseCode = 1001 }));
        Assert.Equal("InvalidAccessError", invalid.Name);
        #endregion
    }

    private static async Task<(WebSocketMessageType Type, byte[] Data)> ReceiveAsync(NetWebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        using var data = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
            data.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                return (result.MessageType, data.ToArray());
        }
    }

    /// <summary>A WebSocket server on the loopback interface, which accepts one connection.</summary>
    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<IDisposable> _resources = [];

        public LoopbackServer()
        {
            _listener.Start();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>Observes the Close frames of the client (<see cref="NetWebSocket"/> reports a Close frame without status code as a normal closure).</summary>
        public WebSocketFrameObserver? Frames { get; private set; }

        public async Task<(NetWebSocket Socket, HandshakeRequest Request)> AcceptAsync(string? protocol = null, bool deflate = false)
        {
            var client = await _listener.AcceptTcpClientAsync();
            _resources.Add(client);
            var stream = client.GetStream();

            // The request line and the headers, then the response
            var head = new List<byte>();
            var buffer = new byte[1];
            while (head.Count < 4 || !head.TakeLast(4).SequenceEqual("\r\n\r\n"u8.ToArray()))
            {
                if (await stream.ReadAsync(buffer) == 0)
                    throw new IOException("The connection was closed during the handshake");

                head.Add(buffer[0]);
            }

            var lines = Encoding.Latin1.GetString([.. head]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            var headers = lines.Skip(1).Select(line => line.Split(':', 2)).ToDictionary(parts => parts[0], parts => parts[1].Trim(), StringComparer.OrdinalIgnoreCase);
            var accept = WebSocketHandshake.ComputeAccept(headers["Sec-WebSocket-Key"]);
            var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n";
            if (protocol is not null)
            {
                response += "Sec-WebSocket-Protocol: " + protocol + "\r\n";
            }

            if (deflate)
            {
                response += "Sec-WebSocket-Extensions: permessage-deflate; client_max_window_bits=12\r\n";
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes(response + "\r\n"));
            Frames = new WebSocketFrameObserver(stream);
            var socket = NetWebSocket.CreateFromStream(Frames, new System.Net.WebSockets.WebSocketCreationOptions
            {
                IsServer = true,
                SubProtocol = protocol,
                KeepAliveInterval = TimeSpan.Zero,
                DangerousDeflateOptions = deflate ? new System.Net.WebSockets.WebSocketDeflateOptions { ClientMaxWindowBits = 12 } : null,
            });
            return (socket, new HandshakeRequest(lines[0], headers));
        }

        public void Dispose()
        {
            _listener.Stop();
            _listener.Dispose();
            foreach (var resource in _resources)
            {
                resource.Dispose();
            }
        }
    }

    private sealed record HandshakeRequest(string RequestLine, Dictionary<string, string> Headers);

    /// <summary>
    /// A connection whose server sends a Close frame when a message is being sent, and reads the message once the Close frame is
    /// processed. <see cref="WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/> holds the event loop meanwhile, as if its thread
    /// was preempted before it knows whether the message is sent.
    /// </summary>
    private sealed class CloseDuringSendConnection : Stream, IWebSocketReceiveFlowControl
    {
        private readonly TaskCompletionSource _closeFrameSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closeFrameProcessed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private byte[] _bytes = [0x88, 0x00];

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _closeFrameSent.Task.ConfigureAwait(false);
            var count = Math.Min(buffer.Length, _bytes.Length);
            _bytes.AsSpan(0, count).CopyTo(buffer.Span);
            _bytes = _bytes[count..];
            return count;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _closeFrameSent.TrySetResult();

            // The frame must not be processed while the event loop is in this call, so the delay elapses
            SpinWait.SpinUntil(() => _closeFrameProcessed.Task.IsCompleted, TimeSpan.FromSeconds(1));
            await _closeFrameProcessed.Task.ConfigureAwait(false);
        }

        void IWebSocketReceiveFlowControl.SetReceivePaused(bool paused)
        {
        }

        void IWebSocketReceiveFlowControl.OnCloseFrameProcessed() => _closeFrameProcessed.TrySetResult();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>A loader that records the opening handshakes, and answers them with <see cref="Respond"/> (a network error by default).</summary>
    private sealed class StubLoader : DocumentLoader
    {
        public List<DocumentRequest> WebSocketRequests { get; } = [];

        public Func<DocumentRequest, DocumentResource?>? Respond { get; init; }

        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken) => ValueTask.FromResult<DocumentResource?>(null);

        public override ValueTask<DocumentResource?> ConnectWebSocketAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            WebSocketRequests.Add(request);
            return ValueTask.FromResult(Respond?.Invoke(request));
        }
    }
}
