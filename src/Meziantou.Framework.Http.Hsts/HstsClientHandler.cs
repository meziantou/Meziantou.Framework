using System.Net;

namespace Meziantou.Framework.Http;

/// <summary>An HTTP message handler that automatically upgrades HTTP requests to HTTPS, and WS requests to WSS, based on HSTS (HTTP Strict Transport Security) policies.</summary>
/// <remarks>
/// <para>
/// The handler follows redirects itself so that every hop is checked against the HSTS policies. Redirects the
/// inner handler follows never reach this handler, so a redirect to an HSTS host would be requested over HTTP.
/// </para>
/// <para>
/// On the first request, when the inner handler is a <see cref="SocketsHttpHandler"/> or an
/// <see cref="HttpClientHandler"/> configured to follow redirects, this handler turns its
/// <c>AllowAutoRedirect</c> off and takes the redirects over, reusing its <c>MaxAutomaticRedirections</c>.
/// <strong>That modifies the inner handler,</strong> so an instance shared with another
/// <see cref="HttpClient"/> stops following redirects for that client too, and an instance that has already
/// sent a request cannot be reconfigured at all and makes the first send throw. Pass
/// <c>maxAutomaticRedirections</c> to the constructor to take the redirects over without touching the inner
/// handler; that is also the only way to follow redirects when the inner handler is neither of those two types.
/// </para>
/// <para>
/// An inner handler already configured not to follow redirects, or of a type this handler does not recognize,
/// keeps returning the redirect responses as is unless <c>maxAutomaticRedirections</c> is given.
/// </para>
/// <para>
/// When the inner <see cref="SocketsHttpHandler"/> or <see cref="HttpClientHandler"/> has <c>Credentials</c> that
/// are not a <see cref="CredentialCache"/>, or <c>UseDefaultCredentials</c> set, a redirect to another origin
/// (scheme, host and port) is not followed: the redirect response is returned. The inner handler would answer an
/// authentication challenge of the redirect target with those credentials. A <see cref="CredentialCache"/> ties
/// each credential to a URI prefix, so the redirects are followed and the cache decides where the credentials go.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/Meziantou.Framework.Http.HstsSample/Examples.cs" ref:region="HstsClientHandler_Example" ref:dedent="true">
/// var policies = new HstsDomainPolicyCollection(includePreloadDomains: true);
/// using var client = new HttpClient(new HstsClientHandler(new SocketsHttpHandler(), policies), disposeHandler: true);
///
/// // Automatically upgrade to HTTPS as github.com is in the HSTS preload list
/// using var response = await client.GetAsync("http://github.com");
/// </code>
/// </example>
public sealed class HstsClientHandler : DelegatingHandler
{
    private const long MaxMaxAgeInSeconds = 100L * 365 * 24 * 60 * 60;

    // The redirect budget is resolved on the first send, so a sentinel is needed for "not resolved yet".
    // 0 means this handler does not follow redirects.
    private const int UnresolvedRedirections = -1;

    private readonly HstsDomainPolicyCollection _configuration;
    private readonly int? _explicitMaxAutomaticRedirections;
    private readonly Lock _redirectionLock = new();

    private volatile int _maxAutomaticRedirections = UnresolvedRedirections;

    /// <summary>Initializes a new instance of the <see cref="HstsClientHandler"/> class with the default HSTS policy collection and no inner handler.</summary>
    /// <remarks>
    /// The inner handler is left unset so the instance can be registered with
    /// <c>IHttpClientFactory.AddHttpMessageHandler</c>, which supplies it.
    /// </remarks>
    public HstsClientHandler()
        : this(innerHandler: null, HstsDomainPolicyCollection.Default)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="HstsClientHandler"/> class with a custom HSTS policy collection and no inner handler.</summary>
    /// <param name="configuration">The HSTS policy collection to use for determining which requests to upgrade.</param>
    /// <remarks>
    /// The inner handler is left unset so the instance can be registered with
    /// <c>IHttpClientFactory.AddHttpMessageHandler</c>, which supplies it.
    /// </remarks>
    public HstsClientHandler(HstsDomainPolicyCollection configuration)
        : this(innerHandler: null, configuration)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="HstsClientHandler"/> class with the default HSTS policy collection.</summary>
    /// <param name="innerHandler">The inner HTTP message handler to delegate requests to.</param>
    public HstsClientHandler(HttpMessageHandler innerHandler)
        : this(innerHandler, HstsDomainPolicyCollection.Default)
    {
        ArgumentNullException.ThrowIfNull(innerHandler);
    }

    /// <summary>Initializes a new instance of the <see cref="HstsClientHandler"/> class with a custom HSTS policy collection.</summary>
    /// <param name="innerHandler">The inner HTTP message handler to delegate requests to, or <see langword="null"/> to let a handler factory supply it.</param>
    /// <param name="configuration">The HSTS policy collection to use for determining which requests to upgrade.</param>
    public HstsClientHandler(HttpMessageHandler? innerHandler, HstsDomainPolicyCollection configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        _configuration = configuration;
        if (innerHandler is not null)
        {
            InnerHandler = innerHandler;
        }
    }

    /// <summary>Initializes a new instance of the <see cref="HstsClientHandler"/> class that follows redirects itself without reconfiguring the inner handler.</summary>
    /// <param name="innerHandler">The inner HTTP message handler to delegate requests to, or <see langword="null"/> to let a handler factory supply it.</param>
    /// <param name="configuration">The HSTS policy collection to use for determining which requests to upgrade.</param>
    /// <param name="maxAutomaticRedirections">The number of redirects to follow, or <c>0</c> not to follow any. The inner handler must be configured not to follow redirects, or every hop it follows bypasses the HSTS upgrade.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxAutomaticRedirections"/> is negative.</exception>
    public HstsClientHandler(HttpMessageHandler? innerHandler, HstsDomainPolicyCollection configuration, int maxAutomaticRedirections)
        : this(innerHandler, configuration)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxAutomaticRedirections);

        _explicitMaxAutomaticRedirections = maxAutomaticRedirections;
    }

    /// <summary>Sends an HTTP request, upgrading to HTTPS if required by HSTS policy, and processes the Strict-Transport-Security response header.</summary>
    /// <param name="request">The HTTP request message to send.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <returns>The HTTP response message.</returns>
    /// <exception cref="HttpRequestException">The request must be upgraded to HTTPS, but <see cref="Uri"/> cannot represent its URI with the <c>https</c> scheme.</exception>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var remainingRedirections = GetMaxAutomaticRedirections();
        UpgradeRequest(request);

        while (true)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!TryPrepareNextHop(request, response, ref remainingRedirections))
                return response;
        }
    }

    /// <summary>Sends an HTTP request, upgrading to HTTPS if required by HSTS policy, and processes the Strict-Transport-Security response header.</summary>
    /// <param name="request">The HTTP request message to send.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <returns>The HTTP response message.</returns>
    /// <exception cref="HttpRequestException">The request must be upgraded to HTTPS, but <see cref="Uri"/> cannot represent its URI with the <c>https</c> scheme.</exception>
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var remainingRedirections = GetMaxAutomaticRedirections();
        UpgradeRequest(request);

        while (true)
        {
            var response = base.Send(request, cancellationToken);
            if (!TryPrepareNextHop(request, response, ref remainingRedirections))
                return response;
        }
    }

    // Each hop is upgraded once, before its origin is checked, so a policy learned concurrently by another
    // request cannot change the destination after the check
    private void UpgradeRequest(HttpRequestMessage request)
    {
        if (request.RequestUri is { } requestUri)
        {
            // Sent unchanged, the request would reach a Known HSTS Host in cleartext
            request.RequestUri = GetUpgradedUri(requestUri) ?? throw new HttpRequestException($"The request to '{requestUri}' must be sent over HTTPS because of an HSTS policy, but its URI cannot be rewritten with the {requestUri.Scheme}s scheme.");
        }
    }

    /// <summary>Processes a response, and changes the request to follow its redirect.</summary>
    /// <returns><see langword="true"/> when the request must be sent again, in which case the response is disposed; otherwise, <see langword="false"/>.</returns>
    private bool TryPrepareNextHop(HttpRequestMessage request, HttpResponseMessage response, ref int remainingRedirections)
    {
        ProcessStrictTransportSecurityHeader(request, response);

        if (remainingRedirections <= 0)
            return false;

        // The URI the next hop is sent to: it is not upgraded again
        var location = GetNextHopUri(request, response);
        if (location is null)
            return false;

        // A SocketsHttpHandler that follows redirects itself does not authenticate the redirected requests,
        // unless its credentials are a CredentialCache, whose credentials are tied to URIs. The inner handler
        // cannot be told to skip authentication for one request, so a hop to another origin would get the
        // credentials as soon as the target asks for them: hand the redirect back to the caller instead.
        if (!IsSameOrigin(request.RequestUri!, location) && HasCredentialsNotScopedToAUri(InnerHandler))
            return false;

        remainingRedirections--;
        PrepareRedirect(request, response, location);

        // Release the connection before issuing the next request
        response.Dispose();
        return true;
    }

    // Resolved on the first send rather than in the constructor: a handler factory sets InnerHandler after
    // construction, and a handler the caller owns must not be reconfigured before the caller has used it.
    private int GetMaxAutomaticRedirections()
    {
        var value = _maxAutomaticRedirections;
        if (value != UnresolvedRedirections)
            return value;

        lock (_redirectionLock)
        {
            value = _maxAutomaticRedirections;
            if (value == UnresolvedRedirections)
            {
                value = _explicitMaxAutomaticRedirections ?? TakeOverAutomaticRedirections(InnerHandler);
                _maxAutomaticRedirections = value;
            }

            return value;
        }
    }

    // The inner handler follows redirects below this handler, so the requests it derives from a redirect
    // response never go through the HSTS upgrade and reach an HSTS host in cleartext. Take the redirects over
    // when the inner handler was going to follow them anyway, so that every hop is checked; a handler
    // explicitly configured not to follow them keeps that behavior.
    private static int TakeOverAutomaticRedirections(HttpMessageHandler? handler)
    {
        // On the browser (WebAssembly), the requests go through fetch, which follows the redirections and enforces HSTS itself
        if (OperatingSystem.IsBrowser())
            return 0;

        switch (GetPrimaryHandler(handler))
        {
            case SocketsHttpHandler socketsHttpHandler when socketsHttpHandler.AllowAutoRedirect:
                try
                {
                    socketsHttpHandler.AllowAutoRedirect = false;
                }
                catch (InvalidOperationException ex)
                {
                    throw CannotTakeOverRedirections(ex);
                }

                return socketsHttpHandler.MaxAutomaticRedirections;

            case HttpClientHandler httpClientHandler when httpClientHandler.AllowAutoRedirect:
                try
                {
                    httpClientHandler.AllowAutoRedirect = false;
                }
                catch (InvalidOperationException ex)
                {
                    throw CannotTakeOverRedirections(ex);
                }

                return httpClientHandler.MaxAutomaticRedirections;

            default:
                return 0;
        }
    }

    // Reconfiguring the inner handler is what the caller is told about, so the failure has to say so: the
    // alternative is to carry on with redirects resolved below this handler, which is the cleartext hole the
    // take-over exists to close.
    private static InvalidOperationException CannotTakeOverRedirections(Exception innerException)
        => new(
            "The inner handler has already started sending requests, so HstsClientHandler cannot stop it from following redirects. " +
            "A redirect the inner handler follows does not go through the HSTS upgrade, so a redirect to an HSTS host would be requested over HTTP. " +
            "Set AllowAutoRedirect to false on the inner handler before it is used, and pass maxAutomaticRedirections to the HstsClientHandler constructor.",
            innerException);

    // The handler that sends the requests, below the DelegatingHandlers of a pipeline such as the one AddHttpClient builds
    private static HttpMessageHandler? GetPrimaryHandler(HttpMessageHandler? handler)
    {
        while (handler is DelegatingHandler delegatingHandler)
        {
            handler = delegatingHandler.InnerHandler;
        }

        return handler;
    }

    // SocketsHttpHandler answers the authentication challenge of any host with credentials that are not a
    // CredentialCache. UseDefaultCredentials sets Credentials to CredentialCache.DefaultCredentials, which is not one.
    private static bool HasCredentialsNotScopedToAUri(HttpMessageHandler? handler)
    {
        // On the browser (WebAssembly), this handler does not follow redirects
        if (OperatingSystem.IsBrowser())
            return false;

        var credentials = GetPrimaryHandler(handler) switch
        {
            SocketsHttpHandler socketsHttpHandler => socketsHttpHandler.Credentials,
            HttpClientHandler { UseDefaultCredentials: true } => CredentialCache.DefaultCredentials,
            HttpClientHandler httpClientHandler => httpClientHandler.Credentials,
            _ => null,
        };

        return credentials is not null and not CredentialCache;
    }

    // https://datatracker.ietf.org/doc/html/rfc6454#section-4
    // Uri.Port is the default port of the scheme when the URI has none, so http://host and http://host:80 match.
    // A host that IDNA cannot convert has no ASCII form to compare, so its URI is not the same origin as any other.
    private static bool IsSameOrigin(Uri left, Uri right)
        => string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase)
        && GetIdnHost(left) is { } leftHost
        && string.Equals(leftHost, GetIdnHost(right), StringComparison.OrdinalIgnoreCase)
        && left.Port == right.Port;

    // System.Uri accepts host names that IDNA cannot convert to ASCII, such as one that contains U+2028 or U+FFFD,
    // and Uri.IdnHost throws for them
    private static string? GetIdnHost(Uri uri)
    {
        try
        {
            return uri.IdnHost;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    // Returns null when the URI must be upgraded but cannot be
    private Uri? GetUpgradedUri(Uri uri)
    {
        // Use IdnHost: the preload list stores internationalized domains in their Punycode form. A host that IDNA
        // cannot convert matches no policy: the policies are stored in ASCII, and the host cannot be resolved either.
        if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeWs) || GetIdnHost(uri) is not { } host || !_configuration.MustUpgradeRequest(host))
            return uri;

        // https://datatracker.ietf.org/doc/html/rfc6797#section-8.3
        // https://fetch.spec.whatwg.org/#fetching
        // http becomes https, and ws becomes wss. The default port becomes 443; an explicit port is kept as is.
        // AbsoluteUri leaves out the default port, so swapping the scheme covers both cases.
        // A textual edit rather than UriBuilder, which cannot rebuild every URI System.Uri accepts: an empty
        // user name in the userinfo component, as in http://:password@host/, makes it throw.
        // System.Uri does not parse every AbsoluteUri it writes: it drops a bidirectional control character from the
        // host, so http://\u202E.hsts.example/ is written http://.hsts.example/, which it rejects.
        var absoluteUri = uri.AbsoluteUri;
        return Uri.TryCreate(string.Concat(uri.Scheme, "s", absoluteUri.AsSpan(uri.Scheme.Length)), UriKind.Absolute, out var upgradedUri) ? upgradedUri : null;
    }

    private void ProcessStrictTransportSecurityHeader(HttpRequestMessage request, HttpResponseMessage response)
    {
        // https://developer.mozilla.org/en-US/docs/Web/HTTP/Headers/Strict-Transport-Security
        // Note: The Strict-Transport-Security header is ignored by the browser when your site has only been accessed using HTTP.
        // Once your site is accessed over HTTPS with no certificate errors, the browser knows your site is HTTPS-capable and
        // will honor the Strict-Transport-Security header.
        // The response URI is the one the request ended on; an inner handler that does not set RequestMessage
        // leaves the request itself as the best available source
        var responseUri = response.RequestMessage?.RequestUri ?? request.RequestUri;

        // A host that IDNA cannot convert cannot be noted: the policies are stored in ASCII
        if (responseUri is not null && IsSecureScheme(responseUri) && !IsIPAddress(responseUri) && GetIdnHost(responseUri) is { } host && response.Headers.TryGetValues("Strict-Transport-Security", out var headers))
        {
            // https://datatracker.ietf.org/doc/html/rfc6797#section-8.1
            // Only the first header field is processed when the response contains more than one
            var header = headers.FirstOrDefault();
            if (header is not null && TryParsePolicy(header, out var maxAge, out var includeSubdomains))
            {
                if (maxAge > TimeSpan.Zero)
                {
                    _configuration.Add(host, maxAge, includeSubdomains);
                }
                else
                {
                    // max-age=0 signals the host is no longer a Known HSTS Host
                    _configuration.RemoveLearnedPolicy(host);
                }
            }
        }
    }

    // The Location header comes from the server, so a value that does not give a valid request URI is not followed:
    // the redirect response is returned, as for a value the header parser rejects. SocketsHttpHandler throws a
    // UriFormatException for some of them instead. A hop that must be upgraded but cannot be is not followed either.
    private Uri? GetNextHopUri(HttpRequestMessage request, HttpResponseMessage response)
    {
        try
        {
            var location = GetUriForRedirect(request, response);
            return location is null ? null : GetUpgradedUri(location);
        }
        catch (IndexOutOfRangeException)
        {
            // System.Uri throws this exception for some strings instead of rejecting them, such as "\\//\u202E" on
            // .NET 10. The Location header is parsed when it is first read, so its value can make it throw.
            return null;
        }
    }

    private static Uri? GetUriForRedirect(HttpRequestMessage request, HttpResponseMessage response)
    {
        if (request.RequestUri is not { } requestUri || !IsRedirect(response.StatusCode))
            return null;

        var location = response.Headers.Location;
        if (location is null)
            return null;

        // Read before the Location is resolved: reading the fragment computes every component of the request URI.
        // System.Uri copies a base URI of which only the host and the port were computed (by the HSTS and origin
        // checks of the previous hop) from a partial state. With a Location that is only a scheme, such as "http:",
        // the copy throws an IndexOutOfRangeException when the base has an explicit port (http://host:8/), or keeps
        // an explicit default port (http://[::1]:80/) that the base leaves out once fully parsed.
        var fragment = requestUri.Fragment;

        // A relative Location is resolved against the URI of the request that produced the response
        if (!location.IsAbsoluteUri && !Uri.TryCreate(requestUri, location, out location))
            return null;

        if (location.Scheme != Uri.UriSchemeHttp && location.Scheme != Uri.UriSchemeHttps)
            return null;

        // An established secure connection is never downgraded, matching SocketsHttpHandler
        if (IsSecureScheme(requestUri) && !IsSecureScheme(location))
            return null;

        // https://www.rfc-editor.org/rfc/rfc9110#section-4.2.1
        // An http URI with an empty host is invalid. A host that IDNA cannot convert cannot be checked against the
        // policies, which are stored in ASCII.
        if (GetIdnHost(location) is not { Length: > 0 })
            return null;

        // The fragment of the original request carries over to a Location that has none, matching SocketsHttpHandler
        if (fragment.Length > 0 && location.Fragment.Length == 0 && !Uri.TryCreate(location.AbsoluteUri + fragment, UriKind.Absolute, out location))
            return null;

        return location;
    }

    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode is
        HttpStatusCode.MultipleChoices or
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    private static void PrepareRedirect(HttpRequestMessage request, HttpResponseMessage response, Uri location)
    {
        // 300, 301 and 302 turn a POST into a GET; 303 turns any method other than GET and HEAD into a GET.
        // The body is dropped with the method. 307 and 308 keep both.
        var dropBody = response.StatusCode switch
        {
            HttpStatusCode.MultipleChoices or HttpStatusCode.MovedPermanently or HttpStatusCode.Found => request.Method == HttpMethod.Post,
            HttpStatusCode.SeeOther => request.Method != HttpMethod.Get && request.Method != HttpMethod.Head,
            _ => false,
        };

        if (dropBody)
        {
            request.Method = HttpMethod.Get;

            // The content belongs to the caller, so it is detached and not disposed
            request.Content = null;

            // A request with no content must not keep advertising a chunked body, or sending it fails
            if (request.Headers.TransferEncodingChunked == true)
            {
                request.Headers.TransferEncodingChunked = false;
            }
        }

        // The credentials were granted to the origin that answered, not to the one it points at. The proxy
        // credentials go too, matching SocketsHttpHandler: the target may be reached without the proxy.
        request.Headers.Authorization = null;
        request.Headers.ProxyAuthorization = null;

        request.RequestUri = location;
    }

    private static bool IsSecureScheme(Uri uri) => uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeWss;

    // https://datatracker.ietf.org/doc/html/rfc6797#section-8.1
    // An IP address must not be noted as a Known HSTS Host
    private static bool IsIPAddress(Uri uri) => uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6;

    // https://datatracker.ietf.org/doc/html/rfc6797#section-6.1
    // A malformed header must be ignored instead of failing the request, as the response is otherwise valid.
    private static bool TryParsePolicy(ReadOnlySpan<char> header, out TimeSpan maxAge, out bool includeSubdomains)
    {
        maxAge = default;
        includeSubdomains = false;
        var hasMaxAge = false;
        var hasIncludeSubdomains = false;

        while (!header.IsEmpty)
        {
            var directive = NextDirective(ref header).Trim();
            if (directive.IsEmpty)
                continue;

            // The name and the value may be separated by optional whitespace around the '='
            var separator = directive.IndexOf('=');
            var name = separator < 0 ? directive : directive[..separator].TrimEnd();
            var value = separator < 0 ? [] : directive[(separator + 1)..].TrimStart();

            if (name.Equals("max-age", StringComparison.OrdinalIgnoreCase))
            {
                // A repeated directive makes the whole header field invalid
                if (hasMaxAge)
                    return false;

                // The directive value may be a quoted-string, holding the same delta-seconds as a token would
                if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                {
                    value = value[1..^1];
                }

                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                {
                    // delta-seconds is a run of digits with no upper bound, so one too large for a long is still a
                    // valid max-age and means as long as possible. Chromium clamps it the same way.
                    if (value.IsEmpty || value.ContainsAnyExceptInRange('0', '9'))
                        return false;

                    seconds = MaxMaxAgeInSeconds;
                }

                // Clamp so computing the expiration date cannot overflow
                maxAge = TimeSpan.FromSeconds(Math.Min(seconds, MaxMaxAgeInSeconds));
                hasMaxAge = true;
            }
            else if (name.Equals("includeSubDomains", StringComparison.OrdinalIgnoreCase))
            {
                // A repeated directive makes the whole header field invalid, even when one of them has a value
                if (hasIncludeSubdomains)
                    return false;

                hasIncludeSubdomains = true;

                // includeSubDomains is valueless; a malformed one with a value is skipped
                includeSubdomains = separator < 0;
            }
        }

        // The max-age directive is required; without it the header is ignored
        return hasMaxAge;
    }

    // https://datatracker.ietf.org/doc/html/rfc6797#section-6.1
    // A directive value may be a quoted-string, which can contain ';', so the separator only separates
    // outside quotes. Splitting on every ';' would let a quoted extension directive either invalidate a
    // valid header or smuggle an includeSubDomains the server never sent.
    private static ReadOnlySpan<char> NextDirective(ref ReadOnlySpan<char> header)
    {
        var inQuotes = false;
        for (var i = 0; i < header.Length; i++)
        {
            var c = header[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == '\\' && inQuotes && i + 1 < header.Length)
            {
                // quoted-pair
                i++;
            }
            else if (c == ';' && !inQuotes)
            {
                var directive = header[..i];
                header = header[(i + 1)..];
                return directive;
            }
        }

        var last = header;
        header = default;
        return last;
    }
}
