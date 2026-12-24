using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Scripting;

// The Request and Response objects of the service workers (https://w3c.github.io/ServiceWorker/#fetchevent): the request of a
// fetch event is a Request object created from a request of the fetch algorithm, and the Response object given to
// respondWith() is read as a response of the fetch algorithm (the objects are implemented in JavaScript, see Fetch.js).
public sealed partial class WebIdlRealm<TAdapter, TValue> : IServiceWorkerFetchOperations
{
    private TValue CacheSupport => Adapter.Get(GetFetch(), Key("cacheSupport"));

    /// <summary>
    /// Converts a value to a <c>Request</c> or a <c>Response</c> object (https://webidl.spec.whatwg.org/#js-interface): the
    /// objects are implemented in JavaScript, so the .NET member gets the value of the engine.
    /// </summary>
    internal object ToFetchObject(TValue value, string interfaceName)
    {
        if (!Adapter.IsObject(value))
            throw CreateTypeError($"The value is not of type '{interfaceName}'");

        var record = Adapter.RunInRealm(EngineRealm, () => Adapter.Call(Adapter.Get(CacheSupport, Key(interfaceName == "Request" ? "getRequestRecord" : "getResponseRecord")), Adapter.Undefined, [value]));
        if (Adapter.IsUndefined(record))
            throw CreateTypeError($"The value is not of type '{interfaceName}'");

        return value;
    }

    object IServiceWorkerFetchOperations.CreateRequest(FetchRequest request, AbortSignal abortSignal) => Adapter.RunInRealm(EngineRealm, () =>
    {
        var serialized = CreateInternalObject();
        SetMember(serialized, "method", Adapter.FromString(request.Method));
        // The URL of the Request object is the current URL of the request; the URLs of the redirects of a navigation and
        // the context of its cookies are kept with it (see FetchRequest.NavigationRedirectUrls)
        var url = request.CurrentUrl.Serialize();
        SetMember(serialized, "urlList", CreateArray([Adapter.FromString(url)]));
        // The data that a script cannot set is kept by the host: the token of the request is given back by Fetch.js when the
        // service worker fetches the request again (see CreateFetchRequest)
        var token = CreateInternalObject();
        FetchEventRequests.AddOrUpdate(token, new FetchEventRequestContext(url, request.Origin, request.Mode == RequestMode.Navigate, [.. request.UrlList.Take(request.UrlList.Count - 1)], request.CookieContext, request.Destination));
        SetMember(serialized, "fetchEvent", token);
        SetMember(serialized, "headers", FromHeaderList(request.HeaderList));
        SetMember(serialized, "mode", Adapter.FromString(request.Mode switch
        {
            RequestMode.SameOrigin => "same-origin",
            RequestMode.NoCors => "no-cors",
            RequestMode.Navigate => "navigate",
            RequestMode.WebSocket => "websocket",
            _ => "cors",
        }));
        SetMember(serialized, "credentials", Adapter.FromString(request.CredentialsMode switch
        {
            FetchCredentialsMode.Omit => "omit",
            FetchCredentialsMode.Include => "include",
            _ => "same-origin",
        }));
        SetMember(serialized, "cache", Adapter.FromString(request.CacheMode));
        SetMember(serialized, "redirect", Adapter.FromString(request.RedirectMode switch
        {
            FetchRedirectMode.Error => "error",
            FetchRedirectMode.Manual => "manual",
            _ => "follow",
        }));
        SetMember(serialized, "integrity", Adapter.FromString(request.Integrity));
        SetMember(serialized, "referrer", Adapter.FromString(request.Referrer));
        SetMember(serialized, "referrerPolicy", Adapter.FromString(request.ReferrerPolicy));
        SetMember(serialized, "origin", Adapter.FromString(request.Origin));
        var destination = FetchMetadata.GetDestinationName(request.Destination);
        SetMember(serialized, "destination", Adapter.FromString(destination == "empty" ? "" : destination));
        SetMember(serialized, "keepalive", Adapter.FromBoolean(request.Keepalive));
        SetMember(serialized, "targetAddressSpace", Adapter.FromString(request.TargetAddressSpace switch
        {
            IPAddressSpace.Local => "local",
            IPAddressSpace.Loopback => "loopback",
            _ => "public",
        }));
        SetMember(serialized, "reloadNavigation", Adapter.FromBoolean(request.IsReloadNavigation));
        SetMember(serialized, "historyNavigation", Adapter.FromBoolean(request.IsHistoryNavigation));
        SetMember(serialized, "body", request.Body is { } body ? FromBuffer(JsBufferKind.Uint8Array, body) : Adapter.Null);
        return (object)Adapter.Call(Adapter.Get(CacheSupport, Key("createFetchEventRequest")), Adapter.Undefined, [serialized, Wrap(abortSignal)]);
    });

    bool IServiceWorkerFetchOperations.CancelRequestBody(object request) => Adapter.RunInRealm(EngineRealm, () =>
        Adapter.ToBoolean(Adapter.Call(Adapter.Get(CacheSupport, Key("cancelFetchEventRequestBody")), Adapter.Undefined, [(TValue)request])));

    object IServiceWorkerFetchOperations.CreateResponse(FetchResponse response) => Adapter.RunInRealm(EngineRealm, () =>
        (object)Adapter.Call(Adapter.Get(CacheSupport, Key("createResponseObject")), Adapter.Undefined, [FromFetchResponse(response)]));

    void IServiceWorkerFetchOperations.ReadResponse(object value, bool streamBody, Action<FetchResponse?> callback)
    {
        var adapter = Adapter;
        if (!streamBody)
        {
            var onResponse = adapter.CreateFunction("", 1, (_, arguments) =>
            {
                var serialized = arguments.Length > 0 ? arguments[0] : adapter.Undefined;
                callback(adapter.IsObject(serialized) ? ToFetchResponse(serialized) : null);
                return adapter.Undefined;
            });

            Adapter.RunInRealm(EngineRealm, () => Adapter.Call(Adapter.Get(CacheSupport, Key("readFetchEventResponse")), Adapter.Undefined, [(TValue)value, onResponse]));
            return;
        }

        // The body is read on the thread of the service worker, and its chunks are given to the client as they are read. The
        // client that stops reading the body (e.g. an aborted fetch) cancels the stream of the body, and the client that reads
        // it more slowly than the service worker produces it pauses the reading. The service worker can be terminated before the
        // end of the body, as its event ends when the response is given: the body then fails.
        var global = GlobalScope;
        TValue? reading = null;
        FetchBodyChannel body = null!;

        // A script of the pull algorithm that exceeds a limit never settles its promise: the body fails. The observers are changed on
        // the thread of the service worker, and the body can end on the one of the client.
        var stopObserver = new StreamedBodyStopObserver(global.EventLoop, body: () => body, getReadingState: () => reading is null ? 0 : (int)Adapter.ToNumber(Adapter.RunInRealm(EngineRealm, () => Adapter.Call(Adapter.Get(reading, Key("getState")), Adapter.Undefined, []))));

        void CallReading(string name) => global.QueueGlobalTask(() =>
        {
            if (reading is null)
                return;

            stopObserver.OnRead();

            // The rest of the body is not read when the script is stopped (e.g. it exceeded a limit in a pull algorithm of the page)
            var called = false;
            try
            {
                Adapter.RunInRealm(EngineRealm, () => Adapter.Call(Adapter.Get(reading, Key(name)), Adapter.Undefined, []));
                called = true;
            }
            finally
            {
                if (!called)
                {
                    body.Fail(new IOException("The body of the response of the service worker cannot be read"));
                }
            }
        });

        var worker = (global as ServiceWorkerGlobalScope)?.ServiceWorkerRecord;
        Action onTerminated = () => body.Fail(new IOException("The service worker was terminated"));

        body = new FetchBodyChannel(cancel: () => CallReading("cancel"), resume: () => CallReading("resume"), ended: () =>
        {
            worker?.Registration.Registry.RemoveTerminationCallback(worker, onTerminated);
            global.QueueGlobalTask(() => global.EventLoop.RemoveScriptStopObserver(stopObserver));
        });
        global.EventLoop.AddScriptStopObserver(stopObserver);
        worker?.Registration.Registry.AddTerminationCallback(worker, onTerminated);
        var onStreamedResponse = adapter.CreateFunction("", 1, (_, arguments) =>
        {
            var serialized = arguments.Length > 0 ? arguments[0] : adapter.Undefined;
            var isStreamed = adapter.IsObject(serialized) && adapter.ToBoolean(Adapter.Get(serialized, Key("streamed")));
            if (!isStreamed)
            {
                body.Complete();
            }

            callback(adapter.IsObject(serialized) ? ToFetchResponse(serialized, isStreamed ? body : null) : null);
            return adapter.Undefined;
        });
        var onChunk = adapter.CreateFunction("", 1, (_, arguments) =>
        {
            stopObserver.OnRead();
            return adapter.FromBoolean(body.Write(GetBytes(arguments[0])));
        });
        var onEnd = adapter.CreateFunction("", 0, (_, _) =>
        {
            body.Complete();
            return adapter.Undefined;
        });
        var onError = adapter.CreateFunction("", 0, (_, _) =>
        {
            body.Fail(new IOException("The body of the response of the service worker is errored"));
            return adapter.Undefined;
        });

        // The client that received the response must see the end of its body: when the reading cannot start or is stopped (e.g. the
        // script exceeded a limit in a pull algorithm of the page), the body fails
        var started = false;
        try
        {
            Adapter.RunInRealm(EngineRealm, () =>
            {
                var result = Adapter.Call(Adapter.Get(CacheSupport, Key("readFetchEventResponseStreamed")), Adapter.Undefined, [(TValue)value, onStreamedResponse, onChunk, onEnd, onError]);
                reading = Adapter.IsObject(result) ? result : null;
                return Adapter.Undefined;
            });
            started = true;
        }
        finally
        {
            if (!started)
            {
                body.Fail(new IOException("The body of the response of the service worker cannot be read"));
            }
        }
    }

    /// <summary>
    /// Fails the streamed body of a response when the script that it waits for was stopped: nothing else produces its next chunk.
    /// The stopped script may also be another one: the body fails at once when the script was stopped in the task that asks for the next
    /// chunk (a microtask of the pull algorithm), else once nothing remains to run in the service worker while a promise of the
    /// stream is pending (its start or pull algorithm). A stream without pending promise is fed from elsewhere (e.g. the messages of a page).
    /// </summary>
    /// <param name="getReadingState">Returns 0 when the chunks are not read (the client is slower), 2 when the start or pull algorithm of the stream is running, else 1.</param>
    private sealed class StreamedBodyStopObserver(DomEventLoop eventLoop, Func<FetchBodyChannel> body, Func<int> getReadingState) : IScriptStopObserver
    {
        private long _lastReadTask = eventLoop.StartedTaskCount;
        private bool _hasStoppedScript;

        // (a script of the fetch event stopped before the reading, e.g. a microtask of the start algorithm)
        private bool _isStoppedInItsTask = eventLoop.LastStoppedScriptTask == eventLoop.StartedTaskCount;

        /// <summary>Called when the next chunk is asked, in the task that calls the pull algorithm.</summary>
        public void OnRead() => _lastReadTask = eventLoop.StartedTaskCount;

        public void OnScriptStopped()
        {
            _hasStoppedScript = true;
            if (_lastReadTask != eventLoop.StartedTaskCount)
                return;

            if (getReadingState() == 2)
            {
                Fail();
            }
            else
            {
                _isStoppedInItsTask = true;
            }
        }

        public void OnIdle()
        {
            if ((_hasStoppedScript || _isStoppedInItsTask) && getReadingState() is var state && (state == 2 || (state == 1 && _isStoppedInItsTask)))
            {
                Fail();
            }
        }

        private void Fail() => body().Fail(new IOException("The body of the response of the service worker cannot be read"));
    }

    /// <summary>
    /// Converts a response serialized by Fetch.js to a response of the fetch algorithm: the response keeps its type (the
    /// response given by a service worker is already filtered), and an opaque response gets its internal response.
    /// </summary>
    private FetchResponse ToFetchResponse(TValue serialized, FetchBodyChannel? streamedBody = null)
    {
        var type = Adapter.ToString(Adapter.Get(serialized, Key("type")));
        if (type == "error")
            return FetchResponse.NetworkError();

        if (type is "opaque" or "opaqueredirect")
        {
            var internalValue = Adapter.Get(serialized, Key("internal"));
            var internalResponse = Adapter.IsObject(internalValue) ? CreateResponse(internalValue) : FetchResponse.Create(0, "", [], body: null);
            internalResponse.RangeRequested = Adapter.IsObject(internalValue) && Adapter.ToBoolean(Adapter.Get(internalValue, Key("rangeRequested")));
            internalResponse.RequestIncludesCredentials = Adapter.ToBoolean(Adapter.Get(serialized, Key("requestIncludesCredentials")));
            return type == "opaque" ? internalResponse.ToOpaque() : internalResponse.ToOpaqueRedirect();
        }

        var response = CreateResponse(serialized);
        response.RequestIncludesCredentials = Adapter.ToBoolean(Adapter.Get(serialized, Key("requestIncludesCredentials")));
        switch (type)
        {
            case "basic":
                return response.ToBasic();
            case "cors":
                // The headers were already filtered: the CORS filter keeps them. The internal response has the headers of
                // the response of the network, which the filtered response hides.
                response.CorsExposedHeaderNames = [.. response.HeaderList.Select(header => header.Key)];
                if (Adapter.Get(serialized, Key("internalHeaders")) is var internalHeaders && Adapter.IsObject(internalHeaders))
                {
                    response.HeaderList = ToHeaderList(internalHeaders);
                }

                return response.ToCors();
            default:
                return response;
        }

        FetchResponse CreateResponse(TValue value)
        {
            var body = Adapter.Get(value, Key("body"));
            var status = (int)Adapter.ToNumber(Adapter.Get(value, Key("status")));
            var statusText = Adapter.ToString(Adapter.Get(value, Key("statusText")));
            var headers = ToHeaderList(Adapter.Get(value, Key("headers")));
            var result = streamedBody is not null
                ? FetchResponse.Create(status, statusText, headers, new DocumentResource(ReadOnlyMemory<byte>.Empty) { StatusCode = status, Headers = headers, RemainingContentBytes = streamedBody })
                : FetchResponse.Create(status, statusText, headers, Adapter.IsNull(body) || Adapter.IsUndefined(body) ? null : GetBytes(body));
            // A response constructed by script (type "default") has an empty URL list
            // (https://fetch.spec.whatwg.org/#dom-response): a URL list given for it would come from the service worker
            if (type == "default")
                return result;

            foreach (var url in ToList(Adapter.Get(value, Key("urlList"))))
            {
                if (UrlParser.Parse(Adapter.ToString(url), baseUrl: null) is { } parsedUrl)
                {
                    result.UrlList.Add(parsedUrl);
                }
            }

            return result;
        }
    }
}
