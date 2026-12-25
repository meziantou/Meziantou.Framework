using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meziantou.Framework.WebPlatform.DevTools.Protocol;

/// <summary>Reads the parameters of the commands (a missing parameter object is an empty object).</summary>
internal static class JsonExtensions
{
    public static bool TryGet(this JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetPropertyValue(name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            return true;

        value = default;
        return false;
    }

    public static string? GetString(this JsonElement element, string name) => element.TryGet(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetStringValue() : null;

    /// <summary>
    /// Gets the value of a string as <c>JSON.parse</c> does: an escaped lone surrogate (<c>"\ud800"</c>) is kept, where
    /// <see cref="JsonElement.GetString"/> throws an <see cref="InvalidOperationException"/>. The strings of the pages can have
    /// lone surrogates, and so the strings that the clients send. Returns null for a null, and throws for the other kinds, as
    /// <see cref="JsonElement.GetString"/>.
    /// </summary>
    public static string? GetStringValue(this JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
            return element.GetString();

        var quoted = JsonMarshal.GetRawUtf8Value(element);
        return Unescape(quoted[1..^1]);
    }

    /// <summary>Gets the name of a property as <c>JSON.parse</c> does: an escaped lone surrogate is kept (see <see cref="GetStringValue"/>).</summary>
    public static string GetNameValue(this JsonProperty property) => Unescape(JsonMarshal.GetRawUtf8PropertyName(property));

    /// <summary>
    /// Gets a property as <see cref="JsonElement.TryGetProperty(string, out JsonElement)"/> does (the last property of the
    /// name), but an object with a name that has an escaped lone surrogate does not throw: the names are read as
    /// <see cref="GetNameValue"/> does.
    /// </summary>
    public static bool TryGetPropertyValue(this JsonElement element, string name, out JsonElement value)
    {
        try
        {
            return element.TryGetProperty(name, out value);
        }
        catch (InvalidOperationException) when (element.ValueKind == JsonValueKind.Object)
        {
            // JsonElement cannot unescape a name of the object
            var found = false;
            value = default;
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.GetNameValue(), name, StringComparison.Ordinal))
                {
                    value = property.Value;
                    found = true;
                }
            }

            return found;
        }
    }

    /// <summary>Unescapes the content of a JSON string that the reader validated (its escape sequences are valid).</summary>
    private static string Unescape(ReadOnlySpan<byte> utf8)
    {
        var index = utf8.IndexOf((byte)'\\');
        if (index < 0)
            return Encoding.UTF8.GetString(utf8);

        // A UTF-8 text has at most as many UTF-16 characters as bytes, and an escape sequence is longer than its character
        char[]? rented = null;
        Span<char> buffer = utf8.Length <= 256 ? stackalloc char[256] : (rented = ArrayPool<char>.Shared.Rent(utf8.Length));
        try
        {
            var length = 0;
            while (index >= 0)
            {
                length += Encoding.UTF8.GetChars(utf8[..index], buffer[length..]);
                var escape = utf8[index + 1];
                if (escape == (byte)'u')
                {
                    buffer[length++] = (char)ushort.Parse(utf8.Slice(index + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                    utf8 = utf8[(index + 6)..];
                }
                else
                {
                    buffer[length++] = escape switch
                    {
                        (byte)'b' => '\b',
                        (byte)'f' => '\f',
                        (byte)'n' => '\n',
                        (byte)'r' => '\r',
                        (byte)'t' => '\t',
                        _ => (char)escape, // '"', '\\' or '/'
                    };
                    utf8 = utf8[(index + 2)..];
                }

                index = utf8.IndexOf((byte)'\\');
            }

            length += Encoding.UTF8.GetChars(utf8, buffer[length..]);
            return new string(buffer[..length]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    /// <summary>
    /// Parses a JSON text, such as the one of <c>JSON.stringify</c>, into a node that can be written: its lone surrogates,
    /// escaped (<c>"\udfff"</c>, as <c>JSON.stringify</c> writes them) or not, are replaced with U+FFFD, as
    /// <see cref="Utf8JsonWriter"/> does for the strings. A node parsed from an escaped lone surrogate throws an
    /// <see cref="InvalidOperationException"/> when it is written.
    /// </summary>
    /// <exception cref="JsonException">The text is not valid JSON, or its values are nested more than <see cref="MaxValueDepth"/> levels.</exception>
    public static JsonNode? ParseNode(string json) => JsonNode.Parse(ReplaceLoneSurrogates(json), documentOptions: new JsonDocumentOptions { MaxDepth = MaxValueDepth });

    /// <summary>
    /// The maximum depth of a value of a response: <see cref="Utf8JsonWriter"/> writes at most 1000 levels, and the message has
    /// a few levels around the value.
    /// </summary>
    internal const int MaxValueDepth = 990;

    /// <summary>Replaces the lone surrogates of a JSON text, escaped or not, with U+FFFD (the text is returned when it has none).</summary>
    internal static string ReplaceLoneSurrogates(string json)
    {
        StringBuilder? result = null;
        var copied = 0; // The end of the part of the text that is copied to the result
        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (c == '\\')
            {
                if (TryReadEscapedCharacter(json, i, out var value) && char.IsSurrogate(value))
                {
                    if (char.IsHighSurrogate(value) && TryReadEscapedCharacter(json, i + 6, out var low) && char.IsLowSurrogate(low))
                    {
                        i += 11;
                        continue;
                    }

                    result ??= new StringBuilder(json.Length);
                    result.Append(json, copied, i - copied).Append("\\uFFFD");
                    i += 5;
                    copied = i + 1;
                }
                else if (i + 1 < json.Length && json[i + 1] == '\\')
                {
                    i++; // An escaped backslash: "\\ud800" is not an escaped surrogate
                }
            }
            else if (char.IsSurrogate(c))
            {
                if (char.IsHighSurrogate(c) && i + 1 < json.Length && char.IsLowSurrogate(json[i + 1]))
                {
                    i++;
                    continue;
                }

                result ??= new StringBuilder(json.Length);
                result.Append(json, copied, i - copied).Append('\uFFFD');
                copied = i + 1;
            }
        }

        return result is null ? json : result.Append(json, copied, json.Length - copied).ToString();

        static bool TryReadEscapedCharacter(string json, int index, out char value)
        {
            if (index + 6 <= json.Length && json[index] == '\\' && json[index + 1] == 'u' && ushort.TryParse(json.AsSpan(index + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                value = (char)code;
                return true;
            }

            value = default;
            return false;
        }
    }

    public static string GetRequiredString(this JsonElement element, string name) => element.GetString(name) ?? throw ProtocolException.InvalidParameters(name + ": string value expected");

    public static double? GetDouble(this JsonElement element, string name) => element.TryGet(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    public static double GetRequiredDouble(this JsonElement element, string name) => element.GetDouble(name) ?? throw ProtocolException.InvalidParameters(name + ": double value expected");

    public static int? GetInt32(this JsonElement element, string name)
    {
        if (!element.TryGet(name, out var value) || value.ValueKind != JsonValueKind.Number)
            return null;

        var number = value.GetDouble();
        return double.IsFinite(number) && number is >= int.MinValue and <= int.MaxValue ? (int)number : null;
    }

    public static int GetRequiredInt32(this JsonElement element, string name) => element.GetInt32(name) ?? throw ProtocolException.InvalidParameters(name + ": integer value expected");

    public static bool? GetBoolean(this JsonElement element, string name) => element.TryGet(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    public static bool GetBoolean(this JsonElement element, string name, bool defaultValue) => element.GetBoolean(name) ?? defaultValue;

    public static IEnumerable<JsonElement> GetArray(this JsonElement element, string name)
    {
        if (!element.TryGet(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];

        return value.EnumerateArray();
    }

    /// <summary>Reads the headers of the protocol: an object whose properties are the headers (<c>{ "Accept": "*/*" }</c>).</summary>
    public static List<KeyValuePair<string, string>> GetHeaderObject(this JsonElement element, string name)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (!element.TryGet(name, out var headers) || headers.ValueKind != JsonValueKind.Object)
            return result;

        foreach (var property in headers.EnumerateObject())
        {
            var value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetStringValue()! : property.Value.GetRawText();

            // A header whose value has several lines is several headers
            var headerName = property.GetNameValue();
            foreach (var line in value.Split('\n'))
            {
                result.Add(new(headerName, line));
            }
        }

        return result;
    }

    /// <summary>Reads the headers of the protocol given as entries (<c>[{ "name": ..., "value": ... }]</c>).</summary>
    public static List<KeyValuePair<string, string>>? GetHeaderEntries(this JsonElement element, string name)
    {
        if (!element.TryGet(name, out var headers) || headers.ValueKind != JsonValueKind.Array)
            return null;

        var result = new List<KeyValuePair<string, string>>();
        foreach (var header in headers.EnumerateArray())
        {
            result.Add(new(header.GetString("name") ?? "", header.GetString("value") ?? ""));
        }

        return result;
    }

    /// <summary>Converts headers to the object of the protocol: the values of the headers of the same name are joined with a new line.</summary>
    public static JsonObject ToHeaderObject(IEnumerable<KeyValuePair<string, string>> headers)
    {
        var result = new JsonObject();
        foreach (var (name, value) in headers)
        {
            var existing = result.FirstOrDefault(property => property.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing.Key is not null)
            {
                result[existing.Key] = existing.Value!.GetValue<string>() + "\n" + value;
            }
            else
            {
                result[name] = value;
            }
        }

        return result;
    }

    public static string ToInvariantString(this double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
