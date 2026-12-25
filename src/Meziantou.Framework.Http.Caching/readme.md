# Meziantou.Framework.Http.Caching

An HTTP caching implementation for `HttpClient` that follows [RFC 7234 (HTTP Caching)](https://www.rfc-editor.org/rfc/rfc7234.html), since obsoleted by [RFC 9111](https://www.rfc-editor.org/rfc/rfc9111.html), together with [RFC 8246 (Immutable directive)](https://www.rfc-editor.org/rfc/rfc8246.html), [RFC 5861 (stale-if-error)](https://www.rfc-editor.org/rfc/rfc5861.html), and [No-Vary-Search](https://httpwg.org/http-extensions/draft-ietf-httpbis-no-vary-search.html).

By default, this is a **private** cache: it is attached to a single `HttpClient` and its entries are not shared between
users. Responses to requests carrying an `Authorization` header are stored like any other, which is what RFC 9111
Section 3.5 allows for a private cache. Do not share a private cache between users. Set `HttpCachingOptions.IsSharedCache`
to follow the rules of a shared cache instead (`private`, `s-maxage`, `proxy-revalidate`, `Authorization`).

## What is it?

`Meziantou.Framework.Http.Caching` provides a `HttpCachingDelegateHandler` that intercepts HTTP requests and caches responses according to standard HTTP caching rules. It automatically handles cache storage, validation, freshness calculation, and cache invalidation, reducing network traffic and improving application performance.

## Features

- ✅ **RFC 7234 Compliant**: Fully implements HTTP caching specifications
- ✅ **RFC 8246 Immutable**: Supports the `immutable` directive to prevent unnecessary revalidation
- ✅ **Cache-Control Directives**: Supports `max-age`, `no-cache`, `no-store`, `must-revalidate`, `max-stale`, `min-fresh`, `only-if-cached`
- ✅ **Conditional Requests**: Automatic validation using `ETag` and `Last-Modified` headers
- ✅ **Vary Support**: Caches multiple variants based on request headers (e.g., `Accept-Language`, `Accept-Encoding`)
- ✅ **No-Vary-Search**: Reuses a cached response for URLs that only differ by query parameters the server declares irrelevant
- ✅ **Cache Invalidation**: Automatically invalidates cache entries on unsafe methods (POST, PUT, DELETE, PATCH)
- ✅ **Pragma Support**: Handles `Pragma: no-cache` for HTTP/1.0 backward compatibility
- ✅ **Range Requests**: Serves byte ranges (`206`, `multipart/byteranges`, `416`) from stored complete responses, and evaluates `If-Range`
- ✅ **Shared Cache Mode**: Optionally follows the RFC 9111 rules of shared caches (`s-maxage`, `proxy-revalidate`, `private`, `Authorization`)
- ✅ **Request Coalescing**: Optionally sends a single request to the server for concurrent requests for the same URL
- ✅ **Thread-Safe**: Designed for concurrent access across multiple threads
- ✅ **Testable**: Supports custom `TimeProvider` for deterministic testing
- ✅ **Pluggable Persistence**: Supports in-memory persistence and custom stores
- ✅ **Bounded**: Responses whose `Content-Length` exceeds `MaximumResponseSize` are never buffered

## Installation

```bash
dotnet add package Meziantou.Framework.Http.Caching
```

For the in-memory samples below, also install:

```bash
dotnet add package Meziantou.Framework.Http.Caching.InMemory
```

## Usage

### Basic Usage

`HttpCachingDelegateHandler` is in the `Meziantou.Framework.Http.Caching` namespace, and `InMemoryHttpCacheStore` in the
`Meziantou.Framework.Http.Caching.InMemory` namespace.

<!-- ref:../../samples/Meziantou.Framework.Http.Samples/HttpCachingExamples.cs;region=HttpCachingDelegateHandler_BasicUsage;format=md-fenced-code-block;dedent=true -->
```csharp
// Create the caching handler
var cacheStore = new InMemoryHttpCacheStore();
var cachingHandler = new HttpCachingDelegateHandler(cacheStore);

// Create HttpClient with the caching handler
using var httpClient = new HttpClient(cachingHandler);

// Make requests - responses will be cached automatically
var response1 = await httpClient.GetAsync("https://api.example.com/data");
var response2 = await httpClient.GetAsync("https://api.example.com/data"); // Served from cache
```
<!-- endref -->

### With Custom Inner Handler

<!-- ref:../../samples/Meziantou.Framework.Http.Samples/HttpCachingExamples.cs;region=HttpCachingDelegateHandler_CustomInnerHandler;format=md-fenced-code-block;dedent=true -->
```csharp
var innerHandler = new HttpClientHandler();
var cacheStore = new InMemoryHttpCacheStore();
var cachingHandler = new HttpCachingDelegateHandler(innerHandler, cacheStore);

using var httpClient = new HttpClient(cachingHandler);
var response = await httpClient.GetAsync("https://api.example.com/data");
```
<!-- endref -->

### With Dependency Injection

<!-- ref:../../tests/Meziantou.Framework.Http.Caching.Tests/PersistenceProvidersTests.cs;region=HttpCachingDelegateHandler_DependencyInjection;format=md-fenced-code-block;dedent=true -->
```csharp
services.AddSingleton<IHttpCacheStore, InMemoryHttpCacheStore>();
services.AddTransient<HttpCachingDelegateHandler>();

services.AddHttpClient("MyApi")
    .AddHttpMessageHandler<HttpCachingDelegateHandler>();
```
<!-- endref -->

### With Persistent Cache Storage

Pass an `IHttpCacheStore` to `HttpCachingDelegateHandler` to choose where cache entries are stored.

To use `InMemoryHttpCacheStore` with `SaveToFileAsync` / `LoadFromFileAsync`, install:

```bash
dotnet add package Meziantou.Framework.Http.Caching.InMemory
```

To use `SqliteHttpCacheStore`, install:

```bash
dotnet add package Meziantou.Framework.Http.Caching.Sqlite
```

To use `RedisHttpCacheStore`, install:

```bash
dotnet add package Meziantou.Framework.Http.Caching.Redis
```

<!-- ref:../../samples/Meziantou.Framework.Http.Samples/HttpCachingExamples.cs;region=HttpCachingDelegateHandler_PersistentCacheStorage;format=md-fenced-code-block;dedent=true -->
```csharp
var cacheStore = new InMemoryHttpCacheStore();
await cacheStore.LoadFromFileAsync(Path.Combine(AppContext.BaseDirectory, "http-cache.json"));

var options = new HttpCachingOptions
{
    MaximumResponseSize = 5 * 1024 * 1024,
};

var cachingHandler = new HttpCachingDelegateHandler(cacheStore, options);
using var httpClient = new HttpClient(cachingHandler);

// Persist cache to disk when needed
await cacheStore.SaveToFileAsync(Path.Combine(AppContext.BaseDirectory, "http-cache.json"));
```
<!-- endref -->

You can also provide your own implementation of `IHttpCacheStore` if you need a custom storage backend.

### With Custom TimeProvider (for testing)

`FakeTimeProvider` comes from the `Microsoft.Extensions.TimeProvider.Testing` package (`Microsoft.Extensions.Time.Testing` namespace).

<!-- ref:../../samples/Meziantou.Framework.Http.Samples/HttpCachingExamples.cs;region=HttpCachingDelegateHandler_CustomTimeProvider;format=md-fenced-code-block;dedent=true -->
```csharp
var fakeTimeProvider = new FakeTimeProvider();
var cacheStore = new InMemoryHttpCacheStore();
var options = new HttpCachingOptions
{
    TimeProvider = fakeTimeProvider,
};
var cachingHandler = new HttpCachingDelegateHandler(cacheStore, options);

using var httpClient = new HttpClient(cachingHandler);

// Make a request
var response1 = await httpClient.GetAsync("https://api.example.com/data");

// Advance time
fakeTimeProvider.Advance(TimeSpan.FromMinutes(5));

// Make another request (cache freshness is evaluated with the fake time)
var response2 = await httpClient.GetAsync("https://api.example.com/data");
```
<!-- endref -->

## How It Works

### Caching Behavior

The handler follows these rules when processing requests:

1. **Only GET and HEAD requests are cached** (per RFC 7234 Section 4), each under its own cache key, so a stored `HEAD` response is never served for a `GET`
1. **Requests with a content** do not use the cache: the content is not part of the cache key
1. **Requests that carry their own validators** (`If-None-Match`, `If-Modified-Since`, `If-Match`, `If-Unmodified-Since`) are forwarded to the origin unchanged, so the caller receives the `304` or `200` it asked for, unless they have `only-if-cached`
1. **Range requests are answered from stored complete responses** (`If-Range` is evaluated against them); when nothing is stored they are forwarded to the origin, and `206 Partial Content` responses are never stored
2. **Checks request directives** like `no-store`, `no-cache`, `max-age`, `min-fresh`, `max-stale`, `only-if-cached`
3. **Evaluates cache freshness** using `Cache-Control: max-age` and `Expires` headers (and `s-maxage` in shared cache mode)
4. **Validates stale entries** using conditional requests with `If-None-Match` (ETag) or `If-Modified-Since`
5. **Handles 304 Not Modified** responses by updating and serving the cached entry
6. **Stores new responses** according to caching rules, when they can be used again (they have a lifetime, a validator or `stale-if-error`). The body of such a response is read before the response is returned. The other ones, such as `text/event-stream` responses, are streamed to the caller

### Cache Invalidation

Unsafe HTTP methods (POST, PUT, DELETE, PATCH) automatically invalidate cache entries for:
- The request URI
- The URI in the `Location` header, when it has the same origin (scheme, host and port)
- The URI in the `Content-Location` header, when it has the same origin

A response to a request sent before the invalidation is not stored, as it may be older than the change.

### Vary Header Support

The cache differentiates responses based on headers specified in the `Vary` response header:

<!-- ref:../../tests/Meziantou.Framework.Http.Caching.Tests/VaryHeaderTests.cs;region=HttpCachingDelegateHandler_Vary;format=md-fenced-code-block;dedent=true -->
```csharp
// Server responds with:
// Cache-Control: max-age=3600
// Vary: Accept-Language

using var request1 = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
request1.Headers.Add("Accept-Language", "en-US");
using var response1 = await httpClient.SendAsync(request1); // Caches with Accept-Language=en-US

using var request2 = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
request2.Headers.Add("Accept-Language", "fr-FR");
using var response2 = await httpClient.SendAsync(request2); // Fetches new response and caches separately
Assert.Null(response2.Headers.Age); // The cache adds the Age header only to the responses it serves
```
<!-- endref -->

The cache only sees the headers of the `HttpRequestMessage`, not the ones an inner handler adds, such as the cookies of a `CookieContainer`. A response that varies on `Cookie`, `Authorization` or `Proxy-Authorization` is not stored when the message does not have that header, unless `HttpCachingOptions.AllowVaryOnAbsentCredentials` is set.

### No-Vary-Search Support

By default, two URLs that differ by a single query parameter are two different cache entries. A server can use the [`No-Vary-Search`](https://httpwg.org/http-extensions/draft-ietf-httpbis-no-vary-search.html) response header to declare which query parameters do *not* change the response, so a single entry can answer all of them:

<!-- ref:../../tests/Meziantou.Framework.Http.Caching.Tests/NoVarySearchTests.cs;region=HttpCachingDelegateHandler_NoVarySearch;format=md-fenced-code-block;dedent=true -->
```csharp
// Server responds with:
// Cache-Control: max-age=3600
// No-Vary-Search: params=("utm_source")

using var response1 = await httpClient.GetAsync("https://api.example.com/data?utm_source=newsletter");
using var response2 = await httpClient.GetAsync("https://api.example.com/data?utm_source=twitter"); // Served from cache
using var response3 = await httpClient.GetAsync("https://api.example.com/data"); // Served from cache
Assert.NotNull(response2.Headers.Age); // The cache adds the Age header to the responses it serves
Assert.NotNull(response3.Headers.Age);
```
<!-- endref -->

The header is a structured field dictionary with three entries:

| Value | Meaning |
|-------|---------|
| `key-order` | Only the order of the query parameters is irrelevant |
| `params=("a" "b")` | The listed parameters are irrelevant; every other one still separates entries |
| `except=("a" "b")` | Only the listed parameters are relevant; every other one is ignored |
| `params, except=("a" "b")` | The spelling of `except` [documented by MDN](https://developer.mozilla.org/en-US/docs/Web/HTTP/Reference/Headers/No-Vary-Search), and implemented by browsers. It has the same meaning as `except` alone |
| `except=()` | Every query parameter is irrelevant |

The entries can be combined: `No-Vary-Search: key-order, params=("utm_source")`.

Queries are compared after being parsed as `application/x-www-form-urlencoded`, so `?a=x`, `?%61=%78`, and `?a=x&&&` are the same query. A malformed or unrecognized header value is ignored, and the URLs are compared exactly, as if the header was absent.

`No-Vary-Search` works alongside `Vary`: a request must match both the variation config and the `Vary` headers to reuse an entry. An unsafe method (`POST`, `PUT`, …) invalidates every entry stored for the target path, including the ones that only match modulo their variation config.

### Immutable Directive (RFC 8246)

The `immutable` directive indicates that the response body will not change over time. When a response has `Cache-Control: immutable` and is still fresh, the cache will NOT perform conditional revalidation even if the client sends `Cache-Control: no-cache` (a response that has `no-cache` itself is always revalidated):

<!-- ref:../../tests/Meziantou.Framework.Http.Caching.Tests/AdvancedCachingTests.cs;region=HttpCachingDelegateHandler_Immutable;format=md-fenced-code-block;dedent=true -->
```csharp
// Server responds with:
// Cache-Control: max-age=31536000, immutable
// ETag: "abc123"

// First request fetches from origin
using var response1 = await httpClient.GetAsync("https://cdn.example.com/script.js");

// Second request with no-cache still uses cached version (because immutable + fresh)
using var request2 = new HttpRequestMessage(HttpMethod.Get, "https://cdn.example.com/script.js");
request2.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
using var response2 = await httpClient.SendAsync(request2); // Served from cache, no revalidation
Assert.NotNull(response2.Headers.Age);
```
<!-- endref -->

This is particularly useful for versioned resources (e.g., `/assets/script.v123.js`) that never change once published.

## Supported HTTP Headers

### Request Headers

| Header | Directive | Description |
|--------|-----------|-------------|
| `Cache-Control` | `no-store` | Prevents caching the response |
| | `no-cache` | Forces validation before using cached response (unless response is `immutable` and fresh) |
| | `max-age=<seconds>` | Maximum age for cached response |
| | `min-fresh=<seconds>` | Requires response to be fresh for at least this duration |
| | `max-stale[=<seconds>]` | Accepts stale responses (optionally up to specified staleness) |
| | `only-if-cached` | Returns cached response (or 304 when the preconditions of the request match it) or 504 Gateway Timeout |
| `Pragma` | `no-cache` | HTTP/1.0 compatibility (equivalent to `Cache-Control: no-cache`) |
| `If-None-Match` | `<etag>` | Used for conditional validation |
| `If-Modified-Since` | `<date>` | Used for conditional validation |

### Response Headers

| Header | Directive | Description |
|--------|-----------|-------------|
| `Cache-Control` | `max-age=<seconds>` | How long the response is fresh |
| | `no-cache` | Requires validation before reuse, even when the response is `immutable` |
| | `no-store` | Must not be cached |
| | `must-revalidate` | Must validate when stale |
| | `immutable` | Response will never change; prevents conditional revalidation when fresh (RFC 8246) |
| `Expires` | `<date>` | Expiration date (fallback if `max-age` not present) |
| `ETag` | `<value>` | Entity tag for conditional requests |
| `Last-Modified` | `<date>` | Last modification date for conditional requests |
| | `stale-if-error=<seconds>` | Serve the stale response when the origin cannot be reached or answers with 500, 502, 503 or 504 (RFC 5861) |
| `Vary` | `<headers>` | Headers that affect response variant |
| `No-Vary-Search` | `key-order`, `params`, `except` | Query parameters that do not affect the response |
| `Age` | `<seconds>` | Age of cached response (added when serving from cache) |

## Cache Store Failures

A failing `IHttpCacheStore` never fails the request. A lookup that throws is treated as a cache miss, and a write
that throws is skipped, so a Redis outage or a locked SQLite file degrades to *no caching* rather than to a broken
`HttpClient`. Set `OnStoreError` to observe those failures:

<!-- ref:../../tests/Meziantou.Framework.Http.Caching.Tests/StoreFailureTests.cs;region=HttpCachingOptions_OnStoreError;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new HttpCachingOptions
{
    OnStoreError = ex => logger.LogWarning(ex, "HTTP cache store failure"),
};
```
<!-- endref -->

A cancellation requested by the caller is not a store failure and still propagates. Neither is an origin that fails before the end of its response: the caller gets that error when it reads the response.

## Synchronous Requests

`HttpClient.Send` is not supported: `IHttpCacheStore` is asynchronous, so there is no synchronous path through
the cache, and `HttpCachingDelegateHandler` throws `NotSupportedException` rather than quietly forwarding the
request to the origin without caching it. Use `SendAsync`, or one of the `GetAsync`/`PostAsync` overloads.

## Thread Safety

The `HttpCachingDelegateHandler` is thread-safe and can be used concurrently across multiple threads.

By default, concurrent misses for the same URL each result in a request to the origin, and each stores its own response. The last one written wins. Set `HttpCachingOptions.CoalesceRequests` to send a single request to the origin instead.

## Examples

### Force Revalidation

<!-- ref:../../tests/Meziantou.Framework.Http.Caching.Tests/RequestValidationTests.cs;region=HttpCachingDelegateHandler_ForceRevalidation;format=md-fenced-code-block;dedent=true -->
```csharp
using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
using var response = await httpClient.SendAsync(request);
// Note: If the response has Cache-Control: immutable and is fresh, it will still be served from cache
```
<!-- endref -->

### Accept Stale Responses

<!-- ref:../../tests/Meziantou.Framework.Http.Caching.Tests/RequestValidationTests.cs;region=HttpCachingDelegateHandler_AcceptStaleResponses;format=md-fenced-code-block;dedent=true -->
```csharp
using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
request.Headers.CacheControl = new CacheControlHeaderValue
{
    MaxStale = true,
    MaxStaleLimit = TimeSpan.FromMinutes(5), // Accept up to 5 minutes stale
};
using var response = await httpClient.SendAsync(request);
```
<!-- endref -->

### Only Use Cache

<!-- ref:../../tests/Meziantou.Framework.Http.Caching.Tests/RequestValidationTests.cs;region=HttpCachingDelegateHandler_OnlyIfCached;format=md-fenced-code-block;dedent=true -->
```csharp
using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.example.com/data");
request.Headers.CacheControl = new CacheControlHeaderValue { OnlyIfCached = true };
using var response = await httpClient.SendAsync(request);
// Returns cached response or 504 Gateway Timeout
Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
```
<!-- endref -->

## Testing

The library includes comprehensive tests demonstrating various caching scenarios. See the test project for examples of:
- Cache-Control directive handling
- Conditional request validation
- Vary header support
- Cache invalidation
- Thread safety
- URL handling
- Immutable directive behavior

## License

This project is part of the [Meziantou.Framework](https://github.com/meziantou/Meziantou.Framework) library.
