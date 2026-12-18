using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.Temporal;

/// <summary>Serializes the Temporal types as their RFC 9557 / ISO 8601 string.</summary>
internal sealed class TemporalJsonConverter<T> : JsonConverter<T>
    where T : ISpanParsable<T>, IFormattable
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("Expected a string for " + typeof(T).Name);

        var value = reader.GetString() ?? "";
        try
        {
            return T.Parse(value, provider: null);
        }
        catch (FormatException ex)
        {
            throw new JsonException(ex.Message, ex);
        }
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString(format: null, formatProvider: null));
    }
}
