using System.Net;
using System.Net.Http.Headers;

namespace Meziantou.Framework.Http.Recording;

internal static class HttpMessageConverter
{
    private static readonly HashSet<string> ContentHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Disposition",
        "Content-Encoding",
        "Content-Language",
        "Content-Length",
        "Content-Location",
        "Content-MD5",
        "Content-Range",
        "Content-Type",
        "Expires",
        "Last-Modified",
        "Allow",
    };

    /// <summary>Adds the response to an entry created by <see cref="CreateFromRequestAsync"/>.</summary>
    /// <remarks>The caller must have buffered <see cref="HttpResponseMessage.Content"/> so the caller of the handler can still read it.</remarks>
    public static async Task SetResponseAsync(HttpRecordingEntry entry, HttpRequestMessage request, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        entry.StatusCode = (int)response.StatusCode;
        entry.ReasonPhrase = response.ReasonPhrase;
        entry.HttpVersion = response.Version.ToString();
        entry.RecordedAt = DateTimeOffset.UtcNow;
        entry.ResponseHeaders = CaptureHeaders(response.Headers, response.Content.Headers);
        entry.ResponseBody = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        // The trailing headers are only available once the body is read
        var trailingHeaders = CaptureHeaders(response.TrailingHeaders, contentHeaders: null);
        entry.ResponseTrailingHeaders = trailingHeaders.Count is 0 ? null : trailingHeaders;

        var lastRequest = response.RequestMessage ?? request;
        if (lastRequest.RequestUri is { IsAbsoluteUri: true } && GetRequestUri(lastRequest) is var finalRequestUri && !string.Equals(finalRequestUri, entry.RequestUri, StringComparison.Ordinal))
        {
            entry.FinalRequestUri = finalRequestUri;
        }
    }

    /// <summary>Builds the request part of an entry. It carries everything a matcher may read: method, URI, headers and body.</summary>
    /// <remarks>
    /// The caller must have buffered <see cref="HttpRequestMessage.Content"/> so the body can be read without consuming it.
    /// It must also call this method before it sends the request: a handler that follows redirects changes the URI, the
    /// method, the headers and the content of the message.
    /// </remarks>
    public static async Task<HttpRecordingEntry> CreateFromRequestAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var entry = new HttpRecordingEntry
        {
            Method = request.Method.Method,
            RequestUri = GetRequestUri(request),
            RequestHeaders = CaptureHeaders(request.Headers, request.Content?.Headers),
            StatusCode = 0,
        };

        if (request.Content is not null)
        {
            entry.RequestBody = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        return entry;
    }

    public static HttpResponseMessage ToHttpResponseMessage(HttpRecordingEntry entry, HttpRequestMessage request)
    {
        if (entry.StatusCode is < 0 or > 999)
        {
            throw new InvalidOperationException($"The recorded entry for {entry.Method} {HttpRecordingUri.Redact(entry.RequestUri)} has an out-of-range status code ({entry.StatusCode}). Valid values are between 0 and 999.");
        }

        // HttpResponseMessage throws a FormatException for these characters
        if (entry.ReasonPhrase.AsSpan().ContainsAny('\r', '\n', '\0'))
        {
            throw new InvalidOperationException($"The recorded entry for {entry.Method} {HttpRecordingUri.Redact(entry.RequestUri)} has a reason phrase that contains a new line or a NUL character.");
        }

        // A handler that follows redirects changes the URI of the request message
        if (entry.FinalRequestUri is not null && Uri.TryCreate(entry.FinalRequestUri, UriKind.Absolute, out var finalRequestUri))
        {
            request.RequestUri = finalRequestUri;
        }

        var response = new HttpResponseMessage((HttpStatusCode)entry.StatusCode)
        {
            RequestMessage = request,
            ReasonPhrase = entry.ReasonPhrase,
        };

        if (entry.HttpVersion is { } version && Version.TryParse(version, out var parsedVersion))
        {
            response.Version = parsedVersion;
        }

        HttpContent content = entry.ResponseBody is { Length: > 0 } body
            ? new ByteArrayContent(body)
            : new ByteArrayContent([]);

        response.Content = content;

        if (entry.ResponseHeaders is not null)
        {
            var isHeadResponseWithoutBody = entry.ResponseBody is not { Length: > 0 } && string.Equals(entry.Method, "HEAD", StringComparison.OrdinalIgnoreCase);
            foreach (var (name, values) in entry.ResponseHeaders)
            {
                // Content-Length is recomputed from the body we actually have. A recorded value can disagree with it
                // (a hand-edited recording, a sanitized body, a browser-exported HAR holding a decompressed payload),
                // and a wrong Content-Length makes consumers read past the data or wait for bytes that never arrive.
                // The response to a HEAD request is the exception: the header describes the body that a GET request would
                // get. It also does in a 304 response, but HttpClient buffers the responses to the other methods, and
                // throws when the Content-Length is larger than its buffer, even though the body is empty.
                if (!isHeadResponseWithoutBody && string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                AddHeader(ContentHeaderNames.Contains(name) ? content.Headers : response.Headers, name, values);
            }
        }

        if (entry.ResponseTrailingHeaders is not null)
        {
            foreach (var (name, values) in entry.ResponseTrailingHeaders)
            {
                AddHeader(response.TrailingHeaders, name, values);
            }
        }

        return response;
    }

    private static void AddHeader(HttpHeaders headers, string name, string[]? values)
    {
        // The values can be null despite their annotation: the JSON store loads "name": null
        if (values is not null)
        {
            headers.TryAddWithoutValidation(name, values);
        }
    }

    private static string GetRequestUri(HttpRequestMessage request)
    {
        // Credentials in the userinfo component, and the fragment, which is never sent to the server and can hold a token,
        // would otherwise be written to a recording file that is meant to be committed. Stripping them on both the record
        // and the lookup path keeps matching symmetric.
        return HttpRecordingUri.RemoveUserInfoAndFragment(request.RequestUri?.AbsoluteUri ?? "");
    }

    private static Dictionary<string, string[]> CaptureHeaders(
        HttpHeaders headers, HttpContentHeaders? contentHeaders)
    {
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, values) in headers)
        {
            result[name] = values.ToArray();
        }

        if (contentHeaders is not null)
        {
            foreach (var (name, values) in contentHeaders)
            {
                result[name] = values.ToArray();
            }
        }

        return result;
    }
}
