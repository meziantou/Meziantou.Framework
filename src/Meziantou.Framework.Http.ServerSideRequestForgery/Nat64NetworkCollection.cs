using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;

namespace Meziantou.Framework.Http.ServerSideRequestForgery;

/// <summary>The NAT64 prefixes of the options. It only accepts the lengths for which RFC 6052 defines the position of the IPv4 address.</summary>
internal sealed class Nat64NetworkCollection : Collection<IPNetwork>
{
    protected override void InsertItem(int index, IPNetwork item)
    {
        Validate(item);
        base.InsertItem(index, item);
    }

    protected override void SetItem(int index, IPNetwork item)
    {
        Validate(item);
        base.SetItem(index, item);
    }

    private static void Validate(IPNetwork network)
    {
        if (network.BaseAddress.AddressFamily is not AddressFamily.InterNetworkV6 || network.PrefixLength is not (32 or 40 or 48 or 56 or 64 or 96))
            throw new ArgumentException($"The network '{network}' is not a NAT64 prefix. It must be an IPv6 network of 32, 40, 48, 56, 64 or 96 bits (RFC 6052).", nameof(network));
    }
}
