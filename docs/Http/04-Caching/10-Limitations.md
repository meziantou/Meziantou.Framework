---
title: Limitations
description: What the HTTP cache does not do - synchronous requests, streaming the stored responses, seeing the headers added by inner handlers, storing partial content and coalescing across handlers.
---

## No synchronous requests

[IHttpCacheStore](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore) is asynchronous, so there is no synchronous path through the cache. `HttpClient.Send` throws a `NotSupportedException` rather than sending the request to the server without caching it. Use `SendAsync`, `GetAsync`, `PostAsync` and the other asynchronous methods.

## Responses are read before they are returned

The cache reads the body of a response it can store before it returns the response, even with `HttpCompletionOption.ResponseHeadersRead`: the caller gets the headers once the body is complete, or once it exceeds [MaximumResponseSize](cref:Meziantou.Framework.Http.Caching.HttpCachingOptions.MaximumResponseSize).

A response that cannot be stored is returned as soon as its headers arrive, and the caller reads it from the server. This is the case of `text/event-stream` and `multipart/x-mixed-replace` responses, and of the responses that have nothing to make them reusable (no lifetime, no validator, no `stale-if-error`). For another response that the server sends slowly, such as a long poll with an `ETag`, use one of these:

- `Cache-Control: no-store` in the response, or in the request.
- An `HttpClient` without the cache.

[ShouldCacheResponse](cref:Meziantou.Framework.Http.Caching.HttpCachingOptions.ShouldCacheResponse) is called before the body is read, so returning `false` also returns the response at once.

## Only the headers of the request message are visible

The cache sees the `HttpRequestMessage` as it receives it. It does not know the headers that an inner handler adds, such as the cookies of a `CookieContainer`, the credentials of a `SocketsHttpHandler`, or an API key. Two requests that only differ by such a header are the same request for the cache.

The responses that vary on `Cookie`, `Authorization` or `Proxy-Authorization` are not stored in that case (see [Vary and No-Vary-Search](05-VaryAndNoVarySearch.md#credentials-the-cache-does-not-see)), but a server that does not send the `Vary` header, or that varies on a header of its own, cannot be detected. Put the handler that adds the header before the cache, so that the cache receives it, or use one cache per user.

## Partial responses are not stored

Range requests are answered from stored complete responses (see [Request directives](06-RequestDirectives.md#range-requests)), but `206 Partial Content` responses are never stored, nor combined into a complete response. A range request that the cache cannot answer goes to the server every time.

## Coalescing is per handler

[CoalesceRequests](cref:Meziantou.Framework.Http.Caching.HttpCachingOptions.CoalesceRequests) only coalesces the requests that go through the same [HttpCachingDelegateHandler](cref:Meziantou.Framework.Http.Caching.HttpCachingDelegateHandler). Handlers that share a store, in other processes for instance, still send their own requests. See [Options](09-Options.md#coalesce-concurrent-requests).

## Only GET and HEAD

Only the responses to `GET` and `HEAD` requests are stored. The responses to `POST` requests are never stored, even when they have explicit freshness information. A `GET` request with a content is not answered from the cache, and its response is not stored.
