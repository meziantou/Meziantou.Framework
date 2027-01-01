using System.IO.Compression;
using System.Reflection;
using Meziantou.Framework.HttpArchive;

namespace Meziantou.Framework.Http.Recording.Tests;

public sealed class HarHttpRecordingStoreTests
{
    [Fact]
    public async Task LoadAsync_FileDoesNotExist_ReturnsEmpty()
    {
        using var temporaryFile = TemporaryFile.Create("nonexistent.har");
        var filePath = (string)temporaryFile;
        File.Delete(filePath);

        var store = new HarHttpRecordingStore(filePath);
        var entries = await store.LoadAsync(CancellationToken.None);
        Assert.Empty(entries);
    }

    [Fact]
    public async Task RoundTrip_SaveAndLoad()
    {
        using var temporaryFile = TemporaryFile.Create("test.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);

        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/data",
                StatusCode = 200,
                RequestHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Accept"] = ["application/json"],
                    ["Host"] = ["example.com"],
                },
                ResponseBody = "{\"id\":1}"u8.ToArray(),
                ResponseHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = ["application/json"],
                },
                RecordedAt = new DateTimeOffset(2025, 6, 15, 10, 30, 0, TimeSpan.Zero),
            },
        };

        await store.SaveAsync(entries, CancellationToken.None);
        Assert.True(File.Exists(filePath));

        // Verify it's valid HAR
        var content = await File.ReadAllTextAsync(filePath);
        Assert.Contains("\"log\"", content);
        Assert.Contains("\"version\"", content);
        Assert.Contains("\"entries\"", content);

        var loaded = await store.LoadAsync(CancellationToken.None);
        Assert.Single(loaded);
        Assert.Equal("GET", loaded[0].Method);
        Assert.Equal("https://example.com/api/data", loaded[0].RequestUri);
        Assert.Equal(200, loaded[0].StatusCode);
        Assert.NotNull(loaded[0].ResponseBody);
        Assert.Equal("{\"id\":1}", System.Text.Encoding.UTF8.GetString(loaded[0].ResponseBody!));
    }

    [Fact]
    public async Task RoundTrip_PreservesHeaders()
    {
        using var temporaryFile = TemporaryFile.Create("headers.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);

        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "POST",
                RequestUri = "https://example.com/api/items",
                StatusCode = 201,
                RequestHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = ["application/json"],
                    ["X-Custom"] = ["value1", "value2"],
                },
                RequestBody = "{\"name\":\"test\"}"u8.ToArray(),
                ResponseHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Location"] = ["/api/items/1"],
                },
            },
        };

        await store.SaveAsync(entries, CancellationToken.None);
        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Single(loaded);
        Assert.Equal("POST", loaded[0].Method);
        Assert.Equal(201, loaded[0].StatusCode);
        Assert.NotNull(loaded[0].RequestHeaders);
        Assert.Contains("Content-Type", loaded[0].RequestHeaders!);
        Assert.NotNull(loaded[0].RequestBody);
    }

    [Fact]
    public async Task RoundTrip_BinaryResponseBody_UsesBase64AndPreservesBytes()
    {
        using var temporaryFile = TemporaryFile.Create("binary.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);

        var responseBody = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46 };
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/image.jpg",
                StatusCode = 200,
                ResponseHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = ["image/jpeg"],
                },
                ResponseBody = responseBody,
            },
        };

        await store.SaveAsync(entries, CancellationToken.None);

        await using (var stream = File.OpenRead(filePath))
        {
            var harDocument = await HarDocument.ParseAsync(stream, CancellationToken.None);
            var harEntry = Assert.Single(harDocument.Log!.Entries!);
            Assert.Equal("base64", harEntry.Response!.Content!.Encoding);
        }

        var loaded = await store.LoadAsync(CancellationToken.None);
        var loadedEntry = Assert.Single(loaded);
        Assert.Equal(responseBody, loadedEntry.ResponseBody);
    }

    [Fact]
    public async Task RoundTrip_BinaryRequestBody_UsesVendorBase64AndPreservesBytes()
    {
        using var temporaryFile = TemporaryFile.Create("binary-request.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);

        var requestBody = new byte[] { 0x00, 0x01, 0x02, 0x7F, 0x80, 0xFF };
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "POST",
                RequestUri = "https://example.com/upload",
                StatusCode = 204,
                RequestHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = ["application/octet-stream"],
                },
                RequestBody = requestBody,
            },
        };

        await store.SaveAsync(entries, CancellationToken.None);

        await using (var stream = File.OpenRead(filePath))
        {
            var harDocument = await HarDocument.ParseAsync(stream, CancellationToken.None);
            var harEntry = Assert.Single(harDocument.Log!.Entries!);
            var postData = harEntry.Request!.PostData;
            Assert.NotNull(postData);
            Assert.Equal(Convert.ToBase64String(requestBody), postData.Text);
            Assert.NotNull(postData.ExtensionData);
            Assert.True(postData.ExtensionData.TryGetValue("x-meziantou-encoding", out var encoding));
            Assert.Equal("base64", encoding.GetString());

            using var message = harEntry.ToHttpRequestMessage();
            Assert.Equal(requestBody, await message.Content!.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }

        var loaded = await store.LoadAsync(CancellationToken.None);
        var loadedEntry = Assert.Single(loaded);
        Assert.Equal(requestBody, loadedEntry.RequestBody);
    }

    [Fact]
    public async Task SaveAsync_Canceled_DoesNotDestroyTheExistingFile()
    {
        using var temporaryFile = TemporaryFile.Create("recordings.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        var entries = new List<HttpRecordingEntry>
        {
            new() { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200, ResponseBody = "hi"u8.ToArray() },
        };
        await store.SaveAsync(entries, CancellationToken.None);
        var original = await File.ReadAllTextAsync(filePath);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.SaveAsync(entries, cts.Token));

        Assert.Equal(original, await File.ReadAllTextAsync(filePath));
        Assert.Single(await store.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task LoadAsync_NullLog_ThrowsInsteadOfReportingNoRecordings()
    {
        using var temporaryFile = TemporaryFile.Create("no-log.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, "{\"log\":null}");

        var store = new HarHttpRecordingStore(filePath);
        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () => await store.LoadAsync(CancellationToken.None));
        Assert.Contains("no-log.har", exception.Message);
    }

    [Fact]
    public async Task LoadAsync_EmptyLog_ReturnsNoRecordings()
    {
        using var temporaryFile = TemporaryFile.Create("empty-log.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, "{}");

        // An empty entries list is a legitimately empty recording, not a damaged file.
        var store = new HarHttpRecordingStore(filePath);
        Assert.Empty(await store.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task LoadAsync_MalformedBase64ResponseBody_ReportsNoBodyInsteadOfThrowing()
    {
        using var temporaryFile = TemporaryFile.Create("bad-base64.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, """
            {"log":{"version":"1.2","entries":[{"startedDateTime":"2024-01-01T00:00:00Z",
            "request":{"method":"GET","url":"https://example.com/api"},
            "response":{"status":200,"content":{"size":3,"mimeType":"application/octet-stream","encoding":"base64","text":"not valid base64 !!"}}}]}}
            """);

        var store = new HarHttpRecordingStore(filePath);
        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Null(entry.ResponseBody);
    }

    [Fact]
    public async Task LoadAsync_UnknownContentEncoding_ReportsNoBodyInsteadOfCorruptingIt()
    {
        using var temporaryFile = TemporaryFile.Create("gzip-encoding.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, """
            {"log":{"version":"1.2","entries":[{"startedDateTime":"2024-01-01T00:00:00Z",
            "request":{"method":"GET","url":"https://example.com/api"},
            "response":{"status":200,"content":{"size":3,"mimeType":"application/json","encoding":"gzip","text":"H4sIAAAA"}}}]}}
            """);

        var store = new HarHttpRecordingStore(filePath);
        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Null(entry.ResponseBody);
    }

    [Fact]
    public async Task RoundTrip_BinaryResponseBody()
    {
        using var temporaryFile = TemporaryFile.Create("binary.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        var body = new byte[] { 0x00, 0xFF, 0x10, 0x80, 0x7F };
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/image",
                StatusCode = 200,
                ResponseHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = ["image/png"] },
                ResponseBody = body,
            },
        };

        await store.SaveAsync(entries, CancellationToken.None);
        var loaded = Assert.Single(await store.LoadAsync(CancellationToken.None));

        Assert.Equal(body, loaded.ResponseBody);
    }

    [Fact]
    public async Task RoundTrip_PreservesReasonPhraseAndHttpVersion()
    {
        using var temporaryFile = TemporaryFile.Create("metadata.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api",
                StatusCode = 599,
                ReasonPhrase = "Vendor Failure",
                HttpVersion = "2.0",
            },
        };

        await store.SaveAsync(entries, CancellationToken.None);
        var loaded = Assert.Single(await store.LoadAsync(CancellationToken.None));

        Assert.Equal("Vendor Failure", loaded.ReasonPhrase);
        Assert.Equal("2.0", loaded.HttpVersion);
    }

    [Fact]
    public async Task SaveAsync_WritesUnknownSizesAsMinusOne()
    {
        using var temporaryFile = TemporaryFile.Create("sizes.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        var entries = new List<HttpRecordingEntry>
        {
            new() { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200, ResponseBody = "hello"u8.ToArray() },
        };

        await store.SaveAsync(entries, CancellationToken.None);

        await using var stream = File.OpenRead(filePath);
        var doc = await HarDocument.ParseAsync(stream, CancellationToken.None);
        var harEntry = Assert.Single(doc.Log!.Entries!);

        // HAR 1.2 uses -1 for "not available"; 0 would be a factual claim that tooling plots.
        Assert.Equal(-1, harEntry.Request!.HeadersSize);
        Assert.Equal(-1, harEntry.Request.BodySize);
        Assert.Equal(-1, harEntry.Response!.HeadersSize);
        Assert.Equal(5, harEntry.Response.BodySize);
        Assert.Equal(-1, harEntry.Time);
    }

    [Fact]
    public async Task SaveAsync_WritesTheAssemblyVersionAsCreatorVersion()
    {
        using var temporaryFile = TemporaryFile.Create("creator.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        await store.SaveAsync([new() { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200 }], CancellationToken.None);

        await using var stream = File.OpenRead(filePath);
        var doc = await HarDocument.ParseAsync(stream, CancellationToken.None);

        var informationalVersion = typeof(HarHttpRecordingStore).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
        var expected = informationalVersion.Split('+')[0];

        Assert.Equal(expected, doc.Log!.Creator!.Version);
    }

    private const string BrowserArchive = """
        {
          "log": {
            "version": "1.2",
            "creator": { "name": "Browser", "version": "1" },
            "browser": { "name": "Browser", "version": "2" },
            "pages": [{ "startedDateTime": "2024-01-01T00:00:00Z", "id": "page_1", "title": "Home", "pageTimings": { "onLoad": 12 } }],
            "_logField": "log",
            "entries": [
              {
                "pageref": "page_1",
                "startedDateTime": "2024-01-01T00:00:00Z",
                "time": 42.5,
                "_priority": "High",
                "request": {
                  "method": "GET",
                  "url": "https://example.com/api?tag=red&tag=blue&empty=",
                  "httpVersion": "HTTP/2",
                  "headers": [],
                  "cookies": [{ "name": "session", "value": "1" }],
                  "queryString": [
                    { "name": "tag", "value": "red" },
                    { "name": "tag", "value": "blue", "comment": "second tag" },
                    { "name": "empty", "value": "" }
                  ],
                  "headersSize": 10,
                  "bodySize": 0
                },
                "response": {
                  "status": 200,
                  "statusText": "",
                  "httpVersion": "h2",
                  "headers": [
                    { "name": "content-type", "value": "text/plain; charset=iso-8859-1" },
                    { "name": "content-encoding", "value": "gzip" },
                    { "name": "content-length", "value": "24" }
                  ],
                  "content": { "size": 4, "mimeType": "text/plain", "text": "café" },
                  "headersSize": 10,
                  "bodySize": 24
                },
                "timings": { "send": 1, "wait": 40, "receive": 1.5 }
              }
            ]
          }
        }
        """;

    [Fact]
    public async Task LoadAsync_BrowserArchive_ReturnsTheDecodedBody()
    {
        using var temporaryFile = TemporaryFile.Create("browser.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, BrowserArchive);

        var entry = Assert.Single(await new HarHttpRecordingStore(filePath).LoadAsync(CancellationToken.None));

        Assert.Equal([0x63, 0x61, 0x66, 0xE9], entry.ResponseBody!);
        Assert.Equal("2.0", entry.HttpVersion);
        var header = Assert.Single(entry.ResponseHeaders!);
        Assert.Equal("content-type", header.Key);

        using var handler = new HttpRecordingHandler(new HarHttpRecordingStore(filePath), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync(new Uri("https://example.com/api?tag=red&tag=blue&empty="));
        Assert.Equal("café", await response.Content.ReadAsStringAsync());
        Assert.Empty(response.Content.Headers.ContentEncoding);
        Assert.Equal(new Version(2, 0), response.Version);
    }

    [Fact]
    public async Task SaveAsync_KeepsTheDataOfTheLoadedDocument()
    {
        using var temporaryFile = TemporaryFile.Create("browser.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, BrowserArchive);
        var original = HarDocument.Parse(BrowserArchive);

        var store = new HarHttpRecordingStore(filePath);
        var entries = await store.LoadAsync(CancellationToken.None);
        await store.SaveAsync([.. entries, new() { Method = "GET", RequestUri = "https://example.com/new", StatusCode = 204 }], CancellationToken.None);

        var document = HarDocument.Parse(await File.ReadAllTextAsync(filePath));
        Assert.HasCount(2, document.Log!.Entries!);
        Assert.Equal("https://example.com/new", document.Log.Entries[1].Request!.Url);

        // Everything but the new entry is the same
        document.Log.Entries.RemoveAt(1);
        Assert.Equal(original.ToJsonString(indented: true), document.ToJsonString(indented: true));
    }

    [Fact]
    public async Task SaveAsync_WritesTheChangesOfALoadedEntry()
    {
        using var temporaryFile = TemporaryFile.Create("browser.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, BrowserArchive);

        var store = new HarHttpRecordingStore(filePath);
        var entries = await store.LoadAsync(CancellationToken.None);
        entries[0].ResponseBody = "new"u8.ToArray();
        await store.SaveAsync(entries, CancellationToken.None);

        var document = HarDocument.Parse(await File.ReadAllTextAsync(filePath));
        Assert.Single(document.Log!.Pages!);
        var harEntry = Assert.Single(document.Log.Entries!);
        Assert.Equal("new", harEntry.Response!.Content!.Text);
        Assert.Empty(harEntry.Request!.Cookies!);
    }

    [Fact]
    public async Task SaveAsync_WithoutLoadedEntry_DoesNotKeepTheLoadedDocument()
    {
        using var temporaryFile = TemporaryFile.Create("browser.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, BrowserArchive);

        var store = new HarHttpRecordingStore(filePath);
        _ = await store.LoadAsync(CancellationToken.None);
        await store.SaveAsync([new() { Method = "GET", RequestUri = "https://example.com/new", StatusCode = 204 }], CancellationToken.None);

        var document = HarDocument.Parse(await File.ReadAllTextAsync(filePath));
        Assert.Null(document.Log!.Pages);
        Assert.Equal("Meziantou.Framework.Http.Recording", document.Log.Creator!.Name);
    }

    [Theory]
    [InlineData("h2", "2.0")]
    [InlineData("h3", "3.0")]
    [InlineData("HTTP/2", "2.0")]
    [InlineData("http/2.0", "2.0")]
    [InlineData("HTTP/1.1", "1.1")]
    [InlineData("unknown", null)]
    public async Task LoadAsync_HttpVersion(string httpVersion, string? expected)
    {
        using var temporaryFile = TemporaryFile.Create("version.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, BrowserArchive.Replace("\"h2\"", "\"" + httpVersion + "\"", StringComparison.Ordinal));

        var entry = Assert.Single(await new HarHttpRecordingStore(filePath).LoadAsync(CancellationToken.None));
        Assert.Equal(expected, entry.HttpVersion);
    }

    public static TheoryData<string, Func<Stream, Stream>> ContentEncodings => new()
    {
        { "gzip", static stream => new GZipStream(stream, CompressionLevel.Optimal) },
        { "deflate", static stream => new ZLibStream(stream, CompressionLevel.Optimal) },
        { "X-GZip", static stream => new GZipStream(stream, CompressionLevel.Optimal) },
        { "br", static stream => new BrotliStream(stream, CompressionLevel.Optimal) },
        { "gzip, br", static stream => new GZipStream(new BrotliStream(stream, CompressionLevel.Optimal), CompressionLevel.Optimal) },
#if NET11_0_OR_GREATER
        { "zstd", static stream => new ZstandardStream(stream, CompressionLevel.Optimal) },
#endif
    };

    [Theory]
    [MemberData(nameof(ContentEncodings))]
    public async Task SaveAsync_CompressedResponse_WritesTheDecodedBody(string contentEncoding, Func<Stream, Stream> compress)
    {
        using var temporaryFile = TemporaryFile.Create("compressed.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        var body = Compress("""{"id":1}"""u8, compress);
        await store.SaveAsync([CreateCompressedEntry(contentEncoding, body)], CancellationToken.None);

        var harEntry = Assert.Single(HarDocument.Parse(await File.ReadAllTextAsync(filePath)).Log!.Entries!);
        Assert.Equal("""{"id":1}""", harEntry.Response!.Content!.Text);
        Assert.Null(harEntry.Response.Content.Encoding);
        Assert.Equal(8, harEntry.Response.Content.Size);
        Assert.Equal(8 - body.Length, harEntry.Response.Content.Compression);
        Assert.Equal(body.Length, harEntry.Response.BodySize);
        Assert.Contains(harEntry.Response.Headers!, header => header.Name is "Content-Encoding" && header.Value == contentEncoding);
        using (var response = harEntry.ToHttpResponseMessage())
        {
            Assert.Equal("""{"id":1}""", await response.Content.ReadAsStringAsync());
        }

        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Equal("""{"id":1}"""u8.ToArray(), entry.ResponseBody);
        Assert.Equal(["Content-Type"], entry.ResponseHeaders!.Keys);
    }

    [Theory]
    [InlineData("_finalRequestUri", "\"https://example.com/\u00FF\"")]
    [InlineData("_trailingHeaders", "[{\"name\":\"a\",\"value\":\"\u00FF\"}]")]
    public async Task Load_InvalidTextInACustomField_ThrowsInvalidDataException(string name, string value)
    {
        // The byte 0xFF is not valid in UTF-8
        using var temporaryFile = TemporaryFile.Create("invalid-text.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, $$$"""
            {"log":{"version":"1.2","entries":[{"startedDateTime":"2024-01-01T00:00:00Z",
              "request":{"method":"GET","url":"https://example.com/"},"response":{"status":200,"{{{name}}}":{{{value}}} } }] } }
            """, Encoding.Latin1);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () => await new HarHttpRecordingStore(filePath).LoadAsync(CancellationToken.None));
        Assert.Contains(filePath, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GET", false)]
    [InlineData("HEAD", true)]
    public async Task Load_EmptyDecodedBody_RemovesTheHeadersOfTheEncodedBody(string method, bool expected)
    {
        using var temporaryFile = TemporaryFile.Create("empty-body.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, $$$"""
            {"log":{"version":"1.2","entries":[{"startedDateTime":"2024-01-01T00:00:00Z",
              "request":{"method":"{{{method}}}","url":"https://example.com/"},
              "response":{"status":200,"headers":[{"name":"","value":"a"},{"name":"Content-Encoding","value":"gzip"},{"name":"Content-Length","value":"20"},{"name":"X","value":"1"}],
                "content":{"size":0,"mimeType":"text/plain","text":""} } }] } }
            """);

        var entry = Assert.Single(await new HarHttpRecordingStore(filePath).LoadAsync(CancellationToken.None));

        Assert.Equal(expected, entry.ResponseHeaders!.ContainsKey("Content-Encoding"));
        Assert.Equal(expected, entry.ResponseHeaders.ContainsKey("Content-Length"));
        Assert.Equal(["1"], entry.ResponseHeaders["X"]);
        Assert.DoesNotContain("", entry.ResponseHeaders.Keys);
    }

    // The decompression streams of .NET decode these bodies without error
    [Theory]
    [MemberData(nameof(ContentEncodings))]
    public async Task RoundTrip_TruncatedOrTrailingData_KeepsTheBodyAndItsHeaders(string contentEncoding, Func<Stream, Stream> compress)
    {
        using var temporaryFile = TemporaryFile.Create("compressed.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        var data = Encoding.UTF8.GetBytes(string.Join(' ', Enumerable.Range(0, 2000)));
        var body = Compress(data, compress);

        foreach (var invalidBody in (byte[][])[body[..^1], body[..^20], body[..3], [.. body, 1, 2, 3], [0x61, 0x62]])
        {
            await store.SaveAsync([CreateCompressedEntry(contentEncoding, invalidBody)], CancellationToken.None);

            var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
            Assert.Equal(invalidBody, entry.ResponseBody);
            Assert.Equal([contentEncoding], entry.ResponseHeaders!["Content-Encoding"]);
        }

        await store.SaveAsync([CreateCompressedEntry(contentEncoding, body)], CancellationToken.None);
        Assert.Equal(data, Assert.Single(await store.LoadAsync(CancellationToken.None)).ResponseBody);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("unknown")]
    public async Task RoundTrip_BodyThatCannotBeDecoded_KeepsTheBodyAndItsHeaders(string contentEncoding)
    {
        using var temporaryFile = TemporaryFile.Create("compressed.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        await store.SaveAsync([CreateCompressedEntry(contentEncoding, [1, 2, 3, 0xFF])], CancellationToken.None);

        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Equal([1, 2, 3, 0xFF], entry.ResponseBody!);
        Assert.Equal([contentEncoding], entry.ResponseHeaders!["Content-Encoding"]);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    [InlineData(40, false)]
    public async Task RoundTrip_SeveralEncodings(int count, bool isDecoded)
    {
        using var temporaryFile = TemporaryFile.Create("compressed.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        var body = "hello"u8.ToArray();
        for (var i = 0; i < count; i++)
        {
            body = Compress(body, static stream => new GZipStream(stream, CompressionLevel.Optimal));
        }

        await store.SaveAsync([CreateCompressedEntry(string.Join(", ", Enumerable.Repeat("gzip", count)), body)], CancellationToken.None);

        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Equal(isDecoded ? "hello"u8.ToArray() : body, entry.ResponseBody);
        Assert.Equal(!isDecoded, entry.ResponseHeaders!.ContainsKey("Content-Encoding"));
    }

    [Theory]
    [InlineData("gzip", true)]
    [InlineData("unknown", false)]
    public async Task LoadAsync_EncodedBodySavedByAPreviousVersion(string contentEncoding, bool isDecoded)
    {
        using var temporaryFile = TemporaryFile.Create("previous.har");
        var filePath = (string)temporaryFile;
        var body = Compress("hello"u8, static stream => new GZipStream(stream, CompressionLevel.Optimal));
        await File.WriteAllTextAsync(filePath, $$$"""
            {"log":{"version":"1.2","creator":{"name":"Meziantou.Framework.Http.Recording","version":"3.0.6"},"entries":[{"startedDateTime":"2024-01-01T00:00:00Z",
            "request":{"method":"GET","url":"https://example.com/api"},
            "response":{"status":200,"headers":[{"name":"Content-Encoding","value":"{{{contentEncoding}}}"}],"content":{"size":3,"mimeType":"text/plain","encoding":"base64","text":"{{{Convert.ToBase64String(body)}}}"} } }] } }
            """);

        var entry = Assert.Single(await new HarHttpRecordingStore(filePath).LoadAsync(CancellationToken.None));
        Assert.Equal(isDecoded ? "hello"u8.ToArray() : body, entry.ResponseBody);
        Assert.Equal(!isDecoded, entry.ResponseHeaders!.ContainsKey("Content-Encoding"));
    }

    [Theory]
    [InlineData("text/plain; charset=iso-8859-1", new byte[] { 0x63, 0xE9 }, "cé")]
    [InlineData("text/plain; charset=iso-8859-1", new byte[] { 0xC3, 0xA9 }, "Ã©")]
    [InlineData("text/plain; charset=\"utf-16\"", new byte[] { 0xE9, 0x00 }, "é")]
    [InlineData("text/plain", new byte[] { 0xC3, 0xA9 }, "é")]
    [InlineData("text/plain", new byte[] { 0xE9 }, null)]
    [InlineData("text/plain; charset=unknown", new byte[] { 0x61 }, null)]
    [InlineData("text/plain; charset=us-ascii", new byte[] { 0xE9 }, null)]
    public async Task RoundTrip_TextWithCharset_PreservesBytes(string contentType, byte[] body, string? expectedText)
    {
        using var temporaryFile = TemporaryFile.Create("charset.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        await store.SaveAsync(
            [
                new()
                {
                    Method = "POST",
                    RequestUri = "https://example.com/",
                    RequestHeaders = new(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = [contentType] },
                    RequestBody = body,
                    StatusCode = 200,
                    ResponseHeaders = new(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = [contentType] },
                    ResponseBody = body,
                },
            ],
            CancellationToken.None);

        var harEntry = Assert.Single(HarDocument.Parse(await File.ReadAllTextAsync(filePath)).Log!.Entries!);
        Assert.Equal(expectedText ?? Convert.ToBase64String(body), harEntry.Request!.PostData!.Text);
        Assert.Equal(expectedText ?? Convert.ToBase64String(body), harEntry.Response!.Content!.Text);

        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Equal(body, entry.RequestBody);
        Assert.Equal(body, entry.ResponseBody);
        Assert.Equal([contentType], entry.ResponseHeaders!["Content-Type"]);
    }

    [Fact]
    public async Task LoadAsync_TextThatItsCharsetCannotEncode_IsLoadedAsUtf8()
    {
        using var temporaryFile = TemporaryFile.Create("charset.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, BrowserArchive.Replace("café", "日本", StringComparison.Ordinal));

        var entry = Assert.Single(await new HarHttpRecordingStore(filePath).LoadAsync(CancellationToken.None));
        Assert.Equal("日本"u8.ToArray(), entry.ResponseBody);
        Assert.Equal(["text/plain; charset=utf-8"], entry.ResponseHeaders!["Content-Type"]);
    }

    [Fact]
    public async Task SaveAsync_WritesTheQueryStringAndTheHttpVersionOfTheRequest()
    {
        using var temporaryFile = TemporaryFile.Create("query.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        await store.SaveAsync([new() { Method = "GET", RequestUri = "https://example.com/a?x=1&y=a%20b=c&z&&x=", StatusCode = 200, HttpVersion = "2.0" }], CancellationToken.None);

        var harEntry = Assert.Single(HarDocument.Parse(await File.ReadAllTextAsync(filePath)).Log!.Entries!);
        Assert.Equal("HTTP/2.0", harEntry.Request!.HttpVersion);
        Assert.Equal([("x", "1"), ("y", "a%20b=c"), ("z", ""), ("x", "")], harEntry.Request.QueryString!.Select(parameter => (parameter.Name, parameter.Value)));
    }

    [Fact]
    public async Task RoundTrip_PreservesFinalRequestUriAndTrailingHeaders()
    {
        using var temporaryFile = TemporaryFile.Create("trailers.har");
        var filePath = (string)temporaryFile;
        var store = new HarHttpRecordingStore(filePath);
        await store.SaveAsync(
            [
                new()
                {
                    Method = "GET",
                    RequestUri = "https://example.com/a",
                    FinalRequestUri = "https://example.com/b",
                    StatusCode = 200,
                    ResponseTrailingHeaders = new(StringComparer.OrdinalIgnoreCase) { ["grpc-status"] = ["0"], ["x"] = ["1", "2"] },
                },
            ],
            CancellationToken.None);

        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Equal("https://example.com/b", entry.FinalRequestUri);
        Assert.Equal(["0"], entry.ResponseTrailingHeaders!["grpc-status"]);
        Assert.Equal(["1", "2"], entry.ResponseTrailingHeaders["x"]);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"log\":{\"entries\":[null]}}")]
    [InlineData("{\"log\":{\"entries\":[{}]}}")]
    public async Task LoadAsync_InvalidDocument_ThrowsInvalidDataException(string json)
    {
        using var temporaryFile = TemporaryFile.Create("invalid.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, json);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () => await new HarHttpRecordingStore(filePath).LoadAsync(CancellationToken.None));
        Assert.Contains("invalid.har", exception.Message);
    }

    // Without a Content-Type header, the client that reads the replayed body decodes it as UTF-8
    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"name":"X","value":"1"}]""")]
    public async Task LoadAsync_TextWithoutContentTypeHeader_IsLoadedAsUtf8(string headers)
    {
        using var temporaryFile = TemporaryFile.Create("no-content-type.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, $$$"""
            {"log":{"version":"1.2","creator":{"name":"Browser","version":"1"},"entries":[{"startedDateTime":"2024-01-01T00:00:00Z",
              "request":{"method":"GET","url":"https://example.com/"},
              "response":{"status":200,"headers":{{{headers}}},"content":{"size":4,"mimeType":"text/plain; charset=iso-8859-1","text":"café"} } }] } }
            """);

        using var handler = new HttpRecordingHandler(new HarHttpRecordingStore(filePath), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = new HttpClient(handler);

        Assert.Equal("café", await client.GetStringAsync("https://example.com/"));
    }

    [Fact]
    public async Task SaveAsync_LoadedDocumentWithoutCreator_KeepsTheBodiesDecoded()
    {
        using var temporaryFile = TemporaryFile.Create("no-creator.har");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, """
            {"log":{"version":"1.2","creator":null,"entries":[{"startedDateTime":"2024-01-01T00:00:00Z",
              "request":{"method":"GET","url":"https://example.com/"},
              "response":{"status":200,"headers":[{"name":"Content-Encoding","value":"gzip"}],"content":{"size":5,"mimeType":"text/plain","text":"hello"} } }] } }
            """);

        var store = new HarHttpRecordingStore(filePath);
        await store.SaveAsync(await store.LoadAsync(CancellationToken.None), CancellationToken.None);

        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Equal("hello"u8.ToArray(), entry.ResponseBody);
        Assert.Empty(entry.ResponseHeaders!);
    }

    // A small body can decompress to more than what the memory can hold, and the other recordings would be lost with it
    [Theory]
    [MemberData(nameof(ContentEncodings))]
    public async Task SaveAsync_BodyThatIsTooLargeOnceDecoded_KeepsTheBodyAndItsHeaders(string contentEncoding, Func<Stream, Stream> compress)
    {
        using var temporaryFile = TemporaryFile.Create("large.har");
        var filePath = (string)temporaryFile;
        var body = Compress(new byte[(100 * 1024 * 1024) + 1], compress);

        var store = new HarHttpRecordingStore(filePath);
        await store.SaveAsync([CreateCompressedEntry(contentEncoding, body)], CancellationToken.None);

        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Equal(body, entry.ResponseBody);
        Assert.Equal([contentEncoding], entry.ResponseHeaders!["Content-Encoding"]);
        Assert.Equal([body.Length.ToString(CultureInfo.InvariantCulture)], entry.ResponseHeaders["Content-Length"]);
    }

    private static HttpRecordingEntry CreateCompressedEntry(string contentEncoding, byte[] body) => new()
    {
        Method = "GET",
        RequestUri = "https://example.com/api",
        StatusCode = 200,
        ResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = ["application/json"],
            ["Content-Encoding"] = [contentEncoding],
            ["Content-Length"] = [body.Length.ToString(CultureInfo.InvariantCulture)],
        },
        ResponseBody = body,
    };

    private static byte[] Compress(ReadOnlySpan<byte> data, Func<Stream, Stream> compress)
    {
        using var output = new MemoryStream();
        using (var stream = compress(output))
        {
            stream.Write(data);
        }

        return output.ToArray();
    }

    [Fact]
    public async Task LoadAsync_HeaderWithManyValues_KeepsThemInOrder()
    {
        const int ValueCount = 20_000;
        using var temporaryFile = TemporaryFile.Create("headers.har");
        var headers = string.Join(',', Enumerable.Range(0, ValueCount).Select(i => $$"""{"name":"{{(i % 2 is 0 ? "Set-Cookie" : "set-cookie")}}","value":"{{i}}"}""").Prepend("""{"name":"Server","value":"a"}"""));
        await File.WriteAllTextAsync(temporaryFile, $$$"""
            {"log":{"version":"1.2","creator":{"name":"test","version":"1"},"entries":[{"startedDateTime":"2025-06-15T10:30:00Z","time":1,"request":{"method":"GET","url":"https://example.com/","httpVersion":"HTTP/1.1","headers":[]},"response":{"status":200,"statusText":"","httpVersion":"HTTP/1.1","headers":[{{{headers}}}]}}]}}
            """);

        var allocatedBefore = GC.GetTotalAllocatedBytes();
        var entry = Assert.Single(await new HarHttpRecordingStore(temporaryFile).LoadAsync(CancellationToken.None));

        // Copying the previous values for each value allocates 1.5 GB. The limit leaves room for the tests that run at the same time.
        Assert.InRange(GC.GetTotalAllocatedBytes() - allocatedBefore, 0L, 500_000_000L);
        Assert.NotNull(entry.ResponseHeaders);
        Assert.Equal(["Server", "Set-Cookie"], entry.ResponseHeaders.Keys);
        Assert.Equal(Enumerable.Range(0, ValueCount).Select(i => i.ToString(CultureInfo.InvariantCulture)), entry.ResponseHeaders["SET-COOKIE"]);
    }
}
