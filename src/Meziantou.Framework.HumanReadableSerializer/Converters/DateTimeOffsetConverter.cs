namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class DateTimeOffsetConverter : HumanReadableConverter<DateTimeOffset>
{
    protected override void WriteValue(HumanReadableTextWriter writer, DateTimeOffset value, HumanReadableSerializerOptions options)
    {
        var format = value.Ticks % TimeSpan.TicksPerSecond != 0 ? "yyyy-MM-dd'T'HH:mm:ss.fffffffzzz" : "yyyy-MM-dd'T'HH:mm:sszzz";

        writer.WriteFormattableValue(value, format);
    }
}

