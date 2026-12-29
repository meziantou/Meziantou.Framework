using Meziantou.Framework.DnsClient;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;

namespace Meziantou.DnsProxy.Forwarding;

internal sealed class UpstreamDnsClientFactory : IUpstreamDnsClientProvider, IDisposable
{
    private const int BootstrapDnsPort = 53;

    private readonly List<UpstreamDnsClientInfo> _upstreams;
    private readonly IReadOnlyList<IUpstreamDnsClient> _clients;

    public UpstreamDnsClientFactory(IOptions<DnsProxyOptions> options, TimeProvider timeProvider, ILogger<UpstreamDnsClientFactory> logger)
    {
        var upstreams = new List<UpstreamDnsClientInfo>();
        var dnsProxyOptions = options.Value;
        var bootstrapResolver = CreateBootstrapResolver(dnsProxyOptions, timeProvider);
        Func<string, IReadOnlyList<IPAddress>>? serverAddressResolver = bootstrapResolver is null ? null : bootstrapResolver.Resolve;
#pragma warning disable CA2000 // The upstreams own the clients and the handlers, and are disposed with the factory
        foreach (var upstream in dnsProxyOptions.Upstreams.OrderBy(upstream => upstream.Priority))
        {
            if (upstream.Url is null)
            {
                continue;
            }

            var protocol = GetProtocol(upstream.Url);
            var endpoint = GetEndpoint(upstream.Url, protocol);
            var displayName = string.IsNullOrWhiteSpace(upstream.Name) ? upstream.Url.OriginalString : $"{upstream.Name} ({upstream.Url.OriginalString})";
            var useHttp3 = IsHttp3(upstream.Url);
            if (useHttp3 && !QuicConnection.IsSupported)
            {
                useHttp3 = false;
                logger.LogWarning("HTTP/3 is not supported on this platform for {Upstream}. Falling back to HTTP/2.", upstream.Url);
            }

            var httpHandler = protocol == DnsClientProtocol.Https ? CreateHttpHandler(useHttp3, bootstrapResolver, timeProvider, logger) : null;
            DnsClient dnsClient;
            try
            {
                dnsClient = new DnsClient(endpoint, protocol, CreateDnsClientOptions(dnsProxyOptions, httpHandler, useHttp3, serverAddressResolver));
            }
            catch (PlatformNotSupportedException ex) when (protocol == DnsClientProtocol.Quic)
            {
                httpHandler = CreateHttpHandler(useHttp3: false, bootstrapResolver, timeProvider, logger);
                endpoint = GetHttpsFallbackEndpoint(upstream.Url);
                dnsClient = new DnsClient(endpoint, DnsClientProtocol.Https, CreateDnsClientOptions(dnsProxyOptions, httpHandler, useHttp3: false, serverAddressResolver));
                logger.LogWarning(ex, "DNS over QUIC is not supported on this platform for {Upstream}. Falling back to DNS over HTTPS.", upstream.Url);
            }

            upstreams.Add(new UpstreamDnsClientInfo(displayName, endpoint, dnsClient, httpHandler));
        }
#pragma warning restore CA2000

        _upstreams = upstreams;
        _clients = [.. upstreams];
    }

    public IReadOnlyList<IUpstreamDnsClient> GetUpstreams() => _clients;

    public IReadOnlyList<UpstreamDnsClientInfo> GetUpstreamDetails() => _upstreams;

    public void Dispose()
    {
        foreach (var upstream in _upstreams)
        {
            upstream.Dispose();
        }
    }

    private static DnsClientProtocol GetProtocol(Uri url)
    {
        return url.Scheme.ToLowerInvariant() switch
        {
            "quic" => DnsClientProtocol.Quic,
            "h3" or "https" => DnsClientProtocol.Https,
            "tls" => DnsClientProtocol.Tls,
            "tcp" => DnsClientProtocol.Tcp,
            "udp" => DnsClientProtocol.Udp,
            _ => DnsClientProtocol.Https,
        };
    }

    private static bool IsHttp3(Uri url) => url.Scheme.Equals("h3", StringComparison.OrdinalIgnoreCase);

    private static string GetEndpoint(Uri url, DnsClientProtocol protocol)
    {
        if (protocol == DnsClientProtocol.Https)
            return IsHttp3(url) ? ChangeScheme(url, "https").ToString() : url.ToString();

        // Unlike Host, IdnHost has no brackets around an IPv6 address
        return url.IsDefaultPort ? url.IdnHost : FormatHostAndPort(url.IdnHost, url.Port);
    }

    private static string FormatHostAndPort(string host, int port)
    {
        return IPAddress.TryParse(host, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{host}]:{port}"
            : $"{host}:{port}";
    }

    private static string GetHttpsFallbackEndpoint(Uri url)
    {
        return ChangeScheme(new UriBuilder(url) { Path = "/dns-query" }.Uri, "https").ToString();
    }

    private static Uri ChangeScheme(Uri url, string scheme)
    {
        var builder = new UriBuilder(url)
        {
            Scheme = scheme,
        };

        if (url.IsDefaultPort)
        {
            builder.Port = -1;
        }

        return builder.Uri;
    }

    /// <param name="useHttp3">Whether the requests use HTTP/3, or HTTP/2 when the server does not answer over HTTP/3.</param>
    /// <param name="bootstrapResolver">Resolves the host name of the upstream, or <see langword="null"/> to use the resolver of the system.</param>
    /// <param name="timeProvider">Measures how long HTTP/2 is used instead of HTTP/3.</param>
    /// <param name="logger">Reports that HTTP/2 is used instead of HTTP/3.</param>
    /// <param name="sslOptions">The TLS options of the connections.</param>
    internal static HttpMessageHandler CreateHttpHandler(bool useHttp3, BootstrapDnsResolver? bootstrapResolver, TimeProvider timeProvider, ILogger logger, SslClientAuthenticationOptions? sslOptions = null)
    {
        var handler = CreateSocketsHttpHandler(bootstrapResolver, sslOptions);
        return useHttp3 ? new Http3FallbackHandler(handler, bootstrapResolver, timeProvider, logger) : handler;
    }

    private static SocketsHttpHandler CreateSocketsHttpHandler(BootstrapDnsResolver? bootstrapResolver, SslClientAuthenticationOptions? sslOptions)
    {
        var handler = new SocketsHttpHandler
        {
            // RFC 8484, 8.2: a cookie would let the server follow the proxy across its queries
            UseCookies = false,

            // The queries go to the configured server, and to no other one
            AllowAutoRedirect = false,

            // A server limits the number of requests in progress on a connection, often to 100: without another connection,
            // the queries that take long to answer would delay the ones of every client of the proxy
            EnableMultipleHttp2Connections = true,
            EnableMultipleHttp3Connections = true,
        };

        if (sslOptions is not null)
        {
            handler.SslOptions = sslOptions;
        }

        if (bootstrapResolver is null)
            return handler;

        handler.ConnectCallback = async (context, cancellationToken) =>
        {
            var addresses = await bootstrapResolver.ResolveAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
            foreach (var address in addresses)
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                }
            }

            throw new SocketException((int)SocketError.HostNotFound);
        };

        return handler;
    }

    private static DnsClientOptions CreateDnsClientOptions(DnsProxyOptions options, HttpMessageHandler? httpHandler, bool useHttp3, Func<string, IReadOnlyList<IPAddress>>? serverAddressResolver)
    {
        var result = new DnsClientOptions
        {
            DnssecValidationMode = options.DnssecValidationMode,
            HttpHandler = httpHandler,
            ServerAddressResolver = serverAddressResolver,
        };

        if (useHttp3)
        {
            // Http3FallbackHandler changes them when the server does not answer over HTTP/3
            result.HttpVersion = HttpVersion.Version30;
            result.HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        }

        return result;
    }

    private static BootstrapDnsResolver? CreateBootstrapResolver(DnsProxyOptions options, TimeProvider timeProvider)
    {
        var bootstrapServers = options.BootstrapDnsServers
            .Select(server => IPAddress.TryParse(server, out var address) ? new IPEndPoint(address, BootstrapDnsPort) : null)
            .OfType<IPEndPoint>()
            .ToArray();
        if (bootstrapServers.Length == 0)
            return null;

        return new BootstrapDnsResolver(bootstrapServers, timeProvider);
    }
}
