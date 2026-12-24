using System.Security.Cryptography;

namespace Meziantou.Framework.Http.Caching;

/// <summary>The target URI of a request (RFC 9110 Section 7.1), from which the keys of the store are computed.</summary>
/// <remarks>
/// The authority of the target is the <c>Host</c> header when the request sets one: the URL then only tells where to connect.
/// The user information of the URL is replaced with its hash, so that each user has its own entries and the store does not
/// contain the credentials.
/// </remarks>
internal sealed class CacheTarget
{
    // The Host header, as the root URL of that host, or null when it is the authority of the URL
    private readonly Uri? _hostUri;

    // Replaces "scheme://authority" in the keys, or null when the URL can be used as is
    private readonly string? _origin;

    private CacheTarget(Uri uri, Uri? hostUri)
    {
        Uri = uri;
        _hostUri = hostUri;
        if (hostUri is not null || uri.UserInfo.Length > 0)
        {
            var userInfo = uri.UserInfo.Length > 0 ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(uri.UserInfo))) + "@" : "";
            _origin = uri.Scheme + Uri.SchemeDelimiter + userInfo + (hostUri ?? uri).Authority;
        }
    }

    /// <summary>Gets the URL of the request.</summary>
    public Uri Uri { get; }

    /// <summary>Gets the target of the request, or <see langword="null"/> when it is unknown: the request cannot use the cache.</summary>
    public static CacheTarget? TryCreate(HttpRequestMessage request) => TryCreate(request.RequestUri, request.Headers.Host);

    /// <summary>Gets the target of a request for <paramref name="uri"/> with the <c>Host</c> header <paramref name="host"/>.</summary>
    public static CacheTarget? TryCreate(Uri? uri, string? host)
    {
        if (uri is null || !uri.IsAbsoluteUri)
            return null;

        if (string.IsNullOrEmpty(host))
            return new CacheTarget(uri, hostUri: null);

        // The name is case-insensitive, and the default port can be omitted: Uri normalizes both
        if (host.AsSpan().ContainsAny("/\\?#@") || !Uri.TryCreate(uri.Scheme + Uri.SchemeDelimiter + host + "/", UriKind.Absolute, out var hostUri))
            return null;

        return new CacheTarget(uri, HasSameAuthority(uri, hostUri) ? null : hostUri);
    }

    /// <summary>
    /// Gets the target of <paramref name="request"/>, whose target was this one before the inner handlers received it, or
    /// <see langword="null"/> when it is unknown.
    /// </summary>
    /// <remarks>
    /// An inner handler that follows redirections changes the URL of the request. When the URL is still the same, so is the target,
    /// even if an inner handler set the <c>Host</c> header: the next lookup is done before that handler receives the request.
    /// </remarks>
    public CacheTarget? GetFinalTarget(HttpRequestMessage request) => request.RequestUri == Uri ? this : TryCreate(request);

    /// <summary>
    /// Gets the primary key of <paramref name="sentRequest"/> when it is not the one of a <paramref name="method"/> request to this
    /// target, or <see langword="null"/> when it is the same or when there is no request.
    /// </summary>
    public string? GetOtherPrimaryKey(HttpMethod method, HttpRequestMessage? sentRequest)
    {
        if (sentRequest is null || (sentRequest.Method == method && sentRequest.RequestUri == Uri))
            return null;

        // The URLs can only differ by their fragment, which is not sent
        var key = TryCreate(sentRequest)?.GetPrimaryKey(sentRequest.Method) ?? "";
        return string.Equals(key, GetPrimaryKey(method), StringComparison.Ordinal) ? null : key;
    }

    /// <summary>
    /// Gets the target of a URI sent by the server for this one, such as a <c>Location</c> header, or <see langword="null"/> when
    /// it has another origin or cannot be resolved.
    /// </summary>
    public CacheTarget? TryResolveSameOrigin(Uri? relatedUri)
    {
        if (relatedUri is null)
            return null;

        if (!relatedUri.IsAbsoluteUri)
        {
            // The header comes from the origin: a reference that cannot be resolved against the request URI, such as
            // "//host:port" with an invalid port, names no URI
            if (!Uri.TryCreate(_hostUri ?? Uri, relatedUri, out var authorityUri) || !Uri.TryCreate(Uri, relatedUri, out var absoluteUri))
                return null;

            return IsSameOrigin(authorityUri) ? new CacheTarget(absoluteUri, _hostUri) : null;
        }

        return IsSameOrigin(relatedUri) ? new CacheTarget(relatedUri, _hostUri) : null;
    }

    private bool IsSameOrigin(Uri other)
    {
        return string.Equals(Uri.Scheme, other.Scheme, StringComparison.OrdinalIgnoreCase) && HasSameAuthority(_hostUri ?? Uri, other);
    }

    private static bool HasSameAuthority(Uri left, Uri right)
    {
        return string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase) && left.Port == right.Port;
    }

    // RFC 9111 Section 2: the primary cache key is composed of the request method and the target URI.
    // GET and HEAD must not share a key, otherwise a stored HEAD response (which has no body) could be
    // served for a subsequent GET.
    public string GetPrimaryKey(HttpMethod method)
    {
        return method.Method + " " + GetLeftPart(UriPartial.Query);
    }

    // draft-ietf-httpbis-no-vary-search Section 7: a response that declares a URL variation config can be
    // reused for any equivalent URL, so it cannot be stored under a key that contains the query. Those
    // responses get their own key, built from the URL without its query. The marker holds a space, which a
    // URI never does because Uri escapes it, so the key can never collide with that of a query-less URL.
    public string GetNoVarySearchKey(HttpMethod method)
    {
        return method.Method + " " + GetLeftPart(UriPartial.Path) + " no-vary-search";
    }

    private string GetLeftPart(UriPartial part)
    {
        var leftPart = Uri.GetLeftPart(part);
        return _origin is null ? leftPart : string.Concat(_origin, leftPart.AsSpan(Uri.GetLeftPart(UriPartial.Authority).Length));
    }
}
