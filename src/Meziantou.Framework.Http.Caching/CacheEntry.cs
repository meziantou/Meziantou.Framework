using System.Net.Http.Headers;

namespace Meziantou.Framework.Http.Caching;

internal sealed class CacheEntry
{
    private CacheEntry(byte[] serializedResponse)
    {
        SerializedResponse = serializedResponse;
    }

    /// <summary>Creates an entry, or returns <see langword="null"/> when the response exceeds <paramref name="maximumSize"/>.</summary>
    public static Task<CacheEntry?> CreateAsync(HttpRequestMessage request, HttpResponseMessage response,
        DateTimeOffset requestTime, DateTimeOffset responseTime, long? maximumSize, CancellationToken cancellationToken)
    {
        return CreateAsync(request, response, requestTime, responseTime, maximumSize, excludedHeaders: null, cancellationToken);
    }

    /// <summary>Creates an entry without the <paramref name="excludedHeaders"/>, or returns <see langword="null"/> when the response exceeds <paramref name="maximumSize"/>.</summary>
    public static async Task<CacheEntry?> CreateAsync(HttpRequestMessage request, HttpResponseMessage response,
        DateTimeOffset requestTime, DateTimeOffset responseTime, long? maximumSize, ICollection<string>? excludedHeaders, CancellationToken cancellationToken)
    {
        var serializedResponse = await ResponseSerializer.SerializeAsync(response, maximumSize, excludedHeaders, cancellationToken).ConfigureAwait(false);
        if (serializedResponse is null)
            return null;

        var entry = new CacheEntry(serializedResponse)
        {
            RequestTime = requestTime,
            ResponseTime = responseTime,
        };

        // Parse Date header or use response time
        entry.ResponseDate = response.Headers.Date ?? responseTime;

        // Parse Age header if present
        entry.AgeValue = response.Headers.Age ?? TimeSpan.Zero;

        // Parse cache control directives
        var cacheControl = response.Headers.CacheControl;
        if (cacheControl is not null)
        {
            entry.MaxAge = cacheControl.MaxAge;
            entry.SharedMaxAge = cacheControl.SharedMaxAge;
            entry.MustRevalidate = cacheControl.MustRevalidate;
            entry.ProxyRevalidate = cacheControl.ProxyRevalidate;
            entry.ResponseNoCache = cacheControl.NoCache;
            entry.Public = cacheControl.Public;
            entry.Private = cacheControl.Private;
            entry.NoTransform = cacheControl.NoTransform;

            // RFC 8246: Parse immutable directive
            entry.Immutable = HasImmutableDirective(cacheControl);

            // RFC 5861: Parse stale-if-error directive
            entry.StaleIfError = ParseStaleIfErrorDirective(cacheControl);
        }

        // Parse Expires header
        entry.Expires = ParseExpiresHeader(response);

        // Parse validators
        entry.ETag = response.Headers.ETag?.ToString();

        // RFC 7232: Last-Modified can be in content headers or response headers
        // For 204 No Content responses, it will be in response headers
        entry.LastModified = response.Content.Headers.LastModified;
        if (entry.LastModified is null && response.Headers.TryGetValues("Last-Modified", out var lastModifiedValues))
        {
            var lastModifiedValue = lastModifiedValues.FirstOrDefault();
            if (lastModifiedValue is not null && DateTimeOffset.TryParse(lastModifiedValue, CultureInfo.InvariantCulture, out var parsedDate))
            {
                entry.LastModified = parsedDate;
            }
        }

        // Handle Vary header for secondary key
        entry.SecondaryKey = BuildSecondaryKey(request, response);

        // draft-ietf-httpbis-no-vary-search Section 5.2
        entry.VariationConfig = ParseVariationConfig(response);
        if (!entry.VariationConfig.IsDefault)
        {
            entry.NormalizedQuery = entry.VariationConfig.NormalizeQuery(request.RequestUri?.Query ?? string.Empty);
        }

        return entry;
    }

    private static UrlVariationConfig ParseVariationConfig(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("No-Vary-Search", out var values))
            return UrlVariationConfig.Default;

        // RFC 8941 Section 4.2: the field lines of a dictionary field combine into a single value
        return UrlVariationConfig.Parse(string.Join(", ", values));
    }

    private static bool HasImmutableDirective(CacheControlHeaderValue cacheControl)
    {
        // RFC 8246: Check for immutable directive in cache-control extensions
        if (cacheControl.Extensions is null)
            return false;

        foreach (var extension in cacheControl.Extensions)
        {
            if (string.Equals(extension.Name, "immutable", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static TimeSpan? ParseStaleIfErrorDirective(CacheControlHeaderValue cacheControl)
    {
        // RFC 5861: Check for stale-if-error directive in cache-control extensions
        if (cacheControl.Extensions is null)
            return null;

        foreach (var extension in cacheControl.Extensions)
        {
            if (string.Equals(extension.Name, "stale-if-error", StringComparison.OrdinalIgnoreCase))
            {
                if (extension.Value is not null && int.TryParse(extension.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                {
                    return TimeSpan.FromSeconds(seconds);
                }
            }
        }

        return null;
    }

    internal static DateTimeOffset? ParseExpiresHeader(HttpResponseMessage response)
    {
        if (!response.Content.Headers.TryGetValues("Expires", out var values))
        {
            if (!response.Headers.TryGetValues("Expires", out values))
                return null;
        }

        var expiresValue = values.FirstOrDefault();
        if (string.IsNullOrEmpty(expiresValue))
            return null;

        // RFC 7234 Section 5.3: Invalid dates (including "0") are treated as past
        if (expiresValue is "0" or "-1")
            return DateTimeOffset.MinValue;

        // RFC 7231 Section 7.1.1.1: Try RFC 1123 format first (preferred)
        if (DateTimeOffset.TryParseExact(expiresValue, "R", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
            return result;

        // RFC 7231: Try RFC 850 format (obsolete but still used)
        // Format: Sunday, 06-Nov-94 08:49:37 GMT
        if (DateTimeOffset.TryParseExact(expiresValue, "dddd, dd-MMM-yy HH:mm:ss 'GMT'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result))
            return result;

        // Try without GMT suffix in case it was already parsed
        if (DateTimeOffset.TryParseExact(expiresValue, "dddd, dd-MMM-yy HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result))
            return result;

        // RFC 7231: Try asctime format (obsolete but still used)
        // Format: Sun Nov  6 08:49:37 1994
        if (DateTimeOffset.TryParseExact(expiresValue, "ddd MMM  d HH:mm:ss yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result))
            return result;

        // Also try single-digit day format for asctime
        if (DateTimeOffset.TryParseExact(expiresValue, "ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result))
            return result;

        // Try general parsing as fallback
        if (DateTimeOffset.TryParse(expiresValue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result))
            return result;

        return DateTimeOffset.MinValue; // Invalid date treated as expired
    }

    private static CacheEntrySecondaryKey BuildSecondaryKey(HttpRequestMessage request, HttpResponseMessage response)
    {
        var varyHeaders = response.Headers.Vary;
        if (varyHeaders is null || varyHeaders.Count is 0)
            return CacheEntrySecondaryKey.MatchAll;

        var secondaryKey = new CacheEntrySecondaryKey();
        foreach (var headerName in varyHeaders)
        {
            // RFC 7234 Section 4.1: Vary: * always fails to match
            if (headerName is "*")
                return CacheEntrySecondaryKey.MatchNone;

            if (request.Headers.TryGetValues(headerName, out var values))
            {
                // Values can only be reordered when their field specification says that ordering does not
                // affect semantics. A generic Vary implementation must preserve the received order.
                foreach (var value in values)
                {
                    secondaryKey.Add(headerName, value);
                }
            }
            else
            {
                // RFC 9111 Section 4.1: the field being absent is part of the key, not the absence of a key.
                secondaryKey.AddAbsent(headerName);
            }
        }

        return secondaryKey;
    }

    public CacheEntrySecondaryKey SecondaryKey { get; private set; }

    /// <summary>Gets the <c>No-Vary-Search</c> config declared by the stored response.</summary>
    /// <remarks>
    /// The config decides the storage key, which cannot be rewritten afterwards, so it is captured when the
    /// response is stored and is not updated from a later 304 response.
    /// </remarks>
    public UrlVariationConfig VariationConfig { get; private set; } = UrlVariationConfig.Default;

    /// <summary>Gets the query of the request the response was stored for, canonicalized with <see cref="VariationConfig"/>.</summary>
    /// <remarks>Only set for a non-default config: otherwise the query is already part of the primary key.</remarks>
    public string? NormalizedQuery { get; private set; }

    public DateTimeOffset RequestTime { get; private set; }
    public DateTimeOffset ResponseTime { get; private set; }
    public DateTimeOffset ResponseDate { get; private set; }
    public TimeSpan AgeValue { get; private set; }
    public TimeSpan? MaxAge { get; private set; }
    public TimeSpan? SharedMaxAge { get; private set; }
    public DateTimeOffset? Expires { get; private set; }
    public bool MustRevalidate { get; private set; }
    public bool ProxyRevalidate { get; private set; }
    public bool ResponseNoCache { get; private set; }
    public bool Public { get; private set; }
    public bool Private { get; private set; }
    public bool NoTransform { get; private set; }
    public bool Immutable { get; private set; }

    // RFC 5861: stale-if-error directive
    public TimeSpan? StaleIfError { get; private set; }

    // Validators for conditional requests
    public string? ETag { get; private set; }
    public DateTimeOffset? LastModified { get; private set; }

    // The payload decoded by FromPersistenceEntry to check that it is valid. The first response built from the entry takes
    // it instead of decoding the payload again. It is used only once, so that no two responses share a body array.
    private SerializedResponseMessage? _decodedResponse;

    public byte[] SerializedResponse
    {
        get;
        private set
        {
            field = value;
            _decodedResponse = null;
        }
    }

    /// <summary>Builds a new response from the stored one, and returns its body in <paramref name="content"/>.</summary>
    public HttpResponseMessage CreateResponse(out byte[]? content)
    {
        var decodedResponse = _decodedResponse;
        if (decodedResponse is not null)
        {
            _decodedResponse = null;
            return ResponseSerializer.Deserialize(decodedResponse, out content);
        }

        return ResponseSerializer.Deserialize(SerializedResponse, out content);
    }

    public HttpCachePersistenceEntry ToPersistenceEntry()
    {
        return new HttpCachePersistenceEntry
        {
            SecondaryKeyMatchNone = SecondaryKey.IsMatchNone,
            SecondaryKeyHeaders = SecondaryKey.Headers is null ? null : new Dictionary<string, string>(SecondaryKey.Headers, StringComparer.OrdinalIgnoreCase),
            NoVarySearch = VariationConfig.IsDefault ? null : VariationConfig.ToHeaderValue(),
            NormalizedQuery = NormalizedQuery,
            RequestTime = RequestTime,
            ResponseTime = ResponseTime,
            ResponseDate = ResponseDate,
            AgeValue = AgeValue,
            MaxAge = MaxAge,
            SharedMaxAge = SharedMaxAge,
            Expires = Expires,
            MustRevalidate = MustRevalidate,
            ProxyRevalidate = ProxyRevalidate,
            ResponseNoCache = ResponseNoCache,
            Public = Public,
            Private = Private,
            NoTransform = NoTransform,
            Immutable = Immutable,
            StaleIfError = StaleIfError,
            ETag = ETag,
            LastModified = LastModified,
            SerializedResponse = SerializedResponse,
        };
    }

    public static CacheEntry FromPersistenceEntry(HttpCachePersistenceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var serializedResponse = entry.SerializedResponse.ToArray();
        var decodedResponse = ResponseSerializer.DeserializeValidated(serializedResponse);

        var cacheEntry = new CacheEntry(serializedResponse)
        {
            _decodedResponse = decodedResponse,
            SecondaryKey = CacheEntrySecondaryKey.Create(entry.SecondaryKeyMatchNone, entry.SecondaryKeyHeaders),
            VariationConfig = UrlVariationConfig.Parse(entry.NoVarySearch),
            NormalizedQuery = entry.NormalizedQuery,
            RequestTime = entry.RequestTime,
            ResponseTime = entry.ResponseTime,
            ResponseDate = entry.ResponseDate,
            AgeValue = entry.AgeValue,
            MaxAge = entry.MaxAge,
            SharedMaxAge = entry.SharedMaxAge,
            Expires = entry.Expires,
            MustRevalidate = entry.MustRevalidate,
            ProxyRevalidate = entry.ProxyRevalidate,
            ResponseNoCache = entry.ResponseNoCache,
            Public = entry.Public,
            Private = entry.Private,
            NoTransform = entry.NoTransform,
            Immutable = entry.Immutable,
            StaleIfError = entry.StaleIfError,
            ETag = entry.ETag,
            LastModified = entry.LastModified,
        };

        return cacheEntry;
    }

    /// <summary>Indicates whether an entry stored under a query-independent key can answer a request for <paramref name="uri"/>.</summary>
    /// <remarks>
    /// draft-ietf-httpbis-no-vary-search Section 6: the scheme, host, port, and path are already part of the
    /// storage key, so only the queries remain to be compared. An entry whose config is the default one does
    /// not belong to that key, and never matches.
    /// </remarks>
    public bool MatchesQuery(Uri uri)
    {
        if (VariationConfig.IsDefault)
            return false;

        return string.Equals(VariationConfig.NormalizeQuery(uri.Query), NormalizedQuery, StringComparison.Ordinal);
    }

    /// <summary>Calculates the freshness lifetime of a private cache per RFC 9111 Section 4.2.1.</summary>
    public TimeSpan FreshnessLifetime => GetFreshnessLifetime(isSharedCache: false);

    /// <summary>Calculates the freshness lifetime per RFC 9111 Section 4.2.1.</summary>
    public TimeSpan GetFreshnessLifetime(bool isSharedCache) => CacheFreshness.GetFreshnessLifetime(SharedMaxAge, MaxAge, Expires, ResponseDate, LastModified, isSharedCache);

    /// <summary>Gets whether heuristic expiration was used to calculate the freshness lifetime.</summary>
    public bool UsesHeuristicExpiration(bool isSharedCache)
    {
        // RFC 9111 Section 4.2.2: heuristic expiration is used when there is no explicit expiration (no max-age, no
        // Expires, and no s-maxage for a shared cache) but Last-Modified is present
        if (isSharedCache && SharedMaxAge.HasValue)
            return false;

        return !MaxAge.HasValue && !Expires.HasValue && LastModified.HasValue;
    }

    /// <summary>Gets whether the entry must not be served stale without a successful revalidation.</summary>
    /// <remarks>
    /// RFC 9111 Section 5.2.2.2: <c>must-revalidate</c>. Sections 5.2.2.8 and 5.2.2.10: <c>proxy-revalidate</c> and
    /// <c>s-maxage</c> have the same meaning for a shared cache, and none for a private one.
    /// </remarks>
    public bool MustRevalidateWhenStale(bool isSharedCache)
    {
        return MustRevalidate || (isSharedCache && (ProxyRevalidate || SharedMaxAge.HasValue));
    }

    /// <summary>Calculates the current age per RFC 7234 Section 4.2.3.</summary>
    public TimeSpan CalculateCurrentAge(DateTimeOffset now)
    {
        return CacheFreshness.GetCurrentAge(RequestTime, ResponseTime, ResponseDate, AgeValue, now);
    }

    /// <summary>Updates this cache entry from a 304 Not Modified validation response.</summary>
    /// <returns>
    /// <see langword="false"/> when the updated response has the unqualified <c>private</c> directive and
    /// <paramref name="isSharedCache"/> is set: a shared cache must not store it any more.
    /// </returns>
    /// <remarks>
    /// RFC 9111 Section 5.2.2.7: for a shared cache, the fields listed by a qualified <c>private</c> directive of the updated
    /// response (whether it comes from the 304 or was already stored) are not stored.
    /// </remarks>
    public async ValueTask<bool> UpdateFromValidationResponse(HttpResponseMessage validationResponse, DateTimeOffset requestTime, DateTimeOffset responseTime, bool isSharedCache, CancellationToken cancellationToken)
    {
        // RFC 7234 Section 4.3.4: Update metadata from 304 response

        // Update cache control if provided.
        // RFC 7234 Section 4.3.4: the 304 replaces the stored Cache-Control header, so every directive
        // derived from it is re-read from the new value. A directive missing from it is gone, not retained:
        // a server that stops sending `immutable` or `stale-if-error` has to be able to take that back.
        // A 304 that carries no Cache-Control at all leaves the stored directives untouched.
        var cacheControl = validationResponse.Headers.CacheControl;
        var updatedMaxAge = false;
        if (cacheControl is not null)
        {
            updatedMaxAge = cacheControl.MaxAge != MaxAge || cacheControl.SharedMaxAge != SharedMaxAge;

            MaxAge = cacheControl.MaxAge;
            SharedMaxAge = cacheControl.SharedMaxAge;
            MustRevalidate = cacheControl.MustRevalidate;
            ProxyRevalidate = cacheControl.ProxyRevalidate;
            ResponseNoCache = cacheControl.NoCache;
            Public = cacheControl.Public;
            Private = cacheControl.Private;
            NoTransform = cacheControl.NoTransform;
            Immutable = HasImmutableDirective(cacheControl);
            StaleIfError = ParseStaleIfErrorDirective(cacheControl);
        }

        // If the 304 response provides a new max-age, treat it as a fresh revalidation
        // and update the timing. Otherwise, preserve original timing so age continues to accumulate.
        if (updatedMaxAge || validationResponse.Headers.Date is not null)
        {
            RequestTime = requestTime;
            ResponseTime = responseTime;
            ResponseDate = validationResponse.Headers.Date ?? responseTime;
            AgeValue = validationResponse.Headers.Age ?? TimeSpan.Zero;
        }

        // Update validators if provided
        if (validationResponse.Headers.ETag is not null)
        {
            ETag = validationResponse.Headers.ETag.ToString();
        }

        // RFC 7232: Last-Modified can be in content headers or response headers
        if (validationResponse.Content.Headers.LastModified is not null)
        {
            LastModified = validationResponse.Content.Headers.LastModified;
        }
        else if (validationResponse.Headers.TryGetValues("Last-Modified", out var lastModifiedValues))
        {
            var lastModifiedValue = lastModifiedValues.FirstOrDefault();
            if (lastModifiedValue is not null && DateTimeOffset.TryParse(lastModifiedValue, CultureInfo.InvariantCulture, out var parsedDate))
            {
                LastModified = parsedDate;
            }
        }

        // Update Expires if provided
        var newExpires = ParseExpiresHeader(validationResponse);
        if (newExpires is not null)
        {
            Expires = newExpires;
        }

        // RFC 9111 Section 4.3.4: Update stored response headers with headers from 304 response.
        return await UpdateSerializedResponseHeaders(validationResponse, isSharedCache, cancellationToken);
    }

    private async ValueTask<bool> UpdateSerializedResponseHeaders(HttpResponseMessage validationResponse, bool isSharedCache, CancellationToken cancellationToken)
    {
        // Deserialize the stored response
        var storedResponse = CreateResponse(out _);

        // RFC 9111 Section 3.2: every response field supplied by the 304 replaces the stored value,
        // except Content-Length. Age is regenerated when the cached response is returned.
        var headersToUpdate = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in validationResponse.Headers)
        {
            if (string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(header.Key, "Age", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            headersToUpdate[header.Key] = header.Value.ToArray();
        }

        foreach (var header in validationResponse.Content.Headers)
        {
            if (string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(header.Key, "Age", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            headersToUpdate[header.Key] = header.Value.ToArray();
        }

        // Update existing headers in the stored response while preserving order
        // First, update headers that exist in both
        var existingHeaders = storedResponse.Headers.ToList();
        foreach (var header in existingHeaders)
        {
            if (headersToUpdate.TryGetValue(header.Key, out var newValue))
            {
                storedResponse.Headers.Remove(header.Key);
                storedResponse.Headers.TryAddWithoutValidation(header.Key, newValue);
                headersToUpdate.Remove(header.Key);
            }
        }

        // Update existing content headers
        if (storedResponse.Content?.Headers is not null)
        {
            var existingContentHeaders = storedResponse.Content.Headers.ToList();
            foreach (var header in existingContentHeaders)
            {
                if (headersToUpdate.TryGetValue(header.Key, out var newValue))
                {
                    storedResponse.Content.Headers.Remove(header.Key);
                    storedResponse.Content.Headers.TryAddWithoutValidation(header.Key, newValue);
                    headersToUpdate.Remove(header.Key);
                }
            }
        }

        // Add any new headers from the validation response
        foreach (var kvp in headersToUpdate)
        {
            // Try adding to response headers first, then content headers if that fails
            if (storedResponse.Content is not null && !storedResponse.Headers.TryAddWithoutValidation(kvp.Key, kvp.Value))
            {
                storedResponse.Content.Headers.TryAddWithoutValidation(kvp.Key, kvp.Value);
            }
        }

        // Remove Age header as it's calculated dynamically in CreateCachedResponse
        storedResponse.Headers.Remove("Age");

        // The directives of the merged response decide what a shared cache can keep: a 304 without Cache-Control
        // leaves the stored one in place, while its other fields are still added.
        var mergedCacheControl = storedResponse.Headers.CacheControl;
        // A response that became unqualified private is not stored any more, but still answers the current request with
        // all the updated headers, so none is excluded.
        var isStorable = !(isSharedCache && mergedCacheControl?.Private is true && mergedCacheControl.PrivateHeaders.Count is 0);

        // Re-serialize the updated response
        var excludedHeaders = isSharedCache && isStorable ? mergedCacheControl?.PrivateHeaders : null;
        SerializedResponse = (await ResponseSerializer.SerializeAsync(storedResponse, maximumSize: null, excludedHeaders, cancellationToken))!;

        storedResponse.Dispose();
        return isStorable;
    }
}
