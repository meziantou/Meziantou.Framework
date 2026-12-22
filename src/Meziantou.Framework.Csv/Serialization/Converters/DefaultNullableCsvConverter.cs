namespace Meziantou.Framework.Csv.Serialization.Converters;

/// <summary>The default converter of a nullable type: the values are converted by the converter of <typeparamref name="T"/> that the options give, or by <paramref name="defaultConverter"/>.</summary>
/// <remarks>The converter of <typeparamref name="T"/> is resolved only once no converter is found for the nullable type, so that a converter of the nullable type does not require one for <typeparamref name="T"/>.</remarks>
internal sealed class DefaultNullableCsvConverter<T>(CsvConverter<T>? defaultConverter) : CsvConverter<T?>
    where T : struct
{
    internal override CsvConverter<T?> Resolve(CsvSerializerOptions options, string? memberName)
        => new NullableCsvConverter<T>(options.ResolveConverter(customConverter: null, defaultConverter, memberName));

    public override T? Read(ReadOnlySpan<char> value, CsvConverterContext context) => Resolve(context.Options, context.MemberName).Read(value, context);

    public override T? Read(ReadOnlySpan<byte> utf8Value, CsvConverterContext context) => Resolve(context.Options, context.MemberName).Read(utf8Value, context);

    public override bool TryRead(ReadOnlySpan<char> value, CsvConverterContext context, out T? result) => Resolve(context.Options, context.MemberName).TryRead(value, context, out result);

    public override bool TryRead(ReadOnlySpan<byte> utf8Value, CsvConverterContext context, out T? result) => Resolve(context.Options, context.MemberName).TryRead(utf8Value, context, out result);

    public override bool TryFormat(T? value, Span<char> destination, out int charsWritten, CsvConverterContext context)
        => Resolve(context.Options, context.MemberName).TryFormat(value, destination, out charsWritten, context);

    public override bool TryFormat(T? value, Span<byte> utf8Destination, out int bytesWritten, CsvConverterContext context)
        => Resolve(context.Options, context.MemberName).TryFormat(value, utf8Destination, out bytesWritten, context);
}
