using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Meziantou.Framework.Http.ServerSideRequestForgery.Fuzz;

/// <summary>
/// A reference implementation of the decision for an address. Every address and every network is written as a range of
/// 128-bit numbers, the IPv4 ones in the IPv4-mapped range (::ffff:0:0/96).
/// </summary>
internal sealed class ReferencePolicy(ServerSideRequestForgeryOptions options)
{
    private static readonly UInt128 MappedPrefix = (UInt128)0xFFFF << 32;

    /// <summary>The position of the four bytes of the IPv4 address for each length of a NAT64 prefix (RFC 6052, section 2.2).</summary>
    private static readonly Dictionary<int, int[]> Nat64BytePositions = new()
    {
        [32] = [4, 5, 6, 7],
        [40] = [5, 6, 7, 9],
        [48] = [6, 7, 9, 10],
        [56] = [7, 9, 10, 11],
        [64] = [9, 10, 11, 12],
        [96] = [12, 13, 14, 15],
    };

    public bool IsSafe(IPAddress address)
    {
        var value = ToNumber(address);
        if (IsInAny(options.SafeIpNetworks, value))
            return true;

        // The deny list applies to an address of a NAT64 network, except for the networks that contain the whole NAT64 network
        var nat64Networks = IsMapped(value) ? [] : options.Nat64Networks.Where(network => IsIn(network, value)).ToList();
        foreach (var network in nat64Networks)
        {
            var bytes = address.GetAddressBytes();
            var embeddedAddress = new IPAddress(Nat64BytePositions[network.PrefixLength].Select(position => bytes[position]).ToArray());
            if (!IsInAny(options.SafeIpNetworks, ToNumber(embeddedAddress)) && IsInAny(options.UnsafeIpNetworks, ToNumber(embeddedAddress)))
                return false;
        }

        var unsafeNetworks = options.UnsafeIpNetworks.Where(network => nat64Networks.TrueForAll(nat64Network => network.PrefixLength > nat64Network.PrefixLength));
        return !IsInAny(unsafeNetworks, value);
    }

    private static bool IsInAny(IEnumerable<IPNetwork> networks, UInt128 value) => networks.Any(network => IsIn(network, value));

    private static bool IsIn(IPNetwork network, UInt128 value)
    {
        var baseAddress = ToNumber(network.BaseAddress);
        var prefixLength = network.BaseAddress.AddressFamily is AddressFamily.InterNetwork ? 96 + network.PrefixLength : network.PrefixLength;

        // A large IPv6 network, such as ::/8, contains the mapped range but says nothing about the IPv4 addresses
        if (IsMapped(value) && prefixLength < 96)
            return false;

        return prefixLength is 0 || (baseAddress >> (128 - prefixLength)) == (value >> (128 - prefixLength));
    }

    private static bool IsMapped(UInt128 value) => (value >> 32) == (MappedPrefix >> 32);

    private static UInt128 ToNumber(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length is 4 ? MappedPrefix | BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt128BigEndian(bytes);
    }
}
