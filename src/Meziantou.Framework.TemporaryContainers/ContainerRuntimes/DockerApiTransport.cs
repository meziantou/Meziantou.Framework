using System.Buffers;
using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Meziantou.Framework;

namespace Meziantou.Framework.TemporaryContainers.Internals;

internal static class DockerApiTransport
{
    /// <summary>The port of a <c>tcp://</c> address of <c>DOCKER_HOST</c> that has none, with or without TLS, as in the docker CLI.</summary>
    private const int DefaultTcpPort = 2375;

    /// <summary>The host of a <c>tcp://</c> address of <c>DOCKER_HOST</c> that has none, as in the docker CLI.</summary>
    private const string DefaultTcpHost = "localhost";

    private static readonly SearchValues<char> TcpAuthorityTerminators = SearchValues.Create("/\\?#");

    private static readonly SearchValues<char> UriSlashes = SearchValues.Create("/\\");

    /// <summary>The characters of the user information of an address that Go's <c>url.Parse</c> accepts, except <c>@</c>.</summary>
    private static readonly SearchValues<char> UserInfoCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._:~!$&'()*+,;=%");

    /// <summary>The bidirectional control characters, which <see cref="Uri"/> removes from the address.</summary>
    private static readonly SearchValues<char> BidiControlCharacters = SearchValues.Create("\u200E\u200F\u202A\u202B\u202C\u202D\u202E");

    /// <summary>A daemon to connect to. The certificates of <see cref="Tls"/> are loaded by <see cref="TlsCredentials.Load"/>, and belong to the connection.</summary>
    internal sealed class Endpoint
    {
        private Endpoint(Uri baseAddress, Uri address, string source)
        {
            BaseAddress = baseAddress;
            Address = address;
            Source = source;
        }

        /// <summary>The base address of the HTTP requests. It is <c>http://localhost</c> for a socket or a named pipe.</summary>
        public Uri BaseAddress { get; }

        /// <summary>The address of the daemon, as <c>DOCKER_HOST</c> would write it: <c>unix:///var/run/docker.sock</c>, <c>npipe://./pipe/docker_engine</c>, <c>http://host:2375/</c> or <c>https://host:2376/</c>.</summary>
        public Uri Address { get; }

        /// <summary>The name or the address of the machine running the daemon when it is reached over TCP, which is where the published ports of the containers listen; <see langword="null"/> for a socket or a named pipe, whose daemon runs on this machine (or in a virtual machine that forwards the ports to it).</summary>
        public string? TcpHost => UnixSocketPath is null && NamedPipeName is null ? BaseAddress.Host : null;

        /// <summary>Where the endpoint comes from: <c>DOCKER_HOST</c>, a docker context, or the name of a well-known socket.</summary>
        public string Source { get; }

        public FullPath? UnixSocketPath { get; private set; }
        public string? NamedPipeServer { get; private set; }
        public string? NamedPipeName { get; private set; }
        public TlsSettings? Tls { get; private set; }
        public string DisplayName { get; private set; } = "";

        /// <summary>The address of the daemon as the docker CLI writes it, such as <c>tcp://host:2376</c>. It is the name of the settings of the daemon in <c>config.json</c>.</summary>
        public string DockerHost { get; private set; } = "";

        public static Endpoint ForHttp(Uri baseAddress, TlsSettings? tls = null, string source = "DOCKER_HOST", string? dockerHost = null)
        {
            return new Endpoint(baseAddress, baseAddress, source)
            {
                Tls = tls,
                DisplayName = baseAddress.ToString(),
                DockerHost = dockerHost ?? baseAddress.ToString(),
            };
        }

        public static Endpoint ForUnixSocket(FullPath socketPath, string source = "DOCKER_HOST", string? dockerHost = null)
        {
            var displayName = "unix://" + socketPath.Value;
            return new Endpoint(new Uri("http://localhost"), new Uri("unix:///" + socketPath.Value.Replace('\\', '/').TrimStart('/')), source)
            {
                UnixSocketPath = socketPath,
                DisplayName = displayName,
                DockerHost = dockerHost ?? displayName,
            };
        }

        public static Endpoint ForNamedPipe(string server, string name, string source = "DOCKER_HOST", string? dockerHost = null)
        {
            return new Endpoint(new Uri("http://localhost"), new Uri("npipe://" + server + "/pipe/" + name.Replace('\\', '/')), source)
            {
                NamedPipeServer = server,
                NamedPipeName = name,
                DisplayName = @"npipe://\\" + server + @"\pipe\" + name,
                DockerHost = dockerHost ?? "npipe:////" + server + "/pipe/" + name.Replace('\\', '/'),
            };
        }

        public override string ToString() => DisplayName + " (" + Source + ")";
    }

    /// <summary>The TLS configuration of a daemon reached over TCP.</summary>
    /// <param name="CertificateDirectory">The directory holding <c>ca.pem</c>, <c>cert.pem</c> and <c>key.pem</c>.</param>
    /// <param name="VerifyServerCertificate">Whether the daemon certificate is verified. The docker CLI does not verify it with <c>DOCKER_TLS</c> alone, nor for a context created with <c>skip-tls-verify</c>.</param>
    internal sealed record TlsSettings(FullPath CertificateDirectory, bool VerifyServerCertificate = true);

    /// <summary>The client certificate and the certificate authorities of a <see cref="TlsSettings"/>, loaded once and shared by every connection to the daemon.</summary>
    internal sealed class TlsCredentials : IDisposable
    {
        /// <summary>The purpose of the certificate of a server, in the extended key usage of a certificate.</summary>
        private const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

        private readonly SslStreamCertificateContext? _clientCertificateContext;

        private TlsCredentials(bool verifyServerCertificate, X509Certificate2? clientCertificate, X509Certificate2Collection intermediates, X509Certificate2Collection authorities)
        {
            VerifyServerCertificate = verifyServerCertificate;
            ClientCertificate = clientCertificate;
            Intermediates = intermediates;
            Authorities = authorities;

            // The context is what makes the client send the intermediate certificates along with its own.
            if (clientCertificate is not null)
                _clientCertificateContext = SslStreamCertificateContext.Create(clientCertificate, intermediates, offline: true);
        }

        public bool VerifyServerCertificate { get; }

        public X509Certificate2? ClientCertificate { get; }

        /// <summary>The certificates that follow the one of the client in <c>cert.pem</c>, which a daemon that only knows the root authority needs.</summary>
        public X509Certificate2Collection Intermediates { get; }

        /// <summary>Every certificate of <c>ca.pem</c>: a bundle can hold an intermediate authority along with the root.</summary>
        public X509Certificate2Collection Authorities { get; }

        public static TlsCredentials Load(TlsSettings settings)
        {
            X509Certificate2? clientCertificate = null;
            var intermediates = new X509Certificate2Collection();
            var authorities = new X509Certificate2Collection();
            try
            {
                var certificatePath = settings.CertificateDirectory / "cert.pem";
                var keyPath = settings.CertificateDirectory / "key.pem";
                if (File.Exists(certificatePath) && File.Exists(keyPath))
                {
                    using var pemCertificate = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);

                    // SChannel cannot use the ephemeral key of a certificate loaded from PEM files, so it goes through PKCS#12.
                    clientCertificate = X509CertificateLoader.LoadPkcs12(pemCertificate.Export(X509ContentType.Pkcs12), password: null);

                    intermediates.ImportFromPemFile(certificatePath);
                    if (intermediates.Count > 0)
                    {
                        intermediates[0].Dispose();
                        intermediates.RemoveAt(0);
                    }
                }

                // The daemon certificate is signed by the certificate authority of the directory, which the machine does
                // not trust on its own. The authorities only matter when the certificate is verified.
                var authorityPath = settings.CertificateDirectory / "ca.pem";
                if (settings.VerifyServerCertificate && File.Exists(authorityPath))
                    authorities.ImportFromPemFile(authorityPath);

                var credentials = new TlsCredentials(settings.VerifyServerCertificate, clientCertificate, intermediates, authorities);
                clientCertificate = null;
                intermediates = null;
                authorities = null;
                return credentials;
            }
            finally
            {
                clientCertificate?.Dispose();
                DisposeAll(intermediates);
                DisposeAll(authorities);
            }
        }

        public SslClientAuthenticationOptions CreateSslOptions(Uri address)
        {
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = address.Host,
                ClientCertificateContext = _clientCertificateContext,
            };

            if (!VerifyServerCertificate || Authorities.Count > 0)
                options.RemoteCertificateValidationCallback = (_, certificate, chain, errors) => IsTrusted(address, certificate, chain, errors);

            return options;
        }

        internal bool IsTrusted(Uri address, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
        {
            if (!VerifyServerCertificate || errors is SslPolicyErrors.None)
                return true;

            // Only the chain is evaluated again: the other errors, such as a name that does not match the host, are final.
            if (certificate is null || Authorities.Count == 0 || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
                return false;

            // Not every system reports a name that does not match the host along with the errors of the chain: Windows can
            // report the errors of the chain alone. So the name is checked here, in the same way on every system.
            using var serverCertificate = new X509Certificate2(certificate);
            if (!MatchesHost(serverCertificate, address))
                return false;

            using var customChain = new X509Chain();
            customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            customChain.ChainPolicy.CustomTrustStore.AddRange(Authorities);
            customChain.ChainPolicy.ExtraStore.AddRange(Authorities);
            if (chain is not null)
                customChain.ChainPolicy.ExtraStore.AddRange(chain.ChainPolicy.ExtraStore);

            customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

            // The authority also signs the certificates of the clients, which must not be able to act as the daemon.
            customChain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuthenticationOid));
            return customChain.Build(serverCertificate);
        }

        [SuppressMessage("Globalization", "MFGS0001:The code depends on ICU", Justification = "Without ICU, SslStream converts the name in the same way, and a name that is not mapped does not match the certificate")]
        private static bool MatchesHost(X509Certificate2 certificate, Uri address)
        {
            // A certificate has the ASCII form of an internationalized name. IdnHost also has the zone of an IPv6 address,
            // which a certificate never has, and Host does not.
            var host = address.HostNameType is UriHostNameType.IPv6 ? address.Host : address.IdnHost;
            try
            {
                return certificate.MatchesHostname(host);
            }
            catch (ArgumentException)
            {
                // Uri accepts names that are not valid DNS names, such as '-docker'
                return false;
            }
        }

        public void Dispose()
        {
            ClientCertificate?.Dispose();
            DisposeAll(Intermediates);
            DisposeAll(Authorities);
        }

        private static void DisposeAll(X509Certificate2Collection? certificates)
        {
            if (certificates is null)
                return;

            foreach (var certificate in certificates)
                certificate.Dispose();
        }
    }

    public static HttpClient CreateClient(Endpoint endpoint, TlsCredentials? tls)
    {
        SocketsHttpHandler? handler = null;
        try
        {
            handler = new SocketsHttpHandler
            {
                UseProxy = UsesProxy(endpoint),
            };

            if (endpoint.UnixSocketPath is { } unixSocketPath)
            {
                handler.ConnectCallback = async (context, cancellationToken) => await ConnectUnixSocketAsync(unixSocketPath, cancellationToken).ConfigureAwait(false);
            }
            else if (endpoint.NamedPipeName is { } namedPipeName)
            {
                var server = endpoint.NamedPipeServer ?? ".";
                handler.ConnectCallback = async (context, cancellationToken) =>
                {
                    var stream = new NamedPipeClientStream(server, namedPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await stream.ConnectAsync(cancellationToken).ConfigureAwait(false);
                    return stream;
                };
            }
            else if (tls is not null)
            {
                handler.SslOptions = tls.CreateSslOptions(endpoint.BaseAddress);
            }

            var client = new HttpClient(handler, disposeHandler: true)
            {
                BaseAddress = endpoint.BaseAddress,
                Timeout = Timeout.InfiniteTimeSpan,
            };

            handler = null;
            return client;
        }
        finally
        {
            handler?.Dispose();
        }
    }

    /// <summary>Determines whether a daemon is reached through the proxy of the environment. A daemon of this machine never is, like in the docker CLI.</summary>
    /// <remarks>With a proxy, the callback that opens a socket would even connect to the daemon and speak to it as to the proxy.</remarks>
    internal static bool UsesProxy(Endpoint endpoint) => endpoint.TcpHost is not null && HostAddress.GetRemoteHost(endpoint) is not null;

    private static async Task<NetworkStream> ConnectUnixSocketAsync(FullPath path, CancellationToken cancellationToken)
    {
        Socket? socket = null;
        try
        {
            socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken).ConfigureAwait(false);
            var stream = new NetworkStream(socket, ownsSocket: true);
            socket = null;
            return stream;
        }
        finally
        {
            socket?.Dispose();
        }
    }

    /// <summary>Sends a request whose connection the daemon takes over, and returns that connection once the response headers are read. The standard input of an exec needs it: the process only sees the end of its input when the client closes its side of the connection, which an <see cref="HttpClient"/> cannot do.</summary>
    /// <returns>The connection, or the status and the body the daemon refused the request with.</returns>
    /// <exception cref="NotSupportedException">The daemon is reached over a named pipe, which cannot be half-closed.</exception>
    public static async Task<(UpgradedConnection? Connection, HttpStatusCode StatusCode, string ErrorBody)> SendUpgradeRequestAsync(Endpoint endpoint, TlsCredentials? tls, string pathAndQuery, string jsonBody, CancellationToken cancellationToken)
    {
        if (endpoint.NamedPipeName is not null)
            throw new NotSupportedException("The Docker API runtime cannot send a standard input to a command over a named pipe. Use the 'docker' CLI runtime instead.");

        var connection = await ConnectRawAsync(endpoint, tls, cancellationToken).ConfigureAwait(false);
        try
        {
            var body = Encoding.UTF8.GetBytes(jsonBody);
            var host = endpoint.UnixSocketPath is null ? endpoint.BaseAddress.Authority : "docker";
            var header = string.Create(CultureInfo.InvariantCulture, $"POST {pathAndQuery} HTTP/1.1\r\nHost: {host}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: Upgrade\r\nUpgrade: tcp\r\n\r\n");
            await connection.Stream.WriteAsync(Encoding.ASCII.GetBytes(header), cancellationToken).ConfigureAwait(false);
            await connection.Stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            await connection.Stream.FlushAsync(cancellationToken).ConfigureAwait(false);

            var (statusCode, headers) = await ReadResponseHeadersAsync(connection.Stream, cancellationToken).ConfigureAwait(false);

            // The daemon answers '101 Switching Protocols' to a client that asks for the upgrade, and '200' with a raw
            // stream to one that does not; both hand the connection over.
            if (statusCode is 101 or 200)
                return (connection, (HttpStatusCode)statusCode, "");

            var errorBody = await ReadBodyAsync(connection.Stream, headers, cancellationToken).ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            return (null, (HttpStatusCode)statusCode, errorBody);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<UpgradedConnection> ConnectRawAsync(Endpoint endpoint, TlsCredentials? tls, CancellationToken cancellationToken)
    {
        Socket? socket = null;
        try
        {
            if (endpoint.UnixSocketPath is { } unixSocketPath)
            {
                socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(unixSocketPath), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(endpoint.BaseAddress.DnsSafeHost, endpoint.BaseAddress.Port, cancellationToken).ConfigureAwait(false);
            }

            var networkStream = new NetworkStream(socket, ownsSocket: true);

            // Without credentials, the certificate of an https:// address is verified with the authorities of the machine,
            // like the other requests do.
            var isHttps = endpoint.UnixSocketPath is null && string.Equals(endpoint.BaseAddress.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            var sslOptions = tls?.CreateSslOptions(endpoint.BaseAddress) ?? (isHttps ? new SslClientAuthenticationOptions { TargetHost = endpoint.BaseAddress.Host } : null);
            if (sslOptions is null)
            {
                var plain = new UpgradedConnection(socket, networkStream, sslStream: null);
                socket = null;
                return plain;
            }

            var sslStream = new SslStream(networkStream, leaveInnerStreamOpen: false);
            try
            {
                await sslStream.AuthenticateAsClientAsync(sslOptions, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await sslStream.DisposeAsync().ConfigureAwait(false);
                socket = null;
                throw;
            }

            var secure = new UpgradedConnection(socket, sslStream, sslStream);
            socket = null;
            return secure;
        }
        finally
        {
            socket?.Dispose();
        }
    }

    /// <summary>Reads the status line and the headers, one byte at a time: everything after them belongs to the process, and must not end up in a read buffer.</summary>
    private static async Task<(int StatusCode, Dictionary<string, string> Headers)> ReadResponseHeadersAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new List<byte>(512);
        var single = new byte[1];
        while (buffer.Count < 4 || buffer[^4] != '\r' || buffer[^3] != '\n' || buffer[^2] != '\r' || buffer[^1] != '\n')
        {
            if (await stream.ReadAsync(single, cancellationToken).ConfigureAwait(false) == 0)
                throw new IOException("The Docker daemon closed the connection before it answered.");

            buffer.Add(single[0]);
            if (buffer.Count > 64 * 1024)
                throw new IOException("The Docker daemon answered with headers that are too large.");
        }

        var lines = Encoding.ASCII.GetString([.. buffer]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var statusParts = lines[0].Split(' ', 3);
        if (statusParts.Length < 2 || !int.TryParse(statusParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var statusCode))
            throw new IOException("The Docker daemon answered with an invalid status line: " + lines[0]);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.AsSpan(1))
        {
            var separator = line.IndexOf(':', StringComparison.Ordinal);
            if (separator > 0)
                headers[line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }

        return (statusCode, headers);
    }

    private static async Task<string> ReadBodyAsync(Stream stream, Dictionary<string, string> headers, CancellationToken cancellationToken)
    {
        if (!headers.TryGetValue("Content-Length", out var lengthText) || !int.TryParse(lengthText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var length) || length <= 0)
            return "";

        var body = new byte[Math.Min(length, 64 * 1024)];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(body);
    }

    /// <summary>Reads the address of a daemon, as <c>DOCKER_HOST</c> or a docker context writes it.</summary>
    /// <param name="dockerHost">The address: <c>unix://</c>, <c>npipe://</c>, <c>tcp://</c>, <c>http://</c> or <c>https://</c>.</param>
    /// <param name="tls">The TLS configuration of a <c>tcp://</c> address, or <see langword="null"/> for plain HTTP.</param>
    /// <param name="endpoint">The endpoint, when the address is supported.</param>
    /// <param name="source">Where the address comes from, for the messages.</param>
    /// <param name="isContextHost">
    /// Whether the address is the host of a docker context. The docker CLI completes <c>DOCKER_HOST</c> (<c>opts.ParseHost</c>): it trims the white spaces,
    /// and in a <c>tcp://</c> address, a missing host is <c>localhost</c> and a missing port is <see cref="DefaultTcpPort"/>, with or without TLS. It keeps the host
    /// of a context as written, and its HTTP client then connects to the default port of the scheme: 80, or 443 with TLS.
    /// </param>
    internal static bool TryParseDockerHost(string dockerHost, TlsSettings? tls, [NotNullWhen(true)] out Endpoint? endpoint, string source = "DOCKER_HOST", bool isContextHost = false)
    {
        if (!isContextHost)
            dockerHost = dockerHost.Trim();

        if (dockerHost.StartsWith("unix://", StringComparison.OrdinalIgnoreCase))
        {
            var path = dockerHost["unix://".Length..];
            if (!string.IsNullOrWhiteSpace(path))
            {
                endpoint = Endpoint.ForUnixSocket(FullPath.FromPath(Uri.UnescapeDataString(path)), source, dockerHost);
                return true;
            }
        }
        else if (dockerHost.StartsWith("npipe://", StringComparison.OrdinalIgnoreCase) &&
                 Uri.TryCreate(dockerHost, UriKind.Absolute, out var npipeUri))
        {
            var server = string.IsNullOrEmpty(npipeUri.Host) ? "." : npipeUri.Host;
            var pipePath = npipeUri.AbsolutePath.Trim('/');
            if (pipePath.StartsWith("pipe/", StringComparison.OrdinalIgnoreCase))
                pipePath = pipePath["pipe/".Length..];

            if (!string.IsNullOrEmpty(pipePath))
            {
                endpoint = Endpoint.ForNamedPipe(server, pipePath.Replace('/', '\\'), source, dockerHost);
                return true;
            }
        }
        else if (dockerHost.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase))
        {
            // A daemon reached over TCP speaks TLS when the CLI is configured for it, plain HTTP otherwise.
            var scheme = tls is null ? "http://" : "https://";
            var address = dockerHost["tcp://".Length..];
            if (!isContextHost)
                address = CompleteTcpAddress(address);

            if (TryCreateHttpUri(scheme + address, out var tcpUri))
            {
                endpoint = Endpoint.ForHttp(tcpUri, tls, source, "tcp://" + address);
                return true;
            }
        }
        else if (TryCreateHttpUri(dockerHost, out var uri) &&
                 (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            endpoint = Endpoint.ForHttp(uri, uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? tls : null, source, dockerHost);
            return true;
        }

        endpoint = null;
        return false;
    }

    /// <summary>
    /// Creates the address of a daemon reached over HTTP. An IPv6 address must be closed before the authority ends and be followed only by the port,
    /// as Go's <c>url.Parse</c> requires in the docker CLI. On .NET 10, <see cref="Uri"/> accepts more, such as a prefix length (<c>[::1/64]</c>) or text after
    /// the address (<c>[::1][::1]</c>, read as the path), and can throw when it reads such a host. <see cref="Uri"/> also removes the bidirectional control
    /// characters, which changes the host (<c>tcp://&#x202E;:80</c> would connect to <c>localhost</c>), while the docker CLI keeps them, in a host that never resolves.
    /// The user information has the characters that Go accepts (<c>validUserinfo</c>), except <c>@</c>, where Go and <see cref="Uri"/> do not end it at the same place.
    /// </summary>
    private static bool TryCreateHttpUri(string value, [NotNullWhen(true)] out Uri? uri)
    {
        if (!IsSupportedAddress(value))
        {
            uri = null;
            return false;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out uri);
    }

    private static bool IsSupportedAddress(string value)
    {
        if (value.AsSpan().ContainsAny(BidiControlCharacters))
            return false;

        var schemeEnd = value.IndexOf(':', StringComparison.Ordinal);
        var address = value.AsSpan(schemeEnd + 1);
        var addressStart = address.IndexOfAnyExcept(UriSlashes);
        address = addressStart < 0 ? [] : address[addressStart..];
        var authorityLength = address.IndexOfAny(TcpAuthorityTerminators);
        var authority = authorityLength < 0 ? address : address[..authorityLength];

        // Go ends the user information at the last '@', and Uri at the first one: they only agree when there is one
        var userInfoLength = authority.LastIndexOf('@');
        if (userInfoLength >= 0 && authority[..userInfoLength].ContainsAnyExcept(UserInfoCharacters))
            return false;

        var hostAndPort = authority[(userInfoLength + 1)..];
        if (hostAndPort.StartsWith('['))
        {
            var end = hostAndPort.IndexOf(']');
            if (end < 0 || (end + 1 < hostAndPort.Length && hostAndPort[end + 1] is not ':'))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Completes the part of a <c>tcp://</c> address of <c>DOCKER_HOST</c> that follows the scheme, as the docker CLI does (<c>opts.ParseTCPAddr</c>):
    /// a missing host is <c>localhost</c>, and a missing or empty port is <see cref="DefaultTcpPort"/>. An explicit port is kept, even the default port of the scheme.
    /// </summary>
    private static string CompleteTcpAddress(string address)
    {
        // The authority ends where Uri ends it, which reads a backslash as a slash
        var authorityLength = address.AsSpan().IndexOfAny(TcpAuthorityTerminators);
        if (authorityLength < 0)
            authorityLength = address.Length;

        var authority = address.AsSpan(0, authorityLength);
        var hostStart = authority.LastIndexOf('@') + 1;
        var hostAndPort = authority[hostStart..];

        ReadOnlySpan<char> host;
        ReadOnlySpan<char> port;
        if (hostAndPort.StartsWith('['))
        {
            // The colons of an IPv6 address do not separate the port
            var end = hostAndPort.IndexOf(']');
            if (end < 0 || (end + 1 < hostAndPort.Length && hostAndPort[end + 1] is not ':'))
                return address;

            host = hostAndPort[..(end + 1)];
            port = end + 1 < hostAndPort.Length ? hostAndPort[(end + 2)..] : [];
        }
        else
        {
            var separator = hostAndPort.LastIndexOf(':');
            host = separator < 0 ? hostAndPort : hostAndPort[..separator];
            port = separator < 0 ? [] : hostAndPort[(separator + 1)..];
        }

        if (!host.IsEmpty && !port.IsEmpty)
            return address;

        var userInfo = authority[..hostStart];
        var path = address.AsSpan(authorityLength);
        return port.IsEmpty
            ? string.Create(CultureInfo.InvariantCulture, $"{userInfo}{(host.IsEmpty ? DefaultTcpHost : host)}:{DefaultTcpPort}{path}")
            : string.Create(CultureInfo.InvariantCulture, $"{userInfo}{DefaultTcpHost}:{port}{path}");
    }

    /// <summary>A connection the daemon took over, whose write side can be closed on its own.</summary>
    internal sealed class UpgradedConnection : IAsyncDisposable
    {
        private readonly Socket _socket;
        private readonly SslStream? _sslStream;

        public UpgradedConnection(Socket socket, Stream stream, SslStream? sslStream)
        {
            _socket = socket;
            _sslStream = sslStream;
            Stream = stream;
        }

        public Stream Stream { get; }

        /// <summary>Tells the daemon that the input is over, while the output keeps coming.</summary>
        public async Task CloseWriteAsync()
        {
            if (_sslStream is not null)
                await _sslStream.ShutdownAsync().ConfigureAwait(false);

            _socket.Shutdown(SocketShutdown.Send);
        }

        public async ValueTask DisposeAsync()
        {
            if (_sslStream is not null)
                await _sslStream.DisposeAsync().ConfigureAwait(false);

            await Stream.DisposeAsync().ConfigureAwait(false);
            _socket.Dispose();
        }
    }
}
