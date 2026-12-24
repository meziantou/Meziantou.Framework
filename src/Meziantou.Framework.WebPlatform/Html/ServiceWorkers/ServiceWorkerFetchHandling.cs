using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The fetch handling of the service workers (https://w3c.github.io/ServiceWorker/#handle-fetch), called by the HTTP fetch
/// of the fetch algorithm (https://fetch.spec.whatwg.org/#concept-http-fetch, step 5) for the requests whose service-workers
/// mode is "all": the request of a navigation or of a worker script is handled by the service worker whose registration
/// matches its URL, a subresource request by the active service worker of its client. The fetch event is dispatched on the
/// thread of the service worker, and the response is given back on the thread of the client.
/// </summary>
internal static class ServiceWorkerFetchHandling
{
    /// <summary>Whether the scope of a registration that has an active worker matches <paramref name="url"/>: the navigations of <paramref name="browsingContext"/> to the URL are handled by a service worker.</summary>
    public static bool HasActiveWorker(BrowsingContext browsingContext, Urls.UrlRecord url)
    {
        var options = browsingContext.Options;
        if (options.ScriptEngine is null || !options.EffectiveFeatures.ServiceWorkersEnabled || browsingContext.IsDestroyed || url.Scheme is not ("http" or "https") || !ReferrerPolicies.IsPotentiallyTrustworthy(url))
            return false;

        var registry = ServiceWorkerRegistry.Get(browsingContext);
        var registration = registry.Match(ServiceWorkerRegistry.GetStorageKey(url, browsingContext.IsCredentiallessNavigable, browsingContext, isNavigable: true), url);
        lock (registry.Lock)
        {
            return registration?.Active is not null;
        }
    }

    /// <summary>
    /// https://w3c.github.io/ServiceWorker/#handle-fetch: returns the response of the service worker, a network error, or
    /// null when the request is not handled by a service worker (it is fetched from the network).
    /// </summary>
    public static Task<FetchResponse?> HandleFetchAsync(FetchRequest request, CancellationToken cancellationToken)
    {
        var eventLoop = request.Navigable?.EventLoop ?? request.Client?.EnvironmentEventLoop ?? request.KeepaliveBrowsingContext?.EventLoop;
        var options = request.Navigable?.Options ?? request.Client?.EnvironmentOptions;
        if (eventLoop is null || options is null || options.ScriptEngine is null || !options.EffectiveFeatures.ServiceWorkersEnabled)
            return Task.FromResult<FetchResponse?>(null);

        if (request.Destination is RequestDestination.Embed or RequestDestination.Object)
            return Task.FromResult<FetchResponse?>(null);

        ServiceWorkerRegistrationRecord? registration;
        var reservedClient = request.ReservedClient;
        // The static imports of a module worker have the destination of the worker, but no reserved client (the specification
        // asserts that a non-subresource request has one): as in the browsers, they are handled as the subresources of their client
        var isNonSubresource = IsNonSubresourceRequest(request) && !(reservedClient is null && request.Destination is RequestDestination.Worker or RequestDestination.SharedWorker or RequestDestination.ServiceWorker);
        if (isNonSubresource)
        {
            // The request of a navigation or of a worker: the registration whose scope matches the URL of the request
            // The registration is matched with the current URL of the request (the URL of the last redirect of a navigation)
            var url = request.CurrentUrl;
            if (reservedClient is null || !ReferrerPolicies.IsPotentiallyTrustworthy(url) || url.Scheme is not ("http" or "https"))
                return Task.FromResult<FetchResponse?>(null);

            var browsingContext = request.Navigable ?? request.Client?.EnvironmentBrowsingContext;
            if (browsingContext is null || browsingContext.IsDestroyed)
                return Task.FromResult<FetchResponse?>(null);

            // The reserved client of a nested navigation is not a secure context when its parent is not one, and its storage key
            // is opaque when the navigable is sandboxed without allow-same-origin
            if (request.Navigable?.Parent?.Window is { IsSecureContext: false } || request.Navigable is { HasSandboxedOriginFlag: true })
                return Task.FromResult<FetchResponse?>(null);

            var registry = ServiceWorkerRegistry.Get(browsingContext);
            var credentialless = request.Navigable is { } navigable ? navigable.IsCredentiallessNavigable : request.Client?.IsCredentialless ?? false;
            registration = registry.Match(ServiceWorkerRegistry.GetStorageKey(url, credentialless, browsingContext, isNavigable: request.Navigable is not null), url);
            ServiceWorkerRecord? activeWorker;
            lock (registry.Lock)
            {
                activeWorker = registration?.Active;
            }

            if (registration is null || activeWorker is null)
                return Task.FromResult<FetchResponse?>(null);

            reservedClient.ActiveServiceWorker = activeWorker;
        }
        else
        {
            if (request.Client?.ActiveServiceWorker is not { } controller)
                return Task.FromResult<FetchResponse?>(null);

            registration = controller.Registration;
        }

        // The router rules of the active worker are evaluated before the fetch event is dispatched
        var routerRule = EvaluateRouterRules(request, registration, isNonSubresource, eventLoop.TimeProvider, out var routerActiveWorker);
        if (routerRule is not null)
        {
            switch (routerRule.Source)
            {
                case RouterSourceKind.Network:
                    return Task.FromResult<FetchResponse?>(null);

                case RouterSourceKind.Cache:
                    request.Timing.ServiceWorkerCacheLookupStart = eventLoop.TimeProvider.GetTimestamp();
                    return Task.FromResult(LookUpCache(request, registration, routerActiveWorker!, routerRule.CacheName, options));

                case RouterSourceKind.RaceNetworkAndFetchHandler when request.Method == "GET":
                    return CompleteOnClient(request, eventLoop, registration.Registry, RaceNetworkAndFetchHandlerAsync(request, registration, isNonSubresource, request.Client?.EnvironmentId ?? "", cancellationToken), cancellationToken);
            }
        }

        // The navigation preload request is sent in parallel with the fetch event
        NavigationPreload? preload = null;
        if (request.Mode == RequestMode.Navigate && request.Method == "GET" && ShouldPreload(registration, out var headerValue))
        {
            // As the request of the fetch event, the preload request has a single URL (the current URL of the navigation
            // request), and keeps the URLs of the redirects of the navigation (see FetchRequest.NavigationRedirectUrls)
            var preloadRequest = request.Clone();
            preloadRequest.UrlList = [request.CurrentUrl];
            preloadRequest.NavigationRedirectUrls = [.. request.NavigationRedirectUrls, .. request.UrlList.Take(request.UrlList.Count - 1)];
            preloadRequest.HeaderList = [.. request.HeaderList, new("Service-Worker-Navigation-Preload", headerValue)];
            preloadRequest.ServiceWorkersMode = ServiceWorkersMode.None;
            preloadRequest.ReservedClient = null;
            preloadRequest.IsBodyReadCompletely = true;

            // The redirect of the preload request is not followed: the service worker gets an opaque-redirect filtered
            // response (the fetch of a navigation gives the response of the redirect itself)
            var navigationPreload = new NavigationPreload(preloadRequest);
            preload = navigationPreload;
            navigationPreload.Response = Fetching.StartFetch(preloadRequest, cancellationToken).ContinueWith(
                completed =>
                {
                    // The time the response of the preload ended, for its resource timing entry (reported to the service worker)
                    navigationPreload.EndTimestamp = eventLoop.TimeProvider.GetTimestamp();
                    var response = Fetching.GetResult(completed);
                    return !response.IsNetworkError && response.Type != FetchResponseType.OpaqueRedirect && response.Internal.Status is 301 or 302 or 303 or 307 or 308 ? response.Internal.ToOpaqueRedirect() : response;
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        var clientId = request.Client?.EnvironmentId ?? "";
        request.Timing.ServiceWorkerStart = eventLoop.TimeProvider.GetTimestamp();

        // The response of a speculative fetch is not reused by the fetch of the parser (it is not stored in the HTTP cache), which sends
        // the request again; the browsers send one request. A service worker gets one fetch event for the two requests when
        // the speculative one is still handled: the request of the parser waits for its response.
        var speculativeKey = !isNonSubresource && request is { Method: "GET", Body: null, Client: not null } ? new SpeculativeFetchKey(request.CurrentUrl.Serialize(), request.Destination, request.Mode, request.CredentialsMode) : (SpeculativeFetchKey?)null;
        if (speculativeKey is not { } key || request.IsSpeculative || !request.Client!.TryTakeSpeculativeServiceWorkerFetch(key, out var dispatch))
        {
            dispatch = CreateFetchEventAndDispatchAsync(request, registration, isNonSubresource, clientId, preload, raceResponse: null, cancellationToken);
            if (speculativeKey is { } speculativeFetchKey && request.IsSpeculative)
            {
                request.Client!.AddSpeculativeServiceWorkerFetch(speculativeFetchKey, dispatch);
            }
        }

        // https://w3c.github.io/ServiceWorker/#handle-fetch, step 19: the response of a request routed to the fetch event comes
        // from the fetch event (the final source is the network when the fetch event does not respond)
        if (routerRule is not null)
        {
            dispatch = SetFinalRouterSourceAsync(dispatch, request.Timing);
        }

        return CompleteOnClient(request, eventLoop, registration.Registry, dispatch, cancellationToken);
    }

    /// <summary>
    /// Gives the response of the service worker to the client: the client waits for the service worker (an operation of its
    /// event loop), and gets the response from a task of its event loop (the fetch algorithm continues on the thread of the client).
    /// </summary>
    private static Task<FetchResponse?> CompleteOnClient(FetchRequest request, DomEventLoop eventLoop, ServiceWorkerRegistry dispatchRegistry, Task<FetchResponse?> dispatch, CancellationToken cancellationToken)
    {
        // The dispatch runs in parallel: it is running (for a host that advances a fake clock) until the client gets the response
        dispatchRegistry.BeginParallelOperation();
        if (request.Synchronous)
        {
            var result = WaitSynchronously(dispatch, cancellationToken);
            dispatchRegistry.EndParallelOperation();
            return Task.FromResult(result);
        }

        var completion = new TaskCompletionSource<FetchResponse?>();
        eventLoop.BeginOperation();
        _ = dispatch.ContinueWith(
            completed =>
            {
                var response = completed.IsCompletedSuccessfully ? completed.Result : FetchResponse.NetworkError(aborted: completed.IsCanceled);
                eventLoop.QueueTask(() => completion.TrySetResult(response));
                if (eventLoop.IsDisposed && completion.TrySetResult(FetchResponse.NetworkError(aborted: true)))
                {
                    ResponseBodies.Discard(response?.Internal.Resource);
                }

                eventLoop.EndOperation();
                dispatchRegistry.EndParallelOperation();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return completion.Task;
    }

    /// <summary>
    /// https://w3c.github.io/ServiceWorker/#handle-fetch, step 15: returns the router rule that matches the request (the
    /// source of the timing info of the request is set), or null when the request is handled by the fetch event as usual.
    /// The registration is updated when the request does not go to the fetch event.
    /// </summary>
    private static ServiceWorkerRouterRule? EvaluateRouterRules(FetchRequest request, ServiceWorkerRegistrationRecord registration, bool isNonSubresource, TimeProvider timeProvider, out ServiceWorkerRecord? activeWorker)
    {
        var registry = registration.Registry;
        bool shouldSoftUpdate;
        lock (registry.Lock)
        {
            activeWorker = registration.Active;
            shouldSoftUpdate = isNonSubresource || registration.IsStale(registry.Now);
        }

        if (activeWorker is null || activeWorker.RouterRules.Count == 0)
            return null;

        request.Timing.ServiceWorkerRouterEvaluationStart = timeProvider.GetTimestamp();
        if (ServiceWorkerRouter.GetRouterSource(activeWorker, request) is not { } rule)
            return null;

        request.Timing.ServiceWorkerMatchedRouterSource = rule.SourceName;
        request.Timing.ServiceWorkerFinalRouterSource = "network";

        // The fetch event updates the registration when it is dispatched (a race dispatches it, but not for a non-GET request)
        if (shouldSoftUpdate && rule.Source is RouterSourceKind.Network or RouterSourceKind.Cache)
        {
            registry.ScheduleSoftUpdate(registration);
        }

        return rule;
    }

    /// <summary>
    /// https://w3c.github.io/ServiceWorker/#handle-fetch, step 15.3.3: the response stored for the request in the caches of the
    /// storage key of the registration (or of the cache named by the rule), or null to fetch the request from the network.
    /// </summary>
    private static FetchResponse? LookUpCache(FetchRequest request, ServiceWorkerRegistrationRecord registration, ServiceWorkerRecord activeWorker, string? cacheName, BrowsingContextOptions options)
    {
        // The caches of a partitioned storage key (a credentialless iframe) are in memory, in the storage of the top-level
        // window of its clients: they are not looked up, and the request is fetched from the network
        if (registration.StorageKey.PartitionNonce is not null)
            return null;

        var coordinator = (options.CacheStorage ?? registration.Registry.GroupOwner.CacheStorageBackend).Coordinator;
        var origin = registration.StorageKey.Serialize();
        var query = new CachedRequest { Method = request.Method, Url = request.CurrentUrl.Serialize(), Headers = request.HeaderList };
        CacheEntry? entry = null;
        foreach (var name in coordinator.Keys(origin))
        {
            if (cacheName is not null && !string.Equals(name, cacheName, StringComparison.Ordinal))
                continue;

            // The specification stops at the first cache that has no entry for the request; as caches.match(), every cache
            // is looked up (in creation order)
            if (CacheStorageCoordinator.QueryCache(coordinator.Open(origin, name), query, default) is [var match, ..])
            {
                entry = match;
                break;
            }
        }

        if (entry is null)
            return null;

        var response = ToFetchResponse(entry);

        // An opaque response blocked by the cross-origin resource policy of the service worker is not used
        if (response.Type == FetchResponseType.Opaque && response.Internal.Url is { } responseUrl
            && CrossOriginResourcePolicy.IsBlocked(OriginRecord.FromUrl(activeWorker.ScriptUrl), EmbedderPolicyValue.UnsafeNone, responseUrl, response.Internal.HeaderList, forNavigation: false, response.Internal.RequestIncludesCredentials))
        {
            return null;
        }

        request.Timing.ServiceWorkerFinalRouterSource = "cache";
        return response;
    }

    /// <summary>Converts the response of a cache entry to a response of the fetch algorithm (the filtered response stored in the cache).</summary>
    private static FetchResponse ToFetchResponse(CacheEntry entry)
    {
        var cached = entry.Response;
        List<KeyValuePair<string, string>> headers = [.. cached.Headers];
        if (cached.CrossOriginResourcePolicy is { } policy && !headers.Exists(header => string.Equals(header.Key, "Cross-Origin-Resource-Policy", StringComparison.OrdinalIgnoreCase)))
        {
            headers.Add(new("Cross-Origin-Resource-Policy", policy));
        }

        var response = FetchResponse.Create(cached.Status, cached.StatusText, headers, cached.Body?.ToArray());
        response.RequestIncludesCredentials = cached.RequestIncludesCredentials;
        IEnumerable<string> urls = cached.UrlList.Count > 0 ? cached.UrlList : [entry.Request.Url];
        foreach (var url in urls)
        {
            if (Urls.UrlParser.Parse(url, baseUrl: null) is { } parsedUrl)
            {
                response.UrlList.Add(parsedUrl);
            }
        }

        switch (cached.Type)
        {
            case "basic":
                return response.ToBasic();
            case "cors":
                // The headers of the entry were already filtered
                response.CorsExposedHeaderNames = [.. response.HeaderList.Select(header => header.Key)];
                return response.ToCors();
            case "opaque":
                return response.ToOpaque();
            default:
                return response;
        }
    }

    /// <summary>
    /// https://w3c.github.io/ServiceWorker/#handle-fetch, step 15.3.4: the request is sent to the network while the fetch event
    /// is dispatched. The response is the first of a response of the network whose status is an ok status, and of the
    /// response of the fetch event (the response of the network when the fetch event does not respond).
    /// </summary>
    private static async Task<FetchResponse?> RaceNetworkAndFetchHandlerAsync(FetchRequest request, ServiceWorkerRegistrationRecord registration, bool isNonSubresource, string clientId, CancellationToken cancellationToken)
    {
        // As the request of a navigation preload, the network request has the current URL of the request
        var networkRequest = request.Clone();
        networkRequest.UrlList = [request.CurrentUrl];
        networkRequest.NavigationRedirectUrls = [.. request.NavigationRedirectUrls, .. request.UrlList.Take(request.UrlList.Count - 1)];
        networkRequest.ServiceWorkersMode = ServiceWorkersMode.None;
        networkRequest.ReservedClient = null;
        request.Timing.ServiceWorkerStart = registration.Registry.EventLoop.TimeProvider.GetTimestamp();
#pragma warning disable CA2000, CA2025 // The cancellation is disposed when the network request completes (the fetch event can win before)
        var networkCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var race = new RaceNetworkResponse(Fetching.StartFetch(networkRequest, networkCancellation.Token));
        var network = race.Response;
        _ = network.ContinueWith(_ => networkCancellation.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
#pragma warning restore CA2000, CA2025

        var result = new TaskCompletionSource<(FetchResponse? Response, string UsedRoute)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = network.ContinueWith(
            completed =>
            {
                var response = Fetching.GetResult(completed);
                if (!response.IsNetworkError && response.Status is >= 200 and <= 299)
                {
                    result.TrySetResult((response, "network"));
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        // The fetch event is still dispatched when the network wins
#pragma warning disable CA2025 // The fetch event does not use the cancellation of the network request
        var fetchHandler = CreateFetchEventAndDispatchAsync(request, registration, isNonSubresource, clientId, preload: null, race, cancellationToken);
#pragma warning restore CA2025
        _ = fetchHandler.ContinueWith(
            completed =>
            {
                race.Release();
                var response = completed.IsCompletedSuccessfully ? completed.Result : FetchResponse.NetworkError(aborted: completed.IsCanceled);
                if (response is { IsNetworkError: false } && !(network.IsCompletedSuccessfully && ReferenceEquals(response, network.Result)))
                {
                    CancelNetwork(networkCancellation);
                }

                if (result.TrySetResult((response, "fetch-event")))
                {
                    _ = network.ContinueWith(_ => DiscardNetworkResponse(response), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                else if (response is not null && !(network.IsCompletedSuccessfully && ReferenceEquals(response, network.Result)))
                {
                    // The network won: the response of the fetch event is not used
                    ResponseBodies.Discard(response.Internal.Resource);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        var (routedResponse, usedRoute) = await result.Task.ConfigureAwait(false);
        if (routedResponse is not null)
        {
            request.Timing.ServiceWorkerFinalRouterSource = usedRoute;
        }

        return routedResponse;

        // The fetch event won: the client does not read the response of the network. Its connection is closed, unless the service
        // worker reads a copy of the response.
        void DiscardNetworkResponse(FetchResponse? usedResponse)
        {
            var response = Fetching.GetResult(network);
            if (!response.IsNetworkError && !ReferenceEquals(response, usedResponse))
            {
                ResponseBodies.Discard(response.Internal.Resource);
            }
        }

        static void CancelNetwork(CancellationTokenSource cancellation)
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The network request completed
            }
        }
    }

    /// <summary>Sets the final router source of a request routed to the fetch event once the fetch event gave a response.</summary>
    private static async Task<FetchResponse?> SetFinalRouterSourceAsync(Task<FetchResponse?> dispatch, FetchTimestamps timing)
    {
        var response = await dispatch.ConfigureAwait(false);
        if (response is not null)
        {
            timing.ServiceWorkerFinalRouterSource = "fetch-event";
        }

        return response;
    }

    private static FetchResponse? WaitSynchronously(Task<FetchResponse?> dispatch, CancellationToken cancellationToken)
    {
        using var blockingWait = DomEventLoop.EnterBlockingWait(dispatch, cancellationToken);
        using var registration = blockingWait.Registration;
        try
        {
            dispatch.Wait(cancellationToken);
            return dispatch.GetAwaiter().GetResult();
        }
#pragma warning disable CA1031 // A failure of the service worker is a network error
        catch (Exception)
#pragma warning restore CA1031
        {
            return FetchResponse.NetworkError(aborted: cancellationToken.IsCancellationRequested);
        }
    }

    /// <summary>https://fetch.spec.whatwg.org/#non-subresource-request</summary>
    internal static bool IsNonSubresourceRequest(FetchRequest request) => request.Destination is RequestDestination.Document or RequestDestination.Iframe or RequestDestination.Frame
        or RequestDestination.Embed or RequestDestination.Object or RequestDestination.Worker or RequestDestination.SharedWorker or RequestDestination.ServiceWorker;

    private static bool ShouldPreload(ServiceWorkerRegistrationRecord registration, out string headerValue)
    {
        lock (registration.Registry.Lock)
        {
            headerValue = registration.NavigationPreloadHeaderValue;
            return registration.NavigationPreloadEnabled && registration.Active is { EventTypesToHandle: { } types, AllFetchListenersAreEmpty: false } && types.Contains("fetch");
        }
    }

    /// <summary>https://w3c.github.io/ServiceWorker/#create-fetch-event-and-dispatch</summary>
    private static async Task<FetchResponse?> CreateFetchEventAndDispatchAsync(FetchRequest request, ServiceWorkerRegistrationRecord registration, bool isNonSubresource, string clientId, NavigationPreload? preload, RaceNetworkResponse? raceResponse, CancellationToken cancellationToken)
    {
        var registry = registration.Registry;
        ServiceWorkerRecord? activeWorker;
        bool shouldSoftUpdate;
        lock (registry.Lock)
        {
            activeWorker = registration.Active;
            shouldSoftUpdate = isNonSubresource || registration.IsStale(registry.Now);
        }

        if (activeWorker is null)
            return null;

        if (ServiceWorkerRegistry.ShouldSkipEvent(activeWorker, "fetch") || activeWorker.AllFetchListenersAreEmpty)
        {
            if (shouldSoftUpdate)
            {
                registry.ScheduleSoftUpdate(registration);
            }

            return null;
        }

        var measure = WebPlatformTelemetry.StartServiceWorkerFetchEvent(request);
        try
        {
            var response = await DispatchFetchEventAndWaitAsync(request, registration, activeWorker, shouldSoftUpdate, isNonSubresource, clientId, preload, raceResponse, measure.Activity, cancellationToken).ConfigureAwait(false);
            WebPlatformTelemetry.StopServiceWorkerFetchEvent(measure, response, exception: null);
            return response;
        }
        catch (Exception ex)
        {
            WebPlatformTelemetry.StopServiceWorkerFetchEvent(measure, response: null, ex);
            throw;
        }
    }

    /// <summary>
    /// https://w3c.github.io/ServiceWorker/#create-fetch-event-and-dispatch (the steps after the active worker handles the
    /// fetch event): the fetch event is dispatched in the service worker, and its response is awaited. The listeners run in
    /// <paramref name="activity"/>.
    /// </summary>
    private static async Task<FetchResponse?> DispatchFetchEventAndWaitAsync(FetchRequest request, ServiceWorkerRegistrationRecord registration, ServiceWorkerRecord activeWorker, bool shouldSoftUpdate, bool isNonSubresource, string clientId, NavigationPreload? preload, RaceNetworkResponse? raceResponse, System.Diagnostics.Activity? activity, CancellationToken cancellationToken)
    {
        var registry = registration.Registry;

        // The resulting client of a navigational prefetch is not exposed (https://github.com/WICG/nav-speculation/issues/346)
        var resultingClientId = isNonSubresource && !request.IsPrefetch && request.ReservedClient is { } reservedClient ? reservedClient.Id : "";
        var replacesClientId = request.Mode == RequestMode.Navigate ? request.ReplacesClientId ?? "" : "";
        Interlocked.Increment(ref activeWorker.PendingFunctionalEvents);
        FetchEventOutcome outcome;
        string? raceUrl = null;
        try
        {
            await registry.WaitForActivationAsync(activeWorker).ConfigureAwait(false);
            if (await registry.RunServiceWorkerAsync(activeWorker).ConfigureAwait(false) == ServiceWorkerStartStatus.Failure)
            {
                outcome = FetchEventOutcome.Failed;
            }
            else
            {
                var wait = registry.CreateWait<FetchEventOutcome>();
                request.Timing.ServiceWorkerReady = registry.EventLoop.TimeProvider.GetTimestamp();
                raceUrl = raceResponse is null ? null : request.CurrentUrl.Serialize();
                if (raceUrl is not null)
                {
                    activeWorker.SetRaceResponse(raceUrl, raceResponse!);
                }

                // A worker terminated because its registration was cleared (Clear-Site-Data) fails the fetch, as in Chromium,
                // whether the event was dispatched or not; a worker that stopped otherwise lets the request go to the network
                registry.QueueTaskOnWorker(
                    activeWorker,
                    global =>
                    {
                        using var activityScope = WebPlatformTelemetry.EnterActivity(activity);
                        DispatchFetchEvent(global, registry, activeWorker, request, clientId, resultingClientId, replacesClientId, preload, wait, cancellationToken);
                    },
                    () => wait.Complete(registration.IsUnregistered ? FetchEventOutcome.Terminated : FetchEventOutcome.Failed));
                outcome = await wait.WaitAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (raceUrl is not null)
            {
                activeWorker.RemoveRaceResponse(raceUrl, raceResponse!);
            }

            registry.OnFunctionalEventEnded(activeWorker);
        }

        if (shouldSoftUpdate)
        {
            registry.ScheduleSoftUpdate(registration);
        }

        // The handled promise is settled on the thread of the service worker
        var handled = outcome.Handled;
        var global = outcome.Global;
        void SettleHandled(bool networkError)
        {
            if (handled is null || global is null)
                return;

            global.QueueGlobalTask(() =>
            {
                if (networkError)
                {
                    handled.TrySetException(new DomException("The fetch event was not handled", "NetworkError"));
                }
                else
                {
                    handled.TrySetResult();
                }
            });
        }

        if (!outcome.RespondWithEntered)
        {
            // A request whose streamed body was used by the service worker cannot be sent to the network (https://w3c.github.io/ServiceWorker/#create-fetch-event-and-dispatch
            // sets handleFetchFailed, as in Chromium; the body of the network request is the other branch of the tee of the body)
            SettleHandled(networkError: outcome.Canceled || outcome.RequestBodyUsed);
            if (outcome.Canceled || outcome.RequestBodyUsed)
                return FetchResponse.NetworkError();

            // The response of the network request of a race-network-and-fetch-handler router rule is used when the fetch event
            // does not respond (https://w3c.github.io/ServiceWorker/#create-fetch-event-and-dispatch, step 18.3)
            if (raceResponse is not null)
            {
                var networkResponse = await raceResponse.Response.ContinueWith(Fetching.GetResult, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).ConfigureAwait(false);
                return networkResponse.Aborted ? null : networkResponse;
            }

            return null;
        }

        if (outcome.HandleFetchFailed || outcome.Response is null)
        {
            SettleHandled(networkError: true);
            return FetchResponse.NetworkError();
        }

        SettleHandled(networkError: false);

        // A response that the service worker gives (e.g. the document of a navigation) is in the address space of its script:
        // a document of a public site stays public (https://wicg.github.io/local-network-access/#policy-container-ip-address-space)
        outcome.Response.Internal.AddressSpace = outcome.Global?.EnvironmentDocument.AddressSpace;
        return outcome.Response;
    }

    /// <summary>Dispatches the fetch event at the global object of the service worker (on its thread).</summary>
    private static void DispatchFetchEvent(ServiceWorkerGlobalScope global, ServiceWorkerRegistry registry, ServiceWorkerRecord worker, FetchRequest request, string clientId, string resultingClientId, string replacesClientId, NavigationPreload? preload, ServiceWorkerWait<FetchEventOutcome> completion, CancellationToken cancellationToken)
    {
        if (global.ScriptEngine?.GetServiceWorkerFetchOperations(global) is not { } operations)
        {
            completion.Complete(FetchEventOutcome.Failed);
            return;
        }

        var abortController = new AbortController();
        if (cancellationToken.CanBeCanceled)
        {
            // The signal of the request is aborted with the deserialized abort reason of the fetch controller (https://w3c.github.io/ServiceWorker/#on-fetch-request-algorithm)
            cancellationToken.Register(() => global.QueueGlobalTask(() =>
            {
                object? reason = null;
                if (request.SerializedAbortReason is { } serializedReason && !serializedReason.TryDeserialize(global, out reason, out _))
                {
                    reason = null;
                }

                abortController.Abort(reason);
            }));
        }

        var requestObject = operations.CreateRequest(request, abortController.Signal);
        Task<object?> preloadResponse;
        if (preload is null)
        {
            preloadResponse = Task.FromResult<object?>(null);
        }
        else
        {
            // https://w3c.github.io/ServiceWorker/#handle-fetch, step 21.7: the timing of the preload request is reported to the
            // global object of the active worker, with the "navigation" initiator type
            var preloadCompletion = new TaskCompletionSource<object?>();
            var preloadTiming = ResourceTiming.Start(global, preload.Request, "navigation");
            _ = preload.Response.ContinueWith(
                completed => global.QueueGlobalTask(() =>
                {
                    var response = Fetching.GetResult(completed);
                    preloadTiming?.Report(response, preload.EndTimestamp);
                    if (response.IsNetworkError)
                    {
                        preloadCompletion.TrySetException(new TypeErrorException("The navigation preload request failed"));
                    }
                    else
                    {
                        preloadCompletion.TrySetResult(operations.CreateResponse(response));
                    }
                }),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            preloadResponse = preloadCompletion.Task;
        }

        var handled = new TaskCompletionSource();
        var @event = new FetchEvent("fetch", new FetchEventInit
        {
            Cancelable = true,
            Request = requestObject,
            PreloadResponse = preloadResponse,
            ClientId = clientId,
            ResultingClientId = resultingClientId,
            ReplacesClientId = replacesClientId,
            Handled = handled.Task,
        })
        {
            // The body of a response is given to fetch() as it is read (the other requests that read their body as it arrives,
            // e.g. the media elements, get the complete body of the response of a service worker)
            StreamsResponseBody = request.StreamsBody && request.Destination == RequestDestination.Empty,
        };

        global.FireEvent(@event);
        global.UpdateExtendedEvents(@event);
        var respondWithEntered = @event.RespondWithEntered;
        var canceled = @event.CanceledFlag;

        // https://w3c.github.io/ServiceWorker/#create-fetch-event-and-dispatch: the request was not responded to and its body is a
        // stream: the body that the service worker used cannot be sent to the network, otherwise it is canceled
        var bodyUsed = false;
        if (!respondWithEntered && request is { Body: not null, BodyHasSource: false })
        {
            bodyUsed = !operations.CancelRequestBody(requestObject);
        }

        // A worker terminated while the event waits for its response (respondWith) fails the fetch when its registration was
        // cleared (see the dispatch)
        void OnTerminated()
        {
            if (worker.Registration.IsUnregistered)
            {
                completion.Complete(FetchEventOutcome.Terminated);
            }
        }

        registry.AddTerminationCallback(worker, OnTerminated);
        _ = @event.WhenResponded.ContinueWith(
            _ =>
            {
                registry.RemoveTerminationCallback(worker, OnTerminated);
                completion.Complete(new FetchEventOutcome(respondWithEntered, canceled, @event.RespondWithError, @event.PotentialResponse, handled, global) { RequestBodyUsed = bodyUsed });
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>The key of a speculative fetch of a document that a service worker handles (see <see cref="HandleFetchAsync"/>).</summary>
    internal readonly record struct SpeculativeFetchKey(string Url, RequestDestination Destination, RequestMode Mode, FetchCredentialsMode CredentialsMode);

    private sealed record FetchEventOutcome(bool RespondWithEntered, bool Canceled, bool HandleFetchFailed, FetchResponse? Response, TaskCompletionSource? Handled, ServiceWorkerGlobalScope? Global)
    {
        /// <summary>Whether the service worker used the stream of the body of a request that it did not respond to: the request cannot fall back to the network.</summary>
        public bool RequestBodyUsed { get; init; }

        public static FetchEventOutcome Failed { get; } = new(RespondWithEntered: false, Canceled: false, HandleFetchFailed: true, Response: null, Handled: null, Global: null);

        /// <summary>The service worker was terminated because its registration was cleared: the fetch is a network error.</summary>
        public static FetchEventOutcome Terminated { get; } = new(RespondWithEntered: true, Canceled: false, HandleFetchFailed: true, Response: null, Handled: null, Global: null);
    }
}

/// <summary>
/// The navigation preload request of a navigation handled by a service worker (https://w3c.github.io/ServiceWorker/#handle-fetch,
/// step 21), sent in parallel with the fetch event.
/// </summary>
internal sealed class NavigationPreload(FetchRequest request)
{
    /// <summary>The preload request.</summary>
    public FetchRequest Request { get; } = request;

    /// <summary>The response of the preload request (a redirect is an opaque-redirect filtered response).</summary>
    public Task<FetchResponse> Response { get; set; } = null!;

    /// <summary>The time the response of the preload request ended.</summary>
    public long EndTimestamp { get; set; }
}

/// <summary>
/// The reserved client of a request (https://fetch.spec.whatwg.org/#concept-request-reserved-client): the environment that
/// the response of a navigation or of a worker script creates, whose id and active service worker are given to the new
/// document or worker.
/// </summary>
internal sealed class ReservedClient
{
    private ServiceWorkerRecord? _activeServiceWorker;

    public ReservedClient(string origin)
    {
        Origin = origin;
        Id = Guid.NewGuid().ToString("D");
    }

    /// <summary>Creates the reserved client of a navigation whose document is expected to reuse the window of the initial <c>about:blank</c> document.</summary>
    public ReservedClient(string origin, string initialDocumentId)
    {
        Origin = origin;
        Id = initialDocumentId;
        HasIdOfInitialDocument = true;
    }

    /// <summary>The id of the environment (https://html.spec.whatwg.org/multipage/webappapis.html#concept-environment-id).</summary>
    public string Id { get; }

    /// <summary>Whether <see cref="Id"/> is the id of the environment of the initial <c>about:blank</c> document of the navigable.</summary>
    public bool HasIdOfInitialDocument { get; }

    /// <summary>The serialized origin of the creation URL of the environment.</summary>
    public string Origin { get; }

    /// <summary>The active service worker set by the fetch handling (read by the thread of the client).</summary>
    public ServiceWorkerRecord? ActiveServiceWorker
    {
        get => Volatile.Read(ref _activeServiceWorker);
        set => Volatile.Write(ref _activeServiceWorker, value);
    }
}
