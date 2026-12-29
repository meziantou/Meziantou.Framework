using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meziantou.DnsProxy;
using Meziantou.DnsProxy.Forwarding;
using Meziantou.Framework.DnsClient;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using DnsClientType = Meziantou.Framework.DnsClient.DnsClient;

namespace Meziantou.Framework.DnsProxy.Tests;

public sealed class UpstreamDnsClientFactoryTests
{
    private static readonly FieldInfo DnsClientOptionsField = typeof(DnsClientType).GetField("_options", BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Fact]
    public void UpstreamDnsClientFactory_UsesConfiguredUpstreams()
    {
        var options = Options.Create(new DnsProxyOptions
        {
            Upstreams =
            [
                new UpstreamServerOption
                {
                    Name = "Custom",
                    Url = new Uri("https://1.1.1.1/dns-query"),
                },
            ],
        });

        using var factory = new UpstreamDnsClientFactory(options, TimeProvider.System, NullLogger<UpstreamDnsClientFactory>.Instance);
        var upstreams = factory.GetUpstreamDetails();

        var upstream = Assert.Single(upstreams);
        Assert.Equal("Custom (https://1.1.1.1/dns-query)", upstream.DisplayName);
        Assert.Equal("https://1.1.1.1/dns-query", upstream.Endpoint);
    }

    [Fact]
    public void UpstreamDnsClientFactory_UsesConfiguredDnssecValidationMode()
    {
        var options = Options.Create(new DnsProxyOptions
        {
            DnssecValidationMode = DnssecValidationMode.Local,
            Upstreams =
            [
                new UpstreamServerOption
                {
                    Name = "Custom",
                    Url = new Uri("https://1.1.1.1/dns-query"),
                },
            ],
        });

        using var factory = new UpstreamDnsClientFactory(options, TimeProvider.System, NullLogger<UpstreamDnsClientFactory>.Instance);
        var upstream = Assert.Single(factory.GetUpstreamDetails());
        var clientOptions = Assert.IsType<DnsClientOptions>(DnsClientOptionsField.GetValue(upstream.Client));

        Assert.Equal(DnssecValidationMode.Local, clientOptions.DnssecValidationMode);
    }

    [Theory]
    [InlineData("udp://[::1]:5353", "[::1]:5353")]
    [InlineData("tcp://[::1]:5353", "[::1]:5353")]
    [InlineData("tls://[2001:db8::1]:853", "[2001:db8::1]:853")]
    [InlineData("quic://[2001:db8::1]:853", "[2001:db8::1]:853")]
    [InlineData("udp://[2001:db8::1]", "2001:db8::1")]
    [InlineData("tcp://[2001:db8::1]", "2001:db8::1")]
    [InlineData("tls://[2001:db8::1]", "2001:db8::1")]
    [InlineData("quic://[2001:db8::1]", "2001:db8::1")]
    [InlineData("https://[2001:db8::1]/dns-query", "https://[2001:db8::1]/dns-query")]
    [InlineData("h3://[2001:db8::1]/dns-query", "https://[2001:db8::1]/dns-query")]
    [InlineData("udp://192.0.2.1:5353", "192.0.2.1:5353")]
    [InlineData("tls://192.0.2.1", "192.0.2.1")]
    public void UpstreamDnsClientFactory_IPAddress_CreatesClient(string url, string expectedEndpoint)
    {
        global::Xunit.Assert.SkipUnless(QuicConnection.IsSupported || !url.StartsWith("quic", StringComparison.Ordinal), "QUIC is not supported");

        var options = Options.Create(new DnsProxyOptions { Upstreams = [new UpstreamServerOption { Url = new Uri(url) }] });
        using var factory = new UpstreamDnsClientFactory(options, TimeProvider.System, NullLogger<UpstreamDnsClientFactory>.Instance);

        Assert.Equal(expectedEndpoint, Assert.Single(factory.GetUpstreamDetails()).Endpoint);
    }

    [Fact]
    public void UpstreamDnsClientFactory_Http3Upstream_OnlyUsesHttp3WhenItIsSupported()
    {
        var options = Options.Create(new DnsProxyOptions { Upstreams = [new UpstreamServerOption { Url = new Uri("h3://192.0.2.1/dns-query") }] });
        var logger = new ListLogger<UpstreamDnsClientFactory>();
        using var factory = new UpstreamDnsClientFactory(options, TimeProvider.System, logger);
        var clientOptions = Assert.IsType<DnsClientOptions>(DnsClientOptionsField.GetValue(Assert.Single(factory.GetUpstreamDetails()).Client));

        if (QuicConnection.IsSupported)
        {
            Assert.Equal(HttpVersion.Version30, clientOptions.HttpVersion);
            Assert.Equal(HttpVersionPolicy.RequestVersionExact, clientOptions.HttpVersionPolicy);
            Assert.Empty(logger.Messages);
        }
        else
        {
            Assert.Equal(HttpVersion.Version20, clientOptions.HttpVersion);
            Assert.Contains("HTTP/3 is not supported", Assert.Single(logger.Messages));
        }
    }

    [Fact]
    public async Task Http3Upstream_IsResolvedWithTheBootstrapServers()
    {
        global::Xunit.Assert.SkipUnless(QuicConnection.IsSupported, "QUIC is not supported");

        // Kestrel does not support a dynamic port for HTTP/3
        using var certificate = CreateCertificate("dns.example");
        var port = GetAvailableUdpPort();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http3;
            listenOptions.UseHttps(certificate);
        }));
        await using var app = builder.Build();
        app.MapGet("/", (HttpContext context) => $"{context.Request.Protocol} {context.Request.Host}");
        await app.StartAsync(XunitCancellationToken);

        await using var bootstrapServer = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A) { AnsweredIPv4Address = IPAddress.Loopback };
        var resolver = new BootstrapDnsResolver([bootstrapServer.EndPoint], TimeProvider.System);
        using var chainPolicyRoot = X509CertificateLoader.LoadCertificate(certificate.RawData);
        var chainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        chainPolicy.CustomTrustStore.Add(chainPolicyRoot);
        using var innerHandler = UpstreamDnsClientFactory.CreateHttpHandler(useHttp3: false, resolver, TimeProvider.System, NullLogger.Instance, new SslClientAuthenticationOptions { CertificateChainPolicy = chainPolicy });

        // The server does not support HTTP/2, so a slow machine must have the time to open the HTTP/3 connection
        using var handler = new Http3FallbackHandler(innerHandler, resolver, TimeProvider.System, NullLogger.Instance) { Http3Timeout = TimeSpan.FromMinutes(1) };
        using var client = new HttpClient(handler)
        {
            DefaultRequestVersion = HttpVersion.Version30,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };

        // The certificate is checked against the name of the URL, not the address the request is sent to
        Assert.Equal($"HTTP/3 dns.example:{port}", await client.GetStringAsync($"https://dns.example:{port}/", XunitCancellationToken));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync($"https://other.example:{port}/", XunitCancellationToken));
    }

    [Fact]
    public async Task Http3Upstream_NetworkThatBlocksUdp_UsesHttp2()
    {
        global::Xunit.Assert.SkipUnless(QuicConnection.IsSupported, "QUIC is not supported");

        using var certificate = CreateCertificate("dns.example");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http2;
            listenOptions.UseHttps(certificate);
        }));
        await using var app = builder.Build();
        app.MapPost("/", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            return $"{context.Request.Protocol} {context.Request.Host} {await reader.ReadToEndAsync(context.RequestAborted)}";
        });
        await app.StartAsync(XunitCancellationToken);
        var port = new Uri(app.Urls.Single()).Port;

        // Nothing answers the packets sent to this port, as when a firewall drops them
        using var silentServer = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        silentServer.Bind(new IPEndPoint(IPAddress.Loopback, port));

        await using var bootstrapServer = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A, FakeBootstrapDnsServer.Aaaa) { AnsweredIPv4Address = IPAddress.Loopback };
        var resolver = new BootstrapDnsResolver([bootstrapServer.EndPoint], TimeProvider.System);
        using var root = X509CertificateLoader.LoadCertificate(certificate.RawData);
        var chainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        chainPolicy.CustomTrustStore.Add(root);
        var logger = new ListLogger<UpstreamDnsClientFactory>();
        using var handler = UpstreamDnsClientFactory.CreateHttpHandler(useHttp3: true, resolver, TimeProvider.System, logger, new SslClientAuthenticationOptions { CertificateChainPolicy = chainPolicy });
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };

        for (var i = 0; i < 3; i++)
        {
            using var content = new StringContent("query");
            using var response = await client.PostAsync($"https://dns.example:{port}/", content, XunitCancellationToken);
            Assert.Equal($"HTTP/2 dns.example:{port} query", await response.Content.ReadAsStringAsync(XunitCancellationToken));
        }

        Assert.Contains("does not answer over HTTP/3", Assert.Single(logger.Messages));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation", Justification = "The local server has a self-signed certificate")]
    public async Task HttpUpstream_ManyQueriesWithoutAnswer_DoNotBlockTheNextOnes(bool useHttp3)
    {
        global::Xunit.Assert.SkipUnless(!useHttp3 || QuicConnection.IsSupported, "QUIC is not supported");

        // The number of requests that Kestrel handles at once for a connection by default, as many servers
        const int MaxRequestsPerConnection = 100;
        using var certificate = CreateCertificate("dns.example");
        var port = useHttp3 ? GetAvailableUdpPort() : 0;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.Http2.MaxStreamsPerConnection = MaxRequestsPerConnection;
            options.Listen(IPAddress.Loopback, port, listenOptions =>
            {
                listenOptions.Protocols = useHttp3 ? HttpProtocols.Http3 : HttpProtocols.Http2;
                listenOptions.UseHttps(certificate);
            });
        });
        await using var app = builder.Build();
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var received = new SemaphoreSlim(0);
        var connectionIds = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        app.MapGet("/held", async (HttpContext context) =>
        {
            connectionIds.TryAdd(context.Connection.Id, true);
            received.Release();
            await released.Task.WaitAsync(context.RequestAborted);
            return "held";
        });
        app.MapGet("/", (HttpContext context) =>
        {
            connectionIds.TryAdd(context.Connection.Id, true);
            return context.Request.Protocol;
        });
        await app.StartAsync(XunitCancellationToken);
        port = new Uri(app.Urls.Single()).Port;

        await using var bootstrapServer = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A) { AnsweredIPv4Address = IPAddress.Loopback };
        var resolver = new BootstrapDnsResolver([bootstrapServer.EndPoint], TimeProvider.System);
        using var innerHandler = UpstreamDnsClientFactory.CreateHttpHandler(useHttp3: false, resolver, TimeProvider.System, NullLogger.Instance, new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true });
        using var http3Handler = new Http3FallbackHandler(innerHandler, resolver, TimeProvider.System, NullLogger.Instance) { Http3Timeout = TimeSpan.FromMinutes(2) };
        using var client = new HttpClient(useHttp3 ? http3Handler : innerHandler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromMinutes(1),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };

        // The first request opens a connection that the other ones share
        var protocol = useHttp3 ? "HTTP/3" : "HTTP/2";
        Assert.Equal(protocol, await client.GetStringAsync($"https://dns.example:{port}/", XunitCancellationToken));
        var tasks = Enumerable.Range(0, MaxRequestsPerConnection).Select(_ => client.GetStringAsync($"https://dns.example:{port}/held", XunitCancellationToken)).ToArray();
        for (var i = 0; i < tasks.Length; i++)
        {
            await received.WaitAsync(XunitCancellationToken);
        }

        Assert.Equal(protocol, await client.GetStringAsync($"https://dns.example:{port}/", XunitCancellationToken));
        Assert.All(tasks, task => Assert.False(task.IsCompleted));
        Assert.HasCount(2, connectionIds);

        released.SetResult();
        Assert.All(await Task.WhenAll(tasks), content => Assert.Equal("held", content));
    }

    [Fact]
    public async Task HttpUpstream_Redirect_IsNotFollowed()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        var requestCount = 0;
        app.MapPost("/dns-query", () => Results.Redirect("/other", permanent: true, preserveMethod: true));
        app.MapPost("/other", () => Interlocked.Increment(ref requestCount));
        await app.StartAsync(XunitCancellationToken);

        using var handler = UpstreamDnsClientFactory.CreateHttpHandler(useHttp3: false, bootstrapResolver: null, TimeProvider.System, NullLogger.Instance);
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(1) };
        using var content = new StringContent("query");
        using var response = await client.PostAsync(app.Urls.Single() + "/dns-query", content, XunitCancellationToken);

        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.Equal(0, Volatile.Read(ref requestCount));
    }

    [Fact]
    public async Task Http3FallbackHandler_UsesHttp2UntilHttp3Answers()
    {
        var timeProvider = new ManualTimeProvider();
        var logger = new ListLogger<UpstreamDnsClientFactory>();
        var isHttp3Blocked = true;
        await using var bootstrapServer = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A, FakeBootstrapDnsServer.Aaaa);
        var resolver = new BootstrapDnsResolver([bootstrapServer.EndPoint], TimeProvider.System);
        using var innerHandler = new RecordingHandler(async (request, cancellationToken) =>
        {
            if (request.Version == HttpVersion.Version30 && isHttp3Blocked)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var handler = new Http3FallbackHandler(innerHandler, resolver, timeProvider, logger) { Http3Timeout = TimeSpan.FromMilliseconds(50) };
        using var client = new HttpClient(handler);
        var http3Request = $"https://{FakeBootstrapDnsServer.IPv4Address}/ Host=dns.example 3.0 RequestVersionExact";
        var http2Request = "https://dns.example/ Host= 2.0 RequestVersionOrLower";

        // Only the first request waits for HTTP/3
        await SendAsync(count: 3);
        Assert.Equal([http3Request, http2Request, http2Request, http2Request], innerHandler.TakeRequests());

        timeProvider.UtcNow += Http3FallbackHandler.Http2Duration - TimeSpan.FromSeconds(1);
        await SendAsync(count: 1);
        Assert.Equal([http2Request], innerHandler.TakeRequests());

        // One request tries HTTP/3 again after the period, and starts another period when it fails
        timeProvider.UtcNow += TimeSpan.FromSeconds(1);
        await SendAsync(count: 2);
        Assert.Equal([http3Request, http2Request, http2Request], innerHandler.TakeRequests());

        isHttp3Blocked = false;
        timeProvider.UtcNow += Http3FallbackHandler.Http2Duration;
        await SendAsync(count: 2);
        Assert.Equal([http3Request, http3Request], innerHandler.TakeRequests());
        Assert.Single(logger.Messages);

        async Task SendAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                using var response = await client.GetAsync("https://dns.example/", XunitCancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
        }
    }

    [Fact]
    public async Task Http3FallbackHandler_ServerThatDoesNotAnswerOverHttp2Either_TriesHttp3Again()
    {
        using var innerHandler = new RecordingHandler((request, _) => throw new HttpRequestException($"HTTP/{request.Version.Major}"));
        using var handler = new Http3FallbackHandler(innerHandler, bootstrapResolver: null, TimeProvider.System, NullLogger.Instance);
        using var client = new HttpClient(handler);

        for (var i = 0; i < 2; i++)
        {
            var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://dns.example/", XunitCancellationToken));
            Assert.Equal("HTTP/2", exception.Message);
        }

        var http3Request = "https://dns.example/ Host= 3.0 RequestVersionExact";
        var http2Request = "https://dns.example/ Host= 2.0 RequestVersionOrLower";
        Assert.Equal([http3Request, http2Request, http3Request, http2Request], innerHandler.TakeRequests());
    }

    [Fact]
    public async Task Http3FallbackHandler_SlowBootstrapServer_DoesNotDisableHttp3()
    {
        // The server does not answer the AAAA query, so the resolution takes much longer than the time limit of HTTP/3
        await using var bootstrapServer = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A);
        var resolver = new BootstrapDnsResolver([bootstrapServer.EndPoint], TimeProvider.System);
        using var innerHandler = new RecordingHandler((_, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var handler = new Http3FallbackHandler(innerHandler, resolver, TimeProvider.System, NullLogger.Instance) { Http3Timeout = TimeSpan.FromSeconds(1) };
        using var client = new HttpClient(handler);

        using var response = await client.GetAsync("https://dns.example/", XunitCancellationToken);

        Assert.Equal([$"https://{FakeBootstrapDnsServer.IPv4Address}/ Host=dns.example 3.0 RequestVersionExact"], innerHandler.TakeRequests());
    }

    [Fact]
    public async Task Http3FallbackHandler_CanceledRequest_DoesNotUseHttp2()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        using var innerHandler = new RecordingHandler(async (_, cancellationToken) =>
        {
            await cts.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Unreachable");
        });
        using var handler = new Http3FallbackHandler(innerHandler, bootstrapResolver: null, TimeProvider.System, NullLogger.Instance);
        using var client = new HttpClient(handler);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("https://dns.example/", cts.Token));

        Assert.Equal(["https://dns.example/ Host= 3.0 RequestVersionExact"], innerHandler.TakeRequests());
    }

    private static X509Certificate2 CreateCertificate(string dnsName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={dnsName}", key, HashAlgorithmName.SHA256);
        var subjectAlternativeName = new SubjectAlternativeNameBuilder();
        subjectAlternativeName.AddDnsName(dnsName);
        request.CertificateExtensions.Add(subjectAlternativeName.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // Schannel cannot use the ephemeral key of the created certificate. MsQuic built with OpenSSL (macOS, Linux) exports the key.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), password: null, X509KeyStorageFlags.Exportable);
    }

    private static int GetAvailableUdpPort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    [Theory]
    [InlineData("Cloudflare DoH", "https://cloudflare-dns.com/dns-query", "https://cloudflare-dns.com/dns-query")]
    [InlineData("Quad9 DoH", "https://dns.quad9.net/dns-query", "https://dns.quad9.net/dns-query")]
    [InlineData("NextDNS DoH", "https://dns.nextdns.io", "https://dns.nextdns.io/")]
    public void UpstreamDnsClientFactory_DefaultDohUpstream_CreatesClient(string name, string url, string expectedEndpoint)
    {
        var options = Options.Create(new DnsProxyOptions
        {
            BootstrapDnsServers = [],
            Upstreams =
            [
                new UpstreamServerOption
                {
                    Name = name,
                    Url = new Uri(url),
                },
            ],
        });

        using var factory = new UpstreamDnsClientFactory(options, TimeProvider.System, NullLogger<UpstreamDnsClientFactory>.Instance);
        var upstream = Assert.Single(factory.GetUpstreamDetails());

        Assert.Equal($"{name} ({url})", upstream.DisplayName);
        Assert.Equal(expectedEndpoint, upstream.Endpoint);
        Assert.NotNull(upstream.Client);
    }

    [Fact]
    public void UpstreamDnsClientFactory_UsesBootstrapDnsServers()
    {
        var options = Options.Create(new DnsProxyOptions
        {
            BootstrapDnsServers = ["127.0.0.1"],
            Upstreams =
            [
                new UpstreamServerOption
                {
                    Name = "Custom",
                    Url = new Uri("https://dns.example/dns-query"),
                },
            ],
        });

        using var factory = new UpstreamDnsClientFactory(options, TimeProvider.System, NullLogger<UpstreamDnsClientFactory>.Instance);
        var upstream = Assert.Single(factory.GetUpstreamDetails());
        var clientOptions = Assert.IsType<DnsClientOptions>(DnsClientOptionsField.GetValue(upstream.Client));
        var resolver = Assert.IsType<Func<string, IReadOnlyList<IPAddress>>>(clientOptions.ServerAddressResolver);

        Assert.Equal([IPAddress.Parse("192.0.2.1")], resolver("192.0.2.1"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BootstrapDnsResolver_FirstServerTimesOut_UsesTheNextServer(bool synchronous)
    {
        await using var unresponsiveServer = new FakeBootstrapDnsServer();
        await using var server = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A, FakeBootstrapDnsServer.Aaaa);
        var resolver = new BootstrapDnsResolver([unresponsiveServer.EndPoint, server.EndPoint], TimeProvider.System);

        var addresses = synchronous ? resolver.Resolve("dns.example") : await resolver.ResolveAsync("dns.example", XunitCancellationToken);

        Assert.Equal([FakeBootstrapDnsServer.IPv4Address, FakeBootstrapDnsServer.IPv6Address], addresses);
        Assert.Contains(FakeBootstrapDnsServer.A, unresponsiveServer.ReceivedQueryTypes);
        Assert.Contains(FakeBootstrapDnsServer.Aaaa, unresponsiveServer.ReceivedQueryTypes);
    }

    [Fact]
    public async Task BootstrapDnsResolver_AaaaQueryTimesOut_ReturnsTheIPv4Addresses()
    {
        await using var server = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A);
        await using var nextServer = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A, FakeBootstrapDnsServer.Aaaa);
        var resolver = new BootstrapDnsResolver([server.EndPoint, nextServer.EndPoint], TimeProvider.System);

        var addresses = await resolver.ResolveAsync("dns.example", XunitCancellationToken);

        Assert.Equal([FakeBootstrapDnsServer.IPv4Address], addresses);
        Assert.Contains(FakeBootstrapDnsServer.Aaaa, server.ReceivedQueryTypes);
        Assert.Empty(nextServer.ReceivedQueryTypes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BootstrapDnsResolver_NoServerAnswers_ReturnsNoAddress(bool synchronous)
    {
        await using var unresponsiveServer = new FakeBootstrapDnsServer();
        var resolver = new BootstrapDnsResolver([unresponsiveServer.EndPoint], TimeProvider.System);

        var addresses = synchronous ? resolver.Resolve("dns.example") : await resolver.ResolveAsync("dns.example", XunitCancellationToken);

        Assert.Empty(addresses);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BootstrapDnsResolver_BudgetRunsOut_ReturnsNoAddress(bool synchronous)
    {
        await using var unresponsiveServer1 = new FakeBootstrapDnsServer();
        await using var unresponsiveServer2 = new FakeBootstrapDnsServer();
        await using var unresponsiveServer3 = new FakeBootstrapDnsServer();
        await using var server = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A, FakeBootstrapDnsServer.Aaaa);
        var resolver = new BootstrapDnsResolver([unresponsiveServer1.EndPoint, unresponsiveServer2.EndPoint, unresponsiveServer3.EndPoint, server.EndPoint], TimeProvider.System);

        var addresses = synchronous ? resolver.Resolve("dns.example") : await resolver.ResolveAsync("dns.example", XunitCancellationToken);

        Assert.Empty(addresses);
        Assert.Empty(server.ReceivedQueryTypes);
    }

    [Fact]
    public async Task BootstrapDnsResolver_CallerCancelsAfterTheAAnswer_ThrowsOperationCanceledException()
    {
        await using var server = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A);
        var resolver = new BootstrapDnsResolver([server.EndPoint], TimeProvider.System);
        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);

        var resolveTask = resolver.ResolveAsync("dns.example", cancellationTokenSource.Token).AsTask();
        await server.AnswerSent.WaitAsync(XunitCancellationToken);

        // Cancel once the client has read the A answer, and long before the AAAA query times out
        cancellationTokenSource.CancelAfter(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await resolveTask);
    }

    [Fact]
    public async Task BootstrapDnsResolver_CallerCancels_ThrowsOperationCanceledException()
    {
        await using var unresponsiveServer = new FakeBootstrapDnsServer();
        await using var server = new FakeBootstrapDnsServer(FakeBootstrapDnsServer.A, FakeBootstrapDnsServer.Aaaa);
        var resolver = new BootstrapDnsResolver([unresponsiveServer.EndPoint, server.EndPoint], TimeProvider.System);
        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        cancellationTokenSource.CancelAfter(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await resolver.ResolveAsync("dns.example", cancellationTokenSource.Token));

        Assert.Empty(server.ReceivedQueryTypes);
    }

    /// <summary>A UDP DNS server on the loopback address that answers only the queries of the given types, and ignores the others.</summary>
    private sealed class FakeBootstrapDnsServer : IAsyncDisposable
    {
        public const ushort A = 1;
        public const ushort Aaaa = 28;

        public static readonly IPAddress IPv4Address = IPAddress.Parse("192.0.2.10");
        public static readonly IPAddress IPv6Address = IPAddress.Parse("2001:db8::10");

        private readonly UdpClient _client = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<ushort> _receivedQueryTypes = new();
        private readonly TaskCompletionSource _answerSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ushort[] _answeredQueryTypes;
        private readonly Task _receiveLoop;

        public FakeBootstrapDnsServer(params ushort[] answeredQueryTypes)
        {
            _answeredQueryTypes = answeredQueryTypes;
            _receiveLoop = Task.Run(ReceiveLoopAsync);
        }

        /// <summary>The address of the A answers.</summary>
        public IPAddress AnsweredIPv4Address { get; init; } = IPv4Address;

        public IPEndPoint EndPoint => (IPEndPoint)_client.Client.LocalEndPoint!;

        public IReadOnlyCollection<ushort> ReceivedQueryTypes => _receivedQueryTypes;

        public Task AnswerSent => _answerSent.Task;

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _receiveLoop;
            _client.Dispose();
            _stop.Dispose();
        }

        private async Task ReceiveLoopAsync()
        {
            while (true)
            {
                UdpReceiveResult request;
                try
                {
                    request = await _client.ReceiveAsync(_stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset)
                {
                    // Windows reports the ICMP "port unreachable" of an earlier answer on the next receive
                    continue;
                }

                // The port can receive a late packet that was sent to its previous owner
                if (!TryGetQuestionEnd(request.Buffer, out var questionEnd))
                    continue;

                var queryType = BinaryPrimitives.ReadUInt16BigEndian(request.Buffer.AsSpan(questionEnd - 4));
                _receivedQueryTypes.Enqueue(queryType);
                if (_answeredQueryTypes.Contains(queryType))
                {
                    await _client.SendAsync(CreateResponse(request.Buffer, questionEnd, queryType), request.RemoteEndPoint, _stop.Token);
                    _answerSent.TrySetResult();
                }
            }
        }

        private static bool TryGetQuestionEnd(byte[] query, out int questionEnd)
        {
            questionEnd = 0;
            if (query.Length < 12 || (query[2] & 0x80) != 0 || BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(4)) is not 1)
                return false;

            // The 12-byte header is followed by the question: the name as length-prefixed labels, the type and the class
            var offset = 12;
            while (offset < query.Length && query[offset] is not 0)
            {
                offset += query[offset] + 1;
            }

            questionEnd = offset + 5;
            return questionEnd <= query.Length;
        }

        private byte[] CreateResponse(byte[] query, int questionEnd, ushort queryType)
        {
            var address = (queryType is A ? AnsweredIPv4Address : IPv6Address).GetAddressBytes();
            var response = new byte[questionEnd + 12 + address.Length];
            query.AsSpan(0, questionEnd).CopyTo(response);
            response[2] = (byte)(0x80 | (query[2] & 0x01)); // QR, and the RD bit of the query
            response[3] = 0x80; // RA, NOERROR
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(4), 1); // QDCOUNT
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(6), 1); // ANCOUNT
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(8), 0); // NSCOUNT
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(10), 0); // ARCOUNT

            var answer = response.AsSpan(questionEnd);
            BinaryPrimitives.WriteUInt16BigEndian(answer, 0xC00C); // Pointer to the name of the question
            BinaryPrimitives.WriteUInt16BigEndian(answer[2..], queryType);
            BinaryPrimitives.WriteUInt16BigEndian(answer[4..], 1); // IN
            BinaryPrimitives.WriteUInt32BigEndian(answer[6..], 300); // TTL
            BinaryPrimitives.WriteUInt16BigEndian(answer[10..], (ushort)address.Length);
            address.CopyTo(answer[12..]);
            return response;
        }
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync) : HttpMessageHandler
    {
        private readonly List<string> _requests = [];

        /// <summary>Returns the URL, the Host header, the version and the version policy of the requests received since the last call.</summary>
        public string[] TakeRequests()
        {
            string[] result = [.. _requests];
            _requests.Clear();
            return result;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requests.Add($"{request.RequestUri} Host={request.Headers.Host} {request.Version} {request.VersionPolicy}");
            return sendAsync(request, cancellationToken);
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
