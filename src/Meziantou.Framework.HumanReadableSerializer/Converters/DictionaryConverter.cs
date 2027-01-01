using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics;

namespace Meziantou.Framework.HumanReadable.Converters;

// Non-generic dictionaries. The generic ones are handled by the enumerable converters, which are registered before this one.
internal sealed class DictionaryConverter : HumanReadableConverter<IDictionary>
{
    protected override void WriteValue(HumanReadableTextWriter writer, IDictionary? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);

        IEnumerable<DictionaryEntry> entries = [.. value.Cast<DictionaryEntry>()];

        // The enumeration order of hash-based collections depends on the hash codes of the keys, which are randomized for strings
        var keyOrder = options.DictionaryKeyOrder ?? (value is Hashtable or HybridDictionary ? StringComparer.Ordinal : null);
        if (keyOrder is not null)
        {
            entries = entries.OrderBy(entry => GetKeyText(entry.Key), keyOrder);
        }

        var entryArray = entries.ToArray();

        // The keys are written as property names when they all are scalar values of the same type, so two keys cannot be written the same way (e.g. 1 and "1")
        if (HaveScalarKeysOfSameType(entryArray))
        {
            var keys = DictionaryKeyFormatter.FormatKeys(Array.ConvertAll(entryArray, entry => entry.Key), typeof(object), options);
            if (keys is not null)
            {
                // The entries whose keys are strings are already sorted, by their original key
                var mapKeyOrder = entryArray is [{ Key: string }, ..] ? null : options.DictionaryKeyOrder;
                DictionaryKeyFormatter.WriteMap(writer, keys, Array.ConvertAll(entryArray, entry => entry.Value), mapKeyOrder, options);
                return;
            }
        }

        var hasItem = false;
        foreach (var entry in entryArray)
        {
            if (!hasItem)
            {
                writer.StartArray();
                hasItem = true;
            }

            writer.StartArrayItem();
            HumanReadableSerializer.Serialize(writer, entry, typeof(DictionaryEntry), options);
            writer.EndArrayItem();
        }

        if (hasItem)
        {
            writer.EndArray();
        }
        else
        {
            writer.WriteEmptyArray();
        }
    }

    private static bool HaveScalarKeysOfSameType(DictionaryEntry[] entries)
    {
        if (entries.Length is 0)
            return true;

        var keyType = entries[0].Key.GetType();
        if (!DictionaryKeyFormatter.IsScalarKeyType(keyType))
            return false;

        foreach (var entry in entries)
        {
            if (entry.Key.GetType() != keyType)
                return false;
        }

        return true;
    }

    private static string GetKeyText(object key)
    {
        return key switch
        {
            string str => str,
            IFormattable formattable => formattable.ToString(format: null, CultureInfo.InvariantCulture),
            _ => key.ToString() ?? "",
        };
    }
}
