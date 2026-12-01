using System.Net;
using System.Text.Json;

namespace Meziantou.Framework.Http.Caching;

internal sealed class HttpCache
{
    private readonly IHttpCacheStore _persistenceProvider;
    private readonly CacheInvalidationTracker _invalidationTracker;
    private readonly HttpCachingOptions _options;
    private readonly bool _isSharedCache;

    public HttpCache(IHttpCacheStore persistenceProvider, HttpCachingOptions options)
    {
        ArgumentNullException.ThrowIfNull(persistenceProvider);
        ArgumentNullException.ThrowIfNull(options);

        _persistenceProvider = persistenceProvider;
        _invalidationTracker = CacheInvalidationTracker.GetOrCreate(persistenceProvider);
        _options = options;
        _isSharedCache = options.IsSharedCache;
    }

    // RFC 9111 Section 2: the primary cache key is composed of the request method and the target URI.
    // GET and HEAD must not share a key, otherwise a stored HEAD response (which has no body) could be
    // served for a subsequent GET.
    internal static string ComputePrimaryKey(HttpMethod method, Uri uri)
    {
        return method.Method + " " + uri.GetLeftPart(UriPartial.Query);
    }

    // draft-ietf-httpbis-no-vary-search Section 7: a response that declares a URL variation config can be
    // reused for any equivalent URL, so it cannot be stored under a key that contains the query. Those
    // responses get their own key, built from the URL without its query. The marker holds a space, which a
    // URI never does because Uri escapes it, so the key can never collide with that of a query-less URL.
    internal static string ComputeNoVarySearchKey(HttpMethod method, Uri uri)
    {
        return method.Method + " " + uri.GetLeftPart(UriPartial.Path) + " no-vary-search";
    }

    /// <summary>Starts an operation that can store responses, except the ones of the URLs that are invalidated before it is disposed.</summary>
    /// <remarks>It must start before the lookup of the entry to revalidate, and before the request is sent.</remarks>
    public CacheInvalidationTracker.Operation BeginOperation() => _invalidationTracker.BeginOperation();

    public async ValueTask<CacheEntry?> TryGetAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri;
        if (uri is null)
            return null;

        // An entry stored under the exact target URI always matches, so it is looked up first. Section 7 of
        // the No-Vary-Search draft allows preferring it over an entry that only matches modulo its config,
        // and it keeps the cost of a cache hit to a single lookup for responses without the header.
        var exactMatch = await TryGetAsync(ComputePrimaryKey(request.Method, uri), request, uri, matchQuery: false, cancellationToken).ConfigureAwait(false);
        if (exactMatch is not null)
            return exactMatch;

        return await TryGetAsync(ComputeNoVarySearchKey(request.Method, uri), request, uri, matchQuery: true, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<CacheEntry?> TryGetAsync(string key, HttpRequestMessage request, Uri uri, bool matchQuery, CancellationToken cancellationToken)
    {
        var persistedEntries = await _persistenceProvider.GetEntriesAsync(key, cancellationToken).ConfigureAwait(false);
        if (persistedEntries.Count is 0)
            return null;

        // Find the matching entries considering Vary headers.
        // The match is decided on the persisted entry: building a CacheEntry copies the whole serialized
        // response and deserializes it to check that it is valid, and most candidates are about to be
        // rejected. Only the selected one is materialized, below.
        List<HttpCachePersistenceEntry>? candidates = null;

        foreach (var persistedEntry in persistedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Check secondary key (Vary headers) match
            if (!MatchesSecondaryKey(persistedEntry, request))
                continue;

            // draft-ietf-httpbis-no-vary-search Section 6: the entries stored under this key were kept for
            // other queries of the same path, and only answer requests for an equivalent URL.
            if (matchQuery && !MatchesQuery(persistedEntry, uri))
                continue;

            candidates ??= [];
            candidates.Add(persistedEntry);
        }

        if (candidates is null)
            return null;

        // RFC 7234 Section 4: Use most recent response by Date header
        // draft-ietf-httpbis-no-vary-search Section 7: preferring the most recent Date also makes caches
        // converge on the latest config when several of them are stored.
        if (candidates.Count > 1)
        {
            candidates.Sort(static (left, right) => right.ResponseDate.CompareTo(left.ResponseDate));
        }

        foreach (var candidate in candidates)
        {
            try
            {
                return CacheEntry.FromPersistenceEntry(candidate);
            }
            catch (JsonException)
            {
                // The stored payload is corrupted: ignore the entry and fall back to the next best match.
            }
        }

        return null;
    }

    private static bool MatchesSecondaryKey(HttpCachePersistenceEntry entry, HttpRequestMessage request)
    {
        return CacheEntrySecondaryKey.Create(entry.SecondaryKeyMatchNone, entry.SecondaryKeyHeaders).MatchRequest(request);
    }

    private static bool MatchesQuery(HttpCachePersistenceEntry entry, Uri uri)
    {
        // An entry whose config is the default one does not belong to the query-independent key, and never
        // matches. Only the queries remain to be compared: the rest of the URL is part of the storage key.
        if (entry.NoVarySearch is null)
            return false;

        var query = UrlVariationConfig.Parse(entry.NoVarySearch).NormalizeQuery(uri.Query);
        return string.Equals(query, entry.NormalizedQuery, StringComparison.Ordinal);
    }

    public async ValueTask StoreAsync(CacheInvalidationTracker.Operation operation, HttpRequestMessage request, HttpResponseMessage response, DateTimeOffset requestTime, DateTimeOffset responseTime, CancellationToken cancellationToken)
    {
        if (request.RequestUri is null)
            return;

        // RFC 7234 Section 3: Determine if response is cacheable
        if (!IsCacheable(request, response, _isSharedCache))
            return;

        // Check if response should be cached based on custom predicate
        if (_options.ShouldCacheResponse is not null && !_options.ShouldCacheResponse(response))
            return;

        // Check the announced size before reading anything. Buffering a multi-gigabyte response only to
        // discard it is a needless allocation, and serialization would grow it further. A response that
        // announces no Content-Length is bounded while it is read instead, by BoundedContentReader.
        var maximumResponseSize = _options.MaximumResponseSize;
        if (maximumResponseSize is not null && response.Content?.Headers.ContentLength > maximumResponseSize.GetValueOrDefault())
            return;

        // The size limit applies to the serialized entry, which includes headers and metadata.
        // RFC 9111 Section 5.2.2.7: a shared cache must not store the fields listed by a qualified private directive
        var excludedHeaders = _isSharedCache ? response.Headers.CacheControl?.PrivateHeaders : null;
        var entry = await CacheEntry.CreateAsync(request, response, requestTime, responseTime, maximumResponseSize, excludedHeaders, cancellationToken).ConfigureAwait(false);
        if (entry is null)
            return;

        await PersistEntryAsync(operation, request.Method, request.RequestUri, entry, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask PersistEntryAsync(CacheInvalidationTracker.Operation operation, HttpMethod method, Uri? uri, CacheEntry entry, CancellationToken cancellationToken)
    {
        if (uri is null)
            return ValueTask.CompletedTask;

        var key = ComputeStorageKey(method, uri, entry);
        return operation.WriteAsync(key, () => _persistenceProvider.SetEntryAsync(key, entry.ToPersistenceEntry(), cancellationToken));
    }

    /// <summary>Removes the entries stored under the key of <paramref name="entry"/>, its other variants included.</summary>
    public ValueTask RemoveEntriesAsync(HttpMethod method, Uri? uri, CacheEntry entry, CancellationToken cancellationToken)
    {
        if (uri is null)
            return ValueTask.CompletedTask;

        return _persistenceProvider.RemoveEntriesAsync(ComputeStorageKey(method, uri, entry), cancellationToken);
    }

    private static string ComputeStorageKey(HttpMethod method, Uri uri, CacheEntry entry)
    {
        return entry.VariationConfig.IsDefault ? ComputePrimaryKey(method, uri) : ComputeNoVarySearchKey(method, uri);
    }

    public async ValueTask InvalidateAsync(Uri? uri, CancellationToken cancellationToken)
    {
        if (uri is null)
            return;

        string[] keys =
        [
            // The primary key includes the request method, so every cacheable method must be invalidated.
            ComputePrimaryKey(HttpMethod.Get, uri),
            ComputePrimaryKey(HttpMethod.Head, uri),

            // draft-ietf-httpbis-no-vary-search Section 7: invalidating the URLs that are only equivalent modulo
            // a variation config is optional. Dropping the whole key is the conservative choice: the entries it
            // holds are keyed on the URL without its query, so the query of the invalidated URL says nothing
            // about which of them are still valid.
            ComputeNoVarySearchKey(HttpMethod.Get, uri),
            ComputeNoVarySearchKey(HttpMethod.Head, uri),
        ];

        // The requests in progress may hold a response older than the change: they must not store it after the removal.
        await _invalidationTracker.InvalidateAsync(keys, cancellationToken).ConfigureAwait(false);

        foreach (var key in keys)
        {
            await _persistenceProvider.RemoveEntriesAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsCacheable(HttpRequestMessage request, HttpResponseMessage response, bool isSharedCache)
    {
        // RFC 7234 Section 3: A cache MUST NOT store a response unless:

        // The request method is GET or HEAD (cacheable methods)
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
            return false;

        // The response status code is cacheable
        if (!IsCacheableStatusCode(response.StatusCode))
            return false;

        // RFC 9111 Section 4.1: a stored response with "Vary: *" can never be selected for any request, so
        // storing it is pure waste. This is checked before the body is read rather than after.
        var vary = response.Headers.Vary;
        if (vary.Count > 0 && vary.Contains("*"))
            return false;

        var requestCacheControl = request.Headers.CacheControl;
        var responseCacheControl = response.Headers.CacheControl;

        // no-store directive in request
        if ((requestCacheControl?.NoStore) is true)
            return false;

        // no-store directive in response
        if ((responseCacheControl?.NoStore) is true)
            return false;

        if (isSharedCache)
        {
            // RFC 9111 Section 3: a shared cache must not store a response with the unqualified private directive. The
            // qualified form only excludes the listed fields, which are removed when the response is stored.
            if (responseCacheControl?.Private is true && responseCacheControl.PrivateHeaders.Count is 0)
                return false;

            // RFC 9111 Section 3.5: a shared cache must not store the response to a request with an Authorization
            // header, unless the response explicitly allows it.
            if (request.Headers.Authorization is not null &&
                responseCacheControl?.MustRevalidate is not true &&
                responseCacheControl?.Public is not true &&
                responseCacheControl?.SharedMaxAge is null)
            {
                return false;
            }
        }

        // RFC 9111 Section 3.5: in a private cache, the restriction on responses to a request carrying an Authorization
        // header does not apply. It remains the caller's responsibility not to share one HttpClient, and therefore one
        // private cache, between users.

        // Check if the response is explicitly cacheable by this cache or is cacheable by default. s-maxage only applies
        // to shared caches, and private only makes a response storable by a private cache.
        var isExplicitlyCacheable = responseCacheControl?.MaxAge is not null ||
                                    responseCacheControl?.Public is true ||
                                    (isSharedCache ? responseCacheControl?.SharedMaxAge is not null : responseCacheControl?.Private is true);

        // Validate Expires header if present and no Cache-Control freshness
        if (!isExplicitlyCacheable && HasExpiresHeader(response))
        {
            var expires = CacheEntry.ParseExpiresHeader(response);
            var date = response.Headers.Date ?? DateTimeOffset.UtcNow;

            // If Expires is valid and in the future, it counts as explicit freshness
            if (expires.HasValue && expires.Value > date)
            {
                isExplicitlyCacheable = true;
            }
            // If Expires is expired or invalid, don't cache unless status is cacheable by default
        }

        if (!isExplicitlyCacheable && !HasDefaultCacheableStatusCode(response.StatusCode))
            return false;

        return true;
    }

    private static bool IsCacheableStatusCode(HttpStatusCode status)
    {
        // RFC 9111 Section 3: a final response can be stored, whatever its status code, when it is explicitly cacheable.
        // This cache only does so for the redirections and 500, in addition to the status codes cacheable by default.
        // 206 is excluded: the cache answers range requests from stored complete responses, and does not store
        // or combine partial ones (RFC 9111 Section 3.3 allows, but does not require, storing them).
        return HasDefaultCacheableStatusCode(status) || status is
            HttpStatusCode.Found or
            HttpStatusCode.SeeOther or
            HttpStatusCode.TemporaryRedirect or
            HttpStatusCode.InternalServerError;
    }

    private static bool HasDefaultCacheableStatusCode(HttpStatusCode status)
    {
        // RFC 9110 Section 15.1: Status codes that are cacheable by default
        return status switch
        {
            HttpStatusCode.OK => true,
            HttpStatusCode.NonAuthoritativeInformation => true,
            HttpStatusCode.NoContent => true,
            HttpStatusCode.MultipleChoices => true,
            HttpStatusCode.MovedPermanently => true,
            HttpStatusCode.PermanentRedirect => true,
            HttpStatusCode.NotFound => true,
            HttpStatusCode.MethodNotAllowed => true,
            HttpStatusCode.Gone => true,
            HttpStatusCode.RequestUriTooLong => true,
            HttpStatusCode.NotImplemented => true,
            _ => false,
        };
    }

    private static bool HasExpiresHeader(HttpResponseMessage response)
    {
        // Expires can be on content headers or response headers depending on how it was added
        return response.Content.Headers.TryGetValues("Expires", out _) ||
               response.Headers.TryGetValues("Expires", out _);
    }
}
