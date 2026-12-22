using System.Buffers;
using System.Buffers.Text;

namespace Meziantou.Framework.Csv.Serialization.Converters;

internal sealed class ByteArrayCsvConverter : BuiltInCsvConverter<byte[]?>
{
    // An empty value is an empty array, as the Base64 text of no byte, not null
    public override bool HandleNull => true;

    public override byte[] Read(ReadOnlySpan<char> value, CsvConverterContext context)
        => TryRead(value, context, out var result) ? result! : throw new FormatException("The value is not valid Base64.");

    public override byte[] Read(ReadOnlySpan<byte> utf8Value, CsvConverterContext context)
        => TryRead(utf8Value, context, out var result) ? result! : throw new FormatException("The value is not valid Base64.");

    public override bool TryRead(ReadOnlySpan<char> value, CsvConverterContext context, out byte[]? result)
    {
        if (value.IsEmpty)
        {
            result = [];
            return true;
        }

        result = null;
        var buffer = new byte[Base64.GetMaxDecodedFromUtf8Length(value.Length)];
        if (!Convert.TryFromBase64Chars(value, buffer, out var written))
            return false;

#if !NET11_0_OR_GREATER
        // Before .NET 11, Convert ignores the bits of the last character before the padding that are not in the bytes. Base64.DecodeFromUtf8 rejects
        // a value where they are not zero, as Convert does from .NET 11: the value is checked, so that UTF-16 and UTF-8 data read the same values
        if (written % 3 != 0 && !Base64.IsValid(value))
            return false;
#endif

        result = written == buffer.Length ? buffer : buffer.AsSpan(0, written).ToArray();
        return true;
    }

    public override bool TryRead(ReadOnlySpan<byte> utf8Value, CsvConverterContext context, out byte[]? result)
    {
        if (utf8Value.IsEmpty)
        {
            result = [];
            return true;
        }

        result = null;
        var buffer = new byte[Base64.GetMaxDecodedFromUtf8Length(utf8Value.Length)];
        if (Base64.DecodeFromUtf8(utf8Value, buffer, out _, out var written) is not OperationStatus.Done)
            return false;

        result = written == buffer.Length ? buffer : buffer.AsSpan(0, written).ToArray();
        return true;
    }

    public override bool TryFormat(byte[]? value, Span<char> destination, out int charsWritten, CsvConverterContext context)
    {
        if (value is null)
        {
            charsWritten = 0;
            return true;
        }

        return Convert.TryToBase64Chars(value, destination, out charsWritten);
    }

    public override bool TryFormat(byte[]? value, Span<byte> utf8Destination, out int bytesWritten, CsvConverterContext context)
    {
        if (value is null)
        {
            bytesWritten = 0;
            return true;
        }

        return Base64.EncodeToUtf8(value, utf8Destination, out _, out bytesWritten) is OperationStatus.Done;
    }
}
