namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class DateOnlyConverter : HumanReadableConverter<DateOnly>
{
    protected override void WriteValue(HumanReadableTextWriter writer, DateOnly value, HumanReadableSerializerOptions options)
    {
        writer.WriteFormattableValue(value, "O");
    }
}