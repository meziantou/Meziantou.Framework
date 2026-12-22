using System.Numerics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Csv.Internals;
using Meziantou.Framework.Csv.Serialization.Converters;
using Meziantou.Framework.Csv.Serialization.Internals;

namespace Meziantou.Framework.Csv.Serialization.Metadata;

internal sealed class CsvPropertyInfo<TDeclaring, TValue> : CsvPropertyInfo<TDeclaring>
{
    // The writer reserves 3 bytes per character to convert text that is not ASCII to UTF-8: longer text goes through the converter, which grows its
    // buffer as needed
    private const int MaxDirectTextLength = 64 * 1024 * 1024;

    private readonly Func<TDeclaring, TValue>? _getter;
    private readonly CsvPropertySetter<TDeclaring, TValue>? _setter;
    private readonly CsvConverter<TValue> _converter;
    private readonly CsvConverterContext _context;
    private readonly bool _isText;
    private readonly bool _isInvariantNumber;
    private readonly bool _isDefaultString;

    public CsvPropertyInfo(string name, CsvPropertyInfoValues<TDeclaring, TValue> values, CsvConverter<TValue> converter, CsvConverterContext context)
        : base(name, values.MemberName, typeof(TValue), values.Order, values.ColumnIndex, values.IsRequired, values.Format, converter, values.ParameterIndex)
    {
        _getter = values.Getter;
        _setter = values.Setter;
        _converter = converter;
        _context = context;
        _isText = CsvValueType<TValue>.IsText;
        _isInvariantNumber = converter.IsInvariantNumber(context);
        _isDefaultString = converter is StringCsvConverter;
    }

    public override bool CanSerialize => _getter is not null;

    public override bool CanDeserialize => _setter is not null || ParameterIndex >= 0;

    public override bool CanSet => _setter is not null;

    public override CsvArgumentSlot CreateArgumentSlot(bool hasDefaultValue, object? defaultValue)
    {
        var value = default(TValue)!;
        if (hasDefaultValue)
        {
            if (defaultValue is TValue typedValue)
            {
                value = typedValue;
            }
            else if (defaultValue is not null && typeof(TValue).IsEnum)
            {
                // The default value of an enumeration parameter can be its underlying value
                value = (TValue)Enum.ToObject(typeof(TValue), defaultValue);
            }
        }

        return new CsvArgumentSlot<TValue>(value);
    }

    public override void ReadAndSet(ref TDeclaring obj, ReadOnlySpan<char> value, CsvParser<char> parser, int column, ref bool converted)
    {
        var result = Read(value, parser, column);
        converted = true;
        _setter!(ref obj, result);
    }

    public override void ReadAndSet(ref TDeclaring obj, ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column, ref bool converted)
    {
        var result = Read(utf8Value, parser, column);
        converted = true;
        _setter!(ref obj, result);
    }

    public override void ReadInto(CsvArgumentSlot slot, ReadOnlySpan<char> value, CsvParser<char> parser, int column) => ((CsvArgumentSlot<TValue>)slot).Value = Read(value, parser, column);

    public override void ReadInto(CsvArgumentSlot slot, ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column) => ((CsvArgumentSlot<TValue>)slot).Value = Read(utf8Value, parser, column);

    public override bool TryReadAndSet(ref TDeclaring obj, ReadOnlySpan<char> value, CsvParser<char> parser, int column, ref bool converted)
    {
        if (!TryRead(value, parser, column, out var result))
            return false;

        converted = true;
        _setter!(ref obj, result);
        return true;
    }

    public override bool TryReadAndSet(ref TDeclaring obj, ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column, ref bool converted)
    {
        if (!TryRead(utf8Value, parser, column, out var result))
            return false;

        converted = true;
        _setter!(ref obj, result);
        return true;
    }

    public override bool TryReadInto(CsvArgumentSlot slot, ReadOnlySpan<char> value, CsvParser<char> parser, int column)
    {
        if (!TryRead(value, parser, column, out var result))
            return false;

        ((CsvArgumentSlot<TValue>)slot).Value = result;
        return true;
    }

    public override bool TryReadInto(CsvArgumentSlot slot, ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column)
    {
        if (!TryRead(utf8Value, parser, column, out var result))
            return false;

        ((CsvArgumentSlot<TValue>)slot).Value = result;
        return true;
    }

    public override Exception? GetReadException(ReadOnlySpan<char> value)
    {
        try
        {
            _ = _converter.Read(value, _context);
            return null;
        }
        catch (Exception ex) when (CsvRecordBinder<TDeclaring>.IsConversionException(ex))
        {
            return ex;
        }
    }

    public override Exception? GetReadException(ReadOnlySpan<byte> utf8Value)
    {
        try
        {
            _ = _converter.Read(utf8Value, _context);
            return null;
        }
        catch (Exception ex) when (CsvRecordBinder<TDeclaring>.IsConversionException(ex))
        {
            return ex;
        }
    }

    // The empty values and the strings do not need the converter
    private bool TryRead(ReadOnlySpan<char> value, CsvParser<char> parser, int column, [MaybeNullWhen(false)] out TValue result)
    {
        if (_isDefaultString || (value.IsEmpty && default(TValue) is null && !_converter.HandleNull))
        {
            result = Read(value, parser, column);
            return true;
        }

        return _converter.TryRead(value, _context, out result);
    }

    private bool TryRead(ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column, [MaybeNullWhen(false)] out TValue result)
    {
        if (_isDefaultString || (utf8Value.IsEmpty && default(TValue) is null && !_converter.HandleNull))
        {
            result = Read(utf8Value, parser, column);
            return true;
        }

        return _converter.TryRead(utf8Value, _context, out result);
    }

    internal TValue Read(ReadOnlySpan<char> value, CsvParser<char> parser, int column)
    {
        if (value.IsEmpty && default(TValue) is null && !_converter.HandleNull)
            return default!;

        // The strings of the default converter come from the pool of the parser, when it has one (see CsvSerializerOptions.PoolStrings)
        if (_isDefaultString && parser.PoolsStrings)
            return (TValue)(object)parser.GetString(value, column);

        return _converter.Read(value, _context);
    }

    internal TValue Read(ReadOnlySpan<byte> utf8Value, CsvParser<byte> parser, int column)
    {
        if (utf8Value.IsEmpty && default(TValue) is null && !_converter.HandleNull)
            return default!;

        // The default converter of strings validates the value: the values of the records whose bytes are all ASCII are widened without it, and the
        // parser reuses the strings of its pool
        if (_isDefaultString && (parser.PoolsStrings || parser.RowIsAscii))
            return (TValue)(object)parser.GetString(utf8Value, column);

        return _converter.Read(utf8Value, _context);
    }

    public override void Write(CsvWriterCore<char> writer, TDeclaring obj) => WriteCore(writer, obj);

    public override void Write(CsvWriterCore<byte> writer, TDeclaring obj) => WriteCore(writer, obj);

    private void WriteCore<TChar>(CsvWriterCore<TChar> writer, TDeclaring obj)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        if (_getter is null)
        {
            writer.WriteField([], isText: false);
            return;
        }

        var value = _getter(obj);
        if (value is null && !_converter.HandleNull)
        {
            writer.WriteField([], isText: false);
            return;
        }

        // The text of the default converter is written as the writer writes text: it is checked while it is copied, instead of searched after
        if (_isDefaultString)
        {
            var text = (string?)(object?)value;
            if (text is null || text.Length <= MaxDirectTextLength)
            {
                writer.WriteUtf16Field(text);
                return;
            }
        }

        var sizeHint = 64;
        var destination = writer.BeginField(sizeHint, out var start);
        while (true)
        {
            bool success;
            int written;
            if (typeof(TChar) == typeof(char))
            {
                success = _converter.TryFormat(value, unsafe(MemoryMarshal.Cast<TChar, char>(destination)), out written, _context);
            }
            else
            {
                success = _converter.TryFormat(value, unsafe(MemoryMarshal.Cast<TChar, byte>(destination)), out written, _context);
            }

            if (success)
            {
                if (_isInvariantNumber)
                {
                    writer.CommitNumber(start, written, isInvariantNumber: true);
                }
                else
                {
                    writer.CommitField(start, written, _isText);
                }

                return;
            }

            sizeHint = CsvWriterCore<TChar>.GrowFormatSize(Math.Max(sizeHint, destination.Length));
            destination = writer.GetSpan(sizeHint);
        }
    }
}
