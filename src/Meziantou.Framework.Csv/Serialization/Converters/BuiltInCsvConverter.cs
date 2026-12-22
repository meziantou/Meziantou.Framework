using Meziantou.Framework.Csv.Internals;

namespace Meziantou.Framework.Csv.Serialization.Converters;

/// <summary>The base class of the built-in converters: an invalid value is reported without an exception for UTF-8 data as for UTF-16 data.</summary>
internal abstract class BuiltInCsvConverter<T> : CsvConverter<T>
{
    public abstract override bool TryRead(ReadOnlySpan<char> value, CsvConverterContext context, [MaybeNullWhen(false)] out T result);

    public override bool TryRead(ReadOnlySpan<byte> utf8Value, CsvConverterContext context, [MaybeNullWhen(false)] out T result)
    {
        Span<char> buffer = unsafe(stackalloc char[Utf8Transcoder.StackBufferSize]);
        var chars = Utf8Transcoder.Decode(utf8Value, buffer, out var rented);
        try
        {
            return TryRead(chars, context, out result);
        }
        finally
        {
            Utf8Transcoder.Return(rented);
        }
    }
}
