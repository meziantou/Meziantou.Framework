# Meziantou.Framework.Http.ServerSideRequestForgery

SSRF protection for `SocketsHttpHandler` using scheme allow-listing and runtime IP validation.

## Usage

The types are in the `Meziantou.Framework.Http.ServerSideRequestForgery` namespace.

<!-- ref:../../tests/Meziantou.Framework.Http.ServerSideRequestForgery.Tests/ServerSideRequestForgeryOptionsTests.cs;region=ServerSideRequestForgery_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ServerSideRequestForgeryOptions
{
    ResolutionStrategy = IpAddressResolutionStrategy.PreferIpv4,
    DisallowMixedSafeAndUnsafeIpAddresses = true,
};

options.SafeSchemes.Add("https");
options.SafeSchemes.Add("wss");

// Public addresses of the application's own infrastructure
options.UnsafeIpNetworks.Add(IPNetwork.Parse("20.30.40.0/24"));

// An internal service that the requests can reach
options.SafeIpNetworks.Add(IPNetwork.Parse("10.20.30.40/32"));

var handler = new ServerSideRequestForgeryClientHandler(new SocketsHttpHandler { UseProxy = false }, options);

using var httpClient = new HttpClient(handler, disposeHandler: true);
```
<!-- endref -->

`ServerSideRequestForgeryClientHandler` configures the inner `SocketsHttpHandler` and rejects the requests that
would bypass it over HTTP/3. `SocketsHttpHandler.ConfigureSsrf(options)` applies the connection validation on its
own, but leaves the HTTP/3 gap below open and does not check the scheme of a request that reuses a connection, so
prefer the handler.

## Behavior

- Validates the scheme of every request against `SafeSchemes`, and the one of every connection, including those opened to
  follow a redirect. A redirect between `http` and `ws`, or between `https` and `wss`, can reuse an open connection: its
  scheme is not validated then, but the address of the connection was.
- Resolves DNS on every connection attempt to avoid TOCTOU vulnerabilities.
- Validates each resolved address against `UnsafeIpNetworks`, unless `SafeIpNetworks` already matches it.
- Validates a NAT64 address, that DNS64 returns on an IPv6-only network, as the IPv4 address it embeds.
- Optionally rejects mixed safe/unsafe DNS responses.
- Uses `IpAddressResolutionStrategy` to select the final address (`Ipv4Only`, `Ipv6Only`, `PreferIpv4`, `Random`, `RoundRobin`).
- Rejects connections that target an HTTP proxy.
- Rejects requests that would be sent over HTTP/3, whose QUIC connection cannot be validated.

## Configuration

The collections start populated, and the example above adds to those defaults rather than replacing them:

- `SafeSchemes` already contains `https` and `wss`.
- `UnsafeIpNetworks` already contains the loopback, private, link-local, carrier-grade NAT, multicast, documentation
  and reserved ranges, the virtual address of the Azure platform (`168.63.129.16`), the IPv6 transition ranges that
  embed an IPv4 address, and every IPv6 range outside `2000::/3`.
- `SafeIpNetworks` starts empty.
- `Nat64Networks` already contains the well-known prefix, `64:ff9b::/96`.

Call `Clear()` first to define a set from scratch:

<!-- ref:../../tests/Meziantou.Framework.Http.ServerSideRequestForgery.Tests/ServerSideRequestForgeryOptionsTests.cs;region=ServerSideRequestForgery_ClearDefaults;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ServerSideRequestForgeryOptions();
options.SafeSchemes.Clear();
options.SafeSchemes.Add("https");
```
<!-- endref -->

`SafeIpNetworks` takes precedence: an address it matches is allowed even when `UnsafeIpNetworks` also matches it.
That is how you reach a specific internal host without dropping the range it sits in — and why a broad entry there
silently re-opens whatever part of the deny list it covers. The default networks overlap, so removing one of them from
`UnsafeIpNetworks` may not be enough to allow an address: add the address to `SafeIpNetworks` instead.

On an IPv6-only network that has its own NAT64 prefix, add it to `Nat64Networks`, not to `SafeIpNetworks`, which would
allow every IPv4 address, private ones included:

<!-- ref:../../tests/Meziantou.Framework.Http.ServerSideRequestForgery.Tests/ServerSideRequestForgeryOptionsTests.cs;region=ServerSideRequestForgery_Nat64Networks;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ServerSideRequestForgeryOptions();

// The NAT64 prefix of the operator. 64:ff9b::/96 is already in the collection.
options.Nat64Networks.Add(IPNetwork.Parse("2001:db8:64::/96"));
```
<!-- endref -->

## Errors

A rejected request surfaces as an `HttpRequestException` with a `ServerSideRequestForgeryException` as its
`InnerException`, because the runtime wraps anything thrown from `ConnectCallback`. Catch it accordingly:

<!-- ref:../../tests/Meziantou.Framework.Http.ServerSideRequestForgery.Tests/ServerSideRequestForgeryConnectPipelineTests.cs;region=ServerSideRequestForgery_CatchRejection;format=md-fenced-code-block;dedent=true -->
```csharp
ServerSideRequestForgeryException? rejection = null;
try
{
    // 127.0.0.1 is in the default UnsafeIpNetworks
    using var response = await httpClient.GetAsync(new Uri("https://127.0.0.1/"), cancellationToken);
}
catch (HttpRequestException ex) when (ex.InnerException is ServerSideRequestForgeryException ssrf)
{
    rejection = ssrf;
}

Assert.NotNull(rejection);
```
<!-- endref -->

The HTTP/3 rejection is thrown before the request reaches the inner handler, so that one arrives as a
`ServerSideRequestForgeryException` directly.

## Proxies

Validation happens when the connection is opened, which for a proxied request is the connection to the
*proxy*, not to the target. The proxy then reaches the real target itself, over a tunnel this library
cannot inspect, so a proxied request cannot be validated at all.

Rather than appear to protect such a request, the handler rejects it with a
`ServerSideRequestForgeryException`. Note that `SocketsHttpHandler.UseProxy` defaults to `true` and
`HttpClient.DefaultProxy` reads `HTTP_PROXY`, `HTTPS_PROXY` and `ALL_PROXY`, so a proxy can be in effect
without the application configuring one. Send requests that need SSRF protection through a handler with
`UseProxy = false`:

<!-- ref:../../tests/Meziantou.Framework.Http.ServerSideRequestForgery.Tests/ServerSideRequestForgeryConnectPipelineTests.cs;region=ServerSideRequestForgery_ConfigureSsrf;format=md-fenced-code-block;dedent=true -->
```csharp
var handler = new SocketsHttpHandler { UseProxy = false };
handler.ConfigureSsrf(options);
```
<!-- endref -->

Requests the proxy is configured to bypass are connected to directly and are validated normally.

The rejection does not depend on what the proxy reports for the destinations it can be asked about here. An
`https` destination is reached over a `CONNECT` tunnel the connection pool opens with a request of its own, which
targets the *proxy* and carries the real destination only in a `Host` header. A proxy that applies to some
destinations only - a PAC script, or a custom `IWebProxy` - answers DIRECT for every destination reachable from
the connection callback, and would otherwise hide the destination it does proxy behind its own address. The tunnel
request is therefore treated as a proxy connection on its own.

## HTTP/3

Validation runs from `SocketsHttpHandler.ConnectCallback`, which the runtime uses only for TCP connections. An
HTTP/3 connection is established over QUIC by `ConnectHelper.ConnectQuicAsync`, which resolves the endpoint itself
and never calls the callback, so **an HTTP/3 request is not validated at all**. Setting a `ConnectCallback` does not
disable HTTP/3: `HttpConnectionPool` clears it for plaintext HTTP and for every proxy kind, but not for a direct
HTTPS connection, and HTTP/3 is enabled by default on Windows, Linux and macOS.

Two requests reach QUIC:

- one that asks for it — `Version` 3.0 with a policy other than `RequestVersionOrLower`;
- one that merely allows an upgrade — `VersionPolicy = RequestVersionOrHigher` over TLS. The server then only has
  to answer with an `Alt-Svc: h3="..."` header, which may name **any** host and port, and the next request to that
  authority goes to it over QUIC. The first, validated connection buys nothing.

`ServerSideRequestForgeryClientHandler` rejects both with a `ServerSideRequestForgeryException`, the same way a
proxied request is rejected, rather than appear to protect a request it cannot see. A request is accepted when its
`Version` is below 3.0 *and* its `VersionPolicy` is not `RequestVersionOrHigher`; HTTP/2 is still negotiated over
TLS under those settings.

The check is on the version alone and not on the scheme, because `SocketsHttpHandler` follows redirects below this
handler: a plaintext request that redirects to HTTPS would otherwise slip through.

If you call `ConfigureSsrf` directly instead of using the handler, HTTP/3 must be ruled out some other way — the
`DOTNET_SYSTEM_NET_HTTP_SOCKETSHTTPHANDLER_HTTP3SUPPORT=0` environment variable, the matching `AppContext` switch,
or `HttpClient.DefaultRequestVersion` and `HttpClient.DefaultVersionPolicy` on every client.
