using System.Net;
using System.Net.Http.Headers;

namespace Meziantou.Framework.Http.Caching.Tests;

public class RequestValidationTests
{
    [Fact]
    public async Task ReadmeExample_ForceRevalidation()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=3600"), ("ETag", "\"v1\""));
        context.AddNotModifiedResponse([("If-None-Match", "\"v1\"")], ("Cache-Control", "max-age=3600"), ("ETag", "\"v1\""));
        var httpClient = context.HttpClient;
        using var initialResponse = await httpClient.GetAsync("https://api.example.com/data");

        #region HttpCachingDelegateHandler_ForceRevalidation
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = await httpClient.SendAsync(request);
        // Note: If the response has Cache-Control: immutable and is fresh, it will still be served from cache
        #endregion

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("content", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ReadmeExample_AcceptStaleResponses()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=60"));
        var httpClient = context.HttpClient;
        using var initialResponse = await httpClient.GetAsync("https://api.example.com/data");
        context.TimeProvider.Advance(TimeSpan.FromMinutes(3)); // The cached response is stale for 2 minutes

        #region HttpCachingDelegateHandler_AcceptStaleResponses
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
        request.Headers.CacheControl = new CacheControlHeaderValue
        {
            MaxStale = true,
            MaxStaleLimit = TimeSpan.FromMinutes(5), // Accept up to 5 minutes stale
        };
        using var response = await httpClient.SendAsync(request);
        #endregion

        Assert.NotNull(response.Headers.Age);
    }

    [Fact]
    public async Task ReadmeExample_OnlyIfCached()
    {
        await using var context = new HttpTestContext();
        var httpClient = context.HttpClient;

        #region HttpCachingDelegateHandler_OnlyIfCached
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
        request.Headers.CacheControl = new CacheControlHeaderValue { OnlyIfCached = true };
        using var response = await httpClient.SendAsync(request);
        // Returns cached response or 504 Gateway Timeout
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        #endregion
    }

    [Fact]
    public async Task WhenMinFreshRequirementNotMetThenRevalidate()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=10"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=10
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);

        // Advance time so remaining freshness is 5 seconds
        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        // Request requires min-fresh=8 seconds, but only 5 remain
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
        {
            MinFresh = TimeSpan.FromSeconds(8),
        };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 5
              Cache-Control: max-age=10
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);
    }

    [Fact]
    public async Task WhenMinFreshRequirementMetThenCachedResponseServed()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=100"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=100
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);

        // Advance time by 10 seconds, leaving 90 seconds of freshness
        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        // Request requires min-fresh=50 seconds (still have 90, so OK)
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
        {
            MinFresh = TimeSpan.FromSeconds(50),
        };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 10
              Cache-Control: max-age=100
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);
    }

    [Fact]
    public async Task WhenRequestMaxAgeExceededThenRevalidate()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=100"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=100
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);

        // Advance time by 10 seconds
        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        // Request with max-age=5 (current age is 10, exceeds limit)
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
        {
            MaxAge = TimeSpan.FromSeconds(5),
        };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 10
              Cache-Control: max-age=100
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);
    }

    [Fact]
    public async Task WhenRequestMaxAgeWithinLimitThenCachedResponseServed()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=100"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=100
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);

        // Advance time by 10 seconds
        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        // Request with max-age=50 (current age is 10, within limit)
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
        {
            MaxAge = TimeSpan.FromSeconds(50),
        };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 10
              Cache-Control: max-age=100
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);
    }

    [Fact]
    public async Task WhenOnlyIfCachedWithFreshResponseThenServed()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=600"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);

        // Request with only-if-cached
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
        {
            OnlyIfCached = true,
        };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);
    }

    [Fact]
    public async Task WhenOnlyIfCachedResponseRequiresValidationThen504()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=600, no-cache"), ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: no-cache, max-age=600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { OnlyIfCached = true };
        await context.SnapshotResponse(request, """
            StatusCode: 504 (GatewayTimeout)
            Content:
              Headers:
                Content-Length: 0
              Value:
            """);
    }

    [Fact]
    public async Task WhenOnlyIfCachedWithStaleAndMaxStaleThenServed()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "stale-cached", ("Cache-Control", "max-age=1"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=1
            Content:
              Headers:
                Content-Length: 12
                Content-Type: text/plain; charset=utf-8
              Value: stale-cached
            """);

        // Advance time to make stale
        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        // Request with only-if-cached and max-stale
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
        {
            OnlyIfCached = true,
            MaxStale = true,
        };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 10
              Cache-Control: max-age=1
              Warning: 110 - "Response is Stale"
            Content:
              Headers:
                Content-Length: 12
                Content-Type: text/plain; charset=utf-8
              Value: stale-cached
            """);
    }

    [Fact]
    public async Task WhenOnlyIfCachedWithStaleWithoutMaxStaleThen504()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "stale-cached", ("Cache-Control", "max-age=1"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=1
            Content:
              Headers:
                Content-Length: 12
                Content-Type: text/plain; charset=utf-8
              Value: stale-cached
            """);

        // Advance time to make stale
        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        // Request with only-if-cached but no max-stale
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
        {
            OnlyIfCached = true,
        };
        await context.SnapshotResponse(request, """
            StatusCode: 504 (GatewayTimeout)
            Content:
              Headers:
                Content-Length: 0
              Value:
            """);
    }

    [Theory]
    [InlineData("only-if-cached, no-store", null, null)]
    [InlineData("only-if-cached", "If-None-Match", "\"v1\"")]
    [InlineData("only-if-cached", "If-None-Match", "*")]
    [InlineData("only-if-cached", "If-Modified-Since", "Sat, 01 Jan 2000 00:00:00 GMT")]
    [InlineData("only-if-cached", "If-Match", "\"v1\"")]
    [InlineData("only-if-cached", "If-Unmodified-Since", "Sat, 01 Jan 2000 00:00:00 GMT")]
    [InlineData("only-if-cached, no-store", "If-None-Match", "\"v1\"")]
    public async Task WhenOnlyIfCachedAndCacheIsEmptyThen504WithoutContactingTheOrigin(string cacheControl, string? headerName, string? headerValue)
    {
        // The context has no response: a request that reaches the origin fails
        await using var context = new HttpTestContext();
        using var response = await SendOnlyIfCachedAsync(context, HttpMethod.Get, cacheControl, headerName, headerValue);
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);

        using var headResponse = await SendOnlyIfCachedAsync(context, HttpMethod.Head, cacheControl, headerName, headerValue);
        Assert.Equal(HttpStatusCode.GatewayTimeout, headResponse.StatusCode);
    }

    [Theory]
    [InlineData("only-if-cached, no-store", null, null, HttpStatusCode.OK)]
    [InlineData("only-if-cached", "If-None-Match", "\"v1\"", HttpStatusCode.NotModified)]
    [InlineData("only-if-cached", "If-None-Match", "W/\"v1\"", HttpStatusCode.NotModified)]
    [InlineData("only-if-cached", "If-None-Match", "\"v0\", \"v1\"", HttpStatusCode.NotModified)]
    [InlineData("only-if-cached", "If-None-Match", "*", HttpStatusCode.NotModified)]
    [InlineData("only-if-cached, no-store", "If-None-Match", "\"v1\"", HttpStatusCode.NotModified)]
    [InlineData("only-if-cached", "If-None-Match", "\"v2\"", HttpStatusCode.OK)]
    [InlineData("only-if-cached", "If-Modified-Since", "Sat, 01 Jan 2000 00:00:00 GMT", HttpStatusCode.NotModified)]
    [InlineData("only-if-cached", "If-Modified-Since", "Sun, 02 Jan 2000 00:00:00 GMT", HttpStatusCode.NotModified)]
    [InlineData("only-if-cached", "If-Modified-Since", "Fri, 31 Dec 1999 00:00:00 GMT", HttpStatusCode.OK)]
    [InlineData("only-if-cached", "If-Match", "\"v1\"", HttpStatusCode.GatewayTimeout)]
    [InlineData("only-if-cached", "If-Unmodified-Since", "Sun, 02 Jan 2000 00:00:00 GMT", HttpStatusCode.GatewayTimeout)]
    [InlineData("only-if-cached, no-cache", "If-None-Match", "\"v1\"", HttpStatusCode.GatewayTimeout)]
    public async Task WhenOnlyIfCachedAndResponseIsStoredThenItIsUsedWithoutContactingTheOrigin(string cacheControl, string? headerName, string? headerValue, HttpStatusCode expectedStatusCode)
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600"),
            ("ETag", "\"v1\""),
            ("Last-Modified", "Sat, 01 Jan 2000 00:00:00 GMT"),
            ("Content-Location", "/resource.en"),
            ("Content-Language", "en"));
        await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);

        using var response = await SendOnlyIfCachedAsync(context, HttpMethod.Get, cacheControl, headerName, headerValue);
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedStatusCode is HttpStatusCode.OK ? "content" : "", await response.Content.ReadAsStringAsync(XunitCancellationToken));

        if (expectedStatusCode is HttpStatusCode.NotModified)
        {
            Assert.Equal("Not Modified", response.ReasonPhrase);
            Assert.Equal("\"v1\"", response.Headers.ETag?.ToString());
            Assert.Equal(TimeSpan.FromHours(1), response.Headers.CacheControl?.MaxAge);
            Assert.NotNull(response.Headers.Age);
            Assert.Equal("/resource.en", response.Content.Headers.ContentLocation?.OriginalString);
            Assert.NotNull(response.Content.Headers.LastModified);
            Assert.Null(response.Content.Headers.ContentType);
            Assert.Empty(response.Content.Headers.ContentLanguage);
        }
    }

    [Fact]
    public async Task WhenOnlyIfCachedWithIfNoneMatchThenIfModifiedSinceIsIgnored()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=3600"), ("ETag", "\"v1\""), ("Last-Modified", "Sat, 01 Jan 2000 00:00:00 GMT"));
        await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.TryAddWithoutValidation("Cache-Control", "only-if-cached");
        request.Headers.TryAddWithoutValidation("If-None-Match", "\"v2\"");
        request.Headers.TryAddWithoutValidation("If-Modified-Since", "Sun, 02 Jan 2000 00:00:00 GMT");
        using var response = await context.HttpClient.SendAsync(request, XunitCancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("content", await response.Content.ReadAsStringAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task WhenOnlyIfCachedWithIfModifiedSinceAndNoLastModifiedThenTheDateOfTheStoredResponseIsUsed()
    {
        await using var context = new HttpTestContext();
        var date = context.TimeProvider.GetUtcNow();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=3600"), ("Date", date.ToString("R", CultureInfo.InvariantCulture)));
        await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);

        using var notModified = await SendOnlyIfCachedAsync(context, HttpMethod.Get, "only-if-cached", "If-Modified-Since", date.ToString("R", CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);

        using var modified = await SendOnlyIfCachedAsync(context, HttpMethod.Get, "only-if-cached", "If-Modified-Since", date.AddSeconds(-1).ToString("R", CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, modified.StatusCode);
    }

    [Fact]
    public async Task WhenOnlyIfCachedWithPreconditionAndStoredResponseIsNot200ThenThePreconditionIsIgnored()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.NotFound, "missing", ("Cache-Control", "max-age=3600"), ("ETag", "\"v1\""));
        using var initialResponse = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);

        using var response = await SendOnlyIfCachedAsync(context, HttpMethod.Get, "only-if-cached", "If-None-Match", "\"v1\"");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("\"v1\"", HttpStatusCode.NotModified)]
    [InlineData("\"v2\"", HttpStatusCode.PartialContent)]
    public async Task WhenOnlyIfCachedWithPreconditionAndRangeThenThePreconditionIsEvaluatedFirst(string entityTag, HttpStatusCode expectedStatusCode)
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=3600"), ("ETag", "\"v1\""));
        await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new CacheControlHeaderValue { OnlyIfCached = true };
        request.Headers.Range = new RangeHeaderValue(0, 1);
        request.Headers.TryAddWithoutValidation("If-None-Match", entityTag);
        using var response = await context.HttpClient.SendAsync(request, XunitCancellationToken);
        Assert.Equal(expectedStatusCode, response.StatusCode);
    }

    [Theory]
    [InlineData("only-if-cached", "If-None-Match", "\"v1\"")]
    [InlineData("only-if-cached, no-store", null, null)]
    public async Task WhenOnlyIfCachedAndStoredResponseIsStaleThen504WithoutContactingTheOrigin(string cacheControl, string? headerName, string? headerValue)
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=60"), ("ETag", "\"v1\""));
        await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);
        context.TimeProvider.Advance(TimeSpan.FromMinutes(2));

        using var response = await SendOnlyIfCachedAsync(context, HttpMethod.Get, cacheControl, headerName, headerValue);
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendOnlyIfCachedAsync(HttpTestContext context, HttpMethod method, string cacheControl, string? headerName, string? headerValue)
    {
        using var request = new HttpRequestMessage(method, "http://example.com/resource");
        request.Headers.TryAddWithoutValidation("Cache-Control", cacheControl);
        if (headerName is not null)
        {
            request.Headers.TryAddWithoutValidation(headerName, headerValue);
        }

        return await context.HttpClient.SendAsync(request, XunitCancellationToken);
    }
}
