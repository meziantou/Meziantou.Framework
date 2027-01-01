using System.Diagnostics;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

// Generic dictionaries whose keys are scalar values (numbers, enums, dates, Guid, ...). The dictionaries whose keys are strings are handled by EnumerableKeyValuePairConverterFactory.
// Only the types implementing IDictionary<TKey, TValue> or IReadOnlyDictionary<TKey, TValue> are handled: a list of key-value pairs can contain the same key several times.
internal sealed class ScalarKeyDictionaryConverterFactory : HumanReadableConverterFactory
{
    public override bool CanConvert(Type type) => GetKeyValueTypes(type) is not null;

    public override HumanReadableConverter? CreateConverter(Type typeToConvert, HumanReadableSerializerOptions options)
    {
        var (keyType, valueType) = GetKeyValueTypes(typeToConvert)!.Value;
        return (HumanReadableConverter?)Activator.CreateInstance(typeof(ScalarKeyDictionaryConverter<,>).MakeGenericType(keyType, valueType));
    }

    private static (Type KeyType, Type ValueType)? GetKeyValueTypes(Type type)
    {
        foreach (var iface in type.GetAllInterfaces())
        {
            if (!iface.IsGenericType)
                continue;

            var definition = iface.GetGenericTypeDefinition();
            if (definition != typeof(IDictionary<,>) && definition != typeof(IReadOnlyDictionary<,>))
                continue;

            var keyType = iface.GenericTypeArguments[0];
            if (keyType != typeof(string) && DictionaryKeyFormatter.IsScalarKeyType(keyType))
                return (keyType, iface.GenericTypeArguments[1]);
        }

        return null;
    }

    private sealed class ScalarKeyDictionaryConverter<TKey, TValue> : HumanReadableConverter<IEnumerable<KeyValuePair<TKey, TValue>>>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, IEnumerable<KeyValuePair<TKey, TValue>>? value, HumanReadableSerializerOptions options)
        {
            Debug.Assert(value is not null);

            var isOrderedByHashCode = CollectionUtils.IsOrderedByHashCode(value);
            var entries = value.ToArray();
            var keys = DictionaryKeyFormatter.FormatKeys(Array.ConvertAll(entries, entry => entry.Key), typeof(TKey), options);
            if (keys is null)
            {
                // A key cannot be written as a property name. The entries are already read, and the dictionary may be readable only once.
                EnumerableConverter<KeyValuePair<TKey, TValue>>.WriteItems(writer, entries, isOrderedByHashCode, options);
                return;
            }

            var keyOrder = options.DictionaryKeyOrder ?? (isOrderedByHashCode ? StringComparer.Ordinal : null);
            DictionaryKeyFormatter.WriteMap(writer, keys, Array.ConvertAll(entries, entry => entry.Value), keyOrder, options);
        }
    }
}
