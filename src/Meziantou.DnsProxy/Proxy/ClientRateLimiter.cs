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

    /// <summary>The number of queries of a client that can wait for the ones that it already has in progress.</summary>
    internal const int MaxWaitingQueriesPerClient = 256;

    private readonly PartitionedRateLimiter<IPAddress?> _limiter;
    private readonly PartitionedRateLimiter<IPAddress?> _upstreamQueryLimiter;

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

        var maxUpstreamQueries = options.Value.MaxConcurrentUpstreamQueriesPerClient;
        _upstreamQueryLimiter = PartitionedRateLimiter.Create<IPAddress?, object>(clientAddress =>
        {
            if (maxUpstreamQueries <= 0 || clientAddress is null)
            {
                return RateLimitPartition.GetNoLimiter(NoLimiterPartitionKey);
            }

            return RateLimitPartition.GetConcurrencyLimiter(
                (object)GetPartitionAddress(clientAddress, ipv6PrefixLength),
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = maxUpstreamQueries,
                    QueueLimit = MaxWaitingQueriesPerClient,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                });
        });
    }

    /// <summary>
    /// Gets how long a query waits for the other ones of its client. The clients commonly send a query again, or give up, after
    /// 5 seconds.
    /// </summary>
    internal TimeSpan UpstreamQueryWaitTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public bool TryAcquire(IPAddress? clientAddress)
    {
        using var lease = _limiter.AttemptAcquire(clientAddress);
        return lease.IsAcquired;
    }

    /// <summary>
    /// Waits until the client can send another query to the upstreams. The query is in progress until the lease is disposed.
    /// The lease is not acquired when too many queries of the client wait, or when this one waited for too long.
    /// </summary>
    public ValueTask<RateLimitLease> AcquireUpstreamQueryAsync(IPAddress? clientAddress, CancellationToken cancellationToken)
    {
        // Fails when other queries wait, so this one does not overtake them
        var lease = _upstreamQueryLimiter.AttemptAcquire(clientAddress);
        if (lease.IsAcquired)
            return ValueTask.FromResult(lease);

        return WaitAsync(lease);

        async ValueTask<RateLimitLease> WaitAsync(RateLimitLease failedLease)
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(UpstreamQueryWaitTimeout);
            try
            {
                return await _upstreamQueryLimiter.AcquireAsync(clientAddress, permitCount: 1, timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return failedLease;
            }
        }
    }

    public void Dispose()
    {
        _limiter.Dispose();
        _upstreamQueryLimiter.Dispose();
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
