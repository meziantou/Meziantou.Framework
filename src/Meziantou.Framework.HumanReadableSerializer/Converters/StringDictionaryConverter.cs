using System.Collections.Specialized;
using System.Diagnostics;

namespace Meziantou.Framework.HumanReadable.Converters;

internal sealed class StringDictionaryConverter : HumanReadableConverter<StringDictionary>
{
    protected override void WriteValue(HumanReadableTextWriter writer, StringDictionary? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);

        // StringDictionary is backed by a Hashtable, so its enumeration order depends on the randomized string hash codes
        var keys = value.Keys.Cast<string>().Order(options.DictionaryKeyOrder ?? StringComparer.Ordinal).ToArray();
        var formattedKeys = DictionaryKeyFormatter.FormatKeys(keys, typeof(string), options);
        if (formattedKeys is null)
        {
            // A key cannot be written as a property name
            EnumerableConverter<KeyValuePair<string, string?>>.WriteValueCore(writer, Array.ConvertAll(keys, key => KeyValuePair.Create(key, value[key])), options);
            return;
        }

        // The keys are already sorted
        DictionaryKeyFormatter.WriteMap(writer, formattedKeys, Array.ConvertAll(keys, key => value[key]), keyOrder: null, options);
    }
}
