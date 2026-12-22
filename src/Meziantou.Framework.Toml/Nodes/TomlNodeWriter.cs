using System.Numerics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Serialization;
using Meziantou.Framework.Toml.Serialization.Converters;
using Meziantou.Framework.Toml.Serialization.Internal;

namespace Meziantou.Framework.Toml.Nodes;

// Writes nodes with a Utf8TomlWriter. TomlSerializer writes them with the options of the serializer instead.
internal static class TomlNodeWriter
{
    public static void Write(Utf8TomlWriter writer, TomlNode node)
    {
        if (node is TomlTable table && writer.IsAtTableBody)
        {
            WriteTableBody(writer, table, []);
            return;
        }

        WriteValue(writer, node);
    }

    private static void WriteTableBody(Utf8TomlWriter writer, TomlTable table, List<string> path)
    {
        TomlDepthHelper.EnsureSufficientExecutionStack();

        // 1) The key/value pairs, 2) the sub-tables, 3) the arrays of tables
        foreach (var (key, value) in table)
        {
            if (value is not (TomlTable { IsInline: false } or TomlTableArray { Count: > 0 }))
            {
                writer.WritePropertyName(key);
                WriteValue(writer, value);
            }
        }

        foreach (var (key, value) in table)
        {
            if (value is TomlTable { IsInline: false } subTable)
            {
                path.Add(key);
                if (!IsDefinedBySubTables(subTable))
                {
                    writer.WriteTableHeader(CollectionsMarshal.AsSpan(path));
                }

                WriteTableBody(writer, subTable, path);
                path.RemoveAt(path.Count - 1);
            }
        }

        foreach (var (key, value) in table)
        {
            if (value is TomlTableArray { Count: > 0 } tableArray)
            {
                path.Add(key);
                foreach (var element in tableArray)
                {
                    writer.WriteArrayOfTablesHeader(CollectionsMarshal.AsSpan(path));
                    WriteTableBody(writer, element, path);
                }

                path.RemoveAt(path.Count - 1);
            }
        }
    }

    // A table that has no key/value of its own, only sub-tables or arrays of tables, gets no header: theirs define it, like
    // [a.b] defines a. An empty table keeps its header. TomlSerializer writes the same headers.
    private static bool IsDefinedBySubTables(TomlTable table)
    {
        if (table.Count == 0)
        {
            return false;
        }

        foreach (var (_, value) in table)
        {
            if (value is not (TomlTable { IsInline: false } or TomlTableArray { Count: > 0 }))
            {
                return false;
            }
        }

        return true;
    }

    private static void WriteValue(Utf8TomlWriter writer, TomlNode node)
    {
        TomlDepthHelper.EnsureSufficientExecutionStack();
        switch (node)
        {
            case TomlTable table:
                writer.WriteStartInlineTable();
                foreach (var (key, value) in table)
                {
                    writer.WritePropertyName(key);
                    WriteValue(writer, value);
                }

                writer.WriteEndInlineTable();
                return;

            case TomlArray array:
                writer.WriteStartArray();
                foreach (var item in array)
                {
                    WriteValue(writer, item);
                }

                writer.WriteEndArray();
                return;

            case TomlTableArray tableArray:
                writer.WriteStartArray();
                foreach (var item in tableArray)
                {
                    WriteValue(writer, item);
                }

                writer.WriteEndArray();
                return;

            case TomlValue value:
                WriteScalar(writer, value.Value);
                return;
        }
    }

    private static void WriteScalar(Utf8TomlWriter writer, object value)
    {
        switch (value)
        {
            case string s:
                writer.WriteStringValue(s);
                return;
            case bool b:
                writer.WriteBooleanValue(b);
                return;
            case long l:
                writer.WriteIntegerValue(l);
                return;
            case int or short or sbyte or uint or ushort or byte:
                writer.WriteIntegerValue(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                return;
            case ulong u64:
                if (u64 > long.MaxValue)
                {
                    throw new TomlException($"TOML integers are limited to signed 64-bit. Value {u64} cannot be written.");
                }

                writer.WriteIntegerValue((long)u64);
                return;
            case double d:
                writer.WriteFloatValue(d);
                return;
            case float f:
                writer.WriteFloatValue(f);
                return;
            case decimal m:
                writer.WriteFloatValue(m);
                return;
            case TomlFloatLiteral literal:
                writer.WriteRawValue(System.Text.Encoding.UTF8.GetBytes(literal.Text.Contains('.', StringComparison.Ordinal) || literal.Text.Contains('e', StringComparison.OrdinalIgnoreCase) ? literal.Text : literal.Text + ".0"), skipInputValidation: true);
                return;
            case TomlDateTime dateTime:
                writer.WriteDateTimeValue(dateTime);
                return;
            case DateTime dateTime:
                writer.WriteDateTimeValue(TomlFormatHelper.ToTomlDateTime(dateTime));
                return;
            case DateTimeOffset dateTimeOffset:
                writer.WriteDateTimeValue(dateTimeOffset);
                return;
            case DateOnly date:
                writer.WriteDateTimeValue(date);
                return;
            case TimeOnly time:
                writer.WriteDateTimeValue(time);
                return;

            // The same text as the converters of the serializer
            case char c:
                writer.WriteStringValue([c]);
                return;
            case Uri uri:
                writer.WriteStringValue(uri.OriginalString);
                return;
            case Guid or Version:
                writer.WriteStringValue(value.ToString()!);
                return;
            case TimeSpan timeSpan:
                writer.WriteDateTimeValue(TomlTimeSpanConverter.ToTomlDateTime(timeSpan));
                return;
            case nint native:
                writer.WriteIntegerValue(native);
                return;
            case nuint native:
                WriteScalar(writer, (ulong)native);
                return;
            case Int128 integer:
                writer.WriteIntegerValue(TomlInt128Converter.ToInt64(integer));
                return;
            case UInt128 integer:
                writer.WriteIntegerValue(TomlUInt128Converter.ToInt64(integer));
                return;
            case Half half:
                writer.WriteFloatValue((float)half);
                return;
            case Complex complex:
                WriteComplex(writer, complex.Real, complex.Imaginary);
                return;
#if NET11_0_OR_GREATER
            case BFloat16 bfloat:
                writer.WriteFloatValue((float)bfloat);
                return;
            case Decimal32 m:
                WriteDecimalFloatingPoint(writer, m);
                return;
            case Decimal64 m:
                WriteDecimalFloatingPoint(writer, m);
                return;
            case Decimal128 m:
                WriteDecimalFloatingPoint(writer, m);
                return;
            case Complex<double> complex:
                WriteComplex(writer, complex.Real, complex.Imaginary);
                return;
            case Complex<float> complex:
                WriteComplex(writer, complex.Real, complex.Imaginary);
                return;
            case Complex<Half> complex:
                WriteComplex(writer, complex.Real, complex.Imaginary);
                return;
            case Complex<BFloat16> complex:
                WriteComplex(writer, complex.Real, complex.Imaginary);
                return;
            case Complex<Decimal32> complex:
                WriteComplex(writer, complex.Real, complex.Imaginary);
                return;
            case Complex<Decimal64> complex:
                WriteComplex(writer, complex.Real, complex.Imaginary);
                return;
            case Complex<Decimal128> complex:
                WriteComplex(writer, complex.Real, complex.Imaginary);
                return;
#endif

            // The serializer does not write an enum with a converter attribute as an integer
            case Enum when !value.GetType().IsDefined(typeof(TomlConverterAttribute), inherit: true):
                writer.WriteIntegerValue(TomlEnumConverter.ToInt64(value));
                return;
        }

        throw new TomlException($"Unsupported TOML value `{value.GetType().FullName}`.");
    }

    private static void WriteComplex<T>(Utf8TomlWriter writer, T real, T imaginary)
        where T : notnull
    {
        writer.WriteStartInlineTable();
        writer.WritePropertyName(nameof(Complex.Real));
        WriteScalar(writer, real);
        writer.WritePropertyName(nameof(Complex.Imaginary));
        WriteScalar(writer, imaginary);
        writer.WriteEndInlineTable();
    }
#if NET11_0_OR_GREATER

    private static void WriteDecimalFloatingPoint<T>(Utf8TomlWriter writer, T value)
        where T : struct, IDecimalFloatingPointIeee754<T>
    {
        if (TomlDecimalFloatingPointConverter<T>.TryGetNonFinite(value, out var nonFinite))
        {
            writer.WriteFloatValue(nonFinite);
        }
        else
        {
            WriteScalar(writer, new TomlFloatLiteral(TomlDecimalFloatingPointConverter<T>.GetText(value)));
        }
    }
#endif
}
