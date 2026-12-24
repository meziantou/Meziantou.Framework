using System.Net;
using System.Net.Sockets;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>The IP addresses that the components choose: their canonical form, which the checks receive, and their classes.</summary>
internal static class WasiAddresses
{
    /// <summary>
    /// Returns the address without the scope id that the systems ignore: .NET compares the scope ids, so that
    /// <c>::1%7</c> is not a loopback address and <c>::%1</c> is not the unspecified address for it, but Linux connects to
    /// <c>::1</c>. Only the link-local, the site-local and the multicast addresses have a scope.
    /// </summary>
    public static IPAddress RemoveUnusedScope(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.ScopeId == 0 || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
            return address;

        return new IPAddress(address.GetAddressBytes());
    }

    /// <summary>Returns the address that a connection really uses: an IPv4-mapped IPv6 address is the IPv4 address, and the unused scope ids are removed.</summary>
    public static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : RemoveUnusedScope(address);

    /// <inheritdoc cref="Normalize(IPAddress)"/>
    public static IPEndPoint Normalize(IPEndPoint endPoint)
    {
        var address = Normalize(endPoint.Address);
        return ReferenceEquals(address, endPoint.Address) ? endPoint : new IPEndPoint(address, endPoint.Port);
    }

    /// <summary>Whether the address is <c>0.0.0.0</c> or <c>::</c>, with any scope id.</summary>
    public static bool IsUnspecified(IPAddress address)
    {
        Span<byte> bytes = stackalloc byte[16];
        return address.TryWriteBytes(bytes, out var length) && !bytes[..length].ContainsAnyExcept((byte)0);
    }

    /// <summary>
    /// Whether the address is an address of the Internet: not an address of the machine, of the local networks, of the
    /// link (such as the metadata service of the clouds, <c>169.254.169.254</c>), a multicast address, or another address
    /// of the special-purpose registries of the IANA (RFC 6890).
    /// </summary>
    public static bool IsPublic(IPAddress address)
    {
        address = Normalize(address);
        Span<byte> bytes = stackalloc byte[16];
        if (!address.TryWriteBytes(bytes, out var length))
            return false;

        return length == 4 ? IsPublicIPv4(bytes[..4]) : IsPublicIPv6(bytes);
    }

    private static bool IsPublicIPv4(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0 or 10 or 127, ..] => false,
        [100, >= 64 and <= 127, ..] => false,
        [169, 254, ..] => false,
        [172, >= 16 and <= 31, ..] => false,
        [192, 0, 0 or 2, _] => false,
        [192, 88, 99, _] => false,
        [192, 168, ..] => false,
        [198, 18 or 19, ..] => false,
        [198, 51, 100, _] => false,
        [203, 0, 113, _] => false,
        [>= 224, ..] => false,
        _ => true,
    };

    private static bool IsPublicIPv6(ReadOnlySpan<byte> bytes) => bytes switch
    {
        // NAT64 (64:ff9b::/96) and 6to4 (2002::/16): the packets go to the IPv4 address that the address contains
        [0x00, 0x64, 0xFF, 0x9B, 0, 0, 0, 0, 0, 0, 0, 0, ..] => IsPublicIPv4(bytes[12..]),
        [0x20, 0x02, ..] => IsPublicIPv4(bytes[2..6]),

        // The protocols of the IETF, such as Teredo (2001::/23), and the documentation (2001:db8::/32 and 3fff::/20)
        [0x20, 0x01, 0x00 or 0x01, ..] => false,
        [0x20, 0x01, 0x0D, 0xB8, ..] => false,
        [0x3F, 0xFF, <= 0x0F, ..] => false,

        // The global unicast addresses are all in 2000::/3
        [>= 0x20 and <= 0x3F, ..] => true,
        _ => false,
    };
}
