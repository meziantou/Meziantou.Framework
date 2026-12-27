using System.Net;
using Meziantou.Framework.Http.Caching.InMemory;

namespace Meziantou.Framework.Http.Caching.Tests;

/// <summary>Tests for Vary header handling (RFC 7231 Section 7.1.4, RFC 7234 Section 4.1).</summary>
public sealed class VaryHeaderTests
{
    [Fact]
    public async Task ReadmeExample_Vary()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "en-content", ("Cache-Control", "max-age=3600"), ("Vary", "Accept-Language"));
        context.AddResponse(HttpStatusCode.OK, "fr-content", ("Cache-Control", "max-age=3600"), ("Vary", "Accept-Language"));
        var httpClient = context.HttpClient;

        #region HttpCachingDelegateHandler_Vary
        // Server responds with:
        // Cache-Control: max-age=3600
        // Vary: Accept-Language

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
        request1.Headers.Add("Accept-Language", "en-US");
        using var response1 = await httpClient.SendAsync(request1); // Caches with Accept-Language=en-US

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
        request2.Headers.Add("Accept-Language", "fr-FR");
        using var response2 = await httpClient.SendAsync(request2); // Fetches new response and caches separately
        Assert.Null(response2.Headers.Age); // The cache adds the Age header only to the responses it serves
        #endregion

        Assert.Equal("fr-content", await response2.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task WhenVaryHeaderMatchesThenUsesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "en-content",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: en-content
            """);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: en-content
            """);
    }

    [Fact]
    public async Task WhenVaryHeaderDiffersThenfetchesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "en-content",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"));
        context.AddResponse(HttpStatusCode.OK, "fr-content",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: en-content
            """);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Add("Accept-Language", "fr-FR");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: fr-content
            """);
    }

    [Fact]
    public async Task WhenMultipleVaryHeadersThenAllMustMatch()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "json-en",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept, Accept-Language"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Add("Accept", "application/json");
        request1.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary:
                - Accept
                - Accept-Language
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: json-en
            """);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Add("Accept", "application/json");
        request2.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              Vary:
                - Accept
                - Accept-Language
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: json-en
            """);
    }

    [Fact]
    public async Task WhenVaryHeaderOneFieldDiffersThenFetchesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "json-en",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept, Accept-Language"));
        context.AddResponse(HttpStatusCode.OK, "xml-en",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept, Accept-Language"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Add("Accept", "application/json");
        request1.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary:
                - Accept
                - Accept-Language
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: json-en
            """);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Add("Accept", "application/xml");
        request2.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary:
                - Accept
                - Accept-Language
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: xml-en
            """);
    }

    [Fact]
    public async Task WhenVaryStarThenEachRequestUnique()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "response-1",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "*"));
        context.AddResponse(HttpStatusCode.OK, "response-2",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "*"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: *
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: response-1
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: *
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: response-2
            """);
    }

    [Fact]
    public async Task WhenVaryHeaderAbsentInRequestButPresentInCacheThenFetchesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "with-encoding",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Encoding"));
        context.AddResponse(HttpStatusCode.OK, "without-encoding",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Encoding"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Add("Accept-Encoding", "gzip");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Encoding
            Content:
              Headers:
                Content-Length: 13
                Content-Type: text/plain; charset=utf-8
              Value: with-encoding
            """);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        // No Accept-Encoding header
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Encoding
            Content:
              Headers:
                Content-Length: 16
                Content-Type: text/plain; charset=utf-8
              Value: without-encoding
            """);
    }

    [Fact]
    public async Task WhenVaryHeaderAbsentInCacheButPresentInRequestThenFetchesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "without-language",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"));
        context.AddResponse(HttpStatusCode.OK, "french",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"));

        // Stored for a request that carried none of the nominated headers.
        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 16
                Content-Type: text/plain; charset=utf-8
              Value: without-language
            """);

        // RFC 9111 Section 4.1: a nominated field absent from one request and present in the other does not
        // match, so this must not be served the entry above.
        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Add("Accept-Language", "fr-FR");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: french
            """);
    }

    [Fact]
    public async Task WhenVaryHeaderAbsentInBothThenUsesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "without-language",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"));

        // Absent from both requests is a match, so the second one is a hit.
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 16
                Content-Type: text/plain; charset=utf-8
              Value: without-language
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 16
                Content-Type: text/plain; charset=utf-8
              Value: without-language
            """);
    }

    [Fact]
    public async Task WhenSomeVaryHeadersAbsentThenOnlyAnIdenticalRequestMatches()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "first",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept, Accept-Language"));
        context.AddResponse(HttpStatusCode.OK, "second",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept, Accept-Language"));

        // Accept present, Accept-Language absent.
        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Add("Accept", "text/plain");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary:
                - Accept
                - Accept-Language
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: first
            """);

        // Same Accept, but Accept-Language is now present: not a match.
        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Add("Accept", "text/plain");
        request2.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary:
                - Accept
                - Accept-Language
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: second
            """);
    }

    [Fact]
    public async Task WhenVaryStarThenTheResponseIsNotStored()
    {
        var store = new InMemoryHttpCacheStore();
        using var innerHandler = new StubHandler();
        using var handler = new HttpCachingDelegateHandler(innerHandler, store);
        using var client = new HttpClient(handler);

        using var response = await client.GetAsync("http://example.com/resource", CancellationToken.None);
        _ = await response.Content.ReadAsStringAsync(CancellationToken.None);

        // RFC 9111 Section 4.1: an entry stored under "Vary: *" can never be selected for any request, so
        // storing it only takes up room that nothing will ever reclaim.
        Assert.Empty(await store.GetEntriesAsync("GET http://example.com/resource", CancellationToken.None));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership is transferred to the caller")]
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("content") };
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=3600");
            response.Headers.TryAddWithoutValidation("Vary", "*");
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task WhenVaryHeaderCaseInsensitiveThenMatches()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Add("accept-language", "en-US");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenVaryHeaderValueOrderDiffersThenFetchesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"));
        context.AddResponse(HttpStatusCode.OK, "different-content",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request1.Headers.Add("Accept-Language", "en-US, fr-FR");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request2.Headers.Add("Accept-Language", "fr-FR, en-US");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: different-content
            """);
    }

    [Theory]
    [InlineData("Cookie", "a=1")]
    [InlineData("Authorization", "Basic YTpi")]
    [InlineData("Proxy-Authorization", "Basic YTpi")]
    public async Task WhenVaryListsCredentialsThatTheMessageDoesNotHaveThenTheResponseIsNotStored(string headerName, string value)
    {
        using var origin = new CallbackHandler((_, count) => CallbackHandler.CreateResponse(HttpStatusCode.OK, count.ToString(CultureInfo.InvariantCulture), ("Cache-Control", "max-age=60"), ("Vary", "Accept, " + headerName)));
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        // The inner handler may have sent the credentials of a user, that the cache does not know
        Assert.Equal("1", await SendAsync(value: null));
        Assert.Equal("2", await SendAsync(value: null));

        // The cache knows them when the caller sets the header
        Assert.Equal("3", await SendAsync(value));
        Assert.Equal("3", await SendAsync(value));
        Assert.Equal("4", await SendAsync(value + "x"));

        async Task<string> SendAsync(string? value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
            if (value is not null)
            {
                request.Headers.TryAddWithoutValidation(headerName, value);
            }

            using var response = await client.SendAsync(request, CancellationToken.None);
            return await response.Content.ReadAsStringAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("X-User, Accept Language")]
    [InlineData("X-User;")]
    [InlineData("\"X-User\"")]
    [InlineData("X-User; q=1")]
    [InlineData("X-User Accept, *")]
    [InlineData("*;q=1")]
    [InlineData("**")]
    [InlineData("Accept, X-Usér")]
    public async Task WhenVaryCannotBeReadThenTheResponseIsNotStored(string vary)
    {
        await AssertIsNotStored(vary, isSharedCache: false);
        await AssertIsNotStored(vary, isSharedCache: true);

        static async Task AssertIsNotStored(string vary, bool isSharedCache)
        {
            using var origin = new CallbackHandler((request, _) => CallbackHandler.CreateResponse(HttpStatusCode.OK, request.Headers.GetValues("X-User").Single(), ("Cache-Control", "public, max-age=60"), ("Vary", vary)));
            using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore(), new HttpCachingOptions { IsSharedCache = isSharedCache });
            using var client = new HttpClient(handler);
            Assert.Equal("alice", await SendAsUserAsync(client, "alice"));
            Assert.Equal("bob", await SendAsUserAsync(client, "bob"));
            Assert.Equal("bob", await SendAsUserAsync(client, "bob"));
            Assert.Equal(3, origin.RequestCount);
        }
    }

    [Theory]
    [InlineData("X-User")]
    [InlineData(" , x-user ,,Accept\t,")]
    public async Task WhenVaryCanBeReadThenEachVariantIsStored(string vary)
    {
        using var origin = new CallbackHandler((request, _) => CallbackHandler.CreateResponse(HttpStatusCode.OK, request.Headers.GetValues("X-User").Single(), ("Cache-Control", "max-age=60"), ("Vary", vary)));
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);
        Assert.Equal("alice", await SendAsUserAsync(client, "alice"));
        Assert.Equal("bob", await SendAsUserAsync(client, "bob"));
        Assert.Equal("alice", await SendAsUserAsync(client, "alice"));
        Assert.Equal(2, origin.RequestCount);
    }

    [Fact]
    public async Task WhenA304AddsAVaryHeaderThatCannotBeReadThenTheResponseIsNoLongerStored()
    {
        using var origin = new CallbackHandler((request, count) => count switch
        {
            1 => CallbackHandler.CreateResponse(HttpStatusCode.OK, "v1", ("Cache-Control", "max-age=0"), ("ETag", "\"v1\"")),
            2 => CallbackHandler.CreateResponse(HttpStatusCode.NotModified, "", ("Cache-Control", "max-age=60"), ("ETag", "\"v1\""), ("Vary", "X-User;")),
            _ => CallbackHandler.CreateResponse(HttpStatusCode.OK, "v2", ("Cache-Control", "max-age=60")),
        });
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);
        Assert.Equal("v1", await SendAsUserAsync(client, "alice"));
        Assert.Equal("v1", await SendAsUserAsync(client, "alice"));
        Assert.Equal("v2", await SendAsUserAsync(client, "bob"));
    }

    private static async Task<string> SendAsUserAsync(HttpClient client, string user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.TryAddWithoutValidation("X-User", user);
        using var response = await client.SendAsync(request, CancellationToken.None);
        return await response.Content.ReadAsStringAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhenVaryOnAbsentCredentialsIsAllowedThenTheResponseIsStored()
    {
        using var origin = new CallbackHandler((_, count) => CallbackHandler.CreateResponse(HttpStatusCode.OK, count.ToString(CultureInfo.InvariantCulture), ("Cache-Control", "max-age=60"), ("Vary", "Cookie")));
        var store = new InMemoryHttpCacheStore();
        using (var handler = new HttpCachingDelegateHandler(origin, store, new HttpCachingOptions { AllowVaryOnAbsentCredentials = true }))
        using (var client = new HttpClient(handler, disposeHandler: false))
        {
            Assert.Equal("1", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
            Assert.Equal("1", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        }

        // The entry is not used by a cache that does not allow it
        using var secondOrigin = new CallbackHandler((_, _) => CallbackHandler.CreateResponse(HttpStatusCode.OK, "other"));
        using var secondHandler = new HttpCachingDelegateHandler(secondOrigin, store);
        using var secondClient = new HttpClient(secondHandler);
        Assert.Equal("other", await secondClient.GetStringAsync("http://example.com/resource", CancellationToken.None));
    }
}
