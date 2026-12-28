using System.Net;
using Meziantou.Framework.Http.Caching.InMemory;

namespace Meziantou.Framework.Http.Caching.Tests;

/// <summary>Comprehensive tests for RFC 7234 cache invalidation on unsafe methods (Section 4.4).</summary>
public sealed class UnsafeMethodInvalidationTests
{
    [Fact]
    public async Task Documentation_Invalidation()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "before", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.NoContent);
        context.AddResponse(HttpStatusCode.OK, "after", ("Cache-Control", "max-age=3600"));
        var httpClient = context.HttpClient;

        #region HttpCaching_Invalidation
        // The server answers with Cache-Control: max-age=3600
        Assert.Equal("before", await httpClient.GetStringAsync("https://example.com/items/1"));

        // A successful DELETE removes the stored responses of https://example.com/items/1
        using var deleteResponse = await httpClient.DeleteAsync("https://example.com/items/1");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        // The next GET is sent to the server
        Assert.Equal("after", await httpClient.GetStringAsync("https://example.com/items/1"));
        #endregion
    }

    [Fact]
    public async Task WhenPostSucceedsThenInvalidatesTargetUri()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached-before-post", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.Created, "post-result");
        context.AddResponse(HttpStatusCode.OK, "fetched-after-post", ("Cache-Control", "max-age=3600"));

        // Cache GET response
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 18
                Content-Type: text/plain; charset=utf-8
              Value: cached-before-post
            """);

        // POST invalidates cache
        await context.SnapshotResponse(HttpMethod.Post, "http://example.com/resource", """
            StatusCode: 201 (Created)
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: post-result
            """);

        // Subsequent GET must fetch fresh
        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 18
                Content-Type: text/plain; charset=utf-8
              Value: fetched-after-post
            """);
    }

    [Fact]
    public async Task WhenPutSucceedsThenInvalidatesTargetUri()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "original", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "put-result");
        context.AddResponse(HttpStatusCode.OK, "updated", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 8
                Content-Type: text/plain; charset=utf-8
              Value: original
            """);

        await context.SnapshotResponse(HttpMethod.Put, "http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: put-result
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: updated
            """);
    }

    [Fact]
    public async Task WhenDeleteSucceedsThenInvalidatesTargetUri()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "exists", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.NoContent);
        context.AddResponse(HttpStatusCode.NotFound, "deleted", ("Cache-Control", "max-age=60"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 6
                Content-Type: text/plain; charset=utf-8
              Value: exists
            """);

        await context.SnapshotResponse(HttpMethod.Delete, "http://example.com/resource", """
            StatusCode: 204 (NoContent)
            Content:
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 404 (NotFound)
            Headers:
              Cache-Control: max-age=60
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: deleted
            """);
    }

    [Fact]
    public async Task WhenPatchSucceedsThenInvalidatesTargetUri()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "before-patch", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "patch-result");
        context.AddResponse(HttpStatusCode.OK, "after-patch", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 12
                Content-Type: text/plain; charset=utf-8
              Value: before-patch
            """);

        await context.SnapshotResponse(HttpMethod.Patch, "http://example.com/resource", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 12
                Content-Type: text/plain; charset=utf-8
              Value: patch-result
            """);

        await context.SnapshotResponse("http://example.com/resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: after-patch
            """);
    }

    [Fact]
    public async Task WhenPostWithLocationHeaderThenInvalidatesBothUris()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached-target", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "cached-location", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.Created, "created", ("Location", "http://example.com/new-resource"));
        context.AddResponse(HttpStatusCode.OK, "target-refreshed", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "location-refreshed", ("Cache-Control", "max-age=3600"));

        // Cache both URIs
        await context.SnapshotResponse("http://example.com/collection", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 13
                Content-Type: text/plain; charset=utf-8
              Value: cached-target
            """);

        await context.SnapshotResponse("http://example.com/new-resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: cached-location
            """);

        // POST with Location header should invalidate both
        await context.SnapshotResponse(HttpMethod.Post, "http://example.com/collection", """
            StatusCode: 201 (Created)
            Headers:
              Location: http://example.com/new-resource
            Content:
              Headers:
                Content-Length: 7
                Content-Type: text/plain; charset=utf-8
              Value: created
            """);

        // Both should be invalidated
        await context.SnapshotResponse("http://example.com/collection", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 16
                Content-Type: text/plain; charset=utf-8
              Value: target-refreshed
            """);

        await context.SnapshotResponse("http://example.com/new-resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 18
                Content-Type: text/plain; charset=utf-8
              Value: location-refreshed
            """);
    }

    [Fact]
    public async Task WhenPostWithContentLocationHeaderThenInvalidatesBothUris()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached-target", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "cached-content-loc", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "created", ("Content-Location", "http://example.com/content-resource"));
        context.AddResponse(HttpStatusCode.OK, "target-refreshed", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "content-refreshed", ("Cache-Control", "max-age=3600"));

        // Cache both URIs
        await context.SnapshotResponse("http://example.com/action", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 13
                Content-Type: text/plain; charset=utf-8
              Value: cached-target
            """);

        await context.SnapshotResponse("http://example.com/content-resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 18
                Content-Type: text/plain; charset=utf-8
              Value: cached-content-loc
            """);

        // POST with Content-Location should invalidate both
        await context.SnapshotResponse(HttpMethod.Post, "http://example.com/action", """
            StatusCode: 200 (OK)
            Content:
              Headers:
                Content-Length: 7
                Content-Location: http://example.com/content-resource
                Content-Type: text/plain; charset=utf-8
              Value: created
            """);

        // Both should be invalidated
        await context.SnapshotResponse("http://example.com/action", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 16
                Content-Type: text/plain; charset=utf-8
              Value: target-refreshed
            """);

        await context.SnapshotResponse("http://example.com/content-resource", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 17
                Content-Type: text/plain; charset=utf-8
              Value: content-refreshed
            """);
    }

    [Fact]
    public async Task WhenUnsafeMethodFailsThenDoesNotInvalidate()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.BadRequest, "bad-request");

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

        await context.SnapshotResponse(HttpMethod.Post, "http://example.com/resource", """
            StatusCode: 400 (BadRequest)
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: bad-request
            """);

        // Cache should still be valid
        await context.SnapshotResponse("http://example.com/resource", """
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

    [Fact]
    public async Task WhenUnsafeMethodReturns5xxThenDoesNotInvalidate()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.InternalServerError, "error");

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

        await context.SnapshotResponse(HttpMethod.Put, "http://example.com/resource", """
            StatusCode: 500 (InternalServerError)
            Content:
              Headers:
                Content-Length: 5
                Content-Type: text/plain; charset=utf-8
              Value: error
            """);

        // Cache should still be valid
        await context.SnapshotResponse("http://example.com/resource", """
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

    [Fact]
    public async Task WhenMultipleUrisNeedInvalidationThenAllAreInvalidated()
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "target-cached", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "location-cached", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "content-cached", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.Created, "result",
            ("Location", "http://example.com/location"),
            ("Content-Location", "http://example.com/content"));
        context.AddResponse(HttpStatusCode.OK, "target-new", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "location-new", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.OK, "content-new", ("Cache-Control", "max-age=3600"));

        // Cache all three URIs
        await context.SnapshotResponse("http://example.com/target", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 13
                Content-Type: text/plain; charset=utf-8
              Value: target-cached
            """);

        await context.SnapshotResponse("http://example.com/location", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 15
                Content-Type: text/plain; charset=utf-8
              Value: location-cached
            """);

        await context.SnapshotResponse("http://example.com/content", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 14
                Content-Type: text/plain; charset=utf-8
              Value: content-cached
            """);

        // POST with both Location and Content-Location
        await context.SnapshotResponse(HttpMethod.Post, "http://example.com/target", """
            StatusCode: 201 (Created)
            Headers:
              Location: http://example.com/location
            Content:
              Headers:
                Content-Length: 6
                Content-Location: http://example.com/content
                Content-Type: text/plain; charset=utf-8
              Value: result
            """);

        // All three should be invalidated
        await context.SnapshotResponse("http://example.com/target", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 10
                Content-Type: text/plain; charset=utf-8
              Value: target-new
            """);

        await context.SnapshotResponse("http://example.com/location", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 12
                Content-Type: text/plain; charset=utf-8
              Value: location-new
            """);

        await context.SnapshotResponse("http://example.com/content", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: content-new
            """);
    }

    [Fact]
    public async Task WhenLocationCannotBeResolvedThenContentLocationIsStillInvalidated()
    {
        var storeErrors = new List<Exception>();
        await using var context = new HttpTestContext(new HttpCachingOptions { OnStoreError = storeErrors.Add });
        context.AddResponse(HttpStatusCode.OK, "content-cached", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.Created, "result",
            ("Location", "//example.com:invalid-port/"),
            ("Content-Location", "http://example.com/content"));
        context.AddResponse(HttpStatusCode.OK, "content-new", ("Cache-Control", "max-age=3600"));

        await context.SnapshotResponse("http://example.com/content", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 14
                Content-Type: text/plain; charset=utf-8
              Value: content-cached
            """);

        await context.SnapshotResponse(HttpMethod.Post, "http://example.com/target", """
            StatusCode: 201 (Created)
            Headers:
              Location: //example.com:invalid-port/
            Content:
              Headers:
                Content-Length: 6
                Content-Location: http://example.com/content
                Content-Type: text/plain; charset=utf-8
              Value: result
            """);

        await context.SnapshotResponse("http://example.com/content", """
            StatusCode: 200 (OK)
            Headers:
              Cache-Control: max-age=3600
            Content:
              Headers:
                Content-Length: 11
                Content-Type: text/plain; charset=utf-8
              Value: content-new
            """);

        // A Location the cache cannot resolve is not a failure of the store
        Assert.Empty(storeErrors);
    }

    [Theory]
    [InlineData("http://example.com:81/related", "Location")]
    [InlineData("http://example.com:81/related", "Content-Location")]
    [InlineData("https://example.com/related", "Location")]
    [InlineData("https://example.com/related", "Content-Location")]
    [InlineData("https://example.com:80/related", "Location")]
    [InlineData("https://example.com:80/related", "Content-Location")]
    [InlineData("http://www.example.com/related", "Location")]
    [InlineData("http://www.example.com/related", "Content-Location")]
    public async Task WhenRelatedUriHasAnotherOriginThenItIsNotInvalidated(string relatedUrl, string headerName)
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "cached", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.Created, "result", (headerName, relatedUrl));
        var httpClient = context.HttpClient;

        Assert.Equal("cached", await httpClient.GetStringAsync(relatedUrl, XunitCancellationToken));
        using var postResponse = await httpClient.PostAsync("http://example.com/action", content: null, XunitCancellationToken);
        Assert.Equal(HttpStatusCode.Created, postResponse.StatusCode);
        Assert.Equal("cached", await httpClient.GetStringAsync(relatedUrl, XunitCancellationToken));
    }

    [Theory]
    [InlineData("http://EXAMPLE.com:80/related", "Location")]
    [InlineData("http://EXAMPLE.com:80/related", "Content-Location")]
    [InlineData("HTTP://example.com/related", "Location")]
    public async Task WhenRelatedUriHasTheSameOriginWrittenDifferentlyThenItIsInvalidated(string relatedUrl, string headerName)
    {
        await using var context = new HttpTestContext();
        context.AddResponse(HttpStatusCode.OK, "before", ("Cache-Control", "max-age=3600"));
        context.AddResponse(HttpStatusCode.Created, "result", (headerName, relatedUrl));
        context.AddResponse(HttpStatusCode.OK, "after", ("Cache-Control", "max-age=3600"));
        var httpClient = context.HttpClient;

        Assert.Equal("before", await httpClient.GetStringAsync("http://example.com/related", XunitCancellationToken));
        using var postResponse = await httpClient.PostAsync("http://example.com/action", content: null, XunitCancellationToken);
        Assert.Equal("after", await httpClient.GetStringAsync("http://example.com/related", XunitCancellationToken));
    }

    [Theory]
    [InlineData("Location", "/related")]
    [InlineData("Location", "http://example.com/related")]
    [InlineData("Content-Location", "/related")]
    [InlineData("Content-Location", "http://example.com/related")]
    public async Task WhenInnerHandlerDoesNotSetRequestMessageThenRelatedUriIsInvalidated(string headerName, string headerValue)
    {
        var getCount = 0;
        using var innerHandler = new DelegateHandler(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                var postResponse = new HttpResponseMessage(HttpStatusCode.Created);
                if (!postResponse.Headers.TryAddWithoutValidation(headerName, headerValue))
                {
                    postResponse.Content.Headers.TryAddWithoutValidation(headerName, headerValue);
                }

                return postResponse;
            }

            getCount++;
            return CreateCacheableResponse("content " + getCount.ToString(CultureInfo.InvariantCulture));
        });
        using var cache = new HttpCachingDelegateHandler(innerHandler, new InMemoryHttpCacheStore());
        using var invoker = new HttpMessageInvoker(cache);
        Assert.Equal("content 1", await SendAsync(invoker, HttpMethod.Get, "http://example.com/related"));

        using var request = new HttpRequestMessage(HttpMethod.Post, "http://example.com/action");
        using var response = await invoker.SendAsync(request, XunitCancellationToken);
        Assert.Same(request, response.RequestMessage);

        Assert.Equal("content 2", await SendAsync(invoker, HttpMethod.Get, "http://example.com/related"));
    }

    [Theory]
    [InlineData("GET")] // 301, 302 and 303
    [InlineData("POST")] // 307 and 308
    public async Task WhenInnerHandlerFollowsARedirectionThenTheOriginalTargetUriIsInvalidated(string redirectedMethod)
    {
        var getCount = 0;
        using var innerHandler = new DelegateHandler(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                // SocketsHttpHandler modifies the request when it follows a redirection
                request.Method = new HttpMethod(redirectedMethod);
                request.RequestUri = new Uri("http://example.com/redirected");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            getCount++;
            return CreateCacheableResponse("content " + getCount.ToString(CultureInfo.InvariantCulture));
        });
        using var cache = new HttpCachingDelegateHandler(innerHandler, new InMemoryHttpCacheStore());
        using var invoker = new HttpMessageInvoker(cache);

        Assert.Equal("content 1", await SendAsync(invoker, HttpMethod.Get, "http://example.com/action"));
        Assert.Equal("content 2", await SendAsync(invoker, HttpMethod.Get, "http://example.com/redirected"));
        await SendAsync(invoker, HttpMethod.Post, "http://example.com/action");
        Assert.Equal("content 3", await SendAsync(invoker, HttpMethod.Get, "http://example.com/action"));

        // The unsafe request was only repeated on the redirected URL when its method was kept
        var expected = redirectedMethod is "POST" ? "content 4" : "content 2";
        Assert.Equal(expected, await SendAsync(invoker, HttpMethod.Get, "http://example.com/redirected"));
    }

    private static async Task<string> SendAsync(HttpMessageInvoker invoker, HttpMethod method, string url)
    {
        using var request = new HttpRequestMessage(method, url);
        using var response = await invoker.SendAsync(request, XunitCancellationToken);
        return await response.Content.ReadAsStringAsync(XunitCancellationToken);
    }

    private static HttpResponseMessage CreateCacheableResponse(string content)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
        response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=3600");
        return response;
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(responseFactory(request));
        }
    }

    [Fact]
    public async Task WhenTheStoreDoesNotAnswerThenTheCallerCanStopWaitingForTheInvalidation()
    {
        var store = new BlockedRemovalStore();
        using var origin = new CallbackHandler((_, count) => CallbackHandler.CreateResponse(HttpStatusCode.OK, count.ToString(CultureInfo.InvariantCulture), ("Cache-Control", "max-age=60"), ("Location", "/other")));
        using var handler = new HttpCachingDelegateHandler(origin, store);
        using var invoker = new HttpMessageInvoker(handler);

        Assert.Equal("1", await SendAsync(invoker, HttpMethod.Get, "http://example.com/resource"));
        Assert.Equal("2", await SendAsync(invoker, HttpMethod.Get, "http://example.com/other"));
        using (var cancellationTokenSource = new CancellationTokenSource())
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "http://example.com/resource");
            var responseTask = invoker.SendAsync(request, cancellationTokenSource.Token);
            await store.FirstRemovalStarted.WaitAsync(TimeSpan.FromSeconds(30), XunitCancellationToken);
            Assert.False(responseTask.IsCompleted);

            await cancellationTokenSource.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => responseTask.WaitAsync(TimeSpan.FromSeconds(30), XunitCancellationToken));
        }

        // The invalidation goes on without the caller: 4 keys for the URL, and 4 for the one of the Location header
        store.ReleaseRemovals();
        while (store.RemovalCount < 8)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), XunitCancellationToken);
        }

        Assert.Empty(await store.GetEntriesAsync("GET http://example.com/resource", XunitCancellationToken));
        Assert.Empty(await store.GetEntriesAsync("GET http://example.com/other", XunitCancellationToken));
    }

    private sealed class BlockedRemovalStore : IHttpCacheStore
    {
        private readonly InMemoryHttpCacheStore _inner = new();
        private readonly TaskCompletionSource _firstRemovalStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseRemovals = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _removalCount;

        public Task FirstRemovalStarted => _firstRemovalStarted.Task;

        public int RemovalCount => Volatile.Read(ref _removalCount);

        public void ReleaseRemovals() => _releaseRemovals.SetResult();

        public ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken) => _inner.GetEntriesAsync(primaryKey, cancellationToken);

        public ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken) => _inner.SetEntryAsync(primaryKey, entry, cancellationToken);

        public async ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken)
        {
            _firstRemovalStarted.TrySetResult();
            await _releaseRemovals.Task.WaitAsync(cancellationToken);
            await _inner.RemoveEntriesAsync(primaryKey, cancellationToken);
            Interlocked.Increment(ref _removalCount);
        }
    }

    [Fact]
    public async Task WhenTheCallerCancelsAfterTheResponseThenTheEntriesAreInvalidated()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        var store = new InMemoryHttpCacheStore();
        using var origin = new CallbackHandler((request, count) =>
        {
            // The server has applied the change when the caller gives up
            if (request.Method == HttpMethod.Post)
            {
                cancellationTokenSource.Cancel();
            }

            return CallbackHandler.CreateResponse(HttpStatusCode.OK, count.ToString(CultureInfo.InvariantCulture), ("Cache-Control", "max-age=60"));
        });
        using var handler = new HttpCachingDelegateHandler(origin, store);
        using var invoker = new HttpMessageInvoker(handler);

        Assert.Equal("1", await SendAsync(invoker, HttpMethod.Get, "http://example.com/resource"));
        using (var request = new HttpRequestMessage(HttpMethod.Post, "http://example.com/resource"))
        using (await invoker.SendAsync(request, cancellationTokenSource.Token))
        {
        }

        Assert.Empty(await store.GetEntriesAsync("GET http://example.com/resource", XunitCancellationToken));
    }

    [Fact]
    public async Task WhenThereAreTooManyInvalidationsThenTheRequestsInProgressAreNotStored()
    {
        var tracker = new CacheInvalidationTracker(maximumInvalidationCount: 100);
        using var first = tracker.BeginOperation();
        for (var i = 0; i < 100; i++)
        {
            await tracker.InvalidateAsync([$"key{i}"], CancellationToken.None);
        }

        Assert.Equal(100, tracker.InvalidationCount);
        Assert.False(await WriteAsync(first, "key0"));
        Assert.True(await WriteAsync(first, "other"));

        await tracker.InvalidateAsync(["key100"], CancellationToken.None);
        Assert.Equal(0, tracker.InvalidationCount);
        Assert.False(await WriteAsync(first, "key0"));
        Assert.False(await WriteAsync(first, "other"));

        // The operations that start later only conflict with the later invalidations
        using var second = tracker.BeginOperation();
        await tracker.InvalidateAsync(["key1"], CancellationToken.None);
        Assert.Equal(1, tracker.InvalidationCount);
        Assert.True(await WriteAsync(second, "key0"));
        Assert.False(await WriteAsync(second, "key1"));

        static async Task<bool> WriteAsync(CacheInvalidationTracker.Operation operation, string key)
        {
            var isWritten = false;
            await operation.WriteAsync(key, () =>
            {
                isWritten = true;
                return ValueTask.CompletedTask;
            });
            return isWritten;
        }
    }
}
