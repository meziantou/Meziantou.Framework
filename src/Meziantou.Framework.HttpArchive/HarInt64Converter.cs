using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.HttpArchive;

/// <summary>Reads the sizes. A <see langword="null"/> is read as <c>-1</c>, the value the format uses for an unknown size, and an integer can have a decimal part (<c>1.0</c>).</summary>
internal sealed class HarInt64Converter : JsonConverter<long>
{
    private const long UnknownSize = -1;

    public override bool HandleNull => true;

    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType is JsonTokenType.Null ? UnknownSize : ReadInteger(ref reader);
    }

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
    {
        writer.WriteNumberValue(value);
    }

    /// <exception cref="JsonException">The value is not an integer, or it does not fit in an <see cref="long"/>.</exception>
    public static long ReadInteger(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is JsonTokenType.Number)
        {
            if (reader.TryGetInt64(out var value))
                return value;

            if (reader.TryGetDecimal(out var number) && decimal.IsInteger(number) && number is >= long.MinValue and <= long.MaxValue)
                return (long)number;
        }

        throw new JsonException();
    }
}
