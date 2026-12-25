# Meziantou.Framework.Http.Hsts

This package provides a `DelegatingHandler`, `HstsClientHandler`, that automatically upgrades HTTP requests to HTTPS, and `ws` requests to `wss`, when the server supports HSTS. It handles both `SendAsync` and the synchronous `Send`. It comes with a list of preloaded HSTS hosts.

<!-- ref:../../samples/Meziantou.Framework.Http.HstsSample/ReadmeExamples.cs;region=HstsClientHandler_UpgradePreloadedHost;format=md-fenced-code-block;dedent=true -->
```csharp
var policies = new HstsDomainPolicyCollection(includePreloadDomains: true);
using var client = new HttpClient(new HstsClientHandler(new SocketsHttpHandler(), policies), disposeHandler: true);

// Automatically upgrade to HTTPS as github.com is in the HSTS preload list
using var response = await client.GetAsync("http://github.com");
```
<!-- endref -->

The handler reads the `Strict-Transport-Security` header of the responses received over HTTPS or `wss` and adds the host to the collection, so later requests to that host are upgraded. A header received over plaintext HTTP is ignored, as are headers from an IP address. Policies learned this way are kept in memory only, and an expired one is dropped either when a request looks up its host or by a periodic sweep; use `Remove` to drop a policy before it expires.

`Add` rejects a host name a request can never produce — one carrying a scheme, a port, a path, userinfo, whitespace or an empty label — rather than storing a policy that would silently never match.

## The preload list is a floor

The built-in preload list is a separate, immutable layer. A policy learned from a response header may **widen** the coverage of a preloaded host but can never narrow it, expire it or delete it, so neither `max-age=0` nor a short `max-age` can take a host off the built-in list:

<!-- ref:../../tests/Meziantou.Framework.Http.Hsts.Tests/HstsDomainPolicyCollectionTests.cs;region=HstsDomainPolicyCollection_PreloadListIsAFloor;format=md-fenced-code-block;dedent=true -->
```csharp
var policies = new HstsDomainPolicyCollection(includePreloadDomains: true);

// github.com is preloaded with includeSubdomains. Nothing a server sends changes that.
policies.Add("github.com", TimeSpan.FromSeconds(1), includeSubdomains: false);
Assert.True(policies.MustUpgradeRequest("sub.github.com")); // still true, now and after the second has passed
```
<!-- endref -->

`Remove` is the only way to take a host off the list, and it does so for that collection only — the preload data itself is shared between collections and never modified.

## Learned policies are bounded

A collection keeps at most `MaxLearnedPolicies` policies learned from response headers (`DefaultMaxLearnedPolicies`, 10,000). When the limit is exceeded, expired policies are dropped first. If that is not enough, the collection evicts down to 90% of the limit, so a full store does not pay for a sweep on every new host. Preloaded entries do not count towards the limit. Raise it for an application that legitimately talks to many HSTS hosts:

<!-- ref:../../tests/Meziantou.Framework.Http.Hsts.Tests/HstsDomainPolicyCollectionTests.cs;region=HstsDomainPolicyCollection_MaxLearnedPolicies;format=md-fenced-code-block;dedent=true -->
```csharp
var policies = new HstsDomainPolicyCollection(includePreloadDomains: true, maxLearnedPolicies: 100_000);
```
<!-- endref -->

The limit exists because any server can add an entry: a service that fetches user-supplied URLs would otherwise let a remote peer grow the store without bound.

The server also chooses the `max-age`, so eviction ignores it. The policies are grouped by domain, from the top-level domain down, and every level shares what it may keep evenly between its subdomains. A peer answering for thousands of subdomains of its own domain only displaces its own policies; displacing the policies of other sites takes as many distinct domains as the policies it means to push out.

## The shared collection

The `HstsClientHandler` constructors that take no collection use `HstsDomainPolicyCollection.Default`, a shared instance for the whole process. Every handler using it observes the policies learned by the others. Create a dedicated `HstsDomainPolicyCollection` to isolate a client, and call `ClearLearnedPolicies()` to return a collection to the state it was constructed in — learned policies dropped, preload entries restored. That is also how to isolate tests that share `Default`.

`TryGetPolicy` reports the policy registered for one host without enumerating the collection:

<!-- ref:../../tests/Meziantou.Framework.Http.Hsts.Tests/HstsDomainPolicyCollectionTests.cs;region=HstsDomainPolicyCollection_TryGetPolicy;format=md-fenced-code-block;dedent=true -->
```csharp
if (policies.TryGetPolicy("github.com", out var policy))
{
    Assert.Equal("github.com", policy.Host);
    Assert.True(policy.IsPreloaded);
    Assert.True(policy.IncludeSubdomains);
}
```
<!-- endref -->

Enumerating the collection is a moment-in-time view that materializes the ~95,000 preloaded host names as it goes, and it does not yield them in any particular order, so prefer `MustUpgradeRequest` or `TryGetPolicy` to answer a question about one host.

## Redirects

The handler follows redirects itself, so every hop is checked against the policies. Without this, the inner handler would follow them below `HstsClientHandler` and a redirect to an HSTS host would be requested over HTTP:

<!-- ref:../../samples/Meziantou.Framework.Http.HstsSample/ReadmeExamples.cs;region=HstsClientHandler_Redirects;format=md-fenced-code-block;dedent=true -->
```csharp
// http://example.com/go redirects to http://github.com, which is in the preload list.
// The redirect is followed as https://github.com
using var response = await client.GetAsync("http://example.com/go");
```
<!-- endref -->

To avoid following redirects twice, the handler sets `AllowAutoRedirect` to `false` on the inner handler when it is a `SocketsHttpHandler` or an `HttpClientHandler` that would have followed them, and reuses its `MaxAutomaticRedirections`. **The inner handler you pass in is modified**, on the first request rather than in the constructor. Two consequences:

- An inner handler shared with another `HttpClient` stops following redirects for that client too.
- An inner handler that has already sent a request can no longer be reconfigured, and the first request through `HstsClientHandler` throws `InvalidOperationException`.

Pass `maxAutomaticRedirections` to take the redirects over without touching the inner handler. That is the way to add HSTS to a shared or already-used handler, and the only way to follow redirects when the inner handler is neither of the two recognized types (a `WinHttpHandler`, say, or a custom handler that resolves redirects itself):

<!-- ref:../../samples/Meziantou.Framework.Http.HstsSample/ReadmeExamples.cs;region=HstsClientHandler_MaxAutomaticRedirections;format=md-fenced-code-block;dedent=true -->
```csharp
var inner = new SocketsHttpHandler { AllowAutoRedirect = false };
using var client = new HttpClient(new HstsClientHandler(inner, policies, maxAutomaticRedirections: 50), disposeHandler: true);
```
<!-- endref -->

An inner handler already configured not to follow redirects is left untouched, and redirect responses are returned to the caller as before:

<!-- ref:../../samples/Meziantou.Framework.Http.HstsSample/ReadmeExamples.cs;region=HstsClientHandler_NoRedirects;format=md-fenced-code-block;dedent=true -->
```csharp
// HstsClientHandler does not follow redirects either: the 3xx response is returned as is
var inner = new SocketsHttpHandler { AllowAutoRedirect = false };
using var client = new HttpClient(new HstsClientHandler(inner, policies), disposeHandler: true);
```
<!-- endref -->

The rules match `SocketsHttpHandler`: a redirect from `https` or `wss` to `http` or `ws` is never followed, `300`, `301` and `302` turn a POST into a GET, `303` turns any method other than GET and HEAD into a GET, `307` and `308` keep the method and the body, the `Authorization` and `Proxy-Authorization` headers are cleared, and the fragment of the original request carries over to a `Location` that has none. A `Location` that does not give a valid request URI (it does not resolve, its host is empty, or IDNA cannot convert its host to ASCII) is not followed: the redirect response is returned.

### Redirects and credentials

When the inner `SocketsHttpHandler` or `HttpClientHandler` has `Credentials` that are not a `CredentialCache`, or `UseDefaultCredentials` set, it answers the authentication challenge of any host with them. So `HstsClientHandler` does not follow a redirect to another origin (scheme, host and port): it returns the redirect response. A redirect to the same origin is followed. `SocketsHttpHandler` follows such redirects without the credentials when it follows them itself, but nothing lets `HstsClientHandler` turn them off for one request.

A `CredentialCache` ties each credential to a URI prefix, so the redirects are followed and the inner handler only answers the challenges of the URIs it lists:

<!-- ref:../../samples/Meziantou.Framework.Http.HstsSample/ReadmeExamples.cs;region=HstsClientHandler_CredentialCache;format=md-fenced-code-block;dedent=true -->
```csharp
// The inner handler only answers the challenges of the URIs under https://intranet.example.com/,
// so HstsClientHandler follows the redirects to other origins too
var credentials = new CredentialCache
{
    { new Uri("https://intranet.example.com/"), "Negotiate", CredentialCache.DefaultNetworkCredentials },
};
var inner = new SocketsHttpHandler { Credentials = credentials };
using var client = new HttpClient(new HstsClientHandler(inner, policies), disposeHandler: true);
```
<!-- endref -->

`HstsClientHandler` cannot see the credentials of an inner handler of another type. With `maxAutomaticRedirections`, it follows the redirects to every origin, and such a handler answers the challenges of the redirect targets with its credentials.

## Dependency injection

`AddHttpMessageHandler` requires a handler whose `InnerHandler` is unset, which the constructors that take no inner handler provide:

<!-- ref:../../tests/Meziantou.Framework.Http.Hsts.Tests/HstsClientHandlerTests.cs;region=HstsClientHandler_DependencyInjection;format=md-fenced-code-block;dedent=true -->
```csharp
services.AddTransient(_ => new HstsClientHandler(policies));
services.AddHttpClient("api")
        .AddHttpMessageHandler<HstsClientHandler>()
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler());
```
<!-- endref -->

The primary handler the factory creates belongs to that pipeline, so the take-over described above reconfigures it on the first request without affecting anything else. Configure it not to follow redirects only if the client must not follow them at all.

## Dropping the preload list

The preload list holds about 95,000 host names. It is stored in a compact form that is searched where it lies in the assembly, without being decompressed or copied, and shared between every collection, so it costs roughly 130 KB of managed memory and a few milliseconds, paid once per process and only when something asks for it. `new HstsDomainPolicyCollection(includePreloadDomains: false)` skips it for one collection.

An application that never wants it can turn it off process-wide with a feature switch, which also keeps `HstsDomainPolicyCollection.Default` from loading it:

```xml
<ItemGroup>
  <RuntimeHostConfigurationOption Include="Meziantou.Framework.Http.Hsts.IncludePreloadList" Value="false" Trim="true" />
</ItemGroup>
```

With `Trim="true"`, a trimmed application also drops the code that loads the list and the list itself (about 520 KB). An application that is not trimmed keeps the list in the assembly; the switch only stops it being read.
