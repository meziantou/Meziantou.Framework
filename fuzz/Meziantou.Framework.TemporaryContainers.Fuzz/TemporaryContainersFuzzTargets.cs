using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers.Fuzz;

/// <summary>
/// The <c>tcp://</c> addresses of <c>DOCKER_HOST</c> and of the docker contexts. An address of <c>DOCKER_HOST</c> is
/// trimmed and completed the way the docker CLI does: the default port of the scheme only comes from the address itself,
/// the completed address reads back the same, and an address with an explicit port reads the same as the host of a context,
/// which is not completed.
/// </summary>
public static partial class TemporaryContainersFuzzTargets
{
    private const string TcpScheme = "tcp://";

    private static readonly DockerApiTransport.TlsSettings Tls = new(FullPath.FromPath("/certs"));

    private static readonly string[] Tokens =
    [
        TcpScheme, "TCP://", ":", "[", "]", "@", "/", "\\", "?", "#", "%", "%25", ".", " ", "\t", "\n", "\r", "\u00A0",
        "localhost", "127.0.0.1", "::1", "2001:db8::1", "fe80::1", "docker.example.com", "user:password@",
        "0", "80", "443", "2375", "2376", "65535", "65536",
    ];

    /// <summary>
    /// The input is an option byte (bit 0: TLS), then the value of <c>DOCKER_HOST</c>, read as <c>DOCKER_HOST</c> and as the host of a
    /// context. The target only checks the <c>tcp://</c> addresses, with the white spaces around them.
    /// </summary>
    [FuzzTarget("temporary-containers-docker-host-tcp")]
    [FuzzSeedSource(nameof(GetDockerHostTcpSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void DockerHostTcp(byte tlsByte, string dockerHost)
    {
        var tls = (tlsByte & 1) is 0 ? null : Tls;
        if (!IsTcpAddress(dockerHost))
            return;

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
        FuzzAssert.True(!uri.IsDefaultPort || WritesPort(dockerHost, uri.Port), $"{FuzzText.Escape(dockerHost)} connects to the default port of the scheme: {uri}");

        // The completed address is complete: it reads back the same. Uri maps a host that is not ASCII (IDNA), which can give a host that it does not
        // read as written: the Greek question mark is ';'
        var hostAndPort = uri.GetComponents(UriComponents.HostAndPort, UriFormat.UriEscaped);
        if (!DockerApiTransport.TryParseDockerHost(TcpScheme + hostAndPort, tls, out var completed))
        {
            FuzzAssert.False(Ascii.IsValid(dockerHost), $"The completion {hostAndPort} of {FuzzText.Escape(dockerHost)} is not supported");
            return;
        }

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

    /// <summary>Gets whether the value is a <c>tcp://</c> address once its white spaces are trimmed, as the docker CLI trims <c>DOCKER_HOST</c>.</summary>
    private static bool IsTcpAddress(string value) => value.AsSpan().Trim().StartsWith(TcpScheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the <c>tcp://</c> addresses of the unit tests, decoded from their string literals, with the white spaces around them.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetDockerHostTcpSeeds()
    {
        var source = FuzzResources.ReadText(typeof(TemporaryContainersFuzzTargets).Assembly, "DockerRuntimeAdapterTests.cs");
        var index = 0;
        foreach (Match match in StringLiteralRegex().Matches(source))
        {
            if (TryUnescape(match.Groups["value"].Value) is not { } dockerHost || !IsTcpAddress(dockerHost))
                continue;

            index++;
            var name = "unit-test-" + index.ToString(CultureInfo.InvariantCulture);
            yield return FuzzSeed.FromText(name, [0], dockerHost);
            yield return FuzzSeed.FromText(name + "-tls", [1], dockerHost);
        }
    }

    private static string? TryUnescape(string literal)
    {
        var builder = new StringBuilder(literal.Length);
        for (var i = 0; i < literal.Length; i++)
        {
            if (literal[i] is not '\\')
            {
                builder.Append(literal[i]);
                continue;
            }

            i++;
            switch (literal[i])
            {
                case '\\' or '"' or '\'':
                    builder.Append(literal[i]);
                    break;
                case '0':
                    builder.Append('\0');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 'u' when i + 4 < literal.Length && int.TryParse(literal.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code):
                    builder.Append((char)code);
                    i += 4;
                    break;
                default:
                    return null;
            }
        }

        return builder.ToString();
    }

    // A regular (not verbatim, not interpolated, not raw) string literal on one line
    [GeneratedRegex("""(?<![@$"\\])"(?<value>(?:[^"\\\r\n]|\\.)*)"(?!")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringLiteralRegex();
}
