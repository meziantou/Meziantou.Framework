using Meziantou.Framework.Csv.Internals;

namespace Meziantou.Framework.Csv.Serialization.Converters;

internal sealed class CharCsvConverter : BuiltInCsvConverter<char>
{
    public override char Read(ReadOnlySpan<char> value, CsvConverterContext context)
    {
        if (value.Length != 1)
            throw new FormatException($"'{CsvErrorText.Truncate(value)}' is not a single character.");

        return value[0];
    }

    public override bool TryRead(ReadOnlySpan<char> value, CsvConverterContext context, out char result)
    {
        result = value.Length == 1 ? value[0] : default;
        return value.Length == 1;
    }

    public override bool TryFormat(char value, Span<char> destination, out int charsWritten, CsvConverterContext context)
    {
        if (destination.IsEmpty)
        {
            charsWritten = 0;
            return false;
        }

        destination[0] = value;
        charsWritten = 1;
        return true;
    }
}
