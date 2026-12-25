using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

/// <summary>Local Network Access (https://wicg.github.io/local-network-access/): the requests of a public site to the local network.</summary>
public sealed class LocalNetworkAccessTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly ScriptEngine _engine = TestScriptEngines.Create();
    private readonly List<string> _requests = [];
    private readonly List<string> _prompts = [];
    private PermissionStore _permissions = new();
    private Func<DocumentRequest, DocumentResource?>? _handler;
    private Action<DocumentRequest, CancellationToken>? _onLoad;

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    /// <summary>Loads a page of a public site (https://example.com/) whose script sets the title of the document.</summary>
    private Document Load(string script, PermissionState answer = PermissionState.Denied, IPAddressSpace? pageAddressSpace = IPAddressSpace.Public, WebPlatformFeatures? features = null, string headers = "", string url = "https://example.com/")
    {
        var html = $$"""
            <script>
            const request = (url, init) => fetch(url, init).then(r => r.text()).then(text => document.title += text + ';', () => document.title += 'error;');
            {{script}}
            </script>
            """;
        _permissions = new PermissionStore();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = new Loader(this, html, pageAddressSpace, headers),
            Features = features ?? new WebPlatformFeatures(),
            Permissions = _permissions,
            RequestPermission = (_, name) =>
            {
                _prompts.Add(name);
                return answer;
            },
        });
        context.Navigate(url);
        _contexts.EventLoop.RunUntilIdle();
        return context.Document;
    }

    /// <summary>The hosts whose name starts with "local" or "loopback" are in these address spaces, "unknown" is not known, and the others are public.</summary>
    private sealed class Loader(LocalNetworkAccessTests test, string html, IPAddressSpace? pageAddressSpace, string permissionsPolicy) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            if (request.Destination == RequestDestination.Document)
            {
                List<KeyValuePair<string, string>> headers = [new("Content-Type", "text/html")];
                if (permissionsPolicy.Length > 0)
                {
                    headers.Add(new("Permissions-Policy", permissionsPolicy));
                }

                return ValueTask.FromResult<DocumentResource?>(new DocumentResource(html) { Headers = headers, AddressSpace = pageAddressSpace });
            }

            test._requests.Add(request.Url);
            test._onLoad?.Invoke(request, cancellationToken);
            if (test._handler?.Invoke(request) is { } resource)
                return ValueTask.FromResult<DocumentResource?>(resource);

            var host = new Uri(request.Url).Host;
            return ValueTask.FromResult<DocumentResource?>(new DocumentResource("ok")
            {
                Headers = [new("Access-Control-Allow-Origin", "*"), new("Cache-Control", "max-age=1000"), new("Content-Type", "text/plain")],
                AddressSpace = host.Split('.', '-')[0] switch
                {
                    "local" => IPAddressSpace.Local,
                    "loopback" => IPAddressSpace.Loopback,
                    "unknown" => null,
                    _ when IPAddress.TryParse(host, out _) => null,
                    _ => IPAddressSpace.Public,
                },
            });
        }
    }

    [Fact]
    public async Task BlockedResponse_ReleasesItsBody()
    {
        // The address space of the host is known with its response, whose body is not received
        CancellationToken bodyToken = default;
        var body = System.Threading.Channels.Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        _handler = request => request.Url == "https://unknown.example/body"
            ? new DocumentResource(ReadOnlyMemory<byte>.Empty) { Headers = [new("Access-Control-Allow-Origin", "*")], AddressSpace = IPAddressSpace.Local, RemainingContentBytes = body.Reader.ReadAllAsync(CancellationToken.None) }
            : null;
        _onLoad = (request, cancellationToken) =>
        {
            if (request.Url == "https://unknown.example/body")
            {
                bodyToken = cancellationToken;
            }
        };
        var document = Load("request('https://unknown.example/body')");
        await _contexts.WaitUntilAsync(() => document.Title == "error;", () => document.Title);
        Assert.True(bodyToken.IsCancellationRequested);
    }

    [Theory]
    [InlineData("8.8.8.8", IPAddressSpace.Public)]
    [InlineData("127.0.0.1", IPAddressSpace.Loopback)]
    [InlineData("127.255.255.255", IPAddressSpace.Loopback)]
    [InlineData("10.1.2.3", IPAddressSpace.Local)]
    [InlineData("100.64.0.1", IPAddressSpace.Local)]
    [InlineData("100.128.0.1", IPAddressSpace.Public)]
    [InlineData("172.15.255.255", IPAddressSpace.Public)]
    [InlineData("172.16.0.0", IPAddressSpace.Local)]
    [InlineData("172.31.255.255", IPAddressSpace.Local)]
    [InlineData("172.32.0.0", IPAddressSpace.Public)]
    [InlineData("192.168.1.1", IPAddressSpace.Local)]
    [InlineData("198.18.0.1", IPAddressSpace.Loopback)]
    [InlineData("169.254.169.254", IPAddressSpace.Local)]
    [InlineData("0.0.0.0", IPAddressSpace.Loopback)]
    [InlineData("0.0.0.1", IPAddressSpace.Local)]
    [InlineData("::", IPAddressSpace.Loopback)]
    [InlineData("::1", IPAddressSpace.Loopback)]
    [InlineData("fd00::1", IPAddressSpace.Local)]
    [InlineData("fe80::1", IPAddressSpace.Local)]
    [InlineData("fe80::1%3", IPAddressSpace.Local)]
    [InlineData("2001:db8::1", IPAddressSpace.Local)]
    [InlineData("2606:4700::1111", IPAddressSpace.Public)]
    [InlineData("::ffff:127.0.0.1", IPAddressSpace.Loopback)]
    [InlineData("::ffff:192.168.1.1", IPAddressSpace.Local)]
    [InlineData("::ffff:8.8.8.8", IPAddressSpace.Public)]
    public void GetAddressSpace_ReturnsTheSpaceOfTheAddressBlock(string address, IPAddressSpace expected)
    {
        Assert.Equal(expected, DocumentLoader.GetAddressSpace(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("https://local.test/", "local-network")]
    [InlineData("https://loopback.test/", "loopback-network")]
    public void Fetch_FromAPublicDocument_AsksForThePermission(string url, string permission)
    {
        Assert.Equal("ok;", Load($"request('{url}')", PermissionState.Granted).Title);
        Assert.Equal([permission], _prompts);

        Assert.Equal("error;", Load($"request('{url}')", PermissionState.Denied).Title);
        Assert.Equal([permission, permission], _prompts);
    }

    [Theory]
    [InlineData("https://other.example/", IPAddressSpace.Public)]
    [InlineData("https://unknown.example/", IPAddressSpace.Public)]
    [InlineData("https://local.test/", null)]
    [InlineData("https://local.test/", IPAddressSpace.Local)]
    [InlineData("https://loopback.test/", IPAddressSpace.Loopback)]
    public void Fetch_OtherAddressSpaces_AreNotChecked(string url, IPAddressSpace? pageAddressSpace)
    {
        Assert.Equal("ok;", Load($"request('{url}')", pageAddressSpace: pageAddressSpace).Title);
        Assert.Empty(_prompts);
    }

    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://localhost/")]
    [InlineData("https://192.168.1.1/")]
    public void Fetch_HostWhoseAddressIsKnown_IsNotSentWithoutThePermission(string url)
    {
        Assert.Equal("error;", Load($"request('{url}')").Title);
        Assert.Empty(_requests);
        Assert.Single(_prompts);
    }

    [Fact]
    public void Fetch_NotASecureContext_IsDeniedWithoutPrompt()
    {
        Assert.Equal("error;", Load("request('http://local.test/')", PermissionState.Granted, url: "http://example.com/").Title);
        Assert.Empty(_prompts);
    }

    [Fact]
    public void Fetch_PermissionsPolicy_DisablesTheFeature()
    {
        Assert.Equal("error;ok;", Load("request('https://local.test/').then(() => request('https://loopback.test/'))", PermissionState.Granted, headers: "local-network=()").Title);
        Assert.Equal(["loopback-network"], _prompts);
    }

    [Fact]
    public void Fetch_FeatureDisabled_IsNotChecked()
    {
        Assert.Equal("ok;", Load("request('https://local.test/')", features: new WebPlatformFeatures { LocalNetworkAccessEnabled = false }).Title);
        Assert.Empty(_prompts);
    }

    [Theory]
    [InlineData("'https://local.test/', { targetAddressSpace: 'local' }", "ok;")]
    [InlineData("'https://local.test/', { targetAddressSpace: 'loopback' }", "error;")]
    [InlineData("'https://other.example/', { targetAddressSpace: 'local' }", "error;")]
    [InlineData("'https://other.example/', { targetAddressSpace: 'public' }", "ok;")]
    [InlineData("'http://local.test/', { targetAddressSpace: 'local' }", "ok;")] // Exempt from the mixed content checks
    [InlineData("'http://local.test/'", "error;")]
    [InlineData("'http://192.168.1.1/'", "ok;")]
    [InlineData("'http://local-printer.local/'", "ok;")]
    [InlineData("'http://other.example/', { targetAddressSpace: 'local' }", "error;")] // The exemption needs a response of the local network
    [InlineData("'http://unknown.example/', { targetAddressSpace: 'local' }", "error;")]
    [InlineData("'http://loopback.test/', { targetAddressSpace: 'loopback' }", "error;")]
    public void Fetch_TargetAddressSpace(string arguments, string expected)
    {
        Assert.Equal(expected, Load($"request({arguments})", PermissionState.Granted).Title);
    }

    [Fact]
    public void Fetch_HttpLocalAddressFromAnUnknownAddressSpace_IsMixedContent()
    {
        Assert.Equal("error;", Load("request('http://192.168.1.1/', { targetAddressSpace: 'local' })", PermissionState.Granted, pageAddressSpace: null).Title);
        Assert.Empty(_requests);
    }

    [Theory]
    [InlineData(IPAddressSpace.Local, "01234;0123456789;ok;error;", 2)]
    [InlineData(IPAddressSpace.Public, "01234;abcdefghij;ok;abcdefghij;", 3)] // The parts of different address spaces are not combined
    public void Fetch_CompletedCachedRange_IsCheckedOnceThePermissionIsRevoked(IPAddressSpace secondAddressSpace, string expected, int expectedRequests)
    {
        _handler = request =>
        {
            if (request.Url == "https://example.com/revoke")
            {
                _permissions.SetState("local-network", PermissionState.Denied);
            }

            if (request.Url != "https://partial.test/")
                return null;

            return HeaderList.Get(request.Headers, "Range") switch
            {
                "bytes=0-4" => CreateResource("01234", "bytes 0-4/10", IPAddressSpace.Local),
                "bytes=5-" => CreateResource("56789", "bytes 5-9/10", secondAddressSpace),
                _ => CreateResource("abcdefghij", contentRange: null, secondAddressSpace),
            };
        };

        var document = Load("""
            (async () => {
              await request('https://partial.test/', { headers: { Range: 'bytes=0-4' } });
              await request('https://partial.test/');
              await request('/revoke');
              await request('https://partial.test/');
            })();
            """, PermissionState.Granted);

        Assert.Equal(expected, document.Title);
        Assert.Equal(expectedRequests, _requests.Count(url => url == "https://partial.test/"));

        static DocumentResource CreateResource(string content, string? contentRange, IPAddressSpace addressSpace)
        {
            List<KeyValuePair<string, string>> headers = [new("Access-Control-Allow-Origin", "*"), new("Cache-Control", "max-age=3600"), new("ETag", "\"v1\"")];
            if (contentRange is not null)
            {
                headers.Add(new("Content-Range", contentRange));
            }

            return new DocumentResource(content) { StatusCode = contentRange is null ? 200 : 206, Headers = headers, AddressSpace = addressSpace };
        }
    }

    [Theory]
    [InlineData(true, "true,true")]
    [InlineData(false, "false,false")]
    public void RequestInit_TargetAddressSpace_IsReadOnlyWhenTheFeatureIsEnabled(bool enabled, string expected)
    {
        var document = Load("""
            let read = false;
            let thrown = false;
            try { new Request('/', { get targetAddressSpace() { read = true; throw new Error(); } }); } catch { thrown = true; }
            document.title = [read, thrown];
            """, features: new WebPlatformFeatures { LocalNetworkAccessEnabled = enabled });
        Assert.Equal(expected, document.Title);
    }

    [Fact]
    public void Request_TargetAddressSpace()
    {
        var document = Load("""
            const request1 = new Request('/', { targetAddressSpace: 'local' });
            let error;
            try { new Request('/', { targetAddressSpace: 'private' }); } catch (e) { error = e.name; }
            document.title = [new Request('/').targetAddressSpace, request1.targetAddressSpace, request1.clone().targetAddressSpace, new Request(request1).targetAddressSpace, new Request(request1, { targetAddressSpace: 'loopback' }).targetAddressSpace, error];
            """);
        Assert.Equal("public,local,local,local,loopback,TypeError", document.Title);
    }

    [Fact]
    public async Task SharedLoader_TellsTheAddressSpaceOfTheServer()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096], TestContext.Current.CancellationToken);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray(), TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);

        var resource = await DocumentLoader.Create().LoadAsync(new DocumentRequest($"http://127.0.0.1:{port}/"), TestContext.Current.CancellationToken);
        await server;

        Assert.NotNull(resource);
        Assert.Equal(IPAddressSpace.Loopback, resource.AddressSpace);
    }
}
