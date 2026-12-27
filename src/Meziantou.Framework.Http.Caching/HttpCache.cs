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

    /// <summary>Starts an operation that can store responses, except the ones of the URLs that are invalidated before it is disposed.</summary>
    /// <remarks>It must start before the lookup of the entry to revalidate, and before the request is sent.</remarks>
    public CacheInvalidationTracker.Operation BeginOperation() => _invalidationTracker.BeginOperation();

    public async ValueTask<CacheEntry?> TryGetAsync(CacheTarget target, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // An entry stored under the exact target URI always matches, so it comes first. Section 7 of
        // the No-Vary-Search draft allows preferring it over an entry that only matches modulo its config.
        string[] keys = [target.GetPrimaryKey(request.Method), target.GetNoVarySearchKey(request.Method)];

        // The store can find the entries of both keys at once, and only load the response of the selected one
        var metadata = await _persistenceProvider.GetEntriesMetadataAsync(keys, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < keys.Length; i++)
        {
            // Otherwise, the second key is only looked up when the first one has no match
            var persistedEntries = metadata is null ? await _persistenceProvider.GetEntriesAsync(keys[i], cancellationToken).ConfigureAwait(false) : metadata[i];
            foreach (var candidate in SelectCandidates(persistedEntries, target.Uri, request, matchQuery: i is 1, cancellationToken))
            {
                var persistedEntry = metadata is null ? candidate : await _persistenceProvider.GetEntryAsync(keys[i], candidate, cancellationToken).ConfigureAwait(false);
                if (persistedEntry is null)
                    continue;

                try
                {
                    return CacheEntry.FromPersistenceEntry(persistedEntry);
                }
                catch (JsonException)
                {
                    // The stored payload is corrupted: ignore the entry and fall back to the next best match.
                }
            }
        }

        return null;
    }

    /// <summary>Gets the entries that can answer the request, the best one first.</summary>
    private List<HttpCachePersistenceEntry> SelectCandidates(IReadOnlyCollection<HttpCachePersistenceEntry> persistedEntries, Uri uri, HttpRequestMessage request, bool matchQuery, CancellationToken cancellationToken)
    {
        // Find the matching entries considering Vary headers.
        // The match is decided on the persisted entry: building a CacheEntry deserializes the response to
        // check that it is valid, and most candidates are about to be rejected.
        List<HttpCachePersistenceEntry> candidates = [];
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

            candidates.Add(persistedEntry);
        }

        // RFC 7234 Section 4: Use most recent response by Date header
        // draft-ietf-httpbis-no-vary-search Section 7: preferring the most recent Date also makes caches
        // converge on the latest config when several of them are stored.
        if (candidates.Count > 1)
        {
            candidates.Sort(static (left, right) => right.ResponseDate.CompareTo(left.ResponseDate));
        }

        return candidates;
    }

    private bool MatchesSecondaryKey(HttpCachePersistenceEntry entry, HttpRequestMessage request)
    {
        // The entry can come from a cache with other options, or from a version that did not check them
        if (entry.SecondaryKeyHeaders is not null && VariesOnUnknownCredentials(request, entry.SecondaryKeyHeaders.Keys))
            return false;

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

    /// <summary>Stores the response when it can be, and replaces its content with an equivalent one when it reads it.</summary>
    /// <param name="operation">The operation, which started before the request was sent.</param>
    /// <param name="target">The target of the request that the caller sent.</param>
    /// <param name="request">The request whose headers select the variant. An inner handler that follows redirections can have changed its URL.</param>
    /// <param name="sentRequest">The request that the inner handler received, with what the inner handlers added to it.</param>
    /// <param name="response">The response.</param>
    /// <param name="supersededEntry">The stored entry that the request did not use, or <see langword="null"/> when there is none.</param>
    /// <param name="requestTime">The time at which the request was sent.</param>
    /// <param name="responseTime">The time at which the response was received.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns><see langword="false"/> when the server failed while the body was being read. Reading the content of the response throws the original exception.</returns>
    public async ValueTask<bool> StoreAsync(CacheInvalidationTracker.Operation operation, CacheTarget target, HttpRequestMessage request, HttpRequestMessage sentRequest, HttpResponseMessage response, CacheEntry? supersededEntry, DateTimeOffset requestTime, DateTimeOffset responseTime, CancellationToken cancellationToken)
    {
        if (target.GetFinalTarget(request) is not { } finalTarget)
            return true;

        var answeredKey = finalTarget.GetOtherPrimaryKey(request.Method, response.RequestMessage);
        var status = await TryStoreAsync(operation, finalTarget, request, sentRequest, response, answeredKey, requestTime, responseTime, cancellationToken).ConfigureAwait(false);

        // The caller now has a response more recent than the stored one, which must not answer the next requests. A stored response
        // replaces it, unless only the new one has No-Vary-Search: its key is another one, which is looked up last. The other status
        // codes, such as 401, 403 or 503, say nothing about the stored response, and a partial response does not replace it. Neither
        // does the response of another URL, after a redirection.
        if (supersededEntry is not null &&
            (status is StoreStatus.NotStored || (status is StoreStatus.Stored && supersededEntry.VariationConfig.IsDefault && !CacheEntry.ParseVariationConfig(response).IsDefault)) &&
            ReferenceEquals(finalTarget, target) &&
            (answeredKey is null || supersededEntry.AnsweredKey is not null) &&
            HasDefaultCacheableStatusCode(response.StatusCode))
        {
            await _persistenceProvider.RemoveEntriesAsync(ComputeStorageKey(target, request.Method, supersededEntry), cancellationToken).ConfigureAwait(false);
        }

        return status is not StoreStatus.ServerFailed;
    }

    private async ValueTask<StoreStatus> TryStoreAsync(CacheInvalidationTracker.Operation operation, CacheTarget target, HttpRequestMessage request, HttpRequestMessage sentRequest, HttpResponseMessage response, string? answeredKey, DateTimeOffset requestTime, DateTimeOffset responseTime, CancellationToken cancellationToken)
    {
        // RFC 7234 Section 3: Determine if response is cacheable
        var cacheControl = CacheControlDirectives.Parse(response.Headers);
        if (!IsCacheable(request, response, cacheControl, HasAuthorization(sentRequest, response), responseTime))
            return StoreStatus.NotStored;

        // Check if response should be cached based on custom predicate
        if (_options.ShouldCacheResponse is not null && !_options.ShouldCacheResponse(response))
            return StoreStatus.NotStored;

        // The body is read before the response is returned, so nothing is read when the entry would be useless
        var entry = CacheEntry.Create(request, response, cacheControl, requestTime, responseTime);
        if (!entry.IsReusable(_isSharedCache))
            return StoreStatus.NotStored;

        // Check the announced size before reading anything. Buffering a multi-gigabyte response only to
        // discard it is a needless allocation. A response that
        // announces no Content-Length is bounded while it is read instead, by BoundedContentReader.
        var maximumResponseSize = _options.MaximumResponseSize;
        if (maximumResponseSize is not null && response.Content.Headers.ContentLength > maximumResponseSize.GetValueOrDefault())
            return StoreStatus.NotStored;

        // Not ReadAsByteArrayAsync, even without a limit: it throws when the Content-Length header is over int.MaxValue,
        // which the response to a HEAD request for a large resource has with an empty body
        var body = await BoundedContentReader.ReadAsync(response, maximumResponseSize ?? long.MaxValue, cancellationToken).ConfigureAwait(false);
        if (body.Status is not BodyReadStatus.Complete)
            return body.Status is BodyReadStatus.Failed ? StoreStatus.ServerFailed : StoreStatus.NotStored;

        // The size limit applies to the serialized entry, which includes headers and metadata.
        // RFC 9111 Section 5.2.2.7: a shared cache must not store the fields listed by a qualified private directive
        var excludedHeaders = _isSharedCache ? cacheControl?.PrivateHeaders : null;
        if (!entry.TrySetResponse(response, body.Body, maximumResponseSize, excludedHeaders, answeredKey))
            return StoreStatus.NotStored;

        await PersistEntryAsync(operation, target, request.Method, entry, cancellationToken).ConfigureAwait(false);
        return StoreStatus.Stored;
    }

    /// <summary>Updates the entry from the <c>304</c> response to <paramref name="request"/>, which was sent as <paramref name="sentRequest"/>, without writing it to the store.</summary>
    public CacheEntryUpdate UpdateEntry(HttpRequestMessage request, HttpRequestMessage sentRequest, CacheEntry entry, HttpResponseMessage validationResponse, DateTimeOffset requestTime, DateTimeOffset responseTime)
    {
        var previousSecondaryKey = entry.SecondaryKey;
        var hasAuthorization = HasAuthorization(sentRequest, validationResponse);
        var isStorable = entry.UpdateFromValidationResponse(request, validationResponse, requestTime, responseTime, _isSharedCache, (response, cacheControl) => AllowsStoring(request, response, cacheControl, hasAuthorization));
        return new CacheEntryUpdate(isStorable, HasNewVariant: !previousSecondaryKey.Equals(entry.SecondaryKey));
    }

    /// <summary>Writes an entry updated by <see cref="UpdateEntry"/> to the store, or removes it when it cannot be stored any more.</summary>
    public async ValueTask WriteUpdatedEntryAsync(CacheInvalidationTracker.Operation operation, CacheTarget target, HttpMethod method, CacheEntry entry, CacheEntryUpdate update, CancellationToken cancellationToken)
    {
        // The entry would stay under its previous variant next to the new one. A store can only remove all the variants of a key,
        // and the other ones were stored with the previous Vary header too, so they may answer the wrong requests as well.
        if (!update.IsStorable || update.HasNewVariant)
        {
            await _persistenceProvider.RemoveEntriesAsync(ComputeStorageKey(target, method, entry), cancellationToken).ConfigureAwait(false);
        }

        if (update.IsStorable)
        {
            await PersistEntryAsync(operation, target, method, entry, cancellationToken).ConfigureAwait(false);
        }
    }

    private ValueTask PersistEntryAsync(CacheInvalidationTracker.Operation operation, CacheTarget target, HttpMethod method, CacheEntry entry, CancellationToken cancellationToken)
    {
        var key = ComputeStorageKey(target, method, entry);
        return operation.WriteAsync(key, () => _persistenceProvider.SetEntryAsync(key, entry.ToPersistenceEntry(), cancellationToken));
    }

    private static string ComputeStorageKey(CacheTarget target, HttpMethod method, CacheEntry entry)
    {
        return entry.VariationConfig.IsDefault ? target.GetPrimaryKey(method) : target.GetNoVarySearchKey(method);
    }

    public async ValueTask InvalidateAsync(CacheTarget target, CancellationToken cancellationToken)
    {
        string[] keys =
        [
            // The primary key includes the request method, so every cacheable method must be invalidated.
            target.GetPrimaryKey(HttpMethod.Get),
            target.GetPrimaryKey(HttpMethod.Head),

            // draft-ietf-httpbis-no-vary-search Section 7: invalidating the URLs that are only equivalent modulo
            // a variation config is optional. Dropping the whole key is the conservative choice: the entries it
            // holds are keyed on the URL without its query, so the query of the invalidated URL says nothing
            // about which of them are still valid.
            target.GetNoVarySearchKey(HttpMethod.Get),
            target.GetNoVarySearchKey(HttpMethod.Head),
        ];

        // The requests in progress may hold a response older than the change: they must not store it after the removal.
        await _invalidationTracker.InvalidateAsync(keys, cancellationToken).ConfigureAwait(false);

        foreach (var key in keys)
        {
            await _persistenceProvider.RemoveEntriesAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Indicates whether the server received an <c>Authorization</c> header, which an inner handler may have added to the message it received or to its own.</summary>
    private static bool HasAuthorization(HttpRequestMessage sentRequest, HttpResponseMessage response)
    {
        return sentRequest.Headers.NonValidated.Contains("Authorization") || response.RequestMessage?.Headers.NonValidated.Contains("Authorization") is true;
    }

    /// <summary>Indicates whether the server and the options let the cache keep the response, whatever its status code and its freshness.</summary>
    private bool AllowsStoring(HttpRequestMessage request, HttpResponseMessage response, CacheControlDirectives? cacheControl, bool hasAuthorization)
    {
        // RFC 9111 Section 4.1: a stored response with "Vary: *" can never be selected for any request, so
        // storing it is pure waste. When the header cannot be read, what the response depends on is unknown.
        var vary = VaryFieldNames.Parse(response.Headers);
        if (vary.MatchesNone || VariesOnUnknownCredentials(request, vary.Names))
            return false;

        // A header without any readable directive may be an attempt to prevent the response from being stored
        if (cacheControl is not null && (cacheControl.NoStore || cacheControl.IsUnreadable))
            return false;

        if (_isSharedCache)
        {
            // RFC 9111 Section 3: a shared cache must not store a response with the unqualified private directive. The
            // qualified form only excludes the listed fields, which are removed when the response is stored.
            if (cacheControl?.IsUnqualifiedPrivate is true)
                return false;

            // RFC 9111 Section 3.5: a shared cache must not store the response to a request with an Authorization
            // header, unless the response explicitly allows it.
            if (hasAuthorization && cacheControl?.AllowsStoringAuthorizedResponse is not true)
                return false;

            // RFC 9111 Section 7.3: Set-Cookie does not prevent a cache from storing the response, but the cookie, and often the
            // body, are for the user who sent the request. With private="Set-Cookie", the server says that the rest of the
            // response is for everyone: it is stored without the cookie.
            if (response.Headers.NonValidated.Contains("Set-Cookie") && cacheControl?.PrivateHeaders.Contains("Set-Cookie", StringComparer.OrdinalIgnoreCase) is not true)
                return false;
        }

        // RFC 9111 Section 3.5: in a private cache, the restriction on responses to a request carrying an Authorization
        // header does not apply. It remains the caller's responsibility not to share one HttpClient, and therefore one
        // private cache, between users.
        return true;
    }

    /// <summary>
    /// Indicates whether the response depends on credentials that the request message does not have. An inner handler may have sent
    /// some: the cookies of a <see cref="CookieContainer"/> and the headers computed from <see cref="ICredentials"/> are not added
    /// to the message, so the cache cannot tell the users apart.
    /// </summary>
    private bool VariesOnUnknownCredentials(HttpRequestMessage request, IEnumerable<string> vary)
    {
        if (_options.AllowVaryOnAbsentCredentials)
            return false;

        foreach (var name in vary)
        {
            if ((string.Equals(name, "Cookie", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(name, "Proxy-Authorization", StringComparison.OrdinalIgnoreCase)) &&
                !request.Headers.Contains(name))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsCacheable(HttpRequestMessage request, HttpResponseMessage response, CacheControlDirectives? cacheControl, bool hasAuthorization, DateTimeOffset responseTime)
    {
        // RFC 7234 Section 3: A cache MUST NOT store a response unless:

        // The request method is GET or HEAD (cacheable methods)
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
            return false;

        // The response status code is cacheable
        if (!IsCacheableStatusCode(response.StatusCode))
            return false;

        // no-store directive in request
        if (CacheControlDirectives.Parse(request.Headers) is { } requestCacheControl && (requestCacheControl.NoStore || requestCacheControl.IsUnreadable))
            return false;

        if (!AllowsStoring(request, response, cacheControl, hasAuthorization))
            return false;

        if (IsEndlessStream(response))
            return false;

        // Check if the response is explicitly cacheable by this cache or is cacheable by default. s-maxage only applies
        // to shared caches, and private only makes a response storable by a private cache.
        var isExplicitlyCacheable = cacheControl?.MaxAge is not null ||
                                    cacheControl?.Public is true ||
                                    (_isSharedCache ? cacheControl?.SharedMaxAge is not null : cacheControl?.Private is true);

        // If Expires is valid and in the future, it counts as explicit freshness. Otherwise, don't cache unless status is
        // cacheable by default.
        if (!isExplicitlyCacheable && CacheEntry.ParseExpiresHeader(response) is { } expires && expires > (response.Headers.Date ?? responseTime))
        {
            isExplicitlyCacheable = true;
        }

        return isExplicitlyCacheable || HasDefaultCacheableStatusCode(response.StatusCode);
    }

    /// <summary>Indicates whether the server pushes the body for as long as the connection is open. Reading it to store it would never complete.</summary>
    private static bool IsEndlessStream(HttpResponseMessage response)
    {
        if (!response.Content.Headers.NonValidated.TryGetValues("Content-Type", out var values))
            return false;

        var contentType = values.ToString().AsSpan();
        var parametersIndex = contentType.IndexOf(';');
        var mediaType = (parametersIndex < 0 ? contentType : contentType[..parametersIndex]).Trim();
        return mediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase) ||
               mediaType.Equals("multipart/x-mixed-replace", StringComparison.OrdinalIgnoreCase);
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
}
