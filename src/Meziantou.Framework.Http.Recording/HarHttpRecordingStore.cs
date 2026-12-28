using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Meziantou.Framework.HttpArchive;

namespace Meziantou.Framework.Http.Recording;

/// <summary>Stores recorded HTTP entries in HAR (HTTP Archive) 1.2 format.</summary>
/// <remarks>
/// <para>
/// The entries that were loaded from a file and did not change are saved as they were, with the data that a
/// <see cref="HttpRecordingEntry"/> does not hold: the timings, the cookies, the comments and the custom fields. The pages
/// and the browser of the file are kept too.
/// </para>
/// <para>
/// HAR holds the decoded bodies. A response that has a <c>Content-Encoding</c> header is decoded when it is saved, and
/// loaded without its <c>Content-Encoding</c> and <c>Content-Length</c> headers. The body is saved as is, and the headers
/// are kept, when the encoding is not known or when the decoded body is larger than 100 MB.
/// </para>
/// </remarks>
public sealed class HarHttpRecordingStore : IHttpRecordingStore
{
    /// <summary>HAR 1.2 uses -1 for "information not available". 0 is a factual claim that tooling will plot.</summary>
    private const long UnknownSize = -1;

    private const string CreatorName = "Meziantou.Framework.Http.Recording";
    private const string ContentTypeHeaderName = "Content-Type";

    // HAR 1.2 has no field for this data. The names of the custom fields must start with an underscore.
    private const string FinalRequestUriExtensionName = "_finalRequestUri";
    private const string TrailingHeadersExtensionName = "_trailingHeaders";
    private const string EncodedExtensionName = "_encoded";

    private static readonly JsonElement Base64EncodingValue = CreateJsonElement(static writer => writer.WriteStringValue("base64"));
    private static readonly JsonElement TrueValue = CreateJsonElement(static writer => writer.WriteBooleanValue(true));
    private static readonly string CreatorVersion = GetCreatorVersion();

    // The entries are weak references: they are only useful to save the ones the caller still has
    private readonly ConditionalWeakTable<HttpRecordingEntry, LoadedEntry> _loadedEntries = [];
    private readonly string _filePath;

    public HarHttpRecordingStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        _filePath = filePath;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<HttpRecordingEntry>> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        HarDocument doc;
        await using (var stream = File.OpenRead(_filePath))
        {
            try
            {
                doc = await HarDocument.ParseAsync(stream, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"The recording file '{_filePath}' is not a valid HAR document. It may have been truncated by an interrupted save.", ex);
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidDataException($"The recording file '{_filePath}' contains 'null' instead of a HAR document. Delete it to start a new recording.", ex);
            }
        }

        if (doc.Log?.Entries is not { } harEntries)
        {
            throw new InvalidDataException($"The recording file '{_filePath}' has no 'log.entries' array. Delete it to start a new recording.");
        }

        var entries = new List<HttpRecordingEntry>(harEntries.Count);
        try
        {
            foreach (var harEntry in harEntries)
            {
                // The validation below reports the null entries
                entries.Add(harEntry is null ? null! : ConvertFromHarEntry(harEntry, IsCreatedByThisLibrary(doc)));
            }
        }
        catch (InvalidOperationException ex)
        {
            // The custom fields are only decoded here: JsonElement.GetString throws this exception for a text that is not valid Unicode
            throw new InvalidDataException($"The recording file '{_filePath}' has a custom field whose text is not valid. Delete it to start a new recording.", ex);
        }

        HttpRecordingStoreHelpers.ValidateEntries(entries, _filePath);
        for (var i = 0; i < entries.Count; i++)
        {
            _loadedEntries.Add(entries[i], new LoadedEntry(doc, harEntries[i]));
        }

        return entries;
    }

    /// <inheritdoc />
    public ValueTask SaveAsync(IReadOnlyList<HttpRecordingEntry> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);

        HarDocument? loadedDocument = null;
        var harEntries = new List<HarEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (_loadedEntries.TryGetValue(entry, out var loadedEntry))
            {
                loadedDocument ??= loadedEntry.Document;

                // The data of a modified entry is not merged into the original one, which may hold what the caller removed
                // elsewhere, such as in the cookies
                if (AreEqual(entry, ConvertFromHarEntry(loadedEntry.Entry, IsCreatedByThisLibrary(loadedEntry.Document))))
                {
                    harEntries.Add(loadedEntry.Entry);
                    continue;
                }
            }

            harEntries.Add(ConvertToHarEntry(entry));
        }

        // The loaded document is not modified, as the save can fail
        var loadedLog = loadedDocument?.Log;
        var doc = new HarDocument
        {
            Log = new HarLog
            {
                Version = loadedLog?.Version ?? "1.2",

                // This library reads its own files differently, so the file of another tool must not become one of them
                Creator = loadedLog is null ? new HarCreator { Name = CreatorName, Version = CreatorVersion } : loadedLog.Creator,
                Browser = loadedLog?.Browser,
                Pages = loadedLog?.Pages,
                Entries = harEntries,
                Comment = loadedLog?.Comment,
                ExtensionData = loadedLog?.ExtensionData,
            },
            ExtensionData = loadedDocument?.ExtensionData,
        };

        return HttpRecordingStoreHelpers.WriteAtomicallyAsync(
            _filePath,
            async (stream, token) => await doc.WriteToAsync(stream, indented: true, token).ConfigureAwait(false),
            cancellationToken);
    }

    private static bool IsCreatedByThisLibrary(HarDocument document) => document.Log?.Creator?.Name is CreatorName;

    private static HttpRecordingEntry ConvertFromHarEntry(HarEntry harEntry, bool isCreatedByThisLibrary)
    {
        var request = harEntry.Request;
        var response = harEntry.Response;

        var entry = new HttpRecordingEntry
        {
            Method = request?.Method ?? "",
            RequestUri = request?.Url ?? "",
            StatusCode = response?.Status ?? 0,
            ReasonPhrase = string.IsNullOrEmpty(response?.StatusText) ? null : response.StatusText,
            HttpVersion = ParseHttpVersion(response?.HttpVersion),
            RecordedAt = harEntry.StartedDateTime,
            RequestHeaders = ConvertFromHarHeaders(request?.Headers),
            ResponseHeaders = ConvertFromHarHeaders(response?.Headers),
            ResponseTrailingHeaders = ConvertFromHarHeaders(GetTrailingHeaders(response)),
            FinalRequestUri = GetExtensionString(response?.ExtensionData, FinalRequestUriExtensionName),
        };

        // Request body
        if (request?.PostData is { } postData && postData.TryGetRawData(out var requestBody))
        {
            var isText = postData.ExtensionData?.ContainsKey(HarPostDataExtensions.DefaultEncodingExtensionName) is not true;
            entry.RequestBody = isText ? EncodeText(postData.Text!, request.Headers, postData.MimeType, out _) : requestBody;
        }

        // Response body. Uses the same helper as the request side: it reports an unrecognized encoding or malformed
        // base64 as "no body" instead of throwing or silently returning the undecoded text as bytes.
        if (response?.Content is { } content && content.TryGetRawData(out var responseBody))
        {
            // The replayed response only has the Content-Type header, so the charset of content.mimeType is not used without it
            string? contentType = null;
            entry.ResponseBody = string.IsNullOrEmpty(content.Encoding) ? EncodeText(content.Text!, response.Headers, mimeType: null, out contentType) : responseBody;
            if (contentType is not null && entry.ResponseHeaders is not null)
            {
                entry.ResponseHeaders[ContentTypeHeaderName] = [contentType];
            }

            // The previous versions of this library saved the encoded bodies, and did not set the compression
            var isEncoded = content.ExtensionData?.ContainsKey(EncodedExtensionName) is true || (isCreatedByThisLibrary && content.Compression is null);
            RemoveContentEncoding(entry, isEncoded);
        }

        return entry;
    }

    /// <summary>Removes the headers that describe the encoded body, as the body is decoded. An encoded body is decoded first, and keeps its headers when that is not possible.</summary>
    private static void RemoveContentEncoding(HttpRecordingEntry entry, bool isEncoded)
    {
        if (entry.ResponseBody is not { } body || entry.ResponseHeaders?.ContainsKey(HttpContentEncoding.HeaderName) is not true)
            return;

        // The headers of the response to a HEAD request describe the body that a GET request would get
        if (body.Length is 0 && string.Equals(entry.Method, "HEAD", StringComparison.OrdinalIgnoreCase))
            return;

        if (isEncoded)
        {
            if (!HttpContentEncoding.TryDecode(body, HttpContentEncoding.GetEncodings(entry.ResponseHeaders), out var decodedBody))
                return;

            entry.ResponseBody = decodedBody;
        }

        HttpContentEncoding.RemoveHeaders(entry);
    }

    /// <summary>Encodes a text with the charset of its content type, as the client that reads the body decodes it with this charset.</summary>
    /// <param name="text">The text to encode.</param>
    /// <param name="headers">The headers that can contain the content type.</param>
    /// <param name="mimeType">The content type to use when the headers do not contain it.</param>
    /// <param name="replacedContentType">The content type of the returned bytes when the text cannot be encoded with the charset; otherwise, <see langword="null"/>.</param>
    private static byte[] EncodeText(string text, List<HarHeader>? headers, string? mimeType, out string? replacedContentType)
    {
        var response = new HarResponse
        {
            Status = 200,
            Headers = headers?.FindAll(static header => string.Equals(header?.Name, ContentTypeHeaderName, StringComparison.OrdinalIgnoreCase)),
            Content = new HarContent { Text = text, MimeType = mimeType },
        };

        using var message = response.ToHttpResponseMessage();
        using var stream = new MemoryStream();
        message.Content.CopyTo(stream, context: null, CancellationToken.None);

        // The conversion only changes the charset when it cannot encode the text with it
        var charset = GetCharset(response.Headers?.Find(static header => header.Value is not null)?.Value ?? mimeType);
        var actualContentType = message.Content.Headers.ContentType;
        replacedContentType = charset is not null && actualContentType is not null && !string.Equals(charset, actualContentType.CharSet, StringComparison.OrdinalIgnoreCase)
            ? actualContentType.ToString()
            : null;

        return stream.ToArray();
    }

    private static string? GetCharset(string? contentType)
    {
        return MediaTypeHeaderValue.TryParse(contentType, out var value) ? value.CharSet : null;
    }

    private static List<HarHeader>? GetTrailingHeaders(HarResponse? response)
    {
        if (response?.ExtensionData is null || !response.ExtensionData.TryGetValue(TrailingHeadersExtensionName, out var value) || value.ValueKind is not JsonValueKind.Array)
            return null;

        var result = new List<HarHeader>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind is JsonValueKind.Object &&
                item.TryGetProperty("name", out var headerName) && headerName.ValueKind is JsonValueKind.String &&
                item.TryGetProperty("value", out var headerValue) && headerValue.ValueKind is JsonValueKind.String)
            {
                result.Add(new HarHeader { Name = headerName.GetString(), Value = headerValue.GetString() });
            }
        }

        return result;
    }

    private static string? GetExtensionString(Dictionary<string, JsonElement>? extensionData, string name)
    {
        return extensionData is not null && extensionData.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;
    }

    private static bool AreEqual(HttpRecordingEntry left, HttpRecordingEntry right)
    {
        return left.Method == right.Method &&
               left.RequestUri == right.RequestUri &&
               left.FinalRequestUri == right.FinalRequestUri &&
               left.StatusCode == right.StatusCode &&
               left.ReasonPhrase == right.ReasonPhrase &&
               left.HttpVersion == right.HttpVersion &&
               left.RecordedAt.EqualsExact(right.RecordedAt) &&
               AreBodiesEqual(left.RequestBody, right.RequestBody) &&
               AreBodiesEqual(left.ResponseBody, right.ResponseBody) &&
               AreHeadersEqual(left.RequestHeaders, right.RequestHeaders) &&
               AreHeadersEqual(left.ResponseHeaders, right.ResponseHeaders) &&
               AreHeadersEqual(left.ResponseTrailingHeaders, right.ResponseTrailingHeaders);

        static bool AreBodiesEqual(byte[]? left, byte[]? right)
        {
            return left is null || right is null ? left == right : left.AsSpan().SequenceEqual(right);
        }

        static bool AreHeadersEqual(Dictionary<string, string[]>? left, Dictionary<string, string[]>? right)
        {
            if (left is null || right is null)
                return left == right;

            return left.Count == right.Count && left.All(header => header.Value is not null && right.TryGetValue(header.Key, out var values) && header.Value.AsSpan().SequenceEqual(values));
        }
    }

    /// <summary>Groups the archived headers by name. Headers without a name are skipped: there is nothing to look them up by.</summary>
    private static Dictionary<string, string[]>? ConvertFromHarHeaders(List<HarHeader>? headers)
    {
        if (headers is null || headers.Count is 0)
            return null;

        var values = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in headers)
        {
            // The list can contain null, whatever its annotation says
            if (header?.Name is not { Length: > 0 } name)
                continue;

            if (!values.TryGetValue(name, out var headerValues))
            {
                headerValues = [];
                values.Add(name, headerValues);
            }

            headerValues.Add(header.Value ?? "");
        }

        return values.Count is 0 ? null : values.ToDictionary(header => header.Key, header => header.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    private static HarEntry ConvertToHarEntry(HttpRecordingEntry entry)
    {
        var httpVersion = entry.HttpVersion is { } version ? "HTTP/" + version : "";
        var request = new HarRequest
        {
            Method = entry.Method,
            Url = entry.RequestUri,
            HttpVersion = httpVersion,
            QueryString = ConvertToHarQueryString(entry.RequestUri),
            Headers = ConvertToHarHeaders(entry.RequestHeaders),
            HeadersSize = UnknownSize,
            BodySize = entry.RequestBody?.Length ?? UnknownSize,
        };

        var response = new HarResponse
        {
            Status = entry.StatusCode,
            StatusText = entry.ReasonPhrase ?? "",
            HttpVersion = httpVersion,
            Headers = ConvertToHarHeaders(entry.ResponseHeaders),
            HeadersSize = UnknownSize,
            BodySize = entry.ResponseBody?.Length ?? UnknownSize,
            ExtensionData = CreateResponseExtensionData(entry),
        };

        // Request body
        if (entry.RequestBody is { Length: > 0 })
        {
            var contentType = GetContentType(entry.RequestHeaders);

            var postData = new HarPostData
            {
                MimeType = contentType,
            };

            if (TryDecodeText(entry.RequestBody, request.Headers, contentType, out var requestText))
            {
                postData.Text = requestText;
            }
            else
            {
                postData.Text = Convert.ToBase64String(entry.RequestBody);
                postData.ExtensionData = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    [HarPostDataExtensions.DefaultEncodingExtensionName] = Base64EncodingValue,
                };
            }

            request.PostData = postData;
        }

        // Response body
        if (entry.ResponseBody is { Length: > 0 } responseBody)
        {
            var mimeType = GetContentType(entry.ResponseHeaders);
            var content = new HarContent { MimeType = mimeType };

            // HAR expects the decoded body, and the other tools show it
            var encodings = HttpContentEncoding.GetEncodings(entry.ResponseHeaders);
            if (encodings.Count > 0)
            {
                if (HttpContentEncoding.TryDecode(responseBody, encodings, out var decodedBody))
                {
                    content.Compression = decodedBody.Length - responseBody.Length;
                    responseBody = decodedBody;
                }
                else
                {
                    content.ExtensionData = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [EncodedExtensionName] = TrueValue };
                }
            }

            content.Size = responseBody.Length;
            if (TryDecodeText(responseBody, response.Headers, mimeType, out var responseText))
            {
                content.Text = responseText;
            }
            else
            {
                content.Encoding = "base64";
                content.Text = Convert.ToBase64String(responseBody);
            }

            response.Content = content;
        }

        return new HarEntry
        {
            StartedDateTime = entry.RecordedAt,
            Time = UnknownSize,
            Request = request,
            Response = response,
        };
    }

    private static Dictionary<string, JsonElement>? CreateResponseExtensionData(HttpRecordingEntry entry)
    {
        Dictionary<string, JsonElement>? result = null;
        if (entry.FinalRequestUri is { } finalRequestUri)
        {
            result ??= new(StringComparer.Ordinal);
            result[FinalRequestUriExtensionName] = CreateJsonElement(writer => writer.WriteStringValue(finalRequestUri));
        }

        if (entry.ResponseTrailingHeaders is { Count: > 0 } trailingHeaders)
        {
            result ??= new(StringComparer.Ordinal);
            result[TrailingHeadersExtensionName] = CreateJsonElement(writer =>
            {
                writer.WriteStartArray();
                foreach (var header in ConvertToHarHeaders(trailingHeaders))
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", header.Name);
                    writer.WriteString("value", header.Value);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            });
        }

        return result;
    }

    /// <summary>Splits the query string of a URL. As in the archives of the browsers, the names and the values stay percent-encoded.</summary>
    private static List<HarQueryParameter> ConvertToHarQueryString(string requestUri)
    {
        var result = new List<HarQueryParameter>();
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var uri) || uri.Query.Length <= 1)
            return result;

        foreach (var parameter in uri.Query[1..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separatorIndex = parameter.IndexOf('=', StringComparison.Ordinal);
            result.Add(separatorIndex < 0
                ? new HarQueryParameter { Name = parameter, Value = "" }
                : new HarQueryParameter { Name = parameter[..separatorIndex], Value = parameter[(separatorIndex + 1)..] });
        }

        return result;
    }

    private static List<HarHeader> ConvertToHarHeaders(Dictionary<string, string[]>? headers)
    {
        var result = new List<HarHeader>();
        if (headers is not null)
        {
            foreach (var (name, values) in headers)
            {
                foreach (var value in values ?? [])
                {
                    result.Add(new HarHeader { Name = name, Value = value });
                }
            }
        }

        return result;
    }

    private static string GetContentType(Dictionary<string, string[]>? headers)
    {
        if (headers is not null && headers.TryGetValue(ContentTypeHeaderName, out var contentTypes) && contentTypes is [{ }, ..])
        {
            return contentTypes[0];
        }

        return "application/octet-stream";
    }

    private static bool IsTextMediaType(string contentType)
    {
        var separatorIndex = contentType.IndexOf(';', StringComparison.Ordinal);
        var mediaType = separatorIndex >= 0 ? contentType[..separatorIndex].Trim() : contentType.Trim();

        if (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "application/javascript", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "application/xml", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ||
               mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase) ||
               mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Decodes a body with its charset. Returns <see langword="false"/> when the body is not a text, or when loading the text would not give the same bytes.</summary>
    private static bool TryDecodeText(byte[] bytes, List<HarHeader> headers, string contentType, [NotNullWhen(true)] out string? text)
    {
        text = null;
        if (!IsTextMediaType(contentType))
            return false;

        try
        {
            var charset = GetCharset(contentType)?.Trim('"');
            var encoding = Encoding.GetEncoding(string.IsNullOrEmpty(charset) ? "utf-8" : charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            text = encoding.GetString(bytes);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            // Unknown charset, or bytes that are not valid in this charset (DecoderFallbackException is an ArgumentException)
            return false;
        }

        return EncodeText(text, headers, contentType, out var replacedContentType).AsSpan().SequenceEqual(bytes) && replacedContentType is null;
    }

    /// <summary>Converts the HAR <c>httpVersion</c> field (e.g. <c>HTTP/1.1</c>) to the version string used by <see cref="HttpRecordingEntry.HttpVersion"/>.</summary>
    private static string? ParseHttpVersion(string? httpVersion)
    {
        if (string.IsNullOrEmpty(httpVersion))
            return null;

        const string Prefix = "HTTP/";
        var value = httpVersion.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? httpVersion[Prefix.Length..] : httpVersion;

        // The browsers write the name of the protocol negotiated with the server
        return value switch
        {
            "2" or "h2" or "h2c" => "2.0",
            "3" or "h3" => "3.0",
            _ => Version.TryParse(value, out _) ? value : null,
        };
    }

    private static JsonElement CreateJsonElement(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            write(writer);
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static string GetCreatorVersion()
    {
        var informationalVersion = typeof(HarHttpRecordingStore).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(informationalVersion))
        {
            // Strip the source-revision suffix that the SDK appends (1.2.3+abcdef).
            var separatorIndex = informationalVersion.IndexOf('+', StringComparison.Ordinal);
            return separatorIndex >= 0 ? informationalVersion[..separatorIndex] : informationalVersion;
        }

        return typeof(HarHttpRecordingStore).Assembly.GetName().Version?.ToString() ?? "";
    }

    /// <summary>The original data of an entry, which holds more than the <see cref="HttpRecordingEntry"/>.</summary>
    private sealed record LoadedEntry(HarDocument Document, HarEntry Entry);
}
