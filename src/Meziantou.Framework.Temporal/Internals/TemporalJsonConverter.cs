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
        // The string of a custom time zone names it, but its rules are not in the string: the JSON could not be read back
        if (value is ZonedDateTime { TimeZone.IsCustom: true } zonedDateTime)
            throw new JsonException("The time zone '" + zonedDateTime.TimeZone.Id + "' is not in the IANA time zone database: a ZonedDateTime in this time zone cannot be read back from JSON. Convert it to a time zone of the database (WithTimeZone), or serialize its Instant.");

        writer.WriteStringValue(value.ToString(format: null, formatProvider: null));
    }
}
