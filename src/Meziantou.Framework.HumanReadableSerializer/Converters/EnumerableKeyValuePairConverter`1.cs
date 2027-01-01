using System.Collections;
using System.Diagnostics;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class EnumerableKeyValuePairConverter<T> : HumanReadableConverter<IEnumerable<KeyValuePair<string, T>>>, IEnumerableConverter
{
    protected override void WriteValue(HumanReadableTextWriter writer, IEnumerable<KeyValuePair<string, T>>? value, HumanReadableSerializerOptions options)
    {
        WriteValueCore(writer, value, options);
    }

    ICollection IEnumerableConverter.ReadItems(object value) => ((IEnumerable<KeyValuePair<string, T>>)value).ToList();

    void IEnumerableConverter.WriteItems(HumanReadableTextWriter writer, ICollection items, HumanReadableSerializerOptions options) => WriteValueCore(writer, (List<KeyValuePair<string, T>>)items, options);

    internal static void WriteValueCore(HumanReadableTextWriter writer, IEnumerable<KeyValuePair<string, T>>? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);
        if (CollectionUtils.IsDefault(value))
        {
            writer.WriteNullValue();
            return;
        }

        // The entries are sorted by their original key, so the order does not depend on the text that a converter gives to the keys
        var keyOrder = options.DictionaryKeyOrder ?? (CollectionUtils.IsOrderedByHashCode(value) ? StringComparer.Ordinal : null);
        var entries = keyOrder is not null ? value.OrderBy(value => value.Key, keyOrder).ToArray() : value.ToArray();
        if (!TryFormatKeys(entries, options, out var keys))
        {
            // A key cannot be written as a property name
            EnumerableConverter<KeyValuePair<string, T>>.WriteValueCore(writer, entries, options);
            return;
        }

        if (entries.Length is 0)
        {
            writer.WriteEmptyObject();
            return;
        }

        writer.StartObject();
        for (var i = 0; i < entries.Length; i++)
        {
            writer.WritePropertyName(keys is null ? entries[i].Key : keys[i]);
            HumanReadableSerializer.Serialize(writer, entries[i].Value, options);
        }

        writer.EndObject();
    }

    // Returns false when a key is written on several lines. The keys are null when they are the ones of the entries, to avoid copying them.
    private static bool TryFormatKeys(KeyValuePair<string, T>[] entries, HumanReadableSerializerOptions options, out string[]? keys)
    {
        keys = null;
        if (DictionaryKeyFormatter.UseBuiltInStringConverter(options))
        {
            foreach (var entry in entries)
            {
                if (StringUtils.IsMultiLines(entry.Key))
                    return false;
            }

            return true;
        }

        // Unlike a dictionary, a sequence of pairs can have a null key, which is written as an empty one
        keys = DictionaryKeyFormatter.FormatKeys(Array.ConvertAll(entries, entry => entry.Key ?? ""), typeof(string), options);
        return keys is not null;
    }
}
