using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Meziantou.Framework.Http.ServerSideRequestForgery;

public sealed class ServerSideRequestForgeryOptions
{
    private static readonly IPNetwork[] DefaultUnsafeIpNetworks =
    [
        // "This network" / unspecified IPv4 range. Not globally routable and should never be a trusted remote target.
        IPNetwork.Parse("0.0.0.0/8"),
        // RFC1918 private IPv4 range.
        IPNetwork.Parse("10.0.0.0/8"),
        // Carrier-grade NAT shared address space (RFC6598), internal to providers.
        IPNetwork.Parse("100.64.0.0/10"),
        // Loopback range; always local to the current host.
        IPNetwork.Parse("127.0.0.0/8"),
        // Link-local IPv4 range (APIPA), including cloud metadata-style addresses.
        IPNetwork.Parse("169.254.0.0/16"),
        // Virtual public address of the Azure platform: the host agent (WireServer), the DHCP and the DNS of a virtual machine.
        // It is not in a reserved range, but it has a role similar to 169.254.169.254.
        IPNetwork.Parse("168.63.129.16/32"),
        // RFC1918 private IPv4 range.
        IPNetwork.Parse("172.16.0.0/12"),
        // IETF protocol assignments (RFC6890), including the NAT64 discovery addresses. Not globally routable.
        IPNetwork.Parse("192.0.0.0/24"),
        // Documentation range TEST-NET-1 (RFC5737).
        IPNetwork.Parse("192.0.2.0/24"),
        // 6to4 relay anycast range (RFC3068), deprecated and not a valid remote target.
        IPNetwork.Parse("192.88.99.0/24"),
        // RFC1918 private IPv4 range.
        IPNetwork.Parse("192.168.0.0/16"),
        // Benchmark/testing inter-network range (RFC2544), not for public routing.
        IPNetwork.Parse("198.18.0.0/15"),
        // Documentation ranges TEST-NET-2 and TEST-NET-3 (RFC5737).
        IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"),
        // IPv4 multicast range.
        IPNetwork.Parse("224.0.0.0/4"),
        // Reserved/experimental IPv4 range.
        IPNetwork.Parse("240.0.0.0/4"),
        // IPv6 unspecified address and the deprecated IPv4-compatible range (::a.b.c.d), which embeds an IPv4 address.
        IPNetwork.Parse("::/96"),
        // IPv6 loopback address. Already covered by ::/96 above, but listed explicitly because it is the range most often looked for.
        IPNetwork.Parse("::1/128"),
        // IPv4-translated range (RFC2765). Embeds an IPv4 address, and is not normalized by IPAddress.IsIPv4MappedToIPv6.
        IPNetwork.Parse("::ffff:0:0:0/96"),
        // NAT64 well-known prefix (RFC6052). Embeds an IPv4 address, so it reaches IPv4 targets from an IPv6-only network.
        // Nat64Networks contains this prefix by default, so the embedded address decides instead of this entry.
        IPNetwork.Parse("64:ff9b::/96"),
        // NAT64 local-use prefix (RFC8215), the standard choice when the well-known prefix is unsuitable. Also embeds an IPv4 address.
        IPNetwork.Parse("64:ff9b:1::/48"),
        // Teredo tunneling range (RFC4380). Embeds an IPv4 address. Already covered by 2001::/23 below, but listed explicitly as the
        // other ranges that embed an IPv4 address.
        IPNetwork.Parse("2001::/32"),
        // IETF protocol assignments (RFC2928), such as benchmarking (2001:2::/48). Its few globally reachable parts are anycast addresses
        // of network services, relays and identifiers. None is the destination of an HTTP request.
        IPNetwork.Parse("2001::/23"),
        // Documentation ranges (RFC3849, RFC9637).
        IPNetwork.Parse("2001:db8::/32"),
        IPNetwork.Parse("3fff::/20"),
        // 6to4 range (RFC3056). Embeds an IPv4 address in the second and third groups.
        IPNetwork.Parse("2002::/16"),
        // IPv6 unique local addresses (ULA), private scope.
        IPNetwork.Parse("fc00::/7"),
        // IPv6 link-local addresses.
        IPNetwork.Parse("fe80::/10"),
        // Deprecated IPv6 site-local addresses (RFC3879), private scope. Falls in the gap between fc00::/7 and fe80::/10.
        IPNetwork.Parse("fec0::/10"),
        // IPv6 multicast range.
        IPNetwork.Parse("ff00::/8"),
        // The rest of the IPv6 space. IANA only allocates global unicast addresses from 2000::/3
        // (https://www.iana.org/assignments/ipv6-address-space/), so an address outside it is never a public destination. This includes
        // the discard-only range 100::/64 (RFC6666), the dummy prefix 100:0:0:1::/64 (RFC9780) and the SRv6 identifiers 5f00::/16 (RFC9602).
        IPNetwork.Parse("::/8"),
        IPNetwork.Parse("100::/8"),
        IPNetwork.Parse("200::/7"),
        IPNetwork.Parse("400::/6"),
        IPNetwork.Parse("800::/5"),
        IPNetwork.Parse("1000::/4"),
        IPNetwork.Parse("4000::/3"),
        IPNetwork.Parse("6000::/3"),
        IPNetwork.Parse("8000::/3"),
        IPNetwork.Parse("a000::/3"),
        IPNetwork.Parse("c000::/3"),
        IPNetwork.Parse("e000::/4"),
        IPNetwork.Parse("f000::/5"),
        IPNetwork.Parse("f800::/6"),
        IPNetwork.Parse("fe00::/9"),
    ];

    private static readonly IPNetwork Nat64WellKnownPrefix = IPNetwork.Parse("64:ff9b::/96");

    private static readonly string[] DefaultSafeSchemes = [Uri.UriSchemeHttps, Uri.UriSchemeWss];

    public ICollection<string> SafeSchemes { get; } = new HashSet<string>(DefaultSafeSchemes, StringComparer.OrdinalIgnoreCase);

    public ICollection<IPNetwork> UnsafeIpNetworks { get; } = [.. DefaultUnsafeIpNetworks];

    public ICollection<IPNetwork> SafeIpNetworks { get; } = [];

    /// <summary>Gets the NAT64 prefixes of the network, whose addresses embed the IPv4 address they reach (RFC 6052). It contains the well-known prefix <c>64:ff9b::/96</c> by default.</summary>
    /// <remarks>
    /// <para>
    /// On an IPv6-only network, DNS64 answers with such an address for a host that only has an IPv4 address. The embedded IPv4 address is checked with
    /// <see cref="SafeIpNetworks"/> and <see cref="UnsafeIpNetworks"/>, so <c>64:ff9b::808:808</c> is allowed as <c>8.8.8.8</c> is, and <c>64:ff9b::a00:1</c> is
    /// rejected as <c>10.0.0.1</c> is.
    /// </para>
    /// <para>
    /// A network of <see cref="UnsafeIpNetworks"/> that contains the whole prefix does not reject its addresses, but a network inside the prefix does.
    /// Remove a prefix from this collection to handle its addresses as any other IPv6 address.
    /// </para>
    /// <para>Adding a network that is not an IPv6 network of 32, 40, 48, 56, 64 or 96 bits throws an <see cref="ArgumentException"/>: RFC 6052 only defines the position of the IPv4 address for these lengths.</para>
    /// </remarks>
    public ICollection<IPNetwork> Nat64Networks { get; } = new Nat64NetworkCollection { Nat64WellKnownPrefix };

    public IpAddressResolutionStrategy ResolutionStrategy { get; set; } = IpAddressResolutionStrategy.PreferIpv4;

    public bool DisallowMixedSafeAndUnsafeIpAddresses { get; set; } = true;

    public ILogger Logger { get; set; } = NullLogger.Instance;
}
