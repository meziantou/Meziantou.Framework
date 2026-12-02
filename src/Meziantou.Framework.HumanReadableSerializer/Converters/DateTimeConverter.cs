namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class DateTimeConverter : HumanReadableConverter<DateTime>
{
    protected override void WriteValue(HumanReadableTextWriter writer, DateTime value, HumanReadableSerializerOptions options)
    {
        var hasFraction = value.Ticks % TimeSpan.TicksPerSecond != 0;
        var format = (value.Kind, hasFraction) switch
        {
            (DateTimeKind.Utc, false) => "yyyy-MM-dd'T'HH:mm:ss'Z'",
            (DateTimeKind.Utc, true) => "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
            (DateTimeKind.Local, false) => "yyyy-MM-dd'T'HH:mm:sszzz",
            (DateTimeKind.Local, true) => "yyyy-MM-dd'T'HH:mm:ss.fffffffzzz",
            (_, false) => "yyyy-MM-dd'T'HH:mm:ss",
            (_, true) => "yyyy-MM-dd'T'HH:mm:ss.fffffff",
        };

        writer.WriteFormattableValue(value, format);
    }
}

