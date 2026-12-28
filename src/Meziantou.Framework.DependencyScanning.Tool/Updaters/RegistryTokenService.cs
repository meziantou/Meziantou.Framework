using System.Net;
using System.Net.Sockets;

namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>Checks the address of the token service that a Docker registry gives in its authentication challenge.</summary>
internal static class RegistryTokenService
{
    private enum AddressKind
    {
        Public,

        /// <summary>The addresses of a local network.</summary>
        Private,

        /// <summary>The addresses that are only valid on the link, such as the metadata services of the cloud providers.</summary>
        LinkLocal,

        Loopback,
    }

    /// <summary>Checks that the registry does not redirect the tool to a less protected address than its own: an <c>http</c> URL when
    /// the registry uses <c>https</c>, or an address of the local machine or network when the registry is not on it.</summary>
    /// <exception cref="HttpRequestException">The address is not valid for this registry.</exception>
    public static async Task ValidateAsync(Uri registryUri, Uri tokenUri, Func<string, CancellationToken, Task<IPAddress[]>> resolveHost, CancellationToken cancellationToken)
    {
        if (tokenUri.Scheme != Uri.UriSchemeHttps && (tokenUri.Scheme != Uri.UriSchemeHttp || registryUri.Scheme != Uri.UriSchemeHttp))
            throw new HttpRequestException($"The registry '{registryUri.Authority}' uses the token service '{tokenUri.GetLeftPart(UriPartial.Path)}', whose URL must use '{registryUri.Scheme}'");

        // The token service is often on the same host as a private registry
        if (string.Equals(GetHost(registryUri), GetHost(tokenUri), StringComparison.OrdinalIgnoreCase))
            return;

        var tokenAddresses = await GetAddressKindsAsync(tokenUri, resolveHost, cancellationToken).ConfigureAwait(false);
        if (tokenAddresses.All(static kind => kind is AddressKind.Public))
            return;

        var registryAddresses = await GetAddressKindsAsync(registryUri, resolveHost, cancellationToken).ConfigureAwait(false);
        if (!tokenAddresses.All(kind => CanUse(registryAddresses, kind)))
            throw new HttpRequestException($"The registry '{registryUri.Authority}' uses the token service '{tokenUri.GetLeftPart(UriPartial.Path)}', which is on the local machine or network, whereas the registry is not");
    }

    private static bool CanUse(IReadOnlyCollection<AddressKind> registryAddresses, AddressKind tokenAddress)
    {
        if (tokenAddress is AddressKind.Public)
            return true;

        // The name of a registry can have several addresses, and the tool does not know which one answers
        if (registryAddresses.Count is 0 || registryAddresses.Contains(AddressKind.Public))
            return false;

        return registryAddresses.Contains(tokenAddress) || (tokenAddress is AddressKind.Private && registryAddresses.Contains(AddressKind.Loopback));
    }

    /// <summary>Gets the kinds of the addresses of a host, or an empty collection when its name is unknown. Only a proxy can then connect to it.</summary>
    private static async Task<IReadOnlyCollection<AddressKind>> GetAddressKindsAsync(Uri uri, Func<string, CancellationToken, Task<IPAddress[]>> resolveHost, CancellationToken cancellationToken)
    {
        var host = GetHost(uri);
        if (IPAddress.TryParse(host, out var address))
            return [GetKind(address)];

        try
        {
            var addresses = await resolveHost(host, cancellationToken).ConfigureAwait(false);
            return [.. addresses.Select(GetKind).Distinct()];
        }
        catch (SocketException)
        {
            return [];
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

    private static AddressKind GetKind(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // The system connects to the local machine when the address is not specified
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return AddressKind.Loopback;

        if (address.AddressFamily is AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal)
                return AddressKind.LinkLocal;

            return address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal ? AddressKind.Private : AddressKind.Public;
        }

        return address.GetAddressBytes() switch
        {
            [0, ..] => AddressKind.Loopback,
            [169, 254, ..] => AddressKind.LinkLocal,
            [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] or [100, >= 64 and <= 127, ..] => AddressKind.Private,
            _ => AddressKind.Public,
        };
    }
}
