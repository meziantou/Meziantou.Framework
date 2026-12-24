using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace Meziantou.Framework.Http.Caching;

/// <summary>A delegating handler that caches HTTP responses following RFC 7234.</summary>
public sealed class HttpCachingDelegateHandler : DelegatingHandler
{
    private readonly HttpCache _cache;
    private readonly TimeProvider _timeProvider;
    private readonly Action<Exception>? _onStoreError;
    private readonly bool _isSharedCache;
    private readonly bool _coalesceRequests;
    private readonly ConcurrentDictionary<string, InFlightRequest> _inFlightRequests = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpCachingDelegateHandler"/> class.
    /// </summary>
    /// <param name="store">The cache store used to persist entries.</param>
    /// <param name="options">The caching options.</param>
    public HttpCachingDelegateHandler(IHttpCacheStore store, HttpCachingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        var resolvedOptions = options ?? new();

        _timeProvider = resolvedOptions.TimeProvider;
        _onStoreError = resolvedOptions.OnStoreError;
        _isSharedCache = resolvedOptions.IsSharedCache;
        _coalesceRequests = resolvedOptions.CoalesceRequests;
        _cache = new HttpCache(store, resolvedOptions);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpCachingDelegateHandler"/> class with an inner handler.
    /// </summary>
    /// <param name="innerHandler">The inner handler.</param>
    /// <param name="store">The cache store used to persist entries.</param>
    /// <param name="options">The caching options.</param>
    public HttpCachingDelegateHandler(HttpMessageHandler innerHandler, IHttpCacheStore store, HttpCachingOptions? options = null)
        : base(innerHandler)
    {
        ArgumentNullException.ThrowIfNull(store);
        var resolvedOptions = options ?? new();

        _timeProvider = resolvedOptions.TimeProvider;
        _onStoreError = resolvedOptions.OnStoreError;
        _isSharedCache = resolvedOptions.IsSharedCache;
        _coalesceRequests = resolvedOptions.CoalesceRequests;
        _cache = new HttpCache(store, resolvedOptions);
    }

    /// <inheritdoc />
    /// <exception cref="NotSupportedException">Always. The cache is only available on the asynchronous path.</exception>
    /// <remarks>
    /// <see cref="IHttpCacheStore"/> is an asynchronous interface, so there is no synchronous path through
    /// the cache. <see cref="DelegatingHandler"/> forwards this method to the inner handler by default,
    /// which would send every synchronous request to the origin and store nothing, silently: the caller
    /// would get no caching and no indication of it. Failing here surfaces that at the first call instead.
    /// </remarks>
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        throw new NotSupportedException($"{nameof(HttpCachingDelegateHandler)} does not support synchronous requests because the cache store is asynchronous. Use HttpClient.SendAsync or one of the GetAsync/PostAsync overloads.");
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var requestTime = _timeProvider.GetUtcNow();

        // RFC 7234 Section 4: Only cache GET and HEAD methods
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
        {
            // An inner handler that follows redirections modifies the request: a POST answered by a 302 becomes a GET to
            // another URL. What is invalidated depends on the request the caller sent.
            var method = request.Method;
            var target = CacheTarget.TryCreate(request);
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

            // Set RequestMessage if it's not already set by the base handler
            response.RequestMessage ??= request;

            // RFC 7234 Section 4.4: Invalidation on unsafe methods
            if (!IsMethodSafe(method) && IsNonErrorStatusCode(response.StatusCode))
            {
                // The server has already applied the change, so the caller cannot cancel the invalidation: the next requests would still
                // get the previous response. It only stops waiting for it.
                var invalidation = InvalidateAsync(GetInvalidatedTargets(target, request, response));
                try
                {
                    await invalidation.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    response.Dispose();
                    throw;
                }
            }

            return response;
        }

        // RFC 9111 Section 5.2.1.7: the origin must not be contacted, so the request cannot be forwarded as is: it is answered
        // by a stored response or 504. RFC 9111 Section 5.2.1.5: no-store does not apply to an already stored response.
        var requestCacheControl = CacheControlDirectives.Parse(request.Headers);
        var onlyIfCached = requestCacheControl?.OnlyIfCached is true;

        // RFC 9110 Section 9.3.1: the content of a GET request has no defined semantics, but some APIs use it. It is not part of
        // the key of the entries, so the response cannot be reused for a request with another content.
        var hasContent = HasContent(request);

        // RFC 9111 Section 4.3.2: a cache must not evaluate If-Match and If-Unmodified-Since, which are meant for the origin
        // server: no stored response is known to satisfy them.
        if (onlyIfCached && (hasContent || HasOriginPreconditions(request.Headers)))
            return CreateGatewayTimeoutResponse(request);

        // The target is only known when the request has a valid URL and Host header: otherwise, no entry can be found for it
        var cacheTarget = CacheTarget.TryCreate(request);

        // RFC 9111 Section 4.3.2: the caller is performing its own validation. Evaluating the precondition
        // against the stored response would turn a conditional request into an unconditional 200, and adding
        // our own validators on top of the caller's would send conflicting preconditions. Forward to origin
        // so the caller gets the 304 or 200 it asked for.
        // RFC 7234 Section 5.2.1.5: no-store request directive
        if (!onlyIfCached && (hasContent || cacheTarget is null || HasConditionalHeaders(request.Headers) || requestCacheControl?.NoStore is true))
        {
            var passthroughResponse = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            passthroughResponse.RequestMessage ??= request;
            return passthroughResponse;
        }

        if (cacheTarget is null)
            return CreateGatewayTimeoutResponse(request);

        var coalescing = CreateCoalescingState(request, cacheTarget);
        if (coalescing is not null)
        {
            try
            {
                var coalescedResponse = await SendThroughCacheAsync(request, cacheTarget, requestCacheControl, requestTime, coalescing, cancellationToken).ConfigureAwait(false);

                // This request has just registered as the one going to the server. A concurrent request may have stored a
                // response between the lookup and the registration, so the cache is looked up again before going.
                if (coalescedResponse is null && coalescing.HasStarted)
                {
                    coalescedResponse = await SendThroughCacheAsync(request, cacheTarget, requestCacheControl, _timeProvider.GetUtcNow(), coalescing, cancellationToken).ConfigureAwait(false);
                }

                if (coalescedResponse is not null)
                    return coalescedResponse;
            }
            finally
            {
                // The response is stored by now, or will not be, so the requests waiting for this one can look it up
                coalescing.Complete();
            }

            // A concurrent request for the same URL went to the server while this one waited. Its response is now stored,
            // unless it could not be, or varies on a header this request sends differently: look up the cache again, and go
            // to the server if it still has nothing to serve. That second attempt does not wait again, so that requests
            // whose responses are never stored are not serialized behind each other.
            requestTime = _timeProvider.GetUtcNow();
        }

        var cachedResponse = await SendThroughCacheAsync(request, cacheTarget, requestCacheControl, requestTime, coalescing: null, cancellationToken).ConfigureAwait(false);
        return cachedResponse!;
    }

    /// <summary>Returns the state that lets concurrent requests share a single request to the server, or <see langword="null"/> when the request is not coalesced.</summary>
    private CoalescingState? CreateCoalescingState(HttpRequestMessage request, CacheTarget target)
    {
        if (!_coalesceRequests)
            return null;

        // A range request asks the server for part of the representation, whose response is not stored: the requests that
        // wait for it would gain nothing.
        if (request.Headers.Range is not null)
            return null;

        return new CoalescingState(_inFlightRequests, target.GetPrimaryKey(request.Method));
    }

    /// <summary>
    /// Serves the request from the cache, or from the server. Returns <see langword="null"/> when the request had to go to the
    /// server, but waited for a concurrent request to do it instead, or has just registered as the one going to the server
    /// (<see cref="CoalescingState.HasStarted"/>) and must look the cache up again first.
    /// </summary>
    private async Task<HttpResponseMessage?> SendThroughCacheAsync(HttpRequestMessage request, CacheTarget target, CacheControlDirectives? requestCacheControl, DateTimeOffset requestTime, CoalescingState? coalescing, CancellationToken cancellationToken)
    {
        // Started before the lookup: an invalidation that happens from now on also prevents the stored response this request
        // revalidates from being written back
        using var operation = _cache.BeginOperation();

        // Check request-level cache directives
        var hasPragmaNoCache = HasPragmaNoCache(request.Headers);

        // Try to get a cached response
        CacheEntry? cacheResult;
        try
        {
            cacheResult = await _cache.TryGetAsync(target, request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsStoreFailure(ex, cancellationToken))
        {
            // A store that cannot be read is a cache miss, not a failed request.
            ReportStoreError(ex);
            cacheResult = null;
        }

        if (cacheResult is not null)
        {
            var currentAge = cacheResult.CalculateCurrentAge(requestTime);
            var freshnessLifetime = cacheResult.GetFreshnessLifetime(_isSharedCache);
            var mustRevalidateWhenStale = cacheResult.MustRevalidateWhenStale(_isSharedCache);
            var isFresh = freshnessLifetime > currentAge;

            // RFC 8246: immutable directive indicates response will not change
            // When response is fresh and immutable, skip validation even if the request has no-cache
            var isImmutableAndFresh = cacheResult.Immutable && isFresh;

            // RFC 7234 Section 5.2.1.4 & 5.4: no-cache directive or Pragma: no-cache
            // RFC 8246: immutable overrides the no-cache request directive when response is still fresh
            var requiresValidation = !isImmutableAndFresh &&
                                     ((requestCacheControl?.NoCache) is true ||
                                      (hasPragmaNoCache && requestCacheControl is null));

            // RFC 7234 Section 5.2.1.1: max-age request directive
            if (requestCacheControl?.MaxAge is not null)
            {
                var maxAgeSeconds = requestCacheControl.MaxAge.Value.TotalSeconds;
                if (currentAge.TotalSeconds >= maxAgeSeconds)
                {
                    isFresh = false;
                }
            }

            // RFC 7234 Section 5.2.1.3: min-fresh request directive
            if (requestCacheControl?.MinFresh is not null && isFresh)
            {
                var minFresh = requestCacheControl.MinFresh.Value;
                var remainingFreshness = freshnessLifetime - currentAge;
                if (remainingFreshness < minFresh)
                {
                    isFresh = false;
                }
            }

            // RFC 7234 Section 5.2.2.1: must-revalidate response directive
            // RFC 8246: must-revalidate takes precedence over immutable when stale
            // RFC 9111 Sections 5.2.2.8 and 5.2.2.10: proxy-revalidate and s-maxage mean the same for a shared cache only.
            if (mustRevalidateWhenStale && !isFresh)
            {
                requiresValidation = true;
            }

            // RFC 9111 Section 5.2.2.4: the no-cache response directive requires a validation, even when the response is fresh.
            // RFC 8246: immutable says that the representation does not change, which does not waive that requirement.
            if (cacheResult.ResponseNoCache)
            {
                requiresValidation = true;
            }

            // RFC 7234 Section 5.2.1.2: max-stale request directive allows stale responses
            var allowStale = false;
            if ((requestCacheControl?.MaxStale) is true && !mustRevalidateWhenStale)
            {
                if (requestCacheControl.MaxStaleLimit is not null)
                {
                    var staleness = currentAge - freshnessLifetime;
                    if (staleness <= requestCacheControl.MaxStaleLimit.Value)
                    {
                        allowStale = true;
                    }
                }
                else
                {
                    allowStale = true; // Accept any staleness
                }
            }

            // Return cached response if fresh and doesn't require validation
            if (isFresh && !requiresValidation)
            {
                return CreateCachedResponse(request, cacheResult, currentAge);
            }

            // RFC 7234 Section 5.2.1.7: only-if-cached request directive
            if ((requestCacheControl?.OnlyIfCached) is true)
            {
                if (!requiresValidation && (isFresh || allowStale))
                {
                    // RFC 7234 Section 5.5: Add Warning header for stale response
                    var warningHeader = !isFresh ? "110 - \"Response is Stale\"" : null;
                    return CreateCachedResponse(request, cacheResult, currentAge, warningHeader);
                }
                // Return 504 Gateway Timeout if no suitable cached response
                return CreateGatewayTimeoutResponse(request);
            }

            // Allow stale response if max-stale permits
            if (allowStale && !requiresValidation)
            {
                // RFC 7234 Section 5.5: Add Warning header for stale response
                return CreateCachedResponse(request, cacheResult, currentAge, "110 - \"Response is Stale\"");
            }

            // Attempt conditional validation
            if (cacheResult.ETag is not null || cacheResult.LastModified is not null)
            {
                if (coalescing is not null && !await coalescing.TryStartAsync(cancellationToken).ConfigureAwait(false))
                    return null;

                var conditionalRequest = CloneRequest(request);
                try
                {
                    // RFC 7232 Section 3.2: If-None-Match
                    if (cacheResult.ETag is not null)
                    {
                        conditionalRequest.Headers.TryAddWithoutValidation("If-None-Match", cacheResult.ETag);
                    }

                    // RFC 7232 Section 3.3: If-Modified-Since
                    if (cacheResult.LastModified is not null)
                    {
                        conditionalRequest.Headers.IfModifiedSince = cacheResult.LastModified;
                    }

                    var validationRequestTime = _timeProvider.GetUtcNow();
                    HttpResponseMessage conditionalResponse;
                    try
                    {
                        conditionalResponse = await base.SendAsync(conditionalRequest, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (IsOriginUnreachable(ex, cancellationToken) && CanServeStaleOnError(cacheResult, currentAge, freshnessLifetime))
                    {
                        // RFC 5861: the origin could not be reached at all, which is the case stale-if-error
                        // exists for.
                        return CreateStaleOnErrorResponse(request, cacheResult, currentAge);
                    }

                    var responseTime = _timeProvider.GetUtcNow();

                    // An inner handler that follows redirections returns the response of another URL, which says nothing about the
                    // stored one: it neither validates it, nor replaces it, nor is an error of its URL. An inner handler that always sends
                    // its own message, for instance to the address of a server, gave the stored response from that other URL too.
                    var isRedirected = target.GetOtherPrimaryKey(request.Method, conditionalRequest) is not null;
                    var answeredKey = target.GetOtherPrimaryKey(request.Method, conditionalResponse.RequestMessage);
                    if (conditionalResponse.StatusCode is HttpStatusCode.NotModified && (isRedirected || !string.Equals(answeredKey, cacheResult.AnsweredKey, StringComparison.Ordinal)))
                    {
                        // The validators of the stored response happen to match the ones of the other URL. The caller did not
                        // send any, so it needs the complete response.
                        conditionalResponse.Dispose();
                        return await SendAndStoreAsync(operation, target, request, cacheResult, cancellationToken).ConfigureAwait(false);
                    }

                    // When the stored response already came from another URL, any answer replaces it: the address of the server can change
                    if (isRedirected || (answeredKey is not null && cacheResult.AnsweredKey is null))
                    {
                        // The request has the final URL when the inner handler modified it, so the response is stored under that URL
                        if (isRedirected)
                        {
                            await StoreAsync(operation, target, conditionalRequest, conditionalRequest, conditionalResponse, supersededEntry: null, validationRequestTime, responseTime, cancellationToken).ConfigureAwait(false);
                        }

                        conditionalResponse.RequestMessage ??= request;
                        return conditionalResponse;
                    }

                    // RFC 7234 Section 4.3.3: Handle 304 Not Modified
                    if (conditionalResponse.StatusCode is HttpStatusCode.NotModified)
                    {
                        // RFC 9111 Section 4.3.4 only allows a 304 to update a stored response when its
                        // validators identify that response. A mismatched validator means this 304 cannot
                        // validate the representation whose body we selected.
                        if (HasMismatchedValidator(cacheResult, conditionalResponse))
                        {
                            conditionalResponse.Dispose();
                            return await SendAndStoreAsync(operation, target, request, cacheResult, cancellationToken).ConfigureAwait(false);
                        }

                        // Update cached entry with new headers from 304 response. RFC 9111 Sections 3 and 3.5: the updated
                        // response may no longer be storable. It still answers this request, but the stored entry must not
                        // answer the next ones.
                        var update = _cache.UpdateEntry(request, conditionalRequest, cacheResult, conditionalResponse, validationRequestTime, responseTime);
                        try
                        {
                            await _cache.WriteUpdatedEntryAsync(operation, target, request.Method, cacheResult, update, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (IsStoreFailure(ex, cancellationToken))
                        {
                            // The refreshed entry could not be written back. The response it validated is
                            // still correct, so it is served anyway.
                            ReportStoreError(ex);
                        }

                        conditionalResponse.Dispose();

                        var newAge = cacheResult.CalculateCurrentAge(_timeProvider.GetUtcNow());
                        return CreateCachedResponse(request, cacheResult, newAge);
                    }

                    // RFC 5861: Handle error responses with stale-if-error
                    if (IsStaleIfErrorStatus(conditionalResponse.StatusCode) && CanServeStaleOnError(cacheResult, currentAge, freshnessLifetime))
                    {
                        conditionalResponse.Dispose();
                        return CreateStaleOnErrorResponse(request, cacheResult, currentAge);
                    }

                    // Use fresh response and cache it. The timing of the validation request is used so the
                    // stored entry is not aged by the time the previous entry spent in the cache.
                    if (!await StoreAsync(operation, target, request, conditionalRequest, conditionalResponse, supersededEntry: cacheResult, validationRequestTime, responseTime, cancellationToken).ConfigureAwait(false) &&
                        CanServeStaleOnError(cacheResult, currentAge, freshnessLifetime))
                    {
                        // RFC 5861: the server failed before the end of its response
                        conditionalResponse.Dispose();
                        return CreateStaleOnErrorResponse(request, cacheResult, currentAge);
                    }

                    conditionalResponse.RequestMessage ??= request;
                    return conditionalResponse;
                }
                finally
                {
                    // The clone shares the caller's content. Detach it so disposing the clone does not
                    // dispose content that the caller still owns.
                    conditionalRequest.Content = null;
                    conditionalRequest.Dispose();
                }
            }
        }

        // RFC 7234 Section 5.2.1.7: only-if-cached with no cached response
        if ((requestCacheControl?.OnlyIfCached) is true)
        {
            return CreateGatewayTimeoutResponse(request);
        }

        if (coalescing is not null && !await coalescing.TryStartAsync(cancellationToken).ConfigureAwait(false))
            return null;

        // No suitable cached response, send request to origin
        var method = request.Method;
        HttpResponseMessage freshResponse;
        try
        {
            freshResponse = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (cacheResult is not null &&
                                   IsOriginUnreachable(ex, cancellationToken) &&
                                   CanServeStaleOnError(cacheResult, cacheResult.CalculateCurrentAge(_timeProvider.GetUtcNow()), cacheResult.GetFreshnessLifetime(_isSharedCache)))
        {
            // RFC 5861: serve the stale entry rather than propagating the transport failure.
            return CreateStaleOnErrorResponse(request, cacheResult, cacheResult.CalculateCurrentAge(_timeProvider.GetUtcNow()));
        }

        var freshResponseTime = _timeProvider.GetUtcNow();

        // RFC 5861: an error status from the origin is the situation stale-if-error exists for, exactly as
        // it is on the conditional path. An entry without a validator must not lose the fallback merely
        // because the request could not be made conditional. The error of the target of a redirection is not one of this URL.
        var staleEntry = cacheResult is not null &&
                         target.GetOtherPrimaryKey(method, request) is null &&
                         CanServeStaleOnError(cacheResult, cacheResult.CalculateCurrentAge(freshResponseTime), cacheResult.GetFreshnessLifetime(_isSharedCache))
            ? cacheResult
            : null;

        // When the server fails before the end of its response, the caller gets the error by reading the response
        var isError = IsStaleIfErrorStatus(freshResponse.StatusCode) && staleEntry is not null;
        isError = isError || !await StoreAsync(operation, target, request, request, freshResponse, supersededEntry: cacheResult, requestTime, freshResponseTime, cancellationToken).ConfigureAwait(false);
        if (isError && staleEntry is not null)
        {
            freshResponse.Dispose();
            return CreateStaleOnErrorResponse(request, staleEntry, staleEntry.CalculateCurrentAge(freshResponseTime));
        }

        // Set RequestMessage if it's not already set by the base handler
        freshResponse.RequestMessage ??= request;
        return freshResponse;
    }

    /// <summary>Sends the request without validators, and stores the response, which replaces <paramref name="supersededEntry"/>.</summary>
    private async ValueTask<HttpResponseMessage> SendAndStoreAsync(CacheInvalidationTracker.Operation operation, CacheTarget target, HttpRequestMessage request, CacheEntry supersededEntry, CancellationToken cancellationToken)
    {
        var requestTime = _timeProvider.GetUtcNow();
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await StoreAsync(operation, target, request, request, response, supersededEntry, requestTime, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        response.RequestMessage ??= request;
        return response;
    }

    /// <summary>RFC 9111 Section 4.4: gets the targets of the stored responses that a successful unsafe request may have changed.</summary>
    /// <param name="target">The target of the request that the caller sent.</param>
    /// <param name="request">The request, as modified by the inner handlers.</param>
    /// <param name="response">The response.</param>
    private static List<CacheTarget> GetInvalidatedTargets(CacheTarget? target, HttpRequestMessage request, HttpResponseMessage response)
    {
        List<CacheTarget> targets = [];
        Add(target);

        // A 307 or 308 redirection repeats the unsafe request on the URI it redirects to
        var finalTarget = GetFinalTarget(request);
        if (!ReferenceEquals(finalTarget, target) && !IsMethodSafe(request.Method))
        {
            Add(finalTarget);
        }

        var responseTarget = response.RequestMessage?.RequestUri is null ? finalTarget : GetFinalTarget(response.RequestMessage);
        Add(responseTarget?.TryResolveSameOrigin(response.Headers.Location));
        Add(responseTarget?.TryResolveSameOrigin(response.Content.Headers.ContentLocation));
        return targets;

        CacheTarget? GetFinalTarget(HttpRequestMessage request) => target is null ? CacheTarget.TryCreate(request) : target.GetFinalTarget(request);

        void Add(CacheTarget? invalidatedTarget)
        {
            if (invalidatedTarget is not null)
            {
                targets.Add(invalidatedTarget);
            }
        }
    }

    /// <summary>Invalidates the targets, reporting rather than propagating a store failure.</summary>
    private async Task InvalidateAsync(List<CacheTarget> targets)
    {
        try
        {
            foreach (var target in targets)
            {
                await _cache.InvalidateAsync(target, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            ReportStoreError(ex);
        }
    }

    /// <summary>Stores the response, reporting rather than propagating a store failure.</summary>
    /// <returns><see langword="false"/> when the server failed before the end of the response.</returns>
    private async ValueTask<bool> StoreAsync(CacheInvalidationTracker.Operation operation, CacheTarget target, HttpRequestMessage request, HttpRequestMessage sentRequest, HttpResponseMessage response, CacheEntry? supersededEntry, DateTimeOffset requestTime, DateTimeOffset responseTime, CancellationToken cancellationToken)
    {
        try
        {
            return await _cache.StoreAsync(operation, target, request, sentRequest, response, supersededEntry, requestTime, responseTime, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsStoreFailure(ex, cancellationToken))
        {
            // The origin answered. Failing to remember the answer must not turn that into a failed request.
            ReportStoreError(ex);
            return true;
        }
        catch
        {
            // The caller cancelled while the body was being read for storage, so the response is no longer
            // usable and nothing else will dispose it.
            response.Dispose();
            throw;
        }
    }

    private static bool IsStoreFailure(Exception exception, CancellationToken cancellationToken)
    {
        // A cancellation requested by the caller is not a store failure and must propagate.
        return exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested;
    }

    private void ReportStoreError(Exception exception)
    {
        _onStoreError?.Invoke(exception);
    }

    private static bool IsMethodSafe(HttpMethod method)
    {
        return method == HttpMethod.Get ||
               method == HttpMethod.Head ||
               method == HttpMethod.Options ||
               method == HttpMethod.Trace;
    }

    private static bool IsNonErrorStatusCode(HttpStatusCode statusCode)
    {
        // RFC 9111 Section 4.4: invalidation happens on a non-error response, which includes redirections.
        var code = (int)statusCode;
        return code >= 200 && code < 400;
    }

    private static bool HasPragmaNoCache(HttpRequestHeaders headers)
    {
        // RFC 7234 Section 5.4: Pragma: no-cache
        if (headers.Pragma is null)
            return false;

        foreach (var pragma in headers.Pragma)
        {
            if (string.Equals(pragma.Name, "no-cache", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static HttpResponseMessage CreateGatewayTimeoutResponse(HttpRequestMessage request)
    {
        return new HttpResponseMessage(HttpStatusCode.GatewayTimeout)
        {
            RequestMessage = request,
        };
    }

    private HttpResponseMessage CreateCachedResponse(HttpRequestMessage request, CacheEntry entry, TimeSpan currentAge, string? warningHeaders = null)
    {
        var response = entry.CreateResponse();

        // RFC 9111 Section 4.3.2: evaluate the preconditions of the request, before Range (RFC 9110 Section 13.2.2). Only the
        // requests with only-if-cached have some: the others are forwarded to the origin.
        if (response.StatusCode is HttpStatusCode.OK && IsNotModified(request.Headers, entry))
        {
            ConvertToNotModified(response);
        }

        // RFC 9110 Section 14.2: a range request is answered from the stored complete response. The Range header only
        // applies to GET, and to a 200 response; otherwise, and when If-Range does not hold, the complete response is sent.
        if (request.Method == HttpMethod.Get &&
            request.Headers.Range is { } range &&
            response.StatusCode is HttpStatusCode.OK &&
            ByteRanges.EvaluateIfRange(request, entry))
        {
            ByteRanges.Apply(response, entry.Body, range);
        }

        // RFC 7234 Section 5.5.4: Add Warning 113 for heuristic expiration exceeding 24 hours
        if (entry.UsesHeuristicExpiration(_isSharedCache) && entry.GetFreshnessLifetime(_isSharedCache) >= TimeSpan.FromHours(24))
        {
            var warning113 = "113 - \"Heuristic Expiration\"";
            warningHeaders = warningHeaders is not null
                ? $"{warningHeaders}, {warning113}"
                : warning113;
        }

        // RFC 7234 Section 5.5: Add Warning headers if provided
        // Remove any existing Warning headers first to avoid duplication
        if (warningHeaders is not null)
        {
            response.Headers.Remove("Warning");
            response.Headers.TryAddWithoutValidation("Warning", warningHeaders);
        }

        // RFC 7234 Section 5.1: Set Age header
        response.Headers.Age = currentAge;

        // Set RequestMessage on the response
        response.RequestMessage = request;
        return response;
    }

    /// <summary>RFC 5861: creates the response served instead of an error of the server.</summary>
    private HttpResponseMessage CreateStaleOnErrorResponse(HttpRequestMessage request, CacheEntry entry, TimeSpan currentAge)
    {
        // RFC 7234 Section 5.5: Add Warning headers
        return CreateCachedResponse(request, entry, currentAge, "110 - \"Response is Stale\", 111 - \"Revalidation Failed\"");
    }

    private static HttpRequestMessage CloneRequest(HttpRequestMessage original)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri)
        {
            Version = original.Version,
            VersionPolicy = original.VersionPolicy,
            // The content is shared with the original request. The caller owns it, so the clone must be
            // detached from it before it is disposed.
            Content = original.Content,
        };

        foreach (var header in original.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        // Request options carry per-request state for the inner handlers (resilience policies,
        // IHttpClientFactory metadata, ...) and must survive revalidation.
        IDictionary<string, object?> cloneOptions = clone.Options;
        foreach (var option in original.Options)
        {
            cloneOptions[option.Key] = option.Value;
        }

        return clone;
    }

    private bool CanServeStaleOnError(CacheEntry entry, TimeSpan currentAge, TimeSpan freshnessLifetime)
    {
        // RFC 5861: stale-if-error allows a stale response to be served for the given amount of time past
        // the point at which it became stale.
        if (entry.StaleIfError is null || entry.MustRevalidateWhenStale(_isSharedCache) || entry.ResponseNoCache)
            return false;

        var staleness = currentAge - freshnessLifetime;
        return staleness <= entry.StaleIfError.Value;
    }

    private static bool IsStaleIfErrorStatus(HttpStatusCode statusCode)
    {
        // RFC 5861 Section 4: an error is a situation that would result in a 500, 502, 503 or 504 response.
        // Any other status is the origin answering the request, and must reach the caller: a 404 or a 410
        // means the representation is gone, a 401 or a 403 means it is no longer accessible, and a 3xx is a
        // redirection. Serving the stored body for those would hide the answer the origin just gave.
        return (int)statusCode is 500 or 502 or 503 or 504;
    }

    private static bool IsOriginUnreachable(Exception exception, CancellationToken cancellationToken)
    {
        // A cancellation requested by the caller is not an origin failure and must propagate. A
        // TaskCanceledException without a cancellation request is an HttpClient timeout.
        if (cancellationToken.IsCancellationRequested)
            return false;

        return exception is HttpRequestException or TaskCanceledException;
    }

    private static bool HasContent(HttpRequestMessage request)
    {
        // An empty content is not sent, and some clients use one to set the content headers
        return request.Content is not null && request.Content.Headers.ContentLength is not 0;
    }

    private static bool HasConditionalHeaders(HttpRequestHeaders headers)
    {
        // RFC 9110 Section 13.1: preconditions issued by the caller. If-Range is not one of them: it decides between a
        // partial and a complete response, which the cache evaluates against the stored response.
        return headers.IfNoneMatch.Count > 0 ||
               headers.IfMatch.Count > 0 ||
               headers.IfModifiedSince is not null ||
               headers.IfUnmodifiedSince is not null;
    }

    /// <summary>Indicates whether the request has preconditions that only an origin server evaluates.</summary>
    private static bool HasOriginPreconditions(HttpRequestHeaders headers)
    {
        return headers.IfMatch.Count > 0 || headers.IfUnmodifiedSince is not null;
    }

    /// <summary>Indicates whether the client that sent the preconditions already has the stored response.</summary>
    private static bool IsNotModified(HttpRequestHeaders headers, CacheEntry entry)
    {
        if (headers.IfNoneMatch.Count > 0)
        {
            foreach (var entityTag in headers.IfNoneMatch)
            {
                if (entityTag.Equals(EntityTagHeaderValue.Any))
                    return true;

                // RFC 9110 Section 13.1.2: the weak comparison
                if (EntityTagHeaderValue.TryParse(entry.ETag, out var storedTag) && string.Equals(entityTag.Tag, storedTag.Tag, StringComparison.Ordinal))
                    return true;
            }

            // RFC 9110 Section 13.1.3: If-Modified-Since is ignored when the request has If-None-Match
            return false;
        }

        // RFC 9111 Section 4.3.2: the date of the stored response replaces a missing Last-Modified
        return headers.IfModifiedSince is { } date && (entry.LastModified ?? entry.ResponseDate) <= date;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The response owns its content")]
    private static void ConvertToNotModified(HttpResponseMessage response)
    {
        response.StatusCode = HttpStatusCode.NotModified;
        response.ReasonPhrase = null;

        // RFC 9110 Section 15.4.5: the metadata of the representation is not sent, except the fields that let the client update
        // the response it has
        var content = new ByteArrayContent([]);
        foreach (var header in response.Content.Headers)
        {
            if (header.Key is "Content-Location" or "Expires" or "Last-Modified")
            {
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        response.Content.Dispose();
        response.Content = content;
    }

    private static bool HasMismatchedValidator(CacheEntry entry, HttpResponseMessage validationResponse)
    {
        var validator = validationResponse.Headers.ETag;
        if (validator is not null)
            return !string.Equals(entry.ETag, validator.ToString(), StringComparison.Ordinal);

        var lastModified = CacheEntry.GetLastModified(validationResponse);
        return lastModified is not null && entry.LastModified != lastModified;
    }

    /// <summary>A request to the server that the concurrent requests with the same key wait for.</summary>
    private sealed class InFlightRequest
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Completion => _completion.Task;

        public void Complete() => _completion.TrySetResult();
    }

    /// <summary>Coalesces the requests to the server of one request with those of the concurrent requests with the same key.</summary>
    private sealed class CoalescingState(ConcurrentDictionary<string, InFlightRequest> inFlightRequests, string key)
    {
        private InFlightRequest? _inFlightRequest;

        /// <summary>Gets a value indicating whether the request is registered as the one the concurrent requests wait for.</summary>
        public bool HasStarted => _inFlightRequest is not null;

        /// <summary>
        /// Returns <see langword="true"/> when the request is registered as the one the concurrent requests wait for, and can go to
        /// the server. Otherwise, returns <see langword="false"/>: after registering it, so that the caller looks the cache up again
        /// first (see <see cref="HasStarted"/>), or after waiting for the concurrent request that is going to the server.
        /// </summary>
        public async ValueTask<bool> TryStartAsync(CancellationToken cancellationToken)
        {
            if (_inFlightRequest is not null)
                return true;

            var inFlightRequest = new InFlightRequest();
            var existing = inFlightRequests.GetOrAdd(key, inFlightRequest);
            if (ReferenceEquals(existing, inFlightRequest))
            {
                _inFlightRequest = inFlightRequest;
                return false;
            }

            await existing.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        public void Complete()
        {
            if (_inFlightRequest is null)
                return;

            inFlightRequests.TryRemove(new KeyValuePair<string, InFlightRequest>(key, _inFlightRequest));
            _inFlightRequest.Complete();
        }
    }
}
