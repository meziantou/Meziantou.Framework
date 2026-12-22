using Meziantou.Framework.Csv.Internals;

namespace Meziantou.Framework.Csv.Serialization.Metadata;

internal abstract class CsvPropertyInfo<TDeclaring> : CsvPropertyInfo
{
    private protected CsvPropertyInfo(string name, string memberName, Type propertyType, int order, int? columnIndex, bool isRequired, string? format, CsvConverter converter, int parameterIndex)
        : base(name, memberName, propertyType, order, columnIndex, isRequired, format, converter)
    {
        ParameterIndex = parameterIndex;
    }

    // The index of the constructor parameter of the column, or -1
    public int ParameterIndex { get; }

    public abstract bool CanSet { get; }

    public abstract CsvArgumentSlot CreateArgumentSlot(bool hasDefaultValue, object? defaultValue);

    // converted is set once the value is converted, before the setter is called: an exception of the setter is not reported to the error handler
    // The parser is the one of the current record, and the column the one of the value: a string can come from the pool of the parser, and a UTF-8
    // string from a record whose bytes are all ASCII (see CsvParser<T>.RowIsAscii) is not validated
    public abstract void ReadAndSet(ref TDeclaring obj, ReadOnlySpan<char> value, CsvParser<char> parser, int column, ref bool converted);

    public abstract void ReadAndSet(ref TDeclaring obj, ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column, ref bool converted);

    public abstract void ReadInto(CsvArgumentSlot slot, ReadOnlySpan<char> value, CsvParser<char> parser, int column);

    public abstract void ReadInto(CsvArgumentSlot slot, ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column);

    // The same methods, which return false when the value is not valid. The converters can still throw: see CsvConverter<T>.TryRead.
    public abstract bool TryReadAndSet(ref TDeclaring obj, ReadOnlySpan<char> value, CsvParser<char> parser, int column, ref bool converted);

    public abstract bool TryReadAndSet(ref TDeclaring obj, ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column, ref bool converted);

    public abstract bool TryReadInto(CsvArgumentSlot slot, ReadOnlySpan<char> value, CsvParser<char> parser, int column);

    public abstract bool TryReadInto(CsvArgumentSlot slot, ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column);

    /// <summary>Gets the exception that the converter throws for a value that is not valid, or <see langword="null"/> when it does not throw.</summary>
    public abstract Exception? GetReadException(ReadOnlySpan<char> value);

    /// <summary>Gets the exception that the converter throws for a value that is not valid, or <see langword="null"/> when it does not throw.</summary>
    public abstract Exception? GetReadException(ReadOnlySpan<byte> utf8Value);

    public abstract void Write(CsvWriterCore<char> writer, TDeclaring obj);

    public abstract void Write(CsvWriterCore<byte> writer, TDeclaring obj);
}
