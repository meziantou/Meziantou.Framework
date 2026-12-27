using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.HttpArchive.Fuzz;

internal static class DocumentComparer
{
    private static readonly Dictionary<Type, Dictionary<string, Type>> KnownFields = [];
    private static readonly EqualityComparer<JsonElement> ValueComparer = EqualityComparer<JsonElement>.Create(AreSameValues);
    private static readonly EqualityComparer<JsonProperty> PropertyComparer = EqualityComparer<JsonProperty>.Create((source, written) => string.Equals(source.Name, written.Name, StringComparison.Ordinal) && AreSameValues(source.Value, written.Value));

    static DocumentComparer()
    {
        AddType(typeof(HarDocument));
    }

    /// <summary>Checks that the fields the model does not define are still in the document after it is read and written.</summary>
    public static void CheckUnknownFields(JsonElement source, JsonElement written) => CheckUnknownFields(source, written, typeof(HarDocument));

    /// <summary>Checks that <paramref name="value"/> has every field of <paramref name="expected"/>. It can have more fields.</summary>
    public static void CheckContains(JsonElement value, JsonElement expected)
    {
        FuzzAssert.Equal(expected.ValueKind, value.ValueKind, "A value does not have the same type after a round trip");
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                // The value of a duplicate field, which an unknown field can hold, is the last one
                foreach (var name in expected.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal))
                {
                    FuzzAssert.True(value.TryGetProperty(name, out var propertyValue), $"The field {FuzzText.Escape(name)} is lost by a round trip");
                    CheckContains(propertyValue, expected.GetProperty(name));
                }

                break;

            case JsonValueKind.Array:
                FuzzAssert.Equal(expected.GetArrayLength(), value.GetArrayLength(), "A list does not have the same length after a round trip");
                foreach (var (item, expectedItem) in value.EnumerateArray().Zip(expected.EnumerateArray()))
                {
                    CheckContains(item, expectedItem);
                }

                break;

            case JsonValueKind.String:
                // Bytes that are not valid UTF-8 are first written as an escape sequence, then as the character U+FFFD
                FuzzAssert.Equal(expected.GetString(), value.GetString(), "A text is not the same after a round trip");
                break;

            default:
                FuzzAssert.Equal(expected.GetRawText(), value.GetRawText(), "A value is not the same after a round trip");
                break;
        }
    }

    private static void CheckUnknownFields(JsonElement source, JsonElement written, Type type)
    {
        // The type of a list is the type of its items
        if (source.ValueKind is JsonValueKind.Array)
        {
            FuzzAssert.Equal(source.GetArrayLength(), written.GetArrayLength(), "A list does not have the same length");
            foreach (var (sourceItem, writtenItem) in source.EnumerateArray().Zip(written.EnumerateArray()))
            {
                CheckUnknownFields(sourceItem, writtenItem, type);
            }

            return;
        }

        if (source.ValueKind is not JsonValueKind.Object)
            return;

        // The names of the model are not case-sensitive, and the last value of a duplicate field is the one that is read
        var knownFields = KnownFields[type];
        var knownValues = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var unknownValues = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in source.EnumerateObject())
        {
            (knownFields.ContainsKey(property.Name) ? knownValues : unknownValues)[property.Name] = property.Value;
        }

        foreach (var (name, value) in unknownValues)
        {
            FuzzAssert.True(written.TryGetProperty(name, out var writtenValue), $"The field {FuzzText.Escape(name)} is lost");
            FuzzAssert.True(AreSameValues(value, writtenValue), $"The value of the field {FuzzText.Escape(name)} is different");
        }

        foreach (var (name, fieldType) in knownFields)
        {
            if (knownValues.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.Object or JsonValueKind.Array && KnownFields.ContainsKey(fieldType))
            {
                CheckUnknownFields(value, written.GetProperty(name), fieldType);
            }
        }
    }

    // The library writes the value of an unknown field as it is, so the fields are in the same order, duplicates included, and
    // the numbers have the same text. JsonElement.DeepEquals ignores these differences, and throws ArgumentOutOfRangeException
    // for a number whose exponent does not fit in an int (1e6854775808), which is valid JSON.
    private static bool AreSameValues(JsonElement source, JsonElement written)
    {
        if (source.ValueKind != written.ValueKind)
            return false;

        return source.ValueKind switch
        {
            JsonValueKind.Object => source.EnumerateObject().SequenceEqual(written.EnumerateObject(), PropertyComparer),
            JsonValueKind.Array => source.EnumerateArray().SequenceEqual(written.EnumerateArray(), ValueComparer),

            // The same text can be escaped differently
            JsonValueKind.String => string.Equals(source.GetString(), written.GetString(), StringComparison.Ordinal),
            _ => string.Equals(source.GetRawText(), written.GetRawText(), StringComparison.Ordinal),
        };
    }

    private static void AddType(Type type)
    {
        if (type.Assembly != typeof(HarDocument).Assembly || KnownFields.ContainsKey(type))
            return;

        var fields = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        KnownFields.Add(type, fields);
        foreach (var property in type.GetProperties())
        {
            if (property.GetCustomAttribute<JsonPropertyNameAttribute>() is { Name: var name })
            {
                var fieldType = property.PropertyType.IsGenericType ? property.PropertyType.GetGenericArguments()[0] : property.PropertyType;
                fields.Add(name, fieldType);
                AddType(fieldType);
            }
        }
    }
}
