using System.IO.Compression;
using System.Net;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Http.Recording.Fuzz;

/// <summary>
/// A store only fails with an <see cref="InvalidDataException"/> for an invalid file, and the entries it loads can be saved,
/// loaded again and replayed. <see cref="UriQueryParameterSanitizer"/> never leaves the value of a parameter in the URL. A
/// recorded exchange is replayed from both stores.
/// </summary>
public static partial class HttpRecordingFuzzTargets
{
    private static readonly string TemporaryDirectory = Directory.CreateTempSubdirectory("http-recording-fuzz-").FullName;

    private static readonly string[] JsonTokens =
    [
        "{", "}", "[", "]", ":", ",", "\"", "null", "true", "0", "-1", "200", "1e9", "\\r\\n", "\\u0000", "\\uD800", "\\u00E9", "AAECAw==",
        "\"method\"", "\"requestUri\"", "\"finalRequestUri\"", "\"requestHeaders\"", "\"requestBody\"", "\"statusCode\"", "\"reasonPhrase\"", "\"httpVersion\"", "\"responseHeaders\"", "\"responseBody\"", "\"responseTrailingHeaders\"", "\"recordedAt\"",
        "\"log\"", "\"entries\"", "\"creator\"", "\"Meziantou.Framework.Http.Recording\"", "\"request\"", "\"response\"", "\"url\"", "\"status\"", "\"statusText\"", "\"headers\"", "\"name\"", "\"value\"", "\"content\"", "\"postData\"", "\"mimeType\"", "\"text\"",
        "\"encoding\"", "\"base64\"", "\"compression\"", "\"x-meziantou-encoding\"", "\"_encoded\"", "\"_finalRequestUri\"", "\"_trailingHeaders\"", "\"startedDateTime\"", "\"2024-01-01T00:00:00Z\"",
        "\"h2\"", "\"h3\"", "\"HTTP/2\"", "\"HTTP/1.1\"", "\"Content-Type\"", "\"Content-Encoding\"", "\"Content-Length\"", "\"HEAD\"", "\"123\"", "304", "\"gzip\"", "\"br\"", "\"deflate\"", "\"text/plain; charset=iso-8859-1\"", "\"text/plain; charset=utf-16\"", "\"text/plain; charset=utf-7\"", "\"https://example.com/?a=1\"",
    ];

    private static readonly string[] SanitizerTokens = ["\n", "https://example.com/?", "&", "=", "?", "#", "%", "%41", "%61", "%3D", "%26", "%20", "%2B", "+", " ", "%C3%A9", "é", "api_key", "API_KEY", "secret", "***", ";", "user:password@"];

    private static readonly string[] ExchangeTokens =
    [
        "\n", "https://example.com/", "?a=1", "#fragment", "user:password@", "text/plain", "application/json", "application/octet-stream", "multipart/form-data; boundary=a", "image/svg+xml",
        "; charset=utf-8", "; charset=\"iso-8859-1\"", "; charset=utf-16", "; charset=utf-7", "; charset=iso-2022-jp", "; charset=unknown", "gzip", "deflate", "br", "zstd", "identity", ", ", "é", "\uFEFF",
    ];

    /// <summary>The first bit selects the store. The rest is the content of its file.</summary>
    [FuzzTarget("http-recording-load")]
    [FuzzSeedSource(nameof(GetLoadSeeds))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void Load(byte options, ReadOnlySpan<byte> data)
    {
        var isHar = (options & 1) is not 0;
        var path = GetTemporaryPath("load");
        File.WriteAllBytes(path, data);
        var store = CreateStore(path, isHar);

        IReadOnlyList<HttpRecordingEntry> entries;
        try
        {
            entries = Complete(store.LoadAsync(CancellationToken.None).AsTask());
        }
        catch (InvalidDataException)
        {
            return;
        }

        foreach (var entry in entries)
        {
            _ = DefaultHttpRequestMatcher.Instance.ComputeFingerprint(entry);
            Replay(entry);
        }

        // The store that loaded the entries keeps their original data
        CheckSave(store, path, entries, isHar, "The entries change when the store that loaded them saves them");
        CheckSave(CreateStore(path, isHar), path, entries, isHar, "The entries change when another store saves them");
    }

    /// <summary>The first line is the name of a parameter, and the second one is a URL.</summary>
    [FuzzTarget("http-recording-uri-sanitizer")]
    [FuzzSeedSource(nameof(GetSanitizerSeeds))]
    [FuzzDictionary(nameof(SanitizerTokens))]
    internal static void Sanitizer(string text)
    {
        if (text.Split('\n') is not [var name, var url, ..] || !TryCreateUri(url, out var uri))
            return;

        // HttpClient does not send the other URLs. System.Uri of .NET 10 repeats the query of some of them ("at:S:/\uFFFD?a"), and
        // the ones without a valid host cannot always be parsed again ("https://user@/", "http://user@./")
        if (uri.Scheme is not "http" and not "https" || Uri.CheckHostName(uri.DnsSafeHost) is UriHostNameType.Unknown)
            return;

        // System.Uri removes the "%20" at the end of a URL only when it rewrites other characters of the URL ("%41", "é"), so masking a
        // value or removing the fragment changes how it parses the rest of the URL. .NET 10 only does it for a fragment
        if (uri.Query.EndsWith("%20", StringComparison.Ordinal) || uri.Fragment.EndsWith("%20", StringComparison.Ordinal))
            return;

        var entry = new HttpRecordingEntry { Method = "GET", RequestUri = url, FinalRequestUri = url, StatusCode = 200 };
        var sanitizer = new UriQueryParameterSanitizer(name);
        sanitizer.Sanitize(entry);
        FuzzAssert.Equal(entry.RequestUri, entry.FinalRequestUri, "The two URLs are not sanitized in the same way");

        FuzzAssert.True(TryCreateUri(entry.RequestUri, out var sanitizedUri), $"The sanitized URL {FuzzAssert.Format(entry.RequestUri)} is not valid");
        uri = Normalize(uri);
        sanitizedUri = Normalize(sanitizedUri);
        const UriComponents OtherComponents = UriComponents.AbsoluteUri & ~UriComponents.Query;
        FuzzAssert.Equal(uri.GetComponents(OtherComponents, UriFormat.UriEscaped), sanitizedUri.GetComponents(OtherComponents, UriFormat.UriEscaped), "The sanitizer changes another component of the URL");

        var parameters = GetQuery(uri).Split('&');
        var sanitizedParameters = GetQuery(sanitizedUri).Split('&');
        FuzzAssert.Equal(parameters.Length, sanitizedParameters.Length, "The sanitizer adds or removes parameters");
        for (var i = 0; i < parameters.Length; i++)
        {
            var separatorIndex = parameters[i].IndexOf('=', StringComparison.Ordinal);
            var parameterName = separatorIndex >= 0 ? WebUtility.UrlDecode(parameters[i][..separatorIndex]) : "";

            // The two decoders do not agree on the names that are not valid UTF-8
            if (parameterName.Contains('\uFFFD', StringComparison.Ordinal))
                continue;

            var expected = IsSecret(parameters[i], name) ? parameters[i][..separatorIndex] + "=***" : parameters[i];
            FuzzAssert.Equal(expected, sanitizedParameters[i], $"The parameter {FuzzAssert.Format(parameters[i])} with the name {FuzzAssert.Format(name)}");
        }

        sanitizer.Sanitize(entry);
        FuzzAssert.True(TryCreateUri(entry.RequestUri, out var sanitizedAgainUri), $"The URL sanitized twice {FuzzAssert.Format(entry.RequestUri)} is not valid");
        FuzzAssert.Equal(sanitizedUri.AbsoluteUri, Normalize(sanitizedAgainUri).AbsoluteUri, "Sanitizing a sanitized URL changes it");

        // The value of a secret does not change the recording that a request matches
        var fingerprint = ComputeSanitizedFingerprint(sanitizer, uri, name, secret: null);
        FuzzAssert.Equal(fingerprint, ComputeSanitizedFingerprint(sanitizer, uri, name, "1"), "The fingerprint depends on the value of the secret");
        FuzzAssert.Equal(fingerprint, ComputeSanitizedFingerprint(sanitizer, uri, name, "%C3%A9"), "The fingerprint depends on the non-ASCII value of the secret");

        // The message of the exception holds the URL without any value
        var message = new HttpRecordingMissException("GET", url).Message;
        FuzzAssert.True(TryCreateUri(message["No recorded response found for GET ".Length..^1], out var redactedUri), $"The URL of the message {FuzzAssert.Format(message)} is not valid");
        FuzzAssert.Equal("", redactedUri.UserInfo + redactedUri.Fragment, "The URL of the message has a user information or a fragment");
        var expectedParameters = parameters.Select(parameter => parameter.Split('=', 2) switch
        {
            [""] => "",
            [var parameterName, var value] when value.Trim('=').Length > 0 => parameterName + "=***",
            _ => "***",
        });
        FuzzAssert.Equal(string.Join('&', expectedParameters), GetQuery(Normalize(redactedUri)), "The query of the message");
    }

    /// <summary>Gets a value indicating whether a sanitizer masks the value of a parameter of a query.</summary>
    private static bool IsSecret(string parameter, string name)
    {
        var separatorIndex = parameter.IndexOf('=', StringComparison.Ordinal);
        if (separatorIndex < 0)
            return false;

        // A '+' is itself or a space
        var parameterName = parameter[..separatorIndex];
        return string.Equals(WebUtility.UrlDecode(parameterName), name, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(WebUtility.UrlDecode(parameterName.Replace("+", "%2B", StringComparison.Ordinal)), name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Computes the fingerprint of a request, once sanitized, whose secrets are replaced with another one.</summary>
    private static string ComputeSanitizedFingerprint(UriQueryParameterSanitizer sanitizer, Uri uri, string name, string? secret)
    {
        var url = uri.AbsoluteUri;
        if (secret is not null && !name.Contains('\uFFFD', StringComparison.Ordinal))
        {
            var parameters = GetQuery(uri).Split('&').Select(parameter => IsSecret(parameter, name) ? parameter[..(parameter.IndexOf('=', StringComparison.Ordinal) + 1)] + secret : parameter);
            url = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped) + "?" + string.Join('&', parameters);
        }

        var entry = new HttpRecordingEntry { Method = "GET", RequestUri = url, StatusCode = 200 };
        sanitizer.Sanitize(entry);
        return DefaultHttpRequestMatcher.Instance.ComputeFingerprint(entry);
    }

    /// <summary>The number of encodings above which a body is not decoded.</summary>
    private const int MaxDecodedEncodingCount = 5;

    /// <summary>
    /// The lines are the URL, the content types of the request and of the response, the encodings of the response, and the two
    /// bodies follow, separated by a NUL byte. The options select whether the response body is compressed with its encodings, and
    /// whether a sanitizer replaces it.
    /// The exchange is recorded, saved in both stores, and replayed.
    /// </summary>
    [FuzzTarget("http-recording-exchange")]
    [FuzzSeedSource(nameof(GetExchangeSeeds))]
    [FuzzDictionary(nameof(ExchangeTokens))]
    internal static void Exchange(byte options, ReadOnlySpan<byte> data)
    {
        if (!TryCreateUri(FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n')), out var uri) || uri.Scheme is not "http" and not "https")
        {
            uri = new Uri("https://user:password@example.com/path?a=1#fragment");
        }

        var requestContentType = GetHeaderValue(ref data);
        var responseContentType = GetHeaderValue(ref data);
        var contentEncoding = GetHeaderValue(ref data);
        var requestBody = FuzzReader.ReadUntil(ref data, 0).ToArray();
        var decodedBody = data.ToArray();

        // The compression streams of .NET 10 write nothing for an empty body, which is not valid compressed data
        var isCompressed = (options & 1) is not 0 && decodedBody.Length > 0;
        var responseBody = isCompressed ? Compress(decodedBody, ref contentEncoding) : decodedBody;

        // The body then stays encoded
        var hasTooManyEncodings = isCompressed && contentEncoding.Count(',') >= MaxDecodedEncodingCount;
        isCompressed &= !hasTooManyEncodings;

        HttpRequestMessage CreateRequest()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(requestBody) };
            request.Content.Headers.TryAddWithoutValidation("Content-Type", requestContentType);
            return request;
        }

        var sanitizer = new BodySanitizer((options & 2) is not 0 ? "***"u8.ToArray() : null);
        var path = GetTemporaryPath("exchange");
        foreach (var isHar in (ReadOnlySpan<bool>)[false, true])
        {
            File.Delete(path);
            using (var innerHandler = new ResponseHandler(responseBody, responseContentType, contentEncoding))
            using (var recordingHandler = new HttpRecordingHandler(innerHandler, CreateStore(path, isHar), new HttpRecordingOptions { Mode = HttpRecordingMode.Record, Sanitizers = { sanitizer } }))
            using (var invoker = new HttpMessageInvoker(recordingHandler, disposeHandler: false))
            using (var request = CreateRequest())
            using (var response = Complete(invoker.SendAsync(request, CancellationToken.None)))
            {
                FuzzAssert.True(ReadBody(response).AsSpan().SequenceEqual(responseBody), "Recording changes the response");
                Complete(recordingHandler.SaveAsync());
            }

            var entry = Complete(CreateStore(path, isHar).LoadAsync(CancellationToken.None).AsTask()).Single();
            FuzzAssert.True(Uri.TryCreate(entry.RequestUri, UriKind.Absolute, out var recordedUri), "The recorded URL is not valid");
            FuzzAssert.Equal("", recordedUri.UserInfo + recordedUri.Fragment, "The recorded URL has a user information or a fragment");
            FuzzAssert.Equal(Normalize(uri).PathAndQuery, Normalize(recordedUri).PathAndQuery, "The recorded URL is not the one of the request");
            FuzzAssert.Equal(null, entry.FinalRequestUri, "The recording has another final URL, but nothing changed it");

            using var replayHandler = new HttpRecordingHandler(CreateStore(path, isHar), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
            using var replayInvoker = new HttpMessageInvoker(replayHandler, disposeHandler: false);
            using var replayRequest = CreateRequest();
            using var replayResponse = Complete(replayInvoker.SendAsync(replayRequest, CancellationToken.None));
            var replayedBody = ReadBody(replayResponse);

            FuzzAssert.True(!isCompressed || (sanitizer.Bodies.Count > 0 && sanitizer.Bodies.TrueForAll(body => body.AsSpan().SequenceEqual(decodedBody))), "The sanitizer does not receive the decoded body");
            if ((options & 2) is not 0)
            {
                // The replacement changes nothing: the body stays encoded in the JSON file
                if (sanitizer.Bodies.Exists(body => body.AsSpan().SequenceEqual("***"u8)))
                    continue;

                FuzzAssert.True(replayedBody.AsSpan().SequenceEqual("***"u8), $"The sanitized body of the response is replayed as {FuzzAssert.Format(Convert.ToHexString(replayedBody))}");
                continue;
            }

            // The HAR file holds the decoded body, unless the encoding is unknown or the body is not encoded with it
            var hasContentEncoding = replayResponse.Content.Headers.NonValidated.Contains("Content-Encoding");
            var isDecoded = isHar && !hasContentEncoding && contentEncoding.Length > 0;
            FuzzAssert.True(!hasTooManyEncodings || hasContentEncoding, "A body with too many encodings is decoded");
            FuzzAssert.True(!isCompressed || !isHar || !hasContentEncoding, $"The body encoded with {FuzzAssert.Format(contentEncoding)} is not decoded");
            if (!isDecoded || isCompressed)
            {
                FuzzAssert.True(replayedBody.AsSpan().SequenceEqual(isDecoded ? decodedBody : responseBody), $"The body of the response is replayed as {FuzzAssert.Format(Convert.ToHexString(replayedBody))}");
            }
        }
    }

    private static void Replay(HttpRecordingEntry entry)
    {
        using var handler = new HttpRecordingHandler(new EntryStore(entry), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay, RequestMatcher = new AnyRequestMatcher() });
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.com/");
        HttpResponseMessage response;
        try
        {
            response = Complete(invoker.SendAsync(request, CancellationToken.None));
        }
        catch (InvalidOperationException) when (entry.StatusCode is < 0 or > 999 || entry.ReasonPhrase.AsSpan().ContainsAny('\r', '\n', '\0'))
        {
            return;
        }

        using (response)
        {
            FuzzAssert.Equal(entry.StatusCode, (int)response.StatusCode, "The status code of the replayed response");

            var contentLength = response.Content.Headers.ContentLength;
            if (GetExpectedContentLength(entry) is { } expectedContentLength)
            {
                FuzzAssert.Equal(expectedContentLength, contentLength, "The Content-Length of the replayed response");
            }

            // HttpContent cannot buffer a content with a larger Content-Length, even when its body is empty
            var body = contentLength <= int.MaxValue ? ReadBody(response) : ReadBodyStream(response);
            FuzzAssert.True(body.AsSpan().SequenceEqual(entry.ResponseBody ?? []), "The body of the replayed response is not the recorded one");
        }
    }

    /// <summary>Gets the length of the body, or the recorded value for a response to a HEAD request without a body. Returns <see langword="null"/> when this value is invalid or is not unique.</summary>
    private static long? GetExpectedContentLength(HttpRecordingEntry entry)
    {
        if (entry.ResponseBody is { Length: > 0 } || !string.Equals(entry.Method, "HEAD", StringComparison.OrdinalIgnoreCase))
            return entry.ResponseBody?.Length ?? 0;

        var values = (entry.ResponseHeaders ?? [])
            .Where(header => string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
            .SelectMany(header => header.Value ?? [])
            .ToArray();
        return values switch
        {
            [] => 0,
            [{ Length: > 0 and < 20 } value] when value.All(char.IsAsciiDigit) && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) => result,
            _ => null,
        };
    }

    private static void CheckSave(IHttpRecordingStore store, string path, IReadOnlyList<HttpRecordingEntry> entries, bool isHar, string message)
    {
        Complete(store.SaveAsync(entries, CancellationToken.None).AsTask());
        var actual = Complete(CreateStore(path, isHar).LoadAsync(CancellationToken.None).AsTask());
        FuzzAssert.Equal(Format(entries, isHar), Format(actual, isHar), message);
    }

    private static string Format(IReadOnlyList<HttpRecordingEntry> entries, bool isHar)
    {
        var result = new StringBuilder();
        foreach (var entry in entries)
        {
            // HAR has no difference between an empty body and no body
            result.Append(CultureInfo.InvariantCulture, $"{entry.Method}|{entry.RequestUri}|{entry.FinalRequestUri}|{entry.StatusCode}|{entry.ReasonPhrase}|{entry.HttpVersion}|{entry.RecordedAt:O}|");
            AppendBody(entry.RequestBody);
            AppendBody(entry.ResponseBody);
            AppendHeaders(entry.RequestHeaders);
            AppendHeaders(entry.ResponseHeaders);
            AppendHeaders(entry.ResponseTrailingHeaders);
            result.Append('\n');
        }

        return result.ToString();

        void AppendBody(byte[]? body) => result.Append(body is null || (isHar && body.Length is 0) ? "null" : Convert.ToHexString(body)).Append('|');

        void AppendHeaders(Dictionary<string, string[]>? headers)
        {
            foreach (var (name, values) in headers ?? [])
            {
                result.Append(name).Append('=').AppendJoin(',', values ?? ["null"]).Append(';');
            }

            result.Append('|');
        }
    }

    private static byte[] Compress(byte[] body, ref string contentEncoding)
    {
        var encodings = contentEncoding.Split(',').Select(encoding => encoding.Trim()).Where(encoding => encoding is "gzip" or "deflate" or "br").Take(MaxDecodedEncodingCount + 2).ToArray();
        contentEncoding = string.Join(", ", encodings);
        foreach (var encoding in encodings)
        {
            using var output = new MemoryStream();
            using (Stream stream = encoding switch
            {
                "gzip" => new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true),
                "deflate" => new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true),
                _ => new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true),
            })
            {
                stream.Write(body);
            }

            body = output.ToArray();
        }

        return body;
    }

    /// <summary>Reads a line, without the characters that a header cannot contain.</summary>
    private static string GetHeaderValue(ref ReadOnlySpan<byte> data)
        => string.Concat(FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n')).Where(c => !char.IsControl(c) && !char.IsSurrogate(c))).Trim();

    /// <summary>
    /// Parses a URL until it does not change: System.Uri only unescapes the second character of "%25%61" when it parses its own result.
    /// The percent-encodings are in upper case: System.Uri only changes their case when it rewrites other characters of the URL ("%41", "é"),
    /// which can be in a part that the library removes.
    /// </summary>
    private static Uri Normalize(Uri uri)
    {
        for (var i = 0; i < 10 && TryCreateUri(ReferenceFingerprint.UppercasePercentEncodings(uri.AbsoluteUri), out var result); i++)
        {
            if (result.AbsoluteUri == uri.AbsoluteUri)
                return result;

            uri = result;
        }

        return uri;
    }

    /// <summary>Gets the query without its separator. The other '?' at its start are part of the query.</summary>
    private static string GetQuery(Uri uri) => uri.Query is ['?', .. var query] ? query : "";

    private static bool TryCreateUri(string value, [NotNullWhen(true)] out Uri? uri)
    {
        try
        {
            return Uri.TryCreate(value, UriKind.Absolute, out uri);
        }
        catch (IndexOutOfRangeException)
        {
            // System.Uri of .NET 10 throws this exception for some inputs, such as "//\u202E"
            uri = null;
            return false;
        }
    }

    private static IHttpRecordingStore CreateStore(string path, bool isHar) => isHar ? new HarHttpRecordingStore(path) : new JsonHttpRecordingStore(path);

    // The tests can run the inputs of a target in parallel
    private static string GetTemporaryPath(string name) => Path.Combine(TemporaryDirectory, string.Create(CultureInfo.InvariantCulture, $"{name}-{Environment.CurrentManagedThreadId}"));

    private static byte[] ReadBody(HttpResponseMessage response) => Complete(response.Content.ReadAsByteArrayAsync());

    private static byte[] ReadBodyStream(HttpResponseMessage response)
    {
        using var stream = response.Content.ReadAsStream();
        using var result = new MemoryStream();
        stream.CopyTo(result);
        return result.ToArray();
    }

    private static T Complete<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static void Complete(Task task) => task.GetAwaiter().GetResult();

    private static IEnumerable<(string Name, byte[] Data)> GetLoadSeeds()
    {
        string[] jsonFiles =
        [
            "[]", "null", "[null]", "{}", "[{}]", "[ <<<<<<< HEAD", """[{"method":null,"requestUri":"https://example.com/","statusCode":200}]""", """[{"method":"GET","requestUri":null,"statusCode":200}]""",
            """[{"method":"GET","requestUri":"https://example.com/api/data","statusCode":200}]""",
            """[{"method":"POST","requestUri":"https://example.com/a","finalRequestUri":"https://example.com/b","requestHeaders":{"Content-Type":["text/plain"]},"requestBody":"AAEC","statusCode":599,"reasonPhrase":"Vendor Failure","httpVersion":"2.0","responseHeaders":{"X":["1","2"],"Content-Length":["5"],"Y":null},"responseBody":"aGVsbG8=","responseTrailingHeaders":{"grpc-status":["0"]},"recordedAt":"2025-06-15T10:30:00+00:00"}]""",
            """[{"method":"GET","requestUri":"https://example.com/","statusCode":-1,"reasonPhrase":"a\r\nb"}]""",
            """[{"method":"HEAD","requestUri":"https://example.com/","statusCode":200,"responseHeaders":{"Content-Length":["123"]},"responseBody":""}]""",
            """[{"method":"head","requestUri":"https://example.com/","statusCode":304,"responseHeaders":{"content-length":["5000000000"]}}]""",
            """[{"method":"HEAD","requestUri":"https://example.com/","statusCode":200,"responseHeaders":{"Content-Length":["99999"]},"responseBody":"aGVsbG8="}]""",
            """[{"method":"HEAD","requestUri":"https://example.com/","statusCode":200,"responseHeaders":{"Content-Length":["invalid"]}}]""",
            """[{"method":"GET","requestUri":"https://example.com/","statusCode":304,"responseHeaders":{"Content-Length":["5000000000"]}}]""",
        ];
        for (var i = 0; i < jsonFiles.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"json-{i}"), [0], jsonFiles[i]);
        }

        string[] harFiles =
        [
            "{}", "null", """{"log":null}""", """{"log":{"entries":[null]}}""", """{"log":{"entries":[{}]}}""",
            """{"log":{"version":"1.2","entries":[{"startedDateTime":"2024-01-01T00:00:00Z","request":{"method":"GET","url":"https://example.com/api"},"response":{"status":200,"content":{"size":3,"mimeType":"application/octet-stream","encoding":"base64","text":"not valid base64 !!"}}}]}}""",
            """{"log":{"version":"1.2","entries":[{"startedDateTime":"2024-01-01T00:00:00Z","request":{"method":"GET","url":"https://example.com/api"},"response":{"status":200,"content":{"size":3,"mimeType":"application/json","encoding":"gzip","text":"H4sIAAAA"}}}]}}""",
            """{"log":{"creator":{"name":"Browser","version":"1"},"pages":[{"startedDateTime":"2024-01-01T00:00:00Z","id":"page_1","title":"Home","pageTimings":{"onLoad":12}}],"_f":1,"entries":[{"pageref":"page_1","startedDateTime":"2024-01-01T00:00:00Z","time":42.5,"_p":"High","request":{"method":"GET","url":"https://example.com/api?tag=red&tag=blue&empty=","httpVersion":"HTTP/2","headers":[null,{"name":null,"value":"a"}],"cookies":[{"name":"session","value":"1"}],"queryString":[{"name":"tag","value":"red"},{"name":"tag","value":"blue","comment":"second tag"},{"name":"empty","value":""}]},"response":{"status":200,"statusText":"","httpVersion":"h2","headers":[{"name":"content-type","value":"text/plain; charset=iso-8859-1"},{"name":"content-encoding","value":"gzip"},{"name":"content-length","value":"24"}],"content":{"size":4,"mimeType":"text/plain","text":"café"}},"timings":{"send":1,"wait":40,"receive":1.5}}]}}""",
            """{"log":{"creator":{"name":"Meziantou.Framework.Http.Recording","version":"3.0.6"},"entries":[{"startedDateTime":"2024-01-01T00:00:00Z","request":{"method":"POST","url":"https://example.com/","headers":[{"name":"Content-Type","value":"image/png"}],"postData":{"mimeType":"image/png","text":"AAEC","x-meziantou-encoding":"base64"}},"response":{"status":200,"headers":[{"name":"Content-Encoding","value":"gzip"}],"content":{"mimeType":"text/plain","encoding":"base64","text":"H4sIAAAAAAAAA8tIzcnJBwCGphA2BQAAAA=="},"_finalRequestUri":"https://example.com/b","_trailingHeaders":[{"name":"grpc-status","value":"0"}]}}]}}""",
            """{"log":{"entries":[{"request":{"method":"GET","url":"https://example.com/"},"response":{"status":200,"headers":[{"name":"Content-Type","value":"text/plain; charset=us-ascii"},{"name":"Content-Encoding","value":"unknown"}],"content":{"mimeType":"text/plain","text":"日本","_encoded":true}}}]}}""",
            """{"log":{"entries":[{"request":{"method":"HEAD","url":"https://example.com/"},"response":{"status":200,"headers":[{"name":"Content-Encoding","value":"gzip"},{"name":"Content-Length","value":"123"}],"content":{"size":0,"mimeType":"text/plain","text":""}}}]}}""",
        ];
        for (var i = 0; i < harFiles.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"har-{i}"), [1], harFiles[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSanitizerSeeds()
    {
        string[] inputs =
        [
            "api_key\nhttps://example.com/?a=1&api_key=secret#fragment", "api_key\nhttps://example.com/?%61pi_key=secret&API_KEY=secret", "my key\nhttps://example.com/?my+key=secret&my%20key=secret&my%2Bkey=1",
            "api_key\nhttps://example.com/%3Fapi_key=1?api_key=a=b", "api_key\nhttps://example.com/?api_key", "sig\nhttps://user:password@example.com:8443/?SIG=%C3%A9&&=&sig==", "é\nhttps://example.com/?é=1&%C3%A9=2&%c3%89=3", "\nhttps://example.com/?=secret",
            "a+b\nhttps://example.com/?a+b=1&a%2Bb=2&a%20b=3", "a\nhttps://example.com/?dG9rZW4=&secret&a==1", "\nhttps://example.com/??&=", "\nhttps://example.com/?%25%61&=1", "user\nhttps://example.com/%7bid%7d?user=é&filter=%7b%%5e%7d", "user\nhttps://example.com/%%5e?user=é&%%5e=1#%5e", "a\nfile:///a?a=1", "a\nmailto:a@example.com?a=1", "a\nnot a url",
        ];
        for (var i = 0; i < inputs.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"sanitizer-{i}"), inputs[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetExchangeSeeds()
    {
        string[] inputs =
        [
            "https://example.com/api?b=2&a=1\ntext/plain\napplication/json\n\nhello\0{\"id\":1}", "https://user:password@example.com/#token\n\n\n\n\0", "http://example.com:8080/\ntext/plain; charset=iso-8859-1\ntext/plain; charset=iso-8859-1\n\né\0é",
            "\napplication/octet-stream\nimage/png\ngzip\n\u0001\0\u0089PNG", "\n\ntext/plain; charset=\"utf-16\"\nbr\n\0ab", "\nmultipart/form-data; boundary=a\ntext/html\ngzip, br\n--a\r\n\r\nb\r\n--a--\0<p>", "\n\ntext/plain; charset=unknown\nunknown\n\0text",
            "\n\ntext/plain; charset=utf-7\nidentity\n\0+AGE-", "\n\ntext/plain\ndeflate\n\0", "\n\ntext/plain\ngzip,,deflate , gzip\n\0hello",
            "https://example.com/%%5e?%%5e=%7b#é\n\n\n\n\0",
            "\n\ntext/plain\ngzip, gzip, deflate, br, gzip\n\0hello", "\n\ntext/plain\ngzip, gzip, deflate, br, gzip, gzip\n\0hello",
        ];
        for (var i = 0; i < inputs.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"exchange-{i}"), [0], inputs[i]);
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"exchange-{i}-compressed"), [1], inputs[i]);
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"exchange-{i}-sanitized"), [3], inputs[i]);
        }
    }

    /// <summary>Keeps the response bodies it receives, and replaces them when there is a replacement.</summary>
    private sealed class BodySanitizer(byte[]? replacement) : IHttpRecordingSanitizer
    {
        public List<byte[]> Bodies { get; } = [];

        public void Sanitize(HttpRecordingEntry entry)
        {
            if (entry.ResponseBody is not { } body)
                return;

            Bodies.Add(body);
            entry.ResponseBody = replacement ?? body;
        }
    }

    private sealed class AnyRequestMatcher : IHttpRequestMatcher
    {
        public string ComputeFingerprint(HttpRecordingEntry entry) => "";
    }

    private sealed class EntryStore(HttpRecordingEntry entry) : IHttpRecordingStore
    {
        public ValueTask<IReadOnlyList<HttpRecordingEntry>> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<HttpRecordingEntry>>([entry]);

        public ValueTask SaveAsync(IReadOnlyList<HttpRecordingEntry> entries, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class ResponseHandler(byte[] body, string contentType, string contentEncoding) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(body) };
            if (contentType.Length > 0)
            {
                response.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            if (contentEncoding.Length > 0)
            {
                response.Content.Headers.TryAddWithoutValidation("Content-Encoding", contentEncoding);
            }

            return Task.FromResult(response);
        }
    }
}
