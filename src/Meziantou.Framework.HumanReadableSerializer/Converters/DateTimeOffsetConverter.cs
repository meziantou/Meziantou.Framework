using System.Globalization;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class DateTimeOffsetConverter : HumanReadableConverter<DateTimeOffset>
{
    protected override void WriteValue(HumanReadableTextWriter writer, DateTimeOffset value, HumanReadableSerializerOptions options)
    {
        // The round-trip format writes "yyyy-MM-ddTHH:mm:ss.fffffffzzz". Without a fraction of second, ".0000000" is removed.
        Span<char> buffer = stackalloc char[64];
        _ = value.TryFormat(buffer, out var charsWritten, "O", CultureInfo.InvariantCulture);
        if (value.Ticks % TimeSpan.TicksPerSecond == 0)
        {
            buffer[(DateTimeConverter.FractionStart + DateTimeConverter.FractionLength)..charsWritten].CopyTo(buffer[DateTimeConverter.FractionStart..]);
            charsWritten -= DateTimeConverter.FractionLength;
        }

        writer.WriteValue(buffer[..charsWritten]);
    }
}
