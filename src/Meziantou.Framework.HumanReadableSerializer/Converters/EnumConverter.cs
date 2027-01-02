using System.Diagnostics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class EnumConverter : HumanReadableConverter
{
    public override bool CanConvert(Type type) => type.IsEnum;

    public override void WriteValue(HumanReadableTextWriter writer, object? value, Type valueType, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);

        var text = value.ToString() ?? "";

        // A value without a name is formatted as a number using the current culture (e.g. a U+2212 minus sign in sv-SE).
        // The first character is not enough to recognize a number: an identifier can start with a letter number (e.g. U+2160).
        if (text.Length > 0 && !char.IsAsciiLetter(text[0]) && text[0] is not '_')
        {
            var underlyingValue = (IFormattable)Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);
            if (text == underlyingValue.ToString(format: null, CultureInfo.CurrentCulture))
            {
                text = underlyingValue.ToString(format: null, CultureInfo.InvariantCulture);
            }
        }

        writer.WriteValue(text);
    }
}
