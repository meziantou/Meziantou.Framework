using Meziantou.Framework.Csv.Internals;

namespace Meziantou.Framework.Csv.Serialization.Converters;

internal sealed class BooleanCsvConverter : BuiltInCsvConverter<bool>
{
    public override bool Read(ReadOnlySpan<char> value, CsvConverterContext context)
    {
        if (TryRead(value, context, out var result))
            return result;

        throw new FormatException($"'{CsvErrorText.Truncate(value)}' is not a valid Boolean value: use true, false, 1 or 0.");
    }

    public override bool Read(ReadOnlySpan<byte> utf8Value, CsvConverterContext context)
    {
        if (TryReadCommon(utf8Value, out var result))
            return result;

        return base.Read(utf8Value, context);
    }

    public override bool TryRead(ReadOnlySpan<char> value, CsvConverterContext context, out bool result)
    {
        if (bool.TryParse(value, out result))
            return true;

        var trimmed = value.Trim();
        result = trimmed is "1";
        return result || trimmed is "0";
    }

    public override bool TryRead(ReadOnlySpan<byte> utf8Value, CsvConverterContext context, out bool result)
        => TryReadCommon(utf8Value, out result) || base.TryRead(utf8Value, context, out result);

    // The text the converter writes, and the numbers
    private static bool TryReadCommon(ReadOnlySpan<byte> utf8Value, out bool result)
    {
        result = utf8Value.SequenceEqual("true"u8) || utf8Value.SequenceEqual("1"u8);
        return result || utf8Value.SequenceEqual("false"u8) || utf8Value.SequenceEqual("0"u8);
    }

    // The converter writes true or false, whatever the format
    internal override bool IsInvariantNumber(CsvConverterContext context) => true;

    public override bool TryFormat(bool value, Span<char> destination, out int charsWritten, CsvConverterContext context)
    {
        var text = value ? "true" : "false";
        if (text.TryCopyTo(destination))
        {
            charsWritten = text.Length;
            return true;
        }

        charsWritten = 0;
        return false;
    }

    public override bool TryFormat(bool value, Span<byte> utf8Destination, out int bytesWritten, CsvConverterContext context)
    {
        var text = value ? "true"u8 : "false"u8;
        if (text.TryCopyTo(utf8Destination))
        {
            bytesWritten = text.Length;
            return true;
        }

        bytesWritten = 0;
        return false;
    }
}
