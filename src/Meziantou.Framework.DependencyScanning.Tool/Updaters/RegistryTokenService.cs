using System.Net;
using System.Net.Sockets;

namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>Checks the address of the token service that a Docker registry gives in its authentication challenge.</summary>
internal static class RegistryTokenService
{
    /// <summary>Checks that the registry does not redirect the tool to a less protected address than its own: an <c>http</c> URL when
    /// the registry uses <c>https</c>, or an address of the local machine or network when the registry is not on it.</summary>
    /// <returns>The addresses that the token service can have. The name can have other addresses when the tool connects to it: use a
    /// client of <see cref="CreateHttpClient"/> to only connect to these ones.</returns>
    /// <exception cref="HttpRequestException">The address is not valid for this registry.</exception>
    public static async Task<AddressKinds> ValidateAsync(Uri registryUri, Uri tokenUri, Func<string, CancellationToken, Task<IPAddress[]>> resolveHost, CancellationToken cancellationToken)
    {
        if (tokenUri.Scheme != Uri.UriSchemeHttps && (tokenUri.Scheme != Uri.UriSchemeHttp || registryUri.Scheme != Uri.UriSchemeHttp))
            throw new HttpRequestException($"The registry '{registryUri.Authority}' uses the token service '{tokenUri.GetLeftPart(UriPartial.Path)}', whose URL must use '{registryUri.Scheme}'");

        // The token service is often on the same host as a private registry
        if (string.Equals(GetHost(registryUri), GetHost(tokenUri), StringComparison.OrdinalIgnoreCase))
            return AddressKinds.All;

        var tokenAddresses = await GetAddressKindsAsync(tokenUri, resolveHost, cancellationToken).ConfigureAwait(false);
        if ((tokenAddresses & ~AddressKinds.Public) is AddressKinds.None)
            return AddressKinds.Public;

        var allowedAddresses = GetAllowedAddresses(await GetAddressKindsAsync(registryUri, resolveHost, cancellationToken).ConfigureAwait(false));
        if ((tokenAddresses & ~allowedAddresses) is not AddressKinds.None)
            throw new HttpRequestException($"The registry '{registryUri.Authority}' uses the token service '{tokenUri.GetLeftPart(UriPartial.Path)}', which is on the local machine or network, whereas the registry is not");

        return allowedAddresses;
    }

    private static AddressKinds GetAllowedAddresses(AddressKinds registryAddresses)
    {
        // The name of a registry can have several addresses, and the tool does not know which one answers
        if (registryAddresses.HasFlag(AddressKinds.Public))
            return AddressKinds.Public;

        var result = AddressKinds.Public | registryAddresses;
        return registryAddresses.HasFlag(AddressKinds.Loopback) ? result | AddressKinds.Private : result;
    }

    /// <summary>Creates a client that only connects to some addresses, including when it follows a redirection.</summary>
    /// <param name="allowedAddresses">The addresses that the client can connect to.</param>
    /// <param name="resolveHost">The function that finds the addresses of a host.</param>
    /// <param name="proxy">The proxy, or <see langword="null"/> to use the one of the system.</param>
    public static HttpClient CreateHttpClient(AddressKinds allowedAddresses, Func<string, CancellationToken, Task<IPAddress[]>> resolveHost, IWebProxy? proxy = null)
    {
        return SharedHttpClient.CreateHttpClient(allowAutoRedirect: true, handler =>
        {
            if (proxy is not null)
            {
                handler.Proxy = proxy;
            }

            handler.ConnectCallback = async (context, cancellationToken) =>
            {
                var endPoint = context.DnsEndPoint;
                var addresses = IPAddress.TryParse(endPoint.Host, out var address) ? [address] : await resolveHost(endPoint.Host, cancellationToken).ConfigureAwait(false);

                // The user chooses the proxy, which is often on the local network, and it finds the address of the host itself
                if (!IsProxy(context))
                {
                    addresses = Array.FindAll(addresses, address => allowedAddresses.HasFlag(GetKind(address)));
                    if (addresses.Length is 0)
                        throw new HttpRequestException($"The token service '{endPoint.Host}' is on the local machine or network, whereas the registry is not");
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, endPoint.Port, cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
        });
    }

    /// <summary>Indicates whether a connection is for a proxy. The handler sends it a CONNECT request to reach an <c>https</c> URL.</summary>
    private static bool IsProxy(SocketsHttpConnectionContext context)
    {
        var request = context.InitialRequestMessage;
        return request.Method == HttpMethod.Connect
            || request.RequestUri is not { } uri
            || uri.Port != context.DnsEndPoint.Port
            || !string.Equals(GetHost(uri).Trim('[', ']'), context.DnsEndPoint.Host.Trim('[', ']'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gets the kinds of the addresses of a host, or <see cref="AddressKinds.None"/> when its name is unknown. Only a proxy can then connect to it.</summary>
    private static async Task<AddressKinds> GetAddressKindsAsync(Uri uri, Func<string, CancellationToken, Task<IPAddress[]>> resolveHost, CancellationToken cancellationToken)
    {
        var host = GetHost(uri);
        if (IPAddress.TryParse(host, out var address))
            return GetKind(address);

        try
        {
            var addresses = await resolveHost(host, cancellationToken).ConfigureAwait(false);
            return addresses.Aggregate(AddressKinds.None, static (kinds, address) => kinds | GetKind(address));
        }
        catch (SocketException)
        {
            return AddressKinds.None;
        }
    }

    [SuppressMessage("Globalization", "MFGS0001:The code depends on ICU", Justification = "HttpClient connects to the same name")]
    private static string GetHost(Uri uri)
    {
        try
        {
            return uri.IdnHost;
        }
        catch (UriFormatException ex)
        {
            throw new HttpRequestException($"The host of the URL '{uri.GetLeftPart(UriPartial.Path)}' is not valid", ex);
        }
    }

    private static AddressKinds GetKind(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        else if (address.AddressFamily is AddressFamily.InterNetworkV6 && address.ScopeId is not 0)
        {
            // The scope is part of the comparisons of the addresses, and '::1%1' is also the local machine
            address = new IPAddress(address.GetAddressBytes());
        }

        // The system connects to the local machine when the address is not specified
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return AddressKinds.Loopback;

        if (address.AddressFamily is AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal)
                return AddressKinds.LinkLocal;

            return address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal ? AddressKinds.Private : AddressKinds.Public;
        }

        return address.GetAddressBytes() switch
        {
            [0, ..] => AddressKinds.Loopback,
            [169, 254, ..] => AddressKinds.LinkLocal,
            [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] or [100, >= 64 and <= 127, ..] => AddressKinds.Private,
            _ => AddressKinds.Public,
        };
    }
}
