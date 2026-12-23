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
        using var handler = UpstreamDnsClientFactory.CreateHttpHandler(useHttp3: true, resolver, new SslClientAuthenticationOptions { CertificateChainPolicy = chainPolicy });
        using var client = new HttpClient(handler)
        {
            DefaultRequestVersion = HttpVersion.Version30,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };

        // The certificate is checked against the name of the URL, not the address the request is sent to
        Assert.Equal($"HTTP/3 dns.example:{port}", await client.GetStringAsync($"https://dns.example:{port}/", XunitCancellationToken));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync($"https://other.example:{port}/", XunitCancellationToken));
    }

    private static X509Certificate2 CreateCertificate(string dnsName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={dnsName}", key, HashAlgorithmName.SHA256);
        var subjectAlternativeName = new SubjectAlternativeNameBuilder();
        subjectAlternativeName.AddDnsName(dnsName);
        request.CertificateExtensions.Add(subjectAlternativeName.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // Schannel cannot use the ephemeral key of the created certificate
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), password: null);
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

                var questionEnd = GetQuestionEnd(request.Buffer);
                var queryType = BinaryPrimitives.ReadUInt16BigEndian(request.Buffer.AsSpan(questionEnd - 4));
                _receivedQueryTypes.Enqueue(queryType);
                if (_answeredQueryTypes.Contains(queryType))
                {
                    await _client.SendAsync(CreateResponse(request.Buffer, questionEnd, queryType), request.RemoteEndPoint, _stop.Token);
                    _answerSent.TrySetResult();
                }
            }
        }

        private static int GetQuestionEnd(byte[] query)
        {
            // The 12-byte header is followed by the question: the name as length-prefixed labels, the type and the class
            var offset = 12;
            while (query[offset] is not 0)
            {
                offset += query[offset] + 1;
            }

            return offset + 5;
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
}
