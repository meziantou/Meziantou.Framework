using System.Net;
using System.Net.Sockets;
using System.Text;
using Meziantou.Framework.WasmEngine.Components;

namespace Meziantou.Framework.WasmEngine.Wasi.Tests;

/// <summary>
/// Calls the functions of the interfaces of WASI as a component does, with the types of a component that exports the
/// interfaces it imports: the test has the handles, the streams and the futures of the component.
/// </summary>
internal sealed class WasiComponentHarness : IDisposable
{
    private const string Component = """
        (component
          (import "wasi:clocks/monotonic-clock@0.3.2" (instance $clock3
            (export "wait-for" (func async (param "how-long" u64)))
            (export "wait-until" (func async (param "when" u64)))))
          (import "wasi:cli/stdin@0.3.2" (instance $stdin3
            (type $stdin-error (enum "io" "illegal-byte-sequence" "pipe"))
            (export "error-code" (type $stdin-error-export (eq $stdin-error)))
            (export "read-via-stream" (func (result (tuple (stream u8) (future (result (error $stdin-error-export)))))))))

          (import "wasi:http/types@0.3.2" (instance $http
            (export "fields" (type $fields (sub resource)))
            (export "request" (type $request (sub resource)))
            (export "response" (type $response (sub resource)))
            (export "request-options" (type $options (sub resource)))
            (type $dns-error (record (field "rcode" (option string)) (field "info-code" (option u16))))
            (export "DNS-error-payload" (type $dns-error-export (eq $dns-error)))
            (type $error-code (variant
              (case "DNS-error" $dns-error-export) (case "destination-IP-prohibited") (case "destination-IP-unroutable") (case "connection-refused")
              (case "connection-terminated") (case "connection-timeout") (case "connection-limit-reached") (case "TLS-protocol-error") (case "HTTP-request-denied")
              (case "HTTP-request-URI-invalid") (case "HTTP-response-incomplete") (case "HTTP-response-body-size" (option u64)) (case "HTTP-response-timeout")
              (case "HTTP-protocol-error") (case "internal-error" (option string))))
            (export "error-code" (type $error-code-export (eq $error-code)))
            (type $header-error (variant (case "invalid-syntax") (case "forbidden") (case "immutable") (case "size-exceeded") (case "other" (option string))))
            (export "header-error" (type $header-error-export (eq $header-error)))
            (type $options-error (variant (case "not-supported") (case "immutable") (case "other" (option string))))
            (export "request-options-error" (type $options-error-export (eq $options-error)))
            (type $method (variant (case "get") (case "head") (case "post") (case "put") (case "other" string)))
            (export "method" (type $method-export (eq $method)))
            (type $scheme (variant (case "HTTP") (case "HTTPS") (case "other" string)))
            (export "scheme" (type $scheme-export (eq $scheme)))
            (export "[constructor]fields" (func (result (own $fields))))
            (export "[static]fields.from-list" (func (param "entries" (list (tuple string (list u8)))) (result (result (own $fields) (error $header-error-export)))))
            (export "[method]fields.set" (func (param "self" (borrow $fields)) (param "name" string) (param "value" (list (list u8))) (result (result (error $header-error-export)))))
            (export "[method]fields.append" (func (param "self" (borrow $fields)) (param "name" string) (param "value" (list u8)) (result (result (error $header-error-export)))))
            (export "[method]fields.delete" (func (param "self" (borrow $fields)) (param "name" string) (result (result (error $header-error-export)))))
            (export "[method]fields.copy-all" (func (param "self" (borrow $fields)) (result (list (tuple string (list u8))))))
            (export "[method]fields.clone" (func (param "self" (borrow $fields)) (result (own $fields))))
            (export "[constructor]request-options" (func (result (own $options))))
            (export "[method]request-options.set-connect-timeout" (func (param "self" (borrow $options)) (param "duration" (option u64)) (result (result (error $options-error-export)))))
            (export "[static]request.new" (func (param "headers" (own $fields)) (param "contents" (option (stream u8)))
              (param "trailers" (future (result (option (own $fields)) (error $error-code-export)))) (param "options" (option (own $options)))
              (result (tuple (own $request) (future (result (error $error-code-export)))))))
            (export "[method]request.set-method" (func (param "self" (borrow $request)) (param "method" $method-export) (result (result))))
            (export "[method]request.set-scheme" (func (param "self" (borrow $request)) (param "scheme" (option $scheme-export)) (result (result))))
            (export "[method]request.set-authority" (func (param "self" (borrow $request)) (param "authority" (option string)) (result (result))))
            (export "[method]request.set-path-with-query" (func (param "self" (borrow $request)) (param "path-with-query" (option string)) (result (result))))
            (export "[method]request.get-headers" (func (param "self" (borrow $request)) (result (own $fields))))
            (export "[static]response.new" (func (param "headers" (own $fields)) (param "contents" (option (stream u8)))
              (param "trailers" (future (result (option (own $fields)) (error $error-code-export))))
              (result (tuple (own $response) (future (result (error $error-code-export)))))))
            (export "[method]response.get-status-code" (func (param "self" (borrow $response)) (result u16)))
            (export "[method]response.get-headers" (func (param "self" (borrow $response)) (result (own $fields))))
            (export "[static]response.consume-body" (func (param "this" (own $response)) (param "res" (future (result (error $error-code-export))))
              (result (tuple (stream u8) (future (result (option (own $fields)) (error $error-code-export)))))))))
          (alias export $http "fields" (type $fields))
          (alias export $http "request" (type $request))
          (alias export $http "response" (type $response))
          (alias export $http "error-code" (type $http-error))
          (import "wasi:http/client@0.3.2" (instance $client
            (alias outer 1 $request (type $request))
            (alias outer 1 $response (type $response))
            (alias outer 1 $http-error (type $http-error))
            (export "send" (func async (param "request" (own $request)) (result (result (own $response) (error $http-error)))))))

          (import "handler" (instance $handler
            (alias outer 1 $request (type $request))
            (alias outer 1 $response (type $response))
            (alias outer 1 $http-error (type $http-error))
            (export "handle" (func async (param "request" (own $request)) (result (result (own $response) (error $http-error)))))))

          (import "wasi:sockets/types@0.3.2" (instance $sockets
            (export "tcp-socket" (type $tcp-socket (sub resource)))
            (export "udp-socket" (type $udp-socket (sub resource)))
            (type $error-code (variant
              (case "access-denied") (case "not-supported") (case "invalid-argument") (case "out-of-memory") (case "timeout") (case "invalid-state")
              (case "address-not-bindable") (case "address-in-use") (case "remote-unreachable") (case "connection-refused") (case "connection-broken")
              (case "connection-reset") (case "connection-aborted") (case "datagram-too-large") (case "other" (option string))))
            (export "error-code" (type $error-code-export (eq $error-code)))
            (type $family (enum "ipv4" "ipv6"))
            (export "ip-address-family" (type $family-export (eq $family)))
            (type $ipv4 (record (field "port" u16) (field "address" (tuple u8 u8 u8 u8))))
            (export "ipv4-socket-address" (type $ipv4-export (eq $ipv4)))
            (type $ipv6 (record (field "port" u16) (field "flow-info" u32) (field "address" (tuple u16 u16 u16 u16 u16 u16 u16 u16)) (field "scope-id" u32)))
            (export "ipv6-socket-address" (type $ipv6-export (eq $ipv6)))
            (type $address (variant (case "ipv4" $ipv4-export) (case "ipv6" $ipv6-export)))
            (export "ip-socket-address" (type $address-export (eq $address)))
            (export "[static]tcp-socket.create" (func (param "address-family" $family-export) (result (result (own $tcp-socket) (error $error-code-export)))))
            (export "[method]tcp-socket.bind" (func (param "self" (borrow $tcp-socket)) (param "local-address" $address-export) (result (result (error $error-code-export)))))
            (export "[method]tcp-socket.connect" (func async (param "self" (borrow $tcp-socket)) (param "remote-address" $address-export) (result (result (error $error-code-export)))))
            (export "[method]tcp-socket.listen" (func (param "self" (borrow $tcp-socket)) (result (result (stream (own $tcp-socket)) (error $error-code-export)))))
            (export "[method]tcp-socket.set-receive-buffer-size" (func (param "self" (borrow $tcp-socket)) (param "value" u64) (result (result (error $error-code-export)))))
            (export "[method]tcp-socket.get-receive-buffer-size" (func (param "self" (borrow $tcp-socket)) (result (result u64 (error $error-code-export)))))
            (export "[static]udp-socket.create" (func (param "address-family" $family-export) (result (result (own $udp-socket) (error $error-code-export)))))
            (export "[method]udp-socket.bind" (func (param "self" (borrow $udp-socket)) (param "local-address" $address-export) (result (result (error $error-code-export)))))
            (export "[method]udp-socket.receive" (func async (param "self" (borrow $udp-socket)) (result (result (tuple (list u8) $address-export) (error $error-code-export)))))))
          (alias export $sockets "tcp-socket" (type $tcp-socket))
          (alias export $sockets "udp-socket" (type $udp-socket))
          (import "wasi:sockets/ip-name-lookup@0.3.2" (instance $lookup
            (type $error-code (variant (case "access-denied") (case "invalid-argument") (case "name-unresolvable") (case "temporary-resolver-failure") (case "permanent-resolver-failure") (case "other" (option string))))
            (export "error-code" (type $error-code-export (eq $error-code)))
            (type $address (variant (case "ipv4" (tuple u8 u8 u8 u8)) (case "ipv6" (tuple u16 u16 u16 u16 u16 u16 u16 u16))))
            (export "ip-address" (type $address-export (eq $address)))
            (export "resolve-addresses" (func async (param "name" string) (result (result (list $address-export) (error $error-code-export)))))))

          (import "wasi:io/error@0.2.12" (instance $error (export "error" (type (sub resource)))))
          (alias export $error "error" (type $io-error))
          (import "wasi:io/poll@0.2.12" (instance $poll
            (export "pollable" (type $pollable (sub resource)))
            (export "[method]pollable.ready" (func (param "self" (borrow $pollable)) (result bool)))
            (export "[method]pollable.block" (func (param "self" (borrow $pollable))))
            (export "poll" (func (param "in" (list (borrow $pollable))) (result (list u32))))))
          (alias export $poll "pollable" (type $pollable))
          (import "wasi:io/streams@0.2.12" (instance $streams
            (alias outer 1 $io-error (type $error))
            (alias outer 1 $pollable (type $pollable))
            (export "input-stream" (type $input-stream (sub resource)))
            (export "output-stream" (type $output-stream (sub resource)))
            (type $stream-error (variant (case "last-operation-failed" (own $error)) (case "closed")))
            (export "stream-error" (type $stream-error-export (eq $stream-error)))
            (export "[method]input-stream.read" (func (param "self" (borrow $input-stream)) (param "len" u64) (result (result (list u8) (error $stream-error-export)))))
            (export "[method]input-stream.blocking-read" (func (param "self" (borrow $input-stream)) (param "len" u64) (result (result (list u8) (error $stream-error-export)))))
            (export "[method]input-stream.subscribe" (func (param "self" (borrow $input-stream)) (result (own $pollable))))
            (export "[method]output-stream.write" (func (param "self" (borrow $output-stream)) (param "contents" (list u8)) (result (result (error $stream-error-export)))))
            (export "[method]output-stream.flush" (func (param "self" (borrow $output-stream)) (result (result (error $stream-error-export)))))
            (export "[method]output-stream.write-zeroes" (func (param "self" (borrow $output-stream)) (param "len" u64) (result (result (error $stream-error-export)))))))
          (alias export $streams "input-stream" (type $input-stream))
          (alias export $streams "output-stream" (type $output-stream))
          (import "wasi:cli/stdin@0.2.12" (instance $stdin
            (alias outer 1 $input-stream (type $input-stream))
            (export "get-stdin" (func (result (own $input-stream))))))
          (import "wasi:cli/stdout@0.2.12" (instance $stdout
            (alias outer 1 $output-stream (type $output-stream))
            (export "get-stdout" (func (result (own $output-stream))))))
          (import "wasi:clocks/monotonic-clock@0.2.12" (instance $clock
            (alias outer 1 $pollable (type $pollable))
            (export "subscribe-duration" (func (param "when" u64) (result (own $pollable))))))
          (import "wasi:filesystem/types@0.2.12" (instance $files
            (alias outer 1 $output-stream (type $output-stream))
            (export "descriptor" (type $descriptor (sub resource)))
            (type $error-code (enum "access" "bad-descriptor" "io" "no-entry" "not-permitted" "read-only"))
            (export "error-code" (type $error-code-export (eq $error-code)))
            (type $path-flags (flags "symlink-follow"))
            (export "path-flags" (type $path-flags-export (eq $path-flags)))
            (type $open-flags (flags "create" "directory" "exclusive" "truncate"))
            (export "open-flags" (type $open-flags-export (eq $open-flags)))
            (type $descriptor-flags (flags "read" "write" "file-integrity-sync" "data-integrity-sync" "requested-write-sync" "mutate-directory"))
            (export "descriptor-flags" (type $descriptor-flags-export (eq $descriptor-flags)))
            (export "[method]descriptor.open-at" (func (param "self" (borrow $descriptor)) (param "path-flags" $path-flags-export) (param "path" string) (param "open-flags" $open-flags-export) (param "flags" $descriptor-flags-export) (result (result (own $descriptor) (error $error-code-export)))))
            (export "[method]descriptor.write-via-stream" (func (param "self" (borrow $descriptor)) (param "offset" u64) (result (result (own $output-stream) (error $error-code-export)))))))
          (alias export $files "descriptor" (type $descriptor))
          (import "wasi:filesystem/preopens@0.2.12" (instance $preopens
            (alias outer 1 $descriptor (type $descriptor))
            (export "get-directories" (func (result (list (tuple (own $descriptor) string)))))))

          (core module $Drop
            (import "" "drop" (func $drop (param i32)))
            (func (export "drop") (param i32) (call $drop (local.get 0))))
          {{DROPS}}
          (export "clock3" (instance $clock3))
          (export "stdin3" (instance $stdin3))
          (export "http" (instance $http))
          (export "wasi:http/handler@0.3.2" (instance $handler))
          (export "client" (instance $client))
          (export "sockets" (instance $sockets))
          (export "lookup" (instance $lookup))
          (export "poll" (instance $poll))
          (export "streams" (instance $streams))
          (export "stdin" (instance $stdin))
          (export "stdout" (instance $stdout))
          (export "clock" (instance $clock))
          (export "files" (instance $files))
          (export "preopens" (instance $preopens)))
        """;

    private static readonly Lazy<byte[]> Binary = new(() =>
    {
        string[] resources = ["fields", "request", "response", "tcp-socket", "udp-socket", "pollable", "input-stream", "output-stream", "descriptor"];
        var drops = resources.Select(resource => $"""
              (core func $drop-{resource} (canon resource.drop ${resource}))
              (core instance $dropper-{resource} (instantiate $Drop (with "" (instance (export "drop" (func $drop-{resource}))))))
              (func (export "drop-{resource}") (param "resource" (own ${resource})) (canon lift (core func $dropper-{resource} "drop")))
            """);
        return WasmRuntime.WatToWasm(Component.Replace("{{DROPS}}", string.Join('\n', drops), StringComparison.Ordinal));
    });

    private readonly WasmRuntime _runtime = new();

    public WasiComponentHarness(WasiOptions options, Action? checkInterrupt = null)
        : this(new WasiComponentContext(options), checkInterrupt)
    {
    }

    public WasiComponentHarness(WasiComponentContext context, Action? checkInterrupt = null, Action<ComponentImports>? configure = null)
    {
        Store = _runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = checkInterrupt });
        Context = context;
        var imports = context.DefineImports().Define("handler", new ComponentImports().Define("handle", ComponentFunction.FromAsyncCallback((_, arguments) => Handler!(arguments[0]))));
        configure?.Invoke(imports);
        Instance = Store.InstantiateComponent(_runtime.CompileComponent(Binary.Value), imports);
    }

    public WasiComponentContext Context { get; }

    /// <summary>The handler of the requests of <see cref="WasiComponentContext.HandleHttpRequest"/>: it returns the result of <c>handle</c>.</summary>
    public Func<ComponentValue, ValueTask<ComponentValue?>>? Handler { get; set; }

    public WasmStore Store { get; }

    public WasmComponentInstance Instance { get; }

    public ComponentValue? Call(string name, params ComponentValue[] arguments) => Instance.GetFunction(name)!.Call(arguments);

    /// <summary>Calls a function that returns a value, and returns the payload of the case <c>ok</c> when it returns a result.</summary>
    public ComponentValue Get(string name, params ComponentValue[] arguments)
    {
        var result = Call(name, arguments)!.Value;
        if (Instance.GetFunction(name)!.Type!.Result is not ComponentResultType)
            return result;

        Assert.True(result.IsCase("ok"), name + ": " + result);
        return result.Payload ?? result;
    }

    /// <summary>Calls a function that returns an error, and returns its case.</summary>
    public string GetError(string name, params ComponentValue[] arguments)
    {
        var result = Call(name, arguments)!.Value;
        Assert.True(result.IsCase("error"), name + ": " + result);
        return result.Payload!.Value.CaseName!;
    }

    public void Drop(string type, ComponentValue resource) => Call("drop-" + type, resource);

    public static ComponentValue Text(string value) => ComponentValue.FromString(value);

    public static ComponentValue Bytes(string value) => ComponentValue.FromBytes(Encoding.Latin1.GetBytes(value));

    public static ComponentValue Family(AddressFamily family) => ComponentValue.FromEnum(family == AddressFamily.InterNetworkV6 ? "ipv6" : "ipv4");

    public static ComponentValue Address(string address) => Components.WasiSockets.FromEndPoint(IPEndPoint.Parse(address));

    /// <summary>Creates the fields of a request or of a response.</summary>
    public ComponentValue CreateFields(params ReadOnlySpan<(string Name, string Value)> fields)
    {
        var result = Get("http#[constructor]fields");
        foreach (var (name, value) in fields)
        {
            Get("http#[method]fields.append", result, Text(name), Bytes(value));
        }

        return result;
    }

    public static (string Name, string Value)[] ToList(ComponentValue entries) => [.. entries.AsList().Select(entry => (entry.AsRecord()[0].AsString(), Encoding.Latin1.GetString(entry.AsRecord()[1].AsBytes())))];

    private ComponentValueType GetTrailersType(string function) => ((ComponentFutureType)Instance.GetFunction(function)!.Type!.Parameters[2].Type).ElementType!;

    /// <summary>Creates the future of the trailers of a message.</summary>
    private ComponentValue CreateTrailers(string function, ComponentValue? trailers)
    {
        var writer = ComponentFutureWriter.Create(GetTrailersType(function), out var future);
        writer.Write(trailers ?? ComponentValue.Ok(ComponentValue.NoneValue));
        return future;
    }

    /// <summary>Creates a request: its resource, and the future of its transmission.</summary>
    public (ComponentValue Request, ComponentValue Transmission) CreateRequest(string authority, ComponentValue fields, ComponentValue? contents = null, string scheme = "HTTP", string path = "/", string method = "get", ComponentValue? options = null)
    {
        const string New = "http#[static]request.new";
        var result = Get(New, fields, contents is { } stream ? ComponentValue.Some(stream) : ComponentValue.NoneValue, CreateTrailers(New, trailers: null), options is { } value ? ComponentValue.Some(value) : ComponentValue.NoneValue).AsRecord();
        Get("http#[method]request.set-authority", result[0], ComponentValue.Some(Text(authority)));
        Get("http#[method]request.set-path-with-query", result[0], ComponentValue.Some(Text(path)));
        Get("http#[method]request.set-scheme", result[0], ComponentValue.Some(ComponentValue.FromCase(scheme)));
        Get("http#[method]request.set-method", result[0], ComponentValue.FromCase(method));
        return (result[0], result[1]);
    }

    /// <summary>Creates a response.</summary>
    public ComponentValue CreateResponse(ComponentValue fields, ComponentValue? contents, ComponentValue? trailers = null)
    {
        const string New = "http#[static]response.new";
        return Get(New, fields, contents is { } stream ? ComponentValue.Some(stream) : ComponentValue.NoneValue, CreateTrailers(New, trailers)).AsRecord()[0];
    }

    /// <summary>Consumes the body of a response: its stream, and the future of its trailers.</summary>
    public (ComponentStreamReader Body, ComponentFutureReader Trailers) ConsumeBody(ComponentValue response)
    {
        const string ConsumeBody = "http#[static]response.consume-body";
        var type = ((ComponentFutureType)Instance.GetFunction(ConsumeBody)!.Type!.Parameters[1].Type).ElementType;
        var processed = ComponentFutureWriter.Create(type, out var future);
        processed.Write(ComponentValue.Ok());
        var result = Get(ConsumeBody, response, future).AsRecord();
        return (result[0].AsStreamReader(), result[1].AsFutureReader());
    }

    public static async Task<byte[]> ReadToEndAsync(ComponentStreamReader reader)
    {
        using var output = new MemoryStream();
        var buffer = new byte[4096];
        while (!reader.IsCompleted)
        {
            output.Write(buffer, 0, await reader.ReadAsync(buffer).ConfigureAwait(true));
        }

        return output.ToArray();
    }

    public void Dispose()
    {
        Store.Dispose();
        _runtime.Dispose();
    }
}
