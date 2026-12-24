using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Meziantou.DnsProxy.Proxy;

internal sealed class ClientRateLimiter : IDisposable
{
    private const int IPv6AddressLength = 128;

    private static readonly object NoLimiterPartitionKey = new();
    private static readonly TimeSpan WindowDuration = TimeSpan.FromMinutes(1);

    private readonly PartitionedRateLimiter<IPAddress?> _limiter;

    public ClientRateLimiter(IOptions<DnsProxyOptions> options)
    {
        var maxQueriesPerWindow = options.Value.MaxDnsQueriesPerClientPerMinute;
        var ipv6PrefixLength = Math.Clamp(options.Value.RateLimitIPv6PrefixLength, 1, IPv6AddressLength);
        _limiter = PartitionedRateLimiter.Create<IPAddress?, object>(clientAddress =>
        {
            if (maxQueriesPerWindow <= 0 || clientAddress is null)
            {
                return RateLimitPartition.GetNoLimiter(NoLimiterPartitionKey);
            }

            return RateLimitPartition.GetFixedWindowLimiter(
                (object)GetPartitionAddress(clientAddress, ipv6PrefixLength),
                _ => new FixedWindowRateLimiterOptions
                {
                    AutoReplenishment = true,
                    PermitLimit = maxQueriesPerWindow,
                    QueueLimit = 0,
                    Window = WindowDuration,
                });
        });
    }

    public bool TryAcquire(IPAddress? clientAddress)
    {
        using var lease = _limiter.AttemptAcquire(clientAddress);
        return lease.IsAcquired;
    }

    public void Dispose()
    {
        _limiter.Dispose();
    }

    /// <summary>
    /// Returns the address that identifies the client. An IPv4 client is the same one whether the listener is bound to an
    /// IPv4 address or to <c>::</c>. An IPv6 host usually has a whole /64 network, and can send each query from another
    /// address, so its network identifies it. All the hosts of a link share the link-local prefix, so it identifies nobody.
    /// </summary>
    private static IPAddress GetPartitionAddress(IPAddress address, int ipv6PrefixLength)
    {
        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4();

        if (address.AddressFamily is not AddressFamily.InterNetworkV6 || address.IsIPv6LinkLocal || ipv6PrefixLength == IPv6AddressLength)
            return address;

        Span<byte> bytes = stackalloc byte[IPv6AddressLength / 8];
        _ = address.TryWriteBytes(bytes, out _);
        var fullByteCount = ipv6PrefixLength / 8;
        if (ipv6PrefixLength % 8 is not 0 and var remainingBitCount)
        {
            bytes[fullByteCount] &= (byte)(0xFF << (8 - remainingBitCount));
            fullByteCount++;
        }

        bytes[fullByteCount..].Clear();
        return new IPAddress(bytes);
    }
}
