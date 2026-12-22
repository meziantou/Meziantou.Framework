using System.Numerics;
using Meziantou.Framework.Csv.Internals;
using Meziantou.Framework.Csv.Serialization.Metadata;

namespace Meziantou.Framework.Csv.Serialization.Internals;

internal static class CsvRecordWriter
{
    public static void WriteHeader<T, TChar>(CsvWriterCore<TChar> writer, CsvTypeInfo<T> typeInfo)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        if (!typeInfo.Options.HasHeaderRow)
            return;

        foreach (var property in typeInfo.WrittenLayout)
        {
            writer.WriteUtf16Field(property is null ? "" : property.Name);
        }

        EndRow<T, TChar>(writer);
    }

    public static void WriteRecord<T, TChar>(CsvWriterCore<TChar> writer, CsvTypeInfo<T> typeInfo, T value)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        if (value is null)
            throw new ArgumentException($"The values to serialize cannot contain null.", nameof(value));

        if (typeInfo.HasOnSerializing)
        {
            // A struct is boxed: the record to write is the one the callback changed
            object boxed = value;
            ((ICsvOnSerializing)boxed).OnSerializing();
            value = (T)boxed;
        }

        foreach (var property in typeInfo.WrittenLayout)
        {
            if (property is null)
            {
                writer.WriteField([], isText: false);
            }
            else if (typeof(TChar) == typeof(char))
            {
                property.Write((CsvWriterCore<char>)(object)writer, value);
            }
            else
            {
                property.Write((CsvWriterCore<byte>)(object)writer, value);
            }
        }

        EndRow<T, TChar>(writer);

        if (typeInfo.HasOnSerialized)
        {
            ((ICsvOnSerialized)value).OnSerialized();
        }
    }

    private static void EndRow<T, TChar>(CsvWriterCore<TChar> writer)
        where TChar : unmanaged, IBinaryInteger<TChar>
    {
        // The deserializer skips the empty lines
        if (writer.IsEmptyLine)
        {
            throw new CsvException(writer.FieldCount is 0
                ? $"The type '{typeof(T)}' has no member to write: the row would be read as an empty line, which is skipped."
                : "The row only has an empty value, and the values cannot be quoted: the row would be read as an empty line, which is skipped.");
        }

        writer.EndRow();
    }
}
