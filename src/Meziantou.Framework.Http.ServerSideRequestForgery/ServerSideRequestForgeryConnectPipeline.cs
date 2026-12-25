using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Http.ServerSideRequestForgery;

internal static class ServerSideRequestForgeryConnectPipeline
{
    // Reserved TLD (RFC2606): never a real destination, so a proxy returned for it is the handler's proxy address.
    private static readonly Uri[] ProxyProbeUris = [new("https://ssrf-proxy-probe.invalid/"), new("http://ssrf-proxy-probe.invalid/")];

    // Short enough that a proxy reconfiguration takes effect promptly, long enough to cover a burst of connections.
    // The window is not attacker-controlled: it bounds how long a change the application makes takes to be observed.
    internal const long ProxyProbeCacheDurationMs = 1000;

    private static readonly ConditionalWeakTable<IWebProxy, ProxyProbeCache> ProxyProbeCaches = [];

    internal static void Configure(SocketsHttpHandler handler, ServerSideRequestForgeryOptions options, IDnsIpAddressResolver dnsIpAddressResolver)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.ResolutionStrategy);
        ArgumentNullException.ThrowIfNull(dnsIpAddressResolver);

        // Assigning the callback would discard the existing one, and the connection would no longer be established
        // the way the caller configured it. Silently dropping it is worse than refusing: nothing would report that
        // the custom transport had stopped running.
        if (handler.ConnectCallback is not null)
            throw new InvalidOperationException("The handler already has a ConnectCallback, which SSRF protection would replace. Remove it, or configure SSRF protection on a handler that does not define one.");

        handler.ConnectCallback = (context, cancellationToken) => ConnectGuardingAgainstProxyAsync(handler, context, options, dnsIpAddressResolver, cancellationToken);
    }

    internal static async ValueTask<IPAddress> ResolveAndSelectIpAddressAsync(Uri requestUri, DnsEndPoint dnsEndPoint, ServerSideRequestForgeryOptions options, IDnsIpAddressResolver dnsIpAddressResolver, CancellationToken cancellationToken)
    {
        var safeAddresses = await ResolveSafeIpAddressesAsync(requestUri, dnsEndPoint, options, dnsIpAddressResolver, cancellationToken).ConfigureAwait(false);
        return await SelectIpAddressAsync(requestUri, safeAddresses, options, cancellationToken).ConfigureAwait(false);
    }

    internal static async ValueTask<List<IPAddress>> ResolveSafeIpAddressesAsync(Uri requestUri, DnsEndPoint dnsEndPoint, ServerSideRequestForgeryOptions options, IDnsIpAddressResolver dnsIpAddressResolver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requestUri);
        ArgumentNullException.ThrowIfNull(dnsEndPoint);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.ResolutionStrategy);
        ArgumentNullException.ThrowIfNull(dnsIpAddressResolver);
        var logger = options.Logger;

        EnsureSchemeIsAllowed(requestUri, options);

        if (!HostsMatch(dnsEndPoint.Host, requestUri.IdnHost))
        {
            Log.RejectedHostMismatch(logger, FormatRequestOrigin(requestUri), dnsEndPoint.Host, requestUri.IdnHost);
            ServerSideRequestForgeryMetrics.IncrementRejectedRequest("host_mismatch");
            throw new ServerSideRequestForgeryException("The host resolved for the connection does not match the request URI authority.");
        }

        // Security decision (TOCTOU): resolve DNS for each outbound connection attempt.
        // Caching DNS would allow stale validation decisions and could reopen SSRF vectors
        // if a hostname changes after an earlier check but before later use.
        var resolvedAddresses = await dnsIpAddressResolver.ResolveAsync(dnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
        if (resolvedAddresses.Count == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        return FilterSafeAddresses(requestUri, resolvedAddresses, options, logger);
    }

    internal static ValueTask<IPAddress> SelectIpAddressAsync(Uri requestUri, List<IPAddress> safeAddresses, ServerSideRequestForgeryOptions options, CancellationToken cancellationToken)
    {
        return SelectIpAddressAsync(requestUri, safeAddresses, options, reportStrategyFailure: true, cancellationToken);
    }

    // reportStrategyFailure: whether a strategy that has no candidate left is a rejection worth reporting. It is on
    // the first selection, where it means the policy refused every validated address. It is not once a connect has
    // already failed: the caller then re-asks over the addresses that remain, and running out of them is an ordinary
    // connection failure, not an SSRF rejection. Reporting it there would put a Warning and a rejected_requests
    // increment on every unreachable host.
    private static async ValueTask<IPAddress> SelectIpAddressAsync(Uri requestUri, List<IPAddress> safeAddresses, ServerSideRequestForgeryOptions options, bool reportStrategyFailure, CancellationToken cancellationToken)
    {
        var logger = options.Logger;
        IPAddress selectedAddress;
        try
        {
            selectedAddress = await options.ResolutionStrategy.ResolveAsync(safeAddresses, options, cancellationToken).ConfigureAwait(false);
        }
        catch (ServerSideRequestForgeryException ex) when (reportStrategyFailure)
        {
            Log.RejectedResolutionStrategyFailure(logger, FormatRequestOrigin(requestUri), ex.Message);
            ServerSideRequestForgeryMetrics.IncrementRejectedRequest("resolution_strategy_failure");
            throw;
        }

        if (!ContainsAddress(safeAddresses, selectedAddress))
        {
            Log.RejectedSelectedAddressNotInSafeSet(logger, FormatRequestOrigin(requestUri));
            ServerSideRequestForgeryMetrics.IncrementRejectedRequest("selected_address_not_validated");
            throw new ServerSideRequestForgeryException("The resolution strategy selected an address that was not part of the validated safe set.");
        }

        return selectedAddress;
    }

    // A loop rather than List.Exists: the lambda captured selectedAddress, which made the async method allocate a
    // closure and a delegate on every selection.
    private static bool ContainsAddress(List<IPAddress> addresses, IPAddress selectedAddress)
    {
        foreach (var address in addresses)
        {
            if (address.Equals(selectedAddress))
                return true;
        }

        return false;
    }

    private static ValueTask<Stream> ConnectGuardingAgainstProxyAsync(SocketsHttpHandler handler, SocketsHttpConnectionContext context, ServerSideRequestForgeryOptions options, IDnsIpAddressResolver dnsIpAddressResolver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        EnsureConnectionIsNotToAProxy(handler, context.InitialRequestMessage, context.DnsEndPoint, options);
        return ConnectAsync(context, options, dnsIpAddressResolver, cancellationToken);
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, ServerSideRequestForgeryOptions options, IDnsIpAddressResolver dnsIpAddressResolver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var requestUri = context.InitialRequestMessage?.RequestUri ?? throw new InvalidOperationException("The request URI cannot be null.");
        var safeAddresses = await ResolveSafeIpAddressesAsync(requestUri, context.DnsEndPoint, options, dnsIpAddressResolver, cancellationToken).ConfigureAwait(false);

        // Every address here has already been validated. Ask the strategy again after each failure, over the
        // addresses that are left, so the fallback keeps whatever constraint the strategy expresses: Ipv4Only
        // never falls back to IPv6, and PreferIpv4 falls back to IPv6 only once every IPv4 address has failed.
        var remainingAddresses = safeAddresses;
        Exception? lastConnectException = null;
        while (remainingAddresses.Count > 0)
        {
            IPAddress selectedAddress;
            try
            {
                selectedAddress = await SelectIpAddressAsync(requestUri, remainingAddresses, options, reportStrategyFailure: lastConnectException is null, cancellationToken).ConfigureAwait(false);
            }
            catch (ServerSideRequestForgeryException) when (lastConnectException is not null)
            {
                // The strategy has no candidate left among the addresses that have not already failed.
                break;
            }

            // The returned NetworkStream owns the socket lifetime once the connection succeeds.
#pragma warning disable CA2000 // Dispose objects before losing scope
            var socket = CreateConnectSocket(selectedAddress.AddressFamily);
#pragma warning restore CA2000
            try
            {
                await socket.ConnectAsync(new IPEndPoint(selectedAddress, context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                if (ex is OperationCanceledException || cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                lastConnectException = ex;
                remainingAddresses.Remove(selectedAddress);
            }
        }

        throw lastConnectException ?? new SocketException((int)SocketError.HostNotFound);
    }

    internal static Socket CreateConnectSocket(AddressFamily addressFamily)
    {
        // Mirrors the defaults the runtime applies on its own connect path (HttpConnectionPool.ConnectToTcpHostAsync).
        // Replacing ConnectCallback opts out of those defaults, and leaving Nagle's algorithm enabled adds latency
        // to every request whose body is written in small chunks.
        return new Socket(addressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
    }

    private static List<IPAddress> FilterSafeAddresses(Uri requestUri, IReadOnlyList<IPAddress> resolvedAddresses, ServerSideRequestForgeryOptions options, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(requestUri);
        ArgumentNullException.ThrowIfNull(resolvedAddresses);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        var safeAddresses = new List<IPAddress>(resolvedAddresses.Count);
        var hasUnsafeAddress = false;
        foreach (var address in resolvedAddresses)
        {
            if (IsSafeAddress(address, options))
            {
                safeAddresses.Add(address);
            }
            else
            {
                hasUnsafeAddress = true;
            }
        }

        if (safeAddresses.Count == 0)
        {
            Log.RejectedAllResolvedAddressesUnsafe(logger, FormatRequestOrigin(requestUri));
            ServerSideRequestForgeryMetrics.IncrementRejectedRequest("all_resolved_addresses_unsafe");
            throw new ServerSideRequestForgeryException("No safe IP addresses were found after validation.");
        }

        if (hasUnsafeAddress && options.DisallowMixedSafeAndUnsafeIpAddresses)
        {
            Log.RejectedMixedResolvedAddresses(logger, FormatRequestOrigin(requestUri));
            ServerSideRequestForgeryMetrics.IncrementRejectedRequest("mixed_addresses_disallowed");
            throw new ServerSideRequestForgeryException("The hostname resolved to a mix of safe and unsafe IP addresses.");
        }

        return safeAddresses;
    }

    internal static bool IsSafeAddress(IPAddress address, ServerSideRequestForgeryOptions options)
    {
        if (address.AddressFamily is not AddressFamily.InterNetwork and not AddressFamily.InterNetworkV6)
        {
            return false;
        }

        var normalizedAddress = NormalizeAddress(address);
        if (AnyNetworkContains(options.SafeIpNetworks, normalizedAddress))
        {
            return true;
        }

        // A NAT64 gateway sends the packet to the embedded IPv4 address, so that address is the destination to check. The prefix itself is usually
        // in the deny list, because it embeds an IPv4 address: only the networks that are more specific than the prefix still apply to the address.
        var minimumPrefixLength = 0;
        if (normalizedAddress.AddressFamily is AddressFamily.InterNetworkV6)
        {
            foreach (var nat64Network in options.Nat64Networks)
            {
                if (!nat64Network.Contains(normalizedAddress))
                    continue;

                var embeddedAddress = GetNat64EmbeddedAddress(normalizedAddress, nat64Network.PrefixLength);
                if (!AnyNetworkContains(options.SafeIpNetworks, embeddedAddress) && AnyNetworkContains(options.UnsafeIpNetworks, embeddedAddress))
                    return false;

                minimumPrefixLength = Math.Max(minimumPrefixLength, nat64Network.PrefixLength + 1);
            }
        }

        return !AnyNetworkContains(options.UnsafeIpNetworks, normalizedAddress, minimumPrefixLength);
    }

    /// <summary>Extracts the IPv4 address that an address of a NAT64 network embeds (RFC 6052, section 2.2).</summary>
    private static IPAddress GetNat64EmbeddedAddress(IPAddress address, int prefixLength)
    {
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);

        // The IPv4 address follows the prefix, and skips the bits 64 to 71, which are reserved
        const int ReservedByteIndex = 8;
        Span<byte> embeddedBytes = stackalloc byte[4];
        var index = prefixLength / 8;
        for (var i = 0; i < embeddedBytes.Length; i++)
        {
            if (index == ReservedByteIndex)
            {
                index++;
            }

            embeddedBytes[i] = bytes[index];
            index++;
        }

        return new IPAddress(embeddedBytes);
    }

    // Runs for every resolved address against every configured network. A plain loop avoids the closure and the two
    // delegates Enumerable.Any allocated per address, and the delegate call per network.
    private static bool AnyNetworkContains(ICollection<IPNetwork> networks, IPAddress address, int minimumPrefixLength = 0)
    {
        // The options always create these collections as List<T>; enumerating it directly avoids boxing its enumerator.
        if (networks is List<IPNetwork> list)
        {
            foreach (var network in list)
            {
                if (network.PrefixLength >= minimumPrefixLength && NetworkContains(network, address))
                    return true;
            }

            return false;
        }

        foreach (var network in networks)
        {
            if (network.PrefixLength >= minimumPrefixLength && NetworkContains(network, address))
                return true;
        }

        return false;
    }

    private static bool NetworkContains(IPNetwork network, IPAddress address)
    {
        if (network.Contains(address))
            return true;

        // The addresses are converted to IPv4 before the comparison, so a network written in the IPv4-mapped form (::ffff:8.8.8.0/120) must be
        // converted too. A shorter prefix, such as ::/8, is an IPv6 network that also contains the mapped range. Comparing the mapped form of the
        // address with the network does not work on .NET 10, where ::ffff:0:0/96 contains no address.
        return address.AddressFamily is AddressFamily.InterNetwork
            && network.PrefixLength >= 96
            && network.BaseAddress.IsIPv4MappedToIPv6
            && new IPNetwork(network.BaseAddress.MapToIPv4(), network.PrefixLength - 96).Contains(address);
    }

    internal static void EnsureConnectionIsNotToAProxy(SocketsHttpHandler handler, HttpRequestMessage request, DnsEndPoint dnsEndPoint, ServerSideRequestForgeryOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);

        var requestUri = request.RequestUri ?? throw new InvalidOperationException("The request URI cannot be null.");
        if (!IsConnectionToAProxy(handler, request, requestUri, dnsEndPoint))
            return;

        Log.RejectedProxyConnection(options.Logger, FormatRequestOrigin(requestUri), dnsEndPoint.Host);
        ServerSideRequestForgeryMetrics.IncrementRejectedRequest("proxy_connection");
        throw new ServerSideRequestForgeryException("The connection targets a proxy. The request's real destination is established by the proxy and is not visible here, so it cannot be validated. Set SocketsHttpHandler.UseProxy to false, or send requests that need SSRF protection through a handler that does not use a proxy.");
    }

    private static bool IsConnectionToAProxy(SocketsHttpHandler handler, HttpRequestMessage request, Uri requestUri, DnsEndPoint dnsEndPoint)
    {
        // Reading the proxy here rather than when the callback is installed keeps the check correct when the
        // proxy is assigned after ConfigureSsrf, or when HttpClient.DefaultProxy changes later.
        var proxy = handler.UseProxy ? handler.Proxy ?? HttpClient.DefaultProxy : null;
        if (proxy is null)
            return false;

        // A tunnelled destination is opened by a CONNECT request the pool builds itself, targeting the proxy and
        // naming the real destination only in the Host header. The proxy has already been consulted by then, for
        // a destination this callback never receives, so asking it anything here answers about the wrong URI: a
        // proxy that applies to some destinations only (a PAC script, a custom IWebProxy) reports DIRECT for
        // everything reachable from here and would hide the destination it does proxy behind its own address.
        // The tunnel request is therefore the signal, and it is conclusive on its own.
        if (request.Method == HttpMethod.Connect)
            return true;

        // Asking about the request URI alone is not enough. For an https target the pool substitutes the proxy's
        // own URI as the initial request, and GetProxy then returns that same URI - which is indistinguishable
        // from "this destination is bypassed". So also probe with destinations that are certainly not the proxy,
        // which reveals the proxy's address even when the request URI has been substituted.
        if (ProxyAddressMatchesEndPoint(proxy, requestUri, dnsEndPoint, unknownMeansProxied: true))
            return true;

        foreach (var probeAddress in GetProbeProxyAddresses(proxy))
        {
            if (probeAddress is not null && MatchesEndPoint(probeAddress, dnsEndPoint))
                return true;
        }

        return false;
    }

    // The probe destinations are constant, so the answer depends only on the proxy, not on the request. Resolving
    // them per connection is what costs: a PAC-backed proxy evaluates the script for every lookup, and WinHTTP
    // caches by URL, so the reserved probe destinations are a permanent cache miss while the real request URI is
    // not. Caching them per proxy instance for a short window collapses that cost across a burst of connections.
    private static Uri?[] GetProbeProxyAddresses(IWebProxy proxy)
    {
        var cache = ProxyProbeCaches.GetOrCreateValue(proxy);
        var cachedAddresses = cache.TryGet();
        if (cachedAddresses is not null)
            return cachedAddresses;

        var addresses = new Uri?[ProxyProbeUris.Length];
        for (var i = 0; i < ProxyProbeUris.Length; i++)
        {
            addresses[i] = TryGetProxyAddress(proxy, ProxyProbeUris[i]);
        }

        cache.Set(addresses);
        return addresses;
    }

    /// <summary>Resolves the proxy address for a probe destination, or <see langword="null"/> when the proxy does not apply to it.</summary>
    private static Uri? TryGetProxyAddress(IWebProxy proxy, Uri destination)
    {
        Uri? proxyUri;
        try
        {
            proxyUri = proxy.GetProxy(destination);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A probe destination the proxy dislikes tells us nothing and must not fail an ordinary request.
            return null;
        }

        // IWebProxy reports "no proxy for this destination" either by returning null (HttpClient.DefaultProxy)
        // or by returning the destination itself (WebProxy when the address is bypassed).
        return proxyUri == destination ? null : proxyUri;
    }

    private static bool ProxyAddressMatchesEndPoint(IWebProxy proxy, Uri destination, DnsEndPoint dnsEndPoint, bool unknownMeansProxied)
    {
        Uri? proxyUri;
        try
        {
            proxyUri = proxy.GetProxy(destination);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A proxy that cannot answer for the real request is treated as one that applies, so the connection
            // fails closed.
            return unknownMeansProxied;
        }

        // IWebProxy reports "no proxy for this destination" either by returning null (HttpClient.DefaultProxy)
        // or by returning the destination itself (WebProxy when the address is bypassed).
        if (proxyUri is null || proxyUri == destination)
            return false;

        return MatchesEndPoint(proxyUri, dnsEndPoint);
    }

    private static bool MatchesEndPoint(Uri proxyUri, DnsEndPoint dnsEndPoint)
    {
        return proxyUri.Port == dnsEndPoint.Port
            && HostsMatch(proxyUri.IdnHost, dnsEndPoint.Host);
    }

    private sealed class ProxyProbeCache
    {
        private Uri?[]? _addresses;
        private long _expiresAt;

        public Uri?[]? TryGet()
        {
            var addresses = Volatile.Read(ref _addresses);
            if (addresses is null || Environment.TickCount64 >= Volatile.Read(ref _expiresAt))
                return null;

            return addresses;
        }

        public void Set(Uri?[] addresses)
        {
            Volatile.Write(ref _expiresAt, Environment.TickCount64 + ProxyProbeCacheDurationMs);
            Volatile.Write(ref _addresses, addresses);
        }
    }

    internal static void EnsureSchemeIsAllowed(Uri requestUri, ServerSideRequestForgeryOptions options)
    {
        if (IsAllowedScheme(requestUri, options))
            return;

        Log.RejectedUnsafeScheme(options.Logger, FormatRequestOrigin(requestUri), requestUri.Scheme);
        ServerSideRequestForgeryMetrics.IncrementRejectedRequest("unsafe_scheme");
        throw new ServerSideRequestForgeryException($"The URI scheme '{requestUri.Scheme}' is not allowed.");
    }

    private static bool IsAllowedScheme(Uri requestUri, ServerSideRequestForgeryOptions options)
    {
        // SafeSchemes is the HashSet the options create, which compares with OrdinalIgnoreCase: a lookup gives the same
        // answer as comparing every entry, without enumerating the set and allocating a closure per connection.
        return options.SafeSchemes.Contains(requestUri.Scheme);
    }

    private static bool HostsMatch(string endpointHost, string requestUriHost)
    {
        return NormalizeHost(endpointHost).Equals(NormalizeHost(requestUriHost), StringComparison.OrdinalIgnoreCase);
    }

    // Returns a slice rather than a new string: an IPv6 literal or a trailing dot would otherwise allocate one per comparison.
    private static ReadOnlySpan<char> NormalizeHost(ReadOnlySpan<char> host)
    {
        if (host.Length >= 2 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }

        return host.TrimEnd('.');
    }

    /// <summary>Formats the destination for a log message, keeping only the parts that identify it.</summary>
    /// <remarks>
    /// The full <see cref="Uri"/> must never reach a log: <see cref="Uri.ToString"/> keeps the userinfo and the
    /// query string, so a rejected request carrying basic-auth credentials, a bearer token or a signed-URL
    /// signature would write that secret at Warning level. The origin is what identifies the destination, and it
    /// is the only part a rejection needs.
    /// </remarks>
    internal static string FormatRequestOrigin(Uri requestUri)
    {
        return $"{requestUri.Scheme}://{requestUri.IdnHost}:{requestUri.Port}";
    }

    private static IPAddress NormalizeAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4();
        }

        return address;
    }
}
