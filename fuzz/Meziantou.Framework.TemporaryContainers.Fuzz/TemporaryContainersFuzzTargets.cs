using System.Globalization;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers.Fuzz;

/// <summary>
/// The <c>tcp://</c> addresses of <c>DOCKER_HOST</c> and of the docker contexts. An address of <c>DOCKER_HOST</c> is
/// completed the way the docker CLI does: the default port of the scheme only comes from the address itself, the completed
/// address reads back the same, and an address with an explicit port reads the same as the host of a context, which is not
/// completed.
/// </summary>
public static partial class TemporaryContainersFuzzTargets
{
    private const string TcpScheme = "tcp://";

    private static readonly DockerApiTransport.TlsSettings Tls = new(FullPath.FromPath("/certs"));

    private static readonly string[] Tokens =
    [
        TcpScheme, ":", "[", "]", "@", "/", "\\", "?", "#", "%", "%25", ".", " ", "\t",
        "localhost", "127.0.0.1", "::1", "2001:db8::1", "fe80::1", "docker.example.com", "user:password@",
        "0", "80", "443", "2375", "2376", "65535", "65536",
    ];

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("temporary-containers-docker-host-tcp", DockerHostTcp) { Seeds = GetDockerHostTcpSeeds, Dictionary = Tokens },
    ];

    /// <summary>The input is an option byte (bit 0: TLS), then the address that follows <c>tcp://</c>, read as <c>DOCKER_HOST</c> and as the host of a context.</summary>
    private static void DockerHostTcp(ReadOnlySpan<byte> data)
    {
        var tls = (FuzzInput.ReadByte(ref data) & 1) is 0 ? null : Tls;
        var address = FuzzInput.ReadText(data);
        var dockerHost = TcpScheme + address;

        if (!DockerApiTransport.TryParseDockerHost(dockerHost, tls, out var endpoint))
        {
            // Completing an address never makes it unsupported
            FuzzAssert.False(DockerApiTransport.TryParseDockerHost(dockerHost, tls, out _, isContextHost: true), $"{FuzzText.Escape(dockerHost)} is supported as the host of a context, not as DOCKER_HOST");
            return;
        }

        CheckEndpoint(dockerHost, endpoint, tls);
        var uri = endpoint.BaseAddress;

        // An address with an explicit port has nothing to complete: it reads the same as the host of a context
        if (DockerApiTransport.TryParseDockerHost(dockerHost, tls, out var contextEndpoint, isContextHost: true))
        {
            CheckEndpoint(dockerHost, contextEndpoint, tls);
            var contextAddress = contextEndpoint.BaseAddress;
            FuzzAssert.True(contextAddress.IsDefaultPort || (contextAddress.Host == uri.Host && contextAddress.Port == uri.Port), $"{FuzzText.Escape(dockerHost)} is {uri} as DOCKER_HOST and {contextAddress} as the host of a context");
        }

        // The docker CLI completes a missing port with 2375, with or without TLS: the default port of the scheme only comes from the address itself
        FuzzAssert.True(!uri.IsDefaultPort || WritesPort(address, uri.Port), $"{FuzzText.Escape(dockerHost)} connects to the default port of the scheme: {uri}");

        // The completed address is complete: it reads back the same
        var hostAndPort = uri.GetComponents(UriComponents.HostAndPort, UriFormat.UriEscaped);
        FuzzAssert.True(DockerApiTransport.TryParseDockerHost(TcpScheme + hostAndPort, tls, out var completed), $"The completion {hostAndPort} of {FuzzText.Escape(dockerHost)} is not supported");
        FuzzAssert.True(completed.BaseAddress.Host == uri.Host && completed.BaseAddress.Port == uri.Port, $"The completion {hostAndPort} of {FuzzText.Escape(dockerHost)} reads as {completed.BaseAddress}");
    }

    private static void CheckEndpoint(string dockerHost, DockerApiTransport.Endpoint endpoint, DockerApiTransport.TlsSettings? tls)
    {
        var expectedScheme = tls is null ? Uri.UriSchemeHttp : Uri.UriSchemeHttps;
        FuzzAssert.True(endpoint.BaseAddress.Scheme == expectedScheme, $"{FuzzText.Escape(dockerHost)} uses the scheme {endpoint.BaseAddress.Scheme}");
        FuzzAssert.True(ReferenceEquals(tls, endpoint.Tls), $"{FuzzText.Escape(dockerHost)} does not keep the TLS settings");
        FuzzAssert.True(endpoint.UnixSocketPath is null && endpoint.NamedPipeName is null && endpoint.TcpHost is not null, $"{FuzzText.Escape(dockerHost)} is not a TCP endpoint");
    }

    /// <summary>Gets whether the address writes the port after a colon, possibly with leading zeros.</summary>
    private static bool WritesPort(string address, int port)
    {
        var remaining = address.AsSpan();
        while (remaining.IndexOf(':') is var colon and >= 0)
        {
            remaining = remaining[(colon + 1)..];
            var length = remaining.IndexOfAnyExceptInRange('0', '9');
            var digits = (length < 0 ? remaining : remaining[..length]).TrimStart('0');
            if (length is not 0 && digits.Length <= 5 && (digits.IsEmpty ? 0 : int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture)) == port)
                return true;
        }

        return false;
    }

    private static IEnumerable<FuzzSeed> GetDockerHostTcpSeeds()
    {
        yield return FuzzSeed.FromText("empty", [0], "");

        var source = FuzzResources.ReadText(typeof(TemporaryContainersFuzzTargets).Assembly, "DockerRuntimeAdapterTests.cs");
        var index = 0;
        foreach (Match match in TcpAddressRegex().Matches(source))
        {
            index++;
            var address = match.Groups["address"].Value;
            yield return FuzzSeed.FromText("unit-test-" + index.ToString(CultureInfo.InvariantCulture), [0], address);
            yield return FuzzSeed.FromText("unit-test-" + index.ToString(CultureInfo.InvariantCulture) + "-tls", [1], address);
        }
    }

    // The tcp:// addresses the unit tests write as regular string literals
    [GeneratedRegex("""(?<![@$"\\])"tcp://(?<address>[^"\\\r\n]*)"(?!")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex TcpAddressRegex();
}
