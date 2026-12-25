using System.Text.Json.Serialization;

namespace Meziantou.Framework.Http.Recording;

/// <summary>Represents a recorded HTTP request/response pair.</summary>
public sealed class HttpRecordingEntry
{
    /// <summary>Gets or sets the HTTP method (e.g., GET, POST).</summary>
    [JsonPropertyName("method")]
    public required string Method { get; set; }

    /// <summary>Gets or sets the absolute request URI.</summary>
    /// <remarks>The JSON store also writes a <see langword="null"/> value: it loads such an entry, but not one without this property.</remarks>
    [JsonPropertyName("requestUri")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings")]
    public required string RequestUri { get; set; }

    /// <summary>Gets or sets the absolute URI of the last request that was sent, when it is not <see cref="RequestUri"/>: the inner handler followed redirects or rewrote the URI.</summary>
    /// <remarks>The <see cref="HttpResponseMessage.RequestMessage"/> of the replayed response has this URI, as the one of the real response does.</remarks>
    [JsonPropertyName("finalRequestUri")]
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings")]
    public string? FinalRequestUri { get; set; }

    /// <summary>Gets or sets the request headers.</summary>
    [JsonPropertyName("requestHeaders")]
    public Dictionary<string, string[]>? RequestHeaders { get; set; }

    /// <summary>Gets or sets the request body.</summary>
    [JsonPropertyName("requestBody")]
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays")]
    public byte[]? RequestBody { get; set; }

    /// <summary>Gets or sets the HTTP status code.</summary>
    [JsonPropertyName("statusCode")]
    public required int StatusCode { get; set; }

    /// <summary>Gets or sets the reason phrase returned with the status code, when the server sent one.</summary>
    [JsonPropertyName("reasonPhrase")]
    public string? ReasonPhrase { get; set; }

    /// <summary>Gets or sets the HTTP version of the response (e.g., 1.1, 2.0). When <see langword="null"/>, the default version is used on replay.</summary>
    [JsonPropertyName("httpVersion")]
    public string? HttpVersion { get; set; }

    /// <summary>Gets or sets the response headers.</summary>
    [JsonPropertyName("responseHeaders")]
    public Dictionary<string, string[]>? ResponseHeaders { get; set; }

    /// <summary>Gets or sets the response body.</summary>
    [JsonPropertyName("responseBody")]
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays")]
    public byte[]? ResponseBody { get; set; }

    /// <summary>Gets or sets the headers the server sent after the response body (e.g., the status of a gRPC call).</summary>
    [JsonPropertyName("responseTrailingHeaders")]
    public Dictionary<string, string[]>? ResponseTrailingHeaders { get; set; }

    /// <summary>Gets or sets the timestamp when this entry was recorded.</summary>
    [JsonPropertyName("recordedAt")]
    public DateTimeOffset RecordedAt { get; set; }

    /// <summary>Creates a copy that shares nothing with this instance.</summary>
    internal HttpRecordingEntry Clone()
    {
        return new HttpRecordingEntry
        {
            Method = Method,
            RequestUri = RequestUri,
            FinalRequestUri = FinalRequestUri,
            RequestHeaders = CloneHeaders(RequestHeaders),
            RequestBody = CloneArray(RequestBody),
            StatusCode = StatusCode,
            ReasonPhrase = ReasonPhrase,
            HttpVersion = HttpVersion,
            ResponseHeaders = CloneHeaders(ResponseHeaders),
            ResponseBody = CloneArray(ResponseBody),
            ResponseTrailingHeaders = CloneHeaders(ResponseTrailingHeaders),
            RecordedAt = RecordedAt,
        };

        static T[]? CloneArray<T>(T[]? array) => array is null ? null : [.. array];

        static Dictionary<string, string[]>? CloneHeaders(Dictionary<string, string[]>? headers)
        {
            return headers?.ToDictionary(header => header.Key, header => CloneArray(header.Value)!, headers.Comparer);
        }
    }
}
