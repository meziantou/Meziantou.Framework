using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Meziantou.Framework.Http.Caching;

/// <summary>Converts a response to the payload of an entry, and back.</summary>
/// <remarks>
/// The payload is <see cref="FormatVersion"/>, the lengths of the metadata and of the body (32-bit little-endian integers), the
/// metadata (JSON), and the body as is. The body is not part of the JSON, which would encode it in Base64: the payload would be a third larger,
/// and a lookup would have to decode the whole body.
/// </remarks>
internal static class ResponseSerializer
{
    // The payloads of the earlier versions are a JSON object, so they start with '{'
    private const byte FormatVersion = 1;
    private const int PrefixLength = 1 + sizeof(int) + sizeof(int);

    /// <summary>Describes the response, whose body is <paramref name="body"/>, without the <paramref name="excludedHeaders"/>.</summary>
    public static SerializedResponseMessage CreateMessage(HttpResponseMessage response, ReadOnlyMemory<byte> body, IReadOnlyCollection<string>? excludedHeaders)
    {
        return new SerializedResponseMessage
        {
            HttpStatusCode = response.StatusCode,
            ReasonPhrase = response.ReasonPhrase,
            HttpVersion = response.Version.ToString(),
            Headers = CopyHeaders(response.Headers, excludedHeaders),
            ContentHeaders = CopyHeaders(response.Content.Headers, excludedHeaders),
            TrailingHeaders = CopyHeaders(response.TrailingHeaders, excludedHeaders),
            Body = body,
        };
    }

    /// <summary>Serializes the message, or returns <see langword="null"/> when the payload exceeds <paramref name="maximumSize"/>.</summary>
    public static byte[]? Serialize(SerializedResponseMessage message, long? maximumSize)
    {
        var metadata = JsonSerializer.SerializeToUtf8Bytes(message, SerializationContext.Default.SerializedResponseMessage);

        // Checked before the payload is allocated: a body that does not fit is not copied
        var length = (long)PrefixLength + metadata.Length + message.Body.Length;
        if (length > (maximumSize ?? long.MaxValue) || length > Array.MaxLength)
            return null;

        var payload = new byte[length];
        payload[0] = FormatVersion;
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(1), metadata.Length);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(1 + sizeof(int)), message.Body.Length);
        metadata.CopyTo(payload.AsSpan(PrefixLength));
        message.Body.Span.CopyTo(payload.AsSpan(PrefixLength + metadata.Length));
        return payload;
    }

    /// <summary>Decodes the payload, or throws a <see cref="JsonException"/> when it does not describe a response <see cref="CreateResponse"/> can build.</summary>
    /// <remarks>
    /// Entries come from an external store and can be truncated or corrupted. Validating on read keeps the
    /// failure inside the cache lookup, where it is turned into a cache miss, instead of letting it escape
    /// from the message handler once the response is being built. Well-formed JSON is not enough: a corrupted
    /// byte can leave it well-formed while making the status code out of range, which only fails once the
    /// response is built. The body of the message is a slice of <paramref name="payload"/>, which is not copied.
    /// </remarks>
    public static SerializedResponseMessage Deserialize(ReadOnlyMemory<byte> payload)
    {
        if (payload.IsEmpty)
            throw new JsonException("The serialized response is empty");

        ReadOnlyMemory<byte> body = default;
        ReadOnlySpan<byte> metadata;
        var isLegacyFormat = payload.Span[0] is not FormatVersion;
        if (isLegacyFormat)
        {
            metadata = payload.Span;
        }
        else
        {
            if (payload.Length < PrefixLength)
                throw new JsonException("The serialized response is truncated");

            var metadataLength = BinaryPrimitives.ReadInt32LittleEndian(payload.Span[1..]);
            var bodyLength = BinaryPrimitives.ReadInt32LittleEndian(payload.Span[(1 + sizeof(int))..]);

            // Without the length of the body, a truncated payload would be a response with a shorter body
            if (metadataLength < 0 || bodyLength < 0 || (long)PrefixLength + metadataLength + bodyLength != payload.Length)
                throw new JsonException("The serialized response does not have the expected length");

            metadata = payload.Span.Slice(PrefixLength, metadataLength);
            body = payload[(PrefixLength + metadataLength)..];
        }

        var message = JsonSerializer.Deserialize(metadata, SerializationContext.Default.SerializedResponseMessage)
            ?? throw new JsonException("The serialized response is null");

        // The checks of the HttpResponseMessage constructor and of the ReasonPhrase setter
        if ((int)message.HttpStatusCode is < 0 or > 999)
            throw new JsonException("The serialized status code is out of range");

        if (message.ReasonPhrase is not null && message.ReasonPhrase.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
            throw new JsonException("The serialized reason phrase contains a new-line or NUL character");

        if (message.HttpVersion is not null && !Version.TryParse(message.HttpVersion, out _))
            throw new JsonException("The serialized HTTP version is invalid");

        if (HasHeaderWithoutValues(message.Headers) || HasHeaderWithoutValues(message.ContentHeaders) || HasHeaderWithoutValues(message.TrailingHeaders))
            throw new JsonException("A serialized header has no values");

        message.Body = isLegacyFormat ? message.Content : body;
        message.Content = null;
        return message;

        static bool HasHeaderWithoutValues(IEnumerable<KeyValuePair<string, string[]>>? headers) => headers is not null && headers.Any(header => header.Value is null);
    }

    /// <summary>Builds a response from the message.</summary>
    /// <remarks>The response wraps the body without copying it. It is only exposed as read-only, so several responses can share it.</remarks>
    public static HttpResponseMessage CreateResponse(SerializedResponseMessage message)
    {
        var response = new HttpResponseMessage(message.HttpStatusCode)
        {
            ReasonPhrase = message.ReasonPhrase,
            Content = new ReadOnlyMemoryContent(message.Body),
        };

        if (message.HttpVersion is not null)
        {
            response.Version = Version.Parse(message.HttpVersion);
        }

        AddHeaders(response.Headers, message.Headers);
        AddHeaders(response.Content.Headers, message.ContentHeaders);
        AddHeaders(response.TrailingHeaders, message.TrailingHeaders);
        return response;

        static void AddHeaders(HttpHeaders headers, IEnumerable<KeyValuePair<string, string[]>>? values)
        {
            if (values is null)
                return;

            foreach (var header in values)
            {
                headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }
    }

    private static List<KeyValuePair<string, string[]>> CopyHeaders(HttpHeaders headers, IReadOnlyCollection<string>? excludedHeaders)
    {
        var result = new List<KeyValuePair<string, string[]>>();
        foreach (var header in headers)
        {
            // RFC 9110 Section 5.1: field names are case-insensitive
            if (excludedHeaders is not null && excludedHeaders.Contains(header.Key, StringComparer.OrdinalIgnoreCase))
                continue;

            result.Add(new KeyValuePair<string, string[]>(header.Key, header.Value.ToArray()));
        }

        return result;
    }
}
