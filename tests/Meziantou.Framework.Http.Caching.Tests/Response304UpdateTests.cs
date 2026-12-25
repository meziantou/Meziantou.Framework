using Meziantou.Framework.Http.Caching.InMemory;
using Microsoft.Extensions.Time.Testing;
using System.Net;

namespace Meziantou.Framework.Http.Caching.Tests;

public class Response304UpdateTests
{
    [Fact]
    public async Task When304ResponseHasMismatchedETagThenFetchesFullResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=0"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "max-age=600"), ("ETag", "\"v2\""));
        context.AddResponse(HttpStatusCode.OK, "replacement", ("Cache-Control", "max-age=600"), ("ETag", "\"v2\""));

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
              Cache-Control: max-age=600
              ETag: "v2"
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: replacement
            """);
    }

    [Fact]
    public async Task When304ResponseHasMismatchedLastModifiedThenFetchesFullResponse()
    {
        await using var context = new HttpTestContext();
        var oldLastModified = context.TimeProvider.GetUtcNow().AddDays(-2);
        var newLastModified = context.TimeProvider.GetUtcNow().AddDays(-1);

        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=0"), ("Last-Modified", oldLastModified.ToString("R")));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "max-age=600"), ("Last-Modified", newLastModified.ToString("R")));
        context.AddResponse(HttpStatusCode.OK, "replacement", ("Cache-Control", "max-age=600"), ("Last-Modified", newLastModified.ToString("R")));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=0
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Thu, 30 Dec 1999 00:00:00 GMT
              Value: content
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=600
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Fri, 31 Dec 1999 00:00:00 GMT
              Value: replacement
            """);
    }

    [Fact]
    public async Task When304ResponseHasNewExpiresThenCachedExpiresUpdated()
    {
        await using var context = new HttpTestContext();
        var oldExpires = context.TimeProvider.GetUtcNow().AddMinutes(1);
        var newExpires = context.TimeProvider.GetUtcNow().AddHours(1);

        context.AddResponse(HttpStatusCode.OK, "content", ("Expires", oldExpires.ToString("R")));
        context.AddResponse(HttpStatusCode.NotModified, ("Expires", newExpires.ToString("R")));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
                Expires: Sat, 01 Jan 2000 00:01:00 GMT
              Value: content
            """);

        // Advance time to make original expires stale
        context.TimeProvider.Advance(TimeSpan.FromMinutes(2));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 304 (NotModified)
            Content:
              Headers:
                Expires: Sat, 01 Jan 2000 01:00:00 GMT
              Value:
            """);
    }

    [Fact]
    public async Task When304ResponseHasMatchingETagThenReplacesStoredHeaders()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=0"), ("ETag", "\"v1\""), ("X-Version", "old"));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "max-age=600"), ("ETag", "\"v1\""), ("X-Version", "new"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=0
              ETag: "v1"
              X-Version: old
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
              Cache-Control: max-age=600
              ETag: "v1"
              X-Version: new
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task When304ResponseHasDateHeaderThenResponseDateUpdated()
    {
        await using var context = new HttpTestContext();
        var oldDate = context.TimeProvider.GetUtcNow();


        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=0"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "max-age=600"));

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

        context.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task When304ResponseHasAgeHeaderThenAgeValueUpdated()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=0"), ("ETag", "\"v1\""), ("Age", "5"));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "max-age=600"), ("Age", "20"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 5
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
              Age: 20
              Cache-Control: max-age=600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task When304ResponseDropsImmutableThenTheEntryIsRevalidatedAgain()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=1, immutable"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "max-age=600"), ("ETag", "\"v1\""));
        context.AddNotModifiedResponse([("If-None-Match", "\"v1\"")], ("Cache-Control", "max-age=600"), ("ETag", "\"v1\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=1, immutable
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        // Stale, so it revalidates; the 304 replaces the stored Cache-Control, which no longer has immutable.
        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        // RFC 8246: immutable suppresses revalidation for a fresh entry. It is gone now, so a no-cache
        // request revalidates instead of being served straight from the cache.
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
        await context.SnapshotResponse(request, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task When304ResponseDropsStaleIfErrorThenTheWindowIsGone()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=1, stale-if-error=600"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "max-age=1"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.ServiceUnavailable, "unavailable");

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=1, stale-if-error=600
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        // The 304 carries no Date, but it confirms the response: its age restarts from the time at which it is received.
        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=1
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        // The stale-if-error window was dropped by the 304, so a failing origin is no longer masked.
        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 503 (ServiceUnavailable)
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: unavailable
            """);
    }

    [Fact]
    public async Task When304ResponseDoesNotHaveCacheControlThenOriginalPreserved()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=0"), ("ETag", "\"v1\""));
        // No Cache-Control in 304 response
        context.AddResponse(HttpStatusCode.NotModified);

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
    public async Task When304HasTheSameMaxAgeThenTheResponseIsFreshAgain()
    {
        var timeProvider = new FakeTimeProvider();
        using var origin = new CallbackHandler((request, _) => request.Headers.IfNoneMatch.Count > 0
            ? CallbackHandler.CreateResponse(HttpStatusCode.NotModified, content: null, ("ETag", "\"v1\""), ("Cache-Control", "max-age=60"))
            : CallbackHandler.CreateResponse(HttpStatusCode.OK, "content", ("ETag", "\"v1\""), ("Cache-Control", "max-age=60"), ("Age", "30")));
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore(), new HttpCachingOptions { TimeProvider = timeProvider });
        using var client = new HttpClient(handler);

        using var response1 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        timeProvider.Advance(TimeSpan.FromSeconds(61));
        using var response2 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        Assert.Equal(TimeSpan.Zero, response2.Headers.Age);
        Assert.Equal(2, origin.RequestCount);

        // The responses are not validated again before 60 seconds
        timeProvider.Advance(TimeSpan.FromSeconds(59));
        using var response3 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        Assert.Equal(TimeSpan.FromSeconds(59), response3.Headers.Age);
        Assert.Equal(2, origin.RequestCount);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        using var response4 = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        Assert.Equal(3, origin.RequestCount);
    }

    [Theory]
    [InlineData("Cache-Control", "no-store")]
    [InlineData("Cache-Control", "no-store, max-age=-1")]
    [InlineData("Vary", "*")]
    [InlineData("Vary", "Cookie")]
    public async Task When304PreventsStoringThenTheEntryIsRemoved(string name, string value)
    {
        using var origin = new CallbackHandler((request, _) => request.Headers.IfNoneMatch.Count > 0
            ? CallbackHandler.CreateResponse(HttpStatusCode.NotModified, content: null, ("ETag", "\"v1\""), (name, value))
            : CallbackHandler.CreateResponse(HttpStatusCode.OK, "content", ("ETag", "\"v1\""), ("Cache-Control", "max-age=0")));
        var store = new InMemoryHttpCacheStore();
        using var handler = new HttpCachingDelegateHandler(origin, store);
        using var client = new HttpClient(handler);

        Assert.Equal("content", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Single(await store.GetEntriesAsync("GET http://example.com/resource", CancellationToken.None));
        Assert.Equal("content", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Empty(await store.GetEntriesAsync("GET http://example.com/resource", CancellationToken.None));
    }

    [Fact]
    public async Task WhenVaryIsPrivateAndThe304HasNoVaryThenTheEntryOnlyAnswersItsVariant()
    {
        using var origin = new CallbackHandler((request, _) =>
        {
            var language = request.Headers.AcceptLanguage.ToString();
            return request.Headers.IfNoneMatch.Count > 0
                ? CallbackHandler.CreateResponse(HttpStatusCode.NotModified, content: null, ("ETag", "\"" + language + "\""), ("Cache-Control", "max-age=60"))
                : CallbackHandler.CreateResponse(HttpStatusCode.OK, "content " + language, ("ETag", "\"" + language + "\""), ("Cache-Control", "max-age=0, private=\"Vary\""), ("Vary", "Accept-Language"));
        });
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore(), new HttpCachingOptions { IsSharedCache = true });
        using var client = new HttpClient(handler);

        Assert.Equal("content en", await SendAsync("en"));
        Assert.Equal("content en", await SendAsync("en"));
        Assert.Equal(2, origin.RequestCount);
        Assert.Equal("content fr", await SendAsync("fr"));
        Assert.Equal("content en", await SendAsync("en"));
        Assert.Equal(3, origin.RequestCount);

        async Task<string> SendAsync(string language)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
            using var response = await client.SendAsync(request, CancellationToken.None);
            return await response.Content.ReadAsStringAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.OK, false)]
    [InlineData(HttpStatusCode.NotModified, true)]
    [InlineData(HttpStatusCode.NotModified, false)]
    public async Task WhenAnInnerHandlerAddsTheTokenOfTheUserThenASharedCacheDoesNotStoreTheRevalidatedResponse(HttpStatusCode statusCode, bool sendsAnotherRequest)
    {
        var user = "a";
        using var origin = new CallbackHandler((request, count) =>
        {
            var sentRequest = sendsAnotherRequest ? new HttpRequestMessage(request.Method, request.RequestUri) : request;
            sentRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + user);
            var response = count is 1 ? CallbackHandler.CreateResponse(HttpStatusCode.OK, "public", ("ETag", "\"v1\""), ("Cache-Control", "public, max-age=0"))
                : statusCode is HttpStatusCode.NotModified && request.Headers.IfNoneMatch.Count > 0 ? CallbackHandler.CreateResponse(HttpStatusCode.NotModified, content: null, ("ETag", "\"v1\""), ("Cache-Control", "max-age=60"))
                : CallbackHandler.CreateResponse(HttpStatusCode.OK, "response of " + user, ("ETag", "\"v2\""), ("Cache-Control", "max-age=60"));
            response.RequestMessage = sentRequest;
            return response;
        });
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore(), new HttpCachingOptions { IsSharedCache = true });
        using var client = new HttpClient(handler);

        Assert.Equal("public", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(statusCode is HttpStatusCode.OK ? "response of a" : "public", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));

        user = "b";
        Assert.Equal("response of b", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(3, origin.RequestCount);
    }

    [Fact]
    public async Task When304AddsVaryThenTheEntryOnlyAnswersItsVariant()
    {
        using var origin = new CallbackHandler((request, _) =>
        {
            var language = request.Headers.AcceptLanguage.ToString();
            if (request.Headers.IfNoneMatch.Count > 0 && language is "en")
                return CallbackHandler.CreateResponse(HttpStatusCode.NotModified, content: null, ("ETag", "\"v1\""), ("Cache-Control", "max-age=60"), ("Vary", "Accept-Language"));

            return CallbackHandler.CreateResponse(HttpStatusCode.OK, "content " + language, ("ETag", "\"v1\""), ("Cache-Control", "max-age=0"));
        });
        var store = new InMemoryHttpCacheStore();
        using var handler = new HttpCachingDelegateHandler(origin, store);
        using var client = new HttpClient(handler);

        Assert.Equal("content en", await SendAsync("en"));
        Assert.Equal("content en", await SendAsync("en"));
        var entry = Assert.Single(await store.GetEntriesAsync("GET http://example.com/resource", CancellationToken.None));
        Assert.Equal("en", entry.SecondaryKeyHeaders?["Accept-Language"]);

        Assert.Equal("content en", await SendAsync("en"));
        Assert.Equal(2, origin.RequestCount);
        Assert.Equal("content fr", await SendAsync("fr"));
        Assert.Equal(3, origin.RequestCount);

        async Task<string> SendAsync(string language)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
            using var response = await client.SendAsync(request, CancellationToken.None);
            return await response.Content.ReadAsStringAsync(CancellationToken.None);
        }
    }
}
