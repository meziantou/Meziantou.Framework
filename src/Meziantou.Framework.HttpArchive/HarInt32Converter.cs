using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.HttpArchive;

/// <summary>Reads the status codes and the counters. A <see langword="null"/> is read as <c>0</c>, and an integer can have a decimal part (<c>200.0</c>).</summary>
internal sealed class HarInt32Converter : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.Null)
            return 0;

        var value = HarInt64Converter.ReadInteger(ref reader);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options)
    {
        writer.WriteNumberValue(value);
    }
}
