using System.Globalization;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class DateTimeConverter : HumanReadableConverter<DateTime>
{
    // "yyyy-MM-ddTHH:mm:ss" is followed by ".fffffff"
    internal const int FractionStart = 19;
    internal const int FractionLength = 8;

    protected override void WriteValue(HumanReadableTextWriter writer, DateTime value, HumanReadableSerializerOptions options)
    {
        // The round-trip format writes "yyyy-MM-ddTHH:mm:ss.fffffff" followed by "Z" (Utc), the offset "zzz" (Local), or nothing (Unspecified).
        // Without a fraction of second, ".0000000" is removed.
        Span<char> buffer = stackalloc char[64];
        _ = value.TryFormat(buffer, out var charsWritten, "O", CultureInfo.InvariantCulture);
        if (value.Ticks % TimeSpan.TicksPerSecond == 0)
        {
            buffer[(FractionStart + FractionLength)..charsWritten].CopyTo(buffer[FractionStart..]);
            charsWritten -= FractionLength;
        }

        writer.WriteValue(buffer[..charsWritten]);
    }
}
