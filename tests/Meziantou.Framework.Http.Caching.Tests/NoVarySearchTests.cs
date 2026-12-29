using System.Net;
using Meziantou.Framework.Http.Caching.InMemory;

namespace Meziantou.Framework.Http.Caching.Tests;

/// <summary>Tests for the No-Vary-Search response header (draft-ietf-httpbis-no-vary-search).</summary>
public sealed class NoVarySearchTests
{
    [Fact]
    public async Task ReadmeExample_NoVarySearch()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content", ("Cache-Control", "max-age=3600"), ("No-Vary-Search", "params=(\"utm_source\")"));
        var httpClient = context.HttpClient;

        #region HttpCachingDelegateHandler_NoVarySearch
        // Server responds with:
        // Cache-Control: max-age=3600
        // No-Vary-Search: params=("utm_source")

        using var response1 = await httpClient.GetAsync("https://api.example.com/data?utm_source=newsletter");
        using var response2 = await httpClient.GetAsync("https://api.example.com/data?utm_source=twitter"); // Served from cache
        using var response3 = await httpClient.GetAsync("https://api.example.com/data"); // Served from cache
        Assert.NotNull(response2.Headers.Age); // The cache adds the Age header to the responses it serves
        Assert.NotNull(response3.Headers.Age);
        #endregion
    }

    [Fact]
    public async Task WhenParameterIsIgnoredThenUsesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params=(\"utm_source\")"));

        await context.SnapshotResponse("http://example.com/resource?utm_source=a", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=("utm_source")
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        await context.SnapshotResponse("http://example.com/resource?utm_source=b", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              No-Vary-Search: params=("utm_source")
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenParameterIsIgnoredAndMissingThenUsesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params=(\"id\")"));

        await context.SnapshotResponse("http://example.com/users?id=345", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=("id")
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        await context.SnapshotResponse("http://example.com/users", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              No-Vary-Search: params=("id")
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenAnotherParameterDiffersThenFetchesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "first",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params=(\"id\")"));
        context.AddResponse(HttpStatusCode.OK, "second",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params=(\"id\")"));

        await context.SnapshotResponse("http://example.com/users?id=1&sort=name", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=("id")
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: first
            """);

        await context.SnapshotResponse("http://example.com/users?id=2&sort=date", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=("id")
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: second
            """);
    }

    [Fact]
    public async Task WhenKeyOrderIsIgnoredThenUsesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "key-order"));

        await context.SnapshotResponse("http://example.com/search?a=1&b=2&c=3", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: key-order
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        await context.SnapshotResponse("http://example.com/search?b=2&a=1&c=3", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              No-Vary-Search: key-order
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenKeyOrderIsIgnoredAndParameterIsAddedThenFetchesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "first",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "key-order"));
        context.AddResponse(HttpStatusCode.OK, "second",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "key-order"));

        await context.SnapshotResponse("http://example.com/search?a=1&b=2", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: key-order
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: first
            """);

        await context.SnapshotResponse("http://example.com/search?b=2&a=1&c=3", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: key-order
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: second
            """);
    }

    [Fact]
    public async Task WhenExceptListsTheParameterThenFetchesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "first",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params, except=(\"id\")"));
        context.AddResponse(HttpStatusCode.OK, "second",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params, except=(\"id\")"));

        await context.SnapshotResponse("http://example.com/users?id=1&order=asc", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params, except=("id")
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: first
            """);

        // The order parameter is ignored, so this hits the entry stored for id=1
        await context.SnapshotResponse("http://example.com/users?id=1&order=desc", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              No-Vary-Search: params, except=("id")
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: first
            """);

        await context.SnapshotResponse("http://example.com/users?id=2&order=asc", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params, except=("id")
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: second
            """);
    }

    [Fact]
    public async Task WhenExceptIsUsedWithoutParamsThenAllOtherParametersAreIgnored()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "except=(\"id\")"));

        await context.SnapshotResponse("http://example.com/users?id=1&order=asc&lang=fr", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: except=("id")
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        await context.SnapshotResponse("http://example.com/users?lang=en&id=1", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              No-Vary-Search: except=("id")
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenQueryIsCanonicallyEquivalentThenUsesCache()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "key-order"));

        await context.SnapshotResponse("http://example.com/resource?a=x", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: key-order
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        // The application/x-www-form-urlencoded parser decodes the escapes and drops the empty sequences
        await context.SnapshotResponse("http://example.com/resource?%61=%78&&&", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              No-Vary-Search: key-order
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenHeaderIsInvalidThenQueryIsComparedExactly()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "first",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params=(not-a-string)"));
        context.AddResponse(HttpStatusCode.OK, "second",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params=(not-a-string)"));

        await context.SnapshotResponse("http://example.com/resource?a=1", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=(not-a-string)
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: first
            """);

        await context.SnapshotResponse("http://example.com/resource?a=2", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=(not-a-string)
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: second
            """);
    }

    [Fact]
    public async Task WhenVaryHeaderDoesNotMatchThenFetchesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "en-content",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"),
            ("No-Vary-Search", "params=(\"id\")"));
        context.AddResponse(HttpStatusCode.OK, "fr-content",
            ("Cache-Control", "max-age=3600"),
            ("Vary", "Accept-Language"),
            ("No-Vary-Search", "params=(\"id\")"));

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/users?id=1");
        request1.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request1, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=("id")
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: en-content
            """);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/users?id=2");
        request2.Headers.Add("Accept-Language", "fr-FR");
        await context.SnapshotResponse(request2, """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=("id")
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: fr-content
            """);

        using var request3 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/users?id=3");
        request3.Headers.Add("Accept-Language", "en-US");
        await context.SnapshotResponse(request3, """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              No-Vary-Search: params=("id")
              Vary: Accept-Language
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: en-content
            """);
    }

    [Fact]
    public async Task WhenUnsafeMethodSucceedsThenEntriesAreInvalidated()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params=(\"id\")"));
        context.AddResponse(HttpStatusCode.OK, "posted");
        context.AddResponse(HttpStatusCode.OK, "refreshed",
            ("Cache-Control", "max-age=3600"),
            ("No-Vary-Search", "params=(\"id\")"));

        await context.SnapshotResponse("http://example.com/users?id=1", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=("id")
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);

        await context.SnapshotResponse(HttpMethod.Post, "http://example.com/users?id=1", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: posted
            """);

        await context.SnapshotResponse("http://example.com/users?id=2", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
              No-Vary-Search: params=("id")
            Content:
              Headers:
                Content-Length: 9
                Content-Type: text/plain; charset=utf-8
              Value: refreshed
            """);
    }

    [Fact]
    public async Task WhenStaleThenRevalidatesTheEntryOfAnEquivalentUrl()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=1"),
            ("ETag", "\"v1\""),
            ("No-Vary-Search", "params=(\"utm_source\")"));
        context.AddNotModifiedResponse(
            [("If-None-Match", "\"v1\"")],
            ("Cache-Control", "max-age=3600"),
            ("ETag", "\"v1\""),
            ("No-Vary-Search", "params=(\"utm_source\")"));

        await context.SnapshotResponse("http://example.com/resource?utm_source=a", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=1
              ETag: "v1"
              No-Vary-Search: params=("utm_source")
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(30));

        await context.SnapshotResponse("http://example.com/resource?utm_source=b", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              ETag: "v1"
              No-Vary-Search: params=("utm_source")
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        // The revalidated entry is still reachable from any equivalent URL
        await context.SnapshotResponse("http://example.com/resource?utm_source=c", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=3600
              ETag: "v1"
              No-Vary-Search: params=("utm_source")
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenHeaderIsAbsentThenQueryIsComparedExactly()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "first", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "second", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource?a=1", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: first
            """);

        await context.SnapshotResponse("http://example.com/resource?a=2", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: second
            """);
    }

    [Theory]
    [InlineData("No-Vary-Search", "params=(\"utm\")")]
    [InlineData("Vary", "X-Filter")]
    public async Task WhenAUrlHasManyEntriesThenTheRequestIsNotParsedForEachOfThem(string headerName, string headerValue)
    {
        const int EntryCount = 200;
        var requestCount = 0;
        using var innerHandler = new StubHandler(() =>
        {
            requestCount++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("content") };
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=3600");
            response.Headers.TryAddWithoutValidation(headerName, headerValue);
            return response;
        });
        using var handler = new HttpCachingDelegateHandler(innerHandler, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);
        for (var i = 0; i < EntryCount; i++)
        {
            await SendAsync($"{i}");
        }

        // The query of the request, and its header, have 300 values
        var filter = string.Join("&", Enumerable.Range(0, 300).Select(i => $"p{i}=1"));
        await SendAsync(filter);

        // Everything is in memory: the request is processed by the current thread
        var before = GC.GetAllocatedBytesForCurrentThread();
        await SendAsync(filter);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(EntryCount + 1, requestCount);
        Assert.True(allocated < 2_000_000);

        async Task SendAsync(string value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, headerName is "Vary" ? "http://example.com/resource" : "http://example.com/resource?" + value + "&utm=" + requestCount);
            foreach (var item in value.Split('&'))
            {
                request.Headers.TryAddWithoutValidation("X-Filter", item);
            }

            using var response = await client.SendAsync(request, CancellationToken.None);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private sealed class StubHandler(Func<HttpResponseMessage> createResponse) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(createResponse());
    }
}
