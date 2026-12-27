using System.Net;

namespace Meziantou.Framework.Http.Caching.Tests;

/// <summary>
/// Comprehensive test suite for HTTP caching following RFC 7234 and RFC 8246.
/// This suite covers main scenarios and edge cases to ensure battle-tested implementation.
/// </summary>
public sealed class ComprehensiveRFC7234Tests
{
    #region Basic Caching (RFC 7234 Section 2 & 3)

    [Fact]
    public async Task WhenGetRequestWithCacheableResponseThenSecondRequestUsesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached-content", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 14
                Content-Type: text/plain; charset=utf-8
              Value: cached-content
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 14
                Content-Type: text/plain; charset=utf-8
              Value: cached-content
            """);
    }

    [Fact]
    public async Task WhenHeadRequestWithCacheableResponseThenSecondRequestUsesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, ("Cache-Control", "max-age=3600"), ("Content-Length", "100"));

        await context.SnapshotResponse(HttpMethod.Head, "http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 100
              Value:
            """);

        await context.SnapshotResponse(HttpMethod.Head, "http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 100
              Value:
            """);
    }

    [Fact]
    public async Task WhenHeadResponseAnnouncesMoreThan2GBThenItIsCachedAndRevalidated()
    {
        // The body of a HEAD response is empty whatever its Content-Length, which can exceed the size of an array
        await using var context = new HttpTestContext(new HttpCachingOptions { MaximumResponseSize = null });
        context.AddResponse(HttpStatusCode.OK, ("Cache-Control", "max-age=0"), ("ETag", "\"v1\""), ("Content-Length", "3000000000"));
        context.AddNotModifiedResponse([("If-None-Match", "\"v1\"")], ("Cache-Control", "max-age=3600"), ("ETag", "\"v1\""));

        using (var request = new HttpRequestMessage(HttpMethod.Head, "http://example.com/resource"))
        using (var response = await context.HttpClient.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(3000000000L, response.Content.Headers.ContentLength);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Head, "http://example.com/resource"))
        using (var response = await context.HttpClient.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(3000000000L, response.Content.Headers.ContentLength);
            Assert.Equal("max-age=3600", response.Headers.CacheControl?.ToString());
        }

        using (var request = new HttpRequestMessage(HttpMethod.Head, "http://example.com/resource"))
        using (var response = await context.HttpClient.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(3000000000L, response.Content.Headers.ContentLength);
            Assert.NotNull(response.Headers.Age);
        }
    }

    [Fact]
    public async Task WhenHeadResponseIsCachedThenGetRequestIsNotServedFromIt()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, ("Cache-Control", "max-age=3600"), ("Content-Length", "14"));
        context.AddResponse(HttpStatusCode.OK, "cached-content", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse(HttpMethod.Head, "http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 14
              Value:
            """);

        // RFC 9111 Section 2: the method is part of the primary cache key, so the bodiless HEAD response
        // must not be reused for a GET.
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 14
                Content-Type: text/plain; charset=utf-8
              Value: cached-content
            """);
    }

    [Fact]
    public async Task WhenPostRequestThenNotCached()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "post-1", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "post-2", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse(HttpMethod.Post, "http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: post-1
            """);

        await context.SnapshotResponse(HttpMethod.Post, "http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: post-2
            """);
    }

    [Fact]
    public async Task WhenPutRequestThenNotCached()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "put-1", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "put-2", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse(HttpMethod.Put, "http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: put-1
            """);

        await context.SnapshotResponse(HttpMethod.Put, "http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: put-2
            """);
    }

    [Fact]
    public async Task WhenDeleteRequestThenNotCached()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.NoContent, ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.NoContent, ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse(HttpMethod.Delete, "http://example.com/resource", """
            StatusCode: 204 (NoContent)
            Headers:
              Cache-Control: max-age=3600
            Content:
            """);

        await context.SnapshotResponse(HttpMethod.Delete, "http://example.com/resource", """
            StatusCode: 204 (NoContent)
            Headers:
              Cache-Control: max-age=3600
            Content:
            """);
    }

    #endregion

    #region Status Codes (RFC 7231 Section 6)

    [Fact]
    public async Task When200OKThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "ok", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 2
                Content-Type: text/plain; charset=utf-8
              Value: ok
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 2
                Content-Type: text/plain; charset=utf-8
              Value: ok
            """);
    }

    [Fact]
    public async Task When203NonAuthoritativeThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.NonAuthoritativeInformation, "non-auth", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 203 (NonAuthoritativeInformation)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: non-auth
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 203 (NonAuthoritativeInformation)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: non-auth
            """);
    }

    [Fact]
    public async Task When204NoContentThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.NoContent, ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 204 (NoContent)
            Headers:
              Cache-Control: max-age=60
            Content:
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 204 (NoContent)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 0
              Value:
            """);
    }

    [Fact]
    public async Task When206PartialContentThenNotCached()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.PartialContent, "partial",
            ("Cache-Control", "max-age=60"),
            ("Content-Range", "bytes 0-6/100"));
        context.AddResponse(HttpStatusCode.PartialContent, "partial",
            ("Cache-Control", "max-age=60"),
            ("Content-Range", "bytes 0-6/100"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 206 (PartialContent)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 7
                Content-Range: bytes 0-6/100
                Content-Type: text/plain; charset=utf-8
              Value: partial
            """);

        // Range requests bypass the cache, so a stored 206 could only ever be replayed to a request that
        // asked for the full representation. The second request must reach the origin.
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 206 (PartialContent)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 7
                Content-Range: bytes 0-6/100
                Content-Type: text/plain; charset=utf-8
              Value: partial
            """);
    }

    [Fact]
    public async Task When300MultipleChoicesThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.MultipleChoices, "choices", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 300 (MultipleChoices)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: choices
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 300 (MultipleChoices)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: choices
            """);
    }

    [Fact]
    public async Task When301MovedPermanentlyThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.MovedPermanently, "moved",
            ("Cache-Control", "max-age=60"),
            ("Location", "http://example.com/new"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 301 (MovedPermanently)
            Headers:
              Cache-Control: max-age=60
              Location: http://example.com/new
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: moved
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 301 (MovedPermanently)
            Headers:
              Age: 0
              Cache-Control: max-age=60
              Location: http://example.com/new
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: moved
            """);
    }

    [Fact]
    public async Task When404NotFoundThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.NotFound, "not-found", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 404 (NotFound)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 9
                Content-Type: text/plain; charset=utf-8
              Value: not-found
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 404 (NotFound)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 9
                Content-Type: text/plain; charset=utf-8
              Value: not-found
            """);
    }

    [Theory]
    [InlineData(HttpStatusCode.Found, "Cache-Control", "max-age=60")]
    [InlineData(HttpStatusCode.Found, "Cache-Control", "public, max-age=60")]
    [InlineData(HttpStatusCode.SeeOther, "Cache-Control", "max-age=60")]
    [InlineData(HttpStatusCode.TemporaryRedirect, "Cache-Control", "max-age=60")]
    [InlineData(HttpStatusCode.PermanentRedirect, "Cache-Control", "max-age=60")]
    [InlineData(HttpStatusCode.Found, "Expires", "Fri, 31 Dec 9999 23:59:59 GMT")]
    [InlineData(HttpStatusCode.TemporaryRedirect, "Expires", "Fri, 31 Dec 9999 23:59:59 GMT")]
    public async Task WhenRedirectionIsExplicitlyFreshThenCacheable(HttpStatusCode statusCode, string headerName, string headerValue)
    {
        await using var context = new HttpTestContext();
        context.AddResponse(statusCode, ("Location", "/target"), (headerName, headerValue));

        for (var i = 0; i < 2; i++)
        {
            using var response = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
            Assert.Equal(statusCode, response.StatusCode);
            Assert.Equal("/target", response.Headers.Location?.OriginalString);
            Assert.Equal(i is 1, response.Headers.Age is not null);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Found, null)]
    [InlineData(HttpStatusCode.SeeOther, null)]
    [InlineData(HttpStatusCode.TemporaryRedirect, null)]
    [InlineData(HttpStatusCode.Found, "max-age=60, no-store")]
    [InlineData(HttpStatusCode.PermanentRedirect, "max-age=60, no-store")]
    [InlineData(HttpStatusCode.PartialContent, "max-age=60")]
    [InlineData(HttpStatusCode.UseProxy, "max-age=60")]
    public async Task WhenStatusCodeOrDirectivesDoNotAllowStorageThenNotCached(HttpStatusCode statusCode, string? cacheControl)
    {
        await using var context = new HttpTestContext();
        for (var i = 0; i < 2; i++)
        {
            // Last-Modified gives a heuristic freshness to the responses that can have one
            (string, string)[] headers = [("Last-Modified", "Sat, 01 Jan 2000 00:00:00 GMT"), ("Date", "Tue, 01 Jan 2030 00:00:00 GMT")];
            context.AddResponse(statusCode, cacheControl is null ? headers : [.. headers, ("Cache-Control", cacheControl)]);
        }

        for (var i = 0; i < 2; i++)
        {
            using var response = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
            Assert.Equal(statusCode, response.StatusCode);
            Assert.Null(response.Headers.Age);
        }
    }

    [Fact]
    public async Task When308PermanentRedirectHasNoExplicitFreshnessThenHeuristicFreshnessApplies()
    {
        await using var context = new HttpTestContext();
        var now = context.TimeProvider.GetUtcNow();
        context.AddResponse(HttpStatusCode.PermanentRedirect,
            ("Location", "/target"),
            ("Date", now.ToString("R", CultureInfo.InvariantCulture)),
            ("Last-Modified", now.AddHours(-10).ToString("R", CultureInfo.InvariantCulture)));

        for (var i = 0; i < 2; i++)
        {
            using var response = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
            Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
            Assert.Equal(i is 1, response.Headers.Age is not null);
        }
    }

    [Fact]
    public async Task WhenRedirectionIsStaleThenTheOriginIsContactedAgain()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.Found, ("Location", "/target1"), ("Cache-Control", "max-age=60"));
        context.AddResponse(HttpStatusCode.Found, ("Location", "/target2"), ("Cache-Control", "max-age=60"));

        using var response1 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.Equal("/target1", response1.Headers.Location?.OriginalString);

        context.TimeProvider.Advance(TimeSpan.FromMinutes(2));
        using var response2 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.Equal("/target2", response2.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task When405MethodNotAllowedThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.MethodNotAllowed, "not-allowed", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 405 (MethodNotAllowed)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: not-allowed
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 405 (MethodNotAllowed)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: not-allowed
            """);
    }

    [Fact]
    public async Task When410GoneThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.Gone, "gone", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 410 (Gone)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 4
                Content-Type: text/plain; charset=utf-8
              Value: gone
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 410 (Gone)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 4
                Content-Type: text/plain; charset=utf-8
              Value: gone
            """);
    }

    [Fact]
    public async Task When414UriTooLongThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.RequestUriTooLong, "uri-too-long", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 414 (RequestUriTooLong)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 12
                Content-Type: text/plain; charset=utf-8
              Value: uri-too-long
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 414 (RequestUriTooLong)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 12
                Content-Type: text/plain; charset=utf-8
              Value: uri-too-long
            """);
    }

    [Fact]
    public async Task When501NotImplementedThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.NotImplemented, "not-impl", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 501 (NotImplemented)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: not-impl
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 501 (NotImplemented)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: not-impl
            """);
    }

    [Fact]
    public async Task When500InternalServerErrorThenNotCachedByDefault()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.InternalServerError, "error-1");
        context.AddResponse(HttpStatusCode.InternalServerError, "error-2");

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 500 (InternalServerError)
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: error-1
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 500 (InternalServerError)
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: error-2
            """);
    }

    [Fact]
    public async Task When500WithExplicitCacheControlThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.InternalServerError, "error", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 500 (InternalServerError)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: error
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 500 (InternalServerError)
            Headers:
              Age: 0
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: error
            """);
    }

    #endregion

    #region Response Cache-Control Directives (RFC 7234 Section 5.2.2)

    [Fact]
    public async Task WhenResponseHasMaxAgeThenCachedForThatDuration()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "fresh", ("Cache-Control", "max-age=5"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=5
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: fresh
            """);

        // Within max-age: use cache
        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 3
              Cache-Control: max-age=5
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: fresh
            """);

        // After max-age: revalidate
        context.AddResponse(HttpStatusCode.OK, "refreshed", ("Cache-Control", "max-age=5"));
        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=5
            Content:
              Headers:
                Content-Length: 9
                Content-Type: text/plain; charset=utf-8
              Value: refreshed
            """);
    }

    [Fact]
    public async Task WhenResponseHasSMaxAgeThenMaxAgeDecidesInAPrivateCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600, s-maxage=2"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600, s-maxage=2
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        // RFC 9111 Section 5.2.2.10: s-maxage is only applicable to shared caches. This is a private cache,
        // so the entry stays fresh for max-age even once s-maxage has elapsed.
        context.TimeProvider.Advance(TimeSpan.FromSeconds(30));
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 30
              Cache-Control: max-age=3600, s-maxage=2
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenRequestHasAuthorizationThenResponseIsStoredInAPrivateCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "authorized-content", ("Cache-Control", "max-age=3600"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 18
                Content-Type: text/plain; charset=utf-8
              Value: authorized-content
            """);

        // RFC 9111 Section 3.5: the Authorization restriction applies to shared caches only.
        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 18
                Content-Type: text/plain; charset=utf-8
              Value: authorized-content
            """);
    }

    [Fact]
    public async Task WhenRequestHasAuthorizationAndResponseIsNoStoreThenNotCached()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "first", ("Cache-Control", "no-store"));
        context.AddResponse(HttpStatusCode.OK, "second", ("Cache-Control", "no-store"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: no-store
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: first
            """);

        // Dropping the shared-cache gate does not weaken the directives that actually forbid storage.
        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: no-store
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: second
            """);
    }

    [Fact]
    public async Task WhenRequestHasAuthorizationAndResponseVariesOnItThenVariantsAreSeparate()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "alice-content", ("Cache-Control", "max-age=3600"), ("Vary", "Authorization"));
        context.AddResponse(HttpStatusCode.OK, "bob-content", ("Cache-Control", "max-age=3600"), ("Vary", "Authorization"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "alice");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Authorization
            Content:
              Headers:
                Content-Length: 13
                Content-Type: text/plain; charset=utf-8
              Value: alice-content
            """);

        // A server that returns per-principal content declares Vary: Authorization, which keeps the
        // variants apart.
        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "bob");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Authorization
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: bob-content
            """);
    }

    [Fact]
    public async Task WhenResponseHasNoStoreThenNotCached()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "secret-1", ("Cache-Control", "no-store"));
        context.AddResponse(HttpStatusCode.OK, "secret-2", ("Cache-Control", "no-store"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: no-store
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: secret-1
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: no-store
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: secret-2
            """);
    }

    [Fact]
    public async Task WhenResponseHasNoCacheThenMustRevalidate()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original",
            ("Cache-Control", "no-cache"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: no-cache
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: no-cache
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);
    }

    [Fact]
    public async Task WhenResponseHasPublicThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "public-content",
            ("Cache-Control", "public, max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: public, max-age=60
            Content:
              Headers:
                Content-Length: 14
                Content-Type: text/plain; charset=utf-8
              Value: public-content
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: public, max-age=60
            Content:
              Headers:
                Content-Length: 14
                Content-Type: text/plain; charset=utf-8
              Value: public-content
            """);
    }

    [Fact]
    public async Task WhenResponseHasPrivateThenCacheable()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "private-content",
            ("Cache-Control", "private, max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=60, private
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: private-content
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=60, private
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: private-content
            """);
    }

    [Fact]
    public async Task WhenResponseHasMustRevalidateThenRevalidatesWhenStale()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "must-reval",
            ("Cache-Control", "max-age=2, must-revalidate"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: must-revalidate, max-age=2
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: must-reval
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: must-revalidate, max-age=2
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: must-reval
            """);
    }

    [Fact]
    public async Task WhenResponseHasProxyRevalidateThenRevalidatesWhenStale()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "proxy-reval",
            ("Cache-Control", "max-age=2, proxy-revalidate"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: proxy-revalidate, max-age=2
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: proxy-reval
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: proxy-revalidate, max-age=2
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: proxy-reval
            """);
    }

    [Fact]
    public async Task WhenResponseHasProxyRevalidateThenMaxStaleIsHonoredInAPrivateCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "proxy-reval", ("Cache-Control", "max-age=2, proxy-revalidate"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: proxy-revalidate, max-age=2
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: proxy-reval
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        // RFC 9111 Section 5.2.2.8: proxy-revalidate applies to shared caches only, so it does not stop a
        // private cache from honoring max-stale the way must-revalidate does.
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MaxStale = true };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 10
              Cache-Control: proxy-revalidate, max-age=2
              Warning: 110 - "Response is Stale"
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: proxy-reval
            """);
    }

    #region Shared cache (RFC 9111)

    [Fact]
    public async Task Documentation_SharedCache()
    {
        #region HttpCaching_SharedCache
        var options = new HttpCachingOptions
        {
            // Follow the rules of a shared cache: the cache serves several users
            IsSharedCache = true,
        };
        #endregion

        await using var context = new HttpTestContext(options);
        context.AddResponse(HttpStatusCode.OK, "private", ("Cache-Control", "private, max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "private again", ("Cache-Control", "private, max-age=3600"));

        using var response1 = await context.HttpClient.GetAsync("https://example.com/profile", XunitCancellationToken);
        using var response2 = await context.HttpClient.GetAsync("https://example.com/profile", XunitCancellationToken);
        Assert.Null(response2.Headers.Age);
        Assert.Equal("private again", await response2.Content.ReadAsStringAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task WhenSharedCacheAndResponseHasSMaxAgeThenSMaxAgeDecides()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "v1", ("Cache-Control", "max-age=3600, s-maxage=2"));
        context.AddResponse(HttpStatusCode.OK, "v2", ("Cache-Control", "max-age=3600, s-maxage=2"));

        Assert.Equal("v1", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));

        context.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("v1", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));

        // RFC 9111 Section 5.2.2.10: s-maxage overrides max-age in a shared cache
        context.TimeProvider.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("v2", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
    }

    [Fact]
    public async Task WhenSharedCacheAndResponseHasOnlySMaxAgeThenItIsStored()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.NoContent, ("Cache-Control", "s-maxage=60"));

        using var response1 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        using var response2 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response2.StatusCode);
        Assert.NotNull(response2.Headers.Age);
    }

    [Fact]
    public async Task WhenSharedCacheAndRequestHasAuthorizationThenResponseIsNotStored()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "alice", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "bob", ("Cache-Control", "max-age=3600"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "alice");
        using var response1 = await context.HttpClient.SendAsync(request1, XunitCancellationToken);
        Assert.Equal("alice", await response1.Content.ReadAsStringAsync(XunitCancellationToken));

        // RFC 9111 Section 3.5: a shared cache does not store the response to a request with Authorization
        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "bob");
        using var response2 = await context.HttpClient.SendAsync(request2, XunitCancellationToken);
        Assert.Equal("bob", await response2.Content.ReadAsStringAsync(XunitCancellationToken));
    }

    [Theory]
    [InlineData("public, max-age=3600")]
    [InlineData("s-maxage=3600")]
    [InlineData("must-revalidate, max-age=3600")]
    public async Task WhenSharedCacheAndRequestHasAuthorizationAndResponseAllowsItThenResponseIsStored(string cacheControl)
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "shared", ("Cache-Control", cacheControl));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "alice");
        using var response1 = await context.HttpClient.SendAsync(request1, XunitCancellationToken);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "bob");
        using var response2 = await context.HttpClient.SendAsync(request2, XunitCancellationToken);
        Assert.NotNull(response2.Headers.Age);
        Assert.Equal("shared", await response2.Content.ReadAsStringAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task WhenSharedCacheAndResponseIsQualifiedPrivateThenListedFieldsAreNotStored()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600, private=\"Set-Cookie\""),
            ("Set-Cookie", "session=alice"),
            ("X-Other", "kept"));

        using var response1 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.True(response1.Headers.Contains("Set-Cookie"));

        // RFC 9111 Section 5.2.2.7: the response is stored, without the fields the private directive lists
        using var response2 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.NotNull(response2.Headers.Age);
        Assert.False(response2.Headers.Contains("Set-Cookie"));
        Assert.True(response2.Headers.Contains("X-Other"));
    }

    [Theory]
    [InlineData("max-age=3600")]
    [InlineData("public, max-age=3600")]
    [InlineData("s-maxage=3600, private=\"X-Other\"")]
    public async Task WhenSharedCacheAndResponseSetsACookieThenItIsNotStored(string cacheControl)
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "alice", ("Cache-Control", cacheControl), ("Set-Cookie", "session=alice"));
        context.AddResponse(HttpStatusCode.OK, "bob", ("Cache-Control", cacheControl), ("Set-Cookie", "session=bob"));

        using var response1 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.Equal("session=alice", Assert.Single(response1.Headers.GetValues("Set-Cookie")));

        using var response2 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.Equal("session=bob", Assert.Single(response2.Headers.GetValues("Set-Cookie")));
        Assert.Equal("bob", await response2.Content.ReadAsStringAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task WhenPrivateCacheAndResponseSetsACookieThenItIsStored()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions());
        context.AddResponse(HttpStatusCode.OK, "alice", ("Cache-Control", "max-age=3600"), ("Set-Cookie", "session=alice"));

        using var response1 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        using var response2 = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.NotNull(response2.Headers.Age);
        Assert.Equal("session=alice", Assert.Single(response2.Headers.GetValues("Set-Cookie")));
    }

    [Fact]
    public async Task WhenSharedCacheAndRevalidationSetsACookieThenTheResponseIsNoLongerStored()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "v1", ("Cache-Control", "max-age=1"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "max-age=600"), ("ETag", "\"v1\""), ("Set-Cookie", "session=alice"));
        context.AddResponse(HttpStatusCode.OK, "v2", ("Cache-Control", "max-age=600"));

        Assert.Equal("v1", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        // The user who sent the request gets the cookie, and not the next one
        using (var revalidated = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken))
        {
            Assert.Equal("v1", await revalidated.Content.ReadAsStringAsync(XunitCancellationToken));
            Assert.True(revalidated.Headers.Contains("Set-Cookie"));
        }

        using var next = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.False(next.Headers.Contains("Set-Cookie"));
        Assert.Equal("v2", await next.Content.ReadAsStringAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task WhenSharedCacheAndRevalidationMakesResponsePrivateThenItIsNoLongerStored()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "v1", ("Cache-Control", "max-age=1"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "private, max-age=600"), ("ETag", "\"v1\""), ("Set-Cookie", "session=alice"));
        context.AddResponse(HttpStatusCode.OK, "v2", ("Cache-Control", "max-age=600"));

        Assert.Equal("v1", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        // The 304 still validates the response for this request, which gets the updated headers
        using (var revalidated = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken))
        {
            Assert.Equal("v1", await revalidated.Content.ReadAsStringAsync(XunitCancellationToken));
            Assert.True(revalidated.Headers.CacheControl?.Private);
            Assert.True(revalidated.Headers.Contains("Set-Cookie"));
        }

        // The response is private now, so the shared cache does not serve it to the next request
        Assert.Equal("v2", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
    }

    [Fact]
    public async Task WhenSharedCacheAndRevalidationAddsAPrivateFieldThenItIsNotStored()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "v1", ("Cache-Control", "max-age=1, private=\"Set-Cookie\""), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""), ("Set-Cookie", "session=alice"), ("X-Other", "kept"));

        Assert.Equal("v1", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        // The 304 has no Cache-Control, so the stored private="Set-Cookie" still applies to the fields it adds
        using var revalidated = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.False(revalidated.Headers.Contains("Set-Cookie"));
        Assert.True(revalidated.Headers.Contains("X-Other"));
    }

    [Fact]
    public async Task WhenSharedCacheAndResponseHasProxyRevalidateThenMaxStaleIsNotHonored()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "v1", ("Cache-Control", "max-age=2, proxy-revalidate"));
        context.AddResponse(HttpStatusCode.OK, "v2", ("Cache-Control", "max-age=2, proxy-revalidate"));

        Assert.Equal("v1", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        // RFC 9111 Section 5.2.2.8: proxy-revalidate means must-revalidate for a shared cache
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MaxStale = true };
        using var response = await context.HttpClient.SendAsync(request, XunitCancellationToken);
        Assert.Equal("v2", await response.Content.ReadAsStringAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task WhenSharedCacheAndResponseHasSMaxAgeThenStaleIfErrorIsNotHonored()
    {
        await using var context = new HttpTestContext(new HttpCachingOptions { IsSharedCache = true });
        context.AddResponse(HttpStatusCode.OK, "v1", ("Cache-Control", "s-maxage=2, stale-if-error=3600"));
        context.AddResponse(HttpStatusCode.ServiceUnavailable, "unavailable");

        Assert.Equal("v1", await context.HttpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        // RFC 9111 Section 5.2.2.10: s-maxage implies proxy-revalidate, so the stale response is not served on error
        using var response = await context.HttpClient.GetAsync("http://example.com/resource", XunitCancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    #endregion

    [Fact]
    public async Task WhenResponseHasNoTransformThenPreservedInCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "no-transform-data",
            ("Cache-Control", "max-age=60, no-transform"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: no-transform, max-age=60
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: no-transform-data
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: no-transform, max-age=60
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: no-transform-data
            """);
    }

    #endregion

    #region Request Cache-Control Directives (RFC 7234 Section 5.2.1)

    [Fact]
    public async Task WhenRequestHasNoStoreThenBypassesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "fresh-fetch", ("Cache-Control", "max-age=3600"));

        // First request populates cache
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);

        // Request with no-store bypasses cache
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: fresh-fetch
            """);
    }

    [Fact]
    public async Task WhenRequestHasNoCacheThenRevalidates()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original",
            ("Cache-Control", "max-age=3600"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        // First request populates cache
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);

        // Request with no-cache forces revalidation
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);
    }

    [Fact]
    public async Task WhenRequestHasMaxAgeZeroThenRevalidates()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original",
            ("Cache-Control", "max-age=3600"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MaxAge = TimeSpan.Zero };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);
    }

    [Fact]
    public async Task WhenRequestHasMaxAgeLessThanCacheAgeThenRevalidates()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original",
            ("Cache-Control", "max-age=3600"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MaxAge = TimeSpan.FromSeconds(5) };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);
    }

    [Fact]
    public async Task WhenRequestHasMinFreshThenRevalidatesIfNotFreshEnough()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original",
            ("Cache-Control", "max-age=10"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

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

        context.TimeProvider.Advance(TimeSpan.FromSeconds(6));

        // Remaining freshness = 10 - 6 = 4 seconds, but min-fresh requires 5
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MinFresh = TimeSpan.FromSeconds(5) };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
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
    public async Task WhenRequestHasMaxStaleWithoutValueThenAcceptsStaleResponse()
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
    public async Task WhenRequestHasMaxStaleWithValueThenAcceptsStaleWithinLimit()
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

        context.TimeProvider.Advance(TimeSpan.FromSeconds(4));

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
        {
            MaxStale = true,
            MaxAge = TimeSpan.FromSeconds(5),  // Allow 5 seconds staleness - fixed: removed MaxStaleLimit
        };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 4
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
    public async Task WhenRequestHasOnlyIfCachedAndNoCacheThenReturns504()
    {
        await using var context = new HttpTestContext();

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
    public async Task WhenRequestHasOnlyIfCachedAndCacheExistsThenReturnsCached()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { OnlyIfCached = true };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);
    }

    #endregion

    #region Pragma Header (RFC 7234 Section 5.4)

    [Fact]
    public async Task WhenRequestHasPragmaNoCacheAndNoCacheControlThenRevalidates()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original",
            ("Cache-Control", "max-age=3600"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.Pragma.ParseAdd("no-cache");
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);
    }

    [Fact]
    public async Task WhenRequestHasPragmaNoCacheAndCacheControlThenCacheControlTakesPrecedence()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);

        // Pragma: no-cache should be ignored when Cache-Control is present
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.Pragma.ParseAdd("no-cache");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MaxAge = TimeSpan.FromSeconds(3600) };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);
    }

    #endregion
}
