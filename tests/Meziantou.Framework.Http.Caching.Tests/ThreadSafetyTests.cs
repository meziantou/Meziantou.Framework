using System.Collections.Concurrent;
using System.Net;
using Meziantou.Framework.Http.Caching.InMemory;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.Http.Caching.Tests;

public class ThreadSafetyTests
{
    [Fact]
    public async Task RequestMessageIsSet()
    {
        var firstRequest = true;
        using var handler = new MockResponseHandler(req =>
        {
            if (!firstRequest)
            {
                throw new InvalidOperationException("This handler should be called only once.");
            }

            firstRequest = false;
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Content = new StringContent("default-content");
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        using var request1 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/test");
        using var response1 = await httpClient.SendAsync(request1, XunitCancellationToken);
        Assert.Equal(request1, response1.RequestMessage);

        using var request2 = new HttpRequestMessage(HttpMethod.Get, "http://example.com/test");
        using var response2 = await httpClient.SendAsync(request2, XunitCancellationToken);
        Assert.Equal(request2, response2.RequestMessage);
    }

    [Fact]
    public async Task WhenMultipleThreadsRequestSameUrlThenOnlyOneRequestIsSentToOrigin()
    {
        var requestCount = 0;
        using var handler = new MockResponseHandler(req =>
        {
            Interlocked.Increment(ref requestCount);
            Thread.Sleep(50);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Content = new StringContent("default-content");
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        var tasks = Enumerable.Range(0, 10)
            .Select(_ => httpClient.GetAsync("http://example.com/test", XunitCancellationToken))
            .ToArray();

        var responses = await Task.WhenAll(tasks);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.True(requestCount < 10, $"Expected fewer than 10 requests, but got {requestCount}");

        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task WhenConcurrentRequestsToSameUrlWithDifferentVaryHeadersThenCorrectResponsesAreReturned()
    {
        using var handler = new MockResponseHandler(req =>
        {
            var lang = req.Headers.TryGetValues("Accept-Language", out var values) ? values.FirstOrDefault() : "en";
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Content = new StringContent("default-content");
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            response.Headers.TryAddWithoutValidation("Vary", "Accept-Language");
            response.Content.Headers.TryAddWithoutValidation("Content-Language", lang);
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        var tasks = new List<Task<HttpResponseMessage>>();
        for (var i = 0; i < 20; i++)
        {
            async Task<HttpResponseMessage> SendRequest()
            {
                var lang = i % 2 == 0 ? "en" : "fr";
                using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/test");
                request.Headers.TryAddWithoutValidation("Accept-Language", lang);
                return await httpClient.SendAsync(request, XunitCancellationToken);
            }

            tasks.Add(SendRequest());
        }

        var responses = await Task.WhenAll(tasks);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        for (var i = 0; i < responses.Length; i++)
        {
            var expectedLang = i % 2 == 0 ? "en" : "fr";
            var actualLang = responses[i].Content.Headers.TryGetValues("Content-Language", out var values)
                ? values.FirstOrDefault()
                : null;
            Assert.Equal(expectedLang, actualLang);
        }

        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task WhenConcurrentRequestsToMultipleUrlsThenAllAreCachedCorrectly()
    {
        var urls = Enumerable.Range(1, 5).Select(i => $"http://example.com/test{i}").ToArray();
        var requestCounts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);

        using var handler = new MockResponseHandler(req =>
        {
            var url = req.RequestUri?.ToString() ?? string.Empty;
            requestCounts.AddOrUpdate(url, 1, (_, count) => count + 1);
            Thread.Sleep(10);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Content = new StringContent("default-content");
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        var tasks = new List<Task<HttpResponseMessage>>();
        for (var i = 0; i < 50; i++)
        {
            var url = urls[i % urls.Length];
            tasks.Add(httpClient.GetAsync(url, XunitCancellationToken));
        }

        var responses = await Task.WhenAll(tasks);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        foreach (var url in urls)
        {
            var count = requestCounts.GetValueOrDefault(url, 0);
            Assert.True(count < 10, $"URL {url} was requested {count} times, expected fewer than 10");
        }

        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task WhenConcurrentRequestsWithConditionalValidationThenNoDataRaces()
    {
        var requestCount = 0;
        using var handler = new MockResponseHandler(req =>
        {
            var count = Interlocked.Increment(ref requestCount);

            if (count == 1)
            {
                var response1 = new HttpResponseMessage(HttpStatusCode.OK);
                response1.Content = new StringContent("default-content");
                response1.Headers.TryAddWithoutValidation("Cache-Control", "max-age=0");
                response1.Headers.TryAddWithoutValidation("ETag", "\"v1\"");
                return response1;
            }

            if (req.Headers.IfNoneMatch.Count != 0)
            {
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            }

            var response2 = new HttpResponseMessage(HttpStatusCode.OK);
            response2.Content = new StringContent("default-content");
            response2.Headers.TryAddWithoutValidation("Cache-Control", "max-age=0");
            response2.Headers.TryAddWithoutValidation("ETag", "\"v2\"");
            return response2;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        using (var response = await httpClient.GetAsync("http://example.com/test", XunitCancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var tasks = Enumerable.Range(0, 20)
            .Select(_ => httpClient.GetAsync("http://example.com/test", XunitCancellationToken))
            .ToArray();

        var responses = await Task.WhenAll(tasks);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.True(requestCount <= 21, $"Expected at most 21 requests, but got {requestCount}");

        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task WhenConcurrentCacheInvalidationsThenCacheRemainsConsistent()
    {
        using var handler = new MockResponseHandler(req =>
        {
            Thread.Sleep(5);
            if (req.Method == HttpMethod.Post)
            {
                return new HttpResponseMessage(HttpStatusCode.Created);
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Content = new StringContent("default-content");
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        using (var response = await httpClient.GetAsync("http://example.com/test", XunitCancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var tasks = new List<Task<HttpResponseMessage>>();
        for (var i = 0; i < 30; i++)
        {
            if (i % 5 == 0)
            {
                async Task<HttpResponseMessage> SendRequest()
                {
                    using var postRequest = new HttpRequestMessage(HttpMethod.Post, "http://example.com/test");
                    return await httpClient.SendAsync(postRequest, XunitCancellationToken);
                }

                tasks.Add(SendRequest());
            }
            else
            {
                tasks.Add(httpClient.GetAsync("http://example.com/test", XunitCancellationToken));
            }
        }

        var responses = await Task.WhenAll(tasks);

        Assert.All(responses.Where((r, i) => i % 5 == 0), r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.All(responses.Where((r, i) => i % 5 != 0), r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task WhenConcurrentRequestsWithMaxStaleThenStaleResponsesAreReturnedSafely()
    {
        var requestCount = 0;
        using var handler = new MockResponseHandler(req =>
        {
            Interlocked.Increment(ref requestCount);
            Thread.Sleep(20);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Content = new StringContent("default-content");
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=0");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        using (var response = await httpClient.GetAsync("http://example.com/test"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var tasks = Enumerable.Range(0, 15)
            .Select(async _ =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/test");
                request.Headers.TryAddWithoutValidation("Cache-Control", "max-stale=3600");
                return await httpClient.SendAsync(request, XunitCancellationToken);
            })
            .ToArray();

        var responses = await Task.WhenAll(tasks);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, requestCount);

        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task WhenCoalescingThenConcurrentRequestsShareASingleRequestToTheServer()
    {
        var requestCount = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var originHandler = new GatedResponseHandler(gate.Task, request =>
        {
            Interlocked.Increment(ref requestCount);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("content") };
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        });

        var options = new HttpCachingOptions
        {
            // Concurrent requests for the same URL share a single request to the server
            CoalesceRequests = true,
        };

        using var cachingHandler = new HttpCachingDelegateHandler(originHandler, new InMemoryHttpCacheStore(), options);
        using var httpClient = new HttpClient(cachingHandler);

        var tasks = Enumerable.Range(0, 10)
            .Select(_ => httpClient.GetStringAsync("http://example.com/test", XunitCancellationToken))
            .ToArray();

        await Task.Delay(100, XunitCancellationToken);
        gate.SetResult();

        var bodies = await Task.WhenAll(tasks);
        Assert.All(bodies, body => Assert.Equal("content", body));
        Assert.Equal(1, requestCount);
    }

    [Fact]
    public async Task WhenCoalescingAndStoredResponseIsStaleThenConcurrentRequestsShareTheRevalidation()
    {
        var requestCount = 0;
        var conditionalRequestCount = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.SetResult();
        var timeProvider = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var revalidationGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new GatedResponseHandler(gate.Task, request =>
        {
            Interlocked.Increment(ref requestCount);
            if (request.Headers.IfNoneMatch.Count > 0)
            {
                Interlocked.Increment(ref conditionalRequestCount);
                var notModified = new HttpResponseMessage(HttpStatusCode.NotModified);
                notModified.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
                notModified.Headers.TryAddWithoutValidation("ETag", "\"v1\"");
                return notModified;
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("content") };
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=1");
            response.Headers.TryAddWithoutValidation("ETag", "\"v1\"");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore(), new HttpCachingOptions { CoalesceRequests = true, TimeProvider = timeProvider });
        using var httpClient = new HttpClient(cache);
        Assert.Equal("content", await httpClient.GetStringAsync("http://example.com/test", XunitCancellationToken));

        timeProvider.Advance(TimeSpan.FromSeconds(10));
        handler.Gate = revalidationGate.Task;

        var tasks = Enumerable.Range(0, 10)
            .Select(_ => httpClient.GetStringAsync("http://example.com/test", XunitCancellationToken))
            .ToArray();

        await Task.Delay(100, XunitCancellationToken);
        revalidationGate.SetResult();

        var bodies = await Task.WhenAll(tasks);
        Assert.All(bodies, body => Assert.Equal("content", body));
        Assert.Equal(1, conditionalRequestCount);
        Assert.Equal(2, requestCount);
    }

    [Fact]
    public async Task WhenCoalescingAndResponseIsNotStorableThenWaitingRequestsGoToTheServer()
    {
        var requestCount = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new GatedResponseHandler(gate.Task, request =>
        {
            var count = Interlocked.Increment(ref requestCount);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("content " + count.ToString(CultureInfo.InvariantCulture)) };
            response.Headers.TryAddWithoutValidation("Cache-Control", "no-store");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore(), new HttpCachingOptions { CoalesceRequests = true });
        using var httpClient = new HttpClient(cache);

        var tasks = Enumerable.Range(0, 5)
            .Select(_ => httpClient.GetStringAsync("http://example.com/test", XunitCancellationToken))
            .ToArray();

        await Task.Delay(100, XunitCancellationToken);
        gate.SetResult();

        var bodies = await Task.WhenAll(tasks);
        Assert.Equal(5, requestCount);
        Assert.HasCount(5, bodies.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task WhenCoalescingAndResponseVariesThenWaitingRequestsWithAnotherVariantGoToTheServer()
    {
        var requestCount = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new GatedResponseHandler(gate.Task, request =>
        {
            Interlocked.Increment(ref requestCount);
            var language = request.Headers.AcceptLanguage.ToString();
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(language) };
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            response.Headers.TryAddWithoutValidation("Vary", "Accept-Language");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore(), new HttpCachingOptions { CoalesceRequests = true });
        using var httpClient = new HttpClient(cache);

        async Task<string> Send(string language)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/test");
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
            using var response = await httpClient.SendAsync(request, XunitCancellationToken);
            return await response.Content.ReadAsStringAsync(XunitCancellationToken);
        }

        var tasks = new[] { Send("en"), Send("fr"), Send("en"), Send("fr") };
        await Task.Delay(100, XunitCancellationToken);
        gate.SetResult();

        var bodies = await Task.WhenAll(tasks);
        Assert.Equal(["en", "fr", "en", "fr"], bodies);
        Assert.True(requestCount <= 3, $"Expected at most 3 requests, but got {requestCount}");
    }

    [Fact]
    public async Task WhenCoalescingAndWaitingRequestIsCanceledThenItThrows()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new GatedResponseHandler(gate.Task, request =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("content") };
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, new InMemoryHttpCacheStore(), new HttpCachingOptions { CoalesceRequests = true });
        using var httpClient = new HttpClient(cache);

        var leader = httpClient.GetStringAsync("http://example.com/test", XunitCancellationToken);
        await Task.Delay(50, XunitCancellationToken);

        using var cts = new CancellationTokenSource();
        var waiter = httpClient.GetStringAsync("http://example.com/test", cts.Token);
        await Task.Delay(50, XunitCancellationToken);
        await cts.CancelAsync();

        await Assert.ThrowsAsync<TaskCanceledException>(() => waiter);

        gate.SetResult();
        Assert.Equal("content", await leader);
    }

    [Fact]
    public async Task WhenCoalescingAndResponseIsStoredDuringALookupThenTheLookupIsRepeatedBeforeGoingToTheServer()
    {
        var requestCount = 0;
        using var handler = new GatedResponseHandler(Task.CompletedTask, request =>
        {
            Interlocked.Increment(ref requestCount);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("content") };
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        });

        var store = new DelayedLookupStore();
        using var cache = new HttpCachingDelegateHandler(handler, store, new HttpCachingOptions { CoalesceRequests = true });
        using var httpClient = new HttpClient(cache);

        // The first request reads a miss, then its lookup completes only after a second request fetched and stored the response
        var delayedRequest = httpClient.GetStringAsync("http://example.com/test", XunitCancellationToken);
        await store.FirstLookupRead.WaitAsync(XunitCancellationToken);
        Assert.Equal("content", await httpClient.GetStringAsync("http://example.com/test", XunitCancellationToken));
        store.ReleaseFirstLookup();

        Assert.Equal("content", await delayedRequest);
        Assert.Equal(1, requestCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task WhenUnsafeRequestCompletesDuringAGetThenTheOlderResponseIsNotStored(bool coalesceRequests, bool useAnotherHandler)
    {
        using var origin = new VersionedOrigin();
        var store = new InMemoryHttpCacheStore();
        var options = new HttpCachingOptions { CoalesceRequests = coalesceRequests };
        using var cache = new HttpCachingDelegateHandler(origin, store, options);
        using var httpClient = new HttpClient(cache);

        // The handlers of IHttpClientFactory share the store
        using var otherCache = new HttpCachingDelegateHandler(origin, store, options);
        using var otherHttpClient = new HttpClient(otherCache);

        var gate = origin.PauseNextGet();
        var inFlightRequest = httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);
        await gate.Reached.WaitAsync(XunitCancellationToken);

        using var postResponse = await (useAnotherHandler ? otherHttpClient : httpClient).PostAsync("http://example.com/resource", content: null, XunitCancellationToken);
        gate.Release();

        Assert.Equal("version 1", await inFlightRequest);
        Assert.Equal("version 2", await httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));

        // The responses to the requests sent since then are stored
        Assert.Equal("version 2", await httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
        Assert.Equal(2, origin.GetCount);
    }

    [Theory]
    [InlineData("Location", "/resource")]
    [InlineData("Content-Location", "http://example.com/resource")]
    public async Task WhenRelatedUriIsInvalidatedDuringAGetThenTheOlderResponseIsNotStored(string headerName, string headerValue)
    {
        using var origin = new VersionedOrigin { PostResponseHeader = new(headerName, headerValue) };
        using var cache = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        var gate = origin.PauseNextGet();
        var inFlightRequest = httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);
        await gate.Reached.WaitAsync(XunitCancellationToken);
        using var postResponse = await httpClient.PostAsync("http://example.com/action", content: null, XunitCancellationToken);
        gate.Release();

        Assert.Equal("version 1", await inFlightRequest);
        Assert.Equal("version 2", await httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
    }

    [Fact]
    public async Task WhenUnsafeRequestCompletesDuringAGetThenTheOlderResponseWithNoVarySearchIsNotStored()
    {
        using var origin = new VersionedOrigin { NoVarySearch = "params" };
        using var cache = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        var gate = origin.PauseNextGet();
        var inFlightRequest = httpClient.GetStringAsync("http://example.com/resource?a=1", XunitCancellationToken);
        await gate.Reached.WaitAsync(XunitCancellationToken);
        using var postResponse = await httpClient.PostAsync("http://example.com/resource", content: null, XunitCancellationToken);
        gate.Release();

        Assert.Equal("version 1", await inFlightRequest);
        Assert.Equal("version 2", await httpClient.GetStringAsync("http://example.com/resource?a=2", XunitCancellationToken));
    }

    [Fact]
    public async Task WhenUnsafeRequestCompletesDuringARevalidationThenTheOlderResponseIsNotStoredAgain()
    {
        var timeProvider = new FakeTimeProvider();
        using var origin = new VersionedOrigin();
        using var cache = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore(), new HttpCachingOptions { TimeProvider = timeProvider });
        using var httpClient = new HttpClient(cache);

        Assert.Equal("version 1", await httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
        timeProvider.Advance(TimeSpan.FromHours(2));

        // The server answers 304, which is received after the resource changed
        var gate = origin.PauseNextGet();
        var inFlightRequest = httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);
        await gate.Reached.WaitAsync(XunitCancellationToken);
        using var postResponse = await httpClient.PostAsync("http://example.com/resource", content: null, XunitCancellationToken);
        gate.Release();

        Assert.Equal("version 1", await inFlightRequest);
        Assert.Equal(1, origin.NotModifiedCount);

        // A plain GET would revalidate the entry if it came back stale: only-if-cached tells whether there is one
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/resource");
        request.Headers.TryAddWithoutValidation("Cache-Control", "only-if-cached, max-stale");
        using var response = await httpClient.SendAsync(request, XunitCancellationToken);
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
    }

    [Fact]
    public async Task WhenUnsafeRequestCompletesWhileAResponseIsBeingStoredThenItIsRemoved()
    {
        using var origin = new VersionedOrigin();
        var store = new DelayedWriteStore();
        using var cache = new HttpCachingDelegateHandler(origin, store);
        using var httpClient = new HttpClient(cache);

        var inFlightRequest = httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);
        await store.FirstWriteStarted.WaitAsync(XunitCancellationToken);

        // The invalidation waits for the write in progress, otherwise the entry would be written after its removal
        var postRequest = httpClient.PostAsync("http://example.com/resource", content: null, XunitCancellationToken);
        await origin.PostReceived.WaitAsync(XunitCancellationToken);
        Assert.False(postRequest.IsCompleted);

        // It does not block the other URLs
        Assert.Equal("version 2", await httpClient.GetStringAsync("http://example.com/other", XunitCancellationToken));
        using var otherPostResponse = await httpClient.PostAsync("http://example.com/other", content: null, XunitCancellationToken);

        store.ReleaseFirstWrite();
        Assert.Equal("version 1", await inFlightRequest);
        using var postResponse = await postRequest;
        Assert.Equal("version 3", await httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
    }

    [Fact]
    public async Task WhenUnsafeRequestFailsOrTargetsAnotherUrlDuringAGetThenTheResponseIsStored()
    {
        using var origin = new VersionedOrigin();
        using var cache = new HttpCachingDelegateHandler(origin, new InMemoryHttpCacheStore());
        using var httpClient = new HttpClient(cache);

        var gate = origin.PauseNextGet();
        var inFlightRequest = httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken);
        await gate.Reached.WaitAsync(XunitCancellationToken);
        using var otherUrlResponse = await httpClient.PostAsync("http://example.com/other", content: null, XunitCancellationToken);
        origin.PostStatusCode = HttpStatusCode.Conflict;
        using var failedResponse = await httpClient.PostAsync("http://example.com/resource", content: null, XunitCancellationToken);
        gate.Release();

        Assert.Equal("version 1", await inFlightRequest);
        Assert.Equal("version 1", await httpClient.GetStringAsync("http://example.com/resource", XunitCancellationToken));
        Assert.Equal(1, origin.GetCount);
    }

    /// <summary>A server whose resources change at each POST, and whose GET responses can be held back once they are generated.</summary>
    private sealed class VersionedOrigin : HttpMessageHandler
    {
        private readonly TaskCompletionSource _postReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _version = 1;
        private Gate? _nextGetGate;

        public int GetCount { get; private set; }

        public int NotModifiedCount { get; private set; }

        public string? NoVarySearch { get; init; }

        public KeyValuePair<string, string>? PostResponseHeader { get; init; }

        public HttpStatusCode PostStatusCode { get; set; } = HttpStatusCode.NoContent;

        public Task PostReceived => _postReceived.Task;

        public Gate PauseNextGet() => _nextGetGate = new Gate();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response;
            if (request.Method == HttpMethod.Post)
            {
                response = new HttpResponseMessage(PostStatusCode);
                if (PostResponseHeader is { } header && !response.Headers.TryAddWithoutValidation(header.Key, header.Value))
                {
                    response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                _version++;
                _postReceived.TrySetResult();
                return response;
            }

            GetCount++;
            var version = _version.ToString(CultureInfo.InvariantCulture);
            var entityTag = $"\"{version}\"";
            if (string.Equals(request.Headers.IfNoneMatch.ToString(), entityTag, StringComparison.Ordinal))
            {
                NotModifiedCount++;
                response = new HttpResponseMessage(HttpStatusCode.NotModified);

                // Restarts the freshness of the stored response
                response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=7200");
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("version " + version) };
                response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=3600");
            }

            response.Headers.TryAddWithoutValidation("ETag", entityTag);
            if (NoVarySearch is not null)
            {
                response.Headers.TryAddWithoutValidation("No-Vary-Search", NoVarySearch);
            }

            var gate = _nextGetGate;
            _nextGetGate = null;
            if (gate is not null)
            {
                await gate.PauseAsync(cancellationToken);
            }

            return response;
        }
    }

    private sealed class Gate
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task;

        public void Release() => _released.SetResult();

        public Task PauseAsync(CancellationToken cancellationToken)
        {
            _reached.SetResult();
            return _released.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class DelayedWriteStore : IHttpCacheStore
    {
        private readonly InMemoryHttpCacheStore _inner = new();
        private readonly Gate _gate = new();
        private int _writeCount;

        public Task FirstWriteStarted => _gate.Reached;

        public void ReleaseFirstWrite() => _gate.Release();

        public ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken) => _inner.GetEntriesAsync(primaryKey, cancellationToken);

        public async ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _writeCount) is 1)
            {
                await _gate.PauseAsync(cancellationToken);
            }

            await _inner.SetEntryAsync(primaryKey, entry, cancellationToken);
        }

        public ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken) => _inner.RemoveEntriesAsync(primaryKey, cancellationToken);
    }

    private sealed class DelayedLookupStore : IHttpCacheStore
    {
        private readonly InMemoryHttpCacheStore _inner = new();
        private readonly TaskCompletionSource _firstLookupRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseFirstLookup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _lookupCount;

        public Task FirstLookupRead => _firstLookupRead.Task;

        public void ReleaseFirstLookup() => _releaseFirstLookup.SetResult();

        public async ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken)
        {
            var entries = await _inner.GetEntriesAsync(primaryKey, cancellationToken);
            if (Interlocked.Increment(ref _lookupCount) is 1)
            {
                _firstLookupRead.SetResult();
                await _releaseFirstLookup.Task.WaitAsync(cancellationToken);
            }

            return entries;
        }

        public ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken) => _inner.SetEntryAsync(primaryKey, entry, cancellationToken);

        public ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken) => _inner.RemoveEntriesAsync(primaryKey, cancellationToken);
    }

    private sealed class GatedResponseHandler(Task gate, Func<HttpRequestMessage, HttpResponseMessage> responseFunc) : HttpMessageHandler
    {
        public Task Gate { get; set; } = gate;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            return responseFunc(request);
        }
    }

    private sealed class MockResponseHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFunc) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(responseFunc(request));
        }
    }
}
