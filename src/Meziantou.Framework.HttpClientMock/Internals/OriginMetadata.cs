using Microsoft.AspNetCore.Http;

namespace Meziantou.Framework.Internals;

internal sealed record OriginMetadata(string Scheme, string Host, int Port)
{
    /// <exception cref="ArgumentException">The host is not a valid IDN name.</exception>
    public static OriginMetadata Create(Uri uri)
    {
        // The test server encodes the host of a request, then decodes it. The result can be another text, as the IDN mapping
        // removes some characters, such as U+FEFF.
        var host = HostString.FromUriComponent(HostString.FromUriComponent(uri).ToUriComponent());
        return new(uri.Scheme, host.Host, uri.Port);
    }

    public bool IsMatch(HttpRequest request)
    {
        if (!string.Equals(request.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.Equals(request.Host.Host, Host, StringComparison.OrdinalIgnoreCase))
            return false;

        return (request.Host.Port ?? GetDefaultPort(Scheme)) == Port;
    }

    private static int GetDefaultPort(string scheme) => scheme == Uri.UriSchemeHttps ? 443 : 80;
}
