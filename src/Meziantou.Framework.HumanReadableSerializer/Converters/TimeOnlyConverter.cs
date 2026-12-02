namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class TimeOnlyConverter : HumanReadableConverter<TimeOnly>
{
    protected override void WriteValue(HumanReadableTextWriter writer, TimeOnly value, HumanReadableSerializerOptions options)
    {
        writer.WriteFormattableValue(value, "O");
    }
}
