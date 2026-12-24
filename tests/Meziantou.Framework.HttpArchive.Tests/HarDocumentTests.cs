using System.Security.Cryptography;
using System.Text.Json;

namespace Meziantou.Framework.HttpArchive.Tests;

public sealed class HarDocumentTests
{
    private const string MinimalHar = """
        {
            "log": {
                "version": "1.2",
                "creator": {
                    "name": "TestApp",
                    "version": "1.0"
                },
                "entries": []
            }
        }
        """;

    private const string CompleteHar = """
        {
            "log": {
                "version": "1.2",
                "creator": {
                    "name": "WebInspector",
                    "version": "537.36"
                },
                "browser": {
                    "name": "Chrome",
                    "version": "120.0"
                },
                "pages": [
                    {
                        "startedDateTime": "2024-01-15T10:00:00.000Z",
                        "id": "page_1",
                        "title": "Test Page",
                        "pageTimings": {
                            "onContentLoad": 1500,
                            "onLoad": 2500
                        }
                    }
                ],
                "entries": [
                    {
                        "pageref": "page_1",
                        "startedDateTime": "2024-01-15T10:00:00.500Z",
                        "time": 150.5,
                        "request": {
                            "method": "GET",
                            "url": "https://example.com/api/data",
                            "httpVersion": "HTTP/1.1",
                            "cookies": [
                                {
                                    "name": "session",
                                    "value": "abc123",
                                    "path": "/",
                                    "domain": "example.com",
                                    "httpOnly": true,
                                    "secure": true
                                }
                            ],
                            "headers": [
                                { "name": "Host", "value": "example.com" },
                                { "name": "Accept", "value": "application/json" }
                            ],
                            "queryString": [
                                { "name": "page", "value": "1" }
                            ],
                            "headersSize": 200,
                            "bodySize": 0
                        },
                        "response": {
                            "status": 200,
                            "statusText": "OK",
                            "httpVersion": "HTTP/1.1",
                            "cookies": [],
                            "headers": [
                                { "name": "Content-Type", "value": "application/json" }
                            ],
                            "content": {
                                "size": 42,
                                "compression": 0,
                                "mimeType": "application/json",
                                "text": "{\"key\":\"value\"}"
                            },
                            "redirectURL": "",
                            "headersSize": 150,
                            "bodySize": 42
                        },
                        "cache": {},
                        "timings": {
                            "blocked": 0.5,
                            "dns": 10.0,
                            "connect": 25.0,
                            "send": 1.0,
                            "wait": 100.0,
                            "receive": 14.0,
                            "ssl": 12.0
                        },
                        "serverIPAddress": "93.184.216.34",
                        "connection": "443"
                    }
                ]
            }
        }
        """;

    [Fact]
    public void ParseMinimalHar()
    {
        var doc = HarDocument.Parse(MinimalHar);

        Assert.Equal("1.2", doc.Log!.Version);
        Assert.Equal("TestApp", doc.Log!.Creator!.Name);
        Assert.Equal("1.0", doc.Log!.Creator!.Version);
        Assert.Null(doc.Log!.Browser);
        Assert.Null(doc.Log!.Pages);
        Assert.Empty(doc.Log!.Entries!);
    }

    [Fact]
    public void ParseCompleteHar()
    {
        var doc = HarDocument.Parse(CompleteHar);

        Assert.Equal("1.2", doc.Log!.Version);
        Assert.Equal("WebInspector", doc.Log!.Creator!.Name);
        Assert.Equal("Chrome", doc.Log!.Browser?.Name);
        Assert.Equal("120.0", doc.Log!.Browser?.Version);

        Assert.NotNull(doc.Log!.Pages);
        var page = Assert.Single(doc.Log!.Pages);
        Assert.Equal("page_1", page.Id);
        Assert.Equal("Test Page", page.Title);
        Assert.Equal(1500, page.PageTimings!.OnContentLoad);
        Assert.Equal(2500, page.PageTimings!.OnLoad);

        var entry = Assert.Single(doc.Log!.Entries!);
        Assert.Equal("page_1", entry.Pageref);
        Assert.Equal(150.5, entry.Time);
        Assert.Equal("93.184.216.34", entry.ServerIPAddress);
        Assert.Equal("443", entry.Connection);

        Assert.Equal("GET", entry.Request!.Method);
        Assert.Equal("https://example.com/api/data", entry.Request!.Url);
        Assert.Equal("HTTP/1.1", entry.Request!.HttpVersion);
        Assert.Equal(200, entry.Request!.HeadersSize);
        Assert.HasCount(2, entry.Request!.Headers!);
        var cookie = Assert.Single(entry.Request!.Cookies!);
        Assert.Equal("session", cookie.Name);
        Assert.Equal("abc123", cookie.Value);
        Assert.Equal("/", cookie.Path);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        var queryParam = Assert.Single(entry.Request!.QueryString!);
        Assert.Equal("page", queryParam.Name);
        Assert.Equal("1", queryParam.Value);

        Assert.Equal(200, entry.Response!.Status);
        Assert.Equal("OK", entry.Response!.StatusText);
        Assert.Equal(42, entry.Response!.Content!.Size);
        Assert.Equal(0, entry.Response!.Content!.Compression);
        Assert.Equal("application/json", entry.Response!.Content!.MimeType);
        Assert.Equal("{\"key\":\"value\"}", entry.Response!.Content!.Text);

        Assert.Equal(0.5, entry.Timings!.Blocked);
        Assert.Equal(10.0, entry.Timings!.Dns);
        Assert.Equal(25.0, entry.Timings!.Connect);
        Assert.Equal(1.0, entry.Timings!.Send);
        Assert.Equal(100.0, entry.Timings!.Wait);
        Assert.Equal(14.0, entry.Timings!.Receive);
        Assert.Equal(12.0, entry.Timings!.Ssl);
    }

    [Fact]
    public void RoundTrip()
    {
        var doc = HarDocument.Parse(CompleteHar);
        var json = doc.ToJsonString();
        var doc2 = HarDocument.Parse(json);

        Assert.Equal(doc.Log!.Version, doc2.Log!.Version);
        Assert.Equal(doc.Log!.Creator!.Name, doc2.Log!.Creator!.Name);
        Assert.Equal(doc.Log!.Browser?.Name, doc2.Log!.Browser?.Name);
        Assert.HasCount(doc.Log!.Entries!.Count, doc2.Log!.Entries!);

        var entry1 = doc.Log!.Entries![0];
        var entry2 = doc2.Log!.Entries![0];
        Assert.Equal(entry1.Request!.Url, entry2.Request!.Url);
        Assert.Equal(entry1.Response!.Status, entry2.Response!.Status);
        Assert.Equal(entry1.Response!.Content!.Text, entry2.Response!.Content!.Text);
        Assert.Equal(entry1.Timings!.Wait, entry2.Timings!.Wait);
    }

    [Fact]
    public async Task ReadmeExample_CreateAndWrite()
    {
        #region HarDocument_CreateAndWrite
        var document = new HarDocument
        {
            Log = new HarLog
            {
                Version = "1.2",
                Creator = new HarCreator
                {
                    Name = "MyTool",
                    Version = "1.0.0",
                },
                Entries =
                [
                    new HarEntry
                    {
                        StartedDateTime = DateTimeOffset.UtcNow,
                        Request = new HarRequest
                        {
                            Method = "GET",
                            Url = "https://example.com/api/data",
                        },
                        Response = new HarResponse
                        {
                            Status = 200,
                            StatusText = "OK",
                        },
                    },
                ],
            },
        };

        using var stream = new MemoryStream();
        await document.WriteToAsync(stream, indented: true);
        #endregion

        stream.Position = 0;
        var parsed = await HarDocument.ParseAsync(stream);
        Assert.Equal("MyTool", parsed.Log!.Creator!.Name);
        Assert.Equal("https://example.com/api/data", Assert.Single(parsed.Log.Entries!).Request!.Url);
    }

    [Fact]
    public void Documentation_Parse()
    {
        #region HarDocument_Parse
        var document = HarDocument.Parse("""
            {
              "log": {
                "version": "1.2",
                "creator": { "name": "MyTool", "version": "1.0" },
                "entries": [
                  {
                    "startedDateTime": "2026-01-15T10:00:00.000Z",
                    "time": 42.5,
                    "request": { "method": "GET", "url": "https://example.com/api/items" },
                    "response": { "status": 200, "statusText": "OK", "content": { "size": 2, "mimeType": "application/json", "text": "[]" } }
                  }
                ]
              }
            }
            """);

        var entry = Assert.Single(document.Log!.Entries!);
        Assert.Equal("GET", entry.Request!.Method);
        Assert.Equal("https://example.com/api/items", entry.Request.Url);
        Assert.Equal(200, entry.Response!.Status);
        Assert.Equal("[]", entry.Response.Content!.Text);
        Assert.Equal(42.5, entry.Time);
        #endregion
    }

    [Fact]
    public void Documentation_ToJsonString()
    {
        #region HarDocument_ToJsonString
        var document = new HarDocument();
        document.Log!.Creator = new HarCreator { Name = "MyTool", Version = "1.0" };
        document.Log.Entries!.Add(new HarEntry
        {
            StartedDateTime = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero),
            Request = new HarRequest { Method = "GET", Url = "https://example.com/" },
            Response = new HarResponse { Status = 204, StatusText = "No Content" },
        });

        var json = document.ToJsonString(indented: true);

        var copy = HarDocument.Parse(json);
        Assert.Equal("1.2", copy.Log!.Version);
        Assert.Equal(204, Assert.Single(copy.Log.Entries!).Response!.Status);
        #endregion
    }

    [Fact]
    public void Documentation_ExtensionData()
    {
        #region HarDocument_ExtensionData
        var document = HarDocument.Parse("""
            {
              "log": {
                "version": "1.2",
                "entries": [
                  { "_resourceType": "xhr", "request": { "method": "GET", "url": "https://example.com/" } }
                ]
              }
            }
            """);

        var entry = Assert.Single(document.Log!.Entries!);
        Assert.Equal("xhr", entry.ExtensionData!["_resourceType"].GetString());

        // Custom fields are written back
        Assert.Contains("\"_resourceType\":\"xhr\"", document.ToJsonString());
        #endregion
    }

    [Fact]
    public void Documentation_Nullability()
    {
        #region HarDocument_Nullability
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
        #endregion
    }

    [Fact]
    public void Documentation_RemoveCredentials()
    {
        var document = HarDocument.Parse(CompleteHar);

        #region HarDocument_RemoveCredentials
        string[] sensitiveHeaders = ["Authorization", "Cookie", "Set-Cookie"];
        foreach (var entry in document.Log?.Entries ?? [])
        {
            if (entry.Request is { } request)
            {
                request.Headers?.RemoveAll(header => sensitiveHeaders.Contains(header.Name, StringComparer.OrdinalIgnoreCase));
                request.Cookies?.Clear();
            }

            if (entry.Response is { } response)
            {
                response.Headers?.RemoveAll(header => sensitiveHeaders.Contains(header.Name, StringComparer.OrdinalIgnoreCase));
                response.Cookies?.Clear();
            }
        }
        #endregion

        var cleaned = Assert.Single(document.Log!.Entries!);
        Assert.Empty(cleaned.Request!.Cookies!);
        Assert.Equal(["Host", "Accept"], cleaned.Request.Headers!.Select(header => header.Name));
    }

    [Fact]
    public async Task ParseAsync_FromStream()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(CompleteHar));
        var doc = await HarDocument.ParseAsync(stream);

        Assert.Equal("1.2", doc.Log!.Version);
        Assert.Single(doc.Log!.Entries!);
    }

    [Fact]
    public void Parse_FromStream()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(CompleteHar));
        var doc = HarDocument.Parse(stream);

        Assert.Equal("1.2", doc.Log!.Version);
        Assert.Single(doc.Log!.Entries!);
    }

    [Fact]
    public void ToJsonString_Indented()
    {
        var doc = HarDocument.Parse(MinimalHar);
        var json = doc.ToJsonString(indented: true);

        Assert.Contains("\n", json);
        Assert.Contains("  ", json);
    }

    [Fact]
    public void ToJsonString_NotIndented()
    {
        var doc = HarDocument.Parse(MinimalHar);
        var json = doc.ToJsonString(indented: false);

        Assert.DoesNotContain("\n", json);
    }

    [Fact]
    public async Task WriteToAsync_Stream()
    {
        var doc = HarDocument.Parse(MinimalHar);
        using var stream = new MemoryStream();
        await doc.WriteToAsync(stream);
        stream.Position = 0;

        var doc2 = HarDocument.Parse(stream);
        Assert.Equal("1.2", doc2.Log!.Version);
        Assert.Equal("TestApp", doc2.Log!.Creator!.Name);
    }

    [Fact]
    public void WriteTo_Stream()
    {
        var doc = HarDocument.Parse(MinimalHar);
        using var stream = new MemoryStream();
        doc.WriteTo(stream);
        stream.Position = 0;

        var doc2 = HarDocument.Parse(stream);
        Assert.Equal("1.2", doc2.Log!.Version);
    }

    [Fact]
    public void NegativeOneTimingValues_Preserved()
    {
        const string Har = """
            {
                "log": {
                    "version": "1.2",
                    "creator": { "name": "test", "version": "1.0" },
                    "entries": [
                        {
                            "startedDateTime": "2024-01-15T10:00:00.000Z",
                            "time": 50,
                            "request": {
                                "method": "GET",
                                "url": "https://example.com",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "queryString": [],
                                "headersSize": -1,
                                "bodySize": -1
                            },
                            "response": {
                                "status": 200,
                                "statusText": "OK",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "content": { "size": 0, "mimeType": "text/html" },
                                "redirectURL": "",
                                "headersSize": -1,
                                "bodySize": -1
                            },
                            "cache": {},
                            "timings": {
                                "blocked": -1,
                                "dns": -1,
                                "connect": -1,
                                "send": 1,
                                "wait": 40,
                                "receive": 9,
                                "ssl": -1
                            }
                        }
                    ]
                }
            }
            """;

        var doc = HarDocument.Parse(Har);
        var timings = doc.Log!.Entries![0].Timings!;

        Assert.Equal(-1, timings.Blocked);
        Assert.Equal(-1, timings.Dns);
        Assert.Equal(-1, timings.Connect);
        Assert.Equal(1, timings.Send);
        Assert.Equal(40, timings.Wait);
        Assert.Equal(9, timings.Receive);
        Assert.Equal(-1, timings.Ssl);

        Assert.Equal(-1, doc.Log!.Entries![0].Request!.HeadersSize);
        Assert.Equal(-1, doc.Log!.Entries![0].Request!.BodySize);
    }

    [Fact]
    public void RedirectURL_Casing()
    {
        const string Har = """
            {
                "log": {
                    "version": "1.2",
                    "creator": { "name": "test", "version": "1.0" },
                    "entries": [
                        {
                            "startedDateTime": "2024-01-15T10:00:00.000Z",
                            "time": 50,
                            "request": {
                                "method": "GET",
                                "url": "https://example.com",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "queryString": [],
                                "headersSize": 0,
                                "bodySize": 0
                            },
                            "response": {
                                "status": 301,
                                "statusText": "Moved Permanently",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "content": { "size": 0, "mimeType": "" },
                                "redirectURL": "https://www.example.com",
                                "headersSize": 0,
                                "bodySize": 0
                            },
                            "cache": {},
                            "timings": {
                                "send": 1,
                                "wait": 40,
                                "receive": 9
                            }
                        }
                    ]
                }
            }
            """;

        var doc = HarDocument.Parse(Har);
        Assert.Equal("https://www.example.com", doc.Log!.Entries![0].Response!.RedirectUrl);

        var json = doc.ToJsonString();
        Assert.Contains("\"redirectURL\"", json);
    }

    [Fact]
    public void UnknownProperties_Preserved()
    {
        const string Har = """
            {
                "log": {
                    "version": "1.2",
                    "creator": { "name": "test", "version": "1.0" },
                    "entries": [
                        {
                            "startedDateTime": "2024-01-15T10:00:00.000Z",
                            "time": 50,
                            "_priority": "High",
                            "_resourceType": "xhr",
                            "request": {
                                "method": "GET",
                                "url": "https://example.com",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "queryString": [],
                                "headersSize": 0,
                                "bodySize": 0
                            },
                            "response": {
                                "status": 200,
                                "statusText": "OK",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "content": { "size": 0, "mimeType": "text/html", "_transferSize": 1234 },
                                "redirectURL": "",
                                "headersSize": 0,
                                "bodySize": 0
                            },
                            "cache": {},
                            "timings": { "send": 1, "wait": 40, "receive": 9 }
                        }
                    ]
                }
            }
            """;

        var doc = HarDocument.Parse(Har);
        var entry = doc.Log!.Entries![0];

        Assert.NotNull(entry.ExtensionData);
        Assert.Contains("_priority", entry.ExtensionData);
        Assert.Equal("High", entry.ExtensionData["_priority"].GetString());
        Assert.Equal("xhr", entry.ExtensionData["_resourceType"].GetString());

        Assert.NotNull(entry.Response!.Content!.ExtensionData);
        Assert.Equal(1234, entry.Response!.Content!.ExtensionData["_transferSize"].GetInt32());

        var json = doc.ToJsonString();
        Assert.Contains("_priority", json);
        Assert.Contains("_transferSize", json);
    }

    [Fact]
    public void PostData_Parsed()
    {
        const string Har = """
            {
                "log": {
                    "version": "1.2",
                    "creator": { "name": "test", "version": "1.0" },
                    "entries": [
                        {
                            "startedDateTime": "2024-01-15T10:00:00.000Z",
                            "time": 50,
                            "request": {
                                "method": "POST",
                                "url": "https://example.com/api",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "queryString": [],
                                "postData": {
                                    "mimeType": "application/json",
                                    "text": "{\"name\":\"test\"}"
                                },
                                "headersSize": 0,
                                "bodySize": 15
                            },
                            "response": {
                                "status": 200,
                                "statusText": "OK",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "content": { "size": 0, "mimeType": "" },
                                "redirectURL": "",
                                "headersSize": 0,
                                "bodySize": 0
                            },
                            "cache": {},
                            "timings": { "send": 1, "wait": 40, "receive": 9 }
                        }
                    ]
                }
            }
            """;

        var doc = HarDocument.Parse(Har);
        var postData = doc.Log!.Entries![0].Request!.PostData;

        Assert.NotNull(postData);
        Assert.Equal("application/json", postData.MimeType);
        Assert.Equal("{\"name\":\"test\"}", postData.Text);
    }

    [Fact]
    public void CacheEntries_Parsed()
    {
        const string Har = """
            {
                "log": {
                    "version": "1.2",
                    "creator": { "name": "test", "version": "1.0" },
                    "entries": [
                        {
                            "startedDateTime": "2024-01-15T10:00:00.000Z",
                            "time": 50,
                            "request": {
                                "method": "GET",
                                "url": "https://example.com",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "queryString": [],
                                "headersSize": 0,
                                "bodySize": 0
                            },
                            "response": {
                                "status": 200,
                                "statusText": "OK",
                                "httpVersion": "HTTP/1.1",
                                "cookies": [],
                                "headers": [],
                                "content": { "size": 0, "mimeType": "" },
                                "redirectURL": "",
                                "headersSize": 0,
                                "bodySize": 0
                            },
                            "cache": {
                                "afterRequest": {
                                    "expires": "2024-02-15T10:00:00.000Z",
                                    "lastAccess": "2024-01-15T10:00:00.000Z",
                                    "eTag": "\"abc123\"",
                                    "hitCount": 5
                                }
                            },
                            "timings": { "send": 1, "wait": 40, "receive": 9 }
                        }
                    ]
                }
            }
            """;

        var doc = HarDocument.Parse(Har);
        var cache = doc.Log!.Entries![0].Cache!;

        Assert.Null(cache.BeforeRequest);
        Assert.NotNull(cache.AfterRequest);
        Assert.Equal("\"abc123\"", cache.AfterRequest.ETag);
        Assert.Equal(5, cache.AfterRequest.HitCount);
    }

    [Fact]
    public void Parse_NullLog_IsAllowed()
    {
        var document = HarDocument.Parse("""{"log":null}""");

        Assert.Null(document.Log);
    }

    [Fact]
    public void Parse_NullOnStringProperty_IsAllowed()
    {
        var json = """{"log":{"version":"1.2","entries":[{"request":{"method":null,"url":null}}]}}""";

        var document = HarDocument.Parse(json);

        var request = Assert.Single(document.Log!.Entries!).Request;
        Assert.NotNull(request);
        Assert.Null(request.Method);
        Assert.Null(request.Url);
    }

    [Fact]
    public void Parse_NullOnCollectionProperty_IsAllowed()
    {
        var json = """{"log":{"version":"1.2","entries":[{"request":{"headers":null}}]}}""";

        var document = HarDocument.Parse(json);

        var request = Assert.Single(document.Log!.Entries!).Request;
        Assert.NotNull(request);
        Assert.Null(request.Headers);
    }

    [Fact]
    public void Parse_NullOnNestedObjectProperty_IsAllowed()
    {
        var json = """{"log":{"version":"1.2","entries":[{"request":null,"response":null}]}}""";

        var document = HarDocument.Parse(json);

        var entry = Assert.Single(document.Log!.Entries!);
        Assert.Null(entry.Request);
        Assert.Null(entry.Response);
    }

    [Fact]
    public void Parse_NullOnNullableProperty_IsAllowed()
    {
        var json = """{"log":{"version":"1.2","comment":null,"browser":null,"entries":[]}}""";

        var document = HarDocument.Parse(json);

        Assert.Null(document.Log!.Comment);
        Assert.Null(document.Log.Browser);
    }

    [Fact]
    public void Parse_MissingProperty_KeepsTheDefault()
    {
        var document = HarDocument.Parse("""{"log":{"version":"1.2","entries":[{}]}}""");

        var entry = Assert.Single(document.Log!.Entries!);
        Assert.NotNull(entry.Request);
        Assert.Equal("", entry.Request.Method);
        Assert.Empty(entry.Request.Headers!);
    }

    [Fact]
    public void ToJsonString_OmitsPropertiesThatWereNullInTheSource()
    {
        var document = HarDocument.Parse("""{"log":{"version":"1.2","entries":[{"request":{"method":null,"headers":null}}]}}""");

        using var json = JsonDocument.Parse(document.ToJsonString());

        var request = json.RootElement.GetProperty("log").GetProperty("entries")[0].GetProperty("request");
        Assert.False(request.TryGetProperty("method", out _));
        Assert.False(request.TryGetProperty("headers", out _));
    }

    [Fact]
    public void Documentation_NullNumbers()
    {
        #region HarDocument_NullNumbers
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
        #endregion
    }

    [Theory]
    [InlineData("""{"time":null}""")]
    [InlineData("""{"startedDateTime":null}""")]
    [InlineData("""{"request":{"bodySize":null}}""")]
    [InlineData("""{"request":{"headersSize":null}}""")]
    [InlineData("""{"request":{"bodySize":1.0}}""")]
    [InlineData("""{"response":{"status":null}}""")]
    [InlineData("""{"response":{"status":200.0}}""")]
    [InlineData("""{"response":{"content":{"size":null}}}""")]
    [InlineData("""{"response":{"content":{"compression":null}}}""")]
    [InlineData("""{"timings":{"send":null}}""")]
    [InlineData("""{"cache":{"beforeRequest":{"lastAccess":null,"hitCount":null,"expires":""}}}""")]
    [InlineData("""{"request":{"cookies":[{"expires":null}]}}""")]
    [InlineData("""{"request":{"cookies":[{"expires":""}]}}""")]
    [InlineData("""{"request":{"cookies":[{"expires":"Session"}]}}""")]
    [InlineData("""{"request":{"cookies":[{"expires":-1}]}}""")]
    [InlineData("""{"request":{"cookies":[{"expires":{"a":[1]},"name":"id"}]}}""")]
    [InlineData("""{"request":{"cookies":[{"expires":"Wed, 21 Oct 2026 07:28:00 GMT"}]}}""")]
    public async Task Parse_LenientValue_OtherEntriesAreIntact(string entryJson)
    {
        var json = $$$"""{"log":{"pages":[{"startedDateTime":null}],"entries":[{{{entryJson}}},{"time":12.5,"request":{"url":"https://example.com/","bodySize":3}}]}}""";

        // A stream that returns a byte at a time splits every value
        using var stream = new OneByteStream(Encoding.UTF8.GetBytes(json));
        HarDocument[] documents = [HarDocument.Parse(json), await HarDocument.ParseAsync(stream, TestContext.Current.CancellationToken)];
        foreach (var document in documents)
        {
            Assert.HasCount(2, document.Log!.Entries!);
            Assert.Equal(12.5, document.Log.Entries![1].Time);
            Assert.Equal(3, document.Log.Entries[1].Request!.BodySize);

            // The document is still the same after a round trip
            var written = document.ToJsonString();
            Assert.Equal(written, HarDocument.Parse(written).ToJsonString());
        }
    }

    [Fact]
    public void Parse_NullNumber_GivesTheDocumentedValue()
    {
        var document = HarDocument.Parse("""
            {
              "log": {
                "pages": [{ "startedDateTime": null, "pageTimings": { "onLoad": null } }],
                "entries": [
                  {
                    "startedDateTime": null,
                    "time": null,
                    "request": { "headersSize": null, "bodySize": null },
                    "response": { "status": null, "headersSize": null, "bodySize": null, "content": { "size": null, "compression": null } },
                    "cache": { "afterRequest": { "expires": null, "lastAccess": null, "hitCount": null } },
                    "timings": { "blocked": null, "dns": null, "connect": null, "send": null, "wait": null, "receive": null, "ssl": null }
                  }
                ]
              }
            }
            """);

        var page = Assert.Single(document.Log!.Pages!);
        Assert.Equal(default, page.StartedDateTime);
        Assert.Null(page.PageTimings!.OnLoad);

        var entry = Assert.Single(document.Log.Entries!);
        Assert.Equal(default, entry.StartedDateTime);
        Assert.Equal(-1, entry.Time);
        Assert.Equal(-1, entry.Request!.HeadersSize);
        Assert.Equal(-1, entry.Request.BodySize);
        Assert.Equal(0, entry.Response!.Status);
        Assert.Equal(-1, entry.Response.HeadersSize);
        Assert.Equal(-1, entry.Response.BodySize);
        Assert.Equal(-1, entry.Response.Content!.Size);
        Assert.Null(entry.Response.Content.Compression);
        Assert.Null(entry.Cache!.AfterRequest!.Expires);
        Assert.Equal(default, entry.Cache.AfterRequest.LastAccess);
        Assert.Equal(0, entry.Cache.AfterRequest.HitCount);
        Assert.Null(entry.Timings!.Blocked);
        Assert.Null(entry.Timings.Dns);
        Assert.Null(entry.Timings.Connect);
        Assert.Equal(-1, entry.Timings.Send);
        Assert.Equal(-1, entry.Timings.Wait);
        Assert.Equal(-1, entry.Timings.Receive);
        Assert.Null(entry.Timings.Ssl);
    }

    [Theory]
    [InlineData("1.0", 1)]
    [InlineData("-1.0", -1)]
    [InlineData("1e3", 1000)]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("9223372036854775807.0", long.MaxValue)]
    [InlineData("-9223372036854775808.0", long.MinValue)]
    public void Parse_IntegerWithDecimalPart(string value, long expected)
    {
        var document = HarDocument.Parse($$$$"""{"log":{"entries":[{"request":{"bodySize":{{{{value}}}}},"response":{"content":{"compression":{{{{value}}}}}}}]}}""");

        var entry = Assert.Single(document.Log!.Entries!);
        Assert.Equal(expected, entry.Request!.BodySize);
        Assert.Equal(expected, entry.Response!.Content!.Compression);
    }

    [Theory]
    [InlineData("""{"request":{"bodySize":1.5}}""")]
    [InlineData("""{"request":{"bodySize":"1"}}""")]
    [InlineData("""{"request":{"bodySize":9223372036854775808}}""")]
    [InlineData("""{"response":{"status":2147483648}}""")]
    [InlineData("""{"response":{"status":2147483648.0}}""")]
    [InlineData("""{"response":{"status":true}}""")]
    [InlineData("""{"time":"1"}""")]
    [InlineData("""{"time":1e999}""")]
    [InlineData("""{"timings":{"dns":-1e999}}""")]
    [InlineData("""{"startedDateTime":""}""")]
    [InlineData("""{"startedDateTime":1}""")]
    public void Parse_InvalidValue_ThrowsJsonException(string entryJson)
    {
        var exception = Assert.Throws<JsonException>(() => HarDocument.Parse($$$"""{"log":{"entries":[{{{entryJson}}}]}}"""));

        Assert.StartsWith("$.log.entries[0].", exception.Path);
    }

    [Theory]
    [InlineData("2026-10-21T07:28:00Z")]
    [InlineData("2026-10-21T09:28:00.000+02:00")]
    [InlineData("Wed, 21 Oct 2026 07:28:00 GMT")]
    [InlineData("wed, 21 oct 2026 07:28:00 gmt")]
    [InlineData("Wed, 21-Oct-2026 07:28:00 GMT")]
    [InlineData("Wednesday, 21-Oct-26 07:28:00 GMT")]
    [InlineData("Wed Oct 21 07:28:00 2026")]
    [InlineData(" Wed, 21 Oct 2026 07:28:00 GMT ")]
    public void Parse_CookieExpires(string value)
    {
        var document = HarDocument.Parse($$$"""{"log":{"entries":[{"response":{"cookies":[{"name":"id","expires":"{{{value}}}"}]}}]}}""");

        var cookie = Assert.Single(Assert.Single(document.Log!.Entries!).Response!.Cookies!);
        Assert.Equal(new DateTimeOffset(2026, 10, 21, 7, 28, 0, TimeSpan.Zero), cookie.Expires);
    }

    [Theory]
    [InlineData("Fri, 01-Jan-70 00:00:00 GMT", 1970)]
    [InlineData("Tue, 01-Jan-69 00:00:00 GMT", 2069)]
    public void Parse_CookieExpires_TwoDigitYear(string value, int expectedYear)
    {
        var document = HarDocument.Parse($$$"""{"log":{"entries":[{"response":{"cookies":[{"expires":"{{{value}}}"}]}}]}}""");

        Assert.Equal(new DateTimeOffset(expectedYear, 1, 1, 0, 0, 0, TimeSpan.Zero), document.Log!.Entries![0].Response!.Cookies![0].Expires);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Write_DoesNotEscapeTheTextNeedlessly(bool indented)
    {
        const string Text = "<p class='a'>1 + 1 & 日本語 é</p>";
        var document = new HarDocument();
        document.Log!.Entries!.Add(new HarEntry { Response = new HarResponse { Content = new HarContent { Text = Text } } });

        using var stream = new MemoryStream();
        document.WriteTo(stream, indented);
        using var asyncStream = new MemoryStream();
        await document.WriteToAsync(asyncStream, indented, TestContext.Current.CancellationToken);

        string[] outputs = [document.ToJsonString(indented), Encoding.UTF8.GetString(stream.ToArray()), Encoding.UTF8.GetString(asyncStream.ToArray())];
        foreach (var output in outputs)
        {
            Assert.Contains(Text, output);
            Assert.Equal(Text, HarDocument.Parse(output).Log!.Entries![0].Response!.Content!.Text);
        }
    }

    [Theory]
    [InlineData(@"""\ud800""", "\uFFFD")]
    [InlineData(@"""a\uDC00b""", "a\uFFFDb")]
    [InlineData(@"""\ud83d\ude00""", "\U0001F600")]
    [InlineData(@"""\ud83d\ud83d\ude00\n""", "\uFFFD\U0001F600\n")]
    [InlineData(@"""\ud83d\\ude00""", "\uFFFD\\ude00")]
    [InlineData(@"""\\ud800""", @"\ud800")]
    [InlineData(@"""\u00e9""", "é")]
    public void UnknownProperties_UnpairedSurrogate(string json, string expected)
    {
        var document = HarDocument.Parse($$$"""{"log":{"entries":[{"_text":{{{json}}},"_nested":[{"text":{{{json}}}}]}]}}""");

        foreach (var value in new[] { document, HarDocument.Parse(document.ToJsonString()) })
        {
            var extensionData = Assert.Single(value.Log!.Entries!).ExtensionData!;
            Assert.Equal(expected, extensionData["_text"].GetString());
            Assert.Equal(expected, extensionData["_nested"][0].GetProperty("text").GetString());
        }
    }

    [Fact]
    public void Write_SizeIsCloseToTheSizeOfTheText()
    {
        var html = string.Concat(Enumerable.Repeat("<p class=\"a\">it's</p>\n", 5_000));

        AssertSize(Convert.ToBase64String(RandomNumberGenerator.GetBytes(100_000)), mandatoryEscapes: 0);
        AssertSize(new string('日', 100_000), mandatoryEscapes: 0);

        // The two quotes and the new line of each line
        AssertSize(html, mandatoryEscapes: 3 * 5_000);

        static void AssertSize(string text, int mandatoryEscapes)
        {
            var document = new HarDocument();
            document.Log!.Entries!.Add(new HarEntry { Response = new HarResponse { Content = new HarContent { Text = text } } });

            using var stream = new MemoryStream();
            document.WriteTo(stream);

            Assert.InRange(stream.Length, Encoding.UTF8.GetByteCount(text) + mandatoryEscapes, Encoding.UTF8.GetByteCount(text) + mandatoryEscapes + 1024);
        }
    }

    private sealed class OneByteStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 1)]);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
    }
}
