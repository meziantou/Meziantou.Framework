using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Unicode;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Meziantou.Framework.OpenTelemetryCollector;

internal static class OpenTelemetryHttpPayload
{
    public const string ProtobufContentType = "application/x-protobuf";
    public const string OctetStreamContentType = "application/octet-stream";
    public const string JsonContentType = "application/json";

    private const int MaxInitialBufferSize = 1024 * 1024;

    // The default maximum depth of JsonNode.Parse
    private const int MaxJsonDepth = 64;

    // The objects of OTLP have fewer properties. Checking for duplicates compares each name with the previous ones, so
    // larger objects are left to JsonNode, which uses a dictionary.
    private const int MaxPropertiesPerObject = 64;

    internal static readonly JsonParser OtlpJsonParser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));

    public static bool TryGetPayloadFormat(string? contentType, out OpenTelemetryPayloadFormat format)
    {
        format = OpenTelemetryPayloadFormat.Protobuf;
        if (string.IsNullOrEmpty(contentType))
        {
            return true;
        }

        if (!MediaTypeHeaderValue.TryParse(contentType, out var mediaTypeHeaderValue))
        {
            return false;
        }

        var mediaType = mediaTypeHeaderValue.MediaType.Value;
        if (string.Equals(mediaType, ProtobufContentType, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mediaType, OctetStreamContentType, StringComparison.OrdinalIgnoreCase))
        {
            format = OpenTelemetryPayloadFormat.Protobuf;
            return true;
        }

        if (string.Equals(mediaType, JsonContentType, StringComparison.OrdinalIgnoreCase))
        {
            format = OpenTelemetryPayloadFormat.Json;
            return true;
        }

        return false;
    }

    /// <summary>Reads the request body into a pooled buffer the caller must dispose.</summary>
    /// <remarks>
    /// Decompression and request size limits are handled by ASP.NET Core, through the request decompression
    /// middleware and the server limits. Reading a body that could not be decompressed throws <see cref="InvalidDataException"/>.
    /// <para>
    /// The payload is parsed in place: copying it out of the buffer would double the peak memory of every export request.
    /// </para>
    /// </remarks>
    public static Task<OpenTelemetryPooledPayload> ReadPayloadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Content-Length is only a hint: it describes the compressed body when the request decompression middleware is
        // used, and it is absent for chunked requests. It is capped because it is attacker controlled.
        var capacity = request.ContentLength is > 0 and <= MaxInitialBufferSize ? (int)request.ContentLength.GetValueOrDefault() : 0;
        return OpenTelemetryPooledPayload.ReadAsync(request.Body, capacity, Array.MaxLength, cancellationToken);
    }

    public static TRequest Parse<TRequest>(MessageParser<TRequest> parser, OpenTelemetryPayloadFormat format, MemoryStream payload)
        where TRequest : class, IMessage<TRequest>, new()
    {
        ArgumentNullException.ThrowIfNull(payload);

        // MemoryStream instances created with a capacity expose their buffer, so the payload is parsed without copying it.
        return Parse(parser, format, payload.GetBuffer().AsSpan(0, (int)payload.Length));
    }

    /// <summary>Parses a payload.</summary>
    /// <remarks>
    /// The request does not reference <paramref name="payload"/>, so its buffer can be reused as soon as the method
    /// returns: the Protobuf parser copies the strings and the bytes it reads from a span, and the JSON parser reads a
    /// <see cref="string"/>.
    /// </remarks>
    public static TRequest Parse<TRequest>(MessageParser<TRequest> parser, OpenTelemetryPayloadFormat format, ReadOnlySpan<byte> payload)
        where TRequest : class, IMessage<TRequest>, new()
    {
        ArgumentNullException.ThrowIfNull(parser);

        if (format is OpenTelemetryPayloadFormat.Json)
        {
            return OtlpJsonParser.Parse<TRequest>(NormalizeJson(payload));
        }

        return parser.ParseFrom(payload);
    }

    /// <summary>Returns the OTLP/JSON payload with its identifiers converted to base64, as the Protobuf JSON mapping expects them.</summary>
    internal static string NormalizeJson(ReadOnlySpan<byte> data)
    {
        return TryNormalizeJsonInPlace(data, out var json) ? json : NormalizeJsonWithDocument(data);
    }

    /// <summary>Converts the identifiers by loading the payload in a <see cref="JsonNode"/> and serializing it again.</summary>
    /// <remarks>
    /// This handles every payload, but loading the document takes about as long as parsing the request itself, and
    /// allocates many times the size of the payload. <see cref="TryNormalizeJsonInPlace"/> handles the usual payloads, and this method the others, so that the result, or
    /// the exception, is always the one this method gives.
    /// </remarks>
    internal static string NormalizeJsonWithDocument(ReadOnlySpan<byte> data)
    {
        var node = JsonNode.Parse(data) ?? throw new JsonException("The OTLP/JSON payload is null.");
        NormalizeIdentifiers(node);
        return node.ToJsonString();
    }

    /// <summary>Converts the identifiers in one pass over the payload, copying the rest of the text as it is.</summary>
    /// <remarks>
    /// <para>
    /// Serializing a <see cref="JsonNode"/> writes the same values as the payload, with other whitespace and escape
    /// sequences, which the Protobuf JSON parser reads the same way. This holds when the payload has a single meaning:
    /// a valid JSON object, without duplicate property names, whose strings are valid Unicode. For any other payload, the
    /// method returns <see langword="false"/> and <see cref="NormalizeJsonWithDocument"/> gives the result or the exception.
    /// The property names that use escape sequences, which no exporter writes, are left to it too.
    /// </para>
    /// <para>
    /// The identifiers are shorter in base64 than in hex, so the result is never longer than the payload.
    /// </para>
    /// </remarks>
    internal static bool TryNormalizeJsonInPlace(ReadOnlySpan<byte> data, [NotNullWhen(true)] out string? json)
    {
        json = null;
        byte[]? output = null;
        int[]? propertyNames = null;
        try
        {
            var reader = new Utf8JsonReader(data, new JsonReaderOptions { MaxDepth = MaxJsonDepth });

            // JsonNode.Parse returns null for a null payload, and any value other than an object cannot be a request.
            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
                return false;

            // The property names of the objects being read, as (start, length) pairs, to detect duplicates. Each object
            // starts at the index stored for its depth.
            Span<int> objectStarts = stackalloc int[MaxJsonDepth + 1];
            var propertyNameCount = 0;

            var outputLength = 0;
            var copiedLength = 0;
            var identifierByteCount = 0;

            // Allocated once: a stackalloc in the loop would keep a buffer for each identifier until the method returns
            Span<byte> identifierBytes = stackalloc byte[16];
            do
            {
                var valueIdentifierByteCount = identifierByteCount;
                identifierByteCount = 0;
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        objectStarts[reader.CurrentDepth] = propertyNameCount;
                        break;

                    case JsonTokenType.EndObject:
                        propertyNameCount = objectStarts[reader.CurrentDepth];
                        break;

                    case JsonTokenType.PropertyName:
                    {
                        if (reader.ValueIsEscaped)
                            return false;

                        var name = reader.ValueSpan;
                        if (!Utf8.IsValid(name))
                            return false;

                        var nameStart = checked((int)reader.TokenStartIndex + 1);
                        var objectStart = objectStarts[reader.CurrentDepth - 1];
                        if (propertyNameCount - objectStart >= MaxPropertiesPerObject)
                            return false;

                        for (var i = objectStart; i < propertyNameCount; i++)
                        {
                            if (data.Slice(propertyNames![i * 2], propertyNames[(i * 2) + 1]).SequenceEqual(name))
                                return false;
                        }

                        if (propertyNames is null || propertyNames.Length < (propertyNameCount + 1) * 2)
                        {
                            var newPropertyNames = ArrayPool<int>.Shared.Rent(Math.Max(64, (propertyNameCount + 1) * 4));
                            if (propertyNames is not null)
                            {
                                propertyNames.AsSpan(0, propertyNameCount * 2).CopyTo(newPropertyNames);
                                ArrayPool<int>.Shared.Return(propertyNames);
                            }

                            propertyNames = newPropertyNames;
                        }

                        propertyNames[propertyNameCount * 2] = nameStart;
                        propertyNames[(propertyNameCount * 2) + 1] = name.Length;
                        propertyNameCount++;

                        identifierByteCount = GetIdentifierByteCount(name);
                        break;
                    }

                    case JsonTokenType.String:
                    {
                        var value = reader.ValueSpan;
                        if (reader.ValueIsEscaped)
                        {
                            // The identifiers are never escaped by the exporters: leave the conversion to the document.
                            if (valueIdentifierByteCount > 0 || !IsValidEscapedString(ref reader))
                                return false;
                        }
                        else if (!Utf8.IsValid(value))
                        {
                            return false;
                        }
                        else if (valueIdentifierByteCount > 0 && value.Length == valueIdentifierByteCount * 2)
                        {
                            if (Convert.FromHexString(value, identifierBytes, out _, out var written) is OperationStatus.Done && written == valueIdentifierByteCount)
                            {
                                output ??= ArrayPool<byte>.Shared.Rent(data.Length);

                                var valueStart = checked((int)reader.TokenStartIndex + 1);
                                data[copiedLength..valueStart].CopyTo(output.AsSpan(outputLength));
                                outputLength += valueStart - copiedLength;

                                Base64.EncodeToUtf8(identifierBytes[..valueIdentifierByteCount], output.AsSpan(outputLength), out _, out var base64Length);
                                outputLength += base64Length;
                                copiedLength = valueStart + value.Length;
                            }
                        }

                        break;
                    }
                }
            }
            while (reader.Read());

            if (output is null)
            {
                json = Encoding.UTF8.GetString(data);
            }
            else
            {
                data[copiedLength..].CopyTo(output.AsSpan(outputLength));
                outputLength += data.Length - copiedLength;
                json = Encoding.UTF8.GetString(output, 0, outputLength);
            }

            return true;
        }
        catch (JsonException)
        {
            // Invalid JSON, nesting deeper than the limit, or data after the object: JsonNode.Parse reports it
            return false;
        }
        finally
        {
            if (output is not null)
            {
                ArrayPool<byte>.Shared.Return(output);
            }

            if (propertyNames is not null)
            {
                ArrayPool<int>.Shared.Return(propertyNames);
            }
        }
    }

    private static bool IsValidEscapedString(ref Utf8JsonReader reader)
    {
        // Unescaping never makes the text longer
        var length = reader.ValueSpan.Length;
        byte[]? rented = null;
        var buffer = length <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(length));
        try
        {
            var written = reader.CopyString(buffer);
            return Utf8.IsValid(buffer[..written]);
        }
        catch (InvalidOperationException)
        {
            // An escape sequence encodes an unpaired surrogate
            return false;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static int GetIdentifierByteCount(ReadOnlySpan<byte> propertyName)
    {
        if (propertyName.SequenceEqual("traceId"u8) || propertyName.SequenceEqual("trace_id"u8))
            return 16;

        if (propertyName.SequenceEqual("spanId"u8) || propertyName.SequenceEqual("span_id"u8) || propertyName.SequenceEqual("parentSpanId"u8) || propertyName.SequenceEqual("parent_span_id"u8))
            return 8;

        return 0;
    }

    /// <summary>Converts the hex-encoded identifiers of an OTLP/JSON payload to the base64 encoding used by the Protobuf JSON mapping.</summary>
    /// <remarks>
    /// OTLP/JSON deviates from the Protobuf JSON mapping: <c>trace_id</c> and <c>span_id</c> are hex-encoded instead of
    /// base64-encoded. Both encodings have distinct lengths for a given identifier size, so they cannot be confused.
    /// </remarks>
    private static void NormalizeIdentifiers(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject jsonObject:
            {
                List<KeyValuePair<string, string>>? updates = null;
                foreach (var property in jsonObject)
                {
                    if (TryGetIdentifierByteCount(property.Key, out var byteCount)
                        && property.Value is JsonValue jsonValue
                        && jsonValue.TryGetValue<string>(out var text)
                        && TryConvertHexToBase64(text, byteCount, out var base64))
                    {
                        updates ??= [];
                        updates.Add(new KeyValuePair<string, string>(property.Key, base64));
                    }
                    else
                    {
                        NormalizeIdentifiers(property.Value);
                    }
                }

                if (updates is not null)
                {
                    foreach (var (propertyName, value) in updates)
                    {
                        jsonObject[propertyName] = value;
                    }
                }

                break;
            }

            case JsonArray jsonArray:
            {
                foreach (var item in jsonArray)
                {
                    NormalizeIdentifiers(item);
                }

                break;
            }
        }
    }

    private static bool TryGetIdentifierByteCount(string propertyName, out int byteCount)
    {
        switch (propertyName)
        {
            case "traceId" or "trace_id":
                byteCount = 16;
                return true;

            case "spanId" or "span_id" or "parentSpanId" or "parent_span_id":
                byteCount = 8;
                return true;

            default:
                byteCount = 0;
                return false;
        }
    }

    private static bool TryConvertHexToBase64(string? value, int byteCount, [NotNullWhen(true)] out string? base64)
    {
        base64 = null;
        if (value is null || value.Length != byteCount * 2)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[16];
        if (Convert.FromHexString(value, bytes, out _, out var written) is not OperationStatus.Done || written != byteCount)
        {
            return false;
        }

        base64 = Convert.ToBase64String(bytes[..byteCount]);
        return true;
    }
}
