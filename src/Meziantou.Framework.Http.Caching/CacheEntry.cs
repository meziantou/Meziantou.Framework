using System.Net.Http.Headers;

namespace Meziantou.Framework.Http.Caching;

internal sealed class CacheEntry
{
    // The response, or null until TrySetResponse is called
    private SerializedResponseMessage? _message;

    // The serialized form of _message, computed when it is needed: most of the entries are only read
    private ReadOnlyMemory<byte>? _payload;

    private CacheEntry()
    {
    }

    /// <summary>Creates an entry from the headers of a response. Its body is not read: see <see cref="TrySetResponse"/>.</summary>
    public static CacheEntry Create(HttpRequestMessage request, HttpResponseMessage response, CacheControlDirectives? cacheControl, DateTimeOffset requestTime, DateTimeOffset responseTime)
    {
        var entry = new CacheEntry
        {
            SecondaryKey = BuildSecondaryKey(request, response),
        };

        entry.SetTimes(response, requestTime, responseTime);
        if (cacheControl is not null)
        {
            entry.SetDirectives(cacheControl);
        }

        // Parse Expires header
        entry.Expires = ParseExpiresHeader(response);

        // Parse validators
        entry.ETag = response.Headers.ETag?.ToString();
        entry.LastModified = GetLastModified(response);

        // draft-ietf-httpbis-no-vary-search Section 5.2
        entry.VariationConfig = ParseVariationConfig(response);
        if (!entry.VariationConfig.IsDefault)
        {
            entry.NormalizedQuery = entry.VariationConfig.NormalizeQuery(request.RequestUri?.Query ?? string.Empty);
        }

        return entry;
    }

    /// <summary>Sets the stored response, without the <paramref name="excludedHeaders"/>, or returns <see langword="false"/> when the payload exceeds <paramref name="maximumSize"/>.</summary>
    public bool TrySetResponse(HttpResponseMessage response, ReadOnlyMemory<byte> body, long? maximumSize, IReadOnlyCollection<string>? excludedHeaders, string? answeredKey)
    {
        var message = ResponseSerializer.CreateMessage(response, body, excludedHeaders);
        message.AnsweredKey = answeredKey;
        if (ResponseSerializer.Serialize(message, maximumSize) is not { } payload)
            return false;

        _message = message;
        _payload = payload;
        return true;
    }

    private SerializedResponseMessage Message => _message ?? throw new InvalidOperationException("The entry has no response");

    private void SetTimes(HttpResponseMessage response, DateTimeOffset requestTime, DateTimeOffset responseTime)
    {
        RequestTime = requestTime;
        ResponseTime = responseTime;

        // RFC 9110 Section 6.6.1: a recipient that receives a response without a Date uses the time at which it received it
        ResponseDate = response.Headers.Date ?? responseTime;
        AgeValue = GetAge(response);
    }

    private static TimeSpan GetAge(HttpResponseMessage response)
    {
        if (response.Headers.Age is { } age)
            return age;

        // .NET does not parse the values that do not fit in an Int32: RFC 9111 Section 1.2.2 replaces them with the maximum
        if (response.Headers.NonValidated.TryGetValues("Age", out var values) && CacheControlDirectives.ParseDeltaSeconds(values.ToString()) is { } largeAge)
            return largeAge;

        return TimeSpan.Zero;
    }

    private void SetDirectives(CacheControlDirectives cacheControl)
    {
        MaxAge = cacheControl.MaxAge;
        SharedMaxAge = cacheControl.SharedMaxAge;
        MustRevalidate = cacheControl.MustRevalidate;
        ProxyRevalidate = cacheControl.ProxyRevalidate;
        ResponseNoCache = cacheControl.NoCache;
        Public = cacheControl.Public;
        Private = cacheControl.Private;
        NoTransform = cacheControl.NoTransform;
        Immutable = cacheControl.Immutable;
        StaleIfError = cacheControl.StaleIfError;
    }

    internal static DateTimeOffset? GetLastModified(HttpResponseMessage response)
    {
        if (response.Content.Headers.LastModified is { } lastModified)
            return lastModified;

        // For the responses without content, such as 204 or 304, the header can be in the response headers
        if (response.Headers.TryGetValues("Last-Modified", out var values) &&
            values.FirstOrDefault() is { } value &&
            DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, out var date))
        {
            return date;
        }

        return null;
    }

    internal static UrlVariationConfig ParseVariationConfig(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("No-Vary-Search", out var values))
            return UrlVariationConfig.Default;

        // RFC 8941 Section 4.2: the field lines of a dictionary field combine into a single value
        return UrlVariationConfig.Parse(string.Join(", ", values));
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
        // RFC 9111 Section 4.1: Vary: * always fails to match
        var vary = VaryFieldNames.Parse(response.Headers);
        if (vary.MatchesNone)
            return CacheEntrySecondaryKey.MatchNone;

        if (vary.Names.Count is 0)
            return CacheEntrySecondaryKey.MatchAll;

        var secondaryKey = new CacheEntrySecondaryKey();
        foreach (var headerName in vary.Names)
        {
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

    /// <summary>Gets the key of the request that the server answered when it is not the one of the entry: see <see cref="SerializedResponseMessage.AnsweredKey"/>.</summary>
    public string? AnsweredKey => Message.AnsweredKey;

    /// <summary>Gets the body of the stored response.</summary>
    public ReadOnlyMemory<byte> Body => Message.Body;

    /// <summary>Builds a new response from the stored one.</summary>
    public HttpResponseMessage CreateResponse() => ResponseSerializer.CreateResponse(Message);

    /// <summary>Indicates whether the stored response can answer at least one request, other than the ones that accept any stale response.</summary>
    /// <remarks>
    /// Without a validator, the response cannot be revalidated. It is then only useful for as long as it is fresh, or while the
    /// server fails, unless it must be revalidated before each use.
    /// </remarks>
    public bool IsReusable(bool isSharedCache)
    {
        if (ETag is not null || LastModified is not null)
            return true;

        if (ResponseNoCache)
            return false;

        return MaxAge is not null || Expires is not null || StaleIfError is not null || (isSharedCache && SharedMaxAge is not null);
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
            SerializedResponse = _payload ??= ResponseSerializer.Serialize(Message, maximumSize: null),
        };
    }

    public static CacheEntry FromPersistenceEntry(HttpCachePersistenceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var cacheEntry = new CacheEntry
        {
            _message = ResponseSerializer.Deserialize(entry.SerializedResponse),
            _payload = entry.SerializedResponse,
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

    /// <summary>Updates this cache entry from the <c>304 Not Modified</c> response to <paramref name="request"/>.</summary>
    /// <param name="request">The request that is answered, whose headers select the variant.</param>
    /// <param name="validationResponse">The <c>304</c> response.</param>
    /// <param name="requestTime">The time at which the conditional request was sent.</param>
    /// <param name="responseTime">The time at which the <c>304</c> was received.</param>
    /// <param name="isSharedCache">Whether the entry belongs to a shared cache.</param>
    /// <param name="canStore">Decides, from the updated response, whether it can still be stored.</param>
    /// <returns><see langword="false"/> when the updated response must not be stored any more. The entry still describes it, to answer the current request.</returns>
    public bool UpdateFromValidationResponse(HttpRequestMessage request, HttpResponseMessage validationResponse, DateTimeOffset requestTime, DateTimeOffset responseTime, bool isSharedCache, Func<HttpResponseMessage, CacheControlDirectives?, bool> canStore)
    {
        // RFC 9111 Section 4.3.4: Update metadata from 304 response

        // The 304 replaces the stored Cache-Control header, so every directive
        // derived from it is re-read from the new value. A directive missing from it is gone, not retained:
        // a server that stops sending `immutable` or `stale-if-error` has to be able to take that back.
        // A 304 that carries no Cache-Control at all leaves the stored directives untouched.
        if (CacheControlDirectives.Parse(validationResponse.Headers) is { } cacheControl)
        {
            SetDirectives(cacheControl);
        }

        // The server has just confirmed the response, so its age restarts from the 304, whether it has a Date or not
        SetTimes(validationResponse, requestTime, responseTime);

        // Update validators if provided
        if (validationResponse.Headers.ETag is not null)
        {
            ETag = validationResponse.Headers.ETag.ToString();
        }

        LastModified = GetLastModified(validationResponse) ?? LastModified;

        // Update Expires if provided
        Expires = ParseExpiresHeader(validationResponse) ?? Expires;

        using var updatedResponse = CreateResponse();
        UpdateHeaders(updatedResponse, validationResponse);

        // RFC 9111 Section 4.1: the variant depends on the Vary header of the updated response. Without a new one, it is the same, and it
        // cannot be computed again: the stored headers do not have Vary when a qualified private directive lists it.
        if (VaryFieldNames.Parse(validationResponse.Headers) is { MatchesNone: true } or { Names.Count: > 0 })
        {
            SecondaryKey = BuildSecondaryKey(request, updatedResponse);
        }

        // The directives of the updated response decide what can be stored: a 304 without Cache-Control leaves the stored one
        // in place, while its other fields are still added.
        var updatedCacheControl = CacheControlDirectives.Parse(updatedResponse.Headers);
        var isStorable = canStore(updatedResponse, updatedCacheControl);

        // RFC 9111 Section 5.2.2.7: a shared cache does not store the fields listed by a qualified private directive. A response
        // that is not stored any more still answers the current request with all the updated headers, so none is excluded.
        var excludedHeaders = isSharedCache && isStorable ? updatedCacheControl?.PrivateHeaders : null;
        var updatedMessage = ResponseSerializer.CreateMessage(updatedResponse, Body, excludedHeaders);
        updatedMessage.AnsweredKey = AnsweredKey;
        _message = updatedMessage;
        _payload = null;
        return isStorable;
    }

    /// <summary>RFC 9111 Section 3.2: replaces the headers of the stored response with the ones of the 304.</summary>
    private static void UpdateHeaders(HttpResponseMessage storedResponse, HttpResponseMessage validationResponse)
    {
        // Every response field supplied by the 304 replaces the stored value, except Content-Length. Age is regenerated when
        // the cached response is returned.
        var headersToUpdate = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in validationResponse.Headers.Concat(validationResponse.Content.Headers))
        {
            if (string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(header.Key, "Age", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            headersToUpdate[header.Key] = header.Value.ToArray();
        }

        // Update the existing headers first, which preserves their order
        UpdateExistingHeaders(storedResponse.Headers, headersToUpdate);
        UpdateExistingHeaders(storedResponse.Content.Headers, headersToUpdate);

        // Add any new headers from the validation response
        foreach (var (name, values) in headersToUpdate)
        {
            // Try adding to response headers first, then content headers if that fails
            if (!storedResponse.Headers.TryAddWithoutValidation(name, values))
            {
                storedResponse.Content.Headers.TryAddWithoutValidation(name, values);
            }
        }

        // Remove Age header as it's calculated dynamically in CreateCachedResponse
        storedResponse.Headers.Remove("Age");

        static void UpdateExistingHeaders(HttpHeaders headers, Dictionary<string, string[]> headersToUpdate)
        {
            foreach (var header in headers.ToList())
            {
                if (headersToUpdate.Remove(header.Key, out var newValue))
                {
                    headers.Remove(header.Key);
                    headers.TryAddWithoutValidation(header.Key, newValue);
                }
            }
        }
    }
}
