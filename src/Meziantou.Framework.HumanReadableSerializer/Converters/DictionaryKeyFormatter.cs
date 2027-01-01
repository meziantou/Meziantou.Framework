using System.Net;
using System.Numerics;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

// Writes the dictionaries whose keys are scalar values as a map, the same way as the dictionaries whose keys are strings
internal static class DictionaryKeyFormatter
{
    public static bool IsScalarKeyType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum
            || type == typeof(string)
            || type == typeof(bool)
            || type == typeof(char)
            || type == typeof(sbyte)
            || type == typeof(byte)
            || type == typeof(short)
            || type == typeof(ushort)
            || type == typeof(int)
            || type == typeof(uint)
            || type == typeof(long)
            || type == typeof(ulong)
            || type == typeof(Int128)
            || type == typeof(UInt128)
            || type == typeof(nint)
            || type == typeof(nuint)
            || type == typeof(Half)
            || type == typeof(float)
            || type == typeof(double)
            || type == typeof(decimal)
            || type == typeof(BigInteger)
            || type == typeof(Guid)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(DateOnly)
            || type == typeof(TimeOnly)
            || type == typeof(TimeSpan)
            || type == typeof(Uri)
            || type == typeof(Version)
            || type == typeof(IPAddress);
    }

    // The string keys are written as is, unless the user registered a converter for the strings
    public static bool UseBuiltInStringConverter(HumanReadableSerializerOptions options)
        => options.GetConverter(typeof(string)) is NullConverterWrapper { InnerConverter: StringConverter };

    // Formats each key the way it would be written as a value, so the converters registered in the options apply.
    // Returns null when a key is written on several lines, as a property name must fit on one line.
    public static string[]? FormatKeys<TKey>(IReadOnlyList<TKey> keys, Type keyType, HumanReadableSerializerOptions options)
    {
        var result = new string[keys.Count];
        var writeStringsAsIs = UseBuiltInStringConverter(options);

        // One writer for all the keys: it has a buffer and a stack, which are much larger than the text of a key.
        // It is not used anymore after an exception, as a converter could have left it in any state.
        HumanReadableTextWriter? writer = null;
        try
        {
            for (var i = 0; i < keys.Count; i++)
            {
                var key = keys[i];
                if (writeStringsAsIs && key is string str)
                {
                    if (StringUtils.IsMultiLines(str))
                        return null;

                    result[i] = str;
                    continue;
                }

                if (writer is null)
                {
                    writer = new HumanReadableTextWriter(options) { IsWritingKey = true, KeepInvisibleCharacters = key is string };
                }
                else
                {
                    writer.Reset();
                }

                HumanReadableSerializer.Serialize(writer, key, key?.GetType() ?? keyType, options);
                if (StringUtils.IsMultiLines(writer.WrittenText))
                    return null;

                result[i] = writer.ToString();
            }
        }
        finally
        {
            writer?.Dispose();
        }

        return result;
    }

    public static void WriteMap<TValue>(HumanReadableTextWriter writer, IReadOnlyList<string> keys, IReadOnlyList<TValue> values, IComparer<string>? keyOrder, HumanReadableSerializerOptions options)
    {
        IEnumerable<int> indices = Enumerable.Range(0, keys.Count);
        if (keyOrder is not null)
        {
            indices = indices.OrderBy(index => keys[index], keyOrder);
        }

        var hasItem = false;
        foreach (var index in indices)
        {
            if (!hasItem)
            {
                writer.StartObject();
                hasItem = true;
            }

            writer.WritePropertyName(keys[index]);
            HumanReadableSerializer.Serialize(writer, values[index], options);
        }

        if (hasItem)
        {
            writer.EndObject();
        }
        else
        {
            writer.WriteEmptyObject();
        }
    }
}
