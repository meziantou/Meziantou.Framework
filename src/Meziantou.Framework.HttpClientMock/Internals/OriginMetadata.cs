using Microsoft.AspNetCore.Http;

namespace Meziantou.Framework.Internals;

internal sealed record OriginMetadata(string Scheme, string Host, int Port)
{
    public static OriginMetadata Create(Uri uri) => new(uri.Scheme, HostString.FromUriComponent(uri).Host, uri.Port);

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
