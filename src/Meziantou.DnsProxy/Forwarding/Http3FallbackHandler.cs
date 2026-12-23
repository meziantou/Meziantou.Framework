using System.Net;
using Microsoft.Extensions.Logging;

namespace Meziantou.DnsProxy.Forwarding;

/// <summary>
/// Sends the requests with HTTP/3, or with HTTP/2 when the server does not answer quickly over HTTP/3. Many networks block
/// UDP, so HTTP/2 is then used for a few minutes: otherwise, each query would wait for an HTTP/3 connection that cannot open.
/// </summary>
/// <param name="innerHandler">Sends the requests. It resolves the host name of the HTTP/2 requests itself.</param>
/// <param name="bootstrapResolver">Resolves the host name of the HTTP/3 requests, or <see langword="null"/> to use the resolver of the system.</param>
/// <param name="timeProvider">Measures how long HTTP/2 is used.</param>
/// <param name="logger">Reports that HTTP/2 is used.</param>
internal sealed class Http3FallbackHandler(HttpMessageHandler innerHandler, BootstrapDnsResolver? bootstrapResolver, TimeProvider timeProvider, ILogger logger) : DelegatingHandler(innerHandler)
{
    /// <summary>How long HTTP/2 is used before one request tries HTTP/3 again.</summary>
    internal static readonly TimeSpan Http2Duration = TimeSpan.FromMinutes(5);

    // The UTC ticks at which HTTP/3 is tried again, or 0 when HTTP/3 is used
    private long _http2EndTicks;

    /// <summary>
    /// Gets the time the server has to send the headers of an HTTP/3 response. It leaves time for HTTP/2 in the 5 seconds
    /// that the query of an upstream can take.
    /// </summary>
    internal TimeSpan Http3Timeout { get; init; } = TimeSpan.FromSeconds(2);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!ShouldUseHttp3())
            return await SendWithHttp2Async(request, cancellationToken).ConfigureAwait(false);

        var url = request.RequestUri!;
        var host = request.Headers.Host;

        // The resolution is not part of the time limit: a slow bootstrap server does not mean that HTTP/3 is blocked
        var addresses = await ResolveAsync(url, cancellationToken).ConfigureAwait(false);
        Exception http3Exception;
        using (var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeoutSource.CancelAfter(Http3Timeout);
            try
            {
                var response = await SendWithHttp3Async(request, addresses, timeoutSource.Token).ConfigureAwait(false);
                Volatile.Write(ref _http2EndTicks, 0);
                return response;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                http3Exception = ex;
            }
        }

        request.RequestUri = url;
        request.Headers.Host = host;
        var http2Response = await SendWithHttp2Async(request, cancellationToken).ConfigureAwait(false);

        // The server answers over HTTP/2, so the problem is HTTP/3 and not the server
        if (Interlocked.Exchange(ref _http2EndTicks, GetHttp2EndTicks()) is 0)
        {
            logger.LogWarning(http3Exception, "The server {Upstream} does not answer over HTTP/3. Using HTTP/2, and trying HTTP/3 again every {Duration}.", url, Http2Duration);
        }

        return http2Response;
    }

    private bool ShouldUseHttp3()
    {
        var http2EndTicks = Volatile.Read(ref _http2EndTicks);
        if (http2EndTicks is 0)
            return true;

        // When the period ends, a single request tries HTTP/3: the others do not wait for its result
        return timeProvider.GetUtcNow().UtcTicks >= http2EndTicks
            && Interlocked.CompareExchange(ref _http2EndTicks, GetHttp2EndTicks(), http2EndTicks) == http2EndTicks;
    }

    private long GetHttp2EndTicks() => (timeProvider.GetUtcNow() + Http2Duration).UtcTicks;

    /// <summary>Returns the addresses the bootstrap servers give for the host, or an empty list when they are not needed.</summary>
    private async ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(Uri url, CancellationToken cancellationToken)
    {
        if (bootstrapResolver is null || url.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
            return [];

        var addresses = await bootstrapResolver.ResolveAsync(url.IdnHost, cancellationToken).ConfigureAwait(false);
        if (addresses.Count is 0)
            throw new HttpRequestException(HttpRequestError.NameResolutionError, $"The bootstrap DNS servers cannot resolve '{url.IdnHost}'.");

        return addresses;
    }

    private async Task<HttpResponseMessage> SendWithHttp3Async(HttpRequestMessage request, IReadOnlyList<IPAddress> addresses, CancellationToken cancellationToken)
    {
        // With RequestVersionOrLower, HTTP/3 is only used once the server advertised it over HTTP/2
        request.Version = HttpVersion.Version30;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        if (addresses.Count is 0)
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        // SocketsHttpHandler does not call its connect callback for HTTP/3, so the request is sent to the resolved address.
        // The host name stays in the Host header, that SocketsHttpHandler also uses as the name the certificate must have.
        var url = request.RequestUri!;
        request.Headers.Host = url.IsDefaultPort ? url.IdnHost : string.Create(CultureInfo.InvariantCulture, $"{url.IdnHost}:{url.Port}");
        for (var i = 0; ; i++)
        {
            request.RequestUri = new UriBuilder(url) { Host = addresses[i].ToString() }.Uri;
            try
            {
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (i < addresses.Count - 1)
            {
                // Try the next address
            }
        }
    }

    private Task<HttpResponseMessage> SendWithHttp2Async(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Version = HttpVersion.Version20;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        return base.SendAsync(request, cancellationToken);
    }
}
