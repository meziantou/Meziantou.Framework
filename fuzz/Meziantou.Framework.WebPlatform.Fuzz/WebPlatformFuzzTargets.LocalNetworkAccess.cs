using System.Net;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The address spaces of the hosts (https://wicg.github.io/local-network-access/#determine-the-ip-address-space)
public static partial class WebPlatformFuzzTargets
{
    private static string[] AddressSpaceTokens =>
    [
        ".", ":", "::", "[", "]", "::ffff:", "0x", "0", "1", "255", "127", "10", "100.64", "172.16", "192.168", "198.18", "169.254",
        "fc00", "fd00", "fe80", "fec0", "2001:db8", "3fff", "localhost", ".localhost", ".local",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetAddressSpaceSeeds()
    {
        foreach (var host in new[] { "8.8.8.8", "127.0.0.1", "0x7f.1", "2130706433", "192.168.1.1", "172.31.255.255", "198.18.0.1", "0.0.0.0", "0.0.0.1", "[::]", "[::1]", "[fd00::1]", "[fe80::1]", "[2001:db8::1]", "[::ffff:127.0.0.1]", "[::ffff:c0a8:101]", "localhost", "a.localhost", "printer.local", "example.com" })
        {
            yield return FuzzSeed.FromText(host, host);
        }
    }

    /// <summary>
    /// Determines the address space of a host: whatever its notation (hexadecimal, octal, IPv4-mapped...), the URL of an IP
    /// address is in the address space of the address, and a potentially trustworthy <c>http:</c> host is on the device.
    /// </summary>
    [FuzzTarget("webplatform-address-space")]
    [FuzzSeedSource(nameof(GetAddressSpaceSeeds))]
    [FuzzDictionary(nameof(AddressSpaceTokens))]
    public static void AddressSpaceOfHost(string input)
    {
        if (UrlParser.Parse("http://" + input + "/", baseUrl: null) is not { Host: { } host } url)
            return;

        var addressSpace = LocalNetworkAccess.GetAddressSpace(url);
        if (ReferrerPolicies.IsPotentiallyTrustworthy(url))
        {
            FuzzAssert.True(addressSpace == IPAddressSpace.Loopback, $"The trustworthy host {FuzzAssert.Format(input)} is not a loopback address");
        }

        if (host.Kind is not (UrlHostKind.IPv4 or UrlHostKind.IPv6))
            return;

        FuzzAssert.True(addressSpace is not null, $"The address {FuzzAssert.Format(input)} has no address space");
        var address = IPAddress.Parse(host.Serialized);
        FuzzAssert.True(DocumentLoader.GetAddressSpace(address) == addressSpace, $"The address space of the URL of {address}");
        if (host.Kind == UrlHostKind.IPv4)
        {
            FuzzAssert.True(DocumentLoader.GetAddressSpace(address.MapToIPv6()) == addressSpace, $"The address space of the IPv4-mapped address of {address}");
        }

        if (IPAddress.IsLoopback(address))
        {
            FuzzAssert.True(addressSpace == IPAddressSpace.Loopback, $"{address} is not in the loopback address space");
        }
    }
}
