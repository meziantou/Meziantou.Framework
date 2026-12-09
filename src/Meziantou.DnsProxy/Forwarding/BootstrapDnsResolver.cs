using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.DnsClient;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;

namespace Meziantou.DnsProxy.Forwarding;

/// <summary>
/// Resolves upstream hostnames using the configured bootstrap DNS servers, so the proxy does not depend on the
/// machine's own resolver. Results are cached so a hostname is resolved once rather than on every connection.
/// </summary>
internal sealed class BootstrapDnsResolver
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TotalBudget = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<IPEndPoint> _bootstrapServers;
    private readonly TimeProvider _timeProvider;

    public BootstrapDnsResolver(IReadOnlyList<IPEndPoint> bootstrapServers, TimeProvider timeProvider)
    {
        _bootstrapServers = bootstrapServers;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Resolves <paramref name="host"/>, trying the bootstrap servers in order. A server that fails or does not answer in
    /// time is skipped, and the result is empty when no server answers within <see cref="TotalBudget"/>.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return [literal];
        }

        if (TryGetCached(host, out var cached))
        {
            return cached;
        }

        var addresses = await QueryBootstrapServersAsync(host, cancellationToken).ConfigureAwait(false);
        if (addresses.Count > 0)
        {
            _cache[host] = new CacheEntry(addresses, _timeProvider.GetUtcNow().Add(CacheDuration));
        }

        return addresses;
    }

    /// <summary>
    /// Synchronous entry point for <see cref="DnsClientOptions.ServerAddressResolver"/>, which does not have an
    /// asynchronous overload. Cache hits never block; a miss is bounded by <see cref="TotalBudget"/>.
    /// </summary>
    public IReadOnlyList<IPAddress> Resolve(string host)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return [literal];
        }

        if (TryGetCached(host, out var cached))
        {
            return cached;
        }

        using var cancellationTokenSource = new CancellationTokenSource(TotalBudget);
        try
        {
            return ResolveAsync(host, cancellationTokenSource.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return [];
        }
    }

    private bool TryGetCached(string host, out IReadOnlyList<IPAddress> addresses)
    {
        if (_cache.TryGetValue(host, out var entry) && entry.ExpiresAtUtc > _timeProvider.GetUtcNow())
        {
            addresses = entry.Addresses;
            return true;
        }

        addresses = [];
        return false;
    }

    private async Task<IReadOnlyList<IPAddress>> QueryBootstrapServersAsync(string host, CancellationToken cancellationToken)
    {
        using var budget = new CancellationTokenSource(TotalBudget);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);

        foreach (var bootstrapServer in _bootstrapServers)
        {
            if (linked.IsCancellationRequested)
            {
                break;
            }

            var addresses = await QueryBootstrapServerAsync(bootstrapServer, host, linked.Token).ConfigureAwait(false);

            // The queries swallow the cancellation of the linked token, whether it comes from the budget or from the
            // caller. Running out of budget means that no server answered, but the caller's cancellation must reach the
            // caller, even when one query type answered before it: that partial answer must not be returned and cached.
            cancellationToken.ThrowIfCancellationRequested();
            if (addresses.Count > 0)
            {
                return addresses;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return [];
    }

    private static async Task<IReadOnlyList<IPAddress>> QueryBootstrapServerAsync(IPEndPoint bootstrapServer, string host, CancellationToken cancellationToken)
    {
        using var client = new DnsClient(bootstrapServer.ToString(), DnsClientProtocol.Udp, new DnsClientOptions
        {
            Timeout = QueryTimeout,
            EnableEdns = false,
        });

        // A and AAAA are independent; querying them together halves the latency of a cold resolution.
        var results = await Task.WhenAll(
            QueryAsync(client, host, DnsQueryType.A, cancellationToken),
            QueryAsync(client, host, DnsQueryType.AAAA, cancellationToken)).ConfigureAwait(false);

        var addresses = new List<IPAddress>();
        foreach (var result in results)
        {
            addresses.AddRange(result);
        }

        return addresses;
    }

    private static async Task<IReadOnlyList<IPAddress>> QueryAsync(DnsClient client, string host, DnsQueryType queryType, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.QueryAsync(host, queryType, cancellationToken).ConfigureAwait(false);
            return [.. response.Answers.GetIPAddresses()];
        }
        catch (Exception ex) when (ex is DnsProtocolException or TimeoutException or OperationCanceledException or SocketException or IOException)
        {
            // DnsClient throws TimeoutException when the server does not answer within QueryTimeout. Like the other
            // failures, it must not discard the answer to the other query type, nor prevent trying the next server.
            return [];
        }
    }

    private sealed record CacheEntry(IReadOnlyList<IPAddress> Addresses, DateTimeOffset ExpiresAtUtc);
}
