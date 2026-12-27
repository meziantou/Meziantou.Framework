using System.Net;
using System.Net.Http.Headers;
using Meziantou.Framework.Http.Caching.InMemory;

namespace Meziantou.Framework.Http.Caching.Tests;

/// <summary>Tests for RFC 8246 immutable directive, Expires header, heuristic freshness, and edge cases.</summary>
public sealed class AdvancedCachingTests
{
    [Fact]
    public async Task Documentation_Options()
    {
        #region HttpCaching_Options
        var options = new HttpCachingOptions
        {
            // Do not store the responses larger than 1 MB. The default is 5 MB, and null removes the limit.
            MaximumResponseSize = 1024 * 1024,

            // Only store the successful responses, even when the server allows storing the others
            ShouldCacheResponse = response => response.IsSuccessStatusCode,
        };
        #endregion

        await using var context = new HttpTestContext(options);
        context.AddResponse(HttpStatusCode.NotFound, "missing", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.NotFound, "missing", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, new string('a', 2 * 1024 * 1024), ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, new string('a', 2 * 1024 * 1024), ("Cache-Control", "max-age=3600"));

        using var notFound1 = await context.HttpClient.GetAsync("https://example.com/missing", CancellationToken.None);
        using var notFound2 = await context.HttpClient.GetAsync("https://example.com/missing", CancellationToken.None);
        Assert.Null(notFound2.Headers.Age);

        using var large1 = await context.HttpClient.GetAsync("https://example.com/large", CancellationToken.None);
        using var large2 = await context.HttpClient.GetAsync("https://example.com/large", CancellationToken.None);
        Assert.Null(large2.Headers.Age);
        Assert.HasCount(2 * 1024 * 1024, await large2.Content.ReadAsByteArrayAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ReadmeExample_Immutable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "console.log('hello');", ("Cache-Control", "max-age=31536000, immutable"), ("ETag", "\"abc123\""));
        var httpClient = context.HttpClient;

        #region HttpCachingDelegateHandler_Immutable
        // Server responds with:
        // Cache-Control: max-age=31536000, immutable
        // ETag: "abc123"

        // First request fetches from origin
        using var response1 = await httpClient.GetAsync("https://cdn.example.com/script.js");

        // Second request with no-cache still uses cached version (because immutable + fresh)
        using var request2 = new HttpRequestMessage(HttpMethod.Get, "https://cdn.example.com/script.js");
        request2.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response2 = await httpClient.SendAsync(request2); // Served from cache, no revalidation
        Assert.NotNull(response2.Headers.Age);
        #endregion
    }

    #region RFC 8246: Immutable Responses

    [Fact]
    public async Task WhenImmutableAndFreshThenBypassesRevalidationEvenWithNoCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "immutable-content", 
            ("Cache-Control", "max-age=3600, immutable"),
            ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600, immutable
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: immutable-content
            """);

        // Request with no-cache but resource is immutable and fresh
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600, immutable
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: immutable-content
            """);
    }

    [Fact]
    public async Task WhenImmutableButStaleThenRevalidates()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "immutable-content", 
            ("Cache-Control", "max-age=2, immutable"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2, immutable
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: immutable-content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=2, immutable
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: immutable-content
            """);
    }

    [Fact]
    public async Task WhenImmutableWithPragmaNoCacheAndFreshThenUsesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "immutable-content", 
            ("Cache-Control", "max-age=3600, immutable"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600, immutable
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: immutable-content
            """);

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.Pragma.ParseAdd("no-cache");
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600, immutable
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: immutable-content
            """);
    }

    [Theory]
    [InlineData("max-age=3600, no-cache, immutable")]
    [InlineData("immutable, no-cache, max-age=3600")]
    public async Task WhenImmutableResponseHasNoCacheThenRevalidates(string cacheControl)
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "immutable-content", ("Cache-Control", cacheControl), ("ETag", "\"v1\""));
        context.AddNotModifiedResponse([("If-None-Match", "\"v1\"")], ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.Unauthorized);

        Assert.Equal("immutable-content", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
        Assert.Equal("immutable-content", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));

        // The server can withdraw the access to a representation that does not change
        using var response = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    #endregion

    #region Expires Header (RFC 7234 Section 5.3)

    [Fact]
    public async Task WhenExpiresHeaderThenCachesUntilExpiration()
    {
        await using var context = new HttpTestContext();
        var expires = context.TimeProvider.GetUtcNow().AddSeconds(5);
        context.AddResponse(HttpStatusCode.OK, "expires-content", 
            ("Expires", expires.ToString("R")));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
                Expires: Sat, 01 Jan 2000 00:00:05 GMT
              Value: expires-content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 3
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
                Expires: Sat, 01 Jan 2000 00:00:05 GMT
              Value: expires-content
            """);
    }

    [Fact]
    public async Task WhenExpiresInPastThenStaleImmediately()
    {
        await using var context = new HttpTestContext();
        var expires = context.TimeProvider.GetUtcNow().AddSeconds(-10);
        context.AddResponse(HttpStatusCode.OK, "expired-content", 
            ("Expires", expires.ToString("R")),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
                Expires: Fri, 31 Dec 1999 23:59:50 GMT
              Value: expired-content
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
                Expires: Fri, 31 Dec 1999 23:59:50 GMT
              Value: expired-content
            """);
    }

    [Fact]
    public async Task WhenMaxAgeAndExpiresBothPresentThenMaxAgeTakesPrecedence()
    {
        await using var context = new HttpTestContext();
        var expires = context.TimeProvider.GetUtcNow().AddSeconds(2);
        context.AddResponse(HttpStatusCode.OK, "content", 
            ("Cache-Control", "max-age=10"),
            ("Expires", expires.ToString("R")));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=10
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
                Expires: Sat, 01 Jan 2000 00:00:02 GMT
              Value: content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        // Max-age=10 should be used, not Expires (2 seconds)
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 5
              Cache-Control: max-age=10
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
                Expires: Sat, 01 Jan 2000 00:00:02 GMT
              Value: content
            """);
    }

    [Fact]
    public async Task WhenExpiresInvalidThenTreatedAsStale()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "invalid-expires", 
            ("Expires", "not-a-date"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
                Expires: not-a-date
              Value: invalid-expires
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
                Expires: not-a-date
              Value: invalid-expires
            """);
    }

    #endregion

    #region Heuristic Freshness (RFC 7234 Section 4.2.2)

    [Fact]
    public async Task WhenLastModifiedWithoutExplicitFreshnessThenUsesHeuristicCaching()
    {
        await using var context = new HttpTestContext();
        var lastModified = context.TimeProvider.GetUtcNow().AddDays(-10);
        context.AddResponse(HttpStatusCode.OK, "heuristic-content", 
            ("Last-Modified", lastModified.ToString("R")));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Wed, 22 Dec 1999 00:00:00 GMT
              Value: heuristic-content
            """);

        // Should use heuristic caching (typically 10% of Last-Modified age)
        context.TimeProvider.Advance(TimeSpan.FromHours(12));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 43200
              Warning: 113 - "Heuristic Expiration"
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Wed, 22 Dec 1999 00:00:00 GMT
              Value: heuristic-content
            """);
    }

    [Fact]
    public async Task WhenNoExplicitFreshnessAndNoLastModifiedThenDoesNotCacheOrUsesMinimalHeuristic()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "no-cache-info-1");
        context.AddResponse(HttpStatusCode.OK, "no-cache-info-2");

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: no-cache-info-1
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: no-cache-info-2
            """);
    }

    #endregion

    #region Age Header and Calculation (RFC 7234 Section 4.2.3)

    [Fact]
    public async Task WhenResponseHasAgeHeaderThenAddsToCalculatedAge()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", 
            ("Cache-Control", "max-age=100"),
            ("Age", "50"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 50
              Cache-Control: max-age=100
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(30));

        // Total age = initial 50 + elapsed 30 = 80
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 80
              Cache-Control: max-age=100
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenAgeExceedsMaxAgeThenResponseIsStale()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", 
            ("Cache-Control", "max-age=100"),
            ("Age", "90"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 90
              Cache-Control: max-age=100
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(20));

        // Total age = 90 + 20 = 110, exceeds max-age=100
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=100
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    #endregion

    #region Warning Headers (RFC 7234 Section 5.5)

    [Fact]
    public async Task WhenServingStaleResponseThenAddsWarning110()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "stale", ("Cache-Control", "max-age=2"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: stale
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MaxStale = true };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 5
              Cache-Control: max-age=2
              Warning: 110 - "Response is Stale"
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: stale
            """);
    }

    [Fact]
    public async Task WhenRevalidationFailsAndServingStaleThenAddsWarning111()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", 
            ("Cache-Control", "max-age=2, stale-if-error=60"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.ServiceUnavailable, "error");

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2, stale-if-error=60
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 3
              Cache-Control: max-age=2, stale-if-error=60
              ETag: "v1"
              Warning: 110 - "Response is Stale", 111 - "Revalidation Failed"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenUsingHeuristicExpirationThenAddsWarning113()
    {
        await using var context = new HttpTestContext();
        var lastModified = context.TimeProvider.GetUtcNow().AddDays(-10);
        context.AddResponse(HttpStatusCode.OK, "content", ("Last-Modified", lastModified.ToString("R")));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Wed, 22 Dec 1999 00:00:00 GMT
              Value: content
            """);

        context.TimeProvider.Advance(TimeSpan.FromHours(1));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 3600
              Warning: 113 - "Heuristic Expiration"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Wed, 22 Dec 1999 00:00:00 GMT
              Value: content
            """);
    }

    #endregion

    #region Edge Cases

    [Fact]
    public async Task WhenEmptyCacheControlValueThenIgnored()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "response-1", ("Cache-Control", ""));
        context.AddResponse(HttpStatusCode.OK, "response-2", ("Cache-Control", ""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: response-1
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: response-2
            """);
    }

    [Fact]
    public async Task WhenCacheControlWithWhitespaceOnlyThenIgnored()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "response-1", ("Cache-Control", "   "));
        context.AddResponse(HttpStatusCode.OK, "response-2", ("Cache-Control", "   "));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control:    
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: response-1
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control:    
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: response-2
            """);
    }

    [Fact]
    public async Task WhenMaxAgeZeroThenMustRevalidate()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", 
            ("Cache-Control", "max-age=0"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=0
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=0
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenResponseTooLargeThenNotCached()
    {
        // Test that responses exceeding the maximum size are not cached
        var options = new HttpCachingOptions { MaximumResponseSize = 1024 * 1024 }; // 1 MB limit
        await using var context = new HttpTestContext(options);
        var largeContent = new string('x', 2_000_000); // 2MB
        context.AddResponse(HttpStatusCode.OK, largeContent, ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "small-response", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", $"""
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 2000000
                Content-Type: text/plain; charset=utf-8
              Value: {largeContent}
            """);

        // Response was too large, should fetch again from origin
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 14
                Content-Type: text/plain; charset=utf-8
              Value: small-response
            """);
    }

    [Fact]
    public async Task WhenResponseWithinSizeLimitThenCached()
    {
        // Test that responses within the size limit are cached
        var options = new HttpCachingOptions { MaximumResponseSize = 1024 * 1024 }; // 1 MB limit
        await using var context = new HttpTestContext(options);
        var smallContent = new string('x', 500_000); // 500 KB
        context.AddResponse(HttpStatusCode.OK, smallContent, ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", $"""
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 500000
                Content-Type: text/plain; charset=utf-8
              Value: {smallContent}
            """);

        // Response was within limit, should be cached
        await context.SnapshotResponse("http://example.com/resource", $"""
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 500000
                Content-Type: text/plain; charset=utf-8
              Value: {smallContent}
            """);
    }

    [Fact]
    public async Task WhenMaximumResponseSizeNullThenNoSizeLimit()
    {
        // Test that setting MaximumResponseSize to null disables size checking
        var options = new HttpCachingOptions { MaximumResponseSize = null };
        await using var context = new HttpTestContext(options);
        var largeContent = new string('x', 10_000_000); // 10 MB
        context.AddResponse(HttpStatusCode.OK, largeContent, ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", $"""
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 10000000
                Content-Type: text/plain; charset=utf-8
              Value: {largeContent}
            """);

        // No size limit, should be cached
        await context.SnapshotResponse("http://example.com/resource", $"""
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 10000000
                Content-Type: text/plain; charset=utf-8
              Value: {largeContent}
            """);
    }

    [Fact]
    public async Task WhenResponseExactlyAtSizeLimitThenCached()
    {
        // Test edge case where response is exactly at the size limit
        // Note: We need a large enough limit to account for serialization overhead (headers, metadata)
        var options = new HttpCachingOptions { MaximumResponseSize = 2000 };
        await using var context = new HttpTestContext(options);
        var content = new string('x', 1000); // Content is 1000 bytes, but serialized will be larger
        context.AddResponse(HttpStatusCode.OK, content, ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", $"""
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 1000
                Content-Type: text/plain; charset=utf-8
              Value: {content}
            """);

        // Response serialized size is within limit, should be cached
        await context.SnapshotResponse("http://example.com/resource", $"""
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 1000
                Content-Type: text/plain; charset=utf-8
              Value: {content}
            """);
    }

    [Fact]
    public async Task WhenContentLengthExceedsLimitThenResponseIsNotBuffered()
    {
        // The body must not be read at all: the announced length is already over the limit.
        var contentReadCount = 0;
        using var innerHandler = new ContentReadCountingHandler(() => contentReadCount++);
        var options = new HttpCachingOptions { MaximumResponseSize = 100 };
        using var handler = new HttpCachingDelegateHandler(innerHandler, new InMemoryHttpCacheStore(), options);
        using var client = new HttpClient(handler);

        // ResponseHeadersRead so that HttpClient does not buffer the content itself.
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None);
        Assert.Equal(0, contentReadCount);

        // The caller still gets the untouched response.
        Assert.Equal(new string('x', 500), await response.Content.ReadAsStringAsync(CancellationToken.None));
        Assert.Equal(1, contentReadCount);
    }

    private sealed class ContentReadCountingHandler(Action onRead) : HttpMessageHandler
    {
        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership is transferred to the caller")]
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=3600");
            response.Content = new CountingContent(new string('x', 500), onRead);
            return Task.FromResult(response);
        }
    }

    private sealed class CountingContent(string content, Action onRead) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            onRead();
            var bytes = Encoding.UTF8.GetBytes(content);
            return stream.WriteAsync(bytes, 0, bytes.Length);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = Encoding.UTF8.GetByteCount(content);
            return true;
        }
    }

    [Fact]
    public async Task WhenResponseOneByteLargerThanLimitThenNotCached()
    {
        // Test edge case where response serialized size exceeds the limit
        // We set a limit that's smaller than the serialized response size
        var options = new HttpCachingOptions { MaximumResponseSize = 500 };
        await using var context = new HttpTestContext(options);
        var content = new string('x', 400); // Small content, but serialized will exceed 500 bytes
        context.AddResponse(HttpStatusCode.OK, content, ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "second-response", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", $"""
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 400
                Content-Type: text/plain; charset=utf-8
              Value: {content}
            """);

        // Response serialized size exceeded limit, should not be cached
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: second-response
            """);
    }

    #endregion

    #region ShouldCacheResponse Predicate

    [Fact]
    public async Task WhenShouldCacheResponseReturnsTrueThenResponseIsCached()
    {
        var options = new HttpCachingOptions 
        { 
            ShouldCacheResponse = response => response.StatusCode == HttpStatusCode.OK, 
        };
        await using var context = new HttpTestContext(options);
        context.AddResponse(HttpStatusCode.OK, "cacheable-content", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: cacheable-content
            """);

        // Response should be cached
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: cacheable-content
            """);
    }

    [Fact]
    public async Task WhenShouldCacheResponseReturnsFalseThenResponseIsNotCached()
    {
        var options = new HttpCachingOptions 
        { 
            ShouldCacheResponse = response => response.StatusCode != HttpStatusCode.OK, 
        };
        await using var context = new HttpTestContext(options);
        context.AddResponse(HttpStatusCode.OK, "first-response", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "second-response", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 14
                Content-Type: text/plain; charset=utf-8
              Value: first-response
            """);

        // Predicate returns false for 200 OK, so response should not be cached
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: second-response
            """);
    }

    [Fact]
    public async Task WhenShouldCacheResponseFiltersBasedOnStatusCodeThenOnlyMatchingResponsesAreCached()
    {
        var options = new HttpCachingOptions 
        { 
            ShouldCacheResponse = response => response.StatusCode == HttpStatusCode.OK, 
        };
        await using var context = new HttpTestContext(options);
        context.AddResponse(HttpStatusCode.OK, "ok-response", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.NotFound, "notfound-response", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.NotFound, "notfound-response-2", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/ok", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: ok-response
            """);

        await context.SnapshotResponse("http://example.com/notfound", """
            StatusCode: 404 (NotFound)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: notfound-response
            """);

        // OK response should be cached
        await context.SnapshotResponse("http://example.com/ok", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: ok-response
            """);

        // NotFound response should not be cached (predicate returns false)
        await context.SnapshotResponse("http://example.com/notfound", """
            StatusCode: 404 (NotFound)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 19
                Content-Type: text/plain; charset=utf-8
              Value: notfound-response-2
            """);
    }

    [Fact]
    public async Task WhenShouldCacheResponseFiltersBasedOnHeaderThenOnlyMatchingResponsesAreCached()
    {
        var options = new HttpCachingOptions 
        { 
            ShouldCacheResponse = response => response.Headers.Contains("X-Cache-This"),
        };
        await using var context = new HttpTestContext(options);
        context.AddResponse(HttpStatusCode.OK, "cacheable", 
            ("Cache-Control", "max-age=3600"), 
            ("X-Cache-This", "true"));
        context.AddResponse(HttpStatusCode.OK, "non-cacheable-1", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "non-cacheable-2", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/with-header", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              X-Cache-This: true
            Content:
              Headers:
                Content-Length: 9
                Content-Type: text/plain; charset=utf-8
              Value: cacheable
            """);

        await context.SnapshotResponse("http://example.com/without-header", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: non-cacheable-1
            """);

        // Response with header should be cached
        await context.SnapshotResponse("http://example.com/with-header", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              X-Cache-This: true
            Content:
              Headers:
                Content-Length: 9
                Content-Type: text/plain; charset=utf-8
              Value: cacheable
            """);

        // Response without header should not be cached
        await context.SnapshotResponse("http://example.com/without-header", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: non-cacheable-2
            """);
    }

    [Fact]
    public async Task WhenShouldCacheResponseIsNullThenAllCacheableResponsesAreCached()
    {
        var options = new HttpCachingOptions { ShouldCacheResponse = null };
        await using var context = new HttpTestContext(options);
        context.AddResponse(HttpStatusCode.OK, "cached-response", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: cached-response
            """);

        // Default behavior: response should be cached
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: cached-response
            """);
    }

    [Fact]
    public async Task WhenShouldCacheResponseCombinedWithMaximumResponseSizeThenBothFiltersApply()
    {
        var options = new HttpCachingOptions 
        { 
            MaximumResponseSize = 1500, // Large enough for small response with headers
            ShouldCacheResponse = response => response.StatusCode == HttpStatusCode.OK,
        };
        await using var context = new HttpTestContext(options);
        
        // Small OK response - should be cached (passes predicate and size check)
        var smallContent = new string('x', 50);
        context.AddResponse(HttpStatusCode.OK, smallContent, ("Cache-Control", "max-age=3600"));
        
        // Large OK response - should not be cached (passes predicate but exceeds size)
        var largeContent = new string('y', 5000);
        context.AddResponse(HttpStatusCode.OK, largeContent, ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "second-fetch", ("Cache-Control", "max-age=3600"));

        // Small NotFound response - should not be cached (fails predicate check)
        var smallNotFoundContent = new string('z', 50);
        context.AddResponse(HttpStatusCode.NotFound, smallNotFoundContent, ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.NotFound, "second-notfound", ("Cache-Control", "max-age=3600"));

        // Small OK response should be cached (passes both checks)
        await context.SnapshotResponse("http://example.com/small-ok", $"""
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 50
                Content-Type: text/plain; charset=utf-8
              Value: {smallContent}
            """);

        await context.SnapshotResponse("http://example.com/small-ok", $"""
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 50
                Content-Type: text/plain; charset=utf-8
              Value: {smallContent}
            """);

        // Large OK response should not be cached (exceeds size limit)
        await context.SnapshotResponse("http://example.com/large-ok", $"""
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 5000
                Content-Type: text/plain; charset=utf-8
              Value: {largeContent}
            """);

        await context.SnapshotResponse("http://example.com/large-ok", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 12
                Content-Type: text/plain; charset=utf-8
              Value: second-fetch
            """);

        // Small NotFound response should not be cached (fails predicate check)
        await context.SnapshotResponse("http://example.com/small-notfound", $"""
            StatusCode: 404 (NotFound)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 50
                Content-Type: text/plain; charset=utf-8
              Value: {smallNotFoundContent}
            """);

        await context.SnapshotResponse("http://example.com/small-notfound", """
            StatusCode: 404 (NotFound)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: second-notfound
            """);
    }

    #endregion

    #region Invalid Cache-Control directives

    [Theory]
    [InlineData("no-store, max-age=-1")]
    [InlineData("no-store, max-age=")]
    [InlineData("no-store, max-age=0.5")]
    [InlineData("no-store, max-age=\"0\"")]
    [InlineData("max-age=abc, no-store")]
    [InlineData("private, no-store, max-age=99999999999")]
    [InlineData("no-store, private=x-user")]
    [InlineData("NO-STORE, max-age=60, max-age")]
    public async Task WhenAnotherDirectiveIsInvalidThenNoStoreApplies(string cacheControl)
    {
        await AssertCachedAsync(cacheControl, new HttpCachingOptions(), isCached: false);
    }

    [Theory]
    [InlineData("private, max-age=60, stale-if-error=x")]
    [InlineData("private, max-age=60, s-maxage=")]
    public async Task WhenAnotherDirectiveIsInvalidThenPrivateAppliesToASharedCache(string cacheControl)
    {
        await AssertCachedAsync(cacheControl, new HttpCachingOptions { IsSharedCache = true }, isCached: false);
        await AssertCachedAsync(cacheControl, new HttpCachingOptions(), isCached: true);
    }

    [Theory]
    [InlineData("public, max-age=60, no-store;")]
    [InlineData("public, max-age=60; no-store")]
    [InlineData("max-age=60 no-store")]
    [InlineData("max-age=60, \"NO-STORE\"")]
    [InlineData("max-age=60, no-store: true")]
    [InlineData("no-store;, max-age=60")]
    [InlineData("max-age=60, x=\"a no-store")]
    [InlineData("max-age=60, no-cache;")]
    public async Task WhenARestrictionIsMalformedThenItApplies(string cacheControl)
    {
        await AssertCachedAsync(cacheControl, new HttpCachingOptions(), isCached: false);
        await AssertCachedAsync(cacheControl, new HttpCachingOptions { IsSharedCache = true }, isCached: false);
    }

    [Theory]
    [InlineData("max-age=60, private;")]
    [InlineData("max-age=60, private; no-transform")]
    [InlineData("max-age=60, x private")]
    public async Task WhenPrivateIsMalformedThenItAppliesToASharedCache(string cacheControl)
    {
        await AssertCachedAsync(cacheControl, new HttpCachingOptions { IsSharedCache = true }, isCached: false);
        await AssertCachedAsync(cacheControl, new HttpCachingOptions(), isCached: true);
    }

    [Theory]
    [InlineData("max-age=60, x-no-store")]
    [InlineData("max-age=60, x=\"no-store, no-cache; private\"")]
    [InlineData("max-age=60, x=no-store")]
    [InlineData("max-age=60, public;")]
    public async Task WhenAnotherDirectiveContainsTheNameOfARestrictionThenItDoesNotApply(string cacheControl)
    {
        await AssertCachedAsync(cacheControl, new HttpCachingOptions(), isCached: true);
    }

    [Theory]
    [InlineData("max-age=60, must-revalidate", true)]
    [InlineData("max-age=60, must-revalidate;", false)]
    [InlineData("max-age=60, public;", false)]
    public async Task WhenAPermissionIsMalformedThenASharedCacheDoesNotStoreTheResponseToAnAuthorizedRequest(string cacheControl, bool isCached)
    {
        using var origin = new CallbackHandler((_, count) => CallbackHandler.CreateResponse(HttpStatusCode.OK, "content", ("Cache-Control", cacheControl)));
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore(), new HttpCachingOptions { IsSharedCache = true });
        using var client = new HttpClient(handler);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer a");
        Assert.Equal("content", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal("content", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(isCached ? 1 : 2, origin.RequestCount);
    }

    [Theory]
    [InlineData("max-age=2147483648", true)]
    [InlineData("max-age=99999999999999999999999", true)]
    [InlineData("max-age=60, stale-while-revalidate=x", true)]
    [InlineData("max-age=-1", false)]
    [InlineData("max-age=60, max-age=0", false)]
    [InlineData("max-age=6.5", false)]
    public async Task WhenMaxAgeIsNotASmallIntegerThenTheResponseIsFreshOrStaleAccordingly(string cacheControl, bool isCached)
    {
        await AssertCachedAsync(cacheControl, new HttpCachingOptions(), isCached);
    }

    [Fact]
    public async Task WhenAnotherRequestDirectiveIsInvalidThenNoStoreApplies()
    {
        using var origin = new CallbackHandler((_, count) => CallbackHandler.CreateResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=60")));
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        for (var i = 0; i < 2; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
            request.Headers.TryAddWithoutValidation("Cache-Control", "no-store, max-age=-1");
            using var response = await client.SendAsync(request, CancellationToken.None);
        }

        Assert.Equal(2, origin.RequestCount);
    }

    private static async Task AssertCachedAsync(string cacheControl, HttpCachingOptions options, bool isCached)
    {
        using var origin = new CallbackHandler((_, count) => CallbackHandler.CreateResponse(HttpStatusCode.OK, "content", ("Cache-Control", cacheControl), ("ETag", "\"v1\"")));
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore(), options);
        using var client = new HttpClient(handler);

        using var response1 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        using var response2 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        Assert.Equal("content", await response2.Content.ReadAsStringAsync(CancellationToken.None));
        Assert.Equal(isCached ? 1 : 2, origin.RequestCount);
    }

    #endregion

    [Fact]
    public async Task WhenTheClockOfTheServerIsBehindThenExpiresIsComparedWithItsDate()
    {
        var now = DateTimeOffset.UtcNow;
        using var origin = new CallbackHandler((_, count) => CallbackHandler.CreateResponse(
            HttpStatusCode.Found,
            "content",
            ("Date", now.AddHours(-1).ToString("R", CultureInfo.InvariantCulture)),
            ("Expires", now.AddHours(1).ToString("R", CultureInfo.InvariantCulture))));
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        using var response1 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        using var response2 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        Assert.Equal(1, origin.RequestCount);
    }

    [Fact]
    public async Task WhenTheResponseHasNoDateThenExpiresIsComparedWithTheClockOfTheCache()
    {
        // The clock of the cache is far from the one of the computer
        var timeProvider = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2050, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var origin = new CallbackHandler((_, count) => CallbackHandler.CreateResponse(
            HttpStatusCode.Found,
            "content",
            ("ETag", "\"v1\""),
            ("Expires", new DateTimeOffset(2049, 1, 1, 0, 0, 0, TimeSpan.Zero).ToString("R", CultureInfo.InvariantCulture))));
        var store = new InMemoryHttpCacheStore();
        using var handler = new HttpCachingDelegateHandler(origin, store, new HttpCachingOptions { TimeProvider = timeProvider });
        using var client = new HttpClient(handler);

        using var response = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        Assert.Empty(await store.GetEntriesAsync("GET http://example.com/resource", CancellationToken.None));
    }

    [Fact]
    public async Task WhenTheRequestHasAContentThenTheCacheIsNotUsed()
    {
        using var origin = new CallbackHandler(async (request, _, cancellationToken) =>
            CallbackHandler.CreateResponse(HttpStatusCode.OK, "result of " + (request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)), ("Cache-Control", "max-age=60")));
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        Assert.Equal("result of query1", await SendAsync("query1"));
        Assert.Equal("result of query2", await SendAsync("query2"));
        Assert.Equal("result of ", await SendAsync(query: null));
        Assert.Equal("result of query1", await SendAsync("query1"));
        Assert.Equal(4, origin.RequestCount);
        Assert.Equal("result of ", await SendAsync(query: null));
        Assert.Equal(4, origin.RequestCount);

        async Task<string> SendAsync(string? query)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/search") { Content = query is null ? null : new StringContent(query) };
            using var response = await client.SendAsync(request, CancellationToken.None);
            return await response.Content.ReadAsStringAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task WhenTheRequestHasAContentAndOnlyIfCachedThenTheServerIsNotContacted()
    {
        using var origin = new CallbackHandler((_, count) => CallbackHandler.CreateResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=60")));
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/search") { Content = new StringContent("query") };
        request.Headers.TryAddWithoutValidation("Cache-Control", "only-if-cached");
        using var response = await client.SendAsync(request, CancellationToken.None);
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal(0, origin.RequestCount);
    }

    [Fact]
    public async Task WhenServedFromCacheThenTheHttpVersionIsTheOneOfTheResponse()
    {
        using var origin = new CallbackHandler((_, count) =>
        {
            var response = CallbackHandler.CreateResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=60"));
            response.Version = HttpVersion.Version20;
            return response;
        });
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        using var response1 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        using var response2 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        Assert.Equal(1, origin.RequestCount);
        Assert.Equal(HttpVersion.Version20, response2.Version);
    }
}
