using System.Net;
using System.Text.Json;

namespace Meziantou.Framework.HttpArchive.Tests;

public sealed class HarEntryExtensionsTests
{
    [Fact]
    public void ToHttpRequestMessage_GetRequest()
    {
        var request = new HarRequest
        {
            Method = "GET",
            Url = "https://example.com/api/data?page=1",
            HttpVersion = "HTTP/1.1",
            Headers =
            [
                new HarHeader { Name = "Host", Value = "example.com" },
                new HarHeader { Name = "Accept", Value = "application/json" },
            ],
        };

        using var message = request.ToHttpRequestMessage();

        Assert.Equal(HttpMethod.Get, message.Method);
        Assert.Equal(new Uri("https://example.com/api/data?page=1"), message.RequestUri);
        Assert.Equal(new Version(1, 1), message.Version);
        Assert.Contains("application/json", message.Headers.GetValues("Accept"));
    }

    [Fact]
    public async Task ToHttpRequestMessage_PostWithBody()
    {
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/api/data",
            HttpVersion = "HTTP/2",
            Headers =
            [
                new HarHeader { Name = "Content-Type", Value = "application/json" },
            ],
            PostData = new HarPostData
            {
                MimeType = "application/json",
                Text = "{\"name\":\"test\"}",
            },
        };

        using var message = request.ToHttpRequestMessage();

        Assert.Equal(HttpMethod.Post, message.Method);
        Assert.Equal(new Version(2, 0), message.Version);
        Assert.NotNull(message.Content);
        var body = await message.Content.ReadAsStringAsync();
        Assert.Equal("{\"name\":\"test\"}", body);
    }

    [Fact]
    public void ToHttpResponseMessage_Basic()
    {
        var response = new HarResponse
        {
            Status = 200,
            StatusText = "OK",
            HttpVersion = "HTTP/1.1",
            Headers =
            [
                new HarHeader { Name = "X-Custom", Value = "test-value" },
                new HarHeader { Name = "Content-Type", Value = "text/html" },
            ],
            Content = new HarContent
            {
                Size = 13,
                MimeType = "text/html",
                Text = "<h1>Hello</h1>",
            },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.Equal(HttpStatusCode.OK, message.StatusCode);
        Assert.Equal("OK", message.ReasonPhrase);
        Assert.Equal(new Version(1, 1), message.Version);
        Assert.Contains("test-value", message.Headers.GetValues("X-Custom"));
    }

    [Fact]
    public async Task ToHttpResponseMessage_Base64Content()
    {
        var binaryData = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var base64 = Convert.ToBase64String(binaryData);

        var response = new HarResponse
        {
            Status = 200,
            StatusText = "OK",
            HttpVersion = "HTTP/1.1",
            Content = new HarContent
            {
                Size = binaryData.Length,
                MimeType = "image/png",
                Text = base64,
                Encoding = "base64",
            },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.NotNull(message.Content);
        var content = await message.Content.ReadAsByteArrayAsync();
        Assert.Equal(binaryData, content);
    }

    [Theory]
    [InlineData("HTTP/1.0", 1, 0)]
    [InlineData("HTTP/1.1", 1, 1)]
    [InlineData("HTTP/2", 2, 0)]
    [InlineData("HTTP/2.0", 2, 0)]
    [InlineData("h2", 2, 0)]
    [InlineData("h2c", 2, 0)]
    [InlineData("HTTP/3", 3, 0)]
    [InlineData("HTTP/3.0", 3, 0)]
    [InlineData("h3", 3, 0)]
    [InlineData("unknown", 1, 1)]
    public void HttpVersionMapping(string httpVersion, int expectedMajor, int expectedMinor)
    {
        var request = new HarRequest
        {
            Method = "GET",
            Url = "https://example.com",
            HttpVersion = httpVersion,
        };

        using var message = request.ToHttpRequestMessage();

        Assert.Equal(new Version(expectedMajor, expectedMinor), message.Version);
    }

    [Fact]
    public void ToHttpRequestMessage_FromEntry()
    {
        var entry = new HarEntry
        {
            Request = new HarRequest
            {
                Method = "GET",
                Url = "https://example.com",
                HttpVersion = "HTTP/1.1",
            },
        };

        using var message = entry.ToHttpRequestMessage();

        Assert.Equal(HttpMethod.Get, message.Method);
    }

    [Fact]
    public void ToHttpResponseMessage_FromEntry()
    {
        var entry = new HarEntry
        {
            Response = new HarResponse
            {
                Status = 404,
                StatusText = "Not Found",
                HttpVersion = "HTTP/1.1",
                Content = new HarContent
                {
                    MimeType = "text/plain",
                    Text = "Not Found",
                },
            },
        };

        using var message = entry.ToHttpResponseMessage();

        Assert.Equal(HttpStatusCode.NotFound, message.StatusCode);
    }

    [Fact]
    public void PostData_TryGetRawData_InvalidBase64()
    {
        var postData = new HarPostData
        {
            Text = "not!valid!base64",
            ExtensionData = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                [HarPostDataExtensions.DefaultEncodingExtensionName] = JsonDocument.Parse("\"base64\"").RootElement.Clone(),
            },
        };

        Assert.False(postData.TryGetRawData(out var rawData));
        Assert.Null(rawData);
    }

    [Fact]
    public void PostData_TryGetRawData_UnknownEncoding()
    {
        var postData = new HarPostData
        {
            Text = "48656c6c6f",
            ExtensionData = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                [HarPostDataExtensions.DefaultEncodingExtensionName] = JsonDocument.Parse("\"hex\"").RootElement.Clone(),
            },
        };

        Assert.False(postData.TryGetRawData(out var rawData));
        Assert.Null(rawData);
    }

    [Fact]
    public void PostData_TryGetRawData_CustomEncodingExtensionName()
    {
        var binaryData = new byte[] { 0x00, 0xFF };
        var postData = new HarPostData
        {
            Text = Convert.ToBase64String(binaryData),
            ExtensionData = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["_encoding"] = JsonDocument.Parse("\"base64\"").RootElement.Clone(),
            },
        };

        Assert.True(postData.TryGetRawData(out var rawData, "_encoding"));
        Assert.Equal(binaryData, rawData);
    }

    [Fact]
    public void PostData_TryGetRawData_Utf8()
    {
        var postData = new HarPostData
        {
            Text = "test",
        };

        Assert.True(postData.TryGetRawData(out var rawData));
        Assert.Equal("test"u8.ToArray(), rawData);
    }

    [Fact]
    public void PostData_TryGetRawData_Base64EncodingExtension()
    {
        var binaryData = new byte[] { 0x00, 0x01, 0x7F, 0x80, 0xFF };
        var postData = new HarPostData
        {
            Text = Convert.ToBase64String(binaryData),
            ExtensionData = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                [HarPostDataExtensions.DefaultEncodingExtensionName] = JsonDocument.Parse("\"base64\"").RootElement.Clone(),
            },
        };

        Assert.True(postData.TryGetRawData(out var rawData));
        Assert.Equal(binaryData, rawData);
    }

    [Fact]
    public void PostData_TryGetRawData_NoText()
    {
        var postData = new HarPostData();

        Assert.False(postData.TryGetRawData(out var rawData));
        Assert.Null(rawData);
    }

    [Fact]
    public void RealWorldHar_EveryEntryConvertsWithoutThrowing()
    {
        var document = LoadChromeHar();

        Assert.HasCount(6, document.Log!.Entries!);

        foreach (var entry in document.Log!.Entries!)
        {
            using var request = entry.ToHttpRequestMessage();
            using var response = entry.ToHttpResponseMessage();

            Assert.NotNull(request.RequestUri);
            Assert.NotNull(response.Content);
        }
    }

    [Fact]
    public void RealWorldHar_ContentTypeIsNeverDuplicated()
    {
        var document = LoadChromeHar();

        foreach (var entry in document.Log!.Entries!)
        {
            using var response = entry.ToHttpResponseMessage();
            if (response.Content.Headers.TryGetValues("Content-Type", out var values))
            {
                Assert.Single(values);
            }
        }
    }

    [Fact]
    public void ToHttpResponseMessage_MimeTypeWithCharset()
    {
        var response = new HarResponse
        {
            Status = 200,
            HttpVersion = "http/2.0",
            Content = new HarContent { MimeType = "text/html; charset=utf-8", Text = "<h1>Hi</h1>" },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.Equal("text/html; charset=utf-8", Assert.Single(message.Content.Headers.GetValues("Content-Type")));
    }

    [Fact]
    public void ToHttpResponseMessage_EmptyMimeType()
    {
        var response = new HarResponse
        {
            Status = 304,
            HttpVersion = "http/2.0",
            Content = new HarContent { MimeType = "" },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.False(message.Content.Headers.Contains("Content-Type"));
    }

    [Fact]
    public void ToHttpResponseMessage_HeaderWinsOverMimeType()
    {
        var response = new HarResponse
        {
            Status = 200,
            HttpVersion = "http/2.0",
            Headers = [new HarHeader { Name = "Content-Type", Value = "application/json; charset=utf-8" }],
            Content = new HarContent { MimeType = "application/json", Text = "{}" },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.Equal("application/json; charset=utf-8", Assert.Single(message.Content.Headers.GetValues("Content-Type")));
    }

    [Fact]
    public async Task ToHttpResponseMessage_InvalidBase64FallsBackToRawText()
    {
        var response = new HarResponse
        {
            Status = 200,
            HttpVersion = "http/2.0",
            Content = new HarContent { MimeType = "image/png", Text = "not!valid!base64", Encoding = "base64" },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.Equal("not!valid!base64", await message.Content.ReadAsStringAsync());
    }

    [Fact]
    public void ToHttpRequestMessage_PostDataMimeTypeWithCharset()
    {
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/login",
            HttpVersion = "http/2.0",
            PostData = new HarPostData { MimeType = "application/x-www-form-urlencoded;charset=UTF-8", Text = "a=1" },
        };

        using var message = request.ToHttpRequestMessage();

        Assert.NotNull(message.Content);
        Assert.Single(message.Content.Headers.GetValues("Content-Type"));
        Assert.Equal("application/x-www-form-urlencoded", message.Content.Headers.ContentType?.MediaType);
        Assert.Equal("UTF-8", message.Content.Headers.ContentType?.CharSet);
    }

    [Fact]
    public void ToHttpResponseMessage_DoesNotReplayRecordedContentLength()
    {
        var response = new HarResponse
        {
            Status = 200,
            HttpVersion = "http/2.0",
            Headers =
            [
                new HarHeader { Name = "Content-Length", Value = "648" },
                new HarHeader { Name = "Content-Type", Value = "text/plain" },
            ],
            Content = new HarContent { MimeType = "text/plain", Text = "hello" },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.Equal(5, message.Content.Headers.ContentLength);
        Assert.Equal("5", Assert.Single(message.Content.Headers.GetValues("Content-Length")));
    }

    [Fact]
    public void ToHttpResponseMessage_DoesNotReplayContentEncoding()
    {
        var response = new HarResponse
        {
            Status = 200,
            HttpVersion = "http/2.0",
            Headers = [new HarHeader { Name = "Content-Encoding", Value = "gzip" }],
            Content = new HarContent { MimeType = "text/plain", Text = "already decoded" },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.False(message.Content.Headers.Contains("Content-Encoding"));
    }

    [Fact]
    public async Task RealWorldHar_GzippedEntryHasConsistentContentLength()
    {
        var document = LoadChromeHar();
        var entry = document.Log!.Entries![0];

        Assert.Equal("648", entry.Response!.Headers!.Single(h => string.Equals(h.Name, "content-length", StringComparison.OrdinalIgnoreCase)).Value);

        using var message = entry.ToHttpResponseMessage();
        var body = await message.Content.ReadAsByteArrayAsync();

        Assert.Equal(body.Length, message.Content.Headers.ContentLength);
        Assert.False(message.Content.Headers.Contains("Content-Encoding"));
    }

    [Fact]
    public async Task ToHttpRequestMessage_RecordedContentLengthDoesNotBreakSending()
    {
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/upload",
            HttpVersion = "http/1.1",
            Headers = [new HarHeader { Name = "Content-Length", Value = "99999" }],
            PostData = new HarPostData { MimeType = "text/plain", Text = "abc" },
        };

        using var message = request.ToHttpRequestMessage();

        Assert.NotNull(message.Content);
        var body = await message.Content.ReadAsByteArrayAsync();
        Assert.Equal(body.Length, message.Content.Headers.ContentLength);
    }

    [Fact]
    public async Task ToHttpRequestMessage_RebuildsBodyFromParams()
    {
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/login",
            HttpVersion = "http/2.0",
            PostData = new HarPostData
            {
                MimeType = "application/x-www-form-urlencoded;charset=UTF-8",
                Params =
                [
                    new HarPostDataParameter { Name = "username", Value = "someone%40example.com" },
                    new HarPostDataParameter { Name = "remember", Value = "on" },
                ],
            },
        };

        using var message = request.ToHttpRequestMessage();

        Assert.NotNull(message.Content);
        Assert.Equal("username=someone%40example.com&remember=on", await message.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ToHttpRequestMessage_TextWinsOverParams()
    {
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/login",
            HttpVersion = "http/2.0",
            PostData = new HarPostData
            {
                MimeType = "application/x-www-form-urlencoded",
                Text = "a=1&b=2",
                Params = [new HarPostDataParameter { Name = "ignored", Value = "x" }],
            },
        };

        using var message = request.ToHttpRequestMessage();

        Assert.NotNull(message.Content);
        Assert.Equal("a=1&b=2", await message.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ToHttpRequestMessage_MultipartParamsProduceAnEmptyBody()
    {
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/upload",
            HttpVersion = "http/2.0",
            PostData = new HarPostData
            {
                MimeType = "multipart/form-data; boundary=----WebKitFormBoundaryABC",
                Params = [new HarPostDataParameter { Name = "file", FileName = "a.txt", ContentType = "text/plain" }],
            },
        };

        using var message = request.ToHttpRequestMessage();

        Assert.NotNull(message.Content);
        Assert.Empty(await message.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public void ToHttpRequestMessage_KeepsContentHeadersWhenBodyWasNotCaptured()
    {
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/upload",
            HttpVersion = "http/2.0",
            Headers = [new HarHeader { Name = "Content-Type", Value = "application/octet-stream" }],
        };

        using var message = request.ToHttpRequestMessage();

        Assert.NotNull(message.Content);
        Assert.Equal("application/octet-stream", message.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public void ToHttpRequestMessage_NoContentHeadersLeavesContentNull()
    {
        var request = new HarRequest
        {
            Method = "GET",
            Url = "https://example.com/",
            HttpVersion = "http/2.0",
            Headers = [new HarHeader { Name = "Accept", Value = "*/*" }],
        };

        using var message = request.ToHttpRequestMessage();

        Assert.Null(message.Content);
    }

    [Fact]
    public async Task RealWorldHar_FormPostKeepsItsBody()
    {
        var document = LoadChromeHar();
        var entry = document.Log!.Entries!.Single(e => e.Request!.Url!.EndsWith("/login", StringComparison.Ordinal));

        Assert.Null(entry.Request!.PostData!.Text);

        using var message = entry.ToHttpRequestMessage();

        Assert.NotNull(message.Content);
        Assert.Equal("username=someone%40example.com&password=redacted&remember=on", await message.Content.ReadAsStringAsync());
    }

    [Fact]
    public void ToHttpRequestMessage_SynthesizesCookieHeaderFromCookieList()
    {
        var request = new HarRequest
        {
            Method = "GET",
            Url = "https://example.com/",
            HttpVersion = "http/2.0",
            Cookies =
            [
                new HarCookie { Name = "session", Value = "abc123" },
                new HarCookie { Name = "theme", Value = "dark" },
            ],
        };

        using var message = request.ToHttpRequestMessage();

        Assert.Equal("session=abc123; theme=dark", Assert.Single(message.Headers.GetValues("Cookie")));
    }

    [Fact]
    public void ToHttpRequestMessage_KeepsTheRecordedCookieHeader()
    {
        var request = new HarRequest
        {
            Method = "GET",
            Url = "https://example.com/",
            HttpVersion = "http/2.0",
            Headers = [new HarHeader { Name = "Cookie", Value = "session=fromheader" }],
            Cookies = [new HarCookie { Name = "session", Value = "fromlist" }],
        };

        using var message = request.ToHttpRequestMessage();

        Assert.Equal("session=fromheader", Assert.Single(message.Headers.GetValues("Cookie")));
    }

    [Fact]
    public void ToHttpResponseMessage_SynthesizesSetCookieHeaders()
    {
        var response = new HarResponse
        {
            Status = 200,
            HttpVersion = "http/2.0",
            Cookies =
            [
                new HarCookie
                {
                    Name = "session",
                    Value = "abc123",
                    Path = "/",
                    Domain = "example.com",
                    Expires = new DateTimeOffset(2026, 9, 27, 9, 14, 22, TimeSpan.Zero),
                    HttpOnly = true,
                    Secure = true,
                },
                new HarCookie { Name = "theme", Value = "dark" },
            ],
            Content = new HarContent { MimeType = "text/plain", Text = "ok" },
        };

        using var message = response.ToHttpResponseMessage();

        var values = message.Headers.GetValues("Set-Cookie").ToList();
        Assert.HasCount(2, values);
        Assert.Equal("session=abc123; Path=/; Domain=example.com; Expires=Sun, 27 Sep 2026 09:14:22 GMT; HttpOnly; Secure", values[0]);
        Assert.Equal("theme=dark", values[1]);
    }

    [Fact]
    public void RealWorldHar_DoesNotDuplicateRecordedCookieHeaders()
    {
        var document = LoadChromeHar();
        var entry = document.Log!.Entries![0];

        using var request = entry.ToHttpRequestMessage();
        using var response = entry.ToHttpResponseMessage();

        Assert.Equal("session=abc123; theme=dark", Assert.Single(request.Headers.GetValues("Cookie")));
        Assert.Single(response.Headers.GetValues("Set-Cookie"));
    }

    [Fact]
    public void ToHttpRequestMessage_NullRequest_Throws()
    {
        var entry = new HarEntry { Request = null };

        Assert.Throws<InvalidOperationException>(entry.ToHttpRequestMessage);
    }

    [Fact]
    public void ToHttpResponseMessage_NullResponse_Throws()
    {
        var entry = new HarEntry { Response = null };

        Assert.Throws<InvalidOperationException>(entry.ToHttpResponseMessage);
    }

    [Fact]
    public void ToHttpRequestMessage_NullMethod_Throws()
    {
        var request = new HarRequest { Method = null, Url = "https://example.com/" };

        Assert.Throws<InvalidOperationException>(request.ToHttpRequestMessage);
    }

    [Fact]
    public void ToHttpRequestMessage_NullUrl_Throws()
    {
        var request = new HarRequest { Method = "GET", Url = null };

        Assert.Throws<InvalidOperationException>(request.ToHttpRequestMessage);
    }

    [Fact]
    public async Task ToHttpRequestMessage_NullHeadersCookiesAndMimeType()
    {
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/",
            HttpVersion = null,
            Headers = null,
            Cookies = null,
            PostData = new HarPostData { MimeType = null, Text = "body" },
        };

        using var message = request.ToHttpRequestMessage();

        Assert.Equal(new Version(1, 1), message.Version);
        Assert.NotNull(message.Content);
        Assert.Null(message.Content.Headers.ContentType);
        Assert.Equal("body", await message.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ToHttpResponseMessage_NullContentHeadersAndCookies()
    {
        var response = new HarResponse
        {
            Status = 204,
            StatusText = null,
            Content = null,
            Headers = null,
            Cookies = null,
        };

        using var message = response.ToHttpResponseMessage();

        Assert.Equal(HttpStatusCode.NoContent, message.StatusCode);
        Assert.NotNull(message.Content);
        Assert.Empty(await message.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Documentation_ConvertRequest()
    {
        #region HarEntry_ConvertRequest
        var entry = new HarEntry
        {
            Request = new HarRequest
            {
                Method = "POST",
                Url = "https://example.com/api/items",
                HttpVersion = "HTTP/2",
                Headers =
                [
                    new HarHeader { Name = "Accept", Value = "application/json" },
                    new HarHeader { Name = "Content-Length", Value = "999" },
                ],
                PostData = new HarPostData { MimeType = "application/json", Text = """{"name":"pen"}""" },
            },
        };

        using var request = entry.ToHttpRequestMessage();

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://example.com/api/items"), request.RequestUri);
        Assert.Equal(new Version(2, 0), request.Version);
        Assert.Equal(["application/json"], request.Headers.GetValues("Accept"));

        // The body comes from postData; its MIME type becomes the Content-Type header
        Assert.Equal("""{"name":"pen"}""", await request.Content!.ReadAsStringAsync());
        Assert.Equal("application/json", request.Content.Headers.ContentType!.MediaType);

        // The recorded Content-Length is not replayed: it is computed from the body
        Assert.Equal(14, request.Content.Headers.ContentLength);
        #endregion
    }

    [Fact]
    public async Task Documentation_ConvertResponse()
    {
        #region HarEntry_ConvertResponse
        var entry = new HarEntry
        {
            Response = new HarResponse
            {
                Status = 200,
                StatusText = "OK",
                HttpVersion = "HTTP/1.1",
                Headers = [new HarHeader { Name = "Cache-Control", Value = "max-age=60" }],
                Cookies = [new HarCookie { Name = "theme", Value = "dark", Path = "/" }],
                Content = new HarContent
                {
                    MimeType = "image/png",
                    Encoding = "base64",
                    Text = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]),
                },
            },
        };

        using var response = entry.ToHttpResponseMessage();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("max-age=60", response.Headers.CacheControl!.ToString());
        Assert.Equal(["theme=dark; Path=/"], response.Headers.GetValues("Set-Cookie"));

        // The base64 text is decoded
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        #endregion
    }

    [Fact]
    public async Task Documentation_Charset()
    {
        #region HarResponse_Charset
        var harResponse = new HarResponse
        {
            Status = 200,
            Headers = [new HarHeader { Name = "Content-Type", Value = "text/html; charset=iso-8859-1" }],
            Content = new HarContent { MimeType = "text/html", Text = "café" },
        };

        using var response = harResponse.ToHttpResponseMessage();
        Assert.Equal("iso-8859-1", response.Content.Headers.ContentType!.CharSet);
        Assert.Equal([0x63, 0x61, 0x66, 0xE9], await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("café", await response.Content.ReadAsStringAsync());

        // ISO-8859-1 cannot represent this text: the message is in UTF-8, and says so
        harResponse.Content.Text = "日本語";

        using var utf8Response = harResponse.ToHttpResponseMessage();
        Assert.Equal("utf-8", utf8Response.Content.Headers.ContentType!.CharSet);
        Assert.Equal("日本語", await utf8Response.Content.ReadAsStringAsync());
        #endregion
    }

    [Fact]
    public async Task Documentation_FormParams()
    {
        #region HarRequest_FormParams
        var harRequest = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/login",
            PostData = new HarPostData
            {
                MimeType = "application/x-www-form-urlencoded",
                Params =
                [
                    new HarPostDataParameter { Name = "user", Value = "someone%40example.com" },
                    new HarPostDataParameter { Name = "remember", Value = "on" },
                ],
            },
        };

        using var request = harRequest.ToHttpRequestMessage();

        // The parameters are joined as recorded: they are already percent-encoded
        Assert.Equal("user=someone%40example.com&remember=on", await request.Content!.ReadAsStringAsync());
        #endregion
    }

    [Fact]
    public void Documentation_PostDataRawData()
    {
        #region HarPostData_TryGetRawData
        var document = HarDocument.Parse("""
            {
              "log": {
                "entries": [
                  {
                    "request": {
                      "method": "POST",
                      "url": "https://example.com/upload",
                      "postData": { "mimeType": "application/octet-stream", "text": "AAF/gP8=", "x-meziantou-encoding": "base64" }
                    }
                  }
                ]
              }
            }
            """);

        var postData = document.Log!.Entries![0].Request!.PostData;

        Assert.True(postData.TryGetRawData(out var bytes));
        Assert.Equal([0x00, 0x01, 0x7F, 0x80, 0xFF], bytes);
        #endregion
    }

    [Theory]
    // .NET knows the charset, and it can represent the text
    [InlineData("text/html; charset=iso-8859-1", "café", "iso-8859-1", new byte[] { 0x63, 0x61, 0x66, 0xE9 })]
    [InlineData("text/html; charset=\"ISO-8859-1\"", "café", "\"ISO-8859-1\"", new byte[] { 0x63, 0x61, 0x66, 0xE9 })]
    [InlineData("text/html; charset=utf-16", "é", "utf-16", new byte[] { 0xE9, 0x00 })]
    [InlineData("text/html; charset=us-ascii", "abc", "us-ascii", new byte[] { 0x61, 0x62, 0x63 })]
    [InlineData("text/html; charset=UTF-8", "é", "UTF-8", new byte[] { 0xC3, 0xA9 })]
    [InlineData("text/html", "é", null, new byte[] { 0xC3, 0xA9 })]
    // The charset cannot represent the text
    [InlineData("text/html; charset=iso-8859-1", "€", "utf-8", new byte[] { 0xE2, 0x82, 0xAC })]
    [InlineData("text/html; charset=us-ascii", "é", "utf-8", new byte[] { 0xC3, 0xA9 })]
    // .NET does not know the charset
    [InlineData("text/html; charset=unknown", "é", "utf-8", new byte[] { 0xC3, 0xA9 })]
    [InlineData("text/html; charset=utf-7", "é", "utf-8", new byte[] { 0xC3, 0xA9 })]
    [InlineData("text/html; charset=\"\"", "é", "utf-8", new byte[] { 0xC3, 0xA9 })]
    // There is no text to describe
    [InlineData("text/html; charset=unknown", "", "unknown", new byte[0])]
    public async Task TextIsEncodedWithTheCharsetOfTheContentType(string contentType, string text, string? expectedCharset, byte[] expectedBytes)
    {
        foreach (var useHeader in new[] { true, false })
        {
            List<HarHeader> headers = useHeader ? [new HarHeader { Name = "content-type", Value = contentType }] : [];
            var mimeType = useHeader ? "text/html" : contentType;
            using var request = new HarRequest { Method = "POST", Url = "https://example.com/", Headers = headers, PostData = new HarPostData { MimeType = mimeType, Text = text } }.ToHttpRequestMessage();
            using var response = new HarResponse { Status = 200, Headers = headers, Content = new HarContent { MimeType = mimeType, Text = text } }.ToHttpResponseMessage();

            foreach (var content in new[] { request.Content!, response.Content })
            {
                Assert.Equal(expectedBytes, await content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
                Assert.Equal(text, await content.ReadAsStringAsync(TestContext.Current.CancellationToken));
                Assert.Equal("text/html", content.Headers.ContentType!.MediaType);
                Assert.Equal(expectedCharset, content.Headers.ContentType.CharSet);
            }
        }
    }

    [Theory]
    [InlineData("windows-1252", "€é", "windows-1252")]
    [InlineData("windows-1252", "日本語", "utf-8")]
    [InlineData("shift_jis", "日本語", "shift_jis")]
    [InlineData("iso-2022-jp", "日本語", "iso-2022-jp")]
    // The encoding replaces the half-width katakana with full-width ones, without an error
    [InlineData("iso-2022-jp", "ｶﾅ", "utf-8")]
    public async Task ToHttpResponseMessage_CodePages(string charset, string text, string expectedCharset)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var response = new HarResponse { Status = 200, Content = new HarContent { MimeType = "text/html; charset=" + charset, Text = text } };

        using var message = response.ToHttpResponseMessage();

        Assert.Equal(text, await message.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(expectedCharset, message.Content.Headers.ContentType!.CharSet);
    }

    [Fact]
    public async Task ToHttpResponseMessage_ReplacedCharsetKeepsTheOtherParameters()
    {
        var response = new HarResponse
        {
            Status = 200,
            Headers =
            [
                new HarHeader { Name = "Content-Type", Value = "text/plain; format=flowed; charset=unknown; delsp=yes" },
                new HarHeader { Name = "Content-Language", Value = "fr" },
            ],
            Content = new HarContent { Text = "é" },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.Equal("text/plain; format=flowed; charset=utf-8; delsp=yes", Assert.Single(message.Content.Headers.GetValues("Content-Type")));
        Assert.Equal(["fr"], message.Content.Headers.GetValues("Content-Language"));
        Assert.Equal("é", await message.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ToHttpResponseMessage_Base64ContentKeepsItsCharset()
    {
        var response = new HarResponse
        {
            Status = 200,
            Content = new HarContent { MimeType = "text/plain; charset=windows-1252", Text = Convert.ToBase64String([0x80]), Encoding = "base64" },
        };

        using var message = response.ToHttpResponseMessage();

        Assert.Equal([0x80], await message.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal("windows-1252", message.Content.Headers.ContentType!.CharSet);
    }

    [Fact]
    public void Convert_NullInTheLists_IsSkipped()
    {
        var document = HarDocument.Parse("""
            {
              "log": {
                "entries": [
                  {
                    "request": {
                      "method": "POST",
                      "url": "https://example.com/",
                      "headers": [null, { "name": "Accept", "value": "*/*" }],
                      "cookies": [null, { "name": "a", "value": "1" }, null, { "name": "b", "value": "2" }],
                      "postData": { "mimeType": "application/x-www-form-urlencoded", "params": [null, { "name": "c", "value": "3" }] }
                    },
                    "response": { "status": 200, "headers": [null], "cookies": [null, { "name": "d", "value": "4" }] }
                  },
                  { "request": { "method": "GET", "url": "https://example.com/", "headers": [null], "cookies": [null] } }
                ]
              }
            }
            """);

        using var request = document.Log!.Entries![0].ToHttpRequestMessage();
        using var response = document.Log.Entries[0].ToHttpResponseMessage();
        using var requestWithoutCookies = document.Log.Entries[1].ToHttpRequestMessage();

        Assert.Equal(["*/*"], request.Headers.GetValues("Accept"));
        Assert.Equal(["a=1; b=2"], request.Headers.GetValues("Cookie"));
        Assert.Equal(3, request.Content!.Headers.ContentLength);
        Assert.Equal(["d=4"], response.Headers.GetValues("Set-Cookie"));
        Assert.False(requestWithoutCookies.Headers.Contains("Cookie"));
    }

    [Theory]
    [InlineData("a\r\nX-Other: b")]
    [InlineData("a\nX-Other: b")]
    [InlineData("a\rb")]
    [InlineData("a\0b")]
    [InlineData("a\r\n b")]
    [InlineData("a\n")]
    public async Task Convert_ValuesThatCannotBeAHeader_AreSkipped(string value)
    {
        var entry = new HarEntry
        {
            Request = new HarRequest
            {
                Method = "POST",
                Url = "https://example.com/",
                Headers =
                [
                    new HarHeader { Name = "Accept", Value = "*/*" },
                    new HarHeader { Name = "Host", Value = value },
                    new HarHeader { Name = "X-Value", Value = value },
                    new HarHeader { Name = value, Value = "name" },
                    new HarHeader { Name = "Content-Language", Value = value },
                ],
                Cookies = [new HarCookie { Name = "a", Value = value }, new HarCookie { Name = "b", Value = "2" }, new HarCookie { Name = value, Value = "3" }],
                PostData = new HarPostData { MimeType = "text/plain;" + value, Text = value },
            },
            Response = new HarResponse
            {
                Status = 200,
                Headers = [new HarHeader { Name = "X-Value", Value = value }, new HarHeader { Name = "Content-Type", Value = value }],
                Cookies = [new HarCookie { Name = "a", Value = "1", Path = value }, new HarCookie { Name = "b", Value = "2", Domain = value }, new HarCookie { Name = "c", Value = "3" }],
                Content = new HarContent { MimeType = "text/html", Text = value },
            },
        };

        using var request = entry.ToHttpRequestMessage();
        Assert.Equal(["Accept: */*", "Cookie: b=2"], GetHeaders(request.Headers));
        Assert.Empty(GetHeaders(request.Content!.Headers));
        Assert.Equal(value, await request.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        using var response = entry.ToHttpResponseMessage();
        Assert.Equal(["Set-Cookie: c=3"], GetHeaders(response.Headers));
        Assert.Equal(["Content-Type: text/html"], GetHeaders(response.Content.Headers));
        Assert.Equal(value, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        static string[] GetHeaders(System.Net.Http.Headers.HttpHeaders headers) => [.. headers.NonValidated.Select(header => $"{header.Key}: {header.Value}")];
    }

    [Fact]
    public async Task ToHttpRequestMessage_MultipartText_KeepsItsLineBreaks()
    {
        const string Body = "--boundary\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\nline 1\nline 2\r\n--boundary--\r\n";
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/",
            Headers = [new HarHeader { Name = "Content-Type", Value = "multipart/form-data; boundary=boundary" }],
            PostData = new HarPostData { MimeType = "multipart/form-data; boundary=boundary", Text = Body, Params = [new HarPostDataParameter { Name = "a", Value = "line 1\nline 2" }] },
        };

        using var message = request.ToHttpRequestMessage();
        Assert.Equal("multipart/form-data; boundary=boundary", message.Content!.Headers.ContentType!.ToString());
        Assert.Equal(Body, await message.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("base64")]
    [InlineData("BASE64")]
    public async Task ToHttpRequestMessage_Base64Text_IsDecoded(string encoding)
    {
        var request = CreateRequestWithEncoding("AAF/gP8=", encoding);

        using var message = request.ToHttpRequestMessage();

        Assert.Equal([0x00, 0x01, 0x7F, 0x80, 0xFF], await message.Content!.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(5, message.Content.Headers.ContentLength);
        Assert.Equal("text/plain; charset=utf-16", Assert.Single(message.Content.Headers.GetValues("Content-Type")));
    }

    [Theory]
    [InlineData("not!valid!base64", "base64")]
    [InlineData("48656c6c6f", "hex")]
    public async Task ToHttpRequestMessage_TextThatCannotBeDecoded_IsUsedAsText(string text, string encoding)
    {
        var request = CreateRequestWithEncoding(text, encoding);

        using var message = request.ToHttpRequestMessage();

        Assert.Equal(text, await message.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("text/plain; charset=utf-16", Assert.Single(message.Content.Headers.GetValues("Content-Type")));
    }

    [Theory]
    [InlineData("application/x-www-form-urlencoded", "a=1&b=2")]
    [InlineData("Application/X-WWW-Form-Urlencoded", "a=1&b=2")]
    [InlineData("application/x-www-form-urlencoded; charset=UTF-8", "a=1&b=2")]
    [InlineData("application/x-www-form-urlencoded ; charset=UTF-8", "a=1&b=2")]
    [InlineData("application/x-www-form-urlencoded;", "a=1&b=2")]
    [InlineData("application/x-www-form-urlencoded; =", "a=1&b=2")]
    [InlineData("application/x-www-form-urlencoded-extra", "")]
    [InlineData("application/x-www-form-urlencoded-extra; charset=UTF-8", "")]
    public async Task ToHttpRequestMessage_RebuildsBodyFromParamsOnlyForTheFormMediaType(string mimeType, string expectedBody)
    {
        var request = new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/",
            PostData = new HarPostData
            {
                MimeType = mimeType,
                Params = [new HarPostDataParameter { Name = "a", Value = "1" }, new HarPostDataParameter { Name = "b", Value = "2" }],
            },
        };

        using var message = request.ToHttpRequestMessage();

        Assert.Equal(expectedBody, await message.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(new byte[] { (byte)'"', 0xFF, (byte)'"' })]
    [InlineData(new byte[] { (byte)'"', (byte)'\\', (byte)'u', (byte)'d', (byte)'8', (byte)'0', (byte)'0', (byte)'"' })]
    public async Task PostData_EncodingThatIsNotAValidText_IsUnknown(byte[] encodingJson)
    {
        using var encoding = JsonDocument.Parse(encodingJson);
        var request = CreateRequestWithEncoding("AAF/gP8=", "base64");
        request.PostData!.ExtensionData![HarPostDataExtensions.DefaultEncodingExtensionName] = encoding.RootElement;

        Assert.False(request.PostData.TryGetRawData(out _));

        using var message = request.ToHttpRequestMessage();
        Assert.Equal("AAF/gP8=", await message.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static HarRequest CreateRequestWithEncoding(string text, string encoding)
    {
        return new HarRequest
        {
            Method = "POST",
            Url = "https://example.com/",
            Headers = [new HarHeader { Name = "Content-Type", Value = "text/plain; charset=utf-16" }, new HarHeader { Name = "Content-Length", Value = "999" }],
            PostData = new HarPostData
            {
                MimeType = "text/plain",
                Text = text,
                ExtensionData = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    [HarPostDataExtensions.DefaultEncodingExtensionName] = JsonSerializer.SerializeToElement(encoding),
                },
            },
        };
    }

    private static HarDocument LoadChromeHar()
    {
        using var stream = typeof(HarEntryExtensionsTests).Assembly.GetManifestResourceStream("files/chrome-devtools.har")!;
        return HarDocument.Parse(stream);
    }
}
