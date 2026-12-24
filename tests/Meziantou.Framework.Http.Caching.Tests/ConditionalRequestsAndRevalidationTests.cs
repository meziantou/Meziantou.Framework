using System.Net;
using Meziantou.Framework.Http.Caching.InMemory;

namespace Meziantou.Framework.Http.Caching.Tests;

/// <summary>Tests for conditional requests and revalidation (RFC 7232, RFC 7234 Section 4.3).</summary>
public sealed class ConditionalRequestsAndRevalidationTests
{
    [Fact]
    public async Task Documentation_FreshnessAndRevalidation()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "v1", ("Cache-Control", "max-age=60"), ("ETag", "\"v1\""));
        context.AddNotModifiedResponse([("If-None-Match", "\"v1\"")], ("Cache-Control", "max-age=60"), ("ETag", "\"v1\""));
        var httpClient = context.HttpClient;
        var timeProvider = context.TimeProvider;

        #region HttpCaching_FreshnessAndRevalidation
        // The server answers with:
        // Cache-Control: max-age=60
        // ETag: "v1"
        using var response1 = await httpClient.GetAsync("https://example.com/data");

        // The response is fresh for 60 seconds: the cache serves it without contacting the server
        timeProvider.Advance(TimeSpan.FromSeconds(30));
        using var response2 = await httpClient.GetAsync("https://example.com/data");
        Assert.Equal(TimeSpan.FromSeconds(30), response2.Headers.Age);

        // The response is stale: the cache sends If-None-Match: "v1", the server answers
        // 304 Not Modified, and the cache serves the stored response again
        timeProvider.Advance(TimeSpan.FromSeconds(60));
        using var response3 = await httpClient.GetAsync("https://example.com/data");
        Assert.Equal(HttpStatusCode.OK, response3.StatusCode);
        Assert.Equal("v1", await response3.Content.ReadAsStringAsync());
        #endregion
    }

    #region ETag-based Revalidation (RFC 7232 Section 2.3 & 3.1)

    [Fact]
    public async Task WhenStaleResponseHasETagThenRevalidatesWithIfNoneMatch()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original",
            ("Cache-Control", "max-age=2"),
            ("ETag", "\"abc123\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "\"abc123\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
              ETag: "abc123"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=2
              ETag: "abc123"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);
    }

    [Fact]
    public async Task When304ResponseThenUpdatesStoredHeaders()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=2"),
            ("ETag", "\"v1\""),
            ("X-Custom", "old-value"));
        context.AddNotModifiedResponse(expectedRequestHeaders: [("If-None-Match", "\"v1\"")],
            ("ETag", "\"v1\""),
            ("Cache-Control", "max-age=10"),
            ("X-Custom", "new-value"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
              ETag: "v1"
              X-Custom: old-value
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
              Age: 0
              Cache-Control: max-age=10
              ETag: "v1"
              X-Custom: new-value
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 5
              Cache-Control: max-age=10
              ETag: "v1"
              X-Custom: new-value
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task When304ResponseWithoutETagThenUsesStoredResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=2"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified, ("Cache-Control", "max-age=10"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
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
              Age: 0
              Cache-Control: max-age=10
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 5
              Cache-Control: max-age=10
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    [Fact]
    public async Task WhenETagChangedThenStoresNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "v1-content",
            ("Cache-Control", "max-age=2"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.OK, "v2-content",
            ("Cache-Control", "max-age=10"),
            ("ETag", "\"v2\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: v1-content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=10
              ETag: "v2"
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: v2-content
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 5
              Cache-Control: max-age=10
              ETag: "v2"
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: v2-content
            """);
    }

    [Fact]
    public async Task WhenWeakETagThenRevalidatesSuccessfully()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "content",
            ("Cache-Control", "max-age=2"),
            ("ETag", "W/\"weak-tag\""));
        context.AddResponse(HttpStatusCode.NotModified, ("ETag", "W/\"weak-tag\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
              ETag: W/"weak-tag"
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
              Age: 0
              Cache-Control: max-age=2
              ETag: W/"weak-tag"
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: content
            """);
    }

    #endregion

    #region Last-Modified-based Revalidation (RFC 7232 Section 2.2 & 3.3)

    [Fact]
    public async Task WhenStaleResponseHasLastModifiedThenRevalidatesWithIfModifiedSince()
    {
        await using var context = new HttpTestContext();
        var lastModified = context.TimeProvider.GetUtcNow().AddHours(-1);
        context.AddResponse(HttpStatusCode.OK, "original",
            ("Cache-Control", "max-age=2"),
            ("Last-Modified", lastModified.ToString("R")));
        context.AddResponse(HttpStatusCode.NotModified, ("Last-Modified", lastModified.ToString("R")));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Fri, 31 Dec 1999 23:00:00 GMT
              Value: original
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=2
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Fri, 31 Dec 1999 23:00:00 GMT
              Value: original
            """);
    }

    [Fact]
    public async Task WhenBothETagAndLastModifiedThenPrefersETag()
    {
        await using var context = new HttpTestContext();
        var lastModified = context.TimeProvider.GetUtcNow().AddHours(-1);
        context.AddResponse(HttpStatusCode.OK, "original",
            ("Cache-Control", "max-age=2"),
            ("ETag", "\"v1\""),
            ("Last-Modified", lastModified.ToString("R")));
        context.AddResponse(HttpStatusCode.NotModified,
            ("ETag", "\"v1\""),
            ("Last-Modified", lastModified.ToString("R")));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Fri, 31 Dec 1999 23:00:00 GMT
              Value: original
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 0
              Cache-Control: max-age=2
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
                Last-Modified: Fri, 31 Dec 1999 23:00:00 GMT
              Value: original
            """);
    }

    #endregion

    #region If-None-Match: "*" for Unsafe Methods (RFC 7232 Section 3.2)

    [Fact]
    public async Task WhenPutWithIfNoneMatchStarAndNoResourceThenSucceeds()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.Created, "created",
            ("ETag", "\"v1\""),
            ("Location", "http://example.com/resource"));

        using var request = new HttpRequestMessage(HttpMethod.Put, "http://example.com/resource");
        request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        request.Content = new StringContent("new content");

        await context.SnapshotResponse(request, """
            StatusCode: 201 (Created)
            Headers:
              ETag: "v1"
              Location: http://example.com/resource
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: created
            """);
    }

    [Fact]
    public async Task WhenPutWithIfNoneMatchStarAndResourceExistsThenReturns412()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.PreconditionFailed);

        using var request = new HttpRequestMessage(HttpMethod.Put, "http://example.com/resource");
        request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        request.Content = new StringContent("attempt to create");

        await context.SnapshotResponse(request, """
            StatusCode: 412 (PreconditionFailed)
            Content:
            """);
    }

    [Fact]
    public async Task WhenMultiplePutsWithIfNoneMatchStarThenOnlyFirstSucceeds()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.Created, "first-created",
            ("ETag", "\"v1\""),
            ("Location", "http://example.com/resource"));
        context.AddResponse(HttpStatusCode.PreconditionFailed);

        using var request1 = new HttpRequestMessage(HttpMethod.Put, "http://example.com/resource");
        request1.Headers.TryAddWithoutValidation("If-None-Match", "*");
        request1.Content = new StringContent("first client");

        await context.SnapshotResponse(request1, """
            StatusCode: 201 (Created)
            Headers:
              ETag: "v1"
              Location: http://example.com/resource
            Content:
              Headers:
                Content-Length: 13
                Content-Type: text/plain; charset=utf-8
              Value: first-created
            """);

        using var request2 = new HttpRequestMessage(HttpMethod.Put, "http://example.com/resource");
        request2.Headers.TryAddWithoutValidation("If-None-Match", "*");
        request2.Content = new StringContent("second client");

        await context.SnapshotResponse(request2, """
            StatusCode: 412 (PreconditionFailed)
            Content:
            """);
    }

    #endregion

    #region Revalidation Failures

    [Fact]
    public async Task WhenRevalidationReturns200ThenUsesNewResponse()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "old",
            ("Cache-Control", "max-age=2"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.OK, "new",
            ("Cache-Control", "max-age=10"),
            ("ETag", "\"v2\""));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 3
                Content-Type: text/plain; charset=utf-8
              Value: old
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=10
              ETag: "v2"
            Content:
              Headers:
                Content-Length: 3
                Content-Type: text/plain; charset=utf-8
              Value: new
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(5));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Age: 5
              Cache-Control: max-age=10
              ETag: "v2"
            Content:
              Headers:
                Content-Length: 3
                Content-Type: text/plain; charset=utf-8
              Value: new
            """);
    }

    [Fact]
    public async Task WhenRevalidationReturns404ThenStoresNewError()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "exists",
            ("Cache-Control", "max-age=2"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotFound, "gone", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: exists
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(3));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 404 (NotFound)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 4
                Content-Type: text/plain; charset=utf-8
              Value: gone
            """);

        context.TimeProvider.Advance(TimeSpan.FromSeconds(30));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 404 (NotFound)
            Headers:
              Age: 30
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 4
                Content-Type: text/plain; charset=utf-8
              Value: gone
            """);
    }

    [Fact]
    public async Task WhenRevalidationReturns500ThenServesStaleIfAllowed()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached",
            ("Cache-Control", "max-age=2, stale-if-error=60"),
            ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.InternalServerError, "error");

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=2, stale-if-error=60
              ETag: "v1"
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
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
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: cached
            """);
    }

    #endregion

    #region Caller-issued conditional requests

    [Fact]
    public async Task WhenRequestAlreadyHasConditionalHeadersThenTheCacheIsBypassed()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=3600"), ("ETag", "\"v1\""));
        context.AddResponse(HttpStatusCode.NotModified);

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

        // The caller performs its own validation. Even though a fresh entry is stored, the request must
        // reach the origin so the caller receives the 304 it asked for instead of a cached 200.
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.TryAddWithoutValidation("If-None-Match", "\"v1\"");
        await context.SnapshotResponse(request, """
            StatusCode: 304 (NotModified)
            Content:
            """);
    }

    [Fact]
    public async Task WhenRevalidatingThenRequestOptionsAndVersionArePreserved()
    {
        using var innerHandler = new RecordingHandler();
        innerHandler.AddResponse(static () => CreateResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=0"), ("ETag", "\"v1\"")));
        innerHandler.AddResponse(static () => CreateResponse(HttpStatusCode.NotModified));

        using var handler = new HttpCachingDelegateHandler(innerHandler, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        using var firstRequest = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        using var firstResponse = await client.SendAsync(firstRequest, CancellationToken.None);

        var optionKey = new HttpRequestOptionsKey<string>("test-option");
        using var secondRequest = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource")
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        secondRequest.Options.Set(optionKey, "option-value");
        using var secondResponse = await client.SendAsync(secondRequest, CancellationToken.None);

        var revalidationRequest = innerHandler.Requests[^1];
        Assert.True(revalidationRequest.Options.TryGetValue(optionKey, out var optionValue));
        Assert.Equal("option-value", optionValue);
        Assert.Equal(HttpVersion.Version20, revalidationRequest.Version);
        Assert.Equal(HttpVersionPolicy.RequestVersionExact, revalidationRequest.VersionPolicy);
    }

    [Fact]
    public async Task WhenRevalidatingThenTheCallerRequestContentIsNotDisposed()
    {
        using var innerHandler = new RecordingHandler();
        innerHandler.AddResponse(static () => CreateResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=0"), ("ETag", "\"v1\"")));
        innerHandler.AddResponse(static () => CreateResponse(HttpStatusCode.NotModified));

        using var handler = new HttpCachingDelegateHandler(innerHandler, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        using var firstRequest = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        using var firstResponse = await client.SendAsync(firstRequest, CancellationToken.None);

        // A request with a content that is not empty does not use the cache
        using var content = new StringContent("");
        using var secondRequest = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource") { Content = content };
        using var secondResponse = await client.SendAsync(secondRequest, CancellationToken.None);

        // The revalidation request shares the content of the caller request, so it must not dispose it.
        Assert.Equal("original", await secondResponse.Content.ReadAsStringAsync(CancellationToken.None));
        Assert.Equal("", await content.ReadAsStringAsync(CancellationToken.None));
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership is transferred to the caller")]
    private static HttpResponseMessage CreateResponse(HttpStatusCode statusCode, string? content = null, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(statusCode);
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        if (content is not null)
        {
            response.Content = new StringContent(content);
        }

        return response;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _responses = new();

        public List<HttpRequestMessage> Requests { get; } = [];

        public void AddResponse(Func<HttpResponseMessage> responseFactory)
        {
            _responses.Enqueue(responseFactory);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_responses.Dequeue()());
        }
    }

    #endregion

    #region Redirection of the conditional request

    public enum RedirectionKind
    {
        /// <summary>The inner handler changes the URL of the request, as <see cref="SocketsHttpHandler"/> does.</summary>
        ModifiesTheRequest,

        /// <summary>The inner handler sends another request, which the response references.</summary>
        SendsAnotherRequest,
    }

    [Theory]
    [InlineData(RedirectionKind.ModifiesTheRequest, HttpStatusCode.OK)]
    [InlineData(RedirectionKind.ModifiesTheRequest, HttpStatusCode.NotModified)]
    [InlineData(RedirectionKind.ModifiesTheRequest, HttpStatusCode.ServiceUnavailable)]
    [InlineData(RedirectionKind.SendsAnotherRequest, HttpStatusCode.OK)]
    [InlineData(RedirectionKind.SendsAnotherRequest, HttpStatusCode.NotModified)]
    [InlineData(RedirectionKind.SendsAnotherRequest, HttpStatusCode.ServiceUnavailable)]
    public async Task WhenTheConditionalRequestIsRedirectedThenItsResponseIsNotTheOneOfTheOriginalUrl(RedirectionKind kind, HttpStatusCode redirectedStatusCode)
    {
        var isMoved = false;
        using var origin = new CallbackHandler((request, _) =>
        {
            if (!isMoved)
                return CallbackHandler.CreateResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=0, stale-if-error=3600"), ("ETag", "\"v1\""));

            // The first request with validators is redirected to /login
            var isConditional = request.Headers.IfNoneMatch.Count > 0;
            HttpRequestMessage redirectedRequest;
            if (kind is RedirectionKind.ModifiesTheRequest)
            {
                request.RequestUri = new Uri("http://example.com/login");
                redirectedRequest = request;
            }
            else
            {
                redirectedRequest = new HttpRequestMessage(HttpMethod.Get, "http://example.com/login");
            }

            var response = isConditional
                ? CallbackHandler.CreateResponse(redirectedStatusCode, "login", ("Cache-Control", "max-age=3600"), ("ETag", "\"v1\""))
                : CallbackHandler.CreateResponse(HttpStatusCode.OK, "login page", ("Cache-Control", "no-store"));
            response.RequestMessage = redirectedRequest;
            return response;
        });
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        Assert.Equal("original", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));

        isMoved = true;
        using (var redirectedResponse = await client.GetAsync("http://example.com/resource", CancellationToken.None))
        {
            // The caller did not send validators, so it gets the complete response instead of the 304. An error of the other URL
            // is not hidden by the stored response of this one.
            Assert.Equal(redirectedStatusCode is HttpStatusCode.NotModified ? HttpStatusCode.OK : redirectedStatusCode, redirectedResponse.StatusCode);
            Assert.Equal(redirectedStatusCode is HttpStatusCode.NotModified ? "login page" : "login", await redirectedResponse.Content.ReadAsStringAsync(CancellationToken.None));
            Assert.Equal("http://example.com/login", redirectedResponse.RequestMessage?.RequestUri?.AbsoluteUri);
        }

        // The stored response was neither refreshed nor replaced: the next request goes to the server
        isMoved = false;
        var requestCount = origin.RequestCount;
        Assert.Equal("original", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(requestCount + 1, origin.RequestCount);

        // The response is stored under the URL that gave it, when it is known
        if (redirectedStatusCode is HttpStatusCode.OK && kind is RedirectionKind.ModifiesTheRequest)
        {
            Assert.Equal("login", await client.GetStringAsync("http://example.com/login", CancellationToken.None));
            Assert.Equal(requestCount + 1, origin.RequestCount);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.NotModified, "original", 2)]
    [InlineData(HttpStatusCode.OK, "new", 2)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "original", 3)]
    public async Task WhenTheInnerHandlerAlwaysSendsItsOwnRequestToAServerThenTheStoredResponseIsRevalidated(HttpStatusCode statusCode, string expected, int expectedRequestCount)
    {
        // The inner handler maps the URL to the address of a server, and the response references the request that it sent
        using var origin = new CallbackHandler((request, _) =>
        {
            var response = request.Headers.IfNoneMatch.Count is 0
                ? CallbackHandler.CreateResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=0, stale-if-error=3600"), ("ETag", "\"v1\""))
                : statusCode is HttpStatusCode.OK
                    ? CallbackHandler.CreateResponse(statusCode, "new", ("Cache-Control", "max-age=3600"), ("ETag", "\"v2\""))
                    : CallbackHandler.CreateResponse(statusCode, content: null, ("Cache-Control", "max-age=3600"));
            response.RequestMessage = new HttpRequestMessage(request.Method, "http://10.0.0.5/resource");
            return response;
        });
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        Assert.Equal("original", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(expected, await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(2, origin.RequestCount);

        // The 304 and the 200 made the entry fresh, and the error did not change it
        Assert.Equal(expected, await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(expectedRequestCount, origin.RequestCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotModified, "new", 3)]
    [InlineData(HttpStatusCode.OK, "new", 2)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "original", 3)]
    public async Task WhenTheInnerHandlerSendsItsOwnRequestToAnotherServerThanBeforeThenItsResponseIsStored(HttpStatusCode statusCode, string expected, int expectedRequestCount)
    {
        using var origin = new CallbackHandler((request, count) =>
        {
            var response = count is 1 ? CallbackHandler.CreateResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=0, stale-if-error=3600"), ("ETag", "\"v1\""))
                : request.Headers.IfNoneMatch.Count > 0 && statusCode is not HttpStatusCode.OK ? CallbackHandler.CreateResponse(statusCode, content: null, ("Cache-Control", "max-age=3600"))
                : CallbackHandler.CreateResponse(HttpStatusCode.OK, "new", ("Cache-Control", "max-age=3600"));
            response.RequestMessage = new HttpRequestMessage(request.Method, count is 1 ? "http://10.0.0.5/resource" : "http://10.0.0.6/resource");
            return response;
        });
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        Assert.Equal("original", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));

        // The other server does not know the stored response, so its 304 is not trusted, but its complete response is stored
        Assert.Equal(expected, await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(expected, await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(expectedRequestCount, origin.RequestCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotModified)]
    [InlineData(HttpStatusCode.OK)]
    public async Task WhenTheStoredResponseComesFromARedirectionThatStoppedThenTheUrlIsUsedAgain(HttpStatusCode statusCode)
    {
        using var origin = new CallbackHandler((request, count) =>
        {
            if (count is 1)
            {
                var redirectedResponse = CallbackHandler.CreateResponse(HttpStatusCode.OK, "login", ("Cache-Control", "max-age=0"), ("ETag", "\"v1\""));
                redirectedResponse.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://example.com/login");
                return redirectedResponse;
            }

            return request.Headers.IfNoneMatch.Count > 0 && statusCode is HttpStatusCode.NotModified
                ? CallbackHandler.CreateResponse(HttpStatusCode.NotModified, content: null, ("Cache-Control", "max-age=3600"))
                : CallbackHandler.CreateResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=3600"), ("ETag", "\"v1\""));
        });
        using var handler = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var client = new HttpClient(handler);

        Assert.Equal("login", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));

        // The 304 of the URL does not validate the response of the other one
        Assert.Equal("original", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        var requestCount = origin.RequestCount;
        Assert.Equal("original", await client.GetStringAsync("http://example.com/resource", CancellationToken.None));
        Assert.Equal(requestCount, origin.RequestCount);
    }

    #endregion
}
