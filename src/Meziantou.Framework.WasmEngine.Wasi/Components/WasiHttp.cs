using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Meziantou.Framework.WasmEngine.Components;
using Meziantou.Framework.WasmEngine.Wasi.Internal;
using static Meziantou.Framework.WasmEngine.Wasi.Components.WasiComponentValues;

namespace Meziantou.Framework.WasmEngine.Wasi.Components;

/// <summary>
/// The interfaces <c>wasi:http/types</c> and <c>wasi:http/client</c> of WASI 0.3, over a <see cref="WasiHttpClient"/>,
/// and the calls of the export <c>wasi:http/handler</c> of a component (<see cref="HandleAsync"/>).
/// </summary>
internal sealed class WasiHttp
{
    private const int BufferSize = 64 * 1024;

    /// <summary>The largest length of the method, the scheme, the authority and the path of a request.</summary>
    private const int MaxRequestPartLength = 64 * 1024;

    private static readonly HashSet<string> ContentHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "allow", "content-disposition", "content-encoding", "content-language", "content-length", "content-location", "content-md5", "content-range", "content-type", "expires", "last-modified",
    };

    private readonly WasiHttpClient? _client;
    private readonly long _maxResponseBodySize;
    private readonly WasiComponentLimits _limits;
    private readonly ComponentResourceType _fields = new("fields", resource => ((WasiHttpFields)resource.Representation!).Release());
    private readonly ComponentResourceType _request = new("request", resource =>
    {
        var request = (Request)resource.Representation!;
        request.Headers.Release();
        DisposeUnconsumed(request.Body);
    });

    private readonly ComponentResourceType _response = new("response", resource =>
    {
        var response = (Response)resource.Representation!;
        response.Headers.Release();
        DisposeUnconsumed(response.Body);
    });

    private readonly ComponentResourceType _requestOptions = new("request-options");

    public WasiHttp(WasiHttpClient? client, long maxResponseBodySize, WasiComponentLimits limits)
    {
        _client = client;
        _maxResponseBodySize = maxResponseBodySize;
        _limits = limits;
    }

    /// <summary>
    /// Releases a body that the component dropped without consuming it: the content of the host (such as the connection of
    /// a response), or the stream and the future of a component, whose writer sees that the reader dropped them.
    /// </summary>
    private static void DisposeUnconsumed(Body body)
    {
        if (!body.IsConsumed)
        {
            body.IsConsumed = true;
            body.DisposeHostContent();
            body.Contents?.AsStreamReader().Dispose();
            body.Trailers?.AsFutureReader().Dispose();
        }
    }

    /// <summary>Converts a duration in nanoseconds to a timeout of a <see cref="CancellationTokenSource"/> (at most about 24 days).</summary>
    private static TimeSpan ToTimeout(ulong nanoseconds) => TimeSpan.FromTicks((long)Math.Min(nanoseconds / 100, (ulong)int.MaxValue * 10_000));

    // ------------------------------------------------------------------------------------------------------------
    // The state of the resources
    // ------------------------------------------------------------------------------------------------------------

    private sealed class RequestOptions(bool isImmutable)
    {
        public bool IsImmutable { get; } = isImmutable;

        public ulong? ConnectTimeout { get; set; }

        public ulong? FirstByteTimeout { get; set; }

        public ulong? BetweenBytesTimeout { get; set; }

        public RequestOptions Clone(bool isImmutable) => new(isImmutable) { ConnectTimeout = ConnectTimeout, FirstByteTimeout = FirstByteTimeout, BetweenBytesTimeout = BetweenBytesTimeout };
    }

    /// <summary>
    /// A body: the stream and the future of trailers of a component, or a content of the host whose stream and future are
    /// created when the component consumes the body.
    /// </summary>
    private sealed class Body
    {
        public ComponentValue? Contents { get; init; }

        public ComponentValue? Trailers { get; init; }

        public HttpContent? HostContent { get; init; }

        /// <summary>The response of the client that has the content of the host, or null.</summary>
        public ClientResponse? ClientResponse { get; init; }

        public Func<HttpHeaders?>? HostTrailers { get; init; }

        public bool IsConsumed { get; set; }

        /// <summary>Reports the result of the transmission to the producer of a body of a component (the future returned by <c>new</c>).</summary>
        public Action<ComponentValue>? Transmit { get; set; }

        /// <summary>The time without data after which the reading of a body of the host fails (<c>between-bytes-timeout</c>).</summary>
        public TimeSpan? BetweenBytesTimeout { get; init; }

        /// <summary>Closes the content of the host, and the connection of the response that has it.</summary>
        public void DisposeHostContent()
        {
            HostContent?.Dispose();
            ClientResponse?.Dispose();
        }

        /// <summary>Reads bytes of the content of the host, in the time between the bytes.</summary>
        public async ValueTask<int> ReadHostAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (BetweenBytesTimeout is not { } timeout)
                return await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(true);

            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cancellation.CancelAfter(timeout);
            try
            {
                return await stream.ReadAsync(buffer, cancellation.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new HttpRequestException("No data was received in the between-bytes timeout", new TimeoutException());
            }
        }
    }

    /// <summary>
    /// The response of a request that the component sent: it keeps the connection, and the place of the request in the limit
    /// of the requests, until the component read or dropped the body, or the store is disposed.
    /// </summary>
    private sealed class ClientResponse : IDisposable
    {
        private readonly HttpRequestMessage _request;
        private readonly WasiLimiter.Lease _lease;
        private readonly CancellationTokenRegistration _storeDisposed;
        private int _disposed;

        private ClientResponse(HttpRequestMessage request, HttpResponseMessage message, WasiLimiter.Lease lease, CancellationToken storeDisposed)
        {
            _request = request;
            _lease = lease;
            Message = message;
            _storeDisposed = storeDisposed.Register(static response => ((ClientResponse)response!).Dispose(), this);
        }

        public HttpResponseMessage Message { get; }

        /// <summary>
        /// Sends a request. It does not continue on the thread of the store: the response is closed when the store is
        /// disposed before the client returns it. A client that ignores the cancellation keeps the place of the request until
        /// it ends, but the component does not wait for it.
        /// </summary>
        public static async Task<ClientResponse> SendAsync(WasiHttpClient client, HttpRequestMessage request, WasiLimiter.Lease lease, CancellationToken storeDisposed, CancellationToken cancellationToken)
        {
            Task<HttpResponseMessage>? pending = null;
            try
            {
                pending = client.SendAsync(request, cancellationToken);
                var response = await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
                return new ClientResponse(request, response, lease, storeDisposed);
            }
            catch
            {
                if (pending is null or { IsFaulted: true } or { IsCanceled: true })
                {
                    request.Dispose();
                    lease.Dispose();
                }
                else
                {
                    _ = CloseAsync(pending, request, lease);
                }

                throw;
            }
        }

        /// <summary>Closes the response that a client returns after the cancellation of the request.</summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Nothing waits for the request")]
        private static async Task CloseAsync(Task<HttpResponseMessage> pending, HttpRequestMessage request, WasiLimiter.Lease lease)
        {
            try
            {
                using var response = await pending.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The request is cancelled: its error is not reported
            }
            finally
            {
                request.Dispose();
                lease.Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _storeDisposed.Unregister();
            Message.Dispose();
            _request.Dispose();
            _lease.Dispose();
        }
    }

    private sealed class Request
    {
        public string Method { get; set; } = "GET";

        public string? PathWithQuery { get; set; }

        public string? Scheme { get; set; }

        public string? Authority { get; set; }

        public required WasiHttpFields Headers { get; init; }

        public required Body Body { get; init; }

        public RequestOptions? Options { get; init; }

        public ComponentFutureWriter? Transmission { get; init; }

        public bool IsTransmitted { get; set; }

        /// <summary>Writes the result of the transmission of the request, once.</summary>
        public void WriteTransmission(ComponentValue status)
        {
            if (!IsTransmitted)
            {
                IsTransmitted = true;
                Transmission?.Write(status);
            }
        }
    }

    private sealed class Response
    {
        public int StatusCode { get; set; } = 200;

        public required WasiHttpFields Headers { get; init; }

        public required Body Body { get; init; }

        public ComponentFutureWriter? Transmission { get; init; }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Values
    // ------------------------------------------------------------------------------------------------------------

    private static ComponentFunction Sync(Func<ComponentCallContext, ComponentValue[], ComponentValue?> body) => Function((context, arguments) => body(context, arguments.ToArray()));

    private static ComponentValue HeaderError(string code) => ComponentValue.Error(ComponentValue.FromCase(code));

    /// <summary>
    /// The error of the limit of the fields: <c>size-exceeded</c> when the component knows this case, which the first
    /// versions of WASI 0.3 do not have. The functions that return no error trap.
    /// </summary>
    private static ComponentValue TooManyFields(ComponentCallContext context)
    {
        if (context.Type.Result is ComponentResultType { Error: ComponentVariantType error })
        {
            if (error.Cases.Any(@case => @case.Name == "size-exceeded"))
                return HeaderError("size-exceeded");

            if (error.Cases.Any(@case => @case.Name == "other"))
                return ComponentValue.Error(ComponentValue.FromCase("other", ComponentValue.Some(String("The fields are too large"))));
        }

        throw new WasmTrapException("The component has too many HTTP fields");
    }

    private ComponentValue Clone(ComponentCallContext context, WasiHttpFields fields) => fields.TryClone(_limits.HttpFields) is { } clone ? Resource(_fields, clone) : TooManyFields(context);

    private static ComponentValue Method(string method) => method switch
    {
        "GET" => ComponentValue.FromCase("get"),
        "HEAD" => ComponentValue.FromCase("head"),
        "POST" => ComponentValue.FromCase("post"),
        "PUT" => ComponentValue.FromCase("put"),
        "DELETE" => ComponentValue.FromCase("delete"),
        "CONNECT" => ComponentValue.FromCase("connect"),
        "OPTIONS" => ComponentValue.FromCase("options"),
        "TRACE" => ComponentValue.FromCase("trace"),
        "PATCH" => ComponentValue.FromCase("patch"),
        _ => ComponentValue.FromCase("other", String(method)),
    };

    private static string? ToMethod(ComponentValue value) => value.CaseName switch
    {
        "other" => value.Payload!.Value.AsString() is { Length: <= MaxRequestPartLength } other && WasiHttpSyntax.IsToken(other) ? other : null,
        var name => name!.ToUpperInvariant(),
    };

    private static ComponentValue Scheme(string scheme) => scheme.ToUpperInvariant() switch
    {
        "HTTP" => ComponentValue.FromCase("HTTP"),
        "HTTPS" => ComponentValue.FromCase("HTTPS"),
        _ => ComponentValue.FromCase("other", String(scheme)),
    };

    private static string? ToScheme(ComponentValue value) => value.CaseName switch
    {
        "other" => value.Payload!.Value.AsString() is { Length: <= MaxRequestPartLength } other && WasiHttpSyntax.IsValidScheme(other) ? other : null,
        var name => name,
    };

    private static ComponentValue? OptionalString(string? value) => value is null ? ComponentValue.NoneValue : ComponentValue.Some(String(value));

    private static ComponentValue OptionalDuration(ulong? value) => value is { } duration ? ComponentValue.Some(ComponentValue.FromU64(duration)) : ComponentValue.NoneValue;

    private static ulong? ToOptionalDuration(ComponentValue value) => value.IsCase("some") ? value.Payload!.Value.AsU64() : null;

    private static ComponentValue FieldEntries(WasiHttpFields fields) => ComponentValue.FromList(fields.Entries.Select(entry => ComponentValue.FromTuple(String(entry.Name), ComponentValue.FromBytes(entry.Value))));

    private static IEnumerable<byte[]> GetValues(WasiHttpFields fields, string name) => fields.Entries.Where(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Value);

    /// <summary>Checks a field: <c>invalid-syntax</c>, or <c>forbidden</c> for the headers of the connection.</summary>
    private static string? CheckField(string name, ReadOnlySpan<byte> value)
    {
        if (!WasiHttpSyntax.IsValidFieldName(name) || !WasiHttpSyntax.IsValidFieldValue(value))
            return "invalid-syntax";

        return WasiHttpSyntax.IsForbiddenHeader(name) ? "forbidden" : null;
    }

    private static bool IsContentLength(string name) => string.Equals(name, "content-length", StringComparison.OrdinalIgnoreCase);

    private static void AddHeaders(WasiHttpFields fields, HttpHeaders headers, HttpContent? content)
    {
        var hasContentLength = false;
        foreach (var (name, value) in fields.Entries)
        {
            if (WasiHttpSyntax.IsForbiddenHeader(name))
                continue;

            // The values of content-length are the same: .NET would send them all, separated by commas
            if (IsContentLength(name))
            {
                if (hasContentLength)
                    continue;

                hasContentLength = true;
            }

            var text = Encoding.Latin1.GetString(value);
            if (ContentHeaders.Contains(name))
            {
                content?.Headers.TryAddWithoutValidation(name, text);
            }
            else
            {
                headers.TryAddWithoutValidation(name, text);
            }
        }
    }

    private static ComponentValue ErrorCode(Exception exception)
    {
        var socketError = (exception as SocketException ?? exception.InnerException as SocketException ?? exception.InnerException?.InnerException as SocketException)?.SocketErrorCode;
        return exception switch
        {
            UnauthorizedAccessException => ComponentValue.FromCase("HTTP-request-denied"),
            TimeoutException or OperationCanceledException => ComponentValue.FromCase("connection-timeout"),
            HttpRequestException { InnerException: TimeoutException } => ComponentValue.FromCase("HTTP-response-timeout"),
            _ when socketError is SocketError.ConnectionRefused => ComponentValue.FromCase("connection-refused"),
            _ when socketError is SocketError.AccessDenied => ComponentValue.FromCase("destination-IP-prohibited"),
            _ when socketError is SocketError.HostUnreachable or SocketError.NetworkUnreachable => ComponentValue.FromCase("destination-IP-unroutable"),
            _ when socketError is SocketError.TimedOut => ComponentValue.FromCase("connection-timeout"),
            _ when socketError is SocketError.ConnectionReset or SocketError.ConnectionAborted => ComponentValue.FromCase("connection-terminated"),
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => ComponentValue.FromCase("DNS-error", ComponentValue.FromRecord(ComponentValue.Some(String("address not available")), ComponentValue.NoneValue)),
            HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => ComponentValue.FromCase("TLS-protocol-error"),
            HttpRequestException { HttpRequestError: HttpRequestError.ResponseEnded } or IOException => ComponentValue.FromCase("HTTP-response-incomplete"),
            HttpRequestException { HttpRequestError: HttpRequestError.InvalidResponse } => ComponentValue.FromCase("HTTP-protocol-error"),

            // The message of the exception is not given, as it can contain details of the host
            _ => ComponentValue.FromCase("internal-error", ComponentValue.Some(String(exception.GetType().Name))),
        };
    }

    private static bool IsError(Exception exception) => exception is HttpRequestException or IOException or SocketException or UnauthorizedAccessException or TimeoutException or OperationCanceledException or InvalidOperationException;

    // ------------------------------------------------------------------------------------------------------------
    // The interfaces
    // ------------------------------------------------------------------------------------------------------------

    public void Define(ComponentImports imports, Func<string, string> name)
    {
        var types = new ComponentImports()
            .Define("fields", _fields)
            .Define("headers", _fields)
            .Define("trailers", _fields)
            .Define("request", _request)
            .Define("response", _response)
            .Define("request-options", _requestOptions);
        DefineFields(types);
        DefineRequest(types);
        DefineRequestOptions(types);
        DefineResponse(types);
        imports.Define(name("wasi:http/types"), types);
        imports.Define(name("wasi:http/client"), new ComponentImports()
            .Define("send", AsyncFunction(async (context, arguments, cancellationToken) => await SendAsync(context, Get<Request>(arguments[0]), cancellationToken).ConfigureAwait(true))));
    }

    private void DefineFields(ComponentImports types)
    {
        types
            .Define("[constructor]fields", Sync((context, arguments) => Resource(_fields, new WasiHttpFields(_limits.HttpFields))))
            .Define("[static]fields.from-list", Sync((context, arguments) =>
            {
                var fields = new WasiHttpFields(_limits.HttpFields);
                foreach (var entry in arguments[0].AsList())
                {
                    var parts = entry.AsRecord();
                    var (name, value) = (parts[0].AsString(), parts[1].AsBytes());
                    if (CheckField(name, value) is { } error)
                    {
                        fields.Release();
                        return HeaderError(error);
                    }

                    if (!fields.TryAdd(name, value))
                    {
                        fields.Release();
                        return TooManyFields(context);
                    }
                }

                return ComponentValue.Ok(Resource(_fields, fields));
            }))
            .Define("[method]fields.get", Sync((context, arguments) => ComponentValue.FromList(GetValues(Get<WasiHttpFields>(arguments[0]), arguments[1].AsString()).Select(value => ComponentValue.FromBytes(value)))))
            .Define("[method]fields.has", Sync((context, arguments) => ComponentValue.FromBool(GetValues(Get<WasiHttpFields>(arguments[0]), arguments[1].AsString()).Any())))
            .Define("[method]fields.set", Sync((context, arguments) =>
            {
                var fields = Get<WasiHttpFields>(arguments[0]);
                var name = arguments[1].AsString();
                var values = arguments[2].AsList().Select(value => value.AsBytes()).ToArray();
                if (fields.IsImmutable)
                    return HeaderError("immutable");

                if (CheckField(name, []) is { } nameError)
                    return HeaderError(nameError);

                foreach (var value in values)
                {
                    if (CheckField(name, value) is { } error)
                        return HeaderError(error);
                }

                return fields.TrySet(name, values) ? ComponentValue.Ok() : TooManyFields(context);
            }))
            .Define("[method]fields.delete", Sync((context, arguments) =>
            {
                var fields = Get<WasiHttpFields>(arguments[0]);
                var name = arguments[1].AsString();
                if (fields.IsImmutable)
                    return HeaderError("immutable");

                if (CheckField(name, []) is { } error)
                    return HeaderError(error);

                fields.Remove(name);
                return ComponentValue.Ok();
            }))
            .Define("[method]fields.get-and-delete", Sync((context, arguments) =>
            {
                var fields = Get<WasiHttpFields>(arguments[0]);
                var name = arguments[1].AsString();
                if (fields.IsImmutable)
                    return HeaderError("immutable");

                if (CheckField(name, []) is { } error)
                    return HeaderError(error);

                var values = GetValues(fields, name).ToArray();
                fields.Remove(name);
                return ComponentValue.Ok(ComponentValue.FromList(values.Select(value => ComponentValue.FromBytes(value))));
            }))
            .Define("[method]fields.append", Sync((context, arguments) =>
            {
                var fields = Get<WasiHttpFields>(arguments[0]);
                var name = arguments[1].AsString();
                var value = arguments[2].AsBytes();
                if (fields.IsImmutable)
                    return HeaderError("immutable");

                if (CheckField(name, value) is { } error)
                    return HeaderError(error);

                return fields.TryAdd(name, value) ? ComponentValue.Ok() : TooManyFields(context);
            }))
            .Define("[method]fields.copy-all", Sync((context, arguments) => FieldEntries(Get<WasiHttpFields>(arguments[0]))))
            .Define("[method]fields.clone", Sync((context, arguments) => Clone(context, Get<WasiHttpFields>(arguments[0]))));
    }

    private void DefineRequest(ComponentImports types)
    {
        types
            .Define("[static]request.new", Sync((context, arguments) =>
            {
                var transmission = ComponentFutureWriter.Create(GetTransmissionType(context.Type), out var future);
                var request = new Request
                {
                    Headers = Get<WasiHttpFields>(arguments[0]).Take(),
                    Body = new Body { Contents = arguments[1].IsCase("some") ? arguments[1].Payload : null, Trailers = arguments[2] },
                    Options = arguments[3].IsCase("some") ? Get<RequestOptions>(arguments[3].Payload!.Value).Clone(isImmutable: true) : null,
                    Transmission = transmission,
                };

                request.Body.Transmit = request.WriteTransmission;
                return ComponentValue.FromTuple(Resource(_request, request), future);
            }))
            .Define("[method]request.get-method", Sync((context, arguments) => Method(Get<Request>(arguments[0]).Method)))
            .Define("[method]request.set-method", Sync((context, arguments) =>
            {
                if (ToMethod(arguments[1]) is not { } method)
                    return ComponentValue.Error();

                Get<Request>(arguments[0]).Method = method;
                return ComponentValue.Ok();
            }))
            .Define("[method]request.get-path-with-query", Sync((context, arguments) => OptionalString(Get<Request>(arguments[0]).PathWithQuery)))
            .Define("[method]request.set-path-with-query", Sync((context, arguments) =>
            {
                var value = arguments[1].IsCase("some") ? arguments[1].Payload!.Value.AsString() : null;
                if (value is not null && (value.Length > MaxRequestPartLength || !WasiHttpSyntax.IsValidPathWithQuery(value)))
                    return ComponentValue.Error();

                // An empty path is the root, and the fragment is not part of the path
                if (value is not null)
                {
                    value = WasiHttpSyntax.RemoveFragment(value);
                    if (value.Length == 0)
                    {
                        value = "/";
                    }
                }

                Get<Request>(arguments[0]).PathWithQuery = value;
                return ComponentValue.Ok();
            }))
            .Define("[method]request.get-scheme", Sync((context, arguments) => Get<Request>(arguments[0]).Scheme is { } scheme ? ComponentValue.Some(Scheme(scheme)) : ComponentValue.NoneValue))
            .Define("[method]request.set-scheme", Sync((context, arguments) =>
            {
                string? scheme = null;
                if (arguments[1].IsCase("some") && (scheme = ToScheme(arguments[1].Payload!.Value)) is null)
                    return ComponentValue.Error();

                Get<Request>(arguments[0]).Scheme = scheme;
                return ComponentValue.Ok();
            }))
            .Define("[method]request.get-authority", Sync((context, arguments) => OptionalString(Get<Request>(arguments[0]).Authority)))
            .Define("[method]request.set-authority", Sync((context, arguments) =>
            {
                var value = arguments[1].IsCase("some") ? arguments[1].Payload!.Value.AsString() : null;
                if (value is not null && (value.Length > MaxRequestPartLength || !WasiHttpSyntax.IsValidAuthority(value)))
                    return ComponentValue.Error();

                Get<Request>(arguments[0]).Authority = value;
                return ComponentValue.Ok();
            }))
            .Define("[method]request.get-options", Sync((context, arguments) => Get<Request>(arguments[0]).Options is { } options ? ComponentValue.Some(Resource(_requestOptions, options.Clone(isImmutable: true))) : ComponentValue.NoneValue))
            .Define("[method]request.get-headers", Sync((context, arguments) => Resource(_fields, Get<Request>(arguments[0]).Headers.Share())))
            .Define("[static]request.consume-body", Sync((context, arguments) => ConsumeBody(context, Get<Request>(arguments[0]).Headers, Get<Request>(arguments[0]).Body, arguments[1])));
    }

    private void DefineRequestOptions(ComponentImports types)
    {
        static ComponentValue Set(ComponentValue options, Action<RequestOptions> set)
        {
            var value = Get<RequestOptions>(options);
            if (value.IsImmutable)
                return ComponentValue.Error(ComponentValue.FromCase("immutable"));

            set(value);
            return ComponentValue.Ok();
        }

        types
            .Define("[constructor]request-options", Sync((context, arguments) => Resource(_requestOptions, new RequestOptions(isImmutable: false))))
            .Define("[method]request-options.get-connect-timeout", Sync((context, arguments) => OptionalDuration(Get<RequestOptions>(arguments[0]).ConnectTimeout)))
            .Define("[method]request-options.set-connect-timeout", Sync((context, arguments) => Set(arguments[0], options => options.ConnectTimeout = ToOptionalDuration(arguments[1]))))
            .Define("[method]request-options.get-first-byte-timeout", Sync((context, arguments) => OptionalDuration(Get<RequestOptions>(arguments[0]).FirstByteTimeout)))
            .Define("[method]request-options.set-first-byte-timeout", Sync((context, arguments) => Set(arguments[0], options => options.FirstByteTimeout = ToOptionalDuration(arguments[1]))))
            .Define("[method]request-options.get-between-bytes-timeout", Sync((context, arguments) => OptionalDuration(Get<RequestOptions>(arguments[0]).BetweenBytesTimeout)))
            .Define("[method]request-options.set-between-bytes-timeout", Sync((context, arguments) => Set(arguments[0], options => options.BetweenBytesTimeout = ToOptionalDuration(arguments[1]))))
            .Define("[method]request-options.clone", Sync((context, arguments) => Resource(_requestOptions, Get<RequestOptions>(arguments[0]).Clone(isImmutable: false))));
    }

    private void DefineResponse(ComponentImports types)
    {
        types
            .Define("[static]response.new", Sync((context, arguments) =>
            {
                var transmission = ComponentFutureWriter.Create(GetTransmissionType(context.Type), out var future);
                var response = new Response
                {
                    Headers = Get<WasiHttpFields>(arguments[0]).Take(),
                    Body = new Body { Contents = arguments[1].IsCase("some") ? arguments[1].Payload : null, Trailers = arguments[2] },
                    Transmission = transmission,
                };

                response.Body.Transmit = status => transmission.Write(status);
                return ComponentValue.FromTuple(Resource(_response, response), future);
            }))
            .Define("[method]response.get-status-code", Sync((context, arguments) => ComponentValue.FromU16((ushort)Get<Response>(arguments[0]).StatusCode)))
            .Define("[method]response.set-status-code", Sync((context, arguments) =>
            {
                var statusCode = arguments[1].AsU16();
                if (!WasiHttpSyntax.IsValidStatusCode(statusCode))
                    return ComponentValue.Error();

                Get<Response>(arguments[0]).StatusCode = statusCode;
                return ComponentValue.Ok();
            }))
            .Define("[method]response.get-headers", Sync((context, arguments) => Resource(_fields, Get<Response>(arguments[0]).Headers.Share())))
            .Define("[static]response.consume-body", Sync((context, arguments) => ConsumeBody(context, Get<Response>(arguments[0]).Headers, Get<Response>(arguments[0]).Body, arguments[1])));
    }

    /// <summary>The type of the result of the transmission (<c>future&lt;result&lt;_, error-code&gt;&gt;</c>) of the tuple returned by <c>new</c>.</summary>
    private static ComponentValueType? GetTransmissionType(ComponentFunctionType type) => type.Result is ComponentTupleType { Types: [_, ComponentFutureType future] } ? future.ElementType : null;

    /// <summary>Gives a body to the component: its stream and its future of trailers. The component does not have the message, and its headers, anymore.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The background copy disposes the writer")]
    private ComponentValue ConsumeBody(ComponentCallContext context, WasiHttpFields headers, Body body, ComponentValue result)
    {
        headers.Release();

        // The result of the processing of the body is the result of the transmission for the producer of a body of a
        // component; the host does not wait for it
        var processed = result.AsFutureReader();
        if (body.Transmit is { } transmit && !body.IsConsumed)
        {
            context.RunInBackground(async () =>
            {
                using (processed)
                {
                    transmit(await processed.ReadAsync().ConfigureAwait(true) ?? ComponentValue.Ok());
                }
            });
        }
        else
        {
            processed.Dispose();
        }

        var (streamType, futureType) = context.Type.Result is ComponentTupleType { Types: [ComponentStreamType stream, ComponentFutureType future] } ? (stream.ElementType, future.ElementType) : (null, null);
        if (body.IsConsumed)
            throw new InvalidOperationException("The body is already consumed");

        body.IsConsumed = true;
        if (body.HostContent is null)
        {
            var contents = body.Contents;
            if (contents is null)
            {
                ComponentStreamWriter.Create(streamType, out var empty).Dispose();
                contents = empty;
            }

            if (body.Trailers is { } trailers)
                return ComponentValue.FromTuple(contents.Value, trailers);

            var none = ComponentFutureWriter.Create(futureType, out var noTrailers);
            none.Write(ComponentValue.Ok(ComponentValue.NoneValue));
            return ComponentValue.FromTuple(contents.Value, noTrailers);
        }

        var writer = ComponentStreamWriter.Create(streamType, out var readable);
        var trailersWriter = ComponentFutureWriter.Create(futureType, out var trailersFuture);
        var content = body.HostContent;
        context.RunInBackground(async () =>
        {
            ComponentValue status;
            try
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(writer.ReaderDroppedToken, context.StoreDisposedToken);
                var stream = await content.ReadAsStreamAsync(cancellation.Token).ConfigureAwait(true);
                await _limits.ReadBuffers.CopyAsync(buffer => body.ReadHostAsync(stream, buffer, cancellation.Token), writer, context.StoreDisposedToken).ConfigureAwait(true);
                status = body.HostTrailers?.Invoke() is { } trailers && WasiHttpFields.FromHeaders(trailers) is { Entries.Count: > 0 } trailerFields
                    ? ComponentValue.Ok(ComponentValue.Some(Resource(_fields, trailerFields)))
                    : ComponentValue.Ok(ComponentValue.NoneValue);
            }
            catch (OperationCanceledException) when (writer.IsReaderDropped)
            {
                status = ComponentValue.Ok(ComponentValue.NoneValue);
            }
            catch (Exception ex) when (IsError(ex))
            {
                status = ComponentValue.Error(ErrorCode(ex));
            }
            finally
            {
                writer.Dispose();
                body.DisposeHostContent();
            }

            trailersWriter.Write(status);
        });

        return ComponentValue.FromTuple(readable, trailersFuture);
    }

    // ------------------------------------------------------------------------------------------------------------
    // wasi:http/client
    // ------------------------------------------------------------------------------------------------------------

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The response owns the request")]
    private async ValueTask<ComponentValue?> SendAsync(ComponentCallContext context, Request request, CancellationToken cancellationToken)
    {
        var bodyStarted = false;
        var scheme = request.Scheme ?? "HTTP";
        if (!string.Equals(scheme, "HTTP", StringComparison.OrdinalIgnoreCase) && !string.Equals(scheme, "HTTPS", StringComparison.OrdinalIgnoreCase))
            return Fail(ComponentValue.FromCase("HTTP-protocol-error"));

        // The userinfo of the authority is not sent: the Host header and the URI are the host and the port. .NET does not
        // send the asterisk form (OPTIONS *)
        var hostPort = request.Authority?[(request.Authority.LastIndexOf('@', StringComparison.Ordinal) + 1)..];
        if (hostPort is null || request.PathWithQuery == "*" || !Uri.TryCreate(scheme.ToLowerInvariant() + "://" + hostPort + (request.PathWithQuery ?? "/"), UriKind.Absolute, out var uri))
            return Fail(ComponentValue.FromCase("HTTP-request-URI-invalid"));

        // Two servers can read a request with several lengths differently (request smuggling): the length is a single value
        var hasBody = request.Body.Contents is not null || request.Body is { HostContent: not null, IsConsumed: false };
        if (!TryGetContentLength(request.Headers.Entries, out var contentLength) || (!hasBody && contentLength > 0))
            return Fail(ComponentValue.FromCase("HTTP-protocol-error"));

        if (_client is null)
            return Fail(ComponentValue.FromCase("HTTP-request-denied"));

        var lease = _limits.HttpRequests.TryAcquire();
        if (lease is null)
            return Fail(ComponentValue.FromCase("connection-limit-reached"));

        var message = new HttpRequestMessage(new HttpMethod(request.Method), uri);
        message.Headers.TryAddWithoutValidation("Host", hostPort);
        var pipe = request.Body.Contents is not null ? new WasiBytePipe() : null;
        if (pipe is not null)
        {
            message.Content = new StreamContent(new WasiBytePipeStream(pipe));
        }
        else if (request.Body is { HostContent: { } hostContent, IsConsumed: false })
        {
            // A request of the host that the component forwards (a proxy): its content is the body, and its headers are the fields
            request.Body.IsConsumed = true;
            hostContent.Headers.Clear();
            message.Content = hostContent;
        }
        else if (request.Headers.Entries.Any(entry => ContentHeaders.Contains(entry.Name)))
        {
            // .NET has the headers of the content in the content: a request without body has an empty one for them
            message.Content = new ByteArrayContent([]);
        }

        if (request.Options?.ConnectTimeout is { } connectTimeout)
        {
            message.Options.Set(WasiHttpClient.ConnectTimeoutOption, ToTimeout(connectTimeout));
        }

        AddHeaders(request.Headers, message.Headers, message.Content);
        request.Headers.Release();

        // A body of unknown length is sent in chunks, which can carry trailers
        if (message.Content is { Headers.ContentLength: null })
        {
            message.Headers.TransferEncodingChunked = true;
        }

        var trailers = new TaskCompletionSource<HttpHeaders?>(TaskCreationOptions.RunContinuationsAsynchronously);
        message.Options.Set(WasiHttpClient.RequestTrailers, trailers.Task);
        var transmitted = StartRequestBody(context, request, pipe, trailers);
        bodyStarted = true;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (request.Options?.FirstByteTimeout is { } firstByte)
        {
            timeout.CancelAfter(ToTimeout(firstByte));
        }

        ClientResponse client;
        try
        {
            client = await ClientResponse.SendAsync(_client, message, lease, context.StoreDisposedToken, timeout.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsError(ex) && !cancellationToken.IsCancellationRequested)
        {
            return Fail(ex is OperationCanceledException && request.Options?.FirstByteTimeout is not null ? ComponentValue.FromCase("HTTP-response-timeout") : ErrorCode(ex));
        }
        catch (OperationCanceledException)
        {
            throw Cancelled();
        }

        if (cancellationToken.IsCancellationRequested)
        {
            // The client ignored the cancellation: the component does not receive the response
            client.Dispose();
            throw Cancelled();
        }

        // A client that did not read the body will not read it: the component does not wait for it
        pipe?.CompleteReaderIfNotStarted();

        // The request is transmitted once the server answered and the body is sent
        context.RunInBackground(async () => request.WriteTransmission(await transmitted.ConfigureAwait(true)));
        var response = client.Message;
        var result = new Response
        {
            StatusCode = (int)response.StatusCode,
            Headers = WasiHttpFields.FromHeaders(response.Headers, response.Content.Headers),
            Body = new Body
            {
                HostContent = response.Content,
                ClientResponse = client,
                HostTrailers = () => response.TrailingHeaders,
                BetweenBytesTimeout = request.Options?.BetweenBytesTimeout is { } betweenBytes ? ToTimeout(betweenBytes) : null,
            },
        };

        return ComponentValue.Ok(Resource(_response, result));

        // The component cancelled the request: the body is not sent, and the transmission fails
        OperationCanceledException Cancelled()
        {
            request.WriteTransmission(ComponentValue.Error(ComponentValue.FromCase("internal-error", ComponentValue.Some(String("The request was cancelled")))));
            return new OperationCanceledException(cancellationToken);
        }

        ComponentValue Fail(ComponentValue error)
        {
            request.Headers.Release();

            // A body that is not read yet is dropped: the component that writes it does not wait for the host
            if (!bodyStarted && !request.Body.IsConsumed)
            {
                request.Body.IsConsumed = true;
                request.Body.DisposeHostContent();
                request.Body.Contents?.AsStreamReader().Dispose();
                request.Body.Trailers?.AsFutureReader().Dispose();
            }

            request.WriteTransmission(ComponentValue.Error(error));
            return ComponentValue.Error(error);
        }
    }

    /// <summary>Copies the body of a request of the component to the content of the .NET request, and reports the end of the transmission.</summary>
    private static Task<ComponentValue> StartRequestBody(ComponentCallContext context, Request request, WasiBytePipe? pipe, TaskCompletionSource<HttpHeaders?> requestTrailers)
    {
        var contents = request.Body.Contents;
        var trailers = request.Body.Trailers;
        request.Body.IsConsumed = true;
        var transmitted = new TaskCompletionSource<ComponentValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.RunInBackground(async () =>
        {
            ComponentValue status = ComponentValue.Ok();

            // A client that reads the content does not wait for a store that is disposed
            using var storeDisposed = context.StoreDisposedToken.Register(() =>
            {
                requestTrailers.TrySetResult(null);
                pipe?.CompleteWriter(new IOException("The store of the component is disposed"));
            });
            try
            {
                if (contents is { } value && pipe is not null)
                {
                    using var reader = value.AsStreamReader();
                    var buffer = new byte[BufferSize];
                    while (true)
                    {
                        var read = await reader.ReadAsync(buffer).ConfigureAwait(true);
                        if (read == 0 && reader.IsCompleted)
                            break;

                        if (read > 0 && !await pipe.WriteAsync(buffer.AsMemory(0, read), context.StoreDisposedToken).ConfigureAwait(true))
                            break;
                    }
                }

                // HTTP/1.1 requests of .NET have no trailers: an error of the component aborts the request
                if (trailers is { } future)
                {
                    using var trailersReader = future.AsFutureReader();
                    var trailersResult = await trailersReader.ReadAsync().ConfigureAwait(true);
                    if (trailersResult is { } ok && ok.IsCase("ok") && ok.Payload is { } option && option.IsCase("some"))
                    {
                        var headers = new HttpRequestMessage().Headers;
                        var trailerFields = Get<WasiHttpFields>(option.Payload!.Value);
                        foreach (var (fieldName, fieldValue) in trailerFields.Entries)
                        {
                            headers.TryAddWithoutValidation(fieldName, Encoding.Latin1.GetString(fieldValue));
                        }

                        trailerFields.Release();

                        requestTrailers.TrySetResult(headers);
                    }

                    if (trailersResult is { } error && error.IsCase("error"))
                    {
                        trailersResult = error;
                        status = error;
                        pipe?.CompleteWriter(new IOException("The component reported an error in the body of the request"));
                    }
                }

                requestTrailers.TrySetResult(null);
                pipe?.CompleteWriter();
            }
            catch (Exception ex) when (IsError(ex))
            {
                requestTrailers.TrySetResult(null);
                status = ComponentValue.Error(ErrorCode(ex));
                pipe?.CompleteWriter(ex);
            }

            transmitted.SetResult(status);
        });

        return transmitted.Task;
    }

    // ------------------------------------------------------------------------------------------------------------
    // wasi:http/handler
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Calls the export <c>handle</c> of a component with a request of the host, and returns the response with its body.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The component consumes the body of the request, which disposes its content; the caller disposes the response")]
    public async Task<HttpResponseMessage> HandleAsync(ComponentFunction handle, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new ArgumentException("The request has no URI", nameof(request));
        var incoming = new Request
        {
            Method = request.Method.Method,
            PathWithQuery = uri.IsAbsoluteUri ? uri.PathAndQuery : uri.OriginalString,
            Scheme = uri.IsAbsoluteUri ? uri.Scheme.ToUpperInvariant() : "HTTP",
            Authority = uri.IsAbsoluteUri ? uri.Authority : request.Headers.Host,
            Headers = WasiHttpFields.FromHeaders(request.Headers, request.Content?.Headers),
            // A request without content has an empty body, and is forwarded without content
            Body = new Body { HostContent = request.Content, HostTrailers = () => null },
        };

        var result = handle.Call(Resource(_request, incoming)) ?? throw new InvalidOperationException("The handler returned no result");
        if (result.IsCase("error"))
            return InternalServerError();

        var response = Get<Response>(result.Payload!.Value);
        try
        {
            // The status is not sent yet: a body that fails is an error for the client, instead of a truncated body
            var (body, trailers, error) = await ReadBodyAsync(response.Body, _maxResponseBodySize, cancellationToken).ConfigureAwait(true);

            // The body does not have the length that the component declared: the response that the server of the host would
            // send could not be read by its client
            if (body is not null && !HasValidContentLength(response.Headers.Entries, body.Length, request.Method, response.StatusCode))
            {
                error = ComponentValue.FromCase("HTTP-response-body-size", ComponentValue.Some(ComponentValue.FromU64((ulong)body.Length)));
            }

            if (body is null || error is not null)
            {
                trailers?.Release();
                response.Transmission?.Write(error is { } code ? ComponentValue.Error(code) : ComponentValue.Ok());
                return InternalServerError();
            }

            response.Transmission?.Write(ComponentValue.Ok());

            var message = new HttpResponseMessage((HttpStatusCode)response.StatusCode) { Content = new ByteArrayContent(body) };
            AddHeaders(response.Headers, message.Headers, message.Content);
            if (trailers is not null)
            {
                foreach (var (name, value) in trailers.Entries)
                {
                    message.TrailingHeaders.TryAddWithoutValidation(name, Encoding.Latin1.GetString(value));
                }

                trailers.Release();
            }

            return message;
        }
        finally
        {
            response.Headers.Release();
        }
    }

    /// <summary>The response to a request whose handler failed.</summary>
    internal static HttpResponseMessage InternalServerError() => new(HttpStatusCode.InternalServerError) { Content = new ByteArrayContent([]) };

    /// <summary>
    /// Returns the length of the <c>content-length</c> fields of a message, or null when it has none: returns false when a
    /// value is not a length, or when two values are different.
    /// </summary>
    internal static bool TryGetContentLength(IEnumerable<(string Name, byte[] Value)> fields, out long? contentLength)
    {
        contentLength = null;
        foreach (var (name, value) in fields)
        {
            if (!IsContentLength(name))
                continue;

            if (!WasiHttpSyntax.TryParseContentLength(value, out var length) || (contentLength is { } previous && previous != length))
                return false;

            contentLength = length;
        }

        return true;
    }

    /// <summary>
    /// Whether the <c>content-length</c> fields of a response, if any, give the length of its body. The response to a
    /// <c>HEAD</c> request, and a response 304 (Not Modified), have no body: their length is the one of the body that a
    /// <c>GET</c> request would receive.
    /// </summary>
    internal static bool HasValidContentLength(IEnumerable<(string Name, byte[] Value)> fields, long bodyLength, HttpMethod method, int statusCode)
    {
        if (!TryGetContentLength(fields, out var declared))
            return false;

        if (declared is null)
            return true;

        if (method == HttpMethod.Head || statusCode == (int)HttpStatusCode.NotModified)
            return bodyLength == 0;

        return declared == bodyLength;
    }

    /// <summary>
    /// Reads a body: its bytes and its trailers, or an error when the body is larger than <paramref name="maxSize"/>, when the
    /// component reports an error in its trailers, or when the content of the host fails. The rest of the body is dropped then.
    /// </summary>
    private static async Task<(byte[]? Body, WasiHttpFields? Trailers, ComponentValue? Error)> ReadBodyAsync(Body body, long maxSize, CancellationToken cancellationToken)
    {
        body.IsConsumed = true;
        var tooLarge = ComponentValue.FromCase("HTTP-response-body-size", ComponentValue.NoneValue);
        using var output = new MemoryStream();
        var buffer = new byte[BufferSize];
        if (body.HostContent is { } content)
        {
            try
            {
                var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(true);
                int read;
                while ((read = await body.ReadHostAsync(stream, buffer, cancellationToken).ConfigureAwait(true)) > 0)
                {
                    if (read > maxSize - output.Length)
                        return (null, null, tooLarge);

                    output.Write(buffer, 0, read);
                }

                return (output.ToArray(), body.HostTrailers?.Invoke() is { } hostTrailers ? WasiHttpFields.FromHeaders(hostTrailers) : null, null);
            }
            catch (Exception ex) when (IsError(ex) && !cancellationToken.IsCancellationRequested)
            {
                return (null, null, ErrorCode(ex));
            }
            finally
            {
                // The connection of the response of a server is closed when its body is not read until the end
                body.DisposeHostContent();
            }
        }

        if (body.Contents is { } contents)
        {
            using var reader = contents.AsStreamReader();
            while (true)
            {
                var read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(true);
                if (read == 0 && reader.IsCompleted)
                    break;

                if (read > maxSize - output.Length)
                {
                    // The reader is dropped, so that the component stops writing, and so are the trailers
                    body.Trailers?.AsFutureReader().Dispose();
                    return (null, null, tooLarge);
                }

                output.Write(buffer, 0, read);
            }
        }

        WasiHttpFields? trailers = null;
        if (body.Trailers is { } future)
        {
            using var reader = future.AsFutureReader();
            var value = await reader.ReadAsync(cancellationToken).ConfigureAwait(true);

            // The error of the trailers tells that the body is not complete. So does a producer that ended without trailers
            if (value is not { } trailersResult)
                return (null, null, ComponentValue.FromCase("HTTP-response-incomplete"));

            if (trailersResult.IsCase("error"))
                return (null, null, trailersResult.Payload ?? ComponentValue.FromCase("HTTP-response-incomplete"));

            if (trailersResult.Payload is { } option && option.IsCase("some"))
            {
                trailers = Get<WasiHttpFields>(option.Payload!.Value);
            }
        }

        return (output.ToArray(), trailers, null);
    }
}
