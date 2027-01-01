using System.Net;
using System.Net.Http.Headers;

namespace Meziantou.Framework.HttpArchive;

/// <summary>Provides extension methods for converting HAR entries to <see cref="HttpRequestMessage"/> and <see cref="HttpResponseMessage"/>.</summary>
public static class HarEntryExtensions
{
    private const string ContentTypeHeaderName = "Content-Type";
    private const string CookieHeaderName = "Cookie";
    private const string SetCookieHeaderName = "Set-Cookie";
    private const string FormMediaType = "application/x-www-form-urlencoded";

    private static readonly HashSet<string> ContentHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Disposition",
        "Content-Encoding",
        "Content-Language",
        "Content-Length",
        "Content-Location",
        "Content-MD5",
        "Content-Range",
        ContentTypeHeaderName,
        "Expires",
        "Last-Modified",
        "Allow",
    };

    /// <summary>
    /// Headers that describe the bytes as they travelled on the wire. The reconstructed content holds the
    /// decoded body from <c>content.text</c>, so replaying these would describe bytes that are no longer there:
    /// a stale Content-Length makes the send fail outright. The recorded values remain available on
    /// <see cref="HarResponse.Content"/>, <see cref="HarRequest.BodySize"/> and the header lists.
    /// </summary>
    private static readonly HashSet<string> WireOnlyHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Length",
        "Content-Encoding",
    };

    /// <summary>Creates an <see cref="HttpRequestMessage"/> from a HAR entry.</summary>
    /// <param name="entry">The HAR entry to convert.</param>
    /// <returns>An <see cref="HttpRequestMessage"/> representing the HAR request.</returns>
    /// <exception cref="InvalidOperationException">The entry does not contain a request.</exception>
    public static HttpRequestMessage ToHttpRequestMessage(this HarEntry entry)
    {
        var request = entry.Request ?? throw new InvalidOperationException("The HAR entry does not contain a request.");
        return request.ToHttpRequestMessage();
    }

    /// <summary>Creates an <see cref="HttpResponseMessage"/> from a HAR entry.</summary>
    /// <param name="entry">The HAR entry to convert.</param>
    /// <returns>An <see cref="HttpResponseMessage"/> representing the HAR response.</returns>
    /// <exception cref="InvalidOperationException">The entry does not contain a response.</exception>
    public static HttpResponseMessage ToHttpResponseMessage(this HarEntry entry)
    {
        var response = entry.Response ?? throw new InvalidOperationException("The HAR entry does not contain a response.");
        return response.ToHttpResponseMessage();
    }

    /// <summary>Creates an <see cref="HttpRequestMessage"/> from a HAR request.</summary>
    /// <param name="request">The HAR request to convert.</param>
    /// <returns>An <see cref="HttpRequestMessage"/> representing the HAR request.</returns>
    /// <remarks>
    /// <para>
    /// When the archive recorded the body as <c>params</c> instead of <c>text</c>, a
    /// <c>application/x-www-form-urlencoded</c> body is rebuilt from the parameters. Multipart bodies cannot be
    /// rebuilt this way because the original boundary is not part of the archive; they convert to an empty body.
    /// </para>
    /// <para>
    /// A body whose <see cref="HarPostDataExtensions.DefaultEncodingExtensionName"/> custom field is <c>base64</c> is decoded.
    /// When the text is not valid base64, or when the encoding is not known, the text is used as it is.
    /// </para>
    /// <para>
    /// A text is encoded with the charset of the content type. When .NET does not know this charset, or when it cannot
    /// represent the text, the text is encoded in UTF-8 and the charset of the <c>Content-Type</c> header is replaced.
    /// </para>
    /// <para>
    /// A header, a cookie or a MIME type that contains a carriage return, a line feed or a NUL character is skipped, as a
    /// header whose name is not valid: it cannot be the value of one HTTP header.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The request does not contain a method or a URL.</exception>
    /// <exception cref="ArgumentException">The method is empty, or contains only white space.</exception>
    /// <exception cref="FormatException">The method is not a valid HTTP token, or the URL is not an absolute URL.</exception>
    public static HttpRequestMessage ToHttpRequestMessage(this HarRequest request)
    {
        var message = new HttpRequestMessage
        {
            Method = new HttpMethod(request.Method ?? throw new InvalidOperationException("The HAR request does not contain a method.")),
            RequestUri = new Uri(request.Url ?? throw new InvalidOperationException("The HAR request does not contain a URL.")),
            Version = ParseHttpVersion(request.HttpVersion),
        };

        // When the body was not captured but the entity headers describing it were, an empty content holds them.
        if (request.PostData is not null || HasContentHeader(request.Headers))
        {
            message.Content = CreateRequestContent(request.PostData, request.Headers);
        }

        CopyMessageHeaders(request.Headers, message.Headers);

        // Some tools record cookies only in the structured list, without the header that carried them.
        if (request.Cookies is { Count: > 0 } cookies && !message.Headers.Contains(CookieHeaderName) && BuildCookieHeader(cookies) is { Length: > 0 } cookieHeader)
        {
            TryAddHeader(message.Headers, CookieHeaderName, cookieHeader);
        }

        return message;
    }

    private static ByteArrayContent CreateRequestContent(HarPostData? postData, List<HarHeader>? headers)
    {
        if (postData?.Text is { } text &&
            HarPostDataExtensions.TryGetEncoding(postData, HarPostDataExtensions.DefaultEncodingExtensionName, out var encoding) &&
            string.Equals(encoding, "base64", StringComparison.OrdinalIgnoreCase) &&
            HarBase64.TryDecode(text, out var bytes))
        {
            var content = new ByteArrayContent(bytes);
            CopyContentHeaders(headers, content.Headers, postData.MimeType);
            return content;
        }

        return CreateTextContent(GetRequestText(postData), headers, postData?.MimeType);
    }

    private static string? GetRequestText(HarPostData? postData)
    {
        if (postData?.Text is { } text)
            return text;

        if (postData?.Params is { Count: > 0 } parameters && IsFormMediaType(postData.MimeType))
        {
            return BuildFormUrlEncodedBody(parameters);
        }

        return null;
    }

    private static bool IsFormMediaType(string? mimeType)
    {
        // MediaTypeHeaderValue rejects a form type whose parameters are malformed
        var mediaType = mimeType.AsSpan();
        var parametersIndex = mediaType.IndexOf(';');
        if (parametersIndex >= 0)
        {
            mediaType = mediaType[..parametersIndex];
        }

        return mediaType.Trim().Equals(FormMediaType, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildFormUrlEncodedBody(List<HarPostDataParameter> parameters)
    {
        // Archives store the parameters already percent-encoded, exactly as they were split out of the body,
        // so they are joined back as-is rather than re-encoded.
        var builder = new StringBuilder();
        foreach (var parameter in SkipNull(parameters))
        {
            if (builder.Length > 0)
            {
                builder.Append('&');
            }

            builder.Append(parameter.Name).Append('=').Append(parameter.Value);
        }

        return builder.ToString();
    }

    private static bool HasContentHeader(List<HarHeader>? headers)
    {
        foreach (var header in SkipNull(headers))
        {
            if (header.Name is not { } name || !IsValidHeaderValue(header.Value))
                continue;

            if (!WireOnlyHeaderNames.Contains(name) && ContentHeaderNames.Contains(name))
                return true;
        }

        return false;
    }

    /// <summary>Creates an <see cref="HttpResponseMessage"/> from a HAR response.</summary>
    /// <param name="response">The HAR response to convert.</param>
    /// <returns>An <see cref="HttpResponseMessage"/> representing the HAR response.</returns>
    /// <remarks>
    /// <para>
    /// The text is encoded with the charset of the content type. When .NET does not know this charset, or when it cannot
    /// represent the text, the text is encoded in UTF-8 and the charset of the <c>Content-Type</c> header is replaced.
    /// </para>
    /// <para>
    /// A header, a cookie or a MIME type that contains a carriage return, a line feed or a NUL character is skipped, as a
    /// header whose name is not valid: it cannot be the value of one HTTP header.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The status code is negative or greater than 999.</exception>
    /// <exception cref="FormatException">The reason phrase contains a new line.</exception>
    public static HttpResponseMessage ToHttpResponseMessage(this HarResponse response)
    {
        var message = new HttpResponseMessage
        {
            StatusCode = (HttpStatusCode)response.Status,
            ReasonPhrase = response.StatusText,
            Version = ParseHttpVersion(response.HttpVersion),
        };

        message.Content = CreateResponseContent(response.Content, response.Headers);

        CopyMessageHeaders(response.Headers, message.Headers);

        if (response.Cookies is { Count: > 0 } cookies && !message.Headers.Contains(SetCookieHeaderName))
        {
            foreach (var cookie in SkipNull(cookies))
            {
                TryAddHeader(message.Headers, SetCookieHeaderName, BuildSetCookieHeader(cookie));
            }
        }

        return message;
    }

    private static string BuildCookieHeader(List<HarCookie> cookies)
    {
        var builder = new StringBuilder();
        foreach (var cookie in SkipNull(cookies))
        {
            // Without this cookie, the header is still valid
            if (!IsValidHeaderValue(cookie.Name) || !IsValidHeaderValue(cookie.Value))
                continue;

            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            builder.Append(cookie.Name).Append('=').Append(cookie.Value);
        }

        return builder.ToString();
    }

    private static string BuildSetCookieHeader(HarCookie cookie)
    {
        var builder = new StringBuilder();
        builder.Append(cookie.Name).Append('=').Append(cookie.Value);

        if (!string.IsNullOrEmpty(cookie.Path))
        {
            builder.Append("; Path=").Append(cookie.Path);
        }

        if (!string.IsNullOrEmpty(cookie.Domain))
        {
            builder.Append("; Domain=").Append(cookie.Domain);
        }

        if (cookie.Expires is { } expires)
        {
            builder.Append("; Expires=").Append(expires.UtcDateTime.ToString("R", CultureInfo.InvariantCulture));
        }

        if (cookie.HttpOnly is true)
        {
            builder.Append("; HttpOnly");
        }

        if (cookie.Secure is true)
        {
            builder.Append("; Secure");
        }

        return builder.ToString();
    }

    private static ByteArrayContent CreateResponseContent(HarContent? harContent, List<HarHeader>? headers)
    {
        if (harContent?.Text is { } text && string.Equals(harContent.Encoding, "base64", StringComparison.OrdinalIgnoreCase) && HarBase64.TryDecode(text, out var bytes))
        {
            var content = new ByteArrayContent(bytes);
            CopyContentHeaders(headers, content.Headers, harContent.MimeType);
            return content;
        }

        return CreateTextContent(harContent?.Text, headers, harContent?.MimeType);
    }

    /// <summary>
    /// Encodes the text with the charset of its content type, so that reading the content gives the text of the archive.
    /// When .NET does not know this charset, or when it cannot represent the text, the content is encoded in UTF-8 and its
    /// content type says so.
    /// </summary>
    private static ByteArrayContent CreateTextContent(string? text, List<HarHeader>? headers, string? fallbackMimeType)
    {
        if (string.IsNullOrEmpty(text))
        {
            var emptyContent = new ByteArrayContent([]);
            CopyContentHeaders(headers, emptyContent.Headers, fallbackMimeType);
            return emptyContent;
        }

        var charset = GetCharset(headers, fallbackMimeType);
        var bytes = charset is null ? null : TryEncode(text, charset);
        var content = new ByteArrayContent(bytes ?? Encoding.UTF8.GetBytes(text));
        CopyContentHeaders(headers, content.Headers, fallbackMimeType);
        if (charset is not null && bytes is null && content.Headers.ContentType is { } contentType)
        {
            contentType.CharSet = Encoding.UTF8.WebName;
        }

        return content;
    }

    /// <summary>Gets the charset <see cref="HttpContent.ReadAsStringAsync()"/> uses, or <see langword="null"/> when there is none.</summary>
    private static string? GetCharset(List<HarHeader>? headers, string? fallbackMimeType)
    {
        // Reading ContentType parses the header, which normalizes its recorded value, so this uses another content
        using var content = new ByteArrayContent([]);
        CopyContentHeaders(headers, content.Headers, fallbackMimeType);
        return content.Headers.ContentType?.CharSet;
    }

    /// <summary>Encodes a text, or returns <see langword="null"/> when the charset is unknown or cannot represent the text.</summary>
    private static byte[]? TryEncode(string text, string charset)
    {
        // As HttpContent does, remove at most one set of quotes
        if (charset is ['"', .. { Length: > 0 } unquotedCharset, '"'])
        {
            charset = unquotedCharset;
        }

        try
        {
            var encoding = Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var bytes = encoding.GetBytes(text);

            // Some code pages replace characters without using the fallback: ISO-2022-JP writes the half-width katakana as
            // full-width ones
            return encoding.CodePage == Encoding.UTF8.CodePage || encoding.GetString(bytes) == text ? bytes : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            // Unknown charset, disabled charset (UTF-7), or a character that the charset cannot represent (EncoderFallbackException
            // and DecoderFallbackException are ArgumentException)
            return null;
        }
    }

    /// <summary>Copies the archived headers onto the message, except the entity headers. Headers without a name, or that are not valid, are skipped.</summary>
    private static void CopyMessageHeaders(List<HarHeader>? headers, HttpHeaders messageHeaders)
    {
        foreach (var header in SkipNull(headers))
        {
            if (header.Name is { } name && !ContentHeaderNames.Contains(name))
            {
                TryAddHeader(messageHeaders, name, header.Value);
            }
        }
    }

    /// <summary>
    /// Copies the archived entity headers onto the content.
    /// <paramref name="fallbackMimeType"/> is applied only when the archive contained no Content-Type header,
    /// so the content never ends up with two of them.
    /// </summary>
    private static void CopyContentHeaders(List<HarHeader>? headers, HttpContentHeaders contentHeaders, string? fallbackMimeType)
    {
        var hasContentType = false;
        foreach (var header in SkipNull(headers))
        {
            if (header.Name is not { } name || WireOnlyHeaderNames.Contains(name) || !ContentHeaderNames.Contains(name))
                continue;

            if (TryAddHeader(contentHeaders, name, header.Value))
            {
                hasContentType |= string.Equals(name, ContentTypeHeaderName, StringComparison.OrdinalIgnoreCase);
            }
        }

        if (!hasContentType && !string.IsNullOrEmpty(fallbackMimeType))
        {
            TryAddHeader(contentHeaders, ContentTypeHeaderName, fallbackMimeType);
        }
    }

    /// <summary>
    /// Adds a header, unless its name or its value cannot be sent. <see cref="HttpHeaders.TryAddWithoutValidation(string, string)"/>
    /// checks the name only, and the line breaks of a value would start other headers.
    /// </summary>
    private static bool TryAddHeader(HttpHeaders headers, string name, string? value)
    {
        return IsValidHeaderValue(value) && headers.TryAddWithoutValidation(name, value);
    }

    private static bool IsValidHeaderValue(string? value) => value.AsSpan().IndexOfAny('\r', '\n', '\0') < 0;

    /// <summary>The lists read from an archive can hold <see langword="null"/>, whatever their annotations say.</summary>
    private static IEnumerable<T> SkipNull<T>(List<T>? items)
        where T : class
    {
        return items is null ? [] : items.Where(item => item is not null);
    }

    private static Version ParseHttpVersion(string? httpVersion)
    {
        return httpVersion switch
        {
            "HTTP/1.0" or "http/1.0" => new Version(1, 0),
            "HTTP/1.1" or "http/1.1" => new Version(1, 1),
            "HTTP/2" or "HTTP/2.0" or "http/2" or "http/2.0" or "h2" or "h2c" => new Version(2, 0),
            "HTTP/3" or "HTTP/3.0" or "http/3" or "http/3.0" or "h3" => new Version(3, 0),
            _ => new Version(1, 1),
        };
    }
}
