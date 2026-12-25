using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.Fuzzing;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.Http.ServerSideRequestForgery.Fuzz;

/// <summary>
/// The decision for an address agrees with <see cref="ReferencePolicy"/>, whatever the safe, unsafe and NAT64 networks. No
/// address that this policy blocks reaches the resolution strategy or is selected, whatever the notation of the host in the
/// URL and the answer of the DNS. A rejection never writes the user information, the path or the query string to the logs.
/// No target opens a connection.
/// </summary>
public static class ServerSideRequestForgeryFuzzTargets
{
    private const string Secret = "s3cr3t";
    private const int MaxLines = 32;

    private static readonly string[] AddressTokens =
    [
        "\n", "/", "safe ", "unsafe ", "nat64 ", ".", ":", "::", "::ffff:", "::ffff:0:", "64:ff9b::", "64:ff9b:1::", "2001:db8:122:344::", "2002:", "%1",
        "127.0.0.1", "169.254.169.254", "168.63.129.16", "10.0.0.0/8", "8.8.8.8", "255", "ffff", "/0", "/32", "/40", "/48", "/56", "/64", "/96", "/120", "/128",
    ];

    private static readonly string[] UrlTokens =
    [
        "http://", "https://", "ws://", "wss://", "ftp://", "@", ":", "/", "?", "#", ".", "..", "[", "]", "%", "%2E", "\\", "xn--",
        "127.0.0.1", "127.1", "2130706433", "017700000001", "0x7f000001", "0x7f.0.0.1", "0177.0.0.1", "0", "localhost", "example.com", ":443", ":80",
        "[::1]", "[::ffff:127.0.0.1]", "[::ffff:7f00:1]", "[fe80::1%251]", "169.254.169.254", "１２７", "①②⑦", "。", "．", "｡", "\u00AD", "\u200B", "\u202E", "ⓛocalhost",
    ];

    private static readonly IPAddress PublicAddress = IPAddress.Parse("8.8.8.8");

    private static readonly IpAddressResolutionStrategy[] Strategies =
    [
        IpAddressResolutionStrategy.PreferIpv4,
        IpAddressResolutionStrategy.Ipv4Only,
        IpAddressResolutionStrategy.Ipv6Only,
        IpAddressResolutionStrategy.Random,
        IpAddressResolutionStrategy.RoundRobin,
    ];

    /// <summary>
    /// The first line is an address, and each other line adds a network to the options ("safe", "unsafe", "nat64"). The first
    /// bit removes the default networks. The decision is the one of the reference implementation, and an IPv4 address and its
    /// IPv4-mapped form have the same one.
    /// </summary>
    [FuzzTarget("ssrf-address")]
    [FuzzSeedSource(nameof(GetAddressSeeds))]
    [FuzzDictionary(nameof(AddressTokens))]
    internal static void Address(byte flags, string text)
    {
        var lines = text.Split('\n', MaxLines);
        var options = CreateOptions(flags, lines.AsSpan(1));
        if (!IPAddress.TryParse(lines[0], out var address))
            return;

        var isSafe = ServerSideRequestForgeryConnectPipeline.IsSafeAddress(address, options);
        FuzzAssert.Equal(new ReferencePolicy(options).IsSafe(address), isSafe, $"The decision for {address} is not the one of the reference implementation");

        var otherForm = address switch
        {
            { AddressFamily: AddressFamily.InterNetwork } => address.MapToIPv6(),
            { IsIPv4MappedToIPv6: true } => address.MapToIPv4(),
            _ => null,
        };
        if (otherForm is not null)
        {
            FuzzAssert.Equal(isSafe, ServerSideRequestForgeryConnectPipeline.IsSafeAddress(otherForm, options), $"The decisions for {address} and {otherForm} differ");
        }
    }

    /// <summary>
    /// The host of any URL is resolved as the C library does, which accepts more notations of an IPv4 address than
    /// <see cref="Uri"/>. The connection is only allowed when the address is safe, and to this address.
    /// </summary>
    [FuzzTarget("ssrf-url")]
    [FuzzSeedSource(nameof(GetUrlSeeds))]
    [FuzzDictionary(nameof(UrlTokens))]
    internal static void Url(string url)
    {
        if (!TryCreateUri(url, out var uri, out var host))
            return;

        var options = new ServerSideRequestForgeryOptions();
        options.SafeSchemes.Add(Uri.UriSchemeHttp);
        var policy = new ReferencePolicy(options);
        var strategy = new CheckingStrategy(policy, IpAddressResolutionStrategy.Random);
        options.ResolutionStrategy = strategy;

        var resolver = new HostResolver();
        IPAddress? selectedAddress;
        try
        {
            selectedAddress = Complete(ServerSideRequestForgeryConnectPipeline.ResolveAndSelectIpAddressAsync(uri, new DnsEndPoint(host, 443), options, resolver, CancellationToken.None));
        }
        catch (ServerSideRequestForgeryException)
        {
            selectedAddress = null;
        }

        var isAllowed = uri.Scheme is "http" or "https" or "wss" && policy.IsSafe(HostResolver.Resolve(host));
        FuzzAssert.Equal(isAllowed ? HostResolver.Resolve(host) : null, selectedAddress, $"The address selected for '{uri}'");
        FuzzAssert.Equal(isAllowed, strategy.IsCalled, $"The resolution strategy is called for '{uri}', or is not");
    }

    /// <summary>
    /// The flags select the strategy and whether a mix of safe and unsafe addresses is rejected. Each line is an address of the
    /// answer of the DNS, or adds a network to the options. The strategy only gets the safe addresses, in the order of the DNS.
    /// </summary>
    [FuzzTarget("ssrf-resolver")]
    [FuzzSeedSource(nameof(GetResolverSeeds))]
    [FuzzDictionary(nameof(AddressTokens))]
    internal static void Resolver(byte flags, string text)
    {
        var lines = text.Split('\n', MaxLines);
        var addresses = new List<IPAddress>();
        foreach (var line in lines)
        {
            if (IPAddress.TryParse(line, out var address))
            {
                addresses.Add(address);
            }
        }

        var options = CreateOptions(flags, lines);
        options.DisallowMixedSafeAndUnsafeIpAddresses = (flags & 2) is not 0;
        var policy = new ReferencePolicy(options);
        var innerStrategy = FuzzReader.Pick(Strategies, (byte)(flags >> 2));
        var strategy = new CheckingStrategy(policy, innerStrategy);
        options.ResolutionStrategy = strategy;

        var safeAddresses = addresses.Where(policy.IsSafe).ToList();
        var candidates = safeAddresses.Where(address => (address.AddressFamily, innerStrategy) switch
        {
            (AddressFamily.InterNetworkV6, _) when innerStrategy == IpAddressResolutionStrategy.Ipv4Only => false,
            (AddressFamily.InterNetworkV6, _) when innerStrategy == IpAddressResolutionStrategy.PreferIpv4 => safeAddresses.TrueForAll(other => other.AddressFamily is AddressFamily.InterNetworkV6),
            (AddressFamily.InterNetwork, _) when innerStrategy == IpAddressResolutionStrategy.Ipv6Only => false,
            _ => true,
        }).ToList();
        var isRejected = candidates.Count is 0 || (options.DisallowMixedSafeAndUnsafeIpAddresses && safeAddresses.Count != addresses.Count);

        try
        {
            var selectedAddress = Complete(ServerSideRequestForgeryConnectPipeline.ResolveAndSelectIpAddressAsync(new Uri("https://example.com/"), new DnsEndPoint("example.com", 443), options, new ListResolver(addresses), CancellationToken.None));
            FuzzAssert.False(isRejected, $"{selectedAddress} is selected, but the answer of the DNS must be rejected");
            FuzzAssert.True(candidates.Contains(selectedAddress), $"{selectedAddress} is not an address the strategy can select");
            FuzzAssert.True(strategy.Addresses.SequenceEqual(safeAddresses), "The strategy does not get the safe addresses");
        }
        catch (SocketException)
        {
            FuzzAssert.Equal(0, addresses.Count, "The host is reported as not found, but it has addresses");
        }
        catch (ServerSideRequestForgeryException)
        {
            FuzzAssert.True(isRejected, "The answer of the DNS is rejected, but it has a safe address to select");
        }
    }

    /// <summary>
    /// The scheme, the host and the port of the URL get a secret in every other part. Rejecting the request, because of its
    /// scheme or of its address, writes the origin of the URL to the logs, and not the secret.
    /// </summary>
    [FuzzTarget("ssrf-origin")]
    [FuzzSeedSource(nameof(GetUrlSeeds))]
    [FuzzDictionary(nameof(UrlTokens))]
    internal static void Origin(string url)
    {
        if (!TryCreateUri(url, out var uri, out var host) || host.Contains(Secret, StringComparison.OrdinalIgnoreCase))
            return;

        var separatorIndex = uri.AbsoluteUri.IndexOf("://", StringComparison.Ordinal);
        if (separatorIndex < 0 || !TryCreateUri(uri.Scheme + "://" + uri.GetComponents(UriComponents.HostAndPort, UriFormat.UriEscaped) + "/", out var origin, out _))
            return;

        var secretUrl = $"{uri.Scheme}://{Secret}:{Secret}@{uri.GetComponents(UriComponents.HostAndPort, UriFormat.UriEscaped)}/{Secret}?{Secret}={Secret}#{Secret}";
        if (!TryCreateUri(secretUrl, out var secretUri, out var secretHost) || secretHost != host || secretUri.Scheme.Contains(Secret, StringComparison.OrdinalIgnoreCase))
            return;

        var expected = ServerSideRequestForgeryConnectPipeline.FormatRequestOrigin(origin);
        FuzzAssert.Equal(expected, ServerSideRequestForgeryConnectPipeline.FormatRequestOrigin(secretUri), "The origin depends on another part of the URL");
        FuzzAssert.False(expected.Contains(Secret, StringComparison.OrdinalIgnoreCase), "The origin contains the secret");

        var logger = new ListLogger();
        var options = new ServerSideRequestForgeryOptions { Logger = logger };
        try
        {
            var selectedAddress = Complete(ServerSideRequestForgeryConnectPipeline.ResolveAndSelectIpAddressAsync(secretUri, new DnsEndPoint(secretHost, 443), options, new ListResolver([IPAddress.Loopback]), CancellationToken.None));
            FuzzAssert.Fail($"{selectedAddress} is selected");
        }
        catch (ServerSideRequestForgeryException ex)
        {
            FuzzAssert.False(ex.ToString().Contains(Secret, StringComparison.OrdinalIgnoreCase), "The exception contains the secret");
        }

        FuzzAssert.True(logger.Messages.Count > 0, "The rejection is not logged");
        foreach (var message in logger.Messages)
        {
            FuzzAssert.False(message.Contains(Secret, StringComparison.OrdinalIgnoreCase), $"The log contains the secret: {message}");
        }
    }

    private static ServerSideRequestForgeryOptions CreateOptions(byte flags, ReadOnlySpan<string> lines)
    {
        var options = new ServerSideRequestForgeryOptions();
        if ((flags & 1) is not 0)
        {
            options.UnsafeIpNetworks.Clear();
            options.Nat64Networks.Clear();
        }

        foreach (var line in lines)
        {
            if (line.Split(' ') is not [var kind, var value] || !TryParseNetwork(value, out var network))
                continue;

            if (kind is "safe")
            {
                options.SafeIpNetworks.Add(network);
            }
            else if (kind is "unsafe")
            {
                options.UnsafeIpNetworks.Add(network);
            }
            else if (kind is "nat64")
            {
                try
                {
                    options.Nat64Networks.Add(network);
                }
                catch (ArgumentException)
                {
                    FuzzAssert.False(network.BaseAddress.AddressFamily is AddressFamily.InterNetworkV6 && network.PrefixLength is 32 or 40 or 48 or 56 or 64 or 96, $"The NAT64 network {network} is rejected");
                }
            }
        }

        return options;
    }

    /// <summary>Parses "address/length", and clears the bits after the prefix, which <see cref="IPNetwork"/> rejects.</summary>
    private static bool TryParseNetwork(string value, out IPNetwork network)
    {
        network = default;
        if (value.Split('/') is not [var addressText, var lengthText] || !IPAddress.TryParse(addressText, out var address) || !byte.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length))
            return false;

        var bytes = address.GetAddressBytes();
        if (length > bytes.Length * 8)
            return false;

        for (var bit = (int)length; bit < bytes.Length * 8; bit++)
        {
            bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        }

        network = new IPNetwork(new IPAddress(bytes), length);
        return true;
    }

    /// <summary>Creates a URL that a handler can open a connection for: it has a host that IDNA can convert.</summary>
    private static bool TryCreateUri(string value, [NotNullWhen(true)] out Uri? uri, [NotNullWhen(true)] out string? host)
    {
        host = null;
        try
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out uri))
            {
                host = uri.IdnHost;
            }
        }
        catch (Exception ex) when (ex is UriFormatException or IndexOutOfRangeException)
        {
            // System.Uri of .NET 10 throws an IndexOutOfRangeException for some inputs, such as "//\u202E"
            uri = null;
        }

        return uri is not null && host is { Length: > 0 };
    }

    private static T Complete<T>(ValueTask<T> task)
    {
        FuzzAssert.True(task.IsCompleted, "The operation waits for something");
        return task.GetAwaiter().GetResult();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAddressSeeds()
    {
        string[] addresses =
        [
            "10.1.2.3", "100:0:0:1::1", "100::1", "168.63.129.15", "168.63.129.16", "192.0.0.170", "192.0.2.1", "192.88.99.1", "198.51.100.1", "203.0.113.1", "8.8.8.8",
            "1fff::1", "2000::1", "2001::1", "2001:2::1", "2001:200::1", "2001:4860:4860::8888", "2001:db8::1", "2002:7f00:0001::", "2002:a9fe:a9fe::", "3fff::1", "3fff:1000::1", "4000::1", "5f00::1",
            "64:ff9b::7f00:1", "64:ff9b::808:808", "64:ff9b::a83f:8110", "64:ff9b::a9fe:a9fe", "64:ff9b:1::7f00:1", "64:ff9b:2::1",
            "::", "::1", "::127.0.0.1", "::ffff:0:7f00:1", "::ffff:10.1.2.3", "::ffff:8.8.8.8", "::ffff:169.254.169.254", "fd00:1::5", "fe80::1%1", "fec0::1", "ff02::1", "0.0.0.0", "255.255.255.255",
        ];
        for (var i = 0; i < addresses.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"address-{i}"), [0], addresses[i]);
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"address-{i}-networks"), [(byte)(i % 2)], addresses[i] + "\nsafe 10.0.0.0/8\nunsafe ::ffff:8.8.8.0/120\nnat64 64:ff9b:1::/48\nunsafe 64:ff9b::808:0/112");
        }

        string[] nat64 =
        [
            "2001:db8:c000:221::\nnat64 2001:db8::/32", "2001:db8:1c0:2:21::\nnat64 2001:db8:100::/40", "2001:db8:122:c000:2:2100::\nnat64 2001:db8:122::/48",
            "2001:db8:122:3c0:0:221::\nnat64 2001:db8:122:300::/56", "2001:db8:122:344:c0:2:2100::\nnat64 2001:db8:122:344::/64", "2001:db8:122:344::192.0.2.33\nnat64 2001:db8:122:344::/96",
            "2001:db8:122:344::192.0.2.33\nnat64 2001:db8:122:344::/96\nnat64 2001:db8::/32\nsafe 192.0.2.33/32",
        ];
        for (var i = 0; i < nat64.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"nat64-{i}"), [0], nat64[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetUrlSeeds()
    {
        string[] urls =
        [
            "https://example.com/", "https://user:password@example.com:8443/path?token=1#fragment", "http://example.com", "ftp://example.com/", "file:///etc/passwd", "wss://example.com./",
            "https://127.0.0.1/", "https://127.1/", "https://2130706433/", "https://017700000001/", "https://0x7f000001/", "https://0x7f.0.0.1/", "https://0177.0.0.1/", "https://127.0.0.1./", "https://127.0.0.1../", "https://0/",
            "https://[::1]/", "https://[::ffff:127.0.0.1]/", "https://[::ffff:7f00:1]:8080/", "https://[64:ff9b::7f00:1]/", "https://[64:ff9b::808:808]/", "https://[fe80::1%251]/", "https://[2001:4860:4860::8888]/",
            "https://１２７.0.0.1/", "https://①②⑦.0.0.1/", "https://127。0。0。1/", "https://b\u00FCcher.example/", "https://8.8.8.8/", "https://010.8.8.8/", "https://169.254.169.254/latest/meta-data/", "https://168.63.129.16/",
        ];
        for (var i = 0; i < urls.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"url-{i}"), urls[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetResolverSeeds()
    {
        string[] answers =
        [
            "", "8.8.8.10", "127.0.0.1", "127.0.0.1\n8.8.8.10", "8.8.8.10\n2001:4860:4860::8844", "2001:4860:4860::8844\n::1", "::ffff:127.0.0.1\n::ffff:8.8.8.8",
            "64:ff9b::808:808\n64:ff9b::7f00:1", "10.0.0.1\nsafe 10.0.0.0/8", "8.8.8.8\n8.8.4.4\nunsafe 8.8.4.0/24",
        ];
        for (var i = 0; i < answers.Length; i++)
        {
            for (byte strategy = 0; strategy < Strategies.Length; strategy++)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"answer-{i}-{strategy}"), [(byte)((strategy << 2) | 2)], answers[i]);
            }

            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"answer-{i}-mixed"), [0], answers[i]);
        }
    }

    /// <summary>Checks that the addresses the inner strategy selects from are all safe.</summary>
    private sealed class CheckingStrategy(ReferencePolicy policy, IpAddressResolutionStrategy innerStrategy) : IpAddressResolutionStrategy
    {
        public bool IsCalled { get; private set; }

        public IReadOnlyList<IPAddress> Addresses { get; private set; } = [];

        protected internal override ValueTask<IPAddress> ResolveAsync(IReadOnlyList<IPAddress> addresses, ServerSideRequestForgeryOptions options, CancellationToken cancellationToken)
        {
            IsCalled = true;
            Addresses = [.. addresses];
            foreach (var address in addresses)
            {
                FuzzAssert.True(policy.IsSafe(address), $"The resolution strategy gets {address}, which is not safe");
            }

            return innerStrategy.ResolveAsync(addresses, options, cancellationToken);
        }
    }

    private sealed class ListResolver(IReadOnlyList<IPAddress> addresses) : IDnsIpAddressResolver
    {
        public ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) => ValueTask.FromResult(addresses);
    }

    /// <summary>
    /// Resolves the notations of an address that the resolvers of the operating systems accept (inet_aton: one to four
    /// decimal, octal or hexadecimal parts), and gives a public address to any other host.
    /// </summary>
    private sealed class HostResolver : IDnsIpAddressResolver
    {
        public ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<IPAddress>>([Resolve(host)]);

        public static IPAddress Resolve(string host)
        {
            host = host.TrimEnd('.').Trim('[', ']');
            if (IPAddress.TryParse(host, out var address))
                return address;

            return ParseInetAton(host) ?? PublicAddress;
        }

        private static IPAddress? ParseInetAton(string host)
        {
            var parts = host.Split('.');
            if (parts.Length > 4)
                return null;

            uint result = 0;
            for (var i = 0; i < parts.Length; i++)
            {
                if (ParseNumber(parts[i]) is not { } value)
                    return null;

                // The last part fills all the remaining bytes
                var remainingBits = 8 * (4 - i);
                if (i < parts.Length - 1 ? value > 0xFF : value >= 1UL << remainingBits)
                    return null;

                result |= (uint)(i < parts.Length - 1 ? value << (remainingBits - 8) : value);
            }

            return new IPAddress([(byte)(result >> 24), (byte)(result >> 16), (byte)(result >> 8), (byte)result]);
        }

        private static ulong? ParseNumber(string text)
        {
            var (digits, numberBase) = text switch
            {
                ['0', 'x' or 'X', .. var hexadecimal] => (hexadecimal, 16),
                ['0', _, ..] => (text[1..], 8),
                _ => (text, 10),
            };
            if (digits.Length is 0)
                return null;

            ulong result = 0;
            foreach (var c in digits)
            {
                if (!char.IsAsciiHexDigit(c) || Convert.ToInt32(c.ToString(), 16) is var digit && digit >= numberBase)
                    return null;

                result = (result * (ulong)numberBase) + (ulong)digit;
                if (result > uint.MaxValue)
                    return null;
            }

            return result;
        }
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception) + exception);
    }
}
