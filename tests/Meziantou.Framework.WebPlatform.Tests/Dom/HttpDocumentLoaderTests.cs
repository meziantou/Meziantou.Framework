using System.Net;
using System.Net.Http;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

public sealed class HttpDocumentLoaderTests
{
    [Fact]
    public void Create_WithoutClient_ReturnsTheSharedLoader()
    {
        Assert.Same(DocumentLoader.Create(), DocumentLoader.Create(httpClient: null));

        using var client = new HttpClient();
        Assert.NotSame(DocumentLoader.Create(), DocumentLoader.Create(client));
    }

    [Fact]
    public async Task LoadAsync_FollowsRedirectsWithCookies()
    {
        var requests = new List<string>();
        using var handler = new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.AbsoluteUri + " " + string.Join(";", request.Headers.TryGetValues("Cookie", out var values) ? values : []));
            if (request.RequestUri.AbsolutePath == "/start")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("/final", UriKind.Relative);
                redirect.Headers.Add("Set-Cookie", "session=abc; Path=/");
                return redirect;
            }

            // windows-1252: 0xE9 is é
            var response = new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent([(byte)'<', (byte)'p', (byte)'>', 0xE9]) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html") { CharSet = "windows-1252" };
            response.Headers.Add("X-Test", ["a", "b"]);
            return response;
        });

        using var client = new HttpClient(handler);
        var cookies = new CookieJar();
        var resource = await DocumentLoader.Create(client).LoadAsync(new DocumentRequest("https://example.com/start") { CookieJar = cookies }, TestContext.Current.CancellationToken);

        Assert.Equal(["https://example.com/start ", "https://example.com/final session=abc"], requests);
        Assert.NotNull(resource);
        Assert.Equal("https://example.com/final", resource.Url);
        Assert.Equal(404, resource.StatusCode);
        Assert.Contains(new KeyValuePair<string, string>("Content-Type", "text/html; charset=windows-1252"), resource.Headers);
        Assert.Equal(["a", "b"], resource.Headers.Where(header => header.Key == "X-Test").Select(header => header.Value));
        Assert.Equal(4, resource.ContentBytes!.Value.Length);
        Assert.Equal("abc", cookies.GetCookies("https://example.com/").Single(cookie => cookie.Name == "session").Value);
    }

    [Theory]
    [InlineData(null, "https://example.com/dir/page.html?q", "https://example.com/")]
    [InlineData("no-referrer", "https://example.com/dir/page.html?q", null)]
    [InlineData("unsafe-url", "https://example.com/dir/page.html?q", "https://example.com/dir/page.html?q")]
    public async Task LoadAsync_SendsTheReferrerOfEachRequestOfTheRedirectChain(string? redirectReferrerPolicy, string expectedFirst, string? expectedSecond)
    {
        // https://fetch.spec.whatwg.org/#main-fetch: the referrer is determined again for each URL, with the Referrer-Policy of the redirect
        var referrers = new List<string?>();
        using var handler = new StubHandler(request =>
        {
            referrers.Add(request.Headers.TryGetValues("Referer", out var values) ? values.Single() : null);
            if (request.RequestUri!.AbsolutePath == "/start")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://other.example/final");
                if (redirectReferrerPolicy is not null)
                {
                    redirect.Headers.Add("Referrer-Policy", redirectReferrerPolicy);
                }

                return redirect;
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
        });

        using var client = new HttpClient(handler);
        var request = new DocumentRequest("https://example.com/start") { Referrer = "https://example.com/dir/page.html?q", ReferrerPolicy = "strict-origin-when-cross-origin" };
        await DocumentLoader.Create(client).LoadAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal([expectedFirst, expectedSecond], referrers);
    }

    [Theory]
    [InlineData("https://example.com/second", "Bearer token;Bearer token;Bearer token")]
    [InlineData("https://other.example/second", "Bearer token;;")]
    [InlineData("http://example.com/second", "Bearer token;;")]
    [InlineData("https://example.com:8443/second", "Bearer token;;")]
    public async Task LoadAsync_DoesNotSendTheAuthorizationHeaderToAnotherOriginOfTheRedirectChain(string secondUrl, string expected)
    {
        // https://fetch.spec.whatwg.org/#http-redirect-fetch, step 13: the Authorization header is removed from the request
        // redirected to another origin, including the next redirects (here, back to the first origin)
        var authorizations = new List<string>();
        using var handler = new StubHandler(request =>
        {
            authorizations.Add(request.Headers.TryGetValues("Authorization", out var values) ? values.Single() : "");
            Assert.Equal("value", request.Headers.GetValues("X-Custom").Single());
            if (authorizations.Count < 3)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(authorizations.Count == 1 ? secondUrl : "https://example.com/final");
                return redirect;
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
        });

        using var client = new HttpClient(handler);
        var request = new DocumentRequest("https://example.com/start") { Headers = [new("Authorization", "Bearer token"), new("X-Custom", "value")] };
        var resource = await DocumentLoader.Create(client).LoadAsync(request, TestContext.Current.CancellationToken);

        Assert.NotNull(resource);
        Assert.Equal("https://example.com/final", resource.Url);
        Assert.Equal(expected, string.Join(";", authorizations));
    }

    [Fact]
    public async Task LoadAsync_OtherSchemes_AreNetworkErrors()
    {
        using var handler = new StubHandler(_ => throw new InvalidOperationException("No request expected"));
        using var client = new HttpClient(handler);
        var loader = DocumentLoader.Create(client);
        Assert.Null(await loader.LoadAsync(new DocumentRequest("file:///etc/passwd"), TestContext.Current.CancellationToken));
        Assert.Null(await loader.LoadAsync(new DocumentRequest("data:text/html,test"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BrowsingContext_DecodesTheResponse()
    {
        using var handler = new StubHandler(request =>
        {
            // No charset parameter: the <meta charset> declares the encoding
            var bytes = System.Text.Encoding.Latin1.GetBytes("<meta charset=windows-1252><title>café</title>");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        });

        using var client = new HttpClient(handler);
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = DocumentLoader.Create(client) });
        var document = context.Navigate("https://example.com/", _ => "<iframe src='frame.html'></iframe>");
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);

        var frameDocument = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!;
        Assert.Equal("café", frameDocument.Title);
        Assert.Equal("windows-1252", frameDocument.CharacterSet);
        Assert.Equal("https://example.com/frame.html", frameDocument.Url);
    }

    [Fact]
    public async Task BrowsingContext_ParsesTheDocumentOfANavigationAsItsBodyArrives()
    {
        var body = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        using var handler = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChannelStream(body.Reader)) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html") { CharSet = "utf-8" };
            return response;
        });

        using var client = new HttpClient(handler);
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = DocumentLoader.Create(client) });
        context.Navigate("https://example.com/");
        body.Writer.TryWrite("<p id=a>a</p>"u8.ToArray());
        await context.EventLoop.RunUntilAsync(() => context.Document.GetElementById("a") is not null, TestContext.Current.CancellationToken);
        var document = context.Document;
        Assert.Equal(DocumentReadyState.Loading, document.ReadyState);

        body.Writer.TryWrite("<p id=b>b</p>"u8.ToArray());
        body.Writer.Complete();
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(document.GetElementById("b"));
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
    }

    [Theory]
    [InlineData(100, true, true)]
    [InlineData(101, true, false)]
    [InlineData(100, false, true)]
    [InlineData(101, false, false)]
    public async Task LoadAsync_BodyLongerThanTheLimit_IsANetworkError(int length, bool hasContentLength, bool expected)
    {
        using var handler = new StubHandler(_ =>
        {
            var body = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
            body.Writer.TryWrite(new byte[length]);
            body.Writer.Complete();
            HttpContent content = hasContentLength ? new ByteArrayContent(new byte[length]) : new StreamContent(new ChannelStream(body.Reader));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        using var client = new HttpClient(handler);
        var resource = await DocumentLoader.Create(client, maxResponseBodyLength: 100).LoadAsync(new DocumentRequest("https://example.com/"), TestContext.Current.CancellationToken);
        Assert.Equal(expected, resource is not null);
    }

    [Fact]
    public async Task LoadAsync_StreamedBodyLongerThanTheLimit_Throws()
    {
        using var handler = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[20_000]) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html");
            return response;
        });

        using var client = new HttpClient(handler);
        // The document of a navigation is read as it arrives
        var resource = await DocumentLoader.Create(client, maxResponseBodyLength: 10_000).LoadAsync(new DocumentRequest("https://example.com/") { Mode = RequestMode.Navigate }, TestContext.Current.CancellationToken);
        Assert.NotNull(resource?.RemainingContentBytes);
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var chunk in resource.RemainingContentBytes)
            {
            }
        });
    }

    [Fact]
    public async Task LoadAsync_BodyThatStopsArriving_IsANetworkError()
    {
        var body = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        body.Writer.TryWrite([1, 2, 3]);
        using var handler = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ChannelStream(body.Reader)) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
            return response;
        });

        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(200) };
        Assert.Null(await DocumentLoader.Create(client).LoadAsync(new DocumentRequest("https://example.com/"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("fetch(url).catch(() => {})", "", false)]
    [InlineData("load(Object.assign(document.createElement('script'), { crossOrigin: 'anonymous', src: url }))", "", false)]
    [InlineData("load(Object.assign(document.createElement('img'), { src: url }))", "Cross-Origin-Resource-Policy: same-origin\r\n", false)]
    [InlineData("new Promise(resolve => { const xhr = new XMLHttpRequest(); xhr.open('GET', url, false); try { xhr.send() } catch { } resolve() })", "", false)]
    [InlineData("load(Object.assign(document.createElement('img'), { src: url }))", "Location: /end\r\n", true)]
    public async Task BrowsingContext_BlockedResponses_CloseTheirConnections(string load, string headers, bool redirect)
    {
        // The responses without Access-Control-Allow-Origin have a body that is not received: the page needs their connections
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var openConnections = 0;
        var acceptedConnections = 0;
        var server = Task.Run(async () =>
        {
            while (true)
            {
                var connection = await listener.AcceptTcpClientAsync(stop.Token);
                Interlocked.Increment(ref openConnections);
                Interlocked.Increment(ref acceptedConnections);
                _ = Task.Run(async () =>
                {
                    using (connection)
                    {
                        try
                        {
                            var stream = connection.GetStream();
                            var buffer = new byte[4096];
                            _ = await stream.ReadAsync(buffer, stop.Token);
                            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(redirect ? "302 Found" : "200 OK")}\r\nContent-Type: text/plain\r\n{headers}Content-Length: 100000000\r\n\r\nbody"), stop.Token);

                            // The client closes the connection
                            while (await stream.ReadAsync(buffer, stop.Token) > 0)
                            {
                            }
                        }
                        catch (Exception ex) when (ex is IOException or OperationCanceledException)
                        {
                        }
                    }

                    Interlocked.Decrement(ref openConnections);
                }, CancellationToken.None);
            }
        }, TestContext.Current.CancellationToken);

        var engine = Scripting.TestScriptEngines.Create();
        using var handler = new SocketsHttpHandler { MaxConnectionsPerServer = 2, AllowAutoRedirect = false };

        // (a synchronous request blocks the event loop: when it waits for the body, the requests last longer than the timeout of the test)
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = DocumentLoader.Create(client), ScriptEngine = engine });
        var document = context.Navigate("http://localhost/", _ => $$"""
            <script>
              function load(element) {
                document.documentElement.append(element);
                return new Promise(resolve => { element.onload = element.onerror = resolve; });
              }

              (async () => {
                for (let i = 0; i < {{(redirect ? 1 : 6)}}; i++) {
                  const url = 'http://127.0.0.1:{{port}}/' + i;
                  await {{load}};
                }

                document.title = 'done';
              })();
            </script>
            """);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        await context.EventLoop.RunUntilAsync(() => document.Title == "done", timeout.Token);
        Assert.False(timeout.IsCancellationRequested);

        // (the redirect is followed until the limit of the fetch standard, 20 redirects)
        Assert.Equal(redirect ? 21 : 6, Volatile.Read(ref acceptedConnections));
        while (Volatile.Read(ref openConnections) > 0)
        {
            await Task.Delay(5, timeout.Token);
        }

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server);
        context.Dispose();
        Scripting.TestScriptEngines.Dispose(engine);
    }

    [Fact]
    public async Task BrowsingContext_Dispose_ReleasesTheBodyOfTheDocumentBeingParsed()
    {
        var body = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        var stream = new ChannelStream(body.Reader);
        using var handler = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html") { CharSet = "utf-8" };
            return response;
        });

        using var client = new HttpClient(handler);
        var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = DocumentLoader.Create(client) });
        context.Navigate("https://example.com/");
        body.Writer.TryWrite("<p id=a>a</p>"u8.ToArray());
        await context.EventLoop.RunUntilAsync(() => context.Document.GetElementById("a") is not null, TestContext.Current.CancellationToken);
        Assert.False(stream.IsDisposed);

        // The end of the body never arrives. The canceled read releases the stream on another thread
        context.Dispose();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        while (!stream.IsDisposed)
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    [Fact]
    public async Task LoadAsync_StreamedBody_UsesLargerChunksWhenTheDataIsAvailable()
    {
        var content = new byte[1024 * 1024];
        for (var i = 0; i < content.Length; i++)
        {
            content[i] = (byte)(i % 251);
        }

        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
        using var client = new HttpClient(handler);
        var resource = await DocumentLoader.Create(client).LoadAsync(new DocumentRequest("https://example.com/") { StreamsResponseBody = true, FollowRedirects = false }, TestContext.Current.CancellationToken);
        Assert.NotNull(resource?.RemainingContentBytes);
        var chunks = new List<byte[]>();
        await foreach (var chunk in resource.RemainingContentBytes.WithCancellation(TestContext.Current.CancellationToken))
        {
            chunks.Add(chunk.ToArray());
        }

        Assert.Equal(content, chunks.SelectMany(chunk => chunk).ToArray());
        Assert.All(chunks, chunk => Assert.True(chunk.Length <= 64 * 1024));
        Assert.True(chunks.Count < 32, $"{chunks.Count} chunks");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadAsync_StreamedBody_ReusesTheMemoryOfTheChunksOnlyWhenTheReaderAllowsIt(bool reuse)
    {
        var content = new byte[1024 * 1024];
        for (var i = 0; i < content.Length; i++)
        {
            content[i] = (byte)(i % 251);
        }

        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
        using var client = new HttpClient(handler);
        var resource = await DocumentLoader.Create(client).LoadAsync(new DocumentRequest("https://example.com/") { StreamsResponseBody = true, FollowRedirects = false }, TestContext.Current.CancellationToken);
        Assert.NotNull(resource?.RemainingContentBytes);
        if (reuse)
        {
            ((IReusableChunksBody)resource.RemainingContentBytes).ReuseChunks();
        }

        // The application can keep the chunks: their content is only read at the end
        var memories = new HashSet<ReadOnlyMemory<byte>>();
        var chunks = new List<ReadOnlyMemory<byte>>();
        await foreach (var chunk in resource.RemainingContentBytes.WithCancellation(TestContext.Current.CancellationToken))
        {
            memories.Add(chunk);
            chunks.Add(reuse ? chunk.ToArray() : chunk);
        }

        Assert.Equal(content, chunks.SelectMany(chunk => chunk.ToArray()).ToArray());
        if (reuse)
        {
            // 8, 16, 32 and 64 KB, then the end of the body in the last buffer
            Assert.Equal(5, memories.Count);
        }
        else
        {
            Assert.Equal(chunks.Count, memories.Count);
        }
    }

    /// <summary>A stream whose bytes are written to a channel.</summary>
    private sealed class ChannelStream(System.Threading.Channels.ChannelReader<byte[]> reader) : Stream
    {
        private ReadOnlyMemory<byte> _current;

        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_current.IsEmpty)
            {
                if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                    return 0;

                if (reader.TryRead(out var chunk))
                {
                    _current = chunk;
                }
            }

            var count = Math.Min(buffer.Length, _current.Length);
            _current[..count].CopyTo(buffer);
            _current = _current[count..];
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = respond(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}
