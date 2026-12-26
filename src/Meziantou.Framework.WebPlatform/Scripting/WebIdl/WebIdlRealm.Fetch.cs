using System.Globalization;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Scripting;

// The Request and Response interfaces and fetch() of the Fetch Standard (https://fetch.spec.whatwg.org/#fetch-api),
// implemented in JavaScript (Fetch.js) because their bodies are streams. The script is evaluated in a realm when one of
// them is first used. The fetch algorithm (Dom/Fetch/Fetching.cs) and the Headers interface are implemented in .NET.
public sealed partial class WebIdlRealm<TAdapter, TValue>
{
    /// <summary>The members of the global object defined by Fetch.js.</summary>
    internal static readonly string[] FetchGlobalNames = ["Request", "Response", "fetch"];

    private static string? s_fetchScript;

    // The blob URL entries of the Request objects (https://fetch.spec.whatwg.org/#concept-request-url, the blob URL entry of
    // the parsed URL), held by opaque objects: the entry keeps the blob and the partition of the URL when it is revoked after
    // the creation of the request. The table is shared by the realms: a Request created in a window can be fetched by
    // another one (e.g. a same-origin frame)
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TValue, BlobUrlEntry> RequestBlobUrlEntries = [];

    // The data of the requests of the fetch events that the scripts cannot set, held by opaque objects (the token of the
    // request, see Fetch.js). The table is shared by the realms, as the one of the blob URL entries.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TValue, FetchEventRequestContext> FetchEventRequests = [];
    private TValue? _fetch;

    private void DefineFetchGlobals()
    {
        foreach (var name in FetchGlobalNames)
        {
            // fetch() is an operation of the global object: it is enumerable (https://webidl.spec.whatwg.org/#es-operations).
            // It is a member of WindowOrWorkerGlobalScope: an own property of a window (Window is a [Global] interface), and
            // a property of the interface prototype object of WorkerGlobalScope for a worker.
            var isOperation = name == "fetch";
            var target = isOperation && Window is null ? GetPrototype("WorkerGlobalScope") : Global;
            Adapter.DefineLazyDataProperty(target, Key(name), () => Adapter.Get(GetFetch(), Key(name)), writable: true, enumerable: isOperation, configurable: true);
        }

        // https://fetch.spec.whatwg.org/#fetch-method: [Exposed=Window] interface FetchLaterResult, and the [SecureContext]
        // fetchLater() operation of Window
        if (Window is not null && Features.FetchLaterEnabled)
        {
            Adapter.DefineLazyDataProperty(Global, Key("FetchLaterResult"), () => Adapter.Get(GetFetch(), Key("FetchLaterResult")), writable: true, enumerable: false, configurable: true);
            if (IsSecureContext)
            {
                Adapter.DefineLazyDataProperty(Global, Key("fetchLater"), () => Adapter.Get(GetFetch(), Key("fetchLater")), writable: true, enumerable: true, configurable: true);
            }
        }
    }

    /// <summary>Returns the object returned by Fetch.js in this realm: the interface objects and fetch().</summary>
    private TValue GetFetch()
    {
        if (_fetch is { } fetch)
            return fetch;

        return Adapter.RunInRealm(EngineRealm, () =>
        {
            if (_fetch is { } existing)
                return existing;

            var script = s_fetchScript ??= LoadEmbeddedScript("Meziantou.Framework.WebPlatform.Scripting.WebIdl.Fetch.js");
            var adapter = Adapter;
            var streams = GetStreams();
            var interfaces = CreateInternalObject();
            foreach (var name in (ReadOnlySpan<string>)["Headers", "Blob", "FormData", "URLSearchParams", "TextDecoder", "TextEncoder", "DOMException"])
            {
                SetMember(interfaces, name, GetInterfaceObject(name));
            }

            var hooks = CreateInternalObject();
            SetMember(hooks, "interfaces", interfaces);
            SetMember(hooks, "streams", Adapter.Get(streams, Key("fetchSupport")));
            SetMember(hooks, "intrinsics", BuiltInIntrinsics);
            SetMember(hooks, "internals", Agent.FetchInternals ??= CreateInternalSlotMap());
            SetMember(hooks, "members", GetBuiltInScriptMembers("Headers.append", "AbortSignal.aborted", "AbortSignal.reason", "Blob.type", "URLSearchParams.toString", "TextDecoder.decode"));
            SetMember(hooks, "SharedArrayBuffer", SharedArrayBufferConstructor ?? Adapter.Undefined);
            SetMember(hooks, "localNetworkAccess", Adapter.FromBoolean(Features.LocalNetworkAccessEnabled));

            // The .NET exceptions (e.g. the TypeError of FetchBodyParsing) are thrown as JavaScript exceptions
            void Define(string name, int length, JsHostFunction<TValue> function) => SetMember(hooks, name, adapter.CreateFunction(name, length, (thisValue, arguments) =>
            {
                try
                {
                    return function(thisValue, arguments);
                }
                catch (Exception ex) when (!adapter.TryGetThrownValue(ex, out TValue? _))
                {
                    throw ToJsException(ex);
                }
            }));

            // Whether the this value of fetch() is a window, with the security check of the members of a Window (a cross-origin
            // window throws a "SecurityError" DOMException)
            Define("isWindow", 1, (_, args) =>
            {
                if (!Adapter.IsObject(args[0]) || Unwrap(args[0]) is not Window window)
                    return adapter.FromBoolean(false);

                CheckCrossOriginAccess(window);
                return adapter.FromBoolean(true);
            });
            Define("isAbortSignal", 1, (_, args) => adapter.FromBoolean(Adapter.IsObject(args[0]) && Unwrap(args[0]) is AbortSignal));
            Define("isHeaders", 1, (_, args) => adapter.FromBoolean(Adapter.IsObject(args[0]) && Unwrap(args[0]) is Headers));
            Define("isBlob", 1, (_, args) => adapter.FromBoolean(Adapter.IsObject(args[0]) && Unwrap(args[0]) is Blob));
            Define("isFormData", 1, (_, args) => adapter.FromBoolean(Adapter.IsObject(args[0]) && Unwrap(args[0]) is FormData));
            Define("isURLSearchParams", 1, (_, args) => adapter.FromBoolean(Adapter.IsObject(args[0]) && Unwrap(args[0]) is UrlSearchParams));
            Define("blobBytes", 1, (_, args) => FromBuffer(JsBufferKind.Uint8Array, ((Blob)Unwrap(args[0])!).Data));
            // The type of the blob of Body.blob() is the serialized MIME type of the body (https://fetch.spec.whatwg.org/#concept-body-package-data),
            // not normalized as the type of the Blob constructor (lowercased, empty when not printable ASCII)
            Define("createBlob", 2, (_, args) => Wrap(Blob.Create(GetBytes(args[0]), Adapter.ToString(args[1]))));
            Define("serializeFormData", 1, (_, args) =>
            {
                var (bytes, contentType) = XmlHttpRequest.ExtractBody(Unwrap(args[0])!);
                return CreateArray([FromBuffer(JsBufferKind.Uint8Array, bytes), Adapter.FromString(contentType!)]);
            });
            Define("parseFormData", 2, (_, args) => Wrap(FetchBodyParsing.ParseFormData(GetBytes(args[0]), Adapter.IsString(args[1]) ? Adapter.ToString(args[1]) : null)));
            // The bytes, or the list of the consecutive parts of the bytes (see readBytes)
            Define("utf8Decode", 1, (_, args) =>
            {
                if (TryToBufferSource(args[0], 1u << (int)JsBufferKind.Uint8Array, allowShared: false) is { } source)
                    return Adapter.FromString(FetchBodyParsing.DecodeUtf8(source.Bytes.Span));

                var parts = new ReadOnlyMemory<byte>[(int)Adapter.ToNumber(Adapter.Get(args[0], Key("length")))];
                for (var i = 0; i < parts.Length; i++)
                {
                    parts[i] = ToBufferSource(Adapter.Get(args[0], Key(i.ToString(CultureInfo.InvariantCulture))), 1u << (int)JsBufferKind.Uint8Array, allowShared: false, "Uint8Array").Bytes;
                }

                return Adapter.FromString(FetchBodyParsing.DecodeUtf8Parts(parts));
            });
            Define("utf8Encode", 1, (_, args) => EncodeUtf8(args[0]));

            // The headers of the requests and the responses
            Define("createHeaders", 2, (_, args) => Wrap(new Headers(ToHeaderList(args[0]), ParseGuard(Adapter.ToString(args[1])))));
            Define("headerList", 1, (_, args) => FromHeaderList(((Headers)Unwrap(args[0])!).List));
            Define("clearHeaders", 1, (_, args) =>
            {
                ((Headers)Unwrap(args[0])!).Clear();
                return adapter.Undefined;
            });
            Define("setGuard", 2, (_, args) =>
            {
                ((Headers)Unwrap(args[0])!).Guard = ParseGuard(Adapter.ToString(args[1]));
                return adapter.Undefined;
            });
            Define("getGuard", 1, (_, args) => Adapter.FromString(FormatGuard(((Headers)Unwrap(args[0])!).Guard)));
            Define("hasHeader", 2, (_, args) => Adapter.FromBoolean(FetchHeaders.Contains(((Headers)Unwrap(args[0])!).List, Adapter.ToString(args[1]))));
            Define("extractMimeType", 1, (_, args) => HeaderList.ExtractMimeType(((Headers)Unwrap(args[0])!).List) is { } mimeType ? Adapter.FromString(mimeType.ToString()) : Adapter.Null);

            // The environment settings object of the realm (https://html.spec.whatwg.org/multipage/webappapis.html#environment-settings-object)
            Define("parseUrl", 1, (_, args) =>
            {
                if (UrlParser.Parse(Adapter.ToString(args[0]), GlobalScope.ApiBaseUrl)?.FromScript() is not { } url)
                    return adapter.Null;

                var result = CreateInternalObject();
                SetMember(result, "href", Adapter.FromString(url.Serialize()));
                SetMember(result, "origin", Adapter.FromString(url.SerializeOrigin()));
                SetMember(result, "includesCredentials", Adapter.FromBoolean(url.IncludesCredentials));
                SetMember(result, "danglingMarkup", Adapter.FromBoolean(url.PotentiallyDanglingMarkup));
                return result;
            });
            // https://url.spec.whatwg.org/#concept-url-blob-entry: the blob URL entry of a blob: URL, resolved when the URL is
            // parsed (an opaque object that holds the entry: its blob, its environment and its partition)
            Define("resolveBlobUrl", 1, (_, args) =>
            {
                if (UrlParser.Parse(Adapter.ToString(args[0]), baseUrl: null) is not { Scheme: "blob" } blobUrl || BlobUrlStore.Get(GlobalScope.EnvironmentDocument).Resolve(blobUrl) is not { } entry)
                    return adapter.Null;

                var handle = CreateInternalObject();
                RequestBlobUrlEntries.AddOrUpdate(handle, entry);
                return handle;
            });
            Define("origin", 0, (_, _) => Adapter.FromString(GlobalScope.Origin));
            Define("queueTask", 1, (_, args) =>
            {
                var callback = args[0];
                GlobalScope.QueueGlobalTask(() =>
                {
                    // https://w3c.github.io/long-animation-frames/#record-timing-info-for-promise-resolver: the tasks of Fetch.js
                    // settle the promises of the bodies (text(), json()...)
                    GlobalScope.EventLoop.RecordPromiseResolverScript(GlobalScope, rejected: false);
                    adapter.Call(callback, adapter.Undefined, []);
                });
                return adapter.Undefined;
            });

            Define("createDependentSignal", 1, (_, args) => CreateDependentSignal(args));

            // https://dom.spec.whatwg.org/#abortsignal-add: returns a function that removes the algorithm
            Define("addAbortAlgorithm", 2, (_, args) =>
            {
                var signal = (AbortSignal)Unwrap(args[0])!;
                var callback = args[1];
                var algorithm = signal.AddAbortAlgorithm(() => adapter.Call(callback, adapter.Undefined, []));
                return adapter.CreateFunction("removeAbortAlgorithm", 0, (_, _) =>
                {
                    algorithm?.Remove();
                    return adapter.Undefined;
                });
            });

            Define("fetch", 2, (_, args) => Fetch(args[0], args[1]));
            Define("fetchLater", 3, (_, args) => FetchLater(args[0], args[1], (AbortSignal)Unwrap(args[2])!));

            var result = Adapter.Call(EvaluateBuiltIn(script), Adapter.Undefined, [hooks]);
            _fetch = result;
            return result;
        });
    }

    /// <summary>
    /// Creates a dependent abort signal (https://dom.spec.whatwg.org/#create-a-dependent-abort-signal) from the arguments that
    /// are signals. The scripts of the implementation call it rather than <c>AbortSignal.any()</c>, whose argument is an
    /// iterable: the page can change the iterator of the arrays.
    /// </summary>
    private TValue CreateDependentSignal(ReadOnlySpan<TValue> arguments)
    {
        var signals = new List<AbortSignal>(arguments.Length);
        foreach (var argument in arguments)
        {
            if (!Adapter.IsNull(argument))
            {
                signals.Add((AbortSignal)Unwrap(argument)!);
            }
        }

        return Run(() => Wrap(AbortSignal.Any(signals)));
    }

    /// <summary>
    /// Fetches the request serialized by Fetch.js (https://fetch.spec.whatwg.org/#fetch-method, step 12): the callback is
    /// called from a task with the response. Returns the function that aborts the fetch.
    /// </summary>
    private TValue Fetch(TValue serialized, TValue callback)
    {
        var document = GlobalScope.EnvironmentDocument;
        var request = CreateFetchRequest(serialized, document);

#pragma warning disable CA2000 // The controller is disposed when the fetch completes
        var controller = new CancellationTokenSource();
#pragma warning restore CA2000
        return StartFetch(request, document, controller, callback);
    }

    /// <summary>
    /// https://fetch.spec.whatwg.org/#dom-window-fetchlater, from the check of the document: queues the deferred fetch of the
    /// request serialized by Fetch.js, which <paramref name="signal"/> aborts, and returns an object with the <c>isActivated()</c> function.
    /// </summary>
    private TValue FetchLater(TValue serialized, TValue activateAfterValue, AbortSignal signal)
    {
        var adapter = Adapter;
        if (Window is not { } window || !window.Document.IsFullyActive)
            throw new TypeErrorException("The document is not fully active");

        var document = window.Document;
        var request = CreateFetchRequest(serialized, document);
        var url = request.Url;
        if (url.Scheme is not ("http" or "https"))
            throw new TypeErrorException("The scheme of the URL of a deferred request must be http or https");

        if (!ReferrerPolicies.IsPotentiallyTrustworthy(url))
            throw new TypeErrorException("The URL of a deferred request must be potentially trustworthy");

        var quota = DeferredFetch.GetAvailableQuota(document, OriginRecord.FromUrl(url));
        var requested = DeferredFetch.ComputeTotalRequestLength(request, document);
        if (quota < requested)
            throw new QuotaExceededError("The deferred request exceeds the quota of the deferred fetches of the document", quota, requested);

        var activated = false;
        double? activateAfter = adapter.IsNull(activateAfterValue) || adapter.IsUndefined(activateAfterValue) ? null : adapter.ToNumber(activateAfterValue);
        var record = DeferredFetch.Queue(request, document, activateAfter, () => activated = true);

        // "Set deferredRecord's invoke state to "aborted"". The signal does not affect a request that was sent.
        record.AbortAlgorithm = signal.AddAbortAlgorithm(() =>
        {
            record.InvokeState = DeferredFetchInvokeState.Aborted;
            document.FetchGroup.DeferredFetchRecords.Remove(record);
        });
        var result = CreateInternalObject();
        SetMember(result, "isActivated", adapter.CreateFunction("isActivated", 0, (_, _) => adapter.FromBoolean(activated)));
        return result;
    }

    /// <summary>Creates the request of the fetch algorithm from a request serialized by Fetch.js.</summary>
    private FetchRequest CreateFetchRequest(TValue serialized, Document document)
    {
        var urlList = new List<UrlRecord>();
        foreach (var item in ToList(Adapter.Get(serialized, Key("urlList"))))
        {
            urlList.Add(UrlParser.Parse(Adapter.ToString(item), baseUrl: null)!);
        }

        // The flag of the URL record that the serialization of the URL does not keep (https://github.com/whatwg/fetch/pull/519)
        if (Adapter.ToBoolean(Adapter.Get(serialized, Key("danglingMarkup"))))
        {
            urlList[0].PotentiallyDanglingMarkup = true;
        }

        // The data of the request of a fetch event, kept by the host (see IServiceWorkerFetchOperations.CreateRequest): the
        // origin, the mode "navigate" and the destination of a request are only accepted from it. A page cannot create such
        // a request (the Request constructor rejects the mode "navigate", and its origin is the client), and the values of a
        // request of a page would make a request to another origin same-origin (its response readable, with credentials). The
        // token is only valid for the URL of the request of the fetch event: the URL list of a Request object is in the realm of
        // the scripts.
        var fetchEvent = Adapter.Get(serialized, Key("fetchEvent")) is var token && Adapter.IsObject(token) && FetchEventRequests.TryGetValue(token, out var context)
            && urlList.Count == 1 && urlList[0].Serialize() == context.Url ? context : null;

        var body = Adapter.Get(serialized, Key("body"));
        var request = new FetchRequest(urlList[0])
        {
            Method = Adapter.ToString(Adapter.Get(serialized, Key("method"))),
            UrlList = urlList,
            HeaderList = ToHeaderList(Adapter.Get(serialized, Key("headers"))),
            UnsafeRequest = true,
            Body = Adapter.IsNull(body) ? null : GetBytes(body),
            BodyHasSource = Adapter.ToBoolean(Adapter.Get(serialized, Key("bodyHasSource"))),
            Client = document,
            // The origin of a request created from the request of a fetch event (e.g. a navigation) is kept ("client" when it was
            // created with a RequestInit), else it is the origin of the client
            Origin = fetchEvent is not null && Adapter.Get(serialized, Key("origin")) is var origin && Adapter.IsString(origin) && Adapter.ToString(origin) != "client" ? fetchEvent.Origin : document.SerializeOrigin(),
            Referrer = Adapter.ToString(Adapter.Get(serialized, Key("referrer"))),
            ReferrerPolicy = Adapter.ToString(Adapter.Get(serialized, Key("referrerPolicy"))),
            Mode = Adapter.ToString(Adapter.Get(serialized, Key("mode"))) switch
            {
                "same-origin" => RequestMode.SameOrigin,
                "no-cors" => RequestMode.NoCors,

                // A request that is not the request of a navigation is "same-origin", as the Request constructor does with a
                // RequestInit (https://fetch.spec.whatwg.org/#dom-request, step 13)
                "navigate" => fetchEvent is { IsNavigation: true } ? RequestMode.Navigate : RequestMode.SameOrigin,
                _ => RequestMode.Cors,
            },
            UseCorsPreflight = Adapter.ToBoolean(Adapter.Get(serialized, Key("useCorsPreflight"))),
            CredentialsMode = Adapter.ToString(Adapter.Get(serialized, Key("credentials"))) switch
            {
                "omit" => FetchCredentialsMode.Omit,
                "include" => FetchCredentialsMode.Include,
                _ => FetchCredentialsMode.SameOrigin,
            },
            CacheMode = Adapter.ToString(Adapter.Get(serialized, Key("cache"))),
            Keepalive = Adapter.ToBoolean(Adapter.Get(serialized, Key("keepalive"))),
            TargetAddressSpace = Adapter.ToString(Adapter.Get(serialized, Key("targetAddressSpace"))) switch
            {
                "local" => IPAddressSpace.Local,
                "loopback" => IPAddressSpace.Loopback,
                _ => null,
            },
            Destination = fetchEvent is null ? RequestDestination.Empty : ParseDestination(Adapter.Get(serialized, Key("destination"))),

            // https://fetch.spec.whatwg.org/#fetch-method: the requests of a service worker are not handled by service workers
            ServiceWorkersMode = GlobalScope is ServiceWorkerGlobalScope ? ServiceWorkersMode.None : ServiceWorkersMode.All,
            Integrity = Adapter.ToString(Adapter.Get(serialized, Key("integrity"))),
            BlobUrlEntry = Adapter.Get(serialized, Key("blob")) is var blobHandle && RequestBlobUrlEntries.TryGetValue(blobHandle, out var blobUrlEntry) ? blobUrlEntry : null,
            RedirectMode = Adapter.ToString(Adapter.Get(serialized, Key("redirect"))) switch
            {
                "error" => FetchRedirectMode.Error,
                "manual" => FetchRedirectMode.Manual,
                _ => FetchRedirectMode.Follow,
            },
        };

        // The body of the response is a ReadableStream that is read as the body arrives, except when the complete body is
        // checked: the integrity metadata, and the hashes of the scripts reported to the content security policies (the
        // request of a fetch event fetched again by its service worker keeps its destination)
        request.StreamsBody = request.Integrity.Length == 0 && request.Destination is not (RequestDestination.Script or RequestDestination.PaintWorklet or RequestDestination.Worker or RequestDestination.SharedWorker or RequestDestination.ServiceWorker);

        // The request of a fetch event fetched again by its service worker: the redirects of a navigation, and its cookies
        if (fetchEvent is not null)
        {
            request.NavigationRedirectUrls.AddRange(fetchEvent.RedirectUrls);
            if (request.Mode == RequestMode.Navigate)
            {
                request.CookieContext = fetchEvent.CookieContext;
                request.NavigationDestination = fetchEvent.Destination;
            }
        }

        return request;
    }

    private TValue StartFetch(FetchRequest request, Document document, CancellationTokenSource controller, TValue callback)
    {
        var adapter = Adapter;

        // The fetch is aborted with the document (https://fetch.spec.whatwg.org/#concept-fetch-group), unless it is a keepalive
        // request: the response is an aborted network error, and the response of the loader is ignored. A body that is read
        // as it arrives is aborted too: its stream is errored with an "AbortError" DOMException.
        var done = false;
        var abortedByFetchGroup = false;
        FetchResponse? receivedResponse = null;
        var isDocumentDestroyed = false;
        var finished = false;
        FetchBodyReader? bodyReader = null;
        Action? bodyEnded = null;
        IDisposable? fetchGroupRecord = null;

        // The fetch is done (https://fetch.spec.whatwg.org/#done-flag): its response is received and its body is read (or
        // canceled). The controller is not disposed while a chunk may still be read with its token.
        void Finish(bool disposeController)
        {
            if (finished)
                return;

            finished = true;
            fetchGroupRecord?.Dispose();
            if (disposeController)
            {
                controller.Dispose();

                // The end of a body read as it arrives
                bodyEnded?.Invoke();
            }
        }

        void Complete(FetchResponse response)
        {
            // The tasks queued before the abort are discarded
            if (done || (abortedByFetchGroup && !response.Aborted))
                return;

            done = true;

            // The body of an opaque response is hidden from the scripts: the body of its internal response is read in the
            // background (e.g. to give the response to a client of a service worker), and the abort of the fetch stops it
            var isOpaque = response.Type is FetchResponseType.Opaque or FetchResponseType.OpaqueRedirect;
            bodyReader = finished || response.IsNetworkError ? null : FetchBodyReader.Create(isOpaque ? response.Internal : response, controller.Token);
            if (bodyReader is null)
            {
                Finish(disposeController: true);
            }

            var reader = bodyReader is null ? null : CreateBodyReader(bodyReader, document, () => controller.IsCancellationRequested, Finish, controller.Cancel);

            // https://w3c.github.io/long-animation-frames/#record-timing-info-for-promise-resolver: the promise of fetch() is settled.
            // Its invoker is "Promise" (the promise has no creation-time attribution): the reactions of the promises of the body
            // read from the response (text(), json()...) may run in the same microtask checkpoint
            GlobalScope.EventLoop.RecordPromiseResolverScript(GlobalScope, rejected: response.IsNetworkError);
            adapter.Call(callback, adapter.Undefined, [isOpaque ? FromFetchResponse(response, internalBodyReader: reader) : FromFetchResponse(response, reader)]);
        }

        fetchGroupRecord = document.FetchGroup.Add(() =>
        {
            abortedByFetchGroup = true;
            controller.Cancel();
            bodyReader?.Cancel();
            document.QueueGlobalTask(() => Complete(FetchResponse.NetworkError(aborted: true)));
        }, request, onDocumentDestroyed: () =>
        {
            // Nothing reads the response of a keepalive request once its document is destroyed
            Volatile.Write(ref isDocumentDestroyed, true);
            Interlocked.MemoryBarrier();
            if (done)
            {
                controller.Cancel();
                bodyReader?.Cancel();
                Finish(disposeController: false);
            }
            else
            {
                ResponseBodies.Discard(Volatile.Read(ref receivedResponse)?.Internal.Resource);
            }
        });

        var timing = ResourceTiming.Start(GlobalScope, request, "fetch");
        var task = Fetching.FetchAsync(request, controller.Token);
        _ = task.ContinueWith(
            completed =>
            {
                var response = Fetching.GetResult(completed);
                Volatile.Write(ref receivedResponse, response);
                Interlocked.MemoryBarrier();
                if (Volatile.Read(ref isDocumentDestroyed))
                {
                    ResponseBodies.Discard(response.Internal.Resource);
                }

                document.QueueGlobalTask(() =>
                {
                    var report = !done && !abortedByFetchGroup;
                    Complete(response);

                    // The timing of a body read as it arrives is reported at the end of the body (https://fetch.spec.whatwg.org/#fetch-finale)
                    if (report && bodyReader is null)
                    {
                        timing?.Report(response);
                    }
                    else if (report && timing is not null)
                    {
                        var reader = bodyReader;
                        bodyEnded = () => timing.ReportEndOfBody(response, reader!.Length);
                    }
                });
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        // https://fetch.spec.whatwg.org/#fetch-controller-abort: the fetch, or the reading of its body, is aborted
        return adapter.CreateFunction("abort", 1, (_, args) =>
        {
            if (!finished)
            {
                if (args.Length > 0 && !adapter.IsUndefined(args[0]))
                {
                    request.SerializedAbortReason = SerializeAbortReason(ToAny(args[0]));
                }

                controller.Cancel();
                bodyReader?.Cancel();
                if (done)
                {
                    Finish(disposeController: false);
                }
            }

            return adapter.Undefined;
        });
    }

    /// <summary>
    /// The serialized abort reason of a fetch controller (https://fetch.spec.whatwg.org/#fetch-controller-abort): an
    /// "AbortError" <see cref="DomException"/> when the reason cannot be serialized.
    /// </summary>
    private PortMessage SerializeAbortReason(object? reason)
    {
        try
        {
            return PortMessage.Serialize(GlobalScope, reason, []);
        }
        catch (DomException)
        {
            return PortMessage.Serialize(GlobalScope, new DomException("The operation was aborted.", "AbortError"), []);
        }
    }

    /// <summary>
    /// The object from which Fetch.js pulls the chunks of a body that arrives over time (see <see cref="FetchBodyReader"/>):
    /// <c>read(callback)</c> calls the callback from a task with the next chunk (a <c>Uint8Array</c>), with null at the end of
    /// the body, or with <c>(undefined, error, aborted)</c> when the body fails; <c>cancel()</c> stops reading the body.
    /// </summary>
    private TValue CreateBodyReader(FetchBodyReader reader, Document document, Func<bool> isAborted, Action<bool> finish, Action terminate)
    {
        var adapter = Adapter;
        var result = CreateInternalObject();
        SetMember(result, "read", adapter.CreateFunction("read", 1, (thisValue, args) =>
        {
            var callback = args[0];
            Task<ReadOnlyMemory<byte>?> read;
            try
            {
                read = reader.ReadAsync();
            }
#pragma warning disable CA1031 // A failure of the body errors the stream
            catch (Exception ex)
#pragma warning restore CA1031
            {
                read = Task.FromException<ReadOnlyMemory<byte>?>(ex);
            }

            // The chunk is given from a task, even when it is already received (the body is read in parallel)
            var eventLoop = document.EnvironmentEventLoop;
            eventLoop?.BeginOperation();
            _ = read.ContinueWith(
                completed =>
                {
                    document.QueueGlobalTask(() =>
                    {
                        // https://w3c.github.io/long-animation-frames/#record-timing-info-for-promise-resolver: the promises of the
                        // body (the reads of its stream, text(), json()...) are settled by Fetch.js when the chunk is given
                        GlobalScope.EventLoop.RecordPromiseResolverScript(GlobalScope, rejected: !completed.IsCompletedSuccessfully);
                        if (completed.IsCompletedSuccessfully && completed.Result is { } chunk)
                        {
                            adapter.Call(callback, adapter.Undefined, [FromBuffer(JsBufferKind.Uint8Array, chunk)]);
                            return;
                        }

                        var aborted = isAborted();
                        finish(completed.IsCompletedSuccessfully);
                        adapter.Call(callback, adapter.Undefined, completed.IsCompletedSuccessfully ? [adapter.Null] : [adapter.Undefined, adapter.FromBoolean(true), adapter.FromBoolean(aborted)]);
                    });
                    eventLoop?.EndOperation();
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return adapter.Undefined;
        }));
        // https://fetch.spec.whatwg.org/#concept-fetch: the cancel algorithm of the stream of the body terminates the fetch
        SetMember(result, "cancel", adapter.CreateFunction("cancel", 0, (_, _) =>
        {
            terminate();
            reader.Cancel();
            finish(false);
            return adapter.Undefined;
        }));
        return result;
    }

    /// <summary>
    /// Converts a response of the fetch algorithm to the object read by Fetch.js. The chunks of a body that arrives over time
    /// are pulled from <paramref name="bodyReader"/> (see <see cref="CreateBodyReader"/>), and the ones of the body of the
    /// internal response of an opaque response from <paramref name="internalBodyReader"/>.
    /// </summary>
    private TValue FromFetchResponse(FetchResponse response, TValue? bodyReader = null, TValue? internalBodyReader = null)
    {
        var result = CreateInternalObject();
        SetMember(result, "type", Adapter.FromString(response.Type switch
        {
            FetchResponseType.Basic => "basic",
            FetchResponseType.Cors => "cors",
            FetchResponseType.Error => "error",
            FetchResponseType.Opaque => "opaque",
            FetchResponseType.OpaqueRedirect => "opaqueredirect",
            _ => "default",
        }));
        SetMember(result, "aborted", Adapter.FromBoolean(response.Aborted));
        SetMember(result, "status", Adapter.FromNumber(response.Status));
        SetMember(result, "statusText", Adapter.FromString(response.StatusMessage));
        SetMember(result, "headers", FromHeaderList(response.HeaderList));
        if (bodyReader is not null)
        {
            SetMember(result, "body", Adapter.Null);
            SetMember(result, "bodyReader", bodyReader);
        }
        else
        {
            SetMember(result, "body", response.Body is { } body ? FromBuffer(JsBufferKind.Uint8Array, body) : Adapter.Null);
            SetMember(result, "bodyReader", Adapter.Null);
        }

        SetMember(result, "urlList", CreateArray(response.UrlList.Select(url => Adapter.FromString(url.Serialize())).ToArray()));

        // The data of the internal response of an opaque response used by the cross-origin resource policy check of the Cache API
        SetMember(result, "requestIncludesCredentials", Adapter.FromBoolean(response.Internal.RequestIncludesCredentials));
        SetMember(result, "crossOriginResourcePolicy", HeaderList.Get(response.Internal.HeaderList, "Cross-Origin-Resource-Policy") is { } policy ? Adapter.FromString(policy) : Adapter.Null);

        // The internal response of an opaque response, given back to a client when a service worker answers its request with it
        SetMember(result, "internal", response.Type is FetchResponseType.Opaque or FetchResponseType.OpaqueRedirect ? FromInternalResponse(response.Internal, streamed: internalBodyReader is not null) : Adapter.Null);
        SetMember(result, "internalBodyReader", internalBodyReader ?? Adapter.Null);

        // The headers of the internal response of a CORS response that the filtered response hides (e.g. Content-Range,
        // which a media element needs when a service worker answers its range request with the response)
        SetMember(result, "internalHeaders", response.Type == FetchResponseType.Cors && response.Internal.HeaderList.Count != response.HeaderList.Count ? FromHeaderList(response.Internal.HeaderList) : Adapter.Null);
        return result;
    }

    /// <summary>The internal response of an opaque response; the body of a body read as it arrives is set by Fetch.js at its end.</summary>
    private TValue FromInternalResponse(FetchResponse response, bool streamed = false)
    {
        var result = CreateInternalObject();
        SetMember(result, "status", Adapter.FromNumber(response.Status));
        SetMember(result, "statusText", Adapter.FromString(response.StatusMessage));
        SetMember(result, "headers", FromHeaderList(response.HeaderList));
        SetMember(result, "body", !streamed && response.Body is { } body ? FromBuffer(JsBufferKind.Uint8Array, body) : Adapter.Null);
        SetMember(result, "urlList", CreateArray(response.UrlList.Select(url => Adapter.FromString(url.Serialize())).ToArray()));
        SetMember(result, "rangeRequested", Adapter.FromBoolean(response.RangeRequested));
        return result;
    }

    /// <summary>The destination of a request serialized by Fetch.js (https://fetch.spec.whatwg.org/#concept-request-destination).</summary>
    private RequestDestination ParseDestination(TValue value) => Adapter.IsString(value) ? Adapter.ToString(value) switch
    {
        "document" => RequestDestination.Document,
        "iframe" => RequestDestination.Iframe,
        "frame" => RequestDestination.Frame,
        "embed" => RequestDestination.Embed,
        "object" => RequestDestination.Object,
        "script" => RequestDestination.Script,
        "style" => RequestDestination.Style,
        "image" => RequestDestination.Image,
        "font" => RequestDestination.Font,
        "json" => RequestDestination.Json,
        "text" => RequestDestination.Text,
        "worker" => RequestDestination.Worker,
        "sharedworker" => RequestDestination.SharedWorker,
        "serviceworker" => RequestDestination.ServiceWorker,
        "audio" => RequestDestination.Audio,
        "video" => RequestDestination.Video,
        "track" => RequestDestination.Track,
        "paintworklet" => RequestDestination.PaintWorklet,
        "audioworklet" => RequestDestination.AudioWorklet,
        "xslt" => RequestDestination.Xslt,
        _ => RequestDestination.Empty,
    } : RequestDestination.Empty;

    private static HeadersGuard ParseGuard(string guard) => guard switch
    {
        "request" => HeadersGuard.Request,
        "request-no-cors" => HeadersGuard.RequestNoCors,
        "response" => HeadersGuard.Response,
        "immutable" => HeadersGuard.Immutable,
        _ => HeadersGuard.None,
    };

    private static string FormatGuard(HeadersGuard guard) => guard switch
    {
        HeadersGuard.Request => "request",
        HeadersGuard.RequestNoCors => "request-no-cors",
        HeadersGuard.Response => "response",
        HeadersGuard.Immutable => "immutable",
        _ => "none",
    };

    /// <summary>Converts an array of [name, value] arrays to a header list.</summary>
    private List<KeyValuePair<string, string>> ToHeaderList(TValue array)
    {
        var list = new List<KeyValuePair<string, string>>();
        foreach (var pair in ToList(array))
        {
            list.Add(new(Adapter.ToString(Adapter.Get(pair, Key("0"))), Adapter.ToString(Adapter.Get(pair, Key("1")))));
        }

        return list;
    }

    private TValue FromHeaderList(IReadOnlyList<KeyValuePair<string, string>> list)
    {
        var pairs = new TValue[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            pairs[i] = CreateArray([Adapter.FromString(list[i].Key), Adapter.FromString(list[i].Value)]);
        }

        return CreateArray(pairs);
    }

    /// <summary>The elements of an array created by Fetch.js.</summary>
    private List<TValue> ToList(TValue array)
    {
        var length = (int)Adapter.ToNumber(Adapter.Get(array, Key("length")));
        var items = new List<TValue>(length);
        for (var i = 0; i < length; i++)
        {
            items.Add(Adapter.Get(array, Key(i.ToString(CultureInfo.InvariantCulture))));
        }

        return items;
    }

    /// <summary>The bytes of a Uint8Array created by Fetch.js.</summary>
    private byte[] GetBytes(TValue value) => TryToBufferSource(value, 1u << (int)JsBufferKind.Uint8Array, allowShared: false)?.Bytes.ToArray() ?? [];

    /// <summary>Reads a script of the bindings, an embedded resource that the build compresses.</summary>
    private static string LoadEmbeddedScript(string name)
    {
        using var stream = CompressedResource.Open(typeof(WebIdlRealm<TAdapter, TValue>).Assembly, name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
