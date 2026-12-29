using System.Buffers;
using System.Net;
using System.Net.Http.Headers;

namespace Meziantou.Framework.DnsClient.Transport;

internal sealed class DnsHttpsTransport : IDnsTransport
{
    private static readonly MediaTypeHeaderValue DnsMessageMediaType = new("application/dns-message");

    /// <summary>A DNS message can never exceed 65535 bytes, so anything larger is not a response worth buffering.</summary>
    private const int MaxResponseLength = 65535;

    /// <summary>
    /// The maximum number of queries in progress. The HTTP handler opens another HTTP/2 or HTTP/3 connection each time the
    /// other ones are full, without a limit: with the 100 requests that a server commonly accepts on each, this is 8 connections.
    /// </summary>
    internal const int MaxConcurrentQueries = 800;

    // Not disposed: the queries in progress release it after the transport is disposed, and it has no wait handle
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The queries in progress release it after the transport is disposed")]
    private readonly SemaphoreSlim _concurrentQueries = new(MaxConcurrentQueries);
    private readonly HttpClient _httpClient;
    private readonly Uri _endpoint;
    private readonly Version _httpVersion;
    private readonly HttpVersionPolicy _httpVersionPolicy;

    public DnsHttpsTransport(Uri endpoint, HttpMessageHandler? handler, Version httpVersion, HttpVersionPolicy httpVersionPolicy)
    {
        _endpoint = endpoint;
        _httpVersion = httpVersion;
        _httpVersionPolicy = httpVersionPolicy;

        // disposeHandler: false is what protects a caller-supplied handler; the HttpClient wrapper is always ours.
        if (handler is not null)
        {
            _httpClient = new HttpClient(handler, disposeHandler: false);
        }
        else
        {
            // A default handler with a bounded connection lifetime, so a long-lived client notices DNS changes for
            // the resolver's own hostname. Ownership transfers to the HttpClient via disposeHandler: true.
            _httpClient = CreateDefaultHttpClient();
        }

        _httpClient.MaxResponseContentBufferSize = MaxResponseLength;

        // DnsClient cancels the requests after its own timeout, which can be longer than the one of HttpClient (100 seconds)
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
    }

    /// <summary>Gets the timeout of the HTTP client, which must not be shorter than the one of <see cref="DnsClient"/>.</summary>
    internal TimeSpan HttpClientTimeout => _httpClient.Timeout;

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership of the handler transfers to the HttpClient, which is disposed by this transport.")]
    private static HttpClient CreateDefaultHttpClient()
    {
        return new HttpClient(CreateDefaultHandler(), disposeHandler: true);
    }

    internal static SocketsHttpHandler CreateDefaultHandler()
    {
        return new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),

            // RFC 8484 section 8.2: a server could use the cookies to follow a client across its queries and its networks
            UseCookies = false,

            // The queries go to the server of the caller, and to no other one
            AllowAutoRedirect = false,

            // A server limits the number of requests in progress on a connection, often to 100: without another connection,
            // the queries that take long to answer would delay all the next ones
            EnableMultipleHttp2Connections = true,
            EnableMultipleHttp3Connections = true,
        };
    }

    public async Task<DnsTransportResponse> SendAsync(byte[] query, CancellationToken cancellationToken)
    {
        await _concurrentQueries.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await SendCoreAsync(query, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _concurrentQueries.Release();
        }
    }

    private async Task<DnsTransportResponse> SendCoreAsync(byte[] query, CancellationToken cancellationToken)
    {
        // RFC 8484: DNS over HTTPS using POST with application/dns-message
        using var content = new ByteArrayContent(query);
        content.Headers.ContentType = DnsMessageMediaType;

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = content,
            Version = _httpVersion,
            VersionPolicy = _httpVersionPolicy,
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (IsRedirection(response))
            throw new HttpRequestException(HttpRequestError.InvalidResponse, $"The DNS over HTTPS server redirects the query to '{response.Headers.Location}' (status code {(int)response.StatusCode}). The redirects are not followed: use the URL of the server that answers the queries.", inner: null, response.StatusCode);

        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength > MaxResponseLength)
            throw new DnsProtocolException($"The DNS over HTTPS response declares {response.Content.Headers.ContentLength} bytes, which exceeds the {MaxResponseLength}-byte maximum for a DNS message.");

        var body = await ReadBodyAsync(response.Content, cancellationToken).ConfigureAwait(false);
        return new DnsTransportResponse(body, GetAgeInSeconds(response));
    }

    private static bool IsRedirection(HttpResponseMessage response)
    {
        return response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
    }

    /// <summary>
    /// Reads the body without trusting the declared length. At most one byte beyond the maximum is read, so a server
    /// sending an unknown-length or endless body cannot make the client buffer more than a DNS message can hold.
    /// </summary>
    private static async Task<byte[]> ReadBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            const int MaxReadLength = MaxResponseLength + 1;

            var buffer = ArrayPool<byte>.Shared.Rent(MaxReadLength);
            try
            {
                var length = await stream.ReadAtLeastAsync(buffer.AsMemory(0, MaxReadLength), MaxReadLength, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                if (length > MaxResponseLength)
                    throw new DnsProtocolException($"The DNS over HTTPS response exceeds the {MaxResponseLength}-byte maximum for a DNS message.");

                return buffer.AsSpan(0, length).ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    /// <summary>
    /// RFC 8484 5.1: a response served from an HTTP cache still carries the TTLs the server originally sent, so the
    /// time it spent in that cache has to be taken out of them. The <c>Age</c> header is how far the message is into
    /// its lifetime.
    /// </summary>
    private static uint GetAgeInSeconds(HttpResponseMessage response)
    {
        if (response.Headers.Age is not { } age)
            return 0;

        var seconds = age.TotalSeconds;
        if (seconds <= 0)
            return 0;

        return seconds >= uint.MaxValue ? uint.MaxValue : (uint)seconds;
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
