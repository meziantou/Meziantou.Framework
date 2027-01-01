using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.HttpArchive.Fuzz;

/// <summary>
/// A document is read or rejected with a <see cref="JsonException"/> (an <see cref="InvalidOperationException"/> for the JSON
/// <c>null</c>), with the same result from a string and from a stream, whatever the size of its reads. Any document that is
/// read can be written, in any way, and is the same once read again, with its unknown fields: a <c>null</c> is not written, so
/// only the default values of the missing fields are added. Its entries convert to messages whose text is the text of the
/// archive, or throw the documented exceptions.
/// </summary>
public static partial class HttpArchiveFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "{", "}", "[", "]", ":", ",", "null", "true", "false", "\"\"", "0", "-1", "1.0", "1e3", "1.5", "1e999", "1e6854775808", "9223372036854775807.0", "9223372036854775808", "2147483648", "\\u00e9", "\\ud800", "\\n", "\\r", "\\u0000", "\\\"",
        "\"log\":", "\"version\":", "\"creator\":", "\"browser\":", "\"name\":", "\"pages\":", "\"startedDateTime\":", "\"id\":", "\"title\":", "\"pageTimings\":", "\"onContentLoad\":", "\"onLoad\":",
        "\"entries\":", "\"pageref\":", "\"time\":", "\"request\":", "\"response\":", "\"cache\":", "\"timings\":", "\"serverIPAddress\":", "\"connection\":", "\"comment\":",
        "\"method\":", "\"url\":", "\"httpVersion\":", "\"cookies\":", "\"headers\":", "\"queryString\":", "\"postData\":", "\"headersSize\":", "\"bodySize\":",
        "\"status\":", "\"statusText\":", "\"content\":", "\"redirectURL\":", "\"value\":", "\"path\":", "\"domain\":", "\"expires\":", "\"httpOnly\":", "\"secure\":",
        "\"params\":", "\"text\":", "\"fileName\":", "\"contentType\":", "\"size\":", "\"compression\":", "\"mimeType\":", "\"encoding\":", "\"base64\"", "\"x-meziantou-encoding\":", "\"_custom\":",
        "\"beforeRequest\":", "\"afterRequest\":", "\"lastAccess\":", "\"eTag\":", "\"hitCount\":", "\"blocked\":", "\"dns\":", "\"connect\":", "\"send\":", "\"wait\":", "\"receive\":", "\"ssl\":",
        "\"GET\"", "\"POST\"", "\"https://example.com/\"", "\"HTTP/1.1\"", "\"h2\"", "\"Content-Type\"", "\"Cookie\"", "\"Set-Cookie\"", "\"Content-Length\"",
        "\"2024-01-15T10:00:00.000Z\"", "\"Session\"", "\"Wed, 21 Oct 2026 07:28:00 GMT\"",
        "text/html", "application/x-www-form-urlencoded", "; charset=", "utf-8", "iso-8859-1", "utf-16", "utf-32", "us-ascii", "utf-7", "unknown", "AAF/gP8=",
    ];

    private static readonly string[] CharsetTokens =
    [
        "text/html", "text/plain", "multipart/form-data", "; ", ";", "=", "\"", "\\", ",", "/", "\0", "\n", "charset=", "boundary=", "utf-8", "utf8", "iso-8859-1", "latin1", "us-ascii", "ascii", "utf-16", "utf-16BE", "utf-16LE",
        "utf-32", "utf-32BE", "utf-7", "windows-1252", "shift_jis", "iso-2022-jp", "euc-kr", "gb18030", "big5", "unknown", "é", "ｶﾅ", "€", "日本語", "\U0001F600", "\uFEFF", "\uFFFE", "\uD800", "\uDC00", "\u0080",
    ];

    private static readonly string[] ExpirationTokens =
    [
        "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun", "Wednesday", "Jan", "Feb", "Oct", "Dec", ", ", " ", "-", ":", "GMT", "UTC", "T", "Z", "+00:00", "-14:00", "00:00:00", "23:59:60", "0001", "1970", "2026", "9999", "69", "70", "Session",
    ];

    // The media types of the seeds of the charset target. The text of the archive follows
    private static readonly string[] ContentTypes =
    [
        "", "text/html", "text/html; charset=utf-8", "text/html; charset=\"UTF-8\"", "text/html; charset=iso-8859-1", "text/html;charset=us-ascii", "text/html; charset=utf-16", "text/html; charset=utf-16BE",
        "text/html; charset=utf-32", "text/html; charset=utf-7", "text/html; charset=windows-1252", "text/html; charset=shift_jis", "text/html; charset=iso-2022-jp", "text/html; charset=gb18030", "text/html; charset=unknown", "text/html; charset=", "text/html; charset=\"\"", "text/plain; charset=a; charset=utf-16", "not a media type; charset=utf-16",
    ];

    private static readonly string[] Texts = ["", "abc", "café", "€", "日本語 \U0001F600", "日本語", "ｶﾅ", "\uFEFFabc", "\uFFFEabc", "a\uD800b"];

    private static readonly string[] Expirations =
    [
        "", "Session", "0", "2026-10-21T07:28:00Z", "2026-10-21T07:28:00.1234567+02:00", "0001-01-01T00:00:00+14:00", "9999-12-31T23:59:59-14:00", "2026-10-21", "Wed, 21 Oct 2026 07:28:00 GMT", "Wed, 21-Oct-2026 07:28:00 GMT",
        "Wednesday, 21-Oct-26 07:28:00 GMT", "Wed Oct 21 07:28:00 2026", "Mon, 01 Jan 0001 00:00:00 GMT", "Fri, 31 Dec 9999 23:59:59 GMT", "Thu, 01-Jan-70 00:00:00 GMT",
    ];

    // The applications register the code pages to convert the archives of the pages that use them
    [ModuleInitializer]
    internal static void RegisterCodePages() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [GeneratedRegex("(?<!\\$)\"\"\"(?<Json>\\s*\\{.*?)\"\"\"", RegexOptions.Singleline | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex RawStringLiteral { get; }

    [GeneratedRegex("\\\\u[dD][89a-fA-F]", RegexOptions.None, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex SurrogateEscape { get; }

    /// <summary>The first byte is the size of the reads of the stream. The JSON follows.</summary>
    [FuzzTarget("har-parse", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetDocumentSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte chunkSize, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var document = TryParse(() => HarDocument.Parse(new MemoryStream(bytes, writable: false)));
        var chunkedDocument = TryParse(() => HarDocument.ParseAsync(new ChunkedStream(bytes, chunkSize + 1)).GetAwaiter().GetResult());
        AssertSameDocument(document, chunkedDocument, "The document is not the same when the stream is read asynchronously, in chunks");

        // A stream can start with a byte order mark, which is not a part of the text
        var json = data.StartsWith(Encoding.UTF8.Preamble) ? data[Encoding.UTF8.Preamble.Length..] : data;
        var isValidUtf8 = System.Text.Unicode.Utf8.IsValid(json);
        if (isValidUtf8)
        {
            var text = Encoding.UTF8.GetString(json);
            AssertSameDocument(document, TryParse(() => HarDocument.Parse(text)), "The document is not the same when it is read from a string");
        }

        if (document is null)
            return;

        var written = document.ToJsonString();
        CheckRoundTrip(document);
        AssertSameDocument(HarDocument.Parse(written), HarDocument.Parse(document.ToJsonString(indented: true)), "The indentation changes the document");

        foreach (var indented in new[] { false, true })
        {
            var expected = document.ToJsonString(indented);
            using var stream = new MemoryStream();
            document.WriteTo(stream, indented);
            FuzzAssert.Equal(expected, Encoding.UTF8.GetString(stream.ToArray()), "WriteTo and ToJsonString write different documents");

            using var asyncStream = new MemoryStream();
            document.WriteToAsync(asyncStream, indented).GetAwaiter().GetResult();
            FuzzAssert.Equal(expected, Encoding.UTF8.GetString(asyncStream.ToArray()), "WriteToAsync and ToJsonString write different documents");
        }

        // JsonElement does not compare the values that are not valid UTF-8 or UTF-16, whose invalid parts are replaced
        if (!isValidUtf8 || SurrogateEscape.IsMatch(Encoding.UTF8.GetString(json)))
            return;

        using var sourceJson = JsonDocument.Parse(json.ToArray());
        using var writtenJson = JsonDocument.Parse(written);
        DocumentComparer.CheckUnknownFields(sourceJson.RootElement, writtenJson.RootElement);
    }

    /// <summary>Each value is sent on one line.</summary>
    private static void CheckHeaderValues(System.Net.Http.Headers.HttpHeaders headers, HttpContent? content)
    {
        foreach (var header in headers.NonValidated.Concat(content is null ? [] : content.Headers.NonValidated))
        {
            foreach (var value in header.Value)
            {
                FuzzAssert.True(value.AsSpan().IndexOfAny('\r', '\n', '\0') < 0, "The value of a header contains a line break or a NUL character");
            }
        }
    }

    [FuzzTarget("har-convert", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetDocumentSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ConvertEntries(byte unused, ReadOnlySpan<byte> data)
    {
        _ = unused; // The seeds are the ones of the other target
        var bytes = data.ToArray();
        if (TryParse(() => HarDocument.Parse(new MemoryStream(bytes, writable: false))) is not { Log.Entries: { } entries })
            return;

        foreach (var entry in entries)
        {
            // A list can hold a null
            if (entry is null)
                continue;

            if (TryConvert(entry) is { } request)
            {
                using (request)
                {
                    CheckHeaderValues(request.Headers, request.Content);
                    CheckHeaders(request.Content, entry.Request!.Headers, entry.Request.PostData?.MimeType);
                    if (entry.Request.PostData is { Text: { } text } postData)
                    {
                        if (IsBase64(postData) && postData.TryGetRawData(out var rawData))
                        {
                            FuzzAssert.True(Convert.FromBase64String(text).AsSpan().SequenceEqual(rawData), "The Base64 text of the request is not decoded correctly");
                            FuzzAssert.True(request.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult().AsSpan().SequenceEqual(rawData), "The content of the request is not the raw data of the archive");
                        }
                        else
                        {
                            CheckText(request.Content!, text);
                        }
                    }
                }
            }

            if (TryConvertResponse(entry) is { } response)
            {
                using (response)
                {
                    var content = entry.Response!.Content;
                    CheckHeaderValues(response.Headers, response.Content);
                    CheckHeaders(response.Content, entry.Response.Headers, content?.MimeType);
                    if (content?.Text is { } text)
                    {
                        if (string.Equals(content.Encoding, "base64", StringComparison.OrdinalIgnoreCase) && content.TryGetRawData(out var rawData))
                        {
                            FuzzAssert.True(Convert.FromBase64String(text).AsSpan().SequenceEqual(rawData), "The Base64 text is not decoded correctly");
                            FuzzAssert.True(response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult().AsSpan().SequenceEqual(rawData), "The content is not the raw data of the archive");
                        }
                        else
                        {
                            CheckText(response.Content, text);
                        }
                    }
                }
            }
        }
    }

    private static bool IsBase64(HarPostData postData)
    {
        if (postData.ExtensionData is null || !postData.ExtensionData.TryGetValue(HarPostDataExtensions.DefaultEncodingExtensionName, out var encoding) || encoding.ValueKind is not JsonValueKind.String)
            return false;

        try
        {
            return string.Equals(encoding.GetString(), "base64", StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException)
        {
            // Invalid UTF-8, or an unpaired surrogate
            return false;
        }
    }

    /// <summary>
    /// <c>options, content type, NUL, text</c>: the text of the converted messages is the text of the archive, whatever the
    /// content type. The content type is in the headers when <c>options</c> is odd, and in the MIME type of the body otherwise.
    /// </summary>
    [FuzzTarget("har-charset")]
    [FuzzSeedSource(nameof(GetCharsetSeeds))]
    [FuzzDictionary(nameof(CharsetTokens))]
    internal static void Charset(byte options, ReadOnlySpan<byte> data)
    {
        var contentType = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var text = FuzzText.Decode(data);
        List<HarHeader> headers = (options & 1) is 0 ? [] : [new HarHeader { Name = "Content-Type", Value = contentType }];
        var mimeType = (options & 1) is 0 ? contentType : "text/plain; charset=utf-16";

        using var request = new HarRequest { Method = "POST", Url = "https://example.com/", Headers = headers, PostData = new HarPostData { MimeType = mimeType, Text = text } }.ToHttpRequestMessage();
        using var response = new HarResponse { Status = 200, Headers = headers, Content = new HarContent { MimeType = mimeType, Text = text } }.ToHttpResponseMessage();

        CheckText(request.Content!, text);
        CheckText(response.Content, text);
        CheckHeaders(request.Content, headers, mimeType);
        CheckHeaders(response.Content, headers, mimeType);
    }

    /// <summary>The expiration of a cookie never makes a document unreadable, and an HTTP date is the date .NET reads.</summary>
    [FuzzTarget("har-expiration", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetExpirationSeeds))]
    [FuzzDictionary(nameof(ExpirationTokens))]
    internal static void Expiration(string text)
    {
        // The serializer replaces the unpaired surrogates, which JSON cannot represent
        var json = $$$"""{"log":{"entries":[{"response":{"cookies":[{"name":"id","expires":{{{JsonSerializer.Serialize(text)}}}}]}}]}}""";
        var document = HarDocument.Parse(json);
        var cookie = document.Log!.Entries![0].Response!.Cookies![0];
        FuzzAssert.Equal("id", cookie.Name, "The name of the cookie is lost");
        CheckRoundTrip(document);

        if (DateTimeOffset.TryParseExact(text, "R", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expected))
        {
            FuzzAssert.Equal(expected, cookie.Expires, "The HTTP date is not read correctly");
        }

        using var response = document.Log.Entries[0].ToHttpResponseMessage();
        var hasExpires = response.Headers.GetValues("Set-Cookie").Single().Contains("; Expires=", StringComparison.Ordinal);
        FuzzAssert.Equal(cookie.Expires is not null, hasExpires, "The Set-Cookie header does not have the expiration of the cookie");
    }

    private static HarDocument? TryParse(Func<HarDocument> parse)
    {
        try
        {
            return parse();
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException ex) when (ex.Message is "Failed to parse HAR document.")
        {
            // The JSON null
            return null;
        }
    }

    private static HttpRequestMessage? TryConvert(HarEntry entry)
    {
        try
        {
            return entry.ToHttpRequestMessage();
        }
        catch (InvalidOperationException) when (entry.Request is null or { Method: null } or { Url: null })
        {
            return null;
        }
        catch (ArgumentException) when (string.IsNullOrWhiteSpace(entry.Request?.Method))
        {
            return null;
        }
        catch (FormatException)
        {
            // The method is not an HTTP token, or the URL is not absolute
            return null;
        }
    }

    private static HttpResponseMessage? TryConvertResponse(HarEntry entry)
    {
        try
        {
            return entry.ToHttpResponseMessage();
        }
        catch (InvalidOperationException) when (entry.Response is null)
        {
            return null;
        }
        catch (ArgumentOutOfRangeException) when (entry.Response is { Status: < 0 or > 999 })
        {
            return null;
        }
        catch (FormatException) when (entry.Response?.StatusText?.AsSpan().ContainsAny('\r', '\n') is true)
        {
            return null;
        }
    }

    private static void CheckRoundTrip(HarDocument document)
    {
        var written = document.ToJsonString();
        var copy = HarDocument.Parse(written);
        var writtenCopy = copy.ToJsonString();

        using var writtenJson = JsonDocument.Parse(written);
        using var writtenCopyJson = JsonDocument.Parse(writtenCopy);
        DocumentComparer.CheckContains(writtenCopyJson.RootElement, writtenJson.RootElement);

        // The missing fields now have their default values
        AssertSameDocument(copy, HarDocument.Parse(writtenCopy), "The document is not the same after a second round trip");
    }

    private static void AssertSameDocument(HarDocument? expected, HarDocument? actual, string message)
    {
        FuzzAssert.Equal(expected?.ToJsonString(), actual?.ToJsonString(), message);
    }

    private static void CheckText(HttpContent content, string text)
    {
        // No encoding represents an unpaired surrogate, and HttpContent removes the byte order mark of the encodings that have one
        var expected = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
        if (expected is ['\uFEFF', ..] && !GetEncoding(content).Preamble.IsEmpty)
        {
            expected = expected[1..];
        }

        FuzzAssert.Equal(expected, content.ReadAsStringAsync().GetAwaiter().GetResult(), "The text of the message is not the text of the archive");
    }

    private static Encoding GetEncoding(HttpContent content)
    {
        return content.Headers.ContentType?.CharSet is { } charset ? Encoding.GetEncoding(charset.Trim('"')) : Encoding.UTF8;
    }

    private static void CheckHeaders(HttpContent? content, List<HarHeader>? headers, string? mimeType)
    {
        if (content is null)
            return;

        FuzzAssert.False(content.Headers.Contains("Content-Encoding"), "The recorded Content-Encoding is replayed");
        FuzzAssert.Equal(content.ReadAsByteArrayAsync().GetAwaiter().GetResult().Length, (int)content.Headers.ContentLength!.Value, "The Content-Length is not the length of the content");
        if (headers is null or [] && !string.IsNullOrEmpty(mimeType) && System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(mimeType, out var mediaType))
        {
            FuzzAssert.Equal(mediaType.MediaType, content.Headers.ContentType?.MediaType, "The media type is not the one of the archive");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDocumentSeeds()
    {
        var assembly = typeof(HttpArchiveFuzzTargets).Assembly;
        yield return FuzzSeed.FromText("chrome-devtools", [16], FuzzResources.ReadText(assembly, "chrome-devtools.har"));

        foreach (var resource in new[] { "HarDocumentTests.cs", "HarEntryExtensionsTests.cs" })
        {
            var index = 0;
            foreach (Match match in RawStringLiteral.Matches(FuzzResources.ReadText(assembly, resource)))
            {
                var json = match.Groups["Json"].Value;

                // A theory tests the values of a single entry
                if (!json.Contains("\"log\"", StringComparison.Ordinal))
                {
                    json = """{"log":{"entries":[""" + json + "]}}";
                }

                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{resource}-{index}"), [(byte)index], json);
                index++;
            }
        }

        yield return FuzzSeed.FromText("null", [0], "null");
        yield return FuzzSeed.FromText("byte-order-mark", [0], "\uFEFF{\"log\":null}");
        yield return FuzzSeed.FromText("null-items", [0], """{"log":{"pages":[null],"entries":[null,{"request":{"method":"GET","url":"https://example.com/","headers":[null],"cookies":[null],"queryString":[null],"postData":{"mimeType":"application/x-www-form-urlencoded","params":[null]}},"response":{"cookies":[null]}}]}}""");
        yield return FuzzSeed.FromText("line-breaks-in-headers", [0], """{"log":{"entries":[{"request":{"method":"POST","url":"https://example.com/","headers":[{"name":"A","value":"1\r\nB: 2"},{"name":"Content-Language","value":"en\nB: 2"}],"cookies":[{"name":"a","value":"1\nB: 2"},{"name":"b\u0000","value":"2"},{"name":"c","value":"3"}],"postData":{"mimeType":"text/plain\r\nB: 2","text":"a\r\nb"}},"response":{"status":200,"headers":[{"name":"A","value":"1\rB: 2"}],"cookies":[{"name":"a","value":"1","path":"/\nB: 2"}],"content":{"mimeType":"text/plain\nB: 2","text":"a\nb"}}}]}}""");
        yield return FuzzSeed.FromText("duplicate-fields", [0], """{"log":{"a":1},"LOG":{"_a":1,"_a":{"b":[1.0,"\u00e9<"]},"_A":null,"entries":[]}}""");

        foreach (var (name, text, encoding) in new[] { ("base64", "AAF/gP8=", "\"base64\""), ("base64-case", "AAF/gP8=", "\"BASE64\""), ("base64-white-space", " AA F/\\r\\ngP8= ", "\"base64\""), ("base64-empty", "", "\"base64\""), ("base64-invalid", "not!valid!base64", "\"base64\""), ("encoding-unknown", "48656c6c6f", "\"hex\""), ("encoding-number", "AAF/gP8=", "1") })
        {
            yield return FuzzSeed.FromText("request-" + name, [0], $$$$"""{"log":{"entries":[{"request":{"method":"POST","url":"https://example.com/","headers":[{"name":"Content-Type","value":"text/plain; charset=utf-16"}],"postData":{"mimeType":"text/plain","text":"{{{{text}}}}","x-meziantou-encoding":{{{{encoding}}}}}}}]}}""");
        }

        foreach (var mimeType in new[] { "application/x-www-form-urlencoded", "Application/X-WWW-Form-Urlencoded ; charset=UTF-8", "application/x-www-form-urlencoded;", "application/x-www-form-urlencoded-extra" })
        {
            yield return FuzzSeed.FromText("params-" + mimeType, [0], $$$$"""{"log":{"entries":[{"request":{"method":"POST","url":"https://example.com/","postData":{"mimeType":"{{{{mimeType}}}}","params":[{"name":"a","value":"1"},{"name":"b","value":"2"}]}}}]}}""");
        }

        // The exponents do not fit in an int
        yield return FuzzSeed.FromText("large-exponents-in-unknown-field", [0], """{"log":{"_a":[922337203e6854775808,-1.50E+6854775808,1e-6854775808,0e6854775808,0.1e01234567890123456789],"entries":[{"_b":1e6854775808}]}}""");
        foreach (var number in new[] { "1e6854775808", "1e-6854775808", "0e6854775808" })
        {
            foreach (var entry in new[] { """{"time":NUMBER}""", """{"timings":{"dns":NUMBER}}""", """{"request":{"bodySize":NUMBER}}""", """{"response":{"status":NUMBER}}""", """{"response":{"content":{"compression":NUMBER}}}""" })
            {
                var json = """{"log":{"entries":[""" + entry.Replace("NUMBER", number, StringComparison.Ordinal) + "]}}";
                yield return FuzzSeed.FromText(json, [0], json);
            }
        }

        for (var i = 0; i < ContentTypes.Length; i++)
        {
            var contentType = JsonSerializer.Serialize(ContentTypes[i]);
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"charset-{i}"), [0], $$$$"""{"log":{"entries":[{"request":{"method":"POST","url":"https://example.com/","postData":{"mimeType":{{{{contentType}}}},"text":"caf\u00e9"}},"response":{"status":200,"headers":[{"name":"Content-Type","value":{{{{contentType}}}}}],"content":{"text":"caf\u00e9"}}}]}}""");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCharsetSeeds()
    {
        for (var i = 0; i < ContentTypes.Length; i++)
        {
            for (var j = 0; j < Texts.Length; j++)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{i}-{j}"), [(byte)j], ContentTypes[i] + "\0" + Texts[j]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetExpirationSeeds()
    {
        for (var i = 0; i < Expirations.Length; i++)
        {
            yield return FuzzSeed.FromText(i.ToString(CultureInfo.InvariantCulture), Expirations[i]);
        }
    }
}
