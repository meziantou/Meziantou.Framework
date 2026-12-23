using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.ChromiumTracing;

[SuppressMessage("Usage", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated dynamically")]
internal sealed class DateTimeOffsetToTimestampJsonConverter : JsonConverter<DateTimeOffset>
{
    // The Unix epoch keeps the timestamps below 2^53, the largest integer that the viewers written in JavaScript read
    // exactly, and below 2^63 once converted to nanoseconds, as Perfetto does.
    private const long UnixEpochMicroseconds = 62_135_596_800_000_000;

    // The times of the first centuries are not dates but elapsed times, added to the default value. They are already
    // small enough to be read exactly, and the default value is the timestamp of the events that set none.
    private const long MaxElapsedMicroseconds = 1L << 53;

    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return FromTimestamp(reader.GetInt64());
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        writer.WriteNumberValue(ToTimestamp(value));
    }

    internal static DateTimeOffset FromTimestamp(long value)
    {
        return new DateTimeOffset((value + UnixEpochMicroseconds) * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    }

    internal static long ToTimestamp(DateTimeOffset value)
    {
        var microseconds = value.UtcTicks / TimeSpan.TicksPerMicrosecond;
        return microseconds <= MaxElapsedMicroseconds ? microseconds : microseconds - UnixEpochMicroseconds;
    }
}
