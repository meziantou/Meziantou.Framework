using System.Net;
using System.Net.Sockets;

namespace Meziantou.DnsProxy;

/// <summary>Gets the addresses the DNS listeners bind to.</summary>
internal static class BindAddressResolver
{
    /// <param name="options">The options, after <see cref="DnsProxyOptions.ApplyDefaults"/>.</param>
    /// <param name="skippedAddresses">
    /// The default addresses the host does not have, such as <c>::1</c> when IPv6 is disabled. An address of the configuration
    /// is never skipped: the listener reports it.
    /// </param>
    /// <param name="isAvailable">Checks whether the host has an address.</param>
    public static List<IPAddress> GetBindAddresses(DnsProxyOptions options, out IReadOnlyList<IPAddress> skippedAddresses, Func<IPAddress, bool>? isAvailable = null)
    {
        var addresses = new List<IPAddress>();
        foreach (var value in options.BindAddresses)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            if (!IPAddress.TryParse(value.Trim(), out var address))
                throw new InvalidOperationException($"DnsProxy.BindAddresses contains an invalid address: '{value}'.");

            if (!addresses.Contains(address))
            {
                addresses.Add(address);
            }
        }

        if (addresses.Count == 0)
        {
            addresses.Add(IPAddress.Loopback);
        }

        skippedAddresses = [];
        if (options.UsesDefaultBindAddresses)
        {
            isAvailable ??= IsAvailable;
            var unavailableAddresses = addresses.Where(address => !isAvailable(address)).ToArray();

            // Without any address left, starting the listeners gives the error
            if (unavailableAddresses.Length < addresses.Count)
            {
                skippedAddresses = unavailableAddresses;
                addresses.RemoveAll(unavailableAddresses.Contains);
            }
        }

        return addresses;
    }

    private static bool IsAvailable(IPAddress address)
    {
        try
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(address, 0));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
