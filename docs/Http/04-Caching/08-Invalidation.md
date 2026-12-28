---
title: Invalidation
description: How POST, PUT, DELETE and PATCH requests remove the stored responses of the resources they change.
---

A request that can change a resource removes the responses stored for it, so the next `GET` reads the new version from the server:

<!-- ref:../../../tests/Meziantou.Framework.Http.Caching.Tests/UnsafeMethodInvalidationTests.cs;region=HttpCaching_Invalidation;format=md-fenced-code-block;dedent=true -->
```csharp
// The server answers with Cache-Control: max-age=3600
Assert.Equal("before", await httpClient.GetStringAsync("https://example.com/items/1"));

// A successful DELETE removes the stored responses of https://example.com/items/1
using var deleteResponse = await httpClient.DeleteAsync("https://example.com/items/1");
Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

// The next GET is sent to the server
Assert.Equal("after", await httpClient.GetStringAsync("https://example.com/items/1"));
```
<!-- endref -->

`httpClient` is an `HttpClient` with a caching handler.

## Which requests invalidate

- Every method other than `GET`, `HEAD`, `OPTIONS` and `TRACE` invalidates: `POST`, `PUT`, `DELETE`, `PATCH`, and the methods of your own.
- Only when the server answers with a status code from `200` to `399`. An error response leaves the stored responses in place.
- These requests are never answered from the cache, and their responses are not stored.

## What is removed

- The stored `GET` and `HEAD` responses of the request URL. When the inner handler follows a redirection that keeps the method (`307` or `308`), those of the URL it redirects to as well.
- The stored responses of the URLs in the `Location` and `Content-Location` headers of the response, when they have the same origin (scheme, host and port) as the request: a server cannot evict the responses of another one.
- The responses stored with `No-Vary-Search` for the same paths, whatever their query (see [Vary and No-Vary-Search](05-VaryAndNoVarySearch.md#no-vary-search)).

Every variant of these URLs is removed, whatever their `Vary` headers. When the request sets a `Host` header, only the responses stored for that host are removed.

The responses are removed even when the caller cancels the request after the server answered: the server has applied the change by then. The canceled request does not wait for the store.

The cache only sees the requests sent through it. A resource changed by another client, or by another `HttpClient`, is only refreshed when its stored response becomes stale.

## Requests in progress

A `GET` or `HEAD` request sent before the invalidation can complete after it, with a response the server generated before the change. The cache returns that response to its caller, but does not store it, so the next request reads the new version from the server. The same applies to a revalidation: the stored response is not written back.

The cache remembers the invalidations until the requests that were in progress complete. When there are more than about 2,500 of them, for instance because a server does not answer a request while the application sends many others, the cache forgets them, and does not store the responses of the requests in progress, whatever their URL.

This works across the handlers of the process that use the same [IHttpCacheStore](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore) instance, such as the ones `IHttpClientFactory` creates. It does not work across processes, nor across different instances of a store that use the same database.
