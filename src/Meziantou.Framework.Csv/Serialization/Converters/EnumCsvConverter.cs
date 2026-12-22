using Meziantou.Framework.Csv.Internals;

namespace Meziantou.Framework.Csv.Serialization.Converters;

internal sealed class EnumCsvConverter<TEnum> : BuiltInCsvConverter<TEnum>
    where TEnum : struct, Enum
{
    public override TEnum Read(ReadOnlySpan<char> value, CsvConverterContext context)
    {
        if (TryRead(value, context, out var result))
            return result;

        throw new FormatException($"'{CsvErrorText.Truncate(value)}' is not a valid value of {typeof(TEnum).Name}.");
    }

    public override bool TryRead(ReadOnlySpan<char> value, CsvConverterContext context, out TEnum result)
        => CsvEnum.TryParse(value, ignoreCase: true, context.Options.AllowUndefinedEnumValues, out result);

    public override bool TryFormat(TEnum value, Span<char> destination, out int charsWritten, CsvConverterContext context)
        => Enum.TryFormat(value, destination, out charsWritten, context.Format);
}
