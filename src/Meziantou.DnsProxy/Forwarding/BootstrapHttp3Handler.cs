using System.Net;

namespace Meziantou.DnsProxy.Forwarding;

/// <summary>
/// Resolves the host name of the HTTP/3 requests with the bootstrap servers. <see cref="SocketsHttpHandler"/> does not call
/// its connect callback for HTTP/3, so the request is sent to the resolved address. The host name stays in the Host header,
/// that <see cref="SocketsHttpHandler"/> also uses as the name the certificate must have.
/// </summary>
internal sealed class BootstrapHttp3Handler(BootstrapDnsResolver bootstrapResolver, HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!;
        if (url.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        request.Headers.Host = url.IsDefaultPort ? url.IdnHost : string.Create(CultureInfo.InvariantCulture, $"{url.IdnHost}:{url.Port}");

        var addresses = await bootstrapResolver.ResolveAsync(url.IdnHost, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < addresses.Count; i++)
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

        throw new HttpRequestException(HttpRequestError.NameResolutionError, $"The bootstrap DNS servers cannot resolve '{url.IdnHost}'.");
    }
}
