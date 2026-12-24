---
title: Missing and null values
description: How the model represents the missing fields, the explicit nulls, and the values that do not follow the format.
---

The HAR format defines which fields are required, but the tools that produce archives do not always follow it: an archive can hold an explicit `null` for any field. So that those archives still parse, every property of the model that holds a string, a list or an object is nullable, and it is up to you to decide what an absent value means.

A field that is missing from the JSON and a field that is `null` are read differently:

<!-- ref:../../tests/Meziantou.Framework.HttpArchive.Tests/HarDocumentTests.cs;region=HarDocument_Nullability;format=md-fenced-code-block;dedent=true -->
```csharp
var document = HarDocument.Parse("""
    {
      "log": {
        "entries": [
          { "request": { "method": "GET", "url": "https://example.com/", "headers": null } },
          { "request": null }
        ]
      }
    }
    """);

var entries = document.Log!.Entries!;

// A missing property keeps its default value
Assert.Equal("", entries[0].Request!.HttpVersion);
Assert.Empty(entries[0].Request!.Cookies!);

// An explicit null is kept as null
Assert.Null(entries[0].Request!.Headers);
Assert.Null(entries[1].Request);
```
<!-- endref -->

- A missing field keeps the default value of the property: `""` for most strings, an empty list for the collections, an empty object for [HarEntry.Request](cref:Meziantou.Framework.HttpArchive.HarEntry.Request), [Response](cref:Meziantou.Framework.HttpArchive.HarEntry.Response), [Cache](cref:Meziantou.Framework.HttpArchive.HarEntry.Cache) and [Timings](cref:Meziantou.Framework.HttpArchive.HarEntry.Timings), `1.2` for [HarLog.Version](cref:Meziantou.Framework.HttpArchive.HarLog.Version).
- An explicit `null` gives `null`, even for a collection or an object. The required numbers and dates are not nullable: see below.
- A `null` in a list, such as `"headers": [null]`, is kept in the list. The conversions to HTTP messages skip it.
- The optional fields of the format, such as `Comment`, [PostData](cref:Meziantou.Framework.HttpArchive.HarRequest.PostData) or [HarLog.Pages](cref:Meziantou.Framework.HttpArchive.HarLog.Pages), are `null` when they are missing.

## Numbers and dates

The required numbers and dates of the format are not nullable. An explicit `null` gives them a value:

| Field | Value of a `null` |
| --- | --- |
| Sizes: `headersSize`, `bodySize`, `content.size` | `-1`, which means unknown |
| Timings: `time`, `timings.send`, `timings.wait`, `timings.receive` | `-1`, which means unknown |
| `status`, `hitCount` | `0` |
| Dates: `startedDateTime`, `lastAccess` | `default(DateTimeOffset)` |
| Optional numbers and dates: `compression`, `blocked`, `dns`, `connect`, `ssl`, `onContentLoad`, `onLoad`, `expires` | `null` |

<!-- ref:../../tests/Meziantou.Framework.HttpArchive.Tests/HarDocumentTests.cs;region=HarDocument_NullNumbers;format=md-fenced-code-block;dedent=true -->
```csharp
var document = HarDocument.Parse("""
    {
      "log": {
        "entries": [
          {
            "startedDateTime": null,
            "time": null,
            "request": { "method": "GET", "url": "https://example.com/", "bodySize": null },
            "response": { "status": null, "cookies": [{ "name": "id", "value": "1", "expires": "Session" }] },
            "timings": { "dns": null, "send": null }
          }
        ]
      }
    }
    """);

var entry = Assert.Single(document.Log!.Entries!);

// -1 is the value the format uses for the unknown sizes and timings
Assert.Equal(-1, entry.Time);
Assert.Equal(-1, entry.Request!.BodySize);
Assert.Equal(-1, entry.Timings!.Send);

// The other numbers and dates get their default value
Assert.Equal(0, entry.Response!.Status);
Assert.Equal(default, entry.StartedDateTime);

// The optional numbers are null, and so is an expiration that is not a date
Assert.Null(entry.Timings.Dns);
Assert.Null(entry.Response.Cookies![0].Expires);
```
<!-- endref -->

- A missing number is `0`, and a missing optional one is `null`.
- An integer can have a decimal part, such as `1.0`. A number that is not an integer, such as `1.5` for a size, throws a `JsonException`.
- The expiration of a cookie or of a cache entry can also be an HTTP date, such as `Wed, 21 Oct 2026 07:28:00 GMT`. A value that is not a date, such as an empty string or `Session`, gives `null`, and is not written back.

## Use the values

When you read an archive you did not create, check for `null` with `?.` and `??`, as the examples of this documentation do. When you write an archive, a `null` property is left out of the JSON.

[ToHttpRequestMessage](cref:Meziantou.Framework.HttpArchive.HarEntryExtensions.ToHttpRequestMessage) and [ToHttpResponseMessage](cref:Meziantou.Framework.HttpArchive.HarEntryExtensions.ToHttpResponseMessage) accept these values: `null` headers, cookies or MIME types give a message without them. They throw an `InvalidOperationException` when the entry has no request or no response, or when the method or the URL of the request is `null`. A request also needs a method and an absolute URL: an empty or blank method, or a URL that `Uri` cannot parse, throws like `new HttpMethod` and `new Uri` do. See [Converting entries](05-ConvertingEntries.md).
