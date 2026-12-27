using System.Net;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Http.Caching.Fuzz;

public static partial class HttpCachingFuzzTargets
{
    private const int MaxSteps = 12;

    private static readonly Uri BaseUri = new("https://example.com/");
    private static readonly DateTimeOffset StartTime = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly HttpMethod[] Methods =
    [
        HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Head, HttpMethod.Head,
        HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete, HttpMethod.Patch, HttpMethod.Options, HttpMethod.Trace,
    ];

    private static readonly string[] Urls = ["/", "/a", "/a?x=1", "/a?x=2", "/a?x=1&y=2", "/a?y=2&x=1", "/a?utm_source=z&x=1", "/b", "/b/c?q"];
    private static readonly string[] RequestHeaderNames = ["Cache-Control", "Pragma", "Accept", "Accept-Language", "Range", "If-None-Match", "If-Modified-Since", "Authorization", "X-Custom", "Cookie", "If-Range", "Host"];
    private static readonly string[] ResponseHeaderNames =
    [
        "Cache-Control", "Expires", "Date", "Age", "Vary", "ETag", "Last-Modified", "No-Vary-Search", "Location", "Content-Location", "Content-Type", "Warning", "Pragma", "Set-Cookie",
    ];

    private static readonly int[] StatusCodes = [200, 200, 200, 203, 204, 206, 300, 301, 302, 304, 304, 307, 400, 404, 405, 410, 414, 500, 501, 502, 503, 504, 303, 308];
    private static readonly long?[] MaximumResponseSizes = [5 * 1024 * 1024, null, 64, 400];

    private static readonly string[] HandlerTokens =
    [
        "max-age=", "s-maxage=", "no-cache", "no-store", "must-revalidate", "proxy-revalidate", "public", "private", "immutable", "stale-if-error=", "max-stale", "max-stale=",
        "min-fresh=", "only-if-cached", "no-transform", ", ", "=", "\"", "W/\"", "*", "0", "1", "60", "3600", "2147483647", "2147483648", "-1",
        "Wed, 01 Jan 2025 00:00:00 GMT", "Wed, 01 Jan 2025 01:00:00 GMT", "max-age=0.5", "max-age=\"0\"", "private=x-user", "a.example", "A.EXAMPLE:443", "example.com", "no-store;", ";", "Cookie", "Authorization", "text/event-stream", "Thu, 01 Jan 1970 00:00:00 GMT", "Fri, 31 Dec 9999 23:59:59 GMT", "Mon, 01 Jan 0001 00:00:00 GMT",
        "Wednesday, 01-Jan-25 00:00:00 GMT", "Wed Jan  1 00:00:00 2025", "bytes=0-1", "bytes=-3", "bytes=5-", ", 3-4", "private=\"Set-Cookie\"", "Bearer a", "params", "except=(\"x\")", "key-order", "params=(\"utm_source\")", "Accept-Language", "en", "\n", "/a", "?x=1", "https://example.com/", "//example.com:81/a", "http://example.com/a",
    ];

    /// <summary>
    /// An <see cref="HttpCachingDelegateHandler"/> over an in-memory store and a fake origin, with a fake clock. The first
    /// byte selects the maximum response size and whether the store corrupts the payloads it returns (two bytes for the
    /// offset, one for the value or a truncation), whether a <see cref="HttpCachingOptions.ShouldCacheResponse"/> predicate
    /// rejects the responses (one byte, whose bit <c>n % 8</c> rejects the n-th response of the origin), whether the cache
    /// is shared (bit 5), whether it coalesces requests and uses a store that returns the metadata of the entries first (bit 6),
    /// whether the origin follows the redirections that have a <c>Location</c>, as an inner handler that changes the URL of the
    /// request does (bit 7), and whether the store starts with an entry whose metadata is fuzzed (as an external store could return it: see the
    /// <c>http-caching-persistence-entry</c> target) and whose payload is valid. Then each step is a request (method, URL, headers, time elapsed since
    /// the previous step; the methods 12 to 15 are a GET request with a content) and the response the origin gives to it (status, headers among Cache-Control, Expires, Date,
    /// Age, Vary, ETag, Last-Modified, No-Vary-Search, ..., and body); the origin can also be unreachable.
    /// Nothing throws but the origin failure itself, no store error is reported (the store never fails), and a response
    /// that does not come from the origin is either the 504 of an <c>only-if-cached</c> request or a stored response:
    /// it answers a GET or HEAD request, has an Age, and (when the store is not corrupted) has the status and the body of a
    /// response the origin sent for the same method and path, and for the same query unless that response declared a
    /// <c>No-Vary-Search</c>, and for the same <c>Host</c>. Neither request had a content, and that response did not vary on
    /// credentials that its request did not have. That response was not marked <c>no-store</c>, nor was its request, and its status was neither
    /// 206 nor 304, nor did the predicate reject it. A shared cache never serves a response marked <c>private</c>, nor the
    /// response to a request with <c>Authorization</c> that did not allow it, nor a response with <c>Set-Cookie</c> that does not
    /// list it in <c>private</c>. A response whose <c>Vary</c> header contains <c>*</c> or cannot be read is never served. A response marked <c>no-cache</c> is only served
    /// when the origin was contacted, and a GET or HEAD request with <c>only-if-cached</c> never contacts it: such a request
    /// can get a 304 when its preconditions match the stored response. A request that invalidates removes the entries of its
    /// URL and of its <c>Location</c> and <c>Content-Location</c> (the origin leaves <c>RequestMessage</c> unset for bit 6 of
    /// the kind of the step), and never those of another origin. When another request invalidates the URL while the origin
    /// answers (bit 7), the response is not stored. Once the origin gave a 200 response for a URL, no older response of that URL that
    /// answers every request stays in the store. A 206 or 416 response that does not come
    /// from the origin answers a GET request with a <c>Range</c> header, from a stored 200 response: its body is the range of
    /// that response that <c>Content-Range</c> describes. A response served from the entry the store started with answers the
    /// method and the URL of its key (only the path for a <c>No-Vary-Search</c> key), and that entry does not have
    /// <c>Vary: *</c>.
    /// </summary>
    [FuzzTarget("http-caching-handler")]
    [FuzzSeedSource(nameof(GetHandlerSeeds))]
    [FuzzDictionary(nameof(HandlerTokens))]
    internal static void Handler(ReadOnlySpan<byte> data)
    {
        var reader = new InputReader(data);
        var options = reader.ReadByte();
        var corruption = (options & 4) is 0 ? null : new StoreCorruption(reader.ReadByte() | (reader.ReadByte() << 8), reader.ReadByte());
        var rejectionMask = (options & 8) is 0 ? (byte?)null : reader.ReadByte();
        var seeded = (options & 16) is 0 ? null : ReadSeededEntry(reader);
        var isSharedCache = (options & 32) is not 0;

        var time = new ManualTimeProvider(StartTime);
        var store = new MemoryCacheStore(corruption, returnsMetadata: (options & 64) is not 0);
        if (seeded is not null)
        {
            store.Seed(seeded.PrimaryKey, seeded.Entry.Clone());
        }

        var tracker = CacheInvalidationTracker.GetOrCreate(store);
        using var origin = new FakeOrigin(rejectionMask, followRedirections: (options & 128) is not 0);
        var storeErrors = new List<Exception>();
        var cachingOptions = new HttpCachingOptions
        {
            TimeProvider = time,
            MaximumResponseSize = MaximumResponseSizes[options & 3],
            OnStoreError = storeErrors.Add,
            ShouldCacheResponse = rejectionMask is null ? null : origin.ShouldCache,
            IsSharedCache = isSharedCache,
            CoalesceRequests = (options & 64) is not 0,
        };

        using var handler = new HttpCachingDelegateHandler(origin, store, cachingOptions);
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        for (var step = 0; step < MaxSteps && !reader.IsEmpty; step++)
        {
            var kind = reader.ReadByte();
            var method = Methods[(kind & 0x0F) % Methods.Length];
            time.Advance(TimeSpan.FromSeconds(reader.ReadByte() * ((kind & 0x10) is 0 ? 1 : 3600)));
            var uri = (kind & 0x20) is 0 ? new Uri(BaseUri, Urls[reader.ReadByte() % Urls.Length]) : ParseUri(reader.ReadLine());

            using var request = new HttpRequestMessage(method, uri);
            var requestHeaderCount = reader.ReadByte() % 4;
            for (var i = 0; i < requestHeaderCount; i++)
            {
                request.Headers.TryAddWithoutValidation(FuzzReader.Pick(RequestHeaderNames, reader.ReadByte()), SanitizeHeaderValue(reader.ReadLine()));
            }

            if (HasFuzzedContent(kind))
            {
                request.Content = new ByteArrayContent("query"u8.ToArray());
            }

            // The inner handler can change the URL of the request
            var target = CacheTarget.TryCreate(request);
            var host = request.Headers.Host;
            store.CurrentTarget = target;
            Action? interleavedRequest = null;
            var isInterleaved = false;
            if ((kind & 0x80) is not 0 && IsCacheableMethod(method))
            {
                interleavedRequest = () =>
                {
                    using var interleavedMessage = new HttpRequestMessage(HttpMethod.Post, uri);
                    interleavedMessage.Headers.Host = host;
                    using var interleavedResponse = Send(invoker, interleavedMessage);
                    isInterleaved = true;
                };
            }

            origin.StartStep(ReadResponseSpec(reader), leaveRequestMessageUnset: (kind & 0x40) is not 0, interleavedRequest);
            var isOnlyIfCached = IsCacheableMethod(method) && IsOnlyIfCached(request);

            HttpResponseMessage response;
            try
            {
                response = Send(invoker, request);
            }
            catch (HttpRequestException) when (origin.IsUnreachable)
            {
                // The origin could not be reached and the cache had nothing it could serve instead
                FuzzAssert.False(isOnlyIfCached, "A request with only-if-cached contacts the origin");
                CheckStoreErrors(storeErrors);
                CheckInvalidation(store, target, isInterleaved);
                continue;
            }

            using (response)
            {
                CheckStoreErrors(storeErrors);
                FuzzAssert.False(isOnlyIfCached && origin.HasBeenContacted, "A request with only-if-cached contacts the origin");
                FuzzAssert.Equal(0, tracker.InvalidationCount, "The tracker remembers invalidations, but no request is in progress");
                CheckInvalidation(store, target, isInterleaved);
                CheckUnsafeResponse(store, method, target, response);
                if (corruption is null && seeded is null && !isInterleaved)
                {
                    CheckOlderResponse(store, origin, target, new CallerRequest(request, method, uri, host), response);
                }

                CheckResponse(origin, seeded, new CallerRequest(request, method, uri, host), response, corruption is not null, isSharedCache);
            }
        }
    }

    private static HttpResponseMessage Send(HttpMessageInvoker invoker, HttpRequestMessage request)
    {
        // Every component is in memory, so the request completes synchronously
        return invoker.SendAsync(request, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static bool IsCacheableMethod(HttpMethod method) => method == HttpMethod.Get || method == HttpMethod.Head;

    private static bool HasFuzzedContent(byte kind) => (kind & 0x0F) >= Methods.Length;

    private static bool IsOnlyIfCached(HttpRequestMessage request) => HasCacheControlDirective(request.Headers, "only-if-cached");

    private static bool HasCacheControlDirective(System.Net.Http.Headers.HttpHeaders headers, string name)
    {
        return headers.NonValidated.TryGetValues("Cache-Control", out var values) && HasCacheControlDirective(values, name);
    }

    private static void CheckInvalidation(MemoryCacheStore store, CacheTarget? target, bool isInvalidated)
    {
        if (!isInvalidated || target is null)
            return;

        foreach (var method in (ReadOnlySpan<HttpMethod>)[HttpMethod.Get, HttpMethod.Head])
        {
            FuzzAssert.False(store.Contains(target.GetPrimaryKey(method)), $"The URL {target.Uri} was invalidated, but the store has an entry for its {method} requests");
            FuzzAssert.False(store.Contains(target.GetNoVarySearchKey(method)), $"The URL {target.Uri} was invalidated, but the store has an entry with No-Vary-Search for its {method} requests");
        }
    }

    /// <summary>The response that the origin has just given for the URL, whether it can be stored or not, replaces the one that the store had for all the requests.</summary>
    private static void CheckOlderResponse(MemoryCacheStore store, FakeOrigin origin, CacheTarget? target, CallerRequest callerRequest, HttpResponseMessage response)
    {
        // The requests that do not use the cache leave the store as it is
        var headers = callerRequest.Message.Headers;
        if (target is null || !IsCacheableMethod(callerRequest.Method) || callerRequest.Message.Content is not null ||
            headers.IfNoneMatch.Count > 0 || headers.IfMatch.Count > 0 || headers.IfModifiedSince is not null || headers.IfUnmodifiedSince is not null ||
            CacheControlDirectives.Parse(headers)?.NoStore is true)
        {
            return;
        }

        // A response with Vary is stored next to the one that answers every request
        if (response.StatusCode is not HttpStatusCode.OK || response.Headers.NonValidated.Contains("Vary") ||
            origin.GetReturnedUri(response) != callerRequest.Uri)
        {
            return;
        }

        var body = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        foreach (var entry in store.GetStoredEntries(target.GetPrimaryKey(callerRequest.Method)))
        {
            if (!entry.SecondaryKeyMatchNone && entry.SecondaryKeyHeaders is null or { Count: 0 })
            {
                FuzzAssert.True(ResponseSerializer.Deserialize(entry.SerializedResponse).Body.Span.SequenceEqual(body), $"The store still has an older response for {callerRequest.Uri}");
            }
        }
    }

    /// <summary>The response to an unsafe request invalidates its URL, and the URLs of the same origin it refers to.</summary>
    private static void CheckUnsafeResponse(MemoryCacheStore store, HttpMethod method, CacheTarget? target, HttpResponseMessage response)
    {
        if (IsCacheableMethod(method) || method == HttpMethod.Options || method == HttpMethod.Trace || (int)response.StatusCode is < 200 or >= 400)
            return;

        CheckInvalidation(store, target, isInvalidated: true);

        // The headers of a redirected request are relative to its last URL
        if (response.RequestMessage is { } message && CacheTarget.TryCreate(message) is { } finalTarget)
        {
            CheckInvalidation(store, finalTarget.TryResolveSameOrigin(response.Headers.Location), isInvalidated: true);
            CheckInvalidation(store, finalTarget.TryResolveSameOrigin(response.Content.Headers.ContentLocation), isInvalidated: true);
        }
    }

    private static bool IsSameOrigin(Uri left, Uri right)
    {
        return Uri.Compare(left, right, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) is 0;
    }

    private static void CheckResponse(FakeOrigin origin, SeededEntry? seeded, CallerRequest callerRequest, HttpResponseMessage response, bool isStoreCorrupted, bool isSharedCache)
    {
        if (origin.HasReturned(response))
            return;

        var request = callerRequest.Message;
        FuzzAssert.True(IsCacheableMethod(request.Method), $"A response that does not come from the origin answers a {request.Method} request");
        FuzzAssert.True(ReferenceEquals(request, response.RequestMessage), "The RequestMessage of a cached response is not the request");

        var body = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        if (response.StatusCode is HttpStatusCode.GatewayTimeout && body.Length is 0 && IsOnlyIfCached(request))
            return;

        FuzzAssert.True(request.Content is null, "The response to a request with a content is served from the cache");

        FuzzAssert.True(response.Headers.Age is { } age && age >= TimeSpan.Zero, $"The cached response has no Age, or a negative one: {response.Headers.Age}");
        if (isStoreCorrupted)
            return;

        // The directives and the validators of the seeded entry do not come from the headers of its payload
        if (seeded is null)
        {
            FuzzAssert.False(!origin.HasBeenContacted && HasCacheControlDirective(response.Headers, "no-cache"), "A response marked no-cache is served without contacting the origin");
        }

        // The URL that the caller asked for: a revalidation that was redirected can have changed the one of the message
        var uri = callerRequest.Uri;
        if (response.StatusCode is HttpStatusCode.NotModified && body.Length is 0)
        {
            CheckNotModifiedResponse(request, response, checkValidators: seeded is null);
            return;
        }

        if (response.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            CheckRangeResponse(origin, seeded, callerRequest, response, body, isSharedCache);
            return;
        }

        if (seeded is not null && body.AsSpan().SequenceEqual(seeded.Payload.Body))
        {
            FuzzAssert.Equal(seeded.Method, request.Method, "The seeded entry answers another method");
            FuzzAssert.False(seeded.Entry.SecondaryKeyMatchNone, "An entry with Vary: * is served from the cache");
            FuzzAssert.Equal(seeded.Payload.StatusCode, response.StatusCode, "The seeded entry is served with another status");
            FuzzAssert.Equal(seeded.Uri.GetLeftPart(UriPartial.Path), uri.GetLeftPart(UriPartial.Path), "The seeded entry answers another path");

            // An entry stored under the exact key of a URL with a No-Vary-Search config moves to the key of its config
            // once it is revalidated, where its normalized query decides
            if (!seeded.IsNoVarySearchKey && UrlVariationConfig.Parse(seeded.Entry.NoVarySearch).IsDefault)
            {
                FuzzAssert.Equal(seeded.Uri.GetLeftPart(UriPartial.Query), uri.GetLeftPart(UriPartial.Query), "The seeded entry answers another query");
            }

            return;
        }

        FuzzAssert.True(origin.TryGetResponse(body, out var stored), $"The cached response has a body the origin never sent: {FuzzAssert.Format(Encoding.UTF8.GetString(body))}");
        FuzzAssert.Equal(stored.Method, request.Method, "The cached response was stored for another method");
        FuzzAssert.Equal(stored.Uri.GetLeftPart(UriPartial.Path), uri.GetLeftPart(UriPartial.Path), "The cached response was stored for another path");
        if (!stored.HasNoVarySearch)
        {
            FuzzAssert.Equal(stored.Uri.GetLeftPart(UriPartial.Query), uri.GetLeftPart(UriPartial.Query), "The cached response was stored for another query, and has no No-Vary-Search header");
        }

        FuzzAssert.Equal(stored.StatusCode, response.StatusCode, "The cached response has another status than the stored one");
        FuzzAssert.False(stored.IsNoStore, "A response marked no-store, or the response to a no-store request, is served from the cache");
        FuzzAssert.False(stored.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.NotModified, $"A {(int)stored.StatusCode} response is served from the cache");
        FuzzAssert.False(stored.IsRejected, "A response that ShouldCacheResponse rejected is served from the cache");
        CheckStoredResponse(stored, callerRequest, isSharedCache);
    }

    /// <summary>A 304 response the cache built from a stored 200 response, whose preconditions say that the client already has it.</summary>
    private static void CheckNotModifiedResponse(HttpRequestMessage request, HttpResponseMessage response, bool checkValidators)
    {
        FuzzAssert.True(IsOnlyIfCached(request), "A 304 response that does not come from the origin answers a request without only-if-cached");
        FuzzAssert.True(request.Headers.IfNoneMatch.Count > 0 || request.Headers.IfModifiedSince is not null, "A 304 response that does not come from the origin answers a request without preconditions");
        if (!checkValidators)
            return;

        if (request.Headers.IfNoneMatch.Count > 0)
        {
            // A 304 of the origin can replace the stored ETag header with an invalid one, but not the entity tag of the entry
            var matches = response.Headers.ETag is null || request.Headers.IfNoneMatch.Any(tag => tag.Tag is "*" || string.Equals(tag.Tag, response.Headers.ETag.Tag, StringComparison.Ordinal));
            FuzzAssert.True(matches, $"The ETag of the 304 response, {response.Headers.ETag}, does not match If-None-Match: {request.Headers.IfNoneMatch}");
        }
        else if (response.Content.Headers.LastModified is { } lastModified)
        {
            FuzzAssert.True(lastModified <= request.Headers.IfModifiedSince, $"The Last-Modified of the 304 response, {lastModified:R}, is later than If-Modified-Since: {request.Headers.IfModifiedSince:R}");
        }
    }

    private static void CheckStoredResponse(OriginResponse stored, CallerRequest request, bool isSharedCache)
    {
        if (GetStoredResponseError(stored, request, isSharedCache) is { } error)
            FuzzAssert.Fail(error);
    }

    private static string? GetStoredResponseError(OriginResponse stored, CallerRequest request, bool isSharedCache)
    {
        var uri = request.Uri;
        if (stored.Method != request.Method)
            return $"The cached response was stored for another method{Environment.NewLine}Expected: {stored.Method}{Environment.NewLine}Actual:   {request.Method}";

        if (!string.Equals(stored.Uri.GetLeftPart(UriPartial.Path), uri.GetLeftPart(UriPartial.Path), StringComparison.Ordinal))
            return $"The cached response was stored for another path{Environment.NewLine}Expected: {FuzzAssert.Format(stored.Uri.GetLeftPart(UriPartial.Path))}{Environment.NewLine}Actual:   {FuzzAssert.Format(uri.GetLeftPart(UriPartial.Path))}";

        if (GetAuthority(stored.Uri, stored.Host) != GetAuthority(uri, request.Host))
            return $"The cached response was stored for the host {stored.Host}, and answers a request for {request.Host}";

        if (stored.HasRequestContent)
            return "The response to a request with a content is served from the cache";

        if (stored.VariesOnAbsentCredentials)
            return "A response that varies on credentials that its request did not have is served from the cache";

        if (stored.HasUnreadableVary)
            return "A response with Vary: *, or with a Vary header that cannot be read, is served from the cache";

        if (isSharedCache && stored.SetsCookie)
            return "A shared cache serves a response that sets a cookie";

        if (stored.IsNoStore)
            return "A response marked no-store, or the response to a no-store request, is served from the cache";

        if (stored.IsRejected)
            return "A response that ShouldCacheResponse rejected is served from the cache";

        if (isSharedCache && stored.IsPrivate)
            return "A shared cache serves a response marked private";

        if (isSharedCache && stored.IsAuthorizationRestricted)
            return "A shared cache serves the response to a request with Authorization that did not allow it";

        return null;
    }

    /// <summary>A 206 or 416 response the cache built from a stored 200 response, to answer a range request.</summary>
    private static void CheckRangeResponse(FakeOrigin origin, SeededEntry? seeded, CallerRequest callerRequest, HttpResponseMessage response, byte[] body, bool isSharedCache)
    {
        var request = callerRequest.Message;
        FuzzAssert.Equal(HttpMethod.Get, request.Method, $"A {(int)response.StatusCode} response that does not come from the origin answers a {request.Method} request");
        FuzzAssert.True(request.Headers.Range is not null, $"A {(int)response.StatusCode} response that does not come from the origin answers a request without a valid Range header");

        // A multipart/byteranges body holds several ranges, whose positions are checked by the http-caching-byte-ranges target
        if (response.Content.Headers.ContentType?.MediaType is "multipart/byteranges")
        {
            FuzzAssert.Equal(HttpStatusCode.PartialContent, response.StatusCode, "A multipart/byteranges response is not a 206 response");
            return;
        }

        var contentRange = response.Content.Headers.ContentRange;
        FuzzAssert.True(contentRange is { Length: not null } && string.Equals(contentRange.Unit, "bytes", StringComparison.Ordinal), $"The {(int)response.StatusCode} response has no complete Content-Range: {contentRange}");
        var length = contentRange.Length.Value;
        if (response.StatusCode is HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            FuzzAssert.False(contentRange.HasRange, "The Content-Range of a 416 response has a range");
            FuzzAssert.Equal(0, body.Length, "A 416 response has a body");
            return;
        }

        FuzzAssert.True(contentRange.From is { } from && contentRange.To is { } to && from <= to && to < length, $"The Content-Range of the 206 response is not within the representation: {contentRange}");
        var first = (int)contentRange.From.Value;
        var last = (int)contentRange.To.Value;
        FuzzAssert.Equal(last - first + 1, body.Length, "The body of the 206 response does not have the length of its Content-Range");

        if (seeded is not null && seeded.Payload.StatusCode is HttpStatusCode.OK && seeded.Payload.Body.Length == length && seeded.Payload.Body.AsSpan(first, body.Length).SequenceEqual(body))
            return;

        // The range of a body can match the bodies of several responses (they only differ by their "#index:" prefix), so
        // the response is valid when one of them could have been stored for this request
        string? firstError = null;
        foreach (var (completeBody, stored) in origin.GetResponses())
        {
            if (stored.StatusCode is not HttpStatusCode.OK || completeBody.Length != length || !completeBody.AsSpan(first, body.Length).SequenceEqual(body))
                continue;

            var error = GetStoredResponseError(stored, callerRequest, isSharedCache);
            if (error is null)
                return;

            firstError ??= error;
        }

        FuzzAssert.Fail(firstError ?? $"The body of the 206 response is not the range {contentRange} of a 200 response of the origin");
    }

    /// <summary>Reads the method and the kind of key (bits 0 and 1), the URL, the payload, and the metadata of the entry the store starts with.</summary>
    private static SeededEntry ReadSeededEntry(InputReader reader)
    {
        var kind = reader.ReadByte();
        var method = (kind & 1) is 0 ? HttpMethod.Get : HttpMethod.Head;
        var isNoVarySearchKey = (kind & 2) is not 0;
        var uri = new Uri(BaseUri, Urls[reader.ReadByte() % Urls.Length]);
        var payload = FuzzReader.Pick(SeededPayloads, reader.ReadByte());
        var entry = ReadPersistenceEntry(reader);
        entry.SerializedResponse = payload.Payload;

        // The keys of HttpCache: the method and the URL, or the method and the URL without its query for a No-Vary-Search config
        var primaryKey = isNoVarySearchKey ? method.Method + " " + uri.GetLeftPart(UriPartial.Path) + " no-vary-search" : method.Method + " " + uri.GetLeftPart(UriPartial.Query);
        return new SeededEntry(method, uri, isNoVarySearchKey, primaryKey, payload, entry);
    }

    private static void CheckStoreErrors(List<Exception> storeErrors)
    {
        if (storeErrors.Count > 0)
            FuzzAssert.Fail($"The handler reported a store error, but the store never fails:{Environment.NewLine}{storeErrors[0]}");
    }

    /// <summary>Gets the host and the port that a request targets.</summary>
    private static (string Host, int Port) GetAuthority(Uri uri, string? host)
    {
        var authority = string.IsNullOrEmpty(host) ? uri : new Uri(uri.Scheme + "://" + host + "/");
        return (authority.Host.ToUpperInvariant(), authority.Port);
    }

    private static Uri ParseUri(string text)
    {
        if (Uri.TryCreate(BaseUri, text, out var uri) && uri.Scheme is "http" or "https")
            return uri;

        return BaseUri;
    }

    private static string SanitizeHeaderValue(string value)
    {
        // A field value received from the network cannot contain CR, LF, NUL or unpaired surrogates (which the stored payload
        // would hold as U+FFFD)
        return ToNetworkText(value).Replace("\r", "", StringComparison.Ordinal).Replace("\0", "", StringComparison.Ordinal);
    }

    private static ResponseSpec ReadResponseSpec(InputReader reader)
    {
        var status = reader.ReadByte();
        var headerCount = reader.ReadByte() % 6;
        var headers = new List<(string Name, string Value)>(headerCount);
        for (var i = 0; i < headerCount; i++)
        {
            headers.Add((FuzzReader.Pick(ResponseHeaderNames, reader.ReadByte()), SanitizeHeaderValue(reader.ReadLine())));
        }

        return new ResponseSpec(IsUnreachable: status is 0xFF, (HttpStatusCode)StatusCodes[status % StatusCodes.Length], headers, reader.ReadLine());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHandlerSeeds()
    {
        // A step: kind (method, hours, URL as text), seconds, URL index or line, request header count, (name, value) per
        // header, then the response: status (0xFF for an unreachable origin), header count, (name, value) per header, body.
        yield return HandlerSeed("fresh-hit", 0,
            0, 0, 2, 0, 0, 2, 0, "max-age=60", 5, "\"v1\"", "hello",
            0, 10, 2, 0, 0, 0, "unused");
        yield return HandlerSeed("revalidation", 0,
            0, 0, 1, 0, 0, 2, 0, "max-age=1", 5, "\"v1\"", "hello",
            0, 5, 1, 0, 9, 2, 5, "\"v1\"", 0, "max-age=60", "",
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("revalidation-mismatch", 0,
            0, 0, 1, 0, 0, 2, 0, "no-cache", 5, "\"v1\"", "hello",
            0, 5, 1, 0, 9, 1, 5, "\"v2\"", "");
        yield return HandlerSeed("last-modified", 0,
            4, 0, 7, 0, 0, 2, 6, "Tue, 01 Jan 2024 00:00:00 GMT", 2, "Wed, 01 Jan 2025 00:00:00 GMT", "head",
            4, 0x30, 7, 0, 0, 0, "unused",
            0, 0x30, 7, 0, 9, 0, "");
        yield return HandlerSeed("expires", 0,
            0, 0, 3, 0, 0, 2, 1, "Wed, 01 Jan 2025 01:00:00 GMT", 2, "Wed, 01 Jan 2025 00:00:00 GMT", "expires",
            0, 60, 3, 0, 0, 0, "unused",
            0x10, 1, 3, 0, 0, 1, 1, "0", "expired");
        yield return HandlerSeed("no-vary-search", 0,
            0, 0, 4, 0, 0, 2, 0, "max-age=60", 7, "key-order, params=(\"utm_source\")", "nvs",
            0, 1, 5, 0, 0, 0, "unused",
            0, 1, 6, 0, 0, 0, "unused",
            0x20, 1, "/a?x=1&y=2&utm_source=w", 0, 0, 0, "unused");
        yield return HandlerSeed("vary", 0,
            0, 0, 1, 1, 3, "en", 0, 2, 0, "max-age=60", 4, "Accept-Language", "english",
            0, 1, 1, 1, 3, "fr", 0, 2, 0, "max-age=60", 4, "Accept-Language", "french",
            0, 1, 1, 1, 3, "en", 0, 0, "unused",
            0, 1, 1, 0, 0, 1, 4, "*", "star");
        yield return HandlerSeed("invalidation", 0,
            0, 0, 1, 0, 0, 1, 0, "max-age=60", "get",
            6, 1, 1, 0, 0, 2, 8, "/b", 9, "https://example.com/a", "post",
            0, 1, 1, 0, 0, 1, 0, "max-age=60", "get again",
            8, 1, 1, 0, 12, 0, "delete failed");
        yield return HandlerSeed("stale-if-error", 0,
            0, 0, 1, 0, 0, 2, 0, "max-age=1, stale-if-error=3600", 5, "\"v1\"", "hello",
            0, 10, 1, 0, 0xFF, 0, "",
            0, 10, 1, 0, 20, 0, "unavailable",
            0, 10, 0, 0, 0xFF, 0, "");
        yield return HandlerSeed("request-directives", 0,
            0, 0, 1, 0, 0, 1, 0, "max-age=10", "hello",
            0, 20, 1, 1, 0, "max-stale=60", 0, 0, "unused",
            0, 1, 1, 1, 0, "only-if-cached", 0, 0, "unused",
            0, 1, 2, 1, 0, "only-if-cached", 0, 0, "unused",
            0, 1, 1, 1, 0, "no-cache", 0, 0, "fresh",
            0, 1, 1, 1, 0, "max-age=0, min-fresh=5", 0, 0, "fresh",
            0, 1, 1, 1, 1, "no-cache", 0, 0, "pragma",
            0, 1, 1, 1, 0, "no-store", 0, 1, 0, "max-age=60", "no-store");
        yield return HandlerSeed("passthrough", 0,
            0, 0, 1, 1, 4, "bytes=0-1", 5, 1, 0, "max-age=60", "partial",
            0, 0, 1, 1, 5, "\"v1\"", 9, 0, "",
            0, 0, 1, 1, 6, "Wed, 01 Jan 2025 00:00:00 GMT", 0, 0, "unconditional");
        yield return HandlerSeed("range-from-cache", 0,
            0, 0, 1, 0, 0, 2, 0, "max-age=60", 5, "\"v1\"", "hello world",
            0, 1, 1, 1, 4, "bytes=0-1", 0, 0, "unused",
            0, 1, 1, 1, 4, "bytes=-3", 0, 0, "unused",
            0, 1, 1, 1, 4, "bytes=100-", 0, 0, "unused",
            0, 1, 1, 1, 4, "bytes=0-1, 3-4", 0, 0, "unused",
            0, 1, 1, 2, 4, "bytes=0-1", 10, "\"v1\"", 0, 0, "unused",
            0, 1, 1, 2, 4, "bytes=0-1", 10, "W/\"v1\"", 0, 0, "unused",
            0, 120, 1, 1, 4, "bytes=2-4", 9, 2, 0, "max-age=60", 5, "\"v1\"", "");
        yield return HandlerSeed("shared-cache", 32,
            0, 0, 1, 0, 0, 1, 0, "private, max-age=60", "private",
            0, 1, 1, 0, 0, 1, 0, "max-age=3600, s-maxage=5", "s-maxage",
            0, 10, 1, 1, 0, "max-stale", 0, 0, "unused",
            0, 0, 2, 1, 7, "Bearer a", 0, 1, 0, "max-age=60", "authorized",
            0, 1, 2, 1, 7, "Bearer b", 0, 1, 0, "public, max-age=60", "public",
            0, 1, 2, 1, 7, "Bearer b", 0, 0, "unused",
            0, 1, 3, 0, 0, 2, 0, "max-age=60, private=\"Set-Cookie\"", 13, "a=b", "qualified",
            0, 1, 3, 0, 0, 0, "unused");
        yield return HandlerSeed("coalescing", 64,
            0, 0, 1, 0, 0, 2, 0, "max-age=1", 5, "\"v1\"", "hello",
            0, 5, 1, 0, 9, 2, 5, "\"v1\"", 0, "max-age=60", "",
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("immutable", 0,
            0, 0, 1, 0, 0, 2, 0, "max-age=60, immutable, no-cache", 3, "10", "immutable",
            0, 1, 1, 1, 0, "no-cache", 0, 0, "unused");
        yield return HandlerSeed("immutable-no-cache", 0,
            0, 0, 1, 0, 0, 2, 0, "max-age=60, immutable, no-cache", 5, "\"v1\"", "immutable",
            0, 1, 1, 0, 9, 1, 5, "\"v1\"", "",
            0, 1, 1, 0, 0, 0, "from origin");
        yield return HandlerSeed("redirects", 0,
            0, 0, 1, 0, 8, 2, 0, "max-age=60", 8, "/b", "302",
            0, 1, 1, 0, 0, 0, "unused",
            0, 0, 2, 0, 22, 2, 1, "Wed, 01 Jan 2025 01:00:00 GMT", 8, "/b", "303",
            0, 1, 2, 0, 0, 0, "unused",
            0, 0, 3, 0, 11, 2, 0, "max-age=60", 8, "/b", "307",
            0, 1, 3, 0, 0, 0, "unused",
            0, 0, 4, 0, 23, 2, 2, "Wed, 01 Jan 2025 00:00:00 GMT", 6, "Tue, 01 Jan 2024 00:00:00 GMT", "308",
            0, 1, 4, 0, 0, 0, "unused");
        yield return HandlerSeed("invalidation-without-request-message", 0,
            0, 0, 1, 0, 0, 1, 0, "max-age=60", "get",
            0, 0, 7, 0, 0, 1, 0, "max-age=60", "get",
            0x46, 1, 8, 0, 0, 2, 8, "/a", 9, "https://example.com/b", "post",
            0, 1, 1, 0, 0, 0, "get again");
        yield return HandlerSeed("invalidation-of-another-origin", 0,
            0x20, 0, "//example.com:81/a", 0, 0, 1, 0, "max-age=60", "get",
            6, 1, 1, 0, 0, 2, 8, "//example.com:81/a", 9, "http://example.com/a", "post",
            0x20, 1, "//example.com:81/a", 0, 0, 0, "unused");
        yield return HandlerSeed("invalidation-during-get", 0,
            0x80, 0, 1, 0, 0, 1, 0, "max-age=60", "old",
            0, 1, 1, 0, 0, 1, 0, "max-age=60", "new",
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("invalidation-during-get-with-no-vary-search", 64,
            0x80, 0, 4, 0, 0, 2, 0, "max-age=60", 7, "key-order", "old",
            0, 1, 5, 0, 0, 0, "new");
        yield return HandlerSeed("invalidation-during-revalidation", 0,
            0, 0, 1, 0, 0, 2, 0, "max-age=1", 5, "\"v1\"", "old",
            0x80, 5, 1, 0, 9, 2, 5, "\"v1\"", 0, "max-age=60", "",
            0, 1, 1, 0, 0, 0, "new");
        yield return HandlerSeed("invalidation-while-unreachable", 0,
            0, 0, 1, 0, 0, 2, 0, "max-age=1, stale-if-error=60", 5, "\"v1\"", "old",
            0x80, 5, 1, 0, 0xFF, 0, "",
            0, 1, 1, 0, 0, 0, "new");
        yield return HandlerSeed("only-if-cached", 0,
            0, 0, 1, 1, 0, "only-if-cached, no-store", 0, 0, "unused",
            0, 0, 1, 2, 0, "only-if-cached", 5, "\"v1\"", 0, 0, "unused",
            0, 0, 1, 0, 0, 3, 0, "max-age=60", 5, "\"v1\"", 6, "Tue, 31 Dec 2024 00:00:00 GMT", "hello",
            0, 1, 1, 1, 0, "only-if-cached, no-store", 0, 0, "unused",
            0, 1, 1, 2, 0, "only-if-cached", 5, "W/\"v1\"", 0, 0, "unused",
            0, 1, 1, 2, 0, "only-if-cached", 5, "\"v2\"", 0, 0, "unused",
            0, 1, 1, 2, 0, "only-if-cached", 5, "*", 0, 0, "unused",
            0, 1, 1, 2, 0, "only-if-cached", 6, "Wed, 01 Jan 2025 00:00:00 GMT", 0, 0, "unused",
            0, 1, 1, 3, 0, "only-if-cached", 5, "\"v2\"", 4, "bytes=0-1", 0, 0, "unused");
        yield return HandlerSeed("invalid-directives", 0,
            0, 0, 1, 0, 0, 1, 0, "no-store, max-age=-1", "no-store",
            0, 1, 1, 0, 0, 1, 0, "max-age=0.5, no-store", "no-store",
            0, 1, 1, 1, 0, "no-store, max-age=", 0, 1, 0, "max-age=2147483648", "no-store request",
            0, 1, 1, 0, 0, 1, 0, "max-age=2147483648", "stored",
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("invalid-directives-shared-cache", 32,
            0, 0, 1, 0, 0, 1, 0, "private, max-age=60, stale-if-error=x", "private",
            0, 1, 1, 0, 0, 0, "origin");
        yield return HandlerSeed("host", 0,
            0, 0, 1, 1, 11, "a.example", 0, 1, 0, "max-age=60", "a",
            0, 1, 1, 1, 11, "b.example", 0, 1, 0, "max-age=60", "b",
            0, 1, 1, 1, 11, "A.EXAMPLE:443", 0, 0, "unused",
            0, 1, 1, 1, 11, "example.com", 0, 1, 0, "max-age=60", "example.com",
            0, 1, 1, 0, 0, 0, "unused",
            6, 1, 1, 1, 11, "a.example", 0, 1, 8, "/b", "post",
            0, 1, 1, 1, 11, "b.example", 0, 0, "unused",
            0, 1, 1, 1, 11, "not a host", 0, 1, 0, "max-age=60", "invalid host");
        yield return HandlerSeed("request-content", 0,
            12, 0, 1, 0, 0, 1, 0, "max-age=60", "query",
            0, 1, 1, 0, 0, 1, 0, "max-age=60", "no content",
            12, 1, 1, 0, 0, 1, 0, "max-age=60", "query",
            12, 1, 1, 1, 0, "only-if-cached", 0, 0, "unused");
        yield return HandlerSeed("vary-on-absent-credentials", 0,
            0, 0, 1, 0, 0, 2, 0, "max-age=60", 4, "Cookie", "anonymous?",
            0, 1, 1, 1, 9, "a=b", 0, 2, 0, "max-age=60", 4, "Cookie", "a",
            0, 1, 1, 1, 9, "a=b", 0, 0, "unused",
            0, 1, 1, 0, 0, 0, "origin");
        yield return HandlerSeed("vary-that-cannot-be-read", 0,
            0, 0, 1, 1, 3, "en", 0, 2, 0, "max-age=60", 4, "Accept-Language, a b", "english",
            0, 1, 1, 1, 3, "fr", 0, 1, 4, "Accept-Language;", "french",
            0, 1, 1, 1, 3, "en", 0, 0, "unused");
        yield return HandlerSeed("set-cookie-in-a-shared-cache", 32,
            0, 0, 1, 0, 0, 2, 0, "public, max-age=60", 13, "a=1", "first",
            0, 1, 1, 0, 0, 2, 0, "max-age=60, private=\"Set-Cookie\"", 13, "a=2", "second",
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("vary-added-by-revalidation", 64,
            0, 0, 1, 1, 3, "en", 0, 2, 0, "max-age=1", 5, "\"v1\"", "hello",
            0, 5, 1, 1, 3, "en", 9, 3, 5, "\"v1\"", 0, "max-age=60", 4, "Accept-Language", "",
            0, 1, 1, 1, 3, "en", 0, 0, "unused",
            0, 1, 1, 1, 3, "fr", 0, 0, "fr");
        yield return HandlerSeed("refreshed-by-response-that-is-not-stored", 0,
            0, 0, 1, 0, 0, 1, 0, "max-age=3600", "old",
            0, 1, 1, 1, 0, "no-cache", 0, 0, "new",
            0, 1, 1, 0, 0, 0, "newest",
            0, 1, 1, 0, 0, 1, 0, "max-age=3600", "stored",
            0, 1, 1, 1, 0, "no-cache", 0, 2, 0, "max-age=3600", 7, "params", "no-vary-search",
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("no-store-added-by-revalidation", 64,
            0, 0, 1, 0, 0, 2, 0, "max-age=1", 5, "\"v1\"", "hello",
            0, 5, 1, 0, 9, 2, 5, "\"v1\"", 0, "no-store", "",
            0, 1, 1, 0, 0, 0, "origin");
        yield return HandlerSeed("redirected-revalidation", 128,
            0, 0, 1, 0, 0, 2, 0, "max-age=1, stale-if-error=60", 5, "\"v1\"", "hello",
            0, 5, 1, 0, 8, 3, 5, "\"v1\"", 0, "max-age=60", 8, "/b", "",
            0, 1, 1, 0, 8, 2, 0, "max-age=60", 8, "/b", "redirected",
            0, 1, 7, 0, 0, 0, "unused",
            0, 1, 1, 0, 0, 0, "origin");
        yield return HandlerSeed("redirected-post", 128,
            0, 0, 1, 0, 0, 1, 0, "max-age=60", "a",
            0, 0, 7, 0, 0, 1, 0, "max-age=60", "b",
            6, 1, 1, 0, 11, 1, 8, "/b", "post",
            0, 1, 7, 0, 0, 0, "b again");
        yield return HandlerSeed("small-maximum-size", 3,
            0, 0, 1, 0, 0, 1, 0, "max-age=60", new string('x', 100),
            0, 1, 1, 0, 0, 1, 0, "max-age=60", "small",
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("corrupted-store", 4, 30, 0, 0,
            0, 0, 1, 0, 0, 1, 0, "max-age=60", "hello",
            0, 1, 1, 0, 0, 0, "after corruption");
        yield return HandlerSeed("should-cache-rejects-all", 8, 0xFF,
            0, 0, 2, 0, 0, 2, 0, "max-age=60", 5, "\"v1\"", "hello",
            0, 10, 2, 0, 0, 0, "from origin");
        yield return HandlerSeed("should-cache-rejects-some", 8, 0x05,
            0, 0, 1, 0, 0, 1, 0, "max-age=60", "rejected",
            0, 1, 1, 0, 0, 1, 0, "max-age=60", "accepted",
            0, 1, 1, 0, 0, 1, 0, "max-age=60", "rejected again",
            0, 1, 1, 0, 0, 0, "unused",
            0, 1, 2, 0, 0, 1, 0, "max-age=60", "other",
            0, 1, 2, 0, 0, 0, "unused");
        yield return HandlerSeed("should-cache-revalidation", 8, 0x02,
            0, 0, 1, 0, 0, 2, 0, "max-age=1", 5, "\"v1\"", "hello",
            0, 5, 1, 0, 0, 2, 0, "max-age=60", 5, "\"v2\"", "rejected",
            0, 1, 1, 0, 0, 0, "unused");

        // The seeded entry: kind (HEAD, No-Vary-Search key), URL index, payload, then the entry as the
        // http-caching-persistence-entry target reads it (without its payload byte)
        yield return HandlerSeed("seeded-fresh", 16, 0, 1, 0, 0, 0x10, 0, 0, 0, 0, 0, 5,
            0, 1, 1, 0, 0, 0, "unused",
            0x10, 1, 1, 0, 0, 0, "expired");
        yield return HandlerSeed("seeded-vary", 16, 0, 1, 2, 0x06, 0x10, 0, 0, 0, 0, 0, 5, 1, 0, 0,
            0, 1, 1, 1, 3, "en", 0, 0, "unused",
            0, 1, 1, 1, 3, "fr", 0, 0, "fr",
            0, 1, 1, 0, 0, 0, "absent");
        yield return HandlerSeed("seeded-vary-case-variants", 16, 0, 1, 0, 0x02, 0x10, 0, 0, 0, 0, 0, 5, 2, 0, 0, 1, 1,
            0, 1, 1, 1, 3, "en", 0, 0, "en");
        yield return HandlerSeed("seeded-vary-star", 16, 0, 1, 0, 0x01, 0x10, 0, 0, 0, 0, 0, 5,
            0, 1, 1, 0, 0, 0, "origin");
        yield return HandlerSeed("seeded-no-vary-search", 16, 2, 2, 0, 0x18, 0x10, 0, 0, 0, 0, 0, 5, "params", "",
            0, 1, 3, 0, 0, 0, "unused",
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("seeded-head", 16, 1, 1, 3, 0, 0x10, 0, 0, 0, 0, 0, 5,
            4, 1, 1, 0, 0, 0, "unused",
            0, 1, 1, 0, 0, 0, "get");
        yield return HandlerSeed("seeded-extreme-age", 16, 0, 1, 0, 0, 0x10, 0, 7, 8, 0, 9, 9,
            0, 1, 1, 0, 0, 0, "unused",
            0, 1, 1, 1, 0, "max-stale=60", 0, 0, "unused",
            0, 1, 1, 1, 0, "min-fresh=60", 0, 0, "unused");
        yield return HandlerSeed("seeded-max-response-time", 16, 0, 1, 0, 0, 0x10, 0, 10, 10, 10, 9, 9,
            0, 1, 1, 1, 0, "min-fresh=60", 0, 0, "unused",
            0, 1, 1, 1, 0, "max-stale", 0, 0, "unused");
        yield return HandlerSeed("seeded-negative", 16, 0, 1, 0, 0, 0xB0, 0, 4, 0, 3, 10, 10, 10, 10,
            0, 1, 1, 1, 0, "max-stale=60", 0, 0, "unused",
            0, 1, 1, 0, 0xFF, 0, "",
            0, 1, 1, 0, 20, 0, "unavailable");
        yield return HandlerSeed("seeded-revalidation", 16, 0, 1, 2, 0, 0x10, 0x01, 0, 0, 0, 0, 0, "\"v1\"",
            0, 1, 1, 0, 9, 1, 5, "\"v1\"", "",
            0, 1, 1, 0, 9, 1, 5, "\"v2\"", "",
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("seeded-stale-if-error", 16, 0, 1, 0, 0, 0x90, 0, 0, 0, 0, 0, 3, 9,
            0x10, 1, 1, 0, 0xFF, 0, "",
            0, 1, 1, 0, 20, 0, "unavailable");
        yield return HandlerSeed("seeded-future-times", 16, 0, 1, 1, 0, 0x50, 0x02, 8, 8, 8, 0, 5, 0x67, 7,
            0, 1, 1, 0, 0, 0, "unused");
        yield return HandlerSeed("seeded-rejected-by-should-cache", 24, 0x01, 0, 1, 0, 0, 0x10, 0, 0, 0, 0, 0, 3,
            0, 2, 1, 0, 0, 1, 0, "max-age=60", "rejected",
            0, 1, 1, 0, 0, 0, "unused");
    }

    [GeneratedRegex(@"^[!#$%&'+\-.^_`|~0-9A-Za-z]+\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: -1)]
    private static partial Regex HeaderName();

    private static (string Name, byte[] Data) HandlerSeed(string name, params object[] parts) => (name, InputReader.Create(parts));

    private sealed record ResponseSpec(bool IsUnreachable, HttpStatusCode StatusCode, List<(string Name, string Value)> Headers, string Body);

    private sealed record OriginResponse(HttpMethod Method, Uri Uri, HttpStatusCode StatusCode, bool HasNoVarySearch, bool IsNoStore, bool IsRejected, bool IsPrivate, bool IsAuthorizationRestricted, string? Host, bool HasRequestContent, bool VariesOnAbsentCredentials, bool HasUnreadableVary, bool SetsCookie);

    /// <summary>A request, as it was before the inner handlers could change it.</summary>
    private sealed record CallerRequest(HttpRequestMessage Message, HttpMethod Method, Uri Uri, string? Host);

    private sealed record SeededEntry(HttpMethod Method, Uri Uri, bool IsNoVarySearchKey, string PrimaryKey, SeededPayload Payload, HttpCachePersistenceEntry Entry);

    /// <summary>Replaces a byte of the payloads the store returns, or truncates them when the value is 0.</summary>
    private sealed record StoreCorruption(int Offset, byte Value)
    {
        public void Apply(HttpCachePersistenceEntry entry)
        {
            var payload = entry.SerializedResponse.ToArray();
            if (payload.Length is 0)
                return;

            var offset = Offset % payload.Length;
            if (Value is 0)
            {
                entry.SerializedResponse = payload.AsMemory(0, offset);
            }
            else
            {
                payload[offset] = Value;
                entry.SerializedResponse = payload;
            }
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    /// <summary>Keeps one entry per secondary key, as <c>InMemoryHttpCacheStore</c> does, and returns copies of the entries.</summary>
    private sealed class MemoryCacheStore(StoreCorruption? corruption, bool returnsMetadata) : IHttpCacheStore
    {
        private readonly Dictionary<string, List<HttpCachePersistenceEntry>> _entries = new(StringComparer.Ordinal);

        /// <summary>Gets or sets the target of the request in progress.</summary>
        public CacheTarget? CurrentTarget { get; set; }

        public void Seed(string primaryKey, HttpCachePersistenceEntry entry) => _entries.Add(primaryKey, [entry]);

        public bool Contains(string primaryKey) => _entries.ContainsKey(primaryKey);

        public List<HttpCachePersistenceEntry> GetStoredEntries(string primaryKey) => _entries.GetValueOrDefault(primaryKey) ?? [];

        public ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken)
        {
            if (!_entries.TryGetValue(primaryKey, out var entries))
                return ValueTask.FromResult<IReadOnlyCollection<HttpCachePersistenceEntry>>([]);

            var result = new List<HttpCachePersistenceEntry>(entries.Count);
            foreach (var entry in entries)
            {
                var copy = entry.Clone();
                corruption?.Apply(copy);
                result.Add(copy);
            }

            return ValueTask.FromResult<IReadOnlyCollection<HttpCachePersistenceEntry>>(result);
        }

        public async ValueTask<IReadOnlyList<IReadOnlyCollection<HttpCachePersistenceEntry>>?> GetEntriesMetadataAsync(IReadOnlyList<string> primaryKeys, CancellationToken cancellationToken)
        {
            if (!returnsMetadata)
                return null;

            var result = new List<IReadOnlyCollection<HttpCachePersistenceEntry>>(primaryKeys.Count);
            foreach (var primaryKey in primaryKeys)
            {
                var entries = await GetEntriesAsync(primaryKey, cancellationToken).ConfigureAwait(false);
                foreach (var entry in entries)
                {
                    entry.SerializedResponse = default;
                }

                result.Add(entries);
            }

            return result;
        }

        public ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken)
        {
            if (!_entries.TryGetValue(primaryKey, out var entries))
            {
                entries = [];
                _entries.Add(primaryKey, entries);
            }

            entries.RemoveAll(existing => HttpCachePersistenceEntry.HasSameSecondaryKey(existing, entry));
            entries.Add(entry.Clone());
            return ValueTask.CompletedTask;
        }

        public ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken)
        {
            // A key is a method, a URL, and the marker of the No-Vary-Search keys
            var uri = new Uri(primaryKey.Split(' ')[1]);
            var currentUri = CurrentTarget is null ? null : new Uri(CurrentTarget.GetPrimaryKey(HttpMethod.Get).Split(' ')[1]);
            FuzzAssert.True(currentUri is not null && IsSameOrigin(currentUri, uri), $"A request to {currentUri} removes the entries of {uri}, which has another origin");
            _entries.Remove(primaryKey);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Answers each request with the response of the current step, then with a response that cannot be stored. Every body
    /// is unique. The bit <c>n % 8</c> of the rejection mask tells whether <see cref="ShouldCache"/> rejects the n-th response.
    /// </summary>
    private sealed class FakeOrigin(byte? rejectionMask, bool followRedirections) : HttpMessageHandler
    {
        private static readonly ResponseSpec NotStorable = new(IsUnreachable: false, HttpStatusCode.OK, [("Cache-Control", "no-store")], "not storable");

        private readonly Queue<ResponseSpec> _pending = new();
        private readonly Dictionary<HttpResponseMessage, OriginResponse> _returned = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, OriginResponse> _responses = new(StringComparer.Ordinal);
        private readonly List<(byte[] Body, OriginResponse Response)> _bodies = [];
        private int _counter;

        private bool _leaveRequestMessageUnset;
        private Action? _interleavedRequest;
        private bool _isInterleaving;

        public bool IsUnreachable { get; private set; }

        /// <summary>Gets a value indicating whether a request reached the origin since the start of the step.</summary>
        public bool HasBeenContacted { get; private set; }

        /// <param name="spec">The response to the first request of the step.</param>
        /// <param name="leaveRequestMessageUnset">Whether the responses have no <c>RequestMessage</c>.</param>
        /// <param name="interleavedRequest">Sends a request, answered by a 204 response, before the first response of the step is returned.</param>
        public void StartStep(ResponseSpec spec, bool leaveRequestMessageUnset, Action? interleavedRequest)
        {
            _leaveRequestMessageUnset = leaveRequestMessageUnset;
            _interleavedRequest = interleavedRequest;
            HasBeenContacted = false;
            _pending.Clear();
            _pending.Enqueue(spec);
            IsUnreachable = false;
        }

        public bool HasReturned(HttpResponseMessage response) => _returned.ContainsKey(response);

        /// <summary>Gets the URL that gave the response, or <see langword="null"/> when it does not come from the origin.</summary>
        public Uri? GetReturnedUri(HttpResponseMessage response) => _returned.TryGetValue(response, out var originResponse) ? originResponse.Uri : null;

        public bool ShouldCache(HttpResponseMessage response)
        {
            FuzzAssert.True(_returned.TryGetValue(response, out var originResponse), "ShouldCacheResponse is called with a response that does not come from the origin");
            return !originResponse.IsRejected;
        }

        public bool TryGetResponse(byte[] body, out OriginResponse response) => _responses.TryGetValue(Convert.ToHexString(body), out response!);

        public List<(byte[] Body, OriginResponse Response)> GetResponses() => _bodies;

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => throw new NotSupportedException();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_isInterleaving)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));

            HasBeenContacted = true;
            if (_interleavedRequest is { } interleavedRequest)
            {
                _interleavedRequest = null;
                _isInterleaving = true;
                interleavedRequest();
                _isInterleaving = false;
            }

            var spec = _pending.TryDequeue(out var pending) ? pending : NotStorable;
            if (spec.IsUnreachable)
            {
                IsUnreachable = true;
                throw new HttpRequestException("The origin is unreachable");
            }

            var statusCode = spec.StatusCode;
            if (followRedirections && (int)statusCode is 301 or 302 or 303 or 307 or 308 &&
                spec.Headers.Find(static header => header.Name is "Location").Value is { } location &&
                Uri.TryCreate(request.RequestUri!, location, out var redirectedUri) && redirectedUri.Scheme is "http" or "https" &&
                IsSameOrigin(request.RequestUri!, redirectedUri))
            {
                // As SocketsHttpHandler does, on the same request. The validators can match the ones of the other URL.
                request.RequestUri = redirectedUri;
                if ((int)statusCode is not (307 or 308) && !IsCacheableMethod(request.Method))
                {
                    request.Method = HttpMethod.Get;
                }

                statusCode = request.Headers.IfNoneMatch.Count > 0 && spec.Body.Length is 0 ? HttpStatusCode.NotModified : HttpStatusCode.OK;
            }

            var index = _counter++;
            var body = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"#{index}:{spec.Body}"));
            var response = new HttpResponseMessage(statusCode)
            {
                Content = new ByteArrayContent(body),
                RequestMessage = _leaveRequestMessageUnset ? null : request,
            };

            foreach (var (name, value) in spec.Headers)
            {
                if (!response.Headers.TryAddWithoutValidation(name, value))
                {
                    response.Content.Headers.TryAddWithoutValidation(name, value);
                }
            }

            // Apart from the parser of the cache: an invalid directive does not hide the other ones
            var isNoStore = HasCacheControlDirective(response.Headers, "no-store") || HasCacheControlDirective(request.Headers, "no-store");
            var isRejected = rejectionMask is { } mask && ((mask >> (index % 8)) & 1) is not 0;
            var cacheControl = response.Headers.CacheControl;
            var isPrivate = HasCacheControlDirective(response.Headers, "private") && cacheControl?.PrivateHeaders.Count is null or 0 && !response.Headers.NonValidated["Cache-Control"].ToString().Contains("private=", StringComparison.OrdinalIgnoreCase);
            var isAuthorizationRestricted = request.Headers.Authorization is not null &&
                                            !HasCacheControlDirective(response.Headers, "public") &&
                                            !HasCacheControlDirective(response.Headers, "must-revalidate") &&
                                            !HasCacheControlDirective(response.Headers, "s-maxage");

            // Apart from the parser of the cache: the .NET one skips the names of a list that has an invalid member
            var varyNames = response.Headers.NonValidated.TryGetValues("Vary", out var varyValues) ? varyValues.SelectMany(value => value.Split(',')).Select(name => name.Trim(' ', '\t')).Where(name => name.Length > 0).ToArray() : [];
            var hasUnreadableVary = varyNames.Any(name => name.Contains('*', StringComparison.Ordinal) || !HeaderName().IsMatch(name));
            var setsCookie = response.Headers.NonValidated.Contains("Set-Cookie") && !(response.Headers.NonValidated.TryGetValues("Cache-Control", out var cacheControlValues) && cacheControlValues.ToString().Contains("private", StringComparison.OrdinalIgnoreCase));
            var variesOnAbsentCredentials = varyNames.Any(name =>
                (string.Equals(name, "Cookie", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase)) &&
                !request.Headers.NonValidated.Contains(name));
            var originResponse = new OriginResponse(request.Method, request.RequestUri!, response.StatusCode, response.Headers.Contains("No-Vary-Search"), isNoStore, isRejected, isPrivate, isAuthorizationRestricted, request.Headers.Host, request.Content is not null, variesOnAbsentCredentials, hasUnreadableVary, setsCookie);
            _responses[Convert.ToHexString(body)] = originResponse;
            _bodies.Add((body, originResponse));
            _returned.Add(response, originResponse);
            return Task.FromResult(response);
        }
    }
}
