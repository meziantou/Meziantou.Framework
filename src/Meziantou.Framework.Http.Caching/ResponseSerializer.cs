using System.Net.Http.Headers;
using System.Text.Json;

namespace Meziantou.Framework.Http.Caching;

internal static class ResponseSerializer
{
    public static async Task<byte[]> SerializeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var serialized = await SerializeAsync(response, maximumSize: null, cancellationToken).ConfigureAwait(false);
        return serialized!;
    }

    /// <summary>Serializes the response, or returns <see langword="null"/> when it exceeds <paramref name="maximumSize"/>.</summary>
    /// <remarks>
    /// The body is read through <see cref="BoundedContentReader"/> so that a response which announces no
    /// <c>Content-Length</c> cannot push an unbounded number of bytes into memory before being rejected. It
    /// is checked before it is serialized: JSON encoding only grows the payload, since the body is
    /// Base64-encoded and the headers are added, so a body already over the limit can never fit and the
    /// serialization is skipped entirely.
    /// </remarks>
    public static Task<byte[]?> SerializeAsync(HttpResponseMessage response, long? maximumSize, CancellationToken cancellationToken)
    {
        return SerializeAsync(response, maximumSize, excludedHeaders: null, cancellationToken);
    }

    /// <summary>Serializes the response without the <paramref name="excludedHeaders"/>, or returns <see langword="null"/> when it exceeds <paramref name="maximumSize"/>.</summary>
    public static async Task<byte[]?> SerializeAsync(HttpResponseMessage response, long? maximumSize, ICollection<string>? excludedHeaders, CancellationToken cancellationToken)
    {
        byte[]? content;
        if (response.Content is null)
        {
            content = null;
        }
        else
        {
            // Not ReadAsByteArrayAsync, even without a limit: it throws when the Content-Length header is over int.MaxValue,
            // which the response to a HEAD request for a large resource has with an empty body
            content = await BoundedContentReader.ReadAsync(response, maximumSize ?? long.MaxValue, cancellationToken).ConfigureAwait(false);
            if (content is null)
                return null;
        }

        var serialized = new SerializedResponseMessage
        {
            HttpStatusCode = response.StatusCode,
            ReasonPhrase = response.ReasonPhrase,
            Headers = CopyHeaders(response.Headers, excludedHeaders),
            ContentHeaders = CopyHeaders(response.Content?.Headers, excludedHeaders),
            TrailingHeaders = CopyHeaders(response.TrailingHeaders, excludedHeaders),
            Content = content,
        };

        var payload = JsonSerializer.SerializeToUtf8Bytes(serialized, SerializationContext.Default.SerializedResponseMessage);
        if (maximumSize is not null && payload.Length > maximumSize.GetValueOrDefault())
            return null;

        return payload;
    }

    /// <summary>Decodes the payload, or throws a <see cref="JsonException"/> when it cannot be turned back into a response.</summary>
    /// <remarks>
    /// Entries come from an external store and can be truncated or corrupted. Validating on read keeps the
    /// failure inside the cache lookup, where it is turned into a cache miss, instead of letting it escape
    /// from the message handler once the response is being built. Well-formed JSON is not enough: a corrupted
    /// byte can leave the payload well-formed while making the body invalid Base64 or the status code out of
    /// range, which only fails once the response is built. The decoded message can be given to
    /// <see cref="Deserialize(SerializedResponseMessage, out byte[])"/>, so the payload is not decoded twice.
    /// </remarks>
    public static SerializedResponseMessage DeserializeValidated(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            throw new JsonException("The serialized response is empty");

        return DeserializeMessage(data);
    }

    public static HttpResponseMessage Deserialize(byte[] data)
    {
        return Deserialize(data, out _);
    }

    /// <summary>Deserializes the response, and returns its body in <paramref name="content"/>.</summary>
    public static HttpResponseMessage Deserialize(byte[] data, out byte[]? content)
    {
        return Deserialize(DeserializeMessage(data), out content);
    }

    /// <summary>Builds the response from a message decoded by <see cref="DeserializeValidated"/>, and returns its body in <paramref name="content"/>.</summary>
    /// <remarks>The response wraps the body of <paramref name="serialized"/> without copying it: build a single response from a message.</remarks>
    public static HttpResponseMessage Deserialize(SerializedResponseMessage serialized, out byte[]? content)
    {
        content = serialized.Content;

        var response = new HttpResponseMessage(serialized.HttpStatusCode)
        {
            ReasonPhrase = serialized.ReasonPhrase,
        };

        if (serialized.Content is not null)
        {
            response.Content = new ByteArrayContent(serialized.Content);
        }

        if (serialized.Headers is not null)
        {
            foreach (var header in serialized.Headers)
            {
                response.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        if (response.Content is not null && serialized.ContentHeaders is not null)
        {
            foreach (var header in serialized.ContentHeaders)
            {
                response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        if (serialized.TrailingHeaders is not null)
        {
            foreach (var header in serialized.TrailingHeaders)
            {
                response.TrailingHeaders.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return response;
    }

    /// <summary>Deserializes the payload, or throws a <see cref="JsonException"/> when it does not describe a response <see cref="Deserialize(byte[])"/> can build.</summary>
    private static SerializedResponseMessage DeserializeMessage(ReadOnlySpan<byte> data)
    {
        var serialized = JsonSerializer.Deserialize(data, SerializationContext.Default.SerializedResponseMessage)
            ?? throw new JsonException("The serialized response is null");

        // The checks of the HttpResponseMessage constructor and of the ReasonPhrase setter
        if ((int)serialized.HttpStatusCode is < 0 or > 999)
            throw new JsonException("The serialized status code is out of range");

        if (serialized.ReasonPhrase is not null && serialized.ReasonPhrase.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
            throw new JsonException("The serialized reason phrase contains a new-line or NUL character");

        if (HasHeaderWithoutValues(serialized.Headers) || HasHeaderWithoutValues(serialized.ContentHeaders) || HasHeaderWithoutValues(serialized.TrailingHeaders))
            throw new JsonException("A serialized header has no values");

        return serialized;

        static bool HasHeaderWithoutValues(IEnumerable<KeyValuePair<string, string[]>>? headers) => headers is not null && headers.Any(header => header.Value is null);
    }

    [return: NotNullIfNotNull(nameof(headers))]
    private static List<KeyValuePair<string, string[]>>? CopyHeaders(HttpHeaders? headers, ICollection<string>? excludedHeaders)
    {
        if (headers is null)
            return null;

        var result = new List<KeyValuePair<string, string[]>>();
        foreach (var header in headers)
        {
            if (excludedHeaders is not null && IsExcluded(header.Key, excludedHeaders))
                continue;

            result.Add(new KeyValuePair<string, string[]>(header.Key, header.Value.ToArray()));
        }

        return result;
    }

    private static bool IsExcluded(string name, ICollection<string> excludedHeaders)
    {
        // RFC 9110 Section 5.1: field names are case-insensitive
        foreach (var excludedHeader in excludedHeaders)
        {
            if (string.Equals(name, excludedHeader.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
