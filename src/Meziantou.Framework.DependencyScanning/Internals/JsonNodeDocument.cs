using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;

namespace Meziantou.Framework.DependencyScanning.Internals;

internal sealed class JsonNodeDocument
{
    private static readonly JsonDocumentOptions JsonDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,

        // Otherwise a duplicate key is only reported when the object is first read, as an ArgumentException
        AllowDuplicateProperties = false,
    };

    private static readonly JsonDocumentOptions DuplicatePropertiesJsonDocumentOptions = JsonDocumentOptions with { AllowDuplicateProperties = true };

    // A larger file grows the buffer, rather than allocating it at once
    private const int MaxInitialCapacity = 16 * 1024 * 1024;

    private JsonNodeDocument(JsonNode root)
    {
        Root = root;
    }

    public JsonNode Root { get; }

    /// <summary>Parses a JSON document, reporting any malformed content as a <see cref="JsonException"/>.</summary>
    /// <remarks>
    /// System.Text.Json only reports invalid strings when they are read. Everything is validated here instead, so that a
    /// scanner only has to handle <see cref="JsonException"/>. A name that an object holds twice is accepted, as the tools
    /// that use the files do, until a scanner reads its value: which one applies is ambiguous, so the methods of this class
    /// then throw a <see cref="JsonException"/>.
    /// </remarks>
    /// <exception cref="JsonException">The document is not valid JSON.</exception>
    public static async ValueTask<JsonNodeDocument> ParseAsync(Stream stream, CancellationToken cancellationToken)
    {
        var encoding = await StreamUtilities.GetEncodingAsync(stream, cancellationToken).ConfigureAwait(false);
        stream.Seek(0, SeekOrigin.Begin);

        // System.Text.Json only reads UTF-8, so anything else has to be transcoded first
        if (encoding.CodePage != Encoding.UTF8.CodePage)
        {
            using var reader = StreamUtilities.CreateReader(stream, encoding);
            var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            return new JsonNodeDocument(ParseNode(text));
        }

        using var memoryStream = new MemoryStream(capacity: ScannedFileStream.ReadsSynchronously(stream) ? (int)Math.Min(stream.Length, MaxInitialCapacity) : 0);
        await stream.CopyToAsync(memoryStream, cancellationToken).ConfigureAwait(false);
        var utf8Json = memoryStream.GetBuffer().AsSpan(0, (int)memoryStream.Length);
        if (utf8Json is [0xEF, 0xBB, 0xBF, ..])
        {
            utf8Json = utf8Json[3..];
        }

        return new JsonNodeDocument(ParseUtf8(utf8Json));
    }

    /// <exception cref="JsonException">The document is not valid JSON.</exception>
    public static JsonNode ParseNode(string text)
    {
        // Encoding replaces lone surrogates, so the UTF-8 bytes are always valid
        return ParseUtf8(Encoding.UTF8.GetBytes(text));
    }

    private static JsonNode ParseUtf8(ReadOnlySpan<byte> utf8Json)
    {
        if (!Utf8.IsValid(utf8Json))
            throw new JsonException("The JSON document is not valid UTF-8.");

        ValidateEscapedStrings(utf8Json);
        JsonNode? result;
        try
        {
            result = JsonNode.Parse(utf8Json, nodeOptions: null, documentOptions: JsonDocumentOptions);
        }
        catch (JsonException)
        {
            // Duplicate names are rare, so the document is only parsed again when it is not valid without them
            using var document = JsonDocument.Parse(utf8Json.ToArray(), DuplicatePropertiesJsonDocumentOptions);
            result = CreateNode(document.RootElement);
        }

        return result ?? throw new JsonException("Expected a JSON value.");
    }

    /// <summary>Creates a node in which the value of a name that an object holds twice is a <see cref="DuplicateProperty"/>.</summary>
    private static JsonNode? CreateNode(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var jsonObject = new JsonObject();
                foreach (var property in element.EnumerateObject())
                {
                    jsonObject[property.Name] = jsonObject.ContainsKey(property.Name) ? JsonValue.Create(new DuplicateProperty(property.Name)) : CreateNode(property.Value);
                }

                return jsonObject;

            case JsonValueKind.Array:
                var jsonArray = new JsonArray();
                foreach (var item in element.EnumerateArray())
                {
                    jsonArray.Add(CreateNode(item));
                }

                return jsonArray;

            default:
                return JsonValue.Create(element.Clone());
        }
    }

    private static void EnsureNotDuplicate(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<DuplicateProperty>(out var property))
            throw new JsonException($"The property '{property.Name}' is defined several times in the same object.");
    }

    /// <summary>Ensures every escaped string decodes, which an escaped lone surrogate such as <c>"\uD800"</c> does not.</summary>
    private static void ValidateEscapedStrings(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.IndexOf("\\u"u8) < 0)
            return;

        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions
        {
            AllowTrailingCommas = JsonDocumentOptions.AllowTrailingCommas,
            CommentHandling = JsonDocumentOptions.CommentHandling,
            MaxDepth = JsonDocumentOptions.MaxDepth,
        });

        try
        {
            while (reader.Read())
            {
                if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName && reader.ValueIsEscaped)
                {
                    _ = reader.GetString();
                }
            }
        }
        catch (InvalidOperationException ex)
        {
            throw new JsonException("The JSON document contains a string that cannot be decoded.", ex);
        }
    }

    public static string GetPath(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var components = new List<string>();
        var current = node;
        while (current.Parent is { } parent)
        {
            switch (parent)
            {
                case JsonObject jsonObject:
                    components.Add("[" + JsonSerializer.Serialize(GetPropertyName(jsonObject, current)) + "]");
                    break;
                case JsonArray jsonArray:
                    components.Add("[" + GetElementIndex(jsonArray, current).ToString(CultureInfo.InvariantCulture) + "]");
                    break;
                default:
                    throw new InvalidOperationException("Unexpected JSON node parent.");
            }

            current = parent;
        }

        components.Reverse();

        return "$" + string.Concat(components);
    }

    public JsonObject? GetRootObject()
    {
        return Root as JsonObject;
    }

    /// <exception cref="JsonException">The object holds a name twice.</exception>
    public static IEnumerable<(string Name, JsonNode? Value)> GetProperties(JsonObject jsonObject)
    {
        foreach (var property in jsonObject)
        {
            EnsureNotDuplicate(property.Value);
            yield return (property.Key, property.Value);
        }
    }

    public static IEnumerable<JsonNode?> GetArray(JsonArray jsonArray)
    {
        foreach (var item in jsonArray)
        {
            yield return item;
        }
    }

    public static bool TryGetProperty(JsonObject jsonObject, string propertyName, out JsonNode? value)
    {
        var result = jsonObject.TryGetPropertyValue(propertyName, out value);
        EnsureNotDuplicate(value);
        return result;
    }

    public static bool TryGetObject(JsonObject jsonObject, string propertyName, [NotNullWhen(true)] out JsonObject? value)
    {
        if (TryGetProperty(jsonObject, propertyName, out var node) && node is JsonObject jsonObjectValue)
        {
            value = jsonObjectValue;
            return true;
        }

        value = null;
        return false;
    }

    public static bool TryGetArray(JsonObject jsonObject, string propertyName, [NotNullWhen(true)] out JsonArray? value)
    {
        if (TryGetProperty(jsonObject, propertyName, out var node) && node is JsonArray jsonArrayValue)
        {
            value = jsonArrayValue;
            return true;
        }

        value = null;
        return false;
    }

    public static bool TryGetString(JsonNode? node, [NotNullWhen(true)] out string? value)
    {
        EnsureNotDuplicate(node);
        if (node is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var stringValue))
        {
            value = stringValue;
            return true;
        }

        value = null;
        return false;
    }

    private static string GetPropertyName(JsonObject jsonObject, JsonNode node)
    {
        foreach (var property in jsonObject)
        {
            if (ReferenceEquals(property.Value, node))
                return property.Key;
        }

        throw new InvalidOperationException("The JSON node was not found in its parent object.");
    }

    private static int GetElementIndex(JsonArray jsonArray, JsonNode node)
    {
        for (var index = 0; index < jsonArray.Count; index++)
        {
            if (ReferenceEquals(jsonArray[index], node))
                return index;
        }

        throw new InvalidOperationException("The JSON node was not found in its parent array.");
    }

    private sealed record DuplicateProperty(string Name);
}
