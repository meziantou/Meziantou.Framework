using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Meziantou.Framework.WasmEngine.Wasi.Internal;

namespace Meziantou.Framework.WasmEngine.Wasi;

/// <summary>
/// The HTTP client of a WASI component (<c>wasi:http/client</c>, see <see cref="WasiOptions.HttpClient"/>): it sends
/// the requests of the component. <see cref="WasiHostHttpClient"/> sends them over the network of the machine, with the
/// rules of a <see cref="WasiHostHttpClientOptions"/>; <see cref="WasiInMemoryHttpClient"/> gives them to a handler of
/// the process.
/// </summary>
/// <remarks>
/// WASI validates the requests of the component before calling the client (the method, the scheme, the authority, the
/// path, the headers). The content of a request is the body that the component writes, read as it sends it: when the
/// client returns a response and did not start to read the content, the rest of the body is discarded, so that the
/// component does not wait for a reader. The content of the response is read by the component as the client receives it;
/// its trailers are <see cref="HttpResponseMessage.TrailingHeaders"/>. WASI disposes the response when the component
/// drops it, and when the store is disposed. An exception reports an error to the component, without its message: a
/// <see cref="HttpRequestException"/> (whose inner exception can be a <see cref="SocketException"/>), a
/// <see cref="TimeoutException"/>, or an <see cref="UnauthorizedAccessException"/> for a request that the client
/// denies.
/// </remarks>
public abstract class WasiHttpClient
{
    /// <summary>
    /// Gets the key of the trailers of a request in <see cref="HttpRequestMessage.Options"/>: a task that completes with
    /// the trailers that the component sends after the body (or null), once the content of the request is read. The
    /// clients that cannot send trailers (HTTP/1.1 of .NET) ignore them.
    /// </summary>
    public static HttpRequestOptionsKey<Task<HttpHeaders?>> RequestTrailers { get; } = new("Meziantou.Framework.WasmEngine.Wasi.RequestTrailers");

    /// <summary>The key of the timeout of the connection that the component sets (<c>connect-timeout</c>) in <see cref="HttpRequestMessage.Options"/>.</summary>
    internal static HttpRequestOptionsKey<TimeSpan> ConnectTimeoutOption { get; } = new("Meziantou.Framework.WasmEngine.Wasi.ConnectTimeout");

    /// <summary>Sends a request, and returns the response once its headers are received.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">The token that is cancelled when the component cancels the request.</param>
    /// <returns>The response.</returns>
    public abstract Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken);
}

/// <summary>Decides whether a component can send a request (see <see cref="WasiHostHttpClientOptions.RequestCheck"/>).</summary>
/// <param name="request">The request: its method, its URI and its headers.</param>
/// <returns>Whether the component can send the request: otherwise it fails with <c>HTTP-request-denied</c>.</returns>
public delegate bool WasiHttpRequestCheck(HttpRequestMessage request);

/// <summary>The rules of a <see cref="WasiHostHttpClient"/>: which requests the component can send over the network of the machine.</summary>
/// <remarks>By default, the component cannot send any request: give it only the access it needs.</remarks>
public sealed class WasiHostHttpClientOptions
{
    /// <summary>Gets a check that allows every request.</summary>
    public static WasiHttpRequestCheck AllowAll { get; } = _ => true;

    /// <summary>
    /// Returns a check that allows the requests to some hosts (compared without case). The IP addresses of the hosts are
    /// checked by <see cref="AddressCheck"/> too: a host of this machine or of the local network, such as <c>localhost</c>,
    /// also needs an address check that allows it, such as <see cref="WasiHostNetworkOptions.AllowLoopback"/>.
    /// </summary>
    /// <param name="hosts">
    /// The hosts, in one of these forms:
    /// <list type="bullet">
    /// <item><description><c>api.example.com</c>: a host name or an IP address allows every port, with and without TLS.</description></item>
    /// <item><description><c>api.example.com:8443</c>: a host and a port, with and without TLS.</description></item>
    /// <item><description><c>https://api.example.com</c> or <c>https://api.example.com:8443</c>: an origin allows its scheme, its host and its port only (the default port of the scheme when it has no port).</description></item>
    /// </list>
    /// An IPv6 address with a port is written with brackets (<c>[2001:db8::1]:8443</c>).
    /// </param>
    /// <exception cref="ArgumentException">A host has a port or a scheme that is not valid, or an origin has a path or a host that is not valid.</exception>
    public static WasiHttpRequestCheck AllowHosts(params string[] hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        var allowed = hosts.Select(host => ParseAllowedHost(host, nameof(hosts))).ToArray();
        return request => request.RequestUri is { IsAbsoluteUri: true } uri && GetHost(uri) is { } requestHost && Array.Exists(allowed, host => host.Matches(uri, requestHost));
    }

    /// <summary>A host of <see cref="AllowHosts"/>: a null scheme or port allows all of them.</summary>
    private sealed record AllowedHost(string? Scheme, string Host, int? Port)
    {
        public bool Matches(Uri uri, string uriHost) => string.Equals(uriHost, Host, StringComparison.OrdinalIgnoreCase)
            && (Scheme is null || string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
            && (Port is null || uri.Port == Port);
    }

    private static AllowedHost ParseAllowedHost(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        if (value.Contains("://", StringComparison.Ordinal))
            return ParseOrigin(value) ?? throw new ArgumentException("'" + value + "' is not an origin, such as https://api.example.com", parameterName);

        // The IPv6 addresses are compared without their brackets. An address without brackets has several colons, and no port
        var portStart = value.AsSpan().LastIndexOf(':');
        if (portStart < 0 || value is [.., ']'] || (value is not ['[', ..] && value.IndexOf(':', StringComparison.Ordinal) != portStart))
            return new AllowedHost(Scheme: null, NormalizeHost(value), Port: null);

        if (!int.TryParse(value.AsSpan(portStart + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) || port is 0 or > IPEndPoint.MaxPort)
            throw new ArgumentException("The port of '" + value + "' is not valid", parameterName);

        return new AllowedHost(Scheme: null, NormalizeHost(value[..portStart]), port);
    }

    private static AllowedHost? ParseOrigin(string value)
    {
        if (TryCreateUri(value, out var origin)
            && (origin.Scheme == Uri.UriSchemeHttp || origin.Scheme == Uri.UriSchemeHttps)
            && GetHost(origin) is { } host
            && origin is { PathAndQuery: "/", Fragment: "", UserInfo: "" })
        {
            return new AllowedHost(origin.Scheme, NormalizeHost(host), origin.Port);
        }

        return null;
    }

    private static bool TryCreateUri(string value, [NotNullWhen(true)] out Uri? uri)
    {
#if NET11_0_OR_GREATER
        return Uri.TryCreate(value, UriKind.Absolute, out uri);
#else
        // On .NET 10, Uri.TryCreate throws an IndexOutOfRangeException for some strings instead of rejecting them, such as
        // "//\u202E/://"
        try
        {
            return Uri.TryCreate(value, UriKind.Absolute, out uri);
        }
        catch (IndexOutOfRangeException)
        {
            uri = null;
            return false;
        }
#endif
    }

    /// <summary>Returns the host of a URI without the brackets of the IPv6 addresses, or null when the URI has no valid host.</summary>
    private static string? GetHost(Uri uri)
    {
        string host;
#if NET11_0_OR_GREATER
        host = uri.Host;
#else
        // On .NET 10, Uri.TryCreate accepts some IPv6 addresses that are not valid, such as "[1:2:3:4:5:6:7:8:/64]", and
        // Uri.Host throws an IndexOutOfRangeException when it parses them
        try
        {
            host = uri.Host;
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
#endif

        // The host is empty when it has only format characters, such as "http://\u202E/"
        host = host.Trim('[', ']');
        return host.Length > 0 ? host : null;
    }

    /// <summary>Returns a host as <see cref="Uri.Host"/> writes it, without the brackets of the IPv6 addresses.</summary>
    private static string NormalizeHost(string host)
    {
        host = host.Trim('[', ']');
        return host.Contains(':', StringComparison.Ordinal) && IPAddress.TryParse(host, out var address) ? new IPAddress(address.GetAddressBytes()).ToString() : host;
    }

    /// <summary>Gets the check of the requests, or null to deny every request.</summary>
    public WasiHttpRequestCheck? RequestCheck { get; init; }

    /// <summary>
    /// Gets the check of the IP addresses that the client connects to (<see cref="WasiSocketAddressUse.TcpConnect"/>), or
    /// null to allow the addresses of the Internet only (<see cref="WasiHostNetworkOptions.AllowPublicAddresses"/>): a
    /// host name cannot lead to this machine, to the machines of the local network, or to the metadata service of a cloud,
    /// even when the <see cref="RequestCheck"/> allows the name. To let the component send requests to these addresses, set
    /// a check that allows them: <see cref="WasiHostNetworkOptions.AllowLoopback"/> for the services of this machine,
    /// <see cref="WasiHostNetworkOptions.AllowAll"/> for every address, or your own check.
    /// </summary>
    public WasiSocketAddressCheck? AddressCheck { get; init; }

    /// <summary>
    /// Gets the maximum time to connect to a server: the lookup of its name, the TCP connection and the TLS handshake. A
    /// request can set a shorter timeout (<c>connect-timeout</c>), but not a longer one. The default is 30 seconds.
    /// </summary>
    public TimeSpan ConnectTimeout
    {
        get;
        init => field = CheckTimeout(value);
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets the maximum time of a request, from the connection to the end of the body of the response. The component
    /// receives the error <c>HTTP-response-timeout</c>, for the request or for the body of its response. The default is
    /// <see cref="Timeout.InfiniteTimeSpan"/>: a server can then keep a request open until the component drops it, or until
    /// the store is disposed.
    /// </summary>
    public TimeSpan RequestTimeout
    {
        get;
        init => field = CheckTimeout(value);
    } = Timeout.InfiniteTimeSpan;

    private static TimeSpan CheckTimeout(TimeSpan value)
    {
        if (value != Timeout.InfiniteTimeSpan)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, TimeSpan.FromMilliseconds(int.MaxValue));
        }

        return value;
    }
}

/// <summary>
/// An HTTP client that sends the requests over the network of the machine (<see cref="SocketsHttpHandler"/>), with the
/// rules of a <see cref="WasiHostHttpClientOptions"/>.
/// </summary>
/// <remarks>
/// The client does not follow the redirections, does not decompress the contents, does not keep cookies and does not use
/// a proxy: the component receives the responses of the servers as they are. It does not send the trace context and the
/// baggage of the current <see cref="System.Diagnostics.Activity"/> of the host. It is not supported on the browser.
/// </remarks>
[UnsupportedOSPlatform("browser")]
public sealed class WasiHostHttpClient : WasiHttpClient, IDisposable
{
    /// <summary>The timeout of the connection that a request started: the TLS handshake follows the callback of the connection.</summary>
    private static readonly HttpRequestOptionsKey<ConnectionTimeout> ConnectionTimeoutKey = new("Meziantou.Framework.WasmEngine.Wasi.ConnectionTimeout");

    private readonly WasiHostHttpClientOptions _options;
    private readonly WasiSocketAddressCheck _addressCheck;
    private readonly HttpMessageInvoker _invoker;

    /// <summary>Initializes a new instance of the <see cref="WasiHostHttpClient"/> class.</summary>
    /// <param name="options">The rules of the client.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The invoker disposes the handler")]
    public WasiHostHttpClient(WasiHostHttpClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _addressCheck = options.AddressCheck ?? WasiHostNetworkOptions.AllowPublicAddresses;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            UseProxy = false,

            // The trace context and the baggage are data of the host: the servers of the component do not receive them
            ActivityHeadersPropagator = null,

            // The values are the bytes that the component wrote
            RequestHeaderEncodingSelector = static (_, _) => Encoding.Latin1,

            // This timeout includes the TLS handshake. The filter runs after the handshake: it ends the timeout of the
            // request (connect-timeout), that the callback starts
            ConnectTimeout = options.ConnectTimeout,
            ConnectCallback = ConnectAsync,
            PlaintextStreamFilter = static (context, _) =>
            {
                if (context.InitialRequestMessage.Options.TryGetValue(ConnectionTimeoutKey, out var timeout))
                {
                    timeout.Stop();
                }

                return ValueTask.FromResult(context.PlaintextStream);
            },
        };

        _invoker = new HttpMessageInvoker(handler, disposeHandler: true);
    }

    /// <summary>The timeout of a connection that a request sets: it closes the connection when the TLS handshake is not finished in time.</summary>
    private sealed class ConnectionTimeout : IDisposable
    {
        private readonly CancellationTokenSource _cancellation;
        private Socket? _socket;

        public ConnectionTimeout(TimeSpan timeout)
        {
            Duration = timeout;
            _cancellation = new CancellationTokenSource(timeout);
            _cancellation.Token.Register(() => _socket?.Dispose());
        }

        public TimeSpan Duration { get; }

        public CancellationToken Token => _cancellation.Token;

        public bool IsExpired => _cancellation.IsCancellationRequested;

        /// <summary>Closes the socket when the time is elapsed.</summary>
        public void Attach(Socket socket)
        {
            _socket = socket;
            if (IsExpired)
            {
                socket.Dispose();
            }
        }

        public void Stop()
        {
            _socket = null;
            _cancellation.CancelAfter(Timeout.InfiniteTimeSpan);
        }

        public void Dispose() => _cancellation.Dispose();
    }

    private static HttpRequestException ConnectionTimedOut() => new(HttpRequestError.ConnectionError, "The connection timed out", new SocketException((int)SocketError.TimedOut));

    private static HttpRequestException RequestTimedOut() => new("The request timed out", new TimeoutException());

    /// <summary>Returns the timeout of the connection of a request (<c>connect-timeout</c>), or null when it is the timeout of the options, that the handler applies.</summary>
    private ConnectionTimeout? StartConnectionTimeout(HttpRequestMessage request)
    {
        if (!request.Options.TryGetValue(ConnectTimeoutOption, out var requested) || (_options.ConnectTimeout != Timeout.InfiniteTimeSpan && requested >= _options.ConnectTimeout))
            return null;

        var timeout = new ConnectionTimeout(requested);
        request.Options.Set(ConnectionTimeoutKey, timeout);
        return timeout;
    }

    /// <summary>Connects to the host of a request, in the timeout of the connection.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The timeout continues during the TLS handshake, after this method")]
    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        var timeout = StartConnectionTimeout(context.InitialRequestMessage);
        var duration = timeout?.Duration ?? _options.ConnectTimeout;
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout?.Token ?? CancellationToken.None);
        try
        {
            var stream = await ConnectAsync(context, timeout, connection.Token).ConfigureAwait(false);

            // The timers run on the thread pool: when its threads are busy, the connection can be established after the end of
            // the timeout and before the cancellation
            if (duration != Timeout.InfiniteTimeSpan && Stopwatch.GetElapsedTime(startTimestamp) >= duration)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw new SocketException((int)SocketError.TimedOut);
            }

            return stream;
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // The handler only recognizes its timeout, and the cancellation of the request, when the exception has its token
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
    }

    /// <summary>Connects to the first allowed address of the host.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The stream owns the socket, and a socket that fails to connect is disposed")]
    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, ConnectionTimeout? timeout, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);

        // The check sees the addresses that the client connects to
        var allowed = addresses
            .Select(WasiAddresses.Normalize)
            .Distinct()
            .Select(address => new IPEndPoint(address, context.DnsEndPoint.Port))
            .Where(endPoint => _addressCheck(endPoint, WasiSocketAddressUse.TcpConnect))
            .ToArray();
        if (allowed.Length == 0)
            throw new SocketException((int)SocketError.AccessDenied, "The address of '" + host + "' is not allowed");

        SocketException? lastError = null;
        foreach (var endPoint in allowed)
        {
            var socket = new Socket(endPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                if (endPoint.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    socket.DualMode = false;
                }

                await socket.ConnectAsync(endPoint, cancellationToken).ConfigureAwait(false);
                timeout?.Attach(socket);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                lastError = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw lastError!;
    }

    /// <inheritdoc/>
    public override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_options.RequestCheck?.Invoke(request) != true)
            throw new UnauthorizedAccessException("The request is not allowed");

        // The time of the request continues while the component reads the body of the response, which owns the timeout then
        var requestTimeout = _options.RequestTimeout == Timeout.InfiniteTimeSpan ? null : new CancellationTokenSource(_options.RequestTimeout);
        try
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestTimeout?.Token ?? CancellationToken.None);
            var response = await _invoker.SendAsync(request, cancellation.Token).ConfigureAwait(false);
            if (requestTimeout is not null)
            {
                response.Content = new TimeoutContent(response.Content, requestTimeout);
                requestTimeout = null;
            }

            return response;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && requestTimeout is { IsCancellationRequested: true } && ex is (OperationCanceledException or HttpRequestException or IOException))
        {
            throw RequestTimedOut();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsConnectionError(ex) && request.Options.TryGetValue(ConnectionTimeoutKey, out var connectionTimeout) && connectionTimeout.IsExpired)
        {
            // Another connection of the pool can send the request while its own attempt expires: the errors that come after
            // the connection are not a timeout of the connection, as the server can have received the request
            throw ConnectionTimedOut();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The timeout of the handler, which includes the TLS handshake
            throw ConnectionTimedOut();
        }
        finally
        {
            requestTimeout?.Dispose();
        }
    }

    /// <summary>Whether a request failed before it was sent: its connection is not established, or the request was cancelled.</summary>
    private static bool IsConnectionError(Exception exception) => exception is OperationCanceledException or HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.NameResolutionError };

    /// <summary>The body of a response, whose reads fail when the time of the request is elapsed.</summary>
    private sealed class TimeoutContent : HttpContent
    {
        private readonly HttpContent _content;
        private readonly CancellationTokenSource _timeout;

        public TimeoutContent(HttpContent content, CancellationTokenSource timeout)
        {
            _content = content;
            _timeout = timeout;
            foreach (var (name, values) in content.Headers.NonValidated)
            {
                Headers.TryAddWithoutValidation(name, values);
            }
        }

        protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) => new TimeoutStream(await _content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), _timeout.Token);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            var source = await CreateContentReadStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                await source.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _content.Dispose();
                _timeout.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class TimeoutStream(Stream stream, CancellationToken timeout) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout);
            try
            {
                return await stream.ReadAsync(buffer, cancellation.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested && ex is (OperationCanceledException or IOException))
            {
                throw RequestTimedOut();
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                stream.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>Closes the connections of the client.</summary>
    public void Dispose() => _invoker.Dispose();
}

/// <summary>
/// An HTTP client that gives the requests to a handler of the process, without the network: a
/// <see cref="HttpMessageHandler"/> (such as a mock), or a function. It works on every platform, including the browser.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.WasmEngine.Wasi.Tests/WasiComponentContextTests.cs" ref:region="WasiHttp_InMemoryClient" ref:dedent="true">
/// // The requests of the component go to a function of the process, without the network
/// var client = new WasiInMemoryHttpClient((request, cancellationToken) =&gt; Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
/// {
///     Content = new StringContent("Hello from " + request.RequestUri!.Host),
/// }));
///
/// var wasi = new WasiComponentContext(new WasiOptions { HttpClient = client });
/// </code>
/// </example>
public sealed class WasiInMemoryHttpClient : WasiHttpClient
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

    /// <summary>Initializes a new instance of the <see cref="WasiInMemoryHttpClient"/> class with a function.</summary>
    /// <param name="handler">The function that returns the response of a request.</param>
    public WasiInMemoryHttpClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handler = handler;
    }

    /// <summary>Initializes a new instance of the <see cref="WasiInMemoryHttpClient"/> class with a message handler.</summary>
    /// <param name="handler">The handler of the requests: the client does not dispose it.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The invoker does not own the handler: it has nothing to dispose")]
    public WasiInMemoryHttpClient(HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        _handler = invoker.SendAsync;
    }

    /// <inheritdoc/>
    public override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _handler(request, cancellationToken);
    }
}
