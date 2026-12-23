---
title: Default no-cache header
description: Make responses non-cacheable unless they set their own Cache-Control header, and place the middleware correctly.
---

[UseNoCache](cref:Meziantou.AspNetCore.NoCacheApplicationBuilderExtensions.UseNoCache) adds `Cache-Control: no-cache,no-store,must-revalidate` to the responses that do not define `Cache-Control`:

<!-- ref:../../../samples/Meziantou.AspNetCore.Samples/AspNetCoreExamples.cs;region=NoCacheMiddleware_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.UseNoCache();

app.MapGet("/", static () => "Hello World!");

app.Run();
```
<!-- endref -->

Without a `Cache-Control` header, browsers and proxies may decide on their own to cache a response (heuristic caching), and a user can see an outdated page or API result. With this middleware, caching is something an endpoint opts into.

## Behavior

- A response that sets its own `Cache-Control` is never modified. An empty value counts as not set.
- When the response has already started, the header is left alone rather than failing the request.
- `no-store` prevents the browsers, the proxies, a CDN and `UseResponseCaching` from keeping the response. It does **not** prevent `UseOutputCache` from storing it: see below.

To let the browsers and the proxies cache an endpoint, set the header in the endpoint, for instance with `context.Response.Headers.CacheControl = "public, max-age=3600"`, or with the `[ResponseCache]` attribute of the controllers and the Razor pages, which sets it.

## Output caching

The output caching middleware (`UseOutputCache`) is controlled by the server only: it ignores the `Cache-Control` header of the response, and does not set it. A response stored by an output cache policy is served to the next clients, even if it has `Cache-Control: no-store`. [UseNoCache](cref:Meziantou.AspNetCore.NoCacheApplicationBuilderExtensions.UseNoCache) does not protect a response that contains the data of a user from a policy that stores it. Exclude the endpoint from the policy:

<!-- ref:../../../tests/Meziantou.AspNetCore.Tests/NoCacheMiddlewareTests.cs;region=NoCacheMiddleware_OutputCache;format=md-fenced-code-block;dedent=true -->
```csharp
app.UseNoCache();
app.UseOutputCache();

// Cached on the server, although the response has "Cache-Control: no-store"
app.MapGet("/public", () => "public " + ++publicCount).CacheOutput();

// Never cached
app.MapGet("/user", () => "user " + ++userCount).CacheOutput(policy => policy.NoCache());
```
<!-- endref -->

## Placement

Register [UseNoCache](cref:Meziantou.AspNetCore.NoCacheApplicationBuilderExtensions.UseNoCache) **after** the middleware that serve cacheable content, such as `UseStaticFiles`. The static file middleware sets `ETag` and `Last-Modified` but no `Cache-Control`: when [UseNoCache](cref:Meziantou.AspNetCore.NoCacheApplicationBuilderExtensions.UseNoCache) runs first, every static file becomes non-cacheable.
