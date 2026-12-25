using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.HttpArchive;

/// <summary>Reads the timings. A <see langword="null"/> is read as <c>-1</c>, the value the format uses for an unknown timing.</summary>
internal sealed class HarDoubleConverter : JsonConverter<double>
{
    private const double UnknownTiming = -1;

    public override bool HandleNull => true;

    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.Null)
            return UnknownTiming;

        // A number that is too large is read as an infinity, which JSON cannot represent: the document could not be written
        if (reader.TokenType is JsonTokenType.Number && reader.TryGetDouble(out var value) && double.IsFinite(value))
            return value;

        throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
    {
        writer.WriteNumberValue(value);
    }
}
