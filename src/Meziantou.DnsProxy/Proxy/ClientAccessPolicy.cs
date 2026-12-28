using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Meziantou.DnsProxy.Proxy;

/// <summary>
/// Decides whether a client address is allowed to query the proxy, based on <see cref="DnsProxyOptions.AllowedClientNetworks"/>.
/// </summary>
internal sealed class ClientAccessPolicy
{
    private readonly IPNetwork[] _allowedNetworks;

    /// <exception cref="InvalidOperationException">A network is invalid.</exception>
    public ClientAccessPolicy(IOptions<DnsProxyOptions> options)
    {
        _allowedNetworks = ParseNetworks(options.Value.AllowedClientNetworks);
    }

    /// <summary>Gets a value indicating whether the policy restricts anything. When <see langword="false"/>, every client is allowed.</summary>
    public bool HasRestrictions => _allowedNetworks.Length > 0;

    public bool IsAllowed(IPAddress? clientAddress)
    {
        if (_allowedNetworks.Length == 0)
        {
            return true;
        }

        // The proxy's own diagnostics and DNS over HTTPS endpoints reach the handler over loopback.
        if (clientAddress is null || IPAddress.IsLoopback(clientAddress))
        {
            return true;
        }

        var address = Normalize(clientAddress);
        foreach (var network in _allowedNetworks)
        {
            if (network.Contains(address))
            {
                return true;
            }
        }

        return false;
    }

    private static IPAddress Normalize(IPAddress address)
    {
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    private static IPNetwork[] ParseNetworks(IEnumerable<string> values)
    {
        var networks = new List<IPNetwork>();
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            // Skipping the entry could leave the list empty, which allows every client
            if (!TryParseNetwork(value.Trim(), out var network))
                throw new InvalidOperationException($"DnsProxy.AllowedClientNetworks contains an invalid network: '{value}'. Use the CIDR notation (192.168.1.0/24, fd00::/8) or an address.");

            networks.Add(network);
        }

        return [.. networks];
    }

    private static bool TryParseNetwork(string value, out IPNetwork network)
    {
        network = default;

        // IPAddress and IPNetwork also accept the abbreviated, octal and hexadecimal forms of an IPv4 address ("10/8" is 0.0.0.0/8)
        var separator = value.IndexOf('/', StringComparison.Ordinal);
        var addressText = separator < 0 ? value : value[..separator];
        if (!IPAddress.TryParse(addressText, out var address) || (address.AddressFamily is AddressFamily.InterNetwork && address.ToString() != addressText))
        {
            return false;
        }

        if (separator >= 0)
        {
            return IPNetwork.TryParse(value, out network);
        }

        // A bare address is a single host.
        var normalized = Normalize(address);
        network = new IPNetwork(normalized, normalized.GetAddressBytes().Length * 8);
        return true;
    }
}
