using System.Net;
using Microsoft.Extensions.Logging.Abstractions;

namespace Meziantou.Framework.Http.ServerSideRequestForgery.Tests;

public sealed class ServerSideRequestForgeryOptionsTests
{
    [Fact]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The HttpClient disposes the handlers")]
    public void ReadmeExample_Usage()
    {
        #region ServerSideRequestForgery_Usage
        var options = new ServerSideRequestForgeryOptions
        {
            ResolutionStrategy = IpAddressResolutionStrategy.PreferIpv4,
            DisallowMixedSafeAndUnsafeIpAddresses = true,
        };

        options.SafeSchemes.Add("https");
        options.SafeSchemes.Add("wss");

        // Public addresses of the application's own infrastructure
        options.UnsafeIpNetworks.Add(IPNetwork.Parse("20.30.40.0/24"));

        // An internal service that the requests can reach
        options.SafeIpNetworks.Add(IPNetwork.Parse("10.20.30.40/32"));

        var handler = new ServerSideRequestForgeryClientHandler(new SocketsHttpHandler { UseProxy = false }, options);

        using var httpClient = new HttpClient(handler, disposeHandler: true);
        #endregion
    }

    [Fact]
    public void ReadmeExample_ClearDefaults()
    {
        #region ServerSideRequestForgery_ClearDefaults
        var options = new ServerSideRequestForgeryOptions();
        options.SafeSchemes.Clear();
        options.SafeSchemes.Add("https");
        #endregion

        Assert.Equal(["https"], options.SafeSchemes);
    }

    [Fact]
    public void Constructor_UsesExpectedDefaults()
    {
        var options = new ServerSideRequestForgeryOptions();

        Assert.Contains(options.SafeSchemes, scheme => string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(options.SafeSchemes, scheme => string.Equals(scheme, "wss", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(options.UnsafeIpNetworks, network => network.Contains(IPAddress.Loopback));
        Assert.Same(IpAddressResolutionStrategy.PreferIpv4, options.ResolutionStrategy);
        Assert.True(options.DisallowMixedSafeAndUnsafeIpAddresses);
        Assert.Same(NullLogger.Instance, options.Logger);
    }

    [Fact]
    public void Documentation_Nat64Networks()
    {
        #region ServerSideRequestForgery_Nat64Networks
        var options = new ServerSideRequestForgeryOptions();

        // The NAT64 prefix of the operator. 64:ff9b::/96 is already in the collection.
        options.Nat64Networks.Add(IPNetwork.Parse("2001:db8:64::/96"));
        #endregion

        Assert.Equal([IPNetwork.Parse("64:ff9b::/96"), IPNetwork.Parse("2001:db8:64::/96")], options.Nat64Networks);
    }

    [Theory]
    [InlineData("10.0.0.0/32")]
    [InlineData("64:ff9b::/95")]
    [InlineData("64:ff9b::/97")]
    [InlineData("64:ff9b::/128")]
    [InlineData("::/0")]
    public void Nat64Networks_RejectsNetworkThatIsNotANat64Prefix(string network)
    {
        var options = new ServerSideRequestForgeryOptions();

        Assert.Throws<ArgumentException>(() => options.Nat64Networks.Add(IPNetwork.Parse(network)));
        Assert.Equal([IPNetwork.Parse("64:ff9b::/96")], options.Nat64Networks);
    }

    // Copy of https://www.iana.org/assignments/iana-ipv4-special-registry/ and https://www.iana.org/assignments/iana-ipv6-special-registry/
    // (2026-12-24). The value is the "Globally Reachable" column: null when it is empty or "N/A".
    private static readonly (string Network, bool? GloballyReachable)[] IanaSpecialPurposeRegistries =
    [
        ("0.0.0.0/8", false),
        ("0.0.0.0/32", false),
        ("10.0.0.0/8", false),
        ("100.64.0.0/10", false),
        ("127.0.0.0/8", false),
        ("169.254.0.0/16", false),
        ("172.16.0.0/12", false),
        ("192.0.0.0/24", false),
        ("192.0.0.0/29", false),
        ("192.0.0.8/32", false),
        ("192.0.0.9/32", true),
        ("192.0.0.10/32", true),
        ("192.0.0.170/32", false),
        ("192.0.0.171/32", false),
        ("192.0.2.0/24", false),
        ("192.31.196.0/24", true),
        ("192.52.193.0/24", true),
        ("192.88.99.0/24", null),
        ("192.88.99.2/32", false),
        ("192.168.0.0/16", false),
        ("192.175.48.0/24", true),
        ("198.18.0.0/15", false),
        ("198.51.100.0/24", false),
        ("203.0.113.0/24", false),
        ("240.0.0.0/4", false),
        ("255.255.255.255/32", false),
        ("::1/128", false),
        ("::/128", false),
        ("::ffff:0:0/96", false),
        ("64:ff9b::/96", true),
        ("64:ff9b:1::/48", false),
        ("100::/64", false),
        ("100:0:0:1::/64", false),
        ("2001::/23", false),
        ("2001::/32", null),
        ("2001:1::1/128", true),
        ("2001:1::2/128", true),
        ("2001:1::3/128", true),
        ("2001:2::/48", false),
        ("2001:3::/32", true),
        ("2001:4:112::/48", true),
        ("2001:10::/28", null),
        ("2001:20::/28", true),
        ("2001:30::/28", true),
        ("2001:db8::/32", false),
        ("2002::/16", null),
        ("2620:4f:8000::/48", true),
        ("3fff::/20", false),
        ("5f00::/16", false),
        ("fc00::/7", false),
        ("fe80::/10", false),
    ];

    // Copy of https://www.iana.org/assignments/ipv6-address-space/ (2026-12-24), without 2000::/3, the global unicast addresses
    private static readonly string[] IanaIpv6AddressSpaceOutsideGlobalUnicast =
    [
        "::/8", "100::/8", "200::/7", "400::/6", "800::/5", "1000::/4", "4000::/3", "6000::/3", "8000::/3", "a000::/3", "c000::/3",
        "e000::/4", "f000::/5", "f800::/6", "fc00::/7", "fe00::/9", "fe80::/10", "fec0::/10", "ff00::/8",
    ];

    [Fact]
    public void UnsafeIpNetworks_CoverTheIanaRegistries()
    {
        var options = new ServerSideRequestForgeryOptions();

        var missingNetworks = IanaSpecialPurposeRegistries
            .Where(entry => entry.GloballyReachable is not true)
            .Select(entry => entry.Network)
            .Concat(IanaIpv6AddressSpaceOutsideGlobalUnicast)
            .Where(network => !IsCovered(IPNetwork.Parse(network)));

        Assert.Empty(missingNetworks);

        bool IsCovered(IPNetwork network)
        {
            return options.UnsafeIpNetworks.Any(unsafeNetwork => unsafeNetwork.PrefixLength <= network.PrefixLength && unsafeNetwork.Contains(network.BaseAddress));
        }
    }

    [Fact]
    public void UnsafeIpNetworks_ContainsLoopback()
    {
        var options = new ServerSideRequestForgeryOptions();
        Assert.Contains(options.UnsafeIpNetworks, network => network.Contains(IPAddress.Loopback));
    }
}
